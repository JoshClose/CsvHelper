using CsvHelper.Excel;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Encryptor;

namespace CsvHelper.Benchmarks;

/// <summary>
/// The password-protected workbooks the encryption benchmarks read (Phase 10's step 19): the benchmarks' own plain
/// workbooks, encrypted by the tests' encryptor (<see cref="TestEncryptor"/>, on the BCL's cryptography, with seeded
/// randomness), and cached as the plain ones are; and the pairs of an encrypted <c>.xls</c> and its plain twin
/// (<see cref="XlsPairs"/>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Agile and standard encryption</b> of the package assets (a million rows, shared strings, 53.4 MB): Excel's agile
/// encryption (<see cref="TestEncryptor.Excel"/>: AES-256, SHA-512, a spin of 100,000, Excel's layout) and LibreOffice's
/// standard encryption (<see cref="TestEncryptor.LibreOffice"/>: AES-128, SHA-1's spin of 50,000). Each one's plaintext is
/// the plain workbook's bytes, so a read of it reads what the plain read reads.
/// </para>
/// <para>
/// <b>Two layouts of one encryption</b>, of the orders at 100,000 rows (11.3 MB): Apache POI's agile encryption
/// (<see cref="TestEncryptor.Poi"/>: AES-128, SHA-1, a spin of 100,000) in POI's compound file, a FAT sector every 128
/// sectors, so that the package lies in about 175 extents, as POI's 11.3 MB file did (Phase 10's corpus notes); and the
/// same encryption with the FAT first, so that the package is one extent.
/// </para>
/// <para>
/// <b>The cache.</b> The encrypted files are keyed as the plain ones are (<see cref="ExcelDataGenerator.Key"/>), whose hash
/// covers this file, <c>TestEncryptor.cs</c> and <c>TestCompoundFile.cs</c> (the project's embedded generator sources), so
/// that a change to the encryptor or the compound file writes them again.
/// </para>
/// </remarks>
public static class ExcelEncryptedData
{
	/// <summary>The password of every encrypted workbook here: the corpus's (<c>Encrypted.Password</c>).</summary>
	public const string Password = "secret";

	/// <summary>The orders the two layouts encrypt: 100,000 rows, a workbook of 11.3 MB, as large as POI's 11.3 MB file.</summary>
	public const int LayoutOrderRows = 100_000;

	/// <summary>The folder of the corpus's files in the output folder.</summary>
	private const string CorpusFolder = "Corpus";

	/// <summary>The stream of an <c>.xls</c>'s workbook, BIFF8's.</summary>
	private const string WorkbookStream = "Workbook";

	/// <summary>The default limits, the reads' own.</summary>
	private static readonly PartLimits Limits = ExcelReaderOptions.Default.Limits;

	/// <summary>Gets the encryptor of the one-extent layout: POI's encryption in a compound file whose FAT comes first.</summary>
	internal static TestEncryptor OneExtent { get; } = TestEncryptor.Poi with
	{
		Container = () => new TestCompoundFile { MinorVersion = 0x3B, DirectoryFirst = true },
	};

	/// <summary>
	/// Gets the pairs <see cref="ExcelEncryptedXlsRead"/> reads, each by its name: the plain <c>.xls</c>'s path and the
	/// encrypted one's, each written into the cache, if it is a cached file, when its path is asked for.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The corpus's own pairs, which their producers saved both ways: Excel 365's RC4 CryptoAPI with 128-bit keys (68 KB) and
	/// LibreOffice's binary RC4 (24 KB). Their reads are mostly the open's fixed work.
	/// </para>
	/// <para>
	/// The design's "RC4 CryptoAPI <c>.xls</c> against its plain twin" at the benchmarks' scale: the <c>.xls</c> copy of the
	/// orders (<see cref="ExcelBinaryData.OrdersXlsPath"/>, 65,535 records, a <c>Workbook</c> stream of about 16 MB) against
	/// itself encrypted by <see cref="EncryptedXlsPath"/> with <see cref="TestEncryptor.ExcelXls"/> (<c>Orders</c>: RC4
	/// CryptoAPI, 128-bit keys, Excel's) and with <see cref="TestEncryptor.LibreOfficeXls"/> (<c>OrdersLibreOffice</c>: binary
	/// RC4), each cached under the key.
	/// </para>
	/// </remarks>
	internal static IReadOnlyList<XlsPairSource> XlsPairs { get; } =
	[
		new("Excel", () => CorpusPath("excel/basic.xls"), () => CorpusPath("encrypted/excel.xls")),
		new("LibreOffice", () => CorpusPath("libreoffice/typed.xls"), () => CorpusPath("encrypted/libreoffice.xls")),
		new("Orders", ExcelBinaryData.OrdersXlsPath, () => EncryptedXlsPath("orders-65535-cryptoapi-", TestEncryptor.ExcelXls, ExcelBinaryData.OrdersXlsPath)),
		new("OrdersLibreOffice", ExcelBinaryData.OrdersXlsPath, () => EncryptedXlsPath("orders-65535-rc4-", TestEncryptor.LibreOfficeXls, ExcelBinaryData.OrdersXlsPath)),
	];

