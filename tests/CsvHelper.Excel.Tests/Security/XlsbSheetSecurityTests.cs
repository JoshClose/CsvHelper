using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;
using CsvHelper.Excel.Tests.Sheet;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;
using static CsvHelper.Excel.Tests.Xlsb.XlsbSheetScannerTests;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// An <c>.xlsb</c>'s sheets, merged ranges, dimension and table parts against hostile input (Phase 10's "Limits", step
/// 11): records claiming sizes and counts, which nothing is allocated from, each with its message; blocks of records
/// nested a hundred thousand deep, unclosed or ended with none open; rows and cells past the grid or out of order, in
/// random record sequences; a shared string of 32,767 characters a million times, which stops at
/// <see cref="ExcelReaderOptions.MaxUncompressedSize"/>, and a million merged ranges, which stop at
/// <see cref="ExcelReaderOptions.MaxPartSize"/>; lone surrogates and a formula's string too long; short cells at the
/// grid's end and past it, first in their rows, of every size, and record 61; and every cut and every flipped byte of
/// Excel's sheet and table parts, a cut reading exactly when it keeps what the reads need; a diagonal of shared formulas'
/// groups, read with formulas as text, held in linear time on the grid and refused past it. Each ends as a read, a
/// <see cref="CsvFormatException"/> naming the cell, row or sheet with the part and byte, an
/// <see cref="InvalidDataException"/> naming the part and byte, or a limit, never another exception, each input within
/// a time limit, sync and async, at the records' window's size and at 8 bytes; under a budget, it reads the same, fails
/// the same, or trips the budget. A sheet read allocates the same whatever its rows, as it is, formatted, in a table's
/// area, filling a merged range and under a budget. The tests run alone (<see cref="TimedCollection"/>).
/// </summary>
[Collection(TimedCollection.Name)]
public class XlsbSheetSecurityTests
{
	/// <summary>A records' window small enough that every part refills many times.</summary>
	private const int SmallWindow = 8;

	/// <summary>The part's name of the sheets read.</summary>
	private const string PartName = "xl/worksheets/sheet1.bin";

