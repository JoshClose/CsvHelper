using System.Reflection;
using System.Text;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Filters;
using CsvHelper.Excel;
using EdrFactory = ExcelDataReader.ExcelReaderFactory;
using SylvanExcelReader = Sylvan.Data.Excel.ExcelDataReader;
using SylvanWorkbookType = Sylvan.Data.Excel.ExcelWorkbookType;

namespace CsvHelper.Benchmarks;

/// <summary>
/// NCsvPerf's package assets data as an <c>.xlsb</c> and an <c>.xls</c> (Phase 10's step 19, lane X's half of the plan's
/// recommendation 47): a header row and 25 short text columns of shared strings, every cell in the text format, the cells
/// of <c>ExcelPackageAssetsRead</c>'s workbook with shared strings, written by <see cref="ExcelBinaryWorkbook"/>.
/// <see cref="Format"/> chooses the copy: an <c>.xlsb</c> of a million records, or an <c>.xls</c> cut to the grid's 65,535.
/// </summary>
/// <remarks>
/// <para>
/// Each category's baseline, an <c>Xlsx_</c> method, is CsvHelper.Excel's read of the copy's <c>.xlsx</c> twin, the same
/// records with shared strings (for the <c>.xlsb</c>, <c>ExcelPackageAssetsRead[Shared]</c>'s workbook), with the same
/// options, so that each ratio is what the binary format costs that read; the <c>CsvHelper_</c> methods read the copy, and
/// ExcelDataReader 3.9.0 and Sylvan.Data.Excel 0.5.8 read the copy as controls where they have the read. Every method of a
/// category gives the same result.
/// </para>
/// <list type="bullet">
/// <item><b>Rows</b>: the records counted, each row's cells decoded: the format's cell path.</item>
/// <item><b>Strings</b>: every field as a string, with the defaults.</item>
/// <item><b>Records</b>: a <see cref="PackageAsset"/> per row, through the generated mapper.</item>
/// <item><b>ToCsv</b>: <see cref="ExcelConvert.ToCsv(Stream, Stream, ExcelToCsvOptions)"/> at its defaults.</item>
/// <item><b>FillMergedCells</b>: every field as a string with <see cref="ExcelReaderOptions.FillMergedCells"/>: no range is
/// merged, so this is the walk that finds none (the <c>.xlsb</c>'s through its sheet part, the <c>.xls</c>'s through its
/// substream) and the read under a layout.</item>
/// <item><b>FormulaText</b>: every field as a string with <see cref="ExcelFormulas.FormulaText"/>: no cell has a formula, so
/// this is what the mode costs a sheet without; <c>ExcelBinaryFormulaRead</c> has the decompiler's cost.</item>
/// <item><b>Range</b>: every field as a string with a <see cref="ExcelReaderOptions.Range"/> of the whole sheet, so that each
/// cell is placed in a layout (<c>RowAssembler.PlaceCell</c>, a call a cell in a binary format).</item>
/// <item><b>SkipHiddenColumns</b>: every field as a string with <see cref="ExcelReaderOptions.SkipHiddenColumns"/>, alone and
/// with <see cref="ExcelReaderOptions.FillMergedCells"/>. No column is hidden and the <c>.xls</c> has no <c>ColInfo</c> and no
/// <c>DxGCol</c>, as Excel's own files often haven't, so each <c>.xls</c> reader looks for a <c>DxGCol</c> to the substream's
/// end and seeks back: the sheet is read twice, and four times with the merged walk (step 13's record).</item>
/// </list>
/// <para>
/// The MB/s column is of the same data as CSV, as in the other Excel benchmarks: a million records, or 65,535.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
[FixedInvocations("Format=Xls", "Sylvan_Rows", "Sylvan_Strings", "Sylvan_Records")]
public class ExcelBinaryPackageAssetsRead : ReadBenchmarkBase
{
	/// <summary>The options of the FillMergedCells category.</summary>
	private static readonly ExcelReaderOptions FillMerged = new() { FillMergedCells = true };

	/// <summary>The options of the FormulaText category.</summary>
	private static readonly ExcelReaderOptions FormulaText = new() { Formulas = ExcelFormulas.FormulaText };

	/// <summary>The options of the SkipHiddenColumns category's first methods.</summary>
	private static readonly ExcelReaderOptions SkipHidden = new() { SkipHiddenColumns = true };

	/// <summary>The options of <see cref="CsvHelper_SkipHiddenAndFill"/>.</summary>
	private static readonly ExcelReaderOptions SkipHiddenAndFill = new() { SkipHiddenColumns = true, FillMergedCells = true };

