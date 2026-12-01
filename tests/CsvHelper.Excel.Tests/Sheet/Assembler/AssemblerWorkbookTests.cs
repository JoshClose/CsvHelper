using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Package;
using static CsvHelper.Excel.Tests.Sheet.Assembler.Spec;

namespace CsvHelper.Excel.Tests.Sheet.Assembler;

/// <summary>
/// <see cref="RowAssembler"/> through the workbook (Phase 10's step 9): a sheet in the fake format, opened as a workbook
/// over <see cref="FakeSource"/>, read by <see cref="ExcelWorkbook.OpenReader(ExcelReaderOptions?)"/> and the record source
/// every format uses, against the same sheet as <c>.xlsx</c>, under the reader's options: with a header or not, empty lines
/// kept or skipped, hidden rows and columns skipped, merged cells filled, a range, a table and a defined name, header row
/// searches, <see cref="ExcelText.Formatted"/>, the error cells' policies, sync and async. Each record is described with its
/// fields' bytes, text and typed reads (<see cref="ParallelReads.Describe"/>), and the two must read alike, errors included
/// but for their byte offsets and parts. Under <c>ParallelEnumerate</c>, a fake sheet reads serially (recommendation 37), with
/// the sequential read's records and error. Since Phase 10's step 11, each case is read a third time, as a real <c>.xlsb</c>
/// of the same workbook (<see cref="XlsbBook"/>: BIFF12 parts written by <see cref="BiffBuilder"/>) opened through the
/// public open's dispatch, which must read alike too; and since step 13, a fourth, as a real <c>.xls</c>
/// (<see cref="XlsFile"/>), where the sheet fits the <c>.xls</c> grid and the options read no table, which an <c>.xls</c>
/// doesn't list.
/// </summary>
public class AssemblerWorkbookTests
{
	/// <summary>
	/// Orders by region: a header; a region merged down over a hidden row; a shared string; numbers, dates and percentages in
	/// formats of <see cref="FormattedTextTests.Formats"/>; booleans; errors; an empty row and a missing one; a row of height
	/// 0; a hidden column F of notes; and a row below the table.
	/// </summary>
	private static readonly SheetSpec Orders = Rows(
			Row(1, T("A1", "Region"), T("B1", "Name"), T("C1", "Qty"), T("D1", "Price"), T("E1", "Paid"), T("F1", "Note")),
			Row(2, T("A2", "North"), T("B2", "apple"), N("C2", "3"), N("D2", "1.5", 2), B("E2", true, 12), E("F2", "#N/A")),
			Row(3, T("B3", "pear"), N("C3", "10"), N("D3", "0.25", 5), B("E3", false)).Hide(),
			Row(5, T("A5", "South"), S("B5", 0), N("C5", "7"), N("D5", "45306", 3), B("E5", false), T("F5", "abc", 4)),
			Row(6),
			Row(7, T("B7", "fig"), N("C7", "1"), E("D7", "#DIV/0!")),
			Row(8, T("B8", "kiwi"), N("C8", "2")).Tall(0),
			Row(10, T("A10", "Total"), N("C10", "23")))
		.WithColumns(Col("F", "F", hidden: true))
		.WithMerged("A2:A3", "A5:A8");

	/// <summary>The shared strings of <see cref="Book"/>'s workbooks, unless others are given.</summary>
	private static readonly string[] DefaultStrings = ["plum", "xyz"];

	/// <summary>The option sets each sheet is read under, by name.</summary>
	public static TheoryData<string> OptionSets => new([.. Options.Keys]);

