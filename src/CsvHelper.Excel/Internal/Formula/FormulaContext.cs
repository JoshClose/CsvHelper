using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace CsvHelper.Excel;

/// <summary>The layout of a formula's tokens: BIFF8's ([MS-XLS] 2.5.198, an <c>.xls</c>) or BIFF12's ([MS-XLSB] 2.5.98, an <c>.xlsb</c>).</summary>
internal enum FormulaLayout
{
	/// <summary>An <c>.xls</c>'s: 16-bit rows and 8-bit columns, on a grid of 65,536 rows by 256 columns.</summary>
	Biff8,

	/// <summary>An <c>.xlsb</c>'s: 32-bit rows and 14-bit columns, on a grid of 1,048,576 rows by 16,384 columns.</summary>
	Biff12,
}

/// <summary>A defined name as a formula's <c>PtgName</c> reaches it: its text in a formula, and its scope.</summary>
internal readonly struct FormulaName
{
	/// <summary>Creates the name.</summary>
	/// <param name="text">The name as a formula writes it, such as <c>Rate</c>, <c>_xlfn.XLOOKUP</c> or <c>_xlpm.x</c>; a built-in's as <see cref="BuiltInNames"/> names it (<c>_xlnm.Print_Area</c>).</param>
	/// <param name="scope">The sheet the name belongs to, by its index among the workbook's sheets, or -1 for the workbook.</param>
	public FormulaName(string text, int scope = -1)
	{
		Text = text;
		Scope = scope;
	}

	/// <summary>The name as a formula writes it.</summary>
	public string Text { get; }

	/// <summary>The sheet the name belongs to, by its index among the workbook's sheets, or -1 for the workbook.</summary>
	public int Scope { get; }
}

/// <summary>A table as a formula's <c>PtgList</c> reaches it (BIFF12 only): by its id, with its name and its columns in order.</summary>
internal sealed class FormulaTable
{
	/// <summary>Creates the table.</summary>
	/// <param name="id">The table's id (<c>BrtBeginList.idList</c>), by which a <c>PtgList</c> names it.</param>
	/// <param name="name">The table's name, such as <c>Orders</c>.</param>
	/// <param name="columns">The columns' names, in order: a <c>PtgList</c>'s column indexes are into them.</param>
	public FormulaTable(uint id, string name, IReadOnlyList<string> columns)
	{
		Id = id;
		Name = name;
		Columns = columns;
	}

	/// <summary>The table's id.</summary>
	public uint Id { get; }

	/// <summary>The table's name.</summary>
	public string Name { get; }

	/// <summary>The columns' names, in order.</summary>
	public IReadOnlyList<string> Columns { get; }
}

