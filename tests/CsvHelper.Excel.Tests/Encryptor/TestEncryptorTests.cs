using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Crypto;

namespace CsvHelper.Excel.Tests.Encryptor;

/// <summary>
/// The test encryptor (<see cref="TestEncryptor"/>) against the producers it imitates: given the random material of POI's,
/// Excel's, msoffcrypto-tool's and LibreOffice's files, read back with their passwords, it makes their
/// <c>EncryptedPackage</c> and <c>EncryptionInfo</c> streams again, byte for byte, and Excel's data spaces; its knobs make
/// files the library reads; and its randomness is seeded.
/// </summary>
public class TestEncryptorTests
{
	public static TheoryData<string, string, string> PoiFiles() => new()
	{
		{ "encrypted/poi-agile-aes128-sha1.xlsx", "excel/basic.xlsx", "agile AES-128 SHA1" },
		{ "encrypted/poi-agile-aes192-sha256.xlsx", "excel/basic.xlsx", "agile AES-192 SHA256" },
		{ "encrypted/poi-agile-aes256-sha384.xlsx", "excel/basic.xlsx", "agile AES-256 SHA384" },
		{ "encrypted/poi-tiny-agile.xlsx", "poi/tiny.xlsx", "agile AES-256 SHA512" },
		{ "encrypted/poi-standard-aes128.xlsx", "excel/basic.xlsx", "standard AES-128" },
		{ "encrypted/poi-standard-aes256.xlsx", "excel/basic.xlsx", "standard AES-256" },
	};

	[Theory]
	[MemberData(nameof(PoiFiles))]
	public async Task MakesPoisStreamsAgainByteForByte(string file, string twin, string encryption)
	{
		// POI's plaintext is its twin's bytes, and its padding PKCS#7-like: given the salts, keys and verifier POI drew, the
		// encryptor makes POI's package and descriptor exactly (the plan's recommendation 26).
		var (info, package) = await EncryptedFiles.StreamsAsync(file);
		var parts = encryption.Split(' ');
		var encryptor = TestEncryptor.Poi with
		{
			Kind = parts[0] == "agile" ? TestEncryptor.EncryptionKind.Agile : TestEncryptor.EncryptionKind.Standard,
			KeyBits = int.Parse(parts[1].Substring(4), System.Globalization.CultureInfo.InvariantCulture),
			HashAlgorithm = parts.Length > 2 ? parts[2] : "SHA1",
		};

		var material = TestEncryptor.Recover(info, package, "secret");
		var (madeInfo, madePackage) = (encryptor.With(material) with { Padding = TestEncryptor.PaddingKind.Pkcs7 }).EncryptStreams(File.ReadAllBytes(CorpusFiles.PathOf(twin)), "secret");

		Assert.Equal(package, madePackage);
		Assert.Equal(info, madeInfo);
	}

	[Theory]
	[InlineData("excel/encrypted.xlsx", "Excel")]
	[InlineData("encrypted/msoffcrypto.xlsx", "msoffcrypto-tool")]
	[InlineData("encrypted/velvetsweatshop.xlsx", "msoffcrypto-tool")]
	[InlineData("encrypted/libreoffice.xlsx", "LibreOffice")]
	public async Task MakesTheOtherProducersStreamsAgain(string file, string producer)
	{
		// Their plaintext, decrypted, encrypted again with their material: Excel's descriptor (and its random padding, read
		// back), msoffcrypto-tool's (and its zeros, made, not read back), LibreOffice's standard header (and its padding, the
		// bytes its buffer held, read back).
		// The plaintext is checked against POI's, so that the package's oracle isn't the library's own decryption.
		var entry = EncryptedFiles.Of(file);
		var bytes = File.ReadAllBytes(CorpusFiles.PathOf(file));
		var plaintext = await EncryptedFiles.DecryptAsync(bytes, entry.Password, false);
		Assert.Equal(entry.Plaintext, EncryptedFiles.Sha256(plaintext));
		var (info, package) = await EncryptedFiles.StreamsAsync(file);
		var encryptor = producer switch
		{
			"Excel" => TestEncryptor.Excel,
			"msoffcrypto-tool" => TestEncryptor.Msoffcrypto,
			_ => TestEncryptor.LibreOffice,
		};
		var material = encryptor.With(TestEncryptor.Recover(info, package, entry.Password));
		if (producer == "msoffcrypto-tool")
		{
			material = material with { Padding = TestEncryptor.PaddingKind.Zeros };
		}

		var (madeInfo, madePackage) = material.EncryptStreams(plaintext, entry.Password);

		Assert.Equal(package, madePackage);
		Assert.Equal(info, madeInfo);
	}

	[Fact]
	public async Task MakesTheDataSpacesExcelWrites()
	{
		using var excel = await Compounds.OpenAsync(File.ReadAllBytes(CorpusFiles.PathOf("excel/encrypted.xlsx")), false);
		using var poi = await Compounds.OpenAsync(File.ReadAllBytes(CorpusFiles.PathOf("encrypted/poi-agile-aes128-sha1.xlsx")), false);

		var streams = TestEncryptor.DataSpaceStreams().ToList();

		Assert.Equal(4, streams.Count);
		foreach (var (path, data) in streams)
		{
			Assert.Equal(await Compounds.ReadAsync(excel, path, false), data);
			Assert.Equal(await Compounds.ReadAsync(poi, path, false), data);
		}
	}

