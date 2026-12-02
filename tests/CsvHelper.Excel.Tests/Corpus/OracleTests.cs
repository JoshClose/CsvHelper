namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// Every workbook of the corpus, read by CsvHelper.Excel and by each oracle, cell by cell. CsvHelper.Excel must match the
/// Open XML SDK's raw cells read by its documented rules exactly. ClosedXML and ExcelDataReader must agree with it except
/// in the cells listed here, each with its reason: their dates as <see cref="DateTime"/> and durations as
/// <see cref="TimeSpan"/> against CsvHelper.Excel's conversions, and ClosedXML's <c>FormulaA1</c> against the formulas
/// read as text. Excel's own answers (<see cref="ExcelAnswersTests"/>) side with CsvHelper.Excel in each listed cell,
/// unless that test lists it too. The sheets are compared both ways, as <see cref="BinaryOracleTests"/> compares them
/// (Phase 10's step 17b): a worksheet CsvHelper.Excel reads that an oracle lacks, and a sheet an oracle reads something of
/// that CsvHelper.Excel doesn't read, are differences; and so is each text LibreOffice exports where CsvHelper.Excel reads
/// no value.
/// </summary>
public class OracleTests
{
	/// <summary>ClosedXML returns a line break of an inline string or a <c>str</c> value as CR LF.</summary>
	private const string LineBreaks = "ClosedXML returns the line break of an inline or str text as CR LF; Excel keeps it LF";

	private const string TimesAsTimeSpans = "ClosedXML reads a time of day (h:mm:ss) as a TimeSpan, as it does elapsed time; it's a time, not a duration";

	/// <summary>ClosedXML doesn't decode the escapes of an inline string or a <c>str</c> value.</summary>
	private const string Escapes = "ClosedXML doesn't decode the _xHHHH_ escapes of an inline or str text; Excel decodes them";

	/// <summary>ClosedXML keeps the white space around a text without <c>xml:space="preserve"</c>.</summary>
	private const string Spaces = "ClosedXML keeps the white space around a text that xml:space=\"preserve\" doesn't apply to; Excel trims it";

	/// <summary>ExcelDataReader reads an ISO 8601 date and time as a <see cref="DateTimeOffset"/>, and puts a time alone on today's date.</summary>
	private const string LocalDateTimes = "ExcelDataReader reads a t=\"d\" date and time as a DateTimeOffset in the local time zone, a time alone on today's date, and a date with 17 digits of fraction, or in a format it doesn't take for a date, as text";

	/// <summary>ExcelDataReader takes built-in number formats 79 and 80 for each other's.</summary>
	internal const string IdsSeventyNineAndEighty = "ExcelDataReader takes built-in ids 79 for elapsed time and 80 for a time of day; Excel shows 79 as mm:ss and 80 as [h]:mm:ss";

	/// <summary>ExcelDataReader classifies some formats' sections otherwise than Excel.</summary>
	internal const string FormatSections = "ExcelDataReader classifies e (an era's year) as a number, yyyy-mm-dd [h]:mm as elapsed time and 0;yyyy as a date; Excel takes the first section only, a date part over elapsed time, and e for a date";

	private const string UnroundedTimeSpans = "ExcelDataReader's TimeSpan isn't rounded to the millisecond on .NET (00:59:59.9999999 for 0.041666666666666664 days), where TimeSpan.FromDays doesn't round; CsvHelper.Excel's is, as Excel shows it";

	private const string FrameworkOverflow = "a number past the largest double, from a producer's 15 or 16 digits: .NET Framework's double.Parse throws on it, so ExcelDataReader there gives its text, where .NET gives infinity, as CsvHelper.Excel's number does";

	/// <summary>ExcelDataReader gives serial 60, 1900-02-29, as 1900-02-28.</summary>
	internal const string SerialSixty = "serial 60 is 1900-02-29, which Excel shows and no DateTime has: ExcelDataReader gives 1900-02-28, CsvHelper.Excel no date (decision 10)";

	/// <summary>ExcelDataReader gives a serial past the last day as a number.</summary>
	internal const string PastTheLastDay = "a serial past the date system's last day, 9999-12-31: ExcelDataReader gives the number, CsvHelper.Excel a date cell that no date target takes";

	/// <summary>ExcelDataReader gives a negative serial as a date.</summary>
	internal const string NegativeSerials = "a negative serial: ExcelDataReader gives a date before the date system's day 0, CsvHelper.Excel none, as Excel shows none in the 1900 system";

	private const string DateCompatibility = "a Strict workbook (dateCompatibility=\"0\") counts days as OLE Automation dates do; its 1899-12-30, which the 1900 system lacks, stays text";

	private const string NumberCellText = "ClosedXML wrote NA()'s result #N/A as a number cell: ExcelDataReader reads it as text, CsvHelper.Excel as the number cell it is";

	private const string ArrayFormulas = "ClosedXML repeats a legacy array formula in each of its cells; CsvHelper.Excel reads the other cells' values, which the file gives them (decision 16)";

