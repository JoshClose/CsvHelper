using System.Reflection;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Crypto;
using CsvHelper.Excel.Tests.Encryptor;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Api;

/// <summary>A row of <c>excel/basic.xlsx</c>'s first sheet, for the import of its encrypted copy.</summary>
[CsvRecord]
public partial class BasicKind
{
	/// <summary>The kind of the row's value.</summary>
	public string Kind { get; set; } = "";

	/// <summary>The value, as text.</summary>
	public string? Value { get; set; }
}

/// <summary>
/// <see cref="ExcelReaderOptions.Password"/> through the public API (Phase 10's step 6, and step 14 for the binary
/// formats): every entry point opens Excel's <c>encrypted.xlsx</c>, its encrypted <c>.xlsb</c> and its encrypted
/// <c>.xls</c> with it and reads what each one's twin reads; a missing or wrong password throws
/// <see cref="ExcelPasswordException"/> with <see cref="ExcelPasswordException.PasswordGiven"/> right and never the
/// password; a failed open leaves the caller's stream open; the workbook keeps no password; an encrypted workbook reads as
/// any other: readers in turn, <c>ParallelEnumerate</c>, disposal; and an <c>.xls</c> protected with XOR obfuscation is
/// refused by name at every entry point, with its password or none. Every encrypted <c>.xls</c> of the corpus, and
/// LibreOffice's package of standard encryption, read at every entry point as a plain copy of their decrypted bytes (step
/// 17b). The kinds of <c>.xlsx</c> no producer's encrypted file is, Excel's <c>.xlsm</c> and <c>.xltx</c> and an
/// <c>.xltm</c> made from its <c>.xlsm</c>, encrypted by the test encryptor as Excel encrypts, read at every entry point as
/// their plain packages and need their password at each.
/// </summary>
public class PasswordTests
{
	/// <summary>Excel's encrypted workbook: agile, AES-256 and SHA-512, the password <c>secret</c>.</summary>
	private const string Encrypted = "excel/encrypted.xlsx";

	/// <summary>Its twin, the same content saved without a password.</summary>
	private const string Twin = "excel/basic.xlsx";

	/// <summary>The options with the right password.</summary>
	private static readonly ExcelReaderOptions Secret = new() { Password = "secret" };

	/// <summary>
	/// Excel's encrypted workbook of each format, with the password <c>secret</c> and <c>basic.xlsx</c>'s content, and its
	/// plain twin of the same format: agile <c>.xlsx</c> and <c>.xlsb</c>, and RC4 CryptoAPI <c>.xls</c>.
	/// </summary>
	public static TheoryData<string, string> Files { get; } = new()
	{
		{ Encrypted, Twin },
		{ "encrypted/excel.xlsb", "excel/binary.xlsb" },
		{ "encrypted/excel.xls", "excel/basic.xls" },
	};

	/// <summary>Each of <see cref="Files"/>' encrypted files.</summary>
	public static IEnumerable<object[]> FileNames => ((IEnumerable<object?[]>)Files).Select(f => new object[] { f[0]! });

	/// <summary>Each of <see cref="Files"/>' encrypted files, sync and async.</summary>
	public static IEnumerable<object[]> FileNameModes => ((IEnumerable<object?[]>)Files).SelectMany(f => new[] { new object[] { f[0]!, false }, new object[] { f[0]!, true } });

	/// <summary>Each of <see cref="Files"/>' encrypted files, sync and async, its stream left open or not.</summary>
	public static IEnumerable<object[]> RetryModes =>
		from f in (IEnumerable<object?[]>)Files
		from async in new[] { false, true }
		from leaveOpen in new[] { false, true }
		select new object[] { f[0]!, async, leaveOpen };

	/// <summary>Each of <see cref="Files"/>, sync and async.</summary>
	public static IEnumerable<object[]> FileModes => ((IEnumerable<object?[]>)Files).SelectMany(f => new[] { new object[] { f[0]!, f[1]!, false }, new object[] { f[0]!, f[1]!, true } });

	/// <summary>
	/// Every encrypted <c>.xls</c> CsvHelper.Excel decrypts, of every producer and both RC4 kinds, and LibreOffice's package of
	/// standard encryption, the one kind of package <see cref="Files"/> lacks; sync and async.
	/// </summary>
	public static IEnumerable<object[]> DecryptedModes =>
		EncryptedFiles.DecryptedXls.Select(f => f.File).Append("encrypted/libreoffice.xlsx").SelectMany(f => new[] { new object[] { f, false }, new object[] { f, true } });

	/// <summary>
	/// The kinds of <c>.xlsx</c> no producer's encrypted file is, each a plain package of the corpus and the extension it is
	/// read as (<see cref="EncryptedFiles.PackageOf"/>): Excel's <c>.xlsm</c> files, its <c>.xltx</c>, and an <c>.xltm</c>
	/// made from its <c>macro.xlsm</c> by the workbook part's content type, the corpus having none.
	/// </summary>
	public static TheoryData<string, string> Kinds { get; } = new()
	{
		{ "excel/macro.xlsm", ".xlsm" },
		{ "excel/dialog.xlsm", ".xlsm" },
		{ "excel/template.xltx", ".xltx" },
		{ "excel/macro.xlsm", ".xltm" },
	};

