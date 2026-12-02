using System.Text.RegularExpressions;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Sheet;
using CsvHelper.Excel.Tests.Xls;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;
using static CsvHelper.Excel.Tests.Xls.XlsSheetScannerTests;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// An <c>.xls</c>'s sheets and merged ranges against hostile input (Phase 10's "Limits", step 13): records claiming counts
/// and sizes, which nothing is allocated from; substreams nested a hundred thousand deep; a shared string of 32,767
/// characters a hundred thousand times, which stops at the workbook's budget, a formula's string in 30,000 <c>Continue</c>s,
/// and a million merged ranges, which stop at
/// <see cref="ExcelReaderOptions.MaxPartSize"/>; rows and columns past the grid and records in any order, in random record
/// sequences; every cut of Excel's sheets, each exactly the read or the damage it must be; every flipped byte; and a read's
/// allocation, the same whatever its rows. Each ends as a read, a
/// <see cref="CsvFormatException"/> naming the cell, row or sheet with the stream and byte, an
/// <see cref="InvalidDataException"/> naming the stream and byte, or a limit, never another exception, each input within
/// a time limit, sync and async, at the records' window's size and at its smallest. The tests run alone
/// (<see cref="TimedCollection"/>).
/// </summary>
[Collection(TimedCollection.Name)]
public class XlsSheetSecurityTests
{
	/// <summary>How long one input may take: a read of a small sheet takes milliseconds.</summary>
	private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5);

	/// <summary>How long a read of a hundred thousand records may take.</summary>
	private static readonly TimeSpan LongTimeLimit = TimeSpan.FromSeconds(10);

	/// <summary>A sheet's error: the cell, row or sheet, the byte and the stream.</summary>
	private static readonly Regex SheetError = new(@"^(Sheet Data|Row Data!\d+:\d+|Cell Data![A-Z]+\d+) can't be read at byte \d+ of the Workbook stream: .+\.$", RegexOptions.Singleline);

	/// <summary>The stream's error, or a window's limit: the stream and the byte.</summary>
	private static readonly Regex StreamError = new(@"^The records of the Workbook stream can't be read at byte \d+: .+\.$", RegexOptions.Singleline);

	/// <summary>A limit without a byte: the merged ranges', or the workbook's uncompressed size.</summary>
	private static readonly Regex LimitError = new(
		@"^(The merged cells of the Workbook stream take more than ExcelReaderOptions\.MaxPartSize|Reading the Workbook stream takes the workbook past ExcelReaderOptions\.MaxUncompressedSize) \(\d+ bytes",
		RegexOptions.Singleline);

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FailsRecordsOfClaimsWithoutAllocatingFromThem(bool async)
	{
		// Each inside a row (its record at byte 54, after a Row and a cell) and before the rows (at byte 20), with what it
		// ends as there: a count past its record's bytes, which nothing is allocated from, or a claim the reader never uses.
		const string Stream = "of the Workbook stream";
		var claims = new (string Name, byte[] Record, string InRow, string BeforeRows)[]
		{
			(
				"a label's count", Rec(Biff8Type.Label, Concat(XlsSheets.Cell(0, 1, 0), UInt16(0xFFFF), [1], new byte[6])),
				$"Cell Data!B1 can't be read at byte 54 {Stream}: its value has 65535 characters, more than the 32767 a cell can have.",
				$"Cell Data!B1 can't be read at byte 20 {Stream}: its value has 65535 characters, more than the 32767 a cell can have."
			),
			// An RString's runs aren't read (decision 32): its claim reads.
			("a rich string's runs", Rec(Biff8Type.RichString, Concat(XlsSheets.Cell(0, 1, 0), XlsBook.UnicodeString("a"), UInt16(0xFFFF))), "1: number:0 | a", "1: () | a"),
			(
				// Under SkipHiddenColumns the DxGCol look reads to the EOF before the rows, and meets it there: the sheet's.
				"a record past the stream's end", Concat(UInt16(Biff8Type.Number), UInt16(0xFFFF), new byte[100]),
				$"Sheet Data can't be read at byte 54 {Stream}: the stream ends inside a record of type 0x0203: it has 126 of its 65535 bytes.",
				$"Sheet Data can't be read at byte 20 {Stream}: the stream ends inside a record of type 0x0203: it has 104 of its 65535 bytes."
			),
			(
				"a label of 65,535 bytes", Rec(Biff8Type.Label, Concat(XlsSheets.Cell(0, 1, 0), UInt16(0x7FFF), [1], new byte[0xFFFF - 9])),
				$"Cell Data!B1 can't be read at byte 54 {Stream}: a Label's value needs 65534 bytes, and the record has 65526 left.",
				$"Cell Data!B1 can't be read at byte 20 {Stream}: a Label's value needs 65534 bytes, and the record has 65526 left."
			),
			(
				"a MulRk's columns", Rec(Biff8Type.MultipleRk, Concat(UInt16(0), UInt16(0), new byte[6], UInt16(0xFFFF))),
				$"Row Data!1:1 can't be read at byte 54 {Stream}: its MulRk has 6 bytes of cells, which are not 6 each for its columns 0 to 65535.",
				$"Row Data!1:1 can't be read at byte 20 {Stream}: its MulRk has 6 bytes of cells, which are not 6 each for its columns 0 to 65535."
			),
			(
				"a MulBlank's columns", Rec(Biff8Type.MultipleBlank, Concat(UInt16(0), UInt16(0), new byte[2], UInt16(0xFFFF))),
				$"Row Data!1:1 can't be read at byte 54 {Stream}: its MulBlank has 2 bytes of cells, which are not 2 each for its columns 0 to 65535.",
				$"Row Data!1:1 can't be read at byte 20 {Stream}: its MulBlank has 2 bytes of cells, which are not 2 each for its columns 0 to 65535."
			),
			// A ColInfo's last column past the grid is clamped to IV (decision 36); in the rows it isn't read.
			("a column record's columns", Rec(Biff8Type.ColumnInfo, XlsSheets.ColumnInfo(0, 0xFFFF, 0, true)), "1: number:0", ""),
		};
		foreach (var (name, record, inRow, beforeRows) in claims)
		{
			foreach (var (sheet, expected) in new[] { (Sheet(Rec(Biff8Type.Row, XlsSheets.Row(0)), Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 0, 2)), record), inRow), (XlsBook.Substream(XlsBook.Worksheet, record), beforeRows) })
			{
				var before = Allocated();
				var (read, error) = await ReadAsync(sheet, async, skipHiddenColumns: true);
				var allocated = Allocated() - before;
				Assert.True(expected == (error?.Message ?? string.Join(", ", read)), $"{name}: {error?.Message ?? string.Join(", ", read)}");
				Assert.True(error is null or CsvFormatException, $"{name}: {error}");
#if NET
				Assert.True(allocated < 512 * 1024, $"{name}: {allocated} bytes");
#endif
			}
		}

		// A formula's String claiming 65,535 characters it doesn't have: the cell's.
		var formula = Sheet(Rec(Biff8Type.Formula, XlsSheets.FormulaCell(0, 0, XlsSheets.FormulaValue(0))), Rec(Biff8Type.String, Concat(UInt16(0xFFFF), [1], new byte[4])));
		var e = Assert.IsType<CsvFormatException>((await ReadAsync(formula, async)).Error);
		Assert.Equal("Data!A1", e.Location);
		Assert.EndsWith("its formula's string value has 65535 characters, more than the 32767 a cell can have.", e.Message);

		// The merged walk: a MergeCells claiming 65,535 ranges in 2 bytes.
		var merged = XlsBook.Substream(XlsBook.Worksheet, Rec(Biff8Type.MergeCells, UInt16(0xFFFF)));
		using var records = new Biff8Records(new MemoryStream(merged), 1 << 20);
		var invalid = await Assert.ThrowsAnyAsync<Exception>(async () => await XlsMergedCells.ReadAsync(records, "Data", 1 << 20, async, CancellationToken.None));
		Assert.True(invalid is CsvFormatException or InvalidDataException, invalid.ToString());
		Assert.Contains("needs 524280 bytes, and the record has 0 left", invalid.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CountsSubstreamsNestedAHundredThousandDeep(bool async)
	{
		// A hundred thousand BOFs: the sheet's error at the third, read as far as that; a hundred thousand EOFs after the
		// window aren't read.
		var bofs = Enumerable.Repeat(Rec(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Chart)), 100_000).ToArray();
		var started = DateTime.UtcNow;
		var (_, error) = await ReadAsync(Sheet(bofs), async);
		Assert.EndsWith("its BOF opens a substream inside a substream inside the sheet's, deeper than substreams nest.", Assert.IsType<CsvFormatException>(error).Message);

		var eofs = Enumerable.Repeat(Rec(Biff8Type.EndOfFile), 100_000).ToArray();
		var (records, after) = await ReadAsync(Sheet([Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 0, (1u << 2) | 2))], eofs), async);
		Assert.Null(after);
		Assert.Equal(["1: number:1"], records);
		Assert.True(DateTime.UtcNow - started < LongTimeLimit);
	}

	[Theory]
	[InlineData(false, Biff8Records.DefaultSize)]
	[InlineData(true, 13)]
	public async Task ReadsAFormulasStringOfThirtyThousandContinues(bool async, int window)
	{
		// A formula's String whose 30,000 characters come one a Continue, each after its flags byte: read whole, within the
		// time limit; and the same chain one Continue short, the formula's cell's damage.
		var characters = Enumerable.Range(0, 30_000).Select(_ => Rec(Biff8Type.Continue, 0, (byte)'c'));
		var head = new[] { Rec(Biff8Type.Formula, XlsSheets.FormulaCell(0, 0, XlsSheets.FormulaValue(0))), Rec(Biff8Type.String, Concat(UInt16(30_000), [0])) };
		var started = DateTime.UtcNow;
		var (records, error) = await ReadAsync(Sheet([.. head, .. characters]), async, window: window);
		Assert.Null(error);
		Assert.Equal(["1: " + new string('c', 30_000)], records);

		var (_, cut) = await ReadAsync(Sheet([.. head, .. characters.Skip(1)]), async, window: window);
		var e = Assert.IsType<CsvFormatException>(cut);
		Assert.Equal("Data!A1", e.Location);
		Assert.EndsWith("a String's value needs 1 more bytes, and the record and its Continue records have none left.", e.Message);
		Assert.True(DateTime.UtcNow - started < LongTimeLimit);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StopsAHundredThousandLongSharedStringsAtTheLimit(bool async)
	{
		// A shared string of 32,767 characters in each of 100,000 LabelSst cells: 32,753 bytes each beyond the record's 14,
		// charged toward the workbook's budget until it stops.
		var strings = Sheets.Strings(new string('x', 32_767));
		var cells = Enumerable.Range(0, 100_000).Select(i => Rec(Biff8Type.LabelSst, XlsSheets.SharedCell(i % 65_536, i / 65_536, 0))).ToArray();
		var budget = new XlsBudget(new InflateGuard(), 100L << 20, Biff8Records.StreamName);
		var started = DateTime.UtcNow;
		var (records, error) = await ReadAsync(Sheet(cells), async, streamBudget: budget, strings: strings);
		Assert.Matches(LimitError, Assert.IsType<InvalidDataException>(error).Message);
		Assert.InRange(records.Count, 1, 4000);
		Assert.True(DateTime.UtcNow - started < LongTimeLimit);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StopsAMillionMergedRangesAtTheLimit(bool async)
	{
		// 1,026 ranges a MergeCells, as Excel writes them, a thousand times: they stop at the limit, 1 MB, as they are
		// collected, not after a million are held.
		var record = Rec(Biff8Type.MergeCells, Concat([UInt16(1026), .. Enumerable.Range(0, 1026).Select(i => Concat(UInt16(i), UInt16(i), UInt16(0), UInt16(0)))]));
		var sheet = Sheet([], Enumerable.Repeat(record, 1000).ToArray());
		using var records = new Biff8Records(new MemoryStream(sheet), 1 << 20);
		var before = Allocated();
		var e = await Assert.ThrowsAsync<InvalidDataException>(async () => await XlsMergedCells.ReadAsync(records, "Data", 1 << 20, async, CancellationToken.None));
		var allocated = Allocated() - before;
		Assert.Matches(LimitError, e.Message);
#if NET
		Assert.True(allocated < 16 << 20, $"{allocated} bytes");
#endif
	}

	[Theory]
	[InlineData(false, Biff8Records.DefaultSize)]
	[InlineData(true, Biff8Records.MinimumSize)]
	public async Task ReadsRowsAndColumnsAtTheGridsEndAndRefusesThosePast(bool async, int window)
	{
		// The last row (65,536) and the last column (IV) read; a cell past IV, and a MulRk running past it, are the row's.
		var (records, error) = await ReadAsync(Sheet(Rec(Biff8Type.Rk, XlsSheets.RkCell(65_535, 255, (1u << 2) | 2))), async, window: window, layout: new SheetLayout(65_536, 65_536, 255, 255));
		Assert.Null(error);
		Assert.Equal(["65536: number:1"], records);

		var past = Assert.IsType<CsvFormatException>((await ReadAsync(Sheet(Rec(Biff8Type.MultipleRk, XlsSheets.MultipleRk(3, 254, (0, 2), (0, 2), (0, 2)))), async, window: window)).Error);
		Assert.Matches(SheetError, past.Message);
		Assert.Equal("Data!4:4", past.Location);

		// A row record past the cells' rows, and the grid's last, with hidden rows skipped: its row read empty, or hidden.
		var (rows, rowError) = await ReadAsync(Sheet(Rec(Biff8Type.Row, XlsSheets.Row(65_535, hidden: true)), Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 0, 2))), async, window: window, skipHiddenRows: true);
		Assert.Null(rowError);
		Assert.Equal(["1: number:0"], rows);
	}

	[Theory]
	[InlineData(false, Biff8Records.DefaultSize)]
	[InlineData(true, Biff8Records.MinimumSize)]
	public async Task EndsRandomRecordsAsAReadOrDamage(bool async, int window)
	{
		// Seeded sequences of the records a sheet has, with fields at and past their bounds, in any order.
		var random = new Random(13_2026);
		for (var i = 0; i < 400; i++)
		{
			var records = Enumerable.Range(0, random.Next(1, 40)).Select(_ => RandomRecord(random)).ToArray();
			var sheet = random.Next(4) == 0 ? XlsBook.Substream(XlsBook.Worksheet, records) : Sheet(records);
			var layout = random.Next(3) == 0 ? new SheetLayout(random.Next(1, 5), random.Next(5, 70_000), random.Next(0, 4), random.Next(4, 300)) : null;
			var started = DateTime.UtcNow;
			var (_, error) = await ReadAsync(sheet, async, skipEmptyRows: random.Next(2) == 0, window: window, layout: layout, skipHiddenRows: random.Next(2) == 0, skipHiddenColumns: random.Next(2) == 0);
			AssertEnded($"sequence {i}", error, readable: true);
			Assert.True(DateTime.UtcNow - started < TimeLimit, $"sequence {i}: {DateTime.UtcNow - started}");
		}
	}

	[Theory]
	[InlineData(false, Biff8Records.DefaultSize)]
	[InlineData(true, Biff8Records.MinimumSize)]
	public async Task EndsEveryCutOfExcelsSheetsAsAReadOrDamage(bool async, int window)
	{
		// Every cut of each worksheet of messy.xls, from its BOF, at every length: it reads, as the whole substream does, exactly
		// when it keeps the first Window2 (the scan stops there, and without SkipHiddenColumns doesn't look past it); else it
		// is the damage CutError says, word for word (the review's risk 1).
		var (sheets, strings) = await MessySheetsAsync();
		var reads = 0;
		foreach (var (name, substream) in sheets)
		{
			var (whole, wholeError) = await ReadAsync(substream, async, skipEmptyRows: false, window: window, strings: strings);
			Assert.Null(wholeError);
			for (var length = 0; length <= substream.Length; length++)
			{
				var started = DateTime.UtcNow;
				var (records, error) = await ReadAsync(substream.AsSpan(0, length).ToArray(), async, skipEmptyRows: false, window: window, strings: strings);
				var expected = CutError(substream, length);
				if (expected is null)
				{
					Assert.True(error is null && records.SequenceEqual(whole), $"{name} cut to {length}: {error?.Message ?? "read otherwise"}");
					reads++;
				}
				else
				{
					Assert.True(error is CsvFormatException && error.Message == expected, $"{name} cut to {length}: {error?.Message ?? "read"}, where {expected}");
				}

				Assert.True(DateTime.UtcNow - started < TimeLimit);
			}
		}

		Assert.True(reads >= sheets.Count, $"{reads} reads");
	}

	[Theory]
	[InlineData("plain")]
	[InlineData("formatted")]
	[InlineData("table")]
	[InlineData("merged")]
	[InlineData("budget")]
	public void AllocatesTheSameWhateverItsRows(string path)
	{
		// 2,000 rows and 20,000 rows of an RK, a Number, a shared string, a boolean, an error, a formula's string with its
		// String, and a MulRk of two: the scanner allocates nothing a row or a cell, as it is, under ExcelText.Formatted, in a
		// table's area (each cell placed), filling a merged range, and charging the workbook's budget (the review's risk 3).
		long AllocatedFor(int count)
		{
			var rows = new BiffBuilder();
			for (var i = 0; i < count; i++)
			{
				rows.Raw(Rec(Biff8Type.Row, XlsSheets.Row(i))).Raw(Rec(Biff8Type.Rk, XlsSheets.RkCell(i, 0, ((uint)i << 2) | 2))).Raw(Rec(Biff8Type.Number, XlsSheets.NumberCell(i, 1, i + 0.5)))
					.Raw(Rec(Biff8Type.LabelSst, XlsSheets.SharedCell(i, 2, 0))).Raw(Rec(Biff8Type.BoolErr, XlsSheets.BoolErrCell(i, 3, 1, false)))
					.Raw(Rec(Biff8Type.BoolErr, XlsSheets.BoolErrCell(i, 4, 0x2A, true))).Raw(Rec(Biff8Type.Formula, XlsSheets.FormulaCell(i, 5, XlsSheets.FormulaValue(0))))
					.Raw(Rec(Biff8Type.String, XlsBook.UnicodeString("text"))).Raw(Rec(Biff8Type.MultipleRk, XlsSheets.MultipleRk(i, 6, (0, (7u << 2) | 2), (0, (8u << 2) | 2))));
			}

			var sheet = Sheet(rows.ToArray());
			var merged = path == "merged" ? MergedCells.Create([ExcelRange.Parse("B1:C1")], new SheetLocation("Data"), Biff8Records.StreamName, 0, 1 << 20) : null;
			var layout = path switch
			{
				"table" => SheetLayout.Of(ExcelRange.Parse("A2:IV65536")),
				"plain" or "budget" => null,
				_ => SheetGrid.Xls.Sheet,
			};
			var formatter = path == "formatted" ? new CellFormatter(StyleTable.Empty, DisplayCulture.Invariant, false) : null;
			var budget = path == "budget" ? new XlsBudget(new InflateGuard(), long.MaxValue, Biff8Records.StreamName) : null;
			var counter = new FieldCounter();
			var before = Allocated();
			using (var scanner = new XlsSheetScanner(
				new Biff8Records(new MemoryStream(sheet), 1 << 20), "Data", Sheets.Strings("pear"), StyleTable.Empty, true, null, budget, ExcelErrorCells.Text, layout, false, false, merged, formatter))
			{
				while (scanner.Fill(new CountingTarget(counter)))
				{
					counter.Records = 0;
				}
			}

			var allocated = Allocated() - before;
			Assert.Equal((path == "table" ? count - 1 : count) * 8L, counter.Fields);

			return allocated;
		}

		// The least of several reads of each size, a pause before each, until two in a row agree, the large size first, after
		// the small size settled once as a warm-up, and again in up to four rounds while the two differ
		// (SettledAllocation.Compared; step 18p's review, and step 18x's finding 8): on .NET 8 the unoptimized code of the
		// budget's charge and the merged fill allocates 256 bytes a row until the runtime tiers it up, which takes time, not
		// reads, so the test failed run alone; and another test's collection can trim the array pool the window is rented
		// from, and a read that rents its 64 KB window anew counts it (65,560 bytes more for 20,000 rows under the budget,
		// once, in the merge's run of CI's chunked step).
		var ((large, _), (small, _), _) = SettledAllocation.Compared(() => AllocatedFor(20000), () => AllocatedFor(2000), 16 * 1024);
#if NET
		Assert.True(large - small < 16 * 1024, $"{path}: {small} bytes for 2,000 rows, {large} for 20,000");
#endif
	}

	[Theory]
	[InlineData(false, Biff8Records.DefaultSize)]
	[InlineData(true, Biff8Records.MinimumSize)]
	public async Task EndsEveryFlippedByteOfExcelsSheetsAsAReadOrDamage(bool async, int window)
	{
		var (sheets, strings) = await MessySheetsAsync();
		foreach (var (name, substream) in sheets)
		{
			for (var at = 0; at < substream.Length; at += Math.Max(1, substream.Length / 1500))
			{
				var flipped = (byte[])substream.Clone();
				flipped[at] ^= 0xFF;
				var started = DateTime.UtcNow;
				var (_, error) = await ReadAsync(flipped, async, window: window, skipHiddenRows: at % 2 == 0, skipHiddenColumns: at % 3 == 0, strings: strings);
				AssertEnded($"{name} flipped at {at}", error, readable: true);
				Assert.True(DateTime.UtcNow - started < TimeLimit);
			}
		}
	}

	/// <summary>A worksheet's substream of records, then its window and its <c>EOF</c> (<see cref="XlsSheetScannerTests.Sheet(byte[][])"/>).</summary>
	/// <param name="records">The records.</param>
	/// <returns>The substream.</returns>
	private static byte[] Sheet(params byte[][] records) => XlsSheetScannerTests.Sheet(records);

	/// <summary>A worksheet's substream of records, then its window, then more records, then its <c>EOF</c>.</summary>
	/// <param name="records">The records before the window.</param>
	/// <param name="after">The records after it.</param>
	/// <returns>The substream.</returns>
	private static byte[] Sheet(byte[][] records, byte[][] after) => XlsSheetScannerTests.Sheet(records, after);

	/// <summary>
	/// What a worksheet's substream cut to a length ends as, read whole and without <c>SkipHiddenColumns</c>: <see langword="null"/>
	/// for a read, when the cut keeps the first <c>Window2</c>; else the sheet's damage, word for word. At a record's end, the
	/// stream ends before the sheet's <c>EOF</c>, or, right after a formula whose saved value is a string (or the one
	/// <c>Array</c>, <c>Table</c> or <c>ShrFmla</c> after it), its <c>String</c> is missing, at its cell. Inside a record's
	/// header or body, the stream ends inside it, at its start: the formula's cell's damage while its <c>String</c> is looked
	/// for, a cell record's row's when a cell of the rows was read before it, else the sheet's.
	/// </summary>
	/// <param name="substream">The substream, whole.</param>
	/// <param name="length">The length it is cut to.</param>
	/// <returns>The error's message, or <see langword="null"/> for a read.</returns>
	private static string? CutError(byte[] substream, int length)
	{
		var records = XlsBook.Records(substream).Select(r => (r.Offset, r.Type, r.Body, End: r.Offset + 4 + r.Body.Length)).ToList();
		if (length >= records.First(r => r.Type == Biff8Type.Window2).End)
		{
			return null;
		}

		static string Error(string subject, int at, string detail) => $"{subject} can't be read at byte {at} of the Workbook stream: {detail}.";
		if (length == 0)
		{
			return Error("Sheet Data", 0, "the sheet's substream has no BOF");
		}

		var cut = records.FindIndex(r => r.End > length);
		var (offset, type, _, end) = records[cut];
		var boundary = offset == length;

		// The string formula whose String is being looked for at the cut: the records before it, back to that formula, are
		// at most one Array, Table or ShrFmla and their Continues, or the String's own chain when the cut is inside it.
		int? formula = null;
		var j = cut - 1;
		while (j >= 0 && records[j].Type == Biff8Type.Continue)
		{
			j--;
		}

		var inString = !boundary && j >= 0 && records[j].Type == Biff8Type.String;
		if (inString)
		{
			j--;
		}

		while (j >= 0 && records[j].Type == Biff8Type.Continue)
		{
			j--;
		}

		if (j >= 0 && records[j].Type is Biff8Type.Array or Biff8Type.Table or Biff8Type.SharedFormula)
		{
			j--;
		}

		if (j >= 0 && records[j].Type == Biff8Type.Formula && records[j].Body[12] == 0xFF && records[j].Body[13] == 0xFF && records[j].Body[6] == 0)
		{
			formula = j;
		}

		string Cell(int index) => $"Cell Data!{CellReference.ColumnName(BitConverter.ToUInt16(records[index].Body, 2))}{BitConverter.ToUInt16(records[index].Body, 0) + 1}";
		if (boundary)
		{
			return formula is { } f
				? Error(Cell(f), records[f].Offset, "its formula's string value, a String record, is missing: the stream ends after it")
				: Error("Sheet Data", length, "the stream ends before the sheet's EOF");
		}

		string detail;
		if (length - offset < 4)
		{
			detail = "the stream ends inside a record's header";
		}
		else
		{
			var chained = formula is not null && type == Biff8Type.Continue;
			detail = $"the stream ends inside a record of type 0x{type:X4}{(chained ? " (Continue)" : "")}: it has {length - offset - 4} of its {end - offset - 4} bytes";
		}

		if (formula is { } at)
		{
			return Error(Cell(at), offset, detail);
		}

		var cells = new[] { Biff8Type.Blank, Biff8Type.Number, Biff8Type.Label, Biff8Type.BoolErr, Biff8Type.Rk, Biff8Type.LabelSst, Biff8Type.RichString, Biff8Type.Formula, Biff8Type.MultipleRk, Biff8Type.MultipleBlank };
		var last = records.Take(cut).LastOrDefault(r => cells.Contains(r.Type));
		if (length - offset >= 4 && cells.Contains(type) && last.Body is not null)
		{
			var row = BitConverter.ToUInt16(last.Body, 0) + 1;

			return Error($"Row Data!{row}:{row}", offset, detail);
		}

		return Error("Sheet Data", offset, detail);
	}

	/// <summary>Checks that a read ended as a read, the sheet's damage, the stream's or a limit, each worded as it is.</summary>
	/// <param name="what">The input, for messages.</param>
	/// <param name="error">The read's error, or <see langword="null"/>.</param>
	/// <param name="readable">Whether it may read.</param>
	private static void AssertEnded(string what, Exception? error, bool readable)
	{
		switch (error)
		{
			case null:
				Assert.True(readable, $"{what}: read");

				break;
			case CsvFormatException e:
				Assert.True(SheetError.IsMatch(e.Message), $"{what}: {e.Message}");

				break;
			case InvalidDataException e:
				Assert.True(StreamError.IsMatch(e.Message) || LimitError.IsMatch(e.Message), $"{what}: {e.Message}");

				break;
			default:
				Assert.Fail($"{what}: {error}");

				break;
		}
	}

	/// <summary>A random record of those a sheet has, its fields at, inside and past their bounds.</summary>
	/// <param name="random">The random numbers.</param>
	/// <returns>The record.</returns>
	private static byte[] RandomRecord(Random random)
	{
		var row = random.Next(5) == 0 ? random.Next(65_536) : random.Next(6);
		var column = random.Next(6) == 0 ? random.Next(250, 300) : random.Next(6);

		return random.Next(20) switch
		{
			0 => Rec(Biff8Type.Row, XlsSheets.Row(row, height: random.Next(3) == 0 ? 0 : 300, hidden: random.Next(3) == 0)),
			1 => Rec(Biff8Type.Rk, XlsSheets.RkCell(row, column, (uint)random.Next())),
			2 => Rec(Biff8Type.Number, XlsSheets.NumberCell(row, column, BitConverter.Int64BitsToDouble(((long)random.Next() << 32) | (uint)random.Next()))),
			3 => Rec(Biff8Type.LabelSst, XlsSheets.SharedCell(row, column, random.Next(5))),
			4 => Rec(Biff8Type.Label, XlsSheets.LabelCell(row, column, new string('l', random.Next(20)), utf16: random.Next(2) == 0)),
			5 => Rec(Biff8Type.BoolErr, XlsSheets.BoolErrCell(row, column, (byte)random.Next(0x30), random.Next(2) == 0)),
			6 => Rec(Biff8Type.Blank, XlsSheets.Cell(row, column, 0)),
			7 => Rec(Biff8Type.MultipleRk, XlsSheets.MultipleRk(row, column, [.. Enumerable.Range(0, random.Next(1, 5)).Select(_ => (0, (uint)random.Next()))])),
			8 => Rec(Biff8Type.MultipleBlank, XlsSheets.MultipleBlank(row, column, [.. Enumerable.Range(0, random.Next(1, 5)).Select(_ => 0)])),
			9 => Rec(Biff8Type.Formula, XlsSheets.FormulaCell(row, column, random.Next(2) == 0 ? XlsSheets.FormulaNumber(random.NextDouble()) : XlsSheets.FormulaValue(random.Next(5), (byte)random.Next(0x30)))),
			10 => Rec(Biff8Type.String, XlsBook.UnicodeString(new string('s', random.Next(10)))),
			11 => Rec(Biff8Type.ColumnInfo, XlsSheets.ColumnInfo(column, column + random.Next(-1, 300), random.Next(3) == 0 ? 0 : 2000, random.Next(2) == 0)),
			12 => Rec(Biff8Type.Dimensions, XlsSheets.Dimensions(row, row + random.Next(5), column, column + random.Next(5))),
			13 => Rec(Biff8Type.DefaultRowHeight, XlsSheets.DefaultRowHeight(random.Next(2) == 0)),
			14 => Rec(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Chart)),
			15 => Rec(Biff8Type.EndOfFile),
			16 => Rec(Biff8Type.Continue, new byte[random.Next(10)]),
			17 => Rec(Biff8Type.MergeCells, XlsSheets.MergeCells($"A{row + 1}:B{row + 2}")),
			18 => Rec(Biff8Type.DefaultWidth, UInt16(random.Next(2))),
			_ => Rec(random.Next(0x1000), [.. Enumerable.Range(0, random.Next(20)).Select(_ => (byte)random.Next(256))]),
		};
	}

	/// <summary>Each worksheet of <c>excel/messy.xls</c> as its substream, from its <c>BOF</c> to its <c>EOF</c>, and the workbook's shared strings.</summary>
	/// <returns>The substreams, by sheet, and the strings.</returns>
	private static async Task<(List<(string Name, byte[] Substream)> Sheets, SharedStrings Strings)> MessySheetsAsync()
	{
		var stream = await XlsBook.WorkbookStreamAsync("excel/messy.xls");
		using var source = await XlsBook.OpenFileAsync("excel/messy.xls", false);
		var strings = await source.LoadSharedStringsAsync(ExcelReaderOptions.Default.Limits, false, CancellationToken.None);
		var sheets = new List<(string Name, byte[] Substream)>();
		foreach (var sheet in source.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
		{
			var depth = 0;
			var from = (int)sheet.StreamOffset;
			foreach (var (offset, type, body) in XlsBook.Records(stream.AsSpan(from).ToArray()))
			{
				depth += type == Biff8Type.BeginOfFile ? 1 : type == Biff8Type.EndOfFile ? -1 : 0;
				if (depth == 0)
				{
					sheets.Add((sheet.Name, stream.AsSpan(from, offset + 4 + body.Length).ToArray()));

					break;
				}
			}
		}

		Assert.NotEmpty(sheets);

		return (sheets, strings);
	}

	/// <summary>A target's counts: the room a field is written into, the fields with a value, and the records of the fill.</summary>
	private sealed class FieldCounter
	{
		/// <summary>The room a field is written into.</summary>
		public byte[] Room { get; } = new byte[1 << 17];

		/// <summary>The fields with a value.</summary>
		public long Fields { get; set; }

		/// <summary>The records of the fill.</summary>
		public int Records { get; set; }
	}

	/// <summary>A target that counts the fields with a value and keeps nothing, so that a read's allocation is the scanner's; a fill takes 256 records.</summary>
	/// <param name="counter">Its counts.</param>
	private readonly struct CountingTarget(FieldCounter counter) : IRecordTarget
	{
		/// <inheritdoc/>
		public bool IsFull => counter.Records >= 256;

		/// <inheritdoc/>
		public void AddField(ReadOnlySpan<byte> utf8, SheetCellKind kind) => Count(kind);

		/// <inheritdoc/>
		public void AddField(ReadOnlySpan<byte> utf8, SheetCellKind kind, int style) => Count(kind);

		/// <inheritdoc/>
		public Span<byte> GetFieldSpan(int sizeHint) => counter.Room;

		/// <inheritdoc/>
		public void CommitField(int length, SheetCellKind kind) => Count(kind);

		/// <inheritdoc/>
		public void CommitField(int length, SheetCellKind kind, int style) => Count(kind);

		/// <inheritdoc/>
		public void EndRecord(long row) => counter.Records++;

		/// <summary>Counts a field with a value.</summary>
		/// <param name="kind">Its kind.</param>
		private void Count(SheetCellKind kind)
		{
			if (kind != SheetCellKind.Empty)
			{
				counter.Fields++;
			}
		}
	}

	/// <summary>The bytes this thread has allocated.</summary>
	/// <returns>The bytes.</returns>
	private static long Allocated() =>
#if NET
		GC.GetAllocatedBytesForCurrentThread();
#else
		0;
#endif
}
