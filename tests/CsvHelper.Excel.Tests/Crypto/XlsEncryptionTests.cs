using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using CsvHelper.Excel.Tests.Encryptor;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// An <c>.xls</c>'s encryption (<see cref="XlsEncryption"/>, <see cref="XlsDecryptor"/>): the <c>FilePass</c> record read
/// and checked before any hashing, each damage and each refusal by its message; the passwords tried; and the decryptor's
/// rules: each block's key, a body decrypted by its offset alone, whatever came before it, and the records [MS-XLS] 2.2.10
/// leaves clear. The corpus's files are <see cref="XlsCorpusTests"/>'.
/// </summary>
public class XlsEncryptionTests
{
	/// <summary>Excel's provider, in its RC4 CryptoAPI header.</summary>
	private const string Enhanced = "Microsoft Enhanced Cryptographic Provider v1.0";

	/// <summary>The records whose bodies stay clear ([MS-XLS] 2.2.10), listed here apart from the library's.</summary>
	private static readonly ushort[] ClearTypes = [0x0809, 0x002F, 0x0194, 0x0195, 0x00E1, 0x0196, 0x0138];

	public static TheoryData<string, byte[], string> DamagedFilePasses => new()
	{
		{ "empty", [], "it is cut short: it has 0 bytes, fewer than the 2 of its encryption type" },
		{ "one byte", [1], "it is cut short: it has 1 bytes, fewer than the 2 of its encryption type" },
		{ "type 2", [2, 0, 1, 0, 1, 0], "its encryption type is 2, neither XOR obfuscation's 0 nor RC4's 1" },
		{ "type 0x0100", [0, 1, 1, 0, 1, 0], "its encryption type is 256, neither XOR obfuscation's 0 nor RC4's 1" },
		{ "RC4 without its version", [1, 0, 1, 0, 1], "it is cut short: it has 5 bytes, fewer than the 6 of its encryption type and RC4's version" },
		{ "version 1.2", [1, 0, 1, 0, 2, 0, .. new byte[60]], "its RC4 encryption is version 1.2, neither binary RC4's 1.1 nor RC4 CryptoAPI's 2.2, 3.2 or 4.2" },
		{ "version 5.2", [1, 0, 5, 0, 2, 0, .. new byte[60]], "its RC4 encryption is version 5.2, neither binary RC4's 1.1 nor RC4 CryptoAPI's 2.2, 3.2 or 4.2" },
		{ "version 4.4", [1, 0, 4, 0, 4, 0, .. new byte[60]], "its RC4 encryption is version 4.4, neither binary RC4's 1.1 nor RC4 CryptoAPI's 2.2, 3.2 or 4.2" },
		{ "version 4.3", [1, 0, 4, 0, 3, 0, .. new byte[60]], "its RC4 encryption is version 4.3, neither binary RC4's 1.1 nor RC4 CryptoAPI's 2.2, 3.2 or 4.2" },
		{ "version 0.0", [1, 0, 0, 0, 0, 0, .. new byte[60]], "its RC4 encryption is version 0.0, neither binary RC4's 1.1 nor RC4 CryptoAPI's 2.2, 3.2 or 4.2" },
		{ "binary RC4 cut short", Binary().Take(53).ToArray(), "it is cut short: it has 53 bytes, fewer than the 54 of binary RC4's version, salt, verifier and verifier's hash" },
		{ "CryptoAPI without its header's size", CryptoApi().Take(13).ToArray(), "it is cut short: it has 13 bytes, fewer than the 14 of RC4 CryptoAPI's version, flags and header's size" },
		{ "a header of 31 bytes", CryptoApi(headerSize: 31), "its header's size is 31 bytes, where the header has at least 32 and the record 186 after the size" },
		{ "a header past the record", CryptoApi(headerSize: 187), "its header's size is 187 bytes, where the header has at least 32 and the record 186 after the size" },
		{ "a header of 2^32 - 1 bytes", CryptoApi(headerSize: uint.MaxValue), "its header's size is 4294967295 bytes, where the header has at least 32 and the record 186 after the size" },
		{ "a key of 39 bits", CryptoApi(keySize: 39), "its key size is 39 bits, where RC4 CryptoAPI's is 40 to 128 in steps of 8, or 0 for 40" },
		{ "a key of 44 bits", CryptoApi(keySize: 44), "its key size is 44 bits, where RC4 CryptoAPI's is 40 to 128 in steps of 8, or 0 for 40" },
		{ "a key of 136 bits", CryptoApi(keySize: 136), "its key size is 136 bits, where RC4 CryptoAPI's is 40 to 128 in steps of 8, or 0 for 40" },
		{ "a key of 2^32 - 1 bits", CryptoApi(keySize: uint.MaxValue), "its key size is 4294967295 bits, where RC4 CryptoAPI's is 40 to 128 in steps of 8, or 0 for 40" },
		{ "a verifier cut short", CryptoApi(verifierBytes: 59), "its verifier is cut short: it has 59 bytes, fewer than the 60 of RC4 CryptoAPI's" },
		{ "no verifier", CryptoApi(verifierBytes: 0), "its verifier is cut short: it has 0 bytes, fewer than the 60 of RC4 CryptoAPI's" },
		{ "a salt of 15 bytes", CryptoApi(saltSize: 15), "its verifier's salt size is 15, where it is always 16" },
		{ "a salt of 32 bytes", CryptoApi(saltSize: 32), "its verifier's salt size is 32, where it is always 16" },
		{ "a hash of 16 bytes", CryptoApi(hashSize: 16), "its verifier's hash size is 16, where SHA-1's is 20" },
	};

