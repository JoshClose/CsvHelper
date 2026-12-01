namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// LibreOffice as a reader of the corpus's plain binary workbooks (<see cref="BinaryOracleTests.PlainBinaries"/>; Phase 10's
/// step 17a, recommendations 37 and 38 of the plan of steps 14 to 21): each converted to CSV in en-US, a file per sheet,
/// and compared both ways with what CsvHelper.Excel reads: the sheets (a worksheet LibreOffice didn't export, and a sheet it
/// exported values of that CsvHelper.Excel doesn't read), every text, boolean and error cell CsvHelper.Excel reads against
/// the text LibreOffice exports for it, and every text LibreOffice exports where CsvHelper.Excel reads no value. LibreOffice
/// must agree but in the lines listed here, each a sheet or a cell with what both read there and why. CI installs
/// LibreOffice; elsewhere the tests are skipped without it.
/// </summary>
public class BinaryLibreOfficeTests
{
	/// <summary>LibreOffice's <c>.xls</c> import reads every boolean as a number.</summary>
	private const string XlsBooleans =
		"LibreOffice's .xls import reads a boolean, a constant or a formula's result, as a number, 1 or 0; Excel shows TRUE or FALSE, as LibreOffice does for the .xlsx twin";

	/// <summary>LibreOffice's <c>.xlsb</c> import reads a boolean formula result as a number (Phase 10's design, "Checked on 2026-11-20").</summary>
	private const string XlsbBooleanResults =
		"LibreOffice's .xlsb import reads a boolean formula result as a number, 1 or 0; Excel shows TRUE or FALSE, as LibreOffice does for the .xlsx twin and for an .xlsb's boolean constants";

	/// <summary>LibreOffice's <c>.xlsb</c> import decodes <c>_x0041_</c> (Phase 10's design, "Checked on 2026-11-20").</summary>
	private const string XlsbEscapes = "LibreOffice's .xlsb import decodes _x0041_ in a string to A; an .xlsb's strings have no escapes, and Excel, and LibreOffice for the .xlsx twin, show _x0041_";

	/// <summary>LibreOffice's <c>.xlsb</c> import reads the error <c>#REF!</c> as <c>#NAME?</c>.</summary>
	private const string XlsbRefAsName = "LibreOffice's .xlsb import reads the error constant #REF! as #NAME?, as its .xlsx import does; Excel, and LibreOffice for an .xls, show #REF!";

	/// <summary>LibreOffice shows its own result of a formula.</summary>
	private const string OwnResults =
		"LibreOffice computes the formula and shows its own result, where Excel shows the one the file caches: an error code of its own (Err:502 for SQRT(-1); Err:508, 511 or 520, or #REF!, for a reference, a name or a table's row it can't resolve), #ADDIN? or #MACRO? for a function it doesn't take, or the first value of a dynamic array (SEQUENCE) where Excel cached a rich value's #VALUE!";

	/// <summary>LibreOffice's <c>.xls</c> export writes error literals as formulas.</summary>
	private const string ErrorLiterals =
		"LibreOffice's .xls export wrote the error as a formula (=#N/A, =\"#ref!\", =\"nosuchname\") over another cached error, which Excel shows; LibreOffice computes the formula";

	/// <summary>LibreOffice has no <c>#GETTING_DATA</c>.</summary>
	private const string GettingData = "LibreOffice reads the error constant #GETTING_DATA (0x2B), which it doesn't have, as Err:515; Excel shows #GETTING_DATA";

	/// <summary>LibreOffice exports a macro sheet's cells.</summary>
	private const string MacroSheet =
		"Macro1 is an Excel 4.0 macro sheet, which CsvHelper.Excel lists as ExcelSheetKind.MacroSheet and these oracles don't read (only worksheets); LibreOffice exports its cells (its macro's text) as a sheet's";

	/// <summary>The basic workbook's boolean constants: each cell and what CsvHelper.Excel and LibreOffice's <c>.xls</c> import read.</summary>
	private static readonly (string Cell, string Found)[] BasicBooleans =
	[
		("Data!B8", "ours TRUE, theirs 1"),
		("Data!B9", "ours FALSE, theirs 0"),
		("'Q1 Orders'!D2", "ours TRUE, theirs 1"),
		("'Q1 Orders'!D3", "ours FALSE, theirs 0"),
		("'Q1 Orders'!D4", "ours TRUE, theirs 1"),
	];

