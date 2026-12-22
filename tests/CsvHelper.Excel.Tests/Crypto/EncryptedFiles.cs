using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>An encrypted workbook of the corpus, as <c>Files/excel-encrypted.json</c> records it.</summary>
/// <param name="File">The file, relative to the corpus folder.</param>
/// <param name="Encryption">Its encryption, such as "agile, AES-256, SHA-512".</param>
/// <param name="Password">Its password.</param>
/// <param name="Twin">Its plain twin, or <see langword="null"/>.</param>
/// <param name="Relation">How it relates to its twin: <c>bytes</c>, <c>cells</c>, <c>streams</c> or <c>records</c>.</param>
/// <param name="TwinSha256">The twin's SHA-256, or <see langword="null"/>.</param>
/// <param name="Plaintext">The SHA-256 of its decrypted package by POI, or <see langword="null"/> for an <c>.xls</c>.</param>
/// <param name="Workbook">
/// The SHA-256 of an <c>.xls</c>'s <c>Workbook</c> stream as msoffcrypto-tool decrypts it, its <c>FilePass</c> blanked (type
/// and body zeros), or <see langword="null"/> for a package.
/// </param>
/// <param name="OpensWithout">Whether it opens without a password: Excel's default password encrypts it.</param>
internal sealed record EncryptedFile(string File, string Encryption, string Password, string? Twin, string? Relation, string? TwinSha256, string? Plaintext, string? Workbook, bool OpensWithout)
{
	/// <inheritdoc/>
	public override string ToString() => File;
}

/// <summary>
/// The corpus's encrypted workbooks (<c>Files/excel-encrypted.json</c>), and the helpers of the encryption's tests: a
/// file's <c>EncryptionInfo</c> and <c>EncryptedPackage</c> streams, a compound file made again from them, changed, and a
/// package decrypted through the open's own path.
/// </summary>
internal static class EncryptedFiles
{
	/// <summary>A file's entry in the record: one JSON object of the <c>files</c> array, which holds no object of its own.</summary>
	private static readonly Regex Entry = new("\\{[^{}]*\"file\"[^{}]*\\}", RegexOptions.CultureInvariant);

	/// <summary>A member of an entry: a string, a boolean or null.</summary>
	private static readonly Regex Member = new("\"(?<name>\\w+)\"\\s*:\\s*(?:\"(?<text>(?:[^\"\\\\]|\\\\.)*)\"|(?<literal>true|false|null))", RegexOptions.CultureInvariant);

	/// <summary>Every encrypted workbook the record lists, in its order.</summary>
	public static IReadOnlyList<EncryptedFile> All { get; } = Load();

	/// <summary>The encrypted packages (<c>.xlsx</c> and <c>.xlsb</c>) whose encryption CsvHelper.Excel decrypts: AES, CBC, SHA-1 or SHA-2.</summary>
	public static IEnumerable<EncryptedFile> Decrypted =>
		All.Where(f => !f.File.EndsWith(".xls", StringComparison.Ordinal) && !IsRefused(f));

	/// <summary>The encrypted packages whose encryption CsvHelper.Excel refuses, by the record's encryption.</summary>
	public static IEnumerable<EncryptedFile> Refused => All.Where(IsRefused);

	/// <summary>
	/// The encrypted <c>.xls</c> whose encryption CsvHelper.Excel decrypts: binary RC4 and RC4 CryptoAPI, every one but XOR
	/// obfuscation's. Session K1's probe B, <c>encrypted/excel-modify.xls</c>, is among them from step 14: Excel's save with a
	/// password to modify too, whose <c>FilePass</c> follows a <c>WriteProtect</c>.
	/// </summary>
	public static IEnumerable<EncryptedFile> DecryptedXls =>
		All.Where(f => f.File.EndsWith(".xls", StringComparison.Ordinal) && !f.Encryption.Contains("XOR"));

	/// <summary>The entry of a file.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>The entry.</returns>
	public static EncryptedFile Of(string file) => All.Single(f => f.File == file);

