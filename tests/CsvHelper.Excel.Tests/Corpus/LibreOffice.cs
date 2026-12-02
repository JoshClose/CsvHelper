using System.Collections.Concurrent;
using System.Diagnostics;
using CsvHelper.Excel.Corpus;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// LibreOffice as an oracle: every corpus workbook, the plain <c>.xlsb</c> and <c>.xls</c> workbooks, and every workbook of
/// the written set as this runtime writes it, converted to CSV, a file per sheet, with its headless <c>--convert-to</c> in a
/// throwaway profile. A workbook with a sheet whose name can't be a file name (<c>Q&amp;A &lt;1&gt;</c>) is converted to
/// <c>.xlsx</c> instead, since LibreOffice stops exporting at that sheet. CI installs LibreOffice; elsewhere the tests are
/// skipped without it.
/// </summary>
internal static class LibreOffice
{
	/// <summary>
	/// The CSV filter's options: comma, double quote, UTF-8 (76), from line 1, cells as shown, each sheet to a file of its
	/// own (-1), named <c>{workbook}-{sheet}.csv</c>.
	/// </summary>
	private const string CsvFilter = "csv:Text - txt - csv (StarCalc):44,34,76,1,,0,false,true,true,false,false,-1";

	/// <summary>LibreOffice's Excel 2007 filter, for workbooks it can't export as CSV.</summary>
	private const string XlsxFilter = "xlsx:Calc MS Excel 2007 XML";

	/// <summary>
	/// A profile's settings that set LibreOffice's locale (<c>ooSetupSystemLocale</c>), which its number formats' separators,
	/// built-in formats and names follow, as the design's probes set it (<c>Csv\_bench\results\phase8\design\lo_probe.py</c>).
	/// </summary>
	private const string LocaleSettings =
		"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n" +
		"<oor:items xmlns:oor=\"http://openoffice.org/2001/registry\" xmlns:xs=\"http://www.w3.org/2001/XMLSchema\" xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">\n" +
		"<item oor:path=\"/org.openoffice.Setup/L10N\"><prop oor:name=\"ooSetupSystemLocale\" oor:op=\"fuse\"><value>{0}</value></prop></item>\n" +
		"<item oor:path=\"/org.openoffice.Office.Common/Misc\"><prop oor:name=\"FirstRun\" oor:op=\"fuse\"><value>false</value></prop></item>\n" +
		"</oor:items>\n";

	/// <summary>The folder of the corpus's converted sheets, made once for every test.</summary>
	private static readonly Lazy<string> Converted = new(() => Convert(CorpusFiles.Workbooks.Select(f => (Flat(f) + Path.GetExtension(f), File.ReadAllBytes(CorpusFiles.PathOf(f)))), CsvFilter));

	/// <summary>The written set's workbooks with every sheet's name a file name, converted to CSV.</summary>
	private static readonly Lazy<string> WrittenCsv = new(() => Convert(Written.Workbooks.Where(CanExport).Select(w => (w.Name, Writing.Written.Checked(Written.Write(w)))), CsvFilter));

	/// <summary>The written set's other workbooks, converted to <c>.xlsx</c>.</summary>
	private static readonly Lazy<string> WrittenXlsx = new(() => Convert(Written.Workbooks.Where(w => !CanExport(w)).Select(w => (w.Name, Writing.Written.Checked(Written.Write(w)))), XlsxFilter));

	/// <summary>Excel's filled copies of the written set's templates (<c>excel-written/filled/</c>), saved again by LibreOffice as <c>.xlsx</c>.</summary>
	private static readonly Lazy<string> FilledXlsx = new(() => Convert(
		Directory.EnumerateFiles(CorpusFiles.PathOf("excel-written/filled"), "*.xlsx").Select(p => (Path.GetFileName(p), File.ReadAllBytes(p))), XlsxFilter));

	/// <summary>Every workbook of the written set, converted to <c>.xlsx</c>, for what LibreOffice keeps of its look.</summary>
	private static readonly Lazy<string> WrittenLooks = new(() => Convert(Written.Workbooks.Select(w => (w.Name, Writing.Written.Checked(Written.Write(w)))), XlsxFilter));

	/// <summary>The display set's workbooks converted to CSV in a locale, by locale, each made once for every test.</summary>
	private static readonly ConcurrentDictionary<string, Lazy<string>> DisplayInLocale = new(StringComparer.Ordinal);

