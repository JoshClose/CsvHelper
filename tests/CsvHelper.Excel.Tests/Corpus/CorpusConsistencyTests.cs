using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using CsvHelper.Excel.Corpus;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// The corpus's consistency with its README and with the corpus tool's sets (<c>CorpusSets.cs</c> and <c>Encrypted.cs</c>,
/// which this project links): the README's "Files" table names every workbook and nothing else, each SHA-256 the README
/// records is its file's, every workbook is in one of the tool's sets, Excel's answers and exports are about the workbooks
/// of the sets the tool asks it about (the other formats' about their files' bytes, with the password the tool gives and
/// the verdicts it asks for), Excel's verdicts are the ones it gave on 2026-11-30, Excel reads each encrypted workbook it
/// opens as its twin, <c>excel-encrypted.json</c> agrees with <c>Encrypted.cs</c>, <c>excel-display-binary.json</c>
/// answers about each binary copy of the display set by its SHA-256 and lists only cases that differ from the
/// <c>.xlsx</c>'s, and <c>compound.json</c> and <c>excel-encrypted.json</c> record every compound file and every encrypted
/// workbook by its SHA-256, so that a file added to the corpus is described and answered for.
/// </summary>
public class CorpusConsistencyTests
{
	/// <summary>
	/// The head of an answer of Excel's about one of the other formats: the workbook, its SHA-256, Excel's version and build,
	/// the password, and the verdicts. An encrypted workbook's answers less these are its twin's.
	/// </summary>
	private static readonly string[] Head = ["file", "sha256", "excel", "build", "password", "opens"];

	/// <summary>
	/// The encrypted workbooks Excel refuses with their own password, as it answered on 2026-11-30 (build 20625): LibreOffice
	/// encrypts its chart's <c>BOF</c>, which must stay clear. Every other encrypted workbook opens with its password.
	/// </summary>
	private static readonly string[] RefusedWithPassword = ["encrypted/libreoffice-chart.xls"];

	/// <summary>
	/// The display set's binary copies Excel opens only by repairing them, as it answered on 2026-11-30 (build 20625): it
	/// writes the code <c>[s] m</c>, which it holds as <c>s []</c>, into an <c>.xlsb</c> as <c>s\ []</c>, which it can't read
	/// back.
	/// </summary>
	private static readonly string[] RepairedCopies = ["minutes7.xlsb"];

	/// <summary>The keys of <c>excel-display-binary.json</c>'s head, which are <c>excel-display.json</c>'s but the build.</summary>
	private static readonly string[] DisplaySettings = ["culture", "decimalSeparator", "thousandsSeparator", "useSystemSeparators"];

	/// <summary>The extensions of the corpus's workbooks.</summary>
	private static readonly string[] WorkbookExtensions = [".xlsx", ".xlsm", ".xltx", ".xlsb", ".xls"];

	/// <summary>A name in backticks.</summary>
	private static readonly Regex Quoted = new("`([^`]+)`", RegexOptions.CultureInvariant);

	/// <summary>The compound-file signature, the first 8 bytes of every compound file.</summary>
	private static readonly byte[] CompoundSignature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

	/// <summary>An entry of <c>compound.json</c> or <c>excel-encrypted.json</c>: its file, and the file's SHA-256 next.</summary>
	private static readonly Regex Recorded = new("\"file\": \"(?<file>[^\"]+)\",\\s*\"sha256\": \"(?<hash>[0-9a-f]{64})\"", RegexOptions.CultureInvariant);

	/// <summary>A file named in backticks and its SHA-256 later on the same line, such as <c>`a/b.xls` ... SHA-256 `c61c...`</c>.</summary>
	private static readonly Regex Hashed = new("`(?<file>[^`\\r\\n]+/[^`\\r\\n]+)`[^\\r\\n]*?SHA-256 `(?<hash>[0-9a-f]{64})`", RegexOptions.CultureInvariant);

	[Fact]
	public void TheReadmeNamesEveryWorkbook()
	{
		var named = ReadmeFiles();
		var missing = CorpusFiles.Files.Where(IsDescribed).Where(f => !named.Contains(f)).ToList();

		Assert.True(missing.Count == 0, "The README's \"Files\" table doesn't name " + string.Join(", ", missing));
	}

