using System.Globalization;
using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Package;
using static CsvHelper.Excel.Tests.Sheet.Assembler.Spec;

namespace CsvHelper.Excel.Tests.Sheet.Assembler;

/// <summary>
/// The placement suite over format-neutral sheets (Phase 10's recommendation 30): the placement cases of
/// <see cref="SheetScannerTests"/>, <see cref="AreaScannerTests"/>, <see cref="HiddenScannerTests"/>,
/// <see cref="MergedScannerTests"/>, <see cref="StyledScannerTests"/> and <see cref="HeaderSearchTests"/> as
/// <see cref="SheetSpec"/>s, with the records, styles, errors and charges those tests expect, and the hidden-state table of
/// Phase 10's "Checked on 2026-11-20", item 2. Each case is read by <see cref="SheetScanner"/> (as <c>.xlsx</c>) and by
/// <see cref="RowAssembler"/> (as the fake format) in every <see cref="AssemblyMode"/>, and the two must give the same
/// outcome (<see cref="Assembled"/>). The XML forms of those tests (references, white space, entities, namespaces,
/// attribute spellings, rows and cells without <c>r</c>, formulas as text) stay with them: they are <c>.xlsx</c>'s alone.
/// </summary>
public class AssemblerSuiteTests
{
	/// <summary>The styles of <see cref="FormattedTextTests.Formats"/>: dates, durations, and formats with text sections.</summary>
	private static readonly StyleTable Styles = FormattedTextTests.Book("").LoadStylesAsync(false).GetAwaiter().GetResult();

	/// <summary>The shared strings of <see cref="FormattedTextTests.Book"/>.</summary>
	private static readonly SharedStrings BookStrings = Sheets.Strings("pear", "xyz", "");

	/// <summary>The places of the many formats' tables at which a format changes text, as <see cref="StyledScannerTests"/> has them.</summary>
	private const int Period = CellFormatter.MaxCompiledFormats / 8;

	/// <summary>A report: a title and a note above the header at row 4 (row 3 missing), and a note beside the data in <c>F5</c>.</summary>
	private static readonly SheetSpec Report = Rows(
		Row(1, T("A1", "Orders by region")), Row(2, T("A2", "Printed today")), Row(4, T("B4", "Name"), T("C4", "Quantity"), T("D4", "Price")),
		Row(5, T("B5", "apple"), N("C5", "3"), N("D5", "1.5"), T("F5", "note")), Row(6, T("B6", "pear"), N("C6", "10"), N("D6", "0.25")));

	/// <summary>The report's records from its header row.</summary>
	private static readonly string[] ReportRecords = ["4: Name | Quantity | Price", "5: apple | number:3 | number:1.5", "6: pear | number:10 | number:0.25"];

	/// <summary>The tables of many formats, by name.</summary>
	public static TheoryData<string> ManyFormatTables => new() { "at the cap", "at the cap, plain", "past the cap", "past the cap, plain" };

	[Fact]
	public async Task ReadsExcelsShape()
	{
		var strings = Sheets.Strings("Name", "Amount", "Paid", "apple");
		var spec = Rows(Row(1, S("A1", 0), S("B1", 1), S("C1", 2)), Row(2, S("A2", 3), N("B2", "1.5", 1), B("C2", true)));

		Assert.Equal(["1: Name | Amount | Paid", "2: apple | number:1.5 | bool:1"], await Assembled.ReadAsync(spec, strings: strings));
	}

	[Fact]
	public async Task ReadsEveryKindOfCell()
	{
		var spec = Rows(
			Row(1, N("A1", "42"), N("B1", "-1.5E-05")), Row(2, S("A2", 0)), Row(3, T("A3", "text")), Row(5, B("A5", true), B("B5", false)),
			Row(6, E("A6", "#N/A"), E("B6", "#DIV/0!")));

		Assert.Equal(
			["1: number:42 | number:-1.5E-05", "2: shared | ()", "3: text | ()", "5: bool:1 | bool:0", "6: error:#N/A | error:#DIV/0!"],
			await Assembled.ReadAsync(spec, strings: Sheets.Strings("shared")));
	}

	[Fact]
	public async Task LeavesValuelessCellsOut()
	{
		var spec = Rows(
			Row(1, Blank("A1", 2), N("B1", "1"), Blank("C1"), T("E1", ""), N("F1", "2"), T("G1", ""), S("H1", 0), N("I1", ""), Blank("L1", 0)),
			Row(2, S("A2", 1), T("B2", "")));

		Assert.Equal(["1: () | number:1 | () | () | () | number:2", "2: x | () | () | () | () | ()"], await Assembled.ReadAsync(spec, strings: Sheets.Strings("", "x")));
	}

	[Fact]
	public async Task PlacesCellsByTheirColumns()
	{
		var spec = Rows(Row(3, N("C3", "1"), N("E3", "2")), Row(4, N("B4", "3")), Row(7, N("A7", "4"), N("B7", "5")));

		Assert.Equal(["3: () | () | number:1 | () | number:2", "4: () | number:3 | () | () | ()", "7: number:4 | number:5 | () | () | ()"], await Assembled.ReadAsync(spec));
	}

	[Fact]
	public async Task ReadsTheLastColumn()
	{
		var spec = Rows(Row(1, N("XFD1", "1")), Row(2, N("A2", "2")));
		var gaps = string.Concat(Enumerable.Repeat("() | ", CellReference.MaxColumns - 1));

		Assert.Equal([$"1: {gaps}number:1", $"2: number:2 | {gaps.Substring(0, gaps.Length - 3)}"], await Assembled.ReadAsync(spec));
	}

	[Fact]
	public async Task PadsRowsToTheFirstRecordWithAValue()
	{
		var spec = Rows(
			Row(1, Blank("A1")), Row(2, T("A2", "a"), T("B2", "b"), T("C2", "c")), Row(3, N("A3", "1")), Row(4, N("A4", "1"), N("D4", "4")),
			Row(5, N("B5", "2"), Blank("C5"), Blank("D5")), Row(6));
		string[] rows = ["2: a | b | c", "3: number:1 | () | ()", "4: number:1 | () | () | number:4", "5: () | number:2 | ()"];

		Assert.Equal(rows, await Assembled.ReadAsync(spec));
		Assert.Equal(["1: ()", .. rows, "6: ()"], await Assembled.ReadAsync(spec, skipEmptyRows: false));
	}

	[Fact]
	public async Task KeepsEveryRowWhenEmptyRowsAreKept()
	{
		var spec = Rows(Row(2, N("A2", "1")), Row(5, Blank("A5")), Row(6), Row(9, N("B9", "2")), Row(10));

		Assert.Equal(["2: number:1", "9: () | number:2"], await Assembled.ReadAsync(spec));
		Assert.Equal(
			["1: ()", "2: number:1", "3: ()", "4: ()", "5: ()", "6: ()", "7: ()", "8: ()", "9: () | number:2", "10: ()"],
			await Assembled.ReadAsync(spec, skipEmptyRows: false));
	}

	[Fact]
	public async Task ReadsNoRecordsWithoutRows()
	{
		Assert.Empty(await Assembled.ReadAsync(Rows()));
		Assert.Empty(await Assembled.ReadAsync(Rows(), skipEmptyRows: false));
		Assert.Empty(await Assembled.ReadAsync(Rows(Row(3), Row(4, Blank("A4")))));
	}

