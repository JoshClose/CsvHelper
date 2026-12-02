using System.Text;
using CsvHelper.Excel.Tests.Api;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// The corpus through the public API: every worksheet of every workbook read to its end, and of every readable binary
/// workbook (Phase 10's step 17b), the formats CsvHelper.Excel doesn't read, each producer's sheets as it writes them, and
/// Excel's basic workbook read as records.
/// </summary>
public class CorpusTests
{
	/// <summary>The sheets each producer writes from the basic workbook: <c>name visibility kind</c>, in tab order.</summary>
	private static readonly Dictionary<string, string[]> SheetsByFile = new()
	{
		["excel/basic.xlsx"] = ExcelSheets,
		["excel/date1904.xlsx"] = ExcelSheets,
		["excel/strict.xlsx"] = ExcelSheets,
		["excel/macro.xlsm"] = ExcelSheets,
		["excel/template.xltx"] = ExcelSheets,
		["excel/packageassets-1695.xlsx"] = ["PackageAssets Visible Worksheet"],
		["excel/orders-1000.xlsx"] = ["Orders Visible Worksheet"],
		["excel/packageassets-report-250.xlsx"] = ["Report Visible Worksheet"],

		// Apache POI's test files from Google Sheets and Excel for Mac (see downloads.txt), each with sheets of its own.
		["excel-mac/github-321.xlsx"] = ["Sheet1 Visible Worksheet"],
		["excel-mac/test_conditional_formatting.xlsx"] = ["Sheet1 Visible Worksheet"],
		["google/64450.xlsx"] = ["Hoja 1 Visible Worksheet", "Hoja 2 Visible Worksheet"],
		["google/66365.xlsx"] = ["Sheet1 Visible Worksheet"],

		// LibreOffice has no very hidden sheets, and keeps a chartsheet as a worksheet with a chart.
		["libreoffice/basic.xlsx"] = LibreOfficeSheets,
		["libreoffice/basic-ooxml.xlsx"] = LibreOfficeSheets,
		["openpyxl/basic.xlsx"] = ExcelSheets,
		["xlsxwriter/basic.xlsx"] = ExcelSheets,
		["xlsxwriter/constant_memory.xlsx"] = ExcelSheets,

		// pandas writes a data frame per sheet, visible; it writes no chartsheet.
		["pandas/openpyxl.xlsx"] = VisibleWorksheets,
		["pandas/xlsxwriter.xlsx"] = VisibleWorksheets,

		// POI can't create a chartsheet.
		["poi/sxssf.xlsx"] = Worksheets,
		["poi/xssf.xlsx"] = Worksheets,

		// The .NET producers but EPPlus write no chartsheet; MiniExcel writes no sheet states.
		["closedxml/basic.xlsx"] = Worksheets,
		["openxmlsdk/basic.xlsx"] = Worksheets,
		["epplus/basic.xlsx"] = ExcelSheets,
		["miniexcel/basic.xlsx"] = VisibleWorksheets,
		["spreadcheetah/basic.xlsx"] = Worksheets,
		["largexlsx/basic.xlsx"] = Worksheets,

		// The typed workbook, as each of its producers writes it.
		["excel/typed.xlsx"] = TypedSheets,
		["excel/typed-1904.xlsx"] = TypedSheets,
		["excel/typed-strict.xlsx"] = TypedSheets,
		["libreoffice/typed.xlsx"] = TypedSheets,
		["openpyxl/typed.xlsx"] = TypedSheets,
		["openpyxl/typed-isodates.xlsx"] = TypedSheets,
		["xlsxwriter/typed.xlsx"] = TypedSheets,
		["poi/typed.xlsx"] = TypedSheets,
		["closedxml/typed.xlsx"] = TypedSheets,

		// The messy workbook: POI and ClosedXML write no chartsheet, and LibreOffice keeps it as a worksheet with a chart.
		["excel/messy.xlsx"] = MessySheets,
		["libreoffice/messy.xlsx"] = [.. MessySheets.Select(s => s.Replace("Chart Visible Chartsheet", "Chart Visible Worksheet"))],
		["openpyxl/messy.xlsx"] = MessySheets,
		["xlsxwriter/messy.xlsx"] = MessySheets,
		["poi/messy.xlsx"] = [.. MessySheets.Where(s => !s.EndsWith("Chartsheet", StringComparison.Ordinal))],
		["closedxml/messy.xlsx"] = [.. MessySheets.Where(s => !s.EndsWith("Chartsheet", StringComparison.Ordinal))],
	};

	/// <summary>The messy workbook's sheets, as Excel writes them.</summary>
	private static string[] MessySheets => ["Report Visible Worksheet", "Chart Visible Chartsheet", "Tables Visible Worksheet", "Filtered Visible Worksheet"];

