using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Xml.Linq;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Corpus;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// A password's hashes (<see cref="PasswordHash"/>): the descriptor's hash names, the spin in both orders against a new hash
/// of each iteration, two parts hashed as one, keys and IVs cut or padded with <c>0x36</c>, and Excel's
/// <c>encrypted.xlsx</c>, whose verifier its password <c>secret</c> passes and whose package its key decrypts.
/// </summary>
public class PasswordHashTests
{
	/// <summary>The algorithms of <see cref="PasswordHash"/>.</summary>
	private static readonly HashAlgorithmName[] Algorithms =
		[HashAlgorithmName.SHA1, HashAlgorithmName.SHA256, HashAlgorithmName.SHA384, HashAlgorithmName.SHA512, HashAlgorithmName.MD5];

	/// <summary>The password encryptor's block key of <c>encryptedVerifierHashInput</c> ([MS-OFFCRYPTO] 2.3.4.13).</summary>
	private static readonly byte[] VerifierInputKey = [0xFE, 0xA7, 0xD2, 0x76, 0x3B, 0x4B, 0x9E, 0x79];

	/// <summary>The block key of <c>encryptedVerifierHashValue</c>.</summary>
	private static readonly byte[] VerifierValueKey = [0xD7, 0xAA, 0x0F, 0x6D, 0x30, 0x61, 0x34, 0x4E];

	/// <summary>The block key of <c>encryptedKeyValue</c>.</summary>
	private static readonly byte[] KeyValueKey = [0x14, 0x6E, 0x0B, 0xE7, 0xAB, 0xAC, 0xD0, 0xD6];

	[Theory]
	[InlineData("SHA1", "SHA1")]
	[InlineData("SHA-1", "SHA1")]
	[InlineData("SHA256", "SHA256")]
	[InlineData("SHA384", "SHA384")]
	[InlineData("SHA512", "SHA512")]
	public void TakesTheDescriptorsHashNames(string name, string algorithm)
	{
		Assert.True(PasswordHash.TryGetAlgorithm(name, out var found));
		Assert.Equal(algorithm, found.Name);
	}

	[Theory]
	[InlineData("MD5")]
	[InlineData("SHA-256")]
	[InlineData("sha512")]
	[InlineData("SHA224")]
	[InlineData("RIPEMD-160")]
	[InlineData("WHIRLPOOL")]
	[InlineData("")]
	[InlineData(null)]
	public void RefusesEveryOtherName(string? name)
	{
		// MD5 among them: agile encryption doesn't decrypt it (decision 9), and no name falls back to another.
		Assert.False(PasswordHash.TryGetAlgorithm(name, out _));
	}

