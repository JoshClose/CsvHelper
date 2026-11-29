namespace CsvHelper.Excel;

/// <summary>
/// What a worksheet's scanner is made with (<see cref="WorkbookSource.OpenScannerAsync"/>): the reader's options it reads
/// by, the area and rows it reads, the sheet's merged ranges and the cells' formatter, the workbook's styles and shared
/// strings, and the workbook's test switches as they are when the scanner is made.
/// </summary>
/// <remarks>
/// One is made for each scanner, when it is opened, so the switches (<c>ExcelWorkbook.rawSkips</c> and
/// <c>ExcelWorkbook.fastCells</c>) are read then, not when the workbook opens: tests flip them after the open.
/// </remarks>
internal sealed class SheetScanOptions
{
	/// <summary>The reader's limits, which the sheet's part is read within.</summary>
	public PartLimits Limits { get; init; }

	/// <summary>How a cell holding an error reads (<see cref="ExcelReaderOptions.ErrorCells"/>).</summary>
	public ExcelErrorCells ErrorCells { get; init; }

	/// <summary>What a cell with a formula reads as (<see cref="ExcelReaderOptions.Formulas"/>).</summary>
	public ExcelFormulas Formulas { get; init; }

	/// <summary>Whether hidden columns are no fields (<see cref="ExcelReaderOptions.SkipHiddenColumns"/>).</summary>
	public bool SkipHiddenColumns { get; init; }

	/// <summary>The area read, or <see langword="null"/> for the whole sheet.</summary>
	public SheetLayout? Layout { get; init; }

	/// <summary>Whether rows without a value are dropped.</summary>
	public bool SkipEmptyRows { get; init; }

	/// <summary>Whether hidden rows are no records.</summary>
	public bool SkipHiddenRows { get; init; }

	/// <summary>The sheet's merged ranges, to fill their cells with; <see langword="null"/> to fill none.</summary>
	public MergedCells? MergedCells { get; init; }

	/// <summary>The formatter of the cells' styles under <see cref="ExcelText.Formatted"/>; <see langword="null"/> under <see cref="ExcelText.Raw"/>.</summary>
	public CellFormatter? Formatter { get; init; }

	/// <summary>The workbook's shared strings.</summary>
	public SharedStrings Strings { get; init; } = SharedStrings.Empty;

	/// <summary>The workbook's styles.</summary>
	public StyleTable Styles { get; init; } = StyleTable.Empty;

	/// <summary>Whether the scanner skips content it doesn't need by a raw search (<see cref="XmlScanner.RawSkips"/>): on, but for tests.</summary>
	public bool RawSkips { get; init; } = true;

	/// <summary>Whether the scanner reads the cells it can by its fast path: on, but for tests and benchmarks.</summary>
	public bool FastCells { get; init; } = true;
}
