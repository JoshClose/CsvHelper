using System.Buffers.Binary;
using System.Security.Cryptography;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using CsvHelper.Excel;
using CsvHelper.Excel.Tests.Encryptor;

namespace CsvHelper.Benchmarks;

/// <summary>
/// What a password-protected workbook's open and read cost against the plain workbook's (Phase 10's step 19, the plan's
/// recommendation 47): the package assets (a million rows, shared strings, 53.4 MB) under Excel's agile encryption
/// (AES-256, SHA-512, a spin of 100,000) and LibreOffice's standard encryption (AES-128, SHA-1's spin of 50,000), each read
/// whole, every field as a string, and its open taken apart.
/// </summary>
/// <remarks>
/// <para>
/// <b>Read</b>, every method's result the same total: <see cref="Plain_Read"/> the baseline, the plain workbook as
/// <c>ExcelPackageAssetsRead[Shared].CsvHelper_Strings</c> reads it; <see cref="Agile_Read"/> and
/// <see cref="Standard_Read"/>, the encrypted copies with the password through the public API (the open's spin, the
/// integrity pass for agile, and the read through the decrypting stream); and <see cref="Agile_DecryptingRead"/> and
/// <see cref="Standard_DecryptingRead"/>, the compound file opened and the workbook read through the decrypting stream with
/// the key made from the secret key, so with no spin and no integrity pass. <c>Agile_DecryptingRead - Plain_Read</c> is what
/// the encrypted package adds to the read: the decryption, and the compound file's open, the package's sector map and the
/// key's AES setup.
/// </para>
/// <para>
/// <b>Spin</b>: <see cref="Agile_Spin"/> (the baseline) and <see cref="Standard_Spin"/>, the password tried (the spin, the
/// verifier, the secret key). <b>Integrity</b>: <see cref="Agile_Integrity"/>, the HMAC over the whole package. So
/// <c>Agile_Read</c> is about <c>Agile_Spin + Agile_Integrity + Agile_DecryptingRead</c>, less <c>EncryptionInfo</c>'s read
/// and its descriptor's parse, which no part has.
/// </para>
/// <para>
/// <b>FailedOpen</b>, beyond the design's list: <see cref="Agile_NoPassword"/> (the baseline) spins once, Excel's default
/// password (<c>VelvetSweatshop</c>) alone; <see cref="Agile_WrongPassword"/> twice, the password given and then the
/// default. Their difference is the failed open's second spin.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class ExcelEncryptedRead
{
	/// <summary>The options of a read with the password.</summary>
	private static readonly ExcelReaderOptions WithPassword = new() { Password = ExcelEncryptedData.Password };

	/// <summary>The options of an open with a password that doesn't open the workbook.</summary>
	private static readonly ExcelReaderOptions WithWrongPassword = new() { Password = "not the password" };

	/// <summary>The plain workbook.</summary>
	private byte[] plain = [];

	/// <summary>The workbook under Excel's agile encryption.</summary>
	private EncryptedWorkbook? agile;

	/// <summary>The workbook under LibreOffice's standard encryption.</summary>
	private EncryptedWorkbook? standard;

	/// <summary>Reads the workbooks from the cache, and takes the encrypted ones apart.</summary>
	[GlobalSetup]
	public void Setup()
	{
		BenchWorkbooks.Ensure();
		plain = ExcelDataGenerator.PackageAssets(ExcelDataGenerator.PackageAssetRows, ExcelStrings.Shared);
		agile = new EncryptedWorkbook(File.ReadAllBytes(ExcelEncryptedData.AgilePath()), TestEncryptor.Excel);
		standard = new EncryptedWorkbook(File.ReadAllBytes(ExcelEncryptedData.StandardPath()), TestEncryptor.LibreOffice);
	}

	/// <summary>Disposes the encrypted workbooks' parts held for the integrity pass.</summary>
	[GlobalCleanup]
	public void Cleanup()
	{
		agile?.Dispose();
		standard?.Dispose();
	}

	/// <summary>The plain workbook, every field as a string.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Read")]
	public long Plain_Read()
	{
		using var reader = ExcelReader.Create(new MemoryStream(plain, false));

		return EncryptedWorkbook.Strings(reader);
	}

	/// <summary>The agile workbook with its password, every field as a string: the spin, the integrity pass and the read.</summary>
	/// <returns>The total length of the strings.</returns>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up.</exception>
	[Benchmark]
	[BenchmarkCategory("Read")]
	public long Agile_Read()
	{
		using var reader = ExcelReader.Create(new MemoryStream(Agile.Bytes, false), WithPassword);

		return EncryptedWorkbook.Strings(reader);
	}

	/// <summary>The agile workbook read through the decrypting stream with its key made at once: no spin, no integrity pass.</summary>
	/// <returns>The total length of the strings.</returns>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up.</exception>
	[Benchmark]
	[BenchmarkCategory("Read")]
	public long Agile_DecryptingRead() => Agile.DecryptingRead();

	/// <summary>The standard workbook with its password, every field as a string: the spin and the read; standard encryption has no integrity check.</summary>
	/// <returns>The total length of the strings.</returns>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up.</exception>
	[Benchmark]
	[BenchmarkCategory("Read")]
	public long Standard_Read()
	{
		using var reader = ExcelReader.Create(new MemoryStream(Standard.Bytes, false), WithPassword);

		return EncryptedWorkbook.Strings(reader);
	}

	/// <summary>The standard workbook read through the decrypting stream with its key made at once: no spin.</summary>
	/// <returns>The total length of the strings.</returns>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up.</exception>
	[Benchmark]
	[BenchmarkCategory("Read")]
	public long Standard_DecryptingRead() => Standard.DecryptingRead();

	/// <summary>The agile workbook's password tried: its spin of 100,000 SHA-512s, the verifier and the secret key.</summary>
	/// <returns>1.</returns>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up, or the password doesn't open the workbook.</exception>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Spin")]
	public int Agile_Spin() => Agile.Spin();

	/// <summary>The standard workbook's password tried: its spin of 50,000 SHA-1s, the key and the verifier.</summary>
	/// <returns>1.</returns>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up, or the password doesn't open the workbook.</exception>
	[Benchmark]
	[BenchmarkCategory("Spin")]
	public int Standard_Spin() => Standard.Spin();

	/// <summary>The agile workbook's integrity pass: the HMAC-SHA512 over its whole <c>EncryptedPackage</c> stream.</summary>
	/// <returns>The stream's length.</returns>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up.</exception>
	/// <exception cref="InvalidDataException">The package fails its integrity check.</exception>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Integrity")]
	public long Agile_Integrity() => Agile.Integrity();

	/// <summary>The agile workbook opened without a password: one spin, Excel's default, and then <see cref="ExcelPasswordException"/>.</summary>
	/// <returns>1: the exception says, rightly, that no password was given.</returns>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up, the workbook opened, or the exception says otherwise.</exception>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("FailedOpen")]
	public int Agile_NoPassword() => FailedOpen(null, false);

	/// <summary>
	/// The agile workbook opened with a wrong password: two spins, the password given and then Excel's default, and then
	/// <see cref="ExcelPasswordException"/>.
	/// </summary>
	/// <returns>1: the exception says, rightly, that a password was given.</returns>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up, the workbook opened, or the exception says otherwise.</exception>
	[Benchmark]
	[BenchmarkCategory("FailedOpen")]
	public int Agile_WrongPassword() => FailedOpen(WithWrongPassword, true);

	/// <summary>Gets the agile workbook, once set up.</summary>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up.</exception>
	private EncryptedWorkbook Agile => agile ?? throw new InvalidOperationException("The benchmark isn't set up.");

	/// <summary>Gets the standard workbook, once set up.</summary>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up.</exception>
	private EncryptedWorkbook Standard => standard ?? throw new InvalidOperationException("The benchmark isn't set up.");

	/// <summary>Opens the agile workbook with options whose password doesn't open it, and checks the exception.</summary>
	/// <param name="options">The options: a wrong password, or <see langword="null"/> for none.</param>
	/// <param name="given">Whether the exception should say a password was given.</param>
	/// <returns>1, so that both failed opens return the same.</returns>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up, the workbook opened, or the exception says otherwise.</exception>
	private int FailedOpen(ExcelReaderOptions? options, bool given)
	{
		try
		{
			using var workbook = ExcelWorkbook.Open(new MemoryStream(Agile.Bytes, false), options);
		}
		catch (ExcelPasswordException e) when (e.PasswordGiven == given)
		{
			return 1;
		}
		catch (ExcelPasswordException e)
		{
			throw new InvalidOperationException($"The failed open's exception says a password was {(e.PasswordGiven ? "" : "not ")}given.", e);
		}

		throw new InvalidOperationException("The agile workbook opened without its password.");
	}
}