	/// <summary>The binary copy.</summary>
	private byte[] workbook = [];

	/// <summary>The copy's <c>.xlsx</c> twin.</summary>
	private byte[] twin = [];

	/// <summary>The options of the Range category: the header and every record of the sheet.</summary>
	private ExcelReaderOptions range = ExcelReaderOptions.Default;

	/// <summary>Gets or sets the copy's format: <see cref="ExcelFileFormat.Xlsb"/> or <see cref="ExcelFileFormat.Xls"/>.</summary>
	[Params(ExcelFileFormat.Xlsb, ExcelFileFormat.Xls)]
	public ExcelFileFormat Format { get; set; }

	/// <inheritdoc/>
	protected override string Generate() => ExcelDataGenerator.PackageAssetsCsv(ExcelBinaryData.PackageAssetRecords(Format));

	/// <inheritdoc/>
	protected override void AfterSetup()
	{
		// ExcelDataReader needs the code pages on .NET, which has only the UTF encodings built in.
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

		workbook = File.ReadAllBytes(ExcelBinaryData.PackageAssetsPath(Format));
		twin = File.ReadAllBytes(ExcelBinaryData.PackageAssetsTwinPath(Format));
		var lastColumn = ExcelTextWorkbook.ColumnName(DataGenerator.PackageAssetHeader.Length - 1);
		range = new ExcelReaderOptions { Range = $"A1:{lastColumn}{ExcelBinaryData.PackageAssetRecords(Format) + 1}" };

		// The CSV's bytes are kept for the MB/s column; its string isn't needed.
		Text = "";
	}

	// ----- Rows -----

	/// <summary>CsvHelper.Excel over the <c>.xlsx</c> twin: counts the records after the header.</summary>
	/// <returns>The number of records.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Rows")]
	public int Xlsx_Rows() => BinaryReads.Rows(ExcelReader.Create(NewTwinStream()));

	/// <summary>CsvHelper.Excel over the copy: counts the records after the header.</summary>
	/// <returns>The number of records.</returns>
	[Benchmark]
	[BenchmarkCategory("Rows")]
	public int CsvHelper_Rows() => BinaryReads.Rows(ExcelReader.Create(NewWorkbookStream()));

	/// <summary>ExcelDataReader over the copy: counts the rows after the header row, which it returns as the first.</summary>
	/// <returns>The number of records.</returns>
	[Benchmark]
	[BenchmarkCategory("Rows")]
	public int ExcelDataReader_Rows()
	{
		using var reader = EdrFactory.CreateReader(NewWorkbookStream());
		var n = -1;
		while (reader.Read())
		{
			n++;
		}

		return n;
	}

	/// <summary>Sylvan.Data.Excel over the copy: counts the rows. It reads the header row when it opens.</summary>
	/// <returns>The number of records.</returns>
	[Benchmark]
	[BenchmarkCategory("Rows")]
	public int Sylvan_Rows()
	{
		using var reader = SylvanExcelReader.Create(NewWorkbookStream(), BinaryReads.SylvanType(Format));
		var n = 0;
		while (reader.Read())
		{
			n++;
		}

		return n;
	}

	// ----- Strings -----

	/// <summary>CsvHelper.Excel over the <c>.xlsx</c> twin: every field as a string.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Strings")]
	public long Xlsx_Strings() => BinaryReads.Strings(ExcelReader.Create(NewTwinStream()));

	/// <summary>CsvHelper.Excel over the copy: every field as a string, with the defaults, which pool strings.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark]
	[BenchmarkCategory("Strings")]
	public long CsvHelper_Strings() => BinaryReads.Strings(ExcelReader.Create(NewWorkbookStream()));

	/// <summary>ExcelDataReader over the copy: every field as a string, after the header row.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark]
	[BenchmarkCategory("Strings")]
	public long ExcelDataReader_Strings()
	{
		using var reader = EdrFactory.CreateReader(NewWorkbookStream());
		reader.Read();

		var total = 0L;
		while (reader.Read())
		{
			for (var i = 0; i < reader.FieldCount; i++)
			{
				total += reader.GetString(i)?.Length ?? 0;
			}
		}

		return total;
	}

	/// <summary>Sylvan.Data.Excel over the copy: every field as a string.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark]
	[BenchmarkCategory("Strings")]
	public long Sylvan_Strings()
	{
		using var reader = SylvanExcelReader.Create(NewWorkbookStream(), BinaryReads.SylvanType(Format));
		var total = 0L;
		while (reader.Read())
		{
			for (var i = 0; i < reader.FieldCount; i++)
			{
				total += reader.GetString(i).Length;
			}
		}

		return total;
	}

