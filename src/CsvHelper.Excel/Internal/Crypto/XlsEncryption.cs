using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Threading;

namespace CsvHelper.Excel;

/// <summary>
/// The encryption of a password-protected <c>.xls</c>, as its <c>FilePass</c> record gives it ([MS-XLS] 2.4.117): binary
/// RC4 ([MS-OFFCRYPTO] 2.3.6) or RC4 CryptoAPI (2.3.5), read and checked before any hashing; the passwords tried; and the
/// decryptor of the <c>Workbook</c> stream's record bodies (<see cref="XlsDecryptor"/>) a password unlocks. XOR
/// obfuscation is refused by name (Phase 10's decision 19).
/// </summary>
/// <remarks>
/// <para>
/// <b>The record.</b> <c>FilePass</c> follows the globals' BOF, in the clear: its encryption type, 0 for XOR obfuscation
/// or 1 for RC4, then RC4's version. Version 1.1 is binary RC4: a salt, an encrypted verifier and its encrypted hash, 16
/// bytes each. Versions 2.2, 3.2 and 4.2 are RC4 CryptoAPI, in standard encryption's layout (<see cref="StandardEncryption"/>):
/// flags, the header's size, the header (its algorithm RC4, <c>0x6801</c> or 0 without <c>fAES</c>; its hash SHA-1,
/// <c>0x8004</c> or 0; a key of 40 to 128 bits in steps of 8, 0 meaning 40) and the verifier (a 16-byte salt, the encrypted
/// verifier, and its encrypted hash of 20 bytes). Excel writes RC4 CryptoAPI with 128-bit keys, and binary RC4 for its
/// default password; LibreOffice writes binary RC4; Apache POI either, its CryptoAPI keys of 40 bits. Another algorithm or
/// hash, or a third-party module (<c>fExternal</c>), is <see cref="NotSupportedException"/> naming it; a field past the
/// record, or a type, version or size no producer writes, is <see cref="InvalidDataException"/>. As standard encryption's
/// header is read, the algorithm's id decides (<c>fAES</c> beside RC4's id is read as RC4), <c>fCryptoAPI</c> isn't
/// required, and the provider's type and name, the reserved fields and <c>fDocProps</c> are ignored: only the
/// <c>Workbook</c> stream is read, so property sets moved into an <c>encryption</c> stream (POI's) don't matter.
/// </para>
/// <para>
/// <b>The keys</b>, as the heavy check's <c>rc4xls.py</c> has them for the files' 40 and 128 bits, verified against Excel's,
/// LibreOffice's and POI's files and msoffcrypto-tool (the plan's recommendation 3); and for 48 to 120 bits as [MS-OFFCRYPTO]
/// 2.3.5.2, POI and msoffcrypto-tool have them (step 8's decision 5). Binary RC4's base is <c>MD5(password)</c> cut to 5
/// bytes, then the MD5 of 16 copies of those 5 bytes and the salt, cut to 5 again; RC4 CryptoAPI's base is
/// <c>H0 = SHA1(salt + password)</c>. Each 1,024-byte block of the stream has its own RC4 key, the hash of the base and the
/// block's number (4 bytes, little endian): MD5's 16 bytes whole; SHA-1's cut to the key's size. Only a 40-bit key is
/// padded, with 11 zero bytes to 128 bits; a key of 48 to 120 bits is used as it is cut. That departs from
/// <c>rc4xls.py</c>, which pads every key under 128 bits with zeros, a reading no producer's file can settle, since none
/// has such a key: decision 5 follows the spec and the two independent implementations, and msoffcrypto-tool's decryption
/// of 40, 56 and 128-bit streams is the tests' known answer. The password is its UTF-16 code units, little endian, used
/// whole.
/// </para>
/// <para>
/// <b>The verifier:</b> one RC4 stream of block 0's key, over the encrypted verifier and then its encrypted hash; the
/// verifier's hash (MD5 or SHA-1) must equal the hash, compared in fixed time.
/// </para>
/// <para>
/// <b>The passwords tried</b> (decision 13): the one given, if any (the empty string is one), then Excel's default,
/// <c>VelvetSweatshop</c>, unless it is the one given: Excel encrypts an <c>.xls</c> whose structure has a password with
/// it, in binary RC4. A try is a few hashes, with no spin, so it isn't canceled.
/// </para>
/// </remarks>
internal sealed class XlsEncryption
{
	/// <summary>The message of an <c>.xls</c> protected with XOR obfuscation (decision 19).</summary>
	public const string XorNotDecrypted =
		"The workbook is an .xls protected with XOR obfuscation, the weak protection older Excel versions offered, which CsvHelper.Excel doesn't decrypt: " +
		"it decrypts an .xls's binary RC4 and RC4 CryptoAPI encryption, as Excel 97 to 365, LibreOffice and Apache POI encrypt.";