	private const string ColumnsToTheEnd = "ClosedXML shows the columns of a col that runs to the grid's last column (D:XFD, hidden); Excel hides them";

	private const string BuiltInPrefix = "ClosedXML keeps a built-in name's _xlnm. prefix (_xlnm._FilterDatabase); CsvHelper.Excel leaves it out, as Excel shows it";

	private const string PageSetupNames = "ClosedXML reads the print area and print titles into its page setup, not its defined names";

	private const string ZeroHeight = "the oracle shows the rows a zeroHeight sheet lacks (Filtered's empty row 6, which the producer leaves out); Excel hides them";

	private const string HiddenTrue ="ExcelDataReader reads a row as hidden (a RowHeight of 0) from hidden=\"1\" alone; POI and LibreOffice write hidden=\"true\", which Excel hides";

	/// <summary>The messy workbooks but openpyxl's, which ClosedXML and Excel can't open.</summary>
	private static readonly string[] MessyFiles = ["closedxml/messy.xlsx", "excel/messy.xlsx", "libreoffice/messy.xlsx", "poi/messy.xlsx", "xlsxwriter/messy.xlsx"];

	private const string OwnTable ="ClosedXML gives a structured reference to the table the cell is in without the table's name, as Excel shows it: Sales[Qty] in Sales' totals row as [Qty]";

	private const string ComputedResults = "LibreOffice computes a formula's result itself, and shows its own error for FILTER of nothing (Err:533)";

	/// <summary>LibreOffice doesn't decode the escapes of a <c>str</c> value.</summary>
	private const string StrEscapes = "LibreOffice doesn't decode the _xHHHH_ escapes of a str value; Excel decodes them";

	/// <summary>LibreOffice keeps the white space around a text without <c>xml:space="preserve"</c>.</summary>
	private const string KeptSpaces = "LibreOffice keeps the white space around a text that xml:space=\"preserve\" doesn't apply to; Excel trims it";

	/// <summary>A formula the producer stored without its value, which LibreOffice computes (step 17b).</summary>
	private const string UncachedFormulas = "the producer stored the formula without its value (openpyxl's empty v under fullCalcOnLoad, ClosedXML's intersection B2:B3 C2:C3), which CsvHelper.Excel reads as valueless, as stored, and LibreOffice computes";

	/// <summary>An array formula's other cells, which the producer wrote without values, and LibreOffice computes (step 17b).</summary>
	private const string UncachedArrayCells = "the producer wrote no value in an array formula's other cells (G15 and G16 of G14:G16), which CsvHelper.Excel reads as valueless and LibreOffice computes";

	/// <summary>A pivot table's sheet without its cells, which LibreOffice builds (step 17b).</summary>
	private const string PivotCells = "Google Sheets writes a pivot table's sheet without its cells, which LibreOffice builds from the pivot table, as Excel does (ExcelAnswersTests.PivotTable)";

	/// <summary>The formula cells of openpyxl's typed workbooks, all of which it writes without values: 84 cells.</summary>
	private static readonly string[] OpenpyxlTypedFormulas =
	[
		.. Enumerable.Range(38, 7).Select(r => $"Numbers!B{r}"),
		.. Enumerable.Range(8, 5).SelectMany(r => "ABCDEFGHIJK".Select(c => $"Formulas!{c}{r}")),
		.. "ABCDEGI".Select(c => $"Formulas!{c}14"),
		.. new[] { 15, 16, 18 }.SelectMany(r => "ABCDE".Select(c => $"Formulas!{c}{r}")),
	];

	/// <summary>ExcelDataReader reads only <c>1</c> as true.</summary>
	private const string Booleans = "the Open XML SDK writes booleans as true and false; ExcelDataReader reads only 1 as true, and Excel reads both";

	/// <summary>
	/// The workbook whose zip .NET Framework's <c>System.IO.Packaging</c> (WindowsBase), which the Open XML SDK and
	/// ClosedXML use there, rejects: POI's SXSSF writes a Zip64 data descriptor (8-byte sizes) after each entry, and its
	/// central directory declares version 20 beside the local headers' 45. WindowsBase wants each local header's version
	/// to equal its central header's, and an 8-byte descriptor only under version 45; a local Zip64 field isn't needed.
	/// Excel, .NET's packaging and <c>ZipArchive</c> read it.
	/// </summary>
	private const string Zip64Descriptors = "poi/sxssf.xlsx";

	/// <summary>
	/// The workbook whose relationships <c>System.IO.Packaging</c> rejects on every target: Google Sheets wrote a
	/// relationship with no <c>Id</c> or <c>Target</c> in its pivot cache's relationships (POI's bug 64450). Excel opens it;
	/// CsvHelper.Excel ignores such a relationship, and doesn't read pivot caches.
	/// </summary>
	private const string RelationshipWithoutId = "google/64450.xlsx";

