using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using CsvHelper.Excel;

namespace CsvHelper.Benchmarks;

/// <summary>
/// A package's segments decrypted, in megabytes a second (Phase 10's step 19, decision 16 and the steps 3-13 plan's
/// recommendation 24): 16 MiB of ciphertext in 4,096 segments of 4,096 bytes, as the decrypting stream decrypts them, one
/// at a time from an array of its own into one array of plaintext.
/// </summary>
/// <remarks>
/// <para>
/// <b>Cbc</b>, agile encryption's segments, AES-256 in CBC with an IV each. The baseline is the library's
/// <c>BlockCipher.DecryptCbc</c>: one ECB transform made for the key, its <c>TransformBlock</c> over the segment, and then
/// each block XORed with the ciphertext's block before it, on every target. The candidates are .NET's one-shots on one
/// <see cref="Aes"/> keyed once: <see cref="SymmetricAlgorithm.DecryptEcb(ReadOnlySpan{byte}, Span{byte}, PaddingMode)"/>
/// and the same XOR (<see cref="Cbc_DecryptEcbXor"/>), and
/// <see cref="SymmetricAlgorithm.DecryptCbc(ReadOnlySpan{byte}, ReadOnlySpan{byte}, Span{byte}, PaddingMode)"/>
/// (<see cref="Cbc_DecryptCbc"/>); the one-shots may set the key up on every call. Their IVs are made once, in the setup,
/// as the library makes them (SHA-512 of <c>keyData</c>'s salt and the segment's number, cut to a block):
/// <see cref="Cbc_Segment"/> is the library's whole segment, its IV hashed at each call and then decrypted as the baseline
/// does, so its difference from the baseline is the IV's hash. All four give the same plaintext.
/// </para>
/// <para>
/// <b>Ecb</b>, standard encryption's segments, AES-128 in ECB: the library's <c>BlockCipher.Decrypt</c>
/// (<c>TransformBlock</c>) against <c>DecryptEcb</c>.
/// </para>
/// <para>
/// Each method returns a fold of the last segment's plaintext, the same within a category, which QuickRunner's
/// <c>verify</c> compares. Measured on .NET 10 alone, as the benchmarks run: .NET Framework has no one-shots, and its
/// <c>TransformBlock</c> (<c>AesCryptoServiceProvider</c>) and .NET 8's are timed only within a whole read, by
/// <c>CsvHelper.Excel.PasswordRunner</c>'s <c>read</c>.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
[Config(typeof(DecryptedThroughputConfig))]
public class ExcelSegmentDecrypt : IDecryptedBytes
{
	/// <summary>The segments decrypted: 4,096 of 4,096 bytes, 16 MiB.</summary>
	public const int Segments = 4096;

	/// <summary>A segment's bytes.</summary>
	private const int SegmentSize = EncryptedPackage.SegmentSize;

	/// <summary>The plaintext of the segment last decrypted.</summary>
	private readonly byte[] plaintext = new byte[SegmentSize];

	/// <summary>Each segment's ciphertext, random.</summary>
	private byte[][] ciphertext = [];

	/// <summary>Each segment's IV, made as the library makes it, for the candidates and the baseline.</summary>
	private byte[][] ivs = [];

	/// <summary>The library's cipher of an AES-256 key, for CBC.</summary>
	private BlockCipher? cbcCipher;

	/// <summary>The library's cipher of an AES-128 key, for ECB.</summary>
	private BlockCipher? ecbCipher;

	/// <summary>.NET's AES with the AES-256 key, for the one-shots.</summary>
	private Aes? cbcAes;

	/// <summary>.NET's AES with the AES-128 key, for the one-shots.</summary>
	private Aes? ecbAes;

	/// <summary>The library's key of an agile package: the AES-256 key, and SHA-512 and a salt for the IVs.</summary>
	private PackageKey? segmentKey;

	/// <inheritdoc/>
	public long DecryptedBytes => (long)Segments * SegmentSize;

