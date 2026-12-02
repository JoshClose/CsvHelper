using System.Diagnostics;
using System.IO.Compression;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// The <c>.xlsb</c> workbook's loaders against hostile parts (Phase 10's "Limits", step 10): nothing allocated from a count
/// or a size a record claims, blocks of records nested a hundred thousand deep counted without a stack, a hundred thousand
/// sheets and names opened in seconds (step 18x, as <see cref="XlsSecurityTests"/> has the <c>.xls</c>'s) and in time that
/// grows as their count (step 18x's review, R1), and every cut and
/// every flipped byte of Excel's parts ending as a read or an <see cref="InvalidDataException"/>, sync and async. The cuts
/// and flips run with the records' window at its size and at 8 bytes, so that Excel's small parts refill, compact and grow
/// as large ones do; each input has a time limit, so that a loop ends the test with the input that made it. The tests run
/// alone (<see cref="TimedCollection"/>), so that the limit measures the input, and the allocation the test.
/// </summary>
[Collection(TimedCollection.Name)]
public class XlsbSecurityTests
{
	/// <summary>A records' window small enough that every part of Excel's refills many times.</summary>
	private const int SmallWindow = 8;

	/// <summary>The sheets and names of the scale tests' largest workbook.</summary>
	private const int ScaleCount = 100_000;

	/// <summary>
	/// The most the open's time may grow from an eighth of the sheets and names to all of them: 20 on .NET, without the
	/// collections' pauses; 40 on .NET Framework, with them.
	/// </summary>
#if NET
	private const double MostGrowth = 20;
#else
	private const double MostGrowth = 40;
#endif

