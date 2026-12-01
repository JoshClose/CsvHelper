using System.Buffers.Binary;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Crypto;
using CsvHelper.Excel.Tests.Encryptor;
using CsvHelper.Excel.Tests.Xls;
using Xunit.Abstractions;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// An encrypted <c>.xls</c> against hostile streams (step 18p, recommendation 42 of the plan of steps 14 to 21), read
/// through the public API (<see cref="ContainerFuzz.OutcomeAsync"/>) with its password, at each of the test encryptor's
/// kinds (binary RC4, RC4 CryptoAPI at 40, 56 and 128 bits), over the smallest plain <c>.xls</c> of each producer in the
/// corpus: the <c>FilePass</c> and the <c>WriteProtect</c> moved, doubled
/// or dropped, each ending as its place says (a read as the plain stream reads, or the records' damage at the misplaced
/// <c>FilePass</c>), and at random places within the contract; the encrypted stream cut at every boundary of RC4's
/// 1,024-byte blocks, each cut ending as the plain stream cut at the same record does; step 13's random record sequences
/// (<see cref="XlsSheetSecurityTests"/>'s, made again here), encrypted, each ending as its plain twin ends; and each
/// encrypted <c>.xls</c> of the corpus with its <c>FilePass</c> body mutated, as one short theory, since step 8's review
/// rated it of low value. Every input ends as a read or an exception <see cref="FuzzTests.IsExpected"/> takes, within the
/// time limit, sync or async, and a failure names its seed and input (<see cref="ContainerFuzz.WithinTheLimitAsync"/>). An
/// encrypted outcome's byte offsets are compared with the plain one's less the <c>FilePass</c> record's bytes
/// (<see cref="ContainerFuzz.WithoutFilePass"/>). <c>CSVHELPER_EXCEL_FUZZ_XLS</c> sets the inputs of each random part (the
/// placements and the record sequences of each kind, and the mutations of each producer's <c>FilePass</c>), and
/// <c>CSVHELPER_EXCEL_FUZZ_SEED</c> the first seed. The tests run alone (<see cref="TimedCollection"/>).
/// </summary>
/// <param name="output">Shows how the inputs ended.</param>
[Collection(TimedCollection.Name)]
public class XlsEncryptionFuzzTests(ITestOutputHelper output)
{
	/// <summary>The password of every encrypted stream.</summary>
	private const string Password = "secret";

	/// <summary>The inputs of each random part, unless <c>CSVHELPER_EXCEL_FUZZ_XLS</c> says otherwise.</summary>
	private const int DefaultInputs = 100;

	/// <summary>The message of the records' damage at a <c>FilePass</c> where none may be.</summary>
	private const string Misplaced = "its FilePass is not right after the globals' BOF (or a WriteProtect after it), where an encrypted workbook's is.";

	/// <summary>
	/// The plain <c>.xls</c> the streams are made from: the smallest of each producer's among the corpus's
	/// (<see cref="XlsWorkbookTests.Files"/>, by enumeration, recommendation 40), a producer being a corpus folder.
	/// </summary>
	private static readonly Lazy<string[]> Plain = new(() => ((IEnumerable<object?[]>)XlsWorkbookTests.Files).Select(f => (string)f[0]!)
		.GroupBy(f => f.Substring(0, f.IndexOf('/')), StringComparer.Ordinal)
		.Select(g => g.OrderBy(f => new FileInfo(CorpusFiles.PathOf(f)).Length).ThenBy(f => f, StringComparer.Ordinal).First())
		.OrderBy(f => f, StringComparer.Ordinal).ToArray());

	/// <summary>The inputs of each random part (<c>CSVHELPER_EXCEL_FUZZ_XLS</c>).</summary>
	private static int Inputs => WriterFuzz.Setting("CSVHELPER_EXCEL_FUZZ_XLS", DefaultInputs);

