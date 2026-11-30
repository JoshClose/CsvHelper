using System;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace CsvHelper.Excel;

/// <summary>
/// The secret key of an encrypted package, once a password has unlocked it: what decrypts the package's segments of 4,096
/// bytes, and agile encryption's integrity values. Agile encryption decrypts in CBC, each segment's IV the hash of
/// <c>keyData</c>'s salt and the segment's number, and each value's the hash of the salt and its block key
/// ([MS-OFFCRYPTO] 2.3.4.12, 2.3.4.14, 2.3.4.15); standard encryption in ECB, with no IV (2.3.4.9).
/// </summary>
/// <remarks>
/// One cipher for the key, made once, and for agile encryption one hash of <c>keyData</c>'s algorithm, reused for every
/// IV. Disposing the key disposes both, which clears the key the cipher holds.
/// </remarks>
internal sealed class PackageKey : IDisposable
{
	private readonly BlockCipher cipher;
	private readonly PasswordHash? ivHash;
	private readonly byte[]? salt;

	/// <summary>Creates the key of a package of standard encryption: AES in ECB.</summary>
	/// <param name="cipher">The cipher of the secret key, which the key owns.</param>
	public PackageKey(BlockCipher cipher)
	{
		this.cipher = cipher;
	}

	/// <summary>Creates the key of a package of agile encryption: AES in CBC, each IV from <c>keyData</c>'s hash and salt.</summary>
	/// <param name="cipher">The cipher of the secret key, which the key owns.</param>
	/// <param name="ivHash"><c>keyData</c>'s hash, which the key owns.</param>
	/// <param name="salt"><c>keyData</c>'s salt.</param>
	public PackageKey(BlockCipher cipher, PasswordHash ivHash, byte[] salt)
	{
		this.cipher = cipher;
		this.ivHash = ivHash;
		this.salt = salt;
	}

	/// <summary>Decrypts a segment of the package.</summary>
	/// <param name="index">The segment's number, from 0: 32 bits for agile encryption.</param>
	/// <param name="input">The segment's ciphertext, from its start.</param>
	/// <param name="count">The ciphertext's bytes: whole blocks.</param>
	/// <param name="output">Where the plaintext goes, from its start: another array than <paramref name="input"/>.</param>
	/// <exception cref="CryptographicException">The platform's AES transform failed, which it never should.</exception>
	public void DecryptSegment(long index, byte[] input, int count, byte[] output)
	{
		if (ivHash is null)
		{
			cipher.Decrypt(input, 0, count, output, 0);

			return;
		}

		Span<byte> number = stackalloc byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(number, (uint)index);
		Decrypt(number, input, count, output);
	}

	/// <summary>
	/// Decrypts in CBC with the IV of a block key, as agile encryption decrypts its segments and its integrity values: the IV
	/// is the hash of <c>keyData</c>'s salt and the block key, cut to a block or padded to it with <c>0x36</c>.
	/// </summary>
	/// <param name="blockKey">The block key: a segment's number, 4 bytes little endian, or a value's constant.</param>
	/// <param name="input">The ciphertext, from its start.</param>
	/// <param name="count">The ciphertext's bytes: whole blocks.</param>
	/// <param name="output">Where the plaintext goes, from its start: another array than <paramref name="input"/>.</param>
	/// <exception cref="InvalidOperationException">The key is standard encryption's, which has no IV.</exception>
	/// <exception cref="CryptographicException">The platform's AES transform failed, which it never should.</exception>
	public void Decrypt(ReadOnlySpan<byte> blockKey, byte[] input, int count, byte[] output)
	{
		if (ivHash is null)
		{
			throw new InvalidOperationException("Standard encryption's key decrypts in ECB, with no IV.");
		}

		Span<byte> iv = stackalloc byte[BlockCipher.BlockSize];
		ivHash.Derive(salt, blockKey, iv);
		cipher.DecryptCbc(iv, input, 0, count, output, 0);
	}

	/// <summary>Disposes the cipher, which clears the key it holds, and the hash.</summary>
	public void Dispose()
	{
		cipher.Dispose();
		ivHash?.Dispose();
	}
}