	/// <summary>Makes the ciphertext and the keys from a fixed seed, and the IVs as the library makes them.</summary>
	[GlobalSetup]
	public void Setup()
	{
		var random = new Random(19);
		var key256 = new byte[32];
		random.NextBytes(key256);
		var key128 = new byte[16];
		random.NextBytes(key128);
		var salt = new byte[16];
		random.NextBytes(salt);

		ciphertext = new byte[Segments][];
		ivs = new byte[Segments][];
		using (var ivHash = new PasswordHash(HashAlgorithmName.SHA512))
		{
			Span<byte> number = stackalloc byte[4];
			for (var i = 0; i < Segments; i++)
			{
				ciphertext[i] = new byte[SegmentSize];
				random.NextBytes(ciphertext[i]);
				ivs[i] = new byte[BlockCipher.BlockSize];
				BinaryPrimitives.WriteUInt32LittleEndian(number, (uint)i);
				ivHash.Derive(salt, number, ivs[i]);
			}
		}

		cbcCipher = new BlockCipher(key256);
		ecbCipher = new BlockCipher(key128);
		cbcAes = Aes.Create();
		cbcAes.Key = key256;
		ecbAes = Aes.Create();
		ecbAes.Key = key128;
		segmentKey = new PackageKey(new BlockCipher(key256), new PasswordHash(HashAlgorithmName.SHA512), salt);
	}

	/// <summary>Disposes the keys.</summary>
	[GlobalCleanup]
	public void Cleanup()
	{
		cbcCipher?.Dispose();
		ecbCipher?.Dispose();
		cbcAes?.Dispose();
		ecbAes?.Dispose();
		segmentKey?.Dispose();
	}

	/// <summary>CBC through the library's cipher: <c>TransformBlock</c> and the XOR.</summary>
	/// <returns>The fold of the last segment's plaintext.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Cbc")]
	public long Cbc_TransformBlock()
	{
		var cipher = cbcCipher!;
		for (var i = 0; i < Segments; i++)
		{
			cipher.DecryptCbc(ivs[i], ciphertext[i], 0, SegmentSize, plaintext, 0);
		}

		return Fold(plaintext);
	}

	/// <summary>CBC through .NET's <c>DecryptEcb</c> and the library's XOR.</summary>
	/// <returns>The fold of the last segment's plaintext.</returns>
	[Benchmark]
	[BenchmarkCategory("Cbc")]
	public long Cbc_DecryptEcbXor()
	{
		var aes = cbcAes!;
		for (var i = 0; i < Segments; i++)
		{
			var input = ciphertext[i];
			aes.DecryptEcb(input, plaintext, PaddingMode.None);
			Xor(plaintext.AsSpan(0, BlockCipher.BlockSize), ivs[i]);
			Xor(plaintext.AsSpan(BlockCipher.BlockSize), input.AsSpan(0, SegmentSize - BlockCipher.BlockSize));
		}

		return Fold(plaintext);
	}

	/// <summary>CBC through .NET's <c>DecryptCbc</c>.</summary>
	/// <returns>The fold of the last segment's plaintext.</returns>
	[Benchmark]
	[BenchmarkCategory("Cbc")]
	public long Cbc_DecryptCbc()
	{
		var aes = cbcAes!;
		for (var i = 0; i < Segments; i++)
		{
			aes.DecryptCbc(ciphertext[i], ivs[i], plaintext, PaddingMode.None);
		}

		return Fold(plaintext);
	}

	/// <summary>The library's whole segment: its IV hashed from the salt and the segment's number, then the baseline's CBC.</summary>
	/// <returns>The fold of the last segment's plaintext.</returns>
	[Benchmark]
	[BenchmarkCategory("Cbc")]
	public long Cbc_Segment()
	{
		var key = segmentKey!;
		for (var i = 0; i < Segments; i++)
		{
			key.DecryptSegment(i, ciphertext[i], SegmentSize, plaintext);
		}

		return Fold(plaintext);
	}

	/// <summary>ECB through the library's cipher: <c>TransformBlock</c>.</summary>
	/// <returns>The fold of the last segment's plaintext.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Ecb")]
	public long Ecb_TransformBlock()
	{
		var cipher = ecbCipher!;
		for (var i = 0; i < Segments; i++)
		{
			cipher.Decrypt(ciphertext[i], 0, SegmentSize, plaintext, 0);
		}

		return Fold(plaintext);
	}

	/// <summary>ECB through .NET's <c>DecryptEcb</c>.</summary>
	/// <returns>The fold of the last segment's plaintext.</returns>
	[Benchmark]
	[BenchmarkCategory("Ecb")]
	public long Ecb_DecryptEcb()
	{
		var aes = ecbAes!;
		for (var i = 0; i < Segments; i++)
		{
			aes.DecryptEcb(ciphertext[i], plaintext, PaddingMode.None);
		}

		return Fold(plaintext);
	}