	/// <summary>Each of <see cref="Kinds"/>, sync and async.</summary>
	public static IEnumerable<object[]> KindModes => ((IEnumerable<object?[]>)Kinds).SelectMany(k => new[] { new object[] { k[0]!, k[1]!, false }, new object[] { k[0]!, k[1]!, true } });

	[Theory]
	[MemberData(nameof(FileModes))]
	public async Task OpensThroughEveryEntryPointAsItsTwin(string file, string twinFile, bool async)
	{
		var encrypted = CorpusFiles.PathOf(file);
		var twin = CorpusFiles.PathOf(twinFile);
		var bytes = File.ReadAllBytes(encrypted);

		// ExcelWorkbook.Open: a path, a seekable stream and one that can't seek, whose copy is decrypted; its format the twin's.
		var expected = await EncryptedFiles.ReadSheetsAsync(twinFile, null, async);
		Assert.Equal(expected, await EncryptedFiles.ReadSheetsAsync(file, Secret, async));
		using (var plain = ExcelWorkbook.Open(twin))
		{
			foreach (var stream in new Stream[] { new MemoryStream(bytes), new TrickleStream(bytes, 4096) })
			{
				using var workbook = async ? await ExcelWorkbook.OpenAsync(stream, Secret) : ExcelWorkbook.Open(stream, Secret);
				Assert.Equal(plain.Format, workbook.Format);
				Assert.Equal(expected, await EncryptedFiles.ReadSheetsAsync(workbook, async));
			}
		}

		// ExcelReader: the first sheet's records, by path and by stream.
		var records = await Records(async ? await ExcelReader.FromFileAsync(twin) : ExcelReader.FromFile(twin), async);
		Assert.Equal(records, await Records(async ? await ExcelReader.FromFileAsync(encrypted, Secret) : ExcelReader.FromFile(encrypted, Secret), async));
		Assert.Equal(records, await Records(async ? await ExcelReader.CreateAsync(new MemoryStream(bytes), Secret) : ExcelReader.Create(new MemoryStream(bytes), Secret), async));

		// The import, by path and by stream.
		var imported = Imported(async ? await ExcelReader.ImportAsync<BasicKind>(twin) : ExcelReader.Import<BasicKind>(twin));
		Assert.NotEmpty(imported);
		Assert.Equal(imported, Imported(async ? await ExcelReader.ImportAsync<BasicKind>(encrypted, Secret) : ExcelReader.Import<BasicKind>(encrypted, Secret)));
		Assert.Equal(imported, Imported(async ? await ExcelReader.ImportAsync<BasicKind>(new MemoryStream(bytes), Secret) : ExcelReader.Import<BasicKind>(new MemoryStream(bytes), Secret)));

		// The conversion, through ExcelToCsvOptions.Excel: a file, a stream, and every sheet to files.
		using var temp = new TempDirectory();
		var toCsv = new ExcelToCsvOptions { Excel = Secret };
		var plainCsv = Path.Combine(temp.Path, "plain.csv");
		var encryptedCsv = Path.Combine(temp.Path, "encrypted.csv");
		await Run(async, () => ExcelConvert.ToCsvAsync(twin, plainCsv), () => ExcelConvert.ToCsv(twin, plainCsv));
		await Run(async, () => ExcelConvert.ToCsvAsync(encrypted, encryptedCsv, toCsv), () => ExcelConvert.ToCsv(encrypted, encryptedCsv, toCsv));
		Assert.Equal(File.ReadAllText(plainCsv), File.ReadAllText(encryptedCsv));
		var output = new MemoryStream();
		await Run(async, () => ExcelConvert.ToCsvAsync(new MemoryStream(bytes), output, toCsv), () => ExcelConvert.ToCsv(new MemoryStream(bytes), output, toCsv));
		Assert.Equal(File.ReadAllBytes(plainCsv), output.ToArray());
		var plainFiles = async ? await ExcelConvert.ToCsvFilesAsync(twin, Path.Combine(temp.Path, "plain")) : ExcelConvert.ToCsvFiles(twin, Path.Combine(temp.Path, "plain"));
		var encryptedFiles = async ? await ExcelConvert.ToCsvFilesAsync(encrypted, Path.Combine(temp.Path, "encrypted"), toCsv) : ExcelConvert.ToCsvFiles(encrypted, Path.Combine(temp.Path, "encrypted"), toCsv);
		Assert.Equal(plainFiles.Select(Path.GetFileName), encryptedFiles.Select(Path.GetFileName));
		Assert.Equal(plainFiles.Select(File.ReadAllText), encryptedFiles.Select(File.ReadAllText));
	}

