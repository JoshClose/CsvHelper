using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Xlsb;

/// <summary>
/// The source of an <c>.xlsb</c>: its workbook's loaders (Phase 10's step 10), its sheets' scanner, merged ranges and
/// dimension (step 11), formulas as text through the decompiler (step 15b, where recommendation 36 refused them before), and
/// the open's dispatch, which sends an <c>.xlsb</c> to it (step 11).
/// </summary>
public class XlsbSourceTests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task OpensWithFormulasAsText(bool async)
	{
		// Step 15b: the open reads formulas as text, its context made from every sheet, name, extern sheet and table.
		var options = new ExcelReaderOptions { Formulas = ExcelFormulas.FormulaText };
		using var source = await XlsbPackage.OpenFileAsync("excel/typed.xlsb", async, options);
		Assert.Equal(FormulaLayout.Biff12, source.Workbook.Formulas.Layout);
		Assert.Equal(source.Workbook.SheetNames.Count, source.Workbook.Formulas.SheetCount);
		Assert.Equal(source.Workbook.Names.Count, source.Workbook.Formulas.NameCount);
		Assert.NotNull(source.Workbook.Formulas.FindTable(1));

		// A damaged workbook part is damage, whatever the formulas read as.
		var damaged = XlsbPackage.Create([1, 2, 3], null, null, "worksheet");
		await Assert.ThrowsAsync<InvalidDataException>(() => XlsbPackage.OpenAsync(damaged, async, options));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAReadersFormulasAsText(bool async)
	{
		using var source = await XlsbPackage.OpenFileAsync("excel/typed.xlsb", async);
		var sheet = source.Sheets.Single(s => s.Name == "Formulas");
		await using (var scanner = await Packages.Run(async, a => source.OpenScannerAsync(sheet, new SheetScanOptions { Formulas = ExcelFormulas.FormulaText, Limits = Packages.Limits }, a, CancellationToken.None)))
		{
			Assert.IsType<XlsbSheetScanner>(scanner);
		}

		// Through the workbook, with a reader's options: the records its .xlsx twin's reader gives.
		using var workbook = new ExcelWorkbook(source, ExcelReaderOptions.Default, false);
		using var twin = ExcelWorkbook.Open(CorpusFiles.PathOf("excel/typed.xlsx"));
		var options = new ExcelReaderOptions { Formulas = ExcelFormulas.FormulaText, Csv = new() { HasHeader = false } };
		using var reader = await workbook.OpenReaderAsync(async, "Formulas", options);
		using var twinReader = await twin.OpenReaderAsync(async, "Formulas", options);
		var records = await reader.ReadAllAsync(async);
		Assert.Contains(records, r => r.Contains("=SUM(", StringComparison.Ordinal));
		Assert.Equal(await twinReader.ReadAllAsync(async), records);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsItsSheets(bool async)
	{
		using var source = await XlsbPackage.OpenFileAsync("excel/messy.xlsb", async);
		var report = source.Sheets[0];

		// A scanner of the sheet's part, which reads serially (decision 42), and the sheet's loaders.
		await using (var scanner = await Packages.Run(async, a => source.OpenScannerAsync(report, new SheetScanOptions { Limits = Packages.Limits }, a, CancellationToken.None)))
		{
			Assert.IsType<XlsbSheetScanner>(scanner);
			Assert.Equal(0, scanner.FallbackCells);
		}

		var merged = await Packages.Run(async, a => source.LoadMergedCellsAsync(report, Packages.Limits, true, a, CancellationToken.None));
		Assert.Equal(["B1:G1", "B5:B7", "B8:B10", "B11:B12", "C11:D12", "B13:B14"], merged!.Ranges.Select(r => r.ToString()));
		Assert.Equal(ExcelRange.Parse("B1:G15"), await Packages.Run(async, a => source.ReadDimensionAsync(report, Packages.Limits, a, CancellationToken.None)));

		// Through the workbook: its tables, found through each worksheet's table relationships and listed by their ids, as
		// Excel lists them (step 15b, recommendation 34; the relationships give NoHeader, Sales, Away, Wrapped), and a reader.
		using var workbook = new ExcelWorkbook(source, ExcelReaderOptions.Default, false);
		Assert.Equal(ExcelFileFormat.Xlsb, workbook.Format);
		Assert.Equal(["Sales", "NoHeader", "Wrapped", "Away"], workbook.Tables.Select(t => t.Name));
		using var reader = workbook.OpenReader();
		Assert.True(reader.Read());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task GivesTheWorkbookItsNames(bool async)
	{
		using var source = await XlsbPackage.OpenFileAsync("excel/messy.xlsb", async);
		using var workbook = new ExcelWorkbook(source, ExcelReaderOptions.Default, false);

		// As the .xlsx twin's workbook lists them, every one's text decompiled since step 15b.
		Assert.Equal(
			[
				"Filtered!_FilterDatabase hidden =Filtered!$A$1:$C$10 A1:C10",
				"Columns shown =Report!$B:$G B:G",
				"Constant shown =42 -",
				"Data shown =Report!$B$4:$G$15 B4:G15",
				"Deleted shown =#REF! -",
				"Dynamic shown =OFFSET(Report!$B$5,0,0,3,1) -",
				"Formula shown =SUM(Report!$E$5:$E$14) -",
				"Report!Local shown =Report!$B$5:$B$7 B5:B7",
				"Tables!Local shown =Tables!$A$1:$C$4 A1:C4",
				"Report!Print_Area shown =Report!$B$1:$G$15 B1:G15",
				"Report!Print_Titles shown =Report!$4:$4 4:4",
				"Relative shown =Report!B5 B5",
				"Rows shown =Report!$4:$15 4:15",
				"Secret hidden =Report!$B$2 B2",
				"TableRef shown =Sales[Qty] -",
				"ThreeD shown =Tables:Filtered!$A$1 -",
				"Union shown =Report!$B$5,Report!$B$8 -",
			],
			workbook.DefinedNames.Select(n => $"{n} {CorpusFiles.NameText(n)} {n.Range?.ToString() ?? "-"}"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LoadsItsStylesAndStrings(bool async)
	{
		using var source = await XlsbPackage.OpenFileAsync("excel/binary.xlsb", async);
		var styles = await Packages.Run(async, a => source.LoadStylesAsync(Packages.Limits, a, CancellationToken.None));
		var strings = await Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None));

		Assert.Equal(8, styles.Count);
		Assert.Equal(58, strings.Count);
		Assert.Equal("xl/sharedStrings.bin", strings.PartName);

		// Each load reads its part again, under its own limits.
		var small = new PartLimits(1000, Packages.Limits.MaxUncompressedSize);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Packages.Run(async, a => source.LoadSharedStringsAsync(small, a, CancellationToken.None)));
		Assert.Equal("xl/sharedStrings.bin is larger than ExcelReaderOptions.MaxPartSize (1000 bytes uncompressed): its size in the zip is 66788 bytes.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task OwnsItsPackage(bool async)
	{
		var stream = new MemoryStream(File.ReadAllBytes(CorpusFiles.PathOf("excel/typed.xlsb")));
		var source = await XlsbPackage.OpenAsync(stream, async);
		Assert.False(source.IsDisposed);
		source.LeaveInputOpen();
		if (async)
		{
			await source.DisposeAsync();
		}
		else
		{
			source.Dispose();
		}

		Assert.True(source.IsDisposed);
		Assert.True(stream.CanRead);
		await Assert.ThrowsAsync<ObjectDisposedException>(() => Packages.Run(async, a => source.LoadStylesAsync(Packages.Limits, a, CancellationToken.None)));

		var owned = new MemoryStream(File.ReadAllBytes(CorpusFiles.PathOf("excel/typed.xlsb")));
		(await XlsbPackage.OpenAsync(owned, async)).Dispose();
		Assert.False(owned.CanRead);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task OpensAnXlsbThroughTheDispatch(bool async)
	{
		// Step 11 sends the open here, with the open's options, formulas as text among them since step 15b.
		var path = CorpusFiles.PathOf("excel/binary.xlsb");
		using (var workbook = async ? await ExcelWorkbook.OpenAsync(path) : ExcelWorkbook.Open(path))
		{
			Assert.Equal(ExcelFileFormat.Xlsb, workbook.Format);
			Assert.Equal(7, workbook.Sheets.Count);
		}

		var options = new ExcelReaderOptions { Formulas = ExcelFormulas.FormulaText };
		using (var workbook = async ? await ExcelWorkbook.OpenAsync(path, options) : ExcelWorkbook.Open(path, options))
		{
			Assert.Equal(ExcelFileFormat.Xlsb, workbook.Format);
		}

		// From a stream, which the workbook owns.
		var stream = new MemoryStream(File.ReadAllBytes(path));
		using (var workbook = async ? await ExcelWorkbook.OpenAsync(stream, options) : ExcelWorkbook.Open(stream, options))
		{
			Assert.Equal(7, workbook.Sheets.Count);
		}

		Assert.False(stream.CanRead);
	}
}
