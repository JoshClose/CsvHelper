namespace CsvHelper.Excel.Tests.Package;

/// <summary>
/// The factories every format's loaders make their tables with (Phase 10's recommendation 31): <see cref="StyleTable.Create"/>,
/// <see cref="MergedCells.Create"/> with its cap and its part's name, and <see cref="TablePart.Create"/> with its error
/// factory. The <c>.xlsx</c> loaders' own tests hold them to what those loaders did before.
/// </summary>
public class FactoryTests
{
	[Fact]
	public void MakesStylesFromIdsAndCodes()
	{
		// A code overrides its built-in id (14 is a date built in); a code no cell format uses is kept.
		var styles = StyleTable.Create([0, 14, 164, 22, 14], new Dictionary<int, string> { [164] = "0.00%", [22] = "0.0", [30] = "mm" });

		Assert.Equal(5, styles.Count);
		Assert.Equal([SheetCellKind.Number, SheetCellKind.DateNumber, SheetCellKind.Number, SheetCellKind.Number, SheetCellKind.DateNumber], Enumerable.Range(0, 5).Select(styles.NumberKind));
		Assert.Equal([0, 1, 2, 3, 1], Enumerable.Range(0, 5).Select(styles.NumberFormatIndex));
		Assert.Equal(4, styles.NumberFormatCount);
		Assert.Equal("0.00%", styles.FormatCode(164));
		Assert.Equal("mm", styles.FormatCode(30));
		Assert.Null(styles.FormatCode(14));

		// A style past the cell formats is the first's; without cell formats, General.
		Assert.Equal(0, styles.NumberFormatId(99));
		var none = StyleTable.Create([], []);
		Assert.Equal(0, none.Count);
		Assert.Equal(SheetCellKind.Number, none.NumberKind(3));
		Assert.Equal(1, none.NumberFormatCount);
	}

	[Fact]
	public void MakesMergedCellsInOrder()
	{
		var ranges = new[] { new ExcelRange(5, 1, 6, 2), new ExcelRange(1, 3, 9, 3), new ExcelRange(1, 1, 2, 2) };
		var merged = MergedCells.Create(ranges, new SheetLocation("Data"), "the Workbook stream", 1234, 1000);

		Assert.Equal(["A1:B2", "C1:C9", "A5:B6"], merged.Ranges.Select(r => r.ToString()));
		Assert.Equal([0, 2, 1], merged.Ends);
	}

	[Fact]
	public void NamesThePartAndOffsetOfAnOverlap()
	{
		var ranges = new[] { new ExcelRange(1, 1, 2, 2), new ExcelRange(2, 2, 3, 3) };
		var e = Assert.Throws<CsvFormatException>(() => MergedCells.Create(ranges, new SheetLocation("Q1 Orders"), "the Workbook stream", 4096, 1000));

		Assert.Equal("Sheet 'Q1 Orders' can't be read at byte 4096 of the Workbook stream: its merged cells A1:B2 and B2:C3 overlap.", e.Message);
	}

	[Fact]
	public void KeepsMergedCellsWithinWhatTheyMayTake()
	{
		// 20 bytes a range: three take 60.
		var ranges = new[] { new ExcelRange(1, 1, 1, 2), new ExcelRange(2, 1, 2, 2), new ExcelRange(3, 1, 3, 2) };
		Assert.Equal(3, MergedCells.Create([.. ranges], new SheetLocation("Data"), "xl/worksheets/sheet1.bin", 0, 60).Ranges.Length);

		var e = Assert.Throws<InvalidDataException>(() => MergedCells.Create([.. ranges], new SheetLocation("Data"), "xl/worksheets/sheet1.bin", 0, 59));
		Assert.Equal("The merged cells of xl/worksheets/sheet1.bin take more than ExcelReaderOptions.MaxPartSize (59 bytes).", e.Message);

		// As a loader collects them: the third doesn't fit 59.
		MergedCells.CheckRoom(0, 59, "the Workbook stream");
		MergedCells.CheckRoom(1, 59, "the Workbook stream");
		e = Assert.Throws<InvalidDataException>(() => MergedCells.CheckRoom(2, 59, "the Workbook stream"));
		Assert.Equal("The merged cells of the Workbook stream take more than ExcelReaderOptions.MaxPartSize (59 bytes).", e.Message);
	}

	[Fact]
	public void MakesTablesFromValues()
	{
		var range = new ExcelRange(1, 1, 5, 3);
		var table = TablePart.Create("xl/tables/table1.bin", "Orders", "Table1", range, 1, 1, ["Item", "First" + (char)10 + "line", "_x0041_"], Fail);

		Assert.Equal(("xl/tables/table1.bin", "Orders", "A1:C5", 1, 1), (table.PartName, table.Name, table.Range.ToString(), table.HeaderRowCount, table.TotalsRowCount));

		// Columns as given: a binary part's line feed is raw, and it has no escapes.
		Assert.Equal(["Item", "First\nline", "_x0041_"], table.Columns);

		// Its name, without a display name.
		Assert.Equal("Table1", TablePart.Create("p", null, "Table1", range, 0, 0, [], Fail).Name);
		Assert.Equal("Table1", TablePart.Create("p", "", "Table1", range, 0, 0, [], Fail).Name);
		var full = TablePart.Create("p", "T", null, range, 4, 1, [], Fail);
		Assert.Equal((4, 1), (full.HeaderRowCount, full.TotalsRowCount));
	}

	[Fact]
	public void ChecksTablesThroughTheirErrorFactory()
	{
		var range = new ExcelRange(1, 1, 3, 2);
		var cases = new (string? Display, string? Name, ExcelRange? Range, int Header, int Totals, string Message)[]
		{
			(null, null, range, 1, 0, "the table has no name"),
			("", "", range, 1, 0, "the table has no name"),
			("T", null, null, 1, 0, "the table has no ref"),
			("T", null, range, -1, 0, "its header rows, -1, are not a number of rows (0 or more)"),
			("T", null, range, 1, int.MinValue, "its totals rows, -2147483648, are not a number of rows (0 or more)"),
			("T", null, range, 2, 2, "its header and totals rows, 4, are more than the 3 rows of its ref, A1:B3"),
			("T", null, range, int.MaxValue, int.MaxValue, "its header and totals rows, 4294967294, are more than the 3 rows of its ref, A1:B3"),
		};
		foreach (var (display, name, area, header, totals, message) in cases)
		{
			var e = Assert.Throws<InvalidDataException>(() => TablePart.Create("p", display, name, area, header, totals, [], Fail));
			Assert.Equal("At the table: " + message, e.Message);
		}
	}

	/// <summary>The tests' error factory for a table.</summary>
	/// <param name="detail">What is wrong.</param>
	/// <returns>The exception.</returns>
	private static Exception Fail(string detail) => new InvalidDataException("At the table: " + detail);
}