	/// <summary>
	/// The corpus's plain binary workbooks (<see cref="BinaryOracleTests.PlainBinaries"/>) converted to CSV in en-US, whose
	/// booleans read <c>TRUE</c> and <c>FALSE</c>, made once for every test.
	/// </summary>
	private static readonly Lazy<string> ConvertedBinaries = new(() => Convert(
		BinaryOracleTests.PlainBinaries.Select(f => (BinaryName(f), File.ReadAllBytes(CorpusFiles.PathOf(f)))), CsvFilter, "en-US"));

	/// <summary>LibreOffice's <c>soffice</c>: <c>CSVHELPER_SOFFICE</c>, or the default install's; <see langword="null"/> when there is none.</summary>
	public static string? Program { get; } = new[] { Environment.GetEnvironmentVariable("CSVHELPER_SOFFICE"), @"C:\Program Files\LibreOffice\program\soffice.exe" }
		.FirstOrDefault(p => !string.IsNullOrEmpty(p) && File.Exists(p));

	/// <summary>The records of a corpus sheet as LibreOffice exports them: one per row, from row 1, each field the cell's shown text.</summary>
	/// <param name="file">The workbook, relative to the corpus folder.</param>
	/// <param name="sheet">The sheet's name.</param>
	/// <returns>The records, or <see langword="null"/> when LibreOffice exported no such sheet.</returns>
	public static List<string[]>? Sheet(string file, string sheet) => Records(Path.Combine(Converted.Value, $"{Flat(file)}-{sheet}.csv"));

	/// <summary>
	/// The sheets of a corpus workbook that LibreOffice exported, each a CSV file of its own (Phase 10's step 17b). A file's
	/// name is the workbook's flat name, a hyphen and the sheet's, so a name is the workbook's whose flat name is the longest
	/// that leads it: <c>excel_typed-1904-Dates.csv</c> is <c>excel/typed-1904.xlsx</c>'s, not <c>excel/typed.xlsx</c>'s.
	/// </summary>
	/// <param name="file">The workbook, relative to the corpus folder.</param>
	/// <returns>The sheets' names.</returns>
	public static List<string> Sheets(string file)
	{
		var prefixes = CorpusFiles.Workbooks.Select(w => Flat(w) + "-").ToList();
		var prefix = Flat(file) + "-";

		return
		[
			.. Directory.EnumerateFiles(Converted.Value, "*.csv")
				.Select(p => Path.GetFileNameWithoutExtension(p)!)
				.Where(n => prefixes.Where(p => n.StartsWith(p, StringComparison.Ordinal)).OrderByDescending(p => p.Length).FirstOrDefault() == prefix)
				.Select(n => n.Substring(prefix.Length))
				.OrderBy(n => n, StringComparer.Ordinal),
		];
	}

	/// <summary>The records of a written workbook's sheet as LibreOffice exports them, as <see cref="Sheet"/> gives them.</summary>
	/// <param name="workbook">The workbook of the written set.</param>
	/// <param name="sheet">The sheet's name.</param>
	/// <returns>The records, or <see langword="null"/> when LibreOffice exported no such sheet.</returns>
	public static List<string[]>? WrittenSheet(WrittenWorkbook workbook, string sheet) =>
		Records(Path.Combine(WrittenCsv.Value, $"{Path.GetFileNameWithoutExtension(workbook.Name)}-{sheet}.csv"));

	/// <summary>A written workbook that LibreOffice can't export as CSV, as it saves it in <c>.xlsx</c>.</summary>
	/// <param name="workbook">The workbook of the written set.</param>
	/// <returns>The file LibreOffice saved.</returns>
	public static string WrittenAsXlsx(WrittenWorkbook workbook) => Path.Combine(WrittenXlsx.Value, workbook.Name);

	/// <summary>A written workbook as LibreOffice saves it in <c>.xlsx</c>, for what it keeps of its look.</summary>
	/// <param name="workbook">The workbook of the written set.</param>
	/// <returns>The file LibreOffice saved.</returns>
	public static string WrittenLook(WrittenWorkbook workbook) => Path.Combine(WrittenLooks.Value, workbook.Name);

	/// <summary>Excel's filled copy of a template of the written set, as LibreOffice saves it again in <c>.xlsx</c>.</summary>
	/// <param name="name">The workbook's name, such as <c>template.xlsx</c>.</param>
	/// <returns>The file LibreOffice saved.</returns>
	public static string FilledAsXlsx(string name) => Path.Combine(FilledXlsx.Value, name);

	/// <summary>Whether LibreOffice can export every sheet of a written workbook as a CSV file named after it.</summary>
	/// <param name="workbook">The workbook.</param>
	/// <returns>Whether every sheet's name can be a file name.</returns>
	public static bool CanExport(WrittenWorkbook workbook) => workbook.Sheets.SelectMany(s => s.Names).All(n => n.IndexOfAny(Path.GetInvalidFileNameChars()) < 0);