	/// <summary><c>FilePass</c>'s encryption type of XOR obfuscation.</summary>
	private const ushort XorType = 0;

	/// <summary><c>FilePass</c>'s encryption type of RC4, binary or CryptoAPI.</summary>
	private const ushort Rc4Type = 1;

	/// <summary>The bytes of a salt, of an encrypted verifier, and of binary RC4's encrypted verifier's hash: 16 each.</summary>
	private const int FieldSize = 16;

	/// <summary>The bytes of binary RC4's <c>FilePass</c>: its type, version, salt, verifier and verifier's hash.</summary>
	private const int BinaryRc4Size = 6 + (3 * FieldSize);

	/// <summary>The bytes of RC4 CryptoAPI's <c>FilePass</c> before its header: its type, version, flags and the header's size.</summary>
	private const int CryptoApiPrefix = 14;

	/// <summary>The bytes of the fixed fields of the header, before the provider's name.</summary>
	private const int HeaderFields = 32;

	/// <summary>The bytes of SHA-1's hash, RC4 CryptoAPI's verifier's.</summary>
	private const int Sha1Size = 20;

	/// <summary>The bytes of RC4 CryptoAPI's verifier: the salt's size, the salt, the verifier, the hash's size and the hash.</summary>
	private const int VerifierSize = 4 + FieldSize + FieldSize + 4 + Sha1Size;

	/// <summary>The bytes of binary RC4's base: its hashes are cut to 5.</summary>
	private const int TruncatedSize = 5;

	/// <summary><c>fExternal</c>: the encryption is a third-party module's.</summary>
	private const uint ExternalFlag = 0x10;

	/// <summary><c>fAES</c>: the encryption is AES.</summary>
	private const uint AesFlag = 0x20;

	private readonly byte[] salt;
	private readonly byte[] encryptedVerifier;
	private readonly byte[] encryptedVerifierHash;

	/// <summary>Creates the encryption from its checked parameters.</summary>
	/// <param name="isCryptoApi">Whether it is RC4 CryptoAPI, rather than binary RC4.</param>
	/// <param name="keyBits">The RC4 key's bits: 40 to 128 for RC4 CryptoAPI, 128 for binary RC4.</param>
	/// <param name="salt">The salt, 16 bytes.</param>
	/// <param name="encryptedVerifier">The encrypted verifier, 16 bytes.</param>
	/// <param name="encryptedVerifierHash">The encrypted verifier's hash: 16 bytes (MD5) or 20 (SHA-1).</param>
	private XlsEncryption(bool isCryptoApi, int keyBits, byte[] salt, byte[] encryptedVerifier, byte[] encryptedVerifierHash)
	{
		IsCryptoApi = isCryptoApi;
		KeyBits = keyBits;
		this.salt = salt;
		this.encryptedVerifier = encryptedVerifier;
		this.encryptedVerifierHash = encryptedVerifierHash;
	}

	/// <summary>Whether the encryption is RC4 CryptoAPI, whose keys are SHA-1's, rather than binary RC4, whose keys are MD5's.</summary>
	public bool IsCryptoApi { get; }

	/// <summary>
	/// The bits of each block's RC4 key, as the file gives them: RC4 CryptoAPI's 40 to 128 (a 40-bit key is padded with
	/// zeros to 128 bits); binary RC4's 128, made from a base of 40.
	/// </summary>
	public int KeyBits { get; }