	// ----- Records -----

	/// <summary>CsvHelper.Excel over the <c>.xlsx</c> twin: the records, through the mapper generated for <see cref="PackageAsset"/>.</summary>
	/// <returns>The records.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Records")]
	public List<PackageAsset> Xlsx_Records() => BinaryReads.Records(ExcelReader.Create(NewTwinStream()));

	/// <summary>CsvHelper.Excel over the copy: the records, through the mapper generated for <see cref="PackageAsset"/>.</summary>
	/// <returns>The records.</returns>
	[Benchmark]
	[BenchmarkCategory("Records")]
	public List<PackageAsset> CsvHelper_Records() => BinaryReads.Records(ExcelReader.Create(NewWorkbookStream()));

	/// <summary>ExcelDataReader over the copy: a record per row after the header row, from its strings.</summary>
	/// <returns>The records.</returns>
	[Benchmark]
	[BenchmarkCategory("Records")]
	public List<PackageAsset> ExcelDataReader_Records()
	{
		using var reader = EdrFactory.CreateReader(NewWorkbookStream());
		reader.Read();

		var list = new List<PackageAsset>();
		var source = new ExcelDataReaderSource(reader);
		while (reader.Read())
		{
			list.Add(PackageAsset.Create(ref source));
		}

		return list;
	}

	/// <summary>Sylvan.Data.Excel over the copy: a record per row, from its strings.</summary>
	/// <returns>The records.</returns>
	[Benchmark]
	[BenchmarkCategory("Records")]
	public List<PackageAsset> Sylvan_Records()
	{
		using var reader = SylvanExcelReader.Create(NewWorkbookStream(), BinaryReads.SylvanType(Format));
		var list = new List<PackageAsset>();
		var source = new SylvanExcelSource(reader);
		while (reader.Read())
		{
			list.Add(PackageAsset.Create(ref source));
		}

		return list;
	}

	// ----- ToCsv -----

	/// <summary>CsvHelper.Excel over the <c>.xlsx</c> twin: <see cref="ExcelConvert.ToCsv(Stream, Stream, ExcelToCsvOptions)"/>.</summary>
	/// <returns>The bytes written.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("ToCsv")]
	public long Xlsx_ToCsv() => BinaryReads.ToCsv(NewTwinStream());

	/// <summary>CsvHelper.Excel over the copy: <see cref="ExcelConvert.ToCsv(Stream, Stream, ExcelToCsvOptions)"/>.</summary>
	/// <returns>The bytes written.</returns>
	[Benchmark]
	[BenchmarkCategory("ToCsv")]
	public long CsvHelper_ToCsv() => BinaryReads.ToCsv(NewWorkbookStream());

	// ----- FillMergedCells -----

	/// <summary>CsvHelper.Excel over the <c>.xlsx</c> twin: every field as a string, with merged cells filled.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("FillMergedCells")]
	public long Xlsx_FillMergedCells() => BinaryReads.Strings(ExcelReader.Create(NewTwinStream(), FillMerged));

	/// <summary>CsvHelper.Excel over the copy: every field as a string, with merged cells filled.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark]
	[BenchmarkCategory("FillMergedCells")]
	public long CsvHelper_FillMergedCells() => BinaryReads.Strings(ExcelReader.Create(NewWorkbookStream(), FillMerged));

	// ----- FormulaText -----

	/// <summary>CsvHelper.Excel over the <c>.xlsx</c> twin: every field as a string, formulas read as their text.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("FormulaText")]
	public long Xlsx_FormulaText() => BinaryReads.Strings(ExcelReader.Create(NewTwinStream(), FormulaText));

	/// <summary>CsvHelper.Excel over the copy: every field as a string, formulas read as their text.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark]
	[BenchmarkCategory("FormulaText")]
	public long CsvHelper_FormulaText() => BinaryReads.Strings(ExcelReader.Create(NewWorkbookStream(), FormulaText));

	// ----- Range -----

	/// <summary>CsvHelper.Excel over the <c>.xlsx</c> twin: every field as a string, through a range of the whole sheet.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Range")]
	public long Xlsx_Range() => BinaryReads.Strings(ExcelReader.Create(NewTwinStream(), range));

	/// <summary>CsvHelper.Excel over the copy: every field as a string, through a range of the whole sheet.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark]
	[BenchmarkCategory("Range")]
	public long CsvHelper_Range() => BinaryReads.Strings(ExcelReader.Create(NewWorkbookStream(), range));

	// ----- SkipHiddenColumns -----

