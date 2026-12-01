using CsvHelper.Excel.Tests.Corpus;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// The corpus's encrypted workbooks (<c>Files/excel-encrypted.json</c>), read with their passwords: each package decrypts
/// to the plaintext POI decrypted it to (Phase 10's decision 43), each reads as its plain twin through the open, each needs
/// its password, and the encryptions CsvHelper.Excel doesn't decrypt throw <see cref="NotSupportedException"/> naming them.
/// The corpus suites leave the encrypted files out (<c>CorpusSets.IsCorpusWorkbook</c>): they read without a password,
/// and Excel's answers about these files are step 3's second part.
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

	public static TheoryData<string> DecryptedFileNames()
	{
		var data = new TheoryData<string>();
		foreach (var file in EncryptedFiles.Decrypted)
		{
			data.Add(file.File);
		}

		return data;
	}

	[Fact]
	public void KnowsWhichFilesItDecrypts()
	{
		// Every encrypted package but POI's four of other ciphers, chainings and hashes; the .xls wait for steps 8 and 14.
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
	[MemberData(nameof(DecryptedFiles))]
	public async Task ReadsEachWorkbookAsItsTwin(string file, bool async)
	{
		var entry = EncryptedFiles.Of(file);
		var options = new ExcelReaderOptions { Password = entry.Password };
		if (file.EndsWith(".xlsb", StringComparison.Ordinal))
		{
			// Excel's encrypted .xlsb decrypts to an .xlsb package, which step 11 reads unencrypted and step 14 reads decrypted.
			var e = await Assert.ThrowsAsync<NotSupportedException>(() => EncryptedFiles.ReadSheetsAsync(file, options, async));
			Assert.Equal(WorkbookSource.EncryptedXlsbNotRead, e.Message);

			return;
		}

		// Sync by its path; async from a stream that can't seek, whose copy is decrypted.
		List<string> records;
		if (async)
		{
			using var workbook = await ExcelWorkbook.OpenAsync(new TrickleStream(File.ReadAllBytes(CorpusFiles.PathOf(file)), 4096), options);
			records = await EncryptedFiles.ReadSheetsAsync(workbook, true);
		}
		else
		{
			records = await EncryptedFiles.ReadSheetsAsync(file, options, false);
		}

		var twin = EncryptedFiles.PlainTwin(entry);
		if (twin is null)
		{
			// Excel's saves of one cell with a long and a Unicode password: their plaintexts are checked by hash alone.
			Assert.Equal(["Sheet1!1: protected"], records);
		}
		else
		{
			Assert.Equal(await EncryptedFiles.ReadSheetsAsync(twin, null, async), records);
		}
	}

	[Theory]
	[MemberData(nameof(DecryptedFileNames))]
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
	[InlineData("encrypted/poi-agile-3des.xlsx", "3DES (ChainingModeCBC, SHA1)")]
	[InlineData("encrypted/poi-agile-rc2.xlsx", "RC2 (ChainingModeCBC, SHA1)")]
	[InlineData("encrypted/poi-agile-cfb.xlsx", "AES (ChainingModeCFB, SHA1)")]
	[InlineData("encrypted/poi-agile-md5.xlsx", "AES (ChainingModeCBC, MD5)")]
	public async Task RefusesTheEncryptionsItDoesntDecrypt(string file, string named)
	{
		var message = $"The workbook is encrypted with {named}, which CsvHelper.Excel doesn't decrypt: it decrypts AES in CBC mode with SHA-1 or SHA-2, as Excel and LibreOffice encrypt.";
		var path = CorpusFiles.PathOf(file);

		// With its password, or none: the encryption is read before any password is tried.
		Assert.Equal(message, Assert.Throws<NotSupportedException>(() => ExcelWorkbook.Open(path, new ExcelReaderOptions { Password = "secret" })).Message);
		Assert.Equal(message, (await Assert.ThrowsAsync<NotSupportedException>(async () => _ = await ExcelWorkbook.OpenAsync(path))).Message);
	}

	[Fact]
	public void KeepsTheEncryptedXlsInterimMessageUntilStep14()
	{
		// RC4, RC4 CryptoAPI and XOR are told apart by FilePass's parse, in steps 8 and 12; session K1's probe B, whose
		// FilePass follows a WriteProtect (a password to modify), is refused by name too (the plan of steps 14 to 21, rec 3).
		var xls = EncryptedFiles.All.Where(f => f.File.EndsWith(".xls", StringComparison.Ordinal)).ToList();
		Assert.Equal(10, xls.Count);
		foreach (var file in xls)
		{
			var e = Assert.Throws<NotSupportedException>(() => ExcelWorkbook.Open(CorpusFiles.PathOf(file.File), new ExcelReaderOptions { Password = file.Password }));
			Assert.Equal(WorkbookSource.EncryptedXlsNotRead, e.Message);
		}
	}
}