	/// <summary>
	/// The records of a display set's workbook as LibreOffice exports it in a locale, through a profile of its own whose
	/// locale is set (Phase 8's decision 17): one per row, from row 1, each field the cell's shown text.
	/// </summary>
	/// <param name="file">The workbook, in <c>Files/display</c>.</param>
	/// <param name="locale">The locale, such as <c>de-DE</c>.</param>
	/// <returns>The records, or <see langword="null"/> when LibreOffice exported no such sheet.</returns>
	public static List<string[]>? DisplaySheet(string file, string locale)
	{
		var folder = DisplayInLocale.GetOrAdd(locale, l => new Lazy<string>(() => Convert(
			Directory.EnumerateFiles(CorpusFiles.PathOf("display"), "*.xlsx").Select(p => (Path.GetFileName(p), File.ReadAllBytes(p))), CsvFilter, l))).Value;
		var name = Path.GetFileNameWithoutExtension(file);

		return Records(Path.Combine(folder, $"{name}-{name}.csv"));
	}

	/// <summary>The records of a plain binary workbook's sheet as LibreOffice exports it in en-US, as <see cref="Sheet"/> gives them.</summary>
	/// <param name="file">The workbook, an <c>.xlsb</c> or <c>.xls</c> relative to the corpus folder.</param>
	/// <param name="sheet">The sheet's name.</param>
	/// <returns>The records, or <see langword="null"/> when LibreOffice exported no such sheet.</returns>
	public static List<string[]>? BinarySheet(string file, string sheet) =>
		Records(Path.Combine(ConvertedBinaries.Value, $"{Path.GetFileNameWithoutExtension(BinaryName(file))}-{sheet}.csv"));

	/// <summary>
	/// The sheets of a plain binary workbook that LibreOffice exported, each a CSV file of its own: its worksheets, and its
	/// chart, dialog and macro sheets too.
	/// </summary>
	/// <param name="file">The workbook, an <c>.xlsb</c> or <c>.xls</c> relative to the corpus folder.</param>
	/// <returns>The sheets' names.</returns>
	public static List<string> BinarySheets(string file)
	{
		var prefix = Path.GetFileNameWithoutExtension(BinaryName(file)) + "-";

		return
		[
			.. Directory.EnumerateFiles(ConvertedBinaries.Value, "*.csv")
				.Select(Path.GetFileNameWithoutExtension)
				.Where(n => n!.StartsWith(prefix, StringComparison.Ordinal))
				.Select(n => n!.Substring(prefix.Length))
				.OrderBy(n => n, StringComparer.Ordinal),
		];
	}

	/// <summary>A CSV file's records, or <see langword="null"/> when there is no such file.</summary>
	/// <param name="path">The file.</param>
	/// <returns>The records.</returns>
	private static List<string[]>? Records(string path)
	{
		if (!File.Exists(path))
		{
			return null;
		}

		using var reader = CsvReader.FromFile(path, new CsvReaderOptions { HasHeader = false, SkipEmptyLines = false });
		var records = new List<string[]>();
		while (reader.Read())
		{
			records.Add([.. Enumerable.Range(0, reader.FieldCount).Select(reader.GetString)]);
		}

		return records;
	}

	/// <summary>A corpus file's name without folders, so that every workbook converts to a name of its own.</summary>
	/// <param name="file">The workbook, relative to the corpus folder.</param>
	/// <returns>The name, such as <c>excel_basic</c>.</returns>
	private static string Flat(string file) => Path.ChangeExtension(file, null).Replace('/', '_');

	/// <summary>
	/// A binary workbook's name without folders, its extension in it too, so that an <c>.xlsb</c> and an <c>.xls</c> of one
	/// content convert to names of their own.
	/// </summary>
	/// <param name="file">The workbook, relative to the corpus folder.</param>
	/// <returns>The name, such as <c>excel_messy_xlsb.xlsb</c>.</returns>
	private static string BinaryName(string file) => Flat(file) + "_" + Path.GetExtension(file).Substring(1) + Path.GetExtension(file);