	/// <summary>The typed workbook's sheets.</summary>
	private static string[] TypedSheets => ["Dates Visible Worksheet", "Numbers Visible Worksheet", "Formulas Visible Worksheet", "Other Sheet Visible Worksheet"];

	/// <summary>The basic workbook's sheets, as Excel writes them.</summary>
	private static string[] ExcelSheets => ["Data Visible Worksheet", "Chart Visible Chartsheet", "Hidden Hidden Worksheet", "VeryHidden VeryHidden Worksheet", "Q1 Orders Visible Worksheet", "Bob's Visible Worksheet", "日本語 Visible Worksheet"];

	/// <summary>The basic workbook's sheets without the chartsheet.</summary>
	private static string[] Worksheets => [.. ExcelSheets.Where(s => !s.EndsWith("Chartsheet", StringComparison.Ordinal))];

	/// <summary>The basic workbook's worksheets, every one visible.</summary>
	private static string[] VisibleWorksheets => [.. Worksheets.Select(s => s.Replace(" VeryHidden Worksheet", " Visible Worksheet").Replace(" Hidden Worksheet", " Visible Worksheet"))];

	/// <summary>The basic workbook's sheets as LibreOffice writes them.</summary>
	private static string[] LibreOfficeSheets => [.. ExcelSheets.Select(s => s.Replace("Chart Visible Chartsheet", "Chart Visible Worksheet").Replace("VeryHidden VeryHidden", "VeryHidden Hidden"))];

	/// <summary>Every workbook, sync and async, as theory data.</summary>
	public static IEnumerable<object[]> WorkbookModes => CorpusFiles.Workbooks.SelectMany(w => new[] { new object[] { w, false }, new object[] { w, true } });

	[Fact]
	public void ListsEveryCorpusWorkbook()
	{
		Assert.Equal(SheetsByFile.Keys.OrderBy(k => k, StringComparer.Ordinal), CorpusFiles.Workbooks);
	}

	[Theory]
	[MemberData(nameof(WorkbookModes))]
	public Task ReadsEveryWorksheetThroughThePublicApi(string file, bool async) =>
		AssertReadsEveryWorksheetAsync(file, async, ExcelFileFormat.Xlsx, SheetsByFile[file], file is "excel/date1904.xlsx" or "excel/typed-1904.xlsx");

	[Theory]
	[MemberData(nameof(CorpusFiles.BinaryModes), MemberType = typeof(CorpusFiles))]
	public async Task ReadsEveryBinaryWorksheetThroughThePublicApi(string file, bool async)
	{
		// Phase 10's step 17b (recommendation 39): an .xlsb or .xls, an encrypted .xls with its password, opens as its format,
		// with the sheets its format's source lists, which are the worksheets Excel lists where Excel answered about the file,
		// and reads every worksheet as the .xlsx do.
		List<string> sheets;
		bool date1904;
		using (var source = CorpusFiles.OpenSource(file))
		{
			sheets = [.. source.Sheets.Select(s => $"{s.Name} {s.Visibility} {s.Kind}")];
			date1904 = source.Date1904;
			if (ExcelAnswers.Load(file) is { Refused: false } answers)
			{
				Assert.Equal(answers.Sheets.Keys, source.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet).Select(s => s.Name));
				Assert.Equal(answers.Date1904, date1904);
			}
		}

