using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Xls;

/// <summary>
/// The globals of an <c>.xls</c>'s <c>Workbook</c> stream (Phase 10's step 12): the three writers' files in the corpus against
/// their <c>.xlsx</c> twins and Excel's answers (the sheets with their states and kinds, the 1904 date system, the defined
/// names as decision 24 lists them and decision 23 renders them, the shared strings), the tables kept for the decompiler, and
/// synthetic globals for what the writers' files don't hold, at every window size.
/// </summary>
public class XlsWorkbookTests
{
	/// <summary>Excel's <c>.xls</c> files in the corpus, and the <c>.xlsx</c> each was saved from (its content set's, or its probe's).</summary>
	public static TheoryData<string, string> Twins { get; } = new()
	{
		{ "excel/basic.xls", "excel/basic.xlsx" },
		{ "excel/legacy.xls", "excel/basic.xlsx" },
		{ "windows/legacy-v4.xls", "excel/basic.xlsx" },
		{ "excel/typed.xls", "excel/typed.xlsx" },
		{ "excel/typed-1904.xls", "excel/typed-1904.xlsx" },
		{ "excel/messy.xls", "excel/messy.xlsx" },
		{ "excel/text.xls", "excel/text.xlsx" },
		{ "excel/dialog.xls", "excel/dialog.xlsm" },
		{ "excel/fill.xls", "excel/fill.xlsx" },
		{ "excel/errors.xls", "excel/errors.xlsx" },
		{ "excel/hidden.xls", "excel/hidden.xlsx" },
		{ "excel/hidden-norow.xls", "excel/hidden.xlsx" },
	};

	/// <summary>Every <c>.xls</c> of the corpus that isn't encrypted: Excel's, LibreOffice's and POI's.</summary>
	public static TheoryData<string> Files { get; } = new(
		((IEnumerable<object?[]>)Twins).Select(t => (string)t[0]!)
			.Concat(["libreoffice/basic.xls", "libreoffice/typed.xls", "libreoffice/messy.xls", "poi/hssf.xls", "poi/typed.xls", "poi/messy.xls"]));

	/// <summary>
	/// The corpus's encrypted <c>.xls</c> that Excel answered about, which open with the passwords <c>Encrypted.cs</c> records
	/// (Phase 10's step 14): every one but XOR obfuscation's, which CsvHelper.Excel refuses, and LibreOffice's chart, which
	/// Excel refuses, whose oracle is its twin (<c>EncryptedCorpusTests</c>).
	/// </summary>
	public static TheoryData<string> EncryptedXls { get; } = new(Crypto.EncryptedFiles.DecryptedXls.Select(f => f.File).Where(f => ExcelAnswers.Load(f) is { Refused: false }));

	/// <summary>Every <c>.xls</c> of the corpus with Excel's answers, encrypted ones too.</summary>
	public static TheoryData<string> FilesWithEncrypted { get; } = new(((IEnumerable<object?[]>)Files).Concat(EncryptedXls).Select(f => (string)f[0]!));

	/// <summary>The names of <c>messy</c>'s that aren't one 3-D reference or constant: their text waits for the decompiler.</summary>
	private static readonly HashSet<string> NotRendered = ["Dynamic", "Formula", "Union"];

