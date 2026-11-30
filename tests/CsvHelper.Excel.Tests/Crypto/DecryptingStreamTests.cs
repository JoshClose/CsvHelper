using System.Buffers.Binary;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// The decrypted package (<see cref="DecryptingStream"/>): random reads, seeks and reads byte by byte give the bytes of a
/// whole read, sync and async, over an agile and a standard package and a package in the mini stream; its size against its
/// ciphertext (<see cref="DecryptingStream.CheckSize"/>); and what it does once disposed.
/// </summary>
public class DecryptingStreamTests
{
	public static TheoryData<string, bool> Files() => new()
	{
		{ "excel/encrypted.xlsx", false },
		{ "excel/encrypted.xlsx", true },
		{ "encrypted/poi-standard-aes256.xlsx", false },
		{ "encrypted/poi-standard-aes256.xlsx", true },
		{ "encrypted/poi-tiny-agile.xlsx", false },
		{ "encrypted/poi-tiny-agile.xlsx", true },
	};

	[Theory]
	[MemberData(nameof(Files))]
	public async Task ReadsAnywhereAsAWholeReadDoes(string file, bool async)
	{
		var entry = EncryptedFiles.Of(file);
		var bytes = File.ReadAllBytes(CorpusFiles.PathOf(file));
		var whole = await EncryptedFiles.DecryptAsync(bytes, entry.Password, async);
		using var input = await OpenAsync(bytes, entry.Password, async);
		var stream = input.Stream;
		Assert.Equal(whole.Length, stream.Length);
		Assert.True(stream.CanRead && stream.CanSeek && !stream.CanWrite);

		// Reads of random lengths at random places, segment and block boundaries among them.
		var random = new Random(6);
		var places = new List<long> { 0, 15, 16, 4095, 4096, 4097, 8191, 8192, whole.Length - 1, whole.Length, whole.Length + 10 };
		places.AddRange(Enumerable.Range(0, 200).Select(_ => (long)random.Next(whole.Length)));
		foreach (var place in places)
		{
			var length = random.Next(1, 10_000);
			stream.Position = place;
			var buffer = new byte[length + 2];
			var read = async ? await stream.ReadAsync(buffer, 1, length) : stream.Read(buffer, 1, length);
			var expected = (int)Math.Max(0, Math.Min(length, whole.Length - place));
			Assert.Equal(expected, read);
			Assert.Equal(whole.AsSpan((int)Math.Min(place, whole.Length), expected).ToArray(), buffer.AsSpan(1, read).ToArray());
			Assert.Equal(0, buffer[0]);
			Assert.Equal(0, buffer[length + 1]);
			Assert.Equal(place + read, stream.Position);
		}

		// Byte by byte, through the span overload where there is one.
		stream.Position = 0;
		var bytewise = new byte[whole.Length];
		for (var i = 0; i < bytewise.Length; i++)
		{
#if NET
			Assert.Equal(1, stream.Read(bytewise.AsSpan(i, 1)));
#else
			Assert.Equal(1, stream.Read(bytewise, i, 1));
#endif
		}

		Assert.Equal(whole, bytewise);
		Assert.Equal(-1, stream.ReadByte());

		// Seeks from each origin.
		Assert.Equal(whole.Length - 10, stream.Seek(-10, SeekOrigin.End));
		Assert.Equal(whole.Length - 15, stream.Seek(-5, SeekOrigin.Current));
		Assert.Equal(3, stream.Seek(3, SeekOrigin.Begin));
		Assert.Equal(whole[3], stream.ReadByte());
		Assert.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin));
		Assert.Throws<ArgumentOutOfRangeException>(() => stream.Position = -1);
		Assert.Throws<NotSupportedException>(() => stream.Write([1], 0, 1));
		Assert.Throws<NotSupportedException>(() => stream.SetLength(1));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ThrowsOnceDisposed(bool async)
	{
		var bytes = File.ReadAllBytes(CorpusFiles.PathOf("excel/encrypted.xlsx"));
		var input = await OpenAsync(bytes, "secret", async);
		var stream = input.Stream;
		Assert.True(stream.ReadByte() >= 0);

		input.Dispose();

		Assert.False(stream.CanRead);
		Assert.False(stream.CanSeek);
		Assert.Throws<ObjectDisposedException>(() => stream.Length);
		Assert.Throws<ObjectDisposedException>(() => stream.Position);
		Assert.Throws<ObjectDisposedException>(() => stream.Position = 0);
		Assert.Throws<ObjectDisposedException>(() => stream.Seek(0, SeekOrigin.Begin));
		var e = await Assert.ThrowsAsync<ObjectDisposedException>(async () => _ = async ? await stream.ReadAsync(new byte[10], 0, 10) : stream.Read(new byte[10], 0, 10));
		Assert.Equal("ExcelWorkbook", e.ObjectName);
	}

	[Theory]
	[InlineData(17_428UL, 17_440L, false, 17_428L)]
	[InlineData(17_425UL, 17_440L, true, 17_425L)]
	[InlineData(17_440UL, 17_440L, true, 17_440L)]
	[InlineData(0UL, 0L, true, 0L)]
	[InlineData(0UL, 16L, true, 0L)]
	[InlineData(1UL, 16L, false, 1L)]
	[InlineData(17_428UL, 20_000L, true, 17_428L)]
	[InlineData((1UL << 32) + 17_428, 17_440L, true, 17_428L)]
	[InlineData(0xFFFFFFFF00004414UL, 17_440L, true, 17_428L)]
	[InlineData((1UL << 32) * 4096, long.MaxValue, false, 1L << 44)]
	[InlineData((1UL << 32) * 4096, long.MaxValue, true, 1L << 44)]
	[InlineData(((1UL << 32) * 4096) + 1, long.MaxValue, false, (1L << 44) + 1)]
	public void TakesTheSizeTheCiphertextHolds(ulong streamSize, long ciphertext, bool agile, long size)
	{
		// The whole 64 bits, or the low 32 when the whole is past the ciphertext; standard's package isn't numbered.
		Assert.Equal(size, DecryptingStream.CheckSize(streamSize, ciphertext, agile));
	}

	[Theory]
	[InlineData(17_441UL, 17_440L, false)]
	[InlineData(17_425UL, 17_430L, false)]
	[InlineData(1UL, 15L, true)]
	[InlineData(1UL, 0L, true)]
	[InlineData(17UL, 16L, true)]
	[InlineData((1UL << 62) + 20_000, 17_440L, true)]
	[InlineData((1UL << 32) + 17_441, 17_440L, false)]
	[InlineData(ulong.MaxValue, 17_440L, true)]
	public void RefusesASizeItsCiphertextDoesntHold(ulong streamSize, long ciphertext, bool agile)
	{
		var e = Assert.Throws<InvalidDataException>(() => DecryptingStream.CheckSize(streamSize, ciphertext, agile));

		Assert.Equal(
			$"The workbook's encrypted package is cut short: its size is {streamSize} bytes, and its ciphertext has {ciphertext}, fewer than that size rounded up to AES's 16-byte block.",
			e.Message);
	}

	[Fact]
	public void RefusesAnAgilePackagePastItsSegmentNumbers()
	{
		// Agile numbers its segments in 32 bits: 2^32 segments of 4,096 bytes is 16 TB, past any compound file a FAT holds.
		var e = Assert.Throws<InvalidDataException>(() => DecryptingStream.CheckSize(((1UL << 32) * 4096) + 1, long.MaxValue, true));

		Assert.Equal("The workbook's encrypted package is damaged: its size of 17592186044417 bytes is more than agile encryption's 2^32 segments of 4096 bytes hold.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAPackageShorterThanItsSize(bool async)
	{
		var (info, package) = await EncryptedFiles.StreamsAsync("excel/encrypted.xlsx");

		// A ciphertext a block short of the size rounded up, and a stream shorter than the size's 8 bytes.
		var cut = EncryptedFiles.Pack(info, package.Take(package.Length - 16).ToArray());
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => EncryptedFiles.DecryptAsync(cut, "secret", async));
		Assert.Equal("The workbook's encrypted package is cut short: its size is 17428 bytes, and its ciphertext has 17424, fewer than that size rounded up to AES's 16-byte block.", e.Message);

		var tiny = EncryptedFiles.Pack(info, package.Take(7).ToArray());
		e = await Assert.ThrowsAsync<InvalidDataException>(() => EncryptedFiles.DecryptAsync(tiny, "secret", async));
		Assert.Equal("The workbook's EncryptedPackage is cut short: it has 7 bytes, fewer than the 8 of its size.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAPackageThatIsntAZip(bool async)
	{
		// A standard package's ECB: a block of its ciphertext swapped with another decrypts to other bytes, and no
		// integrity check sees it; the zip's signature, at the start, then isn't there.
		var (info, package) = await EncryptedFiles.StreamsAsync("encrypted/poi-standard-aes128.xlsx");
		package.AsSpan(8 + 16, 16).CopyTo(package.AsSpan(8));

		var e = await Assert.ThrowsAsync<InvalidDataException>(() => EncryptedFiles.DecryptAsync(EncryptedFiles.Pack(info, package), "secret", async));

		Assert.Equal("The workbook's encrypted package isn't a zip archive once decrypted, though its password verifies: it is damaged, or isn't a workbook's.", e.Message);
	}

	[Fact]
	public async Task ReadsAPackageWhoseSizeHasHighBitsSet()
	{
		// A writer that sets StreamSize as 32 bits leaves the high ones as they were: the low 32 bits are the size. Standard
		// encryption has no integrity check, which would see the change.
		var (info, package) = await EncryptedFiles.StreamsAsync("encrypted/poi-standard-aes128.xlsx");
		BinaryPrimitives.WriteUInt32LittleEndian(package.AsSpan(4), 0xDEADBEEF);

		var plaintext = await EncryptedFiles.DecryptAsync(EncryptedFiles.Pack(info, package), "secret", false);

		Assert.Equal(File.ReadAllBytes(CorpusFiles.PathOf("excel/basic.xlsx")), plaintext);
	}

	/// <summary>Opens a compound file's package through the open's own path, as an input of its own.</summary>
	/// <param name="bytes">The compound file.</param>
	/// <param name="password">The password.</param>
	/// <param name="async">Whether to open it asynchronously.</param>
	/// <returns>The input, which owns the file.</returns>
	private static async Task<WorkbookInput> OpenAsync(byte[] bytes, string password, bool async)
	{
		var file = await Compounds.OpenAsync(bytes, async);

		return await Packages.Run(async, a => EncryptedPackage.OpenAsync(file, password, Packages.Limits, a, CancellationToken.None));
	}
}