	/// <summary>CsvHelper.Excel over the <c>.xlsx</c> twin: every field as a string, without hidden columns.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("SkipHiddenColumns")]
	public long Xlsx_SkipHiddenColumns() => BinaryReads.Strings(ExcelReader.Create(NewTwinStream(), SkipHidden));

	/// <summary>CsvHelper.Excel over the copy: every field as a string, without hidden columns; an <c>.xls</c>'s sheet is read twice.</summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark]
	[BenchmarkCategory("SkipHiddenColumns")]
	public long CsvHelper_SkipHiddenColumns() => BinaryReads.Strings(ExcelReader.Create(NewWorkbookStream(), SkipHidden));

	/// <summary>
	/// CsvHelper.Excel over the copy: every field as a string, without hidden columns and with merged cells filled; an
	/// <c>.xls</c>'s sheet is read four times, the merged walk's look and the reader's each reading to its end.
	/// </summary>
	/// <returns>The total length of the strings.</returns>
	[Benchmark]
	[BenchmarkCategory("SkipHiddenColumns")]
	public long CsvHelper_SkipHiddenAndFill() => BinaryReads.Strings(ExcelReader.Create(NewWorkbookStream(), SkipHiddenAndFill));

	/// <summary>Returns a new stream over the copy.</summary>
	/// <returns>The stream, read-only.</returns>
	private MemoryStream NewWorkbookStream() => new(workbook, writable: false);

	/// <summary>Returns a new stream over the <c>.xlsx</c> twin.</summary>
	/// <returns>The stream, read-only.</returns>
	private MemoryStream NewTwinStream() => new(twin, writable: false);
}

/// <summary>
/// <see cref="OrderRecord"/>'s orders as an <c>.xlsb</c> and an <c>.xls</c> (Phase 10's step 19, lane X's half of the plan's
/// recommendation 47): a header row and rows of numbers, dates, booleans and shared strings, the cells of
/// <c>ExcelOrdersRead</c>'s workbook, written by <see cref="ExcelBinaryWorkbook"/>. <see cref="Format"/> chooses the copy:
/// an <c>.xlsb</c> of a million orders, or an <c>.xls</c> cut to the grid's 65,535.
/// </summary>
/// <remarks>
/// <para>
/// Each category's baseline, an <c>Xlsx_</c> method, is CsvHelper.Excel's read of the copy's <c>.xlsx</c> twin (for the
/// <c>.xlsb</c>, <c>ExcelOrdersRead</c>'s workbook), so that each ratio is what the binary format costs that read; the
/// <c>CsvHelper_</c> methods read the copy, and ExcelDataReader 3.9.0 and Sylvan.Data.Excel 0.5.8 read the copy as controls
/// where they have the read (Sylvan the <c>.xlsb</c> alone, below). Every method of a category gives the same result.
/// </para>
/// <para>
/// <b>Sylvan at <c>.xls</c>:</b> left out (<see cref="Sylvan_Records"/> and <see cref="Sylvan_Values"/> run at <c>Format=Xlsb</c> alone, <see cref="FormatsAttribute"/>; the user's decision of 2026-12-02).
/// Sylvan.Data.Excel 0.5.8 throws <see cref="IndexOutOfRangeException"/> in <c>XlsWorkbookReader.ParseBoolErr</c> partway
/// through the <c>.xls</c> copies: after 41,211 of the orders' rows, and after 18,941 of the formulas' workbook's. Their
/// <c>BoolErr</c> records are the 8 bytes [MS-XLS] gives them; that Sylvan reads 10 bytes of one, 2 past its end, is
/// inferred (from its source's <c>ParseBoolErr</c>, three <c>UInt16</c>s and an <c>Int32</c>). ExcelDataReader and
/// CsvHelper.Excel read both copies whole, and Sylvan reads every <c>.xlsb</c> and the package assets' <c>.xls</c>, which has
/// no booleans.
/// </para>
/// <list type="bullet">
/// <item><b>Records</b>: an <see cref="OrderRecord"/> per row: through the generated mapper, or the typed getters.</item>
/// <item><b>Values</b>: every field through its typed getter, folded into a checksum.</item>
/// <item><b>Strings</b>: every field as text, the fields with text counted. A binary format's number reads as its shortest
/// round trip, where the <c>.xlsx</c> holds Excel's 15 or 17 digits (decision 27), so the texts' lengths differ, and a count
/// is what both give.</item>
/// <item><b>ToCsv</b>: <see cref="ExcelConvert.ToCsv(Stream, Stream, ExcelToCsvOptions)"/> at its defaults, which rounds
/// numbers to 15 significant digits in both, each in its stored text's notation: a Weight below 0.1 is
/// <c>5.74471429257873E-2</c> from the twin's 17 digits and <c>0.0574471429257873</c> from the copy's shortest text, so the
/// CSVs' sizes differ by a byte a such field. <see cref="QuickRunner.Verify"/> compares this category by value
/// (<see cref="ICsvKeeper"/>, the user's decision of 2026-12-02): each field that reads as a number as that number.</item>
/// </list>
/// <para>
/// The MB/s column is of the same orders as CSV, as in the other Excel benchmarks: a million orders, or 65,535.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
[Config(typeof(FormatsConfig))]
[FixedInvocations("Format=Xls")]
public class ExcelBinaryOrdersRead : ReadBenchmarkBase, ICsvKeeper
{
	/// <summary>The binary copy.</summary>
	private byte[] workbook = [];

