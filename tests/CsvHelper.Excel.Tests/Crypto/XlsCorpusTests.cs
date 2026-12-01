namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// The corpus's encrypted <c>.xls</c> (<c>Files/excel-encrypted.json</c>), decrypted through the tests' own walk of their
/// <c>Workbook</c> streams (<see cref="XlsWorkbooks"/>), apart from step 12's reader: each stream decrypts to the bytes
/// msoffcrypto-tool decrypted it to (with its <c>FilePass</c> blanked, as that tool writes it), and each with a plain twin
/// to the twin's stream, record for record, but for the bytes its producer left uninitialized or encrypted against the
/// rules; each needs its password, but Excel's default password's; and XOR obfuscation is refused by name. The open reads
/// them from step 14 (<see cref="EncryptedCorpusTests"/>, and the binary formats' corpus suites).
/// </summary>
public class XlsCorpusTests
{
	public static TheoryData<string, bool> DecryptedFiles()
	{
		var data = new TheoryData<string, bool>();
		foreach (var file in EncryptedFiles.DecryptedXls)
		{
			data.Add(file.File, false);
			data.Add(file.File, true);
		}

		return data;
	}

	public static TheoryData<string> DecryptedFileNames()
	{
		var data = new TheoryData<string>();
		foreach (var file in EncryptedFiles.DecryptedXls)
		{
			data.Add(file.File);
		}

		return data;
	}

	[Fact]
	public void KnowsWhichFilesItDecrypts()
	{
		Assert.Equal(
			[
				"encrypted/excel-long.xls", "encrypted/excel-modify.xls", "encrypted/excel-unicode.xls", "encrypted/excel-velvet.xls", "encrypted/excel.xls",
				"encrypted/libreoffice-chart.xls", "encrypted/libreoffice.xls", "encrypted/poi-cryptoapi.xls", "encrypted/poi-rc4.xls",
			],
			EncryptedFiles.DecryptedXls.Select(f => f.File).OrderBy(f => f, StringComparer.Ordinal));
		Assert.All(EncryptedFiles.DecryptedXls, f => Assert.Matches("^[0-9a-f]{64}$", f.Workbook));
	}

	[Theory]
	[MemberData(nameof(DecryptedFiles))]
	public async Task DecryptsEachStreamAsMsoffcryptoToolDoes(string file, bool async)
	{
		var entry = EncryptedFiles.Of(file);
		var stream = await XlsWorkbooks.ReadAsync(file, async);
		using var decryptor = XlsEncryption.Unlock(XlsWorkbooks.FilePassBody(stream), entry.Password);
		Assert.Equal(entry.Workbook, EncryptedFiles.Sha256(XlsWorkbooks.Blanked(XlsWorkbooks.Decrypt(stream, decryptor))));
	}

	[Theory]
	[InlineData("encrypted/excel.xls", true, 128)]
	[InlineData("encrypted/excel-long.xls", true, 128)]
	[InlineData("encrypted/excel-unicode.xls", true, 128)]
	[InlineData("encrypted/excel-modify.xls", true, 128)]
	[InlineData("encrypted/poi-cryptoapi.xls", true, 40)]
	[InlineData("encrypted/excel-velvet.xls", false, 128)]
	[InlineData("encrypted/libreoffice.xls", false, 128)]
	[InlineData("encrypted/libreoffice-chart.xls", false, 128)]
	[InlineData("encrypted/poi-rc4.xls", false, 128)]
	public async Task ReadsEachProducersFilePass(string file, bool cryptoApi, int keyBits)
	{
		var encryption = XlsEncryption.Parse(XlsWorkbooks.FilePassBody(await XlsWorkbooks.ReadAsync(file, false)));
		Assert.Equal(cryptoApi, encryption.IsCryptoApi);
		Assert.Equal(keyBits, encryption.KeyBits);
		Assert.Equal(cryptoApi ? "RC4 CryptoAPI, " + keyBits + "-bit" : "binary RC4", EncryptedFiles.Of(file).Encryption);
	}