/// <summary>
/// Where a formula is, which its relative references are relative to: a cell of a sheet (a cell's own formula, or an array
/// formula at its anchor), a shared formula rendered at one of its cells, or a defined name, whose relative references are
/// offsets from <c>A1</c>.
/// </summary>
internal readonly struct FormulaPlace
{
	/// <summary>What the place is.</summary>
	private readonly PlaceKind kind;

	/// <summary>Creates the place.</summary>
	/// <param name="sheet">The sheet, by its index among the workbook's sheets, or -1.</param>
	/// <param name="row">The 0-based row.</param>
	/// <param name="column">The 0-based column.</param>
	/// <param name="kind">What the place is.</param>
	private FormulaPlace(int sheet, int row, int column, PlaceKind kind)
	{
		Sheet = sheet;
		Row = row;
		Column = column;
		this.kind = kind;
	}

	/// <summary>What a place is.</summary>
	private enum PlaceKind
	{
		/// <summary>A cell's own formula, or an array formula at its anchor.</summary>
		Cell,

		/// <summary>A shared formula at one of its cells, its anchor or a member.</summary>
		Shared,

		/// <summary>A defined name's formula.</summary>
		Name,
	}

	/// <summary>The sheet, by its index among the workbook's sheets, or -1 for a name of the workbook.</summary>
	public int Sheet { get; }

	/// <summary>The 0-based row: a <c>PtgRefN</c>'s or <c>PtgAreaN</c>'s relative row is an offset from it.</summary>
	public int Row { get; }

	/// <summary>The 0-based column: a <c>PtgRefN</c>'s or <c>PtgAreaN</c>'s relative column is an offset from it.</summary>
	public int Column { get; }

	/// <summary>
	/// Whether the formula is a defined name's: then a relative row or column of any reference is an offset from <c>A1</c>
	/// that wraps into the grid, as decision 23's renderer read one; in a cell's formula a <c>PtgRef</c>'s or
	/// <c>PtgArea</c>'s row and column are where they point, relative or not, and must be in the grid.
	/// </summary>
	public bool IsName => kind == PlaceKind.Name;

	/// <summary>
	/// Whether the formula is a shared formula's, rendered at one of its cells: its <c>PtgRefN</c>s and <c>PtgAreaN</c>s are
	/// offsets from the cell, and a <c>PtgRef</c>, <c>PtgArea</c>, <c>PtgRef3d</c> or <c>PtgArea3d</c> with a relative row
	/// or column is refused, since whether it holds a place or an offset there no file shows (step 15a's review).
	/// </summary>
	public bool IsShared => kind == PlaceKind.Shared;

	/// <summary>A cell's own formula, or an array formula at its anchor.</summary>
	/// <param name="sheet">The sheet, by its index among the workbook's sheets (VBA modules included).</param>
	/// <param name="row">The cell's 0-based row.</param>
	/// <param name="column">The cell's 0-based column.</param>
	/// <returns>The place.</returns>
	public static FormulaPlace Cell(int sheet, int row, int column) => new(sheet, row, column, PlaceKind.Cell);

	/// <summary>A shared formula's tokens (<c>BrtShrFmla</c>, <c>ShrFmla</c>) rendered at one of its cells, its anchor or a member.</summary>
	/// <param name="sheet">The sheet, by its index among the workbook's sheets (VBA modules included).</param>
	/// <param name="row">The cell's 0-based row.</param>
	/// <param name="column">The cell's 0-based column.</param>
	/// <returns>The place.</returns>
	public static FormulaPlace Shared(int sheet, int row, int column) => new(sheet, row, column, PlaceKind.Shared);

	/// <summary>A defined name's formula: relative references from <c>A1</c>.</summary>
	/// <param name="scope">The name's sheet, by its index among the workbook's sheets, or -1 for the workbook.</param>
	/// <returns>The place.</returns>
	public static FormulaPlace Name(int scope) => new(scope, 0, 0, PlaceKind.Name);
}

/// <summary>
/// The text of a sheet or a range of sheets in a 3-D reference, before its <c>!</c>: the one rule of the decompiler's
/// context, for cells' formulas and defined names alike since step 15b, which rendered names through the decompiler and
/// retired decision 23's renderer, whose rule was the same. A sheet is quoted as <see cref="SheetLocation.Quote"/>
/// quotes it; a range of sheets whole (<c>'Data:Other Sheet'</c>) when either sheet needs quotes, each <c>'</c>
/// doubled; another workbook's after its <c>[n]</c>, inside the quotes (<c>'[1]Q1 Orders'</c>).
/// </summary>
/// <remarks>
/// text.xlsx's <c>SUM(Data:'Other Sheet'!A1)</c> is no sample of a range: it is a name <c>Data</c> and a 3-D reference
/// joined by <c>PtgRange</c> (step 15a's finding 1). Session K1's probe A settled the rule: Excel quotes a range of sheets
/// whole, as here (<c>'Data:A B'!$A$1</c>, <c>SUM('A B:Plain'!A1)</c>).
/// </remarks>
internal static class FormulaSheets
{
	/// <summary>The text of a sheet, or of a range of sheets.</summary>
	/// <param name="first">The first sheet's name.</param>
	/// <param name="last">The last sheet's name: the first's for one sheet.</param>
	/// <param name="book">Another workbook's <c>[n]</c>, or empty for the workbook's own sheets.</param>
	/// <returns>The text.</returns>
	public static string Text(string first, string last, string book = "")
	{
		var plain = SheetLocation.Quote(first) == first && SheetLocation.Quote(last) == last;
		var range = first == last ? Escape(first, plain) : Escape(first, plain) + ":" + Escape(last, plain);

		return plain ? book + range : "'" + book + range + "'";
	}

	/// <summary>A sheet's name inside quotes, its <c>'</c>s doubled, or as it is when no quotes are needed.</summary>
	/// <param name="name">The name.</param>
	/// <param name="plain">Whether no quotes are needed.</param>
	/// <returns>The text.</returns>
	private static string Escape(string name, bool plain) => plain ? name : name.Replace("'", "''");
}

