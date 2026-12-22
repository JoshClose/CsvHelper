using System;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Threading;

namespace CsvHelper.Excel;

/// <summary>
/// A password's hashes, as Office derives keys from a password ([MS-OFFCRYPTO] 2.3.4.7, 2.3.4.11) and Excel hashes a
/// sheet's protection: <c>H0</c>, the hash of a salt and the password's UTF-16 code units, then the spin, each iteration
/// the hash of the last hash and the iteration's number; and the hash of two parts, of which keys, IVs and RC4's block
/// keys are made. One hash algorithm, made once and reused for every hash.
/// </summary>
/// <remarks>
/// <para>
/// <b>The spin.</b> One loop for both orders: encryption hashes the iteration's number first, <c>H(i + Hn-1)</c>, and a
/// sheet's protection last, <c>H(Hn-1 + i)</c>; the number is 4 bytes, little endian, from 0. The token is checked every
/// 1,024 iterations, so that a spin of 10,000,000 cancels within milliseconds. The password's code units are hashed as they
/// are, a lone surrogate's too, which an encoder would replace.
/// </para>
/// <para>
/// <b>Each target.</b> On .NET and .NET Standard 2.1 a reused <c>IncrementalHash</c> hashes into a stack buffer,
/// allocating nothing a spin. On .NET Standard 2.0 a reused <c>IncrementalHash</c> too, whose hash is an array. On
/// .NET Framework the CNG classes (<c>SHA512Cng</c> and the others), which a FIPS policy allows, never the managed SHA-2
/// classes (<c>SHA512Managed</c> and its kin), which it refuses to an app that targets .NET Framework 4.7.2 or earlier.
/// Algorithms come from explicit factories, never from names, which trimming can't see.
/// </para>
/// <para>
/// <b>A policy's refusal.</b> When the system's cryptography policy refuses an algorithm, or the platform has none, making
/// it throws <see cref="NotSupportedException"/> saying so, never an error that would read as damage. Under Windows' FIPS
/// mode, .NET Framework refuses MD5 and the managed classes to an app that targets 4.7.2 or earlier, or that sets
/// <c>Switch.System.Security.Cryptography.UseLegacyFipsThrow</c>, and nothing to one that targets 4.8; .NET doesn't enforce
/// the policy. The tests read every encrypted workbook under a stand-in of the policy on .NET Framework, the switch set and
/// clear, and under the policy itself in CI.
/// </para>
/// <para>
/// <b>Buffers.</b> Every buffer that held the password's bytes or a hash is cleared before it is let go. The hash object's
/// own state can't be: it is reset after each hash, and disposed with this.
/// </para>
/// </remarks>
internal sealed class PasswordHash : IDisposable
{
	/// <summary>The largest hash of an algorithm here: SHA-512's, 64 bytes.</summary>
	public const int MaxHashSize = 64;

	/// <summary>The iterations between two checks of the cancellation token.</summary>
	private const int CancellationInterval = 1024;

	/// <summary>The code units of a password hashed at once.</summary>
	private const int PasswordChunk = 64;

	/// <summary>The byte a key or an IV shorter than its size is padded with ([MS-OFFCRYPTO] 2.3.4.11 and 2.3.4.12).</summary>
	private const byte Pad = 0x36;

#if NET || NETSTANDARD
	private readonly IncrementalHash hash;
#else
	private readonly HashAlgorithm hash;
#endif
#if !(NET || NETSTANDARD2_1)
	private byte[] pending = new byte[128];
	private int pendingLength;
#endif

	/// <summary>Makes the algorithm.</summary>
	/// <param name="algorithm">SHA-1, SHA-256, SHA-384, SHA-512 or MD5.</param>
	/// <exception cref="ArgumentException">The algorithm is another.</exception>
	/// <exception cref="NotSupportedException">The system's cryptography policy, such as FIPS mode, or the platform refuses the algorithm.</exception>
	public PasswordHash(HashAlgorithmName algorithm)
	{
		HashSize = SizeOf(algorithm);
		try
		{
			hash = Create(algorithm);
		}
		catch (Exception e) when (IsRefusal(e))
		{
			throw Refused(algorithm.Name!, e);
		}
	}