	/// <summary>
	/// Folds a segment's plaintext into 8 bytes, XORing its 8-byte words: a result that tells two plaintexts apart, cheap
	/// beside the segments' decryption (512 words against 16 MiB).
	/// </summary>
	/// <param name="bytes">The plaintext: whole words.</param>
	/// <returns>The fold.</returns>
	private static long Fold(byte[] bytes)
	{
		var fold = 0UL;
		foreach (var word in MemoryMarshal.Cast<byte, ulong>(bytes))
		{
			fold ^= word;
		}

		return (long)fold;
	}

	/// <summary>XORs bytes into others, 8 at a time: <c>BlockCipher</c>'s own XOR, copied, so that the candidate differs from the baseline only in its ECB.</summary>
	/// <param name="target">The bytes XORed into.</param>
	/// <param name="source">The bytes XORed with, as many.</param>
	private static void Xor(Span<byte> target, ReadOnlySpan<byte> source)
	{
		var words = target.Length / 8;
		var wide = MemoryMarshal.Cast<byte, ulong>(target.Slice(0, words * 8));
		var other = MemoryMarshal.Cast<byte, ulong>(source.Slice(0, words * 8));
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

/// <summary>
/// An <c>.xls</c>'s <c>Workbook</c> stream decrypted, in megabytes a second (Phase 10's step 19, beyond the design's list):
/// 16 MiB of records, each a 4-byte header and a body, every body decrypted by its offset as the record reader decrypts it
/// (<c>XlsDecryptor.Decrypt</c>): RC4 keyed again for each 1,024-byte block (a hash and RC4's key schedule), then its key
/// stream XORed into the bodies.
/// </summary>
/// <remarks>
/// <para>
/// The decryptors are made as <c>XlsEncryption.TryUnlock</c> makes them, from a random base: RC4 CryptoAPI with 128-bit
/// keys (SHA-1, Excel's), with 40-bit keys (POI's, padded with zeros to 128 bits), and binary RC4 (MD5, LibreOffice's and
/// POI's, and Excel's for its default password). The key's value doesn't change the work.
/// </para>
/// <para>
/// <see cref="BodySize"/> is 14 bytes, a <c>Number</c> cell's body, as most of a sheet's records are about that small, or
/// 8,224, the most Excel writes in one record (a shared strings table's). The MB/s column counts the stream's bytes, the
/// headers too, which the key stream runs over.
/// </para>
/// <para>
/// The bodies are decrypted in place, call after call, which costs the same whatever they hold. Each method returns the
/// records it decrypted, which the toggling doesn't change, so that QuickRunner's <c>verify</c> compares like with like:
/// the decryptors' keys differ, so their plaintexts would too.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[Config(typeof(DecryptedThroughputConfig))]
public class ExcelXlsDecrypt : IDecryptedBytes
{
	/// <summary>The stream's bytes, at most: 16 MiB, cut to whole records.</summary>
	public const int StreamSize = 16 * 1024 * 1024;

	/// <summary>A record's header: its type and its body's size, 2 bytes each.</summary>
	private const int HeaderSize = 4;

	/// <summary>The type of the records: <c>Number</c>, whose body is encrypted whole.</summary>
	private const ushort NumberType = 0x0203;

	/// <summary>The stream: records, their headers and bodies.</summary>
	private byte[] stream = [];

	/// <summary>RC4 CryptoAPI's decryptor with 128-bit keys.</summary>
	private XlsDecryptor? cryptoApi128;

	/// <summary>RC4 CryptoAPI's decryptor with 40-bit keys.</summary>
	private XlsDecryptor? cryptoApi40;

	/// <summary>Binary RC4's decryptor.</summary>
	private XlsDecryptor? binaryRc4;

	/// <summary>Gets or sets the bytes of each record's body.</summary>
	[Params(14, 8224)]
	public int BodySize { get; set; }

	/// <inheritdoc/>
	public long DecryptedBytes => stream.Length;

	/// <summary>Makes the stream and the decryptors, from a fixed seed.</summary>
	[GlobalSetup]
	public void Setup()
	{
		var random = new Random(19);
		var records = StreamSize / (HeaderSize + BodySize);
		stream = new byte[records * (HeaderSize + BodySize)];
		random.NextBytes(stream);
		for (var at = 0; at < stream.Length; at += HeaderSize + BodySize)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(stream.AsSpan(at), NumberType);
			BinaryPrimitives.WriteUInt16LittleEndian(stream.AsSpan(at + 2), (ushort)BodySize);
		}

		var sha1Base = new byte[20];
		random.NextBytes(sha1Base);
		var md5Base = new byte[5];
		random.NextBytes(md5Base);

		// As XlsEncryption.TryUnlock: a base of 20 bytes (H0) or 5; the key's bytes of each block's hash; the RC4 key's bytes.
		cryptoApi128 = new XlsDecryptor(HashAlgorithmName.SHA1, sha1Base, 16, 16);
		cryptoApi40 = new XlsDecryptor(HashAlgorithmName.SHA1, sha1Base, 5, 16);
		binaryRc4 = new XlsDecryptor(HashAlgorithmName.MD5, md5Base, 16, 16);
	}

	/// <summary>Disposes the decryptors.</summary>
	[GlobalCleanup]
	public void Cleanup()
	{
		cryptoApi128?.Dispose();
		cryptoApi40?.Dispose();
		binaryRc4?.Dispose();
	}

	/// <summary>RC4 CryptoAPI with 128-bit keys, as Excel encrypts.</summary>
	/// <returns>The records decrypted.</returns>
	[Benchmark(Baseline = true)]
	public long CryptoApi128() => Decrypt(cryptoApi128!);

	/// <summary>
	/// RC4 CryptoAPI with 40-bit keys, as POI encrypts: the same work as <see cref="CryptoApi128"/>, since a 40-bit key is
	/// padded with zeros to 16 bytes (step 8's decision 5), so each block hashes with SHA-1 and schedules a 16-byte RC4 key.
	/// Kept as the check of that: its ratio should be 1.00.
	/// </summary>
	/// <returns>The records decrypted.</returns>
	[Benchmark]
	public long CryptoApi40() => Decrypt(cryptoApi40!);

	/// <summary>Binary RC4, as LibreOffice and POI encrypt, and Excel for its default password.</summary>
	/// <returns>The records decrypted.</returns>
	[Benchmark]
	public long BinaryRc4() => Decrypt(binaryRc4!);

	/// <summary>Decrypts every record's body in place, by its offset, in the stream's order.</summary>
	/// <param name="decryptor">The decryptor.</param>
	/// <returns>The records decrypted.</returns>
	private long Decrypt(XlsDecryptor decryptor)
	{
		var record = HeaderSize + BodySize;
		var records = 0L;
		for (var at = 0; at < stream.Length; at += record)
		{
			decryptor.Decrypt(NumberType, at + HeaderSize, stream.AsSpan(at + HeaderSize, BodySize));
			records++;
		}

		return records;
	}
}

/// <summary>
/// A password's spin alone, at Excel's 100,000 iterations, for each hash agile encryption takes (Phase 10's step 19; the
/// design's "the spin alone for SHA-1, -256, -384 and -512 at 100,000"): <c>PasswordHash</c> made for the hash, as the
/// open makes it for each password tried, and its spin, the iteration's number first, as encryption hashes it. This is
/// .NET 10's; <c>CsvHelper.Excel.PasswordRunner</c>'s <c>open</c> times the same spins through the public open on .NET 10,
/// .NET 8 and .NET Framework 4.8.
/// </summary>
[MemoryDiagnoser]
public class ExcelPasswordSpin
{
	/// <summary>The iterations: Excel's.</summary>
	public const int SpinCount = 100_000;