	/// <summary>The files whose Data!B33 is a time of day (<c>h:mm:ss</c>), which ClosedXML reads as a <see cref="TimeSpan"/>.</summary>
	private static readonly string[] TimeOfDayFiles =
	[
		"closedxml/basic.xlsx", "epplus/basic.xlsx", "excel/basic.xlsx", "excel/date1904.xlsx", "excel/macro.xlsm", "excel/template.xltx",
		"largexlsx/basic.xlsx", "libreoffice/basic-ooxml.xlsx", "libreoffice/basic.xlsx", "openpyxl/basic.xlsx", "openxmlsdk/basic.xlsx",
		"poi/sxssf.xlsx", "poi/xssf.xlsx", "spreadcheetah/basic.xlsx", "xlsxwriter/basic.xlsx", "xlsxwriter/constant_memory.xlsx",
	];

	/// <summary>The cells where ClosedXML reads the corpus otherwise, and why.</summary>
	private static readonly (string File, string Cell, string Reason)[] ClosedXmlDifferences =
	[
		.. TimeOfDayFiles.Select(f => (f, "Data!B33", TimesAsTimeSpans)),
		("largexlsx/basic.xlsx", "Data!B18", LineBreaks),
		("largexlsx/basic.xlsx", "Data!B20", Escapes),
		("miniexcel/basic.xlsx", "Data!B16", Escapes),
		("miniexcel/basic.xlsx", "Data!B19", Escapes),
		("miniexcel/basic.xlsx", "Data!B20", Escapes),
		("openpyxl/basic.xlsx", "Data!B18", LineBreaks),
		("openpyxl/basic.xlsx", "Data!B20", Escapes),
		("pandas/openpyxl.xlsx", "Data!B17", LineBreaks),
		("pandas/openpyxl.xlsx", "Data!B19", Escapes),
		("poi/sxssf.xlsx", "Data!B18", LineBreaks),
		("poi/sxssf.xlsx", "Data!B20", Escapes),
		("spreadcheetah/basic.xlsx", "Data!B17", Spaces),
		("spreadcheetah/basic.xlsx", "Data!B18", LineBreaks),
		("spreadcheetah/basic.xlsx", "Data!B20", Escapes),
		("xlsxwriter/constant_memory.xlsx", "Data!B18", LineBreaks),
		("xlsxwriter/constant_memory.xlsx", "Data!B19", Escapes),
		("xlsxwriter/constant_memory.xlsx", "Data!B20", Escapes),
	];

	/// <summary>
	/// The workbooks ClosedXML 0.105.1 can't open, with the exception it throws: its Strict t="d" parser, which takes
	/// neither Excel's 17 digits of fraction nor openpyxl's dates without a fraction; serial 60 in a date format, which it
	/// rejects in the 1904 date system too; a number past the largest double, from the producers that write 15 or 16
	/// digits; and openpyxl's messy workbook, which gives a name of Tables the chartsheet's index
	/// (<see cref="ExcelAnswersTests.Refused"/>), where ClosedXML finds no worksheet. CsvHelper.Excel reads each.
	/// </summary>
	private static readonly Dictionary<string, string> ClosedXmlRejects = new()
	{
		["excel/strict.xlsx"] = "System.FormatException",
		["excel/typed-strict.xlsx"] = "System.FormatException",
		["openpyxl/typed-isodates.xlsx"] = "System.FormatException",
		["excel/typed.xlsx"] = "System.ArgumentException",
		["excel/typed-1904.xlsx"] = "System.ArgumentException",
		["libreoffice/typed.xlsx"] = "System.ArgumentException",
		["poi/typed.xlsx"] = "System.ArgumentException",
		["closedxml/typed.xlsx"] = "System.ArgumentException",
		["openpyxl/typed.xlsx"] = "System.ArgumentException",
		["xlsxwriter/typed.xlsx"] = "System.ArgumentException",
		["openpyxl/messy.xlsx"] = "System.ArgumentException",
	};

	/// <summary>The formula cells where ClosedXML's <c>FormulaA1</c> differs from the formula read as text, and why.</summary>
	private static readonly (string File, string Cell, string Reason)[] ClosedXmlFormulaDifferences =
	[
		("google/66365.xlsx", "Sheet1!B2", ArrayFormulas),
		.. new[] { "excel/messy.xlsx", "libreoffice/messy.xlsx", "poi/messy.xlsx" }.Select(f => (f, "Tables!B5", OwnTable)),
	];

	/// <summary>The typed workbooks' "Dates" cells where ExcelDataReader's formats, serial 60, the limits and negatives differ, for every producer.</summary>
	private static readonly (string Cell, string Reason)[] TypedDates =
	[
		("Dates!B67", FormatSections), ("Dates!B68", FormatSections), ("Dates!B75", FormatSections),
		("Dates!B95", SerialSixty), ("Dates!B96", SerialSixty), ("Dates!B100", PastTheLastDay), ("Dates!B101", NegativeSerials),
	];