	[Theory]
	[MemberData(nameof(DecryptedModes))]
	public async Task OpensEachThroughEveryEntryPointAsItsDecryptedCopy(string file, bool async)
	{
		// Phase 10's step 17b (recommendation 37): each encrypted file, with its password, reads at every entry point as a
		// plain copy of its decrypted bytes does without one, a copy the library's decryption doesn't make. An .xls's is its
		// Workbook stream decrypted by the test encryptor (the BCL's hashes and an RC4 of its own), msoffcrypto-tool's by its
		// hash, with its FilePass taken out, a WriteProtect kept, in a compound file of its own; a package's is its plaintext,
		// POI's by its hash (the review's B2: decrypted through the open's own path, it would compare the library with itself).
		var entry = EncryptedFiles.Of(file);
		var bytes = File.ReadAllBytes(CorpusFiles.PathOf(file));
		byte[] plain;
		if (Path.GetExtension(file) == ".xls")
		{
			var decrypted = TestEncryptor.DecryptWorkbook(await XlsWorkbooks.ReadAsync(bytes, async), entry.Password);
			Assert.Equal(entry.Workbook, EncryptedFiles.Sha256(XlsWorkbooks.Blanked(decrypted)));
			plain = new TestCompoundFile().Add("Workbook", TestEncryptor.RemoveFilePass(decrypted)).ToArray();
		}
		else
		{
			plain = await EncryptedFiles.DecryptAsync(bytes, entry.Password, async);
			Assert.Equal(entry.Plaintext, EncryptedFiles.Sha256(plain));
		}

		using var temp = new TempDirectory();
		var copy = Path.Combine(temp.Path, "copy" + Path.GetExtension(file));
		File.WriteAllBytes(copy, plain);

		var expected = await EveryEntryPointAsync(copy, null, Path.Combine(temp.Path, "plain"), async);
		Assert.True(expected.Count(l => l.StartsWith("records ", StringComparison.Ordinal)) > 0, file);
		Assert.Equal(expected, await EveryEntryPointAsync(CorpusFiles.PathOf(file), new ExcelReaderOptions { Password = entry.Password }, Path.Combine(temp.Path, "encrypted"), async));
	}

	[Theory]
	[MemberData(nameof(FileNameModes))]
	public async Task NeedsThePasswordAtEveryEntryPoint(string file, bool async)
	{
		var path = CorpusFiles.PathOf(file);
		var bytes = File.ReadAllBytes(path);
		using var temp = new TempDirectory();
		foreach (var open in EntryPoints(path, bytes, temp.Path, async))
		{
			var none = await Assert.ThrowsAsync<ExcelPasswordException>(() => open(null));
			Assert.False(none.PasswordGiven);
			Assert.Equal("The workbook is encrypted and needs a password to open: set ExcelReaderOptions.Password.", none.Message);

			// Any string is a password, the empty one too; none is in a message. The .xlsb's wrong password fails in its
			// package, before its format is known, so it runs the .xlsx's code at 100,000 hashes a try: the empty one alone
			// shows its routing at each entry point.
			foreach (var password in Path.GetExtension(file) == ".xlsb" ? [""] : new[] { "", "Secret", "secret ", "not the password at all" })
			{
				var wrong = await Assert.ThrowsAsync<ExcelPasswordException>(() => open(new ExcelReaderOptions { Password = password }));
				Assert.True(wrong.PasswordGiven);
				Assert.Equal("The password doesn't open the workbook.", wrong.Message);
			}
		}
	}

	[Theory]
	[MemberData(nameof(KindModes))]
	public async Task OpensEachKindOfXlsxEncryptedThroughEveryEntryPointAsItsPlainPackage(string file, string extension, bool async)
	{
		// No producer's encrypted file is an .xlsm, an .xltx or an .xltm (Phase 10's summary): each plain package, encrypted
		// by the test encryptor as Excel encrypts (agile, AES-256, SHA-512, a spin of 100,000), reads with its password at
		// every entry point, by its path, from a seekable stream and from one that can't seek, as the plain package reads
		// without one, its format the plain package's: an .xlsx, which the content type of an .xltm's workbook part tells.
		var plain = EncryptedFiles.PackageOf(file, extension);
		var bytes = TestEncryptor.Excel.Encrypt(plain, "secret");
		using var temp = new TempDirectory();
		var plainPath = Path.Combine(temp.Path, "plain" + extension);
		var encryptedPath = Path.Combine(temp.Path, "encrypted" + extension);
		File.WriteAllBytes(plainPath, plain);
		File.WriteAllBytes(encryptedPath, bytes);

		var expected = await EveryEntryPointAsync(plainPath, null, Path.Combine(temp.Path, "plain"), async);
		Assert.Equal(["workbook path: Xlsx", "workbook stream: Xlsx", "workbook copy: Xlsx"], expected.Where(l => l.StartsWith("workbook ", StringComparison.Ordinal)));
		Assert.Contains(expected, l => l.StartsWith("records copy: ", StringComparison.Ordinal));
		Assert.Contains(expected, l => l.StartsWith("import stream: ", StringComparison.Ordinal) && !l.StartsWith("import stream: complete ", StringComparison.Ordinal));
		Assert.Equal(expected, await EveryEntryPointAsync(encryptedPath, Secret, Path.Combine(temp.Path, "encrypted"), async));
	}