	public static TheoryData<string, byte[], string> UnsupportedFilePasses => new()
	{
		{ "XOR obfuscation", [0, 0, 0x4A, 0x51, 0x1A, 0xCC], XlsEncryption.XorNotDecrypted },
		{ "XOR obfuscation cut short", [0, 0], XlsEncryption.XorNotDecrypted },
		{ "AES-128", CryptoApi(algorithm: 0x660E), Unsupported("AES-128") },
		{ "AES-192", CryptoApi(algorithm: 0x660F), Unsupported("AES-192") },
		{ "AES-256", CryptoApi(algorithm: 0x6610), Unsupported("AES-256") },
		{ "AES by fAES in the header", CryptoApi(algorithm: 0, headerFlags: 0x24), Unsupported("AES-128") },
		{ "AES by fAES in the version's flags", CryptoApi(algorithm: 0, flags: 0x24), Unsupported("AES-128") },
		{ "RC2", CryptoApi(algorithm: 0x6602), Unsupported("the algorithm 0x6602") },
		{ "AES-128 with a key of 39 bits, refused for AES first", CryptoApi(algorithm: 0x660E, keySize: 39), Unsupported("AES-128") },
		{ "MD5 with a salt of 15 bytes, refused for MD5 first", CryptoApi(hash: 0x8003, saltSize: 15), Unsupported("RC4 and MD5") },
		{ "DES", CryptoApi(algorithm: 0x6601), Unsupported("the algorithm 0x6601") },
		{ "MD5", CryptoApi(hash: 0x8003), Unsupported("RC4 and MD5") },
		{ "SHA-256", CryptoApi(hash: 0x800C), Unsupported("RC4 and the hash 0x800C") },
		{ "a module, by the header's flags", CryptoApi(headerFlags: 0x1C, provider: "Contoso Rights"), EncryptedPackage.Extensible("Contoso Rights").Message },
		{ "a module, by the version's flags", CryptoApi(flags: 0x1C, provider: "Contoso Rights"), EncryptedPackage.Extensible("Contoso Rights").Message },
		{ "a module without a name", CryptoApi(flags: 0x14, provider: ""), EncryptedPackage.Extensible(null).Message },
		{ "a module in a header of 32 bytes", CryptoApi(flags: 0x14, provider: null), EncryptedPackage.Extensible(null).Message },
	};

