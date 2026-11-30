using System.Security.Cryptography;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// The integrity check's HMAC (<see cref="PackageHmac"/>) against the BCL's <c>HMACSHA1</c> to <c>HMACSHA512</c>: keys of
/// every length about each hash's block, messages given in pieces of random sizes. On net48 it is the HMAC made by hand
/// over the CNG hash classes.
/// </summary>
public class PackageHmacTests
{
	public static TheoryData<string> Algorithms() => new() { "SHA1", "SHA256", "SHA384", "SHA512" };

	[Theory]
	[MemberData(nameof(Algorithms))]
	public void IsTheBclsHmac(string name)
	{
		var algorithm = new HashAlgorithmName(name);
		var random = new Random(name.Length);
		for (var round = 0; round < 300; round++)
		{
			// Keys from 0 to 300 bytes, past SHA-512's block of 128; messages to 20 KB, in pieces of 0 to 5,000 bytes.
			var key = new byte[round == 0 ? 0 : random.Next(301)];
			random.NextBytes(key);
			var message = new byte[random.Next(20_000)];
			random.NextBytes(message);
			using var reference = Reference(name, key);
			var expected = reference.ComputeHash(message);

			using var hmac = new PackageHmac(algorithm, key);
			var at = 0;
			while (at < message.Length)
			{
				var count = Math.Min(random.Next(5001), message.Length - at);
				hmac.Append(message, at, count);
				at += count;
			}

			var actual = new byte[hmac.HashSize + 3];
			hmac.Finish(actual);

			Assert.Equal(expected.Length, hmac.HashSize);
			Assert.Equal(expected, actual.AsSpan(0, hmac.HashSize).ToArray());
			Assert.Equal(new byte[3], actual.AsSpan(hmac.HashSize).ToArray());
		}
	}

	[Fact]
	public void RefusesADestinationShorterThanTheHmac()
	{
		using var hmac = new PackageHmac(HashAlgorithmName.SHA256, [1, 2, 3]);

		Assert.Throws<ArgumentException>(() => hmac.Finish(new byte[31]));
	}

	/// <summary>The BCL's HMAC of an algorithm.</summary>
	/// <param name="name">The algorithm's name.</param>
	/// <param name="key">The key.</param>
	/// <returns>The HMAC.</returns>
	private static HMAC Reference(string name, byte[] key) => name switch
	{
		"SHA1" => new HMACSHA1(key),
		"SHA256" => new HMACSHA256(key),
		"SHA384" => new HMACSHA384(key),
		_ => new HMACSHA512(key),
	};
}