	[Theory]
	[MemberData(nameof(KindModes))]
	public async Task NeedsThePasswordForEachKindOfXlsxAtEveryEntryPoint(string file, string extension, bool async)
	{
		// The encrypted .xlsm, .xltx and .xltm are refused at every entry point without their password and with a wrong one,
		// by a path of their own extension and from a stream, as Excel's encrypted .xlsx is. The password is asked for at the
		// compound file, before any content type is read, so this shows that neither the kind nor the path's extension changes
		// the refusal; the test above is the one that checks each kind's reading.
		var bytes = TestEncryptor.Excel.Encrypt(EncryptedFiles.PackageOf(file, extension), "secret");
		using var temp = new TempDirectory();
		var path = Path.Combine(temp.Path, "encrypted" + extension);
		File.WriteAllBytes(path, bytes);
		foreach (var open in EntryPoints(path, bytes, temp.Path, async))
		{
			var none = await Assert.ThrowsAsync<ExcelPasswordException>(() => open(null));
			Assert.False(none.PasswordGiven);
			Assert.Equal("The workbook is encrypted and needs a password to open: set ExcelReaderOptions.Password.", none.Message);

			var wrong = await Assert.ThrowsAsync<ExcelPasswordException>(() => open(new ExcelReaderOptions { Password = "Secret" }));
			Assert.True(wrong.PasswordGiven);
			Assert.Equal("The password doesn't open the workbook.", wrong.Message);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesXorObfuscationAtEveryEntryPoint(bool async)
	{
		// POI's XOR-obfuscated .xls, which Excel opens with abc: refused by name at its FilePass's type, with its password,
		// another or none, before any password is tried (decision 19).
		var path = CorpusFiles.PathOf("encrypted/xor-encryption-abc.xls");
		var bytes = File.ReadAllBytes(path);
		using var temp = new TempDirectory();
		foreach (var open in EntryPoints(path, bytes, temp.Path, async))
		{
			foreach (var options in new[] { null, new ExcelReaderOptions { Password = "abc" }, Secret })
			{
				var e = await Assert.ThrowsAsync<NotSupportedException>(() => open(options));
				Assert.Equal(XlsEncryption.XorNotDecrypted, e.Message);
			}
		}

		// A failed open leaves the caller's stream open, as any does.
		var stream = new MemoryStream(bytes);
		Assert.Throws<NotSupportedException>(() => ExcelWorkbook.Open(stream, new ExcelReaderOptions { Password = "abc" }));
		Assert.True(stream.CanRead);
	}

	/// <summary>
	/// Every entry point that opens a workbook, by its path and by a stream of its bytes, each a call with the options given
	/// (or none): <c>ExcelWorkbook</c>'s opens, <c>ExcelReader</c>'s readers and imports, and <c>ExcelConvert</c>'s
	/// conversions.
	/// </summary>
	/// <param name="path">The workbook's path.</param>
	/// <param name="bytes">Its bytes.</param>
	/// <param name="folder">A folder for the conversions' output.</param>
	/// <param name="async">Whether to call the asynchronous entry points.</param>
	/// <returns>The calls.</returns>
	private static Func<ExcelReaderOptions?, Task>[] EntryPoints(string path, byte[] bytes, string folder, bool async) =>
		[
			async o => { using var workbook = async ? await ExcelWorkbook.OpenAsync(path, o) : ExcelWorkbook.Open(path, o); },
			async o => { using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), o) : ExcelWorkbook.Open(new MemoryStream(bytes), o); },
			async o => { using var reader = async ? await ExcelReader.FromFileAsync(path, o) : ExcelReader.FromFile(path, o); },
			async o => { using var reader = async ? await ExcelReader.CreateAsync(new MemoryStream(bytes), o) : ExcelReader.Create(new MemoryStream(bytes), o); },
			async o => _ = async ? await ExcelReader.ImportAsync<BasicKind>(path, o) : ExcelReader.Import<BasicKind>(path, o),
			async o => _ = async ? await ExcelReader.ImportAsync<BasicKind>(new MemoryStream(bytes), o) : ExcelReader.Import<BasicKind>(new MemoryStream(bytes), o),
			o => Run(async, () => ExcelConvert.ToCsvAsync(path, Path.Combine(folder, "a.csv"), new ExcelToCsvOptions { Excel = o ?? ExcelReaderOptions.Default }),
				() => ExcelConvert.ToCsv(path, Path.Combine(folder, "a.csv"), new ExcelToCsvOptions { Excel = o ?? ExcelReaderOptions.Default })),
			o => Run(async, () => ExcelConvert.ToCsvAsync(new MemoryStream(bytes), new MemoryStream(), new ExcelToCsvOptions { Excel = o ?? ExcelReaderOptions.Default }),
				() => ExcelConvert.ToCsv(new MemoryStream(bytes), new MemoryStream(), new ExcelToCsvOptions { Excel = o ?? ExcelReaderOptions.Default })),
			async o => _ = async
				? await ExcelConvert.ToCsvFilesAsync(path, Path.Combine(folder, "files"), new ExcelToCsvOptions { Excel = o ?? ExcelReaderOptions.Default })
				: ExcelConvert.ToCsvFiles(path, Path.Combine(folder, "files"), new ExcelToCsvOptions { Excel = o ?? ExcelReaderOptions.Default }),
		];