	/// <summary>How long one input may take: a load of three small parts takes milliseconds.</summary>
	private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5);

	/// <summary>Each sheet's kind in <c>binary.xlsb</c>, by its relationship id's order.</summary>
	private static readonly string[] BinaryKinds = ["worksheet", "chartsheet", "worksheet", "worksheet", "worksheet", "worksheet", "worksheet"];

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FailsAWorkbookPartOfClaimsWithoutAllocatingFromThem(bool async)
	{
		var sheet = BiffBuilder.BundleSheet(0, "rId1", "Data");
		var claims = new (string Name, byte[] Record)[]
		{
			("a name's tokens", RecordOf(Biff12Type.Name, BiffBuilder.Concat(BiffBuilder.UInt32(0), [0], BiffBuilder.UInt32(uint.MaxValue), BiffBuilder.WideString("A"), BiffBuilder.Int32(int.MaxValue)))),
			("a name's extra data", RecordOf(Biff12Type.Name, BiffBuilder.Concat(BiffBuilder.UInt32(0), [0], BiffBuilder.UInt32(uint.MaxValue), BiffBuilder.WideString("A"), BiffBuilder.Int32(0), BiffBuilder.UInt32(uint.MaxValue)))),
			("a name's name", RecordOf(Biff12Type.Name, BiffBuilder.Concat(BiffBuilder.UInt32(0), [0], BiffBuilder.UInt32(uint.MaxValue), BiffBuilder.Int32(int.MaxValue)))),
			("extern sheets", RecordOf(Biff12Type.ExternSheet, BiffBuilder.Int32(int.MaxValue))),
			("a sheet's name", RecordOf(Biff12Type.BundleSheet, BiffBuilder.Concat(BiffBuilder.UInt32(0), BiffBuilder.Int32(1), BiffBuilder.WideString("rId1"), BiffBuilder.UInt32(uint.MaxValue)))),
			("a record read", BiffBuilder.Concat([Biff12Type.Name], [0xFF, 0xFF, 0xFF, 0x7F], new byte[100])),
			("a record skipped", BiffBuilder.Concat([0x81, 0x7F], [0xFF, 0xFF, 0xFF, 0xFF], new byte[100])),
		};
		foreach (var (name, record) in claims)
		{
			var workbook = new BiffBuilder().Record(Biff12Type.BeginBook).Record(Biff12Type.BundleSheet, sheet).Raw(record).Record(Biff12Type.EndBook).ToArray();
			var bytes = Zip(XlsbPackage.Create(workbook, null, null, "worksheet"));
			var before = Allocated();
			var e = await Record.ExceptionAsync(() => XlsbPackage.OpenAsync(new MemoryStream(bytes), async));
			var allocated = Allocated() - before;

			Assert.True(e is InvalidDataException, $"{name}: {e}");
#if NET
			// The zip's directory and inflater, the window, a few lists and the exception, whatever the record claims.
			Assert.True(allocated < 512 * 1024, $"{name}: {allocated} bytes");
#endif
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsClaimedCountsAsHintsWithoutAllocatingFromThem(bool async)
	{
		// Counts the loaders don't size anything by, or cap by the part's size.
		var strings = new BiffBuilder().Record(Biff12Type.BeginStrings, BiffBuilder.BeginStrings(int.MaxValue, int.MaxValue)).Record(Biff12Type.SharedString, BiffBuilder.StringItem("a")).ToArray();
		var styles = new BiffBuilder().Record(Biff12Type.BeginStyleSheet).Record(Biff12Type.BeginCellFormats, BiffBuilder.Int32(int.MaxValue)).Record(Biff12Type.CellFormat, BiffBuilder.CellFormat(14)).ToArray();
		var workbook = XlsbPackage.Workbook([BiffBuilder.BundleSheet(0, "rId1", "Data")]);
		using var source = await XlsbPackage.OpenAsync(XlsbPackage.Create(workbook, styles, strings, "worksheet"), async);

		var before = Allocated();
		var table = await Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None));
		var cells = await Packages.Run(async, a => source.LoadStylesAsync(Packages.Limits, a, CancellationToken.None));
		var allocated = Allocated() - before;

		Assert.Equal(["a"], Packages.Strings(table));
		Assert.Equal(1, cells.Count);
#if NET
		Assert.True(allocated < 512 * 1024, $"{allocated} bytes");
#endif
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CountsBlocksNestedAHundredThousandDeep(bool async)
	{
		const int Depth = 100_000;
		var nested = new BiffBuilder().Record(Biff12Type.BeginBook);
		for (var i = 0; i < Depth; i++)
		{
			nested.Record(i % 2 == 0 ? Biff12Type.AlternateBegin : Biff12Type.FutureBegin);
		}

		nested.Record(Biff12Type.BundleSheet, BiffBuilder.BundleSheet(0, "rId1", "Hidden"));
		for (var i = 0; i < Depth; i++)
		{
			nested.Record(i % 2 == 0 ? Biff12Type.FutureEnd : Biff12Type.AlternateEnd);
		}

		var closed = nested.Record(Biff12Type.BundleSheet, BiffBuilder.BundleSheet(0, "rId1", "Data")).Record(Biff12Type.EndBook).ToArray();
		using (var source = await XlsbPackage.OpenAsync(XlsbPackage.Create(closed, null, null, "worksheet"), async))
		{
			Assert.Equal(["Data"], source.Sheets.Select(s => s.Name));
		}

		// Left open: the part ends inside the outermost, named by its offset.
		var open = closed.AsSpan(0, 3 + (2 * Depth)).ToArray();
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => XlsbPackage.OpenAsync(XlsbPackage.Create(open, null, null, "worksheet"), async));
		Assert.Equal("The records of xl/workbook.bin can't be read at byte 3: the part ends inside the block of records that begins there.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task OpensAHundredThousandSheetsAndNamesInSeconds(bool async)
	{
		// Step 18x, as the .xls has it (XlsSecurityTests): 100,000 worksheets, each with its relationship and its part, and
		// 100,000 names, each a sheet's and each rendered through the formula decompiler at the open, a 3-D reference to the
		// first sheet. Finding a name's sheet, a sheet's relationship or a name's text by searching the others would make the
		// open quadratic (Phase 3's quadratic of names by sheets), 10^10 steps here. A ceiling only: a cheap quadratic passes
		// it, which OpensSheetsAndNamesInTimeThatGrowsAsTheirCount catches.
		var package = ScalePackage(ScaleCount);
		var open = Task.Run(() => XlsbPackage.OpenAsync(new MemoryStream(package, false), async));
		Assert.True(await Task.WhenAny(open, Task.Delay(TimeSpan.FromSeconds(60))) == open, "The open took more than a minute.");

		using var source = await open;
		Assert.Equal(ScaleCount, source.Sheets.Count);
		Assert.Equal(ScaleCount, source.DefinedNames.Count);
		Assert.Equal("S99999 N99999 S0!$A$1", $"{source.Sheets[ScaleCount - 1].Name} {source.DefinedNames[ScaleCount - 1].Name} {source.DefinedNames[ScaleCount - 1].Text}");
	}

	[Fact]
	public async Task OpensSheetsAndNamesInTimeThatGrowsAsTheirCount()
	{
		// The review's R1: the scale test's workbook at 12,500 and at 100,000 sheets and names, each open the least of three
		// after a full collection, the small one opened once before to warm up, the collections' pauses during an open taken
		// out of its time on .NET: linear time grows about 9 times here, a search of the sheets for each name (5 x 10^9 steps
		// at 100,000, some 8 s, under the scale test's minute) some 60 times. The 100,000's open allocates 293 MB and spends
		// more than half its time in collections, which grow faster than the open (a ratio of 20 here with them in); on .NET
		// Framework, which doesn't count them, the bound is 40. The bound of 20 is over twice linear's, for a host whose large
		// opens run slow against the small ones, seconds apart, alone in TimedCollection; the machine's speed cancels in the
		// ratio. One mode: the open is the same.
		var small = ScalePackage(ScaleCount / 8);
		var large = ScalePackage(ScaleCount);
		await OpenTimeAsync(small);
		var few = TimeSpan.MaxValue;
		var many = TimeSpan.MaxValue;
		for (var i = 0; i < 3; i++)
		{
			few = Min(few, await OpenTimeAsync(small));
			many = Min(many, await OpenTimeAsync(large));
		}

		var ratio = many.TotalMilliseconds / Math.Max(few.TotalMilliseconds, 0.001);
		Assert.True(ratio < MostGrowth, $"The open grows faster than the sheets and names: {few.TotalMilliseconds:N0} ms at {ScaleCount / 8:N0}, {many.TotalMilliseconds:N0} ms at {ScaleCount:N0}, {ratio:N1} times.");

		static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
	}

	[Theory]
	[InlineData(false, Biff12Records.DefaultSize)]
	[InlineData(true, Biff12Records.DefaultSize)]
	[InlineData(false, SmallWindow)]
	[InlineData(true, SmallWindow)]
	public async Task EndsEveryCutOfExcelsPartsAsAReadOrDamage(bool async, int windowSize)
	{
		var parts = Parts("excel/binary.xlsb");
		var workbook = parts["xl/workbook.bin"];
		var styles = parts["xl/styles.bin"];
		var strings = parts["xl/sharedStrings.bin"];

		// The workbook part at every length; the styles at every length; the strings at every length to 1 KB, then in steps.
		var reads = 0;
		for (var length = 0; length <= workbook.Length; length++)
		{
			reads += await ReadsAsync($"workbook.bin cut to {length}", workbook.AsSpan(0, length).ToArray(), styles, strings, async, windowSize) ? 1 : 0;
		}

		Assert.True(reads > 0 && reads < 10, $"{reads} reads");
		for (var length = 0; length <= styles.Length; length++)
		{
			await ReadsAsync($"styles.bin cut to {length}", workbook, styles.AsSpan(0, length).ToArray(), strings, async, windowSize);
		}

		for (var length = 0; length <= strings.Length; length += length < 1024 ? 1 : 397)
		{
			await ReadsAsync($"sharedStrings.bin cut to {length}", workbook, styles, strings.AsSpan(0, length).ToArray(), async, windowSize);
		}
	}

	[Theory]
	[InlineData(false, Biff12Records.DefaultSize)]
	[InlineData(true, Biff12Records.DefaultSize)]
	[InlineData(false, SmallWindow)]
	[InlineData(true, SmallWindow)]
	public async Task EndsEveryFlippedByteOfExcelsPartsAsAReadOrDamage(bool async, int windowSize)
	{
		var parts = Parts("excel/messy.xlsb");
		var workbook = parts["xl/workbook.bin"];
		var styles = parts["xl/styles.bin"];
		var strings = parts["xl/sharedStrings.bin"];
		var random = new Random(1130);
		foreach (var flip in new byte[] { 0xFF, 0x80, 0x01 })
		{
			for (var i = 0; i < workbook.Length; i++)
			{
				await ReadsAsync($"workbook.bin's byte {i} ^ {flip}", Flipped(workbook, i, flip), styles, strings, async, windowSize);
			}

			for (var i = 0; i < styles.Length; i++)
			{
				await ReadsAsync($"styles.bin's byte {i} ^ {flip}", workbook, Flipped(styles, i, flip), strings, async, windowSize);
			}

			for (var i = 0; i < strings.Length; i++)
			{
				await ReadsAsync($"sharedStrings.bin's byte {i} ^ {flip}", workbook, styles, Flipped(strings, i, flip), async, windowSize);
			}
		}

		// Random bytes in place of a record's.
		for (var n = 0; n < 300; n++)
		{
			var bytes = (byte[])workbook.Clone();
			for (var k = 0; k < 4; k++)
			{
				bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
			}

			await ReadsAsync($"workbook.bin rewritten {n}", bytes, styles, strings, async, windowSize);
		}
	}

	/// <summary>A record: its header for its body's length, then the body.</summary>
	/// <param name="type">The type.</param>
	/// <param name="body">The body.</param>
	/// <returns>The record.</returns>
	private static byte[] RecordOf(int type, byte[] body) => new BiffBuilder().Record(type, body).ToArray();

	/// <summary>
	/// Opens a package of <c>binary.xlsb</c>'s sheets with the parts given, and loads its styles and strings, within the time
	/// limit: it must read, or throw <see cref="InvalidDataException"/>.
	/// </summary>
	/// <param name="input">What the input is, for a failure.</param>
	/// <param name="workbook">The workbook part.</param>
	/// <param name="styles">The styles part.</param>
	/// <param name="strings">The shared strings part.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="windowSize">The size the records' windows start at.</param>
	/// <returns>Whether it all read.</returns>
	private static async Task<bool> ReadsAsync(string input, byte[] workbook, byte[] styles, byte[] strings, bool async, int windowSize)
	{
		var run = Task.Run(() => LoadAsync(workbook, styles, strings, async, windowSize));
		using (var stop = new CancellationTokenSource())
		{
			var finished = await Task.WhenAny(run, Task.Delay(TimeLimit, stop.Token));
			stop.Cancel();
			Assert.True(finished == run, $"{input}: still running after {TimeLimit.TotalSeconds} s");
		}

		try
		{
			return await run;
		}
		catch (Exception e)
		{
			throw new Xunit.Sdk.XunitException($"{input}: {e.GetType().FullName}: {e.Message}", e);
		}
	}

	/// <summary>Loads a package of <c>binary.xlsb</c>'s sheets with the parts given: its workbook part, styles and strings.</summary>
	/// <param name="workbook">The workbook part.</param>
	/// <param name="styles">The styles part.</param>
	/// <param name="strings">The shared strings part.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="windowSize">The size the records' windows start at.</param>
	/// <returns>Whether it all read; <see langword="false"/> when it threw <see cref="InvalidDataException"/>.</returns>
	private static async Task<bool> LoadAsync(byte[] workbook, byte[] styles, byte[] strings, bool async, int windowSize)
	{
		try
		{
			using var source = await XlsbPackage.OpenAsync(XlsbPackage.Create(workbook, styles, strings, BinaryKinds), async, null, windowSize);
			await Packages.Run(async, a => source.LoadStylesAsync(Packages.Limits, a, CancellationToken.None));
			await Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None));

			return true;
		}
		catch (InvalidDataException)
		{
			return false;
		}
	}

	/// <summary>Bytes with one of them XORed.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <param name="index">The byte's index.</param>
	/// <param name="flip">The bits to flip.</param>
	/// <returns>A copy, flipped.</returns>
	private static byte[] Flipped(byte[] bytes, int index, byte flip)
	{
		var copy = (byte[])bytes.Clone();
		copy[index] ^= flip;

		return copy;
	}

	/// <summary>The binary parts of a corpus <c>.xlsb</c>, by name.</summary>
	/// <param name="file">The file.</param>
	/// <returns>Each <c>.bin</c> part's bytes.</returns>
	private static Dictionary<string, byte[]> Parts(string file)
	{
		using var zip = new ZipArchive(File.OpenRead(CorpusFiles.PathOf(file)), ZipArchiveMode.Read);
		var parts = new Dictionary<string, byte[]>();
		foreach (var entry in zip.Entries.Where(e => e.FullName.EndsWith(".bin", StringComparison.Ordinal)))
		{
			using var stream = entry.Open();
			using var copy = new MemoryStream();
			stream.CopyTo(copy);
			parts[entry.FullName] = copy.ToArray();
		}

		return parts;
	}

	/// <summary>
	/// The scale tests' workbook: worksheets, each with its relationship and its empty part, and as many names, each a
	/// sheet's, a 3-D reference to the first sheet.
	/// </summary>
	/// <param name="count">The sheets and names.</param>
	/// <returns>The package's bytes.</returns>
	private static byte[] ScalePackage(int count)
	{
		var reference = BiffBuilder.Ref3d(0, 0, BiffBuilder.ColumnWord(0));
		var names = Enumerable.Range(0, count).Select(i => BiffBuilder.Name(0, (uint)i, "N" + i, reference));
		var workbook = XlsbPackage.Workbook(Enumerable.Range(0, count).Select(i => BiffBuilder.BundleSheet(0, $"rId{i + 1}", "S" + i)), [(0, 0, 0)], names);
		var relationships = string.Concat(Enumerable.Range(1, count).Select(i => $"<Relationship Id=\"rId{i}\" Type=\"{TestPackage.RelationshipType("worksheet")}\" Target=\"worksheets/sheet{i}.bin\"/>"));
		var start = Zip(XlsbPackage.Create(workbook, null, null).Set("xl/_rels/workbook.bin.rels", $"{TestPackage.Declaration}<Relationships xmlns=\"{TestPackage.PackageRelationshipsNamespace}\">{relationships}</Relationships>"));

		// Each sheet's part, added to the zip directly: TestPackage.Set looks for an entry of the same name first.
		using var zip = new MemoryStream();
		zip.Write(start, 0, start.Length);
		using (var archive = new ZipArchive(zip, ZipArchiveMode.Update, true))
		{
			for (var i = 1; i <= count; i++)
			{
				archive.CreateEntry($"xl/worksheets/sheet{i}.bin", CompressionLevel.NoCompression);
			}
		}

		return zip.ToArray();
	}

	/// <summary>Opens a package synchronously after a full collection, and checks its sheets.</summary>
	/// <param name="package">The package's bytes.</param>
	/// <returns>The time the open took, its disposal left out, and on .NET the collections' pauses during it.</returns>
	private static async Task<TimeSpan> OpenTimeAsync(byte[] package)
	{
		GC.Collect();
		GC.WaitForPendingFinalizers();
		GC.Collect();
#if NET
		var paused = GC.GetTotalPauseDuration();
#endif
		var timer = Stopwatch.StartNew();
		using var source = await XlsbPackage.OpenAsync(new MemoryStream(package, false), false);
		var elapsed = timer.Elapsed;
#if NET
		elapsed -= GC.GetTotalPauseDuration() - paused;
#endif
		Assert.Equal(source.DefinedNames.Count, source.Sheets.Count);

		return elapsed;
	}

	/// <summary>A package's zip bytes.</summary>
	/// <param name="package">The package.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Zip(TestPackage package)
	{
		using var stream = package.ToStream();
		using var copy = new MemoryStream();
		stream.CopyTo(copy);

		return copy.ToArray();
	}

	/// <summary>The bytes this thread has allocated: 0 where the count isn't available (.NET Framework).</summary>
	/// <returns>The bytes.</returns>
	private static long Allocated()
	{
#if NET
		return GC.GetAllocatedBytesForCurrentThread();
#else
		return 0;
#endif
	}
}
