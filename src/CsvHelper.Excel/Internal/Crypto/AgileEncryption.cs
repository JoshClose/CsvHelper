using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// Agile encryption ([MS-OFFCRYPTO] 2.3.4.10 to 2.3.4.15), as Excel 2010 and later, Apache POI and
/// msoffcrypto-tool write it: the <c>EncryptionInfo</c> stream's XML descriptor, read and checked; the password's keys and
/// verifier; the secret key; and the integrity check, an HMAC over the whole package.
/// </summary>
/// <remarks>
/// <para>
/// <b>The descriptor</b> is read with the package's <see cref="XmlScanner"/>, so a DOCTYPE is refused as in every part
/// (Phase 10's decision 15). Elements and attributes match by local name. The password's key encryptor is the
/// <c>encryptedKey</c> under the <c>keyEncryptor</c> whose <c>uri</c> is the password one; a certificate's is skipped.
/// Every parameter is checked before any hashing: the ciphers, chainings and hashes it decrypts (AES in CBC mode, with
/// <c>SHA1</c> or <c>SHA-1</c>, <c>SHA256</c>, <c>SHA384</c> or <c>SHA512</c>; anything else is
/// <see cref="NotSupportedException"/> naming it, never a fallback), then AES's key sizes and block, each hash's size,
/// each salt's size against its value, a spin of at most 10,000,000 (decision 12), and each encrypted value's length:
/// whole blocks, and at least the bytes cut from it. Only those bytes are decrypted, however long a value is.
/// </para>
/// <para>
/// <b>Each element's own parameters</b> (decision 10): the password's key and verifier take the key encryptor's hash, key
/// size and salt; the secret key's size, the segments' IVs and the HMAC take <c>keyData</c>'s, which Excel for Mac 15.03
/// writes apart. Each decrypted value is cut to its size: the verifier's hash and the HMAC's key and value to their hash's
/// size (SHA-1's 20 bytes are padded to 32), the secret key to <c>keyData</c>'s key size (AES-192's 24 of 32).
/// </para>
/// <para>
/// <b>Integrity</b> is required (the plan's recommendation 6, reopening decision 11): a descriptor without
/// <c>dataIntegrity</c> is <see cref="InvalidDataException"/>, since the descriptor isn't authenticated and deleting the
/// element would skip the check; every producer writes it. The HMAC is checked at the open, over the whole
/// <c>EncryptedPackage</c> stream, its size included, with the first <c>hashSize</c> bytes of the decrypted key, where
/// [MS-OFFCRYPTO] says <c>saltSize</c> but every producer uses the hash's.
/// </para>
/// </remarks>
internal sealed class AgileEncryption : PackageEncryption
{
	/// <summary>The password's key encryptor's <c>uri</c>.</summary>
	public const string PasswordUri = "http://schemas.microsoft.com/office/2006/keyEncryptor/password";

	/// <summary>A certificate's key encryptor's <c>uri</c>.</summary>
	public const string CertificateUri = "http://schemas.microsoft.com/office/2006/keyEncryptor/certificate";

	/// <summary>The most iterations of a password's spin, as the schema bounds <c>spinCount</c> (decision 12).</summary>
	public const int MaxSpinCount = 10_000_000;

	/// <summary>The largest salt the schema allows.</summary>
	public const int MaxSaltSize = 65536;

	/// <summary>The name of the descriptor in its errors' messages, whose offsets count from its start, byte 8 of the stream.</summary>
	private const string DescriptorName = "EncryptionInfo's descriptor";

	/// <summary>The bytes read from the package at a time for its HMAC.</summary>
	private const int IntegrityReadSize = 81920;

	/// <summary>The names of <c>keyData</c>'s attributes, and of the key encryptor's.</summary>
	private static readonly string[] KeyDataNames = ["saltSize", "blockSize", "keyBits", "hashSize", "cipherAlgorithm", "cipherChaining", "hashAlgorithm", "saltValue"];

	/// <summary>The names of the password key encryptor's attributes.</summary>
	private static readonly string[] PasswordNames =
		["spinCount", "saltSize", "blockSize", "keyBits", "hashSize", "cipherAlgorithm", "cipherChaining", "hashAlgorithm", "saltValue",
		"encryptedVerifierHashInput", "encryptedVerifierHashValue", "encryptedKeyValue"];