	/// <summary>
	/// What every entry point reads of a workbook, by its path and from a stream of its bytes, with the options given or none,
	/// one line each: <c>ExcelWorkbook</c>'s opens (by path, from a seekable stream and from one that can't seek, whose copy
	/// is read), its format and every worksheet's records; <c>ExcelReader</c>'s readers, the first sheet's header and records;
	/// its imports, every field of a record into <see cref="CorpusRow"/>; and <c>ExcelConvert</c>'s conversion of the first
	/// sheet to CSV, and of every worksheet to files, each file's name and text.
	/// </summary>
	/// <param name="path">The workbook's path.</param>
	/// <param name="options">The options, or <see langword="null"/>.</param>
	/// <param name="folder">A folder for the conversions' output, made here.</param>
	/// <param name="async">Whether to call the asynchronous entry points.</param>
	/// <returns>The lines, each led by its entry point.</returns>
	private static async Task<List<string>> EveryEntryPointAsync(string path, ExcelReaderOptions? options, string folder, bool async)
	{
		var bytes = File.ReadAllBytes(path);
		var lines = new List<string>();
		foreach (var (from, stream) in new (string, Stream?)[] { ("path", null), ("stream", new MemoryStream(bytes)), ("copy", new TrickleStream(bytes, 4096)) })
		{
			using var workbook = stream is null
				? async ? await ExcelWorkbook.OpenAsync(path, options) : ExcelWorkbook.Open(path, options)
				: async ? await ExcelWorkbook.OpenAsync(stream, options) : ExcelWorkbook.Open(stream, options);
			lines.Add($"workbook {from}: {workbook.Format}");
			lines.AddRange((await EncryptedFiles.ReadSheetsAsync(workbook, async)).Select(r => $"records {from}: {r}"));
		}

		var rows = (options ?? ExcelReaderOptions.Default) with { Csv = new CsvReaderOptions { HasHeader = false } };
		foreach (var from in new[] { "path", "stream" })
		{
			using (var reader = from == "path"
				? async ? await ExcelReader.FromFileAsync(path, options) : ExcelReader.FromFile(path, options)
				: async ? await ExcelReader.CreateAsync(new MemoryStream(bytes), options) : ExcelReader.Create(new MemoryStream(bytes), options))
			{
				var records = await reader.ReadAllAsync(async);
				lines.Add($"reader {from}: {string.Join("|", reader.Headers ?? [])}");
				lines.AddRange(records.Select(r => $"reader {from}: {r}"));
			}

			var result = from == "path"
				? async ? await ExcelReader.ImportAsync<CorpusRow>(path, rows) : ExcelReader.Import<CorpusRow>(path, rows)
				: async ? await ExcelReader.ImportAsync<CorpusRow>(new MemoryStream(bytes), rows) : ExcelReader.Import<CorpusRow>(new MemoryStream(bytes), rows);
			lines.Add($"import {from}: complete {result.Complete}, {result.Errors.Count} errors");
			lines.AddRange(result.Records.Select(r => $"import {from}: {string.Join("|", r.Fields)}"));
		}

		Directory.CreateDirectory(folder);
		var toCsv = new ExcelToCsvOptions { Excel = options ?? ExcelReaderOptions.Default };
		var csv = Path.Combine(folder, "sheet.csv");
		await Run(async, () => ExcelConvert.ToCsvAsync(path, csv, toCsv), () => ExcelConvert.ToCsv(path, csv, toCsv));
		lines.Add("csv path: " + File.ReadAllText(csv));
		var output = new MemoryStream();
		await Run(async, () => ExcelConvert.ToCsvAsync(new MemoryStream(bytes), output, toCsv), () => ExcelConvert.ToCsv(new MemoryStream(bytes), output, toCsv));
		lines.Add("csv stream: " + System.Text.Encoding.UTF8.GetString(output.ToArray()));
		var files = async ? await ExcelConvert.ToCsvFilesAsync(path, Path.Combine(folder, "files"), toCsv) : ExcelConvert.ToCsvFiles(path, Path.Combine(folder, "files"), toCsv);
		lines.AddRange(files.Select(f => $"csv file {Path.GetFileName(f)}: {File.ReadAllText(f)}"));

		return lines;
	}

