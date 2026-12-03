using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using CsvHelper.Excel;

namespace CsvHelper.Benchmarks;

/// <summary>
/// What a binary workbook's open costs a sheet (Phase 10's step 19, lane X's half of the plan's recommendation 47; step 12's
/// record): workbooks of the same 64 copies of the package assets' header and first 1,000 records (64,064 rows), on one
/// sheet or on <see cref="Sheets"/> sheets of a copy each, opened and their sheets listed. An <c>.xls</c>'s open reads each
/// worksheet's <c>WsBool</c>, to tell a dialog sheet: a seek to its substream and a refill of the records' window, 64 KB of
/// the stream, a worksheet; an <c>.xlsb</c>'s reads no sheet part. A smaller first window for the walk is step 12's
/// candidate.
/// </summary>
/// <remarks>
/// <para>
/// <b>Open</b>, both methods' result the sheets listed: <see cref="Xlsb_Open"/>, the baseline, and <see cref="Xls_Open"/>,
/// each <see cref="ExcelWorkbook.Open(Stream, ExcelReaderOptions?, bool)"/> and its dispose.
/// </para>
/// <para>
/// <b>Each figure.</b> At one sheet, each method's time is its open of a workbook of that size: for the <c>.xls</c> (about
/// 16 MB) the compound file's header and FAT, one entry a sector of the file, and the <c>Workbook</c> stream's chain, a step
/// a sector, then the globals (the <c>SST</c>'s records passed over, its strings loaded at a sheet's read) and one walk; for
/// the <c>.xlsb</c> the zip's central directory, read whole, the workbook part and its relationships. At 64 sheets the
/// cells, the strings and so the <c>SST</c> are the same, byte for byte, and the streams' sizes within the 63 more sheets'
/// few records (<c>BOF</c>, <c>WsBool</c>, <c>Dimensions</c>, <c>Window2</c>, <c>EOF</c> and the like), so that each
/// method's time less its time at one sheet, over 63, is its open's cost a sheet alone: the <c>.xls</c>'s walk (a seek and
/// a 64 KB refill), a <c>BoundSheet8</c> and a listed sheet; the <c>.xlsb</c>'s <c>BrtBundleSh</c>, relationship, the
/// central directory's entry and a listed sheet. The stream's size, which the open reads a FAT entry and a chain step for
/// each sector of, is in both figures alike and out of the difference.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
public class ExcelBinaryOpen
{
	/// <summary>The <c>.xlsb</c>.</summary>
	private byte[] xlsb = [];

	/// <summary>The <c>.xls</c>.</summary>
	private byte[] xls = [];

	/// <summary>Gets the sheet counts the workbooks have: <see cref="ExcelBinaryData.OpenSheetCounts"/>.</summary>
	public static IEnumerable<int> SheetCounts => ExcelBinaryData.OpenSheetCounts;

	/// <summary>Gets or sets the workbooks' sheets.</summary>
	[ParamsSource(nameof(SheetCounts))]
	public int Sheets { get; set; }

	/// <summary>Reads the workbooks from the cache.</summary>
	[GlobalSetup]
	public void Setup()
	{
		xlsb = File.ReadAllBytes(ExcelBinaryData.SheetsPath(ExcelFileFormat.Xlsb, Sheets));
		xls = File.ReadAllBytes(ExcelBinaryData.SheetsPath(ExcelFileFormat.Xls, Sheets));
	}

	/// <summary>The <c>.xlsb</c> opened, and its sheets listed.</summary>
	/// <returns>The sheets.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Open")]
	public int Xlsb_Open() => Open(xlsb);

	/// <summary>The <c>.xls</c> opened, each worksheet's <c>WsBool</c> read, and its sheets listed.</summary>
	/// <returns>The sheets.</returns>
	[Benchmark]
	[BenchmarkCategory("Open")]
	public int Xls_Open() => Open(xls);

	/// <summary>Opens a workbook and lists its sheets.</summary>
	/// <param name="workbook">The workbook's bytes.</param>
	/// <returns>The sheets.</returns>
	private static int Open(byte[] workbook)
	{
		using var opened = ExcelWorkbook.Open(new MemoryStream(workbook, writable: false));

		return opened.Sheets.Count;
	}
}