/// <summary>
/// What the formula decompiler (Phase 10's step 15, <see cref="FormulaDecompiler"/>) needs of a workbook, gathered once at
/// its open: the sheets' names, the defined names a <c>PtgName</c> indexes, the extern sheets and supporting books a 3-D
/// reference or a <c>PtgNameX</c> goes through, and the tables a <c>PtgList</c> names by id. Each text a formula writes is
/// made here once, as UTF-8, so that rendering a cell allocates nothing.
/// </summary>
/// <remarks>
/// <para>
/// <b>Sheets</b> as <see cref="FormulaSheets"/> writes them: a range of sheets whole in quotes
/// (<c>'Q1 Orders:Q2'!A1</c>) when either sheet needs them. A deleted sheet's
/// reference is <c>#REF!</c> alone, as Excel's <c>.xlsx</c> holds a cell's (session K2's fidelity probe: in both binaries a
/// <c>PtgRef3d</c> or <c>PtgArea3d</c> through an extern sheet of <c>itabFirst</c> -1, whose cell COM's reading keeps,
/// <c>#REF!A1</c>); a defined name's is <c>#REF!</c> too [inferred from the cells': no file holds a name through such a
/// reference, <c>messy</c>'s <c>Deleted</c> being a <c>PtgRefErr3d</c>]. Another workbook's sheet (BIFF8, whose <c>SupBook</c> names
/// its sheets) is <c>[n]Sheet!A1</c>, <c>n</c> its book's place among the external books, 1-based, quoted whole
/// (<c>'[1]Q1 Orders'!A1</c>) when its name needs quotes [inferred: how an <c>.xlsx</c> numbers its external links isn't
/// checked, recommendation 32]. An <c>.xlsb</c>'s other workbooks' sheets are in their external link parts, which the open
/// doesn't read: their references can't be rendered.
/// </para>
/// <para>
/// <b>Names.</b> A built-in's text is the readers' rule's (<see cref="BuiltInNames"/>: <c>_xlnm.Print_Area</c>). A
/// sheet's name used on another sheet is <c>Sheet!Name</c>: through a <c>PtgNameX</c> of the workbook's own book, as probe A
/// shows Excel writing such a reference in both formats (step 15b, <see cref="TryGetOwnName"/>), where a name of the
/// workbook is <c>[0]!Name</c>, as Excel's <c>.xlsx</c> writes it; and through a
/// <c>PtgName</c> with another sheet's scope [inferred: no file holds one]. The field value function's <c>_xlfn._FV</c> is <c>_FV</c>, as Excel's <c>.xlsx</c> writes it. In an
/// <c>.xls</c>, a name <c>_xlfn.</c> and a function of <see cref="FunctionTable"/> (Excel 2007's <c>IFERROR</c>,
/// <c>SUMIFS</c>, <c>COUNTIFS</c>, <c>AVERAGEIF</c>, <c>AVERAGEIFS</c>, <c>RTD</c>, <c>BAHTTEXT</c> and the Thai and cube
/// functions, 24 in session K2's catalog, which Excel saves in an <c>.xls</c> by name) is written without the prefix, as its <c>.xlsx</c>
/// twin writes the function (recommendation 29; the catalog's <c>.xls</c> confirms it). In both formats, the four future
/// functions Excel 365's <c>.xlsx</c> writes bare, <c>ECMA.CEILING</c>, <c>ISO.CEILING</c>, <c>NETWORKDAYS.INTL</c> and
/// <c>WORKDAY.INTL</c>, which both binaries call through <c>_xlfn.</c> names, are written without the prefix too (the
/// catalog, step 15b; an older Excel's <c>.xlsx</c> may hold the prefix, as XlsxWriter's list writes them [from
/// memory], which the binaries can't tell). An add-in's function
/// (<c>PtgNameX</c>) is its name, as POI's files hold <c>XLOOKUP</c> (the design's listed difference; an XLL's
/// function, which an <c>.xlsx</c> may write <c>_xll.</c>, looks alike). Another workbook's name is refused: its
/// <c>.xlsx</c> form (<c>[n]!Name</c>, or with its sheet, which the supporting book drops) and a DDE or OLE link's
/// items are in no sample (step 15a's review).
/// </para>
/// <para>
/// <b>Tables</b> (BIFF12): a column's name renders with <c>'</c> before each <c>'</c>, <c>[</c>, <c>]</c> and <c>#</c>, and
/// every other character as it is (<see cref="Table.Columns"/>); only one with a lone surrogate, which UTF-8 can't write, is
/// refused.
/// </para>
/// <para>
/// <b>Limits.</b> A text can be far longer than what names it: a crafted sheet's name has as many characters as its record,
/// and an extern sheet of it 12 bytes. So the texts made for extern sheets and for names through the workbook's own book,
/// and those that <see cref="Charge"/> is told of (the defined names' formulas), count toward
/// <c>ExcelReaderOptions.MaxPartSize</c>, past which they throw <see cref="InvalidDataException"/>; and extern sheets of the
/// same sheets share one text.
/// </para>
/// </remarks>
internal sealed class FormulaContext
{
	/// <summary>
	/// The future functions Excel 365's <c>.xlsx</c> writes without <c>_xlfn.</c>, which both binaries call through
	/// <c>_xlfn.</c> names: session K2's catalog, Excel 365's saves of one call each.
	/// </summary>
	internal static readonly string[] BareFutureFunctions = ["ECMA.CEILING", "ISO.CEILING", "NETWORKDAYS.INTL", "WORKDAY.INTL"];

