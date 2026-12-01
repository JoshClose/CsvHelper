using System.Buffers.Binary;
using CsvHelper.Excel.Tests.Encryptor;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// Known answers from msoffcrypto-tool 6.1.0, an implementation that shares nothing with the library or the test encryptor
/// (its <c>xls97.py</c> and <c>rc4_cryptoapi.py</c>, over the <c>cryptography</c> package's ARC4), for what no producer's
/// file holds (step 8's review, R1 to R3):
/// <list type="bullet">
/// <item>RC4 CryptoAPI keys of 40, 56 and 128 bits. Decision 5 reads a key of 48 to 120 bits as [MS-OFFCRYPTO] 2.3.5.2 and
/// msoffcrypto-tool do, padding only a 40-bit key, where the heavy check's <c>rc4xls.py</c> pads every key under 128.</item>
/// <item>A header whose <c>KeySize</c> is 0, which is 40 bits.</item>
/// <item>The shared workbook's records that stay clear (<c>UsrExcl</c>, <c>FileLock</c>, <c>RRDInfo</c>, <c>RRDHead</c>).</item>
/// </list>
/// Each stream is the test encryptor's, seeded, and pinned here by its SHA-256. msoffcrypto-tool decrypted each one offline
/// to the plain stream it was made from: its <c>FilePass</c> blanked, then taken out with the offsets moved back
/// (<c>p\checks8\msoff.py</c> and <c>msoff.txt</c>, 2026-11-30). The library must decrypt each to the same bytes, so a
/// reading the encryptor and the library share can't pass here unless msoffcrypto-tool reads it so too.
/// </summary>
public class XlsKnownAnswerTests
{
	/// <summary>msoffcrypto-tool's decryption of <c>excel/basic.xls</c>'s stream encrypted with each key size: the plain stream, its <c>FilePass</c> blanked.</summary>
	private const string BasicDecrypted = "ca469d74c5ac7f3819b1553bec65fb2bb3f9db0385de1d732d68781946001ca4";

	[Theory]
	[InlineData(40, "d19be2119a1f883889cdb1a4aeedb36c510cbad09b93fc3afe0633c7628f6012")]
	[InlineData(56, "687a53ba4c3b392d2d2003d9356e1a8c9680c1b97a5837b3bf85d62851fe9854")]
	[InlineData(128, "a6fb97441b1326798c999cb2d09b2416de17c5e8dbaef2e468efa5c9f7677a34")]
	public async Task DecryptsEachKeySizeAsMsoffcryptoToolDoes(int bits, string ciphertext)
	{
		var plain = await XlsWorkbooks.ReadAsync("excel/basic.xls", false);
		var encrypted = (TestEncryptor.ExcelXls with { KeyBits = bits }).EncryptWorkbook(plain, "secret");
		Assert.Equal(ciphertext, EncryptedFiles.Sha256(encrypted));
		Assert.Equal(bits, XlsEncryption.Parse(XlsWorkbooks.FilePassBody(encrypted)).KeyBits);
		var decrypted = Decrypt(encrypted);
		Assert.Equal(BasicDecrypted, EncryptedFiles.Sha256(XlsWorkbooks.Blanked(decrypted)));
		Assert.Equal(plain, XlsWorkbooks.Plain(decrypted));
	}

	[Fact]
	public async Task DecryptsAKeySizeOf0As40Bits()
	{
		// The 40-bit stream with its header's KeySize (the FilePass body's bytes 30 to 33) set to 0, which means 40 bits: the
		// same keys, so the same verifier, and the same plaintext.
		var plain = await XlsWorkbooks.ReadAsync("excel/basic.xls", false);
		var encrypted = (TestEncryptor.ExcelXls with { KeyBits = 40 }).EncryptWorkbook(plain, "secret");
		var filePass = XlsWorkbooks.Records(encrypted)[1];
		Assert.Equal(40u, BinaryPrimitives.ReadUInt32LittleEndian(encrypted.AsSpan(filePass.BodyOffset + 30)));
		BinaryPrimitives.WriteUInt32LittleEndian(encrypted.AsSpan(filePass.BodyOffset + 30), 0);
		Assert.Equal("abfee669865710db357cee496a878257822a3cd774f3bd1fa8aa5f2b32724fb1", EncryptedFiles.Sha256(encrypted));

		Assert.Equal(40, XlsEncryption.Parse(XlsWorkbooks.FilePassBody(encrypted)).KeyBits);
		var decrypted = Decrypt(encrypted);
		Assert.Equal(BasicDecrypted, EncryptedFiles.Sha256(XlsWorkbooks.Blanked(decrypted)));
		Assert.Equal(plain, XlsWorkbooks.Plain(decrypted));
		Assert.True(Assert.Throws<ExcelPasswordException>(() => XlsEncryption.Unlock(XlsWorkbooks.FilePassBody(encrypted), "wrong")).PasswordGiven);
	}

	[Theory]
	[InlineData("RC4 CryptoAPI", "711c20c60bba6fbca7d52564db09668e7ee4b1dda5f17ccb9f9f4640ebf1a1bd", "e2d87093af469f768b52b7947512b3ccccb3e202aea65629306e2cb01d1e84e6")]
	[InlineData("binary RC4", "b45aaa1862f2a8fcd72b291569edb523491ae97e6db1b192c90d0695aa031954", "a47a092eb756406a115de26b13d2e71ab3603948c1363deda5eb79dc3ab87075")]
	public void LeavesTheClearRecordsClearAsMsoffcryptoToolDoes(string kind, string ciphertext, string decryptedSha256)
	{
		// Every record [MS-XLS] 2.2.10 leaves clear, the shared workbook's four that no corpus file has among them, and a
		// BoundSheet8, in a stream that crosses blocks.
		var plain = XlsWorkbooks.ClearRecordsStream();
		var encryptor = kind == "binary RC4" ? TestEncryptor.LibreOfficeXls : TestEncryptor.ExcelXls;
		var encrypted = encryptor.EncryptWorkbook(plain, "secret");
		Assert.Equal(ciphertext, EncryptedFiles.Sha256(encrypted));
		var decrypted = Decrypt(encrypted);
		Assert.Equal(decryptedSha256, EncryptedFiles.Sha256(XlsWorkbooks.Blanked(decrypted)));
		Assert.Equal(plain, XlsWorkbooks.Plain(decrypted));
	}

	/// <summary>A stream decrypted by the library, its password <c>secret</c>.</summary>
	/// <param name="encrypted">The encrypted stream.</param>
	/// <returns>The decrypted stream, its <c>FilePass</c> in place.</returns>
	private static byte[] Decrypt(byte[] encrypted)
	{
		using var decryptor = XlsEncryption.Unlock(XlsWorkbooks.FilePassBody(encrypted), "secret");

		return XlsWorkbooks.Decrypt(encrypted, decryptor);
	}
}
