using System.Buffers.Binary;
using CsvHelper.Excel.Tests.Corpus;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// Agile encryption's descriptor (<see cref="AgileEncryption"/>), through the open, over Excel's <c>encrypted.xlsx</c>
/// and POI's SHA-1 file made again with their descriptors changed: every parameter checked before any hashing, each
/// refusal with its message (<see cref="InvalidDataException"/> for damage, <see cref="NotSupportedException"/> for
/// what isn't decrypted), a damaged descriptor's and XML it can't read refused by the asynchronous open as by the
/// synchronous one; what it skips (a certificate's key encryptor, other elements and attributes); <c>SHA-1</c> as the
/// spec spells it; and the integrity check, required, which a change anywhere in the package fails.
/// </summary>
public class AgileEncryptionTests
{
	/// <summary>Excel's encrypted workbook, whose descriptor is Excel's: AES-256, SHA-512, the password <c>secret</c>.</summary>
	private const string Excel = "excel/encrypted.xlsx";

	/// <summary>The start of every message of a damaged descriptor.</summary>
	private const string Damaged = "The workbook's EncryptionInfo is damaged: ";

	/// <summary>The password key encryptor's element, as Excel prefixes it.</summary>
	private const string Encryptor = "p:encryptedKey";

	public static TheoryData<string, string> DamagedCases()
	{
		var data = new TheoryData<string, string>();
		foreach (var name in Changes.Keys)
		{
			data.Add(name, Changes[name].Message);
		}

		return data;
	}

	/// <summary>Each change to Excel's descriptor that breaks the schema, AES's sizes or the integrity rule, and its message.</summary>
	private static Dictionary<string, (Func<string, string> Change, string Message)> Changes { get; } = new()
	{
		["keyData's key size"] = (x => Set(x, "keyData", "keyBits", "100"), Damaged + "keyData's keyBits is 100, where AES's are 128, 192 or 256."),
		["the encryptor's key size"] = (x => Set(x, Encryptor, "keyBits", "512"), Damaged + "the password's encryptedKey's keyBits is 512, where AES's are 128, 192 or 256."),
		["keyData's block"] = (x => Set(x, "keyData", "blockSize", "8"), Damaged + "keyData's blockSize is 8, where AES's is 16."),
		["the encryptor's block"] = (x => Set(x, Encryptor, "blockSize", "32"), Damaged + "the password's encryptedKey's blockSize is 32, where AES's is 16."),
		["keyData's hash size"] = (x => Set(x, "keyData", "hashSize", "20"), Damaged + "keyData's hashSize is 20, where SHA512's is 64."),
		["the encryptor's hash size"] = (x => Set(x, Encryptor, "hashSize", "65"), Damaged + "the password's encryptedKey's hashSize is 65, where SHA512's is 64."),
		["no salt"] = (x => Set(x, Encryptor, "saltSize", "0"), Damaged + "the password's encryptedKey's saltSize is 0, outside the schema's 1 to 65536."),
		["a salt past the schema"] = (x => Set(x, "keyData", "saltSize", "65537"), Damaged + "keyData's saltSize is 65537, outside the schema's 1 to 65536."),
		["a salt of another size"] = (x => Set(x, "keyData", "saltSize", "15"), Damaged + "keyData's saltValue has 16 bytes, where its saltSize says 15."),
		["a spin past the schema"] = (x => Set(x, Encryptor, "spinCount", "10000001"), Damaged + "the password's encryptedKey's spinCount is 10000001, more than the 10000000 the schema allows."),
		["a negative spin"] = (x => Set(x, Encryptor, "spinCount", "-1"), Damaged + "the password's encryptedKey's spinCount is \"-1\", which is not a number of 0 to 2147483647."),
		["a spin past 32 bits"] = (x => Set(x, Encryptor, "spinCount", "99999999999"), Damaged + "the password's encryptedKey's spinCount is \"99999999999\", which is not a number of 0 to 2147483647."),
		["no spin"] = (x => Remove(x, Encryptor, "spinCount"), Damaged + "the password's encryptedKey has no spinCount."),
		["no salt value"] = (x => Remove(x, "keyData", "saltValue"), Damaged + "keyData has no saltValue."),
		["no cipher"] = (x => Remove(x, "keyData", "cipherAlgorithm"), Damaged + "keyData has no cipherAlgorithm."),
		["a salt not in base64"] = (x => Set(x, "keyData", "saltValue", "!!!!"), Damaged + "keyData's saltValue is not base64."),
		["a key value of a block and a half"] = (x => Set(x, Encryptor, "encryptedKeyValue", Bytes(24)), Damaged + "the password's encryptedKey's encryptedKeyValue has 24 bytes, where it needs whole blocks of 16 bytes, and at least 32."),
		["a key value shorter than the key"] = (x => Set(x, Encryptor, "encryptedKeyValue", Bytes(16)), Damaged + "the password's encryptedKey's encryptedKeyValue has 16 bytes, where it needs whole blocks of 16 bytes, and at least 32."),
		["a verifier hash shorter than the hash"] = (x => Set(x, Encryptor, "encryptedVerifierHashValue", Bytes(48)), Damaged + "the password's encryptedKey's encryptedVerifierHashValue has 48 bytes, where it needs whole blocks of 16 bytes, and at least 64."),
		["no verifier input"] = (x => Set(x, Encryptor, "encryptedVerifierHashInput", ""), Damaged + "the password's encryptedKey's encryptedVerifierHashInput has 0 bytes, where it needs whole blocks of 16 bytes, and at least 16."),
		["an HMAC key shorter than the hash"] = (x => Set(x, "dataIntegrity", "encryptedHmacKey", Bytes(32)), Damaged + "dataIntegrity's encryptedHmacKey has 32 bytes, where it needs whole blocks of 16 bytes, and at least 64."),
		["an HMAC value not of whole blocks"] = (x => Set(x, "dataIntegrity", "encryptedHmacValue", Bytes(65)), Damaged + "dataIntegrity's encryptedHmacValue has 65 bytes, where it needs whole blocks of 16 bytes, and at least 64."),
		["no integrity"] = (x => RemoveElement(x, "dataIntegrity"), Damaged + "its agile encryption has no dataIntegrity, the integrity check every producer writes, so the package can't be checked."),
		["no keyData"] = (x => RemoveElement(x, "keyData"), Damaged + "it has no keyData."),
		["no key encryptors"] = (x => x.Substring(0, x.IndexOf("<keyEncryptors>", StringComparison.Ordinal)) + "</encryption>", Damaged + "it has no key encryptor for a password."),
	};