	/// <summary>The bytes an extern sheet counts for besides its text: its place among those made.</summary>
	private const int ExternSize = 32;

	/// <summary>Each sheet's name as a formula writes it, UTF-8, by index.</summary>
	private readonly byte[][] sheetTexts;

	/// <summary>Each defined name's text, UTF-8, by its 0-based index.</summary>
	private readonly byte[][] nameTexts;

	/// <summary>Each defined name's scope, by its 0-based index.</summary>
	private readonly int[] nameScopes;

	/// <summary>Each extern sheet's text before <c>!</c>, or <see langword="null"/>, by <c>ixti</c>.</summary>
	private readonly byte[]?[] externTexts;

	/// <summary>Each extern sheet's state, by <c>ixti</c>.</summary>
	private readonly ExternState[] externStates;

	/// <summary>Why each extern sheet can't be rendered, or <see langword="null"/>, by <c>ixti</c>.</summary>
	private readonly string?[] externProblems;

	/// <summary>Each supporting book's names as a <c>PtgNameX</c> writes them, UTF-8, or <see langword="null"/> for a book whose names can't be rendered.</summary>
	private readonly byte[][]?[] bookNames;

	/// <summary>Why each supporting book's names can't be rendered, or <see langword="null"/>.</summary>
	private readonly string?[] bookProblems;

	/// <summary>
	/// Each defined name's text as a <c>PtgNameX</c> through the workbook's own book writes it, <c>Sheet!Name</c> or
	/// <c>[0]!Name</c>, UTF-8, by its 0-based index; <see langword="null"/> until one is first asked for, which few are.
	/// </summary>
	private readonly byte[]?[] ownBookNames;

	/// <summary>What the workbook's texts are read from, for the limit's error: its part's name, or "the Workbook stream".</summary>
	private readonly string source;

	/// <summary>The most bytes the texts counted can take: <c>ExcelReaderOptions.MaxPartSize</c>.</summary>
	private readonly long maxTextSize;

	/// <summary>The bytes of the texts counted (<see cref="Charge"/>).</summary>
	private long textSize;

	/// <summary>The tables by id.</summary>
	private readonly Dictionary<uint, Table> tables = [];

