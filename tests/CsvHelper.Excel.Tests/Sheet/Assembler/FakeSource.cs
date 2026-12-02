using System.IO.Compression;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Sheet.Assembler;

/// <summary>
/// A workbook source whose worksheets are in the fake format (<see cref="FakeFormat"/>), so that a workbook of them reads
/// through <see cref="ExcelWorkbook"/> and the record source every format uses, as a binary format's source will: the
/// package's workbook part gives the sheets, their tables, the defined names and the date system, and its styles and
/// shared strings parts the workbook's, as an <c>.xlsx</c>'s do; each worksheet <c>xl/worksheets/sheetN.xml</c> is read
/// from <c>xl/worksheets/sheetN.fake</c> beside it, its merged ranges by a read of its records through. Its format says
/// <c>.xlsb</c>, the format that will read this way first. It reads no formula as text: the binary formats read theirs
/// through their own scanners since Phase 10's step 15b, which the assembler suite's formulas hold to the <c>.xlsx</c>'s.
/// </summary>
internal sealed class FakeSource : WorkbookSource
{
	private readonly PackageArchive archive;
	private readonly WorkbookPart part;

	/// <summary>Creates the source.</summary>
	/// <param name="archive">The package, which the source owns.</param>
	/// <param name="part">The workbook part.</param>
	private FakeSource(PackageArchive archive, WorkbookPart part)
		: base(ExcelFileFormat.Xlsb, part.Sheets, part.DefinedNames, part.Date1904)
	{
		this.archive = archive;
		this.part = part;
	}

	/// <inheritdoc/>
	public override bool IsDisposed => archive.IsDisposed;

	/// <summary>A package of a sheet in both formats: an <c>.xlsx</c> workbook of one worksheet, <c>Data</c>, and the sheet as the fake format beside its part.</summary>
	/// <param name="spec">The sheet.</param>
	/// <returns>The package.</returns>
	public static TestPackage Package(SheetSpec spec) =>
		TestPackage.Workbook(new TestSheet("Data", xml: spec.Xml())).Set(FakeFormat.PartName, spec.Fake(), CompressionLevel.Fastest);

	/// <summary>Opens a workbook of the fake format over a package that has each worksheet's fake part beside it.</summary>
	/// <param name="package">The package.</param>
	/// <param name="options">The workbook's options.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>A task whose result is the workbook.</returns>
	public static async Task<ExcelWorkbook> OpenAsync(TestPackage package, ExcelReaderOptions options, bool async)
	{
		var limits = options.Limits;
		var archive = await package.OpenAsync(async, limits);
		try
		{
			var main = await WorkbookPart.FindMainAsync(archive, limits, async, CancellationToken.None);
			var part = await WorkbookPart.LoadAsync(archive, main, limits, async, CancellationToken.None);

			return new ExcelWorkbook(new FakeSource(archive, part), options, false);
		}
		catch
		{
			archive.Dispose();

			throw;
		}
	}

	/// <summary>The fake part of a worksheet: its part's name with <c>.fake</c> for <c>.xml</c>.</summary>
	/// <param name="sheet">The worksheet.</param>
	/// <returns>The part's name.</returns>
	public static string FakePart(WorkbookSheet sheet) => sheet.PartName!.Substring(0, sheet.PartName!.Length - ".xml".Length) + ".fake";

	/// <inheritdoc/>
	public override void LeaveInputOpen() => archive.LeaveInputOpen();

	/// <inheritdoc/>
	public override ValueTask<StyleTable> LoadStylesAsync(PartLimits limits, bool async, CancellationToken cancellationToken) =>
		StyleTable.LoadAsync(archive, part.StylesPart, limits, async, cancellationToken);

	/// <inheritdoc/>
	public override ValueTask<SharedStrings> LoadSharedStringsAsync(PartLimits limits, bool async, CancellationToken cancellationToken) =>
		SharedStrings.LoadAsync(archive, part.SharedStringsPart, limits, async, cancellationToken);

	/// <inheritdoc/>
	public override async ValueTask<MergedCells?> LoadMergedCellsAsync(WorkbookSheet sheet, PartLimits limits, bool rawSkips, bool async, CancellationToken cancellationToken)
	{
		var partName = FakePart(sheet);
		using var stream = await archive.OpenPartAsync(partName, false, limits, async, cancellationToken);

		return await FakeFormat.FindMergedCellsAsync(stream, partName, sheet.Name, limits.MaxPartSize, async, cancellationToken);
	}

	/// <inheritdoc/>
	public override ValueTask<ExcelRange?> ReadDimensionAsync(WorkbookSheet sheet, PartLimits limits, bool async, CancellationToken cancellationToken) => new((ExcelRange?)null);

	/// <inheritdoc/>
	/// <exception cref="NotSupportedException">Formulas read as text, which the fake format doesn't read.</exception>
	public override async ValueTask<ISheetScanner> OpenScannerAsync(WorkbookSheet sheet, SheetScanOptions options, bool async, CancellationToken cancellationToken)
	{
		if (options.Formulas == ExcelFormulas.FormulaText)
		{
			throw new NotSupportedException("The fake format reads no formula as text.");
		}

		var partName = FakePart(sheet);
		var stream = await archive.OpenPartAsync(partName, false, options.Limits, async, cancellationToken);

		return new FakeSheetScanner(
			stream, partName, sheet.Name, options.Strings, options.Styles, options.SkipEmptyRows, stream, options.ErrorCells, options.Layout, options.SkipHiddenRows,
			options.SkipHiddenColumns, options.MergedCells, options.Formatter, options.Limits.MaxPartSize);
	}

	/// <inheritdoc/>
	public override void Dispose() => archive.Dispose();

	/// <inheritdoc/>
	public override ValueTask DisposeAsync() => archive.DisposeAsync();
}
