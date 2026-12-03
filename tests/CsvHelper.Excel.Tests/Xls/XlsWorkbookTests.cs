using CsvHelper.Excel.Tests.Api;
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
		{ "excel/builtin-names.xls", "excel/builtin-names.xlsx" },
		{ "excel/builtin-codes.xls", "excel/builtin-codes.xlsx" },
		{ "excel/builtin-codes-more.xls", "excel/builtin-codes-more.xlsx" },
		{ "excel/catalog.xls", "excel/catalog.xlsx" },
		{ "excel/fidelity.xls", "excel/fidelity.xlsx" },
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

	/// <summary>Probe A's patched <c>.xls</c>: Excel's <c>builtin-names.xls</c> with 17 built-in <c>Lbl</c>s added after Excel's.</summary>
	private const string PatchedCopy = "excel/builtin-codes.xls";

	/// <summary>Session K2's names probe's <c>.xls</c>: probe A with nine names added, flagged or not, each with a range of its own.</summary>
	private const string MoreCopy = "excel/builtin-codes-more.xls";

	/// <summary>
	/// The names of probe A's <c>.xls</c> (session K1's <c>builtin-names.xls</c> and its patched copy) whose text isn't their
	/// twin's, by name and scope: the five names relative to <c>A1</c> that wrap do so at the <c>.xls</c>'s grid's end, as
	/// Excel's answers about the <c>.xls</c> show. <c>Data</c>'s print titles, a union, read as the twin's since step 15b.
	/// </summary>
	private static readonly Dictionary<(string Name, int Scope), string> ProbeTexts = new()
	{
		[("Rel_Column", -1)] = "Data!IV:IV",
		[("Rel_Left", -1)] = "Data!IV1",
		[("Rel_Row", -1)] = "Data!65536:65536",
		[("Rel_Up", -1)] = "Data!A65536",
		[("Rel_UpLeft", -1)] = "Data!IV65536",
	};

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

			// Names as the twin lists them, each with its text, decompiled (step 15b); a structured reference is its range in an
			// .xls, and probe A's names their own (ProbeTexts). The patched copy's are compared by name and scope, since the
			// tool added its names after Excel's.
			Assert.Equal(
				InOrder(file, expected.DefinedNames.Select(n => (n.Name, n.LocalSheetId, n.Hidden, n.Name == "TableRef" ? "Tables!$B$2:$B$4" : ProbeText(file, n)))),
				InOrder(file, source.DefinedNames.Select(n => (n.Name, n.LocalSheetId, n.Hidden, n.Text))));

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
		// lists and decision 24 leaves out. Two names Excel shows alike (a built-in and a plain name of its text, which the
		// follow-up made two names) are compared as lists, so that such a pair compares rather than throws (its review's R4).
		var helpers = answers.Names.Where(n => n.Name.StartsWith("_xlfn.", StringComparison.Ordinal) || n.Name.StartsWith("_xlpm.", StringComparison.Ordinal) || n.Name.StartsWith("_xleta.", StringComparison.Ordinal)).ToList();
		Assert.All(helpers, n => Assert.False(n.Visible));
		var excel = Lists(answers.Names.Except(helpers).Select(n => (n.Name, $"{(n.Visible ? "shown" : "hidden")} {n.RefersTo}")));
		var ours = Lists(source.DefinedNames.Select(n => (
			(n.LocalSheetId is { } sheet ? SheetLocation.Quote(source.Sheets[sheet].Name) + "!" : "") + (n.Name.StartsWith("_xlnm.", StringComparison.Ordinal) ? n.Name.Substring(6) : n.Name),
			$"{(n.Hidden ? "hidden" : "shown")} ={n.Text}")));

		Assert.Equal(excel.Keys.OrderBy(k => k, StringComparer.Ordinal), ours.Keys.OrderBy(k => k, StringComparer.Ordinal));
		var differences = excel.Keys.Where(k => excel[k] != ours[k]).OrderBy(k => k, StringComparer.Ordinal).ToList();
		List<string> listed = file == "excel/messy.xls" ? ["Deleted"] : [];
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
					"Other workbook shown =[1]First!$A$1",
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
		// Each code 0 to 13 alone, as Excel's .xlsx names it: _xlnm. and the text Excel's own saves pair it with
		// (ExcelsCodesAsync), all 14 alike (session K1's probe A).
		var codes = await ExcelsCodesAsync();
		var names = Enumerable.Range(0, 14).Select(c => XlsBook.Name(Biff8Name.BuiltInFlag, 1, XlsBook.BuiltIn(c), XlsBook.Ref3d(0, c, 0))).ToList();

		// Past the table: first what probe A's patched copy shows (Excel takes a flagged name's first character for its code,
		// and names a code past 13 _Builtin0, followed by the rest); then the user's two readings, which session K2 confirmed:
		// a longer name whose first character is 15 to 69 (Criteria's C, 67), a lone code of 70 and up, a code 14 followed by
		// more, and a first character that is a surrogate pair, taken whole (a high surrogate without its low one, which the
		// reader decodes as U+FFFD, is one character); then R2's two .xls cases as Excel reads them (K2, the user's decision of
		// 2026-12-01): a longer name whose first character is a code 0 to 13 is the code's text and the rest (code 6 shown,
		// 0 and 13 inferred), and every lone code past 13 is _Builtin0 (15 and 69 shown).
		var pair = new string([(char)0xD83D, (char)0xDE00]);
		var others = new (string Stored, string Read)[]
		{
			(XlsBook.BuiltIn(14), "_Builtin0"),
			("Flagged_Name", "_Builtin0lagged_Name"),
			("Print_Area", "_Builtin0rint_Area"),
			("Criteria", "_Builtin0riteria"),
			("F", "_Builtin0"),
			(XlsBook.BuiltIn(0xFF), "_Builtin0"),
			(XlsBook.BuiltIn(14) + "Tail", "_Builtin0Tail"),
			(pair + "Tail", "_Builtin0Tail"),
			(pair, "_Builtin0"),
			(pair.Substring(0, 1) + "Tail", "_Builtin0Tail"),
			(XlsBook.BuiltIn(6) + "Rest", "Print_AreaRest"),
			(XlsBook.BuiltIn(0) + "Tail", "Consolidate_AreaTail"),
			(XlsBook.BuiltIn(13) + "Tail", "_FilterDatabaseTail"),
			(XlsBook.BuiltIn(15), "_Builtin0"),
			("E", "_Builtin0"),
		};
		names.AddRange(others.Select(o => XlsBook.Name(Biff8Name.BuiltInFlag, 1, o.Stored, XlsBook.Ref3d(0, 0, 0))));

		// A built-in's text without the flag is the built-in, as Excel reads Print_Area so (R2, session K2; Auto_Open inferred),
		// and a name that repeats the code's.
		names.Add(XlsBook.Name(0, 1, "Auto_Open", XlsBook.Ref3d(0, 1, 0)));
		names.Add(XlsBook.Name(0, 1, "Print_Area2", XlsBook.Ref3d(0, 2, 0)));
		var globals = XlsGlobals.Of("Data") with
		{
			Externals = Concat(XlsBook.Record(Biff8Type.SupportingBook, XlsBook.SelfBook(1)), XlsBook.Record(Biff8Type.ExternSheet, XlsBook.ExternSheets((0, 0, 0)))),
			Names = names,
		};
		using var source = await XlsBook.OpenAsync(XlsBook.Compound(XlsBook.Stream(globals, XlsBook.EmptySheet())), async);
		string[] read = [.. Enumerable.Range(0, 14).Select(c => "_xlnm." + codes[c]), .. others.Select(o => o.Read), "_xlnm.Auto_Open", "Print_Area2"];

		Assert.Equal(read, source.Workbook.Names.Select(n => n.Name));

		// The rule itself, past the reader, takes a high surrogate without its low one as one character.
		Assert.Equal("_Builtin0Tail", BuiltInNames.FromBiff8(pair.Substring(0, 1) + "Tail", true));

		// Unflagged, only a built-in's text exactly is the built-in; flagged, the code is (the 14 texts by their codes).
		Assert.Equal("_xlnm.Print_Area", BuiltInNames.FromBiff8("Print_Area", false));
		Assert.Equal("print_area", BuiltInNames.FromBiff8("print_area", false));
		Assert.Equal("_Builtin0rint_Area", BuiltInNames.FromBiff8("Print_Area", true));

		// Listed as an .xlsx lists them, the first of each name and scope but every _Builtin0, as Excel's .xlsx holds them
		// (K2: three in one scope), so the unflagged Auto_Open, a second _xlnm.Auto_Open, isn't; and as a user sees them,
		// _xlnm. gone.
		var listed = read.Where((n, i) => n == BuiltInNames.Unknown || Array.FindIndex(read, m => string.Equals(m, n, StringComparison.OrdinalIgnoreCase)) == i).ToList();
		Assert.Equal(6, listed.Count(n => n == BuiltInNames.Unknown));
		Assert.Equal(listed, source.DefinedNames.Select(n => n.Name));
		using var workbook = new ExcelWorkbook(source, ExcelReaderOptions.Default, false);
		Assert.Equal(listed.Select(n => "Data!" + (n.StartsWith("_xlnm.", StringComparison.Ordinal) ? n.Substring(6) : n)), workbook.DefinedNames.Select(n => n.ToString()));
		Assert.Equal(1, workbook.DefinedNames.Count(n => n.Name == "Auto_Open"));
	}

	[Fact]
	public void KeepsEveryBuiltin0IgnoringCaseAndTheFirstOfEachOtherName()
	{
		// Every _Builtin0 of a scope, as Excel's .xlsx holds them, matched ignoring case as the rest are, whichever comes first
		// (the post-15b review, N8); of any other name, the first of each name and scope, ignoring case [inferred: untried].
		static string[] Kept(params (string Name, int? Scope)[] names) =>
			[.. WorkbookPart.FirstOfEach([.. names.Select(n => new WorkbookName(n.Name, n.Scope, false, "1"))]).Select(n => $"{n.Name} {n.LocalSheetId}")];

		Assert.Equal(["_Builtin0 0", "_Builtin0 0", "_Builtin0 1"], Kept(("_Builtin0", 0), ("_Builtin0", 0), ("_Builtin0", 1)));
		Assert.Equal(["_BUILTIN0 0", "_Builtin0 0"], Kept(("_BUILTIN0", 0), ("_Builtin0", 0)));
		Assert.Equal(["_Builtin0 0", "_BUILTIN0 0"], Kept(("_Builtin0", 0), ("_BUILTIN0", 0)));
		Assert.Equal(["_Builtin0Rest 0", "Data ", "Data 0"], Kept(("_Builtin0Rest", 0), ("_builtin0rest", 0), ("Data", null), ("DATA", null), ("Data", 0)));
	}

	[Theory]
	[InlineData("excel/builtin-names.xls")]
	[InlineData("excel/builtin-codes.xls")]
	[InlineData("excel/builtin-codes-more.xls")]
	public void ListsTheBuiltInNamesAsExcelShowsThem(string file)
	{
		// What a user sees of probe A's .xls and its patched copy: each defined name as Excel shows it (its answers' Name, the
		// sheet quoted and _xlnm. gone), hidden or not, and what it refers to, Data's print titles, a union, among them since
		// step 15b.
		var answers = ExcelAnswers.Load(file)!;
		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(file));

		Assert.Equal(
			answers.Names.Select(n => $"{n.Name} {(n.Visible ? "shown" : "hidden")} {n.RefersTo}").OrderBy(n => n, StringComparer.Ordinal),
			workbook.DefinedNames.Select(n => $"{n} {(n.Hidden ? "hidden" : "shown")} ={n.RefersTo}").OrderBy(n => n, StringComparer.Ordinal));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsABuiltInNameAsItsTwinDoes(bool async)
	{
		// A user's DefinedName: the patched copy's codes past 13 by the names Excel gives them, and built-ins with or without
		// _xlnm., in any case, each reads the block its .xlsx twin's name of that name reads.
		using var xls = async ? await ExcelWorkbook.OpenAsync(CorpusFiles.PathOf(PatchedCopy)) : ExcelWorkbook.Open(CorpusFiles.PathOf(PatchedCopy));
		using var xlsx = async ? await ExcelWorkbook.OpenAsync(CorpusFiles.PathOf("excel/builtin-codes.xlsx")) : ExcelWorkbook.Open(CorpusFiles.PathOf("excel/builtin-codes.xlsx"));
		foreach (var name in new[] { "'C D'!_Builtin0", "'C D'!_Builtin0lagged_Name", "'A B'!_Builtin0rint_Area", "'C D'!Auto_Open", "'c d'!_XLNM.auto_open", "Plain!_xlnm.Consolidate_Area", "Data!Print_Area", "Recorder" })
		{
			var options = new ExcelReaderOptions { DefinedName = name, Csv = new() { HasHeader = false } };
			using var ours = await xls.OpenReaderAsync(async, options);
			using var theirs = await xlsx.OpenReaderAsync(async, options);
			var rows = await ours.ReadAllAsync(async);

			Assert.NotEmpty(rows);
			Assert.Equal(await theirs.ReadAllAsync(async), rows);
		}
	}

	/// <summary>
	/// The text of each built-in code as Excel pairs them, from its own saves of probe A (session K1's), not a table typed from
	/// memory: <c>builtin-names.xls</c>'s 46 <c>Lbl</c>s and <c>builtin-names.xlsb</c>'s 46 <c>BrtName</c>s come in one
	/// order, each pair with one scope and the same hidden and built-in flags (K1's review, R1), so that each code's text is
	/// its pair's.
	/// </summary>
	/// <returns>The texts of codes 0 to 13, by code.</returns>
	private static async Task<Dictionary<int, string>> ExcelsCodesAsync()
	{
		var lbls = XlsBook.Records(await XlsBook.WorkbookStreamAsync("excel/builtin-names.xls")).Where(r => r.Type == Biff8Type.Name).Select(r => r.Body).ToList();
		using var xlsb = await XlsbPackage.OpenFileAsync("excel/builtin-names.xlsb", false);
		var pairs = xlsb.Workbook.Names;
		Assert.Equal(46, lbls.Count);
		Assert.Equal(lbls.Count, pairs.Count);

		var codes = new Dictionary<int, string>();
		for (var i = 0; i < lbls.Count; i++)
		{
			// A Lbl: its flags (2 bytes), chKey, cch, cce (2), 2 reserved, itab (2), 4 reserved, the name's flags, its characters.
			var lbl = lbls[i];
			var flags = lbl[0] | (lbl[1] << 8);
			var scope = lbl[8] | (lbl[9] << 8);
			Assert.Equal(0, lbl[14] & 1);
			var name = new string([.. lbl.Skip(15).Take(lbl[3]).Select(b => (char)b)]);
			var pair = pairs[i];
			Assert.Equal(scope == 0 ? Biff12Name.WorkbookScope : (uint)(scope - 1), pair.Scope);
			Assert.Equal((uint)(flags & (Biff8Name.HiddenFlag | Biff8Name.BuiltInFlag)), pair.Flags & (Biff12Name.HiddenFlag | Biff12Name.BuiltInFlag));
			if ((flags & Biff8Name.BuiltInFlag) == 0)
			{
				Assert.Equal(pair.Name, name);

				continue;
			}

			Assert.Equal(1, name.Length);
			Assert.True(!codes.TryGetValue(name[0], out var text) || text == pair.Name, $"code {(int)name[0]} pairs with {text} and {pair.Name}");
			codes[name[0]] = pair.Name;
		}

		Assert.Equal(Enumerable.Range(0, 14), codes.Keys.OrderBy(c => c));
		Assert.Equal(14, codes.Values.Distinct(StringComparer.Ordinal).Count());

		return codes;
	}

	/// <summary>A twin's name's text, or probe A's <c>.xls</c>'s own where it differs (<see cref="ProbeTexts"/>).</summary>
	/// <param name="file">The <c>.xls</c>.</param>
	/// <param name="name">The twin's name.</param>
	/// <returns>The text the <c>.xls</c>'s name has.</returns>
	private static string ProbeText(string file, WorkbookName name) =>
		file.StartsWith("excel/builtin-", StringComparison.Ordinal) && ProbeTexts.TryGetValue((name.Name, name.LocalSheetId ?? -1), out var text) ? text : name.Text;

	/// <summary>Names in the order the twins compare them: the patched copy's by name and scope, any other's as they come.</summary>
	/// <param name="file">The <c>.xls</c>.</param>
	/// <param name="names">Each name, its scope, whether it is hidden, and its text.</param>
	/// <returns>The names in order.</returns>
	private static IEnumerable<(string Name, int? Scope, bool Hidden, string Text)> InOrder(string file, IEnumerable<(string Name, int? Scope, bool Hidden, string Text)> names) =>
		file is PatchedCopy or MoreCopy ? names.OrderBy(n => n.Name, StringComparer.Ordinal).ThenBy(n => n.Scope ?? -1) : names;

	/// <summary>
	/// Names by the key Excel shows them under, each key's descriptions joined in order: two names of one key (a built-in and
	/// a plain name of its text, which an <c>.xls</c> lists apart since the <c>_xlnm.</c> follow-up) compare as a list, where a
	/// dictionary of one each would throw on the second (the follow-up's review, R4).
	/// </summary>
	/// <param name="names">Each name's key and description.</param>
	/// <returns>The descriptions by key.</returns>
	internal static Dictionary<string, string> Lists(IEnumerable<(string Key, string Description)> names) =>
		names.GroupBy(n => n.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => string.Join(" | ", g.Select(n => n.Description).OrderBy(d => d, StringComparer.Ordinal)), StringComparer.Ordinal);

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
		// messy.xls's BoundSheet8s, SupBook, ExternSheet and Lbls, rebuilt from what the reader read of them, a built-in's code
		// by Excel's own pairing of codes and texts (ExcelsCodesAsync).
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
		var codes = (await ExcelsCodesAsync()).ToDictionary(c => BuiltInNames.Prefix + c.Value, c => c.Key);
		Assert.Equal(
			globals.Where(r => r.Type == Biff8Type.Name).Select(r => Hex(r.Body)),
			source.Workbook.Names.Select(n => Hex(XlsBook.Name(n.Flags, n.Scope, (n.Flags & Biff8Name.BuiltInFlag) != 0 ? XlsBook.BuiltIn(codes[n.Name]) : n.Name, n.Formula, n.Extra))));
	}

	[Theory]
	[InlineData("display/conditions.xls")]
	[InlineData("display/dates.xls")]
	[InlineData("display/elapsed.xls")]
	[InlineData("display/fractions.xls")]
	[InlineData("display/halves9.xls")]
	[InlineData("display/sections.xls")]
	[InlineData("excel/basic.xls")]
	[InlineData("excel/legacy.xls")]
	public async Task WritesTheSharedStringsAsExcelDoes(string file)
	{
		// Excel's rule for an SST's Continues (step 19x's review, R1), rebuilt byte for byte from what each string holds: the
		// six display copies Excel 365 saved end a record short when the next string, which fits in a record, doesn't fit in
		// the room left, and start it in the next Continue; legacy.xls and basic.xls cut only their 32,767-character string,
		// in its characters, from the room left. The builder's default, every record filled, differs from the display copies.
		var stream = await XlsBook.WorkbookStreamAsync(file);
		var records = XlsBook.Records(stream).ToList();
		var sst = records.FindIndex(r => r.Type == Biff8Type.SharedStrings);
		var chain = records.Skip(sst).TakeWhile((r, i) => i == 0 || r.Type == Biff8Type.Continue).ToList();
		var last = chain[chain.Count - 1];
		var excel = stream.AsSpan(chain[0].Offset, last.Offset + 4 + last.Body.Length - chain[0].Offset).ToArray();
		var (strings, total) = SstStrings(chain.Select(r => r.Body).ToList());

		Assert.True(chain.Count > 1, $"{file}: one record");
		Assert.Equal(excel, XlsBook.SharedStrings(strings, total: total, wholeStrings: true));
		if (file.StartsWith("display/", StringComparison.Ordinal))
		{
			Assert.NotEqual(excel, XlsBook.SharedStrings(strings, total: total));
		}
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