	/// <summary>
	/// Converts workbooks in one run of LibreOffice, in a temporary folder of their own: the inputs and the profile are
	/// deleted when LibreOffice exits, and the converted files when the test process exits. A run that fails or passes 5
	/// minutes is stopped with its child processes and its folder deleted.
	/// </summary>
	/// <param name="workbooks">Each workbook's file name and bytes.</param>
	/// <param name="filter">The filter to convert with.</param>
	/// <param name="locale">The locale its profile sets, or <see langword="null"/> for the system's.</param>
	/// <returns>The folder of the converted files.</returns>
	/// <exception cref="TimeoutException">LibreOffice didn't convert the workbooks within 5 minutes.</exception>
	private static string Convert(IEnumerable<(string Name, byte[] Bytes)> workbooks, string filter, string? locale = null)
	{
		var folder = Path.Combine(Path.GetTempPath(), "CsvHelper.Excel.Tests.LibreOffice." + Guid.NewGuid().ToString("N"));
		var inputs = Directory.CreateDirectory(Path.Combine(folder, "in")).FullName;
		var output = Directory.CreateDirectory(Path.Combine(folder, "out")).FullName;
		AppDomain.CurrentDomain.ProcessExit += (_, _) => TryDelete(folder);
		foreach (var (name, bytes) in workbooks)
		{
			File.WriteAllBytes(Path.Combine(inputs, name), bytes);
		}

		if (locale is not null)
		{
			var user = Directory.CreateDirectory(Path.Combine(folder, "profile", "user")).FullName;
			File.WriteAllText(Path.Combine(user, "registrymodifications.xcu"), string.Format(System.Globalization.CultureInfo.InvariantCulture, LocaleSettings, locale));
		}

		if (!Directory.EnumerateFiles(inputs).Any())
		{
			return output;
		}

		// Arguments as one string, which net48 needs; none of them holds a quote.
		var arguments = new[] { "--headless", "--norestore", "-env:UserInstallation=" + new Uri(Path.Combine(folder, "profile")).AbsoluteUri, "--convert-to", filter, "--outdir", output }
			.Concat(Directory.EnumerateFiles(inputs));
		var info = new ProcessStartInfo(Program!, string.Join(" ", arguments.Select(a => '"' + a + '"')))
		{
			UseShellExecute = false,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
		};

		using var process = Process.Start(info)!;
		var stdout = process.StandardOutput.ReadToEndAsync();
		var stderr = process.StandardError.ReadToEndAsync();
		if (!process.WaitForExit(300_000))
		{
			Stop(process);
			TryDelete(folder);

			throw new TimeoutException("LibreOffice didn't convert the workbooks within 5 minutes.");
		}

		TryDelete(inputs);
		TryDelete(Path.Combine(folder, "profile"));
		if (process.ExitCode != 0)
		{
			TryDelete(folder);
		}

		Assert.True(process.ExitCode == 0, $"LibreOffice exited with {process.ExitCode}: {stdout.Result}{stderr.Result}");

		return output;
	}

	/// <summary>
	/// Stops a LibreOffice run and the processes it started (<c>soffice.exe</c> starts <c>soffice.bin</c>): through
	/// <c>Kill(true)</c> on .NET, and Windows' <c>taskkill /T</c> on .NET Framework, whose <c>Kill</c> stops one process.
	/// </summary>
	/// <param name="process">The run.</param>
	private static void Stop(Process process)
	{
		try
		{
#if NET
			process.Kill(entireProcessTree: true);
#else
			using var kill = Process.Start(new ProcessStartInfo("taskkill", $"/PID {process.Id} /T /F") { UseShellExecute = false, CreateNoWindow = true })!;
			kill.WaitForExit(30_000);
#endif
			process.WaitForExit(30_000);
		}
		catch (InvalidOperationException)
		{
			// It exited meanwhile.
		}
	}

	/// <summary>Deletes a folder of a conversion and what it holds, if it can: a file LibreOffice still holds is left for the test process's exit.</summary>
	/// <param name="folder">The folder.</param>
	private static void TryDelete(string folder)
	{
		try
		{
			Directory.Delete(folder, true);
		}
		catch (DirectoryNotFoundException)
		{
			// Deleted already.
		}
		catch (IOException)
		{
			// A file is held; the test process's exit tries again.
		}
		catch (UnauthorizedAccessException)
		{
			// A file is held; the test process's exit tries again.
		}
	}
}

/// <summary>A theory that runs only where LibreOffice is installed (<see cref="LibreOffice.Program"/>).</summary>
public sealed class LibreOfficeTheoryAttribute : TheoryAttribute
{
	/// <summary>Creates the attribute, skipping the theory when LibreOffice is missing.</summary>
	public LibreOfficeTheoryAttribute()
	{
		if (LibreOffice.Program is null)
		{
			Skip = "LibreOffice is not installed (set CSVHELPER_SOFFICE to its soffice.exe).";
		}
	}
}