	/// <summary>The cells where ExcelDataReader reads the corpus otherwise, and why.</summary>
	private static readonly (string File, string Cell, string Reason)[] ExcelDataReaderDifferences =
	[
		("excel/strict.xlsx", "Data!B32", LocalDateTimes),
		("excel/strict.xlsx", "Data!B33", LocalDateTimes),
		("openxmlsdk/basic.xlsx", "Data!B8", Booleans),
		("openxmlsdk/basic.xlsx", "'Q1 Orders'!D2", Booleans),
		("openxmlsdk/basic.xlsx", "'Q1 Orders'!D4", Booleans),
		.. new[] { "excel/typed.xlsx", "closedxml/typed.xlsx", "openpyxl/typed.xlsx", "openpyxl/typed-isodates.xlsx", "poi/typed.xlsx", "xlsxwriter/typed.xlsx" }
			.SelectMany(f => TypedDates.Select(d => (f, d.Cell, d.Reason))),
		.. TypedDates.Where(d => d.Cell != "Dates!B68").Select(d => ("libreoffice/typed.xlsx", d.Cell, d.Reason)),
		("excel/typed-1904.xlsx", "Dates!B67", FormatSections),
		("excel/typed-1904.xlsx", "Dates!B68", FormatSections),
		("excel/typed-1904.xlsx", "Dates!B75", FormatSections),
		("excel/typed-1904.xlsx", "Dates!B98", PastTheLastDay),
		("excel/typed-1904.xlsx", "Dates!B99", PastTheLastDay),
		("excel/typed-1904.xlsx", "Dates!B100", PastTheLastDay),
		("excel/typed-1904.xlsx", "Dates!B101", NegativeSerials),
		.. new[] { "closedxml/typed.xlsx", "poi/typed.xlsx", "xlsxwriter/typed.xlsx" }
			.SelectMany(f => new[] { (f, "Dates!B41", IdsSeventyNineAndEighty), (f, "Dates!B42", IdsSeventyNineAndEighty) }),
#if NETFRAMEWORK
		.. new[] { "openpyxl/typed.xlsx", "openpyxl/typed-isodates.xlsx", "xlsxwriter/typed.xlsx", "closedxml/typed.xlsx" }
			.Select(f => (f, "Numbers!B21", FrameworkOverflow)),
#else
		.. new[] { "openpyxl/typed.xlsx", "openpyxl/typed-isodates.xlsx", "xlsxwriter/typed.xlsx" }
			.SelectMany(f => new[] { (f, "Dates!B87", UnroundedTimeSpans), (f, "Dates!B90", UnroundedTimeSpans) }),
#endif
		.. Enumerable.Range(107, 6).Select(r => ("openpyxl/typed-isodates.xlsx", $"Dates!B{r}", LocalDateTimes)),
		("closedxml/typed.xlsx", "Numbers!B38", NumberCellText),
		.. new[] { 53, 54, 55, 56, 57, 58, 59, 60, 61, 62, 63, 64, 65, 66, 67, 75, 92, 96, 99, 102, 103, 104, 105, 106, 107, 108 }
			.Select(r => ("excel/typed-strict.xlsx", $"Dates!B{r}", LocalDateTimes)),
		("excel/typed-strict.xlsx", "Dates!B68", FormatSections),
		("excel/typed-strict.xlsx", "Dates!B91", DateCompatibility),
		("excel/typed-strict.xlsx", "Dates!B100", PastTheLastDay),
		("excel/typed-strict.xlsx", "Dates!B101", NegativeSerials),
	];

	/// <summary>The structures where ClosedXML reads the corpus otherwise, and why.</summary>
	private static readonly (string File, string Cell, string Reason)[] ClosedXmlStructureDifferences =
	[
		("poi/messy.xlsx", "Filtered rows", ZeroHeight),
		("xlsxwriter/messy.xlsx", "Filtered rows", ZeroHeight),
		.. MessyFiles.SelectMany(f => new[]
		{
			(f, "Filtered columns", ColumnsToTheEnd),
			(f, "name Filtered!_FilterDatabase", BuiltInPrefix),
			(f, "name Filtered!_xlnm._FilterDatabase", BuiltInPrefix),
			(f, "name Report!Print_Area", PageSetupNames),
			(f, "name Report!Print_Titles", PageSetupNames),
		}),
	];

	/// <summary>The structures where ExcelDataReader reads the corpus otherwise, and why.</summary>
	private static readonly (string File, string Cell, string Reason)[] ExcelDataReaderStructureDifferences =
	[
		("libreoffice/messy.xlsx", "Report rows", HiddenTrue),
		("libreoffice/messy.xlsx", "Filtered rows", HiddenTrue),
		("poi/messy.xlsx", "Report rows", HiddenTrue),
		("poi/messy.xlsx", "Filtered rows", HiddenTrue + "; and " + ZeroHeight),
		("openpyxl/messy.xlsx", "Filtered rows", ZeroHeight),
		("xlsxwriter/messy.xlsx", "Filtered rows", ZeroHeight),
	];