	/// <summary>The names of <c>dataIntegrity</c>'s attributes.</summary>
	private static readonly string[] IntegrityNames = ["encryptedHmacKey", "encryptedHmacValue"];

	private readonly Parameters keyData;
	private readonly Parameters encryptor;
	private readonly int spinCount;
	private readonly byte[] verifierInput;
	private readonly byte[] verifierValue;
	private readonly byte[] keyValue;
	private readonly byte[] hmacKey;
	private readonly byte[] hmacValue;

	/// <summary>Creates the encryption from its checked parameters.</summary>
	/// <param name="keyData"><c>keyData</c>'s parameters: the secret key's, the segments' and the HMAC's.</param>
	/// <param name="encryptor">The password key encryptor's parameters: the password's keys' and verifier's.</param>
	/// <param name="spinCount">The password's spin.</param>
	/// <param name="verifierInput"><c>encryptedVerifierHashInput</c>.</param>
	/// <param name="verifierValue"><c>encryptedVerifierHashValue</c>.</param>
	/// <param name="keyValue"><c>encryptedKeyValue</c>.</param>
	/// <param name="hmacKey"><c>encryptedHmacKey</c>.</param>
	/// <param name="hmacValue"><c>encryptedHmacValue</c>.</param>
	private AgileEncryption(
		Parameters keyData, Parameters encryptor, int spinCount, byte[] verifierInput, byte[] verifierValue, byte[] keyValue, byte[] hmacKey, byte[] hmacValue)
	{
		this.keyData = keyData;
		this.encryptor = encryptor;
		this.spinCount = spinCount;
		this.verifierInput = verifierInput;
		this.verifierValue = verifierValue;
		this.keyValue = keyValue;
		this.hmacKey = hmacKey;
		this.hmacValue = hmacValue;
	}

	/// <inheritdoc/>
	public override bool IsAgile => true;

	/// <summary>The block key of the verifier's input ([MS-OFFCRYPTO] 2.3.4.13).</summary>
	private static ReadOnlySpan<byte> VerifierInputBlock => [0xFE, 0xA7, 0xD2, 0x76, 0x3B, 0x4B, 0x9E, 0x79];

	/// <summary>The block key of the verifier's hash.</summary>
	private static ReadOnlySpan<byte> VerifierValueBlock => [0xD7, 0xAA, 0x0F, 0x6D, 0x30, 0x61, 0x34, 0x4E];

	/// <summary>The block key of the secret key.</summary>
	private static ReadOnlySpan<byte> KeyValueBlock => [0x14, 0x6E, 0x0B, 0xE7, 0xAB, 0xAC, 0xD0, 0xD6];

	/// <summary>The block key of the HMAC's key ([MS-OFFCRYPTO] 2.3.4.14).</summary>
	private static ReadOnlySpan<byte> HmacKeyBlock => [0x5F, 0xB2, 0xAD, 0x01, 0x0C, 0xB9, 0xE1, 0xF6];

	/// <summary>The block key of the HMAC's value.</summary>
	private static ReadOnlySpan<byte> HmacValueBlock => [0xA0, 0x67, 0x7F, 0x02, 0xB2, 0x2C, 0x84, 0x33];