	/// <summary>The option sets, by name.</summary>
	private static readonly Dictionary<string, ExcelReaderOptions> Options = new()
	{
		["defaults"] = new(),
		["no header"] = new() { Csv = new() { HasHeader = false } },
		["empty lines kept"] = new() { Csv = new() { SkipEmptyLines = false } },
		["no header, empty lines kept"] = new() { Csv = new() { HasHeader = false, SkipEmptyLines = false } },
		["hidden rows skipped"] = new() { SkipHiddenRows = true },
		["hidden columns skipped"] = new() { SkipHiddenColumns = true, Csv = new() { SkipEmptyLines = false } },
		["hidden rows and columns skipped, no header"] = new() { SkipHiddenRows = true, SkipHiddenColumns = true, Csv = new() { HasHeader = false } },
		["merged cells filled"] = new() { FillMergedCells = true },
		["merged cells filled, hidden rows skipped, empty lines kept"] = new() { FillMergedCells = true, SkipHiddenRows = true, Csv = new() { SkipEmptyLines = false } },
		["a range"] = new() { Range = "B2:E8", Csv = new() { HasHeader = false } },
		["a range with merged cells and empty lines"] = new() { Range = "A3:D9", FillMergedCells = true, Csv = new() { SkipEmptyLines = false } },
		["a table"] = new() { Table = "Orders" },
		["a table, hidden rows and columns skipped"] = new() { Table = "Orders", SkipHiddenRows = true, SkipHiddenColumns = true },
		["a defined name"] = new() { DefinedName = "Block", Csv = new() { HasHeader = false } },
		["a defined name, merged cells filled"] = new() { DefinedName = "Block", FillMergedCells = true },
		["a header row found"] = new() { HeaderRow = ExcelHeaderRow.Find(["Name", "Price"]) },
		["a header row found in a range"] = new() { Range = "B1:D9", HeaderRow = ExcelHeaderRow.Find(["Qty"]), SkipHiddenRows = true },
		["a header row given"] = new() { HeaderRow = ExcelHeaderRow.At(5), Csv = new() { SkipEmptyLines = false } },
		["a header row not found"] = new() { HeaderRow = ExcelHeaderRow.Find(["Nothing"]) },
		["formatted"] = new() { Text = ExcelText.Formatted },
		["formatted, merged cells filled"] = new() { Text = ExcelText.Formatted, FillMergedCells = true, Csv = new() { HasHeader = false } },
		["formatted, a table"] = new() { Text = ExcelText.Formatted, Table = "Orders" },
		["error cells null"] = new() { ErrorCells = ExcelErrorCells.Null },
		["error cells as errors"] = new() { ErrorCells = ExcelErrorCells.Error, Csv = new() { HasHeader = false } },
		["error cells null, formatted, a header row found"] = new() { ErrorCells = ExcelErrorCells.Null, Text = ExcelText.Formatted, HeaderRow = ExcelHeaderRow.Find(["Paid"]) },
	};