	/// <summary>The typed workbook's boolean formula results: each cell and what both read.</summary>
	private static readonly (string Cell, string Found)[] TypedBooleanResults =
	[
		("Formulas!K8", "ours FALSE, theirs 0"),
		("Formulas!K9", "ours FALSE, theirs 0"),
		("Formulas!K10", "ours TRUE, theirs 1"),
		("Formulas!K11", "ours TRUE, theirs 1"),
		("Formulas!K12", "ours TRUE, theirs 1"),
		("Formulas!E18", "ours TRUE, theirs 1"),
	];

	/// <summary>The typed workbook's boolean constants: each cell and what both read.</summary>
	private static readonly (string Cell, string Found)[] TypedBooleans = [("Numbers!B29", "ours TRUE, theirs 1"), ("Numbers!B30", "ours FALSE, theirs 0")];

	/// <summary>The text workbook's boolean formula results: each cell and what both read.</summary>
	private static readonly (string Cell, string Found)[] TextBooleanResults =
	[
		("Text!B50", "ours TRUE, theirs 1"),
		("Text!B52", "ours TRUE, theirs 1"),
		("Text!B53", "ours FALSE, theirs 0"),
	];

	/// <summary>The sheets and cells where LibreOffice exports a plain binary workbook otherwise: each, what both read, and why.</summary>
	private static readonly (string File, string Cell, string Found, string Reason)[] Differences =
	[
		.. At(XlsBooleans, ["excel/basic.xls", "excel/legacy.xls", "windows/legacy-v4.xls", "libreoffice/basic.xls", "poi/hssf.xls"], BasicBooleans),
		.. At(XlsBooleans, ["excel/typed.xls", "excel/typed-1904.xls", "libreoffice/typed.xls", "poi/typed.xls"], [.. TypedBooleanResults, .. TypedBooleans]),
		.. At(XlsBooleans, ["excel/text.xls"], TextBooleanResults),
		.. At(XlsbBooleanResults, ["excel/typed.xlsb", "excel/typed-1904.xlsb"], TypedBooleanResults),
		.. At(XlsbBooleanResults, ["excel/text.xlsb"], TextBooleanResults),
		.. At(XlsbEscapes, ["excel/binary.xlsb"], [("Data!B20", "ours _x0041_, theirs A")]),
		.. At(XlsbRefAsName, ["excel/typed.xlsb", "excel/typed-1904.xlsb"], [("Numbers!B34", "ours #REF!, theirs #NAME?")]),
		.. At(XlsbRefAsName, ["excel/errors.xlsb"], [("Errors!B4", "ours #REF!, theirs #NAME?")]),
		.. At(OwnResults, ["excel/typed.xls", "excel/typed-1904.xls"], [("Numbers!B41", "ours #NUM!, theirs Err:502"), ("Numbers!B44", "ours #NAME?, theirs Err:508")]),
		.. At(OwnResults, ["excel/typed.xlsb", "excel/typed-1904.xlsb"], [("Numbers!B41", "ours #NUM!, theirs Err:502"), ("Numbers!B44", "ours #NAME?, theirs Err:520")]),
		.. At(OwnResults, ["poi/typed.xls"], [("Formulas!A18", "ours #REF!, theirs Err:520"), ("Numbers!B41", "ours #NUM!, theirs Err:502")]),
		.. At(OwnResults, ["libreoffice/typed.xls"], [("Numbers!B41", "ours #VALUE!, theirs Err:502"), ("Numbers!B45", "ours #N/A, theirs Err:533")]),
		.. At(OwnResults, ["excel/text.xls"], [("Text!B31", "ours #NAME?, theirs #ADDIN?"), ("Text!B35", "ours #NAME?, theirs Err:508"), ("Text!B62", "ours #VALUE!, theirs Err:520")]),
		.. At(OwnResults, ["excel/text.xlsb"], [("Text!B35", "ours #NAME?, theirs Err:511"), ("Text!B62", "ours #VALUE!, theirs #REF!")]),
		.. At(
			OwnResults,
			["excel/errors.xls"],
			[
				("Errors!E1", "ours #VALUE!, theirs 1"),
				("Errors!E3", "ours #VALUE!, theirs #MACRO?"),
				("Errors!E4", "ours #VALUE!, theirs Err:520"),
				("Errors!E5", "ours #VALUE!, theirs #MACRO?"),
				("Errors!E7", "ours #NAME?, theirs #ADDIN?"),
				("Errors!E8", "ours #NUM!, theirs Err:502"),
			]),
		.. At(
			OwnResults,
			["excel/errors.xlsb"],
			[
				("Errors!E1", "ours #VALUE!, theirs 1"),
				("Errors!E3", "ours #VALUE!, theirs #MACRO?"),
				("Errors!E4", "ours #VALUE!, theirs #MACRO?"),
				("Errors!E5", "ours #VALUE!, theirs #MACRO?"),
				("Errors!E8", "ours #NUM!, theirs Err:502"),
			]),
		.. At(
			ErrorLiterals,
			["libreoffice/typed.xls"],
			[
				("Formulas!J14", "ours #NAME?, theirs #N/A"),
				("Formulas!A18", "ours #NAME?, theirs #VALUE!"),
				("Numbers!B31", "ours #NULL!, theirs #N/A"),
				("Numbers!B32", "ours #DIV/0!, theirs #N/A"),
				("Numbers!B33", "ours #VALUE!, theirs #N/A"),
				("Numbers!B34", "ours #NAME?, theirs #ref!"),
				("Numbers!B35", "ours #NAME?, theirs #N/A"),
				("Numbers!B36", "ours #NUM!, theirs #N/A"),
				("Numbers!B44", "ours #NAME?, theirs nosuchname"),
			]),
		.. At(GettingData, ["excel/errors.xls"], [("Errors!B8", "ours #GETTING_DATA, theirs Err:515")]),
		.. At(MacroSheet, ["excel/dialog.xls", "excel/dialog.xlsb"], [("Macro1!", "ours none, theirs a sheet with values")]),
	];