	/// <summary>Creates the context of a workbook.</summary>
	/// <param name="layout">The layout of the workbook's formulas.</param>
	/// <param name="sheets">
	/// The names of the workbook's sheets, by their index in the workbook (<c>BrtBundleSh</c>s or <c>BoundSheet8</c>s, VBA
	/// modules included), which extern sheets, names' scopes and places index.
	/// </param>
	/// <param name="names">The workbook's defined names, in the order of their records (every <c>BrtName</c> or <c>Lbl</c>): a <c>PtgName</c>'s 1-based index is into them.</param>
	/// <param name="externs">The workbook's supporting books and extern sheets.</param>
	/// <param name="tables">The workbook's tables (BIFF12), or <see langword="null"/> for none.</param>
	/// <param name="source">What the workbook is read from, for the limit's error: its part's name, or "the Workbook stream".</param>
	/// <param name="maxTextSize">The most bytes the texts made of its names can take: <c>ExcelReaderOptions.MaxPartSize</c>.</param>
	/// <exception cref="InvalidDataException">The extern sheets' texts pass the limit.</exception>
	public FormulaContext(
		FormulaLayout layout, IReadOnlyList<string> sheets, IReadOnlyList<FormulaName> names, ExternSheets externs, IReadOnlyList<FormulaTable>? tables = null,
		string source = "the workbook", long maxTextSize = long.MaxValue)
	{
		Layout = layout;
		this.source = source;
		this.maxTextSize = maxTextSize;
		sheetTexts = new byte[sheets.Count][];
		for (var i = 0; i < sheets.Count; i++)
		{
			sheetTexts[i] = Encoding.UTF8.GetBytes(SheetLocation.Quote(sheets[i]));
		}

		nameTexts = new byte[names.Count][];
		nameScopes = new int[names.Count];
		ownBookNames = new byte[]?[names.Count];
		for (var i = 0; i < names.Count; i++)
		{
			nameTexts[i] = Encoding.UTF8.GetBytes(NameText(layout, names[i].Text));
			nameScopes[i] = names[i].Scope;
		}

		var external = new int[externs.Books.Count];
		var next = 0;
		for (var i = 0; i < externs.Books.Count; i++)
		{
			external[i] = externs.Books[i].Kind == ExternBookKind.External ? ++next : 0;
		}

		externTexts = new byte[]?[externs.Sheets.Count];
		externStates = new ExternState[externs.Sheets.Count];
		externProblems = new string?[externs.Sheets.Count];
		var made = new Dictionary<(int Book, int First, int Last), int>();
		for (var i = 0; i < externs.Sheets.Count; i++)
		{
			var sheet = externs.Sheets[i];
			if (made.TryGetValue((sheet.Book, sheet.First, sheet.Last), out var same))
			{
				externStates[i] = externStates[same];
				externTexts[i] = externTexts[same];
				externProblems[i] = externProblems[same];

				continue;
			}

			made.Add((sheet.Book, sheet.First, sheet.Last), i);
			externStates[i] = Extern(sheet, externs.Books, external, sheets, out externTexts[i], out externProblems[i]);
			Charge(ExternSize + (externTexts[i]?.Length ?? 0) + (2L * (externProblems[i]?.Length ?? 0)));
		}

		bookNames = new byte[][]?[externs.Books.Count];
		bookProblems = new string?[externs.Books.Count];
		for (var i = 0; i < externs.Books.Count; i++)
		{
			bookNames[i] = BookNames(externs.Books[i], out bookProblems[i]);
		}

		foreach (var table in tables ?? [])
		{
			this.tables[table.Id] = new Table(table);
		}

		Externs = externs;
	}

	/// <summary>What an extern sheet names.</summary>
	internal enum ExternState
	{
		/// <summary>A sheet, or a range of sheets, of the workbook or of another: its text is before the reference's <c>!</c>.</summary>
		Sheets,

		/// <summary>A sheet that was deleted: references are <c>#REF!</c>.</summary>
		Deleted,

		/// <summary>Nothing a reference can render.</summary>
		Invalid,
	}

	/// <summary>The layout of the workbook's formulas.</summary>
	public FormulaLayout Layout { get; }

	/// <summary>The workbook's supporting books and extern sheets.</summary>
	public ExternSheets Externs { get; }

	/// <summary>The number of the workbook's sheets.</summary>
	internal int SheetCount => sheetTexts.Length;

	/// <summary>The number of the workbook's defined names.</summary>
	internal int NameCount => nameTexts.Length;

	/// <summary>The number of the workbook's extern sheets.</summary>
	internal int ExternCount => externStates.Length;

	/// <summary>
	/// Counts text made of the workbook's names toward the limit, before it is kept: the context's own, and the text of a
	/// defined name's formula, which the workbook's reader renders at the open.
	/// </summary>
	/// <param name="bytes">The text's bytes.</param>
	/// <exception cref="InvalidDataException">The texts pass the limit.</exception>
	internal void Charge(long bytes)
	{
		if (bytes > maxTextSize - textSize)
		{
			throw new InvalidDataException($"The sheets' names in the formulas and defined names of {source} take more than ExcelReaderOptions.MaxPartSize ({maxTextSize} bytes).");
		}

		textSize += bytes;
	}