	[Fact]
	public void TheReadmeNamesOnlyTheCorpusWorkbooks()
	{
		var files = new HashSet<string>(CorpusFiles.Files, StringComparer.Ordinal);
		var stale = ReadmeFiles().Where(f => !files.Contains(f)).ToList();

		Assert.True(stale.Count == 0, "The README's \"Files\" table names files the corpus doesn't have: " + string.Join(", ", stale));
	}

	[Fact]
	public void TheReadmesHashesAreTheFiles()
	{
		var hashes = Hashed.Matches(File.ReadAllText(CorpusFiles.PathOf("README.md"))).Cast<Match>().ToList();
		Assert.NotEmpty(hashes);
		foreach (var match in hashes)
		{
			var file = match.Groups["file"].Value;
			Assert.True(File.Exists(CorpusFiles.PathOf(file)), $"The README records the SHA-256 of {file}, which the corpus doesn't have.");
			Assert.Equal(match.Groups["hash"].Value, Sha256(CorpusFiles.PathOf(file)));
		}
	}

	[Theory]
	[InlineData("excel-oracle/", true)]
	[InlineData("excel-csv/", false)]
	public void ExcelAnswersAboutEachWorkbookOfTheToolsSets(string folder, bool includesMayPrompt)
	{
		var answered = new HashSet<string>(
			CorpusFiles.Files
				.Where(f => f.StartsWith(folder, StringComparison.Ordinal) && !f.StartsWith(folder + "excel-written/", StringComparison.Ordinal) && f.EndsWith(".json", StringComparison.Ordinal))
				.Select(f => f.Substring(folder.Length, f.Length - folder.Length - ".json".Length)),
			StringComparer.Ordinal);

		// The exports leave out the encrypted workbooks whose open could have prompted, and the short cell records' probes.
		var asked = new HashSet<string>(
			CorpusFiles.Files.Where(f =>
				CorpusSets.IsAnsweredCorpusWorkbook(f) || (CorpusSets.IsFormatsWorkbook(f) && (includesMayPrompt || (Encrypted.Find(f) is not { MayPrompt: true } && !CorpusSets.IsShortProbe(f))))),
			StringComparer.Ordinal);
		var missing = asked.Where(f => !answered.Contains(f)).OrderBy(f => f, StringComparer.Ordinal).ToList();
		var orphans = answered.Where(f => !asked.Contains(f)).OrderBy(f => f, StringComparer.Ordinal).ToList();

		Assert.True(missing.Count == 0, $"{folder} has no answer about {string.Join(", ", missing)}.");
		Assert.True(orphans.Count == 0, $"{folder} answers about {string.Join(", ", orphans)}, which the corpus tool doesn't ask Excel about.");
	}

	[Theory]
	[InlineData("excel-oracle/")]
	[InlineData("excel-csv/")]
	public void TheOtherFormatsAnswersAreAboutTheirFiles(string folder)
	{
		var files = CorpusFiles.Files.Where(CorpusSets.IsFormatsWorkbook).Where(f => File.Exists(CorpusFiles.PathOf(folder + f + ".json"))).ToList();
		Assert.NotEmpty(files);
		foreach (var file in files)
		{
			var answer = Json(folder + file + ".json");
			var encrypted = Encrypted.Find(file);
			Assert.Equal(file, Text(answer, "file"));
			Assert.True(Text(answer, "sha256") == Sha256(CorpusFiles.PathOf(file)), $"{folder}{file}.json is about other bytes than {file}'s: ask Excel again.");
			Assert.False(string.IsNullOrEmpty(Text(answer, "excel")), $"{folder}{file}.json names no Excel.");
			Assert.False(string.IsNullOrEmpty(Text(answer, "build")), $"{folder}{file}.json names no build of Excel.");
			Assert.Equal(encrypted?.Password, Text(answer, "password"));
			Assert.True(answer.Element("prompted") is null, $"{folder}{file}.json says that its open prompted, which no open did on 2026-11-30: ask Excel again.");
			if (folder != "excel-oracle/")
			{
				continue;
			}

			// The verdicts: with the password and a wrong one, and without one for the files of Excel's default password.
			var opens = answer.Element("opens");
			if (encrypted is null)
			{
				Assert.Null(opens);

				continue;
			}

			Assert.NotNull(opens);
			string[] asked = encrypted.OpensWithout ? ["password", "wrong", "none"] : ["password", "wrong"];
			Assert.Equal(asked, opens!.Elements().Select(e => e.Name.LocalName).ToArray());
			Assert.All(opens.Elements(), v => Assert.True(v.Value == "opens" || v.Value.StartsWith("refused: ", StringComparison.Ordinal) || v.Value.StartsWith("prompted: ", StringComparison.Ordinal), $"{file}: the verdict {v.Name.LocalName} is {v.Value}."));
			Assert.True((Text(opens, "password") == "opens") == (answer.Element("sheets") is not null), $"{file}: the verdict with its password, {Text(opens, "password")}, isn't what its answers say.");
		}
	}

