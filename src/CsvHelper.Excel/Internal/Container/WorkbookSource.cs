using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// What an open workbook gives <see cref="ExcelWorkbook"/>, whatever its format: the format, the sheets in tab order, the
/// defined names and the date system, read at the open; and the loaders of the styles, the shared strings, a sheet's
/// merged ranges and its stated dimension, and the scanners of its sheets, which read when a reader asks. One per format:
/// <see cref="XlsxSource"/> for <c>.xlsx</c>, <see cref="XlsbSource"/> for <c>.xlsb</c>, and <see cref="XlsSource"/> for
/// <c>.xls</c>, which the open's dispatch makes from Phase 10's step 13.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="OpenAsync"/> is the open's dispatch, by what the input is. A zip archive is a package, an <c>.xlsx</c>'s or
/// an <c>.xlsb</c>'s as its main part tells. A compound file is told by its root's streams: rights management first (a
/// DRM stream or data space, even beside <c>EncryptionInfo</c>), then an encrypted package (<c>EncryptionInfo</c> and
/// <c>EncryptedPackage</c>), then an <c>.xls</c> (a <c>Workbook</c> stream whose first record is a BIFF8 BOF, with a
/// <c>FilePass</c> after it when it is encrypted), then Excel 5.0/95 (a <c>Book</c> stream, or a <c>Workbook</c> of BIFF5);
/// with none of them, it is no workbook. An encrypted package is decrypted with the options' password
/// (<see cref="EncryptedPackage"/>) and read as any package, so its format is what it holds; but until Phase 10's step 14
/// reads it end to end, a decrypted <c>.xlsb</c> throws <see cref="NotSupportedException"/> saying what it is, and so does
/// an encrypted <c>.xls</c>, as rights management and Excel 5.0/95 do for good. An <c>.xls</c> opens its source
/// (<see cref="XlsSource"/>, Phase 10's step 13), with the open's options, which refuse formulas as text (recommendation 36).
/// </para>
/// <para>
/// The source owns its input: disposing it disposes the package, and the stream it reads unless that is the caller's,
/// left open. The workbook keeps what the loaders give (the styles and the shared strings at the first reader, with that
/// reader's limits, tried again by the next reader after a failure), so a loader reads each time it is called.
/// </para>
/// <para>
/// A sheet is told by its <see cref="WorkbookSheet"/>, one of <see cref="Sheets"/>: a worksheet with a locator
/// (<see cref="WorkbookSheet.HasLocator"/>: its part, or an <c>.xls</c>'s substream), as the workbook checks before it calls
/// a sheet's loader or scanner.
/// </para>
/// </remarks>
internal abstract class WorkbookSource : IDisposable, IAsyncDisposable
{
	/// <summary>
	/// The message of a password-protected Excel binary workbook, which isn't read until Phase 10's step 14: the decrypted
	/// package is an <c>.xlsb</c>'s, which the compound branch's open
	/// (<see cref="OpenPackageAsync(PackageArchive, PartLimits, bool, CancellationToken)"/>) refuses until then.
	/// </summary>
	public const string EncryptedXlsbNotRead =
		"The input is a password-protected Excel binary workbook (.xlsb), which CsvHelper.Excel doesn't read: save it without its password, or as an .xlsx workbook.";

	/// <summary>The message of a password-protected Excel 97-2003 workbook, which isn't read until Phase 10's step 14.</summary>
	public const string EncryptedXlsNotRead =
		"The input is a password-protected Excel 97-2003 workbook (.xls), which CsvHelper.Excel doesn't read: save it as an .xlsx workbook.";

	/// <summary>The message of an Excel 5.0/95 workbook (decision 25).</summary>
	public const string Biff5NotRead = "The input is an Excel 5.0/95 workbook (BIFF5), which CsvHelper.Excel doesn't read: save it as an .xlsx workbook.";

	/// <summary>The message of a workbook protected by rights management (decision 17).</summary>
	public const string RightsManaged =
		"The input is protected by rights management (Information Rights Management, or a sensitivity label that encrypts it), " +
		"which needs its user's Microsoft 365 credentials: only Office opens it.";