	[Fact]
	public async Task PutsItsStreamsInTheFile()
	{
		// The file of Excel's layout lists what Excel's does: the four data spaces, EncryptionInfo and EncryptedPackage, each
		// as EncryptStreams made it; without data spaces, the two streams alone, as LibreOffice's.
		var plaintext = File.ReadAllBytes(CorpusFiles.PathOf("excel/basic.xlsx"));
		var encryptor = TestEncryptor.Excel with { SpinCount = 1 };
		var (info, package) = encryptor.EncryptStreams(plaintext, "secret");
		using var file = await Compounds.OpenAsync(encryptor.Encrypt(plaintext, "secret"), false);

		foreach (var (path, data) in TestEncryptor.DataSpaceStreams())
		{
			Assert.Equal(data, await Compounds.ReadAsync(file, path, false));
		}

		Assert.Equal(info, await Compounds.ReadAsync(file, "EncryptionInfo", false));
		Assert.Equal(package, await Compounds.ReadAsync(file, "EncryptedPackage", false));
		Assert.Equal(3, file.Children(CompoundFile.RootId).Count);

		using var plain = await Compounds.OpenAsync((encryptor with { DataSpaces = false }).Encrypt(plaintext, "secret"), false);
		Assert.Equal(["EncryptedPackage", "EncryptionInfo"], plain.Children(CompoundFile.RootId).Select(id => plain.Entry(id).Name).OrderBy(n => n, StringComparer.Ordinal));
	}

	[Fact]
	public void IsSeeded()
	{
		var plaintext = File.ReadAllBytes(CorpusFiles.PathOf("excel/basic.xlsx"));
		var encryptor = TestEncryptor.Excel with { SpinCount = 1 };

		Assert.Equal(encryptor.Encrypt(plaintext, "secret"), encryptor.Encrypt(plaintext, "secret"));
		Assert.NotEqual(encryptor.Encrypt(plaintext, "secret"), (encryptor with { Seed = 2 }).Encrypt(plaintext, "secret"));
	}

	public static TheoryData<string> Knobs() => [.. Variants.Keys];

	/// <summary>Each knob, or a producer's set of them, at a spin of 1.</summary>
	private static Dictionary<string, TestEncryptor> Variants { get; } = new()
	{
		["Excel's"] = TestEncryptor.Excel with { SpinCount = 1 },
		["POI's"] = TestEncryptor.Poi with { SpinCount = 1 },
		["msoffcrypto-tool's"] = TestEncryptor.Msoffcrypto with { SpinCount = 1 },
		["LibreOffice's"] = TestEncryptor.LibreOffice,
		["AES-128, SHA-256"] = new() { KeyBits = 128, HashAlgorithm = "SHA256", SpinCount = 1 },
		["AES-192, SHA-384"] = new() { KeyBits = 192, HashAlgorithm = "SHA384", SpinCount = 1 },
		["SHA-1 as the spec spells it"] = new() { KeyBits = 128, HashAlgorithm = "SHA-1", SpinCount = 1 },
		["salts of 64 bytes"] = new() { SaltSize = 64, SpinCount = 1 },
		["salts of 1 byte"] = new() { SaltSize = 1, SpinCount = 1 },
		["a spin of 0"] = new() { SpinCount = 0 },
		["POI's descriptor, Excel's layout"] = TestEncryptor.Excel with { Shape = TestEncryptor.DescriptorShape.Poi, SpinCount = 1 },
		["no data spaces"] = new() { DataSpaces = false, SpinCount = 1 },
		["version 4"] = new() { SpinCount = 1, Container = () => new TestCompoundFile { Version = 4 } },
		["version 3 in 4,096-byte sectors"] = new() { SpinCount = 1, Container = () => new TestCompoundFile { SectorShift = 12 } },
		["the directory first, the FAT last"] = new() { SpinCount = 1, Container = () => new TestCompoundFile { DirectoryFirst = true, Fat = TestCompoundFile.FatPlacement.Last } },
		["an unsorted tree, all red"] = new() { SpinCount = 1, Container = () => new TestCompoundFile { Shape = TestCompoundFile.TreeShape.Unsorted, Colours = TestCompoundFile.TreeColours.AllRed } },
		["standard 2.2"] = new() { Kind = TestEncryptor.EncryptionKind.Standard, StandardMajor = 2, KeyBits = 192 },
		["standard 4.2, AES-256, version 4"] = new() { Kind = TestEncryptor.EncryptionKind.Standard, Container = () => new TestCompoundFile { Version = 4 } },
	};

	[Theory]
	[MemberData(nameof(Knobs))]
	public async Task MakesFilesTheLibraryReads(string knob)
	{
		var bytes = Variants[knob].Encrypt(File.ReadAllBytes(CorpusFiles.PathOf("excel/basic.xlsx")), "secret");
		var path = Path.Combine(Path.GetTempPath(), $"CsvHelper.Excel.Tests.{Guid.NewGuid():N}.xlsx");
		File.WriteAllBytes(path, bytes);
		try
		{
			using var workbook = ExcelWorkbook.Open(path, new ExcelReaderOptions { Password = "secret" });

			Assert.Equal(await EncryptedFiles.ReadSheetsAsync("excel/basic.xlsx", null, false), await EncryptedFiles.ReadSheetsAsync(workbook, false));
		}
		finally
		{
			File.Delete(path);
		}
	}
}