	/// <summary>The first seed (<c>CSVHELPER_EXCEL_FUZZ_SEED</c>).</summary>
	private static int FirstSeed => WriterFuzz.Setting("CSVHELPER_EXCEL_FUZZ_SEED", 1);

	/// <summary>The test encryptor's kinds of an <c>.xls</c> (<see cref="EncryptedDifferentialTests.XlsKinds"/>), as theory data.</summary>
	public static TheoryData<string> Kinds => new(EncryptedDifferentialTests.XlsKinds);

	/// <summary>
	/// The corpus's encrypted <c>.xls</c> that CsvHelper.Excel decrypts (<see cref="EncryptedFiles.DecryptedXls"/>, by
	/// enumeration, recommendation 40): every producer's <c>FilePass</c>, as theory data.
	/// </summary>
	public static TheoryData<string> Producers => new(EncryptedFiles.DecryptedXls.Select(f => f.File));

	[Theory]
	[MemberData(nameof(Kinds))]
	public async Task ReadsAFilePassAndAWriteProtectAsTheirPlacesSay(string kind)
	{
		var encryptor = EncryptedDifferentialTests.Encryptor(kind);
		foreach (var file in Plain.Value)
		{
			var plain = await XlsBook.WorkbookStreamAsync(file);
			var bof = XlsWorkbooks.Records(plain)[0].BodyOffset + XlsWorkbooks.Records(plain)[0].Length;
			var withWriteProtect = TestEncryptor.AddWriteProtect(plain);
			var expected = (await ContainerFuzz.OutcomeAsync(Container(plain), ContainerFuzz.Options(null), false)).Text;
			var expectedWithWriteProtect = (await ContainerFuzz.OutcomeAsync(Container(withWriteProtect), ContainerFuzz.Options(null), true)).Text;
			Assert.StartsWith("Xls: ", expected);

			// Right after the BOF; after a WriteProtect there (a password to modify, as Excel writes it); and before one, which
			// is then a record like any other: each reads as its plain stream does.
			var encrypted = encryptor.EncryptWorkbook(plain, Password);
			var filePass = XlsWorkbooks.Records(encrypted)[1];
			await AssertEndsAsAsync($"{file}, {kind}", encrypted, expected, bof, 4 + filePass.Length, false);
			var afterWriteProtect = (encryptor with { FilePassAfterWriteProtect = true }).EncryptWorkbook(withWriteProtect, Password);
			await AssertEndsAsAsync($"{file}, {kind}, after a WriteProtect", afterWriteProtect, expectedWithWriteProtect, bof + 4, 4 + filePass.Length, true);
			var beforeWriteProtect = encryptor.EncryptWorkbook(withWriteProtect, Password);
			await AssertEndsAsAsync($"{file}, {kind}, before a WriteProtect", beforeWriteProtect, expectedWithWriteProtect, bof, 4 + filePass.Length, false);

			// Doubled, after a WriteProtect doubled, and moved past the record after it: the records' damage at the FilePass the
			// rule doesn't take, before anything past it is read.
			var record = encrypted.AsSpan(filePass.Offset, 4 + filePass.Length).ToArray();
			var doubled = Insert(encrypted, filePass.Offset + record.Length, record);
			await AssertRefusedAsync($"{file}, {kind}, its FilePass doubled", doubled, filePass.Offset + record.Length, true);
			var twoWriteProtects = Insert(afterWriteProtect, bof, XlsBook.Record(Biff8Type.WriteProtect));
			await AssertRefusedAsync($"{file}, {kind}, after two WriteProtects", twoWriteProtects, bof + 8, false);
			var next = XlsWorkbooks.Records(encrypted)[2];
			var moved = Insert(Remove(encrypted, filePass.Offset, record.Length), next.Offset - record.Length + 4 + next.Length, record);
			await AssertRefusedAsync($"{file}, {kind}, its FilePass moved past the record after it", moved, next.Offset - record.Length + 4 + next.Length, true);

			// Those two without a password too: the open finds no encryption where the rule puts one, so it asks for none.
			await AssertRefusedAsync($"{file}, {kind}, after two WriteProtects, without a password", twoWriteProtects, bof + 8, true, null);
			await AssertRefusedAsync($"{file}, {kind}, its FilePass moved, without a password", moved, next.Offset - record.Length + 4 + next.Length, false, null);

			// Dropped: the ciphertext read as the plain records it isn't, which ends as a read or as damage
			// (ContainerFuzz.OutcomeAsync lets no other exception through).
			var dropped = Remove(encrypted, filePass.Offset, record.Length);
			await ContainerFuzz.WithinTheLimitAsync($"{file}, {kind}, its FilePass dropped", () => ContainerFuzz.OutcomeAsync(Container(dropped), ContainerFuzz.Options(Password), false));
		}

		// Random placements: up to three more WriteProtects or FilePasses, the FilePass dropped or not, among the globals'
		// first records.
		var stream = encryptor.EncryptWorkbook(await XlsBook.WorkbookStreamAsync(Plain.Value[0]), Password);
		var filePassRecord = stream.AsSpan(XlsWorkbooks.Records(stream)[1].Offset, 4 + XlsWorkbooks.Records(stream)[1].Length).ToArray();
		var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);
		for (var seed = FirstSeed; seed < FirstSeed + Inputs; seed++)
		{
			var random = new Random((seed * 31) + Array.IndexOf(EncryptedDifferentialTests.XlsKinds, kind));
			var placed = stream;
			var steps = new List<string>();
			if (random.Next(3) == 0)
			{
				placed = Remove(placed, XlsWorkbooks.Records(placed)[1].Offset, filePassRecord.Length);
				steps.Add("the FilePass dropped");
			}

			for (var n = random.Next(4); n > 0; n--)
			{
				var records = XlsWorkbooks.Records(placed);
				var at = records[random.Next(1, Math.Min(6, records.Count))].Offset;
				var inserted = random.Next(3) == 0 ? filePassRecord : XlsBook.Record(Biff8Type.WriteProtect);
				placed = Insert(placed, at, inserted);
				steps.Add($"a {(inserted.Length == 4 ? "WriteProtect" : "FilePass")} at {at}");
			}

			var outcome = await ContainerFuzz.WithinTheLimitAsync($"seed {seed} ({kind}), {string.Join(", ", steps)}", () => ContainerFuzz.OutcomeAsync(Container(placed), ContainerFuzz.Options(Password), seed % 2 == 1));
			WriterFuzz.Count(outcomes, outcome.Category);
		}

