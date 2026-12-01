using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json.Nodes;
using static CsvHelper.Excel.Corpus.ProbesK2;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Writes Phase 10's session K2 through COM (the plan of steps 14 to 21, recommendations 27 to 32 and 51) into a scratch
/// folder, never into the corpus: its <c>corpus</c> folder laid out as the corpus, whose files are copied in once checked,
/// and its <c>session</c> folder with the sources and reports, which stay out. It never runs <c>excel</c>,
/// <c>excel-binary</c> or <c>excel-encrypted</c>, nor K1's <c>excel-probes</c>:
/// <list type="bullet">
/// <item><b>The smoke run of <c>NOW()</c></b> (<c>now</c>): a workbook the tool writes with <c>NOW()</c>, <c>TODAY()</c>
/// and <c>RAND()</c> and no values, which Excel opens and saves in the three formats; their values must stay empty, else
/// Excel computed them, and the catalog leaves out <see cref="FunctionCatalog.PathTimeNetwork"/>.</item>
/// <item><b>The macro check</b> (<c>macro</c>): POI's macro-sheet functions and the doubtful ones, each on a worksheet of
/// its own, opened by Excel, which says by its repair which a worksheet refuses (K0's check of
/// <see cref="FunctionCatalog.MacroOnly"/>, a list from memory).</item>
/// <item><b>The catalog</b> (<c>catalog</c>, recommendation 30): <c>excel/catalog.xlsx</c>, <c>.xlsb</c> and <c>.xls</c>,
/// Excel's saves of the tool's workbook of every function (<see cref="FunctionCatalog"/>), only opened and saved, then
/// checked: each formula's text in Excel's <c>.xlsx</c>, each function's id or name in the binary saves, <c>NOW()</c>'s value,
/// and, from Excel's answers, the future functions Excel doesn't know.</item>
/// <item><b>The fidelity probe</b> (<c>fidelity</c>, recommendation 31): <c>excel/fidelity.xlsx</c>, <c>.xlsb</c> and
/// <c>.xls</c>, typed by Excel: structured references of every form to a table whose columns need escapes, references
/// whose row or sheet was deleted, array constants, 3-D references filled by one assignment, the heavy check's number
/// literals, and spaces; and <c>excel/digits-xlsb.xlsb</c> and <c>digits-xls.xls</c>, its saves with literals of 17 digits
/// in place of typed ones, which Excel saves as <c>.xlsx</c>.</item>
/// <item><b>The names probe</b> (<c>names</c>, K1's R2 and the <c>_xlnm.</c> follow-up's notes): the committed
/// <c>excel/builtin-names.xls</c> and <c>.xlsb</c> with the names no file shows, each with a range of its own, saved by
/// Excel as <c>excel/builtin-codes-more.xlsx</c> and <c>builtin-texts-more.xlsx</c>.</item>
/// <item><b>The guide probes</b> (<c>guide</c>, recommendation 51): <c>excel/guide.xls</c>, Excel's save of a string,
/// numbers and errors, and its copies with one value Excel never writes each (a NaN, either infinity, an error byte outside
/// the table), and with bytes 0x80 to 0x9F under <c>CodePage</c> 1200 and 1252; and the committed <c>excel/hidden.xls</c>
/// with bit 15 of rows' <c>miyRw</c>, and with its <c>Rows</c> sheet's <c>Row</c> records after their cells, hidden rows'
/// among them (<see cref="GuideProbes"/>). K0 found Excel refusing one file of all those values, and the user had them
/// split (2026-12-01); K0 also found Excel refusing a password of 256 UTF-16 units, and the user dropped that probe.</item>
/// <item><b>Excel's answers</b> about every new file, and <b>its exports</b> of each.</item>
/// </list>
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ExcelProbesK2
{
	/// <summary>The session's parts, in the order a full run makes them.</summary>
	public static readonly string[] Parts = ["now", "macro", "catalog", "fidelity", "names", "guide"];

	/// <summary>The guide's numbers in B1 to B5, none an <c>RK</c>, so that Excel writes each as a <c>Number</c>; a copy sets B1.</summary>
	public static readonly double[] GuideNumbersTyped = [0.123456789, 0.223456789, 0.323456789, 0.423456789, 0.523456789];

	/// <summary><c>xlCalculationManual</c>.</summary>
	private const int CalculationManual = -4135;

	/// <summary><c>msoAutomationSecurityForceDisable</c>: no macro runs.</summary>
	private const int MacrosDisabled = 3;

	/// <summary><c>xlRepairFile</c>, for a workbook Excel opens only by repairing it.</summary>
	private const int RepairFile = 1;

	/// <summary><c>xlSrcRange</c>, for a table over a range.</summary>
	private const int SourceRange = 1;

	/// <summary><c>xlYes</c>, for a table whose first row is its headers.</summary>
	private const int Yes = 1;

	/// <summary>The SCODE of <c>#N/A</c> as COM passes it: <c>0x800A0000</c> and 2042.</summary>
	private const int NotAvailable = unchecked((int)0x800A07FA);

	/// <summary>
	/// Writes the session's parts into a scratch folder: the files laid out as the corpus in its <c>corpus</c> folder, with
	/// Excel's answers and exports, and the sources and reports in its <c>session</c> folder; then checks the folder's privacy.
	/// </summary>
	/// <param name="files">The corpus folder, whose <c>excel/hidden.xls</c> and probe A's <c>.xls</c> and <c>.xlsb</c> are read; nothing is written there.</param>
	/// <param name="output">The scratch folder: new or empty, outside the corpus.</param>
	/// <param name="java">The folder of <c>jars.txt</c>, which pins POI's jar.</param>
	/// <param name="only">One of <see cref="Parts"/>, or <see langword="null"/> for all.</param>
	/// <exception cref="ArgumentException">The folder or the part isn't one this takes.</exception>
	/// <exception cref="InvalidOperationException">A check fails: the session then stops for the user.</exception>
	public static void Write(string files, string output, string java, string? only)
	{
		if (only is not null && !Parts.Contains(only, StringComparer.Ordinal))
		{
			throw new ArgumentException($"--only takes {string.Join(", ", Parts)}, not {only}.", nameof(only));
		}

		var corpus = Path.GetFullPath(files).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
		var folder = Path.GetFullPath(output);
		if ((folder + Path.DirectorySeparatorChar).StartsWith(corpus, StringComparison.OrdinalIgnoreCase) || (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()))
		{
			throw new ArgumentException($"--out must be a new or empty folder outside the corpus, not {folder}.", nameof(output));
		}

		bool Runs(string part) => only is null || only == part;

		var made = Directory.CreateDirectory(Path.Combine(folder, "corpus")).FullName;
		var session = Directory.CreateDirectory(Path.Combine(folder, "session")).FullName;
		var poi = FunctionCatalog.ReadPoi(FunctionCatalog.ReadPoiText(PoiJar(java)));
		var catalog = new List<CatalogRow>();
		var report = new List<string>();
		try
		{
			var leaveOut = false;
			ExcelProducer.Run(excel =>
			{
				Console.WriteLine($"  {ExcelBinary.Describe(excel)}");

				// Office's user name as Excel gives it, which Run added: nothing is saved without one.
				Privacy.RequireOfficeName();
				Privacy.CheckFindsOfficeNames();
				Console.WriteLine($"  {Privacy.DescribeOfficeNames()}");

				// Calculation is the application's, set by the first workbook open: a blank one, kept open throughout.
				var holder = excel.Workbooks.Add();
				try
				{
					excel.Calculation = CalculationManual;
					excel.CalculateBeforeSave = false;
					excel.AutomationSecurity = MacrosDisabled;
					if (Runs("now") || Runs("catalog"))
					{
						leaveOut = NowCheck(excel, Directory.CreateDirectory(Path.Combine(session, "now")).FullName, report);
					}

					if (Runs("macro"))
					{
						MacroCheck(excel, poi, session, report);
					}

					if (Runs("catalog"))
					{
						catalog = SaveCatalog(excel, poi, leaveOut, made, session);
					}

					if (Runs("fidelity"))
					{
						SaveFidelity(excel, made);
					}

					if (Runs("names"))
					{
						SaveNames(excel, files, made);
					}

					if (Runs("guide"))
					{
						SaveGuide(excel, files, made);
					}
				}
				finally
				{
					holder.Close(false);
				}
			});

			if (Runs("catalog"))
			{
				CheckCatalogSaves(poi, catalog, made, report);
			}

			var workbooks = Directory.EnumerateFiles(made, "*", SearchOption.AllDirectories)
				.Select(p => Path.GetRelativePath(made, p).Replace(Path.DirectorySeparatorChar, '/'))
				.Where(CorpusSets.IsFormatsWorkbook)
				.OrderBy(p => p, StringComparer.Ordinal)
				.ToList();
			if (workbooks.Count > 0)
			{
				ExcelOracle.Write(made, AnswerSet.Formats, Path.Combine(made, "excel-oracle"));
				if (Runs("catalog"))
				{
					CheckCatalogAnswers(made, report);
				}

				if (Runs("guide"))
				{
					CheckGuideAnswers(made, report);
				}

				var exports = workbooks.Where(p => Encrypted.Find(p) is not { MayPrompt: true }).Select(p => (Name: p, Path: Local(made, p))).ToList();
				ExcelExports.Write(exports, Path.Combine(made, "excel-csv"));
				ReportVerdicts(made, workbooks, report);
			}

			File.WriteAllLines(Path.Combine(session, "k2-report.txt"), report, new UTF8Encoding(false));
			Privacy.Check(folder);
			foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
			{
				Console.WriteLine($"  {Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/')}: {new FileInfo(file).Length:N0} bytes");
			}
		}
		finally
		{
			// A save that failed before its copy is deleted from its staging folder.
			ExcelProducer.DiscardPending();
		}
	}

	/// <summary>
	/// POI's jar, read offline from the tool's folder and checked against the SHA-256 that <c>java/jars.txt</c> pins; never
	/// downloaded (the lanes' rule 9).
	/// </summary>
	/// <param name="java">The folder of <c>jars.txt</c>.</param>
	/// <returns>The jar's bytes.</returns>
	/// <exception cref="InvalidOperationException">The jar is missing or isn't the pinned one.</exception>
	internal static byte[] PoiJar(string java)
	{
		var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CsvHelper.Excel.Corpus");
		var path = Path.Combine(home, "jars", FunctionCatalog.PoiJar);
		var list = Path.Combine(java, "jars.txt");
		var pinned = File.ReadLines(list).Select(l => l.Split('#')[0].Trim()).First(l => l.StartsWith("org.apache.poi:poi:6.0.0 ", StringComparison.Ordinal)).Split(' ')[1];
		var jar = File.Exists(path) ? File.ReadAllBytes(path) : throw new InvalidOperationException($"POI's jar isn't at {path}: run the poi command once, with the network, to fetch it.");

		return Downloads.Sha256(jar) == pinned ? jar : throw new InvalidOperationException($"{path} isn't the jar java/jars.txt pins.");
	}

	/// <summary>A corpus path's file in a folder, its <c>/</c> made the system's separator.</summary>
	/// <param name="folder">The folder.</param>
	/// <param name="file">The file, relative to it, with <c>/</c> between folders.</param>
	/// <returns>The path.</returns>
	private static string Local(string folder, string file) => Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar));

	/// <summary>
	/// The smoke run of <c>NOW()</c> (recommendation 30): the tool's workbook of <see cref="FunctionCatalog.NowCheck"/>
	/// opened by Excel and saved in the three formats into the session's folder, and each save's values read through
	/// CsvHelper.Excel. Each must be empty, or 0 where a binary format stores a number for a formula never computed.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="folder">The session's <c>now</c> folder.</param>
	/// <param name="report">The report's lines.</param>
	/// <returns>Whether Excel computed any, so that the catalog leaves out the path, time and network functions.</returns>
	private static bool NowCheck(dynamic excel, string folder, List<string> report)
	{
		var rows = FunctionCatalog.NowCheck();
		var source = Path.Combine(folder, "now-source.xlsx");
		File.WriteAllBytes(source, CatalogWorkbook.Write(rows));
		List<string>? repairs;
		List<string> saves = SaveOpened(excel, source, Path.Combine(folder, "now"), out repairs);
		if (repairs is not null)
		{
			throw new InvalidOperationException($"Excel opened the NOW() check only by repairing it: {string.Join("; ", repairs)}.");
		}

		var computed = false;
		foreach (var save in saves)
		{
			var values = Column(save, "Now", ExcelFormulas.CachedValue, 2);
			var texts = rows.Select(r => values.TryGetValue(r.Row, out var v) ? v : "").ToList();
			var any = texts.Any(t => t.Length > 0 && t != "0");
			computed |= any;
			var line = $"now: {Path.GetFileName(save)}: {string.Join(", ", rows.Select((r, i) => $"{r.Name}() = \"{texts[i]}\""))}: {(any ? "COMPUTED" : "empty")}";
			Console.WriteLine("  " + line);
			report.Add(line);
		}

		var verdict = computed
			? $"now: Excel computed a formula it only opened and saved: the catalog leaves out {string.Join(", ", FunctionCatalog.PathTimeNetwork)}"
			: "now: Excel computed nothing it only opened and saved: the catalog keeps every function";
		Console.WriteLine("  " + verdict);
		report.Add(verdict);

		return computed;
	}

	/// <summary>
	/// K0's macro check: the tool's workbook of <see cref="FunctionCatalog.MacroCheck"/>, each function on a worksheet of its
	/// own, opened by Excel (by repairing it when it must) and closed unsaved; each sheet's C2 still a formula or not says
	/// whether a worksheet takes the function. <see cref="FunctionCatalog.MacroOnly"/> must be refused, the rest kept.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="poi">POI's Ftab.</param>
	/// <param name="session">The session's folder.</param>
	/// <param name="report">The report's lines.</param>
	private static void MacroCheck(dynamic excel, IReadOnlyList<CatalogFunction> poi, string session, List<string> report)
	{
		var rows = FunctionCatalog.MacroCheck(poi);
		var source = Path.Combine(session, "macro-check.xlsx");
		File.WriteAllBytes(source, CatalogWorkbook.Write(rows));
		List<string>? repairs;
		dynamic workbook = Open(excel, source, out repairs);
		try
		{
			report.Add($"macro: {(repairs is null ? "opened as it is" : "repaired: " + string.Join("; ", repairs))}");
			var differ = 0;
			foreach (var row in rows)
			{
				var kept = (bool)workbook.Worksheets[row.Sheet].Range["C2"].HasFormula;
				var expected = !FunctionCatalog.MacroOnly.Contains(row.Name, StringComparer.Ordinal);
				differ += kept == expected ? 0 : 1;
				report.Add($"macro: {row.Name}: {(kept ? "kept" : "refused")} on a worksheet{(kept == expected ? "" : " (the list from memory says otherwise)")}");
			}

			var verdict = differ == 0
				? $"macro: as the list has it: {FunctionCatalog.MacroOnly.Length} refused, {rows.Count - FunctionCatalog.MacroOnly.Length} kept"
				: $"macro: {differ} function(s) otherwise than the list from memory: FunctionCatalog.MacroOnly is fixed and the catalog smoked again";
			Console.WriteLine("  " + verdict);
			report.Add(verdict);
		}
		finally
		{
			workbook.Close(false);
		}
	}

	/// <summary>
	/// The catalog (recommendation 30): the tool's workbook of every function, without values, opened by Excel as it is (a
	/// repair is a failure: the catalog's list is then fixed) and saved as <c>.xlsx</c>, <c>.xlsb</c> and <c>.xls</c>.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="poi">POI's Ftab.</param>
	/// <param name="leaveOut">Whether the path, time and network functions are left out.</param>
	/// <param name="made">The scratch folder's corpus.</param>
	/// <param name="session">The session's folder, where the tool's workbook goes.</param>
	/// <returns>The catalog's rows.</returns>
	/// <exception cref="InvalidOperationException">Excel opened the workbook only by repairing it.</exception>
	private static List<CatalogRow> SaveCatalog(dynamic excel, IReadOnlyList<CatalogFunction> poi, bool leaveOut, string made, string session)
	{
		var rows = FunctionCatalog.Rows(poi, leaveOut);
		var source = Path.Combine(session, "catalog-source.xlsx");
		File.WriteAllBytes(source, CatalogWorkbook.Write(rows));
		Console.WriteLine($"  catalog: {rows.Count} functions ({rows.Count(r => r.Sheet == FunctionCatalog.FtabSheet)} of POI's Ftab, {rows.Count(r => r.Sheet == FunctionCatalog.Excel2007Sheet)} of Excel 2007's, {rows.Count(r => r.Sheet == FunctionCatalog.FutureSheet)} future), source SHA-256 {Downloads.Sha256(File.ReadAllBytes(source))}");
		List<string>? repairs;
		dynamic workbook = Open(excel, source, out repairs);
		try
		{
			if (repairs is not null)
			{
				var lost = rows.Where(r => !(bool)workbook.Worksheets[r.Sheet].Range["C" + r.Row.ToString(CultureInfo.InvariantCulture)].HasFormula).Select(r => r.Name).ToList();
				throw new InvalidOperationException($"Excel opened the catalog only by repairing it ({string.Join("; ", repairs)}), its formula lost by {string.Join(", ", lost)}.");
			}

			Directory.CreateDirectory(Local(made, "excel"));
			ExcelBinary.SaveAs(workbook, Local(made, Catalog + ".xlsx"), ExcelBinary.Xlsx, null);
			ExcelBinary.SaveAs(workbook, Local(made, Catalog + ".xlsb"), ExcelBinary.Xlsb, null);
			ExcelBinary.SaveAs(workbook, Local(made, Catalog + ".xls"), ExcelBinary.Xls, null);
		}
		finally
		{
			workbook.Close(false);
		}

		ExcelProducer.CopyPending();

		return rows;
	}

	/// <summary>
	/// The catalog's check of its saves: <c>NOW()</c>'s value in each, each formula's text in Excel's <c>.xlsx</c> against the
	/// tool's, and each call's function in the <c>.xlsb</c> and <c>.xls</c>: a Ftab function by its id, a future function by
	/// the hidden name it is called through. Differences are reported, not failures, but <c>NOW()</c> computed is.
	/// </summary>
	/// <param name="poi">POI's Ftab.</param>
	/// <param name="rows">The catalog's rows.</param>
	/// <param name="made">The scratch folder's corpus.</param>
	/// <param name="report">The report's lines.</param>
	/// <exception cref="InvalidOperationException">Excel computed the catalog's <c>NOW()</c>.</exception>
	private static void CheckCatalogSaves(IReadOnlyList<CatalogFunction> poi, IReadOnlyList<CatalogRow> rows, string made, List<string> report)
	{
		var xlsx = Local(made, Catalog + ".xlsx");
		var xlsb = Local(made, Catalog + ".xlsb");
		var xls = Local(made, Catalog + ".xls");
		var counts = poi.Concat(FunctionCatalog.Excel2007).Where(f => f.Min == f.Max).ToDictionary(f => f.Id, f => f.Min);
		var binaries = new[] { (Name: ".xlsb", Cells: FormulaRecords.ReadXlsb(File.ReadAllBytes(xlsb))), (Name: ".xls", Cells: FormulaRecords.ReadXls(CompoundExtents.Read(File.ReadAllBytes(xls), "Workbook"))) };
		if (rows.FirstOrDefault(r => r.Name == "NOW") is { } now)
		{
			foreach (var save in new[] { xlsx, xlsb, xls })
			{
				var value = Column(save, now.Sheet, ExcelFormulas.CachedValue, 2).TryGetValue(now.Row, out var v) ? v : "";
				report.Add($"catalog: NOW() in {Path.GetFileName(save)}: \"{value}\"");
				if (value.Length > 0 && value != "0")
				{
					throw new InvalidOperationException($"Excel computed the catalog's NOW() in {Path.GetFileName(save)}, as the smoke run said it wouldn't.");
				}
			}
		}

		var texts = rows.Select(r => r.Sheet).Distinct().ToDictionary(s => s, s => Column(xlsx, s, ExcelFormulas.FormulaText, 2), StringComparer.Ordinal);
		var problems = 0;
		foreach (var row in rows)
		{
			var line = new StringBuilder($"catalog: {row.Sheet}!C{row.Row} {row.Name}:");
			var text = texts[row.Sheet].TryGetValue(row.Row, out var t) ? t : "";
			var same = text == "=" + row.Formula;
			line.Append(same ? " .xlsx as written" : $" .xlsx \"{text}\"");
			var expected = FunctionCatalog.BinaryName(row);
			var ok = same;
			foreach (var (name, cells) in binaries)
			{
				var cell = cells.FirstOrDefault(c => c.Sheet == row.Sheet && c.Row == row.Row - 1 && c.Column == 2);
				var functions = cell is null ? new List<string>() : FormulaRecords.Functions(cell.Tokens, k => counts.TryGetValue(k, out var n) ? n : null);
				var found = functions.Contains(expected, StringComparer.Ordinal);
				ok &= found;
				// The tokens always: 15b reads from them how Excel stores each call, IFERROR's PtgAttrIfError among them.
				line.Append($" {name} {(found ? expected : "NOT " + expected)} [{(cell is null ? "no formula" : FormulaRecords.Describe(cell.Tokens))}]");
			}

			problems += ok ? 0 : 1;
			report.Add(line.ToString());
		}

		var summary = $"catalog: {rows.Count} calls, {rows.Count - problems} as expected in all three saves, {problems} otherwise (listed above)";
		Console.WriteLine("  " + summary);
		report.Add(summary);
	}

	/// <summary>
	/// The catalog's check of Excel's answers about its <c>.xlsx</c>: a future function whose <c>Formula</c> still has its
	/// prefix is one Excel doesn't know, so the list from memory has it wrong.
	/// </summary>
	/// <param name="made">The scratch folder's corpus.</param>
	/// <param name="report">The report's lines.</param>
	private static void CheckCatalogAnswers(string made, List<string> report)
	{
		var answer = JsonNode.Parse(File.ReadAllText(Local(made, "excel-oracle/" + Catalog + ".xlsx.json")))!;
		var unknown = new List<string>();
		foreach (var sheet in answer["sheets"]!.AsArray().Where(s => (string?)s!["name"] == FunctionCatalog.FutureSheet))
		{
			foreach (var cell in sheet!["cells"]!.AsArray())
			{
				if ((string?)cell!["formula"] is { } formula && formula.Contains(FunctionCatalog.FuturePrefix, StringComparison.Ordinal))
				{
					unknown.Add($"{(string?)cell["cell"]} {formula}");
				}
			}
		}

		var summary = unknown.Count == 0
			? "catalog: Excel knows every future function (no Formula keeps _xlfn.)"
			: $"catalog: Excel doesn't know {unknown.Count} future function(s): {string.Join("; ", unknown)}";
		Console.WriteLine("  " + summary);
		report.Add(summary);
	}

	/// <summary>
	/// The guide probes' verdicts (recommendation 51): Excel's answer about each beside CsvHelper.Excel's reading of the same
	/// file, <c>the same</c> or <c>DIFFERS</c>; a difference contradicts a decision (29, 31, 34 or 35) and stops for the
	/// user's word. The hidden rows of <c>Rows</c> 1 to 12, whose column A holds each row's number and 1; the guide's A1 as
	/// code points; and each value copy's one cell, CsvHelper.Excel's reading of it alone, where decision 29 stands when Excel
	/// refuses the file, or reads a NaN or an infinity as <c>#NUM!</c>, and an unknown error byte is refused (the user's
	/// decision of 2026-12-01). <c>guide-rowafter.xls</c> differs by K0's answer, which the user decided: a late <c>Row</c>
	/// record that would hide its row is to be refused by name (lane X, after 15b).
	/// </summary>
	/// <param name="made">The scratch folder's corpus.</param>
	/// <param name="report">The report's lines.</param>
	private static void CheckGuideAnswers(string made, List<string> report)
	{
		var lines = new List<string>();

		// A file Excel refused, or opened only by repairing it: its answer says so, and the verdicts below are about what it read.
		foreach (var file in new[] { GuideRowBit15, GuideRowAfter, GuideCp1200, GuideCp1252 }.Where(f => File.Exists(Local(made, "excel-oracle/" + f + ".json"))))
		{
			var answer = Answer(made, file);
			if (answer["refused"] is not null || answer["repaired"] is not null || answer["prompted"] is not null)
			{
				lines.Add($"guide: {file}: Excel {(answer["refused"] is not null ? "refused it" : answer["prompted"] is not null ? "prompted" : "repaired it: " + answer["repaired"]!.ToJsonString())}: DIFFERS");
			}
		}

		foreach (var file in new[] { GuideRowBit15, GuideRowAfter }.Where(f => File.Exists(Local(made, f))))
		{
			var excel = ExcelHiddenRows(Answer(made, file), "Rows", 12);
			var ours = HiddenRows(Local(made, file), "Rows", 12);
			lines.Add($"guide: {file}: of Rows' rows 1 to 12, Excel hides {Join(excel)}, CsvHelper.Excel {Join(ours)}: {(excel.SequenceEqual(ours) ? "the same" : "DIFFERS")}");
		}

		foreach (var file in new[] { GuideCp1200, GuideCp1252 }.Where(f => File.Exists(Local(made, f))))
		{
			var excel = (string?)Cell(Answer(made, file), GuideSheet, "A1")?["value2"] ?? "";
			var ours = Ours(Local(made, file), GuideSheet, "A1");
			lines.Add($"guide: {file}: A1, Excel {Points(excel)}, CsvHelper.Excel {Points(ours)}: {(excel == ours ? "the same" : "DIFFERS")}");
		}

		foreach (var (file, cell, _, _) in GuideValues.Where(v => File.Exists(Local(made, v.File))))
		{
			var answer = Answer(made, file);
			var ours = Ours(Local(made, file), GuideSheet, cell);

			// Decision 29 stands when Excel agrees and CsvHelper.Excel reads as the decision has it: a NaN or an infinity as
			// #NUM!, an unknown error byte refused, naming the cell (K2's review, N7).
			var oursStands = cell == "B1" ? ours == "#NUM!" : ours.StartsWith("throws CsvFormatException", StringComparison.Ordinal) && ours.Contains(GuideSheet + "!" + cell, StringComparison.Ordinal);
			string excel;
			bool stands;
			if (answer["refused"] is not null)
			{
				excel = "refuses the file";
				stands = oursStands;
			}
			else if (answer["repaired"] is not null || answer["prompted"] is not null)
			{
				excel = answer["prompted"] is not null ? "prompted" : "repaired it: " + answer["repaired"]!.ToJsonString();
				stands = false;
			}
			else
			{
				var node = Cell(answer, GuideSheet, cell);
				var shown = (string?)node?["text"] is { } text ? ", shown " + text : "";
				excel = node is null ? "reads no cell" : $"reads {node["value2"]?.ToJsonString()} ({(string?)node["type"]}{shown})";
				stands = oursStands && cell == "B1" && node is not null && (string?)node["type"] == "error" && (string?)node["value2"] == "#NUM!";
			}

			lines.Add($"guide: {file}: {cell}, Excel {excel}, CsvHelper.Excel {ours}: {(stands ? "decision 29 stands" : "DIFFERS")}");
		}

		foreach (var line in lines)
		{
			Console.WriteLine("  " + line);
		}

		report.AddRange(lines);
	}

	/// <summary>
	/// Writes each new workbook's verdicts in the report: its answer's and its export's, <c>plain</c>, <c>repaired</c> with the
	/// repair log's records, <c>refused</c> or <c>prompted</c> (K2's review, B1: the oracle prints only paths).
	/// </summary>
	/// <param name="made">The scratch folder's corpus.</param>
	/// <param name="workbooks">The new workbooks, relative to it.</param>
	/// <param name="report">The report's lines.</param>
	private static void ReportVerdicts(string made, List<string> workbooks, List<string> report)
	{
		foreach (var file in workbooks)
		{
			foreach (var (kind, folder) in new[] { ("answer", "excel-oracle/"), ("export", "excel-csv/") })
			{
				var path = Local(made, folder + file + ".json");
				var line = $"verdict: {file}: {kind} {(File.Exists(path) ? Verdict(JsonNode.Parse(File.ReadAllText(path))!) : "none")}";
				Console.WriteLine("  " + line);
				report.Add(line);
			}
		}
	}

	/// <summary>An answer's or an export's verdict: <c>plain</c>, <c>repaired</c> (with the records an answer holds), <c>refused</c> or <c>prompted</c>.</summary>
	/// <param name="json">The answer or the export.</param>
	/// <returns>The verdict.</returns>
	private static string Verdict(JsonNode json) => json["refused"] is not null
		? "refused"
		: json["prompted"] is not null
			? "prompted"
			: json["repaired"] is { } repaired
				? "repaired" + (repaired is JsonArray records ? ": " + string.Join("; ", records.Select(r => (string?)r)) : "")
				: "plain";

	/// <summary>Excel's answer about a file the session made.</summary>
	/// <param name="made">The scratch folder's corpus.</param>
	/// <param name="file">The file, relative to it.</param>
	/// <returns>The answer.</returns>
	private static JsonNode Answer(string made, string file) => JsonNode.Parse(File.ReadAllText(Local(made, "excel-oracle/" + file + ".json")))!;

	/// <summary>A cell of an answer's sheet, or <see langword="null"/>.</summary>
	/// <param name="answer">The answer.</param>
	/// <param name="sheet">The sheet's name.</param>
	/// <param name="cell">The cell, such as <c>A1</c>.</param>
	/// <returns>The cell's answer.</returns>
	private static JsonNode? Cell(JsonNode answer, string sheet, string cell) =>
		answer["sheets"]?.AsArray().FirstOrDefault(s => (string?)s!["name"] == sheet)?["cells"]?.AsArray().FirstOrDefault(c => (string?)c!["cell"] == cell);

	/// <summary>The rows of a sheet Excel's answer says it hides, from 1 up to a last.</summary>
	/// <param name="answer">The answer.</param>
	/// <param name="sheet">The sheet's name.</param>
	/// <param name="last">The last row.</param>
	/// <returns>The rows, in order.</returns>
	private static List<int> ExcelHiddenRows(JsonNode answer, string sheet, int last)
	{
		var rows = new SortedSet<int>();
		var runs = answer["sheets"]?.AsArray().FirstOrDefault(s => (string?)s!["name"] == sheet)?["hiddenRows"]?.AsArray();
		foreach (var run in (runs ?? []).Select(r => ((string?)r ?? "").Split(':')))
		{
			for (var row = int.Parse(run[0], CultureInfo.InvariantCulture); row <= Math.Min(last, int.Parse(run[1], CultureInfo.InvariantCulture)); row++)
			{
				rows.Add(row);
			}
		}

		return [.. rows];
	}

	/// <summary>
	/// The rows of a sheet CsvHelper.Excel hides, from 1 up to a last, of a sheet whose column A holds each row's number times
	/// 10 and 1 (<c>hidden.xls</c>'s): the rows whose value doesn't come back when hidden rows are skipped.
	/// </summary>
	/// <param name="path">The workbook.</param>
	/// <param name="sheet">The sheet's name.</param>
	/// <param name="last">The last row.</param>
	/// <returns>The rows, in order.</returns>
	private static List<int> HiddenRows(string path, string sheet, int last)
	{
		var shown = new HashSet<string>(StringComparer.Ordinal);
		using (var reader = ExcelReader.FromFile(path, new ExcelReaderOptions { Sheet = sheet, SkipHiddenRows = true, Csv = new CsvReaderOptions { HasHeader = false, SkipEmptyLines = false } }))
		{
			while (reader.Read())
			{
				shown.Add(reader.GetString(0));
			}
		}

		return [.. Enumerable.Range(1, last).Where(r => !shown.Contains((r * 10 + 1).ToString(CultureInfo.InvariantCulture)))];
	}

	/// <summary>CsvHelper.Excel's reading of one cell, alone: its text, or the exception it throws.</summary>
	/// <param name="path">The workbook.</param>
	/// <param name="sheet">The sheet's name, or <see langword="null"/> for the first.</param>
	/// <param name="cell">The cell.</param>
	/// <returns>The text, or <c>throws</c> and the exception's type and first clause.</returns>
	private static string Ours(string path, string? sheet, string cell)
	{
		try
		{
			using var reader = ExcelReader.FromFile(path, new ExcelReaderOptions { Sheet = sheet, Range = cell, Csv = new CsvReaderOptions { HasHeader = false, SkipEmptyLines = false } });

			return reader.Read() ? reader.GetString(0) : "no row";
		}
		catch (Exception e) when (e is CsvFormatException or InvalidDataException or NotSupportedException)
		{
			return $"throws {e.GetType().Name}: {e.Message.Split(':')[0]}";
		}
	}

	/// <summary>Rows as a short text, such as <c>3, 5, 9, 10</c>, or <c>none</c>.</summary>
	/// <param name="rows">The rows.</param>
	/// <returns>The text.</returns>
	private static string Join(List<int> rows) => rows.Count == 0 ? "none" : string.Join(", ", rows);

	/// <summary>A text's code points, such as <c>U+0080 U+0081</c>, for the log.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The code points.</returns>
	private static string Points(string text) => text.Length == 0 ? "empty" : string.Join(" ", text.Select(c => $"U+{(int)c:X4}"));

	/// <summary>
	/// The fidelity probe (recommendation 31), built by Excel and saved as <c>.xlsx</c>, <c>.xlsb</c> and <c>.xls</c>; then
	/// its <c>.xlsb</c> and <c>.xls</c> with the literals of <see cref="ProbesK2.Digits"/> replaced by numbers of 17 digits
	/// (<see cref="FormulaRecords"/>), each opened by Excel and saved as <c>.xlsx</c>.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="made">The scratch folder's corpus.</param>
	private static void SaveFidelity(dynamic excel, string made)
	{
		Directory.CreateDirectory(Local(made, "excel"));
		var workbook = excel.Workbooks.Add();
		try
		{
			BuildFidelity(excel, workbook);
			ExcelBinary.SaveAs(workbook, Local(made, Fidelity + ".xlsx"), ExcelBinary.Xlsx, null);
			ExcelBinary.SaveAs(workbook, Local(made, Fidelity + ".xlsb"), ExcelBinary.Xlsb, null);
			ExcelBinary.SaveAs(workbook, Local(made, Fidelity + ".xls"), ExcelBinary.Xls, null);
		}
		finally
		{
			workbook.Close(false);
		}

		ExcelProducer.CopyPending();
		File.WriteAllBytes(Local(made, DigitsXlsb + ".xlsb"), FormulaRecords.PatchXlsbNumbers(File.ReadAllBytes(Local(made, Fidelity + ".xlsb")), Digits));
		var xls = File.ReadAllBytes(Local(made, Fidelity + ".xls"));
		File.WriteAllBytes(Local(made, DigitsXls + ".xls"), CompoundExtents.Overwrite(xls, "Workbook", FormulaRecords.PatchXlsNumbers(CompoundExtents.Read(xls, "Workbook"), Digits)));
		Console.WriteLine($"  {DigitsXlsb}.xlsb and {DigitsXls}.xls: {Fidelity}'s with {Digits.Length} literals of 17 digits in Digits!A1:A{Digits.Length}");
		SaveAsXlsx(excel, Local(made, DigitsXlsb + ".xlsb"), Local(made, DigitsXlsb + ".xlsx"));
		SaveAsXlsx(excel, Local(made, DigitsXls + ".xls"), Local(made, DigitsXls + ".xlsx"));
	}

	/// <summary>
	/// The fidelity probe's workbook: <c>Lists</c>, a table <c>T</c> with a totals row whose columns need escapes, and its
	/// structured references in P (labelled in O), the row's own in Q2:Q4; <c>Other</c>, references to it from another
	/// sheet; <c>Errors</c>, references whose row 8 and sheet <c>Gone</c> are deleted; <c>Arrays</c>, array constants;
	/// <c>Shared</c>, 3-D references assigned to I1:I10 and J1:J10 at once over <c>Source</c>; <c>Numbers</c>, the heavy
	/// check's literals; <c>Spaces</c>; and <c>Digits</c>, the literals the copies replace. Every formula is an attempt,
	/// logged; then Excel calculates, and <c>Lists</c>'s A1 is active.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="workbook">The workbook, with one sheet.</param>
	private static void BuildFidelity(dynamic excel, dynamic workbook)
	{
		var lists = workbook.Worksheets[1];
		lists.Name = "Lists";
		var sheets = new Dictionary<string, dynamic> { ["Lists"] = lists };
		var previous = lists;
		foreach (var name in new[] { "Other", "Errors", "Arrays", "Source", "Shared", "Numbers", "Spaces", "Digits", "Gone" })
		{
			previous = workbook.Worksheets.Add(After: previous);
			previous.Name = name;
			sheets[name] = previous;
		}

		// The table: columns needing every escape, a line feed, a letter past ASCII and one past the BMP.
		var columns = new[] { "Qty", "Price", "Margin %", "Qty (units)", "Under_score", "a@b", "Unit $", "a[b]", "it's", "#x", "line\nfeed", string.Concat("Caf", (char)0xE9), "x" + char.ConvertFromUtf32(0x1D49C) };
		var header = new object[1, columns.Length];
		var data = new object[3, columns.Length];
		for (var c = 0; c < columns.Length; c++)
		{
			header[0, c] = columns[c];
			for (var r = 0; r < 3; r++)
			{
				data[r, c] = (double)((r + 1) * 10 + c);
			}
		}

		lists.Range["A1:M1"].Value2 = header;
		lists.Range["A2:M4"].Value2 = data;
		var table = lists.ListObjects.Add(SourceType: SourceRange, Source: lists.Range["A1:M4"], XlListObjectHasHeaders: Yes);
		table.Name = "T";
		Attempt("Lists: the totals row", () => table.ShowTotals = true);
		Console.WriteLine($"  Lists: table T's columns {string.Join(" | ", ((IEnumerable<dynamic>)Enumerate(table.ListColumns)).Select(c => Visible((string)c.Name)))}");
		var structured = new (string Label, string[] Forms)[]
		{
			("bare table", ["=ROWS(T)"]), ("empty brackets", ["=ROWS(T[])"]), ("#Data", ["=ROWS(T[#Data])"]), ("#Data, a column", ["=SUM(T[[#Data],[Qty]])"]),
			("#Totals", ["=SUM(T[#Totals])"]), ("#Totals, a column", ["=SUM(T[[#Totals],[Qty]])"]), ("#Headers", ["=ROWS(T[#Headers])"]),
			("#Headers, a column", ["=COUNTA(T[[#Headers],[Qty]])"]), ("#All", ["=ROWS(T[#All])"]), ("#All, a column", ["=ROWS(T[[#All],[Qty]])"]),
			("#Headers and #Data", ["=ROWS(T[[#Headers],[#Data]])"]), ("#Data and #Totals", ["=ROWS(T[[#Data],[#Totals]])"]), ("a range of columns", ["=SUM(T[[Qty]:[Price]])"]),
			("spaces inside", ["=SUM(T[ [Qty] ])"]), ("a space after the comma", ["=SUM(T[[#Data], [Qty]])"]), ("spaces inside and after the comma", ["=SUM(T[ [#Data], [Qty] ])"]),
			("Margin %", ["=SUM(T[[Margin %]])", "=SUM(T[Margin %])"]), ("Qty (units)", ["=SUM(T[[Qty (units)]])", "=SUM(T[Qty (units)])"]), ("Under_score", ["=SUM(T[Under_score])", "=SUM(T[[Under_score]])"]),
			("a@b", ["=SUM(T[[a@b]])", "=SUM(T[[a'@b]])"]), ("Unit $", ["=SUM(T[[Unit $]])", "=SUM(T[Unit $])"]), ("a[b]", ["=SUM(T[[a'[b']]])"]), ("it's", ["=SUM(T[[it''s]])"]),
			("#x", ["=SUM(T[['#x]])"]), ("a line feed", ["=SUM(T[[line\nfeed]])"]), ("a letter past ASCII", [string.Concat("=SUM(T[[Caf", (char)0xE9, "]])")]),
			("a letter past the BMP", ["=SUM(T[[x" + char.ConvertFromUtf32(0x1D49C) + "]])"]),
		};
		for (var i = 0; i < structured.Length; i++)
		{
			var (label, forms) = structured[i];
			lists.Cells[i + 1, 15].Value2 = label;
			TypeFirst($"Lists!P{i + 1}, {label}", lists.Cells[i + 1, 16], forms);
		}

		// The row's own: only on the table's rows.
		TypeFirst("Lists!Q2, #This Row, a column", lists.Range["Q2"], new[] { "=T[@Qty]" });
		TypeFirst("Lists!Q3, #This Row", lists.Range["Q3"], new[] { "=SUM(T[@])", "=SUM(T[[#This Row]])" });
		TypeFirst("Lists!Q4, #This Row, a range", lists.Range["Q4"], new[] { "=SUM(T[@[Qty]:[Price]])", "=SUM(T[[#This Row],[Qty]:[Price]])" });
		TypeFirst("Other!A1, from another sheet", sheets["Other"].Range["A1"], new[] { "=SUM(T[Qty])" });
		TypeFirst("Other!A2, from another sheet, #All", sheets["Other"].Range["A2"], new[] { "=ROWS(T[#All])" });

		// References whose row and sheet are then deleted: PtgRefErr, PtgAreaErr and their 3-D forms.
		var errors = sheets["Errors"];
		Fill(errors.Range["A1:B10"]);
		Fill(sheets["Gone"].Range["A1:B2"]);
		var references = new (string Cell, string Formula)[] { ("D1", "=A8*2"), ("D2", "=SUM(A8:B8)"), ("D3", "=Gone!A1*2"), ("D4", "=SUM(Gone!A1:B2)"), ("D5", "=A8+A9") };
		foreach (var (cell, formula) in references)
		{
			TypeFirst($"Errors!{cell}", errors.Range[cell], new[] { formula });
		}

		Attempt("Errors: row 8 deleted", () => errors.Rows[8].Delete());
		Attempt("Gone deleted", () => sheets["Gone"].Delete());

		// Array constants: negatives, text, booleans, errors, mixed, not square, an empty text.
		var arrays = new (string Label, string[] Forms)[]
		{
			("negatives", ["=SUM({1,-2;3,4})"]), ("text", ["=ROWS({\"a\",\"b\";\"c\",\"d\"})"]), ("booleans", ["=COUNTA({TRUE,FALSE})"]),
			("errors", ["=COUNTA({#N/A,#DIV/0!;#REF!,#NAME?})", "=COUNTA({#N/A,#DIV/0!})"]), ("mixed", ["=INDEX({1,\"a\",TRUE,#N/A,-2.5},1,2)"]),
			("two by three", ["=SUM({1,2,3;4,5,6})"]), ("three by one", ["=SUM({1;2;3})"]), ("an empty text", ["=COUNTA({\"\"})"]), ("a fraction and a large", ["=SUM({-0.5,1E+300})"]),
		};
		for (var i = 0; i < arrays.Length; i++)
		{
			sheets["Arrays"].Cells[i + 1, 1].Value2 = arrays[i].Label;
			TypeFirst($"Arrays!B{i + 1}, {arrays[i].Label}", sheets["Arrays"].Cells[i + 1, 2], arrays[i].Forms);
		}

		// 3-D references assigned to a range at once, which Excel may share.
		Fill(sheets["Source"].Range["A1:B10"]);
		Attempt("Shared!I1:I10 =Source!A1*2", () => sheets["Shared"].Range["I1:I10"].Formula = "=Source!A1*2");
		Attempt("Shared!J1:J10 =SUM(Source!A1:B1)", () => sheets["Shared"].Range["J1:J10"].Formula = "=SUM(Source!A1:B1)");

		// The heavy check's number literals (session2.ps1), each typed in B, its text in A.
		var numbers = sheets["Numbers"];
		var literals = NumberLiterals();
		for (var i = 0; i < literals.Count; i++)
		{
			numbers.Cells[i + 1, 1].Value2 = "'" + literals[i];
			TypeFirst($"Numbers!B{i + 1}", numbers.Cells[i + 1, 2], new[] { "=" + literals[i] });
		}

		// Spaces before a function and around operators.
		var spaces = sheets["Spaces"];
		Fill(spaces.Range["B1:B2"]);
		var spaced = new (string Cell, string Formula)[] { ("A1", "=1+ SUM(B1:B2)"), ("A2", "= SUM(B1:B2)"), ("A3", "=1 + SUM(B1:B2)"), ("A4", "=SUM(B1:B2) + 1") };
		foreach (var (cell, formula) in spaced)
		{
			TypeFirst($"Spaces!{cell}", spaces.Range[cell], new[] { formula });
		}

		for (var i = 0; i < Digits.Length; i++)
		{
			TypeFirst($"Digits!A{i + 1}", sheets["Digits"].Cells[i + 1, 1], new[] { "=" + Digits[i].Literal.ToString("R", CultureInfo.InvariantCulture) });
		}

		excel.Calculate();
		lists.Activate();
		lists.Range["A1"].Select();
	}

	/// <summary>
	/// The heavy check's number literals, as <c>heavy\p10-excel\scripts\session2.ps1</c> typed them: 1, 1.5 and
	/// 1.23456789012345 times each power of ten from -20 to 22, and sixteen more; its table holds the 142 Excel took.
	/// </summary>
	/// <returns>The literals.</returns>
	internal static List<string> NumberLiterals()
	{
		var literals = new List<string>();
		for (var k = -20; k <= 22; k++)
		{
			var power = k.ToString(CultureInfo.InvariantCulture);
			literals.Add("1E" + power);
			literals.Add("1.5E" + power);
			literals.Add("1.23456789012345E" + power);
		}

		literals.AddRange(
		[
			"0.1", "0.25", "0.333333333333333", "9007199254740992", "123456789012345678", "1234567890.12345", "0.000123456789012345", "-1E-7", "-1234567890123456",
			"99999999999999.9", "999999999999999", "9999999999999999", "1E+308", "2.2250738585072E-308", "4.94065645841247E-324", "1.79769313486232E+308",
		]);

		return literals;
	}

	/// <summary>
	/// The names probe (K1's review's R1 and R2, the <c>_xlnm.</c> follow-up's notes): the committed probe A's <c>.xls</c>
	/// with <see cref="ProbesK2.XlsNames"/> and <c>.xlsb</c> with <see cref="ProbesK2.XlsbNames"/>, each taking <c>Simple</c>'s formula with a
	/// range of its own, the <c>.xls</c> in Windows' compound file as <c>builtin-codes.xls</c> is; each opened by Excel and
	/// saved as <c>.xlsx</c>.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="files">The corpus folder.</param>
	/// <param name="made">The scratch folder's corpus.</param>
	private static void SaveNames(dynamic excel, string files, string made)
	{
		Directory.CreateDirectory(Local(made, "excel"));
		var xls = Local(files, ExcelProbes.NamesProbe + ".xls");
		var stream = Storage.ReadStream(xls, "Workbook") ?? throw new InvalidOperationException($"{xls} has no Workbook stream.");
		Storage.CopyReplacing(xls, Local(made, CodesMore + ".xls"), 512, "Workbook", BuiltInNameCopies.PatchXlsRanges(stream, ExcelProbes.SourceName, XlsNames));
		Console.WriteLine($"  {CodesMore}.xls: {ExcelProbes.NamesProbe}.xls with {XlsNames.Length} names, each of Data!$A$1:$A$n of its own");
		var xlsb = File.ReadAllBytes(Local(files, ExcelProbes.NamesProbe + ".xlsb"));
		File.WriteAllBytes(Local(made, TextsMore + ".xlsb"), BuiltInNameCopies.PatchPackage(xlsb, part => BuiltInNameCopies.PatchXlsbRanges(part, ExcelProbes.SourceName, XlsbNames)));
		Console.WriteLine($"  {TextsMore}.xlsb: {ExcelProbes.NamesProbe}.xlsb with {XlsbNames.Length} names, each of Data!$A$1:$A$n of its own");
		SaveAsXlsx(excel, Local(made, CodesMore + ".xls"), Local(made, CodesMore + ".xlsx"));
		SaveAsXlsx(excel, Local(made, TextsMore + ".xlsb"), Local(made, TextsMore + ".xlsx"));
	}

	/// <summary>
	/// The guide probes (recommendation 51): Excel's save of the guide's workbook (<see cref="ProbesK2.GuideText"/> in A1, a text in A2,
	/// <see cref="GuideNumbersTyped"/> in B1:B5, <c>#N/A</c> in C1:C4) as <c>.xls</c>, and its copies, of
	/// <see cref="ProbesK2.GuideValues"/> and of the two code pages; and the committed <c>excel/hidden.xls</c>'s two. Each copy is its base's compound file with the <c>Workbook</c> stream written
	/// over in place.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="files">The corpus folder.</param>
	/// <param name="made">The scratch folder's corpus.</param>
	private static void SaveGuide(dynamic excel, string files, string made)
	{
		Directory.CreateDirectory(Local(made, "excel"));
		var workbook = excel.Workbooks.Add();
		try
		{
			var sheet = workbook.Worksheets[1];
			sheet.Name = GuideSheet;
			sheet.Range["A1"].Value2 = GuideText;
			sheet.Range["A2"].Value2 = "control";
			for (var i = 0; i < GuideNumbersTyped.Length; i++)
			{
				sheet.Cells[i + 1, 2].Value2 = GuideNumbersTyped[i];
			}

			for (var i = 1; i <= 4; i++)
			{
				sheet.Cells[i, 3].Value2 = new ErrorWrapper(NotAvailable);
			}

			sheet.Range["A1"].Select();
			ExcelBinary.SaveAs(workbook, Local(made, Guide), ExcelBinary.Xls, null);
		}
		finally
		{
			workbook.Close(false);
		}

		ExcelProducer.CopyPending();
		var guide = File.ReadAllBytes(Local(made, Guide));
		var stream = CompoundExtents.Read(guide, "Workbook");
		foreach (var (file, cell, number, error) in GuideValues)
		{
			WriteCopy(made, file, guide, cell == "B1" ? GuideProbes.SetNumbers(stream, GuideSheet, [(0, 1, number)]) : GuideProbes.SetErrors(stream, GuideSheet, [(0, 2, error)]));
		}

		var high = Enumerable.Range(0x80, GuideText.Length).Select(b => (byte)b).ToArray();
		var strings = GuideProbes.ReplaceSharedString(stream, GuideText, high);
		WriteCopy(made, GuideCp1200, guide, strings);
		WriteCopy(made, GuideCp1252, guide, GuideProbes.SetCodePage(strings, 1252));
		var hidden = File.ReadAllBytes(Local(files, "excel/hidden.xls"));
		var rows = CompoundExtents.Read(hidden, "Workbook");
		WriteCopy(made, GuideRowBit15, hidden, GuideProbes.SetRowHeights(rows, "Rows", RowHeights));
		WriteCopy(made, GuideRowAfter, hidden, GuideProbes.MoveRowRecordsAfterCells(rows, "Rows"));
	}

	/// <summary>Writes a patched copy: its base's compound file with the <c>Workbook</c> stream written over in place.</summary>
	/// <param name="made">The scratch folder's corpus.</param>
	/// <param name="file">The copy, relative to it.</param>
	/// <param name="compound">The base's compound file.</param>
	/// <param name="stream">The new stream, the base's length.</param>
	private static void WriteCopy(string made, string file, byte[] compound, byte[] stream)
	{
		File.WriteAllBytes(Local(made, file), CompoundExtents.Overwrite(compound, "Workbook", stream));
		Console.WriteLine($"  {file}");
	}

	/// <summary>
	/// Opens a workbook read-only, by repairing it when Excel must, and saves it as <c>.xlsx</c>: Excel's reading of a
	/// patched copy. One Excel can't open even so is said to be refused, and has no <c>.xlsx</c>.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="source">The copy.</param>
	/// <param name="target">Its <c>.xlsx</c>.</param>
	private static void SaveAsXlsx(dynamic excel, string source, string target)
	{
		dynamic workbook;
		List<string>? repairs;
		try
		{
			workbook = Open(excel, source, out repairs);
		}
		catch (COMException e)
		{
			Console.WriteLine($"  {Path.GetFileName(source)}: refused even by repairing it ({e.Message.Split('\n')[0].Trim()}): no .xlsx");

			return;
		}

		Console.WriteLine($"  {Path.GetFileName(source)}: {(repairs is null ? "opened" : "repaired: " + string.Join("; ", repairs))}");
		try
		{
			ExcelBinary.SaveAs(workbook, target, ExcelBinary.Xlsx, null);
		}
		finally
		{
			workbook.Close(false);
		}

		ExcelProducer.CopyPending();
	}

	/// <summary>Opens a workbook read-only, by repairing it when Excel must.</summary>
	/// <param name="excel">Excel.</param>
	/// <param name="path">The workbook.</param>
	/// <param name="repairs">The repair log's records when Excel repaired it, else <see langword="null"/>.</param>
	/// <returns>The workbook.</returns>
	/// <exception cref="COMException">Excel can't open it even by repairing it.</exception>
	private static dynamic Open(dynamic excel, string path, out List<string>? repairs)
	{
		var started = DateTime.Now.AddSeconds(-1);
		repairs = null;
		try
		{
			return excel.Workbooks.Open(Filename: path, UpdateLinks: 0, ReadOnly: true, AddToMru: false);
		}
		catch (COMException)
		{
			var workbook = excel.Workbooks.Open(Filename: path, UpdateLinks: 0, ReadOnly: true, AddToMru: false, CorruptLoad: RepairFile);
			repairs = ExcelOracle.RepairRecords(started);

			return workbook;
		}
	}

	/// <summary>Opens the tool's workbook and saves it into a folder as <c>.xlsx</c>, <c>.xlsb</c> and <c>.xls</c>.</summary>
	/// <param name="excel">Excel.</param>
	/// <param name="source">The tool's workbook.</param>
	/// <param name="name">The saves' path without an extension.</param>
	/// <param name="repairs">The repair log's records when Excel repaired it, else <see langword="null"/>; it is then not saved.</param>
	/// <returns>The saves' paths.</returns>
	private static List<string> SaveOpened(dynamic excel, string source, string name, out List<string>? repairs)
	{
		var workbook = Open(excel, source, out repairs);
		var saves = new List<string>();
		try
		{
			if (repairs is null)
			{
				foreach (var (format, extension) in new[] { (ExcelBinary.Xlsx, ".xlsx"), (ExcelBinary.Xlsb, ".xlsb"), (ExcelBinary.Xls, ".xls") })
				{
					ExcelBinary.SaveAs(workbook, name + extension, format, null);
					saves.Add(name + extension);
				}
			}
		}
		finally
		{
			workbook.Close(false);
		}

		ExcelProducer.CopyPending();

		return saves;
	}

	/// <summary>A worksheet's column of a workbook, read through CsvHelper.Excel from A1: each 1-based row's field.</summary>
	/// <param name="path">The workbook.</param>
	/// <param name="sheet">The worksheet's name.</param>
	/// <param name="formulas">Whether formulas read their values or their text.</param>
	/// <param name="column">The 0-based column.</param>
	/// <returns>Each row's field, where the row reaches the column.</returns>
	private static Dictionary<int, string> Column(string path, string sheet, ExcelFormulas formulas, int column)
	{
		var fields = new Dictionary<int, string>();
		using var reader = ExcelReader.FromFile(path, new ExcelReaderOptions { Sheet = sheet, Formulas = formulas, Csv = new CsvReaderOptions { HasHeader = false, SkipEmptyLines = false } });
		var row = 0;
		while (reader.Read())
		{
			row++;
			if (column < reader.FieldCount)
			{
				fields[row] = reader.GetString(column);
			}
		}

		return fields;
	}

	/// <summary>Makes a COM call that Excel may refuse, and logs whether it did.</summary>
	/// <param name="what">What the call does, for the log.</param>
	/// <param name="call">The call.</param>
	private static void Attempt(string what, Action call)
	{
		try
		{
			call();
			Console.WriteLine($"  {what}: ok");
		}
		catch (COMException e)
		{
			Console.WriteLine($"  {what}: refused ({e.Message.Split('\n')[0].Trim()})");
		}
	}

	/// <summary>Types the first of a formula's forms that Excel takes into a cell, and logs which, or that it took none.</summary>
	/// <param name="what">The cell and what it holds, for the log.</param>
	/// <param name="cell">The cell.</param>
	/// <param name="forms">The forms, in the order to try them.</param>
	private static void TypeFirst(string what, dynamic cell, string[] forms)
	{
		var refusals = new List<string>();
		foreach (var form in forms)
		{
			try
			{
				cell.Formula = form;
				Console.WriteLine($"  {what}: {Visible(form)}: ok{(refusals.Count == 0 ? "" : $", after {refusals.Count} refused")}, Excel holds {Visible((string)cell.Formula)}");

				return;
			}
			catch (COMException e)
			{
				refusals.Add(Visible(form));
				Console.WriteLine($"  {what}: {Visible(form)}: refused ({e.Message.Split('\n')[0].Trim()})");
			}
		}
	}

	/// <summary>A text for the log, a line feed written <c>\n</c> and a character past ASCII as <c>U+XXXX</c>.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The text to print.</returns>
	private static string Visible(string text)
	{
		var builder = new StringBuilder();
		for (var i = 0; i < text.Length; i++)
		{
			if (text[i] == '\n')
			{
				builder.Append("\\n");
			}
			else if (text[i] > 0x7E)
			{
				var point = char.ConvertToUtf32(text, i);
				builder.Append($"U+{point:X4}");
				i += point > 0xFFFF ? 1 : 0;
			}
			else
			{
				builder.Append(text[i]);
			}
		}

		return builder.ToString();
	}

	/// <summary>A COM collection's items.</summary>
	/// <param name="collection">The collection.</param>
	/// <returns>Its items.</returns>
	private static IEnumerable<dynamic> Enumerate(dynamic collection)
	{
		var items = new List<dynamic>();
		foreach (var item in collection)
		{
			items.Add(item);
		}

		return items;
	}

	/// <summary>Fills a range with numbers from a formula of each cell's row and column, made constants.</summary>
	/// <param name="range">The range.</param>
	private static void Fill(dynamic range)
	{
		range.Formula = "=ROW()*10+COLUMN()";
		range.Value2 = range.Value2;
	}
}
