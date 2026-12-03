using System.IO.Compression;
using CsvHelper.Excel;

namespace CsvHelper.Benchmarks;

/// <summary>
/// The <c>.xlsb</c> and <c>.xls</c> copies of the benchmarks' data (Phase 10's step 19, lane X's half of the plan's
/// recommendation 47), written by <see cref="ExcelBinaryWorkbook"/> with the tests' BIFF builders and cached as the
/// <c>.xlsx</c> workbooks are (<see cref="ExcelDataGenerator.CachedPath"/>), under the same key, whose hash covers this file,
/// the writer and the builders' record half.
/// </summary>
/// <remarks>
/// <para>
/// <b>The copies</b> are of the package assets (shared strings, every cell in the text format) and the orders, each the same
/// cells as its <c>.xlsx</c> twin, which the benchmarks read beside it (<see cref="PackageAssetsTwinPath"/>,
/// <see cref="OrdersTwinPath"/>): an <c>.xlsb</c> of a million records, as the <c>.xlsx</c> workbooks, and an <c>.xls</c>
/// cut to 65,535 records, a header and the records filling the <c>.xls</c> grid's 65,536 rows, beside an <c>.xlsx</c> of as
/// many.
/// </para>
/// <para>
/// <b>Beyond the copies:</b> the orders with two columns of formulas (<see cref="ExcelBinaryWorkbook.FormulaRows"/>) at
/// 65,535 records in both formats, for the decompiler's cost; and workbooks of <see cref="OpenSheetCounts"/> worksheets
/// that hold the same <see cref="OpenCopies"/> copies of the package assets' header and first <see cref="SheetRecords"/>
/// records between them, for an open's cost a sheet.
/// </para>
/// </remarks>
public static class ExcelBinaryData
{
	/// <summary>The records of an <c>.xls</c> copy and of the formulas' workbooks: the <c>.xls</c> grid's rows after a header.</summary>
	public const int XlsRecords = ExcelBinaryWorkbook.XlsGridRows - 1;

	/// <summary>The records of each copy of the rows the open's workbooks hold.</summary>
	public const int SheetRecords = 1_000;

	/// <summary>
	/// The copies of the package assets' header and first <see cref="SheetRecords"/> records that each of the open's
	/// workbooks holds, split evenly over its sheets: 64,064 rows, within the <c>.xls</c> grid on one sheet.
	/// </summary>
	public const int OpenCopies = 64;

	/// <summary>Gets the sheets of the open's workbooks: one sheet of every copy, and a sheet a copy.</summary>
	public static IReadOnlyList<int> OpenSheetCounts { get; } = [1, OpenCopies];

	/// <summary>The binary formats, in the order the benchmarks take them.</summary>
	private static readonly ExcelFileFormat[] Formats = [ExcelFileFormat.Xlsb, ExcelFileFormat.Xls];

	/// <summary>Returns the records of a format's copy of the package assets: a million in an <c>.xlsb</c>, 65,535 in an <c>.xls</c>.</summary>
	/// <param name="format">The format: <see cref="ExcelFileFormat.Xlsb"/> or <see cref="ExcelFileFormat.Xls"/>.</param>
	/// <returns>The records.</returns>
	/// <exception cref="ArgumentOutOfRangeException">The format isn't a binary one.</exception>
	public static int PackageAssetRecords(ExcelFileFormat format) => Records(format, ExcelDataGenerator.PackageAssetRows);

	/// <summary>Returns the records of a format's copy of the orders: a million in an <c>.xlsb</c>, 65,535 in an <c>.xls</c>.</summary>
	/// <param name="format">The format: <see cref="ExcelFileFormat.Xlsb"/> or <see cref="ExcelFileFormat.Xls"/>.</param>
	/// <returns>The records.</returns>
	/// <exception cref="ArgumentOutOfRangeException">The format isn't a binary one.</exception>
	public static int OrderRecords(ExcelFileFormat format) => Records(format, ExcelDataGenerator.OrderRows);