/// <summary>
/// What a compound file's layout costs an encrypted workbook's read (Phase 10's step 19): the orders at 100,000 rows
/// (11.3 MB) under Apache POI's agile encryption (AES-128, SHA-1, a spin of 100,000), in POI's layout, the package in
/// about 175 extents (a FAT sector every 128 sectors), against the same in one extent (the FAT first).
/// </summary>
/// <remarks>
/// Each category's baseline is the one extent: Read, the workbook read with its password, every field as a string; Integrity,
/// the HMAC over the package alone; DecryptingRead, the read through the decrypting stream alone, with no spin and no
/// integrity pass. The setup prints each package's extents, and refuses files whose layouts aren't what they are named.
/// </remarks>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class ExcelEncryptedLayoutRead
{
	/// <summary>The fewest extents POI's layout of 11.3 MB has: a FAT sector every 128 of 512 bytes makes about 175.</summary>
	private const int PoiLeastExtents = 150;

	/// <summary>The options of a read with the password.</summary>
	private static readonly ExcelReaderOptions WithPassword = new() { Password = ExcelEncryptedData.Password };

	/// <summary>The workbook in one extent.</summary>
	private EncryptedWorkbook? oneExtent;

	/// <summary>The workbook in POI's layout.</summary>
	private EncryptedWorkbook? poiLayout;

	/// <summary>Reads the workbooks from the cache, takes them apart, and checks their packages' extents.</summary>
	/// <exception cref="InvalidOperationException">A package's extents aren't its layout's.</exception>
	[GlobalSetup]
	public void Setup()
	{
		BenchWorkbooks.Ensure();
		oneExtent = new EncryptedWorkbook(File.ReadAllBytes(ExcelEncryptedData.OneExtentPath()), ExcelEncryptedData.OneExtent);
		poiLayout = new EncryptedWorkbook(File.ReadAllBytes(ExcelEncryptedData.PoiLayoutPath()), TestEncryptor.Poi);
		Console.WriteLine($"// EncryptedPackage: {OneExtent.ExtentCount} extent(s) in one-extent layout, {PoiLayout.ExtentCount} in POI's layout");
		if (OneExtent.ExtentCount != 1 || PoiLayout.ExtentCount < PoiLeastExtents)
		{
			throw new InvalidOperationException(
				$"The layouts aren't what they are named: {OneExtent.ExtentCount} extent(s) where 1 was meant, and {PoiLayout.ExtentCount} where at least {PoiLeastExtents} were.");
		}
	}

	/// <summary>Disposes the workbooks' parts held for the integrity pass.</summary>
	[GlobalCleanup]
	public void Cleanup()
	{
		oneExtent?.Dispose();
		poiLayout?.Dispose();
	}

	/// <summary>The one-extent workbook with its password, every field as a string.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Read")]
	public long OneExtent_Read() => Read(OneExtent);

	/// <summary>POI's layout with its password, every field as a string.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark]
	[BenchmarkCategory("Read")]
	public long PoiLayout_Read() => Read(PoiLayout);

	/// <summary>The one-extent workbook's integrity pass.</summary>
	/// <returns>The package stream's length.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Integrity")]
	public long OneExtent_Integrity() => OneExtent.Integrity();

	/// <summary>POI's layout's integrity pass.</summary>
	/// <returns>The package stream's length.</returns>
	[Benchmark]
	[BenchmarkCategory("Integrity")]
	public long PoiLayout_Integrity() => PoiLayout.Integrity();

	/// <summary>The one-extent workbook read through the decrypting stream, with no spin and no integrity pass.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("DecryptingRead")]
	public long OneExtent_DecryptingRead() => OneExtent.DecryptingRead();

	/// <summary>POI's layout read through the decrypting stream, with no spin and no integrity pass.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark]
	[BenchmarkCategory("DecryptingRead")]
	public long PoiLayout_DecryptingRead() => PoiLayout.DecryptingRead();

	/// <summary>Gets the one-extent workbook, once set up.</summary>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up.</exception>
	private EncryptedWorkbook OneExtent => oneExtent ?? throw new InvalidOperationException("The benchmark isn't set up.");

	/// <summary>Gets POI's layout, once set up.</summary>
	/// <exception cref="InvalidOperationException">The benchmark isn't set up.</exception>
	private EncryptedWorkbook PoiLayout => poiLayout ?? throw new InvalidOperationException("The benchmark isn't set up.");

	/// <summary>Reads an encrypted workbook with its password, every field as a string.</summary>
	/// <param name="workbook">The workbook.</param>
	/// <returns>The total length of the strings.</returns>
	private static long Read(EncryptedWorkbook workbook)
	{
		using var reader = ExcelReader.Create(new MemoryStream(workbook.Bytes, false), WithPassword);

		return EncryptedWorkbook.Strings(reader);
	}
}

