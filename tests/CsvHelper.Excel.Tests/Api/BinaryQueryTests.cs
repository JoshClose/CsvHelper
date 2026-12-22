using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Linq;

namespace CsvHelper.Excel.Tests.Api;

/// <summary>An order of the basic workbook's "Q1 Orders", read with a generated mapper.</summary>
[CsvRecord]
public partial class QuarterOrder
{
	/// <summary>A shared string cell.</summary>
	public string Name { get; set; } = "";

	/// <summary>A number cell.</summary>
	public int Quantity { get; set; }

	/// <summary>A number cell with decimals.</summary>
	public decimal Price { get; set; }

	/// <summary>A boolean cell.</summary>
	public bool Paid { get; set; }

	/// <summary>A date cell (a built-in date format).</summary>
	public DateTime Ordered { get; set; }
}

/// <summary>An order of the basic workbook's "Q1 Orders" as its cells' text, read with a generated mapper.</summary>
[CsvRecord]
public partial class QuarterOrderText
{
	/// <summary>A shared string cell's text.</summary>
	public string Name { get; set; } = "";

	/// <summary>A number cell's text.</summary>
	public string Quantity { get; set; } = "";

	/// <summary>A number cell's text, with decimals.</summary>
	public string Price { get; set; } = "";

	/// <summary>A boolean cell's text: <c>TRUE</c> or <c>FALSE</c>.</summary>
	public string Paid { get; set; } = "";

	/// <summary>A date cell's text: its date, which its format tells from a number's.</summary>
	public string Ordered { get; set; } = "";
}

/// <summary>A line of the messy workbook's report, read with a generated mapper.</summary>
[CsvRecord]
public partial class ReportLine
{
	/// <summary>A text cell, merged down the region's lines.</summary>
	public string? Region { get; set; }

	/// <summary>A text cell, merged over two lines and the hidden column once.</summary>
	public string Product { get; set; } = "";

	/// <summary>A number cell.</summary>
	public int Units { get; set; }

	/// <summary>A number cell with decimals.</summary>
	public decimal Price { get; set; }

	/// <summary>A formula's cached number.</summary>
	public decimal Total { get; set; }
}

/// <summary>A function of the catalog workbook's <c>Ftab</c> sheet, read with a generated mapper.</summary>
[CsvRecord]
public partial class CatalogFunction
{
	/// <summary>The function's number in Excel's table of functions, a number cell.</summary>
	[CsvColumn("id")]
	public int Id { get; set; }

	/// <summary>The function's name, a shared string cell.</summary>
	[CsvColumn("function")]
	public string Function { get; set; } = "";
}

/// <summary>
/// CsvHelper.Linq's <c>Query</c> over a sheet of an <c>.xlsb</c> and an <c>.xls</c>, which Phase 10's summary left untested
/// (every Linq test read an <c>.xlsx</c>): filters and projections give what they give over the same sheet of the
/// workbook's <c>.xlsx</c> twin, serially and with <see cref="CsvQueryOptions.MaxDegreeOfParallelism"/> of 4, over a
/// reader of the workbook and over one that owns its workbook, the workbook opened synchronously or asynchronously and an
/// asynchronously opened one's queries run asynchronously too; Excel's binary saves of the basic, messy and catalog
/// workbooks, and Excel's encrypted <c>.xlsb</c> and <c>.xls</c> of the basic workbook with their password.
/// </summary>
public class BinaryQueryTests
{
	/// <summary>The basic workbook, the twin of the orders' binary workbooks.</summary>
	private const string Basic = "excel/basic.xlsx";

	/// <summary>
	/// The reader's options: a buffer of 256 bytes, so that a sheet's records come in several fills, which the parallel
	/// query's workers take as batches.
	/// </summary>
	private static readonly ExcelReaderOptions Small = ParallelReads.Small;

	/// <summary>
	/// The binary workbooks of the basic workbook's content, sync and async: Excel's <c>.xlsb</c> and <c>.xls</c>, and its
	/// encrypted <c>.xlsb</c> (agile) and <c>.xls</c> (RC4 CryptoAPI), whose password <see cref="CorpusFiles.Options(string)"/> gives.
	/// </summary>
	public static TheoryData<string, bool> OrderModes { get; } = Modes("excel/binary.xlsb", "excel/basic.xls", "encrypted/excel.xlsb", "encrypted/excel.xls");

	/// <summary>Excel's <c>.xlsb</c> and <c>.xls</c> of the messy workbook, sync and async.</summary>
	public static TheoryData<string, bool> ReportModes { get; } = Modes("excel/messy.xlsb", "excel/messy.xls");

	/// <summary>Excel's <c>.xlsb</c> and <c>.xls</c> of the catalog workbook, sync and async.</summary>
	public static TheoryData<string, bool> CatalogModes { get; } = Modes("excel/catalog.xlsb", "excel/catalog.xls");