	/// <summary>The text cells LibreOffice exports otherwise (shown text, with <c>--convert-to csv</c>), and why.</summary>
	private static readonly (string File, string Cell, string Reason)[] LibreOfficeDifferences =
	[
		("miniexcel/basic.xlsx", "Data!B16", StrEscapes),
		("miniexcel/basic.xlsx", "Data!B19", StrEscapes),
		("miniexcel/basic.xlsx", "Data!B20", StrEscapes),
		("spreadcheetah/basic.xlsx", "Data!B17", KeptSpaces),
		("excel/typed-strict.xlsx", "Dates!B91", DateCompatibility),
		("xlsxwriter/typed.xlsx", "Numbers!B45", ComputedResults),
		.. new[] { "Data!B10", "Data!B11", "Data!B25", "Data!B26", "Data!B27", "Data!B28", "Data!B29", "Data!B30" }.Select(c => ("openpyxl/basic.xlsx", c, UncachedFormulas)),
		.. Enumerable.Range(5, 11).Select(r => $"Report!G{r}").Append("Report!E15").Append("Tables!B5").Select(c => ("openpyxl/messy.xlsx", c, UncachedFormulas)),
		.. new[] { "openpyxl/typed.xlsx", "openpyxl/typed-isodates.xlsx" }.SelectMany(f => OpenpyxlTypedFormulas.Select(c => (f, c, UncachedFormulas))),
		("closedxml/typed.xlsx", "Numbers!B43", UncachedFormulas),
		.. new[] { "openpyxl/typed.xlsx", "openpyxl/typed-isodates.xlsx", "poi/typed.xlsx" }.SelectMany(f => new[] { (f, "Formulas!G15", UncachedArrayCells), (f, "Formulas!G16", UncachedArrayCells) }),
		.. "A1 B1 C1 D1 E1 F1 A2 B2 C2 D2 E2 F2 C3 E3 F3 B4 E4 F4 A5 E5 F5 A6 E6 F6".Split(' ').Select(c => ("google/64450.xlsx", $"'Hoja 2'!{c}", PivotCells)),
	];

	[Theory]
	[MemberData(nameof(CorpusFiles.WorkbookData), MemberType = typeof(CorpusFiles))]
	public void MatchesTheOpenXmlSdksCells(string file)
	{
		var ours = CorpusFiles.WithoutDates(CorpusFiles.Read(file, out var date1904));
		if (RejectsThePackage(file, () => Oracles.OpenXmlSdk(file, date1904)))
		{
			return;
		}

		var sdk = CorpusFiles.WithoutDates(Oracles.OpenXmlSdk(file, date1904));

		Assert.Equal(sdk.Keys.OrderBy(k => k, StringComparer.Ordinal), ours.Keys.OrderBy(k => k, StringComparer.Ordinal));
		var differences = CorpusFiles.Differences(ours, sdk, ours.Keys);
		Assert.True(differences.Count == 0, $"{file}:\n" + string.Join("\n", differences));
	}

	[Theory]
	[MemberData(nameof(CorpusFiles.WorkbookData), MemberType = typeof(CorpusFiles))]
	public void MatchesClosedXmlsValues(string file)
	{
		var ours = CorpusFiles.AsDotNet(file, CorpusFiles.Read(file, out _));
		if (ClosedXmlRejects.TryGetValue(file, out var rejection))
		{
			Assert.Equal(rejection, Assert.ThrowsAny<Exception>(() => Oracles.ClosedXml(file)).GetType().FullName);

			return;
		}

		if (RejectsThePackage(file, () => Oracles.ClosedXml(file)))
		{
			return;
		}

		var closedXml = Oracles.ClosedXml(file);
		AssertDifferences(file, ClosedXmlDifferences, BinaryOracleTests.ValueDifferences(ours, closedXml, CorpusFiles.Same));

		// The formulas: FormulaA1, with its =, against the formulas read as text, a shared formula's moved to each cell.
		var formulas = new SheetCells();
		foreach (var sheet in CorpusFiles.Read(file, out _, ExcelFormulas.FormulaText))
		{
			formulas[sheet.Key] = sheet.Value.Where(c => c.Value.Kind == SheetCellKind.Text && c.Value.Text.StartsWith("=", StringComparison.Ordinal)).ToDictionary(c => c.Key, c => c.Value);
		}

		var closedXmlFormulas = Oracles.ClosedXmlFormulas(file);
		AssertDifferences(file, ClosedXmlFormulaDifferences, BinaryOracleTests.ValueDifferences(formulas, closedXmlFormulas, CorpusFiles.Same));
	}

