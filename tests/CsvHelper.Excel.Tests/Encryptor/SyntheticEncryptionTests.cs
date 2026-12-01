using System.Buffers.Binary;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Crypto;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Encryptor;

/// <summary>
/// Step 6's reader over what only the test encryptor makes (Phase 10's decision 45, the brief of step 7): Excel for Mac's
/// key encryptor apart from <c>keyData</c>, Excel 2007's standard file of <c>VelvetSweatshop</c> with a <c>Reserved1</c> and
/// a partial last sector, a "(Prototype)" provider's header, an encrypted <c>.xlsb</c>, packages of every size at the block
/// and segment boundaries under each padding, every layout of the container (version 4, POI's FAT every 128 sectors, the
/// mini stream, a DIFAT past 7.1 MB), integrity against a change of any byte, and seeded files of random knobs.
/// </summary>
public class SyntheticEncryptionTests
{
	/// <summary>The plaintext of most files: <c>excel/basic.xlsx</c>'s bytes.</summary>
	private static readonly byte[] Basic = File.ReadAllBytes(CorpusFiles.PathOf("excel/basic.xlsx"));

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsExcelForMacsKeyEncryptorApartFromKeyData(bool async)
	{
		// Excel for Mac 15.03: keyData AES-128 and SHA-1 (an HMAC key and value of 20 bytes in 32), the password's key
		// encryptor AES-256 and SHA-512 (decision 10): each element's own parameters, not checked to match.
		var encryptor = new TestEncryptor { KeyBits = 128, HashAlgorithm = "SHA1", EncryptorKeyBits = 256, EncryptorHashAlgorithm = "SHA512", SpinCount = 1000, Padding = TestEncryptor.PaddingKind.Random };
		var bytes = encryptor.Encrypt(Basic, "Test001!!");
		var options = new ExcelReaderOptions { Password = "Test001!!" };

		using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), options) : ExcelWorkbook.Open(new MemoryStream(bytes), options);

		Assert.Equal(await EncryptedFiles.ReadSheetsAsync("excel/basic.xlsx", null, async), await EncryptedFiles.ReadSheetsAsync(workbook, async));
		Assert.Equal(Basic, await EncryptedFiles.DecryptAsync(bytes, "Test001!!", async));
		Assert.Throws<ExcelPasswordException>(() => ExcelWorkbook.Open(new MemoryStream(bytes)));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsExcel2007sStandardFileOfItsDefaultPassword(bool async)
	{
		// Excel 2007's file in POI's test data, made again: standard 3.2 with VelvetSweatshop, a Reserved1 left set, zeros
		// for padding, and the compound file ending in a partial sector where the package does.
		var encryptor = TestEncryptor.LibreOffice with
		{
			Padding = TestEncryptor.PaddingKind.Zeros,
			Reserved1 = 0x036A4F60,
			DataSpaces = true,
			Container = () => new TestCompoundFile { Colours = TestCompoundFile.TreeColours.RedRoot, CutLastSector = true },
		};
		var bytes = encryptor.Encrypt(Basic, "VelvetSweatshop");
		Assert.NotEqual(0, bytes.Length % 512);

		using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes)) : ExcelWorkbook.Open(new MemoryStream(bytes));

		Assert.Equal(await EncryptedFiles.ReadSheetsAsync("excel/basic.xlsx", null, async), await EncryptedFiles.ReadSheetsAsync(workbook, async));
		Assert.Equal(Basic, await EncryptedFiles.DecryptAsync(bytes, "wrong", async));
	}

	[Fact]
	public async Task ReadsThePrototypeProvidersHeader()
	{
		// Excel 2007's other file: 4.2, a header of 164 bytes naming the "(Prototype)" provider.
		var encryptor = new TestEncryptor
		{
			Kind = TestEncryptor.EncryptionKind.Standard,
			KeyBits = 128,
			Provider = "Microsoft Enhanced RSA and AES Cryptographic Provider (Prototype)",
		};
		var (info, package) = encryptor.EncryptStreams(Basic, "tika");
		Assert.Equal(164, BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(8)));

		Assert.Equal(Basic, await EncryptedFiles.DecryptAsync(EncryptedFiles.Pack(info, package), "tika", false));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task DecryptsAndReadsAnEncryptedXlsb(bool async)
	{
		// Excel encrypts an .xlsb as it does an .xlsx: the decrypted package is an .xlsb, which reads as the plain file from
		// Phase 10's step 14, its format the .xlsb's.
		var xlsb = File.ReadAllBytes(CorpusFiles.PathOf("excel/binary.xlsb"));
		var bytes = (TestEncryptor.Excel with { SpinCount = 1 }).Encrypt(xlsb, "secret");

		Assert.Equal(xlsb, await EncryptedFiles.DecryptAsync(bytes, "secret", async));
		using (var workbook = async
			? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), new ExcelReaderOptions { Password = "secret" })
			: ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = "secret" }))
		{
			Assert.Equal(ExcelFileFormat.Xlsb, workbook.Format);
			Assert.Equal(await EncryptedFiles.ReadSheetsAsync("excel/binary.xlsb", null, async), await EncryptedFiles.ReadSheetsAsync(workbook, async));
		}

		Assert.False((await Assert.ThrowsAsync<ExcelPasswordException>(async () => _ = await ExcelWorkbook.OpenAsync(new MemoryStream(bytes)))).PasswordGiven);
	}

	public static TheoryData<int, string, bool> Sizes()
	{
		var data = new TheoryData<int, string, bool>();
		foreach (var size in new[] { 0, 1, 15, 16, 17, 4095, 4096, 4097, 8191, 8192, 8193, 12_293 })
		{
			foreach (var padding in new[] { "Pkcs7", "Zeros", "Random" })
			{
				data.Add(size, padding, true);
				data.Add(size, padding, false);
			}
		}

		return data;
	}

	[Theory]
	[MemberData(nameof(Sizes))]
	public async Task DecryptsEverySizeAtTheBoundaries(int size, string paddingName, bool agile)
	{
		var padding = (TestEncryptor.PaddingKind)Enum.Parse(typeof(TestEncryptor.PaddingKind), paddingName);
		var kind = agile ? TestEncryptor.EncryptionKind.Agile : TestEncryptor.EncryptionKind.Standard;
		// Bytes that needn't be a zip, through the decrypting stream itself: the size checked against the ciphertext, the
		// integrity of agile's package, then the bytes, whole and at random places, whatever the padding.
		var plaintext = new byte[size];
		new Random(size).NextBytes(plaintext);
		var (info, package) = new TestEncryptor { Kind = kind, KeyBits = 192, SpinCount = 1, Padding = padding, Seed = size }.EncryptStreams(plaintext, "pw");
		Assert.Equal(8 + ((size + 15) / 16 * 16), package.Length);

		var encryption = EncryptedPackage.Parse(info, Packages.Limits);
		Assert.Null(encryption.TryUnlock("Pw", CancellationToken.None));
		var key = encryption.TryUnlock("pw", CancellationToken.None)!;
		await encryption.CheckIntegrityAsync(key, new MemoryStream(package), true, CancellationToken.None);
		var length = DecryptingStream.CheckSize(BinaryPrimitives.ReadUInt64LittleEndian(package), package.Length - 8, encryption.IsAgile);
		using var stream = new DecryptingStream(new MemoryStream(package), key, length);

		Assert.Equal(plaintext, await Compounds.ReadAllAsync(stream, size % 2 == 0, 777));
		var random = new Random(size + 1);
		for (var i = 0; i < 20 && size > 0; i++)
		{
			var at = random.Next(size);
			var count = random.Next(1, 5000);
			stream.Position = at;
			var buffer = new byte[count];
			var read = stream.Read(buffer, 0, count);
			Assert.Equal(plaintext.AsSpan(at, Math.Min(count, size - at)).ToArray(), buffer.AsSpan(0, read).ToArray());
		}
	}

	public static TheoryData<string> Layouts() => [.. Containers.Keys];

	/// <summary>The containers a package of 1 MB is read from: each a layout a producer writes.</summary>
	private static Dictionary<string, Func<TestCompoundFile>> Containers { get; } = new()
	{
		["version 4, Windows'"] = () => new TestCompoundFile { Version = 4, Colours = TestCompoundFile.TreeColours.RedRoot },
		["POI's, a FAT sector every 128"] = () => new TestCompoundFile { MinorVersion = 0x3B, DirectoryFirst = true, Fat = TestCompoundFile.FatPlacement.Every128 },
		["version 4, a FAT sector every 1,024"] = () => new TestCompoundFile { Version = 4, Fat = TestCompoundFile.FatPlacement.Every128 },
		["Excel's extra FAT sectors"] = () => new TestCompoundFile { ExtraFatSectors = 2, Colours = TestCompoundFile.TreeColours.RedRoot },
		["the mini stream first, a partial last sector"] = () => new TestCompoundFile { MiniStreamFirst = true, CutLastSector = true },
	};

	[Theory]
	[MemberData(nameof(Layouts))]
	public async Task ReadsAPackageInEachLayout(string layout)
	{
		// A package of 1 MB, a zip's signature first: POI's layout puts it in runs of 127 sectors.
		var plaintext = new byte[1 << 20];
		new Random(3).NextBytes(plaintext);
		"PK"u8.CopyTo(plaintext);
		plaintext[2] = 3;
		plaintext[3] = 4;
		var bytes = (TestEncryptor.Poi with { SpinCount = 1, Container = Containers[layout] }).Encrypt(plaintext, "secret");

		Assert.Equal(plaintext, await EncryptedFiles.DecryptAsync(bytes, "secret", true));
	}

	[Fact]
	public async Task ReadsAPackageInTheMiniStream()
	{
		// POI's tiny workbook encrypted: 3,302 bytes of package, under the cutoff, in the mini stream.
		var tiny = File.ReadAllBytes(CorpusFiles.PathOf("poi/tiny.xlsx"));
		var bytes = new TestEncryptor { SpinCount = 1 }.Encrypt(tiny, "secret");

		Assert.Equal(tiny, await EncryptedFiles.DecryptAsync(bytes, "secret", false));

		// msoffcrypto-tool's way with it: the package in regular sectors where its size says the mini stream, which no
		// reader looks in. The chain read is the mini stream's, short of the size: damage, never a short read.
		var misplaced = new TestEncryptor { SpinCount = 1, Container = () => new TestCompoundFile { InRegularSectors = { "EncryptedPackage" } } }.Encrypt(tiny, "secret");
		await Assert.ThrowsAsync<InvalidDataException>(() => EncryptedFiles.DecryptAsync(misplaced, "secret", false));
	}

	[Fact]
	public async Task ReadsAPackagePastTheHeadersDifat()
	{
		// A package of 7.5 MB: more FAT sectors than the header's 109 list, so the DIFAT has a sector of its own.
		var plaintext = new byte[7_500_000];
		new Random(4).NextBytes(plaintext);
		"PK"u8.CopyTo(plaintext);
		plaintext[2] = 3;
		plaintext[3] = 4;
		var bytes = new TestEncryptor { SpinCount = 1, Padding = TestEncryptor.PaddingKind.Zeros }.Encrypt(plaintext, "secret");
		Assert.True(bytes.Length > 109 * 128 * 512);

		Assert.Equal(plaintext, await EncryptedFiles.DecryptAsync(bytes, "secret", false));
	}

	[Fact]
	public async Task FailsTheIntegrityCheckOfAnyByteChanged()
	{
		// Every 7th byte of a package of 5,000 bytes, flipped: its size, each block, the padding; the HMAC covers each.
		var plaintext = new byte[5000];
		new Random(5).NextBytes(plaintext);
		var (info, package) = new TestEncryptor { KeyBits = 128, HashAlgorithm = "SHA1", SpinCount = 1 }.EncryptStreams(plaintext, "pw");
		var encryption = EncryptedPackage.Parse(info, Packages.Limits);
		using var key = encryption.TryUnlock("pw", CancellationToken.None)!;
		await encryption.CheckIntegrityAsync(key, new MemoryStream(package), false, CancellationToken.None);

		for (var at = 0; at < package.Length; at += 7)
		{
			var changed = (byte[])package.Clone();
			changed[at] ^= 0x80;
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => encryption.CheckIntegrityAsync(key, new MemoryStream(changed), false, CancellationToken.None).AsTask());
			Assert.Equal("The workbook's encrypted package fails its integrity check: it was changed or is damaged.", e.Message);
		}
	}

	[Theory]
	[InlineData("MD5", typeof(NotSupportedException))]
	[InlineData("SHA1", typeof(InvalidDataException))]
	public async Task RefusesWhatItDoesntDecryptOrCheckEvenWhenTheRestIsRight(string hash, Type exception)
	{
		// AES-128 with MD5, the rest right: refused by name. A valid file without dataIntegrity: refused as damage.
		var bytes = new TestEncryptor { KeyBits = 128, HashAlgorithm = hash, SpinCount = 1, DataIntegrity = hash == "MD5" }.Encrypt(Basic, "secret");

		var e = await Record.ExceptionAsync(() => EncryptedFiles.DecryptAsync(bytes, "secret", false));

		Assert.IsType(exception, e);
	}

	[Fact]
	public async Task ReadsFilesOfRandomKnobs()
	{
		// Seeded: 40 files, each of knobs drawn at random, read back through the open as basic.xlsx.
		var random = new Random(45);
		var expected = await EncryptedFiles.ReadSheetsAsync("excel/basic.xlsx", null, false);
		var shapes = new[] { TestEncryptor.DescriptorShape.Excel, TestEncryptor.DescriptorShape.Poi, TestEncryptor.DescriptorShape.Msoffcrypto };
		var hashes = new[] { "SHA1", "SHA-1", "SHA256", "SHA384", "SHA512" };
		for (var i = 0; i < 40; i++)
		{
			var encryptor = new TestEncryptor
			{
				Kind = random.Next(4) == 0 ? TestEncryptor.EncryptionKind.Standard : TestEncryptor.EncryptionKind.Agile,
				KeyBits = 128 + (64 * random.Next(3)),
				HashAlgorithm = hashes[random.Next(hashes.Length)],
				EncryptorKeyBits = random.Next(2) == 0 ? null : 128 + (64 * random.Next(3)),
				EncryptorHashAlgorithm = random.Next(2) == 0 ? null : hashes[random.Next(hashes.Length)],
				SaltSize = 1 + random.Next(40),
				SpinCount = random.Next(3),
				Shape = shapes[random.Next(shapes.Length)],
				Padding = (TestEncryptor.PaddingKind)random.Next(3),
				StandardMajor = 2 + random.Next(3),
				DataSpaces = random.Next(2) == 0,
				Seed = i,
				Container = random.Next(2) == 0 ? () => new TestCompoundFile { Version = 4 } : () => new TestCompoundFile(),
			};
			// A password of 1 to 299 random characters of the Basic Multilingual Plane, none a surrogate, which the encryptor's
			// UTF-16 would replace: often past the hash's chunks of 64 code units, whose order then shows.
			var characters = new char[random.Next(1, 300)];
			for (var c = 0; c < characters.Length; c++)
			{
				var unit = random.Next(0x10000 - 0x800);
				characters[c] = (char)(unit < 0xD800 ? unit : unit + 0x800);
			}

			var password = new string(characters);

			using var workbook = ExcelWorkbook.Open(new MemoryStream(encryptor.Encrypt(Basic, password)), new ExcelReaderOptions { Password = password });

			Assert.True(expected.SequenceEqual(await EncryptedFiles.ReadSheetsAsync(workbook, false)), encryptor.ToString());
		}
	}
}