	public static TheoryData<string, byte[], bool, int> LenientFilePasses => new()
	{
		{ "Excel's", CryptoApi(), true, 128 },
		{ "a key size of 0, 40 bits", CryptoApi(keySize: 0), true, 40 },
		{ "48 bits", CryptoApi(keySize: 48), true, 48 },
		{ "120 bits", CryptoApi(keySize: 120), true, 120 },
		{ "RC4 by 0, without fAES", CryptoApi(algorithm: 0), true, 128 },
		{ "SHA-1 by 0", CryptoApi(hash: 0), true, 128 },
		{ "RC4's id with fAES set", CryptoApi(headerFlags: 0x2C), true, 128 },
		{ "no fCryptoAPI", CryptoApi(flags: 0, headerFlags: 0), true, 128 },
		{ "version 2.2", CryptoApi(major: 2), true, 128 },
		{ "version 3.2", CryptoApi(major: 3), true, 128 },
		{ "no provider", CryptoApi(provider: ""), true, 128 },
		{ "a header of 32 bytes, its fields alone", CryptoApi(provider: null), true, 128 },
		{ "a provider of 2,000 characters", CryptoApi(provider: new string('p', 2000)), true, 128 },
		{ "bytes after the verifier", [.. CryptoApi(), .. new byte[100]], true, 128 },
		{ "binary RC4", Binary(), false, 128 },
		{ "binary RC4 with bytes after it", [.. Binary(), .. new byte[100]], false, 128 },
	};

	[Theory]
	[MemberData(nameof(DamagedFilePasses))]
	public void RefusesADamagedFilePassBeforeAnyHashing(string name, byte[] filePass, string detail)
	{
		var e = Assert.Throws<InvalidDataException>(() => XlsEncryption.Parse(filePass));
		Assert.Equal($"The workbook's FilePass is damaged: {detail}.", e.Message);
		Assert.Equal(e.Message, Assert.Throws<InvalidDataException>(() => XlsEncryption.Unlock(filePass, "secret")).Message);
		Assert.NotEmpty(name);
	}

	[Theory]
	[MemberData(nameof(UnsupportedFilePasses))]
	public void RefusesWhatItDoesntDecryptByName(string name, byte[] filePass, string message)
	{
		Assert.Equal(message, Assert.Throws<NotSupportedException>(() => XlsEncryption.Parse(filePass)).Message);
		Assert.Equal(message, Assert.Throws<NotSupportedException>(() => XlsEncryption.Unlock(filePass, "secret")).Message);
		Assert.Equal(message, Assert.Throws<NotSupportedException>(() => XlsEncryption.Unlock(filePass, null)).Message);
		Assert.NotEmpty(name);
	}

	[Theory]
	[MemberData(nameof(LenientFilePasses))]
	public void ReadsWhatTheProducersMightWrite(string name, byte[] filePass, bool cryptoApi, int keyBits)
	{
		var encryption = XlsEncryption.Parse(filePass);
		Assert.Equal(cryptoApi, encryption.IsCryptoApi);
		Assert.Equal(keyBits, encryption.KeyBits);

		// Its random verifier verifies no password.
		Assert.Null(encryption.TryUnlock("secret"));
		Assert.NotEmpty(name);
	}

	[Theory]
	[InlineData("binary RC4")]
	[InlineData("RC4 CryptoAPI, 40 bits")]
	[InlineData("RC4 CryptoAPI, 128 bits")]
	public void TriesThePasswordGivenThenExcelsDefault(string kind)
	{
		var encryptor = Encryptor(kind);
		var filePass = FilePassOf(encryptor, "secret");
		XlsEncryption.Unlock(filePass, "secret").Dispose();

		var none = Assert.Throws<ExcelPasswordException>(() => XlsEncryption.Unlock(filePass, null));
		Assert.False(none.PasswordGiven);
		Assert.Equal(EncryptedPackage.NeedsPassword, none.Message);
		foreach (var wrong in new[] { "wrong", "", "Secret", "secret ", "VelvetSweatshop" })
		{
			var e = Assert.Throws<ExcelPasswordException>(() => XlsEncryption.Unlock(filePass, wrong));
			Assert.True(e.PasswordGiven);
			Assert.Equal(EncryptedPackage.WrongPassword, e.Message);
		}

		// Excel's default password opens the file without one, and with any other.
		var velvet = FilePassOf(encryptor, EncryptedPackage.DefaultPassword);
		foreach (var password in new[] { null, "", "wrong", EncryptedPackage.DefaultPassword })
		{
			XlsEncryption.Unlock(velvet, password).Dispose();
		}

		// The empty string is a password too.
		var empty = FilePassOf(encryptor, "");
		XlsEncryption.Unlock(empty, "").Dispose();
		Assert.False(Assert.Throws<ExcelPasswordException>(() => XlsEncryption.Unlock(empty, null)).PasswordGiven);
	}

