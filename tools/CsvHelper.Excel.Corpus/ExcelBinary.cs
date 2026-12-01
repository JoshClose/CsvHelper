using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Writes Excel's binary workbooks of <c>excel/</c> through COM (Phase 10): the content sets saved as <c>.xlsb</c> and
/// <c>.xls</c>, and the probes, workbooks built in the session to hold what the binary formats store their own way, each
/// saved as <c>.xlsx</c> (or <c>.xlsm</c>), <c>.xlsb</c> and <c>.xls</c>, as the checks of 2026-11-20 built them
/// (<c>heavy\p10-excel\scripts\session1.ps1</c>):
/// <list type="bullet">
/// <item><c>typed</c>, <c>typed-1904</c> and <c>messy</c>: the committed <c>.xlsx</c> opened read-only and saved, so their
/// formulas are written as a re-saved file's are (in full, or flagged shared without <c>PtgExp</c>);</item>
/// <item><c>hidden</c>: rows and columns hidden each way, to the grid's end, and by the standard width;</item>
/// <item><c>errors</c>: every error value <c>CVErr</c> takes, and formulas that give the newer errors;</item>
/// <item><c>fill</c>: formulas filled down and right, assigned to a range, copied, a legacy array, a spill and a data
/// table, which Excel writes as shared formulas, arrays and tables;</item>
/// <item><c>text</c>: formula text, the decompiler's oracle: numbers, spaces and line breaks, newer functions, names,
/// structured and 3-D references, and spills;</item>
/// <item><c>dialog</c>: a worksheet, a dialog sheet, a macro sheet and an international macro sheet;</item>
/// <item><c>hidden-norow.xls</c>: <c>hidden.xls</c> with two <c>Row</c> records taken out (<see cref="XlsRowProbe"/>).</item>
/// </list>
/// Excel runs with calculation manual and without calculating before a save, so that a re-saved workbook keeps the values
/// its file stores, and with macros disabled; every save goes through the public folder without personal information.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ExcelBinary
{
	/// <summary><c>xlOpenXMLWorkbook</c>: <c>.xlsx</c>.</summary>
	internal const int Xlsx = 51;

	/// <summary><c>xlOpenXMLWorkbookMacroEnabled</c>: <c>.xlsm</c>.</summary>
	internal const int Xlsm = 52;

	/// <summary><c>xlExcel12</c>: the binary <c>.xlsb</c>.</summary>
	internal const int Xlsb = 50;

	/// <summary><c>xlExcel8</c>: the Excel 97-2003 <c>.xls</c>.</summary>
	internal const int Xls = 56;

	/// <summary><c>xlCalculationManual</c>.</summary>
	private const int CalculationManual = -4135;

	/// <summary><c>msoAutomationSecurityForceDisable</c>: no macro runs.</summary>
	private const int MacrosDisabled = 3;

	/// <summary><c>xlDialogSheet</c>.</summary>
	private const int DialogSheet = -4116;

	/// <summary><c>xlExcel4MacroSheet</c>.</summary>
	private const int MacroSheet = 3;

	/// <summary><c>xlExcel4IntlMacroSheet</c>.</summary>
	private const int IntlMacroSheet = 4;

	/// <summary><c>xlSrcRange</c>, for a table over a range.</summary>
	private const int SourceRange = 1;

	/// <summary><c>xlYes</c>, for a table whose first row is its headers.</summary>
	private const int Yes = 1;

	/// <summary>The SCODE of an error value as COM passes it, less Excel's code: <c>0x800A0000</c>.</summary>
	private const uint ErrorScode = 0x800A0000;

	/// <summary>
	/// The codes of <c>CVErr</c> the error probe sets, from <c>#NULL!</c> (2000) to 2056; Excel takes 2000-2043 and
	/// 2045-2050, and refuses the rest, which leave their cells empty.
	/// </summary>
	private static readonly int[] ErrorCodes = [2000, 2007, 2015, 2023, 2029, 2036, 2042, 2043, 2044, 2045, 2046, 2047, 2048, 2049, 2050, 2051, 2052, 2053, 2054, 2055, 2056];

	/// <summary>The error probe's formulas, each with its label: the newer errors, and the classic ones from formulas.</summary>
	private static readonly (string Label, string Formula)[] ErrorFormulas =
	[
		("spill", "=SEQUENCE(3)"), ("calc filter", "=FILTER(K1:K3,K1:K3>100)"), ("calc lambda", "=LAMBDA(x,x)"),
		("field", "=K1.Price"), ("div0", "=1/0"), ("name", "=NOSUCHFUNC(1)"), ("num", "=SQRT(-1)"),
		("null", "=K1:K2 L1:L2"), ("ref", "=INDIRECT(\"Nope!A1\")"), ("na", "=XLOOKUP(99,K1:K3,K1:K3)"),
		("value", "=\"a\"+1"),
	];

	/// <summary>
	/// The text probe's formulas, each with its label, in column B from row 1. Excel refuses <c>=SUM (K1:K3)</c>, whose
	/// cell stays empty.
	/// </summary>
	private static readonly (string Label, string Formula)[] TextFormulas =
	[
		("1E+300", "=1E+300"), ("1E-300", "=1E-300"), ("0.1", "=0.1"), ("18 digits", "=123456789012345678"),
		("1.5E-7", "=1.5E-7"), ("0.000001", "=0.000001"), ("1E+21", "=1E+21"), ("1/3", "=1/3"), ("percent const", "=12.5%"),
		("-0.5", "=-0.5"), ("0.30000000000000004", "=0.30000000000000004"), ("1.0", "=1.0"), ("65536", "=65536"), ("1E+15", "=1000000000000000"),
		("spaces", "=K1  +  L1"), ("line break", "=K1+\nL1"), ("spaces in call", "=SUM( K1:K3 )"), ("spaces after comma", "=IF(K1>0,  \"x\", \"y\")"),
		("leading space", "= K1"), ("space before paren", "=SUM (K1:K3)"),
		("XLOOKUP", "=XLOOKUP(2,K1:K3,L1:L3)"), ("CONCAT", "=CONCAT(\"a\",\"b\")"), ("IFS", "=IFS(TRUE,1)"), ("TEXTJOIN", "=TEXTJOIN(\",\",TRUE,K1:K3)"),
		("LET", "=LET(x,1,x+1)"), ("LAMBDA call", "=LAMBDA(x,x+1)(2)"), ("STDEV.S", "=STDEV.S(K1:K3)"), ("AGGREGATE", "=AGGREGATE(9,6,K1:K3)"),
		("ISOWEEKNUM", "=ISOWEEKNUM(1)"), ("FORMULATEXT", "=FORMULATEXT(K1)"), ("NOSUCHFUNC", "=NOSUCHFUNC(1)"), ("name", "=Rate*2"),
		("quoted sheet", "='Other Sheet'!A1"), ("3-D ref", "=Data!A1+Data!$B$2"), ("3-D range of sheets", "=SUM(Data:'Other Sheet'!A1)"),
		("structured", "=SUM(Orders[Qty])"), ("structured cols", "=SUM(Orders[[Qty]:[Price]])"), ("structured headers", "=COUNTA(Orders[#Headers])"),
		("structured all", "=ROWS(Orders[#All])"), ("intersection", "=K1:K2 K2:L2"), ("union", "=SUM((K1,K3))"), ("uminus", "=-K1"), ("uplus", "=+K1"),
		("percent op", "=K1%"), ("quote", "=\"quo\"\"te\""), ("array const", "=SUM({1,2;3,4})"), ("whole column", "=SUM(K:K)"), ("whole row", "=SUM(1:1)"),
		("mixed refs", "=$K$1+K$1+$K1"), ("bool", "=TRUE"), ("error const", "=#N/A"), ("ge", "=K1>=1"), ("ne", "=K1<>1"), ("power", "=2^3"),
		("concat op", "=\"a\"&\"b\""), ("HYPERLINK", "=HYPERLINK(\"https://example.com\",\"x\")"), ("external-ish name", "=SUM(Data!A1:A3)"),
		("IF nested", "=IF(K1=1,IF(K2=2,\"a\",\"b\"),\"c\")"), ("CHOOSE", "=CHOOSE(2,\"a\",\"b\",\"c\")"), ("single quote text", "=\"it's\""),
		("nested parens", "=((K1+L1))*2"), ("table this row", "=Orders[@Qty]"),
	];

	/// <summary>The text probe's spills, each with its label, in column D, five rows apart from row 1.</summary>
	private static readonly (string Label, string Formula)[] Spills =
	[
		("SEQUENCE", "=SEQUENCE(2)"), ("FILTER", "=FILTER(K1:K3,K1:K3>1)"), ("SORT", "=SORT(K1:K3,1,-1)"), ("UNIQUE", "=UNIQUE(K1:K3)"), ("anchor ref", "=SUM(D1#)"),
	];

	/// <summary>Writes the content sets' binary saves and the probes.</summary>
	/// <param name="files">The corpus folder.</param>
	public static void Write(string files)
	{
		var folder = Directory.CreateDirectory(Path.Combine(files, "excel")).FullName;
		ExcelProducer.Run(excel =>
		{
			Console.WriteLine($"  {Describe(excel)}");

			// Calculation is the application's, set by the first workbook open: a blank one, kept open throughout.
			var holder = excel.Workbooks.Add();
			try
			{
				excel.Calculation = CalculationManual;
				excel.CalculateBeforeSave = false;
				excel.AutomationSecurity = MacrosDisabled;
				foreach (var name in new[] { "typed", "typed-1904", "messy" })
				{
					foreach (var (format, extension) in new[] { (Xlsb, ".xlsb"), (Xls, ".xls") })
					{
						SaveCopy(excel, Path.Combine(folder, name + ".xlsx"), Path.Combine(folder, name + extension), format, null);
					}
				}

				Probe(excel, folder, "hidden", (Action<dynamic, dynamic>)BuildHidden);
				Probe(excel, folder, "errors", (Action<dynamic, dynamic>)BuildErrors);
				Probe(excel, folder, "fill", (Action<dynamic, dynamic>)BuildFill);
				Probe(excel, folder, "text", (Action<dynamic, dynamic>)BuildText);
				Probe(excel, folder, "dialog", (Action<dynamic, dynamic>)BuildDialog, ".xlsm");
			}
			finally
			{
				holder.Close(false);
			}
		});

		XlsRowProbe.Write(folder);
	}

	/// <summary>Excel's version and build, for the output: the answers record them.</summary>
	/// <param name="excel">Excel.</param>
	/// <returns>The text, such as <c>Excel 16.0 build 20625</c>.</returns>
	internal static string Describe(dynamic excel) => $"Excel {(string)excel.Version} build {Convert.ToString(excel.Build, System.Globalization.CultureInfo.InvariantCulture)}";

	/// <summary>Opens a committed workbook read-only and saves it in another format, closing it after.</summary>
	/// <param name="excel">Excel.</param>
	/// <param name="source">The workbook.</param>
	/// <param name="path">Where its copy goes in the corpus.</param>
	/// <param name="format">The copy's file format.</param>
	/// <param name="password">The password to open the copy, or <see langword="null"/>.</param>
	internal static void SaveCopy(dynamic excel, string source, string path, int format, string? password)
	{
		var workbook = excel.Workbooks.Open(Filename: source, UpdateLinks: 0, ReadOnly: true);
		try
		{
			SaveAs(workbook, path, format, password);
		}
		finally
		{
			workbook.Close(false);
		}

		ExcelProducer.CopyPending();
	}

	/// <summary>
	/// Saves a workbook as <see cref="ExcelProducer.SaveAs"/> does, without personal information, with Excel's
	/// compatibility check off for an <c>.xls</c>, as the checks saved them.
	/// </summary>
	/// <param name="workbook">The workbook.</param>
	/// <param name="path">Where it goes in the corpus.</param>
	/// <param name="format">The file format.</param>
	/// <param name="password">The password to open it, or <see langword="null"/>.</param>
	/// <param name="writePassword">The password to modify it, or <see langword="null"/> (<see cref="ExcelProducer.SaveAs"/>).</param>
	/// <param name="staging">The folder Excel saves in, or <see langword="null"/> for the public one (<see cref="ExcelProducer.SaveAs"/>).</param>
	internal static void SaveAs(dynamic workbook, string path, int format, string? password, string? writePassword = null, string? staging = null)
	{
		if (format == Xls)
		{
			workbook.CheckCompatibility = false;
		}

		ExcelProducer.SaveAs(workbook, path, format, password, writePassword, staging);
	}

	/// <summary>Builds a probe in a new workbook and saves it as <c>.xlsx</c> (or <c>.xlsm</c>), <c>.xlsb</c> and <c>.xls</c>, in that order.</summary>
	/// <param name="excel">Excel.</param>
	/// <param name="folder">The corpus's <c>excel/</c> folder.</param>
	/// <param name="name">The probe's name.</param>
	/// <param name="build">Builds it in the workbook, which has one sheet.</param>
	/// <param name="twin">The extension of its Open XML twin.</param>
	private static void Probe(dynamic excel, string folder, string name, Action<dynamic, dynamic> build, string twin = ".xlsx")
	{
		var workbook = excel.Workbooks.Add();
		try
		{
			build(excel, workbook);
			SaveAs(workbook, Path.Combine(folder, name + twin), twin == ".xlsm" ? Xlsm : Xlsx, null);
			SaveAs(workbook, Path.Combine(folder, name + ".xlsb"), Xlsb, null);
			SaveAs(workbook, Path.Combine(folder, name + ".xls"), Xls, null);
		}
		finally
		{
			workbook.Close(false);
		}

		ExcelProducer.CopyPending();
	}

	/// <summary>
	/// The hidden probe: <c>Rows</c> hides row 3 by <c>Hidden</c>, row 5 by a height of 0, rows 9 and 10 by a collapsed
	/// group, and the empty rows 20 and 22 each way, with row 7 taller; columns B and H by <c>Hidden</c> and D by a width of
	/// 0, with E wider. <c>Tail</c> hides every row from 11 and every column from D, and <c>Standard</c> sets the standard
	/// width to 0, with B 12 wide.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="workbook">The workbook.</param>
	private static void BuildHidden(dynamic excel, dynamic workbook)
	{
		var sheet = workbook.Worksheets[1];
		sheet.Name = "Rows";
		Fill(sheet.Range["A1:E12"]);
		sheet.Rows[3].Hidden = true;
		sheet.Rows[5].RowHeight = 0;
		sheet.Rows[7].RowHeight = 30;
		sheet.Range["A9:A10"].EntireRow.Group();
		sheet.Outline.ShowLevels(RowLevels: 1);
		sheet.Columns[2].Hidden = true;
		sheet.Columns[4].ColumnWidth = 0;
		sheet.Columns[5].ColumnWidth = 20;
		sheet.Rows[20].Hidden = true;
		sheet.Rows[22].RowHeight = 0;
		sheet.Columns[8].Hidden = true;

		sheet = AddSheet(workbook, "Tail");
		Fill(sheet.Range["A1:C10"]);
		sheet.Range["11:1048576"].EntireRow.Hidden = true;
		sheet.Range["D:XFD"].EntireColumn.Hidden = true;

		sheet = AddSheet(workbook, "Standard");
		Fill(sheet.Range["A1:C3"]);
		sheet.Columns[2].ColumnWidth = 12;
		sheet.StandardWidth = 0;
		workbook.Worksheets[1].Activate();
	}

	/// <summary>
	/// The error probe: in <c>Errors</c>, column B holds each code of <see cref="ErrorCodes"/> that <c>CVErr</c> takes, as
	/// a constant, labelled in A; column E the formulas of <see cref="ErrorFormulas"/>, labelled in D, the spill blocked by
	/// a text below it; K1:K3 the data they use. Then Excel calculates.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="workbook">The workbook.</param>
	private static void BuildErrors(dynamic excel, dynamic workbook)
	{
		var sheet = workbook.Worksheets[1];
		sheet.Name = "Errors";
		sheet.Range["K1:K3"].Value2 = 1;
		sheet.Range["K2"].Value2 = 2;
		sheet.Range["K3"].Value2 = 3;
		var row = 1;
		foreach (var code in ErrorCodes)
		{
			sheet.Cells[row, 1].Value2 = $"cverr {code}";
			Attempt($"errors!B{row}, CVErr({code})", () => sheet.Cells[row, 2].Value2 = new ErrorWrapper(unchecked((int)(ErrorScode | (uint)code))));
			row++;
		}

		row = 1;
		foreach (var (label, formula) in ErrorFormulas)
		{
			sheet.Cells[row, 4].Value2 = label;
			Attempt($"errors!E{row}, {label}", () => sheet.Cells[row, 5].Formula2 = formula);
			if (label == "spill")
			{
				sheet.Cells[row + 1, 5].Value2 = "block";
				row++;
			}

			row++;
		}

		excel.Calculate();
	}

	/// <summary>
	/// The fill probe: in <c>Fill</c>, numbers in A1:A10 and in <c>Other</c>'s A1:A10; B and C filled down, D assigned in
	/// one, E copied, F a legacy array, G a spill, H a running sum and I another sheet's reference filled down, row 12
	/// filled right, and a data table over J1:K5 with L1 its input.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="workbook">The workbook.</param>
	private static void BuildFill(dynamic excel, dynamic workbook)
	{
		var sheet = workbook.Worksheets[1];
		sheet.Name = "Fill";
		var other = workbook.Worksheets.Add(After: sheet);
		other.Name = "Other";
		Fill(other.Range["A1:A10"]);
		Fill(sheet.Range["A1:A10"]);
		sheet.Range["B1"].Formula = "=A1*2";
		sheet.Range["B1:B10"].FillDown();
		sheet.Range["C1"].Formula = "=$A$1+A1";
		sheet.Range["C1:C10"].FillDown();
		sheet.Range["D1:D10"].Formula = "=A1+B1";
		sheet.Range["E1"].Formula = "=A1*10";
		sheet.Range["E1"].Copy(sheet.Range["E2:E10"]);
		sheet.Range["F1:F3"].FormulaArray = "=A1:A3*2";
		sheet.Range["G1"].Formula2 = "=SEQUENCE(3)";
		sheet.Range["H1"].Formula = "=SUM(A$1:A1)";
		sheet.Range["H1:H10"].FillDown();
		sheet.Range["I1"].Formula = "=Other!A1*2";
		sheet.Range["I1:I10"].FillDown();
		sheet.Range["A12"].Formula = "=A1+1";
		sheet.Range["A12:E12"].FillRight();
		sheet.Range["L1"].Value2 = 5;
		sheet.Range["K1"].Formula = "=L1*2";
		for (var row = 2; row <= 5; row++)
		{
			sheet.Cells[row, 10].Value2 = row - 1;
		}

		sheet.Range["J1:K5"].Table(Type.Missing, sheet.Range["L1"]);
		sheet.Activate();
	}

	/// <summary>
	/// The text probe: <c>Text</c> holds the formulas of <see cref="TextFormulas"/> in B, labelled in A, and the spills of
	/// <see cref="Spills"/> in D, labelled in C, over K1:L3; <c>Data</c> numbers in A1:B3 and the table <c>Orders</c> over
	/// D1:F4 with a calculated column; <c>Other Sheet</c> a number in A1; and the workbook the name <c>Rate</c>. Then Excel
	/// calculates.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="workbook">The workbook.</param>
	private static void BuildText(dynamic excel, dynamic workbook)
	{
		var sheet = workbook.Worksheets[1];
		sheet.Name = "Text";
		var data = workbook.Worksheets.Add(After: sheet);
		data.Name = "Data";
		var otherSheet = workbook.Worksheets.Add(After: data);
		otherSheet.Name = "Other Sheet";
		otherSheet.Range["A1"].Value2 = 7;
		for (var row = 1; row <= 3; row++)
		{
			data.Cells[row, 1].Value2 = row;
			data.Cells[row, 2].Value2 = 10 * row;
		}

		data.Range["D1"].Value2 = "Qty";
		data.Range["E1"].Value2 = "Price";
		data.Range["F1"].Value2 = "Total";
		for (var row = 2; row <= 4; row++)
		{
			data.Cells[row, 4].Value2 = row - 1;
			data.Cells[row, 5].Value2 = row - 0.5;
		}

		var list = data.ListObjects.Add(SourceType: SourceRange, Source: data.Range["D1:F4"], XlListObjectHasHeaders: Yes);
		list.Name = "Orders";
		data.Range["F2"].Formula = "=[@Qty]*[@Price]";
		workbook.Names.Add(Name: "Rate", RefersTo: "=0.5");
		for (var row = 1; row <= 3; row++)
		{
			sheet.Cells[row, 11].Value2 = row;
			sheet.Cells[row, 12].Value2 = 10 * row;
		}

		for (var i = 0; i < TextFormulas.Length; i++)
		{
			var (label, formula) = TextFormulas[i];
			var row = i + 1;
			sheet.Cells[row, 1].Value2 = label;
			Attempt($"text!B{row}, {label}", () => sheet.Cells[row, 2].Formula = formula);
		}

		for (var i = 0; i < Spills.Length; i++)
		{
			var (label, formula) = Spills[i];
			var row = 1 + 5 * i;
			sheet.Cells[row, 3].Value2 = label;
			Attempt($"text!D{row}, {label}", () => sheet.Cells[row, 4].Formula2 = formula);
		}

		excel.Calculate();
		sheet.Activate();
	}

	/// <summary>
	/// The dialog probe: the worksheet <c>Plain</c>, then a dialog sheet <c>Dialog1</c>, an Excel 4.0 macro sheet
	/// <c>Macro1</c> with a text in A1, and an international macro sheet <c>Intl1</c>.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="workbook">The workbook.</param>
	private static void BuildDialog(dynamic excel, dynamic workbook)
	{
		var sheet = workbook.Worksheets[1];
		sheet.Name = "Plain";
		sheet.Range["A1"].Value2 = "plain";
		var dialog = workbook.Sheets.Add(After: workbook.Sheets[workbook.Sheets.Count], Count: 1, Type: DialogSheet);
		dialog.Name = "Dialog1";
		var macro = workbook.Sheets.Add(After: workbook.Sheets[workbook.Sheets.Count], Count: 1, Type: MacroSheet);
		macro.Name = "Macro1";
		macro.Range["A1"].Value2 = "macro";
		var intl = workbook.Sheets.Add(After: workbook.Sheets[workbook.Sheets.Count], Count: 1, Type: IntlMacroSheet);
		intl.Name = "Intl1";
		sheet.Activate();
	}

	/// <summary>Adds a worksheet after the last one.</summary>
	/// <param name="workbook">The workbook.</param>
	/// <param name="name">Its name.</param>
	/// <returns>The worksheet.</returns>
	private static dynamic AddSheet(dynamic workbook, string name)
	{
		var sheet = workbook.Worksheets.Add(After: workbook.Worksheets[workbook.Worksheets.Count]);
		sheet.Name = name;

		return sheet;
	}

	/// <summary>Fills a range with numbers from a formula of each cell's row and column, made constants.</summary>
	/// <param name="range">The range.</param>
	private static void Fill(dynamic range)
	{
		range.Formula = "=ROW()*10+COLUMN()";
		range.Value2 = range.Value2;
	}

	/// <summary>Makes a COM call that Excel may refuse, and says so when it does: its cell stays as it was.</summary>
	/// <param name="what">What the call does, for the output.</param>
	/// <param name="call">The call.</param>
	private static void Attempt(string what, Action call)
	{
		try
		{
			call();
		}
		catch (COMException e)
		{
			Console.WriteLine($"  {what}: refused ({e.Message.Split('\n')[0].Trim()})");
		}
	}
}
