using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The source of an <c>.xls</c> workbook (Excel 97-2003, BIFF8): its compound file and the <c>Workbook</c> stream in it, whose
/// globals (<see cref="XlsWorkbook"/>: the sheets, names, formats and the date system) are read once, at the open, and whose
/// shared strings (<see cref="XlsStrings"/>) are read at the first reader, from the offset the globals found (Phase 10's
/// step 12), and of its worksheets: their scanner (<see cref="XlsSheetScanner"/>), merged ranges (<see cref="XlsMergedCells"/>)
/// and stated dimension (<see cref="XlsDimension"/>), each from the sheet's substream (<see cref="WorkbookSheet.StreamOffset"/>,
/// step 13). The open's dispatch (<see cref="WorkbookSource.OpenAsync"/>) makes it for a compound file whose
/// <c>Workbook</c> stream is BIFF8's and not encrypted. Each read opens a stream of its own over the compound file, with a
/// position of its own, so that two readers of one workbook are used in turn as a package's are (recommendation 38).
/// </summary>
/// <remarks>
/// <para>
/// <b>The grid.</b> An <c>.xls</c> sheet has 65,536 rows and 256 columns (<see cref="SheetGrid.Xls"/>, decision 36): a cell
/// past them is the sheet's error, and the workbook clips an area to them, or refuses one past them
/// (<c>ExcelWorkbook</c>, recommendation 38). An <c>.xls</c> lists no tables (decision 37): Excel writes them
/// (<c>FeatHdr11</c>, <c>Feature11</c>, <c>List12</c>), but Phase 10 doesn't read them.
/// </para>
/// <para>
/// <b>Budget.</b> What a sheet's reader makes beyond the records (gaps, missing rows, a shared string past its
/// <c>LabelSst</c>) counts toward the workbook's uncompressed size through <see cref="XlsBudget"/>; the stream's own bytes
/// aren't inflated, so aren't counted. Its sheets read serially under <c>CsvReader.ParallelEnumerate</c> (recommendation 37,
/// decision 42).
/// </para>
/// <para>
/// <b>Encryption.</b> Given a maker of decryptors (step 14's, from the <c>FilePass</c> and the password), each stream's
/// records get a decryptor of their own (<see cref="IBiff8Decryptor"/>), from the first record after the <c>FilePass</c>;
/// without one, an encrypted stream is refused as <see cref="WorkbookSource.EncryptedXlsNotRead"/>.
/// </para>
/// <para>
/// Formulas read as text (<see cref="ExcelFormulas.FormulaText"/>) need the formula decompiler, step 15's: until then an open
/// whose options ask for them throws <see cref="NotSupportedException"/> naming the format (recommendation 36), and the names'
/// and extern sheets' tables are kept for it (<see cref="Workbook"/>).
/// </para>
/// </remarks>
internal sealed class XlsSource : WorkbookSource
{
	/// <summary>The message of the <see cref="NotSupportedException"/> that formulas read as text throw until the decompiler (step 15).</summary>
	public const string FormulaTextNotRead =
		"The workbook is an Excel 97-2003 workbook (.xls), whose formulas CsvHelper.Excel doesn't read as text (ExcelFormulas.FormulaText) yet: " +
		"it reads their saved values (ExcelFormulas.CachedValue).";

	private readonly CompoundFile file;
	private readonly int stream;
	// The size the records' windows start at: a test's knob, so that small streams refill.
	private readonly int windowSize;
	private readonly Func<IBiff8Decryptor>? decryptors;

	/// <summary>Creates the source.</summary>
	/// <param name="file">The compound file, which the source owns.</param>
	/// <param name="stream">The <c>Workbook</c> stream's entry.</param>
	/// <param name="workbook">The globals.</param>
	/// <param name="windowSize">The size the records' windows start at.</param>
	/// <param name="decryptors">Makes a decryptor for each stream's records, or <see langword="null"/>.</param>
	private XlsSource(CompoundFile file, int stream, XlsWorkbook workbook, int windowSize, Func<IBiff8Decryptor>? decryptors)
		: base(ExcelFileFormat.Xls, workbook.Sheets, workbook.DefinedNames, workbook.Date1904)
	{
		this.file = file;
		this.stream = stream;
		this.windowSize = windowSize;
		this.decryptors = decryptors;
		Workbook = workbook;
	}