	[Fact]
	public void ListsOnlyPlainBinaryWorkbooks() => Assert.All(Differences, d => Assert.Contains(d.File, BinaryOracleTests.PlainBinaries));

	[LibreOfficeTheory]
	[InlineData("excel/basic.xls")]
	public void ComparesBothWays(string file)
	{
		// basic.xls's Data dropped by CsvHelper.Excel, or not exported by LibreOffice, and one of its texts dropped by
		// CsvHelper.Excel: each a difference.
		var ours = CorpusFiles.Read(file, out _);
		var exported = LibreOffice.BinarySheets(file);
		List<string[]>? Records(string sheet) => LibreOffice.BinarySheet(file, sheet);
		var listed = Differences.Where(d => d.File == file).Select(d => $"{d.Cell}: {d.Found}").OrderBy(d => d, StringComparer.Ordinal);

		Assert.Equal(listed, LibreOfficeDifferences(ours, exported, Records).OrderBy(d => d, StringComparer.Ordinal));
		Assert.Contains("Data!: ours none, theirs a sheet with values", LibreOfficeDifferences(BinaryOracleTests.Without(ours, "Data"), exported, Records));
		Assert.Contains("Data!: ours a worksheet, theirs not exported", LibreOfficeDifferences(ours, [.. exported.Where(s => s != "Data")], Records));
		var text = ours["Data"].First(c => c.Value.Kind == SheetCellKind.Text);
		var dropped = BinaryOracleTests.Without(ours, "Data");
		dropped["Data"] = ours["Data"].Where(c => c.Key != text.Key).ToDictionary(c => c.Key, c => c.Value);
		Assert.Contains(
			$"{new SheetLocation("Data").Cell(text.Key.Column, text.Key.Row)}: ours valueless, theirs {CellValue.Show(text.Value.Text)}",
			LibreOfficeDifferences(dropped, exported, Records));
	}

	[LibreOfficeTheory]
	[MemberData(nameof(BinaryOracleTests.Files), MemberType = typeof(BinaryOracleTests))]
	public void MatchesLibreOfficesCells(string file) =>
		BinaryOracleTests.AssertListed(file, Differences, LibreOfficeDifferences(CorpusFiles.Read(file, out _), LibreOffice.BinarySheets(file), s => LibreOffice.BinarySheet(file, s)));