	/// <summary>The copy's <c>.xlsx</c> twin.</summary>
	private byte[] twin = [];

	/// <summary>Gets or sets the copy's format: <see cref="ExcelFileFormat.Xlsb"/> or <see cref="ExcelFileFormat.Xls"/>.</summary>
	[Params(ExcelFileFormat.Xlsb, ExcelFileFormat.Xls)]
	public ExcelFileFormat Format { get; set; }

	/// <inheritdoc/>
	public bool KeepCsv { get; set; }

	/// <inheritdoc/>
	public byte[] KeptCsv { get; private set; } = [];

	/// <inheritdoc/>
	protected override string Generate() => ExcelDataGenerator.OrdersCsv(ExcelBinaryData.OrderRecords(Format));

	/// <inheritdoc/>
	protected override void AfterSetup()
	{
		// ExcelDataReader needs the code pages on .NET, which has only the UTF encodings built in.
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

		workbook = File.ReadAllBytes(ExcelBinaryData.OrdersPath(Format));
		twin = File.ReadAllBytes(ExcelBinaryData.OrdersTwinPath(Format));

		// The CSV's bytes are kept for the MB/s column; its string isn't needed.
		Text = "";
	}

	// ----- Records -----

	/// <summary>CsvHelper.Excel over the <c>.xlsx</c> twin: the orders, through the mapper generated for <see cref="OrderRecord"/>.</summary>
	/// <returns>The orders.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Records")]
	public List<OrderRecord> Xlsx_Records() => BinaryReads.Orders(ExcelReader.Create(NewTwinStream()));

	/// <summary>CsvHelper.Excel over the copy: the orders, through the mapper generated for <see cref="OrderRecord"/>.</summary>
	/// <returns>The orders.</returns>
	[Benchmark]
	[BenchmarkCategory("Records")]
	public List<OrderRecord> CsvHelper_Records() => BinaryReads.Orders(ExcelReader.Create(NewWorkbookStream()));

	/// <summary>ExcelDataReader over the copy: an order per row after the header row, from its typed getters.</summary>
	/// <returns>The orders.</returns>
	[Benchmark]
	[BenchmarkCategory("Records")]
	public List<OrderRecord> ExcelDataReader_Records()
	{
		using var reader = EdrFactory.CreateReader(NewWorkbookStream());
		reader.Read();

		var list = new List<OrderRecord>();
		var source = new ExcelDataReaderOrderSource(reader);
		while (reader.Read())
		{
			list.Add(BinaryReads.Order(ref source));
		}

		return list;
	}

	/// <summary>Sylvan.Data.Excel over the <c>.xlsb</c> copy: an order per row, from its typed getters (not the <c>.xls</c>: the class's remarks).</summary>
	/// <returns>The orders.</returns>
	[Benchmark]
	[BenchmarkCategory("Records")]
	[Formats(ExcelFileFormat.Xlsb)]
	public List<OrderRecord> Sylvan_Records()
	{
		using var reader = SylvanExcelReader.Create(NewWorkbookStream(), BinaryReads.SylvanType(Format));
		var list = new List<OrderRecord>();
		var source = new SylvanOrderSource(reader);
		while (reader.Read())
		{
			list.Add(BinaryReads.Order(ref source));
		}

		return list;
	}

	// ----- Values -----

	/// <summary>CsvHelper.Excel over the <c>.xlsx</c> twin: every field through <see cref="CsvReader.Parse{T}(int)"/>, the strings through <c>GetString</c>.</summary>
	/// <returns>The checksum of the values.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Values")]
	public long Xlsx_Values() => BinaryReads.Values(ExcelReader.Create(NewTwinStream()));

