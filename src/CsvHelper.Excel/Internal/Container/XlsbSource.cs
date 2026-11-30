using System;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The source of an <c>.xlsb</c> workbook (Excel's binary workbook, BIFF12): its package, as an <c>.xlsx</c>'s, with the
/// binary loaders of its workbook part (<see cref="XlsbWorkbook"/>), styles (<see cref="XlsbStyles"/>) and shared strings
/// (<see cref="XlsbStrings"/>).
/// </summary>
/// <remarks>
/// <para>
/// Phase 10's step 10 builds the workbook's loaders; step 11 reads its sheets (their scanner, merged ranges and dimension)
/// and their tables, and makes the open's dispatch (<see cref="WorkbookSource.OpenPackageAsync"/>) open this source. Until
/// then an <c>.xlsb</c> opens as <see cref="NotSupportedException"/> there, and the sheets' loaders here throw it too.
/// </para>
/// <para>
/// Formulas read as text (<see cref="ExcelFormulas.FormulaText"/>) need the formula decompiler, step 15's: until then an
/// open whose options ask for them throws <see cref="NotSupportedException"/> naming the format, as soon as the format is
/// known (recommendation 36), and so does a reader whose options ask for them. The tokens and the names' and extern sheets'
/// tables are kept for it (<see cref="Workbook"/>).
/// </para>
/// </remarks>
internal sealed class XlsbSource : WorkbookSource
{
	/// <summary>The message of the <see cref="NotSupportedException"/> that formulas read as text throw until the decompiler (step 15).</summary>
	public const string FormulaTextNotRead =
		"The workbook is an Excel binary workbook (.xlsb), whose formulas CsvHelper.Excel doesn't read as text (ExcelFormulas.FormulaText) yet: " +
		"it reads their saved values (ExcelFormulas.CachedValue).";

	/// <summary>The message of the <see cref="NotSupportedException"/> that a sheet's loaders throw until step 11 reads sheets.</summary>
	public const string SheetsNotRead = "The workbook is an Excel binary workbook (.xlsb), whose sheets CsvHelper.Excel doesn't read yet.";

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
	/// Loads the workbook part of a package whose main part is an <c>.xlsb</c>'s, and makes the source over it, unless the
	/// open's options read formulas as text, which the source can't yet.
	/// </summary>
	/// <param name="archive">The package, which the source owns once it is made; the caller disposes it when this fails.</param>
	/// <param name="main">The package's main part (<see cref="WorkbookPart.FindMainAsync"/>), an <c>.xlsb</c>'s.</param>
	/// <param name="options">The open's options: its limits, and what its formulas read as.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <param name="windowSize">
	/// The size every part's records' window starts at (<see cref="Biff12Records"/>): its default but for tests, which make it
	/// small so that Excel's small parts refill, compact and grow as large ones do.
	/// </param>
	/// <returns>A task whose result is the source.</returns>
	/// <exception cref="System.IO.InvalidDataException">The workbook part is missing or damaged, or a part can't be read or passes a limit.</exception>
	/// <exception cref="NotSupportedException">The options read formulas as text.</exception>
	public static async ValueTask<XlsbSource> LoadAsync(
		PackageArchive archive, MainPart main, ExcelReaderOptions options, bool async, CancellationToken cancellationToken, int windowSize = Biff12Records.DefaultSize)
	{
		CheckFormulas(options.Formulas);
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
	/// <exception cref="NotSupportedException">Always, until step 11 reads sheets.</exception>
	public override ValueTask<MergedCells?> LoadMergedCellsAsync(WorkbookSheet sheet, PartLimits limits, bool rawSkips, bool async, CancellationToken cancellationToken) =>
		throw new NotSupportedException(SheetsNotRead);

	/// <inheritdoc/>
	/// <exception cref="NotSupportedException">Always, until step 11 reads sheets.</exception>
	public override ValueTask<ExcelRange?> ReadDimensionAsync(WorkbookSheet sheet, PartLimits limits, bool async, CancellationToken cancellationToken) =>
		throw new NotSupportedException(SheetsNotRead);

	/// <inheritdoc/>
	/// <exception cref="NotSupportedException">The reader's formulas read as text; otherwise always, until step 11 reads sheets.</exception>
	public override ValueTask<ISheetScanner> OpenScannerAsync(WorkbookSheet sheet, SheetScanOptions options, bool async, CancellationToken cancellationToken)
	{
		CheckFormulas(options.Formulas);

		throw new NotSupportedException(SheetsNotRead);
	}

	/// <inheritdoc/>
	public override void Dispose() => archive.Dispose();

	/// <inheritdoc/>
	public override ValueTask DisposeAsync() => archive.DisposeAsync();

	/// <summary>Throws when formulas are to read as text, which an <c>.xlsb</c> can't until the decompiler (step 15).</summary>
	/// <param name="formulas">What formulas read as.</param>
	/// <exception cref="NotSupportedException"><paramref name="formulas"/> is <see cref="ExcelFormulas.FormulaText"/>.</exception>
	private static void CheckFormulas(ExcelFormulas formulas)
	{
		if (formulas == ExcelFormulas.FormulaText)
		{
			throw new NotSupportedException(FormulaTextNotRead);
		}
	}
}