	[Fact]
	public void KnowsEachHashsSize()
	{
		Assert.Equal([20, 32, 48, 64, 16], Algorithms.Select(PasswordHash.SizeOf));
		foreach (var algorithm in Algorithms)
		{
			using var hash = new PasswordHash(algorithm);
			Assert.Equal(PasswordHash.SizeOf(algorithm), hash.HashSize);
		}

		Assert.Throws<ArgumentException>(() => PasswordHash.SizeOf(new HashAlgorithmName("SHA3-256")));
		Assert.Throws<ArgumentException>(() => new PasswordHash(new HashAlgorithmName("SHA224")));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public void SpinsAsANewHashOfEachIteration(bool iteratorFirst)
	{
		// Random passwords (lone surrogates among their code units), salts and spin counts, every algorithm, one object
		// reused for every spin, against a new hash of each iteration with the number before or after the last hash.
		var random = new Random(iteratorFirst ? 2 : 3);
		foreach (var algorithm in Algorithms)
		{
			using var hash = new PasswordHash(algorithm);
			for (var round = 0; round < 60; round++)
			{
				var password = new string(Enumerable.Range(0, random.Next(0, 300)).Select(_ => (char)random.Next(0, 0x10000)).ToArray());
				var salt = new byte[random.Next(0, 33)];
				random.NextBytes(salt);
				var spinCount = random.Next(0, 40);
				var destination = new byte[hash.HashSize + 3];

				hash.Spin(password, salt, spinCount, iteratorFirst, destination, CancellationToken.None);

				Assert.Equal(NewHashEachSpin(algorithm, password, salt, spinCount, iteratorFirst), destination.AsSpan(0, hash.HashSize).ToArray());
				Assert.Equal(new byte[3], destination.AsSpan(hash.HashSize).ToArray());
			}
		}
	}

	[Fact]
	public void SpinsExcelsCountAsANewHashOfEachIteration()
	{
		var salt = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
		using var hash = new PasswordHash(HashAlgorithmName.SHA512);
		foreach (var iteratorFirst in new[] { false, true })
		{
			var destination = new byte[64];
			hash.Spin("secret", salt, 100_000, iteratorFirst, destination, CancellationToken.None);
			Assert.Equal(NewHashEachSpin(HashAlgorithmName.SHA512, "secret", salt, 100_000, iteratorFirst), destination);
		}
	}

	[Fact]
	public void HashesTwoPartsAsOne()
	{
		var random = new Random(4);
		foreach (var algorithm in Algorithms)
		{
			using var hash = new PasswordHash(algorithm);
			using var reference = Reference(algorithm);
			for (var round = 0; round < 50; round++)
			{
				var first = new byte[random.Next(0, 200)];
				var second = new byte[random.Next(0, 200)];
				random.NextBytes(first);
				random.NextBytes(second);
				var destination = Enumerable.Repeat((byte)0xAA, hash.HashSize + 5).ToArray();

				hash.Hash(first, second, destination);

				Assert.Equal(reference.ComputeHash([.. first, .. second]), destination.AsSpan(0, hash.HashSize).ToArray());
				Assert.All(destination.AsSpan(hash.HashSize).ToArray(), b => Assert.Equal(0xAA, b));
			}
		}
	}

	[Fact]
	public void DerivesKeysAndIvsCutOrPaddedWith0x36()
	{
		// A key or an IV of H(first + second): its first bytes when shorter than the hash, the hash and 0x36 when longer,
		// as SHA-1's 20 bytes make an AES-256 key ([MS-OFFCRYPTO] 2.3.4.11).
		using var hash = new PasswordHash(HashAlgorithmName.SHA1);
		using var reference = SHA1.Create();
		byte[] first = [1, 2, 3];
		byte[] second = [4, 5];
		var full = reference.ComputeHash([.. first, .. second]);
		foreach (var length in new[] { 1, 16, 20, 24, 32, 64 })
		{
			var key = new byte[length];
			hash.Derive(first, second, key);
			var expected = length <= 20 ? full.Take(length) : full.Concat(Enumerable.Repeat((byte)0x36, length - 20));
			Assert.Equal(expected, key);
		}

		// Without a block key, a salt alone, as the password encryptor's IV is.
		var iv = new byte[16];
		PasswordHash.Fit([9, 8, 7], iv);
		Assert.Equal(new byte[] { 9, 8, 7 }.Concat(Enumerable.Repeat((byte)0x36, 13)), iv);
		PasswordHash.Fit(Enumerable.Range(0, 20).Select(i => (byte)i).ToArray(), iv);
		Assert.Equal(Enumerable.Range(0, 16).Select(i => (byte)i), iv);
	}

	[Fact]
	public void ChecksItsArguments()
	{
		using var hash = new PasswordHash(HashAlgorithmName.SHA256);
		var destination = new byte[32];

		Assert.Throws<ArgumentNullException>(() => hash.Spin(null!, [], 1, true, destination, CancellationToken.None));
		Assert.Throws<ArgumentOutOfRangeException>(() => hash.Spin("a", [], -1, true, destination, CancellationToken.None));
		Assert.Throws<ArgumentException>(() => hash.Spin("a", [], 1, true, new byte[31], CancellationToken.None));
		Assert.Throws<ArgumentException>(() => hash.Hash([1], [2], new byte[31]));

		// A refusal's exception names the policy, never damage.
		var refused = PasswordHash.Refused("MD5", new InvalidOperationException("FIPS"));
		Assert.StartsWith("CsvHelper.Excel can't use MD5 here: the system's cryptography policy (such as Windows' FIPS mode,", refused.Message);
		Assert.IsType<InvalidOperationException>(refused.InnerException);
		Assert.True(PasswordHash.IsRefusal(new CryptographicException()));
		Assert.True(PasswordHash.IsRefusal(new PlatformNotSupportedException()));
		Assert.False(PasswordHash.IsRefusal(new ArgumentException()));
	}

	[Fact]
	public void CancelsTheSpin()
	{
		using var hash = new PasswordHash(HashAlgorithmName.SHA512);
		using var cancelled = new CancellationTokenSource();
		cancelled.Cancel();

		Assert.ThrowsAny<OperationCanceledException>(() => hash.Spin("secret", [1, 2], 10_000_000, true, new byte[64], cancelled.Token));

		// The hash goes on as before after a canceled spin.
		var destination = new byte[64];
		hash.Spin("secret", [1, 2], 3, true, destination, CancellationToken.None);
		Assert.Equal(NewHashEachSpin(HashAlgorithmName.SHA512, "secret", [1, 2], 3, true), destination);
	}

	[Fact]
	public async Task VerifiesEncryptedXlsxsPasswordAndDecryptsItsPackage()
	{
		// Excel's encrypted.xlsx: agile, AES-256 and SHA-512, a spin of 100,000 (the corpus's README). Its password passes
		// the verifier, others don't, and the key the verifier guards decrypts the package's first and last segments to
		// a zip's local header and end of central directory.
		using var file = await Compounds.OpenAsync(File.ReadAllBytes(CorpusFiles.PathOf("excel/encrypted.xlsx")), false);
		var info = await Compounds.ReadAsync(file, "EncryptionInfo", false);
		Assert.Equal(new byte[] { 4, 0, 4, 0, 0x40, 0, 0, 0 }, info.AsSpan(0, 8).ToArray());
		var descriptor = XDocument.Parse(System.Text.Encoding.UTF8.GetString(info, 8, info.Length - 8));
		var keyData = descriptor.Root!.Elements().Single(e => e.Name.LocalName == "keyData");
		var encryptor = descriptor.Descendants().Single(e => e.Name.LocalName == "encryptedKey");
		Assert.Equal(("SHA512", "AES", "256", "100000"), ((string)encryptor.Attribute("hashAlgorithm")!, (string)encryptor.Attribute("cipherAlgorithm")!,
			(string)encryptor.Attribute("keyBits")!, (string)encryptor.Attribute("spinCount")!));

		Assert.True(Verifies(encryptor, "secret", out var secretKey));
		Assert.False(Verifies(encryptor, "wrong", out _));
		Assert.False(Verifies(encryptor, "Secret", out _));
		Assert.False(Verifies(encryptor, "", out _));

		var package = await Compounds.ReadAsync(file, "EncryptedPackage", false);
		var size = BinaryPrimitives.ReadInt64LittleEndian(package);
		Assert.Equal(17_428, size);
		var keySalt = Convert.FromBase64String((string)keyData.Attribute("saltValue")!);
		using var hash = new PasswordHash(HashAlgorithmName.SHA512);
		using var cipher = new BlockCipher(secretKey);
		var first = Segment(hash, cipher, keySalt, package, 0);
		Assert.Equal(new byte[] { 0x50, 0x4B, 0x03, 0x04 }, first.AsSpan(0, 4).ToArray());
		var last = Segment(hash, cipher, keySalt, package, 4);
		var end = (int)(size - (4 * 4096) - 22);
		Assert.Equal(new byte[] { 0x50, 0x4B, 0x05, 0x06 }, last.AsSpan(end, 4).ToArray());
	}

	/// <summary>Checks a password against an agile password encryptor, as [MS-OFFCRYPTO] 2.3.4.13 says.</summary>
	/// <param name="encryptor">The <c>encryptedKey</c> element.</param>
	/// <param name="password">The password.</param>
	/// <param name="secretKey">The secret key, when the password passes.</param>
	/// <returns>Whether the verifier passes.</returns>
	private static bool Verifies(XElement encryptor, string password, out byte[] secretKey)
	{
		byte[] Attribute(string name) => Convert.FromBase64String((string)encryptor.Attribute(name)!);
		var salt = Attribute("saltValue");
		var keyLength = int.Parse((string)encryptor.Attribute("keyBits")!, System.Globalization.CultureInfo.InvariantCulture) / 8;
		using var hash = new PasswordHash(HashAlgorithmName.SHA512);
		var spun = new byte[hash.HashSize];
		hash.Spin(password, salt, int.Parse((string)encryptor.Attribute("spinCount")!, System.Globalization.CultureInfo.InvariantCulture), true, spun, CancellationToken.None);

		// The values' IV is the salt alone, fitted to the block.
		var iv = new byte[BlockCipher.BlockSize];
		PasswordHash.Fit(salt, iv);
		var input = Decrypt(hash, spun, VerifierInputKey, keyLength, iv, Attribute("encryptedVerifierHashInput"));
		var value = Decrypt(hash, spun, VerifierValueKey, keyLength, iv, Attribute("encryptedVerifierHashValue"));
		var key = Decrypt(hash, spun, KeyValueKey, keyLength, iv, Attribute("encryptedKeyValue"));
		secretKey = key.AsSpan(0, keyLength).ToArray();

		using var sha = SHA512.Create();
		var expected = sha.ComputeHash(input, 0, salt.Length);

		return CryptographicOperations.FixedTimeEquals(expected, value.AsSpan(0, hash.HashSize));
	}

	/// <summary>Decrypts a password encryptor's value with the key of its block key.</summary>
	/// <param name="hash">The encryptor's hash.</param>
	/// <param name="spun">The password's hash after its spin.</param>
	/// <param name="blockKey">The value's block key.</param>
	/// <param name="keyLength">The key's bytes.</param>
	/// <param name="iv">The IV.</param>
	/// <param name="encrypted">The value, whole blocks.</param>
	/// <returns>The value decrypted.</returns>
	private static byte[] Decrypt(PasswordHash hash, byte[] spun, byte[] blockKey, int keyLength, byte[] iv, byte[] encrypted)
	{
		var key = new byte[keyLength];
		hash.Derive(spun, blockKey, key);
		using var cipher = new BlockCipher(key);
		var output = new byte[encrypted.Length];
		cipher.DecryptCbc(iv, encrypted, 0, encrypted.Length, output, 0);

		return output;
	}

	/// <summary>Decrypts a segment of an agile package: its IV the hash of the key's salt and the segment's number.</summary>
	/// <param name="hash">keyData's hash.</param>
	/// <param name="cipher">The secret key's cipher.</param>
	/// <param name="keySalt">keyData's salt.</param>
	/// <param name="package">The <c>EncryptedPackage</c> stream, its size first.</param>
	/// <param name="segment">The segment's number.</param>
	/// <returns>The segment's plaintext, up to 4,096 bytes.</returns>
	private static byte[] Segment(PasswordHash hash, BlockCipher cipher, byte[] keySalt, byte[] package, int segment)
	{
		var iv = new byte[BlockCipher.BlockSize];
		var number = new byte[4];
		BinaryPrimitives.WriteInt32LittleEndian(number, segment);
		hash.Derive(keySalt, number, iv);
		var start = 8 + (segment * 4096);
		var length = Math.Min(4096, package.Length - start);
		var output = new byte[length];
		cipher.DecryptCbc(iv, package, start, length, output, 0);

		return output;
	}

	/// <summary>A password's hash with a new hash of each iteration, as Excel's steps say.</summary>
	/// <param name="algorithm">The algorithm.</param>
	/// <param name="password">The password.</param>
	/// <param name="salt">The salt.</param>
	/// <param name="spinCount">The iterations.</param>
	/// <param name="iteratorFirst">Whether the iteration's number comes before the last hash.</param>
	/// <returns>The hash.</returns>
	private static byte[] NewHashEachSpin(HashAlgorithmName algorithm, string password, byte[] salt, int spinCount, bool iteratorFirst)
	{
		using var hash = Reference(algorithm);
		var units = password.SelectMany(c => new[] { (byte)c, (byte)(c >> 8) });
		var last = hash.ComputeHash([.. salt, .. units]);
		for (var i = 0; i < spinCount; i++)
		{
			var number = BitConverter.GetBytes(i);
			last = hash.ComputeHash(iteratorFirst ? [.. number, .. last] : [.. last, .. number]);
		}

		return last;
	}

	/// <summary>A new instance of an algorithm, by its class's factory: the reference the reused hash is checked against.</summary>
	/// <param name="algorithm">The algorithm.</param>
	/// <returns>The instance.</returns>
	private static HashAlgorithm Reference(HashAlgorithmName algorithm)
	{
		if (algorithm == HashAlgorithmName.SHA1)
		{
			return SHA1.Create();
		}

		if (algorithm == HashAlgorithmName.SHA256)
		{
			return SHA256.Create();
		}

		if (algorithm == HashAlgorithmName.SHA384)
		{
			return SHA384.Create();
		}

		return algorithm == HashAlgorithmName.SHA512 ? SHA512.Create() : MD5.Create();
	}
}
