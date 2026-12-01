using System.Buffers.Binary;
using System.Reflection;
using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Crypto;
using CsvHelper.Excel.Tests.Encryptor;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Xls;

/// <summary>
/// An encrypted <c>.xls</c> end to end (Phase 10's step 14): the open reads its <c>FilePass</c>, past a <c>WriteProtect</c>
/// too, and unlocks it, and the source owns the one decryptor that every reader of the workbook shares, in turn (the plan's
/// recommendations 13 to 15, and recommendation 38 of the plan of steps 3 to 13). Readers alternate a record at a time across
/// the stream's 1,024-byte blocks, each sheet's dimension read between their fills; <c>ParallelEnumerate</c> reads as a
/// serial read; the decryptor is disposed with the workbook, and every read after it throws
/// <see cref="ObjectDisposedException"/>; and a <c>FilePass</c> after a <c>WriteProtect</c> reads with real keys of each
/// kind (recommendation 20). Excel's <c>typed.xls</c> is the plaintext, encrypted by the test encryptor, and its
/// <c>messy.xls</c> for the readers that read a sheet twice or seek back. From the review: the source's load disposes the
/// decryptor when it fails, and only then; and a failure after a good password leaves the caller's stream as any failed
/// open does.
/// </summary>
public class EncryptedXlsTests
{
	/// <summary>The plain workbook encrypted: Excel's <c>typed.xls</c>, whose worksheets' substreams span many blocks.</summary>
	private const string Plain = "excel/typed.xls";

	/// <summary>Excel's <c>messy.xls</c>: hidden rows and columns, merged ranges, and a header row below a title.</summary>
	private const string Messy = "excel/messy.xls";

	/// <summary>The password.</summary>
	private const string Password = "secret";

	/// <summary>The options with the password.</summary>
	private static readonly ExcelReaderOptions Secret = new() { Password = Password };

	/// <summary>A reader's options with the smallest buffer and no header, so that each fill is a few records.</summary>
	private static readonly ExcelReaderOptions Small = ParallelReads.NoHeader;

	public static TheoryData<string, bool> KindModes()
	{
		var data = new TheoryData<string, bool>();
		foreach (var kind in EncryptedDifferentialTests.XlsKinds)
		{
			data.Add(kind, false);
			data.Add(kind, true);
		}

		return data;
	}

	public static TheoryData<string> Kinds() => new(EncryptedDifferentialTests.XlsKinds);

	[Theory]
	[MemberData(nameof(KindModes))]
	public async Task ReadsWithReadersInTurnAcrossBlocks(string kind, bool async)
	{
		// Every worksheet's reader open at once, a record of each in turn, so that the one decryptor keys again for another
		// block at almost every record; and each sheet's dimension read between the fills, through a stream of its own.
		var plain = await XlsBook.WorkbookStreamAsync(Plain);
		var stream = EncryptedDifferentialTests.Encryptor(kind).EncryptWorkbook(plain, Password);
		var blocks = XlsBook.Records(stream).Where(r => r.Type == 0x0085).Select(r => BinaryPrimitives.ReadUInt32LittleEndian(r.Body) / XlsDecryptor.BlockSize).Distinct().Count();
		Assert.True(blocks >= 3, $"The sheets' substreams start in {blocks} blocks.");

		using var expected = ExcelWorkbook.Open(Corpus.CorpusFiles.PathOf(Plain));
		using var workbook = async ? await ExcelWorkbook.OpenAsync(Packed(stream), Secret) : ExcelWorkbook.Open(Packed(stream), Secret);
		var sheets = workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet).ToList();
		Assert.True(sheets.Count >= 3);
		var readers = new List<CsvReader>();
		var records = sheets.Select(_ => new List<string>()).ToList();
		try
		{
			foreach (var sheet in sheets)
			{
				readers.Add(await workbook.OpenReaderAsync(async, sheet, Small));
			}

			var more = sheets.Select(_ => true).ToArray();
			var round = 0;
			while (more.Any(m => m))
			{
				for (var i = 0; i < readers.Count; i++)
				{
					if (more[i] && (more[i] = async ? await readers[i].ReadAsync() : readers[i].Read()))
					{
						records[i].Add(Workbooks.Fields(readers[i]));
					}
				}

				if (round < sheets.Count)
				{
					Assert.Equal(expected.Sheets.Single(s => s.Name == sheets[round].Name).Dimension?.ToString(), sheets[round].Dimension?.ToString());
				}

				round++;
			}
		}
		finally
		{
			readers.ForEach(r => r.Dispose());
		}