	/// <summary>The message of a compound file that is no workbook, such as a Word <c>.doc</c>.</summary>
	public const string NotAWorkbook = "The input is a compound file, but not a workbook: it has none of the streams an encrypted workbook or an .xls has.";

	/// <summary>The stream of an encrypted package's encryption: its version and parameters.</summary>
	private const string EncryptionInfoName = EncryptedPackage.InfoName;

	/// <summary>The stream of an encrypted package's bytes.</summary>
	private const string EncryptedPackageName = EncryptedPackage.PackageName;

	/// <summary>The storage of an encrypted package's data spaces, <c>\x06DataSpaces</c>: the transforms its streams went through.</summary>
	private static readonly string DataSpacesName = (char)0x06 + "DataSpaces";

	/// <summary>The prefix of rights management's streams in a document's root, <c>\x09DRM</c>, as in <c>\x09DRMContent</c>.</summary>
	private static readonly string RightsPrefix = (char)0x09 + "DRM";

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
	/// Opens the source of an input, by what it is (<see cref="WorkbookInput.IsCompound"/>): a zip archive's package
	/// (<see cref="OpenPackageAsync(PackageArchive, ExcelReaderOptions, bool, CancellationToken)"/>), or a compound file's
	/// workbook. The source owns the input; when the open fails, the input is disposed but for the caller's stream, which is
	/// the caller's to dispose then.
	/// </summary>
	/// <param name="input">The input, which the source owns once it is made.</param>
	/// <param name="options">The workbook's options.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the source.</returns>
	/// <exception cref="InvalidDataException">
	/// The input's zip or compound file is corrupt, or it is a compound file that is no workbook, or a part can't be read or
	/// passes a limit, or its encryption or encrypted package is damaged or fails its integrity check.
	/// </exception>
	/// <exception cref="ExcelPasswordException">The workbook is encrypted, and no password tried opens it.</exception>
	/// <exception cref="NotSupportedException">
	/// The workbook is an encrypted <c>.xlsb</c> or <c>.xls</c>, an Excel 5.0/95 workbook, protected by rights management, or
	/// encrypted in a way that isn't decrypted here; or the system's cryptography policy refuses an algorithm; or it is an
	/// <c>.xlsb</c> or an <c>.xls</c> and the options read formulas as text (<see cref="XlsbSource.FormulaTextNotRead"/>,
	/// <see cref="XlsSource.FormulaTextNotRead"/>).
	/// </exception>
	public static async ValueTask<WorkbookSource> OpenAsync(WorkbookInput input, ExcelReaderOptions options, bool async, CancellationToken cancellationToken)
	{
		if (input.IsCompound)
		{
			return await OpenCompoundAsync(input, options, async, cancellationToken).ConfigureAwait(false);
		}

		var archive = await PackageArchive.OpenAsync(input, async, cancellationToken).ConfigureAwait(false);
		try
		{
			return await OpenPackageAsync(archive, options, async, cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			// Only what the open made: the caller's stream is the caller's to dispose when the open fails. A path's file is
			// still closed, and a copy still deleted.
			archive.LeaveInputOpen();
			archive.Dispose();

			throw;
		}
	}

	/// <summary>
	/// Opens the source of a zip package's workbook, by the format its main part tells (<see cref="WorkbookPart.FindMainAsync"/>):
	/// an <c>.xlsx</c>'s, which reads its workbook part, or an <c>.xlsb</c>'s (<see cref="XlsbSource.LoadAsync"/>), with the
	/// open's options, which refuse formulas as text for an <c>.xlsb</c> (recommendation 36). The caller disposes the package
	/// when this fails.
	/// </summary>
	/// <param name="archive">The package, which the source owns once it is made.</param>
	/// <param name="options">The workbook's options: its limits, and what an <c>.xlsb</c>'s formulas read as.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the source.</returns>
	/// <exception cref="InvalidDataException">
	/// The package has no workbook part or is not a spreadsheet, or a part can't be read or passes a limit.
	/// </exception>
	/// <exception cref="NotSupportedException">The workbook is an <c>.xlsb</c>, and the options read formulas as text.</exception>
	public static async ValueTask<WorkbookSource> OpenPackageAsync(PackageArchive archive, ExcelReaderOptions options, bool async, CancellationToken cancellationToken)
	{
		var limits = options.Limits;
		var main = await WorkbookPart.FindMainAsync(archive, limits, async, cancellationToken).ConfigureAwait(false);
		if (main.Format == ExcelFileFormat.Xlsb)
		{
			return await XlsbSource.LoadAsync(archive, main, options, async, cancellationToken).ConfigureAwait(false);
		}

		return await XlsxSource.LoadAsync(archive, main, limits, async, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Opens the source of a decrypted package's workbook, for the compound branch (<see cref="OpenCompoundAsync"/>), as the
	/// zip's open was before Phase 10's step 11: an <c>.xlsx</c>'s, which reads its workbook part. A decrypted <c>.xlsb</c>
	/// throws <see cref="EncryptedXlsbNotRead"/> until step 14 reads it end to end, when the compound branch takes the options
	/// and opens through <see cref="OpenPackageAsync(PackageArchive, ExcelReaderOptions, bool, CancellationToken)"/>. The
	/// caller disposes the package when this fails.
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
			throw new NotSupportedException(EncryptedXlsbNotRead);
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

	/// <summary>
	/// Opens the workbook of a compound file, by its root's streams (<see cref="FindKindAsync"/>): an encrypted package is
	/// decrypted (<see cref="EncryptedPackage.OpenAsync"/>) and opened as a zip's package is, whose source then owns the
	/// file; an <c>.xls</c>'s <c>Workbook</c> stream opens its source (<see cref="XlsSource"/>), which owns the file. Until
	/// their readers are built, the other kinds throw, naming what the file is. When the open fails, what it made is
	/// disposed, but for the caller's stream.
	/// </summary>
	/// <param name="input">The input, a compound file's.</param>
	/// <param name="options">The workbook's options: its password and limits, and what an <c>.xls</c>'s formulas read as.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read, and a password's spin.</param>
	/// <returns>A task whose result is the source.</returns>
	/// <exception cref="InvalidDataException">
	/// The compound file is damaged, or is no workbook; or its encryption or package is damaged, or fails its integrity check.
	/// </exception>
	/// <exception cref="ExcelPasswordException">The workbook is encrypted, and no password tried opens it.</exception>
	/// <exception cref="NotSupportedException">
	/// The workbook is an encrypted <c>.xls</c> or <c>.xlsb</c>, an Excel 5.0/95 workbook, protected by rights management, or
	/// encrypted in a way that isn't decrypted here; or the system's cryptography policy refuses an algorithm; or it is an
	/// <c>.xls</c> and the options read formulas as text.
	/// </exception>
	private static async ValueTask<WorkbookSource> OpenCompoundAsync(WorkbookInput input, ExcelReaderOptions options, bool async, CancellationToken cancellationToken)
	{
		var limits = options.Limits;
		var file = await CompoundFile.OpenAsync(input, limits, async, cancellationToken).ConfigureAwait(false);
		WorkbookInput decrypted;
		try
		{
			var kind = await FindKindAsync(file, async, cancellationToken).ConfigureAwait(false);
			if (kind == CompoundKind.Xls)
			{
				// The Workbook stream FindKindAsync read the BOF of.
				file.TryFindStream(CompoundFile.RootId, "Workbook", out var workbook);

				return await XlsSource.LoadAsync(file, workbook, options, async, cancellationToken).ConfigureAwait(false);
			}

			if (kind != CompoundKind.EncryptedPackage)
			{
				// Step 14 reads an encrypted .xls.
				throw kind switch
				{
					CompoundKind.EncryptedXls => new NotSupportedException(EncryptedXlsNotRead),
					CompoundKind.Biff5 => new NotSupportedException(Biff5NotRead),
					CompoundKind.RightsManaged => new NotSupportedException(RightsManaged),
					_ => new InvalidDataException(NotAWorkbook),
				};
			}

			decrypted = await EncryptedPackage.OpenAsync(file, options.Password, limits, async, cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			file.LeaveInputOpen();
			if (async)
			{
				await file.DisposeAsync().ConfigureAwait(false);
			}
			else
			{
				file.Dispose();
			}

			throw;
		}

		// From here the decrypted input owns the file: the package's open disposes it when that fails, leaving the
		// caller's stream open, and the source's open as the zip's does.
		var archive = await PackageArchive.OpenAsync(decrypted, async, cancellationToken).ConfigureAwait(false);
		try
		{
			return await OpenPackageAsync(archive, limits, async, cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			archive.LeaveInputOpen();
			archive.Dispose();

			throw;
		}
	}

	/// <summary>
	/// Tells what a compound file is by its root's streams, in order: rights management (a stream whose name starts
	/// <c>\x09DRM</c>, or a data space or transform whose name has <c>DRM</c>), an encrypted package, a <c>Workbook</c>
	/// stream (by its first record, a BOF, and the record after it), a <c>Book</c> stream, or none.
	/// </summary>
	/// <param name="file">The compound file.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the kind.</returns>
	/// <exception cref="InvalidDataException">
	/// The file has one of <c>EncryptionInfo</c> and <c>EncryptedPackage</c> without the other, or a <c>Workbook</c> stream
	/// that doesn't start with an Excel BOF, or a stream's chain is damaged.
	/// </exception>
	private static async ValueTask<CompoundKind> FindKindAsync(CompoundFile file, bool async, CancellationToken cancellationToken)
	{
		if (IsRightsManaged(file))
		{
			return CompoundKind.RightsManaged;
		}

		var info = file.TryFindStream(CompoundFile.RootId, EncryptionInfoName, out _);
		var package = file.TryFindStream(CompoundFile.RootId, EncryptedPackageName, out _);
		if (info && package)
		{
			return CompoundKind.EncryptedPackage;
		}

		if (info || package)
		{
			throw new InvalidDataException(
				$"The compound file has an {(info ? EncryptionInfoName : EncryptedPackageName)} stream but no {(info ? EncryptedPackageName : EncryptionInfoName)}: " +
				"it is a damaged password-protected workbook.");
		}

		// Workbook before Book: Excel 97's files for Excel 5.0/95 too have both.
		if (file.TryFindStream(CompoundFile.RootId, "Workbook", out var workbook))
		{
			return await ReadBofAsync(file, workbook, async, cancellationToken).ConfigureAwait(false);
		}

		return file.TryFindStream(CompoundFile.RootId, "Book", out _) ? CompoundKind.Biff5 : CompoundKind.None;
	}

	/// <summary>
	/// Whether a compound file is protected by rights management (Information Rights Management, or a sensitivity label
	/// that encrypts it): its root has a stream whose name starts <c>\x09DRM</c> (<c>\x09DRMContent</c>, the protected
	/// content of a binary document), or its <c>\x06DataSpaces</c> storage a data space or a transform whose name has
	/// <c>DRM</c> (<c>DRMEncryptedDataSpace</c> and <c>DRMEncryptedTransform</c>, a protected package's; <c>\x09DRMDataSpace</c>
	/// and <c>\x09DRMTransform</c>, a binary document's). A password's are <c>StrongEncryptionDataSpace</c> and
	/// <c>StrongEncryptionTransform</c>. The names are [MS-OFFCRYPTO] 2.2's, from memory: no such file has been checked.
	/// </summary>
	/// <param name="file">The compound file.</param>
	/// <returns>Whether it is protected by rights management.</returns>
	private static bool IsRightsManaged(CompoundFile file)
	{
		foreach (var id in file.Children(CompoundFile.RootId))
		{
			if (file.Entry(id).Name.StartsWith(RightsPrefix, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}

		if (!file.TryFind(CompoundFile.RootId, DataSpacesName, out var dataSpaces))
		{
			return false;
		}

		foreach (var storage in new[] { "DataSpaceInfo", "TransformInfo" })
		{
			if (file.TryFind(dataSpaces, storage, out var id))
			{
				foreach (var child in file.Children(id))
				{
					if (file.Entry(child).Name.IndexOf("DRM", StringComparison.OrdinalIgnoreCase) >= 0)
					{
						return true;
					}
				}
			}
		}

		return false;
	}

	/// <summary>
	/// Reads the first record of a <c>Workbook</c> stream, which must be a BOF (<c>0x0809</c>) of BIFF8 (its version
	/// <c>0x0600</c>) or BIFF5 (<c>0x0500</c>), and the type of the record after it, past a <c>WriteProtect</c> (<c>0x0086</c>,
	/// a password to modify), which is <c>FilePass</c> (<c>0x002F</c>) in an encrypted <c>.xls</c>.
	/// </summary>
	/// <param name="file">The compound file.</param>
	/// <param name="workbook">The <c>Workbook</c> stream's entry.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is <see cref="CompoundKind.Xls"/>, <see cref="CompoundKind.EncryptedXls"/> or <see cref="CompoundKind.Biff5"/>.</returns>
	/// <exception cref="InvalidDataException">The stream doesn't start with an Excel BOF of BIFF5 or BIFF8, or its chain is damaged.</exception>
	private static async ValueTask<CompoundKind> ReadBofAsync(CompoundFile file, int workbook, bool async, CancellationToken cancellationToken)
	{
		using var stream = file.OpenStream(workbook);
		var bof = new byte[8];
		var length = await ReadAsync(stream, bof, async, cancellationToken).ConfigureAwait(false);
		var type = length < 8 ? -1 : BinaryPrimitives.ReadUInt16LittleEndian(bof);
		var version = length < 8 ? -1 : BinaryPrimitives.ReadUInt16LittleEndian(bof.AsSpan(4));
		if (type != 0x0809 || version is not (0x0600 or 0x0500))
		{
			throw new InvalidDataException("The compound file's Workbook stream doesn't start as an Excel workbook's does: its first record is not a BOF of BIFF5 or BIFF8.");
		}

		if (version == 0x0500)
		{
			return CompoundKind.Biff5;
		}

		// The record after the BOF, past a WriteProtect there (a password to modify: [MS-XLS]'s globals begin
		// BOF [WriteProtect] [FilePass]): a FilePass when the workbook is encrypted.
		stream.Position = 4 + BinaryPrimitives.ReadUInt16LittleEndian(bof.AsSpan(2));
		var next = new byte[4];
		var read = await ReadAsync(stream, next, async, cancellationToken).ConfigureAwait(false);
		if (read == 4 && BinaryPrimitives.ReadUInt16LittleEndian(next) == 0x0086)
		{
			stream.Position += BinaryPrimitives.ReadUInt16LittleEndian(next.AsSpan(2));
			read = await ReadAsync(stream, next, async, cancellationToken).ConfigureAwait(false);
		}

		var filePass = read >= 2 && BinaryPrimitives.ReadUInt16LittleEndian(next) == 0x002F;

		return filePass ? CompoundKind.EncryptedXls : CompoundKind.Xls;
	}

	/// <summary>Reads the start of a stream into a buffer, until it is full or the stream ends.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="buffer">The buffer.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the bytes read.</returns>
	private static async ValueTask<int> ReadAsync(Stream stream, byte[] buffer, bool async, CancellationToken cancellationToken)
	{
		var done = 0;
		while (done < buffer.Length)
		{
			var count = async
				? await stream.ReadAsync(buffer, done, buffer.Length - done, cancellationToken).ConfigureAwait(false)
				: stream.Read(buffer, done, buffer.Length - done);
			if (count == 0)
			{
				break;
			}

			done += count;
		}

		return done;
	}

	/// <summary>What a compound file is, by its root's streams.</summary>
	private enum CompoundKind
	{
		/// <summary>None of the kinds: not a workbook.</summary>
		None,

		/// <summary>A password-protected workbook's package: <c>EncryptionInfo</c> and <c>EncryptedPackage</c>.</summary>
		EncryptedPackage,

		/// <summary>An Excel 97-2003 workbook: a <c>Workbook</c> stream of BIFF8.</summary>
		Xls,

		/// <summary>A password-protected Excel 97-2003 workbook: a <c>Workbook</c> stream of BIFF8 with a <c>FilePass</c>.</summary>
		EncryptedXls,

		/// <summary>An Excel 5.0/95 workbook: a <c>Book</c> stream, or a <c>Workbook</c> of BIFF5.</summary>
		Biff5,

		/// <summary>A workbook protected by rights management.</summary>
		RightsManaged,
	}
}