	[Theory]
	[InlineData("binary RC4")]
	[InlineData("RC4 CryptoAPI, 128 bits")]
	public void UsesThePasswordWhole(string kind)
	{
		var encryptor = Encryptor(kind);
		var surrogates = "p" + (char)0xE4 + "ss" + (char)0xD83D + (char)0xDE00;
		foreach (var password in new[] { new string('a', 15), new string('a', 16), new string('a', 255), new string('b', 1000), surrogates })
		{
			var filePass = FilePassOf(encryptor, password);
			XlsEncryption.Unlock(filePass, password).Dispose();
			Assert.Null(XlsEncryption.Parse(filePass).TryUnlock(password.Substring(0, password.Length - 1)));
		}
	}

	[Fact]
	public void KeepsThePasswordOutOfItsMessages()
	{
		const string Password = "pa55-w0rd-in-no-message";
		var filePass = FilePassOf(TestEncryptor.ExcelXls, "secret");
		var e = Assert.Throws<ExcelPasswordException>(() => XlsEncryption.Unlock(filePass, Password));
		Assert.DoesNotContain(Password, e.ToString(), StringComparison.Ordinal);
		Assert.Empty(e.Data);
	}

	[Theory]
	[InlineData("binary RC4", 0)]
	[InlineData("binary RC4", 77_777)]
	[InlineData("RC4 CryptoAPI, 40 bits", 0)]
	[InlineData("RC4 CryptoAPI, 40 bits", 4_294_967_295)]
	[InlineData("RC4 CryptoAPI, 56 bits", 3)]
	[InlineData("RC4 CryptoAPI, 128 bits", 1)]
	[InlineData("RC4 CryptoAPI, 128 bits", 65_536)]
	public void KeysEachBlockByTheHashOfItsBaseAndNumber(string kind, long block)
	{
		// The base is the password's hash (step 8's corpus tests pin it); each block's key is the base's hash with the
		// block's number, cut, a 40-bit key padded with zeros. Here the base is given, and the key stream is RC4's of it.
		var keyBase = Enumerable.Range(1, kind == "binary RC4" ? 5 : 20).Select(i => (byte)(i * 37)).ToArray();
		var bits = kind == "binary RC4" ? 128 : int.Parse(kind.Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture);
		var number = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(number, (uint)block);
		byte[] hash;
		using (HashAlgorithm algorithm = kind == "binary RC4" ? MD5.Create() : SHA1.Create())
		{
			hash = algorithm.ComputeHash([.. keyBase, .. number]);
		}

		byte[] key = bits == 40 ? [.. hash.Take(5), .. new byte[11]] : [.. hash.Take(bits / 8)];
		var expected = new byte[XlsDecryptor.BlockSize];
		using (var rc4 = new Rc4(key))
		{
			rc4.Apply(expected);
		}

		using var decryptor = new XlsDecryptor(
			kind == "binary RC4" ? HashAlgorithmName.MD5 : HashAlgorithmName.SHA1, keyBase, bits / 8, bits == 40 ? 16 : bits / 8);

		// Zeros decrypt to the key stream itself: the block whole, and from each of its bytes on.
		var whole = new byte[XlsDecryptor.BlockSize];
		decryptor.Decrypt(0x003C, block * XlsDecryptor.BlockSize, whole);
		Assert.Equal(expected, whole);
		foreach (var at in new[] { 1, 15, 16, 511, 1000, 1023 })
		{
			var tail = new byte[XlsDecryptor.BlockSize - at];
			decryptor.Decrypt(0x00FC, (block * XlsDecryptor.BlockSize) + at, tail);
			Assert.Equal(expected.Skip(at), tail);
		}
	}