	/// <summary>CsvHelper.Excel over the copy: every field through <see cref="CsvReader.Parse{T}(int)"/>, the strings through <c>GetString</c>.</summary>
	/// <returns>The checksum of the values.</returns>
	[Benchmark]
	[BenchmarkCategory("Values")]
	public long CsvHelper_Values() => BinaryReads.Values(ExcelReader.Create(NewWorkbookStream()));

	/// <summary>ExcelDataReader over the copy: every field through its typed getter, after the header row.</summary>
	/// <returns>The checksum of the values.</returns>
	[Benchmark]
	[BenchmarkCategory("Values")]
	public long ExcelDataReader_Values()
	{
		using var reader = EdrFactory.CreateReader(NewWorkbookStream());
		reader.Read();

		var checksum = 0L;
		var source = new ExcelDataReaderOrderSource(reader);
		while (reader.Read())
		{
			checksum = BinaryReads.Fold(checksum, ref source);
		}

		return checksum;
	}

	/// <summary>Sylvan.Data.Excel over the <c>.xlsb</c> copy: every field through its typed getter (not the <c>.xls</c>: the class's remarks).</summary>
	/// <returns>The checksum of the values.</returns>
	[Benchmark]
	[BenchmarkCategory("Values")]
	[Formats(ExcelFileFormat.Xlsb)]
	public long Sylvan_Values()
	{
		using var reader = SylvanExcelReader.Create(NewWorkbookStream(), BinaryReads.SylvanType(Format));
		var checksum = 0L;
		var source = new SylvanOrderSource(reader);
		while (reader.Read())
		{
			checksum = BinaryReads.Fold(checksum, ref source);
		}

		return checksum;
	}

	// ----- Strings -----

	/// <summary>CsvHelper.Excel over the <c>.xlsx</c> twin: every field as text, through <see cref="CsvReader.GetString(int)"/>.</summary>
	/// <returns>The fields with text.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Strings")]
	public long Xlsx_Strings() => BinaryReads.Texts(ExcelReader.Create(NewTwinStream()));

	/// <summary>
	/// CsvHelper.Excel over the copy: every field as text, through <see cref="CsvReader.GetString(int)"/>; a number not
	/// whole is formatted as its shortest round trip.
	/// </summary>
	/// <returns>The fields with text.</returns>
	[Benchmark]
	[BenchmarkCategory("Strings")]
	public long CsvHelper_Strings() => BinaryReads.Texts(ExcelReader.Create(NewWorkbookStream()));

	// ----- ToCsv -----

	/// <summary>CsvHelper.Excel over the <c>.xlsx</c> twin: <see cref="ExcelConvert.ToCsv(Stream, Stream, ExcelToCsvOptions)"/>.</summary>
	/// <returns>The bytes written.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("ToCsv")]
	public long Xlsx_ToCsv() => ToCsv(NewTwinStream());

	/// <summary>CsvHelper.Excel over the copy: <see cref="ExcelConvert.ToCsv(Stream, Stream, ExcelToCsvOptions)"/>.</summary>
	/// <returns>The bytes written.</returns>
	[Benchmark]
	[BenchmarkCategory("ToCsv")]
	public long CsvHelper_ToCsv() => ToCsv(NewWorkbookStream());

	/// <summary>
	/// Converts a workbook to CSV: written to a stream that counts and drops its bytes, as the benchmarks measure it, or,
	/// with <see cref="KeepCsv"/>, kept in <see cref="KeptCsv"/> as well.
	/// </summary>
	/// <param name="workbook">The workbook's stream.</param>
	/// <returns>The bytes written.</returns>
	private long ToCsv(Stream workbook)
	{
		if (!KeepCsv)
		{
			return BinaryReads.ToCsv(workbook);
		}

		var output = new CountingStream(true);
		ExcelConvert.ToCsv(workbook, output);
		KeptCsv = output.Kept;

		return output.Count;
	}

	/// <summary>Returns a new stream over the copy.</summary>
	/// <returns>The stream, read-only.</returns>
	private MemoryStream NewWorkbookStream() => new(workbook, writable: false);

	/// <summary>Returns a new stream over the <c>.xlsx</c> twin.</summary>
	/// <returns>The stream, read-only.</returns>
	private MemoryStream NewTwinStream() => new(twin, writable: false);
}

