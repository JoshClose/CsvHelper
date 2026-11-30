using System.Security.Cryptography;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// AES decryption (<see cref="BlockCipher"/>): FIPS-197's and NIST SP 800-38A's vectors, CBC as ECB and XOR against the
/// BCL's own CBC over random keys, IVs and lengths, one cipher reused for every segment, and its arguments.
/// </summary>
public class BlockCipherTests
{
	/// <summary>SP 800-38A's plaintext, four blocks, for its F.1 and F.2 vectors.</summary>
	private const string Text = "6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e5130c81c46a35ce411e5fbc1191a0a52eff69f2445df4f9b17ad2b417be66c3710";

	/// <summary>SP 800-38A's IV, for its F.2 vectors.</summary>
	private const string Iv = "000102030405060708090a0b0c0d0e0f";

	[Theory]
	[InlineData("000102030405060708090a0b0c0d0e0f", "69c4e0d86a7b0430d8cdb78070b4c55a")]
	[InlineData("000102030405060708090a0b0c0d0e0f1011121314151617", "dda97ca4864cdfe06eaf70a0ec0d7191")]
	[InlineData("000102030405060708090a0b0c0d0e0f101112131415161718191a1b1c1d1e1f", "8ea2b7ca516745bfeafc49904b496089")]
	public void DecryptsFips197sBlocks(string key, string ciphertext)
	{
		// FIPS-197, Appendix C.1 to C.3: AES-128, -192 and -256 of one block.
		using var cipher = new BlockCipher(Bytes(key));
		var output = new byte[16];

		cipher.Decrypt(Bytes(ciphertext), 0, 16, output, 0);

		Assert.Equal(Bytes("00112233445566778899aabbccddeeff"), output);
	}

	[Theory]
	[InlineData("2b7e151628aed2a6abf7158809cf4f3c", "3ad77bb40d7a3660a89ecaf32466ef97f5d3d58503b9699de785895a96fdbaaf43b1cd7f598ece23881b00e3ed0306887b0c785e27e8ad3f8223207104725dd4")]
	[InlineData("8e73b0f7da0e6452c810f32b809079e562f8ead2522c6b7b", "bd334f1d6e45f25ff712a214571fa5cc974104846d0ad3ad7734ecb3ecee4eefef7afd2270e2e60adce0ba2face6444e9a4b41ba738d6c72fb16691603c18e0e")]
	[InlineData("603deb1015ca71be2b73aef0857d77811f352c073b6108d72d9810a30914dff4", "f3eed1bdb5d2a03c064b5a7e3db181f8591ccb10d410ed26dc5ba74a31362870b6ed21b99ca6f4f9f153e7b1beafed1d23304b7a39f9f3ff067d8d8f9e24ecc7")]
	public void DecryptsSp80038asEcbBlocks(string key, string ciphertext)
	{
		// SP 800-38A, F.1.2, F.1.4 and F.1.6: ECB-AES128, -192 and -256 decryption of four blocks.
		using var cipher = new BlockCipher(Bytes(key));
		var output = new byte[64];

		cipher.Decrypt(Bytes(ciphertext), 0, 64, output, 0);

		Assert.Equal(Bytes(Text), output);
	}

	[Theory]
	[InlineData("2b7e151628aed2a6abf7158809cf4f3c", "7649abac8119b246cee98e9b12e9197d5086cb9b507219ee95db113a917678b273bed6b8e3c1743b7116e69e222295163ff1caa1681fac09120eca307586e1a7")]
	[InlineData("8e73b0f7da0e6452c810f32b809079e562f8ead2522c6b7b", "4f021db243bc633d7178183a9fa071e8b4d9ada9ad7dedf4e5e738763f69145a571b242012fb7ae07fa9baac3df102e008b0e27988598881d920a9e64f5615cd")]
	[InlineData("603deb1015ca71be2b73aef0857d77811f352c073b6108d72d9810a30914dff4", "f58c4c04d6e5f1ba779eabfb5f7bfbd69cfc4e967edb808d679f777bc6702c7d39f23369a9d9bacfa530e26304231461b2eb05e2c39be9fcda6c19078c6a9d1b")]
	public void DecryptsSp80038asCbcBlocks(string key, string ciphertext)
	{
		// SP 800-38A, F.2.2, F.2.4 and F.2.6: CBC-AES128, -192 and -256 decryption of four blocks, as ECB and XOR, and as the
		// BCL decrypts CBC itself.
		using var cipher = new BlockCipher(Bytes(key));
		var output = new byte[64];

		cipher.DecryptCbc(Bytes(Iv), Bytes(ciphertext), 0, 64, output, 0);

		Assert.Equal(Bytes(Text), output);
		Assert.Equal(Bytes(Text), BclCbc(Bytes(key), Bytes(Iv), Bytes(ciphertext)));
	}