	[Fact]
	public void DecryptsABodyByItsOffsetAlone()
	{
		var random = new Random(8);
		var data = new byte[9000];
		random.NextBytes(data);
		using var reference = Decryptor();
		var whole = (byte[])data.Clone();
		reference.Decrypt(0x00FC, 700, whole);

		// In pieces of random sizes at their own offsets, in a random order, many crossing a block's end.
		for (var round = 0; round < 20; round++)
		{
			var pieces = new List<(int Start, int Count)>();
			for (var start = 0; start < data.Length;)
			{
				var count = Math.Min(random.Next(0, 3000), data.Length - start);
				pieces.Add((start, count));
				start += count;
			}

			using var decryptor = Decryptor();
			var cut = (byte[])data.Clone();
			foreach (var (start, count) in pieces.OrderBy(_ => random.Next()))
			{
				decryptor.Decrypt(0x003C, 700 + start, cut.AsSpan(start, count));
			}

			Assert.Equal(whole, cut);
		}

		// Decrypted again, the bytes come back: the stream is XORed.
		reference.Decrypt(0x003C, 700, whole);
		Assert.Equal(data, whole);
	}

	[Fact]
	public void DecryptsForTwoReadersInTurn()
	{
		// Two readers of one workbook, in turn, each in a block of its own: the held block changes at every switch.
		var random = new Random(9);
		var first = new byte[4000];
		var second = new byte[4000];
		random.NextBytes(first);
		random.NextBytes(second);
		using var reference = Decryptor();
		var a = (byte[])first.Clone();
		var b = (byte[])second.Clone();
		reference.Decrypt(0x00FD, 10_000, a);
		reference.Decrypt(0x00FD, 500_000, b);

		using var decryptor = Decryptor();
		var x = (byte[])first.Clone();
		var y = (byte[])second.Clone();
		for (var at = 0; at < 4000; at += 100)
		{
			decryptor.Decrypt(0x00FD, 10_000 + at, x.AsSpan(at, 100));
			decryptor.Decrypt(0x00FD, 500_000 + at, y.AsSpan(at, 100));
		}

		Assert.Equal(a, x);
		Assert.Equal(b, y);
	}

	[Theory]
	[InlineData(0x0809)]
	[InlineData(0x002F)]
	[InlineData(0x0194)]
	[InlineData(0x0195)]
	[InlineData(0x00E1)]
	[InlineData(0x0196)]
	[InlineData(0x0138)]
	public void LeavesAClearRecordAsItIs(int type)
	{
		using var decryptor = Decryptor();
		foreach (var offset in new long[] { 4, 1000, 1024, 5000 })
		{
			var body = Enumerable.Range(0, 3000).Select(i => (byte)i).ToArray();
			decryptor.Decrypt((ushort)type, offset, body);
			Assert.Equal(Enumerable.Range(0, 3000).Select(i => (byte)i), body);
		}

		Assert.True(XlsDecryptor.IsClear((ushort)type));
	}

	[Fact]
	public void DecryptsEveryOtherRecord()
	{
		// Every other type, a body at the same offset: the same key stream, whatever the type.
		using var decryptor = Decryptor();
		var expected = new byte[64];
		decryptor.Decrypt(0x003C, 2000, expected);
		Assert.Contains(expected, b => b != 0);
		for (var type = 0; type <= ushort.MaxValue; type++)
		{
			if (ClearTypes.Contains((ushort)type) || type == XlsWorkbooks.BoundSheet)
			{
				continue;
			}

			var body = new byte[64];
			decryptor.Decrypt((ushort)type, 2000, body);
			Assert.True(expected.AsSpan().SequenceEqual(body), $"Type 0x{type:X4}");
			Assert.False(XlsDecryptor.IsClear((ushort)type));
		}
	}