	[Theory]
	[MemberData(nameof(DamagedCases))]
	public async Task RefusesADamagedDescriptorBeforeAnyHashing(string name, string message)
	{
		var bytes = await EncryptedFiles.WithDescriptorAsync(Excel, Changes[name].Change);

		// With a spin of 100,000 of SHA-512 each password costs tens of milliseconds; none is tried.
		var e = Assert.Throws<InvalidDataException>(() => ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = "secret" }));

		Assert.Equal(message, e.Message);

		// The asynchronous open refuses it alike, from a seekable stream and from a copy of one that can't seek: the same
		// type and the same message (Phase 10's summary: a spin past the bound was refused on the synchronous open alone).
		foreach (var stream in new Stream[] { new MemoryStream(bytes), new TrickleStream(bytes, 4096) })
		{
			var asynchronous = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = await ExcelWorkbook.OpenAsync(stream, new ExcelReaderOptions { Password = "secret" }));
			Assert.Equal(e.Message, asynchronous.Message);
		}
	}

	[Theory]
	[InlineData("keyData", "cipherAlgorithm", "DES", "DES (ChainingModeCBC, SHA512)")]
	[InlineData(Encryptor, "cipherChaining", "ChainingModeCFB", "AES (ChainingModeCFB, SHA512)")]
	[InlineData("keyData", "hashAlgorithm", "sha512", "AES (ChainingModeCBC, sha512)")]
	[InlineData(Encryptor, "hashAlgorithm", "RIPEMD160", "AES (ChainingModeCBC, RIPEMD160)")]
	[InlineData("keyData", "hashAlgorithm", "MD5", "AES (ChainingModeCBC, MD5)")]
	[InlineData("keyData", "cipherAlgorithm", "A&#x9;B", "A\\x09B (ChainingModeCBC, SHA512)")]
	public async Task NamesWhatItDoesntDecrypt(string element, string attribute, string value, string named)
	{
		var bytes = await EncryptedFiles.WithDescriptorAsync(Excel, x => Set(x, element, attribute, value));

		var e = Assert.Throws<NotSupportedException>(() => ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = "secret" }));

		Assert.Equal($"The workbook is encrypted with {named}, which CsvHelper.Excel doesn't decrypt: it decrypts AES in CBC mode with SHA-1 or SHA-2, as Excel, Apache POI and msoffcrypto-tool encrypt.", e.Message);
	}

	[Fact]
	public async Task ShowsAtMost64CharactersOfANameFromTheFile()
	{
		var bytes = await EncryptedFiles.WithDescriptorAsync(Excel, x => Set(x, "keyData", "cipherAlgorithm", new string('C', 100)));

		var e = Assert.Throws<NotSupportedException>(() => ExcelWorkbook.Open(new MemoryStream(bytes)));

		Assert.StartsWith($"The workbook is encrypted with {new string('C', 64)}... (ChainingModeCBC, SHA512), which", e.Message);
	}

	[Theory]
	[InlineData("a password's key encryptor without its encryptedKey", "its password's keyEncryptor has no encryptedKey.")]
	[InlineData("a password's key encryptor without its encryptedKey, beside a certificate's", "its password's keyEncryptor has no encryptedKey.")]
	[InlineData("a key encryptor without a uri", "it has no key encryptor for a password.")]
	[InlineData("a key encryptor of another uri", "it has no key encryptor for a password.")]
	public async Task RefusesAKeyEncryptorOfNoPasswordAsDamage(string name, string detail)
	{
		// Only a certificate's key encryptor, alone, is what CsvHelper.Excel doesn't decrypt; anything else is damage.
		var certificate = "<keyEncryptor uri=\"http://schemas.microsoft.com/office/2006/keyEncryptor/certificate\"><c:encryptedKey encryptedKeyValue=\"AAAA\"/></keyEncryptor>";
		var bytes = await EncryptedFiles.WithDescriptorAsync(Excel, x =>
		{
			var start = x.IndexOf("<keyEncryptor ", StringComparison.Ordinal);
			var end = x.IndexOf("</keyEncryptors>", StringComparison.Ordinal);
			var encryptors = name switch
			{
				"a password's key encryptor without its encryptedKey" => "<keyEncryptor uri=\"" + AgileEncryption.PasswordUri + "\"><other/></keyEncryptor>",
				"a key encryptor without a uri" => "<keyEncryptor><p:encryptedKey spinCount=\"1\"/></keyEncryptor>",
				"a key encryptor of another uri" => "<keyEncryptor uri=\"http://example.com/other\"><p:encryptedKey spinCount=\"1\"/></keyEncryptor>",
				_ => certificate + "<keyEncryptor uri=\"" + AgileEncryption.PasswordUri + "\"/>",
			};

			return x.Substring(0, start) + encryptors + x.Substring(end);
		});

		var e = Assert.Throws<InvalidDataException>(() => ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = "secret" }));

		Assert.Equal(Damaged + detail, e.Message);
	}

	[Fact]
	public async Task KnowsExcelForMacsSplitFromItsEncryptionInfo()
	{
		// Decision 10's known answer, from a real Office file: the EncryptionInfo of Excel for Mac 15.03's file in Apache
		// POI's test data (60320-protected.xlsx, POI commit 81ab5262, Apache License 2.0; its package names people, so it
		// stays out, but this stream holds crypto parameters only), whose keyData is AES-128 and SHA-1 under a password key
		// encryptor of AES-256 and SHA-512. The secret key and the HMAC key are the third decryptor's of Phase 10's check
		// (heavy\p10-poi-crypto\analyze.py, through p\checks\mac.py), which verified the HMAC over the whole package.
		var info = Convert.FromBase64String(string.Concat(MacEncryptionInfo));
		var encryption = EncryptedPackage.Parse(info, Package.Packages.Limits);
		Assert.Null(encryption.TryUnlock("Test001!", CancellationToken.None));

		// The password unlocks it only through the key encryptor's own hash, key size and salt.
		using var key = encryption.TryUnlock("Test001!!", CancellationToken.None);
		Assert.NotNull(key);

		// The HMAC key decrypts, with keyData's hash and salt for its IV and the secret key cut to keyData's 16 bytes, to the
		// recorded key: the first 20 bytes (SHA-1's) of 32.
		var descriptor = System.Xml.Linq.XDocument.Parse(EncryptedFiles.Descriptor(info)).Root!;
		var encryptedHmacKey = Convert.FromBase64String((string)descriptor.Elements().Single(e => e.Name.LocalName == "dataIntegrity").Attribute("encryptedHmacKey")!);
		var hmacKey = new byte[32];
		key!.Decrypt([0x5F, 0xB2, 0xAD, 0x01, 0x0C, 0xB9, 0xE1, 0xF6], encryptedHmacKey, 32, hmacKey);
		Assert.Equal("973b7705c665bf76746c74bbb6d5320c21154064", Hex(hmacKey.AsSpan(0, 20)));
		Assert.Equal(new byte[12], hmacKey.AsSpan(20).ToArray());

		// The recorded secret key decrypts the same bytes alike: the library's secret key is it.
		using var cipher = new BlockCipher(FromHex("f19900fe12f8d3b684c6f848942f4697"));
		using var sha1 = System.Security.Cryptography.SHA1.Create();
		var salt = Convert.FromBase64String((string)descriptor.Elements().Single(e => e.Name.LocalName == "keyData").Attribute("saltValue")!);
		var iv = sha1.ComputeHash([.. salt, 0x5F, 0xB2, 0xAD, 0x01, 0x0C, 0xB9, 0xE1, 0xF6]).AsSpan(0, 16).ToArray();
		var expected = new byte[32];
		cipher.DecryptCbc(iv, encryptedHmacKey, 0, 32, expected, 0);
		Assert.Equal(expected, hmacKey);
	}

	[Fact]
	public async Task CancelsTheIntegrityPass()
	{
		var (info, package) = await EncryptedFiles.StreamsAsync(Excel);
		var encryption = EncryptedPackage.Parse(info, Package.Packages.Limits);
		using var key = encryption.TryUnlock("secret", CancellationToken.None)!;
		using var canceled = new CancellationTokenSource();
		canceled.Cancel();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => encryption.CheckIntegrityAsync(key, new MemoryStream(package), true, canceled.Token).AsTask());
	}

	[Fact]
	public async Task RefusesACertificatesKeyEncryptorAlone()
	{
		var bytes = await EncryptedFiles.WithDescriptorAsync(Excel, x => x.Replace("keyEncryptor/password\"><p:encryptedKey", "keyEncryptor/certificate\"><p:encryptedKey"));

		var e = Assert.Throws<NotSupportedException>(() => ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = "secret" }));

		Assert.Equal("The workbook is encrypted for a certificate's private key, not a password, which CsvHelper.Excel doesn't decrypt: it decrypts workbooks a password protects.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task SkipsACertificatesKeyEncryptorAndWhatItDoesntRead(bool async)
	{
		// A certificate's key encryptor first, whose encryptedKey is an encryptedKey too; elements and attributes it doesn't
		// read, and a second keyData and dataIntegrity, which don't count: the first of each does.
		var certificate = "<keyEncryptor uri=\"http://schemas.microsoft.com/office/2006/keyEncryptor/certificate\"><c:encryptedKey encryptedKeyValue=\"AAAA\" " +
			"x509Certificate=\"AAAA\" certVerifier=\"AAAA\" spinCount=\"1\"/></keyEncryptor>";
		var bytes = await EncryptedFiles.WithDescriptorAsync(Excel, x =>
		{
			x = x.Replace("<keyData ", "<extra a=\"1\"><keyData/></extra><keyData unknown=\"2\" ");
			x = x.Replace("<keyEncryptors>", "<keyEncryptors><other/>" + certificate);

			return x.Replace("</keyEncryptors>", "<keyEncryptor uri=\"http://schemas.microsoft.com/office/2006/keyEncryptor/password\"><p:encryptedKey spinCount=\"x\"/></keyEncryptor></keyEncryptors><keyData keyBits=\"1\"/><dataIntegrity/>");
		});
		var options = new ExcelReaderOptions { Password = "secret" };

		using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), options) : ExcelWorkbook.Open(new MemoryStream(bytes), options);

		Assert.Equal(await EncryptedFiles.ReadSheetsAsync("excel/basic.xlsx", null, async), await EncryptedFiles.ReadSheetsAsync(workbook, async));
	}

	[Fact]
	public async Task TakesSha1AsTheSpecSpellsIt()
	{
		// POI's SHA-1 file: its descriptor writes SHA1, as every producer does; MS-OFFCRYPTO spells it SHA-1.
		var bytes = await EncryptedFiles.WithDescriptorAsync("encrypted/poi-agile-aes128-sha1.xlsx", x => x.Replace("hashAlgorithm=\"SHA1\"", "hashAlgorithm=\"SHA-1\""));

		Assert.Equal(File.ReadAllBytes(CorpusFiles.PathOf("excel/basic.xlsx")), await EncryptedFiles.DecryptAsync(bytes, "secret", false));
	}

	[Theory]
	[InlineData("the size's first byte", 0)]
	[InlineData("the size's last byte", 7)]
	[InlineData("the first segment", 8)]
	[InlineData("the third segment", 8 + 8192 + 100)]
	[InlineData("the last byte of the package", 17_435)]
	[InlineData("the padding after it", 17_447)]
	public async Task FailsTheIntegrityCheckOfAChangedPackage(string where, int offset)
	{
		var (info, package) = await EncryptedFiles.StreamsAsync(Excel);
		package[offset] ^= 0x01;
		var bytes = EncryptedFiles.Pack(info, package);

		var e = Assert.Throws<InvalidDataException>(() => ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = "secret" }));

		Assert.True(e.Message == "The workbook's encrypted package fails its integrity check: it was changed or is damaged.", $"{where}: {e.Message}");
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FailsTheIntegrityCheckOfAPackageWithBytesAddedOrAValueChanged(bool async)
	{
		var (info, package) = await EncryptedFiles.StreamsAsync(Excel);
		var options = new ExcelReaderOptions { Password = "secret" };

		// A block added after the ciphertext, which the size leaves out: the HMAC covers the whole stream.
		var longer = EncryptedFiles.Pack(info, [.. package, .. new byte[16]]);
		var e = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(longer), options) : ExcelWorkbook.Open(new MemoryStream(longer), options));
		Assert.Equal("The workbook's encrypted package fails its integrity check: it was changed or is damaged.", e.Message);

		// The HMAC's value or key replaced by others of their length: the descriptor isn't authenticated, the HMAC is.
		foreach (var attribute in new[] { "encryptedHmacValue", "encryptedHmacKey" })
		{
			var changed = EncryptedFiles.Pack(EncryptedFiles.WithDescriptor(info, Set(EncryptedFiles.Descriptor(info), "dataIntegrity", attribute, Bytes(64))), package);
			e = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(changed), options) : ExcelWorkbook.Open(new MemoryStream(changed), options));
			Assert.Equal("The workbook's encrypted package fails its integrity check: it was changed or is damaged.", e.Message);
		}
	}

	[Fact]
	public async Task TriesExcelsDefaultPasswordAfterTheOneGiven()
	{
		// msoffcrypto-tool's file encrypted with VelvetSweatshop opens with a wrong password, and with its own, as Excel's
		// default; Excel's file encrypted with secret doesn't open with it, which is then the password given.
		var velvet = File.ReadAllBytes(CorpusFiles.PathOf("encrypted/velvetsweatshop.xlsx"));
		var basic = File.ReadAllBytes(CorpusFiles.PathOf("excel/basic.xlsx"));
		Assert.Equal(basic, await EncryptedFiles.DecryptAsync(velvet, "wrong", false));
		Assert.Equal(basic, await EncryptedFiles.DecryptAsync(velvet, "", true));
		Assert.Equal(basic, await EncryptedFiles.DecryptAsync(velvet, EncryptedPackage.DefaultPassword, false));

		var e = Assert.Throws<ExcelPasswordException>(() => ExcelWorkbook.Open(CorpusFiles.PathOf(Excel), new ExcelReaderOptions { Password = "VelvetSweatshop" }));
		Assert.True(e.PasswordGiven);
	}

	[Theory]
	[InlineData(0x41u, "The workbook's EncryptionInfo is damaged: its agile encryption's reserved field is 0x00000041, where it is always 0x00000040.")]
	[InlineData(0u, "The workbook's EncryptionInfo is damaged: its agile encryption's reserved field is 0x00000000, where it is always 0x00000040.")]
	public async Task RefusesAgileEncryptionsOtherFlags(uint reserved, string message)
	{
		var (info, package) = await EncryptedFiles.StreamsAsync(Excel);
		BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(4), reserved);

		var e = Assert.Throws<InvalidDataException>(() => ExcelWorkbook.Open(new MemoryStream(EncryptedFiles.Pack(info, package))));

		Assert.Equal(message, e.Message);
	}

	[Theory]
	[InlineData((ushort)9, (ushort)9)]
	[InlineData((ushort)1, (ushort)1)]
	[InlineData((ushort)4, (ushort)5)]
	[InlineData((ushort)4, (ushort)258)]
	public async Task RefusesAVersionOfNoEncryption(ushort major, ushort minor)
	{
		var (info, package) = await EncryptedFiles.StreamsAsync(Excel);
		BinaryPrimitives.WriteUInt16LittleEndian(info, major);
		BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(2), minor);

		var e = Assert.Throws<InvalidDataException>(() => ExcelWorkbook.Open(new MemoryStream(EncryptedFiles.Pack(info, package))));

		Assert.Equal($"The workbook's EncryptionInfo is version {major}.{minor}, which is none of Office's encryptions: standard 2.2, 3.2 or 4.2, extensible 3.3 or 4.3, or agile 4.4.", e.Message);
	}

	[Theory]
	[InlineData(3)]
	[InlineData(4)]
	public async Task RefusesExtensibleEncryption(ushort major)
	{
		// Excel's agile stream as 3.3 or 4.3: its XML is no header, so the module isn't named.
		var (info, package) = await EncryptedFiles.StreamsAsync(Excel);
		BinaryPrimitives.WriteUInt16LittleEndian(info, major);
		BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(2), 3);

		var e = Assert.Throws<NotSupportedException>(() => ExcelWorkbook.Open(new MemoryStream(EncryptedFiles.Pack(info, package))));

		Assert.Equal("The workbook is encrypted by a third-party encryption module, which CsvHelper.Excel doesn't decrypt: only the module's own software opens it.", e.Message);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(7)]
	public async Task RefusesAStreamOfEncryptionCutShort(int length)
	{
		var (info, package) = await EncryptedFiles.StreamsAsync(Excel);

		var e = Assert.Throws<InvalidDataException>(() => ExcelWorkbook.Open(new MemoryStream(EncryptedFiles.Pack(info.Take(length).ToArray(), package))));

		Assert.Equal($"The workbook's EncryptionInfo is cut short: it has {length} bytes, fewer than its version's and flags' 8.", e.Message);
	}

	[Theory]
	[InlineData("a root of another name", "its root element is not encryption.")]
	[InlineData("a DOCTYPE", "it has a DOCTYPE, which Office Open XML parts must not have.")]
	[InlineData("XML cut short", "")]
	public async Task RefusesXmlItCantRead(string name, string detail)
	{
		var bytes = await EncryptedFiles.WithDescriptorAsync(Excel, x => name switch
		{
			"a root of another name" => x.Replace("<encryption ", "<encryptions ").Replace("</encryption>", "</encryptions>"),
			"a DOCTYPE" => x.Replace("<encryption ", "<!DOCTYPE encryption [<!ENTITY a \"aaaa\">]><encryption "),
			_ => x.Substring(0, x.IndexOf("<keyEncryptors>", StringComparison.Ordinal) + 20),
		});

		var e = Assert.Throws<InvalidDataException>(() => ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = "secret" }));

		Assert.StartsWith("The XML of EncryptionInfo's descriptor can't be read at byte ", e.Message);
		Assert.EndsWith(detail, e.Message);

		// The asynchronous open refuses it alike, from a seekable stream and from a copy of one that can't seek: the same
		// type and the same message, at the same byte (Phase 10's summary: a DOCTYPE was refused on the synchronous open alone).
		foreach (var stream in new Stream[] { new MemoryStream(bytes), new TrickleStream(bytes, 4096) })
		{
			var asynchronous = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = await ExcelWorkbook.OpenAsync(stream, new ExcelReaderOptions { Password = "secret" }));
			Assert.Equal(e.Message, asynchronous.Message);
		}
	}

	/// <summary>
	/// The <c>EncryptionInfo</c> stream of Excel for Mac 15.03's file in Apache POI's test data (60320-protected.xlsx),
	/// 1,179 bytes, SHA-256 <c>08f234e0...b44f</c>, in base64.
	/// </summary>
	private static readonly string[] MacEncryptionInfo =
	[
		"BAAEAEAAAAA8P3htbCB2ZXJzaW9uPSIxLjAiIGVuY29kaW5nPSJVVEYtOCIgc3RhbmRhbG9uZT0ieWVzIj8+DQo8ZW5jcnlwdGlv",
		"biB4bWxucz0iaHR0cDovL3NjaGVtYXMubWljcm9zb2Z0LmNvbS9vZmZpY2UvMjAwNi9lbmNyeXB0aW9uIiB4bWxuczpwPSJodHRw",
		"Oi8vc2NoZW1hcy5taWNyb3NvZnQuY29tL29mZmljZS8yMDA2L2tleUVuY3J5cHRvci9wYXNzd29yZCIgeG1sbnM6Yz0iaHR0cDov",
		"L3NjaGVtYXMubWljcm9zb2Z0LmNvbS9vZmZpY2UvMjAwNi9rZXlFbmNyeXB0b3IvY2VydGlmaWNhdGUiPjxrZXlEYXRhIHNhbHRT",
		"aXplPSIxNiIgYmxvY2tTaXplPSIxNiIga2V5Qml0cz0iMTI4IiBoYXNoU2l6ZT0iMjAiIGNpcGhlckFsZ29yaXRobT0iQUVTIiBj",
		"aXBoZXJDaGFpbmluZz0iQ2hhaW5pbmdNb2RlQ0JDIiBoYXNoQWxnb3JpdGhtPSJTSEExIiBzYWx0VmFsdWU9IjdyQW1ZSUFjcEZv",
		"Zk5zRHJQcHdXakE9PSIvPjxkYXRhSW50ZWdyaXR5IGVuY3J5cHRlZEhtYWNLZXk9ImpaYjJvVlFBUTFCcXpDM0R4ZnRuS3FERzdZ",
		"ZVRSbHpwSlgxM2c2bFhJbDA9IiBlbmNyeXB0ZWRIbWFjVmFsdWU9Ik1QczE0cU9ldkk2eFZZRTJNWEZtQzRjMHBoamNyN1hackJ1",
		"V1UrYjh5S3c9Ii8+PGtleUVuY3J5cHRvcnM+PGtleUVuY3J5cHRvciB1cmk9Imh0dHA6Ly9zY2hlbWFzLm1pY3Jvc29mdC5jb20v",
		"b2ZmaWNlLzIwMDYva2V5RW5jcnlwdG9yL3Bhc3N3b3JkIj48cDplbmNyeXB0ZWRLZXkgc3BpbkNvdW50PSIxMDAwMDAiIHNhbHRT",
		"aXplPSIxNiIgYmxvY2tTaXplPSIxNiIga2V5Qml0cz0iMjU2IiBoYXNoU2l6ZT0iNjQiIGNpcGhlckFsZ29yaXRobT0iQUVTIiBj",
		"aXBoZXJDaGFpbmluZz0iQ2hhaW5pbmdNb2RlQ0JDIiBoYXNoQWxnb3JpdGhtPSJTSEE1MTIiIHNhbHRWYWx1ZT0iaUxZQmNBR09E",
		"N0VUdlo0bzhsZ2NLQT09IiBlbmNyeXB0ZWRWZXJpZmllckhhc2hJbnB1dD0iVkdnL1g5SmI5bnVMazJvQkx3VjRSdz09IiBlbmNy",
		"eXB0ZWRWZXJpZmllckhhc2hWYWx1ZT0iNmZQMjBBd3Z0cFY2UU0zNzQ2K0hkY1ZscUluSXczSUVvbm9sT1gvN3ZYUmgwVWZBc0Ri",
		"UW1LYmkzei8yaUFocGFwOEdhMDZHbVEvdVVZWkltVjZvTnc9PSIgZW5jcnlwdGVkS2V5VmFsdWU9IkRuMU5OUmhOR3ovUHRpcHVP",
		"SjlTT0E9PSIvPjwva2V5RW5jcnlwdG9yPjwva2V5RW5jcnlwdG9ycz48L2VuY3J5cHRpb24+",
	];

	/// <summary>Bytes as lower-case hex.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The hex.</returns>
	private static string Hex(ReadOnlySpan<byte> bytes) => string.Concat(bytes.ToArray().Select(b => b.ToString("x2", System.Globalization.CultureInfo.InvariantCulture)));

	/// <summary>Bytes from hex.</summary>
	/// <param name="hex">The hex, two digits a byte.</param>
	/// <returns>The bytes.</returns>
	private static byte[] FromHex(string hex) => [.. Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16))];

	/// <summary>Sets an attribute of the first element of a name in a descriptor, adding it when the element has none.</summary>
	/// <param name="xml">The descriptor.</param>
	/// <param name="element">The element's qualified name, such as <c>keyData</c> or <c>p:encryptedKey</c>.</param>
	/// <param name="attribute">The attribute's name.</param>
	/// <param name="value">Its value, as XML.</param>
	/// <returns>The descriptor.</returns>
	internal static string Set(string xml, string element, string attribute, string value)
	{
		var (start, end) = Tag(xml, element);
		var tag = xml.Substring(start, end - start);
		var at = tag.IndexOf(" " + attribute + "=\"", StringComparison.Ordinal);
		if (at < 0)
		{
			return xml.Substring(0, start + element.Length + 1) + $" {attribute}=\"{value}\"" + xml.Substring(start + element.Length + 1);
		}

		var valueStart = start + at + attribute.Length + 3;
		var valueEnd = xml.IndexOf('"', valueStart);

		return xml.Substring(0, valueStart) + value + xml.Substring(valueEnd);
	}

	/// <summary>Removes an attribute of the first element of a name in a descriptor.</summary>
	/// <param name="xml">The descriptor.</param>
	/// <param name="element">The element's qualified name.</param>
	/// <param name="attribute">The attribute's name.</param>
	/// <returns>The descriptor.</returns>
	internal static string Remove(string xml, string element, string attribute)
	{
		var (start, end) = Tag(xml, element);
		var at = xml.IndexOf(" " + attribute + "=\"", start, end - start, StringComparison.Ordinal);
		var valueEnd = xml.IndexOf('"', at + attribute.Length + 3);

		return xml.Substring(0, at) + xml.Substring(valueEnd + 1);
	}

	/// <summary>Removes the first element of a name, which has no children, from a descriptor.</summary>
	/// <param name="xml">The descriptor.</param>
	/// <param name="element">The element's qualified name.</param>
	/// <returns>The descriptor.</returns>
	internal static string RemoveElement(string xml, string element)
	{
		var (start, end) = Tag(xml, element);

		return xml.Substring(0, start) + xml.Substring(end + 1);
	}

	/// <summary>Base64 of bytes of a pattern, a value of a length.</summary>
	/// <param name="length">The bytes.</param>
	/// <returns>The base64.</returns>
	internal static string Bytes(int length) => Convert.ToBase64String([.. Enumerable.Range(0, length).Select(i => (byte)(i * 7 + 3))]);

	/// <summary>Where the start tag of the first element of a name is: from its <c>&lt;</c> to its <c>&gt;</c>.</summary>
	/// <param name="xml">The descriptor.</param>
	/// <param name="element">The element's qualified name.</param>
	/// <returns>The tag's start and the place of its <c>&gt;</c>.</returns>
	private static (int Start, int End) Tag(string xml, string element)
	{
		var start = xml.IndexOf("<" + element + " ", StringComparison.Ordinal);
		Assert.True(start >= 0, $"No {element}.");

		return (start, xml.IndexOf('>', start));
	}
}
