using CsvHelper.Excel.Tests.Corpus;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// The corpus's encrypted workbooks (<c>Files/excel-encrypted.json</c>), read with their passwords: each package decrypts
/// to the plaintext POI decrypted it to (Phase 10's decision 43), each package and each <c>.xls</c> of RC4 reads as its
/// plain twin through the open (an <c>.xlsb</c> and the <c>.xls</c> from step 14), each needs its password, and the
/// encryptions CsvHelper.Excel doesn't decrypt throw <see cref="NotSupportedException"/> naming them (XOR obfuscation's in
/// <c>PasswordTests</c>). The corpus suites leave the encrypted files out (<c>CorpusSets.IsCorpusWorkbook</c>); the binary
/// formats' suites read the encrypted <c>.xls</c> and <c>.xlsb</c> against Excel's answers with their passwords, and the
/// corpus-wide sweeps the encrypted <c>.xls</c> among the binary workbooks (<c>CorpusFiles.Binaries</c>); the packages are
/// read against Excel's answers and ExcelDataReader in classes of their own (<see cref="EncryptedAnswersTests"/>,
/// <see cref="EncryptedOracleTests"/>), since an agile open spins (Phase 10's step 17b).
/// </summary>
public class EncryptedCorpusTests
{
	public static TheoryData<string, bool> DecryptedFiles()
	{
		var data = new TheoryData<string, bool>();
		foreach (var file in EncryptedFiles.Decrypted)
		{
			data.Add(file.File, false);
			data.Add(file.File, true);
		}

		return data;
	}

	public static TheoryData<string, bool> ReadableFiles()
	{
		var data = new TheoryData<string, bool>();
		foreach (var file in EncryptedFiles.Decrypted.Concat(EncryptedFiles.DecryptedXls))
		{
			data.Add(file.File, false);
			data.Add(file.File, true);
		}

		return data;
	}

	public static TheoryData<string> ReadableFileNames()
	{
		var data = new TheoryData<string>();
		foreach (var file in EncryptedFiles.Decrypted.Concat(EncryptedFiles.DecryptedXls))
		{
			data.Add(file.File);
		}

		return data;
	}

	[Fact]
	public void KnowsWhichFilesItDecrypts()
	{
		// Every encrypted package but POI's four of other ciphers, chainings and hashes; the .xls are XlsCorpusTests'.
		Assert.Equal(
			[
				"encrypted/excel-long.xlsx", "encrypted/excel-unicode.xlsx", "encrypted/excel.xlsb", "encrypted/libreoffice.xlsx", "encrypted/msoffcrypto.xlsx",
				"encrypted/poi-agile-aes128-sha1.xlsx", "encrypted/poi-agile-aes192-sha256.xlsx", "encrypted/poi-agile-aes256-sha384.xlsx",
				"encrypted/poi-standard-aes128.xlsx", "encrypted/poi-standard-aes256.xlsx", "encrypted/poi-tiny-agile.xlsx", "encrypted/velvetsweatshop.xlsx",
				"encrypted/windows-v3.xlsx", "encrypted/windows-v4.xlsx", "excel/encrypted.xlsx",
			],
			EncryptedFiles.Decrypted.Select(f => f.File).OrderBy(f => f, StringComparer.Ordinal));
		Assert.Equal(
			["encrypted/poi-agile-3des.xlsx", "encrypted/poi-agile-cfb.xlsx", "encrypted/poi-agile-md5.xlsx", "encrypted/poi-agile-rc2.xlsx"],
			EncryptedFiles.Refused.Select(f => f.File).OrderBy(f => f, StringComparer.Ordinal));
	}

	[Theory]
	[MemberData(nameof(DecryptedFiles))]
	public async Task DecryptsEachPackageToItsRecordedPlaintext(string file, bool async)
	{
		var entry = EncryptedFiles.Of(file);
		var plaintext = await EncryptedFiles.DecryptAsync(File.ReadAllBytes(CorpusFiles.PathOf(file)), entry.Password, async);

		// POI's plaintext, the oracle of every file (decision 43); and for a producer's encryption of known bytes, the twin's.
		Assert.Equal(entry.Plaintext, EncryptedFiles.Sha256(plaintext));
		if (entry.Relation == "bytes")
		{
			Assert.Equal(entry.TwinSha256, EncryptedFiles.Sha256(plaintext));
			Assert.Equal(File.ReadAllBytes(CorpusFiles.PathOf(entry.Twin!)), plaintext);
		}
	}

