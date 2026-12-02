using CsvHelper.Excel.Tests.Biff;

namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// The synthetic workbook the decompiler's tests render in: text.xlsx's three sheets and two more, names of each kind, extern
/// sheets of each kind, and tables, built for either layout.
/// </summary>
internal static class TestContext
{
	/// <summary>The sheets, by index: text.xlsx's <c>Text</c>, <c>Data</c> and <c>Other Sheet</c>, then two needing quotes.</summary>
	public static readonly string[] Sheets = ["Text", "Data", "Other Sheet", "Q1 Orders", "Bob's"];

	/// <summary>The defined names, in order: a <c>PtgName</c>'s index is one more than the place here.</summary>
	public static readonly FormulaName[] Names =
	[
		new("Rate"),
		new("_xlfn.XLOOKUP"),
		new("_xlfn.SEQUENCE"),
		new("_xlfn._xlws.FILTER"),
		new("_xlfn.LET"),
		new("_xlfn.LAMBDA"),
		new("_xlpm.x"),
		new("Data"),
		new("NOSUCHFUNC"),
		new("Local", 1),
		new("_xlfn.IFERROR"),
		new("_xlfn.STDEV.S"),
		new("_xlfn.ANCHORARRAY"),
		new("_xlfn.CONCAT"),
		new("Mine", 0),
		new("_xlfn.SUMIFS"),
		new("_xlfn._xlws.SORT"),
		new("_xlfn.UNIQUE"),
		new("_xlfn.IFS"),
		new("_xlfn.TEXTJOIN"),
		new("_xlfn.AGGREGATE"),
		new("_xlfn.ISOWEEKNUM"),
		new("_xlfn.FORMULATEXT"),
	];

	/// <summary>
	/// The tables: text.xlsx's <c>Orders</c> (id 1), <c>Sales</c> (id 7), one whose columns' names have characters to escape or
	/// keep (id 3), one with a lone surrogate and a character past the BMP (id 4), and one with a # past a name's first
	/// character (id 5).
	/// </summary>
	public static readonly FormulaTable[] Tables =
	[
		new(1, "Orders", ["Qty", "Price", "Total"]),
		new(7, "Sales", ["Region", "Qty"]),
		new(3, "Odd", ["Unit $", "a[b]", "First\nline", "#x", "it's", "Plain Name", "Under_score", "a@b", "caf\u00E9", "Margin%", "Q1x", "Tail $"]),
		new(4, "Lone", ["a\uD800b", "x\U0001D49C"]),
		new(5, "Items", ["Item #", "a#b"]),
	];

	/// <summary>A name's index, 1-based, as a <c>PtgName</c> holds it.</summary>
	/// <param name="text">The name.</param>
	/// <returns>The index.</returns>
	public static int Name(string text) => System.Array.FindIndex(Names, n => n.Text == text) + 1;

	/// <summary>
	/// The extern sheets: <c>Data</c> (0), <c>Other Sheet</c> (1), <c>Q1 Orders</c> (2), <c>Bob's</c> (3), a deleted sheet
	/// (4), <c>Data:Other Sheet</c> (5), <c>Text:Data</c> (6), another workbook's <c>Sheet1</c> (7) and <c>My Sheet</c> (8),
	/// the add-ins (9), a range backwards (10), a book past the books (11), the workbook as a link to itself (12) and the
	/// first two sheets of another workbook (13).
	/// </summary>
	/// <param name="layout">The layout: BIFF8's other workbook names its sheets and names, BIFF12's has only a relationship.</param>
	/// <returns>The table.</returns>
	public static ExternSheets Externs(FormulaLayout layout) => new(
		[
			new(ExternBookKind.Self),
			layout == FormulaLayout.Biff8 ? new(ExternBookKind.External, "C:\\Other.xls", ["Total", "Region"], ["Sheet1", "My Sheet"]) : new(ExternBookKind.External, "rId1"),
			new(ExternBookKind.AddIn, names: ["XLOOKUP", "EDATE"]),
			new(ExternBookKind.Same),
		],
		[new(0, 1, 1), new(0, 2, 2), new(0, 3, 3), new(0, 4, 4), new(0, -1, -1), new(0, 1, 2), new(0, 0, 1), new(1, 0, 0), new(1, 1, 1), new(2, -2, -2), new(0, 3, 1), new(9, 0, 0), new(3, 0, 0), new(1, 0, 1)]);

	/// <summary>The context of a layout.</summary>
	/// <param name="layout">The layout.</param>
	/// <returns>The context.</returns>
	public static FormulaContext Of(FormulaLayout layout) => new(layout, Sheets, Names, Externs(layout), Tables);

	/// <summary>The layouts, as theory data: whether each is BIFF12's.</summary>
	public static IEnumerable<object[]> Layouts => [[false], [true]];

	/// <summary>Renders a formula at a cell of <c>Text</c>, <c>B2</c> unless asked.</summary>
	/// <param name="formula">The formula.</param>
	/// <param name="row">The cell's 0-based row.</param>
	/// <param name="column">The cell's 0-based column.</param>
	/// <param name="sheet">The cell's sheet.</param>
	/// <returns>The text, or the error prefixed with <c>!</c>.</returns>
	public static string Render(FormulaBuilder formula, int row = 1, int column = 1, int sheet = 0) => Render(formula, FormulaPlace.Cell(sheet, row, column));

	/// <summary>Renders a formula at a place.</summary>
	/// <param name="formula">The formula.</param>
	/// <param name="place">The place.</param>
	/// <returns>The text, or the error prefixed with <c>!</c>.</returns>
	public static string Render(FormulaBuilder formula, FormulaPlace place)
	{
		var decompiler = new FormulaDecompiler(Of(formula.Layout));

		return decompiler.Render(formula.Tokens, formula.Extra, place) ?? "!" + decompiler.Error;
	}
}