	/// <summary>The bytes of a hash.</summary>
	public int HashSize { get; }

	/// <summary>
	/// The algorithm an agile encryption's descriptor names, as <c>hashAlgorithm</c>: <c>SHA1</c> (or the spec's own
	/// spelling, <c>SHA-1</c>), <c>SHA256</c>, <c>SHA384</c> or <c>SHA512</c>. Any other name, MD5's among them, is none:
	/// never a fallback.
	/// </summary>
	/// <param name="name">The name, as the descriptor has it.</param>
	/// <param name="algorithm">The algorithm.</param>
	/// <returns>Whether the name is one of the four.</returns>
	public static bool TryGetAlgorithm(string? name, out HashAlgorithmName algorithm)
	{
		switch (name)
		{
			case "SHA1":
			case "SHA-1":
				algorithm = HashAlgorithmName.SHA1;

				return true;
			case "SHA256":
				algorithm = HashAlgorithmName.SHA256;

				return true;
			case "SHA384":
				algorithm = HashAlgorithmName.SHA384;

				return true;
			case "SHA512":
				algorithm = HashAlgorithmName.SHA512;

				return true;
			default:
				algorithm = default;

				return false;
		}
	}

	/// <summary>The bytes of an algorithm's hash.</summary>
	/// <param name="algorithm">SHA-1, SHA-256, SHA-384, SHA-512 or MD5.</param>
	/// <returns>The bytes: 20, 32, 48, 64 or 16.</returns>
	/// <exception cref="ArgumentException">The algorithm is another.</exception>
	public static int SizeOf(HashAlgorithmName algorithm)
	{
		if (algorithm == HashAlgorithmName.SHA1)
		{
			return 20;
		}

		if (algorithm == HashAlgorithmName.SHA256)
		{
			return 32;
		}

		if (algorithm == HashAlgorithmName.SHA384)
		{
			return 48;
		}

		if (algorithm == HashAlgorithmName.SHA512)
		{
			return 64;
		}

		if (algorithm == HashAlgorithmName.MD5)
		{
			return 16;
		}

		throw new ArgumentException($"The hash algorithm {algorithm.Name} is not one of SHA-1, SHA-256, SHA-384, SHA-512 and MD5.", nameof(algorithm));
	}

	/// <summary>Cuts bytes to a size, or pads them with <c>0x36</c> to it, as a key or an IV is made from a hash or a salt.</summary>
	/// <param name="source">The bytes.</param>
	/// <param name="destination">Where they go: its length is the size.</param>
	public static void Fit(ReadOnlySpan<byte> source, Span<byte> destination)
	{
		if (source.Length >= destination.Length)
		{
			source.Slice(0, destination.Length).CopyTo(destination);

			return;
		}

		source.CopyTo(destination);
		destination.Slice(source.Length).Fill(Pad);
	}

	/// <summary>
	/// The exception for an algorithm the system's cryptography policy or the platform refuses: a
	/// <see cref="NotSupportedException"/> naming it and the policy, never an error that reads as damage.
	/// </summary>
	/// <param name="algorithm">The algorithm's name, such as <c>MD5</c> or <c>AES</c>.</param>
	/// <param name="inner">What making it threw.</param>
	/// <returns>The exception.</returns>
	public static NotSupportedException Refused(string algorithm, Exception inner) =>
		new($"CsvHelper.Excel can't use {algorithm} here: the system's cryptography policy (such as Windows' FIPS mode, \"Use FIPS " +
			"compliant algorithms for encryption, hashing, and signing\") or the platform refuses it.", inner);

	/// <summary>Whether an exception from making an algorithm is a refusal by the system's policy or the platform.</summary>
	/// <param name="e">The exception.</param>
	/// <returns>Whether it is: .NET Framework's FIPS refusal, OpenSSL's, or a platform's.</returns>
	public static bool IsRefusal(Exception e) => e is InvalidOperationException or CryptographicException or PlatformNotSupportedException;

