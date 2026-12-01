using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using Microsoft.Win32;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Writes the corpus of <c>tests/CsvHelper.Excel.Tests/Files</c>. Each command writes one producer's files and leaves the
/// others' alone; <c>all</c> writes every one, each after the files it reads: Excel's first, since the other producers
/// convert, encrypt or copy Excel's workbooks, and the oracles last.
/// </summary>
internal static class Program
{
	/// <summary>The usage text.</summary>
	private const string Usage =
		"""
		Usage: CsvHelper.Excel.Corpus <command> [--files <folder>] [--csv <PackageAssets.csv>] [--java <java.exe or JDK>]
		       CsvHelper.Excel.Corpus oracle [--set <all|corpus|formats>] [--out <folder>] [--files <folder>]
		       CsvHelper.Excel.Corpus exports [--set <all|corpus|formats|written>] [--out <folder>] [--files <folder>]
		       CsvHelper.Excel.Corpus excel-probes --out <folder> [--only <a|b|poi>] [--files <folder>]
		       CsvHelper.Excel.Corpus excel-probes --session k2 --out <folder> [--only <part>] [--files <folder>]
		       CsvHelper.Excel.Corpus check [--company <text>] [--files <folder>]
		       CsvHelper.Excel.Corpus display [--set <all|binary>] [--files <folder>]
		       CsvHelper.Excel.Corpus written [--threads <n> | --parallel <n>] [--out <folder>] [--files <folder>]
		       CsvHelper.Excel.Corpus fuzzed <folder>
		       CsvHelper.Excel.Corpus fuzzed-text <folder>

		Commands:
		  excel          Excel through COM: excel/ (the basic workbook in each format, and .xlsb, encrypted and .xls; the
		                 typed workbook as .xlsx, in the 1904 date system, and as Strict Open XML; the messy workbook)
		  excel-binary   Excel through COM: excel/'s typed, typed-1904 and messy workbooks saved as .xlsb and .xls, and the
		                 probes (hidden, errors, fill, text and dialog) built and saved as .xlsx or .xlsm, .xlsb and .xls,
		                 and hidden-norow.xls, hidden.xls without two Row records
		  excel-encrypted
		                 Excel through COM: encrypted/excel.xlsb and excel.xls, excel/basic.xlsx saved with a password, and
		                 excel/basic.xls, their plain twin; excel-velvet.xls (Excel's default password); excel-unicode and
		                 excel-long, .xlsx and .xls
		  excel-probes   Excel through COM, into the --out folder only, laid out as the corpus (Phase 10's session K1):
		                 excel/builtin-names.xlsx, .xlsb and .xls (built-in names made by Excel's features and Names.Add);
		                 excel/builtin-codes.xls and builtin-texts.xlsb (its saves with every built-in code and text added
		                 by the tool) and Excel's .xlsx saves of them; encrypted/excel-modify.xls (a password to open and
		                 one to modify), the user's name in its FileSharing record replaced; Excel's answers about them and
		                 exports of them, and the export of encrypted/poi-cryptoapi.xls. --only a, b or poi makes one part.
		                 It never reruns excel, excel-binary or excel-encrypted; the files are copied into the corpus by
		                 hand, and decrypted, compound and check run after. --session k2 makes Phase 10's session K2 instead,
		                 into --out's corpus folder, its sources and reports into its session folder: the NOW() smoke run and
		                 the macro check (--only now, macro); excel/catalog.xlsx, .xlsb and .xls, Excel's saves of the tool's
		                 workbook of every function, checked (catalog); excel/fidelity.xlsx, .xlsb and .xls and their copies
		                 with numbers of 17 digits, excel/digits-xlsb and digits-xls (fidelity); probe A's copies with the names
		                 no file shows, excel/builtin-codes-more and builtin-texts-more (names); excel/guide.xls and the guide
		                 probes' patched copies (guide); and Excel's answers about them and exports of them
		  packageassets  Excel: excel/packageassets-1695.xlsx from NCsvPerf's PackageAssets.csv, every column as text
		  orders         Excel: excel/orders-1000.xlsx, the typed benchmark's first 1,000 orders entered with their types
		  report         Excel: excel/packageassets-report-250.xlsx, NCsvPerf's first 250 lines laid out as the report
		                 benchmark's report
		  libreoffice    LibreOffice: libreoffice/, converted from excel/basic.xlsx, typed.xlsx and messy.xlsx
		  libreoffice-xls
		                 LibreOffice: libreoffice/basic.xls, typed.xls and messy.xls, converted from excel/'s, and
		                 encrypted/libreoffice.xlsx, libreoffice.xls and libreoffice-chart.xls, saved with a password through
		                 UNO by python/libreoffice.py, which LibreOffice's own Python runs
		  python         openpyxl, XlsxWriter and pandas, in a venv outside the repository: openpyxl/, xlsxwriter/, pandas/
		  msoffcrypto    msoffcrypto-tool, in the venv: encrypted/msoffcrypto.xlsx and velvetsweatshop.xlsx, excel/basic.xlsx
		                 encrypted
		  poi            Apache POI's XSSF and SXSSF, run by a JDK outside the repository: poi/
		  poi-xls        Apache POI: poi/hssf.xls, typed.xls and messy.xls (HSSF), poi/tiny.xlsx, and encrypted/poi-*, POI's
		                 encryption of excel/basic.xlsx, poi/tiny.xlsx and poi/hssf.xls
		  windows        Windows' structured storage: encrypted/windows-v3.xlsx and windows-v4.xlsx, copies of
		                 excel/encrypted.xlsx, and windows/legacy-v4.xls, of excel/legacy.xls, in Windows' layout
		  dotnet         ClosedXML, the Open XML SDK, EPPlus, MiniExcel, SpreadCheetah and LargeXlsx
		  downloads      Other projects' test files that downloads.txt pins: google/, excel-mac/,
		                 encrypted/xor-encryption-abc.xls
		  compound       olefile, in the venv: compound.json, the entries, sizes and streams' SHA-256 of every compound file
		  decrypted      POI and msoffcrypto-tool: excel-encrypted.json, each encrypted workbook's password, twin and
		                 plaintexts' SHA-256, after the privacy check of every plaintext, which every command's check then
		                 requires of each encrypted file
		  formats        Excel through COM: excel-formats.json, which number formats Excel takes for dates
		  oracle         Excel through COM: excel-oracle/, what every corpus workbook's cells hold as Excel reads them, and
		                 whether Excel opens each encrypted one with its password, a wrong one and none; --set corpus or
		                 --set formats answers one set again (formats: every .xlsb and .xls, the encrypted workbooks and the
		                 probes' twins) and keeps the other's, and --out answers into another folder than excel-oracle/
		  written        Excel through COM: excel-written/, what Excel reads in each workbook CsvHelper.Excel writes
		                 (Written.cs), with each workbook's SHA-256; --threads writes each workbook at that
		                 CompressionThreads and --parallel with the parallel write methods at that degree (Phase 9's window
		                 X2: their answers must be the serial write's), and --out answers into another folder than
		                 excel-written/
		  display        Python and Excel through COM: display/, the workbooks of Phase 8's probes of number formats
		                 (python/display.py), and excel-display.json, the text Excel shows in each case and its CSV export's;
		                 then each saved as .xlsb and .xls, and excel-display-binary.json, where Excel's text of a case in
		                 them differs; --set binary makes only the binary copies and their answers again
		  exports        Excel through COM: excel-csv/, Excel's own CSV UTF-8 export of every worksheet of the corpus workbooks
		                 the oracle answers about, and of the written set; --set corpus, --set formats or --set written makes
		                 one set's again (excel-csv/excel-written/ is the written set's) and keeps the others', and --out
		                 exports into another folder than excel-csv/
		  fuzzed         Excel through COM: opens each workbook the writer's fuzzers saved in a folder (their
		                 CSVHELPER_EXCEL_FUZZ_SAVE), and reports which Excel repairs or refuses, and the numbers it shows
		                 as ########, to standard output and the folder's fuzzed.txt; nothing is committed
		  fuzzed-text    Excel through COM: compares the text Excel shows in each cell of the workbooks the code fuzzer
		                 saved in a folder with the text CsvHelper.Excel reads under Text = Formatted (Phase 8), and reports
		                 each difference to standard output and the folder's fuzzed-text.txt; nothing is committed
		  spec           The basic workbook's content as JSON, to standard output (the typed and messy workbooks' go to
		                 the Python and Java producers through temporary files)
		  check          Only the check, which every command ends with, that no file holds personal information;
		                 --company adds a text it looks for as it does for Office's company, for the tool's own checks
		  all            Every command, in order

		--files defaults to the repository's tests/CsvHelper.Excel.Tests/Files, and --csv to its copy of NCsvPerf's file in
		bench/CsvHelper.Benchmarks/Data.
		--java defaults to the newest jdk-* folder in %LOCALAPPDATA%\CsvHelper.Excel.Corpus, where the venv and POI's jars
		are kept too.
		""";

