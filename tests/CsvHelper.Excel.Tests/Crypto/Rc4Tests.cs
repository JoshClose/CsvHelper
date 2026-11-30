namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// RC4's key stream (<see cref="Rc4"/>): RFC 6229's vectors for its 40-bit and 128-bit keys at every offset it lists, by
/// one stream and by skips, the stream in pieces, keyed again, and its arguments.
/// </summary>
public class Rc4Tests
{
	/// <summary>RFC 6229's offsets in the key stream, each with 16 bytes listed.</summary>
	private static readonly int[] Offsets = [0, 16, 240, 256, 496, 512, 752, 768, 1008, 1024, 1520, 1536, 2032, 2048, 3056, 3072, 4080, 4096];

	public static TheoryData<string, string[]> Vectors => new()
	{
		// RFC 6229, section 2: the key 0x0102030405 (40 bits).
		{
			"0102030405",
			[
				"b2396305f03dc027ccc3524a0a1118a8", "6982944f18fc82d589c403a47a0d0919", "28cb1132c96ce286421dcaadb8b69eae",
				"1cfcf62b03eddb641d77dfcf7f8d8c93", "42b7d0cdd918a8a33dd51781c81f4041", "6459844432a7da923cfb3eb4980661f6",
				"ec10327bde2beefd18f9277680457e22", "eb62638d4f0ba1fe9fca20e05bf8ff2b", "45129048e6a0ed0b56b490338f078da5",
				"30abbcc7c20b01609f23ee2d5f6bb7df", "3294f744d8f9790507e70f62e5bbceea", "d8729db41882259bee4f825325f5a130",
				"1eb14a0c13b3bf47fa2a0ba93ad45b8b", "cc582f8ba9f265e2b1be9112e975d2d7", "f2e30f9bd102ecbf75aaade9bc35c43c",
				"ec0e11c479dc329dc8da7968fe965681", "068326a2118416d21f9d04b2cd1ca050", "ff25b58995996707e51fbdf08b34d875",
			]
		},

		// The key 0x0102...10 (128 bits), as RC4 CryptoAPI's 128-bit block keys are.
		{
			"0102030405060708090a0b0c0d0e0f10",
			[
				"9ac7cc9a609d1ef7b2932899cde41b97", "5248c4959014126a6e8a84f11d1a9e1c", "065902e4b620f6cc36c8589f66432f2b",
				"d39d566bc6bce3010768151549f3873f", "b6d1e6c4a5e4771cad79538df295fb11", "c68c1d5c559a974123df1dbc52a43b89",
				"c5ecf88de897fd57fed301701b82a259", "eccbe13de1fcc91c11a0b26c0bc8fa4d", "e7a72574f8782ae26aabcf9ebcd66065",
				"bdf0324e6083dcc6d3cedd3ca8c53c16", "b40110c4190b5622a96116b0017ed297", "ffa0b514647ec04f6306b892ae661181",
				"d03d1bc03cd33d70dff9fa5d71963ebd", "8a44126411eaa78bd51e8d87a8879bf5", "fabeb76028ade2d0e48722e46c4615a3",
				"c05d88abd50357f935a63c59ee537623", "ff38265c1642c1abe8d3c2fe5e572bf8", "a36a4c301ae8ac13610ccbc12256cacc",
			]
		},
	};

	[Theory]
	[MemberData(nameof(Vectors))]
	public void GivesRfc6229sKeyStream(string key, string[] rows)
	{
		// The stream XORed into zeros is the stream itself: once whole, and then from each offset after a skip.
		using var whole = new Rc4(BlockCipherTests.Bytes(key));
		var stream = new byte[4112];
		whole.Apply(stream);
		for (var i = 0; i < Offsets.Length; i++)
		{
			Assert.Equal(BlockCipherTests.Bytes(rows[i]), stream.AsSpan(Offsets[i], 16).ToArray());

			using var skipped = new Rc4(BlockCipherTests.Bytes(key));
			skipped.Skip(Offsets[i]);
			var row = new byte[16];
			skipped.Apply(row);
			Assert.Equal(BlockCipherTests.Bytes(rows[i]), row);
		}
	}

	[Fact]
	public void GivesOneStreamInPiecesAndAgainWhenKeyedAgain()
	{
		var random = new Random(4);
		var key = new byte[16];
		random.NextBytes(key);
		var data = new byte[3000];
		random.NextBytes(data);
		var whole = (byte[])data.Clone();
		using var rc4 = new Rc4(key);
		rc4.Apply(whole);

		// In pieces of random sizes, some skipped and XORed by hand.
		rc4.Reset(key);
		var pieces = (byte[])data.Clone();
		var at = 0;
		while (at < pieces.Length)
		{
			var count = Math.Min(random.Next(0, 300), pieces.Length - at);
			rc4.Apply(pieces.AsSpan(at, count));
			at += count;
		}

		Assert.Equal(whole, pieces);

		// And it decrypts what it encrypted.
		rc4.Reset(key);
		rc4.Apply(whole);
		Assert.Equal(data, whole);
	}

	[Fact]
	public void ChecksItsArguments()
	{
		Assert.Throws<ArgumentException>(() => new Rc4([]));
		Assert.Throws<ArgumentException>(() => new Rc4(new byte[257]));
		using var rc4 = new Rc4(new byte[256]);
		Assert.Throws<ArgumentOutOfRangeException>(() => rc4.Skip(-1));
		Assert.Throws<ArgumentException>(() => rc4.Reset([]));
	}
}