	/// <summary>The globals: the sheets and names, and every name and extern sheet the stream stores, for the decompiler.</summary>
	public XlsWorkbook Workbook { get; }

	/// <inheritdoc/>
	public override bool IsDisposed => file.IsDisposed;

	/// <summary>
	/// Reads the globals of a compound file's <c>Workbook</c> stream and makes the source over them, unless the open's options
	/// read formulas as text, which the source can't yet.
	/// </summary>
	/// <param name="file">The compound file, which the source owns once it is made; the caller disposes it when this fails.</param>
	/// <param name="stream">The <c>Workbook</c> stream's entry, whose first record is a BIFF8 <c>BOF</c>.</param>
	/// <param name="options">The open's options: its limits, and what its formulas read as.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <param name="windowSize">The size every records' window starts at: its default but for tests, which make it small so that small streams refill.</param>
	/// <param name="decryptors">Makes a decryptor for each stream's records, for an encrypted stream; <see langword="null"/> for none.</param>
	/// <returns>A task whose result is the source.</returns>
	/// <exception cref="InvalidDataException">The stream's globals are damaged or pass a limit, or its chain is damaged.</exception>
	/// <exception cref="NotSupportedException">The options read formulas as text, or the stream is encrypted and there is no decryptor.</exception>
	public static async ValueTask<XlsSource> LoadAsync(
		CompoundFile file, int stream, ExcelReaderOptions options, bool async, CancellationToken cancellationToken, int windowSize = Biff8Records.DefaultSize,
		Func<IBiff8Decryptor>? decryptors = null)
	{
		CheckFormulas(options.Formulas);
		var limits = options.Limits;
		// The decryptor first: a maker that throws leaves no stream open.
		var decryptor = decryptors?.Invoke();
		var records = new Biff8Records(file.OpenStream(stream), limits.MaxPartSize, windowSize, decryptor);
		try
		{
			var workbook = await XlsWorkbook.LoadAsync(records, limits, async, cancellationToken).ConfigureAwait(false);

			return new XlsSource(file, stream, workbook, windowSize, decryptors);
		}
		finally
		{
			await DisposeRecordsAsync(records, async).ConfigureAwait(false);
		}
	}

	/// <inheritdoc/>
	public override void LeaveInputOpen() => file.LeaveInputOpen();

	/// <inheritdoc/>
	/// <remarks>The globals' formats, read at the open: the reader's limits don't apply again.</remarks>
	public override ValueTask<StyleTable> LoadStylesAsync(PartLimits limits, bool async, CancellationToken cancellationToken) => new(Workbook.Styles);