	[Theory]
	[InlineData(5, 3, "Data!3:3", "it is not after the row before it, 5: rows must be in order")]
	[InlineData(5, 5, "Data!5:5", "it is not after the row before it, 5: rows must be in order")]
	public async Task ThrowsForRowsOutOfOrder(int first, int second, string location, string detail)
	{
		var spec = Rows(Row(first, N($"A{first}", "1")), Row(second, N($"A{second}", "2")));

		var e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(spec));
		Assert.Equal($"Row {location} can't be read at byte # of #: {detail}.", Assembled.Normalize(e.Message));
		Assert.Equal(location, e.Location);
		Assert.Equal(second, e.LineNumber);
	}

	[Fact]
	public async Task ThrowsForCellsOutOfOrder()
	{
		var cases = new (SpecRow Row, string Location, string Before)[]
		{
			(Row(1, N("C1", "1"), N("B1", "2")), "Data!B1", "C1"),
			(Row(2, Blank("C2", 0), N("C2", "2")), "Data!C2", "C2"),
			(Row(3, N("A3", "1"), N("B3", "2"), N("A3", "3")), "Data!A3", "B3"),
		};

		foreach (var (row, location, before) in cases)
		{
			var e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(Rows(row)));
			Assert.Equal($"Cell {location} can't be read at byte # of #: it is not after the cell before it, {before}: a row's cells must be in column order.", Assembled.Normalize(e.Message));
			Assert.Equal(location, e.Location);
			Assert.Equal(row.Number, e.LineNumber);
		}
	}

	[Fact]
	public async Task ThrowsForRowsAndColumnsOutsideTheGrid()
	{
		foreach (var (row, number) in new[] { (Row(0), 0L), (Row(1048577, N("A1", "1")), 1048577L) })
		{
			var e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(Rows(row)));
			Assert.Equal($"Sheet Data can't be read at byte # of #: its row number, {number}, is not one of a sheet's (1 to 1048576).", Assembled.Normalize(e.Message));
			Assert.Null(e.Location);
			Assert.Equal(0, e.LineNumber);
		}

		// A cell after XFD: in .xlsx one without r, which follows the cell before.
		var past = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(Rows(Row(1, N("XFD1", "1"), new SpecCell(CellReference.MaxColumns, SpecKind.Number, "2", 0)))));
		Assert.Equal("Row Data!1:1 can't be read at byte # of #: it is past the last column, XFD.", Assembled.Normalize(past.Message));
		Assert.Equal("Data!1:1", past.Location);
	}

	[Fact]
	public async Task ThrowsForSharedStringsThatAreNotThere()
	{
		var cases = new (int Index, SharedStrings Strings, string Detail)[]
		{
			(1, Sheets.Strings("a"), "it is shared string 1, past the last of test.xml, 0"),
			(2, Sheets.Strings(), "it is shared string 2, and test.xml has no strings"),
			(0, SharedStrings.Empty, "it is shared string 0, and the workbook has no shared strings"),
			(-1, Sheets.Strings("a"), "its value, \"-1\", is not a shared string index"),
			(999999999, Sheets.Strings("a"), "it is shared string 999999999, past the last of test.xml, 0"),
		};

		foreach (var (index, strings, detail) in cases)
		{
			var e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(Rows(Row(2, N("A2", "1"), S("B2", index))), strings: strings));
			Assert.Equal($"Cell Data!B2 can't be read at byte # of #: {detail}.", Assembled.Normalize(e.Message));
			Assert.Equal("Data!B2", e.Location);
			Assert.Equal(2, e.LineNumber);
		}
	}

	[Fact]
	public async Task QuotesTheSheetNameInLocations()
	{
		var spec = Rows(Row(1, N("C1", "1"), N("B1", "2")));

		foreach (var (name, quoted) in new[] { ("Q1 Orders", "'Q1 Orders'"), ("Bob's", "'Bob''s'"), ("A1", "'A1'"), ("Data_2", "Data_2") })
		{
			var e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(spec, sheetName: name));
			Assert.Equal($"{quoted}!B1", e.Location);
			Assert.StartsWith($"Cell {quoted}!B1 can't be read", e.Message);
		}
	}

	[Fact]
	public async Task CountsGapFieldsTowardTheUncompressedSize()
	{
		var spec = Rows([.. Enumerable.Range(1, 20).Select(n => Row(n, N($"XFD{n}", "1")))]);
		var gaps = 20L * (CellReference.MaxColumns - 1);

		Assert.Equal(gaps, (await Assembled.ReadChargedAsync(spec, null, true, null, "Data", false, 1L << 30)).Charged);
		Assert.Equal(20, (await Assembled.ReadChargedAsync(spec, null, true, null, "Data", false, gaps)).Records.Count);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Assembled.ReadChargedAsync(spec, null, true, null, "Data", false, gaps - 1));
		Assert.Contains("takes the workbook past ExcelReaderOptions.MaxUncompressedSize", e.Message);
	}

	[Fact]
	public async Task CountsPaddingAndMissingRowsTowardTheUncompressedSize()
	{
		// 3 gap fields in row 1, 8 missing rows, and 4 fields of padding in row 10.
		var spec = Rows(Row(1, N("A1", "1"), N("E1", "5")), Row(10, N("A10", "1")));
		var (records, charged) = await Assembled.ReadChargedAsync(spec, null, false, null, "Data", false, 1L << 30);
		Assert.Equal(10, records.Count);
		Assert.Equal(15, charged);

		// A million missing rows stop at the limit, not after they are all written.
		var far = Rows(Row(1048576, N("A1", "1")));
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Assembled.ReadChargedAsync(far, null, false, null, "Data", false, 1000));
		Assert.Contains("ExcelReaderOptions.MaxUncompressedSize", e.Message);
		Assert.Single((await Assembled.ReadChargedAsync(far, null, true, null, "Data", false, 1000)).Records);
	}

	[Fact]
	public async Task ReadsTheAreasRowsAndColumns()
	{
		var spec = Rows([.. Enumerable.Range(1, 6).Select(r => Row(r, "ABCDE"))]);

		Assert.Equal(["2: B2 | C2 | D2", "3: B3 | C3 | D3", "4: B4 | C4 | D4"], await Assembled.ReadAsync(spec, CellReading.Area("B2:D4")));
		Assert.Equal(["5: A5 | B5 | C5 | D5 | E5", "6: A6 | B6 | C6 | D6 | E6"], await Assembled.ReadAsync(spec, CellReading.Area("5:9")));
		Assert.Equal([.. Enumerable.Range(1, 6).Select(r => $"{r}: E{r}")], await Assembled.ReadAsync(spec, CellReading.Area("E:XFD")));
		Assert.Empty(await Assembled.ReadAsync(spec, CellReading.Area("F1:G6")));
		Assert.Empty(await Assembled.ReadAsync(spec, CellReading.Area("A7:E9")));
	}

	[Fact]
	public async Task PlacesFieldsFromTheAreasFirstColumn()
	{
		var spec = Rows(Row(1, "BCDE"), Row(2, "D"), Row(3, "AF"), Row(4, "ABCDEF"), Row(5, "C"));

		Assert.Equal(["1: B1 | C1 | D1 | E1", "2: () | () | D2 | ()", "4: B4 | C4 | D4 | E4", "5: () | C5 | () | ()"], await Assembled.ReadAsync(spec, CellReading.Area("B1:E5")));
		Assert.Equal(
			["1: B1 | C1 | D1 | E1", "2: () | () | D2 | ()", "3: ()", "4: B4 | C4 | D4 | E4", "5: () | C5 | () | ()"],
			await Assembled.ReadAsync(spec, CellReading.Area("B1:E5"), skipEmptyRows: false));
		Assert.Equal(["4: C4 | D4", "5: C5 | ()"], await Assembled.ReadAsync(spec, CellReading.Area("C4:D5")));
	}

	[Fact]
	public async Task WritesMissingRowsOnlyInTheArea()
	{
		var spec = Rows(Row(1, "A"), Row(2, "A"), Row(4, "A"), Row(6, "A"), Row(8, "A"));
		var expected = new[] { "3: ()", "4: A4", "5: ()", "6: A6" };

		Assert.Equal(expected, await Assembled.ReadAsync(spec, CellReading.Area("A3:B6"), skipEmptyRows: false));
		Assert.Equal(expected, await Assembled.ReadAsync(spec, CellReading.Area("A3:B7"), skipEmptyRows: false));
		Assert.Equal(["4: A4", "6: A6"], await Assembled.ReadAsync(spec, CellReading.Area("A3:B7")));
		Assert.Equal(["8: A8"], await Assembled.ReadAsync(spec, CellReading.Area("A8:A1048576"), skipEmptyRows: false));
	}

	[Fact]
	public async Task ReadsNothingAfterTheFirstRowBelowTheArea()
	{
		var spec = Rows(Row(1, "A"), Row(2, "A"), Row(5, "A"), Row(6, "A"));

		Assert.Equal(["1: A1", "2: A2"], await Assembled.ReadAsync(spec, CellReading.Area("A1:A4")));
		Assert.Equal(["1: A1", "2: A2", "5: A5"], await Assembled.ReadAsync(spec, CellReading.Area("A1:A5")));
	}

	[Fact]
	public async Task ReadsAnAreaWithoutRows()
	{
		var spec = Rows(Row(1, "AB"), Row(2, "AB"));

		Assert.Empty(await Assembled.ReadAsync(spec, new CellReading(layout: new SheetLayout(2, 1, 0, 1))));
		Assert.Empty(await Assembled.ReadAsync(spec, new CellReading(layout: new SheetLayout(2, 1, 0, 1)), skipEmptyRows: false));
		Assert.Equal(["1: X | Y"], await Assembled.ReadAsync(spec, new CellReading(layout: new SheetLayout(2, 1, 0, 1), held: HeldRecord.Names(["X", "Y"], 0, 2, 1))));
	}

	[Fact]
	public async Task WritesTheHeldRecordFirst()
	{
		var spec = Rows(Row(1, "ABCD"), Row(2, "AB"), Row(4, "C"));
		var shown = CellReading.Area("A2:D4", held: HeldRecord.Names(["Id", "", "Name"], 0, 4, 1));

		Assert.Equal(["1: Id | () | Name | ()", "2: A2 | B2 | () | ()", "4: () | () | C4 | ()"], await Assembled.ReadAsync(spec, shown));
		Assert.Equal(["1: Id | () | Name | ()", "2: A2 | B2 | () | ()", "3: ()", "4: () | () | C4 | ()"], await Assembled.ReadAsync(spec, shown, skipEmptyRows: false));
		Assert.Equal(["0: X | Y", "2: A2 | B2"], await Assembled.ReadAsync(spec, CellReading.Area("A2:B4", held: HeldRecord.Names(["X", "Y", "Z"], 0, 2, 0))));
	}

	[Fact]
	public async Task LeavesCellsOutsideTheAreaUndecoded()
	{
		// A shared string past the table throws only in a cell that is decoded.
		var spec = Rows(Row(1, S("A1", 9), T("B1", "b")), Row(2, S("A2", 9), T("B2", "c")), Row(3, S("B3", 9)));
		var strings = Sheets.Strings("a");

		Assert.Equal(["1: b", "2: c"], await Assembled.ReadAsync(spec, CellReading.Area("B1:B2"), strings: strings));
		var e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(spec, CellReading.Area("B1:B3"), strings: strings));
		Assert.Equal("Data!B3", e.Location);
	}

	[Fact]
	public async Task NamesTheCellsOfErrorsInTheArea()
	{
		var e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(Rows(Row(2, N("A2", "1"), S("C2", 5))), CellReading.Area("B1:C3"), strings: Sheets.Strings("a")));
		Assert.Equal("Data!C2", e.Location);

		// Cells and rows are checked for order outside the area too.
		e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(Rows(Row(2, N("F2", "1"), N("E2", "2"))), CellReading.Area("A1:B3")));
		Assert.Equal("Data!E2", e.Location);
		e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(Rows(Row(3, N("A3", "1")), Row(2, N("A2", "2"))), CellReading.Area("A5:B6")));
		Assert.StartsWith("Row Data!2:2 can't be read", e.Message);
	}

	[Fact]
	public async Task WritesTheMissingRowsAroundHiddenOnes()
	{
		var spec = Rows(
			Row(1, "A"), Row(4, "A").Hide(), Row(6, "A"), Row(7).Hide(), Row(9, "AB"), Row(12, "A").Hide(), Row(13).Hide(), Row(14, "A"), Row(15).Hide(),
			Row(16, "A"));
		var reading = CellReading.Hidden(rows: true, columns: false);

		Assert.Equal(
			["1: A1", "2: ()", "3: ()", "5: ()", "6: A6", "8: ()", "9: A9 | B9", "10: ()", "11: ()", "14: A14", "16: A16"],
			await Assembled.ReadAsync(spec, reading, skipEmptyRows: false));
		Assert.Equal(["1: A1", "6: A6", "9: A9 | B9", "14: A14", "16: A16"], await Assembled.ReadAsync(spec, reading));
		Assert.Equal(["5: ()", "6: A6", "8: ()", "9: A9"], await Assembled.ReadAsync(spec, CellReading.Hidden(true, false, "A5:A9"), skipEmptyRows: false));
	}

	[Fact]
	public async Task HidesTheRowsTheFileLacks()
	{
		var rows = new[] { Row(2), Row(4, "A"), Row(5, "A").Hide(), Row(7, "A").Tall(15) };
		var hiding = Rows(rows) with { MissingRowsHidden = true };
		var reading = CellReading.Hidden(rows: true, columns: false);

		Assert.Equal(["2: ()", "4: A4", "7: A7"], await Assembled.ReadAsync(hiding, reading, skipEmptyRows: false));
		Assert.Equal(["4: A4", "7: A7"], await Assembled.ReadAsync(hiding, reading));

		// Read as any other when hidden rows aren't skipped, hidden columns or not.
		string[] all = ["1: ()", "2: ()", "3: ()", "4: A4", "5: A5", "6: ()", "7: A7"];
		Assert.Equal(all, await Assembled.ReadAsync(hiding, skipEmptyRows: false));
		Assert.Equal(all, await Assembled.ReadAsync(hiding, CellReading.Hidden(rows: false, columns: true), skipEmptyRows: false));

		Assert.Equal(["1: ()", "2: ()", "3: ()", "4: A4", "6: ()", "7: A7"], await Assembled.ReadAsync(Rows(rows), reading, skipEmptyRows: false));
	}

	[Fact]
	public async Task HidesTheColumnsNoColumnRecordCovers()
	{
		var row = Row(1, "ABCDEFGHIJ");
		var reading = CellReading.Hidden(rows: false, columns: true);

		Assert.Equal(["1: B1 | D1"], await Assembled.ReadAsync(Rows(row).WithColumns(Col("B", "B"), Col("D", "D")) with { UncoveredColumnsHidden = true }, reading));
		Assert.Equal(["1: A1 | B1 | D1 | E1 | F1 | G1 | H1 | I1 | J1"], await Assembled.ReadAsync(Rows(row).WithColumns(Col("C", "C", width: 0)), reading));

		// As Excel writes a sheet whose columns are hidden from H to the last.
		var excel = Rows(row).WithColumns(Col("A", "G", width: 8.88671875), Col("H", "XFD", hidden: true, width: 0)) with { UncoveredColumnsHidden = true };
		Assert.Equal(["1: A1 | B1 | C1 | D1 | E1 | F1 | G1"], await Assembled.ReadAsync(excel, reading));
	}

	[Fact]
	public async Task LetsTheLastColumnRecordDecide()
	{
		var row = Row(1, "ABCDEF");
		var cases = new (SpecColumn[] Columns, string Record)[]
		{
			// Overlapping: the later record decides for the columns it covers.
			([Col("B", "D", hidden: true), Col("C", "C")], "1: A1 | C1 | E1 | F1"),
			([Col("C", "C"), Col("B", "D", hidden: true)], "1: A1 | E1 | F1"),

			// Out of order.
			([Col("C", "C", hidden: true), Col("B", "B", hidden: true)], "1: A1 | D1 | E1 | F1"),
			([Col("B", "B", hidden: true), Col("E", "E", hidden: true)], "1: A1 | C1 | D1 | F1"),

			// A last column past the grid's is its last, as Excel takes an .xls ColInfo's 256 and an .xlsx col's max.
			([new SpecColumn(2, CellReference.MaxColumns, true, 9)], "1: A1 | B1"),
			([Col("A", "XFD", hidden: true), Col("F", "F")], "1: F1"),
		};

		foreach (var (columns, record) in cases)
		{
			Assert.Equal([record], await Assembled.ReadAsync(Rows(row).WithColumns(columns), CellReading.Hidden(rows: false, columns: true)));
		}
	}

	[Fact]
	public async Task RejectsColumnRecordsExcelCantOpen()
	{
		// A last column before the first, and a first column outside the grid, before it or past it: the sheet's error, with
		// SheetScanner's messages for a col's min and max (BIFF12's, whose exception is thrown, in a BrtColInfo's words, the
		// same once normalized), alone or after a good record. As .xlsx reads cols only when hidden columns are skipped, the
		// records aren't read, or checked, otherwise.
		var row = Row(1, "A");
		var cases = new (SpecColumn Column, string Detail)[]
		{
			(new SpecColumn(5, 3, false, 9), "a col's max, 4, is before its min, 6"),
			(new SpecColumn(2, 1, true, 0), "a col's max, 2, is before its min, 3"),
			(new SpecColumn(CellReference.MaxColumns, CellReference.MaxColumns + 6, false, 9), "the attribute min=\"16385\" is not a column's number (1 to 16384)"),
			(new SpecColumn(-1, 2, true, 9), "the attribute min=\"0\" is not a column's number (1 to 16384)"),
			(new SpecColumn(20000, 3, true, 9), "the attribute min=\"20001\" is not a column's number (1 to 16384)"),
		};

		foreach (var (column, detail) in cases)
		{
			foreach (var spec in new[] { Rows(row).WithColumns(column), Rows(row).WithColumns(Col("B", "C", hidden: true), column) })
			{
				var e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(spec, CellReading.Hidden(rows: false, columns: true)));
				Assert.Equal($"Sheet Data can't be read at byte # of #: {detail}.", Assembled.Normalize(e.Message));
				Assert.Contains("a BrtColInfo's ", e.Message);
				Assert.Null(e.Location);
				Assert.Equal(0, e.LineNumber);

				Assert.Equal(["1: A1"], await Assembled.ReadAsync(spec));
				Assert.Equal(["1: A1"], await Assembled.ReadAsync(spec, CellReading.Hidden(rows: true, columns: false)));
				Assert.Equal(["1: A1"], await Assembled.ReadAsync(spec, CellReading.Merged()));
			}
		}
	}

	[Fact]
	public async Task PlacesFieldsOnTheShownColumns()
	{
		var spec = Rows(Row(1, "ABDE"), Row(2, "AE"), Row(3, "B"), Row(4, "C"), Row(5, "CD")).WithColumns(Col("C", "C", hidden: true, width: 0));
		var reading = CellReading.Hidden(rows: false, columns: true);

		Assert.Equal(["1: A1 | B1 | D1 | E1", "2: A2 | () | () | E2", "3: () | B3 | () | ()", "5: () | () | D5 | ()"], await Assembled.ReadAsync(spec, reading));
		Assert.Equal(
			["1: A1 | B1 | D1 | E1", "2: A2 | () | () | E2", "3: () | B3 | () | ()", "4: ()", "5: () | () | D5 | ()"],
			await Assembled.ReadAsync(spec, reading, skipEmptyRows: false));
		Assert.Equal(["1: B1 | D1", "3: B3 | ()", "5: () | D5"], await Assembled.ReadAsync(spec, CellReading.Hidden(false, true, "B1:D5")));
		Assert.Equal(["1: D1 | E1", "2: () | E2", "5: D5 | ()"], await Assembled.ReadAsync(spec, CellReading.Hidden(false, true, "C:E")));
		Assert.Empty(await Assembled.ReadAsync(spec, CellReading.Hidden(false, true, "C1:C5")));
	}

	[Fact]
	public async Task LeavesHiddenCellsUndecoded()
	{
		var spec = Rows(Row(1, T("A1", "a"), S("B1", 9)), Row(2, S("A2", 9)).Hide()).WithColumns(Col("B", "B", hidden: true, width: 0));
		var strings = Sheets.Strings("a");

		Assert.Equal(["1: a"], await Assembled.ReadAsync(spec, CellReading.Hidden(rows: true, columns: true), strings: strings));
		var e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(spec, CellReading.Hidden(rows: false, columns: true), strings: strings));
		Assert.Equal("Data!A2", e.Location);
		e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(spec, CellReading.Hidden(rows: true, columns: false), strings: strings));
		Assert.Equal("Data!B1", e.Location);
	}

	[Fact]
	public async Task ReadsWhatExcelShows()
	{
		// Excel's shapes from the probes: a filter's hidden rows, a collapsed group, a hidden column D, every column from H
		// hidden, and every row below 9 hidden, with the rows up to 9 written empty.
		var spec = Rows(
				Row(1, "ABCDEH"), Row(2, "ABCDE").Hide(), Row(3, "ABCDE"), Row(4, "ABCDE").Hide(), Row(5, "ABCDE"), Row(7), Row(8), Row(9))
			.WithColumns(Col("A", "C", width: 8.88671875), Col("D", "D", hidden: true, width: 0), Col("E", "G", width: 8.88671875), Col("H", "XFD", hidden: true, width: 8.88671875))
			with { UncoveredColumnsHidden = true, MissingRowsHidden = true };

		Assert.Equal(
			["1: A1 | B1 | C1 | E1", "3: A3 | B3 | C3 | E3", "5: A5 | B5 | C5 | E5", "7: ()", "8: ()", "9: ()"],
			await Assembled.ReadAsync(spec, CellReading.Hidden(rows: true, columns: true), skipEmptyRows: false));
		Assert.Equal(
			["1: A1 | B1 | C1 | D1 | E1 | () | () | H1", "2: A2 | B2 | C2 | D2 | E2 | () | () | ()", "3: A3 | B3 | C3 | D3 | E3 | () | () | ()",
			"4: A4 | B4 | C4 | D4 | E4 | () | () | ()", "5: A5 | B5 | C5 | D5 | E5 | () | () | ()"],
			await Assembled.ReadAsync(spec));
	}

	[Fact]
	public async Task LeavesHiddenColumnsOutOfTheHeldRecord()
	{
		var column = Col("B", "B", hidden: true, width: 0);
		var spec = Rows(Row(1, "ABC"), Row(2, "ABC"), Row(3, "B")).WithColumns(column);
		var held = HeldRecord.Names(["Id", "Secret", "Name"], 0, 3, 1);

		Assert.Equal(["1: Id | Name", "2: A2 | C2"], await Assembled.ReadAsync(spec, CellReading.Hidden(false, true, "A2:C3", held: held)));
		Assert.Equal(["1: Id | Name", "2: A2 | C2", "3: ()"], await Assembled.ReadAsync(spec, CellReading.Hidden(false, true, "A2:C3", held: held), skipEmptyRows: false));
		Assert.Equal(["1: Id | Secret | Name", "2: A2 | B2 | C2", "3: () | B3 | ()"], await Assembled.ReadAsync(spec, CellReading.Area("A2:C3", held: held)));

		// A sheet without rows still writes it, in the fake format with a rows' start record or without, as BIFF8 has none.
		Assert.Equal(["1: Id | Name"], await Assembled.ReadAsync(Rows().WithColumns(column), CellReading.Hidden(false, true, "A2:C3", held: held)));
		Assert.Equal(["1: Id | Name"], await Assembled.ReadAsync(Rows().WithColumns(column) with { RowsStart = false }, CellReading.Hidden(false, true, "A2:C3", held: held)));
		Assert.Equal(["1: Id | Name", "2: A2 | C2"], await Assembled.ReadAsync(spec with { RowsStart = false }, CellReading.Hidden(false, true, "A2:C3", held: held)));
	}

	[Fact]
	public async Task HidesWhatExcelHidesInTheBinaryFormats()
	{
		// Phase 10's "Checked on 2026-11-20", item 2, as each format writes it: a row of height 0 is hidden whatever its flag
		// (in .xlsx, ht="0" with customHeight), and so is one with its flag; a column of width 0 whatever its flag; the columns
		// no record covers when the default width is 0, but not for a default width in characters of 0; the rows the file
		// lacks when the default row hides them; a record's last column past the grid clamped.
		var rows = Rows(Row(1, "AB"), Row(2, "AB").Tall(0), Row(3, "AB").Hide(), Row(4, "AB").Hide().Tall(15), Row(5, "AB").Tall(0.75), Row(6, "AB").Tall(30));
		var reading = CellReading.Hidden(rows: true, columns: true);
		Assert.Equal(["1: A1 | B1", "5: A5 | B5", "6: A6 | B6"], await Assembled.ReadAsync(rows, reading));
		Assert.Equal(["1: A1 | B1", "5: A5 | B5", "6: A6 | B6"], await Assembled.ReadAsync(rows with { MissingRowsHidden = true }, reading, skipEmptyRows: false));
		Assert.Equal(["1: A1 | B1", "2: A2 | B2", "3: A3 | B3", "4: A4 | B4", "5: A5 | B5", "6: A6 | B6"], await Assembled.ReadAsync(rows));

		var row = Row(1, "ABCDEF");
		var columns = new (SheetSpec Spec, string Record)[]
		{
			(Rows(row).WithColumns(Col("B", "B", hidden: true), Col("C", "C", width: 0), Col("D", "D", hidden: true, width: 0)), "1: A1 | E1 | F1"),
			(Rows(row).WithColumns(Col("B", "C")) with { UncoveredColumnsHidden = true }, "1: B1 | C1"),
			(Rows(row).WithColumns(Col("B", "C", width: 0)) with { CharWidthZero = true }, "1: A1 | D1 | E1 | F1"),
			(Rows(row) with { CharWidthZero = true }, "1: A1 | B1 | C1 | D1 | E1 | F1"),
			(Rows(row).WithColumns(new SpecColumn(3, CellReference.MaxColumns + 100, false, 0)), "1: A1 | B1 | C1"),

			// Excel's one oddity (x4): a record with its flag and width 0 shows beside a default width that isn't 0, which
			// Excel writes only beside a default of 0. Not emulated: hidden, as Excel's own files read.
			(Rows(row).WithColumns(Col("A", "A", hidden: true, width: 0), Col("C", "XFD", hidden: true, width: 0)), "1: B1"),
		};

		foreach (var (spec, record) in columns)
		{
			Assert.Equal([record], await Assembled.ReadAsync(spec, reading));
		}
	}

	[Fact]
	public async Task FillsEachCellOfARangeWithItsTopLeftCell()
	{
		var spec = Rows(Row(1, "ABCD"), Row(2, "AB"), Row(3, "ABDE"), Row(4, "BDE"), Row(5, "AB")).WithMerged("A1:C1", "A3:A5", "D3:E4");

		Assert.Equal(
			["1: A1 | A1 | A1 | D1", "2: A2 | B2 | () | ()", "3: A3 | B3 | () | D3 | D3", "4: A3 | B4 | () | D3 | D3", "5: A3 | B5 | () | ()"],
			await Assembled.ReadAsync(spec, CellReading.Merged()));
		Assert.Equal(
			["1: A1 | B1 | C1 | D1", "2: A2 | B2 | () | ()", "3: A3 | B3 | () | D3 | E3", "4: () | B4 | () | D4 | E4", "5: A5 | B5 | () | ()"],
			await Assembled.ReadAsync(spec));
	}

	[Fact]
	public async Task WritesFillsInColumnOrderAmongTheRowsCells()
	{
		var spec = Rows(Row(2, "ACDE"), Row(3, "BE"), Row(4)).WithMerged("C2:D3");

		Assert.Equal(["2: A2 | () | C2 | C2 | E2", "3: () | B3 | C2 | C2 | E3"], await Assembled.ReadAsync(spec, CellReading.Merged()));
		Assert.Equal(["1: ()", "2: A2 | () | C2 | C2 | E2", "3: () | B3 | C2 | C2 | E3", "4: ()"], await Assembled.ReadAsync(spec, CellReading.Merged(), skipEmptyRows: false));
	}

	[Fact]
	public async Task FillsFromTopLeftCellsOutsideTheArea()
	{
		var spec = Rows(Row(1, "ABCD"), Row(2, "ABCD"), Row(3, "ABCD"), Row(4, "ABCD"), Row(6, "ABCD"), Row(7, "ABCD")).WithMerged("A2:B3", "C1:C4", "B6:C8");
		var reading = CellReading.Merged("B2:D6");

		Assert.Equal(["2: A2 | C1 | D2", "3: A2 | C1 | D3", "4: B4 | C1 | D4", "6: B6 | B6 | D6"], await Assembled.ReadAsync(spec, reading));
		Assert.Equal(["2: A2 | C1 | D2", "3: A2 | C1 | D3", "4: B4 | C1 | D4", "5: ()", "6: B6 | B6 | D6"], await Assembled.ReadAsync(spec, reading, skipEmptyRows: false));
	}

	[Fact]
	public async Task FillsFromHiddenCells()
	{
		var spec = Rows(Row(1, "ABC"), Row(2, "ABC").Hide(), Row(3, "ABC"), Row(4, "ABC"), Row(5, "ABC").Hide())
			.WithColumns(Col("B", "B", hidden: true, width: 0))
			.WithMerged("A2:A4", "B3:C4", "A5:C6");

		Assert.Equal(["1: A1 | C1", "3: A2 | B3", "4: A2 | B3", "6: A5 | A5"], await Assembled.ReadAsync(spec, CellReading.Merged(rows: true, columns: true)));
		Assert.Equal(["1: A1 | B1 | C1", "3: A2 | B3 | B3", "4: A2 | B3 | B3", "6: A5 | A5 | A5"], await Assembled.ReadAsync(spec, CellReading.Merged(rows: true)));
		Assert.Equal(["1: A1 | C1", "2: A2 | C2", "3: A2 | B3", "4: A2 | B3", "5: A5 | A5", "6: A5 | A5"], await Assembled.ReadAsync(spec, CellReading.Merged(columns: true)));
		Assert.Equal(
			["1: A1 | B1 | C1", "2: A2 | B2 | C2", "3: A2 | B3 | B3", "4: A2 | B3 | B3", "5: A5 | A5 | A5", "6: A5 | A5 | A5"],
			await Assembled.ReadAsync(spec, CellReading.Merged()));
		Assert.Equal(["3: B3", "4: B3", "6: A5"], await Assembled.ReadAsync(spec, CellReading.Merged("C3:C6", rows: true, columns: true)));
	}

	[Fact]
	public async Task FillsNothingFromATopLeftCellWithoutAValue()
	{
		var spec = Rows(Row(1, Blank("A1"), T("B1"), T("C1")), Row(2, "ABC"), Row(3, T("B3"), T("C3")), Row(4, S("A4", 0), T("B4")))
			.WithMerged("A1:B2", "A3:B3", "A4:B5");
		var strings = Sheets.Strings("");

		Assert.Equal(["1: () | () | C1", "2: () | () | C2", "3: () | () | C3"], await Assembled.ReadAsync(spec, CellReading.Merged(), strings: strings));
		Assert.Equal(["1: () | () | C1", "2: () | () | C2", "3: () | () | C3", "4: ()"], await Assembled.ReadAsync(spec, CellReading.Merged(), skipEmptyRows: false, strings: strings));
	}

	[Fact]
	public async Task FillsTheRowsTheFileLacks()
	{
		var spec = Rows(Row(2, "AC"), Row(7, "A"), Row(9, "AB")).WithMerged("A2:B5", "A9:A12");
		var filled = new[] { "2: A2 | A2 | C2", "3: A2 | A2 | ()", "4: A2 | A2 | ()", "5: A2 | A2 | ()", "7: A7 | () | ()", "9: A9 | B9 | ()", "10: A9 | () | ()", "11: A9 | () | ()", "12: A9 | () | ()" };

		Assert.Equal(filled, await Assembled.ReadAsync(spec, CellReading.Merged()));
		Assert.Equal(["1: ()", .. filled.Take(4), "6: ()", filled[4], "8: ()", .. filled.Skip(5)], await Assembled.ReadAsync(spec, CellReading.Merged(), skipEmptyRows: false));
		Assert.Equal(filled.Take(filled.Length - 1), await Assembled.ReadAsync(spec, CellReading.Merged("A1:C11")));
		Assert.Equal(["3: A2", "4: A2"], await Assembled.ReadAsync(spec, CellReading.Merged("B3:C4")));
		Assert.Equal(["1: ()", .. filled.Take(4), "6: ()", filled[4]], await Assembled.ReadAsync(spec, CellReading.Merged("A1:C8"), skipEmptyRows: false));
	}

	[Fact]
	public async Task FillsNoRowThatTheSheetHides()
	{
		var spec = Rows(Row(2, "AC"), Row(4, "A"), Row(5, "A").Hide()).WithMerged("A2:B3", "A4:A8") with { MissingRowsHidden = true };
		var reading = CellReading.Merged(rows: true);

		Assert.Equal(["2: A2 | A2 | C2", "4: A4 | () | ()"], await Assembled.ReadAsync(spec, reading));
		Assert.Equal(["2: A2 | A2 | C2", "4: A4 | () | ()"], await Assembled.ReadAsync(spec, reading, skipEmptyRows: false));
		Assert.Equal(
			["2: A2 | A2 | C2", "3: A2 | A2 | ()", "4: A4 | () | ()", "5: A4 | () | ()", "6: A4 | () | ()", "7: A4 | () | ()", "8: A4 | () | ()"],
			await Assembled.ReadAsync(spec, CellReading.Merged()));
	}

	[Fact]
	public async Task EndsTheAreaAfterTheRowsItFills()
	{
		var spec = Rows(Row(1, "A"), Row(3, "A"), Row(20, "A"), Row(21, "A")).WithMerged("A3:A30");

		Assert.Equal(["1: A1", "3: A3", "4: A3", "5: A3", "6: A3", "7: A3", "8: A3", "9: A3", "10: A3"], await Assembled.ReadAsync(spec, CellReading.Merged("A1:A10")));
	}

	[Fact]
	public async Task LeavesCellsThatNoRangeFills()
	{
		var spec = Rows(Row(1, "ABCDE"), Row(2, "ABCDE")).WithColumns(Col("C", "C", width: 0)).WithMerged("B1", "E1:E2", "C1:C2");

		Assert.Equal(["1: A1 | B1 | D1", "2: A2 | B2 | D2"], await Assembled.ReadAsync(spec, CellReading.Merged("A1:D2", columns: true)));
		Assert.Equal(["1: A1 | B1 | C1 | D1", "2: A2 | B2 | C1 | D2"], await Assembled.ReadAsync(spec, CellReading.Merged("A1:D2")));
	}

	[Fact]
	public async Task FillsWithTheTopLeftCellsKind()
	{
		var spec = Rows(
				Row(1, N("A1", "1.5"), B("C1", true), E("E1", "#N/A"), S("G1", 0)), Row(3, N("A3", "3")), Row(4, N("A4", "1"), N("B4", "2")), Row(5, N("C5", "4")))
			.WithMerged("A1:B1", "C1:D1", "E1:F1", "G1:H1", "A3:B3", "A4:B4");
		const string Padding = " | () | () | () | () | () | ()";

		Assert.Equal(
			["1: number:1.5 | number:1.5 | bool:1 | bool:1 | error:#N/A | error:#N/A | text | text", "3: number:3 | number:3" + Padding, "4: number:1 | number:1" + Padding,
			"5: () | () | number:4 | () | () | () | () | ()"],
			await Assembled.ReadAsync(spec, CellReading.Merged(), strings: Sheets.Strings("text")));
	}

	[Fact]
	public async Task FillsWholeColumnsAndRows()
	{
		var rows = Rows(Row(1, "AB"), Row(3, "AB"), Row(6, "ABC"));

		Assert.Equal(["1: A1 | B1", "2: A1 | ()", "3: A1 | B3", "4: A1 | ()"], await Assembled.ReadAsync(rows.WithMerged("A:A"), CellReading.Merged("A1:B4")));
		Assert.Equal(["5: ()", "6: A6 | A6 | A6"], await Assembled.ReadAsync(rows.WithMerged("6:6"), CellReading.Merged("B5:D7"), skipEmptyRows: false));
	}

	[Fact]
	public async Task FillsRangesAcrossTheWordsOfTheFieldSets()
	{
		// A range over 78 fields with a cell it covers in its second word, one starting at field 64, and one at the last two columns.
		var spec = Rows(Row(1, T("A1"), T("BX1"), T("CA1")), Row(2, T("BM2"), T("XFC2")), Row(3, T("BN3"))).WithMerged("A1:BZ1", "BM2:BN3", "XFC2:XFD3");
		var wide = string.Join(" | ", Enumerable.Range(0, CellReference.MaxColumns).Select(i => i is 64 or 65 ? "BM2" : i >= CellReference.MaxColumns - 2 ? "XFC2" : "()"));

		Assert.Equal(
			["1: " + string.Join(" | ", Enumerable.Repeat("A1", 78).Append("CA1")), "2: " + wide, "3: " + wide],
			await Assembled.ReadAsync(spec, CellReading.Merged()));
	}

	[Fact]
	public async Task FillsAfterAHeldRecord()
	{
		var spec = Rows(Row(1, "AB"), Row(2, "AB"), Row(3, "B")).WithMerged("A2:A4");

		Assert.Equal(["1: x | y", "2: A2 | B2", "3: A2 | B3", "4: A2 | ()"], await Assembled.ReadAsync(spec, CellReading.Merged("A2:B5", held: HeldRecord.Names(["x", "y"], 0, 2, 1))));
	}

	[Fact]
	public async Task FillsFromASheetWithoutRows()
	{
		// No rows and no rows' start (in .xlsx, no sheetData): the merged ranges are still the sheet's, and read.
		var overlapping = Rows().WithMerged("A1:B2", "B2:C3") with { RowsStart = false };
		var e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(overlapping, CellReading.Merged()));
		Assert.Equal("Sheet Data can't be read at byte # of #: its merged cells A1:B2 and B2:C3 overlap.", Assembled.Normalize(e.Message));

		foreach (var rowsStart in new[] { true, false })
		{
			var spec = Rows().WithMerged("A1:B2", "D1:D3") with { RowsStart = rowsStart };
			Assert.Equal(["1: x | y"], await Assembled.ReadAsync(spec, CellReading.Merged("A1:B5", held: HeldRecord.Names(["x", "y"], 0, 2, 1))));
			Assert.Empty(await Assembled.ReadAsync(spec, CellReading.Merged(), skipEmptyRows: false));
		}
	}

	[Fact]
	public async Task CountsSharedStringsLongerThanTheirCellsTowardTheUncompressedSize()
	{
		// A shared string counts the bytes it has beyond its cell up to the end of its value: 100 less 24 here, and nothing
		// for one shorter than its cell. The fake format's record is as long as the .xlsx cell, so the two charge alike.
		var spec = Rows(Row(1, S("A1", 0), S("B1", 1)));
		var strings = Sheets.Strings("short", new string('x', 100));
		var beyond = 100 - "<c r=\"B1\" t=\"s\"><v>1</v>".Length;

		var (records, charged) = await Assembled.ReadChargedAsync(spec, null, true, strings, "Data", false, 1 << 20);
		Assert.Equal(["1: short | " + new string('x', 100)], records);
		Assert.Equal(beyond, charged);
		Assert.Single((await Assembled.ReadChargedAsync(spec, null, true, strings, "Data", false, beyond)).Records);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Assembled.ReadChargedAsync(spec, null, true, strings, "Data", false, beyond - 1));
		Assert.Contains("ExcelReaderOptions.MaxUncompressedSize", e.Message);

		// And at a merged range's top-left cell, captured, then at each fill.
		var merged = Rows(Row(1, S("A1", 1))).WithMerged("A1:C1");
		Assert.Equal(beyond + (2 * 100), (await Assembled.ReadChargedAsync(merged, CellReading.Merged(), true, strings, "Data", false, 1 << 20)).Charged);
	}

	[Fact]
	public async Task NamesTheCellsOfErrorsAfterFills()
	{
		var e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(Rows(Row(1, T("A1"), S("C1", 9))).WithMerged("A1:B2"), CellReading.Merged()));
		Assert.Equal("Data!C1", e.Location);

		// Cells a range covers are still checked for their order.
		e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAsync(Rows(Row(1, T("A1")), Row(2, T("B2"), T("A2"))).WithMerged("A1:B2"), CellReading.Merged()));
		Assert.Equal("Data!A2", e.Location);
		Assert.Contains("it is not after the cell before it, B2", e.Message);
	}

	[Fact]
	public async Task CountsFillsTowardTheUncompressedSize()
	{
		// Each fill but the top-left cell's own counts its bytes, and each filled missing row 1.
		var abcde = Rows(Row(1, T("A1", "abcde"))).WithMerged("A1:D3");
		const int Charges = (3 * 5) + (2 * (1 + (4 * 5)));
		var (records, charged) = await Assembled.ReadChargedAsync(abcde, CellReading.Merged(), true, null, "Data", false, 1 << 20);
		Assert.Equal(["1: abcde | abcde | abcde | abcde", "2: abcde | abcde | abcde | abcde", "3: abcde | abcde | abcde | abcde"], records);
		Assert.Equal(Charges, charged);

		// A shared string counts its bytes at each fill.
		var shared = Rows(Row(1, S("A1", 0))).WithMerged("A1:C1");
		Assert.Equal(2 * 10, (await Assembled.ReadChargedAsync(shared, CellReading.Merged(), true, Sheets.Strings("0123456789"), "Data", false, 1 << 20)).Charged);

		// And stop at the limit.
		Assert.Equal(3, (await Assembled.ReadChargedAsync(abcde, CellReading.Merged(), true, null, "Data", false, Charges)).Records.Count);
		await Assert.ThrowsAsync<InvalidDataException>(() => Assembled.ReadChargedAsync(abcde, CellReading.Merged(), true, null, "Data", false, Charges - 1));
	}

	[Fact]
	public async Task GivesStylesToTheFieldsWhoseTextTheirFormatCanChange()
	{
		var spec = Rows(
			Row(1, T("A1", "Name"), N("B1", "1", 11), N("C1", "2", 11), T("D1", "Day"), T("E1", "Took"), T("F1", "Paid"), T("G1", "Note"), T("H1", "Part")),
			Row(2, T("A2", "apple"), N("B2", "1234.5", 2), N("C2", "0.125", 5), N("D2", "45306", 3), N("E2", "1.5", 6), B("F2", true, 12), T("G2", "abc", 4), N("H2", "3.5", 7)),
			Row(3, S("A3", 0, 15), N("B3", "-1234.5", 10), N("C3", "0.3333333333333333"), N("D3", "-1", 1), N("E3", "0.5", 13), B("F3", false), S("G3", 1, 12), E("H3", "#N/A", 2)));

		Assert.Equal(
			[
				"1: Name | number:1@11 | number:2@11 | Day | Took | Paid | Note | Part",
				"2: apple | number:1234.5@2 | number:0.125@5 | date:45306@3 | duration:1.5@6 | bool:1@12 | abc@4 | number:3.5@7",
				"3: pear | number:-1234.5@10 | number:0.3333333333333333@0 | date:-1@1 | number:0.5@13 | bool:0 | xyz@12 | error:#N/A",
			],
			await Assembled.ReadAsync(spec, Formatted(), strings: BookStrings, styled: true));

		// Without a formatter, no field has a style; text styled through a text section, a shared string and a boolean too.
		Assert.All(await Assembled.ReadAsync(spec, new CellReading(Styles), strings: BookStrings, styled: true), r => Assert.DoesNotContain("@", r));
		Assert.Equal(
			["1: x@4 | y | bool:1@9"],
			await Assembled.ReadAsync(Rows(Row(1, T("A1", "x", 4), T("B1", "y", 15), B("C1", true, 9))), Formatted(), styled: true));
	}

	[Fact]
	public async Task GivesMergedFillsTheirTopLeftCellsStyle()
	{
		var spec = Rows(Row(1, N("A1", "1234.5", 2), T("C1", "abc", 4), N("D1", "7", 0), S("E1", 1, 12)), Row(3, N("A3", "1", 5)))
			.WithMerged("A1:B1", "C1:C3", "D1:D2", "E1:F1");

		Assert.Equal(
			["1: number:1234.5@2 | number:1234.5@2 | abc@4 | number:7@0 | xyz@12 | xyz@12", "2: () | () | abc@4 | number:7@0 | () | ()", "3: number:1@5 | () | abc@4 | () | () | ()"],
			await Assembled.ReadAsync(spec, Formatted(fillMergedCells: true), strings: BookStrings, styled: true));
	}

	[Fact]
	public async Task GivesNoStyleToTextOrBooleansWhenNoFormatChangesText()
	{
		var styles = StyledScannerTests.PlainStyles;
		var spec = Rows(Row(
			1, T("A1", "abc", 6), B("B1", true), N("C1", "1234.5", 2), N("D1", "45306", 1), S("E1", 0, 6), T("F1", "y", 7), E("G1", "#N/A", 2), B("H1", false, 3),
			N("I1", "1.5", 3)));
		var reading = new CellReading(styles, formatter: new CellFormatter(styles, DisplayCulture.Invariant, false));

		Assert.Equal(
			["1: abc | bool:1 | number:1234.5@2 | date:45306@1 | pear | y | error:#N/A | bool:0 | duration:1.5@3"],
			await Assembled.ReadAsync(spec, reading, strings: BookStrings, styled: true));
	}

	[Theory]
	[MemberData(nameof(ManyFormatTables))]
	public async Task ReadsTheSameStylesAtAndPastTheCap(string table)
	{
		var (custom, textSections) = table switch
		{
			"at the cap" => (CellFormatter.MaxCompiledFormats - 1, true),
			"at the cap, plain" => (CellFormatter.MaxCompiledFormats - 1, false),
			"past the cap" => (CellFormatter.MaxCompiledFormats + 1, true),
			_ => (CellFormatter.MaxCompiledFormats + 1, false),
		};
		var styles = StyledScannerTests.StylesOf(StyledScannerTests.ManyFormats(custom, textSections));
		var spec = Rows(Row(
			1, N("A1", "1", 0), N("B1", "2", 1), T("C1", "abc", Period), T("D1", "def", Period * 3 / 2), B("E1", true, Period * 2), B("F1", false, (Period * 2) + 1),
			N("G1", "3", custom), T("H1", "x", custom), S("I1", 0, CellFormatter.MaxCompiledFormats), N("J1", "4", 99999)));
		var cap = CellFormatter.MaxCompiledFormats;
		var pear = custom >= cap && ChangesTextAt(cap, textSections) ? $"pear@{cap}" : "pear";
		var expected =
			$"1: number:1@0 | number:2@1 | {(ChangesTextAt(Period, textSections) ? $"abc@{Period}" : "abc")} | def | {(ChangesTextAt(Period * 2, textSections) ? $"bool:1@{Period * 2}" : "bool:1")} | bool:0 | " +
			$"number:3@{custom} | {(ChangesTextAt(custom, textSections) ? $"x@{custom}" : "x")} | {pear} | number:4@0";

		Assert.Equal([expected], await Assembled.ReadAsync(spec, new CellReading(styles, formatter: new CellFormatter(styles, DisplayCulture.Invariant, false)), strings: BookStrings, styled: true));
	}

	[Fact]
	public async Task FindsTheFirstRowWithTheNames()
	{
		Assert.Equal(ReportRecords, await Assembled.ReadAfterHeaderAsync(Report, ExcelHeaderRow.Find(["Name", "Price"])));
		Assert.Equal(ReportRecords, await Assembled.ReadAfterHeaderAsync(Report, ExcelHeaderRow.Find(["name", " PRICE "])));
		Assert.Equal(ReportRecords, await Assembled.ReadAfterHeaderAsync(Report, ExcelHeaderRow.At(4)));
		Assert.Equal(["1: Orders by region", "2: Printed today"], await Assembled.ReadAfterHeaderAsync(Report, ExcelHeaderRow.Find([])));
		Assert.Equal(["2: Printed today"], await Assembled.ReadAfterHeaderAsync(Report, ExcelHeaderRow.At(2)));
		Assert.Equal(ReportRecords, await Assembled.ReadAfterHeaderAsync(Report, ExcelHeaderRow.Find(["Name"]), reading: CellReading.Area("B2:F200")));
		Assert.Equal(["4: Name | Quantity", "5: apple | number:3"], await Assembled.ReadAfterHeaderAsync(Report, ExcelHeaderRow.Find(["Name"]), reading: CellReading.Area("A3:C5")));
	}

	[Fact]
	public async Task ClipsTheColumnsToTheHeaders()
	{
		var spec = Rows(
			Row(3, T("B3", "Name"), T("D3", "Price")), Row(4, T("A4", "left note"), T("B4", "apple"), N("C4", "3"), N("D4", "1.5"), T("E4", "right note")),
			Row(6, T("A6", "only a note")), Row(7, N("D7", "2")));
		var header = ExcelHeaderRow.Find(["Name", "Price"]);

		Assert.Equal(["3: Name | () | Price", "4: apple | number:3 | number:1.5", "7: () | () | number:2"], await Assembled.ReadAfterHeaderAsync(spec, header));
		Assert.Equal(["3: Name | () | Price", "4: apple | number:3 | number:1.5", "5: ()", "6: ()", "7: () | () | number:2"], await Assembled.ReadAfterHeaderAsync(spec, header, skipEmptyRows: false));
	}

	[Fact]
	public async Task TriesTheFirstRowsByNumber()
	{
		var e = await Assert.ThrowsAsync<KeyNotFoundException>(() => Assembled.ReadAfterHeaderAsync(Report, ExcelHeaderRow.Find(["Name"], 3)));
		Assert.Equal("No row of Data!1:3 has the columns 'Name'. The closest, row 1, lacks 'Name'.", e.Message);
		Assert.Equal(ReportRecords, await Assembled.ReadAfterHeaderAsync(Report, ExcelHeaderRow.Find(["Name"], 4)));

		e = await Assert.ThrowsAsync<KeyNotFoundException>(() => Assembled.ReadAfterHeaderAsync(Report, ExcelHeaderRow.Find(["Name", "Total", "Price", "Tax"])));
		Assert.Equal("No row of Data!1:20 has the columns 'Name', 'Total', 'Price', 'Tax'. The closest, row 4, lacks 'Total', 'Tax'.", e.Message);
		e = await Assert.ThrowsAsync<KeyNotFoundException>(() => Assembled.ReadAfterHeaderAsync(Report, ExcelHeaderRow.Find(["Name", "Total"]), reading: CellReading.Area("B2:F200")));
		Assert.Equal("No row of Data!B2:F21 has the columns 'Name', 'Total'. The closest, row 4, lacks 'Total'.", e.Message);
		e = await Assert.ThrowsAsync<KeyNotFoundException>(() => Assembled.ReadAfterHeaderAsync(Report, ExcelHeaderRow.Find(["Name"]), reading: CellReading.Area("B5:F6")));
		Assert.Equal("No row of Data!B5:F6 has the columns 'Name'. The closest, row 5, lacks 'Name'.", e.Message);
	}

	[Fact]
	public async Task FailsWhenNoRowHasAValue()
	{
		var spec = Rows(Row(3, Blank("A3", 0), T("B3", "")), Row(30, T("A30", "Name")));

		var e = await Assert.ThrowsAsync<KeyNotFoundException>(() => Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.Find(["Name"])));
		Assert.Equal("No row of Data!1:20 has the columns 'Name': none of them has a value.", e.Message);
		e = await Assert.ThrowsAsync<KeyNotFoundException>(() => Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.Find([])));
		Assert.Equal("No row of Data!1:20 has a value.", e.Message);

		var format = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.At(3)));
		Assert.Equal("The header row, Data!3:3, has no value.", format.Message);
		Assert.Equal("Data!3:3", format.Location);
		Assert.Equal(3, format.LineNumber);
		format = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAfterHeaderAsync(Rows(), ExcelHeaderRow.At(1048576), sheetName: "Q1 Orders"));
		Assert.Equal("The header row, 'Q1 Orders'!1048576:1048576, has no value.", format.Message);
	}

	[Fact]
	public async Task SkipsHiddenRowsAndColumnsInTheSearch()
	{
		var spec = Rows(
				Row(1, T("A1", "Report")), Row(2, T("B2", "name"), T("C2", "qty"), T("D2", "price")).Hide(), Row(4, T("B4", "Name"), T("C4", "Quantity"), T("D4", "Price")),
				Row(5, T("B5", "apple"), N("C5", "3"), N("D5", "1.5")))
			.WithColumns(Col("C", "C", hidden: true, width: 0));
		var header = ExcelHeaderRow.Find(["Name", "Price"]);

		Assert.Equal(["4: Name | Price", "5: apple | number:1.5"], await Assembled.ReadAfterHeaderAsync(spec, header, reading: CellReading.Hidden(true, true)));
		Assert.Equal(["2: name | price", "4: Name | Price", "5: apple | number:1.5"], await Assembled.ReadAfterHeaderAsync(spec, header, reading: CellReading.Hidden(false, true)));
		Assert.Equal(["2: name | qty | price", "4: Name | Quantity | Price", "5: apple | number:3 | number:1.5"], await Assembled.ReadAfterHeaderAsync(spec, header));
		Assert.Equal(["2: name | price", "4: Name | Price", "5: apple | number:1.5"], await Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.At(2), reading: CellReading.Hidden(true, true)));
		Assert.Equal(
			["2: name | price", "3: ()", "4: Name | Price", "5: apple | number:1.5"],
			await Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.At(2), skipEmptyRows: false, reading: CellReading.Hidden(true, true)));

		// The header's first column hidden: its first shown one starts the fields.
		var first = spec.WithColumns(Col("B", "B", hidden: true, width: 0));
		Assert.Equal(["4: Quantity | Price", "5: number:3 | number:1.5"], await Assembled.ReadAfterHeaderAsync(first, ExcelHeaderRow.Find(["Quantity"]), reading: CellReading.Hidden(true, true)));
	}

	[Fact]
	public async Task SearchesMergedCellsFilled()
	{
		var spec = Rows(Row(1, T("A1", "Orders")), Row(2, T("A2", "Region")), Row(3, T("B3", "Name")), Row(4, T("A4", "North"), T("B4", "apple")), Row(5, T("B5", "pear")))
			.WithMerged("A1:C1", "A2:A3", "A4:A5");
		var header = ExcelHeaderRow.Find(["Region", "Name"]);

		Assert.Equal(["3: Region | Name", "4: North | apple", "5: North | pear"], await Assembled.ReadAfterHeaderAsync(spec, header, reading: CellReading.Merged()));
		Assert.Equal(
			["1: Orders | Orders | Orders", "2: Region | () | ()", "3: Region | Name | ()", "4: North | apple | ()", "5: North | pear | ()"],
			await Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.Find([]), reading: CellReading.Merged()));
		var e = await Assert.ThrowsAsync<KeyNotFoundException>(() => Assembled.ReadAfterHeaderAsync(spec, header));
		Assert.Equal("No row of Data!1:20 has the columns 'Region', 'Name'. The closest, row 2, lacks 'Name'.", e.Message);
	}

	[Fact]
	public async Task NamesColumnsByTheTextsOfTypedCells()
	{
		var spec = Rows(Row(1, T("A1", "Year")), Row(2, N("A2", "2024"), B("B2", true), T("C2", "Name"), E("D2", "#N/A")), Row(3, N("A3", "5"), B("B3", false), T("C3", "apple")));
		string[] expected = ["2: number:2024 | bool:1 | Name | error:#N/A", "3: number:5 | bool:0 | apple | ()"];

		Assert.Equal(expected, await Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.Find(["2024", "TRUE", "#N/A"])));
		Assert.Equal(expected, await Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.Find(["Name"]), reading: new CellReading(errorCells: ExcelErrorCells.Error)));
		Assert.Equal(
			["2: number:2024 | bool:1 | Name", "3: number:5 | bool:0 | apple"],
			await Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.Find(["Name"]), reading: new CellReading(errorCells: ExcelErrorCells.Null)));
	}

	[Fact]
	public async Task MatchesNamesWithTheReadersOptions()
	{
		var spec = Rows(Row(1, T("A1", "Unit Price")), Row(2, T("A2", "Unit-Price")), Row(3, N("A3", "1")));
		var csv = new CsvReaderOptions { NormalizeHeaderName = n => n.Replace("-", " ") };

		Assert.Equal(["1: Unit Price", "2: Unit-Price", "3: number:1"], await Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.Find(["Unit-Price"]), csv: csv));
		Assert.Equal(["2: Unit-Price", "3: number:1"], await Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.Find(["Unit-Price"])));
	}

	[Fact]
	public async Task ReadsNoRowAfterThoseTried()
	{
		// Row 21's value can't be read; the search tries rows 1 to 20, so it never reads it.
		var spec = Rows(Row(1, T("A1", "Name")), Row(21, S("A21", 9)));
		var strings = Sheets.Strings("a");

		var e = await Assert.ThrowsAsync<KeyNotFoundException>(() => Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.Find(["Total"]), strings: strings));
		Assert.Equal("No row of Data!1:20 has the columns 'Total'. The closest, row 1, lacks 'Total'.", e.Message);
		await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.Find(["Name"]), strings: strings));

		// A million rows the file lacks: the search ends at the first row after those tried.
		var far = Rows(Row(1, T("A1", "Name")), Row(1048576, T("A1048576", "Total")));
		e = await Assert.ThrowsAsync<KeyNotFoundException>(() => Assembled.ReadAfterHeaderAsync(far, ExcelHeaderRow.Find(["Total"]), skipEmptyRows: false));
		Assert.Equal("No row of Data!1:20 has the columns 'Total'. The closest, row 1, lacks 'Total'.", e.Message);
		Assert.Equal(["1048576: Total"], await Assembled.ReadAfterHeaderAsync(far, ExcelHeaderRow.Find(["Total"], 1048576)));
	}

	[Fact]
	public async Task KeepsTheStylesOfAFoundHeader()
	{
		var spec = Rows(Row(1, T("A1", "Report")), Row(2, T("B2", "Name"), N("C2", "1", 11), B("D2", false, 12), S("E2", 0, 4)), Row(3, T("B3", "apple"), N("C3", "5", 2)));

		Assert.Equal(
			["2: Name | number:1@11 | bool:0@12 | pear@4", "3: apple | number:5@2 | () | ()"],
			await Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.Find(["Name", "Q1", "t:FALSE", "Note: pear"]), strings: BookStrings, reading: Formatted(), styled: true));
	}

	[Fact]
	public async Task KeepsTheStylesOfAHeaderWiderThanTheFirstRoom()
	{
		// 40 columns, past the 16 fields a search's captured row has room for at first.
		var header = new List<SpecCell>();
		var expected = new List<string>();
		for (var column = 1; column <= 40; column++)
		{
			var reference = CellReference.ColumnName(column - 1) + "2";
			header.Add(column % 2 == 1 ? T(reference, $"C{column}") : N(reference, column.ToString(CultureInfo.InvariantCulture), 11));
			expected.Add(column % 2 == 1 ? $"C{column}" : $"number:{column}@11");
		}

		var spec = Rows(Row(1, T("A1", "Report")), Row(2, [.. header]), Row(3, N("AN3", "5", 2)));
		Assert.Equal(
			["2: " + string.Join(" | ", expected), "3: " + string.Concat(Enumerable.Repeat("() | ", 39)) + "number:5@2"],
			await Assembled.ReadAfterHeaderAsync(spec, ExcelHeaderRow.Find(["C1", "Q2", "C39", "Q40"]), reading: Formatted(), styled: true));
	}

	/// <summary>Whether the format at a place of <see cref="StyledScannerTests.ManyFormats"/> changes text.</summary>
	/// <param name="place">The format's place: General is 0.</param>
	/// <param name="textSections">Whether the formats have text sections that change text.</param>
	/// <returns>Whether it does.</returns>
	private static bool ChangesTextAt(int place, bool textSections) => textSections && place > 0 && place % Period == 0;

	/// <summary>Reads with the styles and a formatter in the invariant culture.</summary>
	/// <param name="fillMergedCells">Whether merged ranges' cells read as their top-left cells.</param>
	/// <returns>The reading.</returns>
	private static CellReading Formatted(bool fillMergedCells = false) =>
		new(Styles, fillMergedCells: fillMergedCells, formatter: new CellFormatter(Styles, DisplayCulture.Invariant, false));
}