	/// <summary>Hashes two parts as one: <c>H(first + second)</c>.</summary>
	/// <param name="first">The first part.</param>
	/// <param name="second">The second part.</param>
	/// <param name="destination">Where the hash goes: at least <see cref="HashSize"/> bytes, of which it fills that many.</param>
	/// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than a hash.</exception>
	public void Hash(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, Span<byte> destination)
	{
		if (destination.Length < HashSize)
		{
			throw new ArgumentException($"The destination is shorter than a hash of {HashSize} bytes.", nameof(destination));
		}

		Append(first);
		Append(second);
		Finish(destination.Slice(0, HashSize));
	}

	/// <summary>
	/// A key or an IV from two parts ([MS-OFFCRYPTO] 2.3.4.11 and 2.3.4.12): <c>H(first + second)</c>, cut to the
	/// destination's length or padded with <c>0x36</c> to it. A key is <c>H(Hn + blockKey)</c>; an IV <c>H(salt + blockKey)</c>.
	/// </summary>
	/// <param name="first">The first part.</param>
	/// <param name="second">The second part.</param>
	/// <param name="destination">Where the key or IV goes: its length is the size.</param>
	public void Derive(ReadOnlySpan<byte> first, ReadOnlySpan<byte> second, Span<byte> destination)
	{
		Span<byte> full = stackalloc byte[MaxHashSize];
		try
		{
			Hash(first, second, full);
			Fit(full.Slice(0, HashSize), destination);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(full);
		}
	}

	/// <summary>
	/// A password's hash after its spin: <c>H0 = H(salt + password)</c>, then <paramref name="spinCount"/> times the hash of
	/// the last hash and the iteration's number, 4 bytes little endian from 0, before it (encryption's order) or after it
	/// (a sheet's protection's).
	/// </summary>
	/// <param name="password">The password, whose UTF-16 code units are hashed as they are, little endian.</param>
	/// <param name="salt">The salt.</param>
	/// <param name="spinCount">The iterations, 0 or more.</param>
	/// <param name="iteratorFirst">Whether the iteration's number comes before the last hash, as encryption hashes it, rather than after it.</param>
	/// <param name="destination">Where the hash goes: at least <see cref="HashSize"/> bytes, of which it fills that many.</param>
	/// <param name="cancellationToken">Cancels the spin, checked every 1,024 iterations.</param>
	/// <exception cref="ArgumentNullException"><paramref name="password"/> is <see langword="null"/>.</exception>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="spinCount"/> is negative.</exception>
	/// <exception cref="ArgumentException"><paramref name="destination"/> is shorter than a hash.</exception>
	/// <exception cref="OperationCanceledException">The spin is canceled.</exception>
	public void Spin(string password, ReadOnlySpan<byte> salt, int spinCount, bool iteratorFirst, Span<byte> destination, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(password);
		if (spinCount < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(spinCount), spinCount, "The spin count can't be negative.");
		}

		var size = HashSize;
		if (destination.Length < size)
		{
			throw new ArgumentException($"The destination is shorter than a hash of {size} bytes.", nameof(destination));
		}

		// The last hash and the iteration's number, side by side: each hash goes where the next one hashes it from.
		Span<byte> buffer = stackalloc byte[MaxHashSize + 4];
		var block = buffer.Slice(0, size + 4);
		var last = block.Slice(iteratorFirst ? 4 : 0, size);
		var iterator = block.Slice(iteratorFirst ? 0 : size, 4);
		try
		{
			Append(salt);
			AppendPassword(password);
			Finish(last);
			for (var i = 0; i < spinCount; i++)
			{
				if ((i & (CancellationInterval - 1)) == 0)
				{
					cancellationToken.ThrowIfCancellationRequested();
				}

				BinaryPrimitives.WriteInt32LittleEndian(iterator, i);
				Append(block);
				Finish(last);
			}

			last.CopyTo(destination);
		}
		finally
		{
			CryptographicOperations.ZeroMemory(buffer);
#if !(NET || NETSTANDARD2_1)
			Clear();
#endif
		}
	}

	/// <summary>Disposes the algorithm, and clears what it was given.</summary>
	public void Dispose()
	{
		hash.Dispose();
#if !(NET || NETSTANDARD2_1)
		CryptographicOperations.ZeroMemory(pending);
#endif
	}

	/// <summary>
	/// Makes an algorithm, by its explicit factory. On .NET Framework the CNG class, which <see cref="PackageHmac"/> makes
	/// its HMAC of too.
	/// </summary>
	/// <param name="algorithm">SHA-1, SHA-256, SHA-384, SHA-512 or MD5.</param>
	/// <returns>The algorithm.</returns>