	[Fact]
	public void IsAnIOExceptionApartFromDamage()
	{
		var e = Assert.Throws<ExcelPasswordException>(() => ExcelWorkbook.Open(CorpusFiles.PathOf(Encrypted)));

		Assert.IsAssignableFrom<IOException>(e);
		Assert.Null(e.InnerException);
		Assert.False(new ExcelPasswordException().PasswordGiven);
		Assert.Equal("The workbook is encrypted and needs a password to open: set ExcelReaderOptions.Password.", new ExcelPasswordException().Message);
		Assert.False(new ExcelPasswordException("m").PasswordGiven);
		var inner = new InvalidOperationException();
		Assert.Same(inner, new ExcelPasswordException("m", inner).InnerException);
		Assert.True(new ExcelPasswordException("m", true).PasswordGiven);
		Assert.False(new ExcelPasswordException("m", false).PasswordGiven);
	}

	[Theory]
	[MemberData(nameof(RetryModes))]
	public async Task LeavesTheStreamAsAnyOpenDoes(string file, bool async, bool leaveOpen)
	{
		var bytes = File.ReadAllBytes(CorpusFiles.PathOf(file));

		// A failed open leaves a seekable stream open, so that a user interface can try another password on it.
		var seekable = new MemoryStream(bytes) { Position = 7 };
		await Assert.ThrowsAsync<ExcelPasswordException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(seekable, leaveOpen: leaveOpen) : ExcelWorkbook.Open(seekable, leaveOpen: leaveOpen));
		Assert.True(seekable.CanRead);
		using (var retried = async ? await ExcelWorkbook.OpenAsync(seekable, Secret, leaveOpen) : ExcelWorkbook.Open(seekable, Secret, leaveOpen))
		{
			Assert.NotEmpty(await EncryptedFiles.ReadSheetsAsync(retried, async));
		}

		Assert.Equal(leaveOpen, seekable.CanRead);

		// One that can't seek is copied, and the copy deleted when the open fails; the stream itself is disposed once it
		// is copied, unless it is to be left open.
		using var temp = new TempDirectory();
		var trickle = new TrickleStream(bytes, 1000);
		await Assert.ThrowsAsync<ExcelPasswordException>(() => Packages.Run(async, async a =>
		{
			var input = await WorkbookInput.OpenAsync(trickle, leaveOpen, Packages.Limits, a, CancellationToken.None, temp.Path);

			return await WorkbookSource.OpenAsync(input, new ExcelReaderOptions { Password = "wrong" }, a, CancellationToken.None);
		}));
		Assert.Equal(!leaveOpen, trickle.Disposed);
		Assert.Empty(temp.Files);