	/// <summary>The SHA-256 of bytes, as lower-case hex.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The hash.</returns>
	public static string Sha256(byte[] bytes)
	{
		using var sha = SHA256.Create();

		return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));
	}

	/// <summary>A file's <c>EncryptionInfo</c> and <c>EncryptedPackage</c> streams, read through <see cref="CompoundFile"/>.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>The two streams' bytes.</returns>
	public static async Task<(byte[] Info, byte[] Package)> StreamsAsync(string file)
	{
		using var compound = await Compounds.OpenAsync(File.ReadAllBytes(CorpusFiles.PathOf(file)), false);

		return (await Compounds.ReadAsync(compound, "EncryptionInfo", false), await Compounds.ReadAsync(compound, "EncryptedPackage", false));
	}

	/// <summary>A compound file of an encrypted package's two streams, in a layout.</summary>
	/// <param name="info">The <c>EncryptionInfo</c> stream.</param>
	/// <param name="package">The <c>EncryptedPackage</c> stream.</param>
	/// <param name="layout">The layout, or <see langword="null"/> for <see cref="TestCompoundFile"/>'s default.</param>
	/// <returns>The file's bytes.</returns>
	public static byte[] Pack(byte[] info, byte[] package, TestCompoundFile? layout = null) =>
		(layout ?? new TestCompoundFile()).Add("EncryptionInfo", info).Add("EncryptedPackage", package).ToArray();

	/// <summary>An agile <c>EncryptionInfo</c> stream's descriptor, its XML past the 8 bytes of version and flags.</summary>
	/// <param name="info">The stream.</param>
	/// <returns>The XML.</returns>
	public static string Descriptor(byte[] info) => Encoding.UTF8.GetString(info, 8, info.Length - 8);

	/// <summary>An agile <c>EncryptionInfo</c> stream with another descriptor, after the same 8 bytes.</summary>
	/// <param name="info">The stream.</param>
	/// <param name="xml">The descriptor.</param>
	/// <returns>The stream.</returns>
	public static byte[] WithDescriptor(byte[] info, string xml) => [.. info.Take(8), .. Encoding.UTF8.GetBytes(xml)];

	/// <summary>
	/// A corpus file made again with its descriptor changed, its package as it is: for the descriptor's checks, which come
	/// before any hashing.
	/// </summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <param name="change">The change to the descriptor's XML.</param>
	/// <returns>The file's bytes.</returns>
	public static async Task<byte[]> WithDescriptorAsync(string file, Func<string, string> change)
	{
		var (info, package) = await StreamsAsync(file);

		return Pack(WithDescriptor(info, change(Descriptor(info))), package);
	}

	/// <summary>
	/// Decrypts a compound file's package through the open's own path (<see cref="EncryptedPackage.OpenAsync"/>), and reads
	/// the plaintext whole.
	/// </summary>
	/// <param name="bytes">The compound file.</param>
	/// <param name="password">The password, or <see langword="null"/>.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="limits">The limits, or <see langword="null"/> for <see cref="Packages.Limits"/>.</param>
	/// <returns>The plaintext package.</returns>
	public static async Task<byte[]> DecryptAsync(byte[] bytes, string? password, bool async, PartLimits? limits = null)
	{
		var file = await Compounds.OpenAsync(bytes, async, limits);
		WorkbookInput input;
		try
		{
			input = await Packages.Run(async, a => EncryptedPackage.OpenAsync(file, password, limits ?? Packages.Limits, a, CancellationToken.None));
		}
		catch
		{
			file.Dispose();

			throw;
		}

		using (input)
		{
			return await Compounds.ReadAllAsync(input.Stream, async, 1000);
		}
	}

	/// <summary>Every worksheet's records, as fields joined with <c>|</c>, each led by its sheet's name and its row.</summary>
	/// <param name="workbook">The workbook.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>The records.</returns>
	public static async Task<List<string>> ReadSheetsAsync(ExcelWorkbook workbook, bool async)
	{
		var records = new List<string>();
		var options = new ExcelReaderOptions { Csv = CsvReaderOptions.Default with { HasHeader = false } };
		foreach (var sheet in workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
		{
			using var reader = await workbook.OpenReaderAsync(async, sheet, options);
			while (async ? await reader.ReadAsync() : reader.Read())
			{
				records.Add($"{sheet.Name}!{reader.LineNumber}: {Workbooks.Fields(reader)}");
			}
		}

		return records;
	}

	/// <summary>Reads every worksheet of a corpus workbook, opened by its path with options.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <param name="options">The options, or <see langword="null"/>.</param>
	/// <param name="async">Whether to open and read asynchronously.</param>
	/// <returns>The records.</returns>
	public static async Task<List<string>> ReadSheetsAsync(string file, ExcelReaderOptions? options, bool async)
	{
		var path = CorpusFiles.PathOf(file);
		using var workbook = async ? await ExcelWorkbook.OpenAsync(path, options) : ExcelWorkbook.Open(path, options);

		return await ReadSheetsAsync(workbook, async);
	}

	/// <summary>
	/// A corpus package as a kind of <c>.xlsx</c>: its own bytes for its own extension, or, for an <c>.xltm</c> made from
	/// an <c>.xlsm</c>, a copy whose workbook part's <c>Override</c> in <c>[Content_Types].xml</c> gives the macro-enabled
	/// template's content type (<c>application/vnd.ms-excel.template.macroEnabled.main+xml</c>, as the specification
	/// spells it, not the library's constant) for the macro-enabled workbook's, every other entry's bytes as they are. The
	/// corpus has no <c>.xltm</c>, and its content type alone tells one, as
	/// <c>WorkbookSourceTests.TellsTheFormatOfEachKindOfXlsx</c> makes one.
	/// </summary>
	/// <param name="file">The package, relative to the corpus folder.</param>
	/// <param name="extension">The kind's extension: the file's own, or <c>.xltm</c> for an <c>.xlsm</c>.</param>
	/// <returns>The package's bytes.</returns>
	public static byte[] PackageOf(string file, string extension)
	{
		var bytes = File.ReadAllBytes(CorpusFiles.PathOf(file));
		if (extension == Path.GetExtension(file))
		{
			return bytes;
		}

		Assert.Equal((".xlsm", ".xltm"), (Path.GetExtension(file), extension));
		var from = $"<Override PartName=\"/xl/workbook.xml\" ContentType=\"{ContentTypes.MacroEnabledWorkbook}\"/>";
		var to = "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.ms-excel.template.macroEnabled.main+xml\"/>";
		using var output = new MemoryStream();
		using (var source = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
		using (var target = new ZipArchive(output, ZipArchiveMode.Create, true))
		{
			foreach (var entry in source.Entries)
			{
				using var input = entry.Open();
				using var copy = new MemoryStream();
				input.CopyTo(copy);
				var data = copy.ToArray();
				if (entry.FullName == "[Content_Types].xml")
				{
					var xml = Encoding.UTF8.GetString(data);
					Assert.Contains(from, xml);
					xml = xml.Replace(from, to);
					Assert.DoesNotContain(ContentTypes.MacroEnabledWorkbook, xml);
					data = Encoding.UTF8.GetBytes(xml);
				}

				using var written = target.CreateEntry(entry.FullName).Open();
				written.Write(data, 0, data.Length);
			}
		}

		return output.ToArray();
	}

	/// <summary>
	/// The plain workbook a file's cells are compared with: its twin, or its twin's twin when the twin is encrypted too
	/// (Windows' copies of <c>excel/encrypted.xlsx</c>, whose twin is <c>excel/basic.xlsx</c>).
	/// </summary>
	/// <param name="file">The file.</param>
	/// <returns>The plain workbook, or <see langword="null"/> when the file has no twin.</returns>
	public static string? PlainTwin(EncryptedFile file)
	{
		var twin = file.Twin;
		while (twin is not null && All.FirstOrDefault(f => f.File == twin) is { } encrypted)
		{
			twin = encrypted.Twin;
		}

		return twin;
	}

	/// <summary>Whether a file's encryption is one CsvHelper.Excel refuses: a cipher other than AES, CFB or MD5.</summary>
	/// <param name="file">The file.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsRefused(EncryptedFile file) =>
		!file.File.EndsWith(".xls", StringComparison.Ordinal)
		&& (file.Encryption.Contains("3DES") || file.Encryption.Contains("RC2") || file.Encryption.Contains("CFB") || file.Encryption.Contains("MD5"));

	/// <summary>Reads the record.</summary>
	/// <returns>Its entries.</returns>
	private static List<EncryptedFile> Load()
	{
		var json = File.ReadAllText(CorpusFiles.PathOf("excel-encrypted.json"));
		var files = new List<EncryptedFile>();
		foreach (Match entry in Entry.Matches(json))
		{
			var members = new Dictionary<string, string?>(StringComparer.Ordinal);
			foreach (Match member in Member.Matches(entry.Value))
			{
				members[member.Groups["name"].Value] = member.Groups["text"].Success ? Unescape(member.Groups["text"].Value) : member.Groups["literal"].Value;
			}

			files.Add(new EncryptedFile(
				members["file"]!, members["encryption"]!, members["password"]!, Get(members, "twin"), Get(members, "relation"), Get(members, "twinSha256"),
				Get(members, "plaintext"), Get(members, "workbook"), Get(members, "opensWithout") == "true"));
		}

		Assert.Equal(29, files.Count);

		return files;
	}

	/// <summary>A member's value, or <see langword="null"/>.</summary>
	/// <param name="members">The members.</param>
	/// <param name="name">The member's name.</param>
	/// <returns>The value.</returns>
	private static string? Get(Dictionary<string, string?> members, string name) => members.TryGetValue(name, out var value) ? value : null;

	/// <summary>A JSON string's text, its escapes decoded.</summary>
	/// <param name="text">The text between the quotes.</param>
	/// <returns>The string.</returns>
	private static string Unescape(string text)
	{
		var builder = new StringBuilder(text.Length);
		for (var i = 0; i < text.Length; i++)
		{
			if (text[i] != '\\')
			{
				builder.Append(text[i]);

				continue;
			}

			var escape = text[++i];
			switch (escape)
			{
				case 'u':
					builder.Append((char)Convert.ToInt32(text.Substring(i + 1, 4), 16));
					i += 4;

					break;
				case 'n':
					builder.Append('\n');

					break;
				case 'r':
					builder.Append('\r');

					break;
				case 't':
					builder.Append('\t');

					break;
				default:
					builder.Append(escape);

					break;
			}
		}

		return builder.ToString();
	}
}
