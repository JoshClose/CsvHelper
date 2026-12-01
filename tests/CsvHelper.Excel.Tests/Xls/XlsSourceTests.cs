using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Package;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Xls;

/// <summary>
/// The source of an <c>.xls</c> (Phase 10's step 12): its open over a compound file's <c>Workbook</c> stream, the shared
/// strings read at each load through a stream of their own, formulas as text refused at the open (recommendation 36), and
/// the decryptor's hook through the source (recommendation 3), with the tests' own decryptor, a new one for each stream.
/// </summary>
public class XlsSourceTests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task OpensAWorkbookStreamAndReadsItsStringsAtEachLoad(bool async)
	{
		var globals = XlsGlobals.Of("Data", "More") with { Strings = XlsBook.SharedStrings(SstString.Of("one", "two")) };
		using var source = await XlsBook.OpenAsync(XlsBook.Compound(XlsBook.Stream(globals, XlsBook.EmptySheet(), XlsBook.EmptySheet())), async);

		Assert.Equal(ExcelFileFormat.Xls, source.Format);
		Assert.False(source.IsDisposed);
		Assert.Equal(["Data", "More"], source.Sheets.Select(s => s.Name));
		var first = await Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None));
		var second = await Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None));
		Assert.NotSame(first, second);
		Assert.Equal(["one", "two"], XlsStringsTests.Texts(first));
		Assert.Equal(["one", "two"], XlsStringsTests.Texts(second));

		// A workbook without an SST has no shared strings.
		using var plain = await XlsBook.OpenAsync(XlsBook.Compound(XlsBook.Stream(XlsGlobals.Of("Data"), XlsBook.EmptySheet())), async);
		Assert.Same(SharedStrings.Empty, await Packages.Run(async, a => plain.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None)));
		source.Dispose();
		Assert.True(source.IsDisposed);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesFormulasAsTextAtTheOpen(bool async)
	{
		var file = XlsBook.Compound(XlsBook.Stream(XlsGlobals.Of("Data"), XlsBook.EmptySheet()));

		var e = await Assert.ThrowsAsync<NotSupportedException>(() => XlsBook.OpenAsync(file, async, new ExcelReaderOptions { Formulas = ExcelFormulas.FormulaText }));
		Assert.Equal(XlsSource.FormulaTextNotRead, e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAnEncryptedStreamThroughADecryptorForEachStream(bool async)
	{
		// The globals and the shared strings "encrypted" by the tests' decryptor after a FilePass: read through the hook as the
		// plain stream reads, each stream with a decryptor of its own, decrypting from the record after the FilePass.
		var plain = XlsGlobals.Of("Data", "Q1 Orders") with
		{
			Strings = XlsBook.SharedStrings(SstString.Of("first", "second", new string('x', 9000))),
			Names = [XlsBook.Name(0, 0, "Text", XlsBook.String("value"))],
		};
		var encrypted = plain with { FilePass = Concat(UInt16(1), UInt16(1), UInt16(1), new byte[48]) };
		var stream = TestDecryptor.Encrypt(XlsBook.Stream(encrypted, XlsBook.EmptySheet(), XlsBook.EmptySheet()));
		var made = new List<TestDecryptor>();
		using var source = await XlsBook.OpenAsync(XlsBook.Compound(stream), async, windowSize: 64, decryptors: () =>
		{
			var decryptor = new TestDecryptor();
			made.Add(decryptor);

			return decryptor;
		});

		Assert.Equal(["Data", "Q1 Orders"], source.Sheets.Select(s => s.Name));
		Assert.Equal(["Text workbook shown =\"value\""], source.DefinedNames.Select(XlsWorkbookTests.Describe));
		var strings = await Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None));
		Assert.Equal(["first", "second", new string('x', 9000)], XlsStringsTests.Texts(strings));
		Assert.Equal(2, made.Count);
		var filePass = XlsBook.Records(stream).First(r => r.Type == Biff8Type.FilePass);
		Assert.Equal(filePass.Offset + 4 + filePass.Body.Length, source.Workbook.DecryptFrom);
		Assert.All(made, d => Assert.True(d.Calls.Count > 0 && d.Calls.All(c => c.Offset > source.Workbook.DecryptFrom)));

		// The globals' calls in stream order; the shared strings' from the SST on.
		Assert.Equal(made[0].Calls.OrderBy(c => c.Offset), made[0].Calls);
		var sst = XlsBook.Records(stream).First(r => r.Type == Biff8Type.SharedStrings);
		Assert.Equal(sst.Offset + 4, made[1].Calls[0].Offset);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CountsNestedSubstreamsOfAnEncryptedStreamByTheirTypesAlone(bool async)
	{
		// A nested chart's BOF whose body is no BOF's (0xA5s, the bytes a BOF's body would have if an encryptor garbled it, as
		// LibreOffice's encrypted chart's records are; the tests' decryptor itself leaves every BOF clear), in the globals and in
		// two worksheets of an encrypted stream: counted by its type, its version never read. A worksheet's walk to its WsBool
		// stops at a nested substream's BOF, which [MS-XLS]'s grammar puts after the WsBool, so a dialog sheet whose WsBool
		// comes after one, or inside one, is read as a worksheet.
		var chart = Concat(XlsBook.Record(Biff8Type.BeginOfFile, Enumerable.Repeat((byte)0xA5, 16).ToArray()), XlsBook.Record(Biff8Type.EndOfFile));
		var dialog = XlsBook.Record(Biff8Type.SheetFlags, UInt16(0x04D1));
		var globals = XlsGlobals.Of("Dialog", "Charted", "Inside") with { FilePass = Concat(UInt16(1), UInt16(1), UInt16(1), new byte[48]) };
		var inside = Concat(XlsBook.Record(Biff8Type.BeginOfFile, Enumerable.Repeat((byte)0xA5, 16).ToArray()), dialog, XlsBook.Record(Biff8Type.EndOfFile));
		var sheets = new[] { XlsBook.Substream(XlsBook.Worksheet, dialog, chart), XlsBook.Substream(XlsBook.Worksheet, chart, dialog), XlsBook.Substream(XlsBook.Worksheet, inside) };
		var stream = TestDecryptor.Encrypt(XlsWorkbookTests.Insert(XlsBook.Stream(globals, sheets), chart));
		using var source = await XlsBook.OpenAsync(XlsBook.Compound(stream), async, decryptors: () => new TestDecryptor());

		Assert.Equal(["Dialog DialogSheet", "Charted Worksheet", "Inside Worksheet"], source.Sheets.Select(s => $"{s.Name} {s.Kind}"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesTheSheetsUntilStep13(bool async)
	{
		using var source = await XlsBook.OpenFileAsync("excel/legacy.xls", async);
		var sheet = source.Sheets[0];
		var options = new SheetScanOptions { Limits = Packages.Limits, Strings = SharedStrings.Empty, Styles = StyleTable.Empty };

		Assert.Equal(XlsSource.SheetsNotRead, Assert.Throws<NotSupportedException>(() => source.OpenScannerAsync(sheet, options, async, CancellationToken.None)).Message);
		Assert.Equal(XlsSource.SheetsNotRead, Assert.Throws<NotSupportedException>(() => source.LoadMergedCellsAsync(sheet, Packages.Limits, true, async, CancellationToken.None)).Message);
		Assert.Equal(XlsSource.SheetsNotRead, Assert.Throws<NotSupportedException>(() => source.ReadDimensionAsync(sheet, Packages.Limits, async, CancellationToken.None)).Message);
	}
}
