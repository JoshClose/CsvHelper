using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace CsvHelper.Excel;

/// <summary>
/// Standard encryption ([MS-OFFCRYPTO] 2.3.4.5 to 2.3.4.9), as Excel 2007, LibreOffice and Apache POI write it: the
/// <c>EncryptionInfo</c> stream's binary header and verifier, read and checked; the key of 50,000 SHA-1 iterations; the
/// verifier; and AES in ECB over the package. It has no integrity check.
/// </summary>
/// <remarks>
/// <para>
/// <b>The header</b> is the stream's version and flags, the header's size, then the <c>EncryptionHeader</c> (its flags,
/// algorithm, hash algorithm, key size, provider type, two reserved fields and the provider's name) and the
/// <c>EncryptionVerifier</c> after it. The algorithm decides: AES-128, -192 or -256 (<c>0x660E</c>, <c>0x660F</c>,
/// <c>0x6610</c>, or 0 with <c>fAES</c>), with SHA-1 (<c>0x8004</c>, or 0). RC4 (<c>0x6801</c>, or 0 without <c>fAES</c>),
/// another algorithm or hash, and a third-party module (<c>fExternal</c>) are <see cref="NotSupportedException"/> naming
/// them. The provider's type and name and the first reserved field are ignored, as Excel 2007's files need (one has a
/// non-zero <c>Reserved1</c>, another a 164-byte header naming a "(Prototype)" provider); a key size of 0 is the
/// algorithm's.
/// </para>
/// <para>
/// <b>The key</b> (2.3.4.7): <c>H0 = SHA1(salt + password)</c>, 50,000 iterations of <c>SHA1(i + Hn-1)</c>, then
/// <c>Hfinal = SHA1(Hn + 0)</c>; <c>X1</c> and <c>X2</c> are the SHA-1 of 64 bytes of <c>0x36</c> and of <c>0x5C</c>, each
/// XORed with <c>Hfinal</c>; the key is the first bytes of <c>X1 + X2</c>. <b>The verifier</b> (2.3.4.8): the 16 bytes of
/// <c>EncryptedVerifier</c> and the first 20 of <c>EncryptedVerifierHash</c>, decrypted in ECB, the second the SHA-1 of the
/// first, compared in fixed time.
/// </para>
/// </remarks>
internal sealed class StandardEncryption : PackageEncryption
{
	/// <summary>The iterations of standard encryption's spin, fixed.</summary>
	public const int SpinCount = 50_000;

	/// <summary>The bytes of the fixed fields of <c>EncryptionHeader</c>, before the provider's name.</summary>
	private const int HeaderFields = 32;

	/// <summary>The bytes of the verifier's salt: always 16.</summary>
	private const int SaltSize = 16;

	/// <summary>The bytes of the verifier's hash: SHA-1's 20.</summary>
	private const int VerifierHashSize = 20;

	/// <summary>The bytes of the encrypted verifier's hash: SHA-1's 20, padded to AES's blocks.</summary>
	private const int EncryptedVerifierHashSize = 32;

	/// <summary>The most characters of the provider's name read for a message.</summary>
	private const int ProviderLength = 256;

	/// <summary><c>fCryptoAPI</c>: the encryption is a CryptoAPI provider's.</summary>
	private const uint CryptoApiFlag = 0x04;

	/// <summary><c>fExternal</c>: the encryption is a third-party module's (extensible encryption).</summary>
	private const uint ExternalFlag = 0x10;

	/// <summary><c>fAES</c>: the encryption is AES.</summary>
	private const uint AesFlag = 0x20;

	private readonly byte[] salt;
	private readonly byte[] encryptedVerifier;
	private readonly byte[] encryptedVerifierHash;
	private readonly int keyBytes;

	/// <summary>Creates the encryption from its checked parameters.</summary>
	/// <param name="salt">The verifier's salt, 16 bytes.</param>
	/// <param name="encryptedVerifier">The encrypted verifier, 16 bytes.</param>
	/// <param name="encryptedVerifierHash">The encrypted verifier's hash, 32 bytes.</param>
	/// <param name="keyBytes">The key's bytes: 16, 24 or 32.</param>
	private StandardEncryption(byte[] salt, byte[] encryptedVerifier, byte[] encryptedVerifierHash, int keyBytes)
	{
		this.salt = salt;
		this.encryptedVerifier = encryptedVerifier;
		this.encryptedVerifierHash = encryptedVerifierHash;
		this.keyBytes = keyBytes;
	}

	/// <inheritdoc/>
	public override bool IsAgile => false;