	/// <inheritdoc/>
	/// <remarks>The <c>SST</c> and its <c>Continue</c>s, from the offset the globals found, through a stream of their own.</remarks>
	public override async ValueTask<SharedStrings> LoadSharedStringsAsync(PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var offset = Workbook.SharedStringsOffset;
		if (offset < 0)
		{
			return SharedStrings.Empty;
		}

		var records = OpenRecords(limits);
		try
		{
			return await XlsStrings.LoadAsync(records, offset, file.SizeOf(stream) - offset, limits, async, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			await DisposeRecordsAsync(records, async).ConfigureAwait(false);
		}
	}

	/// <inheritdoc/>
	/// <remarks>A walk of the sheet's records to its <c>EOF</c> (<see cref="XlsMergedCells"/>); raw skips are an <c>.xlsx</c>'s, and don't apply.</remarks>
	public override async ValueTask<MergedCells?> LoadMergedCellsAsync(WorkbookSheet sheet, PartLimits limits, bool rawSkips, bool async, CancellationToken cancellationToken)
	{
		var records = OpenRecords(limits);
		try
		{
			records.Seek(sheet.StreamOffset);

			return await XlsMergedCells.ReadAsync(records, sheet.Name, limits.MaxPartSize, async, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			await DisposeRecordsAsync(records, async).ConfigureAwait(false);
		}
	}

	/// <inheritdoc/>
	public override async ValueTask<ExcelRange?> ReadDimensionAsync(WorkbookSheet sheet, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var records = OpenRecords(limits);
		try
		{
			records.Seek(sheet.StreamOffset);

			return await XlsDimension.ReadAsync(records, async, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			await DisposeRecordsAsync(records, async).ConfigureAwait(false);
		}
	}

	/// <inheritdoc/>
	/// <remarks>
	/// The scanner reads the sheet's substream through a <see cref="Biff8Records"/> window of its own, bounded by the reader's
	/// <see cref="PartLimits.MaxPartSize"/>, and counts what it makes beyond the records toward the reader's
	/// <see cref="PartLimits.MaxUncompressedSize"/> (<see cref="XlsBudget"/>); the switches of an <c>.xlsx</c>'s scanner
	/// (<see cref="SheetScanOptions.RawSkips"/>, <see cref="SheetScanOptions.FastCells"/>) don't apply.
	/// </remarks>
	/// <exception cref="NotSupportedException">The reader's formulas read as text, which an <c>.xls</c> can't until step 15.</exception>
	public override ValueTask<ISheetScanner> OpenScannerAsync(WorkbookSheet sheet, SheetScanOptions options, bool async, CancellationToken cancellationToken)
	{
		CheckFormulas(options.Formulas);
		var limits = options.Limits;
		var records = OpenRecords(limits);
		try
		{
			records.Seek(sheet.StreamOffset);
			var budget = new XlsBudget(file.Guard, limits.MaxUncompressedSize, records.Name);

			return new(new XlsSheetScanner(
				records, sheet.Name, options.Strings, options.Styles, options.SkipEmptyRows, null, budget, options.ErrorCells, options.Layout, options.SkipHiddenRows,
				options.SkipHiddenColumns, options.MergedCells, options.Formatter));
		}
		catch
		{
			records.Dispose();

			throw;
		}
	}

	/// <inheritdoc/>
	public override void Dispose() => file.Dispose();

	/// <inheritdoc/>
	public override ValueTask DisposeAsync() => file.DisposeAsync();

	/// <summary>Disposes records, synchronously or not.</summary>
	/// <param name="records">The records.</param>
	/// <param name="async">Whether to dispose asynchronously.</param>
	/// <returns>A task that completes when they are disposed.</returns>
	private static ValueTask DisposeRecordsAsync(Biff8Records records, bool async)
	{
		if (async)
		{
			return records.DisposeAsync();
		}

		records.Dispose();

		return default;
	}

	/// <summary>Throws when formulas are to read as text, which an <c>.xls</c> can't until the decompiler (step 15).</summary>
	/// <param name="formulas">What formulas read as.</param>
	/// <exception cref="NotSupportedException"><paramref name="formulas"/> is <see cref="ExcelFormulas.FormulaText"/>.</exception>
	private static void CheckFormulas(ExcelFormulas formulas)
	{
		if (formulas == ExcelFormulas.FormulaText)
		{
			throw new NotSupportedException(FormulaTextNotRead);
		}
	}

	/// <summary>
	/// Opens the records of a stream of the <c>Workbook</c> stream's own, with a decryptor of its own from the first record
	/// after the <c>FilePass</c>, when the stream is encrypted.
	/// </summary>
	/// <param name="limits">The limits of the call: <see cref="PartLimits.MaxPartSize"/> bounds the window.</param>
	/// <returns>The records, at the stream's start.</returns>
	/// <exception cref="InvalidDataException">The stream's chain is damaged.</exception>
	/// <exception cref="ObjectDisposedException">The workbook is disposed.</exception>
	private Biff8Records OpenRecords(PartLimits limits)
	{
		// The decryptor first: a maker that throws leaves no stream open.
		var decryptFrom = Workbook.DecryptFrom;
		var decryptor = decryptFrom >= 0 ? decryptors?.Invoke() : null;

		return new Biff8Records(file.OpenStream(stream), limits.MaxPartSize, windowSize, decryptor, decryptFrom);
	}
}