	/// <summary>The salt: 16 bytes, as Excel's.</summary>
	private readonly byte[] salt = new byte[16];

	/// <summary>Where the hash goes.</summary>
	private readonly byte[] result = new byte[PasswordHash.MaxHashSize];

	/// <summary>The hash's algorithm.</summary>
	private HashAlgorithmName algorithm;

	/// <summary>Gets or sets the hash, by agile encryption's name of it.</summary>
	[Params("SHA1", "SHA256", "SHA384", "SHA512")]
	public string Hash { get; set; } = "SHA512";

	/// <summary>Finds the hash's algorithm and makes the salt, from a fixed seed.</summary>
	/// <exception cref="InvalidOperationException">The hash isn't one of agile encryption's.</exception>
	[GlobalSetup]
	public void Setup()
	{
		if (!PasswordHash.TryGetAlgorithm(Hash, out algorithm))
		{
			throw new InvalidOperationException($"{Hash} isn't one of agile encryption's hashes.");
		}

		new Random(19).NextBytes(salt);
	}

	/// <summary>The spin: <c>H0</c> of the salt and the password, then 100,000 hashes.</summary>
	/// <returns>The hash's first byte.</returns>
	[Benchmark]
	public int Spin()
	{
		using var hash = new PasswordHash(algorithm);
		hash.Spin(ExcelEncryptedData.Password, salt, SpinCount, true, result, CancellationToken.None);

		return result[0];
	}
}