	[Fact]
	public void DecryptsCbcAsTheBclDoes()
	{
		// Random keys of each size, IVs and lengths up to two segments, at random offsets, one cipher for many segments.
		var random = new Random(16);
		foreach (var size in new[] { 16, 24, 32 })
		{
			var key = new byte[size];
			random.NextBytes(key);
			using var cipher = new BlockCipher(key);
			for (var round = 0; round < 100; round++)
			{
				var length = random.Next(0, 513) * 16;
				var iv = new byte[16];
				var input = new byte[length + 40];
				random.NextBytes(iv);
				random.NextBytes(input);
				var inputOffset = random.Next(0, 41);
				var outputOffset = random.Next(0, 41);
				var output = new byte[length + 40];
				var ciphertext = input.AsSpan(inputOffset, length).ToArray();

				cipher.DecryptCbc(iv, input, inputOffset, length, output, outputOffset);

				Assert.Equal(BclCbc(key, iv, ciphertext), output.AsSpan(outputOffset, length).ToArray());
				Assert.Equal(ciphertext, input.AsSpan(inputOffset, length).ToArray());
			}
		}
	}

	[Fact]
	public void DecryptsEcbInPlace()
	{
		var random = new Random(17);
		var key = new byte[32];
		var data = new byte[4096];
		random.NextBytes(key);
		random.NextBytes(data);
		using var cipher = new BlockCipher(key);
		var apart = new byte[4096];
		cipher.Decrypt(data, 0, 4096, apart, 0);

		cipher.Decrypt(data, 0, 4096, data, 0);

		Assert.Equal(apart, data);
	}

	[Fact]
	public void ChecksItsArguments()
	{
		foreach (var length in new[] { 0, 8, 15, 17, 31, 33, 64 })
		{
			Assert.Throws<ArgumentException>(() => new BlockCipher(new byte[length]));
		}

		using var cipher = new BlockCipher(new byte[16]);
		var buffer = new byte[64];
		// Each named by the argument that is wrong.
		Assert.Equal("count", Assert.Throws<ArgumentException>(() => cipher.Decrypt(buffer, 0, 15, new byte[64], 0)).ParamName);
		Assert.Equal("inputOffset", Assert.Throws<ArgumentException>(() => cipher.Decrypt(buffer, 16, 64, new byte[64], 0)).ParamName);
		Assert.Equal("outputOffset", Assert.Throws<ArgumentException>(() => cipher.Decrypt(buffer, 0, 32, new byte[16], 0)).ParamName);
		Assert.Equal("inputOffset", Assert.Throws<ArgumentException>(() => cipher.Decrypt(buffer, -16, 16, new byte[16], 0)).ParamName);
		Assert.Equal("outputOffset", Assert.Throws<ArgumentException>(() => cipher.DecryptCbc(new byte[16], buffer, 0, 16, new byte[16], -1)).ParamName);
		Assert.Throws<ArgumentException>(() => cipher.DecryptCbc(new byte[15], buffer, 0, 16, new byte[16], 0));
		Assert.Throws<ArgumentException>(() => cipher.DecryptCbc(new byte[16], buffer, 0, 32, buffer, 16));
		Assert.Throws<ArgumentException>(() => cipher.DecryptCbc(new byte[16], buffer, 16, 32, buffer, 0));
		Assert.Throws<ArgumentNullException>(() => cipher.Decrypt(null!, 0, 16, buffer, 0));

		// Nothing to decrypt; and CBC apart in one array.
		cipher.DecryptCbc(new byte[16], buffer, 0, 0, buffer, 0);
		cipher.DecryptCbc(new byte[16], buffer, 0, 32, buffer, 32);
	}

	/// <summary>CBC decryption as the BCL does it, with an IV and no padding.</summary>
	/// <param name="key">The key.</param>
	/// <param name="iv">The IV.</param>
	/// <param name="ciphertext">The ciphertext, whole blocks.</param>
	/// <returns>The plaintext.</returns>
	private static byte[] BclCbc(byte[] key, byte[] iv, byte[] ciphertext)
	{
		using var aes = Aes.Create();
		aes.Mode = CipherMode.CBC;
		aes.Padding = PaddingMode.None;
		aes.Key = key;
		aes.IV = iv;
		using var decryptor = aes.CreateDecryptor();

		return decryptor.TransformFinalBlock(ciphertext, 0, ciphertext.Length);
	}

	/// <summary>Bytes from hexadecimal.</summary>
	/// <param name="hex">The hexadecimal digits, two a byte.</param>
	/// <returns>The bytes.</returns>
	internal static byte[] Bytes(string hex) => Enumerable.Range(0, hex.Length / 2).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
}
