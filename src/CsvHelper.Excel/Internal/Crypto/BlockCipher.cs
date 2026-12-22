using System;
using System.Security.Cryptography;

namespace CsvHelper.Excel;

/// <summary>
/// AES decryption with one key: ECB, and CBC as ECB and then each block XORed with the ciphertext before it (or the IV),
/// on every target. One ECB transform is made for the key, once, and serves every block after: a workbook's segments
/// don't each make a transform, which on .NET Framework costs a handle of the system's provider.
/// </summary>
/// <remarks>
/// <para>
/// Agile encryption's segments are CBC with an IV each, standard encryption's ECB ([MS-OFFCRYPTO] 2.3.4.7, 2.3.4.15). The
/// .NET one-shots (<c>Aes.DecryptEcb</c>, <c>Aes.DecryptCbc</c>) aren't used: measured, <c>DecryptEcb</c> is slower, and
/// <c>DecryptCbc</c>, faster on the cipher alone, would save a read of a large workbook about 2 ms of 756.
/// </para>
/// <para>
/// The key is copied into the algorithm, whose disposal clears it; the copy made here is cleared at once. A system policy
/// or a platform that refuses AES makes the constructor throw <see cref="NotSupportedException"/> saying so
/// (<see cref="PasswordHash.Refused"/>).
/// </para>
/// </remarks>
internal sealed class BlockCipher : IDisposable
{
	/// <summary>AES's block, in bytes.</summary>
	public const int BlockSize = 16;

	private readonly SymmetricAlgorithm aes;
	private readonly ICryptoTransform decryptor;

	/// <summary>Makes the cipher for a key.</summary>
	/// <param name="key">The key: 16, 24 or 32 bytes, for AES-128, -192 or -256.</param>
	/// <exception cref="ArgumentException">The key is of another length.</exception>
	/// <exception cref="NotSupportedException">The system's cryptography policy or the platform refuses AES.</exception>
	public BlockCipher(ReadOnlySpan<byte> key)
	{
		if (key.Length is not (16 or 24 or 32))
		{
			throw new ArgumentException($"An AES key is 16, 24 or 32 bytes, not {key.Length}.", nameof(key));
		}

		var copy = key.ToArray();
		try
		{
			// A policy's refusal is told at the algorithm's making alone; whatever else fails disposes it.
			aes = Create();
			try
			{
				aes.Mode = CipherMode.ECB;
				aes.Padding = PaddingMode.None;
				aes.Key = copy;
				decryptor = aes.CreateDecryptor();
			}
			catch
			{
				aes.Dispose();

				throw;
			}
		}
		finally
		{
			CryptographicOperations.ZeroMemory(copy);
		}
	}

	/// <summary>Decrypts whole blocks in ECB.</summary>
	/// <param name="input">The ciphertext's array.</param>
	/// <param name="inputOffset">Where the ciphertext starts in it.</param>
	/// <param name="count">The bytes, a multiple of the block.</param>
	/// <param name="output">Where the plaintext goes; the same bytes as the ciphertext's, or others.</param>
	/// <param name="outputOffset">Where in it.</param>
	/// <exception cref="ArgumentNullException">An array is <see langword="null"/>.</exception>
	/// <exception cref="ArgumentException">The bytes are not whole blocks, or a range is outside its array.</exception>
	/// <exception cref="CryptographicException">The platform's AES transform decrypted no block of whole blocks, which it never should.</exception>
	public void Decrypt(byte[] input, int inputOffset, int count, byte[] output, int outputOffset)
	{
		Check(input, inputOffset, count, output, outputOffset);
		var done = 0;
		while (done < count)
		{
			var transformed = decryptor.TransformBlock(input, inputOffset + done, count - done, output, outputOffset + done);
			if (transformed <= 0)
			{
				throw new CryptographicException("The AES transform decrypted no block.");
			}

			done += transformed;
		}
	}