	/// <summary>
	/// Reads and checks a <c>FilePass</c> record's body, then tries the passwords: the one given, if any, then Excel's
	/// default, unless it is the one given.
	/// </summary>
	/// <param name="filePass">The <c>FilePass</c> record's body, as the <c>Workbook</c> stream holds it.</param>
	/// <param name="password">The password given, or <see langword="null"/> for none.</param>
	/// <returns>The decryptor of the stream's record bodies, which the caller disposes.</returns>
	/// <exception cref="ExcelPasswordException">Neither the password given nor Excel's default opens the workbook.</exception>
	/// <exception cref="InvalidDataException">The record is cut short, or has a type, version or size no producer writes.</exception>
	/// <exception cref="NotSupportedException">
	/// The workbook is protected with XOR obfuscation, or encrypted with another algorithm or hash than RC4 and MD5 or
	/// SHA-1, or by a third-party module; or the system's cryptography policy refuses MD5 or SHA-1.
	/// </exception>
	public static XlsDecryptor Unlock(ReadOnlySpan<byte> filePass, string? password)
	{
		var encryption = Parse(filePass);
		if (password is not null && encryption.TryUnlock(password) is { } given)
		{
			return given;
		}

		if (!string.Equals(password, EncryptedPackage.DefaultPassword, StringComparison.Ordinal) && encryption.TryUnlock(EncryptedPackage.DefaultPassword) is { } fallback)
		{
			return fallback;
		}

		throw new ExcelPasswordException(password is null ? EncryptedPackage.NeedsPassword : EncryptedPackage.WrongPassword, password is not null);
	}

	/// <summary>Reads and checks a <c>FilePass</c> record's body, before any hashing.</summary>
	/// <param name="filePass">The record's body.</param>
	/// <returns>The encryption.</returns>
	/// <exception cref="InvalidDataException">The record is cut short, or has a type, version or size no producer writes.</exception>
	/// <exception cref="NotSupportedException">
	/// The workbook is protected with XOR obfuscation, or encrypted with another algorithm or hash than RC4 and MD5 or
	/// SHA-1, or by a third-party module.
	/// </exception>
	public static XlsEncryption Parse(ReadOnlySpan<byte> filePass)
	{
		if (filePass.Length < 2)
		{
			throw CutShort(filePass.Length, 2, "its encryption type");
		}

		var type = BinaryPrimitives.ReadUInt16LittleEndian(filePass);
		if (type == XorType)
		{
			throw new NotSupportedException(XorNotDecrypted);
		}

		if (type != Rc4Type)
		{
			throw Damaged($"its encryption type is {type}, neither XOR obfuscation's 0 nor RC4's 1");
		}

		if (filePass.Length < 6)
		{
			throw CutShort(filePass.Length, 6, "its encryption type and RC4's version");
		}

		var major = BinaryPrimitives.ReadUInt16LittleEndian(filePass.Slice(2));
		var minor = BinaryPrimitives.ReadUInt16LittleEndian(filePass.Slice(4));
		if (major == 1 && minor == 1)
		{
			if (filePass.Length < BinaryRc4Size)
			{
				throw CutShort(filePass.Length, BinaryRc4Size, "binary RC4's version, salt, verifier and verifier's hash");
			}

			return new XlsEncryption(
				false,
				128,
				filePass.Slice(6, FieldSize).ToArray(),
				filePass.Slice(6 + FieldSize, FieldSize).ToArray(),
				filePass.Slice(6 + (2 * FieldSize), FieldSize).ToArray());
		}

		if (minor == 2 && major is 2 or 3 or 4)
		{
			return ParseCryptoApi(filePass);
		}

		throw Damaged($"its RC4 encryption is version {major}.{minor}, neither binary RC4's 1.1 nor RC4 CryptoAPI's 2.2, 3.2 or 4.2");
	}