/// <summary>
/// An encrypted <c>.xls</c> against its plain twin (Phase 10's step 19): each pair of <see cref="ExcelEncryptedData.XlsPairs"/>
/// opened and its first sheet read, every field as a string. The corpus's own files, which their producers saved both ways:
/// <c>Excel</c>, the design's RC4 CryptoAPI file (Excel 365, 128-bit keys, 68 KB), and <c>LibreOffice</c>, binary RC4
/// (24 KB); and the <c>.xls</c> copy of the benchmarks' orders (65,535 records, lane X's half of step 19) encrypted by the
/// tests' encryptor, <c>Orders</c> with Excel's RC4 CryptoAPI and <c>OrdersLibreOffice</c> with binary RC4. Their twins'
/// records are the encrypted files' records, body for body, but for the <c>FilePass</c> and the offsets it moves (the
/// corpus's twin relation, and the encryptor's), so the difference is the password's check (a few hashes, no spin) and the
/// records' decryption.
/// </summary>
/// <remarks>
/// The corpus's files are small, so each of their reads is mostly the open's fixed work: their ratios are small files'
/// opens, and <see cref="ExcelXlsDecrypt"/> gives the decryption's rate over 16 MiB. The orders' pairs are the design's
/// "RC4 CryptoAPI <c>.xls</c> against its plain twin" at the benchmarks' scale, the read's decryption beside its other work.
/// </remarks>
[MemoryDiagnoser]
[FixedInvocations("Pair=Orders", "Pair=OrdersLibreOffice")]
public class ExcelEncryptedXlsRead
{
	/// <summary>The options of a read with the password.</summary>
	private static readonly ExcelReaderOptions WithPassword = new() { Password = ExcelEncryptedData.Password };

