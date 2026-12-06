using System.Text;
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Configs;
using CsvHelper.Excel;
using EdrFactory = ExcelDataReader.ExcelReaderFactory;
using SylvanExcelReader = Sylvan.Data.Excel.ExcelDataReader;

namespace CsvHelper.Benchmarks;

/// <summary>
/// What the formula decompiler costs a binary workbook's read (Phase 10's step 19, lane X's half of the plan's
/// recommendation 47, the read the design's list hadn't): the orders at 65,535 records with two columns of formulas
/// (<see cref="ExcelBinaryWorkbook.FormulaRows"/>), 131,070 formulas, as an <c>.xlsb</c> and an <c>.xls</c>
/// (<see cref="Format"/>), read with each formula's saved value and as its text.
/// </summary>
/// <remarks>
/// <para>
/// <b>Formulas</b>, every method's result the fields with a value, the same for all: <see cref="CsvHelper_CachedValues"/>,
/// the baseline, every field as a string with the defaults, a formula's saved number; <see cref="CsvHelper_FormulaText"/>,
/// the same with <see cref="ExcelFormulas.FormulaText"/>, each formula's tokens decompiled into its text: <c>Taxed</c>'s,
/// <c>=ROUND(F2*1.2,2)</c>, its cell's own, and <c>Weighted</c>'s, <c>=G2*H2</c>, one shared formula moved to each cell. Their
/// difference is the decompiler's cost, and the reading of the formulas' tokens and groups, beside the number's text it
/// saves. ExcelDataReader 3.9.0 and Sylvan.Data.Excel 0.5.8 read the saved values, as controls (Sylvan the <c>.xlsb</c>
/// alone, below).
/// </para>
/// <para>
/// <b>Sylvan at <c>.xls</c>:</b> left out (<see cref="Sylvan_CachedValues"/> runs at <c>Format=Xlsb</c> alone, <see cref="FormatsAttribute"/>; the user's decision of 2026-12-02).
/// Sylvan.Data.Excel 0.5.8 throws <see cref="IndexOutOfRangeException"/> in <c>XlsWorkbookReader.ParseBoolErr</c> partway
/// through the <c>.xls</c> copies: after 41,211 of the orders' rows, and after 18,941 of the formulas' workbook's. Their
/// <c>BoolErr</c> records are the 8 bytes [MS-XLS] gives them; that Sylvan reads 10 bytes of one, 2 past its end, is
/// inferred (from its source's <c>ParseBoolErr</c>, three <c>UInt16</c>s and an <c>Int32</c>). ExcelDataReader and
/// CsvHelper.Excel read both copies whole, and Sylvan reads every <c>.xlsb</c> and the package assets' <c>.xls</c>, which has
/// no booleans.
/// </para>
/// <para>
/// No <c>.xlsx</c> twin: the benchmarks write no <c>.xlsx</c> of formulas, and <c>ExcelReportRead.FormulaText</c> reads one
/// without.
/// </para>
/// </remarks>
[MemoryDiagnoser]
[GroupBenchmarksBy(BenchmarkLogicalGroupRule.ByCategory)]
[CategoriesColumn]
[Config(typeof(FormatsConfig))]
[FixedInvocations]
public class ExcelBinaryFormulaRead
{
	/// <summary>The options of <see cref="CsvHelper_FormulaText"/>.</summary>
	private static readonly ExcelReaderOptions FormulaText = new() { Formulas = ExcelFormulas.FormulaText };

	/// <summary>The workbook.</summary>
	private byte[] workbook = [];

	/// <summary>Gets or sets the workbook's format: <see cref="ExcelFileFormat.Xlsb"/> or <see cref="ExcelFileFormat.Xls"/>.</summary>
	[Params(ExcelFileFormat.Xlsb, ExcelFileFormat.Xls)]
	public ExcelFileFormat Format { get; set; }

	/// <summary>Reads the workbook from the cache.</summary>
	[GlobalSetup]
	public void Setup()
	{
		// ExcelDataReader needs the code pages on .NET, which has only the UTF encodings built in.
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

		workbook = File.ReadAllBytes(ExcelBinaryData.FormulasPath(Format));
	}

	/// <summary>CsvHelper.Excel: every field as a string, each formula's saved value.</summary>
	/// <returns>The fields with a value.</returns>
	[Benchmark(Baseline = true)]
	[BenchmarkCategory("Formulas")]
	public long CsvHelper_CachedValues() => BinaryReads.Texts(ExcelReader.Create(NewWorkbookStream()));

	/// <summary>CsvHelper.Excel: every field as a string, each formula as its text.</summary>
	/// <returns>The fields with a value.</returns>
	[Benchmark]
	[BenchmarkCategory("Formulas")]
	public long CsvHelper_FormulaText() => BinaryReads.Texts(ExcelReader.Create(NewWorkbookStream(), FormulaText));

	/// <summary>ExcelDataReader: every field's value after the header row, each formula's saved value.</summary>
	/// <returns>The fields with a value.</returns>
	[Benchmark]
	[BenchmarkCategory("Formulas")]
	public long ExcelDataReader_CachedValues()
	{
		using var reader = EdrFactory.CreateReader(NewWorkbookStream());
		reader.Read();

		var count = 0L;
		while (reader.Read())
		{
			for (var i = 0; i < reader.FieldCount; i++)
			{
				if (reader.GetValue(i) is not (null or ""))
				{
					count++;
				}
			}
		}

		return count;
	}

	/// <summary>Sylvan.Data.Excel over the <c>.xlsb</c>: every field as a string, each formula's saved value (not the <c>.xls</c>: the class's remarks).</summary>
	/// <returns>The fields with a value.</returns>
	[Benchmark]
	[BenchmarkCategory("Formulas")]
	[Formats(ExcelFileFormat.Xlsb)]
	public long Sylvan_CachedValues()
	{
		using var reader = SylvanExcelReader.Create(NewWorkbookStream(), BinaryReads.SylvanType(Format));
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

	/// <summary>Returns a new stream over the workbook.</summary>
	/// <returns>The stream, read-only.</returns>
	private MemoryStream NewWorkbookStream() => new(workbook, writable: false);
}