	[Theory]
	[InlineData("encrypted/excel.xls", "excel/basic.xls", new[] { "0x1025 at 52790: 28-29", "0x1025 at 52938: 28-29" })]
	[InlineData("encrypted/libreoffice.xls", "libreoffice/typed.xls", new string[0])]
	[InlineData("encrypted/poi-cryptoapi.xls", "poi/hssf.xls", new string[0])]
	[InlineData("encrypted/poi-rc4.xls", "poi/hssf.xls", new string[0])]
	[InlineData(
		"encrypted/libreoffice-chart.xls",
		"libreoffice/basic.xls",
		new[] { "0x0809 at 38994: 0-15", "0x101D at 39393: 2-17", "0x101E at 39453: 4-19", "0x101D at 39519: 2-17", "0x101E at 39597: 4-19", "0x1014 at 39741: 0-15" })]
	public async Task DecryptsToItsTwinRecordForRecord(string file, string twin, string[] differences)
	{
		// Excel's twin is the same workbook saved again: two of its chart's text records hold bytes Excel leaves
		// uninitialized. LibreOffice encrypts its chart's BOF, which stays clear, and leaves 16 bytes of each of its chart's
		// Axis, Tick and ChartFormat records clear, which are encrypted (decision 20): those decrypt to other bytes.
		var entry = EncryptedFiles.Of(file);
		Assert.Equal(twin, entry.Twin);
		var stream = await XlsWorkbooks.ReadAsync(file, false);
		using var decryptor = XlsEncryption.Unlock(XlsWorkbooks.FilePassBody(stream), entry.Password);
		var plain = XlsWorkbooks.Plain(XlsWorkbooks.Decrypt(stream, decryptor));
		var twinStream = await XlsWorkbooks.ReadAsync(twin, false);
		Assert.Equal(differences, XlsWorkbooks.Differences(plain, twinStream));
		if (differences.Length == 0)
		{
			Assert.Equal(twinStream, plain);
		}
	}

	[Theory]
	[MemberData(nameof(DecryptedFileNames))]
	public async Task NeedsItsPassword(string file)
	{
		var entry = EncryptedFiles.Of(file);
		var filePass = XlsWorkbooks.FilePassBody(await XlsWorkbooks.ReadAsync(file, false));
		XlsEncryption.Unlock(filePass, entry.Password).Dispose();
		if (entry.OpensWithout)
		{
			// Excel's default password encrypts it: it opens with none, and with any other.
			Assert.Equal(EncryptedPackage.DefaultPassword, entry.Password);
			foreach (var password in new[] { null, "", "wrong", "secret" })
			{
				XlsEncryption.Unlock(filePass, password).Dispose();
			}

			return;
		}

		var none = Assert.Throws<ExcelPasswordException>(() => XlsEncryption.Unlock(filePass, null));
		Assert.False(none.PasswordGiven);
		Assert.Equal(EncryptedPackage.NeedsPassword, none.Message);
		foreach (var wrong in new[] { "wrong", "", entry.Password + "x", entry.Password.Substring(1), EncryptedPackage.DefaultPassword })
		{
			var e = Assert.Throws<ExcelPasswordException>(() => XlsEncryption.Unlock(filePass, wrong));
			Assert.True(e.PasswordGiven);
			Assert.Equal(EncryptedPackage.WrongPassword, e.Message);
		}
	}

	[Fact]
	public async Task RefusesXorObfuscationByName()
	{
		var entry = EncryptedFiles.Of("encrypted/xor-encryption-abc.xls");
		Assert.Equal("XOR obfuscation", entry.Encryption);
		var filePass = XlsWorkbooks.FilePassBody(await XlsWorkbooks.ReadAsync(entry.File, false));
		Assert.Equal(XlsEncryption.XorNotDecrypted, Assert.Throws<NotSupportedException>(() => XlsEncryption.Parse(filePass)).Message);
		Assert.Equal(XlsEncryption.XorNotDecrypted, Assert.Throws<NotSupportedException>(() => XlsEncryption.Unlock(filePass, entry.Password)).Message);
		Assert.Equal(XlsEncryption.XorNotDecrypted, Assert.Throws<NotSupportedException>(() => XlsEncryption.Unlock(filePass, null)).Message);
	}
}