	/// <summary>Reads and checks an <c>EncryptionInfo</c> stream of version 2.2, 3.2 or 4.2.</summary>
	/// <param name="info">The stream's bytes.</param>
	/// <returns>The encryption.</returns>
	/// <exception cref="InvalidDataException">The header or the verifier is cut short or breaks its schema.</exception>
	/// <exception cref="NotSupportedException">The algorithm or hash isn't AES and SHA-1, or a third-party module made it.</exception>
	public static StandardEncryption Parse(byte[] info)
	{
		var header = Header(info);
		var flags = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(4)) | BinaryPrimitives.ReadUInt32LittleEndian(header);
		if ((flags & ExternalFlag) != 0)
		{
			throw EncryptedPackage.Extensible(Provider(header));
		}

		var algorithm = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8));
		var hash = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12));
		var keySize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(16));
		var bits = algorithm switch
		{
			0x660E => 128,
			0x660F => 192,
			0x6610 => 256,
			0 when (flags & AesFlag) != 0 => 128,
			_ => 0,
		};
		if (bits == 0)
		{
			var name = algorithm is 0x6801 or 0 ? "RC4" : $"the algorithm 0x{algorithm:X4}";
			throw Unsupported($"{name} ({((flags & CryptoApiFlag) != 0 ? "CryptoAPI" : "no CryptoAPI")})");
		}

		if (hash is not (0 or 0x8004))
		{
			throw Unsupported($"AES-{bits} and the hash 0x{hash:X4}");
		}

		if (keySize != 0 && keySize != bits)
		{
			throw Damaged($"its key size is {keySize} bits, where AES-{bits}'s is {bits}");
		}

		// The verifier after the header: its salt's size, the salt, the verifier, its hash's size and the hash.
		var at = 12 + header.Length;
		if (info.Length - at < 4 + SaltSize + 16 + 4 + EncryptedVerifierHashSize)
		{
			throw Damaged($"its verifier is cut short: it has {info.Length - at} bytes, fewer than the {4 + SaltSize + 16 + 4 + EncryptedVerifierHashSize} of AES's");
		}

		var saltSize = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(at));
		if (saltSize != SaltSize)
		{
			throw Damaged($"its verifier's salt size is {saltSize}, where it is always {SaltSize}");
		}

		var verifierHashSize = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(at + 4 + SaltSize + 16));
		if (verifierHashSize != VerifierHashSize)
		{
			throw Damaged($"its verifier's hash size is {verifierHashSize}, where SHA-1's is {VerifierHashSize}");
		}

		return new StandardEncryption(
			info.AsSpan(at + 4, SaltSize).ToArray(),
			info.AsSpan(at + 4 + SaltSize, 16).ToArray(),
			info.AsSpan(at + 4 + SaltSize + 16 + 4, EncryptedVerifierHashSize).ToArray(),
			bits / 8);
	}

	/// <summary>
	/// The provider's name of an <c>EncryptionInfo</c> stream whose header can be read, for the message of extensible
	/// encryption, which a third-party module made.
	/// </summary>
	/// <param name="info">The stream's bytes.</param>
	/// <returns>The name, or <see langword="null"/> when the header can't be read or names none.</returns>
	public static string? TryReadProvider(byte[] info)
	{
		try
		{
			return Provider(Header(info));
		}
		catch (InvalidDataException)
		{
			return null;
		}
	}

	/// <inheritdoc/>
	public override PackageKey? TryUnlock(string password, CancellationToken cancellationToken)
	{
		using var hash = new PasswordHash(HashAlgorithmName.SHA1);
		var key = new byte[keyBytes];
		var verifier = new byte[16];
		var verifierHash = new byte[EncryptedVerifierHashSize];
		BlockCipher? cipher = null;
		try
		{
			Span<byte> spun = stackalloc byte[VerifierHashSize];
			Span<byte> final = stackalloc byte[VerifierHashSize];
			Span<byte> pad = stackalloc byte[64];
			Span<byte> derived = stackalloc byte[2 * VerifierHashSize];
			Span<byte> block = stackalloc byte[4];
			try
			{
				hash.Spin(password, salt, SpinCount, true, spun, cancellationToken);
				BinaryPrimitives.WriteUInt32LittleEndian(block, 0);
				hash.Hash(spun, block, final);
				Xor(final, 0x36, pad);
				hash.Hash(pad, default, derived);
				Xor(final, 0x5C, pad);
				hash.Hash(pad, default, derived.Slice(VerifierHashSize));
				derived.Slice(0, keyBytes).CopyTo(key);
			}
			finally
			{
				CryptographicOperations.ZeroMemory(spun);
				CryptographicOperations.ZeroMemory(final);
				CryptographicOperations.ZeroMemory(pad);
				CryptographicOperations.ZeroMemory(derived);
			}

			cipher = new BlockCipher(key);
			cipher.Decrypt(encryptedVerifier, 0, encryptedVerifier.Length, verifier, 0);
			cipher.Decrypt(encryptedVerifierHash, 0, encryptedVerifierHash.Length, verifierHash, 0);
			Span<byte> expected = stackalloc byte[VerifierHashSize];
			hash.Hash(verifier, default, expected);
			var verifies = CryptographicOperations.FixedTimeEquals(expected, verifierHash.AsSpan(0, VerifierHashSize));
			CryptographicOperations.ZeroMemory(expected);
			if (!verifies)
			{
				return null;
			}

			var unlocked = new PackageKey(cipher);
			cipher = null;

			return unlocked;
		}
		catch (CryptographicException e)
		{
			throw new InvalidDataException($"The workbook's encryption can't be decrypted: {e.Message}", e);
		}
		finally
		{
			cipher?.Dispose();
			CryptographicOperations.ZeroMemory(key);
			CryptographicOperations.ZeroMemory(verifier);
			CryptographicOperations.ZeroMemory(verifierHash);
		}
	}

	/// <summary>
	/// The <c>EncryptionHeader</c> of an <c>EncryptionInfo</c> stream: the bytes its size gives after the stream's version,
	/// flags and size, checked against the stream's bytes before they are used.
	/// </summary>
	/// <param name="info">The stream's bytes.</param>
	/// <returns>The header's bytes.</returns>
	/// <exception cref="InvalidDataException">The size is less than the header's fixed fields, or past the stream.</exception>
	private static ReadOnlySpan<byte> Header(byte[] info)
	{
		if (info.Length < 12)
		{
			throw Damaged($"it is cut short: it has {info.Length} bytes, fewer than the 12 of its version, flags and header's size");
		}

		var size = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(8));
		if (size < HeaderFields || size > (uint)(info.Length - 12))
		{
			throw Damaged($"its header's size is {size} bytes, where the header has at least {HeaderFields} and the stream {info.Length - 12} after the size");
		}

		return info.AsSpan(12, (int)size);
	}

	/// <summary>
	/// The provider's name in a header: UTF-16 to its first null character or the header's end, at most 256 characters.
	/// An <c>.xls</c>'s RC4 CryptoAPI header has the same layout (<see cref="XlsEncryption"/>).
	/// </summary>
	/// <param name="header">The header, its fixed fields and the name after them.</param>
	/// <returns>The name; <see langword="null"/> when it is empty.</returns>
	public static string? Provider(ReadOnlySpan<byte> header)
	{
		var bytes = header.Slice(HeaderFields);
		var length = 0;
		while (length + 1 < bytes.Length && length < 2 * ProviderLength && (bytes[length] != 0 || bytes[length + 1] != 0))
		{
			length += 2;
		}

		return length == 0 ? null : Encoding.Unicode.GetString(bytes.Slice(0, length).ToArray());
	}

	/// <summary>XORs 64 bytes of a pad's byte with a hash, padded with zeros: <c>X1</c>'s and <c>X2</c>'s input.</summary>
	/// <param name="hash">The hash, 20 bytes.</param>
	/// <param name="value">The pad's byte: <c>0x36</c> or <c>0x5C</c>.</param>
	/// <param name="destination">The 64 bytes.</param>
	private static void Xor(ReadOnlySpan<byte> hash, byte value, Span<byte> destination)
	{
		destination.Fill(value);
		for (var i = 0; i < hash.Length; i++)
		{
			destination[i] ^= hash[i];
		}
	}

	/// <summary>The exception for an algorithm standard encryption here doesn't decrypt.</summary>
	/// <param name="what">The algorithm, as the message names it.</param>
	/// <returns>The exception.</returns>
	private static NotSupportedException Unsupported(string what) =>
		new($"The workbook is encrypted with {what} (standard encryption), which CsvHelper.Excel doesn't decrypt: it decrypts standard encryption's AES " +
			"with SHA-1, as Excel 2007 and LibreOffice encrypt.");

	/// <summary>The exception for a header or verifier that is cut short or breaks its schema.</summary>
	/// <param name="detail">What is wrong, as a clause.</param>
	/// <returns>The exception.</returns>
	private static InvalidDataException Damaged(string detail) => new($"The workbook's EncryptionInfo is damaged: {detail}.");
}