		Assert.NotEmpty(sheets);
		var format = file.EndsWith(".xlsb", StringComparison.Ordinal) ? ExcelFileFormat.Xlsb : ExcelFileFormat.Xls;
		await AssertReadsEveryWorksheetAsync(file, async, format, sheets, date1904);
	}

	/// <summary>
	/// Checks that a corpus workbook opens through the public API as its format, with the sheets given, in tab order, and its
	/// date system, and that each worksheet reads to its end as CsvHelper.Excel's own layers read it
	/// (<see cref="CorpusFiles.Read"/>): record n is row n, and field c is column c.
	/// </summary>
	/// <param name="file">The workbook, relative to the corpus folder.</param>
	/// <param name="async">Whether to open and read asynchronously.</param>
	/// <param name="format">Its format.</param>
	/// <param name="sheets">Its sheets, each <c>name visibility kind</c>.</param>
	/// <param name="date1904Expected">Whether it uses the 1904 date system.</param>
	/// <returns>The work.</returns>
	private static async Task AssertReadsEveryWorksheetAsync(string file, bool async, ExcelFileFormat format, IEnumerable<string> sheets, bool date1904Expected)
	{
		var expected = CorpusFiles.Read(file, out var date1904);
		using var workbook = await CorpusFiles.OpenWorkbookAsync(file, async);

		Assert.Equal(format, workbook.Format);
		Assert.Equal(sheets, workbook.Sheets.Select(s => $"{s.Name} {s.Visibility} {s.Kind}"));
		Assert.Equal(date1904, workbook.Date1904);
		Assert.Equal(date1904Expected, workbook.Date1904);
		var options = new ExcelReaderOptions { Csv = new() { HasHeader = false, SkipEmptyLines = false } };
		foreach (var sheet in workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
		{
			// Record n is row n, and field c is column c: each field's stored form is the cell's text, or empty. Its text is
			// the same, except for a boolean (TRUE or FALSE), a date (ISO 8601) and a duration ([h]:mm:ss): see CellTexts.
			using var reader = await workbook.OpenReaderAsync(async, sheet, options);
			var cells = expected[sheet.Name];
			var rows = 0L;
			while (async ? await reader.ReadAsync() : reader.Read())
			{
				rows++;
				Assert.Equal(rows, reader.LineNumber);
				for (var column = 0; column < reader.FieldCount; column++)
				{
					var found = cells.TryGetValue((rows, column), out var value);
					var text = found ? value.Text : "";
					var cell = new SheetLocation(sheet.Name).Cell(column, rows);
					var stored = Encoding.UTF8.GetString(reader.GetSpan(column).ToArray());
					Assert.True(text == stored, $"{cell}: {CellValue.Show(text)} read as {CellValue.Show(stored)}");
					var expectedText = found ? CellTexts.Of(value, date1904) : "";
					Assert.True(expectedText == reader.GetString(column), $"{cell}: {CellValue.Show(expectedText)} read as {CellValue.Show(reader.GetString(column))}");
				}
			}

			// Every row with a value is read; a producer can end a sheet with valueless rows, which are records too.
			Assert.InRange(rows, cells.Keys.Select(k => k.Row).DefaultIfEmpty(0).Max(), long.MaxValue);
		}
	}

	[Theory]
	[InlineData("encrypted/xor-encryption-abc.xls", XlsEncryption.XorNotDecrypted)]
	public void RejectsTheFormatsItDoesntRead(string file, string message)
	{
		// An .xlsb reads since Phase 10's step 11 (Xlsb/XlsbCorpusTests), an .xls since step 13, and an encrypted one of each
		// since step 14; an .xls protected with XOR obfuscation is refused by name, with its password (decision 19).
		var e = Assert.Throws<NotSupportedException>(() => ExcelWorkbook.Open(CorpusFiles.PathOf(file), new ExcelReaderOptions { Password = CsvHelper.Excel.Corpus.Encrypted.Find(file)!.Password }));
		Assert.Equal(message, e.Message);
	}

	[Fact]
	public void ReadsExcelsBasicWorkbookAsRecords()
	{
		using var reader = ExcelReader.FromFile(CorpusFiles.PathOf("excel/basic.xlsx"));
		var records = new List<string>();
		while (reader.Read())
		{
			records.Add($"{reader.LineNumber}: " + Workbooks.Fields(reader));
		}

		var long32767 = new string('x', 32767);
		Assert.Equal(["Kind", "Value", "More"], reader.Headers);
		Assert.Equal(
			[
				"2: text|plain text|x",
				"3: integer|42|",
				"4: decimal|3.25|",
				"5: negative|-17.5|",
				"6: small|1.0000000000000001E-5|",
				"7: precise|0.30000000000000004|",
				"8: boolean true|TRUE|",
				"9: boolean false|FALSE|",
				"10: not available|#N/A|",
				"11: divide by zero|#DIV/0!|",
				"12: gap|a||d",
				"13: short||",
				"15: ||block|1|2",
				$"16: emoji|{char.ConvertFromUtf32(0x1F600)}{char.ConvertFromUtf32(0x1F44D)}{char.ConvertFromUtf32(0x1F3FD)}|",
				"17: spaces|  leading and trailing  |",
				"18: line break|line one\nline two|",
				"19: control|a\u0001b|",
				"20: escape|_x0041_|",
				"21: markup|&<>\"'|",
				$"22: long|{long32767}|",
				"23: rich|bold and plain|",
				"24: phonetic|東京|",
				"25: formula number|84|",
				"26: formula text|text!|",
				"27: formula error|#VALUE!|",
				"28: shared formula|280|",
				"29: shared formula|290|",
				"30: shared formula|300|",
				// Dates read as ISO 8601, from their serials (45293, 45293.127835648149, 0.12783564814814816 and 45657).
				"31: date|2024-01-02|",
				"32: date and time|2024-01-02T03:04:05|",
				"33: time|03:04:05|",
				"34: custom date|2024-12-31|",
			],
			records);
	}
}
