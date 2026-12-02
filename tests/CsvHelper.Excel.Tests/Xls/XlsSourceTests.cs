using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Package;
using CsvHelper.Excel.Tests.Sheet;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Xls;

/// <summary>
/// The source of an <c>.xls</c> (Phase 10's steps 12 and 13): its open over a compound file's <c>Workbook</c> stream, the
/// shared strings read at each load through a stream of their own, formulas as text read from the open (step 15b, where
/// recommendation 36 refused them before), the sheets' scanner, merged ranges and dimension each through a stream of its
/// own, and the decryptor's hook through
/// the source (recommendation 3), with the tests' own decryptor, a new one for each stream.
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
	public async Task OpensWithFormulasAsText(bool async)
	{
		// Step 15b: the open reads formulas as text, its context made from every BoundSheet8, name and extern sheet.
		var file = XlsBook.Compound(XlsBook.Stream(XlsGlobals.Of("Data", "More"), XlsBook.EmptySheet(), XlsBook.EmptySheet()));

		using var source = await XlsBook.OpenAsync(file, async, new ExcelReaderOptions { Formulas = ExcelFormulas.FormulaText });
		Assert.Equal(FormulaLayout.Biff8, source.Workbook.Formulas.Layout);
		Assert.Equal(2, source.Workbook.Formulas.SheetCount);
		Assert.Equal(1, source.Workbook.BoundIndexOf(source.Sheets[1]));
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
	public async Task ReadsEachSheetThroughAStreamAndADecryptorOfItsOwn(bool async)
	{
		// A sheet's scanner, merged ranges and dimension (step 13), each from the sheet's BOF through a stream of its own, of
		// the plain stream and of the stream "encrypted" by the tests' decryptor, which reads alike: each a decryptor of its
		// own, decrypting from the record after the FilePass.
		var sheet = XlsSheetScannerTests.Sheet(
			[
				XlsSheetScannerTests.Rec(Biff8Type.Dimensions, XlsSheets.Dimensions(0, 2, 0, 2)), XlsSheetScannerTests.Rec(Biff8Type.LabelSst, XlsSheets.SharedCell(0, 0, 1)),
				XlsSheetScannerTests.Rec(Biff8Type.Rk, XlsSheets.RkCell(1, 1, (5u << 2) | 2)),
			],
			[XlsSheetScannerTests.Rec(Biff8Type.MergeCells, XlsSheets.MergeCells("A1:A2"))]);
		var plain = XlsGlobals.Of("Data", "Other") with { Strings = XlsBook.SharedStrings(SstString.Of("first", "second")) };
		var encrypted = plain with { FilePass = Concat(UInt16(1), UInt16(1), UInt16(1), new byte[48]) };
		var made = new List<TestDecryptor>();
		var described = new List<string>();
		foreach (var (globals, decryptors) in new (XlsGlobals, Func<IBiff8Decryptor>?)[] { (plain, null), (encrypted, () => Made(made)) })
		{
			var stream = XlsBook.Stream(globals, sheet, XlsBook.EmptySheet());
			using var source = await XlsBook.OpenAsync(XlsBook.Compound(globals.FilePass is null ? stream : TestDecryptor.Encrypt(stream)), async, windowSize: 64, decryptors: decryptors);
			var data = source.Sheets[0];
			var strings = await source.LoadSharedStringsAsync(Packages.Limits, async, CancellationToken.None);
			var merged = await source.LoadMergedCellsAsync(data, Packages.Limits, true, async, CancellationToken.None);
			var dimension = await source.ReadDimensionAsync(data, Packages.Limits, async, CancellationToken.None);
			var options = new SheetScanOptions { Limits = Packages.Limits, Strings = strings, Styles = source.Workbook.Styles, SkipEmptyRows = false, MergedCells = merged };
			using var scanner = await source.OpenScannerAsync(data, options, async, CancellationToken.None);
			var captured = new Captured(int.MaxValue);
			await Sheets.FillAllAsync(scanner, captured, async);
			described.Add($"{string.Join(", ", captured.Records)}; merged {string.Join(",", merged!.Ranges)}; dimension {dimension}");
		}

		Assert.Equal(Enumerable.Repeat("1: second, 2: second | number:5; merged A1:A2; dimension A1:B2", 2), described);

		// The DxGCol look: under SkipHiddenColumns a column no ColInfo covers sends the scanner to the sheet's EOF and back,
		// outside its 64-byte window, so that the records read again are decrypted again (the review's risk 7).
		var looking = XlsSheetScannerTests.Sheet(
			[
				XlsSheetScannerTests.Rec(Biff8Type.ColumnInfo, XlsSheets.ColumnInfo(1, 1, 2000, false)), XlsSheetScannerTests.Rec(Biff8Type.LabelSst, XlsSheets.SharedCell(0, 0, 1)),
				XlsSheetScannerTests.Rec(Biff8Type.Rk, XlsSheets.RkCell(1, 1, (5u << 2) | 2)), XlsSheetScannerTests.Rec(Biff8Type.Rk, XlsSheets.RkCell(2, 1, (6u << 2) | 2)),
			],
			[XlsSheetScannerTests.Rec(Biff8Type.MergeCells, XlsSheets.MergeCells("C1:D1")), XlsSheetScannerTests.Rec(Biff8Type.DefaultWidth, UInt16(0))]);
		var hidden = new List<string>();
		foreach (var (globals, decryptors) in new (XlsGlobals, Func<IBiff8Decryptor>?)[] { (plain, null), (encrypted, () => new TestDecryptor()) })
		{
			var stream = XlsBook.Stream(globals, looking, XlsBook.EmptySheet());
			using var source = await XlsBook.OpenAsync(XlsBook.Compound(globals.FilePass is null ? stream : TestDecryptor.Encrypt(stream)), async, windowSize: 64, decryptors: decryptors);
			var strings = await source.LoadSharedStringsAsync(Packages.Limits, async, CancellationToken.None);
			var options = new SheetScanOptions { Limits = Packages.Limits, Strings = strings, Styles = source.Workbook.Styles, SkipEmptyRows = false, SkipHiddenColumns = true };
			using var scanner = await source.OpenScannerAsync(source.Sheets[0], options, async, CancellationToken.None);
			var captured = new Captured(int.MaxValue);
			await Sheets.FillAllAsync(scanner, captured, async);
			hidden.Add(string.Join(", ", captured.Records));
		}

		Assert.Equal(Enumerable.Repeat("1: (), 2: number:5, 3: number:6", 2), hidden);

		// The globals', the strings', the merged walk's, the dimension's and the scanner's: each its own, every call past the FilePass.
		Assert.Equal(5, made.Count);
		Assert.All(made, d => Assert.True(d.Calls.Count > 0 && d.Calls.All(c => c.Offset > made[0].Calls[0].Offset - 4)));
	}

	/// <summary>Makes a decryptor of the tests' own and keeps it.</summary>
	/// <param name="made">The decryptors made.</param>
	/// <returns>The decryptor.</returns>
	private static IBiff8Decryptor Made(List<TestDecryptor> made)
	{
		var decryptor = new TestDecryptor();
		made.Add(decryptor);

		return decryptor;
	}
}