		output.WriteLine($"{kind}'s placements: {string.Join(", ", outcomes.Select(p => $"{p.Key}: {p.Value}"))}");
	}

	[Theory]
	[MemberData(nameof(Kinds))]
	public async Task EndsAStreamCutAtEachBlocksBoundaryAsThePlainStreamCutThere(string kind)
	{
		// RC4's key changes every 1,024 bytes of the stream: a cut there leaves the last block whole, and a cut one byte on
		// starts the next. The plain stream cut at the same record's byte ends the same way, its offsets the FilePass's
		// bytes short.
		var encryptor = EncryptedDifferentialTests.Encryptor(kind);
		var cuts = 0;
		foreach (var file in Plain.Value)
		{
			var plain = await XlsBook.WorkbookStreamAsync(file);
			var encrypted = encryptor.EncryptWorkbook(plain, Password);
			var filePass = XlsWorkbooks.Records(encrypted)[1];
			var length = 4 + filePass.Length;
			for (var block = 1; block * 1024 < encrypted.Length; block++)
			{
				foreach (var cut in new[] { block * 1024, (block * 1024) + 1 })
				{
					var async = (block + cut) % 2 == 0;
					var expected = await ContainerFuzz.OutcomeAsync(Container(plain.AsSpan(0, cut - length).ToArray()), ContainerFuzz.Options(null), async);
					await AssertEndsAsAsync($"{file}, {kind}, cut to {cut} bytes", encrypted.AsSpan(0, cut).ToArray(), expected.Text, filePass.Offset, length, async);
					cuts++;
				}
			}
		}

		Assert.True(cuts > 100, $"{cuts} cuts");
	}

	[Theory]
	[InlineData("binary RC4", false)]
	[InlineData("40 bits", true)]
	[InlineData("56 bits", false)]
	[InlineData("128 bits", true)]
	public async Task EndsRandomRecordSequencesEncryptedAsTheirPlainTwins(string kind, bool async)
	{
		// Step 13's sequences of a sheet's records, fields at and past their bounds, in a workbook with shared strings: each
		// encrypted, read with its password, as its plain twin reads, error for error.
		var encryptor = EncryptedDifferentialTests.Encryptor(kind);
		var first = FirstSeed;
		var globals = XlsGlobals.Of("Data") with { Strings = XlsBook.SharedStrings(SstString.Of("a", "bb", "ccc", "", "eeeee")) };
		var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);
		for (var seed = first; seed < first + Inputs; seed++)
		{
			var random = new Random(seed);
			var records = Enumerable.Range(0, random.Next(1, 40)).Select(_ => RandomRecord(random)).ToArray();
			var sheet = random.Next(4) == 0 ? XlsBook.Substream(XlsBook.Worksheet, records) : XlsBook.Substream(XlsBook.Worksheet, [.. records, XlsBook.Record(Biff8Type.Window2, new byte[18])]);
			var plain = XlsBook.Stream(globals, sheet);
			var encrypted = encryptor.EncryptWorkbook(plain, Password);
			var filePass = XlsWorkbooks.Records(encrypted)[1];
			var expected = await ContainerFuzz.OutcomeAsync(Container(plain), ContainerFuzz.Options(null), async);
			await AssertEndsAsAsync($"seed {seed} ({kind})", encrypted, expected.Text, filePass.Offset, 4 + filePass.Length, async);
			WriterFuzz.Count(outcomes, expected.Category);
		}

		output.WriteLine($"{kind}: {string.Join(", ", outcomes.Select(p => $"{p.Key}: {p.Value}"))}");
	}

	[Theory]
	[MemberData(nameof(Producers))]
	public async Task ReadsOrRefusesEachProducersFilePassMutated(string file)
	{
		// The FilePass's fields at their edges, its bytes flipped, its size claimed shorter or longer: each a read, the wrong
		// password, an encryption refused by name, or damage, with the file's own password.
		var stream = await XlsWorkbooks.ReadAsync(file, false);
		var password = CsvHelper.Excel.Corpus.Encrypted.Find(file)!.Password;
		var filePass = XlsWorkbooks.Records(stream).First(r => r.Type == XlsWorkbooks.FilePass);
		var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);
		for (var seed = FirstSeed; seed < FirstSeed + Inputs; seed++)
		{
			var random = new Random((seed * 7919) + file.Length);
			var mutated = (byte[])stream.Clone();
			string step;
			switch (random.Next(3))
			{
				case 0:
					var at = filePass.BodyOffset + (2 * random.Next(filePass.Length / 2));
					var value = new uint[] { 0, 1, 2, 3, 4, 5, 0x0C, 0x24, 0x6801, 0x8004, 40, 56, 128, 129, 0xFFFF, 0x7FFFFFFF, 0xFFFFFFFF }[random.Next(17)];
					var wide = at + 4 <= filePass.BodyOffset + filePass.Length && random.Next(2) == 0;
					if (wide)
					{
						BinaryPrimitives.WriteUInt32LittleEndian(mutated.AsSpan(at), value);
					}
					else
					{
						BinaryPrimitives.WriteUInt16LittleEndian(mutated.AsSpan(at), (ushort)value);
					}

					step = $"{(wide ? 4 : 2)} bytes at {at - filePass.BodyOffset} of the body {value}";

					break;
				case 1:
					var count = random.Next(1, 4);
					for (var k = 0; k < count; k++)
					{
						mutated[filePass.BodyOffset + random.Next(filePass.Length)] ^= (byte)random.Next(1, 256);
					}

					step = $"{count} bytes of the body flipped";

					break;
				default:
					var size = new[] { 0, 1, 2, 6, 54, filePass.Length - 1, filePass.Length + 1, filePass.Length + 4, 0xFFFF }[random.Next(9)];
					BinaryPrimitives.WriteUInt16LittleEndian(mutated.AsSpan(filePass.Offset + 2), (ushort)size);
					step = $"its size {size}";

					break;
			}

			var outcome = await ContainerFuzz.WithinTheLimitAsync($"{file}, seed {seed}, {step}", () => ContainerFuzz.OutcomeAsync(Container(mutated), ContainerFuzz.Options(password), seed % 2 == 1));
			WriterFuzz.Count(outcomes, outcome.Category);
		}

		output.WriteLine($"{file}: {string.Join(", ", outcomes.Select(p => $"{p.Key}: {p.Value}"))}");
	}

	/// <summary>Checks that an encrypted stream, read with its password, ends as its plain stream ends, offsets aside, within the time limit.</summary>
	/// <param name="what">The input, for messages.</param>
	/// <param name="encrypted">The encrypted <c>Workbook</c> stream.</param>
	/// <param name="expected">The plain stream's outcome (<see cref="FuzzOutcome.Text"/>).</param>
	/// <param name="at">Where the <c>FilePass</c> record starts.</param>
	/// <param name="length">The <c>FilePass</c> record's bytes.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>A task that completes when it is checked.</returns>
	private static async Task AssertEndsAsAsync(string what, byte[] encrypted, string expected, int at, int length, bool async)
	{
		var outcome = await ContainerFuzz.WithinTheLimitAsync(what, () => ContainerFuzz.OutcomeAsync(Container(encrypted), ContainerFuzz.Options(Password), async));
		var text = ContainerFuzz.WithoutFilePass(outcome.Text, at, length);
		Assert.True(expected == text, $"{what}: ended otherwise than its plain stream:\nplain:     {expected}\nencrypted: {text}");
	}

	/// <summary>Checks that a stream ends at its open as the records' damage at a misplaced <c>FilePass</c>, within the time limit.</summary>
	/// <param name="what">The input, for messages.</param>
	/// <param name="stream">The <c>Workbook</c> stream.</param>
	/// <param name="at">Where the misplaced <c>FilePass</c> starts.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="password">The password the open is given: the stream's, by default, or <see langword="null"/>.</param>
	/// <returns>A task that completes when it is checked.</returns>
	private static async Task AssertRefusedAsync(string what, byte[] stream, int at, bool async, string? password = Password)
	{
		var outcome = await ContainerFuzz.WithinTheLimitAsync(what, () => ContainerFuzz.OutcomeAsync(Container(stream), ContainerFuzz.Options(password), async));
		Assert.True(
			outcome.Text == $"the open threw InvalidDataException: The records of the Workbook stream can't be read at byte {at}: {Misplaced}",
			$"{what}: {outcome.Text}");
	}

	/// <summary>A compound file of a <c>Workbook</c> stream alone, in the default layout, so that plain and encrypted streams sit alike.</summary>
	/// <param name="stream">The stream.</param>
	/// <returns>The file's bytes.</returns>
	private static byte[] Container(byte[] stream) => new TestCompoundFile().Add("Workbook", stream).ToArray();

	/// <summary>Bytes inserted into a stream, nothing else moved.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="at">Where.</param>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The new stream.</returns>
	private static byte[] Insert(byte[] stream, int at, byte[] bytes) => [.. stream.Take(at), .. bytes, .. stream.Skip(at)];

	/// <summary>Bytes taken out of a stream, nothing else moved.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="at">Where.</param>
	/// <param name="count">How many.</param>
	/// <returns>The new stream.</returns>
	private static byte[] Remove(byte[] stream, int at, int count) => [.. stream.Take(at), .. stream.Skip(at + count)];

	/// <summary>
	/// A random record of those a sheet has, its fields at, inside and past their bounds: step 13's
	/// (<see cref="XlsSheetSecurityTests"/>), made again here so that step 18p shares no file with step 15.
	/// </summary>
	/// <param name="random">The random numbers.</param>
	/// <returns>The record.</returns>
	private static byte[] RandomRecord(Random random)
	{
		var row = random.Next(5) == 0 ? random.Next(65_536) : random.Next(6);
		var column = random.Next(6) == 0 ? random.Next(250, 300) : random.Next(6);

		return random.Next(20) switch
		{
			0 => XlsBook.Record(Biff8Type.Row, XlsSheets.Row(row, height: random.Next(3) == 0 ? 0 : 300, hidden: random.Next(3) == 0)),
			1 => XlsBook.Record(Biff8Type.Rk, XlsSheets.RkCell(row, column, (uint)random.Next())),
			2 => XlsBook.Record(Biff8Type.Number, XlsSheets.NumberCell(row, column, BitConverter.Int64BitsToDouble(((long)random.Next() << 32) | (uint)random.Next()))),
			3 => XlsBook.Record(Biff8Type.LabelSst, XlsSheets.SharedCell(row, column, random.Next(5))),
			4 => XlsBook.Record(Biff8Type.Label, XlsSheets.LabelCell(row, column, new string('l', random.Next(20)), utf16: random.Next(2) == 0)),
			5 => XlsBook.Record(Biff8Type.BoolErr, XlsSheets.BoolErrCell(row, column, (byte)random.Next(0x30), random.Next(2) == 0)),
			6 => XlsBook.Record(Biff8Type.Blank, XlsSheets.Cell(row, column, 0)),
			7 => XlsBook.Record(Biff8Type.MultipleRk, XlsSheets.MultipleRk(row, column, [.. Enumerable.Range(0, random.Next(1, 5)).Select(_ => (0, (uint)random.Next()))])),
			8 => XlsBook.Record(Biff8Type.MultipleBlank, XlsSheets.MultipleBlank(row, column, [.. Enumerable.Range(0, random.Next(1, 5)).Select(_ => 0)])),
			9 => XlsBook.Record(Biff8Type.Formula, XlsSheets.FormulaCell(row, column, random.Next(2) == 0 ? XlsSheets.FormulaNumber(random.NextDouble()) : XlsSheets.FormulaValue(random.Next(5), (byte)random.Next(0x30)))),
			10 => XlsBook.Record(Biff8Type.String, XlsBook.UnicodeString(new string('s', random.Next(10)))),
			11 => XlsBook.Record(Biff8Type.ColumnInfo, XlsSheets.ColumnInfo(column, column + random.Next(-1, 300), random.Next(3) == 0 ? 0 : 2000, random.Next(2) == 0)),
			12 => XlsBook.Record(Biff8Type.Dimensions, XlsSheets.Dimensions(row, row + random.Next(5), column, column + random.Next(5))),
			13 => XlsBook.Record(Biff8Type.DefaultRowHeight, XlsSheets.DefaultRowHeight(random.Next(2) == 0)),
			14 => XlsBook.Record(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Chart)),
			15 => XlsBook.Record(Biff8Type.EndOfFile),
			16 => XlsBook.Record(Biff8Type.Continue, new byte[random.Next(10)]),
			17 => XlsBook.Record(Biff8Type.MergeCells, XlsSheets.MergeCells($"A{row + 1}:B{row + 2}")),
			18 => XlsBook.Record(Biff8Type.DefaultWidth, UInt16(random.Next(2))),
			_ => XlsBook.Record(random.Next(0x1000), [.. Enumerable.Range(0, random.Next(20)).Select(_ => (byte)random.Next(256))]),
		};
	}
}