		// A path's file is closed after a failed open, and after the workbook's disposal.
		var path = Path.Combine(temp.Path, "book" + Path.GetExtension(file));
		File.WriteAllBytes(path, bytes);
		await Assert.ThrowsAsync<ExcelPasswordException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(path) : ExcelWorkbook.Open(path));
		Assert.True(Workbooks.IsClosed(path));
		var workbook = async ? await ExcelWorkbook.OpenAsync(path, Secret) : ExcelWorkbook.Open(path, Secret);
		Assert.False(Workbooks.IsClosed(path));
		if (async)
		{
			await workbook.DisposeAsync();
		}
		else
		{
			workbook.Dispose();
		}

		Assert.True(Workbooks.IsClosed(path));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LeavesTheStreamOpenWhenTheDecryptedPackageFails(bool async)
	{
		// Standard encryption has no integrity check: a changed last block decrypts to a zip without its end of central
		// directory, which the zip's reader refuses after the package is decrypted. The caller's stream is still left open,
		// through the decrypted input, the compound file and the input under it.
		var (info, package) = await EncryptedFiles.StreamsAsync("encrypted/poi-standard-aes128.xlsx");
		package[package.Length - 1] ^= 0x01;
		var bytes = EncryptedFiles.Pack(info, package);
		var stream = new MemoryStream(bytes);

		var e = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(stream, Secret) : ExcelWorkbook.Open(stream, Secret));

		Assert.Contains("Central Directory", e.Message, StringComparison.OrdinalIgnoreCase);
		Assert.True(stream.CanRead);

		using var temp = new TempDirectory();
		var path = Path.Combine(temp.Path, "book.xlsx");
		File.WriteAllBytes(path, bytes);
		await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(path, Secret) : ExcelWorkbook.Open(path, Secret));
		Assert.True(Workbooks.IsClosed(path));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LeavesTheStreamOpenWhenTheOpenIsCanceled(bool leaveOpen)
	{
		// A spin of 10,000,000, canceled during it: the caller's seekable stream is left open whatever leaveOpen says, a
		// non-seekable one's copy is deleted, and a path's file is closed, as after any failed open.
		var bytes = await EncryptedFiles.WithDescriptorAsync(Encrypted, x => Crypto.AgileEncryptionTests.Set(x, "p:encryptedKey", "spinCount", "10000000"));

		var seekable = new MemoryStream(bytes);
		using (var cancellation = new CancellationTokenSource(100))
		{
			await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => _ = await ExcelWorkbook.OpenAsync(seekable, Secret, leaveOpen, cancellation.Token));
		}

		Assert.True(seekable.CanRead);

		using var temp = new TempDirectory();
		var trickle = new TrickleStream(bytes, 4096);

		// The copy is made before the cancel's timer starts, so that the cancel lands in the spin. The caller's stream is
		// disposed once it is copied: a cancel during the copy leaves it open, as any open that fails before the input's
		// does, and on CI's loaded cores 100 ms once ended in the copy (CI's run 46509539383).
		var input = await WorkbookInput.OpenAsync(trickle, leaveOpen, Packages.Limits, true, CancellationToken.None, temp.Path);
		using (var cancellation = new CancellationTokenSource(100))
		{
			await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => _ = await WorkbookSource.OpenAsync(input, Secret, true, cancellation.Token));
		}

		Assert.Equal(!leaveOpen, trickle.Disposed);
		Assert.Empty(temp.Files);

		var path = Path.Combine(temp.Path, "book.xlsx");
		File.WriteAllBytes(path, bytes);
		using (var cancellation = new CancellationTokenSource(100))
		{
			await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => _ = await ExcelWorkbook.OpenAsync(path, Secret, cancellation.Token));
		}

		Assert.True(Workbooks.IsClosed(path));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CountsTheCopyAndThePackageTogether(bool async)
	{
		// A stream that can't seek is copied, and the copy counts toward MaxUncompressedSize; what the decrypted package
		// inflates to counts toward the same budget, so a limit the copy alone fits fails at the package's parts.
		var bytes = File.ReadAllBytes(CorpusFiles.PathOf(Encrypted));
		var options = Secret with { MaxUncompressedSize = bytes.Length + 100 };

		var e = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(new TrickleStream(bytes, 4096), options) : ExcelWorkbook.Open(new TrickleStream(bytes, 4096), options));
		Assert.Contains("ExcelReaderOptions.MaxUncompressedSize", e.Message);

		// A seekable stream isn't copied: the same limit opens it.
		using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), options) : ExcelWorkbook.Open(new MemoryStream(bytes), options);
	}

	[Theory]
	[MemberData(nameof(Files))]
	public void KeepsNoPassword(string file, string twin)
	{
		// The workbook's options, which its readers use, have no password once it is open (the plan's recommendation 8).
		var field = typeof(ExcelWorkbook).GetField("options", BindingFlags.NonPublic | BindingFlags.Instance)!;
		var options = Secret with { MaxPartSize = 1_000_000 };
		using (var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(file), options))
		{
			var kept = (ExcelReaderOptions)field.GetValue(workbook)!;
			Assert.Null(kept.Password);
			Assert.Equal(options with { Password = null }, kept);
		}

		// A workbook that isn't encrypted ignores the password, and keeps none either.
		using (var plain = ExcelWorkbook.Open(CorpusFiles.PathOf(twin), options))
		{
			Assert.Null(((ExcelReaderOptions)field.GetValue(plain)!).Password);
		}

		// Options without one are kept as they are.
		var none = new ExcelReaderOptions();
		using var same = ExcelWorkbook.Open(CorpusFiles.PathOf(twin), none);
		Assert.Same(none, field.GetValue(same));
	}

	[Theory]
	[MemberData(nameof(FileNames))]
	public void IgnoresAReadersPassword(string file)
	{
		// The password is read once, at the open (decision 4): a reader's options, or the wrong one, change nothing.
		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(file), Secret);
		using var reader = workbook.OpenReader(new ExcelReaderOptions { Password = "wrong" });
		Assert.True(reader.Read());
	}

	[Theory]
	[MemberData(nameof(FileModes))]
	public async Task ReadsWithReadersInTurnAndThrowsOnceDisposed(string file, string twinFile, bool async)
	{
		var workbook = async ? await ExcelWorkbook.OpenAsync(CorpusFiles.PathOf(file), Secret) : ExcelWorkbook.Open(CorpusFiles.PathOf(file), Secret);
		using var twin = ExcelWorkbook.Open(CorpusFiles.PathOf(twinFile));
		var options = new ExcelReaderOptions { Csv = CsvReaderOptions.Default with { HasHeader = false, BufferSize = 256 } };
		var sheets = workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet).Select(s => s.Name).Take(2).ToList();
		using var first = await workbook.OpenReaderAsync(async, sheets[0], options);
		using var second = await workbook.OpenReaderAsync(async, sheets[1], options);
		using var firstTwin = await twin.OpenReaderAsync(async, sheets[0], options);
		using var secondTwin = await twin.OpenReaderAsync(async, sheets[1], options);
		var expectedFirst = await firstTwin.ReadAllAsync(async);
		var expectedSecond = await secondTwin.ReadAllAsync(async);

		// Two readers of one workbook, a record of each in turn, each seeking the decrypted package to its own part, or each
		// reading its own stream of an .xls through the one decryptor (recommendation 38).
		var firstRecords = new List<string>();
		var secondRecords = new List<string>();
		var more = true;
		while (more)
		{
			more = false;
			if (async ? await first.ReadAsync() : first.Read())
			{
				firstRecords.Add(Workbooks.Fields(first));
				more = true;
			}

			if (async ? await second.ReadAsync() : second.Read())
			{
				secondRecords.Add(Workbooks.Fields(second));
				more = true;
			}
		}

		Assert.Equal(expectedFirst, firstRecords);
		Assert.Equal(expectedSecond, secondRecords);

		// Once the workbook is disposed, a reader's next fill throws.
		using var third = await workbook.OpenReaderAsync(async, sheets[0], options);
		workbook.Dispose();
		await Assert.ThrowsAsync<ObjectDisposedException>(async () => _ = async ? await third.ReadAsync() : third.Read());
	}

	[Theory]
	[MemberData(nameof(FileNames))]
	public void ReadsInSegmentsAsSequentially(string file)
	{
		// ParallelEnumerate inflates the sheet on threads of its own, which read the decrypted package one at a time; an
		// .xlsb and an .xls read serially under it (recommendation 37), an .xls's fills taking the one decryptor in turn.
		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(file), Secret);
		foreach (var sheet in workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
		{
			var expected = ParallelReads.ReadSequentially(workbook, sheet, ParallelReads.NoHeader);
			foreach (var size in ParallelReads.Sizes)
			{
				ParallelReads.Force(workbook, size);
				foreach (var degree in new[] { 2, 8 })
				{
					var actual = ParallelReads.ReadInParallel(workbook, sheet, ParallelReads.NoHeader, degree);
					var difference = ParallelReads.Difference(expected, actual);
					Assert.True(difference is null, $"{sheet.Name}, segments of {size} bytes, degree {degree}: {difference}");
				}
			}
		}
	}

	[Fact]
	public void PrintsWhetherThereIsAPasswordButNotIt()
	{
		var text = new ExcelReaderOptions { Password = "s3cret!" }.ToString();

		Assert.DoesNotContain("s3cret", text);
		Assert.EndsWith(", Password = (set) }", text);
		Assert.EndsWith(", Password = (set) }", new ExcelReaderOptions { Password = "" }.ToString());
		Assert.Equal(
			"ExcelReaderOptions { Sheet = , SheetIndex = , Range = , Table = , DefinedName = , HeaderRow = , SkipHiddenRows = False, SkipHiddenColumns = False, " +
			$"FillMergedCells = False, Csv = {CsvReaderOptions.Default}, PoolStrings = True, MaxPartSize = 268435456, MaxUncompressedSize = 4294967296, ErrorCells = Text, " +
			"SignificantDigits = 15, Formulas = CachedValue, Text = Raw, Password =  }",
			ExcelReaderOptions.Default.ToString());
	}

	[Fact]
	public void PrintsEveryOption()
	{
		// The record's own PrintMembers lists its options by hand: a new one must be added to it.
		var text = ExcelReaderOptions.Default.ToString();
		var properties = typeof(ExcelReaderOptions).GetProperties(BindingFlags.Public | BindingFlags.Instance);

		Assert.Equal(18, properties.Length);
		foreach (var property in properties)
		{
			Assert.Contains($" {property.Name} = ", text);
		}
	}

	/// <summary>Reads a reader's records, each as its fields joined with <c>|</c>, and disposes it.</summary>
	/// <param name="reader">The reader.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>The records.</returns>
	private static async Task<List<string>> Records(CsvReader reader, bool async)
	{
		using (reader)
		{
			return await reader.ReadAllAsync(async);
		}
	}

	/// <summary>An import's records and errors, as text.</summary>
	/// <param name="result">The import's result.</param>
	/// <returns>Each record's kind and value, then each error.</returns>
	private static List<string> Imported(ExcelImportResult<BasicKind> result) =>
		[.. result.Records.Select(r => $"{r.Kind}={r.Value}"), .. result.Errors.Select(e => e.ToString())];

	/// <summary>Runs a call asynchronously or synchronously.</summary>
	/// <param name="async">Whether to run it asynchronously.</param>
	/// <param name="asynchronous">The asynchronous call.</param>
	/// <param name="synchronous">The synchronous call.</param>
	/// <returns>A task that completes when it has run.</returns>
	private static async Task Run(bool async, Func<ValueTask> asynchronous, Action synchronous)
	{
		if (async)
		{
			await asynchronous();
		}
		else
		{
			synchronous();
		}
	}
}