	/// <summary>A sheet's name as a formula writes it.</summary>
	/// <param name="index">The sheet's index: 0 to <see cref="SheetCount"/> - 1.</param>
	/// <returns>The text, UTF-8.</returns>
	internal ReadOnlySpan<byte> Sheet(int index) => sheetTexts[index];

	/// <summary>A defined name's text.</summary>
	/// <param name="index">The name's 0-based index: 0 to <see cref="NameCount"/> - 1.</param>
	/// <returns>The text, UTF-8.</returns>
	internal ReadOnlySpan<byte> Name(int index) => nameTexts[index];

	/// <summary>A defined name's scope.</summary>
	/// <param name="index">The name's 0-based index.</param>
	/// <returns>The sheet's index, or -1 for the workbook.</returns>
	internal int NameScope(int index) => nameScopes[index];

	/// <summary>What an extern sheet names, and its text.</summary>
	/// <param name="ixti">The extern sheet's index: 0 to <see cref="ExternCount"/> - 1.</param>
	/// <param name="text">The text before a reference's <c>!</c>, when it names sheets.</param>
	/// <param name="problem">Why a reference through it can't be rendered, when it is <see cref="ExternState.Invalid"/>.</param>
	/// <returns>The state.</returns>
	internal ExternState Extern(int ixti, out ReadOnlySpan<byte> text, out string? problem)
	{
		text = externTexts[ixti];
		problem = externProblems[ixti];

		return externStates[ixti];
	}

	/// <summary>A supporting book's name, as a <c>PtgNameX</c> writes it.</summary>
	/// <param name="ixti">The extern sheet the token names its book by.</param>
	/// <param name="index">The name's 1-based index among the book's.</param>
	/// <param name="text">The text, UTF-8.</param>
	/// <param name="problem">Why it can't be rendered, when it can't.</param>
	/// <returns>Whether it can be rendered.</returns>
	/// <exception cref="InvalidDataException">The texts made of the workbook's names pass the limit.</exception>
	internal bool TryGetExternName(int ixti, uint index, out ReadOnlySpan<byte> text, out string? problem)
	{
		text = default;
		if ((uint)ixti >= (uint)Externs.Sheets.Count)
		{
			problem = $"names extern sheet {ixti}, past the workbook's {Externs.Sheets.Count}";

			return false;
		}

		var book = Externs.Sheets[ixti].Book;
		if ((uint)book >= (uint)bookNames.Length)
		{
			problem = $"names extern sheet {ixti}, whose book, {book}, is past the workbook's {bookNames.Length}";

			return false;
		}

		if (Externs.Books[book].Kind == ExternBookKind.Self)
		{
			return TryGetOwnName(ixti, index, out text, out problem);
		}

		var names = bookNames[book];
		if (names is null)
		{
			problem = bookProblems[book];

			return false;
		}

		if (index == 0 || index > names.Length)
		{
			problem = $"names name {index} of extern sheet {ixti}'s book, which has {names.Length}";

			return false;
		}

		text = names[index - 1];
		problem = null;

		return true;
	}

	/// <summary>
	/// A name of the workbook's own, as a <c>PtgNameX</c> through the workbook's own book writes it: <c>Sheet!</c>, the
	/// name's sheet, and the name's text, as Excel's <c>.xlsx</c> writes a reference to another sheet's own name, which Excel's
	/// binary files hold so (session K1's probe A: <c>ROWS(Plain!_xlnm.Print_Area)</c>, <c>SUM(Other!Local)</c>; step
	/// 15a's finding 5). A name of the workbook reached so is <c>[0]!</c> and its text, as Excel's <c>.xlsx</c> of Apache
	/// POI's test file <c>56737.xls</c> writes it (<c>[0]!NR_Global_B2</c>); in an <c>.xlsb</c> [inferred: no file holds one].
	/// </summary>
	/// <param name="ixti">The extern sheet the token names its book by, the workbook's own.</param>
	/// <param name="index">The name's 1-based index among the workbook's names, as a <c>PtgName</c>'s is.</param>
	/// <param name="text">The text, UTF-8.</param>
	/// <param name="problem">Why it can't be rendered, when it can't.</param>
	/// <returns>Whether it can be rendered.</returns>
	/// <exception cref="InvalidDataException">The texts made of the workbook's names pass the limit.</exception>
	private bool TryGetOwnName(int ixti, uint index, out ReadOnlySpan<byte> text, out string? problem)
	{
		text = default;
		if (index == 0 || index > nameTexts.Length)
		{
			problem = $"names name {index} of the workbook through extern sheet {ixti}, past the workbook's {nameTexts.Length}";

			return false;
		}

		var scope = nameScopes[index - 1];
		if (scope >= sheetTexts.Length)
		{
			problem = $"names name {index} through extern sheet {ixti}, whose sheet, {scope}, is past the workbook's {sheetTexts.Length}";

			return false;
		}

		text = ownBookNames[index - 1] ??= OwnName(scope < 0 ? "[0]"u8 : sheetTexts[scope], nameTexts[index - 1]);
		problem = null;

		return true;
	}