	/// <summary>Reads and checks the descriptor of an <c>EncryptionInfo</c> stream of version 4.4, past its 8 bytes of version and flags.</summary>
	/// <param name="info">The stream's bytes.</param>
	/// <param name="limits">The workbook's limits: the descriptor's tokens are bounded by <see cref="PartLimits.MaxPartSize"/>.</param>
	/// <returns>The encryption.</returns>
	/// <exception cref="InvalidDataException">The descriptor can't be read, or breaks the schema or AES's sizes, or has no <c>dataIntegrity</c>.</exception>
	/// <exception cref="NotSupportedException">It names a cipher, chaining or hash that isn't decrypted here, or has a certificate's key encryptor and no password's.</exception>
	public static AgileEncryption Parse(byte[] info, PartLimits limits)
	{
		Dictionary<string, string>? keyData = null;
		Dictionary<string, string>? integrity = null;
		Dictionary<string, string>? password = null;
		var passwordEncryptor = false;
		var certificate = false;
		using (var scanner = new XmlScanner(new XmlWindow(new MemoryStream(info, 8, info.Length - 8, false), DescriptorName, limits.MaxPartSize)))
		{
			SyncOrAsync.Wait(scanner.ReadRootAsync(false, CancellationToken.None));
			if (!scanner.IsStartTag("encryption"u8))
			{
				throw scanner.Error("its root element is not encryption");
			}

			var depth = scanner.ElementDepth;
			while (ReadChild(scanner, depth))
			{
				if (scanner.IsStartTag("keyData"u8))
				{
					keyData ??= Attributes(scanner, KeyDataNames);
				}
				else if (scanner.IsStartTag("dataIntegrity"u8))
				{
					integrity ??= Attributes(scanner, IntegrityNames);
				}
				else if (scanner.IsStartTag("keyEncryptors"u8))
				{
					var encryptorsDepth = scanner.ElementDepth;
					while (ReadChild(scanner, encryptorsDepth))
					{
						if (scanner.IsStartTag("keyEncryptor"u8))
						{
							var uri = Attributes(scanner, ["uri"]).TryGetValue("uri", out var value) ? value : null;
							var isPassword = string.Equals(uri, PasswordUri, StringComparison.Ordinal);
							passwordEncryptor |= isPassword;
							certificate |= string.Equals(uri, CertificateUri, StringComparison.Ordinal);
							var encryptorDepth = scanner.ElementDepth;
							while (ReadChild(scanner, encryptorDepth))
							{
								if (isPassword && password is null && scanner.IsStartTag("encryptedKey"u8))
								{
									password = Attributes(scanner, PasswordNames);
								}

								SyncOrAsync.Wait(scanner.SkipElementAsync(false, CancellationToken.None));
							}

							continue;
						}

						SyncOrAsync.Wait(scanner.SkipElementAsync(false, CancellationToken.None));
					}

					continue;
				}

				SyncOrAsync.Wait(scanner.SkipElementAsync(false, CancellationToken.None));
			}
		}

		if (keyData is null)
		{
			throw Damaged("it has no keyData");
		}

		if (password is null)
		{
			// A certificate's alone is what CsvHelper.Excel doesn't decrypt; a password's without its encryptedKey, or a key
			// encryptor of no known uri, is damage.
			if (certificate && !passwordEncryptor)
			{
				throw new NotSupportedException(
					"The workbook is encrypted for a certificate's private key, not a password, which CsvHelper.Excel doesn't decrypt: it decrypts workbooks a password protects.");
			}

			throw Damaged(passwordEncryptor ? "its password's keyEncryptor has no encryptedKey" : "it has no key encryptor for a password");
		}

		// What is decrypted first, as NotSupportedException; then what AES and the schema need, as damage.
		var keyDataAlgorithm = Algorithm(keyData, "keyData");
		var encryptorAlgorithm = Algorithm(password, "the password's encryptedKey");
		if (integrity is null)
		{
			throw Damaged("its agile encryption has no dataIntegrity, the integrity check every producer writes, so the package can't be checked");
		}

		var keyParameters = Read(keyData, "keyData", keyDataAlgorithm);
		var encryptorParameters = Read(password, "the password's encryptedKey", encryptorAlgorithm);
		var spin = Integer(password, "spinCount", "the password's encryptedKey");
		if (spin > MaxSpinCount)
		{
			throw Damaged($"the password's encryptedKey's spinCount is {spin}, more than the {MaxSpinCount} the schema allows");
		}

		var verifierInput = Value(password, "encryptedVerifierHashInput", "the password's encryptedKey", encryptorParameters.SaltSize);
		var verifierValue = Value(password, "encryptedVerifierHashValue", "the password's encryptedKey", encryptorParameters.HashSize);
		var keyValue = Value(password, "encryptedKeyValue", "the password's encryptedKey", keyParameters.KeyBytes);
		var hmacKey = Value(integrity, "encryptedHmacKey", "dataIntegrity", keyParameters.HashSize);
		var hmacValue = Value(integrity, "encryptedHmacValue", "dataIntegrity", keyParameters.HashSize);

		return new AgileEncryption(keyParameters, encryptorParameters, spin, verifierInput, verifierValue, keyValue, hmacKey, hmacValue);
	}