	/// <summary>
	/// Tries a password: makes the base of the keys from it and checks the verifier with block 0's key.
	/// </summary>
	/// <param name="password">The password, used whole.</param>
	/// <returns>The decryptor when the password verifies, which the caller disposes; else <see langword="null"/>.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="password"/> is <see langword="null"/>.</exception>
	/// <exception cref="NotSupportedException">The system's cryptography policy, such as FIPS mode, or the platform refuses MD5 or SHA-1.</exception>
	public XlsDecryptor? TryUnlock(string password)
	{
		ArgumentNullException.ThrowIfNull(password);
		var algorithm = IsCryptoApi ? HashAlgorithmName.SHA1 : HashAlgorithmName.MD5;
		Span<byte> keyBase = stackalloc byte[Sha1Size];
		XlsDecryptor? decryptor = null;
		try
		{
			var baseLength = MakeBase(algorithm, password, keyBase);
			var keyBytes = IsCryptoApi ? KeyBits / 8 : FieldSize;
			decryptor = new XlsDecryptor(algorithm, keyBase.Slice(0, baseLength), keyBytes, KeyBits == 40 ? FieldSize : keyBytes);
			if (!decryptor.Verifies(encryptedVerifier, encryptedVerifierHash))
			{
				return null;
			}

			var unlocked = decryptor;
			decryptor = null;

			return unlocked;
		}
		finally
		{
			decryptor?.Dispose();
			CryptographicOperations.ZeroMemory(keyBase);
		}
	}