	[Fact]
	public void LeavesABoundSheetsOffsetClear()
	{
		// lbPlyPos, its first 4 bytes, stay; the rest decrypts as any body at their offsets, across a block's end.
		using var decryptor = Decryptor();
		var body = Enumerable.Range(0, 30).Select(i => (byte)(i + 1)).ToArray();
		var rest = body.Skip(4).ToArray();
		decryptor.Decrypt(XlsWorkbooks.BoundSheet, 1018, body);
		decryptor.Decrypt(0x003C, 1022, rest);
		Assert.Equal([1, 2, 3, 4], body.Take(4));
		Assert.Equal(rest, body.Skip(4));

		// Bodies of 4 bytes or fewer stay whole.
		for (var length = 0; length <= 4; length++)
		{
			var shorter = Enumerable.Range(1, length).Select(i => (byte)i).ToArray();
			decryptor.Decrypt(XlsWorkbooks.BoundSheet, 3000, shorter);
			Assert.Equal(Enumerable.Range(1, length).Select(i => (byte)i), shorter);
		}
	}

	[Fact]
	public void ChecksItsArguments()
	{
		var end = (uint.MaxValue + 1L) * XlsDecryptor.BlockSize;
		var decryptor = Decryptor();
		Assert.Throws<ArgumentOutOfRangeException>(() => decryptor.Decrypt(0x003C, -1, new byte[1]));
		Assert.Throws<ArgumentOutOfRangeException>(() => decryptor.Decrypt(0x003C, long.MinValue, new byte[1]));
		Assert.Throws<ArgumentOutOfRangeException>(() => decryptor.Decrypt(0x003C, end - 1, new byte[2]));
		Assert.Throws<ArgumentOutOfRangeException>(() => decryptor.Decrypt(0x003C, long.MaxValue, new byte[1]));

		// The last block's last bytes, and an empty body at the end, are the stream's.
		decryptor.Decrypt(0x003C, end - 2, new byte[2]);
		decryptor.Decrypt(0x003C, end, Span<byte>.Empty);

		decryptor.Dispose();
		Assert.Throws<ObjectDisposedException>(() => decryptor.Decrypt(0x003C, 0, new byte[1]));
		Assert.Throws<ObjectDisposedException>(() => decryptor.Decrypt(0x0809, 0, new byte[1]));
		Assert.Throws<ObjectDisposedException>(() => decryptor.Verifies(new byte[16], new byte[20]));

		// The verifier's hash is the hash's size: SHA-1's 20 here, MD5's 16 in binary RC4.
		using var sha1 = Decryptor();
		Assert.False(sha1.Verifies(new byte[16], new byte[20]));
		Assert.Throws<ArgumentException>(() => sha1.Verifies(new byte[16], new byte[16]));
		Assert.Throws<ArgumentException>(() => sha1.Verifies(new byte[16], new byte[21]));
		using var md5 = new XlsDecryptor(HashAlgorithmName.MD5, new byte[5], 16, 16);
		Assert.False(md5.Verifies(new byte[16], new byte[16]));
		Assert.Throws<ArgumentException>(() => md5.Verifies(new byte[16], new byte[20]));
		decryptor.Dispose();
		Assert.Throws<ArgumentNullException>(() => XlsEncryption.Parse(CryptoApi()).TryUnlock(null!));
	}

#if NET
	[Fact]
	public void DecryptsWithoutAllocating()
	{
		using var decryptor = Decryptor();
		var body = new byte[300];
		void Run()
		{
			for (var i = 0; i < 2000; i++)
			{
				decryptor.Decrypt((ushort)(i % 300), i * 137L, body.AsSpan(0, i % 300));
			}
		}

		Run();
		var least = long.MaxValue;
		for (var pass = 0; pass < 2; pass++)
		{
			var before = GC.GetAllocatedBytesForCurrentThread();
			Run();
			least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
		}

		Assert.Equal(0, least);
	}
#endif

	/// <summary>The message of an algorithm in RC4 CryptoAPI's header that isn't decrypted.</summary>
	/// <param name="what">The algorithm, as the message names it.</param>
	/// <returns>The message.</returns>
	private static string Unsupported(string what) =>
		$"The workbook is an .xls encrypted with {what} (CryptoAPI), which CsvHelper.Excel doesn't decrypt: it decrypts an .xls's binary RC4, and RC4 " +
		"CryptoAPI with SHA-1, as Excel 97 to 365, LibreOffice and Apache POI encrypt.";