	/// <inheritdoc/>
	public override PackageKey? TryUnlock(string password, CancellationToken cancellationToken)
	{
		var hash = new PasswordHash(encryptor.Hash);
		var spun = new byte[hash.HashSize];
		var key = new byte[encryptor.KeyBytes];
		byte[]? input = null;
		byte[]? value = null;
		byte[]? secret = null;
		try
		{
			hash.Spin(password, encryptor.Salt, spinCount, true, spun, cancellationToken);

			// The values' IV is the key encryptor's salt alone, cut to a block or padded to it.
			Span<byte> iv = stackalloc byte[BlockCipher.BlockSize];
			PasswordHash.Fit(encryptor.Salt, iv);
			input = Decrypt(hash, spun, VerifierInputBlock, key, iv, verifierInput, encryptor.SaltSize);
			value = Decrypt(hash, spun, VerifierValueBlock, key, iv, verifierValue, encryptor.HashSize);
			Span<byte> expected = stackalloc byte[PasswordHash.MaxHashSize];
			hash.Hash(input.AsSpan(0, encryptor.SaltSize), default, expected);
			var verifies = CryptographicOperations.FixedTimeEquals(expected.Slice(0, encryptor.HashSize), value.AsSpan(0, encryptor.HashSize));
			CryptographicOperations.ZeroMemory(expected);
			if (!verifies)
			{
				return null;
			}

			secret = Decrypt(hash, spun, KeyValueBlock, key, iv, keyValue, keyData.KeyBytes);

			return CreateKey(secret.AsSpan(0, keyData.KeyBytes));
		}
		finally
		{
			hash.Dispose();
			CryptographicOperations.ZeroMemory(spun);
			CryptographicOperations.ZeroMemory(key);
			Clear(input);
			Clear(value);
			Clear(secret);
		}
	}

