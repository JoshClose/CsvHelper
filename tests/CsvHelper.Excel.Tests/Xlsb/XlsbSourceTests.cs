using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Xlsb;

/// <summary>
/// The source of an <c>.xlsb</c> as Phase 10's step 10 leaves it: its workbook's loaders, formulas as text refused where
/// the format is first seen (recommendation 36), the sheets' loaders refused until step 11, and the open's dispatch as it
/// was (an <c>.xlsb</c> still <see cref="NotSupportedException"/> there).
/// </summary>
public class XlsbSourceTests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesFormulasAsTextAtTheOpen(bool async)
	{
		var options = new ExcelReaderOptions { Formulas = ExcelFormulas.FormulaText };
		var e = await Assert.ThrowsAsync<NotSupportedException>(() => XlsbPackage.OpenFileAsync("excel/typed.xlsb", async, options));
		Assert.Equal(XlsbSource.FormulaTextNotRead, e.Message);
		Assert.Contains(".xlsb", e.Message);

		// Before anything of the workbook part is read: a damaged one says the same.
		var damaged = XlsbPackage.Create([1, 2, 3], null, null, "worksheet");
		e = await Assert.ThrowsAsync<NotSupportedException>(() => XlsbPackage.OpenAsync(damaged, async, options));
		Assert.Equal(XlsbSource.FormulaTextNotRead, e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAReadersFormulasAsText(bool async)
	{
		using var source = await XlsbPackage.OpenFileAsync("excel/typed.xlsb", async);
		var sheet = source.Sheets[0];

		var e = await Assert.ThrowsAsync<NotSupportedException>(
			() => Packages.Run(async, a => source.OpenScannerAsync(sheet, new SheetScanOptions { Formulas = ExcelFormulas.FormulaText, Limits = Packages.Limits }, a, CancellationToken.None)));
		Assert.Equal(XlsbSource.FormulaTextNotRead, e.Message);

		// Through the workbook, with its own options or a reader's.
		using var workbook = new ExcelWorkbook(source, ExcelReaderOptions.Default, false);
		e = Assert.Throws<NotSupportedException>(() => workbook.OpenReader(0, new ExcelReaderOptions { Formulas = ExcelFormulas.FormulaText }));
		Assert.Equal(XlsbSource.FormulaTextNotRead, e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsNoSheetUntilStepEleven(bool async)
	{
		using var source = await XlsbPackage.OpenFileAsync("excel/binary.xlsb", async);
		var sheet = source.Sheets[0];

		var scanner = await Assert.ThrowsAsync<NotSupportedException>(
			() => Packages.Run(async, a => source.OpenScannerAsync(sheet, new SheetScanOptions { Limits = Packages.Limits }, a, CancellationToken.None)));
		Assert.Equal(XlsbSource.SheetsNotRead, scanner.Message);
		Assert.Throws<NotSupportedException>(() => source.LoadMergedCellsAsync(sheet, Packages.Limits, true, async, CancellationToken.None));
		Assert.Throws<NotSupportedException>(() => source.ReadDimensionAsync(sheet, Packages.Limits, async, CancellationToken.None));

		// Through the workbook: its sheets and names are there; a reader isn't, and a sheet's dimension reads as none.
		using var workbook = new ExcelWorkbook(source, ExcelReaderOptions.Default, false);
		Assert.Equal(ExcelFileFormat.Xlsb, workbook.Format);
		Assert.Equal(7, workbook.Sheets.Count);
		var reader = Assert.Throws<NotSupportedException>(() => workbook.OpenReader());
		Assert.Equal(XlsbSource.SheetsNotRead, reader.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task GivesTheWorkbookItsNames(bool async)
	{
		using var source = await XlsbPackage.OpenFileAsync("excel/messy.xlsb", async);
		using var workbook = new ExcelWorkbook(source, ExcelReaderOptions.Default, false);

		// As the .xlsx twin's workbook lists them, but for the names whose text waits for the decompiler.
		Assert.Equal(
			[
				"Filtered!_FilterDatabase hidden =Filtered!$A$1:$C$10 A1:C10",
				"Columns shown =Report!$B:$G B:G",
				"Constant shown =42 -",
				"Data shown =Report!$B$4:$G$15 B4:G15",
				"Deleted shown =#REF! -",
				"Dynamic shown = -",
				"Formula shown = -",
				"Report!Local shown =Report!$B$5:$B$7 B5:B7",
				"Tables!Local shown =Tables!$A$1:$C$4 A1:C4",
				"Report!Print_Area shown =Report!$B$1:$G$15 B1:G15",
				"Report!Print_Titles shown =Report!$4:$4 4:4",
				"Relative shown =Report!B5 B5",
				"Rows shown =Report!$4:$15 4:15",
				"Secret hidden =Report!$B$2 B2",
				"TableRef shown = -",
				"ThreeD shown =Tables:Filtered!$A$1 -",
				"Union shown = -",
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

	[Fact]
	public void StillRefusesAnXlsbAtTheOpen()
	{
		// Step 11 sends the open here; until then the dispatch is as it was.
		var e = Assert.Throws<NotSupportedException>(() => ExcelWorkbook.Open(CorpusFiles.PathOf("excel/binary.xlsb")));
		Assert.Equal(WorkbookPart.XlsbNotRead, e.Message);
	}
}