	/// <summary>The plain twin.</summary>
	private byte[] plain = [];

	/// <summary>The encrypted file.</summary>
	private byte[] encrypted = [];

	/// <summary>Gets the pairs' names: the values of <see cref="Pair"/>.</summary>
	public static IEnumerable<string> PairNames => ExcelEncryptedData.XlsPairs.Select(pair => pair.Name);

	/// <summary>Gets or sets the pair, by its name.</summary>
	[ParamsSource(nameof(PairNames))]
	public string Pair { get; set; } = "Excel";

	/// <summary>Reads the pair's files: from the output folder, or the cache.</summary>
	/// <exception cref="InvalidOperationException">No pair has the name.</exception>
	[GlobalSetup]
	public void Setup()
	{
		var pair = ExcelEncryptedData.XlsPairs.FirstOrDefault(p => p.Name == Pair)
			?? throw new InvalidOperationException($"No .xls pair is named {Pair}.");
		plain = File.ReadAllBytes(pair.PlainPath());
		encrypted = File.ReadAllBytes(pair.EncryptedPath());
	}

	/// <summary>The plain twin, every field of its first sheet as a string.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark(Baseline = true)]
	public long Plain_Read()
	{
		using var reader = ExcelReader.Create(new MemoryStream(plain, false));

		return EncryptedWorkbook.Strings(reader);
	}

