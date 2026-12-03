using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Biff;

// The suite's half of XlsBook (see XlsBook.cs): a compound file with the property sets Excel writes, and the sources
// opened from compound files and the corpus with xUnit's checks, which the benchmarks don't link.
internal static partial class XlsBook
{
	/// <summary>A compound file of a <c>Workbook</c> stream, and the property sets Excel writes beside it.</summary>
	/// <param name="workbook">The stream.</param>
	/// <returns>The file's bytes.</returns>
	public static byte[] Compound(byte[] workbook) =>
		new TestCompoundFile().Add("Workbook", workbook).Add(Compounds.SummaryInformation, new byte[4096]).Add(Compounds.DocumentSummaryInformation, new byte[4096]).ToArray();

	/// <summary>Opens a compound file's workbook as an <c>.xls</c>'s source, unwired from the open's dispatch until step 13.</summary>
	/// <param name="file">The compound file's bytes.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="options">The open's options, or <see langword="null"/> for the defaults.</param>
	/// <param name="windowSize">The size the records' windows start at: their default, or small, so that small streams refill.</param>
	/// <param name="decryptors">Makes a decryptor for each stream's records, or <see langword="null"/>.</param>
	/// <param name="keys">What the decryptors share, which the source owns from its load (<see cref="XlsSource.LoadAsync"/>), or <see langword="null"/>.</param>
	/// <returns>The source, which owns the compound file.</returns>
	public static async Task<XlsSource> OpenAsync(
		byte[] file, bool async, ExcelReaderOptions? options = null, int windowSize = Biff8Records.DefaultSize, Func<IBiff8Decryptor>? decryptors = null,
		IDisposable? keys = null)
	{
		var settings = options ?? ExcelReaderOptions.Default;
		var compound = await Compounds.OpenAsync(file, async, settings.Limits);
		try
		{
			Assert.True(compound.TryFindStream(CompoundFile.RootId, "Workbook", out var stream));

			return await Packages.Run(async, a => XlsSource.LoadAsync(compound, stream, settings, a, CancellationToken.None, windowSize, decryptors, keys));
		}
		catch
		{
			compound.Dispose();

			throw;
		}
	}

	/// <summary>Opens a corpus file as an <c>.xls</c>'s source.</summary>
	/// <param name="file">The file, relative to the corpus folder, such as <c>excel/legacy.xls</c>.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="options">The open's options, or <see langword="null"/> for the defaults.</param>
	/// <param name="windowSize">The size the records' windows start at.</param>
	/// <returns>The source.</returns>
	public static Task<XlsSource> OpenFileAsync(string file, bool async, ExcelReaderOptions? options = null, int windowSize = Biff8Records.DefaultSize) =>
		OpenAsync(File.ReadAllBytes(Corpus.CorpusFiles.PathOf(file)), async, options, windowSize);

	/// <summary>Reads a corpus file's <c>Workbook</c> stream whole.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>The stream's bytes.</returns>
	public static async Task<byte[]> WorkbookStreamAsync(string file)
	{
		using var compound = await Compounds.OpenAsync(File.ReadAllBytes(Corpus.CorpusFiles.PathOf(file)), false);

		return await Compounds.ReadAsync(compound, "Workbook", false);
	}
}
