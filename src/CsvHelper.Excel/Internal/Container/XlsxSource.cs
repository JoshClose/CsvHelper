using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The source of an <c>.xlsx</c> workbook (or an <c>.xlsm</c>, <c>.xltx</c>, <c>.xltm</c> or <c>.xlam</c>): its package
/// and workbook part, and the package layer's loaders over them, which read as they always have.
/// </summary>
internal sealed class XlsxSource : WorkbookSource
{
	private readonly PackageArchive archive;
	private readonly WorkbookPart part;

	/// <summary>Creates the source.</summary>
	/// <param name="archive">The package, which the source owns.</param>
	/// <param name="part">The workbook part.</param>
	private XlsxSource(PackageArchive archive, WorkbookPart part)
		: base(ExcelFileFormat.Xlsx, part.Sheets, part.DefinedNames, part.Date1904)
	{
		this.archive = archive;
		this.part = part;
	}

	/// <inheritdoc/>
	public override bool IsDisposed => archive.IsDisposed;

	/// <summary>Loads the workbook part of a package whose main part is an <c>.xlsx</c>'s, and makes the source over it.</summary>
	/// <param name="archive">The package, which the source owns once it is made; the caller disposes it when this fails.</param>
	/// <param name="main">The package's main part (<see cref="WorkbookPart.FindMainAsync"/>), an <c>.xlsx</c>'s.</param>
	/// <param name="limits">The workbook's limits.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the source.</returns>
	/// <exception cref="System.IO.InvalidDataException">The workbook part is missing, or a part can't be read or passes a limit.</exception>
	public static async ValueTask<XlsxSource> LoadAsync(PackageArchive archive, MainPart main, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var part = await WorkbookPart.LoadAsync(archive, main, limits, async, cancellationToken).ConfigureAwait(false);

		return new XlsxSource(archive, part);
	}

	/// <inheritdoc/>
	public override void LeaveInputOpen() => archive.LeaveInputOpen();

	/// <inheritdoc/>
	public override ValueTask<StyleTable> LoadStylesAsync(PartLimits limits, bool async, CancellationToken cancellationToken) =>
		StyleTable.LoadAsync(archive, part.StylesPart, limits, async, cancellationToken);

	/// <inheritdoc/>
	public override ValueTask<SharedStrings> LoadSharedStringsAsync(PartLimits limits, bool async, CancellationToken cancellationToken) =>
		SharedStrings.LoadAsync(archive, part.SharedStringsPart, limits, async, cancellationToken);

	/// <inheritdoc/>
	public override ValueTask<MergedCells?> LoadMergedCellsAsync(WorkbookSheet sheet, PartLimits limits, bool rawSkips, bool async, CancellationToken cancellationToken) =>
		MergedCells.LoadAsync(archive, sheet.PartName!, sheet.Name, limits, async, cancellationToken, rawSkips);

	/// <inheritdoc/>
	public override ValueTask<ExcelRange?> ReadDimensionAsync(WorkbookSheet sheet, PartLimits limits, bool async, CancellationToken cancellationToken) =>
		SheetDimension.ReadAsync(archive, sheet.PartName!, limits, async, cancellationToken);

	/// <inheritdoc/>
	/// <remarks>The scanner reads the sheet's part through an <see cref="XmlScanner"/> whose window is bounded by the reader's <see cref="PartLimits.MaxPartSize"/>.</remarks>
	public override async ValueTask<ISheetScanner> OpenScannerAsync(WorkbookSheet sheet, SheetScanOptions options, bool async, CancellationToken cancellationToken)
	{
		var partName = sheet.PartName!;
		var limits = options.Limits;
		var stream = await archive.OpenPartAsync(partName, false, limits, async, cancellationToken).ConfigureAwait(false);
		try
		{
			var xml = new XmlScanner(new XmlWindow(stream, partName, limits.MaxPartSize)) { RawSkips = options.RawSkips };

			return new SheetScanner(
				xml, sheet.Name, options.Strings, options.Styles, options.SkipEmptyRows, stream, Date1904, options.ErrorCells, options.Formulas, options.Layout,
				options.SkipHiddenRows, options.SkipHiddenColumns, options.MergedCells, options.Formatter, options.FastCells);
		}
		catch
		{
			stream.Dispose();

			throw;
		}
	}

	/// <inheritdoc/>
	public override void Dispose() => archive.Dispose();

	/// <inheritdoc/>
	public override ValueTask DisposeAsync() => archive.DisposeAsync();
}