	/// <summary>Makes a name's text through the workbook's own book, and counts it.</summary>
	/// <param name="place">The name's sheet's text, or the workbook's.</param>
	/// <param name="name">The name's text.</param>
	/// <returns>The two with a <c>!</c> between them.</returns>
	/// <exception cref="InvalidDataException">The texts pass the limit.</exception>
	private byte[] OwnName(ReadOnlySpan<byte> place, ReadOnlySpan<byte> name)
	{
		Charge(place.Length + 1L + name.Length);
		var text = new byte[place.Length + 1 + name.Length];
		place.CopyTo(text);
		text[place.Length] = (byte)'!';
		name.CopyTo(text.AsSpan(place.Length + 1));

		return text;
	}

	/// <summary>Finds a table by its id.</summary>
	/// <param name="id">The id.</param>
	/// <returns>The table, or <see langword="null"/> when the workbook has none of that id.</returns>
	internal Table? FindTable(uint id) => tables.TryGetValue(id, out var table) ? table : null;

	/// <summary>
	/// A name's text in a formula: in BIFF8, <c>_xlfn.</c> and a function of the table is the function (recommendation 29);
	/// in both, <c>_xlfn.</c> and one of <see cref="BareFutureFunctions"/> is the function, and the field value function's
	/// <c>_xlfn._FV</c> is <c>_FV</c>, as Excel's <c>errors.xlsx</c> writes the <c>K1.Price</c> its <c>errors.xlsb</c> and
	/// <c>errors.xls</c> hold so (<c>Errors!E5</c>).
	/// </summary>
	/// <param name="layout">The layout.</param>
	/// <param name="name">The name as stored.</param>
	/// <returns>The text.</returns>
	private static string NameText(FormulaLayout layout, string name)
	{
		const string Prefix = "_xlfn.";
		if (name == Prefix + "_FV")
		{
			return "_FV";
		}

		if (name.StartsWith(Prefix, StringComparison.Ordinal))
		{
			var function = name.Substring(Prefix.Length);
			if ((layout == FormulaLayout.Biff8 && FunctionTable.Contains(function)) || Array.IndexOf(BareFutureFunctions, function) >= 0)
			{
				return function;
			}
		}

		return name;
	}

	/// <summary>What an extern sheet names, and its text before a reference's <c>!</c>.</summary>
	/// <param name="sheet">The extern sheet.</param>
	/// <param name="books">The supporting books.</param>
	/// <param name="external">Each book's place among the external books, 1-based, or 0.</param>
	/// <param name="sheets">The workbook's sheets.</param>
	/// <param name="text">The text, when it names sheets.</param>
	/// <param name="problem">Why it can't be rendered, when it can't.</param>
	/// <returns>The state.</returns>
	private static ExternState Extern(ExternSheet sheet, IReadOnlyList<ExternBook> books, int[] external, IReadOnlyList<string> sheets, out byte[]? text, out string? problem)
	{
		text = null;
		problem = null;
		if ((uint)sheet.Book >= (uint)books.Count)
		{
			problem = $"is of book {sheet.Book}, past the workbook's {books.Count}";

			return ExternState.Invalid;
		}

		var book = books[sheet.Book];
		IReadOnlyList<string> names;
		switch (book.Kind)
		{
			case ExternBookKind.Self:
				names = sheets;

				break;
			case ExternBookKind.External when book.Sheets.Count > 0:
				names = book.Sheets;

				break;
			case ExternBookKind.External:
				problem = "is another workbook's, whose sheets the workbook part doesn't name";

				return ExternState.Invalid;
			case ExternBookKind.AddIn:
				problem = "is the add-ins', which have no sheets";

				return ExternState.Invalid;
			default:
				problem = "is the workbook's link to itself, which isn't rendered";

				return ExternState.Invalid;
		}

		if (book.Kind == ExternBookKind.Self && (sheet.First == -1 || sheet.Last == -1))
		{
			return ExternState.Deleted;
		}

		if (sheet.First < 0 || sheet.Last < 0)
		{
			problem = "names no sheet";

			return ExternState.Invalid;
		}

		if (sheet.First >= names.Count || sheet.Last >= names.Count)
		{
			problem = $"names sheet {Math.Max(sheet.First, sheet.Last)}, past the {names.Count} its book has";

			return ExternState.Invalid;
		}

		if (sheet.Last < sheet.First)
		{
			problem = "names a range of sheets whose last is before its first";

			return ExternState.Invalid;
		}

		var first = names[sheet.First];
		var number = external[sheet.Book] > 0 ? "[" + external[sheet.Book] + "]" : "";
		text = Encoding.UTF8.GetBytes(FormulaSheets.Text(first, sheet.First == sheet.Last ? first : names[sheet.Last], number));

		return ExternState.Sheets;
	}