#if NET || NETSTANDARD
	private static IncrementalHash Create(HashAlgorithmName algorithm) => IncrementalHash.CreateHash(algorithm);
#else
	internal static HashAlgorithm Create(HashAlgorithmName algorithm)
	{
		if (algorithm == HashAlgorithmName.SHA1)
		{
			return new SHA1Cng();
		}

		if (algorithm == HashAlgorithmName.SHA256)
		{
			return new SHA256Cng();
		}

		if (algorithm == HashAlgorithmName.SHA384)
		{
			return new SHA384Cng();
		}

		return algorithm == HashAlgorithmName.SHA512 ? new SHA512Cng() : new MD5Cng();
	}
#endif

	/// <summary>Hashes a password's UTF-16 code units, little endian, a chunk at a time through a buffer that is cleared after.</summary>
	/// <param name="password">The password.</param>
	private void AppendPassword(string password)
	{
		Span<byte> chunk = stackalloc byte[PasswordChunk * 2];
		try
		{
			for (var start = 0; start < password.Length; start += PasswordChunk)
			{
				var count = Math.Min(PasswordChunk, password.Length - start);
				for (var i = 0; i < count; i++)
				{
					BinaryPrimitives.WriteUInt16LittleEndian(chunk.Slice(i * 2), password[start + i]);
				}

				Append(chunk.Slice(0, count * 2));
			}
		}
		finally
		{
			CryptographicOperations.ZeroMemory(chunk);
		}
	}

#if NET || NETSTANDARD2_1
	/// <summary>Hashes bytes, after those hashed since the last hash.</summary>
	/// <param name="data">The bytes.</param>
	private void Append(ReadOnlySpan<byte> data) => hash.AppendData(data);

	/// <summary>Finishes the hash of what was appended, into a destination of the hash's size, and starts the next.</summary>
	/// <param name="destination">Where the hash goes.</param>
	/// <exception cref="InvalidOperationException">On .NET Standard 2.1, the hash didn't fit the destination, which it always should.</exception>
	private void Finish(Span<byte> destination)
	{
#if NET
		hash.GetHashAndReset(destination);
#else
		if (!hash.TryGetHashAndReset(destination, out var written) || written != destination.Length)
		{
			throw new InvalidOperationException($"The hash didn't fit its destination of {destination.Length} bytes.");
		}
#endif
	}
#else
	/// <summary>
	/// Holds bytes to hash, after those held since the last hash: the algorithm here takes arrays, so the bytes are held
	/// in one that is cleared after each hash.
	/// </summary>
	/// <param name="data">The bytes.</param>
	private void Append(ReadOnlySpan<byte> data)
	{
		if (pendingLength + data.Length > pending.Length)
		{
			var larger = new byte[Math.Max(pending.Length * 2, pendingLength + data.Length)];
			pending.AsSpan(0, pendingLength).CopyTo(larger);
			CryptographicOperations.ZeroMemory(pending);
			pending = larger;
		}

		data.CopyTo(pending.AsSpan(pendingLength));
		pendingLength += data.Length;
	}

	/// <summary>Hashes the bytes held, into a destination of the hash's size, and clears them.</summary>
	/// <param name="destination">Where the hash goes.</param>
	private void Finish(Span<byte> destination)
	{
#if NETSTANDARD
		hash.AppendData(pending, 0, pendingLength);
		var result = hash.GetHashAndReset();
#else
		var result = hash.ComputeHash(pending, 0, pendingLength);
#endif
		result.CopyTo(destination);
		CryptographicOperations.ZeroMemory(result);
		Clear();
	}

	/// <summary>Clears the bytes held.</summary>
	private void Clear()
	{
		CryptographicOperations.ZeroMemory(pending.AsSpan(0, pendingLength));
		pendingLength = 0;
	}
#endif
}