	/// <summary>
	/// Decrypts whole blocks in CBC: ECB into the output, then each block XORed with the ciphertext's block before it, the
	/// first with the IV.
	/// </summary>
	/// <param name="iv">The IV: one block.</param>
	/// <param name="input">The ciphertext's array.</param>
	/// <param name="inputOffset">Where the ciphertext starts in it.</param>
	/// <param name="count">The bytes, a multiple of the block.</param>
	/// <param name="output">Where the plaintext goes: bytes apart from the ciphertext's, which the XOR reads after the ECB.</param>
	/// <param name="outputOffset">Where in it.</param>
	/// <exception cref="ArgumentNullException">An array is <see langword="null"/>.</exception>
	/// <exception cref="ArgumentException">The IV is not one block, the bytes are not whole blocks, a range is outside its array, or the output overlaps the input.</exception>
	/// <exception cref="CryptographicException">The platform's AES transform decrypted no block of whole blocks, which it never should.</exception>
	public void DecryptCbc(ReadOnlySpan<byte> iv, byte[] input, int inputOffset, int count, byte[] output, int outputOffset)
	{
		if (iv.Length != BlockSize)
		{
			throw new ArgumentException($"A CBC IV is one block of {BlockSize} bytes, not {iv.Length}.", nameof(iv));
		}

		Check(input, inputOffset, count, output, outputOffset);
		if (ReferenceEquals(input, output) && outputOffset < inputOffset + count && inputOffset < outputOffset + count)
		{
			throw new ArgumentException("The plaintext can't overlap the ciphertext: CBC's XOR reads each ciphertext block after it is decrypted.", nameof(output));
		}

		if (count == 0)
		{
			return;
		}

		Decrypt(input, inputOffset, count, output, outputOffset);
		Xor(output.AsSpan(outputOffset, BlockSize), iv);
		Xor(output.AsSpan(outputOffset + BlockSize, count - BlockSize), input.AsSpan(inputOffset, count - BlockSize));
	}

	/// <summary>Disposes the transform and the algorithm, which clears its key.</summary>
	public void Dispose()
	{
		decryptor.Dispose();
		aes.Dispose();
	}

	/// <summary>Makes AES by its explicit factory: on .NET Framework, the system's provider's, which a FIPS policy allows.</summary>
	/// <returns>The algorithm.</returns>
	/// <exception cref="NotSupportedException">The system's cryptography policy or the platform refuses AES.</exception>
	private static SymmetricAlgorithm Create()
	{
		try
		{
#if NETFRAMEWORK
			return new AesCryptoServiceProvider();
#else
			return Aes.Create();
#endif
		}
		catch (Exception e) when (PasswordHash.IsRefusal(e))
		{
			throw PasswordHash.Refused("AES", e);
		}
	}

	/// <summary>Checks a decryption's ranges.</summary>
	/// <param name="input">The ciphertext's array.</param>
	/// <param name="inputOffset">Where the ciphertext starts.</param>
	/// <param name="count">The bytes.</param>
	/// <param name="output">The plaintext's array.</param>
	/// <param name="outputOffset">Where the plaintext starts.</param>
	/// <exception cref="ArgumentNullException">An array is <see langword="null"/>.</exception>
	/// <exception cref="ArgumentException">The bytes are not whole blocks, or a range is outside its array: named by its offset.</exception>
	private static void Check(byte[] input, int inputOffset, int count, byte[] output, int outputOffset)
	{
		ArgumentNullException.ThrowIfNull(input);
		ArgumentNullException.ThrowIfNull(output);
		if (count < 0 || count % BlockSize != 0)
		{
			throw new ArgumentException($"AES decrypts whole blocks of {BlockSize} bytes, not {count} bytes.", nameof(count));
		}

		if (inputOffset < 0 || inputOffset > input.Length - count)
		{
			throw new ArgumentException($"The ciphertext's {count} bytes at {inputOffset} are outside its array of {input.Length}.", nameof(inputOffset));
		}

		if (outputOffset < 0 || outputOffset > output.Length - count)
		{
			throw new ArgumentException($"The plaintext's {count} bytes at {outputOffset} are outside its array of {output.Length}.", nameof(outputOffset));
		}
	}

	/// <summary>XORs bytes into others, 8 at a time.</summary>
	/// <param name="target">The bytes XORed into.</param>
	/// <param name="source">The bytes XORed with, as many.</param>
	private static void Xor(Span<byte> target, ReadOnlySpan<byte> source)
	{
		var words = target.Length / 8;
		var wide = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(target.Slice(0, words * 8));
		var other = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(source.Slice(0, words * 8));
		for (var i = 0; i < wide.Length; i++)
		{
			wide[i] ^= other[i];
		}

		for (var i = words * 8; i < target.Length; i++)
		{
			target[i] ^= source[i];
		}
	}
}