	/// <summary>Returns the path of a format's copy of the package assets, written into the cache if missing.</summary>
	/// <param name="format">The format: <see cref="ExcelFileFormat.Xlsb"/> or <see cref="ExcelFileFormat.Xls"/>.</param>
	/// <returns>The cached workbook's path.</returns>
	/// <exception cref="ArgumentOutOfRangeException">The format isn't a binary one.</exception>
	public static string PackageAssetsPath(ExcelFileFormat format)
	{
		var records = PackageAssetRecords(format);

		return Cached(
			$"packageassets-{records}-shared-",
			format,
			() => ([ExcelBinaryWorkbook.TextSheet(ExcelDataGenerator.SheetName, ExcelDataGenerator.PackageAssetRecords(records))], ExcelBinaryWorkbook.TextStyles));
	}

	/// <summary>Returns the path of the <c>.xlsx</c> of a format's copy of the package assets: the same records, with shared strings.</summary>
	/// <param name="format">The copy's format.</param>
	/// <returns>The cached workbook's path.</returns>
	/// <exception cref="ArgumentOutOfRangeException">The format isn't a binary one.</exception>
	public static string PackageAssetsTwinPath(ExcelFileFormat format) => ExcelDataGenerator.PackageAssetsPath(PackageAssetRecords(format), ExcelStrings.Shared);

	/// <summary>Returns the path of a format's copy of the orders, written into the cache if missing.</summary>
	/// <param name="format">The format: <see cref="ExcelFileFormat.Xlsb"/> or <see cref="ExcelFileFormat.Xls"/>.</param>
	/// <returns>The cached workbook's path.</returns>
	/// <exception cref="ArgumentOutOfRangeException">The format isn't a binary one.</exception>
	public static string OrdersPath(ExcelFileFormat format)
	{
		var records = OrderRecords(format);

		return Cached($"orders-{records}-", format, () => One(ExcelBinaryWorkbook.TypedSheet(ExcelOrders.SheetName, ExcelOrders.Rows(ExcelOrders.Generate(records)), ExcelOrders.Formats)));
	}

	/// <summary>Returns the path of the <c>.xls</c> copy of the orders, written into the cache if missing: the plain file of <c>XlsPairs</c>' bench-scale pairs.</summary>
	/// <returns>The cached workbook's path.</returns>
	public static string OrdersXlsPath() => OrdersPath(ExcelFileFormat.Xls);

	/// <summary>Returns the path of the <c>.xlsx</c> of a format's copy of the orders: the same records.</summary>
	/// <param name="format">The copy's format.</param>
	/// <returns>The cached workbook's path.</returns>
	/// <exception cref="ArgumentOutOfRangeException">The format isn't a binary one.</exception>
	public static string OrdersTwinPath(ExcelFileFormat format) => ExcelDataGenerator.OrdersPath(OrderRecords(format));

	/// <summary>Returns the path of a format's workbook of the orders with two columns of formulas, 65,535 records, written into the cache if missing.</summary>
	/// <param name="format">The format: <see cref="ExcelFileFormat.Xlsb"/> or <see cref="ExcelFileFormat.Xls"/>.</param>
	/// <returns>The cached workbook's path.</returns>
	/// <exception cref="ArgumentOutOfRangeException">The format isn't a binary one.</exception>
	public static string FormulasPath(ExcelFileFormat format) =>
		Cached(
			$"orders-formulas-{XlsRecords}-",
			format,
			() => One(ExcelBinaryWorkbook.TypedSheet(ExcelOrders.SheetName, ExcelBinaryWorkbook.FormulaRows(ExcelOrders.Generate(XlsRecords)), ExcelOrders.Formats)));