	/// <summary>Reads and checks RC4 CryptoAPI's <c>FilePass</c>: its flags, header and verifier.</summary>
	/// <param name="filePass">The record's body, of version 2.2, 3.2 or 4.2.</param>
	/// <returns>The encryption.</returns>
	/// <exception cref="InvalidDataException">A field is past the record, or a size isn't one RC4 CryptoAPI has.</exception>
	/// <exception cref="NotSupportedException">The algorithm or hash isn't RC4 and SHA-1, or a third-party module made it.</exception>
	private static XlsEncryption ParseCryptoApi(ReadOnlySpan<byte> filePass)
	{
		if (filePass.Length < CryptoApiPrefix)
		{
			throw CutShort(filePass.Length, CryptoApiPrefix, "RC4 CryptoAPI's version, flags and header's size");
		}

		var size = BinaryPrimitives.ReadUInt32LittleEndian(filePass.Slice(10));
		if (size < HeaderFields || size > (uint)(filePass.Length - CryptoApiPrefix))
		{
			throw Damaged($"its header's size is {size} bytes, where the header has at least {HeaderFields} and the record {filePass.Length - CryptoApiPrefix} after the size");
		}

		var header = filePass.Slice(CryptoApiPrefix, (int)size);
		var flags = BinaryPrimitives.ReadUInt32LittleEndian(filePass.Slice(6)) | BinaryPrimitives.ReadUInt32LittleEndian(header);
		if ((flags & ExternalFlag) != 0)
		{
			throw EncryptedPackage.Extensible(StandardEncryption.Provider(header));
		}

		var algorithm = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(8));
		var hash = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(12));
		var keySize = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(16));
		if (algorithm != 0x6801 && (algorithm != 0 || (flags & AesFlag) != 0))
		{
			throw Unsupported(algorithm switch
			{
				0 or 0x660E => "AES-128",
				0x660F => "AES-192",
				0x6610 => "AES-256",
				_ => $"the algorithm 0x{algorithm:X4}",
			});
		}

		if (hash is not (0 or 0x8004))
		{
			throw Unsupported(hash == 0x8003 ? "RC4 and MD5" : $"RC4 and the hash 0x{hash:X4}");
		}

		var bits = keySize == 0 ? 40 : keySize;
		if (bits is < 40 or > 128 || bits % 8 != 0)
		{
			throw Damaged($"its key size is {keySize} bits, where RC4 CryptoAPI's is 40 to 128 in steps of 8, or 0 for 40");
		}

		var at = CryptoApiPrefix + header.Length;
		if (filePass.Length - at < VerifierSize)
		{
			throw Damaged($"its verifier is cut short: it has {filePass.Length - at} bytes, fewer than the {VerifierSize} of RC4 CryptoAPI's");
		}

		var saltSize = BinaryPrimitives.ReadUInt32LittleEndian(filePass.Slice(at));
		if (saltSize != FieldSize)
		{
			throw Damaged($"its verifier's salt size is {saltSize}, where it is always {FieldSize}");
		}

		var hashSize = BinaryPrimitives.ReadUInt32LittleEndian(filePass.Slice(at + 4 + (2 * FieldSize)));
		if (hashSize != Sha1Size)
		{
			throw Damaged($"its verifier's hash size is {hashSize}, where SHA-1's is {Sha1Size}");
		}

		return new XlsEncryption(
			true,
			(int)bits,
			filePass.Slice(at + 4, FieldSize).ToArray(),
			filePass.Slice(at + 4 + FieldSize, FieldSize).ToArray(),
			filePass.Slice(at + 8 + (2 * FieldSize), Sha1Size).ToArray());
	}

	/// <summary>The exception for an algorithm or hash in RC4 CryptoAPI's header that isn't decrypted here.</summary>
	/// <param name="what">The algorithm, as the message names it.</param>
	/// <returns>The exception.</returns>
	private static NotSupportedException Unsupported(string what) =>
		new($"The workbook is an .xls encrypted with {what} (CryptoAPI), which CsvHelper.Excel doesn't decrypt: it decrypts an .xls's binary RC4, and " +
			"RC4 CryptoAPI with SHA-1, as Excel 97 to 365, LibreOffice and Apache POI encrypt.");

	/// <summary>The exception for a <c>FilePass</c> record that breaks its layout.</summary>
	/// <param name="detail">What is wrong, as a clause.</param>
	/// <returns>The exception.</returns>
	private static InvalidDataException Damaged(string detail) => new($"The workbook's FilePass is damaged: {detail}.");

	/// <summary>The exception for a <c>FilePass</c> record shorter than its fields.</summary>
	/// <param name="length">The record's bytes.</param>
	/// <param name="needed">The bytes its fields need.</param>
	/// <param name="what">The fields, as the message names them.</param>
	/// <returns>The exception.</returns>
	private static InvalidDataException CutShort(int length, int needed, string what) => Damaged($"it is cut short: it has {length} bytes, fewer than the {needed} of {what}");

	/// <summary>
	/// Makes the base of the keys from a password: RC4 CryptoAPI's <c>SHA1(salt + password)</c>, or binary RC4's 5 bytes of
	/// <c>MD5(16 x (MD5(password)[0..5] + salt))</c>.
	/// </summary>
	/// <param name="algorithm">SHA-1 or MD5.</param>
	/// <param name="password">The password.</param>
	/// <param name="keyBase">Where the base goes: 20 bytes, of which it fills the base's.</param>
	/// <returns>The base's bytes: 20 or 5.</returns>
	/// <exception cref="NotSupportedException">The system's cryptography policy or the platform refuses the algorithm.</exception>
	private int MakeBase(HashAlgorithmName algorithm, string password, Span<byte> keyBase)
	{
		using var hash = new PasswordHash(algorithm);
		if (IsCryptoApi)
		{
			hash.Spin(password, salt, 0, true, keyBase, CancellationToken.None);

			return Sha1Size;
		}

		Span<byte> first = stackalloc byte[FieldSize];
		Span<byte> repeated = stackalloc byte[FieldSize * (TruncatedSize + FieldSize)];
		Span<byte> second = stackalloc byte[FieldSize];
		try
		{
			hash.Spin(password, default, 0, true, first, CancellationToken.None);
			for (var i = 0; i < FieldSize; i++)
			{
				first.Slice(0, TruncatedSize).CopyTo(repeated.Slice(i * (TruncatedSize + FieldSize)));
				salt.CopyTo(repeated.Slice((i * (TruncatedSize + FieldSize)) + TruncatedSize));
			}

			hash.Hash(repeated, default, second);
			second.Slice(0, TruncatedSize).CopyTo(keyBase);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(first);
			CryptographicOperations.ZeroMemory(repeated);
			CryptographicOperations.ZeroMemory(second);
		}

		return TruncatedSize;
	}
}