	[Theory]
	[MemberData(nameof(ReadableFiles))]
	public async Task ReadsEachWorkbookAsItsTwin(string file, bool async)
	{
		// Excel's encrypted .xlsb decrypts to an .xlsb package, and an .xls's stream decrypts record by record as it is read,
		// each read as its format from step 14; LibreOffice's chart, which Excel refuses (decision 20), reads as its twin.
		var entry = EncryptedFiles.Of(file);
		var options = new ExcelReaderOptions { Password = entry.Password };

		// Sync by its path; async from a stream that can't seek, whose copy is decrypted.
		using var workbook = async
			? await ExcelWorkbook.OpenAsync(new TrickleStream(File.ReadAllBytes(CorpusFiles.PathOf(file)), 4096), options)
			: ExcelWorkbook.Open(CorpusFiles.PathOf(file), options);
		Assert.Equal(Path.GetExtension(file) switch { ".xls" => ExcelFileFormat.Xls, ".xlsb" => ExcelFileFormat.Xlsb, _ => ExcelFileFormat.Xlsx }, workbook.Format);
		var records = await EncryptedFiles.ReadSheetsAsync(workbook, async);

		var twin = EncryptedFiles.PlainTwin(entry);
		if (twin is null)
		{
			// Excel's saves of one cell with a long and a Unicode password, of a cell with its default password, and of one
			// with a password to modify too (session K1's probe B): their plaintexts are checked by hash alone.
			Assert.Equal(["Sheet1!1: protected"], records);
		}
		else if (Path.GetExtension(twin) == Path.GetExtension(file))
		{
			Assert.Equal(await EncryptedFiles.ReadSheetsAsync(twin, null, async), records);
		}
		else
		{
			// Excel's .xlsb of basic.xlsx: an .xlsb's numbers read as their shortest text (decision 27), so its cells are
			// compared with the twin's by kind and value, and its text with Excel's own .xlsb save of the twin.
			var ours = CorpusFiles.Read(file, out var date1904);
			var theirs = CorpusFiles.Read(twin, out var twinDate1904);
			Assert.Equal(twinDate1904, date1904);
			Assert.Equal(theirs.Keys.OrderBy(k => k, StringComparer.Ordinal), ours.Keys.OrderBy(k => k, StringComparer.Ordinal));
			Assert.Empty(CorpusFiles.Differences(ours, theirs, ours.Keys));
			var save = ((IEnumerable<object?[]>)Xlsb.XlsbWorkbookTests.Twins).Single(t => (string)t[1]! == twin)[0]!;
			Assert.Equal(await EncryptedFiles.ReadSheetsAsync((string)save, null, async), records);
		}
	}

	[Theory]
	[MemberData(nameof(ReadableFileNames))]
	public async Task NeedsItsPassword(string file)
	{
		var entry = EncryptedFiles.Of(file);
		var path = CorpusFiles.PathOf(file);
		if (entry.OpensWithout)
		{
			// Excel's default password opens it, with no password or a wrong one, as Excel opens it.
			Assert.NotEmpty(await EncryptedFiles.ReadSheetsAsync(file, null, true));
			Assert.NotEmpty(await EncryptedFiles.ReadSheetsAsync(file, new ExcelReaderOptions { Password = "wrong" }, false));

			return;
		}

		var none = await Assert.ThrowsAsync<ExcelPasswordException>(async () => _ = await ExcelWorkbook.OpenAsync(path));
		Assert.False(none.PasswordGiven);
		Assert.Equal(EncryptedPackage.NeedsPassword, none.Message);

		var wrong = Assert.Throws<ExcelPasswordException>(() => ExcelWorkbook.Open(path, new ExcelReaderOptions { Password = entry.Password + "x" }));
		Assert.True(wrong.PasswordGiven);
		Assert.Equal(EncryptedPackage.WrongPassword, wrong.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task OpensAWorkbookWithAPasswordToModifyByItsPasswordToOpenAlone(bool async)
	{
		// Session K1's probe B, Excel's save with "secret" to open and "modify" to modify. The password to modify guards a save
		// over the file, not its reading: Excel keeps its hash in the FileSharing record, which the FilePass's keys encrypt,
		// and opens the file read-only with the password to open. So the open takes that password alone, and the password to
		// modify, given as the password, is a wrong one.
		const string file = "encrypted/excel-modify.xls";
		var entry = CsvHelper.Excel.Corpus.Encrypted.Find(file)!;
		Assert.Equal("modify", entry.WritePassword);
		var path = CorpusFiles.PathOf(file);
		Assert.Equal(["Sheet1!1: protected"], await EncryptedFiles.ReadSheetsAsync(file, new ExcelReaderOptions { Password = entry.Password }, async));

		var options = new ExcelReaderOptions { Password = entry.WritePassword };
		var e = async
			? await Assert.ThrowsAsync<ExcelPasswordException>(async () => _ = await ExcelWorkbook.OpenAsync(path, options))
			: Assert.Throws<ExcelPasswordException>(() => ExcelWorkbook.Open(path, options));
		Assert.True(e.PasswordGiven);
		Assert.Equal(EncryptedPackage.WrongPassword, e.Message);
	}

	[Theory]
	[InlineData("encrypted/poi-agile-3des.xlsx", "3DES (ChainingModeCBC, SHA1)")]
	[InlineData("encrypted/poi-agile-rc2.xlsx", "RC2 (ChainingModeCBC, SHA1)")]
	[InlineData("encrypted/poi-agile-cfb.xlsx", "AES (ChainingModeCFB, SHA1)")]
	[InlineData("encrypted/poi-agile-md5.xlsx", "AES (ChainingModeCBC, MD5)")]
	public async Task RefusesTheEncryptionsItDoesntDecrypt(string file, string named)
	{
		var message = $"The workbook is encrypted with {named}, which CsvHelper.Excel doesn't decrypt: it decrypts AES in CBC mode with SHA-1 or SHA-2, as Excel, Apache POI and msoffcrypto-tool encrypt.";
		var path = CorpusFiles.PathOf(file);

		// With its password, or none: the encryption is read before any password is tried.
		Assert.Equal(message, Assert.Throws<NotSupportedException>(() => ExcelWorkbook.Open(path, new ExcelReaderOptions { Password = "secret" })).Message);
		Assert.Equal(message, (await Assert.ThrowsAsync<NotSupportedException>(async () => _ = await ExcelWorkbook.OpenAsync(path))).Message);
	}
}