	[Theory]
	[MemberData(nameof(OrderModes))]
	public async Task QueriesTheOrdersOfABinaryWorkbookAsItsXlsxTwin(string file, bool async)
	{
		// "Q1 Orders": text, integers, decimals, booleans and dates, mapped as ReadingTests' orders are.
		var options = Small with { Sheet = "Q1 Orders" };

		var paid = await AssertQueriesAsTwinAsync(file, Basic, options, (IQueryable<QuarterOrder> q) => q.Where(o => o.Paid).Select(o => o.Name), async);
		Assert.Equal(["apple", "plum"], paid);

		var cheapLater = await AssertQueriesAsTwinAsync(file, Basic, options, (IQueryable<QuarterOrder> q) => q.Where(o => o.Ordered >= new DateTime(2024, 2, 1) && o.Price < 2m).Select(o => o.Name), async);
		Assert.Equal(["pear"], cheapLater);

		var all = await AssertQueriesAsTwinAsync(file, Basic, options, (IQueryable<QuarterOrder> q) => q.Select(o => new { o.Name, o.Quantity, o.Price, o.Paid, o.Ordered }), async);
		Assert.Equal(
			[
				new { Name = "apple", Quantity = 3, Price = 1.5m, Paid = true, Ordered = new DateTime(2024, 1, 2) },
				new { Name = "pear", Quantity = 10, Price = 0.25m, Paid = false, Ordered = new DateTime(2024, 2, 3) },
				new { Name = "plum", Quantity = 7, Price = 2m, Paid = true, Ordered = new DateTime(2024, 3, 4) },
			],
			all);

		// The cells' text, which string members read: a boolean's TRUE or FALSE, and a date's date, not its serial, which a
		// DateTime member would read from a number cell too.
		var texts = await AssertQueriesAsTwinAsync(file, Basic, options, (IQueryable<QuarterOrderText> q) => q.Where(o => o.Paid == "TRUE").Select(o => o.Name + "|" + o.Quantity + "|" + o.Price + "|" + o.Ordered), async);
		Assert.Equal(["apple|3|1.5|2024-01-02", "plum|7|2|2024-03-04"], texts);
	}

	[Theory]
	[MemberData(nameof(ReportModes))]
	public async Task QueriesTheMergedAndHiddenRowsOfABinaryReportAsItsXlsxTwin(string file, bool async)
	{
		// Report's block from its header at B4: regions merged down column B and filled, a product merged over two lines and
		// the hidden column D, the hidden rows 8, 13 and 14 skipped, and totals that are formulas' cached values, as
		// MergedReadingTests' and HiddenReadingTests' queries read theirs.
		var options = Small with { Range = "Report!B4:G14", FillMergedCells = true, SkipHiddenRows = true };

		var north = await AssertQueriesAsTwinAsync(file, "excel/messy.xlsx", options, (IQueryable<ReportLine> q) => q.Where(l => l.Region == "North").Select(l => l.Product), async);
		Assert.Equal(["apple", "pear", "plum"], north);

		// South's and East's apples are on hidden rows.
		var apples = await AssertQueriesAsTwinAsync(file, "excel/messy.xlsx", options, (IQueryable<ReportLine> q) => q.Where(l => l.Product == "apple").Select(l => l.Region), async);
		Assert.Equal(["North"], apples);

		var large = await AssertQueriesAsTwinAsync(file, "excel/messy.xlsx", options, (IQueryable<ReportLine> q) => q.Where(l => l.Units > 4).Select(l => new { l.Region, l.Product, l.Units, l.Price, l.Total }), async);
		Assert.Equal(
			[
				new { Region = (string?)"North", Product = "apple", Units = 10, Price = 1.5m, Total = 15m },
				new { Region = (string?)"North", Product = "pear", Units = 20, Price = 0.25m, Total = 5m },
				new { Region = (string?)"North", Product = "plum", Units = 30, Price = 2m, Total = 60m },
				new { Region = (string?)"South", Product = "pear", Units = 6, Price = 0.25m, Total = 1.5m },
				new { Region = (string?)"South", Product = "plum", Units = 7, Price = 2m, Total = 14m },
				new { Region = (string?)"West", Product = "mixed", Units = 8, Price = 1m, Total = 8m },
				new { Region = (string?)"West", Product = "mixed", Units = 9, Price = 1m, Total = 9m },
			],
			large);
	}