	[Theory]
	[MemberData(nameof(CorpusFiles.WorkbookData), MemberType = typeof(CorpusFiles))]
	public void MatchesExcelDataReadersValues(string file)
	{
		var ours = CorpusFiles.AsDotNet(file, CorpusFiles.Read(file, out _));
		var excelDataReader = Oracles.ExcelDataReader(file);

		AssertDifferences(file, ExcelDataReaderDifferences, BinaryOracleTests.ValueDifferences(ours, excelDataReader, CorpusFiles.Same));
	}

	[Theory]
	[MemberData(nameof(CorpusFiles.WorkbookData), MemberType = typeof(CorpusFiles))]
	public void MatchesClosedXmlsStructures(string file)
	{
		// MatchesClosedXmlsValues checks the exceptions of the workbooks ClosedXML can't open.
		var ours = CorpusFiles.Structures(file);
		var lastRows = ours.ToDictionary(s => s.Key, s => s.Value.LastRow);
		if (ClosedXmlRejects.ContainsKey(file) || RejectsThePackage(file, () => Oracles.ClosedXmlStructure(file, lastRows)))
		{
			return;
		}

		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(file));
		AssertDifferences(file, ClosedXmlStructureDifferences, BinaryOracleTests.StructureDifferencesOf(workbook, ours, Oracles.ClosedXmlStructure(file, lastRows)));
	}

	[Theory]
	[MemberData(nameof(CorpusFiles.WorkbookData), MemberType = typeof(CorpusFiles))]
	public void MatchesExcelDataReadersStructures(string file)
	{
		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(file));
		AssertDifferences(file, ExcelDataReaderStructureDifferences, BinaryOracleTests.StructureDifferencesOf(workbook, CorpusFiles.Structures(file), Oracles.ExcelDataReaderStructure(file)));
	}

	[LibreOfficeTheory]
	[MemberData(nameof(CorpusFiles.WorkbookData), MemberType = typeof(CorpusFiles))]
	public void MatchesLibreOfficesTextCells(string file) =>
		AssertDifferences(file, LibreOfficeDifferences, LibreOfficeTextDifferences(CorpusFiles.Read(file, out _), LibreOffice.Sheets(file), s => LibreOffice.Sheet(file, s)));

	[Fact]
	public void ComparesTheSheetsBothWays()
	{
		// Phase 10's step 17b, as BinaryOracleTests.ComparesTheSheetsBothWays: basic.xlsx's Data dropped by CsvHelper.Excel,
		// or by ClosedXML or ExcelDataReader, is a difference of the values; and messy.xlsx's Filtered, of the structures.
		const string file = "excel/basic.xlsx";
		var ours = CorpusFiles.AsDotNet(file, CorpusFiles.Read(file, out _));
		foreach (var theirs in new[] { Oracles.ClosedXml(file), Oracles.ExcelDataReader(file) })
		{
			Assert.DoesNotContain(BinaryOracleTests.ValueDifferences(ours, theirs, CorpusFiles.Same), d => d.StartsWith("Data!:", StringComparison.Ordinal));
			Assert.Contains("Data!: ours none, theirs a sheet with values", BinaryOracleTests.ValueDifferences(BinaryOracleTests.Without(ours, "Data"), theirs, CorpusFiles.Same));
			Assert.Contains("Data!: ours a worksheet, theirs none", BinaryOracleTests.ValueDifferences(ours, BinaryOracleTests.Without(theirs, "Data"), CorpusFiles.Same));
		}

		const string messy = "excel/messy.xlsx";
		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(messy));
		var structures = CorpusFiles.Structures(messy);
		var oracle = Oracles.ClosedXmlStructure(messy, structures.ToDictionary(s => s.Key, s => s.Value.LastRow));
		Assert.NotEmpty(oracle.HiddenRows["Filtered"]);
		Assert.DoesNotContain(BinaryOracleTests.StructureDifferencesOf(workbook, structures, oracle), d => d.StartsWith("Filtered!:", StringComparison.Ordinal));
		var without = structures.Where(s => s.Key != "Filtered").ToDictionary(s => s.Key, s => s.Value);
		Assert.Contains("Filtered!: ours none, theirs a sheet with merged ranges or hidden rows", BinaryOracleTests.StructureDifferencesOf(workbook, without, oracle));
		oracle.Merged.Remove("Filtered");
		oracle.HiddenRows.Remove("Filtered");
		oracle.HiddenColumns.Remove("Filtered");
		Assert.Contains("Filtered!: ours a worksheet, theirs none", BinaryOracleTests.StructureDifferencesOf(workbook, structures, oracle));
	}

	[LibreOfficeTheory]
	[InlineData("excel/basic.xlsx")]
	public void ComparesLibreOfficesTextBothWays(string file)
	{
		// basic.xlsx's Data dropped by CsvHelper.Excel, or not exported by LibreOffice, and one of its texts dropped by
		// CsvHelper.Excel: each a difference (step 17b, as BinaryLibreOfficeTests.ComparesBothWays).
		var ours = CorpusFiles.Read(file, out _);
		var exported = LibreOffice.Sheets(file);
		List<string[]>? Records(string sheet) => LibreOffice.Sheet(file, sheet);

		Assert.Contains("Data", exported);
		Assert.Empty(LibreOfficeTextDifferences(ours, exported, Records));
		Assert.Equal(["Data!: ours none, theirs a sheet with values"], LibreOfficeTextDifferences(BinaryOracleTests.Without(ours, "Data"), exported, Records));
		Assert.Equal(["Data: ours exported, theirs not"], LibreOfficeTextDifferences(ours, [.. exported.Where(s => s != "Data")], s => s == "Data" ? null : Records(s)));
		var text = ours["Data"].First(c => c.Value.Kind == SheetCellKind.Text);
		var dropped = BinaryOracleTests.Without(ours, "Data");
		dropped["Data"] = ours["Data"].Where(c => c.Key != text.Key).ToDictionary(c => c.Key, c => c.Value);
		Assert.Equal(
			[$"{new SheetLocation("Data").Cell(text.Key.Column, text.Key.Row)}: ours valueless, theirs {CellValue.Show(text.Value.Text)}"],
			LibreOfficeTextDifferences(dropped, exported, Records));
	}

	/// <summary>
	/// The differences between CsvHelper.Excel's cells and LibreOffice's CSV export of an <c>.xlsx</c>, one line each, its
	/// sheet or cell first: a sheet LibreOffice exported a text of that CsvHelper.Excel doesn't read (step 17b); a worksheet
	/// CsvHelper.Excel reads that LibreOffice didn't export; and, in the sheets both have, each text cell of ours that
	/// LibreOffice exports otherwise, and each text LibreOffice exports where ours has no value (step 17b).
	/// </summary>
	/// <param name="ours">CsvHelper.Excel's cells.</param>
	/// <param name="exported">The sheets LibreOffice exported.</param>
	/// <param name="records">A sheet's records as LibreOffice exported them, by the sheet's name, or <see langword="null"/> when it didn't.</param>
	/// <returns>The differences, such as <c>Data!B16: ours a, theirs b</c>.</returns>
	private static List<string> LibreOfficeTextDifferences(SheetCells ours, IReadOnlyCollection<string> exported, Func<string, List<string[]>?> records)
	{
		var differences = new List<string>();
		foreach (var sheet in exported.Where(s => !ours.ContainsKey(s)))
		{
			if (records(sheet) is { } rows && rows.Any(r => r.Any(f => f.Length > 0)))
			{
				differences.Add($"{new SheetLocation(sheet).QuotedName}!: ours none, theirs a sheet with values");
			}
		}

		foreach (var pair in ours)
		{
			var sheet = pair.Key;
			var rows = records(sheet);
			if (rows is null)
			{
				differences.Add($"{new SheetLocation(sheet).QuotedName}: ours exported, theirs not");

				continue;
			}

			foreach (var cell in pair.Value.Where(c => c.Value.Kind == SheetCellKind.Text).OrderBy(c => c.Key.Row).ThenBy(c => c.Key.Column))
			{
				var (row, column) = cell.Key;
				var theirs = row - 1 < rows.Count && column < rows[(int)row - 1].Length ? rows[(int)row - 1][column] : "(none)";
				if (theirs != cell.Value.Text)
				{
					differences.Add($"{new SheetLocation(sheet).Cell(column, row)}: ours {CellValue.Show(cell.Value.Text)}, theirs {CellValue.Show(theirs)}");
				}
			}

			for (var row = 0; row < rows.Count; row++)
			{
				for (var column = 0; column < rows[row].Length; column++)
				{
					if (rows[row][column].Length > 0 && !pair.Value.ContainsKey((row + 1, column)))
					{
						differences.Add($"{new SheetLocation(sheet).Cell(column, row + 1)}: ours valueless, theirs {CellValue.Show(rows[row][column])}");
					}
				}
			}
		}

		return differences;
	}

	/// <summary>
	/// Checks that an oracle built on <c>System.IO.Packaging</c> (the Open XML SDK, ClosedXML) rejects the workbooks it
	/// can't open here, with the exception it throws for each: <see cref="RelationshipWithoutId"/> everywhere, and
	/// <see cref="Zip64Descriptors"/> on .NET Framework. CsvHelper.Excel has read the workbook by then.
	/// </summary>
	/// <param name="file">The workbook.</param>
	/// <param name="read">Reads the workbook with the oracle.</param>
	/// <returns>Whether the oracle can't read the workbook here, so that there is nothing to compare.</returns>
	private static bool RejectsThePackage(string file, Action read)
	{
		var expected = file switch
		{
			RelationshipWithoutId => "System.Xml.XmlException",
#if NETFRAMEWORK
			Zip64Descriptors => "System.IO.FileFormatException",
#endif
			_ => null,
		};
		if (expected is null)
		{
			return false;
		}

		var e = Assert.ThrowsAny<Exception>(read);
		Assert.Equal(expected, e.GetType().FullName);

		return true;
	}

	/// <summary>
	/// The differences between CsvHelper.Excel's structures and an oracle's, one line each, its key first: each worksheet's
	/// merged ranges, hidden rows (of 1 to the file's last row) and hidden columns, and each table and defined name, where
	/// the oracle reads them.
	/// </summary>
	/// <param name="workbook">The workbook, for its tables and names.</param>
	/// <param name="ours">CsvHelper.Excel's structures of its worksheets.</param>
	/// <param name="theirs">The oracle's.</param>
	/// <returns>The differences, such as <c>Report rows: ours [8, 13-14], theirs [8]</c>.</returns>
	internal static List<string> StructureDifferences(ExcelWorkbook workbook, Dictionary<string, SheetStructure> ours, OracleStructure theirs)
	{
		static string Runs(IEnumerable<long> numbers)
		{
			var runs = new List<string>();
			foreach (var number in numbers.OrderBy(n => n))
			{
				if (runs.Count > 0 && runs[runs.Count - 1].Split('-') is var last && long.Parse(last[last.Length - 1], System.Globalization.CultureInfo.InvariantCulture) == number - 1)
				{
					runs[runs.Count - 1] = last[0] + "-" + number;
				}
				else
				{
					runs.Add(number.ToString(System.Globalization.CultureInfo.InvariantCulture));
				}
			}

			return "[" + string.Join(", ", runs) + "]";
		}

		var differences = new List<string>();
		foreach (var pair in ours.Where(s => theirs.Merged.ContainsKey(s.Key)))
		{
			var (sheet, mine) = (pair.Key, pair.Value);
			if (!mine.Merged.SequenceEqual(theirs.Merged[sheet]))
			{
				differences.Add($"{sheet} merged: ours [{string.Join(", ", mine.Merged)}], theirs [{string.Join(", ", theirs.Merged[sheet])}]");
			}

			var theirRows = theirs.HiddenRows[sheet].Where(r => r <= mine.LastRow);
			if (!mine.HiddenRows.SetEquals(theirRows))
			{
				differences.Add($"{sheet} rows: ours {Runs(mine.HiddenRows)}, theirs {Runs(theirRows)}");
			}

			if (theirs.HiddenColumns.TryGetValue(sheet, out var columns) && !mine.HiddenColumns.SequenceEqual(columns))
			{
				differences.Add(
					$"{sheet} columns: ours {Runs(Enumerable.Range(1, mine.HiddenColumns.Length).Where(c => mine.HiddenColumns[c - 1]).Select(c => (long)c))}, " +
					$"theirs {Runs(Enumerable.Range(1, columns.Length).Where(c => columns[c - 1]).Select(c => (long)c))}");
			}
		}

		if (theirs.Tables is { } tables)
		{
			var mine = CorpusFiles.Tables(workbook);
			foreach (var table in mine.Except(tables).Concat(tables.Except(mine)).Select(t => t.Substring(0, t.IndexOf(' '))).Distinct().OrderBy(t => t, StringComparer.Ordinal))
			{
				differences.Add($"table {table}: ours {mine.FirstOrDefault(t => t.StartsWith(table + " ", StringComparison.Ordinal)) ?? "(none)"}, theirs {tables.FirstOrDefault(t => t.StartsWith(table + " ", StringComparison.Ordinal)) ?? "(none)"}");
			}
		}

		if (theirs.Names is { } names)
		{
			var mine = workbook.DefinedNames.ToDictionary(n => n.ToString(), CorpusFiles.NameText);
			foreach (var name in mine.Keys.Union(names.Keys).OrderBy(n => n, StringComparer.Ordinal))
			{
				var ourText = mine.TryGetValue(name, out var a) ? a : "(none)";
				var theirText = names.TryGetValue(name, out var b) ? b : "(none)";
				if (ourText != theirText)
				{
					differences.Add($"name {name}: ours {ourText}, theirs {theirText}");
				}
			}
		}

		return differences;
	}

	/// <summary>Checks that an oracle differs from CsvHelper.Excel in exactly the cells listed for a file.</summary>
	/// <param name="file">The workbook.</param>
	/// <param name="expected">The cells where the oracle differs, by file.</param>
	/// <param name="differences">The differences found, each starting with its cell's location.</param>
	private static void AssertDifferences(string file, (string File, string Cell, string Reason)[] expected, List<string> differences)
	{
		var cells = expected.Where(e => e.File == file).Select(e => e.Cell).OrderBy(c => c, StringComparer.Ordinal).ToList();
		var found = differences.Select(d => d.Substring(0, d.IndexOf(": ours", StringComparison.Ordinal))).OrderBy(c => c, StringComparer.Ordinal).ToList();

		Assert.True(cells.SequenceEqual(found), $"{file}: expected differences in [{string.Join(", ", cells)}], found:\n" + string.Join("\n", differences));
	}
}