	/// <summary>The encrypted file with its password, every field of its first sheet as a string.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark]
	public long Encrypted_Read()
	{
		using var reader = ExcelReader.Create(new MemoryStream(encrypted, false), WithPassword);

		return EncryptedWorkbook.Strings(reader);
	}
}

/// <summary>
/// An encrypted package's open, taken apart through CsvHelper.Excel's internals (its <c>InternalsVisibleTo</c> names the
/// benchmarks): the encryption read from <c>EncryptionInfo</c>, as the open reads it; the password tried; the integrity
/// pass alone, over a package stream held open; and the read through the decrypting stream, with a key made from the
/// secret key the tests' encryptor reads back (<see cref="TestEncryptor.Recover"/>), as the open makes it once the password
/// verifies.
/// </summary>
internal sealed class EncryptedWorkbook : IDisposable
{
	/// <summary>The default limits, the reads' own.</summary>
	private static readonly PartLimits Limits = ExcelReaderOptions.Default.Limits;

	/// <summary>The encryption, read from <c>EncryptionInfo</c>.</summary>
	private readonly PackageEncryption encryption;

	/// <summary>The secret key, or standard encryption's key.</summary>
	private readonly byte[] secretKey;

	/// <summary>Agile encryption's <c>keyData</c> salt, of the segments' IVs; <see langword="null"/> for standard encryption.</summary>
	private readonly byte[]? keySalt;

	/// <summary>Agile encryption's <c>keyData</c> hash, of the segments' IVs.</summary>
	private readonly HashAlgorithmName keyHash;

	/// <summary>The compound file held open for the integrity pass.</summary>
	private readonly CompoundFile file;

	/// <summary>The <c>EncryptedPackage</c> stream held open for the integrity pass.</summary>
	private readonly CompoundStream package;

	/// <summary>The package's key held for the integrity pass.</summary>
	private readonly PackageKey key;

	/// <summary>Takes an encrypted workbook apart.</summary>
	/// <param name="bytes">The workbook's bytes: a compound file of an encrypted package.</param>
	/// <param name="encryptor">The encryptor that made it, for <c>keyData</c>'s hash.</param>
	/// <exception cref="InvalidOperationException">The encryptor's hash isn't one agile encryption has, or the file has no encrypted package's streams.</exception>
	public EncryptedWorkbook(byte[] bytes, TestEncryptor encryptor)
	{
		Bytes = bytes;
		if (!PasswordHash.TryGetAlgorithm(encryptor.HashAlgorithm, out keyHash))
		{
			throw new InvalidOperationException($"The encryptor's hash {encryptor.HashAlgorithm} isn't one of agile encryption's.");
		}

		file = ExcelEncryptedData.OpenCompound(bytes);
		var info = ExcelEncryptedData.ReadCompoundStream(file, EncryptedPackage.InfoName);
		var material = TestEncryptor.Recover(info, ExcelEncryptedData.ReadCompoundStream(file, EncryptedPackage.PackageName), ExcelEncryptedData.Password);
		encryption = EncryptedPackage.Parse(info, Limits);
		secretKey = material.SecretKey ?? throw new InvalidOperationException("The encryptor read back no secret key.");
		keySalt = material.KeySalt;
		package = ExcelEncryptedData.OpenCompoundStream(file, EncryptedPackage.PackageName);
		key = NewKey();
	}

	/// <summary>Gets the workbook's bytes.</summary>
	public byte[] Bytes { get; }