	/// <summary>
	/// A supporting book's names as a <c>PtgNameX</c> writes them: an add-in's, as they are. Another workbook's (its
	/// <c>[n]!Name</c> or <c>[n]Sheet!Name</c>, and a DDE or OLE link's items) are in no sample, and are refused, as are
	/// those through the workbook's link to itself. The workbook's own book's are its names (<see cref="TryGetOwnName"/>).
	/// </summary>
	/// <param name="book">The book.</param>
	/// <param name="problem">Why they can't be rendered, when they can't.</param>
	/// <returns>The names, UTF-8, or <see langword="null"/>.</returns>
	private static byte[][]? BookNames(ExternBook book, out string? problem)
	{
		switch (book.Kind)
		{
			case ExternBookKind.AddIn:
				break;
			case ExternBookKind.External:
				problem = "names another workbook's name, whose form in an .xlsx no sample shows (its sheet's scope, a DDE or OLE link's item), and isn't rendered";

				return null;
			default:
				problem = "names a name through the workbook's link to itself, which isn't rendered";

				return null;
		}

		problem = null;
		var names = new byte[book.Names.Count][];
		for (var i = 0; i < names.Length; i++)
		{
			names[i] = Encoding.UTF8.GetBytes(book.Names[i]);
		}

		return names;
	}

	/// <summary>A table as a structured reference writes it.</summary>
	internal sealed class Table
	{
		/// <summary>Creates the table's texts.</summary>
		/// <param name="table">The table.</param>
		public Table(FormulaTable table)
		{
			Name = Encoding.UTF8.GetBytes(table.Name);
			Columns = new byte[table.Columns.Count][];
			LoneSurrogates = new char[table.Columns.Count];
			for (var i = 0; i < Columns.Length; i++)
			{
				var column = table.Columns[i];
				var escaped = new StringBuilder(column.Length);
				for (var c = 0; c < column.Length; c++)
				{
					var character = column[c];
					if (char.IsHighSurrogate(character) && c + 1 < column.Length && char.IsLowSurrogate(column[c + 1]))
					{
						escaped.Append(character).Append(column[++c]);

						continue;
					}

					if (char.IsSurrogate(character) && LoneSurrogates[i] == '\0')
					{
						LoneSurrogates[i] = character;
					}

					if (character is '\'' or '[' or ']' or '#')
					{
						escaped.Append('\'');
					}

					escaped.Append(character);
				}

				Columns[i] = Encoding.UTF8.GetBytes(escaped.ToString());
			}
		}

		/// <summary>The table's name, UTF-8.</summary>
		public byte[] Name { get; }

		/// <summary>
		/// Each column's name as a structured reference writes it, UTF-8: <c>'</c> before each <c>'</c>, <c>[</c>, <c>]</c>
		/// and <c>#</c>, as Excel's <c>.xlsx</c> holds them (session K2's fidelity probe; a <c>#</c> past the first character
		/// inferred), every other character as it is (controls and spaces at the ends, which the probe doesn't hold,
		/// inferred from its line feed).
		/// </summary>
		public byte[][] Columns { get; }

		/// <summary>
		/// Each column's first lone surrogate, which UTF-8 can't write, or <c>\0</c> for a name without one: a guard, since a
		/// file's names are decoded with U+FFFD in a lone surrogate's place (<c>Biff12Text</c>).
		/// </summary>
		public char[] LoneSurrogates { get; }
	}
}
