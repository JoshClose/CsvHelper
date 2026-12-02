using System;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The source of an <c>.xlsb</c> workbook (Excel's binary workbook, BIFF12): its package, as an <c>.xlsx</c>'s, with the
/// binary loaders of its workbook part and tables (<see cref="XlsbWorkbook"/>, <see cref="XlsbTables"/>), styles
/// (<see cref="XlsbStyles"/>) and shared strings (<see cref="XlsbStrings"/>), and of its worksheets: their scanner
/// (<see cref="XlsbSheetScanner"/>), merged ranges (<see cref="XlsbMergedCells"/>) and stated dimension
/// (<see cref="XlsbDimension"/>). The open's dispatch
/// (<see cref="WorkbookSource.OpenPackageAsync(PackageArchive, ExcelReaderOptions, bool, CancellationToken)"/>) opens it for
/// a package whose main part is an <c>.xlsb</c>'s (Phase 10's step 11).
/// </summary>
/// <remarks>
/// <para>
/// Formulas read as text (<see cref="ExcelFormulas.FormulaText"/>) through the formula decompiler (Phase 10's step 15b):
/// each scanner of a reader that asks for them renders its cells' formulas (<see cref="XlsbSheetScanner"/>) through the
/// workbook's formula context, made once at the open (<see cref="XlsbWorkbook.Formulas"/>), at the sheet's index among the
/// workbook part's sheets, its groups held within the reader's <see cref="PartLimits.MaxPartSize"/>.
/// </para>
/// <para>
/// Its sheets read serially under <c>CsvReader.ParallelEnumerate</c> (recommendation 37, decision 42): only an
/// <c>.xlsx</c>'s scanner reads in segments.
/// </para>
/// </remarks>
internal sealed class XlsbSource : WorkbookSource
{
	private readonly PackageArchive archive;
	// The size the parts' records' windows start at: a test's knob, so that small parts refill.
	private readonly int windowSize;

	/// <summary>Creates the source.</summary>
	/// <param name="archive">The package, which the source owns.</param>
	/// <param name="workbook">The workbook part.</param>
	/// <param name="windowSize">The size the parts' records' windows start at.</param>
	private XlsbSource(PackageArchive archive, XlsbWorkbook workbook, int windowSize)
		: base(ExcelFileFormat.Xlsb, workbook.Sheets, workbook.DefinedNames, workbook.Date1904)
	{
		this.archive = archive;
		this.windowSize = windowSize;
		Workbook = workbook;
	}

	/// <summary>The workbook part: its sheets and names, and every name and extern sheet it stores, for the decompiler.</summary>
	public XlsbWorkbook Workbook { get; }

	/// <inheritdoc/>
	public override bool IsDisposed => archive.IsDisposed;

	/// <summary>
	/// Loads the workbook part of a package whose main part is an <c>.xlsb</c>'s, and its worksheets' tables, and makes the
	/// source over them.
	/// </summary>
	/// <param name="archive">The package, which the source owns once it is made; the caller disposes it when this fails.</param>
	/// <param name="main">The package's main part (<see cref="WorkbookPart.FindMainAsync"/>), an <c>.xlsb</c>'s.</param>
	/// <param name="options">The open's options: its limits.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <param name="windowSize">
	/// The size every part's records' window starts at (<see cref="Biff12Records"/>): its default but for tests, which make it
	/// small so that Excel's small parts refill, compact and grow as large ones do.
	/// </param>
	/// <returns>A task whose result is the source.</returns>
	/// <exception cref="System.IO.InvalidDataException">The workbook part is missing or damaged, or a part can't be read or passes a limit.</exception>
	public static async ValueTask<XlsbSource> LoadAsync(
		PackageArchive archive, MainPart main, ExcelReaderOptions options, bool async, CancellationToken cancellationToken, int windowSize = Biff12Records.DefaultSize)
	{
		var workbook = await XlsbWorkbook.LoadAsync(archive, main, options.Limits, async, cancellationToken, windowSize).ConfigureAwait(false);

		return new XlsbSource(archive, workbook, windowSize);
	}

	/// <inheritdoc/>
	public override void LeaveInputOpen() => archive.LeaveInputOpen();

	/// <inheritdoc/>
	public override ValueTask<StyleTable> LoadStylesAsync(PartLimits limits, bool async, CancellationToken cancellationToken) =>
		XlsbStyles.LoadAsync(archive, Workbook.StylesPart, limits, async, cancellationToken, windowSize);

	/// <inheritdoc/>
	public override ValueTask<SharedStrings> LoadSharedStringsAsync(PartLimits limits, bool async, CancellationToken cancellationToken) =>
		XlsbStrings.LoadAsync(archive, Workbook.SharedStringsPart, limits, async, cancellationToken, windowSize);

	/// <inheritdoc/>
	/// <remarks>
	/// A pre-pass over the part's record headers to its merged ranges, after its rows (<see cref="XlsbMergedCells"/>); raw
	/// skips are an <c>.xlsx</c>'s, and don't apply.
	/// </remarks>
	public override ValueTask<MergedCells?> LoadMergedCellsAsync(WorkbookSheet sheet, PartLimits limits, bool rawSkips, bool async, CancellationToken cancellationToken) =>
		XlsbMergedCells.LoadAsync(archive, sheet.PartName!, sheet.Name, limits, async, cancellationToken, windowSize);

	/// <inheritdoc/>
	public override ValueTask<ExcelRange?> ReadDimensionAsync(WorkbookSheet sheet, PartLimits limits, bool async, CancellationToken cancellationToken) =>
		XlsbDimension.ReadAsync(archive, sheet.PartName!, limits, async, cancellationToken, windowSize);

	/// <inheritdoc/>
	/// <remarks>
	/// The scanner reads the sheet's part through a <see cref="Biff12Records"/> window bounded by the reader's
	/// <see cref="PartLimits.MaxPartSize"/>, and its formulas as text, when the reader asks, through the workbook's formula
	/// context (<see cref="XlsbWorkbook.Formulas"/>); the switches of an <c>.xlsx</c>'s scanner
	/// (<see cref="SheetScanOptions.RawSkips"/>, <see cref="SheetScanOptions.FastCells"/>) don't apply.
	/// </remarks>
	public override async ValueTask<ISheetScanner> OpenScannerAsync(WorkbookSheet sheet, SheetScanOptions options, bool async, CancellationToken cancellationToken)
	{
		var partName = sheet.PartName!;
		var limits = options.Limits;
		var stream = await archive.OpenPartAsync(partName, false, limits, async, cancellationToken).ConfigureAwait(false);
		try
		{
			var records = new Biff12Records(stream, partName, limits.MaxPartSize, windowSize);

			var formulas = options.Formulas == ExcelFormulas.FormulaText ? new SheetFormulas(Workbook.Formulas, Workbook.PartIndexOf(sheet), limits.MaxPartSize) : null;

			return new XlsbSheetScanner(
				records, sheet.Name, options.Strings, options.Styles, options.SkipEmptyRows, records.Budget, options.ErrorCells, options.Layout, options.SkipHiddenRows,
				options.SkipHiddenColumns, options.MergedCells, options.Formatter, formulas);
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