	/// <summary>Writes every encrypted workbook the benchmarks read that the cache doesn't hold under this build's key.</summary>
	public static void Ensure()
	{
		AgilePath();
		StandardPath();
		PoiLayoutPath();
		OneExtentPath();
		foreach (var pair in XlsPairs)
		{
			pair.PlainPath();
			pair.EncryptedPath();
		}
	}

	/// <summary>Returns the path of the package assets' workbook under Excel's agile encryption, written into the cache if missing.</summary>
	/// <returns>The cached workbook's path.</returns>
	public static string AgilePath() => Encrypted("packageassets-1000000-shared-agile-", TestEncryptor.Excel, PackageAssets);

	/// <summary>Returns the path of the package assets' workbook under LibreOffice's standard encryption, written into the cache if missing.</summary>
	/// <returns>The cached workbook's path.</returns>
	public static string StandardPath() => Encrypted("packageassets-1000000-shared-standard-", TestEncryptor.LibreOffice, PackageAssets);

	/// <summary>Returns the path of the orders' workbook under POI's encryption and layout, written into the cache if missing.</summary>
	/// <returns>The cached workbook's path.</returns>
	public static string PoiLayoutPath() => Encrypted($"orders-{LayoutOrderRows}-poi-", TestEncryptor.Poi, LayoutOrders);

	/// <summary>Returns the path of the orders' workbook under POI's encryption in one extent, written into the cache if missing.</summary>
	/// <returns>The cached workbook's path.</returns>
	public static string OneExtentPath() => Encrypted($"orders-{LayoutOrderRows}-poi-oneextent-", OneExtent, LayoutOrders);

	/// <summary>Returns the path of a file of the tests' corpus, copied into the output folder by the project.</summary>
	/// <param name="name">The file's path under the corpus's <c>Files</c> folder, such as <c>encrypted/excel.xls</c>.</param>
	/// <returns>Its path in the output folder.</returns>
	public static string CorpusPath(string name) => Path.Combine(AppContext.BaseDirectory, CorpusFolder, name);

	/// <summary>
	/// Returns the path of a plain <c>.xls</c> encrypted with <see cref="Password"/>, written into the cache if missing
	/// (<see cref="EncryptedXls"/>).
	/// </summary>
	/// <param name="prefix">The start of the cached file's name: the data, the row count and the encryption.</param>
	/// <param name="encryptor">An <c>.xls</c>'s encryptor: <see cref="TestEncryptor.ExcelXls"/> or <see cref="TestEncryptor.LibreOfficeXls"/>, say.</param>
	/// <param name="plainPath">The plain <c>.xls</c>'s path, asked for only when the encrypted one is written.</param>
	/// <returns>The cached workbook's path.</returns>
	internal static string EncryptedXlsPath(string prefix, TestEncryptor encryptor, Func<string> plainPath) =>
		ExcelDataGenerator.CachedPath(
			prefix,
			stream =>
			{
				var bytes = EncryptedXls(File.ReadAllBytes(plainPath()), encryptor);
				stream.Write(bytes, 0, bytes.Length);
			},
			".xls");