	[Theory]
	[InlineData("excel-oracle/")]
	[InlineData("excel-csv/")]
	public void ExcelReadsEachEncryptedWorkbookAsItsTwin(string folder)
	{
		var compared = 0;
		foreach (var encrypted in Encrypted.Files.Where(e => e.Twin is not null))
		{
			// The exports leave out the workbooks whose open could have prompted (ExcelAnswersAboutEachWorkbookOfTheToolsSets),
			// and a workbook Excel refuses has no reading to compare (TheOtherFormatsAnswersAreAboutTheirFiles).
			var path = folder + encrypted.File + ".json";
			if (!File.Exists(CorpusFiles.PathOf(path)) || Json(path).Element("sheets") is null)
			{
				continue;
			}

			Assert.True(XNode.DeepEquals(Without(Json(path), Head), Without(Json(folder + encrypted.Twin + ".json"), Head)), $"Excel reads {encrypted.File} otherwise than its twin, {encrypted.Twin} ({folder}).");
			compared++;
		}

		Assert.True(compared > 0, $"{folder} has no encrypted workbook's answers to compare.");
	}

	[Fact]
	public void ExcelsVerdictsAreTheOnesPinned()
	{
		var refused = new List<string>();
		foreach (var encrypted in Encrypted.Files)
		{
			// TheOtherFormatsAnswersAreAboutTheirFiles checks which verdicts each has.
			var opens = Json("excel-oracle/" + encrypted.File + ".json").Element("opens")!;
			var password = Text(opens, "password")!;
			var wrong = Text(opens, "wrong")!;
			if (password != "opens")
			{
				Assert.True(password.StartsWith("refused: ", StringComparison.Ordinal), $"{encrypted.File}: with its password, {password}.");
				refused.Add(encrypted.File);
			}

			// Excel's default password opens its two files with a wrong password too, and with none; a wrong one refuses the rest.
			if (encrypted.OpensWithout)
			{
				Assert.Equal("opens", wrong);
				Assert.Equal("opens", Text(opens, "none"));
			}
			else
			{
				Assert.True(wrong.StartsWith("refused: ", StringComparison.Ordinal), $"{encrypted.File}: with a wrong password, {wrong}.");
			}
		}

		Assert.Equal(RefusedWithPassword, refused);
	}

	[Fact]
	public void ExcelEncryptedJsonAgreesWithEncryptedCs()
	{
		var entries = Json("excel-encrypted.json").Element("files")!.Elements("item").ToList();
		Assert.Equal(Encrypted.Files.Select(f => f.File), entries.Select(e => Text(e, "file")!));
		foreach (var (encrypted, entry) in Encrypted.Files.Zip(entries, (f, e) => (f, e)))
		{
			Assert.Equal(encrypted.Producer, Text(entry, "producer"));
			Assert.Equal(encrypted.Encryption, Text(entry, "encryption"));
			Assert.Equal(encrypted.Password, Text(entry, "password"));
			Assert.Equal(encrypted.WritePassword, Text(entry, "writePassword"));
			Assert.Equal(encrypted.OpensWithout ? "true" : null, Text(entry, "opensWithout"));
			Assert.Equal(encrypted.Twin, Text(entry, "twin"));
			Assert.Equal(encrypted.Relation?.ToString().ToLowerInvariant(), Text(entry, "relation"));
			Assert.Equal(encrypted.Twin is null ? null : Sha256(CorpusFiles.PathOf(encrypted.Twin)), Text(entry, "twinSha256"));
		}
	}

