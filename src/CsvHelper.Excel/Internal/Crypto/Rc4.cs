using System;
using System.Security.Cryptography;

namespace CsvHelper.Excel;

/// <summary>
/// RC4's key stream, which the BCL has no class for: <c>.xls</c>'s RC4 and RC4 CryptoAPI encryption ([MS-OFFCRYPTO] 2.3.5,
/// 2.3.6) key it again for each 1,024-byte block of the <c>Workbook</c> stream. Its state is cleared when it is keyed again
/// and when it is disposed.
/// </summary>
/// <remarks>RC4 isn't a security choice here: it is what Excel's <c>.xls</c> files are encrypted with, and only read.</remarks>
internal sealed class Rc4 : IDisposable
{
	private readonly byte[] state = new byte[256];
	private int i;
	private int j;

	/// <summary>Makes the key stream of a key.</summary>
	/// <param name="key">The key: 1 to 256 bytes.</param>
	/// <exception cref="ArgumentException">The key is empty or longer than 256 bytes.</exception>
	public Rc4(ReadOnlySpan<byte> key) => Reset(key);

	/// <summary>Keys the stream again, from its start: the key-scheduling algorithm.</summary>
	/// <param name="key">The key: 1 to 256 bytes.</param>
	/// <exception cref="ArgumentException">The key is empty or longer than 256 bytes.</exception>
	public void Reset(ReadOnlySpan<byte> key)
	{
		if (key.Length is 0 or > 256)
		{
			throw new ArgumentException($"An RC4 key is 1 to 256 bytes, not {key.Length}.", nameof(key));
		}

		for (var n = 0; n < 256; n++)
		{
			state[n] = (byte)n;
		}

		var k = 0;
		for (var n = 0; n < 256; n++)
		{
			k = (k + state[n] + key[n % key.Length]) & 0xFF;
			(state[n], state[k]) = (state[k], state[n]);
		}

		i = 0;
		j = 0;
	}

	/// <summary>XORs the next bytes of the key stream into bytes: encrypts or decrypts them.</summary>
	/// <param name="data">The bytes.</param>
	public void Apply(Span<byte> data)
	{
		var x = i;
		var y = j;
		for (var n = 0; n < data.Length; n++)
		{
			x = (x + 1) & 0xFF;
			y = (y + state[x]) & 0xFF;
			var swap = state[x];
			state[x] = state[y];
			state[y] = swap;
			data[n] ^= state[(state[x] + swap) & 0xFF];
		}

		i = x;
		j = y;
	}

	/// <summary>Passes over bytes of the key stream, as for bytes left clear that the stream still runs over.</summary>
	/// <param name="count">The bytes, 0 or more.</param>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is negative.</exception>
	public void Skip(int count)
	{
		if (count < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(count), count, "The count can't be negative.");
		}

		var x = i;
		var y = j;
		for (var n = 0; n < count; n++)
		{
			x = (x + 1) & 0xFF;
			y = (y + state[x]) & 0xFF;
			(state[x], state[y]) = (state[y], state[x]);
		}

		i = x;
		j = y;
	}

	/// <summary>Clears the state.</summary>
	public void Dispose()
	{
		CryptographicOperations.ZeroMemory(state);
		i = 0;
		j = 0;
	}
}