	/// <summary>
	/// A plain <c>.xls</c>'s <c>Workbook</c> stream encrypted with <see cref="Password"/>, in a compound file of its own
	/// (<see cref="TestEncryptor.EncryptXls"/>): the other streams, such as the property sets, are left out, since a read
	/// reads the <c>Workbook</c> stream alone.
	/// </summary>
	/// <param name="plainXls">The plain <c>.xls</c>'s bytes.</param>
	/// <param name="encryptor">An <c>.xls</c>'s encryptor.</param>
	/// <returns>The encrypted file's bytes.</returns>
	/// <exception cref="InvalidOperationException">The file has no <c>Workbook</c> stream.</exception>
	internal static byte[] EncryptedXls(byte[] plainXls, TestEncryptor encryptor)
	{
		using var file = OpenCompound(plainXls);

		return encryptor.EncryptXls(ReadCompoundStream(file, WorkbookStream), Password);
	}

	/// <summary>Opens a compound file over bytes, as the open's dispatch does.</summary>
	/// <param name="bytes">The file's bytes.</param>
	/// <returns>The file, which owns its input.</returns>
	internal static CompoundFile OpenCompound(byte[] bytes)
	{
		var input = WorkbookInput.OpenAsync(new MemoryStream(bytes, false), false, Limits, false, CancellationToken.None).GetAwaiter().GetResult();

		return CompoundFile.OpenAsync(input, Limits, false, CancellationToken.None).GetAwaiter().GetResult();
	}

	/// <summary>Opens a stream of a compound file's root.</summary>
	/// <param name="file">The compound file.</param>
	/// <param name="name">The stream's name.</param>
	/// <returns>The stream, at its start.</returns>
	/// <exception cref="InvalidOperationException">The file has no such stream.</exception>
	internal static CompoundStream OpenCompoundStream(CompoundFile file, string name)
	{
		if (!file.TryFindStream(CompoundFile.RootId, name, out var id))
		{
			throw new InvalidOperationException($"The compound file has no {name} stream.");
		}

		return file.OpenStream(id);
	}

	/// <summary>Reads a stream of a compound file's root whole.</summary>
	/// <param name="file">The compound file.</param>
	/// <param name="name">The stream's name.</param>
	/// <returns>The stream's bytes.</returns>
	/// <exception cref="InvalidOperationException">The file has no such stream.</exception>
	internal static byte[] ReadCompoundStream(CompoundFile file, string name)
	{
		using var stream = OpenCompoundStream(file, name);
		using var copy = new MemoryStream();
		stream.CopyTo(copy);

		return copy.ToArray();
	}

	/// <summary>The package assets' plain workbook: a million rows, shared strings.</summary>
	/// <returns>The workbook's bytes.</returns>
	private static byte[] PackageAssets() => ExcelDataGenerator.PackageAssets(ExcelDataGenerator.PackageAssetRows, ExcelStrings.Shared);

	/// <summary>The orders' plain workbook at <see cref="LayoutOrderRows"/> rows.</summary>
	/// <returns>The workbook's bytes.</returns>
	private static byte[] LayoutOrders() => ExcelDataGenerator.Orders(LayoutOrderRows);

	/// <summary>Returns the path of a plain workbook encrypted with <see cref="Password"/>, written into the cache if missing.</summary>
	/// <param name="prefix">The start of the cached file's name: the data, the row count and the encryption.</param>
	/// <param name="encryptor">The encryptor.</param>
	/// <param name="plaintext">The plain workbook, read only when the encrypted one is written.</param>
	/// <returns>The cached workbook's path.</returns>
	private static string Encrypted(string prefix, TestEncryptor encryptor, Func<byte[]> plaintext) =>
		ExcelDataGenerator.CachedPath(prefix, stream =>
		{
			var bytes = encryptor.Encrypt(plaintext(), Password);
			stream.Write(bytes, 0, bytes.Length);
		});
}

/// <summary>A pair of an encrypted <c>.xls</c> and its plain twin, for <see cref="ExcelEncryptedXlsRead"/>.</summary>
/// <param name="Name">The pair's name: its <see cref="ExcelEncryptedXlsRead.Pair"/>.</param>
/// <param name="PlainPath">The plain twin's path, written into the cache if it is a cached file.</param>
/// <param name="EncryptedPath">The encrypted file's path, written into the cache if it is a cached file.</param>
internal sealed record XlsPairSource(string Name, Func<string> PlainPath, Func<string> EncryptedPath);