	/// <inheritdoc/>
	/// <remarks>
	/// The HMAC of <c>keyData</c>'s hash, its key and value the first <c>hashSize</c> bytes of what <c>encryptedHmacKey</c> and
	/// <c>encryptedHmacValue</c> decrypt to, over the whole stream in pieces of 80 KB, compared in fixed time.
	/// </remarks>
	public override async ValueTask CheckIntegrityAsync(PackageKey key, Stream package, bool async, CancellationToken cancellationToken)
	{
		var size = keyData.HashSize;
		var hmacKeyPlain = new byte[RoundUp(size)];
		var hmacValuePlain = new byte[RoundUp(size)];
		var buffer = new byte[IntegrityReadSize];
		try
		{
			DecryptValue(key, HmacKeyBlock, hmacKey, hmacKeyPlain);
			DecryptValue(key, HmacValueBlock, hmacValue, hmacValuePlain);
			using var hmac = new PackageHmac(keyData.Hash, hmacKeyPlain.AsSpan(0, size));
			package.Position = 0;
			while (true)
			{
				var count = async
					? await package.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false)
					: package.Read(buffer, 0, buffer.Length);
				if (count == 0)
				{
					break;
				}

				hmac.Append(buffer, 0, count);
			}

			if (!HmacMatches(hmac, hmacValuePlain, size))
			{
				throw new InvalidDataException("The workbook's encrypted package fails its integrity check: it was changed or is damaged.");
			}
		}
		finally
		{
			CryptographicOperations.ZeroMemory(hmacKeyPlain);
			CryptographicOperations.ZeroMemory(hmacValuePlain);
		}
	}

	/// <summary>Finishes an HMAC and compares it with the value expected, in fixed time.</summary>
	/// <param name="hmac">The HMAC.</param>
	/// <param name="expected">The value expected, at least <paramref name="size"/> bytes.</param>
	/// <param name="size">The bytes compared: the hash's size.</param>
	/// <returns>Whether they are equal.</returns>
	private static bool HmacMatches(PackageHmac hmac, byte[] expected, int size)
	{
		Span<byte> actual = stackalloc byte[PasswordHash.MaxHashSize];
		hmac.Finish(actual);
		var matches = CryptographicOperations.FixedTimeEquals(actual.Slice(0, size), expected.AsSpan(0, size));
		CryptographicOperations.ZeroMemory(actual);

		return matches;
	}

	/// <summary>Reads the next child of an element of the descriptor, which is in memory.</summary>
	/// <param name="scanner">The scanner.</param>
	/// <param name="depth">The element's depth.</param>
	/// <returns>Whether there is a child.</returns>
	private static bool ReadChild(XmlScanner scanner, int depth) => SyncOrAsync.Result(scanner.ReadChildAsync(depth, false, CancellationToken.None));

	/// <summary>The attributes of the element whose start tag was just read, of some names: the first of a name counts.</summary>
	/// <param name="scanner">The scanner, at a start tag.</param>
	/// <param name="names">The names kept.</param>
	/// <returns>The attributes' values by name, decoded.</returns>
	/// <exception cref="InvalidDataException">A value has an undefined entity or an invalid character reference.</exception>
	private static Dictionary<string, string> Attributes(XmlScanner scanner, string[] names)
	{
		var values = new Dictionary<string, string>(StringComparer.Ordinal);
		var attributes = scanner.Attributes;
		while (attributes.MoveNext())
		{
			foreach (var name in names)
			{
				if (attributes.LocalName.Length == name.Length && Matches(attributes.LocalName, name) && !values.ContainsKey(name))
				{
					values[name] = attributes.DecodeValue();
				}
			}
		}

		return values;
	}

	/// <summary>Whether a name's UTF-8 bytes are an ASCII name's.</summary>
	/// <param name="bytes">The name's bytes.</param>
	/// <param name="name">The ASCII name.</param>
	/// <returns>Whether they are the same.</returns>
	private static bool Matches(ReadOnlySpan<byte> bytes, string name)
	{
		for (var i = 0; i < name.Length; i++)
		{
			if (bytes[i] != name[i])
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>
	/// The hash of an element whose cipher, chaining and hash are decrypted here: AES, CBC and SHA-1 or SHA-2; else
	/// <see cref="NotSupportedException"/> naming them.
	/// </summary>
	/// <param name="element">The element's attributes.</param>
	/// <param name="name">The element's name, for messages.</param>
	/// <returns>The hash.</returns>
	/// <exception cref="InvalidDataException">One of the three is missing.</exception>
	/// <exception cref="NotSupportedException">One of them isn't decrypted here.</exception>
	private static HashAlgorithmName Algorithm(Dictionary<string, string> element, string name)
	{
		var cipher = Text(element, "cipherAlgorithm", name);
		var chaining = Text(element, "cipherChaining", name);
		var hash = Text(element, "hashAlgorithm", name);
		if (cipher != "AES" || chaining != "ChainingModeCBC" || !PasswordHash.TryGetAlgorithm(hash, out var algorithm))
		{
			throw new NotSupportedException(
				$"The workbook is encrypted with {EncryptedPackage.Shown(cipher)} ({EncryptedPackage.Shown(chaining)}, {EncryptedPackage.Shown(hash)}), which CsvHelper.Excel " +
				"doesn't decrypt: it decrypts AES in CBC mode with SHA-1 or SHA-2, as Excel, Apache POI and msoffcrypto-tool encrypt.");
		}

		return algorithm;
	}

	/// <summary>
	/// The parameters of <c>keyData</c> or a key encryptor, checked against AES and the schema: a key of 128, 192 or 256 bits,
	/// a block of 16 bytes, the hash's size, and a salt of 1 to 65,536 bytes whose value has that many.
	/// </summary>
	/// <param name="element">The element's attributes.</param>
	/// <param name="name">The element's name, for messages.</param>
	/// <param name="hash">The element's hash.</param>
	/// <returns>The parameters.</returns>
	/// <exception cref="InvalidDataException">One is missing, or out of its bounds.</exception>
	private static Parameters Read(Dictionary<string, string> element, string name, HashAlgorithmName hash)
	{
		var keyBits = Integer(element, "keyBits", name);
		if (keyBits is not (128 or 192 or 256))
		{
			throw Damaged($"{name}'s keyBits is {keyBits}, where AES's are 128, 192 or 256");
		}

		var blockSize = Integer(element, "blockSize", name);
		if (blockSize != BlockCipher.BlockSize)
		{
			throw Damaged($"{name}'s blockSize is {blockSize}, where AES's is {BlockCipher.BlockSize}");
		}

		var hashSize = Integer(element, "hashSize", name);
		if (hashSize != PasswordHash.SizeOf(hash))
		{
			throw Damaged($"{name}'s hashSize is {hashSize}, where {hash.Name}'s is {PasswordHash.SizeOf(hash)}");
		}

		var saltSize = Integer(element, "saltSize", name);
		if (saltSize is < 1 or > MaxSaltSize)
		{
			throw Damaged($"{name}'s saltSize is {saltSize}, outside the schema's 1 to {MaxSaltSize}");
		}

		var salt = Base64(element, "saltValue", name);
		if (salt.Length != saltSize)
		{
			throw Damaged($"{name}'s saltValue has {salt.Length} bytes, where its saltSize says {saltSize}");
		}

		return new Parameters(hash, keyBits / 8, hashSize, salt);
	}

	/// <summary>An attribute's text.</summary>
	/// <param name="element">The element's attributes.</param>
	/// <param name="attribute">The attribute's name.</param>
	/// <param name="name">The element's name, for messages.</param>
	/// <returns>The text.</returns>
	/// <exception cref="InvalidDataException">The element has no such attribute.</exception>
	private static string Text(Dictionary<string, string> element, string attribute, string name)
	{
		if (!element.TryGetValue(attribute, out var text))
		{
			throw Damaged($"{name} has no {attribute}");
		}

		return text;
	}

	/// <summary>An attribute's value as a number of 0 or more, as the schema's unsigned integers are.</summary>
	/// <param name="element">The element's attributes.</param>
	/// <param name="attribute">The attribute's name.</param>
	/// <param name="name">The element's name, for messages.</param>
	/// <returns>The number.</returns>
	/// <exception cref="InvalidDataException">The element has no such attribute, or it is no number of 32 bits.</exception>
	private static int Integer(Dictionary<string, string> element, string attribute, string name)
	{
		var text = Text(element, attribute, name);
		if (!int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value))
		{
			throw Damaged($"{name}'s {attribute} is \"{EncryptedPackage.Shown(text)}\", which is not a number of 0 to {int.MaxValue}");
		}

		return value;
	}

	/// <summary>An attribute's base64 value, decoded.</summary>
	/// <param name="element">The element's attributes.</param>
	/// <param name="attribute">The attribute's name.</param>
	/// <param name="name">The element's name, for messages.</param>
	/// <returns>The bytes.</returns>
	/// <exception cref="InvalidDataException">The element has no such attribute, or it is not base64.</exception>
	private static byte[] Base64(Dictionary<string, string> element, string attribute, string name)
	{
		try
		{
			return Convert.FromBase64String(Text(element, attribute, name));
		}
		catch (FormatException)
		{
			throw Damaged($"{name}'s {attribute} is not base64");
		}
	}

	/// <summary>An encrypted value: whole AES blocks, at least the bytes cut from it once decrypted.</summary>
	/// <param name="element">The element's attributes.</param>
	/// <param name="attribute">The attribute's name.</param>
	/// <param name="name">The element's name, for messages.</param>
	/// <param name="cut">The bytes cut from it once decrypted.</param>
	/// <returns>The bytes.</returns>
	/// <exception cref="InvalidDataException">The value is missing, not base64, not whole blocks or too short.</exception>
	private static byte[] Value(Dictionary<string, string> element, string attribute, string name, int cut)
	{
		var value = Base64(element, attribute, name);
		if (value.Length % BlockCipher.BlockSize != 0 || value.Length < cut)
		{
			throw Damaged($"{name}'s {attribute} has {value.Length} bytes, where it needs whole blocks of {BlockCipher.BlockSize} bytes, and at least {cut}");
		}

		return value;
	}

	/// <summary>The exception for a descriptor that breaks the schema or AES's sizes.</summary>
	/// <param name="detail">What is wrong, as a clause.</param>
	/// <returns>The exception.</returns>
	private static InvalidDataException Damaged(string detail) => new($"The workbook's EncryptionInfo is damaged: {detail}.");

	/// <summary>The bytes rounded up to AES's block.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The bytes rounded up.</returns>
	private static int RoundUp(int bytes) => (bytes + BlockCipher.BlockSize - 1) & ~(BlockCipher.BlockSize - 1);

	/// <summary>
	/// Decrypts the first bytes of a key encryptor's value with the key of its block key, <c>H(Hn + blockKey)</c> cut or
	/// padded to the key's size: as many whole blocks as hold <paramref name="cut"/> bytes.
	/// </summary>
	/// <param name="hash">The key encryptor's hash.</param>
	/// <param name="spun">The password's hash after its spin.</param>
	/// <param name="blockKey">The value's block key.</param>
	/// <param name="key">Where the key goes: its length is the key's size; cleared by the caller.</param>
	/// <param name="iv">The IV: the key encryptor's salt, fitted to a block.</param>
	/// <param name="encrypted">The value, whole blocks, at least <paramref name="cut"/> bytes.</param>
	/// <param name="cut">The bytes wanted.</param>
	/// <returns>The plaintext: <paramref name="cut"/> bytes rounded up to a block, which the caller clears.</returns>
	/// <exception cref="InvalidDataException">The platform's AES transform failed.</exception>
	private static byte[] Decrypt(PasswordHash hash, byte[] spun, ReadOnlySpan<byte> blockKey, byte[] key, ReadOnlySpan<byte> iv, byte[] encrypted, int cut)
	{
		hash.Derive(spun, blockKey, key);
		var output = new byte[RoundUp(cut)];
		try
		{
			using var cipher = new BlockCipher(key);
			cipher.DecryptCbc(iv, encrypted, 0, output.Length, output, 0);
		}
		catch (CryptographicException e)
		{
			CryptographicOperations.ZeroMemory(output);

			throw new InvalidDataException($"The workbook's encryption can't be decrypted: {e.Message}", e);
		}

		return output;
	}

	/// <summary>Decrypts an integrity value with the secret key and the IV of its block key: as many blocks as the output holds.</summary>
	/// <param name="key">The secret key.</param>
	/// <param name="blockKey">The value's block key.</param>
	/// <param name="encrypted">The value, at least as long as <paramref name="output"/>.</param>
	/// <param name="output">Where the plaintext goes: whole blocks.</param>
	/// <exception cref="InvalidDataException">The platform's AES transform failed.</exception>
	private static void DecryptValue(PackageKey key, ReadOnlySpan<byte> blockKey, byte[] encrypted, byte[] output)
	{
		try
		{
			key.Decrypt(blockKey, encrypted, output.Length, output);
		}
		catch (CryptographicException e)
		{
			throw new InvalidDataException($"The workbook's encryption can't be decrypted: {e.Message}", e);
		}
	}

	/// <summary>Clears an array that held a key or a verifier, if there is one.</summary>
	/// <param name="bytes">The array, or <see langword="null"/>.</param>
	private static void Clear(byte[]? bytes)
	{
		if (bytes is not null)
		{
			CryptographicOperations.ZeroMemory(bytes);
		}
	}

	/// <summary>Makes the package's key from the secret key: AES with it, and <c>keyData</c>'s hash and salt for the IVs.</summary>
	/// <param name="secret">The secret key: <c>keyData</c>'s key size.</param>
	/// <returns>The key.</returns>
	private PackageKey CreateKey(ReadOnlySpan<byte> secret)
	{
		var cipher = new BlockCipher(secret);
		try
		{
			return new PackageKey(cipher, new PasswordHash(keyData.Hash), keyData.Salt);
		}
		catch
		{
			cipher.Dispose();

			throw;
		}
	}

	/// <summary>The parameters of <c>keyData</c> or a key encryptor, checked.</summary>
	/// <param name="Hash">The hash.</param>
	/// <param name="KeyBytes">The key's bytes: 16, 24 or 32.</param>
	/// <param name="HashSize">The hash's bytes.</param>
	/// <param name="Salt">The salt.</param>
	private sealed record Parameters(HashAlgorithmName Hash, int KeyBytes, int HashSize, byte[] Salt)
	{
		/// <summary>The salt's bytes.</summary>
		public int SaltSize => Salt.Length;
	}
}