	[Fact]
	public void PinsEveryAnswerAndExportExcelRefusedOrRepaired()
	{
		// Every answer (excel-oracle/) and export (excel-csv/) whose workbook Excel refused, or opened only by repairing it,
		// so that the README's words can't drift from them (K2's review, B1).
		Assert.Equal(
			[
				"encrypted/libreoffice-chart.xls", "excel/guide-error2c.xls", "excel/guide-errorff.xls", "excel/short/short14-error.xlsb", "excel/short/short14-len9.xlsb",
				"openpyxl/messy.xlsx",
			],
			Verdicts("excel-oracle/", "refused"));
		Assert.Equal(
			["closedxml/typed.xlsx", "excel/digits-xls.xlsx", "excel/digits-xlsb.xlsx", "excel/short/short61-rstring.xlsb"],
			Verdicts("excel-oracle/", "repaired"));
		Assert.Equal(["encrypted/libreoffice-chart.xls", "excel/guide-error2c.xls", "excel/guide-errorff.xls", "openpyxl/messy.xlsx"], Verdicts("excel-csv/", "refused"));
		Assert.Equal(["closedxml/typed.xlsx", "excel/digits-xls.xlsx", "excel/digits-xlsb.xlsx"], Verdicts("excel-csv/", "repaired"));

		// Excel's .xlsx saves of the 17-digit copies hold A4's formula as 1.79769313486232E+308, past the largest double,
		// which Excel can't read back: it removes the formula, keeping the value; A5's subnormal it saved as 0, value too.
		foreach (var file in new[] { "excel/digits-xls.xlsx", "excel/digits-xlsb.xlsx" })
		{
			Assert.Equal(
				["Removed Records: Formula from /xl/worksheets/sheet9.xml part", "Removed Records: Formula from /xl/calcChain.xml part (Calculation properties)"],
				Json("excel-oracle/" + file + ".json").Element("repaired")!.Elements("item").Select(e => e.Value));
			var digits = ExcelAnswers.Load(file)!.Sheets["Digits"];
			Assert.Null(digits[(4, 0)].Formula);
			Assert.Equal("1.7976931348623157E+308", digits[(4, 0)].Value2);
			Assert.Equal(("=0", "0"), (digits[(5, 0)].Formula, digits[(5, 0)].Value2));
		}
	}

	[Fact]
	public void ExcelDisplayBinaryJsonAnswersEachBinaryCopy()
	{
		var answers = Json("excel-display-binary.json");
		var display = Json("excel-display.json");
		Assert.False(string.IsNullOrEmpty(Text(answers, "excel")), "excel-display-binary.json names no Excel.");
		Assert.False(string.IsNullOrEmpty(Text(answers, "build")), "excel-display-binary.json names no build of Excel.");
		Assert.All(DisplaySettings, s => Assert.Equal(Text(display, s), Text(answers, s)));
		var xlsx = display.Element("workbooks")!.Elements("item").ToDictionary(w => Text(w, "file")!, StringComparer.Ordinal);
		var copies = CorpusFiles.Files
			.Where(f => f.StartsWith("display/", StringComparison.Ordinal) && (f.EndsWith(".xlsb", StringComparison.Ordinal) || f.EndsWith(".xls", StringComparison.Ordinal)))
			.Select(f => f.Substring("display/".Length))
			.OrderBy(f => f, StringComparer.Ordinal)
			.ToList();
		var workbooks = answers.Element("workbooks")!.Elements("item").ToList();

		// A copy of each workbook in each binary format, each answered once.
		Assert.Equal(xlsx.Keys.SelectMany(x => new[] { Path.ChangeExtension(x, ".xlsb"), Path.ChangeExtension(x, ".xls") }).OrderBy(f => f, StringComparer.Ordinal), copies);
		Assert.Equal(copies, workbooks.Select(w => Text(w, "file")!).OrderBy(f => f, StringComparer.Ordinal));

		// The copies Excel repaired: their cases are its reading of the repaired workbook, not of the file's bytes.
		Assert.Equal(RepairedCopies, workbooks.Where(w => w.Element("repaired") is not null).Select(w => Text(w, "file")!).OrderBy(f => f, StringComparer.Ordinal));
		foreach (var workbook in workbooks)
		{
			var file = Text(workbook, "file")!;
			var source = xlsx[Path.ChangeExtension(file, ".xlsx")];
			Assert.True(Text(workbook, "sha256") == Sha256(CorpusFiles.PathOf("display/" + file)), $"excel-display-binary.json is about other bytes than display/{file}'s: run the corpus tool's display --set binary.");
			Assert.Equal(Text(source, "date1904"), Text(workbook, "date1904"));
			Assert.True(workbook.Element("repaired") is null || workbook.Element("repaired")!.Elements().Any(), $"excel-display-binary.json has an empty repair log for {file}.");

			// Each case's three texts in the .xlsx: excel-display.json leaves out a NumberFormat that is the code written,
			// and an export that is the shown text.
			var cases = source.Element("cells")!.Elements("item").ToDictionary(
				c => Text(c, "row")!,
				c => (Text(c, "text")!, Text(c, "numberFormat") ?? Text(c, "code")!, Text(c, "export") ?? Text(c, "text")!),
				StringComparer.Ordinal);
			foreach (var cell in workbook.Element("cells")!.Elements("item"))
			{
				var row = Text(cell, "row")!;
				Assert.True(cases.TryGetValue(row, out var answer), $"excel-display-binary.json answers about row {row} of {file}, which isn't a case of {Path.ChangeExtension(file, ".xlsx")}.");
				Assert.All(new[] { "text", "numberFormat", "export" }, n => Assert.NotNull(Text(cell, n)));
				Assert.True((Text(cell, "text")!, Text(cell, "numberFormat")!, Text(cell, "export")!) != answer, $"excel-display-binary.json lists row {row} of {file}, which Excel shows as in its .xlsx.");
			}
		}
	}