	[Theory]
	[MemberData(nameof(Twins))]
	public async Task ReadsWhatItsXlsxTwinHas(string file, string twin)
	{
		foreach (var async in new[] { false, true })
		{
			using var source = await XlsBook.OpenFileAsync(file, async, windowSize: async ? 64 : Biff8Records.DefaultSize);
			using var archive = await Packages.Run(async, a => PackageArchive.OpenAsync(CorpusFiles.PathOf(twin), Packages.Limits, a, CancellationToken.None));
			var expected = await Packages.Run(async, a => WorkbookPart.LoadAsync(archive, Packages.Limits, a, CancellationToken.None));

			Assert.Equal(ExcelFileFormat.Xls, source.Format);
			Assert.Equal(expected.Date1904, source.Date1904);
			Assert.Equal(expected.Sheets.Select(s => (s.Index, s.Name, s.Visibility, s.Kind)), source.Sheets.Select(s => (s.Index, s.Name, s.Visibility, s.Kind)));
			Assert.All(source.Sheets, s => Assert.True(s.PartName is null && s.Problem is null && s.StreamOffset > 0 && s.HasLocator && s.Tables.Count == 0));

			// Names as the twin lists them, each with its text, or none until the decompiler; a structured reference is its
			// range in an .xls.
			Assert.Equal(
				expected.DefinedNames.Select(n => (n.Name, n.LocalSheetId, n.Hidden, NotRendered.Contains(n.Name) ? "" : n.Name == "TableRef" ? "Tables!$B$2:$B$4" : n.Text)),
				source.DefinedNames.Select(n => (n.Name, n.LocalSheetId, n.Hidden, n.Text)));

			// The shared strings, as the twin's, in the twin's order.
			var strings = await Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None));
			var twinStrings = await Packages.Run(async, a => SharedStrings.LoadAsync(archive, expected.SharedStringsPart, Packages.Limits, a, CancellationToken.None));
			Assert.Equal(XlsStringsTests.Texts(twinStrings), XlsStringsTests.Texts(strings));
		}
	}

	[Theory]
	[MemberData(nameof(FilesWithEncrypted))]
	public async Task ReadsTheNamesAsExcelDoes(string file)
	{
		var answers = ExcelAnswers.Load(file)!;
		using var source = await OpenAsync(file, true);

		// Excel lists the hidden names of a formula's newer functions, parameters and eta-reduced functions, which no .xlsx
		// lists and decision 24 leaves out; and names without text wait for the decompiler.
		var helpers = answers.Names.Where(n => n.Name.StartsWith("_xlfn.", StringComparison.Ordinal) || n.Name.StartsWith("_xlpm.", StringComparison.Ordinal) || n.Name.StartsWith("_xleta.", StringComparison.Ordinal)).ToList();
		Assert.All(helpers, n => Assert.False(n.Visible));
		var excel = answers.Names.Except(helpers).ToDictionary(n => n.Name, n => $"{(n.Visible ? "shown" : "hidden")} {n.RefersTo}");
		var ours = source.DefinedNames.ToDictionary(
			n => (n.LocalSheetId is { } sheet ? source.Sheets[sheet].Name + "!" : "") + (n.Name.StartsWith("_xlnm.", StringComparison.Ordinal) ? n.Name.Substring(6) : n.Name),
			n => $"{(n.Hidden ? "hidden" : "shown")} ={n.Text}");

		Assert.Equal(excel.Keys.OrderBy(k => k, StringComparer.Ordinal), ours.Keys.OrderBy(k => k, StringComparer.Ordinal));
		var differences = excel.Keys.Where(k => excel[k] != ours[k]).OrderBy(k => k, StringComparer.Ordinal).ToList();
		var listed = file.EndsWith("messy.xls", StringComparison.Ordinal) ? NotRendered.Concat(file == "excel/messy.xls" ? ["Deleted"] : []).OrderBy(n => n, StringComparer.Ordinal).ToList() : [];
		Assert.True(listed.SequenceEqual(differences), $"{file}: expected differences in [{string.Join(", ", listed)}], found:\n{string.Join("\n", differences.Select(k => $"{k}: ours {ours[k]}, Excel {excel[k]}"))}");
	}

	[Theory]
	[MemberData(nameof(FilesWithEncrypted))]
	public async Task ReadsTheWorksheetsAsExcelDoes(string file)
	{
		// Excel answers about the worksheets, in tab order; a chartsheet LibreOffice writes as a worksheet holding a chart is
		// one, and Excel lists it.
		var answers = ExcelAnswers.Load(file)!;
		using var source = await OpenAsync(file, false);

		Assert.Equal(answers.Date1904, source.Date1904);
		Assert.Equal(answers.Sheets.Keys, source.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet).Select(s => s.Name));
	}

	[Fact]
	public async Task KeepsEveryNameAndExternSheetForTheDecompiler()
	{
		using var typed = await XlsBook.OpenFileAsync("excel/typed.xls", false);

		// Every name the globals store, the newer functions' among them, though only Rate is listed; and POI's XLOOKUP as an
		// add-in's name.
		Assert.Equal(7, typed.Workbook.Names.Count);
		Assert.Contains(typed.Workbook.Names, n => n.Name == "_xlfn.XLOOKUP" && (n.Flags & Biff8Name.HiddenFlag) != 0);
		Assert.Equal([("Rate", "0.5")], typed.DefinedNames.Select(n => (n.Name, n.Text)));

		using var poi = await XlsBook.OpenFileAsync("poi/typed.xls", true);
		Assert.Equal([ExternBookKind.Self, ExternBookKind.AddIn], poi.Workbook.Externs.Books.Select(b => b.Kind));
		Assert.Equal(["XLOOKUP"], poi.Workbook.Externs.Books[1].Names);

		using var messy = await XlsBook.OpenFileAsync("excel/messy.xls", true);
		Assert.Equal([(0, 3, 3), (0, 0, 0), (0, -1, -1), (0, 2, 2), (0, 2, 3)], messy.Workbook.Externs.Sheets.Select(s => (s.Book, s.First, s.Last)));
		Assert.Equal(17, messy.Workbook.Names.Count);
		Assert.All(messy.Workbook.Names, n => Assert.NotEmpty(n.Formula));
		Assert.Equal(messy.Sheets.Select(s => s.Name), messy.Workbook.SheetNames);
	}

	[Theory]
	[MemberData(nameof(WindowSizes))]
	public async Task ReadsSyntheticGlobals(int window)
	{
		// Three worksheets, a hidden chart, a dialog sheet and a macro sheet, very hidden; the 1904 date system; formats;
		// externals of every kind; names of every shape.
		var globals = new XlsGlobals([("Data", 0, 0), ("Chart", 1, 2), ("Dialog", 0, 0), ("Macro", 2, 1), ("Q1 Orders", 0, 0)])
		{
			Date1904 = true,
			Formats = [(164, "0.000"), (164, "ignored"), (5, "\"$\"#,##0")],
			CellFormats = [0, 14, 164, 5],
			Externals = Concat(
				XlsBook.Record(Biff8Type.SupportingBook, XlsBook.SelfBook(5)),
				XlsBook.Record(Biff8Type.SupportingBook, XlsBook.ExternalBook("C:\\Other.xls", "First")),
				XlsBook.Record(Biff8Type.SupportingBook, XlsBook.AddInBook()),
				XlsBook.Record(Biff8Type.ExternName, XlsBook.ExternName("XLOOKUP")),
				XlsBook.Record(Biff8Type.ExternSheet, XlsBook.ExternSheets((0, 0, 0), (0, 4, 4), (1, 0, 0), (0, 0xFFFF, 0xFFFF)))),
			Names =
			[
				XlsBook.Name(0, 0, "Data", XlsBook.Area3d(0, 0, 9, 0, ColumnWord(3))),
				XlsBook.Name(Biff8Name.BuiltInFlag, 1, XlsBook.BuiltIn(6), XlsBook.Area3d(0, 0, 9, 0, ColumnWord(3))),
				XlsBook.Name(Biff8Name.BuiltInFlag | Biff8Name.HiddenFlag, 5, XlsBook.BuiltIn(13), XlsBook.Area3d(1, 0, 3, 0, 1)),
				XlsBook.Name(0, 0, "Other", XlsBook.Ref3d(2, 0, 0)),
				XlsBook.Name(0, 0, "Gone", Concat([0x3C], UInt16(3), new byte[4])),
				XlsBook.Name(0x000B, 0, "_xlfn.XLOOKUP", [0x1C, 0x1D]),
				XlsBook.Name(0, 0, "Undefined", []),
				XlsBook.Name(0, 0, "data", XlsBook.Ref3d(0, 0, 0)),
				XlsBook.Name(0, 0, "Text", XlsBook.String("hi")),
			],
		};
		var stream = XlsBook.Stream(globals, XlsBook.EmptySheet(), XlsBook.Substream(XlsBook.Chart), XlsBook.EmptySheet(dialog: true), XlsBook.Substream(XlsBook.Macro), XlsBook.EmptySheet());
		foreach (var async in new[] { false, true })
		{
			using var source = await XlsBook.OpenAsync(XlsBook.Compound(stream), async, windowSize: window);

			Assert.True(source.Date1904);
			Assert.Equal(
				["0 Data Visible Worksheet", "1 Chart Hidden Chartsheet", "2 Dialog Visible DialogSheet", "3 Macro VeryHidden MacroSheet", "4 Q1 Orders Visible Worksheet"],
				source.Sheets.Select(s => $"{s.Index} {s.Name} {s.Visibility} {s.Kind}"));
			Assert.Equal(
				[
					"Data workbook shown =Data!$A$1:$D$10",
					"_xlnm.Print_Area 0 shown =Data!$A$1:$D$10",
					"_xlnm._FilterDatabase 4 hidden ='Q1 Orders'!$A$1:$B$4",
					"Other workbook shown =",
					"Gone workbook shown =#REF!",
					"Text workbook shown =\"hi\"",
				],
				source.DefinedNames.Select(Describe));
			Assert.Equal(9, source.Workbook.Names.Count);
			Assert.Equal([ExternBookKind.Self, ExternBookKind.External, ExternBookKind.AddIn], source.Workbook.Externs.Books.Select(b => b.Kind));
			Assert.Equal("C:\\Other.xls", source.Workbook.Externs.Books[1].Link);
			Assert.Equal(["First"], source.Workbook.Externs.Books[1].Sheets);
			Assert.Equal(["XLOOKUP"], source.Workbook.Externs.Books[2].Names);

			// Every XF's format, and a code overriding its built-in id; of two codes with one id, the first.
			var styles = await Packages.Run(async, a => source.LoadStylesAsync(Packages.Limits, a, CancellationToken.None));
			Assert.Equal(4, styles.Count);
			Assert.Equal([0, 14, 164, 5], Enumerable.Range(0, 4).Select(styles.NumberFormatId));
			Assert.Equal("0.000", styles.FormatCode(164));
			Assert.Equal("\"$\"#,##0", styles.FormatCode(5));
			Assert.Equal(SheetCellKind.DateNumber, styles.NumberKind(1));
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LeavesOutVbaModulesAndRemapsTheirNeighboursNames(bool async)
	{
		// A VBA module (dt 6) between two worksheets: not listed, a name of its own left out with it, and a name of the
		// sheet after it scoped to that sheet's place among those listed. A module's substream isn't read.
		var globals = new XlsGlobals([("First", 0, 0), ("Module1", 2, 6), ("Second", 0, 0)])
		{
			Externals = Concat(XlsBook.Record(Biff8Type.SupportingBook, XlsBook.SelfBook(3)), XlsBook.Record(Biff8Type.ExternSheet, XlsBook.ExternSheets((0, 2, 2)))),
			Names = [XlsBook.Name(0, 2, "Mine", XlsBook.Ref3d(0, 0, 0)), XlsBook.Name(0, 3, "Yours", XlsBook.Ref3d(0, 1, 1))],
		};
		var stream = XlsBook.Stream(globals, XlsBook.EmptySheet(), [], XlsBook.EmptySheet());
		using var source = await XlsBook.OpenAsync(XlsBook.Compound(stream), async);

		Assert.Equal(["0 First", "1 Second"], source.Sheets.Select(s => $"{s.Index} {s.Name}"));
		Assert.Equal(["Yours 1 shown =Second!$B$2"], source.DefinedNames.Select(Describe));
		Assert.Equal(["First", "Module1", "Second"], source.Workbook.SheetNames);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task IgnoresReservedFields(bool async)
	{
		// Reserved bits and bytes set, as a writer may leave them, or leave them unencrypted in an encrypted file (step 8's
		// review): the globals' BOF's build fields, a BoundSheet8's bits above its state, a Lbl's flags' last two bits and its
		// six reserved bytes. Each reads as with zeros.
		var name = XlsBook.Name(Biff8Name.HiddenFlag | 0xC000, 0, "Block", XlsBook.Area3d(0, 1, 7, BiffBuilder.ColumnWord(1), BiffBuilder.ColumnWord(3)));
		name[6] = name[7] = name[10] = name[11] = name[12] = name[13] = 0xA5;
		var globals = new XlsGlobals([("Shown", 0xA4, 0), ("Hidden", 0xA5, 0)])
		{
			Externals = Concat(XlsBook.Record(Biff8Type.SupportingBook, XlsBook.SelfBook(2)), XlsBook.Record(Biff8Type.ExternSheet, XlsBook.ExternSheets((0, 0, 0)))),
			Names = [name],
		};
		var stream = XlsBook.Stream(globals, XlsBook.EmptySheet(), XlsBook.EmptySheet());
		Enumerable.Repeat((byte)0xA5, 12).ToArray().CopyTo(stream, 8);
		using var source = await XlsBook.OpenAsync(XlsBook.Compound(stream), async);

		Assert.Equal(["Shown Visible", "Hidden Hidden"], source.Sheets.Select(s => $"{s.Name} {s.Visibility}"));
		Assert.Equal(["Block workbook hidden =Shown!$B$2:$D$8"], source.DefinedNames.Select(Describe));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task NamesEveryBuiltInCodeAsAnXlsxDoes(bool async)
	{
		// [MS-XLS] 2.5.124's 14 codes; the _xlnm. prefix only for ECMA-376's seven reserves (Part 1, 18.2.5), as an .xlsx stores
		// them: Excel's own choice for the other seven isn't probed, and the corpus has only 6, 7 and 13.
		var codes = new[]
		{
			"Consolidate_Area", "Auto_Open", "Auto_Close", "Extract", "Database", "Criteria", "Print_Area", "Print_Titles", "Recorder", "Data_Form",
			"Auto_Activate", "Auto_Deactivate", "Sheet_Title", "_FilterDatabase",
		};
		var names = codes.Select((_, i) => XlsBook.Name(Biff8Name.BuiltInFlag, 1, XlsBook.BuiltIn(i), XlsBook.Ref3d(0, i, 0))).ToList();

		// A code past the table, and a built-in flag on a longer name, keep their text.
		names.Add(XlsBook.Name(Biff8Name.BuiltInFlag, 1, XlsBook.BuiltIn(14), XlsBook.Ref3d(0, 0, 0)));
		names.Add(XlsBook.Name(Biff8Name.BuiltInFlag, 1, "Long", XlsBook.Ref3d(0, 0, 0)));
		var globals = XlsGlobals.Of("Data") with
		{
			Externals = Concat(XlsBook.Record(Biff8Type.SupportingBook, XlsBook.SelfBook(1)), XlsBook.Record(Biff8Type.ExternSheet, XlsBook.ExternSheets((0, 0, 0)))),
			Names = names,
		};
		using var source = await XlsBook.OpenAsync(XlsBook.Compound(XlsBook.Stream(globals, XlsBook.EmptySheet())), async);

		Assert.Equal(
			[
				"_xlnm.Consolidate_Area", "Auto_Open", "Auto_Close", "_xlnm.Extract", "Database", "_xlnm.Criteria", "_xlnm.Print_Area", "_xlnm.Print_Titles", "Recorder",
				"Data_Form", "Auto_Activate", "Auto_Deactivate", "_xlnm.Sheet_Title", "_xlnm._FilterDatabase", ((char)14).ToString(), "Long",
			],
			source.DefinedNames.Select(n => n.Name));
		Assert.Equal([.. codes, ((char)14).ToString(), "Long"], source.Workbook.Names.Select(n => n.Name));
	}

	[Theory]
	[MemberData(nameof(WindowSizes))]
	public async Task ReadsRecordsThatRunOnIntoContinues(int window)
	{
		// A Lbl, an ExternSheet, a SupBook and a Format, each cut at every place of its body into a record and a Continue, but
		// in its string's characters, where a Continue starts with a flags byte (Biff8RecordsTests' text split at every place).
		static int Cut(int cut, int length, params (int Start, int End)[] characters)
		{
			var at = Math.Min(cut, length - 1);
			foreach (var (start, end) in characters)
			{
				if (at >= start && at < end)
				{
					return start - 1;
				}
			}

			return at;
		}

		var name = XlsBook.Name(0, 0, "Wide" + (char)0x65E5 + "Name", XlsBook.Area3d(0, 2, 5, 1, 3));
		var externs = XlsBook.ExternSheets((0, 0, 0), (1, 0, 0), (0, 0, 0));
		var book = XlsBook.ExternalBook("C:\\Path" + (char)0x65E5 + ".xls", "One", "Two");
		var format = XlsBook.Format(170, "0.0" + (char)0x20AC);
		for (var cut = 1; cut < 40; cut++)
		{
			var globals = XlsGlobals.Of("Data") with
			{
				Formats = [],
				CellFormats = [170],
				Externals = Concat(
					XlsBook.Record(Biff8Type.SupportingBook, XlsBook.SelfBook(1)),
					XlsBook.Continued(Biff8Type.SupportingBook, book, Cut(cut, book.Length, (5, 29), (32, 35), (38, 41))),
					XlsBook.Continued(Biff8Type.ExternSheet, externs, Math.Min(cut, externs.Length - 1)),
					XlsBook.Continued(Biff8Type.NumberFormat, format, Cut(cut, format.Length, (5, 13)))),
				Names = [],
			};
			var stream = XlsBook.Stream(globals, XlsBook.EmptySheet());

			// The Lbl's chain, inserted before the globals' EOF.
			var lbl = XlsBook.Continued(Biff8Type.Name, name, Cut(cut, name.Length, (15, 33)));
			stream = Insert(stream, lbl);
			using var source = await XlsBook.OpenAsync(XlsBook.Compound(stream), cut % 2 == 0, windowSize: window);

			Assert.Equal(["Wide" + (char)0x65E5 + "Name workbook shown =Data!$B$3:$D$6"], source.DefinedNames.Select(Describe));
			Assert.Equal("C:\\Path" + (char)0x65E5 + ".xls", source.Workbook.Externs.Books[1].Link);
			Assert.Equal(["One", "Two"], source.Workbook.Externs.Books[1].Sheets);
			Assert.Equal([(0, 0, 0), (1, 0, 0), (0, 0, 0)], source.Workbook.Externs.Sheets.Select(s => (s.Book, s.First, s.Last)));
			Assert.Equal("0.0" + (char)0x20AC, (await Packages.Run(false, a => source.LoadStylesAsync(Packages.Limits, a, CancellationToken.None))).FormatCode(170));
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesDamagedGlobals(bool async)
	{
		var plain = XlsBook.Stream(XlsGlobals.Of("Data", "More"), XlsBook.EmptySheet(), XlsBook.EmptySheet());
		var records = XlsBook.Records(plain).ToList();
		var sheet = records.First(r => r.Type == Biff8Type.BoundSheet);
		var eof = records.First(r => r.Type == Biff8Type.EndOfFile);

		// The first record not a BOF, or a BOF of BIFF5.
		await AssertRefusedAsync(Replace(plain, 0, UInt16(0x0042)), async, "at byte 0: the stream's first record is of type 0x0042, not a BIFF8 BOF (0x0809, version 0x0600).");
		await AssertRefusedAsync(Replace(plain, 4, UInt16(0x0500)), async, "at byte 0: the stream's BOF is of version 0x0500, not BIFF8's (0x0600).");

		// A FilePass past the BOF's next record (a WriteProtect may come between: TakesAFilePassAfterAWriteProtect).
		await AssertRefusedAsync(
			Insert(plain, XlsBook.Record(Biff8Type.FilePass, 1, 0, 1, 0)), async, "its FilePass is not right after the globals' BOF (or a WriteProtect after it), where an encrypted workbook's is.");

		// Substreams in the globals nested deeper than 2: the third BOF (risk 4, the design's "Limits").
		var nested = Concat(XlsBook.Record(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Chart)), XlsBook.Record(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Chart)));
		await AssertRefusedAsync(
			Insert(plain, Concat(nested, XlsBook.Record(Biff8Type.EndOfFile), XlsBook.Record(Biff8Type.EndOfFile))), async,
			$"at byte {eof.Offset + 20}: its BOF opens a substream inside a substream inside the globals, deeper than substreams nest.");

		// A sheet's state of 3, and a type Excel doesn't write.
		await AssertRefusedAsync(Replace(plain, sheet.Offset + 8, [3]), async, $"at byte {sheet.Offset}: a BoundSheet8's state (hsState), 3, is not a sheet state (0 visible, 1 hidden or 2 very hidden).");
		await AssertRefusedAsync(Replace(plain, sheet.Offset + 9, [5]), async, $"at byte {sheet.Offset}: a BoundSheet8's type (dt), 5, is not one of Excel's (0 a worksheet or dialog sheet, 1 a macro sheet, 2 a chart, 6 a VBA module).");

		// A sheet's substream inside the globals, at another sheet's, past the stream's end, or not at a BOF.
		await AssertRefusedAsync(Replace(plain, sheet.Offset + 4, UInt32(20)), async, $"at byte {sheet.Offset}: the substream of the sheet \"Data\" (its BoundSheet8's lbPlyPos), byte 20, is before the globals' end, at byte {eof.Offset + 4}.");
		var second = records.Where(r => r.Type == Biff8Type.BoundSheet).ElementAt(1);
		await AssertRefusedAsync(Replace(plain, second.Offset + 4, UInt32((uint)(eof.Offset + 4))), async, $"at byte {second.Offset}: the substream of the sheet \"More\" (its BoundSheet8's lbPlyPos), byte {eof.Offset + 4}, is another sheet's too.");
		await AssertRefusedAsync(Replace(plain, second.Offset + 4, UInt32(1_000_000)), async, $"at byte {second.Offset}: the substream of the sheet \"More\" (its BoundSheet8's lbPlyPos), byte 1000000, is past the stream's end.");
		await AssertRefusedAsync(
			Replace(plain, second.Offset + 4, UInt32((uint)(eof.Offset + 8))), async,
			$"at byte {second.Offset}: the substream of the sheet \"More\" (its BoundSheet8's lbPlyPos), byte {eof.Offset + 8}, doesn't start with a BIFF8 BOF: its first record is of type 0x0600.");

		// A sheet's BOF of BIFF5, or of a substream that isn't a worksheet's, chart's or macro sheet's (risk 4).
		var data = eof.Offset + 4;
		await AssertRefusedAsync(
			Replace(plain, data + 4, UInt16(0x0500)), async,
			$"at byte {sheet.Offset}: the substream of the sheet \"Data\" (its BoundSheet8's lbPlyPos), byte {data}, doesn't start with a BIFF8 BOF: its BOF is of version 0x0500.");
		await AssertRefusedAsync(
			Replace(plain, data + 6, UInt16(XlsBook.Globals)), async,
			$"at byte {sheet.Offset}: the substream of the sheet \"Data\" (its BoundSheet8's lbPlyPos), byte {data}, starts with the BOF of a substream of type 0x0005, not a worksheet's, chart's or macro sheet's.");

		// The globals without their EOF, a name without a name, and a name scoped past the sheets.
		await AssertRefusedAsync(plain.AsSpan(0, eof.Offset).ToArray(), async, $"at byte {eof.Offset}: the stream ends before the globals' EOF.");
		await AssertRefusedAsync(Insert(plain, XlsBook.Record(Biff8Type.Name, Concat(UInt16(0), [0, 0], UInt16(0), UInt16(0), UInt16(0), new byte[4])), true), async, "a Lbl has no name.");
		await AssertRefusedAsync(Insert(plain, XlsBook.Record(Biff8Type.Name, XlsBook.Name(0, 3, "Far", Integer(1))), true), async, "the defined name \"Far\" has the scope (itab) 3, which is not a sheet's: its sheets are 1 to 2.");

		// A Lbl's formula past its records.
		await AssertRefusedAsync(Insert(plain, XlsBook.Record(Biff8Type.Name, Concat(UInt16(0), [0, 1], UInt16(500), UInt16(0), UInt16(0), new byte[4], [0, (byte)'X'])), true), async, "a Lbl's formula (rgce) needs 500 bytes, and the record and its Continue records have 0 left.");
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task TakesAFilePassAfterAWriteProtect(bool async)
	{
		// A workbook with a password to open and one to modify: a WriteProtect right after the BOF, then the FilePass ([MS-XLS]'s
		// BOF [WriteProtect] [FilePass], as Excel writes WriteProtect for a password to modify), or the other order. Without a
		// decryptor, a caller's mistake, since the open always gives one; with one, read as the plain stream is.
		var plain = XlsGlobals.Of("Data", "More") with { Names = [XlsBook.Name(0, 0, "Text", XlsBook.String("value"))], Strings = XlsBook.SharedStrings(SstString.Of("first")) };
		foreach (var first in new[] { true, false })
		{
			var globals = plain with { FilePass = Concat(UInt16(1), UInt16(1), UInt16(1), new byte[48]), WriteProtectFirst = first };
			var stream = TestDecryptor.Encrypt(XlsBook.Stream(globals, XlsBook.EmptySheet(dialog: true), XlsBook.EmptySheet()));
			var e = await Assert.ThrowsAsync<InvalidOperationException>(() => XlsBook.OpenAsync(XlsBook.Compound(stream), async));
			Assert.Equal(XlsWorkbook.NoDecryptor, e.Message);

			using var source = await XlsBook.OpenAsync(XlsBook.Compound(stream), async, decryptors: () => new TestDecryptor());
			Assert.Equal(["Data DialogSheet", "More Worksheet"], source.Sheets.Select(s => $"{s.Name} {s.Kind}"));
			Assert.Equal(["Text workbook shown =\"value\""], source.DefinedNames.Select(Describe));
			Assert.Equal(["first"], XlsStringsTests.Texts(await Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None))));
			var filePass = XlsBook.Records(stream).First(r => r.Type == Biff8Type.FilePass);
			Assert.Equal(filePass.Offset + 4 + filePass.Body.Length, source.Workbook.DecryptFrom);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task TellsDialogSheetsOfSubstreamsOutOfTabOrder(bool async)
	{
		// The first sheet's substream after the second's, the second a dialog sheet, in one window: read right, plain and under
		// a decryptor (the review's bug 3: a seek back into records a forward seek passed handed them out undecrypted).
		var globals = XlsGlobals.Of("First", "Second");
		var stream = XlsBook.Stream(globals, XlsBook.EmptySheet(dialog: true), XlsBook.EmptySheet());
		var bound = XlsBook.Records(stream).Where(r => r.Type == Biff8Type.BoundSheet).ToList();
		var swapped = Replace(Replace(stream, bound[0].Offset + 4, bound[1].Body.AsSpan(0, 4).ToArray()), bound[1].Offset + 4, bound[0].Body.AsSpan(0, 4).ToArray());
		using (var source = await XlsBook.OpenAsync(XlsBook.Compound(swapped), async))
		{
			Assert.Equal(["First Worksheet", "Second DialogSheet"], source.Sheets.Select(s => $"{s.Name} {s.Kind}"));
		}

		var encrypted = XlsBook.Stream(globals with { FilePass = Concat(UInt16(1), UInt16(1), UInt16(1), new byte[48]) }, XlsBook.EmptySheet(dialog: true), XlsBook.EmptySheet());
		bound = XlsBook.Records(encrypted).Where(r => r.Type == Biff8Type.BoundSheet).ToList();
		var cipher = TestDecryptor.Encrypt(encrypted);
		cipher = Replace(Replace(cipher, bound[0].Offset + 4, bound[1].Body.AsSpan(0, 4).ToArray()), bound[1].Offset + 4, bound[0].Body.AsSpan(0, 4).ToArray());
		foreach (var window in new[] { Biff8Records.MinimumSize, 13, 64, Biff8Records.DefaultSize })
		{
			using var source = await XlsBook.OpenAsync(XlsBook.Compound(cipher), async, windowSize: window, decryptors: () => new TestDecryptor());
			Assert.Equal(["First Worksheet", "Second DialogSheet"], source.Sheets.Select(s => $"{s.Name} {s.Kind}"));
		}
	}

	[Theory]
	[MemberData(nameof(WindowSizes))]
	public async Task ReadsEncryptedRecordsThatRunOnIntoContinues(int window)
	{
		// A Lbl, a SupBook with its sheets, an ExternSheet and a Format, each with Continues, decrypted through the globals'
		// reader (risk 5): each Continue a record of its own, decrypted at its offset before the chain is read.
		var name = XlsBook.Name(0, 0, "Wide" + (char)0x65E5 + "Name", XlsBook.Area3d(0, 2, 5, 1, 3));
		var externs = XlsBook.ExternSheets((0, 0, 0), (1, 1, 1), (0, 0, 0));
		var book = XlsBook.ExternalBook("C:\\Path" + (char)0x65E5 + ".xls", "One", "Two");
		var format = XlsBook.Format(170, "0.0" + (char)0x20AC);
		var globals = XlsGlobals.Of("Data") with
		{
			FilePass = Concat(UInt16(1), UInt16(1), UInt16(1), new byte[48]),
			CellFormats = [170],
			Externals = Concat(
				XlsBook.Record(Biff8Type.SupportingBook, XlsBook.SelfBook(1)),
				XlsBook.Continued(Biff8Type.SupportingBook, book, 3, 4, 29, 31),
				XlsBook.Record(Biff8Type.ExternName, XlsBook.ExternName("Rate")),
				XlsBook.Continued(Biff8Type.ExternSheet, externs, 1, 7, 13),
				XlsBook.Continued(Biff8Type.NumberFormat, format, 2, 4),
				XlsBook.Continued(Biff8Type.Name, name, 6, 14)),
		};
		foreach (var async in new[] { false, true })
		{
			var stream = TestDecryptor.Encrypt(XlsBook.Stream(globals, XlsBook.EmptySheet()));
			using var source = await XlsBook.OpenAsync(XlsBook.Compound(stream), async, windowSize: window, decryptors: () => new TestDecryptor());

			Assert.Equal(["Wide" + (char)0x65E5 + "Name workbook shown =Data!$B$3:$D$6"], source.DefinedNames.Select(Describe));
			Assert.Equal("C:\\Path" + (char)0x65E5 + ".xls", source.Workbook.Externs.Books[1].Link);
			Assert.Equal(["One", "Two"], source.Workbook.Externs.Books[1].Sheets);
			Assert.Equal(["Rate"], source.Workbook.Externs.Books[1].Names);
			Assert.Equal([(0, 0, 0), (1, 1, 1), (0, 0, 0)], source.Workbook.Externs.Sheets.Select(s => (s.Book, s.First, s.Last)));
			Assert.Equal("0.0" + (char)0x20AC, (await Packages.Run(async, a => source.LoadStylesAsync(Packages.Limits, a, CancellationToken.None))).FormatCode(170));
		}
	}

	[Fact]
	public async Task WritesTheRecordsAsExcelDoes()
	{
		// Recommendation 30's builder against Excel's own bytes (risk 2): legacy.xls's SST, 58 strings (three UTF-16, one rich,
		// a 32,767-character one) over an SST and four Continues of 8,224 bytes, rebuilt from what each string holds; and
		// messy.xls's BoundSheet8s, SupBook, ExternSheet and Lbls, rebuilt from what the reader read of them.
		var legacy = await XlsBook.WorkbookStreamAsync("excel/legacy.xls");
		var records = XlsBook.Records(legacy).ToList();
		var sst = records.FindIndex(r => r.Type == Biff8Type.SharedStrings);
		var chain = records.Skip(sst).TakeWhile((r, i) => i == 0 || r.Type == Biff8Type.Continue).ToList();
		var last = chain[chain.Count - 1];
		var (strings, total) = SstStrings(chain.Select(r => r.Body).ToList());
		Assert.Equal(58, strings.Count);
		Assert.Equal([3, 1], new[] { strings.Count(s => s.Utf16 == true), strings.Count(s => s.Runs > 0) });
		Assert.Equal(legacy.AsSpan(chain[0].Offset, last.Offset + 4 + last.Body.Length - chain[0].Offset).ToArray(), XlsBook.SharedStrings(strings, total: total));

		var messy = await XlsBook.WorkbookStreamAsync("excel/messy.xls");
		var globals = XlsBook.Records(messy).TakeWhile(r => r.Type != Biff8Type.EndOfFile).ToList();
		using var source = await XlsBook.OpenFileAsync("excel/messy.xls", false);
		var kinds = new Dictionary<ExcelSheetKind, int> { [ExcelSheetKind.Worksheet] = 0, [ExcelSheetKind.DialogSheet] = 0, [ExcelSheetKind.MacroSheet] = 1, [ExcelSheetKind.Chartsheet] = 2 };
		Assert.Equal(
			globals.Where(r => r.Type == Biff8Type.BoundSheet).Select(r => Hex(r.Body)),
			source.Sheets.Select(s => Hex(XlsBook.BoundSheet((uint)s.StreamOffset, s.Name, (int)s.Visibility, kinds[s.Kind]))));
		var externs = source.Workbook.Externs;
		Assert.Equal(globals.Single(r => r.Type == Biff8Type.SupportingBook).Body, XlsBook.SelfBook(source.Workbook.SheetNames.Count));
		Assert.Equal(globals.Single(r => r.Type == Biff8Type.ExternSheet).Body, XlsBook.ExternSheets([.. externs.Sheets.Select(s => (s.Book, s.First, s.Last))]));
		var codes = new[] { "Consolidate_Area", "Auto_Open", "Auto_Close", "Extract", "Database", "Criteria", "Print_Area", "Print_Titles", "Recorder", "Data_Form", "Auto_Activate", "Auto_Deactivate", "Sheet_Title", "_FilterDatabase" };
		Assert.Equal(
			globals.Where(r => r.Type == Biff8Type.Name).Select(r => Hex(r.Body)),
			source.Workbook.Names.Select(n => Hex(XlsBook.Name(n.Flags, n.Scope, (n.Flags & Biff8Name.BuiltInFlag) != 0 ? XlsBook.BuiltIn(Array.IndexOf(codes, n.Name)) : n.Name, n.Formula, n.Extra))));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAnEncryptedStreamWithoutADecryptor(bool async)
	{
		// The open always gives an encrypted stream a decryptor (Phase 10's step 14), so records without one are a caller's
		// mistake: a sniff that disagreed with this reader would end here, where a fuzzer sees it.
		var globals = XlsGlobals.Of("Data") with { FilePass = Concat(UInt16(1), UInt16(1), UInt16(1), new byte[48]) };
		var stream = TestDecryptor.Encrypt(XlsBook.Stream(globals, XlsBook.EmptySheet()));

		var e = await Assert.ThrowsAsync<InvalidOperationException>(() => XlsBook.OpenAsync(XlsBook.Compound(stream), async));
		Assert.Equal(XlsWorkbook.NoDecryptor, e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task HoldsTheGlobalsWithinMaxPartSize(bool async)
	{
		// 400 XFs of 24 bytes: 9,600 bytes held, past a MaxPartSize of 8,000; within one of 12,000.
		var globals = XlsGlobals.Of("Data") with { CellFormats = [.. Enumerable.Repeat(0, 400)] };
		var file = XlsBook.Compound(XlsBook.Stream(globals, XlsBook.EmptySheet()));

		var e = await Assert.ThrowsAsync<InvalidDataException>(() => XlsBook.OpenAsync(file, async, new ExcelReaderOptions { MaxPartSize = 8000 }));
		Assert.Contains("the workbook's sheets, formats, names and extern sheets take more than ExcelReaderOptions.MaxPartSize (8000 bytes).", e.Message);
		Assert.False(RecordError.TryGet(e, out _, out _));
		using var source = await XlsBook.OpenAsync(file, async, new ExcelReaderOptions { MaxPartSize = 12000 });
		Assert.Equal(400, (await Packages.Run(async, a => source.LoadStylesAsync(Packages.Limits, a, CancellationToken.None))).Count);
	}

	/// <summary>The window sizes the globals are read at: a header's 4 bytes, odd sizes, and the default.</summary>
	public static TheoryData<int> WindowSizes => new() { Biff8Records.MinimumSize, 13, 64, Biff8Records.DefaultSize };

	/// <summary>A name, as the tests compare names.</summary>
	/// <param name="name">The name.</param>
	/// <returns>Its name, scope, state and text.</returns>
	internal static string Describe(WorkbookName name) => $"{name.Name} {(name.LocalSheetId is { } sheet ? sheet.ToString(System.Globalization.CultureInfo.InvariantCulture) : "workbook")} {(name.Hidden ? "hidden" : "shown")} ={name.Text}";

	/// <summary>A stream with bytes put in place of others.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="offset">Where.</param>
	/// <param name="bytes">The bytes.</param>
	/// <returns>A copy, changed.</returns>
	internal static byte[] Replace(byte[] stream, int offset, byte[] bytes)
	{
		var copy = stream.ToArray();
		bytes.CopyTo(copy, offset);

		return copy;
	}

	/// <summary>
	/// A stream with records put in the globals: right after the BOF, or before the globals' EOF; the sheets' offsets, which
	/// the insertion moves, are moved with it.
	/// </summary>
	/// <param name="stream">The stream.</param>
	/// <param name="records">The records.</param>
	/// <param name="beforeEnd">Whether they go before the globals' EOF; else after the BOF's next record.</param>
	/// <returns>The stream.</returns>
	internal static byte[] Insert(byte[] stream, byte[] records, bool beforeEnd = true)
	{
		var all = XlsBook.Records(stream).ToList();
		var at = beforeEnd ? all.First(r => r.Type == Biff8Type.EndOfFile).Offset : all[2].Offset;
		var moved = stream.ToArray();
		foreach (var (offset, type, _) in all.Where(r => r.Type == Biff8Type.BoundSheet))
		{
			var place = BitConverter.ToUInt32(moved, offset + 4);
			BitConverter.GetBytes(place + (uint)records.Length).CopyTo(moved, offset + 4);
		}

		return Concat(moved.AsSpan(0, at).ToArray(), records, moved.AsSpan(at).ToArray());
	}

	/// <summary>
	/// Opens a corpus <c>.xls</c>'s source: a plain one through <see cref="XlsBook.OpenFileAsync"/>; an encrypted one through
	/// the open's dispatch with the password <c>Encrypted.cs</c> records, which reads and unlocks its <c>FilePass</c> (Phase
	/// 10's step 14).
	/// </summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <param name="async">Whether to open asynchronously.</param>
	/// <returns>The source, which owns the file.</returns>
	private static async Task<WorkbookSource> OpenAsync(string file, bool async)
	{
		var encrypted = CsvHelper.Excel.Corpus.Encrypted.Find(file);
		if (encrypted is null)
		{
			return await XlsBook.OpenFileAsync(file, async);
		}

		var options = new ExcelReaderOptions { Password = encrypted.Password };
		var input = await Packages.Run(async, a => WorkbookInput.OpenAsync(CorpusFiles.PathOf(file), options.Limits, a, CancellationToken.None));

		return await Packages.Run(async, a => WorkbookSource.OpenAsync(input, options, a, CancellationToken.None));
	}

	/// <summary>
	/// The strings of an <c>SST</c> and its <c>Continue</c>s, as their headers say (a test's own reading, not
	/// <see cref="XlsStrings"/>'s): each string's text, width, rich text runs' bytes and phonetic bytes, and the SST's
	/// <c>cstTotal</c>.
	/// </summary>
	/// <param name="bodies">The SST's body and its Continues'.</param>
	/// <returns>The strings, and the cells that use them.</returns>
	private static (List<SstString> Strings, int Total) SstStrings(List<byte[]> bodies)
	{
		var piece = 0;
		var at = 8;
		byte[] Take(int count)
		{
			var taken = new List<byte>();
			while (taken.Count < count)
			{
				if (at == bodies[piece].Length)
				{
					piece++;
					at = 0;
				}

				var n = Math.Min(count - taken.Count, bodies[piece].Length - at);
				taken.AddRange(bodies[piece].AsSpan(at, n).ToArray());
				at += n;
			}

			return [.. taken];
		}

		var strings = new List<SstString>();
		var unique = BitConverter.ToInt32(bodies[0], 4);
		for (var i = 0; i < unique; i++)
		{
			var count = BitConverter.ToUInt16(Take(2), 0);
			var flags = Take(1)[0];
			var runs = (flags & 0x08) != 0 ? BitConverter.ToUInt16(Take(2), 0) : 0;
			var phonetic = (flags & 0x04) != 0 ? BitConverter.ToInt32(Take(4), 0) : 0;
			var wide = (flags & 1) != 0;
			var text = new System.Text.StringBuilder();
			while (text.Length < count)
			{
				if (at == bodies[piece].Length)
				{
					piece++;
					at = 0;
					wide = (Take(1)[0] & 1) != 0;
				}

				var size = wide ? 2 : 1;
				var n = Math.Min(count - text.Length, (bodies[piece].Length - at) / size);
				for (var c = 0; c < n; c++)
				{
					text.Append(wide ? (char)BitConverter.ToUInt16(bodies[piece], at + (2 * c)) : (char)bodies[piece][at + c]);
				}

				at += n * size;
			}

			var runBytes = Take(4 * runs);
			Assert.Equal(0, phonetic);
			strings.Add(new SstString(text.ToString(), runs, 0, (flags & 1) != 0, runs > 0 ? runBytes : null));
		}

		return (strings, BitConverter.ToInt32(bodies[0], 0));
	}

	/// <summary>Bytes as hex.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>Their hex.</returns>
	private static string Hex(byte[] bytes) => Biff8RecordsTests.Hex(bytes);

	/// <summary>Checks that a stream's open is refused as damage, at every window size.</summary>
	/// <param name="stream">The <c>Workbook</c> stream.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="ending">How the message ends.</param>
	/// <returns>A task that completes when it is checked.</returns>
	private static async Task AssertRefusedAsync(byte[] stream, bool async, string ending)
	{
		foreach (var window in new[] { Biff8Records.MinimumSize, Biff8Records.DefaultSize })
		{
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => XlsBook.OpenAsync(XlsBook.Compound(stream), async, windowSize: window));
			Assert.StartsWith("The records of the Workbook stream can't be read at byte ", e.Message);
			Assert.EndsWith(ending, e.Message);
		}
	}
}