	[Theory]
	[MemberData(nameof(OptionSets))]
	public async Task ReadsAsTheXlsxReadsUnderEachOption(string name)
	{
		foreach (var async in new[] { false, true })
		{
			await AssertSameAsync(Orders, null, Options[name], async, name);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsRowsOutOfOrderAsTheXlsxDoes(bool async)
	{
		// The error after the records before it, at the same place, whatever the options.
		var spec = Rows(Row(1, "AB"), Row(2, "AB"), Row(4, N("C4", "1"), N("B4", "2")), Row(5, "A"));
		foreach (var options in new ExcelReaderOptions[] { new(), new() { Csv = new() { HasHeader = false } }, new() { FillMergedCells = true }, new() { Range = "A2:C9" } })
		{
			await AssertSameAsync(spec, null, options, async, "cells out of order");
		}

		await AssertSameAsync(Rows(Row(1, "AB"), Row(3, "AB"), Row(2, "A")), null, new ExcelReaderOptions { Csv = new() { HasHeader = false } }, async, "rows out of order");
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CountsTowardTheWorkbooksLimitAsTheXlsxDoes(bool async)
	{
		// A million missing rows kept stop at the limit, the same records before it, in both.
		var spec = Rows(Row(1, "AB"), Row(1048576, "AB"));
		var options = new ExcelReaderOptions { MaxUncompressedSize = 200_000, Csv = new() { HasHeader = false, SkipEmptyLines = false } };
		using var xlsx = await Workbooks.OpenAsync(Book(spec), async, options);
		using var fake = await FakeSource.OpenAsync(Book(spec), options, async);
		using var xlsb = await OpenXlsbAsync(spec, null, options, async);
		var expected = await ParallelReads.ReadSequentiallyAsync(xlsx, null, options, async);
		foreach (var actual in new[] { await ParallelReads.ReadSequentiallyAsync(fake, null, options, async), await ParallelReads.ReadSequentiallyAsync(xlsb, null, options, async) })
		{
			Assert.IsType<InvalidDataException>(expected.Error);
			Assert.IsType<InvalidDataException>(actual.Error);
			Assert.Contains("ExcelReaderOptions.MaxUncompressedSize", actual.Error!.Message);
			Assert.NotEmpty(actual.Records);
		}

		// An .xls's 65,534 missing rows, under a smaller limit, through the workbook's budget (XlsBudget).
		var smaller = options with { MaxUncompressedSize = 50_000 };
		using var xls = await OpenXlsAsync(Rows(Row(1, "AB"), Row(65536, "AB")), null, smaller, async);
		var legacy = await ParallelReads.ReadSequentiallyAsync(xls, null, smaller, async);
		Assert.IsType<InvalidDataException>(legacy.Error);
		Assert.Contains("Reading the Workbook stream takes the workbook past ExcelReaderOptions.MaxUncompressedSize (50000 bytes", legacy.Error!.Message);
		Assert.NotEmpty(legacy.Records);
	}

	[Theory]
	[InlineData(2, false)]
	[InlineData(4, true)]
	[InlineData(8, false)]
	public async Task ReadsSeriallyUnderParallelEnumerate(int degree, bool async)
	{
		// 300 rows, and the same with cells out of order at row 250: the sequential read's records and error, no segments.
		var rows = Enumerable.Range(1, 300).Select(r => Row(r, T($"A{r}", $"r{r}"), N($"B{r}", $"{r}"))).ToArray();
		var broken = rows.Select(r => r.Number == 250 ? Row(250, N("B250", "1"), N("A250", "2")) : r).ToArray();
		foreach (var (spec, records) in new[] { (Rows(rows), 300), (Rows(broken), 249) })
		{
			using var workbook = await FakeSource.OpenAsync(Book(spec), ExcelReaderOptions.Default, async);
			ParallelReads.Force(workbook, 1);
			var sequential = await ParallelReads.ReadSequentiallyAsync(workbook, null, ParallelReads.NoHeader, async);
			var parallel = await ParallelReads.ReadInParallelAsync(workbook, null, ParallelReads.NoHeader, degree, async);

			Assert.Null(ParallelReads.Difference(sequential, parallel));
			Assert.Equal(0, parallel.Counts.Starts);
			Assert.Equal(records, sequential.Records.Count);
			Assert.Equal(records == 300, sequential.Error is null);

			// And as the .xlsx reads, which begins segments.
			using var xlsx = await Workbooks.OpenAsync(Book(spec), async);
			ParallelReads.Force(xlsx, 1);
			var twin = await ParallelReads.ReadInParallelAsync(xlsx, null, ParallelReads.NoHeader, degree, async);
			AssertSame(twin, parallel, $"ParallelEnumerate at degree {degree}");

			// And as a real .xlsb, which reads serially too.
			using var xlsb = await OpenXlsbAsync(spec, null, ExcelReaderOptions.Default, async);
			ParallelReads.Force(xlsb, 1);
			var binary = await ParallelReads.ReadInParallelAsync(xlsb, null, ParallelReads.NoHeader, degree, async);
			Assert.Equal(0, binary.Counts.Starts);
			AssertSame(twin, binary, $"ParallelEnumerate over the .xlsb at degree {degree}");

			// And as a real .xls, which reads serially too.
			using var xls = await OpenXlsAsync(spec, null, ExcelReaderOptions.Default, async);
			ParallelReads.Force(xls, 1);
			var legacy = await ParallelReads.ReadInParallelAsync(xls, null, ParallelReads.NoHeader, degree, async);
			Assert.Equal(0, legacy.Counts.Starts);
			AssertSame(twin, legacy, $"ParallelEnumerate over the .xls at degree {degree}");
		}
	}

	[Fact]
	public async Task RejectsFormulasAsTextAtTheOpen()
	{
		using var workbook = await FakeSource.OpenAsync(Book(Orders), ExcelReaderOptions.Default, false);

		var e = Assert.Throws<NotSupportedException>(() => workbook.OpenReader(new ExcelReaderOptions { Formulas = ExcelFormulas.FormulaText }));
		Assert.Equal("The fake format reads no formula as text.", e.Message);
		Assert.Equal(ExcelFileFormat.Xlsb, workbook.Format);
	}

	/// <summary>
	/// A workbook of a sheet in both formats, with the styles of <see cref="FormattedTextTests.Formats"/>, shared strings
	/// (<c>plum</c> and <c>xyz</c>, unless others are given), the table <c>Orders</c> over <c>A1:F8</c>, and the defined name
	/// <c>Block</c> over <c>B2:D8</c>.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="strings">The shared strings' texts, or <see langword="null"/> for <c>plum</c> and <c>xyz</c>.</param>
	/// <returns>The package.</returns>
	internal static TestPackage Book(SheetSpec spec, IReadOnlyList<string>? strings = null) => FakeSource.Package(spec)
		.Set("xl/styles.xml", FormattedTextTests.Styles())
		.SharedStrings([.. (strings ?? DefaultStrings).Select(t => t.Length == 0 ? "<t/>" : $"<t xml:space=\"preserve\">{Sheets.Escape(t)}</t>")])
		.Table(Sheets.PartName, TablePartTests.Table("name=\"Orders\" displayName=\"Orders\" ref=\"A1:F8\"", "Region", "Name", "Qty", "Price", "Paid", "Note"))
		.DefinedNames("<definedName name=\"Block\">Data!$B$2:$D$8</definedName>");

	/// <summary>
	/// The workbook of <see cref="Book"/> as a real <c>.xlsb</c> (Phase 10's step 11): its workbook part with the sheet
	/// <c>Data</c> and the name <c>Block</c> (a <c>PtgArea3d</c> through a <c>BrtSupSelf</c>), styles of the same formats,
	/// the same shared strings, the sheet's records (<see cref="XlsbSheets.Of"/>), and the table <c>Orders</c>.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="strings">The shared strings' texts, or <see langword="null"/> for <c>plum</c> and <c>xyz</c>.</param>
	/// <returns>The package.</returns>
	internal static TestPackage XlsbBook(SheetSpec spec, IReadOnlyList<string>? strings = null)
	{
		var formats = FormattedTextTests.Formats;
		var ids = formats.Select((f, i) => int.TryParse(f, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : 164 + i).ToArray();
		var styles = XlsbPackage.Styles(formats.Select((f, i) => (Id: ids[i], Code: f)).Where(f => f.Id >= 164), ids);
		var block = BiffBuilder.Name(0, Biff12Name.WorkbookScope, "Block", BiffBuilder.Area3d(0, 1, 7, BiffBuilder.ColumnWord(1), BiffBuilder.ColumnWord(3)));
		var table = XlsbSheets.Table("Orders", "Orders", XlsbSheets.Area("A1:F8"), 1, 0, [.. new[] { "Region", "Name", "Qty", "Price", "Paid", "Note" }.Select(c => ((string?)null, (string?)c))]);

		return XlsbPackage.Sheet(XlsbSheets.Of(spec), XlsbPackage.Strings([.. strings ?? DefaultStrings]), styles, [block], [(0, 0, 0)])
			.WithTable("xl/worksheets/sheet1.bin", table);
	}

	/// <summary>
	/// The workbook of <see cref="Book"/> as a real <c>.xls</c> (Phase 10's step 13): a compound file whose <c>Workbook</c>
	/// stream has the globals (an <c>XF</c> of each format, in order, and their codes; the name <c>Block</c>, a BIFF8
	/// <c>PtgArea3d</c> through a self <c>SupBook</c>; the same shared strings, as an <c>SST</c>) and the sheet <c>Data</c>'s
	/// substream (<see cref="XlsSheets.Of"/>). It has no table: an <c>.xls</c> lists none (decision 37).
	/// </summary>
	/// <param name="spec">The sheet, which fits the <c>.xls</c> grid.</param>
	/// <param name="strings">The shared strings' texts, or <see langword="null"/> for <c>plum</c> and <c>xyz</c>.</param>
	/// <returns>The file's bytes.</returns>
	internal static byte[] XlsFile(SheetSpec spec, IReadOnlyList<string>? strings = null)
	{
		var formats = FormattedTextTests.Formats;
		var ids = formats.Select((f, i) => int.TryParse(f, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var id) ? id : 164 + i).ToArray();
		var globals = XlsGlobals.Of("Data") with
		{
			Formats = [.. formats.Select((f, i) => (Id: ids[i], Code: f)).Where(f => f.Id >= 164)],
			CellFormats = ids,
			Externals = BiffBuilder.Concat(XlsBook.Record(Biff8Type.SupportingBook, XlsBook.SelfBook(1)), XlsBook.Record(Biff8Type.ExternSheet, XlsBook.ExternSheets((0, 0, 0)))),
			Names = [XlsBook.Name(0, 0, "Block", XlsBook.Area3d(0, 1, 7, BiffBuilder.ColumnWord(1), BiffBuilder.ColumnWord(3)))],
			Strings = XlsBook.SharedStrings(SstString.Of([.. strings ?? DefaultStrings])),
		};

		return XlsBook.Compound(XlsBook.Stream(globals, XlsSheets.Of(spec)));
	}

	/// <summary>Opens <see cref="XlsFile"/>'s workbook through the public open, from a stream, as any workbook opens.</summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="strings">The shared strings' texts, or <see langword="null"/> for <c>plum</c> and <c>xyz</c>.</param>
	/// <param name="options">The workbook's options.</param>
	/// <param name="async">Whether to open asynchronously.</param>
	/// <returns>A task whose result is the workbook, whose format is <see cref="ExcelFileFormat.Xls"/>.</returns>
	internal static async Task<ExcelWorkbook> OpenXlsAsync(SheetSpec spec, IReadOnlyList<string>? strings, ExcelReaderOptions options, bool async)
	{
		var stream = new MemoryStream(XlsFile(spec, strings));
		var workbook = async ? await ExcelWorkbook.OpenAsync(stream, options) : ExcelWorkbook.Open(stream, options);
		Assert.Equal(ExcelFileFormat.Xls, workbook.Format);

		return workbook;
	}

	/// <summary>Opens <see cref="XlsbBook"/>'s workbook through the public open, from a stream, as any workbook opens.</summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="strings">The shared strings' texts, or <see langword="null"/> for <c>plum</c> and <c>xyz</c>.</param>
	/// <param name="options">The workbook's options.</param>
	/// <param name="async">Whether to open asynchronously.</param>
	/// <returns>A task whose result is the workbook, whose format is <see cref="ExcelFileFormat.Xlsb"/>.</returns>
	internal static async Task<ExcelWorkbook> OpenXlsbAsync(SheetSpec spec, IReadOnlyList<string>? strings, ExcelReaderOptions options, bool async)
	{
		var stream = XlsbBook(spec, strings).ToStream();
		var workbook = async ? await ExcelWorkbook.OpenAsync(stream, options) : ExcelWorkbook.Open(stream, options);
		Assert.Equal(ExcelFileFormat.Xlsb, workbook.Format);

		return workbook;
	}

	/// <summary>
	/// Reads a sheet as <c>.xlsx</c>, in the fake format, as a real <c>.xlsb</c> (<see cref="Book"/>, <see cref="XlsbBook"/>)
	/// and, where the sheet fits the <c>.xls</c> grid and the options read no table, as a real <c>.xls</c> (<see cref="XlsFile"/>),
	/// and fails where they differ.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="strings">The shared strings' texts, or <see langword="null"/> for <c>plum</c> and <c>xyz</c>.</param>
	/// <param name="options">The reader's options, and the workbook's.</param>
	/// <param name="async">Whether to open and read asynchronously.</param>
	/// <param name="what">What is read, for failures.</param>
	/// <returns>A task that completes when they read alike.</returns>
	internal static async Task AssertSameAsync(SheetSpec spec, IReadOnlyList<string>? strings, ExcelReaderOptions options, bool async, string what)
	{
		var package = Book(spec, strings);
		using var xlsx = await Workbooks.OpenAsync(package, async, options);
		using var fake = await FakeSource.OpenAsync(package, options, async);
		using var xlsb = await OpenXlsbAsync(spec, strings, options, async);
		var expected = await ParallelReads.ReadSequentiallyAsync(xlsx, null, options, async);
		AssertSame(expected, await ParallelReads.ReadSequentiallyAsync(fake, null, options, async), $"{what}, {(async ? "async" : "sync")}");
		AssertSame(expected, await ParallelReads.ReadSequentiallyAsync(xlsb, null, options, async), $"{what}, {(async ? "async" : "sync")}, as .xlsb");
		if (XlsSheets.Holds(spec) && options.Table is null)
		{
			using var xls = await OpenXlsAsync(spec, strings, options, async);
			AssertSame(expected, await ParallelReads.ReadSequentiallyAsync(xls, null, options, async), $"{what}, {(async ? "async" : "sync")}, as .xls");
		}
	}

	/// <summary>Fails where two readings differ: a record, the header, or the error but for its byte offset and part.</summary>
	/// <param name="expected">The <c>.xlsx</c> reading.</param>
	/// <param name="actual">The fake format's reading.</param>
	/// <param name="what">What was read, for failures.</param>
	internal static void AssertSame(SheetReading expected, SheetReading actual, string what)
	{
		for (var i = 0; i < Math.Max(expected.Records.Count, actual.Records.Count); i++)
		{
			var xlsx = i < expected.Records.Count ? expected.Records[i] : "(no record)";
			var fake = i < actual.Records.Count ? actual.Records[i] : "(no record)";
			Assert.True(xlsx == fake, $"{what}: record {i + 1} of {expected.Records.Count} and {actual.Records.Count}: as .xlsx {xlsx}, in the fake format {fake}.");
		}

		Assert.True(expected.Headers == actual.Headers, $"{what}: the header: as .xlsx {expected.Headers}, in the fake format {actual.Headers}.");
		var (x, f) = (expected.Error, actual.Error);
		Assert.True(
			(x is null && f is null) || (x is not null && f is not null && x.GetType() == f.GetType() && Assembled.Normalize(x.Message) == Assembled.Normalize(f.Message)),
			$"{what}: the error: as .xlsx {ParallelReads.Show(x)}, in the fake format {ParallelReads.Show(f)}.");
		if (x is CsvFormatException format && f is CsvFormatException other)
		{
			Assert.True(format.Location == other.Location && format.LineNumber == other.LineNumber, $"{what}: the error's place: {format.Location} ({format.LineNumber}) against {other.Location} ({other.LineNumber}).");
		}
	}
}