	[Fact]
	public void EveryWorkbookIsInOneSet()
	{
		foreach (var file in CorpusFiles.Files.Where(IsWorkbook))
		{
			var sets = new[]
			{
				CorpusSets.IsCorpusWorkbook(file),
				CorpusSets.IsFormatsWorkbook(file),
				file.StartsWith("display/", StringComparison.Ordinal),
				file.StartsWith("excel-written/", StringComparison.Ordinal),
			};
			Assert.True(sets.Count(s => s) == 1, $"{file} is in {sets.Count(s => s)} of the corpus's sets: corpus, formats, display, written.");
		}

		Assert.All(CorpusSets.Twins, t => Assert.Contains(t, CorpusFiles.Files));
		Assert.All(CorpusSets.AnswersOnly, a => Assert.Contains(a, CorpusFiles.Files));
		Assert.All(CorpusSets.CrossChecks, c => Assert.Contains(c, CorpusFiles.Workbooks));
	}

	[Fact]
	public void CompoundJsonListsEveryCompoundFile()
	{
		var listed = Records("compound.json");
		var compound = CorpusFiles.Files.Where(IsCompoundFile).ToList();
		Assert.NotEmpty(compound);

		Assert.Equal(compound.OrderBy(f => f, StringComparer.Ordinal), listed.Keys.OrderBy(f => f, StringComparer.Ordinal));
	}

	[Fact]
	public void ExcelEncryptedJsonRecordsEveryEncryptedWorkbook()
	{
		var recorded = Records("excel-encrypted.json");
		var encrypted = CorpusFiles.Files.Where(f => f.StartsWith("encrypted/", StringComparison.Ordinal) && IsWorkbook(f)).Append("excel/encrypted.xlsx").ToList();

		Assert.Equal(encrypted.OrderBy(f => f, StringComparer.Ordinal), recorded.Keys.OrderBy(f => f, StringComparer.Ordinal));
	}

	/// <summary>
	/// The entries of a record the corpus tool writes (<c>compound.json</c> or <c>excel-encrypted.json</c>), each checked
	/// against its file: the file exists, and its SHA-256 is the one recorded.
	/// </summary>
	/// <param name="record">The record's name, in the corpus folder.</param>
	/// <returns>Each entry's file, relative to the corpus folder, and its SHA-256.</returns>
	private static Dictionary<string, string> Records(string record)
	{
		var entries = Recorded.Matches(File.ReadAllText(CorpusFiles.PathOf(record))).Cast<Match>().ToDictionary(m => m.Groups["file"].Value, m => m.Groups["hash"].Value, StringComparer.Ordinal);
		Assert.NotEmpty(entries);
		foreach (var entry in entries)
		{
			Assert.True(File.Exists(CorpusFiles.PathOf(entry.Key)), $"{record} records {entry.Key}, which the corpus doesn't have.");
			Assert.Equal(entry.Value, Sha256(CorpusFiles.PathOf(entry.Key)));
		}

		return entries;
	}

	/// <summary>A JSON file of the corpus, read as XML (<see cref="JsonReaderWriterFactory"/>), which every target has.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>Its root element.</returns>
	private static XElement Json(string file)
	{
		using var reader = JsonReaderWriterFactory.CreateJsonReader(File.ReadAllBytes(CorpusFiles.PathOf(file)), XmlDictionaryReaderQuotas.Max);

		return XElement.Load(reader);
	}