	[Theory]
	[MemberData(nameof(CatalogModes))]
	public async Task QueriesTheCatalogOfABinaryWorkbookAsItsXlsxTwin(string file, bool async)
	{
		// Ftab: 247 functions, a number and a name each, in fills of 256 bytes: the parallel query's workers take many batches,
		// and Skip and Take run over them.
		var options = Small with { Sheet = "Ftab" };

		var sevenths = await AssertQueriesAsTwinAsync(file, "excel/catalog.xlsx", options, (IQueryable<CatalogFunction> q) => q.Where(f => f.Id % 7 == 0).Select(f => f.Function), async);
		Assert.Equal("COUNT", sevenths[0]);
		Assert.Equal(37, sevenths.Count);
		Assert.Equal("STDEVPA", sevenths[36]);

		var checks = await AssertQueriesAsTwinAsync(file, "excel/catalog.xlsx", options, (IQueryable<CatalogFunction> q) => q.Where(f => f.Function.StartsWith("IS", StringComparison.Ordinal)).Select(f => new { f.Id, f.Function }), async);
		Assert.Contains(new { Id = 2, Function = "ISNA" }, checks);
		Assert.Contains(new { Id = 3, Function = "ISERROR" }, checks);
		Assert.Contains(new { Id = 350, Function = "ISPMT" }, checks);
		Assert.Equal(10, checks.Count);

		var page = await AssertQueriesAsTwinAsync(file, "excel/catalog.xlsx", options, (IQueryable<CatalogFunction> q) => q.Skip(100).Take(30).Select(f => f.Id), async);
		Assert.Equal(30, page.Count);
		Assert.Equal((126, 199), (page[0], page[29]));
	}

	/// <summary>Each workbook, sync and async.</summary>
	/// <param name="files">The workbooks, relative to the corpus folder.</param>
	/// <returns>The cases.</returns>
	private static TheoryData<string, bool> Modes(params string[] files)
	{
		var data = new TheoryData<string, bool>();
		foreach (var file in files)
		{
			data.Add(file, false);
			data.Add(file, true);
		}

		return data;
	}

	/// <summary>
	/// Checks that a query gives over a sheet of a binary workbook what it gives over the same sheet of its <c>.xlsx</c>
	/// twin, each time over a new reader: serially and with a <see cref="CsvQueryOptions.MaxDegreeOfParallelism"/> of 4,
	/// over a reader of the workbook and over one that owns its workbook (<see cref="ExcelReader.FromFile"/>), opened
	/// synchronously or asynchronously; and, when they are opened asynchronously, run asynchronously too
	/// (<see cref="CsvQueryable.AsCsvAsync{T}"/>), which reads serially.
	/// </summary>
	/// <typeparam name="T">The record type.</typeparam>
	/// <typeparam name="TResult">The query's results.</typeparam>
	/// <param name="file">The binary workbook, relative to the corpus folder; an encrypted one opens with its password.</param>
	/// <param name="twin">The <c>.xlsx</c> twin, relative to the corpus folder.</param>
	/// <param name="options">The options of every reader, which choose the sheet or its range.</param>
	/// <param name="query">The query, over the reader's records.</param>
	/// <param name="async">Whether to open the workbooks and readers asynchronously.</param>
	/// <returns>A task whose result is the twin's results, which aren't empty.</returns>
	private static async Task<List<TResult>> AssertQueriesAsTwinAsync<T, TResult>(string file, string twin, ExcelReaderOptions options, Func<IQueryable<T>, IQueryable<TResult>> query, bool async)
	{
		using var expectedWorkbook = await CorpusFiles.OpenWorkbookAsync(twin, async);
		using var workbook = await CorpusFiles.OpenWorkbookAsync(file, async);
		Assert.Equal(ExcelFileFormat.Xlsx, expectedWorkbook.Format);
		Assert.Equal(file.EndsWith(".xlsb", StringComparison.Ordinal) ? ExcelFileFormat.Xlsb : ExcelFileFormat.Xls, workbook.Format);

		List<TResult> expected;
		using (var reader = await expectedWorkbook.OpenReaderAsync(async, options))
		{
			expected = [.. query(reader.Query<T>())];
		}

		Assert.NotEmpty(expected);
		var path = CorpusFiles.PathOf(file);
		var owned = CorpusFiles.Options(file, options);
		foreach (var degree in new[] { 1, 4 })
		{
			var queryOptions = new CsvQueryOptions { MaxDegreeOfParallelism = degree };
			using (var reader = await expectedWorkbook.OpenReaderAsync(async, options))
			{
				Assert.Equal(expected, query(reader.Query<T>(queryOptions)).ToList());
			}

			using (var reader = await workbook.OpenReaderAsync(async, options))
			{
				Assert.Equal(expected, query(reader.Query<T>(queryOptions)).ToList());
			}

			using (var reader = async ? await ExcelReader.FromFileAsync(path, owned) : ExcelReader.FromFile(path, owned))
			{
				Assert.Equal(expected, query(reader.Query<T>(queryOptions)).ToList());
			}

			if (async)
			{
				using var reader = await workbook.OpenReaderAsync(true, options);
				Assert.Equal(expected, await query(reader.Query<T>(queryOptions)).AsCsvAsync().ToListAsync());
			}
		}

		return expected;
	}
}