	/// <summary>A decryptor of a given base: RC4 CryptoAPI's, 128 bits.</summary>
	/// <returns>The decryptor.</returns>
	private static XlsDecryptor Decryptor() => new(HashAlgorithmName.SHA1, Enumerable.Range(0, 20).Select(i => (byte)(i * 11)).ToArray(), 16, 16);

	/// <summary>The test encryptor of a kind.</summary>
	/// <param name="kind">"binary RC4", or "RC4 CryptoAPI, {bits} bits".</param>
	/// <returns>The encryptor.</returns>
	private static TestEncryptor Encryptor(string kind) => kind == "binary RC4"
		? TestEncryptor.LibreOfficeXls
		: TestEncryptor.ExcelXls with { KeyBits = int.Parse(kind.Split(' ')[2], System.Globalization.CultureInfo.InvariantCulture) };

	/// <summary>The <c>FilePass</c> the test encryptor makes for a password, over a <c>Workbook</c> stream of a <c>BOF</c> and an <c>EOF</c>.</summary>
	/// <param name="encryptor">The encryptor.</param>
	/// <param name="password">The password.</param>
	/// <returns>The record's body.</returns>
	private static byte[] FilePassOf(TestEncryptor encryptor, string password)
	{
		byte[] workbook = [0x09, 0x08, 16, 0, 0, 6, 5, 0, .. new byte[12], 0x0A, 0, 0, 0];

		return XlsWorkbooks.FilePassBody(encryptor.EncryptWorkbook(workbook, password));
	}

	/// <summary>Binary RC4's <c>FilePass</c>: version 1.1, then 48 random bytes (a salt, a verifier and its hash).</summary>
	/// <returns>The record's body.</returns>
	private static byte[] Binary()
	{
		var random = new byte[48];
		new Random(5).NextBytes(random);

		return [1, 0, 1, 0, 1, 0, .. random];
	}

	/// <summary>RC4 CryptoAPI's <c>FilePass</c>, Excel's but for the fields given; its salt and verifier random.</summary>
	/// <param name="major">The version's major number.</param>
	/// <param name="flags">The flags after the version.</param>
	/// <param name="headerFlags">The header's flags.</param>
	/// <param name="algorithm">The header's <c>AlgID</c>.</param>
	/// <param name="hash">The header's <c>AlgIDHash</c>.</param>
	/// <param name="keySize">The header's <c>KeySize</c>.</param>
	/// <param name="provider">The provider's name, which a null character ends; <see langword="null"/> for none, not even the null character.</param>
	/// <param name="saltSize">The verifier's salt size.</param>
	/// <param name="hashSize">The verifier's hash size.</param>
	/// <param name="headerSize">The header's size, or <see langword="null"/> for the header's own.</param>
	/// <param name="verifierBytes">The verifier's bytes kept: 60, or fewer.</param>
	/// <returns>The record's body.</returns>
	private static byte[] CryptoApi(
		ushort major = 4, uint flags = 0x0C, uint headerFlags = 0x0C, uint algorithm = 0x6801, uint hash = 0x8004, uint keySize = 128, string? provider = Enhanced,
		uint saltSize = 16, uint hashSize = 20, uint? headerSize = null, int verifierBytes = 60)
	{
		var header = new List<byte>();
		foreach (var value in new[] { headerFlags, 0u, algorithm, hash, keySize, 1u, 0u, 0u })
		{
			header.AddRange(BitConverter.GetBytes(value));
		}

		if (provider is not null)
		{
			header.AddRange(Encoding.Unicode.GetBytes(provider + "\0"));
		}

		var verifier = new byte[60];
		new Random(6).NextBytes(verifier);
		BinaryPrimitives.WriteUInt32LittleEndian(verifier, saltSize);
		BinaryPrimitives.WriteUInt32LittleEndian(verifier.AsSpan(36), hashSize);

		return [1, 0, (byte)major, 0, 2, 0, .. BitConverter.GetBytes(flags), .. BitConverter.GetBytes(headerSize ?? (uint)header.Count), .. header, .. verifier.Take(verifierBytes)];
	}
}
