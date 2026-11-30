using System.Security.Cryptography;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// <see cref="CryptographicOperations"/> on every target: .NET's own on net10.0 and net8.0, and CsvHelper.Excel's stand-in on
/// net48 (the library's .NET Standard 2.0 and .NET Framework builds), with the same answers.
/// </summary>
public class CryptographicOperationsTests
{
	[Fact]
	public void ComparesInFixedTime()
	{
		var bytes = Enumerable.Range(0, 64).Select(i => (byte)(i * 7)).ToArray();

		Assert.True(CryptographicOperations.FixedTimeEquals(bytes, (byte[])bytes.Clone()));
		Assert.True(CryptographicOperations.FixedTimeEquals([], []));
		Assert.False(CryptographicOperations.FixedTimeEquals(bytes, bytes.AsSpan(0, 63)));
		Assert.False(CryptographicOperations.FixedTimeEquals([], [0]));

		// Each bit of each byte.
		for (var i = 0; i < bytes.Length; i++)
		{
			for (var bit = 0; bit < 8; bit++)
			{
				var other = (byte[])bytes.Clone();
				other[i] ^= (byte)(1 << bit);
				Assert.False(CryptographicOperations.FixedTimeEquals(bytes, other));
			}
		}
	}

	[Fact]
	public void ClearsMemory()
	{
		var bytes = Enumerable.Range(1, 100).Select(i => (byte)i).ToArray();

		CryptographicOperations.ZeroMemory(bytes.AsSpan(10, 50));
		CryptographicOperations.ZeroMemory(Span<byte>.Empty);

		Assert.All(bytes.AsSpan(10, 50).ToArray(), b => Assert.Equal(0, b));
		Assert.Equal(Enumerable.Range(1, 10).Select(i => (byte)i), bytes.Take(10));
		Assert.Equal(Enumerable.Range(61, 40).Select(i => (byte)i), bytes.Skip(60));
	}
}