	/// <summary>Gets the extents of the <c>EncryptedPackage</c> stream in the file: its runs of consecutive sectors.</summary>
	public int ExtentCount => package.ExtentCount;

	/// <summary>Reads every record after the header, every field as a string.</summary>
	/// <param name="reader">The reader.</param>
	/// <returns>The total length of the strings.</returns>
	public static long Strings(CsvReader reader)
	{
		var total = 0L;
		while (reader.Read())
		{
			for (var i = 0; i < reader.FieldCount; i++)
			{
				total += reader.GetString(i).Length;
			}
		}

		return total;
	}

	/// <summary>Tries the password, as the open does first: the spin, the verifier and the secret key; then disposes the key.</summary>
	/// <returns>1.</returns>
	/// <exception cref="InvalidOperationException">The password doesn't open the workbook.</exception>
	public int Spin()
	{
		using var unlocked = encryption.TryUnlock(ExcelEncryptedData.Password, CancellationToken.None)
			?? throw new InvalidOperationException("The password doesn't open the workbook.");

		return 1;
	}

	/// <summary>The integrity pass, as the open makes it after the spin: agile's HMAC over the whole package; nothing for standard encryption.</summary>
	/// <returns>The package stream's length.</returns>
	/// <exception cref="InvalidDataException">The package fails its integrity check.</exception>
	public long Integrity()
	{
		encryption.CheckIntegrityAsync(key, package, false, CancellationToken.None).GetAwaiter().GetResult();

		return package.Length;
	}

	/// <summary>
	/// Opens the compound file and reads the workbook through the decrypting stream, every field as a string, with a key
	/// made from the secret key: what the open does after the spin and the integrity pass, and the read after it.
	/// </summary>
	/// <returns>The total length of the strings.</returns>
	/// <exception cref="InvalidDataException">The package is cut short, can't be decrypted, or isn't a workbook once decrypted.</exception>
	public long DecryptingRead()
	{
		var compound = ExcelEncryptedData.OpenCompound(Bytes);
		try
		{
			var stream = ExcelEncryptedData.OpenCompoundStream(compound, EncryptedPackage.PackageName);
			var decrypting = new DecryptingStream(stream, NewKey(), ReadSize(stream));
			using var reader = ExcelReader.Create(decrypting);

			return Strings(reader);
		}
		finally
		{
			compound.Dispose();
		}
	}

	/// <summary>Disposes the key, the package stream and the compound file held for the integrity pass.</summary>
	public void Dispose()
	{
		key.Dispose();
		package.Dispose();
		file.Dispose();
	}

	/// <summary>Reads a package's size, its first 8 bytes, checked against its ciphertext as the open checks it.</summary>
	/// <param name="stream">The <c>EncryptedPackage</c> stream, at its start.</param>
	/// <returns>The plaintext's size.</returns>
	/// <exception cref="EndOfStreamException">The stream has fewer than 8 bytes.</exception>
	/// <exception cref="InvalidDataException">The ciphertext is shorter than the size says.</exception>
	private long ReadSize(Stream stream)
	{
		Span<byte> header = stackalloc byte[8];
		stream.ReadExactly(header);

		return DecryptingStream.CheckSize(BinaryPrimitives.ReadUInt64LittleEndian(header), stream.Length - header.Length, encryption.IsAgile);
	}

	/// <summary>Makes the package's key from the secret key, as the open makes it once the password verifies.</summary>
	/// <returns>The key: AES with the secret key, and for agile encryption <c>keyData</c>'s hash and salt for the IVs.</returns>
	/// <exception cref="InvalidOperationException">The encryption is agile, and the encryptor read back no <c>keyData</c> salt.</exception>
	private PackageKey NewKey()
	{
		var cipher = new BlockCipher(secretKey);
		if (!encryption.IsAgile)
		{
			return new PackageKey(cipher);
		}

		return new PackageKey(cipher, new PasswordHash(keyHash), keySalt ?? throw new InvalidOperationException("The encryptor read back no keyData salt."));
	}
}