/// <summary>
/// A benchmark class whose <c>ToCsv</c> category <see cref="QuickRunner.Verify"/> compares by value: it keeps each
/// conversion's CSV when asked, and verify describes it with each field that reads as a number as that number, whatever
/// its notation (<c>5.74471429257873E-2</c> and <c>0.0574471429257873</c> alike), so that two conversions agree when their
/// numbers do and differ when a number does (the user's decision of 2026-12-02, for <see cref="ExcelBinaryOrdersRead"/>).
/// </summary>
internal interface ICsvKeeper
{
	/// <summary>Gets or sets whether a conversion keeps the CSV it writes, for <see cref="QuickRunner.Verify"/>; off for BenchmarkDotNet.</summary>
	bool KeepCsv { get; set; }

	/// <summary>Gets the CSV the last conversion wrote with <see cref="KeepCsv"/> on; empty before one.</summary>
	byte[] KeptCsv { get; }
}

/// <summary>The reads the binary formats' benchmarks share: each takes a reader it disposes, or a workbook's stream.</summary>
internal static class BinaryReads
{
	/// <summary>Sylvan.Data.Excel's type of a binary workbook.</summary>
	/// <param name="format">The format: <see cref="ExcelFileFormat.Xlsb"/> or <see cref="ExcelFileFormat.Xls"/>.</param>
	/// <returns>The type.</returns>
	/// <exception cref="ArgumentOutOfRangeException">The format isn't a binary one.</exception>
	public static SylvanWorkbookType SylvanType(ExcelFileFormat format) => format switch
	{
		ExcelFileFormat.Xlsb => SylvanWorkbookType.ExcelBinary,
		ExcelFileFormat.Xls => SylvanWorkbookType.Excel,
		_ => throw new ArgumentOutOfRangeException(nameof(format), format, "Not a binary format."),
	};

	/// <summary>Counts a reader's records.</summary>
	/// <param name="reader">The reader, which this disposes.</param>
	/// <returns>The records.</returns>
	public static int Rows(CsvReader reader)
	{
		using (reader)
		{
			var n = 0;
			while (reader.Read())
			{
				n++;
			}

			return n;
		}
	}

	/// <summary>Reads every field of a reader's records as a string.</summary>
	/// <param name="reader">The reader, which this disposes.</param>
	/// <returns>The total length of the strings.</returns>
	public static long Strings(CsvReader reader)
	{
		using (reader)
		{
			var total = 0L;
			while (reader.Read())
			{
				for (var i = 0; i < reader.FieldCount; i++)
				{
					total += reader.GetString(i).Length;
				}
			}

			return total;
		}
	}

	/// <summary>Reads every field of a reader's records as a string, and counts those with text.</summary>
	/// <param name="reader">The reader, which this disposes.</param>
	/// <returns>The fields with text.</returns>
	public static long Texts(CsvReader reader)
	{
		using (reader)
		{
			var count = 0L;
			while (reader.Read())
			{
				for (var i = 0; i < reader.FieldCount; i++)
				{
					if (reader.GetString(i).Length > 0)
					{
						count++;
					}
				}
			}

			return count;
		}
	}

	/// <summary>Reads a reader's records as package assets, through the generated mapper.</summary>
	/// <param name="reader">The reader, which this disposes.</param>
	/// <returns>The records.</returns>
	public static List<PackageAsset> Records(CsvReader reader)
	{
		using (reader)
		{
			return reader.GetRecords<PackageAsset>().ToList();
		}
	}

	/// <summary>Reads a reader's records as orders, through the generated mapper.</summary>
	/// <param name="reader">The reader, which this disposes.</param>
	/// <returns>The orders.</returns>
	public static List<OrderRecord> Orders(CsvReader reader)
	{
		using (reader)
		{
			return reader.GetRecords<OrderRecord>().ToList();
		}
	}

	/// <summary>Folds every field of a reader's orders through <see cref="CsvReader.Parse{T}(int)"/> into a checksum.</summary>
	/// <param name="reader">The reader, which this disposes.</param>
	/// <returns>The checksum.</returns>
	public static long Values(CsvReader reader)
	{
		using (reader)
		{
			var checksum = 0L;
			var source = new CsvOrderSource(reader);
			while (reader.Read())
			{
				checksum = Fold(checksum, ref source);
			}

			return checksum;
		}
	}

	/// <summary>Converts a workbook to CSV, written to a stream that counts and drops its bytes.</summary>
	/// <param name="workbook">The workbook's stream.</param>
	/// <returns>The bytes written.</returns>
	public static long ToCsv(Stream workbook)
	{
		var output = new CountingStream(false);
		ExcelConvert.ToCsv(workbook, output);

		return output.Count;
	}