	/// <summary>
	/// Runs a command, its output and errors with the user's profile folder written <c>%USERPROFILE%</c>
	/// (<see cref="ProfileMaskingWriter"/>), a failure's too, so that a log names no Windows user (R6 of K1's review).
	/// </summary>
	/// <param name="args">The command and its options.</param>
	/// <returns>0 when it succeeds, 1 when it fails.</returns>
	private static int Main(string[] args)
	{
		var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		var output = new ProfileMaskingWriter(Console.Out, profile);
		var error = new ProfileMaskingWriter(Console.Error, profile);
		Console.SetOut(TextWriter.Synchronized(output));
		Console.SetError(TextWriter.Synchronized(error));
		try
		{
			return Execute(args);
		}
		catch (Exception e)
		{
			Console.Error.WriteLine("Unhandled exception. " + e);

			return 1;
		}
		finally
		{
			Console.Out.Flush();
			Console.Error.Flush();
		}
	}

	/// <summary>Runs a command.</summary>
	/// <param name="args">The command and its options.</param>
	/// <returns>0 when it succeeds.</returns>
	private static int Execute(string[] args)
	{
		if (!OperatingSystem.IsWindows())
		{
			Console.Error.WriteLine("The corpus is written on Windows: Excel runs through COM.");

			return 1;
		}

		var command = args.FirstOrDefault() ?? "";
		if (command is "fuzzed" or "fuzzed-text")
		{
			// Not the corpus: the fuzzers' workbooks, in a folder of their own, which the privacy check isn't for.
			if (args.Length != 2 || !Directory.Exists(args[1]))
			{
				Console.Error.WriteLine(Usage);

				return 1;
			}

			return command == "fuzzed" ? ExcelFuzzed.Open(args[1]) : ExcelFuzzedText.Judge(args[1]);
		}

		var root = FindRepository();
		var files = Option(args, "--files") ?? Path.Combine(root, "tests", "CsvHelper.Excel.Tests", "Files");
		var csv = Option(args, "--csv") ?? Path.Combine(root, "bench", "CsvHelper.Benchmarks", "Data", "PackageAssets.csv");
		var python = Path.Combine(root, "tools", "CsvHelper.Excel.Corpus", "python");
		var java = Path.Combine(root, "tools", "CsvHelper.Excel.Corpus", "java");
		var jdk = Option(args, "--java");
		var downloads = Path.Combine(root, "tools", "CsvHelper.Excel.Corpus", "downloads.txt");
		switch (command)
		{
			case "excel":
				ExcelProducer.Write(files);

				break;
			case "excel-binary":
				ExcelBinary.Write(files);

				break;
			case "excel-encrypted":
				ExcelEncrypted.Write(files);

				break;
			case "packageassets":
				ExcelProducer.WritePackageAssets(files, csv);

				break;
			case "orders":
				ExcelProducer.WriteOrders(files);

				break;
			case "report":
				ExcelProducer.WriteReport(files, csv);

				break;
			case "libreoffice":
				LibreOffice(files);

				break;
			case "libreoffice-xls":
				LibreOfficeXls(files, python);

				break;
			case "python":
				Python(files, python);

				break;
			case "msoffcrypto":
				Msoffcrypto(files, python);

				break;
			case "poi":
				PoiProducer.Write(files, java, jdk);

				break;
			case "poi-xls":
				PoiProducer.WriteXls(files, java, jdk);

				break;
			case "windows":
				Windows(files);

				break;
			case "dotnet":
				DotNetProducers.Write(files);

				break;
			case "downloads":
				Downloads.Write(files, downloads);

				break;
			case "compound":
				Compound(files, python);

				break;
			case "decrypted":
				Decrypted.Write(files, python, java, jdk);

				break;
			case "formats":
				ExcelFormats.Write(files);

				break;
			case "oracle":
				if (Set(args) is not ({ } oracleSet and not AnswerSet.Written))
				{
					Console.Error.WriteLine(Usage);

					return 1;
				}

				ExcelOracle.Write(files, oracleSet, Option(args, "--out"));

				break;
			case "written":
				ExcelWritten.Write(files, Option(args, "--out"), Count(args, "--threads"), Count(args, "--parallel"));

				break;
			case "display":
				if (Option(args, "--set") is not (null or "all" or "binary"))
				{
					Console.Error.WriteLine(Usage);

					return 1;
				}

				ExcelDisplay.Write(files, python, Option(args, "--set") == "binary");

				break;
			case "exports":
				if (Set(args) is not { } exportSet)
				{
					Console.Error.WriteLine(Usage);

					return 1;
				}

				ExcelExports.Write(files, exportSet, Option(args, "--out"));

				break;
			case "excel-probes":
				if (Option(args, "--out") is not { } probesOutput)
				{
					Console.Error.WriteLine(Usage);

					return 1;
				}

				switch (Option(args, "--session"))
				{
					case null or "k1":
						ExcelProbes.Write(files, probesOutput, python, Option(args, "--only"));

						break;
					case "k2":
						ExcelProbesK2.Write(files, probesOutput, java, Option(args, "--only"));

						break;
					default:
						Console.Error.WriteLine(Usage);

						return 1;
				}

				break;
			case "spec":
				Console.WriteLine(Basic.ToJson());

				break;
			case "check":
				if (Option(args, "--company") is { } company)
				{
					Privacy.AddOfficeCompany(company);
				}

				break;
			case "all":
				ExcelProducer.Write(files);
				ExcelProducer.WritePackageAssets(files, csv);
				ExcelProducer.WriteOrders(files);
				ExcelProducer.WriteReport(files, csv);
				ExcelBinary.Write(files);
				ExcelEncrypted.Write(files);
				LibreOffice(files);
				LibreOfficeXls(files, python);
				Python(files, python);
				Msoffcrypto(files, python);
				PoiProducer.Write(files, java, jdk);
				PoiProducer.WriteXls(files, java, jdk);
				Windows(files);
				DotNetProducers.Write(files);
				Downloads.Write(files, downloads);
				Compound(files, python);
				Decrypted.Write(files, python, java, jdk);
				ExcelFormats.Write(files);
				ExcelOracle.Write(files);
				ExcelWritten.Write(files);
				ExcelDisplay.Write(files, python);
				ExcelExports.Write(files);

				break;
			default:
				Console.Error.WriteLine(Usage);

				return 1;
		}

		// Every file the corpus holds, after every command: they are committed to a public repository.
		if (command != "spec")
		{
			Privacy.Check(files);
			Console.WriteLine($"No personal information in the corpus ({Privacy.DescribeOfficeNames()}).");
		}

		return 0;
	}

