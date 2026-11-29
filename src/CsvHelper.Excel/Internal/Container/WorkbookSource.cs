using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// What an open workbook gives <see cref="ExcelWorkbook"/>, whatever its format: the format, the sheets in tab order, the
/// defined names and the date system, read at the open; and the loaders of the styles, the shared strings, a sheet's
/// merged ranges and its stated dimension, and the scanners of its sheets, which read when a reader asks. One per format:
/// <see cref="XlsxSource"/> for <c>.xlsx</c>.
/// </summary>
/// <remarks>
/// <para>
/// The source owns its input: disposing it disposes the package, and the stream it reads unless that is the caller's,
/// left open. The workbook keeps what the loaders give (the styles and the shared strings at the first reader, with that
/// reader's limits, tried again by the next reader after a failure), so a loader reads each time it is called.
/// </para>
/// <para>
/// A sheet is told by its <see cref="WorkbookSheet"/>, one of <see cref="Sheets"/>: a worksheet whose
/// <see cref="WorkbookSheet.PartName"/> is set, as the workbook checks before it calls a sheet's loader or scanner.
/// </para>
/// </remarks>
internal abstract class WorkbookSource : IDisposable, IAsyncDisposable
{
	/// <summary>Creates the source, with what the open read.</summary>
	/// <param name="format">The workbook's format.</param>
	/// <param name="sheets">The sheets, in tab order.</param>
	/// <param name="definedNames">The defined names, as the workbook lists them, of one name and scope the first.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	protected WorkbookSource(ExcelFileFormat format, IReadOnlyList<WorkbookSheet> sheets, IReadOnlyList<WorkbookName> definedNames, bool date1904)
	{
		Format = format;
		Sheets = sheets;
		DefinedNames = definedNames;
		Date1904 = date1904;
	}

	/// <summary>The workbook's format: the format read, inside any encryption.</summary>
	public ExcelFileFormat Format { get; }

	/// <summary>The sheets, in tab order: worksheets, chartsheets and the legacy kinds, each with its tables.</summary>
	public IReadOnlyList<WorkbookSheet> Sheets { get; }

	/// <summary>The defined names, as the workbook lists them.</summary>
	public IReadOnlyList<WorkbookName> DefinedNames { get; }

	/// <summary>Whether the workbook uses the 1904 date system, whose serial 0 is January 1, 1904.</summary>
	public bool Date1904 { get; }

	/// <summary>Whether the source is disposed: its sheets' streams then throw <see cref="ObjectDisposedException"/>.</summary>
	public abstract bool IsDisposed { get; }

	/// <summary>
	/// Opens the source of a zip package's workbook, by the format its main part tells (<see cref="WorkbookPart.FindMainAsync"/>):
	/// an <c>.xlsx</c>'s, which reads its workbook part. The caller disposes the package when this fails.
	/// </summary>
	/// <param name="archive">The package, which the source owns once it is made.</param>
	/// <param name="limits">The workbook's limits.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the source.</returns>
	/// <exception cref="InvalidDataException">
	/// The package has no workbook part or is not a spreadsheet, or a part can't be read or passes a limit.
	/// </exception>
	/// <exception cref="NotSupportedException">The workbook is an <c>.xlsb</c>.</exception>
	public static async ValueTask<WorkbookSource> OpenPackageAsync(PackageArchive archive, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var main = await WorkbookPart.FindMainAsync(archive, limits, async, cancellationToken).ConfigureAwait(false);
		if (main.Format != ExcelFileFormat.Xlsx)
		{
			throw new NotSupportedException(WorkbookPart.XlsbNotRead);
		}

		return await XlsxSource.LoadAsync(archive, main, limits, async, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Makes disposing the source leave the caller's stream open, for an open that fails after the source is made: the
	/// caller's stream is the caller's to dispose then. A temporary copy is still deleted.
	/// </summary>
	public abstract void LeaveInputOpen();

	/// <summary>Loads the workbook's styles: the cells' number formats.</summary>
	/// <param name="limits">The limits of the reader that loads them.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the styles; <see cref="StyleTable.Empty"/> when the workbook has none.</returns>
	/// <exception cref="InvalidDataException">The styles can't be read, or pass a limit.</exception>
	public abstract ValueTask<StyleTable> LoadStylesAsync(PartLimits limits, bool async, CancellationToken cancellationToken);

	/// <summary>Loads the workbook's shared strings.</summary>
	/// <param name="limits">The limits of the reader that loads them.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the strings; <see cref="SharedStrings.Empty"/> when the workbook has none.</returns>
	/// <exception cref="InvalidDataException">The strings can't be read, or pass a limit.</exception>
	public abstract ValueTask<SharedStrings> LoadSharedStringsAsync(PartLimits limits, bool async, CancellationToken cancellationToken);

	/// <summary>Finds the merged ranges of a worksheet, reading its cells through.</summary>
	/// <param name="sheet">The worksheet, with its part.</param>
	/// <param name="limits">The limits of the reader that reads them.</param>
	/// <param name="rawSkips">Whether the sheet's rows are skipped by a raw search (<see cref="XmlScanner.RawSkips"/>); off only in tests.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the ranges, or <see langword="null"/> when the sheet has none.</returns>
	/// <exception cref="CsvFormatException">The sheet can't be read, or its merged cells are not as Excel writes them.</exception>
	/// <exception cref="InvalidDataException">The sheet passes a limit, or can't be read.</exception>
	public abstract ValueTask<MergedCells?> LoadMergedCellsAsync(WorkbookSheet sheet, PartLimits limits, bool rawSkips, bool async, CancellationToken cancellationToken);

	/// <summary>Reads the used range a worksheet states, from its start, for <see cref="ExcelSheet.Dimension"/>.</summary>
	/// <param name="sheet">The worksheet, with its part.</param>
	/// <param name="limits">The workbook's limits.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the range, or <see langword="null"/> when the sheet states none, or none that is a block of cells.</returns>
	/// <exception cref="InvalidDataException">The sheet is missing, can't be read, or passes a limit.</exception>
	public abstract ValueTask<ExcelRange?> ReadDimensionAsync(WorkbookSheet sheet, PartLimits limits, bool async, CancellationToken cancellationToken);

	/// <summary>Opens a scanner of a worksheet, with a reader's options; when that fails, what it opened is disposed.</summary>
	/// <param name="sheet">The worksheet, with its part.</param>
	/// <param name="options">What the scanner is made with.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the scanner, which owns the sheet's stream.</returns>
	/// <exception cref="InvalidDataException">The sheet is missing, or can't be read.</exception>
	public abstract ValueTask<ISheetScanner> OpenScannerAsync(WorkbookSheet sheet, SheetScanOptions options, bool async, CancellationToken cancellationToken);

	/// <summary>Disposes the source: its package, and the stream it reads unless that is left open.</summary>
	public abstract void Dispose();

	/// <summary>Asynchronously disposes the source. See <see cref="Dispose"/>.</summary>
	/// <returns>A task that completes when the source is disposed.</returns>
	public abstract ValueTask DisposeAsync();
}
