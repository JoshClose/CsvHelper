using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Writes Phase 10's K1 probes through COM (the plan of steps 14 to 21, recommendations 8 to 11) into a scratch folder,
/// never into the corpus, laid out as the corpus is, so that its files are copied in once checked; it never runs
/// <c>excel</c>, <c>excel-binary</c> or <c>excel-encrypted</c>, which would remake committed files:
/// <list type="bullet">
/// <item><b>Probe A</b>, <c>excel/builtin-names.xlsx</c>, <c>.xlsb</c> and <c>.xls</c>: a workbook whose built-in names
/// Excel's features make (<c>PageSetup.PrintArea</c>, <c>PrintTitleRows</c> and <c>PrintTitleColumns</c>,
/// <c>AutoFilter</c>, <c>AdvancedFilter</c>, <c>Consolidate</c>), with each of the 14 typed through <c>Names.Add</c> at
/// the workbook's scope and a sheet's, relative names made from B2, names and formulas of ranges of sheets whose first,
/// last or both names need quotes, and formulas that refer to <c>Print_Area</c>, <c>Auto_Open</c> and another sheet's
/// own names; every attempt logged.</item>
/// <item><b>Its patched copies</b> (<see cref="BuiltInNameCopies"/>), for the codes no feature makes:
/// <c>excel/builtin-codes.xls</c>, the <c>.xls</c> with a built-in <c>Lbl</c> of each code 0 to 14 and two flagged long
/// names, and <c>excel/builtin-texts.xlsb</c>, the <c>.xlsb</c> with each of the 14 texts flagged; Excel opens each and
/// saves it as <c>.xlsx</c> (<c>builtin-codes.xlsx</c>, <c>builtin-texts.xlsx</c>), which shows how it reads them.</item>
/// <item><b>Probe B</b>, <c>encrypted/excel-modify.xls</c>: <see cref="ExcelEncrypted.SaveCell"/>'s workbook of one cell
/// saved with <see cref="Encrypted.Password"/> to open and <see cref="Encrypted.ModifyPassword"/> to modify, its globals'
/// first records and <c>FilePass</c> printed, and the user's name Excel writes in its <c>FileSharing</c> record replaced
/// (<see cref="FileSharingScrub"/>) before the file leaves the scratch folder; Excel's save as it was is deleted.</item>
/// <item><b>Excel's answers</b> about each new file (<see cref="ExcelOracle"/>, probe B's under a watchdog, as
/// <see cref="EncryptedFile.MayPrompt"/> says), and <b>its exports</b> of each but probe B, and of the committed
/// <c>encrypted/poi-cryptoapi.xls</c>, which CsvHelper.Excel reads from step 14.</item>
/// </list>
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ExcelProbes
{
	/// <summary>Probe A, without its extension.</summary>
	public const string NamesProbe = "excel/builtin-names";

	/// <summary>Probe A's <c>.xls</c> with the built-in codes, without its extension.</summary>
	public const string CodesCopy = "excel/builtin-codes";

	/// <summary>Probe A's <c>.xlsb</c> with the built-in texts, without its extension.</summary>
	public const string TextsCopy = "excel/builtin-texts";

	/// <summary>Probe B.</summary>
	public const string ModifyProbe = "encrypted/excel-modify.xls";

	/// <summary>The committed file whose export K1 adds.</summary>
	public const string PoiCryptoApi = "encrypted/poi-cryptoapi.xls";

	/// <summary>The name whose formula the patched copies' names take: <c>=Data!$A$1:$B$2</c>, at the workbook's scope.</summary>
	public const string SourceName = "Simple";

	/// <summary>
	/// Probe A's sheets, in tab order: the patched codes are <c>C D</c>'s own, and the flagged <c>Print_Area</c> <c>A B</c>'s;
	/// <c>Typed</c> is active while the 14 are typed at the workbook's scope, since Excel makes some of those the active
	/// sheet's own (K0, 2026-12-01: with <c>Other</c> active, they took the place of its advanced filter's names).
	/// </summary>
	public static readonly string[] Sheets = ["Data", "A B", "Plain", "C D", "Other", "Typed"];

	/// <summary><c>xlCalculationManual</c>.</summary>
	private const int CalculationManual = -4135;

	/// <summary><c>msoAutomationSecurityForceDisable</c>: no macro runs.</summary>
	private const int MacrosDisabled = 3;

	/// <summary><c>xlRepairFile</c>, for a workbook Excel opens only by repairing it.</summary>
	private const int RepairFile = 1;

	/// <summary><c>xlFilterCopy</c>: an advanced filter that copies its rows.</summary>
	private const int FilterCopy = 2;

	/// <summary><c>xlSum</c>, for <c>Consolidate</c>.</summary>
	private const int Sum = -4157;

	/// <summary>The <c>.xls</c> scope (a 1-based <c>BoundSheet8</c>) of the patched codes: <c>C D</c>.</summary>
	private const int CodesScope = 4;

	/// <summary>The <c>.xls</c> scope of the flagged long <c>Print_Area</c>: <c>A B</c>, which no other <c>Print_Area</c> is.</summary>
	private const int LongScope = 2;

	/// <summary>The <c>.xlsb</c> scope (a 0-based sheet) of the patched texts: <c>C D</c>.</summary>
	private const uint TextsScope = 3;

	/// <summary>The names relative to B2, made in R1C1: each name and what it refers to.</summary>
	private static readonly (string Name, string RefersToR1C1)[] RelativeNames =
	[
		("Rel_UpLeft", "=Data!R[-1]C[-1]"), ("Rel_Left", "=Data!RC[-1]"), ("Rel_Up", "=Data!R[-1]C"), ("Rel_Column", "=Data!C[-1]"), ("Rel_Row", "=Data!R[-1]"),
		("Rel_DownRight", "=Data!R[1]C[1]"),
	];

	/// <summary>
	/// The names of ranges of sheets whose last, first, both or neither sheet's name needs quotes, each name and what it
	/// refers to, typed as Excel's grammar has a range of sheets: quoted whole. (K0, 2026-12-01: <c>Data:'A B'!$A$1</c>, each
	/// sheet quoted by itself, is no range of sheets to Excel, but the range operator between an undefined name
	/// <c>Data</c> and <c>'A B'!$A$1</c>, which leaves undefined names that Excel's own <c>.xlsb</c> can't hold.)
	/// </summary>
	private static readonly (string Name, string RefersTo)[] SheetRangeNames =
	[
		("Sheets_Last", "='Data:A B'!$A$1"), ("Sheets_First", "='A B:Plain'!$A$1"), ("Sheets_Both", "='A B:C D'!$A$1"), ("Sheets_Neither", "=Data:Plain!$A$1"),
	];

	/// <summary>The formulas on <c>Data</c>, in G from row 1, each labelled in F.</summary>
	private static readonly (string Label, string Formula)[] Formulas =
	[
		("own Print_Area", "=ROWS(Print_Area)"), ("Auto_Open", "=ROWS(Auto_Open)"), ("another sheet's Print_Area", "=ROWS(Plain!Print_Area)"),
		("another sheet's own name", "=SUM(Other!Local)"), ("another sheet's Criteria", "=ROWS(Other!Criteria)"), ("last needs quotes", "=SUM('Data:A B'!A1)"),
		("first needs quotes", "=SUM('A B:Plain'!A1)"), ("both need quotes", "=SUM('A B:C D'!A1)"), ("neither needs quotes", "=SUM(Data:Plain!A1)"),
		("a name of sheets", "=SUM(Sheets_Both)"),
	];

	/// <summary>
	/// Writes the probes, their answers and exports into a scratch folder laid out as the corpus, then checks the folder's
	/// privacy, probe B's plaintext checked already.
	/// </summary>
	/// <param name="files">The corpus folder, whose <c>encrypted/poi-cryptoapi.xls</c> is exported; nothing is written there.</param>
	/// <param name="output">The scratch folder: new or empty, outside the corpus.</param>
	/// <param name="python">The folder of <c>encrypted.py</c> and <c>requirements.txt</c>, for msoffcrypto-tool.</param>
	/// <param name="only">
	/// <c>a</c> for probe A and its copies alone, <c>b</c> for probe B, <c>poi</c> for the export alone; <see langword="null"/> for all.
	/// </param>
	/// <exception cref="ArgumentException">The folder or the part isn't one this takes.</exception>
	/// <exception cref="InvalidOperationException">A check fails: the plan's K1 then stops for the user.</exception>
	public static void Write(string files, string output, string python, string? only)
	{
		if (only is not (null or "a" or "b" or "poi"))
		{
			throw new ArgumentException($"--only takes a, b or poi, not {only}.", nameof(only));
		}

		var corpus = Path.GetFullPath(files).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
		var folder = Path.GetFullPath(output);
		if ((folder + Path.DirectorySeparatorChar).StartsWith(corpus, StringComparison.OrdinalIgnoreCase) || (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()))
		{
			throw new ArgumentException($"--out must be a new or empty folder outside the corpus, not {folder}.", nameof(output));
		}

		Directory.CreateDirectory(folder);
		var probeA = only is null or "a";
		var probeB = only is null or "b";
		// Excel's save of probe B as it was, and its plaintexts, which hold the user's name, are made and kept in a scratch
		// folder of their own, Excel's save staged inside it too, and deleted with it whatever happens (B1 of K1's review).
		using var scratch = new ScratchFolder();
		try
		{
			var unedited = scratch.PathOf(Path.GetFileName(ModifyProbe));
			if (probeA || probeB)
			{
				ExcelProducer.Run(excel =>
				{
					Console.WriteLine($"  {ExcelBinary.Describe(excel)}");

					// Office's user name as Excel gives it, which Run added: the privacy check looks for it from here on, and
					// nothing is saved without one.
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
						if (probeA)
						{
							SaveNamesProbe(excel, folder);
							PatchCopies(folder);
							SaveAsXlsx(excel, Local(folder, CodesCopy + ".xls"), Local(folder, CodesCopy + ".xlsx"));
							SaveAsXlsx(excel, Local(folder, TextsCopy + ".xlsb"), Local(folder, TextsCopy + ".xlsx"));
						}

						if (probeB)
						{
							ExcelEncrypted.SaveCell(excel, unedited, ExcelBinary.Xls, Encrypted.Password, null, Encrypted.ModifyPassword, scratch.Staging);
						}
					}
					finally
					{
						holder.Close(false);
					}
				});
			}

			var checkedPlaintexts = new List<(string File, string Sha256)>();
			if (probeB)
			{
				checkedPlaintexts.Add((ModifyProbe, Scrub(unedited, Local(folder, ModifyProbe), python, scratch)));
			}

			if (probeA || probeB)
			{
				ExcelOracle.Write(folder, AnswerSet.Formats, Path.Combine(folder, "excel-oracle"));
			}

			var exports = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)
				.Select(p => Path.GetRelativePath(folder, p).Replace(Path.DirectorySeparatorChar, '/'))
				.Where(p => CorpusSets.IsFormatsWorkbook(p) && Encrypted.Find(p) is not { MayPrompt: true })
				.OrderBy(p => p, StringComparer.Ordinal)
				.Select(p => (Name: p, Path: Local(folder, p)))
				.ToList();
			if (only is null or "poi")
			{
				exports.Add((PoiCryptoApi, Local(files, PoiCryptoApi)));
			}

			ExcelExports.Write(exports, Path.Combine(folder, "excel-csv"));
			Privacy.Check(folder, checkedPlaintexts);
			foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal))
			{
				Console.WriteLine($"  {Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/')}: {new FileInfo(file).Length:N0} bytes");
			}
		}
		finally
		{
			// A save that failed before its copy is deleted from its staging folder; the scratch folder goes with the using.
			ExcelProducer.DiscardPending();
		}
	}

	/// <summary>A corpus path's file in a folder, its <c>/</c> made the system's separator.</summary>
	/// <param name="folder">The folder.</param>
	/// <param name="file">The file, relative to it, with <c>/</c> between folders.</param>
	/// <returns>The path.</returns>
	private static string Local(string folder, string file) => Path.Combine(folder, file.Replace('/', Path.DirectorySeparatorChar));

	/// <summary>Builds probe A in a new workbook and saves it as <c>.xlsx</c>, <c>.xlsb</c> and <c>.xls</c>, in that order.</summary>
	/// <param name="excel">Excel.</param>
	/// <param name="folder">The scratch folder.</param>
	private static void SaveNamesProbe(dynamic excel, string folder)
	{
		Directory.CreateDirectory(Local(folder, "excel"));
		var workbook = excel.Workbooks.Add();
		try
		{
			BuildNames(excel, workbook);
			ExcelBinary.SaveAs(workbook, Local(folder, NamesProbe + ".xlsx"), ExcelBinary.Xlsx, null);
			ExcelBinary.SaveAs(workbook, Local(folder, NamesProbe + ".xlsb"), ExcelBinary.Xlsb, null);
			ExcelBinary.SaveAs(workbook, Local(folder, NamesProbe + ".xls"), ExcelBinary.Xls, null);
		}
		finally
		{
			workbook.Close(false);
		}

		ExcelProducer.CopyPending();
	}

	/// <summary>
	/// Probe A: the sheets of <see cref="Sheets"/>, <c>Data</c>'s list in A1:D10 under a print area, print titles and a
	/// filter, <c>Other</c>'s list under an advanced filter that copies to G1 and a consolidation into A10, the 14 built-in
	/// names typed at the workbook's scope (with <c>Typed</c> active) and as <c>Plain</c>'s own, <see cref="SourceName"/>, <c>Other</c>'s own
	/// <c>Local</c>, the names of ranges of sheets, the relative names made from B2, and <see cref="Formulas"/>. Then Excel
	/// calculates, and the names it holds are listed, with <c>Data</c>'s A1 active.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="workbook">The workbook, with one sheet.</param>
	private static void BuildNames(dynamic excel, dynamic workbook)
	{
		var data = workbook.Worksheets[1];
		data.Name = Sheets[0];
		var previous = data;
		foreach (var name in Sheets.Skip(1))
		{
			var added = workbook.Worksheets.Add(After: previous);
			added.Name = name;
			previous = added;
		}

		var list = new object[10, 4];
		list[0, 0] = "Item";
		list[0, 1] = "Qty";
		list[0, 2] = "Price";
		list[0, 3] = "Region";
		for (var row = 1; row < 10; row++)
		{
			list[row, 0] = ((char)('a' + row - 1)).ToString();
			list[row, 1] = (double)row;
			list[row, 2] = row * 1.5;
			list[row, 3] = row % 2 == 0 ? "North" : "South";
		}

		data.Range["A1:D10"].Value2 = list;
		foreach (var name in Sheets.Skip(1))
		{
			workbook.Worksheets[name].Range["A1:B2"].Value2 = new object[,] { { 1.0, 2.0 }, { 3.0, 4.0 } };
		}

		var other = workbook.Worksheets["Other"];
		other.Range["A1:C6"].Value2 = new object[,] { { "Item", "Qty", "Price" }, { "a", 1.0, 1.5 }, { "b", 2.0, 3.0 }, { "c", 3.0, 4.5 }, { "d", 4.0, 6.0 }, { "e", 5.0, 7.5 } };
		other.Range["E1:E2"].Value2 = new object[,] { { "Qty" }, { ">2" } };

		// The features' names.
		Attempt("Data's PageSetup.PrintArea", () => data.PageSetup.PrintArea = "$A$1:$D$10");
		Attempt("Data's PageSetup.PrintTitleRows", () => data.PageSetup.PrintTitleRows = "$1:$1");
		Attempt("Data's PageSetup.PrintTitleColumns", () => data.PageSetup.PrintTitleColumns = "$A:$A");
		Attempt("Data's AutoFilter", () => data.Range["A1:D10"].AutoFilter(Field: 2, Criteria1: ">0"));
		Attempt("Other's AdvancedFilter, copying to G1", () => other.Range["A1:C6"].AdvancedFilter(Action: FilterCopy, CriteriaRange: other.Range["E1:E2"], CopyToRange: other.Range["G1"], Unique: false));
		Attempt("Other's Consolidate into A10", () => other.Range["A10"].Consolidate(Sources: new object[] { "Data!R2C2:R10C3" }, Function: Sum, TopRow: false, LeftColumn: false, CreateLinks: false));

		// The 14 typed, at the workbook's scope with Typed active and as Plain's own, over a range no feature names.
		var plain = workbook.Worksheets["Plain"];
		workbook.Worksheets["Typed"].Activate();
		foreach (var text in BuiltInNameCopies.Texts)
		{
			Attempt($"Names.Add {text}", () => workbook.Names.Add(Name: text, RefersTo: "=Plain!$A$1:$B$2"));
			Attempt($"Names.Add Plain!{text}", () => plain.Names.Add(Name: text, RefersTo: "=Plain!$A$1:$B$2"));
		}

		Attempt($"Names.Add {SourceName}", () => workbook.Names.Add(Name: SourceName, RefersTo: "=Data!$A$1:$B$2"));
		Attempt("Names.Add Other!Local", () => other.Names.Add(Name: "Local", RefersTo: "=Other!$A$1"));
		foreach (var (name, refersTo) in SheetRangeNames)
		{
			Attempt($"Names.Add {name} {refersTo}", () => workbook.Names.Add(Name: name, RefersTo: refersTo));
		}

		// Relative names, made from B2.
		data.Activate();
		data.Range["B2"].Select();
		foreach (var (name, refersTo) in RelativeNames)
		{
			Attempt($"Names.Add {name} {refersTo} from B2", () => workbook.Names.Add(Name: name, RefersToR1C1: refersTo));
		}

		for (var i = 0; i < Formulas.Length; i++)
		{
			var (label, formula) = Formulas[i];
			var row = i + 1;
			data.Cells[row, 6].Value2 = label;
			Attempt($"Data!G{row} {formula}", () => data.Cells[row, 7].Formula = formula);
		}

		excel.Calculate();
		foreach (var name in workbook.Names)
		{
			Console.WriteLine($"  Excel holds {(string)name.Name} {(string)name.RefersTo}{((bool)name.Visible ? "" : " (hidden)")}");
		}

		data.Activate();
		data.Range["A1"].Select();
	}

	/// <summary>
	/// Makes the patched copies from probe A's saves (<see cref="BuiltInNameCopies"/>): the <c>.xls</c>'s stream with the
	/// codes 0 to 14 and the flagged long <c>Flagged_Name</c> as <c>C D</c>'s own and <c>Print_Area</c> as <c>A B</c>'s,
	/// in a copy of the compound file that Windows' <c>StgCreateStorageEx</c> makes, as <c>hidden-norow.xls</c> is; the
	/// <c>.xlsb</c>'s workbook part with the 14 texts flagged as <c>C D</c>'s own, the package's other entries copied.
	/// </summary>
	/// <param name="folder">The scratch folder.</param>
	/// <exception cref="InvalidOperationException">Probe A's <c>.xls</c> has no <c>Workbook</c> stream, or a patch fails.</exception>
	private static void PatchCopies(string folder)
	{
		var xls = Local(folder, NamesProbe + ".xls");
		var stream = Storage.ReadStream(xls, "Workbook") ?? throw new InvalidOperationException($"{xls} has no Workbook stream.");
		var codes = Enumerable.Range(0, 15).Select(c => (((char)c).ToString(), CodesScope)).Concat([("Flagged_Name", CodesScope), ("Print_Area", LongScope)]).ToList();
		Storage.CopyReplacing(xls, Local(folder, CodesCopy + ".xls"), 512, "Workbook", BuiltInNameCopies.PatchXls(stream, SourceName, codes));
		Console.WriteLine($"  {CodesCopy}.xls: {NamesProbe}.xls with {codes.Count} built-in Lbls of {SourceName}'s formula: codes 0 to 14 and Flagged_Name as C D's own, Print_Area as A B's");

		var xlsb = Local(folder, NamesProbe + ".xlsb");
		var texts = BuiltInNameCopies.Texts.Select(t => (t, TextsScope)).ToList();
		File.WriteAllBytes(Local(folder, TextsCopy + ".xlsb"), BuiltInNameCopies.PatchPackage(File.ReadAllBytes(xlsb), part => BuiltInNameCopies.PatchXlsb(part, SourceName, texts)));
		Console.WriteLine($"  {TextsCopy}.xlsb: {NamesProbe}.xlsb with {texts.Count} BrtNames flagged fBuiltin of {SourceName}'s formula, as C D's own");
	}

	/// <summary>
	/// Opens a patched copy read-only, by repairing it when Excel must, and saves it as <c>.xlsx</c>: Excel's reading of its
	/// names. A copy Excel can't open even so is said to be refused, and has no <c>.xlsx</c>.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="source">The copy.</param>
	/// <param name="target">Its <c>.xlsx</c>.</param>
	private static void SaveAsXlsx(dynamic excel, string source, string target)
	{
		var started = DateTime.Now.AddSeconds(-1);
		dynamic? workbook = null;
		try
		{
			workbook = excel.Workbooks.Open(Filename: source, UpdateLinks: 0, ReadOnly: true, AddToMru: false);
			Console.WriteLine($"  {Path.GetFileName(source)}: opened");
		}
		catch (COMException e)
		{
			Console.WriteLine($"  {Path.GetFileName(source)}: refused ({e.Message.Split('\n')[0].Trim()}); repairing");
			try
			{
				workbook = excel.Workbooks.Open(Filename: source, UpdateLinks: 0, ReadOnly: true, AddToMru: false, CorruptLoad: RepairFile);
				Console.WriteLine($"  {Path.GetFileName(source)}: repaired: {string.Join("; ", ExcelOracle.RepairRecords(started))}");
			}
			catch (COMException again)
			{
				Console.WriteLine($"  {Path.GetFileName(source)}: refused even by repairing it ({again.Message.Split('\n')[0].Trim()}): no .xlsx");

				return;
			}
		}

		try
		{
			ExcelBinary.SaveAs(workbook!, target, ExcelBinary.Xlsx, null);
		}
		finally
		{
			workbook!.Close(false);
		}

		ExcelProducer.CopyPending();
	}

	/// <summary>
	/// Replaces the user's name in probe B (recommendation 7), from Excel's save in the scratch folder to the file in the
	/// output, and deletes Excel's save: msoffcrypto-tool decrypts it, its records are printed, each <c>FileSharing</c>
	/// name is replaced through the RC4 difference (<see cref="FileSharingScrub"/>) in the <c>Workbook</c> stream's own
	/// sectors (<see cref="CompoundExtents"/>), and then the edited file must differ only in those bytes, read back through
	/// Windows' structured storage as written, decrypt to the new plaintext, and pass the privacy check, plaintext and all.
	/// </summary>
	/// <param name="unedited">Excel's save.</param>
	/// <param name="target">The edited file's place in the output.</param>
	/// <param name="python">The folder of <c>encrypted.py</c>.</param>
	/// <param name="scratch">The scratch folder, for the edited file until its checks pass, and the plaintexts.</param>
	/// <returns>The edited file's SHA-256, whose plaintext is checked.</returns>
	/// <exception cref="InvalidOperationException">A step or check fails: K1 stops for the user.</exception>
	private static string Scrub(string unedited, string target, string python, ScratchFolder scratch)
	{
		var venv = Program.Venv(python);
		var original = File.ReadAllBytes(unedited);
		var encrypted = CompoundExtents.Read(original, "Workbook");
		if (!encrypted.AsSpan().SequenceEqual(Storage.ReadStream(unedited, "Workbook")))
		{
			throw new InvalidOperationException($"{ModifyProbe}'s Workbook stream reads otherwise through its sectors than through Windows' structured storage.");
		}

		// The record dump (recommendation 10): BOF, WriteProtect, FilePass expected, RC4 CryptoAPI 4.2.
		var filePass = XlsStream.Records(encrypted).FirstOrDefault(r => r.Type == XlsStream.FilePass);
		Console.WriteLine($"  {ModifyProbe}: the globals begin {XlsStream.Describe(encrypted, 8)}");
		Console.WriteLine($"  {ModifyProbe}: its FilePass is {(filePass.Type == XlsStream.FilePass ? XlsStream.FilePassKind(encrypted.AsSpan(filePass.Body, filePass.Length).ToArray()) : "missing")}");
		var decrypted = Decrypt(venv, python, unedited, scratch.PathOf("unedited-plaintext.xls"));
		var (newEncrypted, newDecrypted, changed) = FileSharingScrub.Scrub(encrypted, decrypted);
		var names = FileSharingScrub.UserNames(decrypted);
		if (names.Count == 0)
		{
			throw new InvalidOperationException($"{ModifyProbe} has no user's name in a FileSharing record: Excel wrote no password to modify as the plan expects.");
		}

		Console.WriteLine($"  {ModifyProbe}: {names.Count} FileSharing name(s) replaced, {changed.Count} bytes; the unedited plaintext held what the privacy check looks for: {(Privacy.Find(decrypted) is null ? "no" : "yes")}");

		// Only the names' bytes may change in the file.
		var edited = CompoundExtents.Overwrite(original, "Workbook", newEncrypted);
		var places = new HashSet<int>(StreamPlaces(original, changed));
		var outside = Enumerable.Range(0, edited.Length).Where(i => edited[i] != original[i] && !places.Contains(i)).ToList();
		if (outside.Count > 0)
		{
			throw new InvalidOperationException($"The edit changed {outside.Count} bytes of {ModifyProbe} outside its FileSharing names, the first at {outside[0]}.");
		}

		// The edited file in the scratch folder until every check has passed (N2 of K1's review).
		var checking = scratch.PathOf("edited.xls");
		File.WriteAllBytes(checking, edited);
		File.Delete(unedited);
		if (!newEncrypted.AsSpan().SequenceEqual(Storage.ReadStream(checking, "Workbook")))
		{
			throw new InvalidOperationException($"The edited {ModifyProbe}'s Workbook stream reads otherwise through Windows' structured storage.");
		}

		// The edited file decrypts to the new plaintext, which holds nothing the check looks for.
		var plaintexts = Directory.CreateDirectory(scratch.PathOf("edited")).FullName;
		var again = Decrypt(venv, python, checking, Path.Combine(plaintexts, "edited-plaintext.xls"));
		if (!again.AsSpan().SequenceEqual(newDecrypted))
		{
			throw new InvalidOperationException($"msoffcrypto-tool decrypts the edited {ModifyProbe} to another stream than the edit's plaintext.");
		}

		Privacy.Check(plaintexts);
		Directory.CreateDirectory(Path.GetDirectoryName(target)!);
		File.Copy(checking, target);
		Console.WriteLine($"  {ModifyProbe}: edited, decrypted again, and its plaintext passes the privacy check; Excel's save deleted");

		return Downloads.Sha256(edited);
	}

	/// <summary>
	/// Decrypts an <c>.xls</c> with msoffcrypto-tool (<c>encrypted.py decrypt</c>, in the venv) and reads the plaintext's
	/// <c>Workbook</c> stream, its <c>FilePass</c> blanked as the tool writes it.
	/// </summary>
	/// <param name="venv">The venv's interpreter.</param>
	/// <param name="python">The folder of <c>encrypted.py</c>.</param>
	/// <param name="file">The file.</param>
	/// <param name="plaintext">Where the plaintext goes.</param>
	/// <returns>The decrypted stream.</returns>
	/// <exception cref="InvalidOperationException">msoffcrypto-tool doesn't decrypt it: K1 stops for the user (recommendation 7).</exception>
	private static byte[] Decrypt(string venv, string python, string file, string plaintext)
	{
		var line = Program.Output(venv, "-I", Path.Combine(python, "encrypted.py"), "decrypt", file, Encrypted.Password, plaintext).Trim();
		if (!line.StartsWith("ok ", StringComparison.Ordinal))
		{
			throw new InvalidOperationException($"msoffcrypto-tool doesn't decrypt {ModifyProbe}: {line}. K1 stops here for the user (the plan's recommendation 7).");
		}

		return CompoundExtents.Read(File.ReadAllBytes(plaintext), "Workbook");
	}

	/// <summary>The places in a compound file of a root stream's bytes at some offsets.</summary>
	/// <param name="file">The file's bytes.</param>
	/// <param name="offsets">The offsets in the <c>Workbook</c> stream.</param>
	/// <returns>Each one's place in the file.</returns>
	private static IEnumerable<int> StreamPlaces(byte[] file, IEnumerable<int> offsets)
	{
		var runs = CompoundExtents.Of(file, "Workbook");
		var starts = new List<int>();
		var at = 0;
		foreach (var (_, length) in runs)
		{
			starts.Add(at);
			at += length;
		}

		foreach (var offset in offsets)
		{
			var run = starts.FindLastIndex(s => s <= offset);

			yield return runs[run].Offset + offset - starts[run];
		}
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
}