		for (var i = 0; i < sheets.Count; i++)
		{
			using var reader = await expected.OpenReaderAsync(async, sheets[i].Name, Small);
			Assert.Equal(await reader.ReadAllAsync(async), records[i]);
			Assert.NotEmpty(records[i]);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsReadersInTurnThatSeekBack(bool async)
	{
		// Readers that read a sheet's records twice or seek back, a record of each in turn through the one decryptor:
		// SkipHiddenColumns, whose look for DxGCol reads to the EOF and back (none of messy.xls's sheets has one before its
		// rows); a header row searched for, whose probe reads the first rows before the reader starts; and FillMergedCells,
		// whose walk reads the substream first. Each reader reads as the plain file's with the same options.
		var plain = await XlsBook.WorkbookStreamAsync(Messy);
		using var expected = ExcelWorkbook.Open(Corpus.CorpusFiles.PathOf(Messy));
		using var workbook = async
			? await ExcelWorkbook.OpenAsync(Packed(TestEncryptor.ExcelXls.EncryptWorkbook(plain, Password)), Secret)
			: ExcelWorkbook.Open(Packed(TestEncryptor.ExcelXls.EncryptWorkbook(plain, Password)), Secret);
		var reads = new List<(string Sheet, ExcelReaderOptions Options)>();
		foreach (var sheet in expected.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
		{
			var skipping = new ExcelReaderOptions { Csv = new() { HasHeader = false, BufferSize = 256 }, SkipHiddenRows = true, SkipHiddenColumns = true, FillMergedCells = true };
			using var probe = await expected.OpenReaderAsync(async, sheet, skipping);
			var rows = await probe.ReadAllAsync(async);
			var header = rows.Skip(2).Concat(rows).First(r => r.Split('|').Any(n => n.Length > 0));
			reads.Add((sheet.Name, skipping));
			reads.Add((sheet.Name, skipping with { Csv = new() { BufferSize = 256 }, HeaderRow = ExcelHeaderRow.Find(header.Split('|').Where(n => n.Length > 0).Distinct()) }));
		}

		var readers = new List<CsvReader>();
		var records = reads.Select(_ => new List<string>()).ToList();
		try
		{
			foreach (var (sheet, options) in reads)
			{
				readers.Add(await workbook.OpenReaderAsync(async, sheet, options));
			}

			var more = reads.Select(_ => true).ToArray();
			while (more.Any(m => m))
			{
				for (var i = 0; i < readers.Count; i++)
				{
					if (more[i] && (more[i] = async ? await readers[i].ReadAsync() : readers[i].Read()))
					{
						records[i].Add(Workbooks.Fields(readers[i]));
					}
				}
			}

			for (var i = 0; i < reads.Count; i++)
			{
				using var reader = await expected.OpenReaderAsync(async, reads[i].Sheet, reads[i].Options);
				Assert.Equal(await reader.ReadAllAsync(async), records[i]);
				Assert.Equal(reader.Headers, readers[i].Headers);
				Assert.NotEmpty(records[i]);
			}
		}
		finally
		{
			readers.ForEach(r => r.Dispose());
		}
	}

	[Theory]
	[MemberData(nameof(Kinds))]
	public async Task ReadsUnderParallelEnumerateAsSerially(string kind)
	{
		// An .xls reads serially under ParallelEnumerate (recommendation 37): its fills, one at a time and maybe on different
		// threads, take the one decryptor in turn, and give the serial read's records, which are the plain file's.
		var plain = await XlsBook.WorkbookStreamAsync(Plain);
		using var expected = ExcelWorkbook.Open(Corpus.CorpusFiles.PathOf(Plain));
		using var workbook = ExcelWorkbook.Open(Packed(EncryptedDifferentialTests.Encryptor(kind).EncryptWorkbook(plain, Password)), Secret);
		ParallelReads.Force(workbook, 1);
		foreach (var sheet in workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
		{
			var sequential = ParallelReads.ReadSequentially(workbook, sheet, ParallelReads.NoHeader);
			Assert.Null(ParallelReads.Difference(ParallelReads.ReadSequentially(expected, expected.Sheets.Single(s => s.Name == sheet.Name), ParallelReads.NoHeader), sequential));
			foreach (var degree in new[] { 2, 8 })
			{
				var parallel = ParallelReads.ReadInParallel(workbook, sheet, ParallelReads.NoHeader, degree);
				Assert.Null(ParallelReads.Difference(sequential, parallel));
				Assert.Equal(0, parallel.Counts.Starts);
			}
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task OwnsOneDecryptorAndDisposesItWithTheWorkbook(bool async)
	{
		// The source holds the one decryptor the FilePass and the password unlocked, hands it to every stream's records, and
		// disposes it after the compound file, so that its keys are cleared: a reader that read before the disposal, or one
		// opened before it, throws at its next fill.
		var plain = await XlsBook.WorkbookStreamAsync(Plain);
		var workbook = ExcelWorkbook.Open(Packed(TestEncryptor.ExcelXls.EncryptWorkbook(plain, Password)), Secret);
		var source = Assert.IsType<XlsSource>(typeof(ExcelWorkbook).GetField("source", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(workbook));
		var keys = Assert.IsType<XlsDecryptor>(typeof(XlsSource).GetField("keys", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(source));
		var decryptors = (Func<IBiff8Decryptor>)typeof(XlsSource).GetField("decryptors", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(source)!;
		Assert.Same(keys, decryptors());
		Assert.Same(keys, decryptors());

		var sheets = workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet).ToList();
		var reading = await workbook.OpenReaderAsync(async, sheets[0], Small);
		var opened = await workbook.OpenReaderAsync(async, sheets[1], Small);
		try
		{
			Assert.True(async ? await reading.ReadAsync() : reading.Read());
			keys.Decrypt(0x0042, 1000, new byte[2]);
			if (async)
			{
				await workbook.DisposeAsync();
			}
			else
			{
				workbook.Dispose();
			}

			var e = Assert.Throws<ObjectDisposedException>(() => keys.Decrypt(0x0042, 1000, new byte[2]));
			Assert.Equal("The workbook is disposed.", e.Message.Split('\n')[0].Trim());
			await Assert.ThrowsAsync<ObjectDisposedException>(async () => _ = async ? await opened.ReadAsync() : opened.Read());
			await Assert.ThrowsAsync<ObjectDisposedException>(async () =>
			{
				while (async ? await reading.ReadAsync() : reading.Read())
				{
				}
			});
		}
		finally
		{
			reading.Dispose();
			opened.Dispose();
			workbook.Dispose();
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task DisposesTheKeysWhenTheLoadFailsAndOnlyThen(bool async)
	{
		// The source owns what its decryptors share from its load (recommendation 14): a load that fails after a good password
		// disposes it once, whatever fails; a load that succeeds leaves it to the source, which disposes it once, with itself.
		byte[] filePass = [1, 0, 1, 0, 1, 0, .. new byte[48]];
		var plain = XlsBook.Stream(XlsGlobals.Of("Data") with { FilePass = filePass }, XlsBook.EmptySheet());
		var stream = TestDecryptor.Encrypt(plain);
		var misplaced = TestDecryptor.Encrypt(XlsWorkbookTests.Insert(plain, XlsBook.Record(Biff8Type.FilePass, filePass)));

		// Globals of about 4.6 KB, past a MaxPartSize of 2,000 that the compound file's directory and mini FAT fit.
		var names = Enumerable.Range(0, 40).Select(i => XlsBook.Name(0, 0, "Name" + i, XlsBook.String(new string('x', 100)))).ToList();
		var large = TestDecryptor.Encrypt(XlsBook.Stream(XlsGlobals.Of("Data") with { FilePass = filePass, Names = names }, XlsBook.EmptySheet()));
		Func<IBiff8Decryptor> maker = () => new TestDecryptor();
		var failures = new (string Case, byte[] Stream, ExcelReaderOptions Options, Func<IBiff8Decryptor> Maker, Type Exception)[]
		{
			("formulas as text", stream, new ExcelReaderOptions { Formulas = ExcelFormulas.FormulaText }, maker, typeof(NotSupportedException)),
			("a FilePass not after the BOF", misplaced, ExcelReaderOptions.Default, maker, typeof(InvalidDataException)),
			("MaxPartSize below the globals", large, new ExcelReaderOptions { MaxPartSize = 2000 }, maker, typeof(InvalidDataException)),
			("a maker that throws", stream, ExcelReaderOptions.Default, () => throw new InvalidOperationException("No decryptor."), typeof(InvalidOperationException)),
		};
		foreach (var (name, bytes, options, decryptors, exception) in failures)
		{
			var keys = new CountingKeys();
			var e = await Record.ExceptionAsync(() => XlsBook.OpenAsync(XlsBook.Compound(bytes), async, options, decryptors: decryptors, keys: keys));
			Assert.True(e?.GetType() == exception, $"{name}: {e}");
			Assert.True(keys.Disposals == 1, $"{name}: disposed {keys.Disposals} times");
		}

		var held = new CountingKeys();
		var source = await XlsBook.OpenAsync(XlsBook.Compound(stream), async, decryptors: maker, keys: held);
		Assert.Equal(0, held.Disposals);
		Assert.Equal(["Data"], source.Sheets.Select(s => s.Name));
		if (async)
		{
			await source.DisposeAsync();
		}
		else
		{
			source.Dispose();
		}

		Assert.Equal(1, held.Disposals);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task LeavesTheStreamAsAFailedOpenDoesAfterAGoodPassword(bool async, bool leaveOpen)
	{
		// The open fails after the password unlocks the FilePass, at the globals' limit: a seekable stream is left open, and
		// opens again with a limit the globals fit, as after a wrong password; a stream that can't seek was copied, the copy
		// deleted, and the stream disposed unless it is to be left open; a path's file is closed.
		var plain = await XlsBook.WorkbookStreamAsync(Plain);
		var bytes = new TestCompoundFile().Add("Workbook", TestEncryptor.ExcelXls.EncryptWorkbook(plain, Password)).ToArray();
		var tight = Secret with { MaxPartSize = 2000 };
		var seekable = new MemoryStream(bytes) { Position = 7 };
		await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(seekable, tight, leaveOpen) : ExcelWorkbook.Open(seekable, tight, leaveOpen));
		Assert.True(seekable.CanRead);
		using (var retried = async ? await ExcelWorkbook.OpenAsync(seekable, Secret, leaveOpen) : ExcelWorkbook.Open(seekable, Secret, leaveOpen))
		{
			Assert.NotEmpty(await EncryptedFiles.ReadSheetsAsync(retried, async));
		}

		Assert.Equal(leaveOpen, seekable.CanRead);

		using var temp = new TempDirectory();
		var trickle = new TrickleStream(bytes, 1000);
		await Assert.ThrowsAsync<InvalidDataException>(() => Packages.Run(async, async a =>
		{
			var input = await WorkbookInput.OpenAsync(trickle, leaveOpen, Packages.Limits, a, CancellationToken.None, temp.Path);

			return await WorkbookSource.OpenAsync(input, tight, a, CancellationToken.None);
		}));
		Assert.Equal(!leaveOpen, trickle.Disposed);
		Assert.Empty(temp.Files);

		var path = Path.Combine(temp.Path, "book.xls");
		File.WriteAllBytes(path, bytes);
		await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(path, tight) : ExcelWorkbook.Open(path, tight));
		Assert.True(Workbooks.IsClosed(path));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task HoldsTheGlobalsToTheOpensLimits(bool async)
	{
		// The open's options reach an encrypted .xls's source as a plain one's: a MaxPartSize the globals pass fails both opens.
		var plain = await XlsBook.WorkbookStreamAsync(Plain);
		var options = new ExcelReaderOptions { Password = Password, MaxPartSize = 2000 };
		foreach (var stream in new[] { plain, TestEncryptor.ExcelXls.EncryptWorkbook(plain, Password) })
		{
			var e = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(Packed(stream), options) : ExcelWorkbook.Open(Packed(stream), options));
			Assert.Contains("ExcelReaderOptions.MaxPartSize (2000 bytes)", e.Message);
			using var workbook = async ? await ExcelWorkbook.OpenAsync(Packed(stream), options with { MaxPartSize = 1_000_000 }) : ExcelWorkbook.Open(Packed(stream), options with { MaxPartSize = 1_000_000 });
		}
	}

	[Theory]
	[MemberData(nameof(Kinds))]
	public async Task ReadsAFilePassAfterAWriteProtectWithRealKeys(string kind)
	{
		// A workbook with a password to open and one to modify, made from typed.xls's stream with a WriteProtect after its
		// BOF: the FilePass after it, as [MS-XLS] and Excel have it, or before it. Each opens with its password and reads as
		// the plain file; the encryptor's own reading takes the FilePass in either place.
		var plain = await XlsBook.WorkbookStreamAsync(Plain);
		var protectedStream = TestEncryptor.AddWriteProtect(plain);
		var expected = await EncryptedFiles.ReadSheetsAsync(Plain, null, false);
		Assert.Equal(expected, await ReadAsync(Packed(protectedStream), null));
		Assert.Throws<ArgumentException>(() => (EncryptedDifferentialTests.Encryptor(kind) with { FilePassAfterWriteProtect = true }).EncryptWorkbook(plain, Password));
		foreach (var after in new[] { true, false })
		{
			var encryptor = EncryptedDifferentialTests.Encryptor(kind) with { FilePassAfterWriteProtect = after };
			var stream = encryptor.EncryptWorkbook(protectedStream, Password);
			Assert.Equal(after ? new[] { 0x0809, 0x0086, 0x002F } : new[] { 0x0809, 0x002F, 0x0086 }, XlsBook.Records(stream).Take(3).Select(r => r.Type));
			foreach (var async in new[] { false, true })
			{
				Assert.Equal(expected, await ReadAsync(Packed(stream), Secret, async));
			}

			Assert.Equal(stream, encryptor.With(TestEncryptor.RecoverXls(stream, Password)).EncryptWorkbook(protectedStream, Password));
			Assert.Equal(protectedStream, TestEncryptor.RemoveFilePass(TestEncryptor.DecryptWorkbook(stream, Password)));
			var wrong = Assert.Throws<ExcelPasswordException>(() => ExcelWorkbook.Open(Packed(stream), new ExcelReaderOptions { Password = "wrong" }));
			Assert.True(wrong.PasswordGiven);
		}
	}

	/// <summary>What a source's decryptors share, for the tests: it counts its disposals.</summary>
	private sealed class CountingKeys : IDisposable
	{
		/// <summary>How many times it was disposed.</summary>
		public int Disposals { get; private set; }

		/// <inheritdoc/>
		public void Dispose() => Disposals++;
	}

	/// <summary>A <c>Workbook</c> stream in a compound file, as a stream to open.</summary>
	/// <param name="workbook">The stream's bytes.</param>
	/// <returns>The file, as a stream.</returns>
	private static MemoryStream Packed(byte[] workbook) => new(new TestCompoundFile().Add("Workbook", workbook).ToArray());

	/// <summary>Opens a workbook and reads every worksheet's records, as <see cref="EncryptedFiles.ReadSheetsAsync(ExcelWorkbook, bool)"/> does.</summary>
	/// <param name="stream">The workbook.</param>
	/// <param name="options">The options, or <see langword="null"/>.</param>
	/// <param name="async">Whether to open and read asynchronously.</param>
	/// <returns>A task whose result is the records.</returns>
	private static async Task<List<string>> ReadAsync(Stream stream, ExcelReaderOptions? options, bool async = false)
	{
		using var workbook = async ? await ExcelWorkbook.OpenAsync(stream, options) : ExcelWorkbook.Open(stream, options);
		Assert.Equal(ExcelFileFormat.Xls, workbook.Format);

		return await EncryptedFiles.ReadSheetsAsync(workbook, async);
	}
}
