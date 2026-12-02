using CsvHelper.Excel.Tests.Biff;

namespace CsvHelper.Excel.Tests.Xls;

/// <summary>
/// A defined name's text in BIFF8's layout: the cases of decision 23's renderer (Phase 10's step 12), each with the text an
/// <c>.xlsx</c> of the same workbook holds, on the <c>.xls</c> grid, now rendered by the formula decompiler at a name's place
/// (step 15b, which retired that renderer); a formula it refuses still has no text.
/// </summary>
public class NameFormula8Tests
{
	/// <summary>The sheets of the tests' workbook, by their index among its <c>BoundSheet8</c>s.</summary>
	private static readonly string[] Sheets = ["Report", "Q1 Orders", "Bob's", "Tables", "Filtered"];

	/// <summary>
	/// The tests' extern sheets: the workbook's own sheets one at a time (0 to 4), a deleted sheet (5), a range of sheets (6),
	/// another book's (7), and the add-ins' (8).
	/// </summary>
	private static readonly ExternSheets Externs = new(
		[new(ExternBookKind.Self), new(ExternBookKind.External, "C:\\Other.xls"), new(ExternBookKind.AddIn, names: ["XLOOKUP"])],
		[new(0, 0, 0), new(0, 1, 1), new(0, 2, 2), new(0, 3, 3), new(0, 4, 4), new(0, -1, -1), new(0, 3, 4), new(1, 0, 0), new(2, -2, -2)]);

	[Theory]
	[InlineData(0, 3, 1, "Report!$B$4")]
	[InlineData(1, 0, 0, "'Q1 Orders'!$A$1")]
	[InlineData(2, 9, 25, "'Bob''s'!$Z$10")]
	[InlineData(0, 65535, 255, "Report!$IV$65536")]
	public void RendersACellOfASheet(int ixti, int row, int column, string text) =>
		Assert.Equal(text, Render(XlsBook.Ref3d(ixti, row, BiffBuilder.ColumnWord(column))));

	[Theory]
	[InlineData(false, false, "Report!$B$5")]
	[InlineData(true, false, "Report!B$5")]
	[InlineData(false, true, "Report!$B5")]
	[InlineData(true, true, "Report!B5")]
	public void KeepsWhatIsRelative(bool columnRelative, bool rowRelative, string text) =>
		Assert.Equal(text, Render(XlsBook.Ref3d(0, 4, BiffBuilder.ColumnWord(1, columnRelative, rowRelative))));

	[Fact]
	public void RendersBlocksWholeColumnsAndWholeRowsOnTheXlsGrid()
	{
		Assert.Equal("Report!$B$4:$G$15", Render(XlsBook.Area3d(0, 3, 14, BiffBuilder.ColumnWord(1), BiffBuilder.ColumnWord(6))));
		Assert.Equal("Report!$A$1:$A$1", Render(XlsBook.Area3d(0, 0, 0, 0, 0)));

		// Rows 1 to 65,536 are whole columns, and A to IV whole rows, as Excel's messy.xls stores Columns and Print_Titles.
		Assert.Equal("Report!$B:$G", Render(XlsBook.Area3d(0, 0, 65535, BiffBuilder.ColumnWord(1), BiffBuilder.ColumnWord(6))));
		Assert.Equal("Report!$4:$15", Render(XlsBook.Area3d(0, 3, 14, 0, BiffBuilder.ColumnWord(255))));
		Assert.Equal("Report!$1:$65536", Render(XlsBook.Area3d(0, 0, 65535, 0, BiffBuilder.ColumnWord(255))));
		Assert.Equal("Report!B:G", Render(XlsBook.Area3d(0, 0, 65535, BiffBuilder.ColumnWord(1, true, true), BiffBuilder.ColumnWord(6, true, true))));

		// Not whole when the ends differ in being relative, or stop short of the grid's end.
		Assert.Equal("Report!$B$1:$G65536", Render(XlsBook.Area3d(0, 0, 65535, BiffBuilder.ColumnWord(1), BiffBuilder.ColumnWord(6, false, true))));
		Assert.Equal("Report!$B$1:$G$65535", Render(XlsBook.Area3d(0, 0, 65534, BiffBuilder.ColumnWord(1), BiffBuilder.ColumnWord(6))));
		Assert.Equal("Tables:Filtered!$A$1", Render(XlsBook.Ref3d(6, 0, 0)));
	}