	/// <summary>How long one input may take: a read of a small sheet takes milliseconds.</summary>
	private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5);

	/// <summary>The bytes a budget allows beyond a part's own in <see cref="EndsAsync"/>: fewer than most sheets' charges.</summary>
	private const long BudgetAllowance = 64;

	/// <summary>The workbook the sheets read with formulas as text are in: <c>Data</c> alone.</summary>
	private static readonly FormulaContext Formulas = new(FormulaLayout.Biff12, ["Data"], [], ExternSheets.None);

	/// <summary>The shared strings of the sheets read: <c>messy.xlsb</c>'s, whose sheets the cuts and flips read.</summary>
	private static readonly SharedStrings Strings = MessyStrings();

	/// <summary>The workbook whose budget the budgets' charges count toward: its parts are never read.</summary>
	private static readonly TestPackage BudgetPackage = TestPackage.Workbook("Data");

	/// <summary>A sheet's error: the cell, row or sheet, the byte and the part.</summary>
	private static readonly Regex SheetError = new(@"^(Sheet Data|Row Data!\d+:\d+|Cell Data![A-Z]+\d+) can't be read at byte \d+ of xl/worksheets/sheet1\.bin: .+\.$", RegexOptions.Singleline);

	/// <summary>A part's error, or a window's limit: the part and the byte.</summary>
	private static readonly Regex PartError = new(@"^The records of xl/worksheets/sheet1\.bin can't be read at byte \d+: .+\.$", RegexOptions.Singleline);

	/// <summary>A table part's error: the part and the byte.</summary>
	private static readonly Regex TableError = new(@"^The records of xl/tables/table1\.bin can't be read at byte \d+: .+\.$", RegexOptions.Singleline);

	/// <summary>A limit without a byte: the merged ranges', or the workbook's uncompressed size.</summary>
	private static readonly Regex LimitError = new(
		@"^(The merged cells of xl/worksheets/sheet1\.bin take more than ExcelReaderOptions\.MaxPartSize|Reading xl/worksheets/sheet1\.bin takes the workbook past ExcelReaderOptions\.MaxUncompressedSize) \(\d+ bytes",
		RegexOptions.Singleline);

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FailsRecordsOfClaimsWithoutAllocatingFromThem(bool async)
	{
		// Each inside a row (its record at byte 33), and before the rows (at byte 3), with its message there: damage at the
		// cell, row or sheet, or a limit for a type without a bound of its own, whose bytes aren't known to be missing yet.
		const string Most = "has 268435455 bytes, more than the";
		const string Window = "has 268435455 bytes, more than ExcelReaderOptions.MaxPartSize (1048576 bytes)";
		var claims = new (string Name, byte[] Record, string InRow, string BeforeRows)[]
		{
			(
				"a row's size", Concat([Biff12Type.RowHeader], [0xFF, 0xFF, 0xFF, 0x7F], new byte[100]),
				SheetError(33, $"its record of type 0 {Most} 145 that type can have"), SheetError(3, $"its record of type 0 {Most} 145 that type can have")
			),
			(
				"a cell's size", Concat([Biff12Type.CellRk], [0xFF, 0xFF, 0xFF, 0x7F], new byte[100]),
				$"Row Data!1:1 can't be read at byte 33 of {PartName}: its record of type 2 {Most} 12 that type can have.", SheetError(3, $"its record of type 2 {Most} 12 that type can have")
			),
			("a formula's size", Concat([Biff12Type.FormulaNumber], [0xFF, 0xFF, 0xFF, 0x7F], new byte[100]), LimitError(33, $"its record of type 9 {Window}"), LimitError(3, $"its record of type 9 {Window}")),
			(
				"a skipped record's size", Concat([0x81, 0x7F], [0xFF, 0xFF, 0xFF, 0xFF], new byte[100]),
				SheetError(33, "the part ends inside a record of type 16257: it has 268435349 bytes fewer than its size says"),
				SheetError(3, "the part ends inside a record of type 16257: it has 268435352 bytes fewer than its size says")
			),
			(
				"a string's count", Raw(Biff12Type.CellString, Concat(XlsbSheets.Cell(0, 0), UInt32(int.MaxValue), new byte[8])),
				CellError(33, "a BrtCellSt's value has 2147483647 characters, more than the 32767 it can have"), SheetError(3, "its cell record of type 6 is outside a row")
			),
			(
				"a rich string's count", Raw(Biff12Type.CellRichString, Concat(XlsbSheets.Cell(0, 0), [0], UInt32(uint.MaxValue))),
				CellError(33, "a BrtCellRString's value has 4294967295 characters, more than the 32767 it can have"), SheetError(3, "its cell record of type 62 is outside a row")
			),
			(
				"a formula string's count", Raw(Biff12Type.FormulaString, Concat(XlsbSheets.Cell(0, 0), UInt32(0x7FFF))),
				CellError(33, "a BrtFmlaString's value needs 65534 bytes, and the record has 0 left"), SheetError(3, "its cell record of type 8 is outside a row")
			),
			(
				"a column record's size", Concat([Biff12Type.ColumnInfo], [0xFF, 0xFF, 0xFF, 0x7F], new byte[100]),
				SheetError(33, $"its record of type 60 {Most} 18 that type can have"), SheetError(3, $"its record of type 60 {Most} 18 that type can have")
			),
			("the defaults' size", Concat([0xE5, 0x03], [0xFF, 0xFF, 0xFF, 0x7F], new byte[100]), LimitError(33, $"its record of type 485 {Window}"), LimitError(3, $"its record of type 485 {Window}")),
		};
		foreach (var (name, record, inRow, beforeRows) in claims)
		{
			// A column record and the defaults are read only before the rows; inside a row, they are the sheet's damage too.
			foreach (var (sheet, expected) in new[] { (SheetOf(Row(0), record), inRow), (Concat(Raw(Biff12Type.BeginSheet), record, Raw(Biff12Type.BeginSheetData)), beforeRows) })
			{
				var before = Allocated();
				var error = await ReadAsync(sheet, async, Biff12Records.DefaultSize);
				var allocated = Allocated() - before;

				Assert.True(error is not null, $"{name}: read");
				Assert.True(expected == error!.Message, $"{name}: {error.Message}");
				Assert.IsType(expected.StartsWith("The records of", StringComparison.Ordinal) ? typeof(InvalidDataException) : typeof(CsvFormatException), error);
#if NET
				Assert.True(allocated < 512 * 1024, $"{name}: {allocated} bytes");
#endif
			}
		}

		// The merged pre-pass, and a table part: their counts aren't sizes either.
		var merged = Concat(Raw(Biff12Type.BeginSheet), Raw(Biff12Type.BeginMergeCells, UInt32(uint.MaxValue)), Concat([0xB0, 0x01], [0xFF, 0xFF, 0xFF, 0x7F]));
		var e = await Assert.ThrowsAsync<CsvFormatException>(() => MergedAsync(merged, async, Biff12Records.DefaultSize));
		Assert.Equal(SheetError(10, $"its record of type 176 {Most} 16 that type can have"), e.Message);
		var table = Raw(Biff12Type.BeginList, Concat(XlsbSheets.Area("A1:B2"), new byte[48], UInt32(int.MaxValue)));
		var invalid = await Assert.ThrowsAsync<InvalidDataException>(() => XlsbPackage.OpenAsync(XlsbPackage.Sheet(SheetOf(Row(0))).WithTable(PartName, table), async));
		Assert.Equal("The records of xl/tables/table1.bin can't be read at byte 0: a BrtBeginList's name (stName) needs 4294967294 bytes, and the record has 0 left.", invalid.Message);

		static string SheetError(int at, string detail) => $"Sheet Data can't be read at byte {at} of {PartName}: {detail}.";
		static string CellError(int at, string detail) => $"Cell Data!A1 can't be read at byte {at} of {PartName}: {detail}.";
		static string LimitError(int at, string detail) => $"The records of {PartName} can't be read at byte {at}: {detail}.";
	}

	[Theory]
	[InlineData(false, Biff12Records.DefaultSize)]
	[InlineData(true, SmallWindow)]
	public async Task ReadsOrRefusesHostileShortCells(bool async, int windowSize)
	{
		// A row of 16,384 cells, one full and the rest short, reads to XFD; one short cell more is past the grid.
		var row = new BiffBuilder().Raw(Row(0)).Raw(Cell(Biff12Type.CellBlank, XlsbSheets.Cell(0, 0)));
		for (var i = 1; i < CellReference.MaxColumns; i++)
		{
			row.Raw(Short(Biff12Type.CellRk, XlsbSheets.RkCell(0, ((uint)i << 2) | 2)));
		}

		Assert.Null(await ReadAsync(SheetOf(row.ToArray()), async, windowSize));
		var past = Assert.IsType<CsvFormatException>(await ReadAsync(SheetOf(row.Raw(Short(Biff12Type.CellBlank, XlsbSheets.Cell(0, 0))).ToArray()), async, windowSize));
		Assert.EndsWith("it is past the last column, XFD.", past.Message);

		// A short string's count claimed, after a cell: the cell's damage, nothing allocated from it.
		var claim = SheetOf(Row(0), Cell(Biff12Type.CellBlank, XlsbSheets.Cell(0, 0)), Raw(Biff12Type.ShortString, Concat(UInt32(0), UInt32(int.MaxValue), new byte[8])));
		var before = Allocated();
		var e = Assert.IsType<CsvFormatException>(await ReadAsync(claim, async, windowSize));
#if NET
		Assert.True(Allocated() - before < 512 * 1024, $"{Allocated() - before} bytes");
#endif
		Assert.Equal($"Cell Data!B1 can't be read at byte 43 of {PartName}: a BrtShortSt's value has 2147483647 characters, more than the 32767 it can have.", e.Message);

		// A short cell first in each of 1,000 rows: the first row's, by name; BrtShortRString outside a row, after a cell, and
		// first in its row.
		var firsts = new BiffBuilder();
		for (var i = 0; i < 1000; i++)
		{
			firsts.Raw(Row(i)).Raw(Short(Biff12Type.CellIsst, XlsbSheets.SharedCell(0, 0)));
		}

		e = Assert.IsType<CsvFormatException>(await ReadAsync(SheetOf(firsts.ToArray()), async, windowSize));
		Assert.StartsWith("Row Data!1:1 can't be read at byte 33 of", e.Message);
		var rich = Raw(Biff12Type.ShortRichString, Concat(UInt32(0), [0], WideString("x")));
		e = Assert.IsType<CsvFormatException>(await ReadAsync(SheetOf(rich), async, windowSize));
		Assert.EndsWith("its cell record of type 61 is outside a row.", e.Message);
		foreach (var sheet in new[] { SheetOf(Row(0), Cell(Biff12Type.CellBlank, XlsbSheets.Cell(0, 0)), rich), SheetOf(Row(0), rich) })
		{
			e = Assert.IsType<CsvFormatException>(await ReadAsync(sheet, async, windowSize));
			Assert.StartsWith("Row Data!1:1 can't be read at byte", e.Message);
			Assert.EndsWith("its record of type 61 (BrtShortRString), which Excel removes as damage and LibreOffice reads as a rich string without its column, isn't read.", e.Message);
		}

		// Every short type at every size from none to 4 bytes past its bound, after a cell: each reads, or is the cell's or
		// row's damage, named.
		var tried = 0;
		for (var type = Biff12Type.ShortBlank; type <= Biff12Type.ShortIsst; type++)
		{
			for (var size = 0; size <= Biff12Records.MaxBody(type) && size <= 64; size++)
			{
				foreach (var size2 in new[] { size, Biff12Records.MaxBody(type) + 1 + (size % 4) })
				{
					var body = new byte[size2];
					for (var k = 0; k < body.Length; k++)
					{
						body[k] = (byte)(k * 37 + type);
					}

					var input = $"type {type}, {size2} bytes";
					var error = await TimedAsync(input, () => ReadAsync(SheetOf(Row(0), Cell(Biff12Type.CellBlank, XlsbSheets.Cell(0, 0)), Raw(type, body)), async, windowSize));
					if (error is not null)
					{
						AssertNamesWhere(input, error);
						Assert.IsType<CsvFormatException>(error);
					}

					tried++;
				}
			}
		}

		Assert.True(tried > 200, $"{tried} sizes");
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CountsBlocksNestedAHundredThousandDeepInTheRows(bool async)
	{
		const int Depth = 100_000;
		var nested = new BiffBuilder().Raw(Row(0));
		for (var i = 0; i < Depth; i++)
		{
			nested.Record(i % 2 == 0 ? Biff12Type.AlternateBegin : Biff12Type.FutureBegin);
		}

		// The cells inside are alternate content: skipped, never read.
		nested.Raw(Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, 6)));
		for (var i = 0; i < Depth; i++)
		{
			nested.Record(i % 2 == 0 ? Biff12Type.FutureEnd : Biff12Type.AlternateEnd);
		}

		var closed = SheetOf(nested.Raw(Cell(Biff12Type.CellRk, XlsbSheets.RkCell(1, 10))).ToArray());
		Assert.Null(await ReadAsync(closed, async, SmallWindow));

		// Left open: the part ends inside the outermost, the sheet's damage (a block is no cell's record), at the block.
		var open = Concat(Raw(Biff12Type.BeginSheet), Raw(Biff12Type.BeginSheetData), Row(0), Raw(Biff12Type.AlternateBegin), Raw(Biff12Type.AlternateBegin));
		var e = Assert.IsType<CsvFormatException>(await ReadAsync(open, async, SmallWindow));
		Assert.Equal("Sheet Data can't be read at byte 33 of xl/worksheets/sheet1.bin: the part ends inside the block of records that begins there.", e.Message);

		// Ended with none open.
		e = Assert.IsType<CsvFormatException>(await ReadAsync(SheetOf(Row(0), Raw(Biff12Type.AlternateEnd)), async, SmallWindow));
		Assert.EndsWith("its record of type 38 ends a block of records, and none is open.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StopsAMillionLongSharedStringsAtTheLimit(bool async)
	{
		// A million cells of one 32,767-character string, 14 bytes each in a zip of a few KB: the bytes beyond each cell count
		// toward MaxUncompressedSize, which stops them after 128 MB, as an .xlsx's shared strings stop.
		var text = new string('w', 32767);
		var rows = new BiffBuilder();
		for (var i = 0; i < 1_000_000; i++)
		{
			if (i % 16 == 0)
			{
				rows.Raw(Row(i / 16));
			}

			rows.Raw(Cell(Biff12Type.CellIsst, XlsbSheets.SharedCell(i % 16, 0)));
		}

		var package = XlsbPackage.Sheet(SheetOf(rows.ToArray()), XlsbPackage.Strings(text));
		var options = new ExcelReaderOptions { MaxUncompressedSize = 128L * 1024 * 1024, Csv = new() { HasHeader = false } };
		using var workbook = async ? await ExcelWorkbook.OpenAsync(package.ToStream(), options) : ExcelWorkbook.Open(package.ToStream(), options);
		using var reader = workbook.OpenReader();
		var e = await Assert.ThrowsAsync<InvalidDataException>(async () =>
		{
			while (async ? await reader.ReadAsync() : reader.Read())
			{
			}
		});
		Assert.Contains("ExcelReaderOptions.MaxUncompressedSize", e.Message);
		Assert.InRange(reader.LineNumber, 100, 1000);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task HoldsADiagonalOfGroupsInLinearTime(bool async)
	{
		// BrtShrFmla records at (k, k), each with an empty formula, 27 bytes a record: keyed by row and column, their keys all
		// hashed to 0 and the store went quadratic, 10^10 comparisons for 100,000 records (step 15b's review, bug 1). Keyed by
		// cell, the grid's 16,384 read in milliseconds; past the grid, the first block is the sheet's error.
		var grid = await TimedAsync("16,384 groups", () => FormulasAsync(Diagonal(CellReference.MaxColumns), async));
		Assert.Null(grid);

		var past = await TimedAsync("100,000 groups", () => FormulasAsync(Diagonal(100_000), async));
		var e = Assert.IsType<CsvFormatException>(past);
		Assert.EndsWith(
			"a BrtShrFmla's block, rows 16384 to 16384 and columns 16384 to 16384 from 0 (the grid's are 0 to 1048575 and 0 to 16383), is past the grid.", e.Message);
		Assert.True(SheetError.IsMatch(e.Message), e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StopsAMillionMergedRangesAtTheLimit(bool async)
	{
		// The ranges are held while the sheet is read, 20 bytes each toward MaxPartSize: 1 MB holds 52,428.
		var ranges = new BiffBuilder().Record(Biff12Type.BeginSheet).Record(Biff12Type.BeginMergeCells, Int32(1_000_000));
		for (var i = 0; i < 1_000_000; i++)
		{
			ranges.Record(Biff12Type.MergeCell, XlsbSheets.Area(i, i, 0, 1));
		}

		var e = await Assert.ThrowsAsync<InvalidDataException>(() => MergedAsync(ranges.Record(Biff12Type.EndMergeCells).ToArray(), async, Biff12Records.DefaultSize, 1 << 20));
		Assert.Equal("The merged cells of xl/worksheets/sheet1.bin take more than ExcelReaderOptions.MaxPartSize (1048576 bytes).", e.Message);
	}

	[Theory]
	[InlineData(false, Biff12Records.DefaultSize)]
	[InlineData(true, SmallWindow)]
	public async Task EndsRandomRecordsAsAReadOrDamage(bool async, int windowSize)
	{
		// Rows and cells at the grid's edges and past them, in and out of order; cells of every type with random bodies;
		// column records and merged ranges past the grid: each read, or each the sheet's error.
		var random = new Random(1131);
		int[] rows = [0, 1, 2, 5, -1, CellReference.MaxRow - 1, CellReference.MaxRow, int.MaxValue, int.MinValue];
		int[] columns = [0, 1, 3, -1, CellReference.MaxColumns - 1, CellReference.MaxColumns, int.MaxValue];
		int[] types = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 61, 62];
		for (var n = 0; n < 400; n++)
		{
			var records = new List<byte[]>();
			for (var c = random.Next(4); c > 0; c--)
			{
				records.Add(Raw(Biff12Type.ColumnInfo, XlsbSheets.ColumnInfo(columns[random.Next(columns.Length)], columns[random.Next(columns.Length)], (uint)random.Next(3), random.Next(2) == 0)));
			}

			records.Add(Raw(Biff12Type.BeginSheetData));
			for (var r = random.Next(8); r > 0; r--)
			{
				records.Add(Raw(Biff12Type.RowHeader, XlsbSheets.RowHeader(rows[random.Next(rows.Length)], random.Next(3) == 0 ? 0 : 290, random.Next(4) == 0)));
				for (var k = random.Next(5); k > 0; k--)
				{
					var body = new byte[random.Next(0, 24)];
					random.NextBytes(body);
					Int32(columns[random.Next(columns.Length)]).AsSpan(0, Math.Min(4, body.Length)).CopyTo(body);
					records.Add(Raw(types[random.Next(types.Length)], body));
				}
			}

			records.Add(Raw(Biff12Type.EndSheetData));
			records.Add(Merged(XlsbSheets.Area(rows[random.Next(rows.Length)], rows[random.Next(rows.Length)], columns[random.Next(columns.Length)], columns[random.Next(columns.Length)])));
			var sheet = Concat([Raw(Biff12Type.BeginSheet), Raw(Biff12Type.SheetFormat, XlsbSheets.SheetFormat(random.Next(2) == 0 ? 0 : XlsbSheets.UnsetWidth, 8, random.Next(2) == 0)), .. records, Raw(Biff12Type.EndSheet)]);
			await EndsAsync($"random records {n}", sheet, async, windowSize);
		}
	}

	[Theory]
	[InlineData(false, Biff12Records.DefaultSize)]
	[InlineData(true, Biff12Records.DefaultSize)]
	[InlineData(false, SmallWindow)]
	[InlineData(true, SmallWindow)]
	public async Task EndsEveryCutOfExcelsSheetsAsAReadOrDamage(bool async, int windowSize)
	{
		// messy.xlsb's sheet of merged ranges, hidden columns and shared strings, and its tables, at every length. A cut
		// reads every way when it keeps the rows and the merged list whole, or the rows whole and ends at a record's end
		// outside any block before the list begins; a table opens, as the whole part's, when it keeps BrtEndList.
		var parts = Parts("excel/messy.xlsb");
		var sheet = parts["xl/worksheets/sheet1.bin"];
		var records = Records(sheet);
		var rowsEnd = records.Single(r => r.Type == Biff12Type.EndSheetData).End;
		var listStart = records.Single(r => r.Type == Biff12Type.BeginMergeCells).Start;
		var listEnd = records.Single(r => r.Type == Biff12Type.EndMergeCells).End;
		bool Reads(int length) => length >= listEnd || (length >= rowsEnd && length <= listStart && records.Any(r => r.End == length && r.Depth == 0));
		var reads = 0;
		for (var length = 0; length <= sheet.Length; length++)
		{
			var read = await EndsAsync($"sheet1.bin cut to {length}", sheet.AsSpan(0, length).ToArray(), async, windowSize);
			Assert.True(read == Reads(length), $"sheet1.bin cut to {length}: {(read ? "read" : "failed")}");
			reads += read ? 1 : 0;
		}

		Assert.True(reads > sheet.Length - listEnd, $"{reads} reads");
		foreach (var table in new[] { "xl/tables/table1.bin", "xl/tables/table3.bin" })
		{
			var whole = await TableEndsAsync(table, parts[table], async, windowSize);
			var end = Records(parts[table]).Single(r => r.Type == Brt.EndList).End;
			Assert.NotNull(whole);
			for (var length = 0; length <= parts[table].Length; length++)
			{
				Assert.Equal(length >= end ? whole : null, await TableEndsAsync($"{table} cut to {length}", parts[table].AsSpan(0, length).ToArray(), async, windowSize));
			}
		}
	}

	[Theory]
	[InlineData(false, Biff12Records.DefaultSize)]
	[InlineData(true, Biff12Records.DefaultSize)]
	[InlineData(false, SmallWindow)]
	[InlineData(true, SmallWindow)]
	public async Task EndsEveryFlippedByteOfExcelsSheetsAsAReadOrDamage(bool async, int windowSize)
	{
		var parts = Parts("excel/messy.xlsb");
		var random = new Random(1132);
		foreach (var flip in new byte[] { 0xFF, 0x80, 0x01 })
		{
			foreach (var name in new[] { "xl/worksheets/sheet1.bin", "xl/worksheets/sheet3.bin" })
			{
				for (var i = 0; i < parts[name].Length; i++)
				{
					await EndsAsync($"{name}'s byte {i} ^ {flip}", Flipped(parts[name], i, flip), async, windowSize);
				}
			}

			for (var i = 0; i < parts["xl/tables/table1.bin"].Length; i++)
			{
				await TableEndsAsync($"table1.bin's byte {i} ^ {flip}", Flipped(parts["xl/tables/table1.bin"], i, flip), async, windowSize);
			}
		}

		// Random bytes in place of a record's.
		for (var n = 0; n < 300; n++)
		{
			var bytes = (byte[])parts["xl/worksheets/sheet2.bin"].Clone();
			for (var k = 0; k < 4; k++)
			{
				bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
			}

			await EndsAsync($"sheet2.bin rewritten {n}", bytes, async, windowSize);
		}
	}

	[Theory]
	[InlineData("plain")]
	[InlineData("formatted")]
	[InlineData("table")]
	[InlineData("merged")]
	[InlineData("budget")]
	public async Task AllocatesTheSameWhateverItsRows(string path)
	{
		// 2,000 rows and 20,000 rows of numbers, a shared string, a boolean and an error: the scanner allocates nothing a row
		// or a cell, as it is, under ExcelText.Formatted, in a table's area (each cell placed), filling a merged range, and
		// charging a budget.
		using var archive = await BudgetPackage.OpenAsync(false);
		async Task<long> AllocatedFor(int count)
		{
			var rows = new BiffBuilder();
			for (var i = 0; i < count; i++)
			{
				rows.Raw(Row(i)).Raw(Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, ((uint)i << 2) | 2))).Raw(Cell(Biff12Type.CellReal, XlsbSheets.RealCell(1, i + 0.5)))
					.Raw(Cell(Biff12Type.CellIsst, XlsbSheets.SharedCell(2, 0))).Raw(Cell(Biff12Type.CellBool, XlsbSheets.ByteCell(3, 1))).Raw(Cell(Biff12Type.CellError, XlsbSheets.ByteCell(4, 0x2A)));
			}

			var part = SheetOf(rows.ToArray());
			var merged = path == "merged" ? MergedCells.Create([ExcelRange.Parse("B1:C1")], new SheetLocation("Data"), PartName, 0, 1 << 20) : null;
			var layout = path switch
			{
				"table" => SheetLayout.Of(ExcelRange.Parse("A2:E1048576")),
				"plain" or "budget" => null,
				_ => SheetLayout.Sheet,
			};
			var formatter = path == "formatted" ? new CellFormatter(StyleTable.Empty, DisplayCulture.Invariant, false) : null;
			Stream stream = path == "budget" ? new LimitedReadStream(new MemoryStream(part), archive, PartName, long.MaxValue, long.MaxValue) : new MemoryStream(part);
			var counter = new FieldCounter();
			var before = Allocated();
			using (var scanner = new XlsbSheetScanner(
				new Biff12Records(stream, PartName, 1 << 20), "Data", Strings, StyleTable.Empty, true, stream as LimitedReadStream, ExcelErrorCells.Text, layout, false, false, merged, formatter))
			{
				while (scanner.Fill(new CountingTarget(counter)))
				{
					counter.Records = 0;
				}
			}

			var allocated = Allocated() - before;
			Assert.Equal((path == "table" ? count - 1 : count) * 5L, counter.Fields);

			return allocated;
		}

		await AllocatedFor(100);
		var small = await AllocatedFor(2000);
		var large = await AllocatedFor(20000);
#if NET
		Assert.True(large - small < 16 * 1024, $"{path}: {small} bytes for 2,000 rows, {large} for 20,000");
#endif
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsHostileStringsAsTheXlsxDoesOrFails(bool async)
	{
		// A lone surrogate, in a cell's string and a formula's, reads as U+FFFD, as an .xlsx's escaped one does: UTF-8 has no
		// lone surrogate to write. A formula's string past Excel's 32,767 characters is the cell's damage, as a cell's is.
		var lone = "a" + (char)0xD800 + "b";
		var trailing = "" + (char)0xDC00;
		var replaced = Encoding.UTF8.GetString([0xEF, 0xBF, 0xBD]);
		var sheet = SheetOf(
			Row(0),
			Cell(Biff12Type.CellString, XlsbSheets.StringCell(0, lone)),
			Cell(Biff12Type.FormulaString, XlsbSheets.FormulaCell(1, WideString(trailing), [])));
		var captured = new Captured(int.MaxValue);
		using (var scanner = new XlsbSheetScanner(new Biff12Records(new MemoryStream(sheet), PartName, 1 << 20, SmallWindow), "Data", Strings, StyleTable.Empty, true, null))
		{
			await Sheets.FillAllAsync(scanner, captured, async);
		}

		Assert.Equal([$"1: a{replaced}b | {replaced}"], captured.Records.Select(r => r.ToString()));
		var xlsx = Sheets.Worksheet("<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>a_xD800_b</t></is></c></row>");
		Assert.Equal([$"1: a{replaced}b"], await Sheets.ReadAsync(xlsx, SheetMode.All[0]));

		var e = Assert.IsType<CsvFormatException>(await ReadAsync(SheetOf(Row(0), Raw(Biff12Type.FormulaString, Concat(XlsbSheets.Cell(1, 0), UInt32(32768), new byte[65536]))), async, SmallWindow));
		Assert.Equal($"Cell Data!B1 can't be read at byte 33 of {PartName}: a BrtFmlaString's value has 32768 characters, more than the 32767 it can have.", e.Message);
	}

	/// <summary>
	/// Reads a sheet part every way a reader can (as it is; hidden rows and columns skipped, merged cells filled by the
	/// pre-pass, as <see cref="ExcelText.Formatted"/>), and reads its dimension, within the time limit: each must read, or
	/// throw <see cref="CsvFormatException"/> naming the cell, row or sheet with the part and byte, or
	/// <see cref="InvalidDataException"/> naming the part and byte, or a limit. Then reads it as it is under a budget that
	/// most sheets' charges pass: it must read as without one, throw what that read threw, or trip the budget.
	/// </summary>
	/// <param name="input">What the input is, for a failure.</param>
	/// <param name="part">The part.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="windowSize">The size the records' window starts at.</param>
	/// <returns>Whether every read without a budget read.</returns>
	private static async Task<bool> EndsAsync(string input, byte[] part, bool async, int windowSize) => await TimedAsync(input, async () =>
	{
		var plain = await ReadAsync(part, async, windowSize);
		var errors = new List<Exception?> { plain, await ReadAsync(part, async, windowSize, hidden: true) };
		try
		{
			var merged = await MergedAsync(part, async, windowSize);
			errors.Add(await ReadAsync(part, async, windowSize, merged: merged));
		}
		catch (Exception e) when (e is CsvFormatException or InvalidDataException)
		{
			errors.Add(e);
		}

		try
		{
			using var source = await XlsbPackage.OpenAsync(XlsbPackage.Sheet(part), async, null, windowSize);
			await Packages.Run(async, a => source.ReadDimensionAsync(source.Sheets[0], Packages.Limits, a, CancellationToken.None));
		}
		catch (InvalidDataException e)
		{
			errors.Add(e);
		}

		foreach (var error in errors.OfType<Exception>())
		{
			AssertNamesWhere(input, error);
		}

		var budgeted = await ReadAsync(part, async, windowSize, allowance: BudgetAllowance);
		if (budgeted is null || !budgeted.Message.Contains("ExcelReaderOptions.MaxUncompressedSize"))
		{
			Assert.True(budgeted?.Message == plain?.Message, $"{input}: under a budget, {budgeted?.Message ?? "read"}; without one, {plain?.Message ?? "read"}");
		}

		return errors.All(e => e is null);
	});

	/// <summary>
	/// Opens a package whose sheet has a table part, within the time limit: it must open, or throw
	/// <see cref="InvalidDataException"/> naming the table's part and the byte.
	/// </summary>
	/// <param name="input">What the input is, for a failure.</param>
	/// <param name="table">The table part.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="windowSize">The size the records' window starts at.</param>
	/// <returns>The table opened (its name, block, header and totals rows, and columns), or <see langword="null"/> when the open failed.</returns>
	private static async Task<string?> TableEndsAsync(string input, byte[] table, bool async, int windowSize) => await TimedAsync(input, async () =>
	{
		try
		{
			using var source = await XlsbPackage.OpenAsync(XlsbPackage.Sheet(SheetOf(Row(0))).WithTable(PartName, table), async, null, windowSize);
			var part = Assert.Single(source.Sheets[0].Tables);

			return $"{part.Name} {part.Range} {part.HeaderRowCount} {part.TotalsRowCount} {string.Join("|", part.Columns)}";
		}
		catch (InvalidDataException e)
		{
			Assert.True(TableError.IsMatch(e.Message), $"{input}: {e.Message}");

			return null;
		}
	});

	/// <summary>Fails unless an error names where it is: the cell, row or sheet with the part and byte, the part and byte, or a limit.</summary>
	/// <param name="input">What the input is, for a failure.</param>
	/// <param name="error">The error.</param>
	private static void AssertNamesWhere(string input, Exception error)
	{
		var named = error is CsvFormatException ? SheetError.IsMatch(error.Message) : PartError.IsMatch(error.Message) || LimitError.IsMatch(error.Message);
		Assert.True(named, $"{input}: {error.GetType().Name}: {error.Message}");
	}

	/// <summary>Runs a read on a thread of the pool within the time limit, and fails with the input and any other exception it throws.</summary>
	/// <typeparam name="T">What the read returns.</typeparam>
	/// <param name="input">What the input is, for a failure.</param>
	/// <param name="read">The read.</param>
	/// <returns>What the read returned.</returns>
	private static async Task<T> TimedAsync<T>(string input, Func<Task<T>> read)
	{
		var run = Task.Run(read);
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

	/// <summary>Reads a sheet part to its end, and gives the sheet's error, if any.</summary>
	/// <param name="part">The part.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="windowSize">The size the records' window starts at.</param>
	/// <param name="hidden">Whether hidden rows and columns are skipped, and the cells formatted.</param>
	/// <param name="merged">The merged ranges to fill, or <see langword="null"/>.</param>
	/// <param name="allowance">
	/// The bytes a budget allows beyond the part's own, which the scanner's charges count toward through the part's stream,
	/// as an open's do; <see langword="null"/> for no budget.
	/// </param>
	/// <returns>The error, or <see langword="null"/> when it read.</returns>
	private static async Task<Exception?> ReadAsync(byte[] part, bool async, int windowSize, bool hidden = false, MergedCells? merged = null, long? allowance = null)
	{
		using var archive = allowance is null ? null : await BudgetPackage.OpenAsync(false);
		Stream stream = archive is null ? new MemoryStream(part) : new LimitedReadStream(new MemoryStream(part), archive, PartName, long.MaxValue, archive.Guard.Total + part.Length + allowance!.Value);
		var formatter = hidden ? new CellFormatter(StyleTable.Empty, DisplayCulture.Invariant, false) : null;
		using var scanner = new XlsbSheetScanner(
			new Biff12Records(stream, PartName, 1 << 20, windowSize), "Data", Strings, StyleTable.Empty, !hidden, stream as LimitedReadStream, ExcelErrorCells.Text,
			hidden || merged is not null ? SheetLayout.Sheet : null, hidden, hidden, merged, formatter);
		try
		{
			await Sheets.FillAllAsync(scanner, new Captured(7), async);

			return null;
		}
		catch (Exception e) when (e is CsvFormatException or InvalidDataException)
		{
			return e;
		}
	}

	/// <summary>A sheet part of one row and a <c>BrtShrFmla</c> at each cell (k, k) of a diagonal, each with an empty formula.</summary>
	/// <param name="count">The number of groups.</param>
	/// <returns>The part's bytes.</returns>
	private static byte[] Diagonal(int count) =>
		SheetOf([Row(0), .. Enumerable.Range(0, count).Select(k => Raw(Biff12Type.SharedFormula, Concat(XlsbSheets.Area(k, k, k, k), new FormulaBuilder().Parsed())))]);

	/// <summary>Reads a sheet part to its end with formulas as text, and gives the sheet's error, if any.</summary>
	/// <param name="part">The part.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>The error, or <see langword="null"/> when it read.</returns>
	private static async Task<Exception?> FormulasAsync(byte[] part, bool async)
	{
		using var scanner = new XlsbSheetScanner(
			new Biff12Records(new MemoryStream(part), PartName, 1 << 20), "Data", Strings, StyleTable.Empty, true, null, formulas: new SheetFormulas(Formulas, 0, 1 << 24));
		try
		{
			await Sheets.FillAllAsync(scanner, new Captured(7), async);

			return null;
		}
		catch (Exception e) when (e is CsvFormatException or InvalidDataException)
		{
			return e;
		}
	}

	/// <summary>Finds a sheet part's merged ranges by the pre-pass.</summary>
	/// <param name="part">The part.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="windowSize">The size the records' window starts at.</param>
	/// <param name="maxSize">The window's and the ranges' limit.</param>
	/// <returns>The ranges, or <see langword="null"/>.</returns>
	private static async Task<MergedCells?> MergedAsync(byte[] part, bool async, int windowSize, long maxSize = 1 << 20)
	{
		using var records = new Biff12Records(new MemoryStream(part), PartName, maxSize, windowSize);

		return await XlsbMergedCells.ReadAsync(records, "Data", maxSize, async, CancellationToken.None);
	}

	/// <summary>The shared strings of <c>messy.xlsb</c>.</summary>
	/// <returns>The strings.</returns>
	private static SharedStrings MessyStrings()
	{
		using var source = XlsbPackage.OpenFileAsync("excel/messy.xlsb", false).GetAwaiter().GetResult();

		return SyncOrAsync.Result(source.LoadSharedStringsAsync(Packages.Limits, false, CancellationToken.None));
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

	/// <summary>What <see cref="CountingTarget"/> counts, and the room it lends, allocated once.</summary>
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
}