	/// <summary>The text of a JSON object's member, read as XML.</summary>
	/// <param name="element">The object.</param>
	/// <param name="name">The member's name.</param>
	/// <returns>Its text, or <see langword="null"/> when the object has no such member.</returns>
	private static string? Text(XElement element, string name) => element.Element(name)?.Value;

	/// <summary>
	/// The workbooks whose answers or exports in a folder carry a verdict: <c>refused</c>, or <c>repaired</c> (an answer's
	/// list of records, an export's <c>true</c>).
	/// </summary>
	/// <param name="folder">The folder, such as <c>excel-oracle/</c>.</param>
	/// <param name="verdict"><c>refused</c> or <c>repaired</c>.</param>
	/// <returns>The workbooks, relative to the corpus folder, in order.</returns>
	private static List<string> Verdicts(string folder, string verdict)
	{
		var root = CorpusFiles.PathOf(folder);

		return [.. Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories)
			.Select(p => p.Substring(root.Length).TrimStart(Path.DirectorySeparatorChar, '/').Replace(Path.DirectorySeparatorChar, '/'))
			.Select(p => p.Substring(0, p.Length - ".json".Length))
			.Where(f => Json(folder + f + ".json").Element(verdict) is { } e && (e.Value == "true" || e.Elements("item").Any()))
			.OrderBy(f => f, StringComparer.Ordinal)];
	}

	/// <summary>A JSON object, read as XML, without some of its members.</summary>
	/// <param name="element">The object.</param>
	/// <param name="names">The members to leave out.</param>
	/// <returns>A copy without them.</returns>
	private static XElement Without(XElement element, string[] names)
	{
		var copy = new XElement(element);
		copy.Elements().Where(e => names.Contains(e.Name.LocalName)).Remove();

		return copy;
	}

	/// <summary>Whether a corpus file is a compound file, by its first 8 bytes.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsCompoundFile(string file)
	{
		using var stream = File.OpenRead(CorpusFiles.PathOf(file));
		var start = new byte[CompoundSignature.Length];
		var read = 0;
		while (read < start.Length)
		{
			var n = stream.Read(start, read, start.Length - read);
			if (n == 0)
			{
				return false;
			}

			read += n;
		}

		return start.AsSpan().SequenceEqual(CompoundSignature);
	}

	/// <summary>
	/// The workbooks the README's "Files" table names in its first column: each in backticks, a name without a folder in
	/// the folder of the one before it in the same cell (<c>`excel/basic.xlsx`, `date1904.xlsx`</c>).
	/// </summary>
	/// <returns>Each one's path, relative to the corpus folder.</returns>
	private static HashSet<string> ReadmeFiles()
	{
		var lines = File.ReadAllLines(CorpusFiles.PathOf("README.md"));
		var start = Array.IndexOf(lines, "## Files");
		Assert.True(start >= 0, "The README has no \"Files\" section.");
		var files = new HashSet<string>(StringComparer.Ordinal);
		for (var i = start + 1; i < lines.Length && !lines[i].StartsWith("## ", StringComparison.Ordinal); i++)
		{
			if (!lines[i].StartsWith("| `", StringComparison.Ordinal))
			{
				continue;
			}

			var cell = lines[i].Substring(1, lines[i].IndexOf(" |", 1, StringComparison.Ordinal) - 1);
			var folder = "";
			foreach (var name in Quoted.Matches(cell).Cast<Match>().Select(m => m.Groups[1].Value).Where(IsWorkbook))
			{
				var slash = name.LastIndexOf('/');
				if (slash >= 0)
				{
					folder = name.Substring(0, slash + 1);
				}

				files.Add(slash >= 0 ? name : folder + name);
			}
		}

		return files;
	}

	/// <summary>Whether a file is a workbook the README's "Files" table describes: any but the display set's and the written set's, which have sections of their own.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsDescribed(string file) =>
		IsWorkbook(file) && !file.StartsWith("display/", StringComparison.Ordinal) && !file.StartsWith("excel-written/", StringComparison.Ordinal);

	/// <summary>Whether a name is a workbook's, by its extension.</summary>
	/// <param name="name">The name.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsWorkbook(string name) => WorkbookExtensions.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

	/// <summary>A file's SHA-256, in lowercase hexadecimal.</summary>
	/// <param name="path">The file.</param>
	/// <returns>The hash.</returns>
	private static string Sha256(string path)
	{
		using var sha256 = SHA256.Create();

		return BitConverter.ToString(sha256.ComputeHash(File.ReadAllBytes(path))).Replace("-", "").ToLowerInvariant();
	}
}