	/// <summary>
	/// Converts Excel's basic workbook with LibreOffice's two Excel filters, and its typed and messy workbooks with the
	/// first, in a throwaway profile.
	/// </summary>
	/// <param name="files">The corpus folder.</param>
	[SupportedOSPlatform("windows")]
	private static void LibreOffice(string files)
	{
		var soffice = AppPath("soffice.exe") ?? @"C:\Program Files\LibreOffice\program\soffice.exe";
		var folder = Directory.CreateDirectory(Path.Combine(files, "libreoffice")).FullName;
		var conversions = new[]
		{
			("basic.xlsx", "Calc MS Excel 2007 XML", "basic.xlsx"),
			("basic.xlsx", "Calc Office Open XML", "basic-ooxml.xlsx"),
			("typed.xlsx", "Calc MS Excel 2007 XML", "typed.xlsx"),
			("messy.xlsx", "Calc MS Excel 2007 XML", "messy.xlsx"),
		};
		foreach (var (from, filter, name) in conversions)
		{
			var source = Path.Combine(files, "excel", from);
			var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "CsvHelper.Excel.Corpus." + Guid.NewGuid().ToString("N"))).FullName;
			try
			{
				var profile = new Uri(Path.Combine(temp, "profile")).AbsoluteUri;
				var output = Path.Combine(temp, "out");
				Run(soffice, "--headless", "--norestore", $"-env:UserInstallation={profile}", "--convert-to", $"xlsx:{filter}", "--outdir", output, source);
				var target = Path.Combine(folder, name);
				File.Copy(Path.Combine(output, from), target, true);
				Console.WriteLine($"  {target}");
			}
			finally
			{
				Directory.Delete(temp, true);
			}
		}
	}

	/// <summary>
	/// Writes the Python producers' files: a venv outside the repository with the exact versions of
	/// <c>requirements.txt</c>, and <c>corpus.py</c> run in isolated mode over the basic, typed and messy workbooks' JSON.
	/// </summary>
	/// <param name="files">The corpus folder.</param>
	/// <param name="scripts">The folder of <c>requirements.txt</c> and <c>corpus.py</c>.</param>
	[SupportedOSPlatform("windows")]
	private static void Python(string files, string scripts)
	{
		var python = Venv(scripts);
		WithSpecs((basic, typed, messy) => Run(python, "-I", Path.Combine(scripts, "corpus.py"), basic, typed, messy, files));
	}

	/// <summary>
	/// The Python producers' venv outside the repository, made when it's missing, with the exact versions of
	/// <c>requirements.txt</c> installed (pip needs no network once they are).
	/// </summary>
	/// <param name="scripts">The folder of <c>requirements.txt</c>.</param>
	/// <returns>The venv's interpreter.</returns>
	[SupportedOSPlatform("windows")]
	internal static string Venv(string scripts)
	{
		var venv = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CsvHelper.Excel.Corpus", "venv");
		var python = Path.Combine(venv, "Scripts", "python.exe");
		if (!File.Exists(python))
		{
			Run(FindPython(), "-m", "venv", venv);
		}

		Run(python, "-I", "-m", "pip", "install", "--disable-pip-version-check", "--quiet", "-r", Path.Combine(scripts, "requirements.txt"));

		return python;
	}

	/// <summary>
	/// Converts Excel's basic, typed and messy workbooks to <c>.xls</c> with LibreOffice's "MS Excel 97" filter, as
	/// <see cref="LibreOffice"/> converts them to <c>.xlsx</c>, and saves the encrypted ones through UNO with
	/// <c>python/libreoffice.py</c>, which LibreOffice's own Python runs in isolated mode, each in a throwaway profile.
	/// </summary>
	/// <param name="files">The corpus folder.</param>
	/// <param name="scripts">The folder of <c>libreoffice.py</c>.</param>
	[SupportedOSPlatform("windows")]
	private static void LibreOfficeXls(string files, string scripts)
	{
		var soffice = AppPath("soffice.exe") ?? @"C:\Program Files\LibreOffice\program\soffice.exe";
		var folder = Directory.CreateDirectory(Path.Combine(files, "libreoffice")).FullName;
		foreach (var name in new[] { "basic", "typed", "messy" })
		{
			var source = Path.Combine(files, "excel", name + ".xlsx");
			var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "CsvHelper.Excel.Corpus." + Guid.NewGuid().ToString("N"))).FullName;
			try
			{
				var profile = new Uri(Path.Combine(temp, "profile")).AbsoluteUri;
				var output = Path.Combine(temp, "out");
				Run(soffice, "--headless", "--norestore", $"-env:UserInstallation={profile}", "--convert-to", "xls:MS Excel 97", "--outdir", output, source);
				var target = Path.Combine(folder, name + ".xls");
				File.Copy(Path.Combine(output, name + ".xls"), target, true);
				Console.WriteLine($"  {target}");
			}
			finally
			{
				Directory.Delete(temp, true);
			}
		}

		var encryptedTemp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "CsvHelper.Excel.Corpus." + Guid.NewGuid().ToString("N"))).FullName;
		try
		{
			var python = Path.Combine(Path.GetDirectoryName(soffice)!, "python.exe");
			Run(python, "-I", Path.Combine(scripts, "libreoffice.py"), soffice, files, Path.Combine(encryptedTemp, "profile"));
		}
		finally
		{
			Directory.Delete(encryptedTemp, true);
		}
	}

	/// <summary>Encrypts Excel's basic workbook with msoffcrypto-tool (<c>python/encrypted.py</c>), in the venv.</summary>
	/// <param name="files">The corpus folder.</param>
	/// <param name="scripts">The folder of <c>encrypted.py</c> and <c>requirements.txt</c>.</param>
	[SupportedOSPlatform("windows")]
	private static void Msoffcrypto(string files, string scripts) =>
		Run(Venv(scripts), "-I", Path.Combine(scripts, "encrypted.py"), "encrypt", Path.Combine(files, "excel", "basic.xlsx"), files);

	/// <summary>
	/// Copies Excel's encrypted workbook into Windows' layout as a version 3 and a version 4 compound file, and its
	/// <c>.xls</c> as a version 4 one (<see cref="Storage.Copy"/>).
	/// </summary>
	/// <param name="files">The corpus folder.</param>
	[SupportedOSPlatform("windows")]
	private static void Windows(string files)
	{
		Directory.CreateDirectory(Path.Combine(files, "encrypted"));
		Directory.CreateDirectory(Path.Combine(files, "windows"));
		foreach (var (source, target, sectorSize) in new[] { ("excel/encrypted.xlsx", "encrypted/windows-v3.xlsx", 512u), ("excel/encrypted.xlsx", "encrypted/windows-v4.xlsx", 4096u), ("excel/legacy.xls", "windows/legacy-v4.xls", 4096u) })
		{
			var path = Path.Combine(files, target.Replace('/', Path.DirectorySeparatorChar));
			Storage.Copy(Path.Combine(files, source.Replace('/', Path.DirectorySeparatorChar)), path, sectorSize);
			Console.WriteLine($"  {path}");
		}
	}

	/// <summary>
	/// Writes <c>compound.json</c>: olefile's listing (<c>python/compound.py</c>, in the venv) of every compound file of the
	/// corpus, found by its signature.
	/// </summary>
	/// <param name="files">The corpus folder.</param>
	/// <param name="scripts">The folder of <c>compound.py</c> and <c>requirements.txt</c>.</param>
	[SupportedOSPlatform("windows")]
	private static void Compound(string files, string scripts)
	{
		var compound = Directory.EnumerateFiles(files, "*", SearchOption.AllDirectories)
			.Where(IsCompoundFile)
			.Select(p => Path.GetRelativePath(files, p).Replace(Path.DirectorySeparatorChar, '/'))
			.OrderBy(p => p, StringComparer.Ordinal)
			.ToArray();
		Run(Venv(scripts), ["-I", Path.Combine(scripts, "compound.py"), files, Path.Combine(files, "compound.json"), .. compound]);
	}

	/// <summary>Whether a file begins with a compound file's signature.</summary>
	/// <param name="path">The file.</param>
	/// <returns>Whether it does.</returns>
	internal static bool IsCompoundFile(string path)
	{
		Span<byte> header = stackalloc byte[8];
		using var file = File.OpenRead(path);

		return file.Read(header) == 8 && BitConverter.ToUInt64(header) == 0xE11AB1A1E011CFD0;
	}

	/// <summary>Runs work with the basic, typed and messy workbooks' JSON in temporary files, for the producers outside .NET.</summary>
	/// <param name="work">Takes the basic workbook's file, the typed workbook's and the messy workbook's.</param>
	internal static void WithSpecs(Action<string, string, string> work)
	{
		var basic = Path.Combine(Path.GetTempPath(), "CsvHelper.Excel.Corpus." + Guid.NewGuid().ToString("N") + ".json");
		var typed = Path.Combine(Path.GetTempPath(), "CsvHelper.Excel.Corpus." + Guid.NewGuid().ToString("N") + ".json");
		var messy = Path.Combine(Path.GetTempPath(), "CsvHelper.Excel.Corpus." + Guid.NewGuid().ToString("N") + ".json");
		try
		{
			File.WriteAllText(basic, Basic.ToJson());
			File.WriteAllText(typed, Typed.ToJson());
			File.WriteAllText(messy, Messy.ToJson());
			work(basic, typed, messy);
		}
		finally
		{
			File.Delete(basic);
			File.Delete(typed);
			File.Delete(messy);
		}
	}

	/// <summary>Finds Python 3.14 from its PEP 514 registry entry, since shells can resolve <c>python</c> to the Store's alias.</summary>
	/// <returns>The interpreter's path.</returns>
	[SupportedOSPlatform("windows")]
	internal static string FindPython()
	{
		foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
		{
			using var key = hive.OpenSubKey(@"Software\Python\PythonCore\3.14\InstallPath");
			if (key?.GetValue("ExecutablePath") is string path && File.Exists(path))
			{
				return path;
			}
		}

		throw new InvalidOperationException("Python 3.14 is not registered (HKCU or HKLM\\Software\\Python\\PythonCore\\3.14).");
	}

	/// <summary>The path an <c>App Paths</c> registry entry gives an executable.</summary>
	/// <param name="name">The executable's name.</param>
	/// <returns>The path, or <see langword="null"/>.</returns>
	[SupportedOSPlatform("windows")]
	private static string? AppPath(string name)
	{
		foreach (var hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
		{
			using var key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + name);
			if (key?.GetValue(null) is string path && File.Exists(path))
			{
				return path;
			}
		}

		return null;
	}

	/// <summary>Runs a program and waits for it, failing with its output when it fails.</summary>
	/// <param name="file">The program.</param>
	/// <param name="args">Its arguments.</param>
	internal static void Run(string file, params string[] args)
	{
		var info = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
		foreach (var arg in args)
		{
			info.ArgumentList.Add(arg);
		}

		using var process = Process.Start(info) ?? throw new InvalidOperationException($"{file} didn't start.");
		var output = process.StandardOutput.ReadToEndAsync();
		var error = process.StandardError.ReadToEndAsync();
		process.WaitForExit();
		Console.Write(output.Result);
		if (process.ExitCode != 0)
		{
			throw new InvalidOperationException($"{Path.GetFileName(file)} exited with {process.ExitCode}: {error.Result}");
		}
	}

	/// <summary>Runs a program and waits for it, failing with its output when it fails.</summary>
	/// <param name="file">The program.</param>
	/// <param name="args">Its arguments.</param>
	/// <returns>Its standard output, as UTF-8.</returns>
	internal static string Output(string file, params string[] args)
	{
		var info = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, StandardOutputEncoding = System.Text.Encoding.UTF8 };
		foreach (var arg in args)
		{
			info.ArgumentList.Add(arg);
		}

		using var process = Process.Start(info) ?? throw new InvalidOperationException($"{file} didn't start.");
		var output = process.StandardOutput.ReadToEndAsync();
		var error = process.StandardError.ReadToEndAsync();
		process.WaitForExit();
		if (process.ExitCode != 0)
		{
			throw new InvalidOperationException($"{Path.GetFileName(file)} exited with {process.ExitCode}: {output.Result}{error.Result}");
		}

		return output.Result;
	}

	/// <summary>The set of answers <c>--set</c> names, <see cref="AnswerSet.All"/> when it isn't given.</summary>
	/// <param name="args">The arguments.</param>
	/// <returns>The set, or <see langword="null"/> for a name that isn't one.</returns>
	private static AnswerSet? Set(string[] args) => Option(args, "--set") switch
	{
		null or "all" => AnswerSet.All,
		"corpus" => AnswerSet.Corpus,
		"formats" => AnswerSet.Formats,
		"written" => AnswerSet.Written,
		_ => null,
	};

	/// <summary>The value of an option, such as <c>--files folder</c>.</summary>
	/// <param name="args">The arguments.</param>
	/// <param name="name">The option.</param>
	/// <returns>The value, or <see langword="null"/>.</returns>
	private static string? Option(string[] args, string name)
	{
		var index = Array.IndexOf(args, name);

		return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
	}

	/// <summary>The value of a count option, such as <c>--threads 4</c>.</summary>
	/// <param name="args">The arguments.</param>
	/// <param name="name">The option.</param>
	/// <returns>The count, or <see langword="null"/> when the option isn't given.</returns>
	private static int? Count(string[] args, string name)
	{
		var value = Option(args, name);

		return value is null ? null : int.Parse(value, System.Globalization.CultureInfo.InvariantCulture);
	}

	/// <summary>The repository's root: the folder of <c>CsvHelper.sln</c>, above the tool.</summary>
	/// <returns>The root.</returns>
	private static string FindRepository()
	{
		for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
		{
			if (File.Exists(Path.Combine(folder.FullName, "CsvHelper.sln")))
			{
				return folder.FullName;
			}
		}

		throw new InvalidOperationException("The tool must run from inside the repository.");
	}
}