	/// <summary>
	/// Returns the path of a format's workbook of worksheets <c>Sheet1</c>, <c>Sheet2</c>, ... that hold
	/// <see cref="OpenCopies"/> copies of the package assets' header and first <see cref="SheetRecords"/> records between
	/// them, as many on each (<see cref="ExcelBinaryWorkbook.CopiesSheets"/>), written into the cache if missing: whatever
	/// the sheets, the same cells and the same shared strings.
	/// </summary>
	/// <param name="format">The format: <see cref="ExcelFileFormat.Xlsb"/> or <see cref="ExcelFileFormat.Xls"/>.</param>
	/// <param name="sheets">The number of sheets, which divides <see cref="OpenCopies"/>.</param>
	/// <returns>The cached workbook's path.</returns>
	/// <exception cref="ArgumentOutOfRangeException">The format isn't a binary one, or the sheets don't divide the copies.</exception>
	public static string SheetsPath(ExcelFileFormat format, int sheets) =>
		Cached(
			$"packageassets-sheets-{sheets}of{OpenCopies}x{SheetRecords}-",
			format,
			() => (ExcelBinaryWorkbook.CopiesSheets(ExcelDataGenerator.PackageAssetRecords(SheetRecords), OpenCopies, sheets), ExcelBinaryWorkbook.TextStyles));

	/// <summary>Writes every binary workbook the benchmarks read, and the <c>.xlsx</c> twins, that the cache doesn't hold under this build's key.</summary>
	public static void Ensure()
	{
		foreach (var format in Formats)
		{
			PackageAssetsPath(format);
			PackageAssetsTwinPath(format);
			OrdersPath(format);
			OrdersTwinPath(format);
			FormulasPath(format);
			foreach (var sheets in OpenSheetCounts)
			{
				SheetsPath(format, sheets);
			}
		}
	}

	/// <summary>Returns a format's records of a data set: all of them in an <c>.xlsb</c>, the <c>.xls</c> grid's in an <c>.xls</c>.</summary>
	/// <param name="format">The format.</param>
	/// <param name="records">The data set's records, as its <c>.xlsx</c> has them.</param>
	/// <returns>The records.</returns>
	/// <exception cref="ArgumentOutOfRangeException">The format isn't a binary one.</exception>
	private static int Records(ExcelFileFormat format, int records) => format switch
	{
		ExcelFileFormat.Xlsb => records,
		ExcelFileFormat.Xls => Math.Min(records, XlsRecords),
		_ => throw new ArgumentOutOfRangeException(nameof(format), format, "Not a binary format."),
	};

	/// <summary>A workbook of one sheet.</summary>
	/// <param name="typed">The sheet and its styles.</param>
	/// <returns>The workbook's sheets and styles.</returns>
	private static (IReadOnlyList<BinarySheet> Sheets, BinaryStyles Styles) One((BinarySheet Sheet, BinaryStyles Styles) typed) => ([typed.Sheet], typed.Styles);

	/// <summary>Returns the path of a binary workbook in the cache, written into it if missing.</summary>
	/// <param name="prefix">The start of the cached file's name: the data and the row count.</param>
	/// <param name="format">The format.</param>
	/// <param name="workbook">Makes the workbook's sheets and styles, only when it is written.</param>
	/// <returns>The cached workbook's path.</returns>
	/// <exception cref="ArgumentOutOfRangeException">The format isn't a binary one.</exception>
	private static string Cached(string prefix, ExcelFileFormat format, Func<(IReadOnlyList<BinarySheet> Sheets, BinaryStyles Styles)> workbook)
	{
		var extension = format switch
		{
			ExcelFileFormat.Xlsb => ".xlsb",
			ExcelFileFormat.Xls => ".xls",
			_ => throw new ArgumentOutOfRangeException(nameof(format), format, "Not a binary format."),
		};

		return ExcelDataGenerator.CachedPath(
			prefix,
			stream =>
			{
				var (sheets, styles) = workbook();
				if (format == ExcelFileFormat.Xlsb)
				{
					ExcelBinaryWorkbook.WriteXlsb(stream, sheets, styles, CompressionLevel.Optimal);
				}
				else
				{
					ExcelBinaryWorkbook.WriteXls(stream, sheets, styles);
				}
			},
			extension);
	}
}
