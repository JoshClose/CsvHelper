using System;
using System.Security.Cryptography;

namespace CsvHelper.Excel;

/// <summary>
/// An HMAC ([RFC 2104]) over bytes given in pieces, as agile encryption's integrity check hashes a whole package
/// ([MS-OFFCRYPTO] 2.3.4.14): SHA-1, SHA-256, SHA-384 or SHA-512, with a key of any length.
/// </summary>
/// <remarks>
/// On .NET and .NET Standard, <c>IncrementalHash.CreateHMAC</c>. On .NET Framework, which has no <c>IncrementalHash</c> on
/// net47, the HMAC is made by hand over two of the CNG hash classes, which a FIPS policy allows where it refuses the
/// managed <c>HMACSHA256</c> and its kin: <c>H((K ^ opad) + H((K ^ ipad) + message))</c>, the key padded with zeros to the
/// hash's block, or hashed first when it is longer. A policy's refusal is <see cref="NotSupportedException"/>, as
/// <see cref="PasswordHash"/>'s is. Every copy of the key is cleared.
/// </remarks>
internal sealed class PackageHmac : IDisposable
{
#if NETFRAMEWORK
	private readonly HashAlgorithm inner;
	private readonly HashAlgorithm outer;
	private readonly byte[] outerPad;
#else
	private readonly IncrementalHash hmac;
#endif

	/// <summary>Makes the HMAC of an algorithm with a key.</summary>
	/// <param name="algorithm">SHA-1, SHA-256, SHA-384 or SHA-512.</param>
	/// <param name="key">The key.</param>
	/// <exception cref="ArgumentException">The algorithm is another.</exception>
	/// <exception cref="NotSupportedException">The system's cryptography policy, such as FIPS mode, or the platform refuses the algorithm.</exception>
	public PackageHmac(HashAlgorithmName algorithm, ReadOnlySpan<byte> key)
	{
		HashSize = PasswordHash.SizeOf(algorithm);
#if NETFRAMEWORK
		var block = algorithm == HashAlgorithmName.SHA384 || algorithm == HashAlgorithmName.SHA512 ? 128 : 64;
		var innerPad = new byte[block];
		outerPad = new byte[block];
		try
		{
			inner = Create(algorithm);
			try
			{
				outer = Create(algorithm);
			}
			catch
			{
				inner.Dispose();

				throw;
			}

			// A key longer than the block is hashed first; then padded with zeros, and XORed with each pad's byte.
			var material = key.ToArray();
			try
			{
				if (material.Length > block)
				{
					var hashed = inner.ComputeHash(material);
					CryptographicOperations.ZeroMemory(material);
					material = hashed;
				}

				for (var i = 0; i < block; i++)
				{
					var k = i < material.Length ? material[i] : (byte)0;
					innerPad[i] = (byte)(k ^ 0x36);
					outerPad[i] = (byte)(k ^ 0x5C);
				}
			}
			finally
			{
				CryptographicOperations.ZeroMemory(material);
			}

			inner.Initialize();
			inner.TransformBlock(innerPad, 0, block, null, 0);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(innerPad);
		}
#else
		var copy = key.ToArray();
		try
		{
			hmac = IncrementalHash.CreateHMAC(algorithm, copy);
		}
		catch (Exception e) when (PasswordHash.IsRefusal(e))
		{
			throw PasswordHash.Refused("HMAC" + algorithm.Name, e);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(copy);
		}
#endif
	}

	/// <summary>The bytes of the HMAC: the hash's.</summary>
	public int HashSize { get; }

	/// <summary>Hashes bytes, after those hashed before.</summary>
	/// <param name="data">The bytes' array.</param>
	/// <param name="offset">Where the bytes start in it.</param>
	/// <param name="count">The bytes.</param>
	public void Append(byte[] data, int offset, int count)
	{
#if NETFRAMEWORK
		inner.TransformBlock(data, offset, count, null, 0);
#else
		hmac.AppendData(data, offset, count);
#endif
	}

	/// <summary>Finishes the HMAC of what was appended.</summary>
	/// <param name="destination">Where it goes: at least <see cref="HashSize"/> bytes, of which it fills that many.</param>
	/// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than the HMAC.</exception>
	public void Finish(Span<byte> destination)
	{
		if (destination.Length < HashSize)
		{
			throw new ArgumentException($"The destination is shorter than an HMAC of {HashSize} bytes.", nameof(destination));
		}

#if NETFRAMEWORK
		inner.TransformFinalBlock([], 0, 0);
		var innerHash = inner.Hash;
		try
		{
			outer.TransformBlock(outerPad, 0, outerPad.Length, null, 0);
			outer.TransformFinalBlock(innerHash, 0, innerHash.Length);
			var result = outer.Hash;
			result.CopyTo(destination);
			CryptographicOperations.ZeroMemory(result);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(innerHash);
		}
#elif NET
		hmac.GetHashAndReset(destination);
#elif NETSTANDARD2_1
		if (!hmac.TryGetHashAndReset(destination, out var written) || written != HashSize)
		{
			throw new InvalidOperationException($"The HMAC didn't fit its destination of {destination.Length} bytes.");
		}
#else
		var result = hmac.GetHashAndReset();
		result.CopyTo(destination);
		CryptographicOperations.ZeroMemory(result);
#endif
	}

	/// <summary>Disposes the hashes, and clears the key's pad.</summary>
	public void Dispose()
	{
#if NETFRAMEWORK
		inner.Dispose();
		outer.Dispose();
		CryptographicOperations.ZeroMemory(outerPad);
#else
		hmac.Dispose();
#endif
	}

#if NETFRAMEWORK
	/// <summary>Makes a hash for the HMAC, a CNG class, telling a policy's refusal as <see cref="NotSupportedException"/>.</summary>
	/// <param name="algorithm">The algorithm.</param>
	/// <returns>The hash.</returns>
	/// <exception cref="NotSupportedException">The system's cryptography policy or the platform refuses it.</exception>
	private static HashAlgorithm Create(HashAlgorithmName algorithm)
	{
		try
		{
			return PasswordHash.Create(algorithm);
		}
		catch (Exception e) when (PasswordHash.IsRefusal(e))
		{
			throw PasswordHash.Refused("HMAC" + algorithm.Name, e);
		}
	}
#endif
}