	/// <summary>
	/// The differences between CsvHelper.Excel's cells and LibreOffice's export, one line each, its sheet or cell first: a
	/// worksheet CsvHelper.Excel reads that LibreOffice didn't export; a sheet LibreOffice exported a text of that
	/// CsvHelper.Excel doesn't read; and, in the sheets both have, each text, boolean or error cell of ours whose text
	/// LibreOffice exports otherwise, and each text LibreOffice exports where ours has no value.
	/// </summary>
	/// <param name="ours">CsvHelper.Excel's cells.</param>
	/// <param name="exported">The sheets LibreOffice exported.</param>
	/// <param name="records">A sheet's records as LibreOffice exported them, by the sheet's name.</param>
	/// <returns>The differences, such as <c>Data!B8: ours TRUE, theirs 1</c>.</returns>
	private static List<string> LibreOfficeDifferences(SheetCells ours, IReadOnlyCollection<string> exported, Func<string, List<string[]>?> records)
	{
		var differences = new List<string>();
		foreach (var sheet in exported.Where(s => !ours.ContainsKey(s)).OrderBy(s => s, StringComparer.Ordinal))
		{
			if (records(sheet) is { } rows && rows.Any(r => r.Any(f => f.Length > 0)))
			{
				differences.Add($"{new SheetLocation(sheet).QuotedName}!: ours none, theirs a sheet with values");
			}
		}

		foreach (var pair in ours.OrderBy(p => p.Key, StringComparer.Ordinal))
		{
			var sheet = new SheetLocation(pair.Key);
			var rows = exported.Contains(pair.Key) ? records(pair.Key) : null;
			if (rows is null)
			{
				differences.Add($"{sheet.QuotedName}!: ours a worksheet, theirs not exported");

				continue;
			}

			var theirKeys = rows.SelectMany((record, r) => record.Select((field, c) => (Field: field, Key: ((long)r + 1, c)))).Where(f => f.Field.Length > 0).Select(f => f.Key);
			foreach (var key in pair.Value.Keys.Union(theirKeys).OrderBy(k => k.Item1).ThenBy(k => k.Item2))
			{
				var (row, column) = key;
				var theirs = row - 1 < rows.Count && column < rows[(int)row - 1].Length ? rows[(int)row - 1][column] : "(none)";
				if (!pair.Value.TryGetValue(key, out var value))
				{
					differences.Add($"{sheet.Cell(column, row)}: ours valueless, theirs {CellValue.Show(theirs)}");
				}
				else if (Shown(value) is { } expected && theirs != expected)
				{
					differences.Add($"{sheet.Cell(column, row)}: ours {CellValue.Show(expected)}, theirs {CellValue.Show(theirs)}");
				}
			}
		}

		return differences;
	}

	/// <summary>The differences listed for each of some files at the same cells, for one reason.</summary>
	/// <param name="reason">Why LibreOffice reads the cells otherwise.</param>
	/// <param name="files">The files.</param>
	/// <param name="cells">Each cell, and what CsvHelper.Excel and LibreOffice read there.</param>
	/// <returns>The listed differences.</returns>
	private static IEnumerable<(string File, string Cell, string Found, string Reason)> At(string reason, string[] files, (string Cell, string Found)[] cells) =>
		files.SelectMany(f => cells.Select(c => (f, c.Cell, c.Found, reason)));

	/// <summary>
	/// The text LibreOffice exports for a cell CsvHelper.Excel reads, in en-US: a text's or an error's own, and a boolean's
	/// <c>TRUE</c> or <c>FALSE</c>; <see langword="null"/> for numbers, dates and durations, whose shown text is their
	/// format's, which the display set's oracles compare.
	/// </summary>
	/// <param name="value">The cell's value.</param>
	/// <returns>The text, or <see langword="null"/> when the cell isn't compared.</returns>
	private static string? Shown(CellValue value) => value.Kind switch
	{
		SheetCellKind.Text or SheetCellKind.Error => value.Text,
		SheetCellKind.Bool => value.Text == "1" ? "TRUE" : "FALSE",
		_ => null,
	};
}