	[Fact]
	public void WrapsARelativeRowAndColumnIntoTheGrid()
	{
		// In a name, a relative row and column are offsets from A1: -1 is the grid's last, 16 bits of rows and 8 of columns.
		Assert.Equal("Report!IV65536", Render(XlsBook.Ref3d(0, 0xFFFF, BiffBuilder.ColumnWord(0xFF, true, true))));
		Assert.Equal("Report!B65536", Render(XlsBook.Ref3d(0, 0xFFFF, BiffBuilder.ColumnWord(0x3F01, true, true))));
	}

	[Fact]
	public void LeavesAColumnPastTheGridWithoutText()
	{
		Assert.Null(Render(XlsBook.Ref3d(0, 0, BiffBuilder.ColumnWord(256))));
		Assert.Null(Render(XlsBook.Area3d(0, 0, 3, 0, BiffBuilder.ColumnWord(300))));
	}

	[Fact]
	public void RendersErrorReferences()
	{
		Assert.Equal("Report!#REF!", Render(BiffBuilder.Concat([0x3C], BiffBuilder.UInt16(0), new byte[4])));
		Assert.Equal("Report!#REF!", Render(BiffBuilder.Concat([0x3D], BiffBuilder.UInt16(0), new byte[8])));
		Assert.Equal("#REF!", Render(BiffBuilder.Concat([0x3C], BiffBuilder.UInt16(5), new byte[4])));
		Assert.Equal("#REF!", Render(BiffBuilder.Concat([0x5D], BiffBuilder.UInt16(5), new byte[8])));
	}

	[Fact]
	public void RendersConstants()
	{
		Assert.Equal("42", Render(BiffBuilder.Integer(42)));
		Assert.Equal("0.5", Render(BiffBuilder.Number(0.5)));
		Assert.Equal("TRUE", Render([0x1D, 1]));
		Assert.Equal("#N/A", Render([0x1C, 0x2A]));
		Assert.Equal("\"say \"\"hi\"\"\"", Render(XlsBook.String("say \"hi\"")));
		Assert.Equal("\"#ref!\"", Render(XlsBook.String("#ref!")));
		var wide = "x" + (char)0x65E5;
		Assert.Equal("\"" + wide + "\"", Render(XlsBook.String(wide)));
		Assert.Equal("\"latin\"", Render(XlsBook.String("latin", utf16: true)));
	}

	[Fact]
	public void LeavesEverythingElseWithoutText()
	{
		// Another book's or the add-ins' sheets, an extern sheet past the table, a token cut short or longer than its formula,
		// BIFF12's layouts, a function whose arguments vary as a PtgFunc, and an operator short of its operands.
		Assert.Null(Render(XlsBook.Ref3d(7, 0, 0)));
		Assert.Null(Render(XlsBook.Ref3d(8, 0, 0)));
		Assert.Null(Render(XlsBook.Ref3d(9, 0, 0)));
		Assert.Null(Render(XlsBook.Ref3d(0, 0, 0).AsSpan(0, 6).ToArray()));
		Assert.Null(Render(BiffBuilder.Concat(XlsBook.Ref3d(0, 0, 0), [0x03])));
		Assert.Null(Render(BiffBuilder.Ref3d(0, 0, 0)));
		Assert.Null(Render(BiffBuilder.String("text")));
		Assert.Null(Render(XlsBook.String("text").AsSpan(0, 4).ToArray()));
		Assert.Null(Render([0x41, 0x24, 0x00]));
		Assert.Null(Render([0x1D, 2]));
		Assert.Null(Render([]));

		// A deleted sheet's cell, which decision 23's renderer left without text: #REF! alone, as Excel's .xlsx holds a cell's
		// (session K2's fidelity probe, Errors!D3 and D4; a name's inferred from them), where COM shows #REF!A1 (step 15b).
		Assert.Equal("#REF!", Render(XlsBook.Ref3d(5, 0, 0)));
	}

	/// <summary>Renders a name's tokens in BIFF8's layout with the tests' extern sheets, at a name of the workbook's place.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <returns>The text, or <see langword="null"/> when the decompiler refuses it.</returns>
	private static string? Render(byte[] tokens) =>
		new FormulaDecompiler(new FormulaContext(FormulaLayout.Biff8, Sheets, [], Externs)).Render(tokens, [], FormulaPlace.Name(-1));
}
