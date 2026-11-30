using System.Security.Cryptography;
using System.Text.RegularExpressions;
using CsvHelper.Excel.Corpus;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// The corpus's consistency with its README and with the corpus tool's sets (<c>CorpusSets.cs</c>, which this project
/// links): the README's "Files" table names every workbook and nothing else, each SHA-256 the README records is its
/// file's, every workbook is in one of the tool's sets, Excel's answers and exports are about the workbooks of the sets
/// the tool asks it about, and <c>compound.json</c> and <c>excel-encrypted.json</c> record every compound file and every
/// encrypted workbook by its SHA-256, so that a file added to the corpus is described and answered for.
/// </summary>
public class CorpusConsistencyTests
{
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
	[InlineData("excel-oracle/")]
	[InlineData("excel-csv/")]
	public void ExcelAnswersAboutEachWorkbookOfTheToolsSets(string folder)
	{
		var answered = new HashSet<string>(
			CorpusFiles.Files
				.Where(f => f.StartsWith(folder, StringComparison.Ordinal) && !f.StartsWith(folder + "excel-written/", StringComparison.Ordinal) && f.EndsWith(".json", StringComparison.Ordinal))
				.Select(f => f.Substring(folder.Length, f.Length - folder.Length - ".json".Length)),
			StringComparer.Ordinal);
		var missing = CorpusFiles.Files.Where(CorpusSets.IsAnsweredCorpusWorkbook).Where(f => !answered.Contains(f)).ToList();
		var orphans = answered.Where(f => !CorpusSets.IsAnsweredCorpusWorkbook(f) && !CorpusSets.IsFormatsWorkbook(f)).ToList();

		Assert.True(missing.Count == 0, $"{folder} has no answer about {string.Join(", ", missing)}.");
		Assert.True(orphans.Count == 0, $"{folder} answers about {string.Join(", ", orphans)}, of no set the corpus tool answers.");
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