	/// <summary>Builds an order from a row's typed values, as <c>ExcelOrdersRead</c> builds one.</summary>
	/// <typeparam name="TSource">The reader's source.</typeparam>
	/// <param name="source">The source, on a row.</param>
	/// <returns>The order.</returns>
	public static OrderRecord Order<TSource>(ref TSource source)
		where TSource : struct, IOrderSource
	{
		return new OrderRecord
		{
			Id = source.GetInt32(0),
			CustomerId = source.GetGuid(1),
			Customer = source.GetString(2),
			OrderDate = source.GetDateTime(3),
			ShippedAt = source.GetDateTimeOffset(4),
			Total = source.GetDecimal(5),
			Weight = source.GetDouble(6),
			Quantity = source.GetInt32(7),
			Paid = source.GetBoolean(8),
			Status = source.GetString(9),
			Sku = source.GetInt64(10),
			Notes = source.GetString(11),
		};
	}

	/// <summary>
	/// Folds a row's typed values into a checksum, as <c>ExcelOrdersRead</c> folds them: the numbers, the dates' ticks, and
	/// the strings' lengths.
	/// </summary>
	/// <typeparam name="TSource">The reader's source.</typeparam>
	/// <param name="checksum">The checksum so far.</param>
	/// <param name="source">The source, on a row.</param>
	/// <returns>The checksum with the row.</returns>
	public static long Fold<TSource>(long checksum, ref TSource source)
		where TSource : struct, IOrderSource
	{
		unchecked
		{
			checksum = (checksum * 31) + source.GetInt32(0);
			checksum = (checksum * 31) + source.GetGuid(1).GetHashCode();
			checksum = (checksum * 31) + source.GetString(2).Length;
			checksum = (checksum * 31) + source.GetDateTime(3).Ticks;
			checksum = (checksum * 31) + source.GetDateTimeOffset(4).UtcTicks;
			checksum = (checksum * 31) + decimal.ToOACurrency(source.GetDecimal(5));
			checksum = (checksum * 31) + BitConverter.DoubleToInt64Bits(source.GetDouble(6));
			checksum = (checksum * 31) + source.GetInt32(7);
			checksum = (checksum * 31) + (source.GetBoolean(8) ? 1 : 0);
			checksum = (checksum * 31) + source.GetString(9).Length;
			checksum = (checksum * 31) + source.GetInt64(10);
			checksum = (checksum * 31) + source.GetString(11).Length;
		}

		return checksum;
	}
}

/// <summary>
/// The values of its class's <c>Format</c> parameter a benchmark runs at, when not every one: BenchmarkDotNet leaves out
/// its other cases (<see cref="FormatsConfig"/>), and so do <see cref="QuickRunner"/>'s runs and verify.
/// </summary>
/// <param name="formats">The formats it runs at.</param>
[AttributeUsage(AttributeTargets.Method)]
public sealed class FormatsAttribute(params ExcelFileFormat[] formats) : Attribute
{
	/// <summary>Gets the formats the benchmark runs at.</summary>
	public IReadOnlyList<ExcelFileFormat> Formats { get; } = formats;

	/// <summary>Whether a benchmark runs at a value of its class's <c>Format</c> parameter.</summary>
	/// <param name="method">The benchmark.</param>
	/// <param name="format">The parameter's value, or <see langword="null"/> when its class has none.</param>
	/// <returns>Whether it runs: always without the attribute or the parameter, else at the formats the attribute names.</returns>
	public static bool Runs(MethodInfo method, object? format) =>
		method.GetCustomAttribute<FormatsAttribute>() is not { } formats || format is not ExcelFileFormat value || formats.Formats.Contains(value);

	/// <summary>Whether a benchmark runs on an instance of its class, as the instance's <c>Format</c> parameter is set.</summary>
	/// <param name="method">The benchmark.</param>
	/// <param name="instance">The instance, its parameters set.</param>
	/// <returns>Whether it runs.</returns>
	public static bool RunsOn(MethodInfo method, object instance) => Runs(method, instance.GetType().GetProperty("Format")?.GetValue(instance));
}

/// <summary>
/// The configuration of a class whose benchmarks run at some of its formats (<see cref="FormatsAttribute"/>): a filter that
/// leaves out each case of a benchmark at a format it doesn't run at, so that BenchmarkDotNet neither lists nor runs it.
/// </summary>
public sealed class FormatsConfig : ManualConfig
{
	/// <summary>Initializes a new instance of the <see cref="FormatsConfig"/> class, with the filter.</summary>
	public FormatsConfig()
	{
		AddFilter(new SimpleFilter(benchmark => FormatsAttribute.Runs(
			benchmark.Descriptor.WorkloadMethod,
			benchmark.Parameters.Items.FirstOrDefault(p => p.Name == "Format")?.Value)));
	}
}
