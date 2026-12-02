using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Xlsb;

/// <summary>
/// The workbook part of an <c>.xlsb</c> (Phase 10's step 10): Excel's files in the corpus against their <c>.xlsx</c> twins
/// (the sheets with their states and kinds, the 1904 date system, the defined names as decision 24 lists them and the
/// decompiler renders them since step 15b, and each worksheet's tables, step 11's, by id since step 15b), the tables kept
/// for the decompiler, and synthetic workbooks for what Excel's files don't hold.
/// </summary>
public class XlsbWorkbookTests
{
	/// <summary>Each of Excel's <c>.xlsb</c> files in the corpus, and the <c>.xlsx</c> it was saved from (its content set's).</summary>
	public static TheoryData<string, string> Twins { get; } = new()
	{
		{ "excel/binary.xlsb", "excel/basic.xlsx" },
		{ "excel/typed.xlsb", "excel/typed.xlsx" },
		{ "excel/typed-1904.xlsb", "excel/typed-1904.xlsx" },
		{ "excel/messy.xlsb", "excel/messy.xlsx" },
		{ "excel/text.xlsb", "excel/text.xlsx" },
		{ "excel/dialog.xlsb", "excel/dialog.xlsm" },
		{ "excel/fill.xlsb", "excel/fill.xlsx" },
		{ "excel/errors.xlsb", "excel/errors.xlsx" },
		{ "excel/hidden.xlsb", "excel/hidden.xlsx" },
		{ "excel/builtin-names.xlsb", "excel/builtin-names.xlsx" },
		{ "excel/builtin-texts.xlsb", "excel/builtin-texts.xlsx" },
		{ "excel/builtin-texts-more.xlsb", "excel/builtin-texts-more.xlsx" },
		{ "excel/catalog.xlsb", "excel/catalog.xlsx" },
		{ "excel/fidelity.xlsb", "excel/fidelity.xlsx" },
	};

	/// <summary>Probe A's patched <c>.xlsb</c>: Excel's <c>builtin-names.xlsb</c> with the 14 texts added, flagged, after Excel's names.</summary>
	private const string PatchedCopy = "excel/builtin-texts.xlsb";

	/// <summary>Session K2's names probe's <c>.xlsb</c>: probe A with three names added, flagged or not, each with a range of its own.</summary>
	private const string MoreCopy = "excel/builtin-texts-more.xlsb";

	[Theory]
	[MemberData(nameof(Twins))]
	public async Task ReadsWhatItsXlsxTwinHas(string file, string twin)
	{
		foreach (var async in new[] { false, true })
		{
			using var source = await XlsbPackage.OpenFileAsync(file, async);
			using var archive = await Packages.Run(async, a => PackageArchive.OpenAsync(CorpusFiles.PathOf(twin), Packages.Limits, a, CancellationToken.None));
			var expected = await Packages.Run(async, a => WorkbookPart.LoadAsync(archive, Packages.Limits, a, CancellationToken.None));

			Assert.Equal(ExcelFileFormat.Xlsb, source.Format);
			Assert.Equal(expected.Date1904, source.Date1904);
			Assert.Equal(expected.Sheets.Select(s => (s.Index, s.Name, s.Visibility, s.Kind)), source.Sheets.Select(s => (s.Index, s.Name, s.Visibility, s.Kind)));
			foreach (var sheet in source.Sheets)
			{
				Assert.Null(sheet.Problem);
				Assert.EndsWith(".bin", sheet.PartName);

				// Its tables as the twin's: each one's name, cells, header and totals rows, and columns (a caption's raw line
				// feed the .xlsx's decoded _x000a_), compared sorted: the .xlsb lists them by id (step 15b), the .xlsx reader
				// in the order of the part's relationships.
				var tables = expected.Sheets[sheet.Index].Tables;
				Assert.Equal(
					tables.Select(Describe).OrderBy(t => t, StringComparer.Ordinal),
					sheet.Tables.Select(Describe).OrderBy(t => t, StringComparer.Ordinal));
				Assert.All(sheet.Tables, t => Assert.EndsWith(".bin", t.PartName));
			}

			// Names as the twin lists them, each with its text, decompiled since step 15b (probe A's Data's print titles, a
			// union, and messy's union, OFFSET, SUM and table reference among them); the patched copy's by name and scope, since
			// the tool added its names after Excel's.
			var names = expected.DefinedNames.Select(n => (n.Name, n.LocalSheetId, n.Hidden, n.Text));
			var ours = source.DefinedNames.Select(n => (n.Name, n.LocalSheetId, n.Hidden, n.Text));
			Assert.Equal(
				file is PatchedCopy or MoreCopy ? names.OrderBy(n => n.Name, StringComparer.Ordinal).ThenBy(n => n.LocalSheetId ?? -1) : names,
				file is PatchedCopy or MoreCopy ? ours.OrderBy(n => n.Name, StringComparer.Ordinal).ThenBy(n => n.LocalSheetId ?? -1) : ours);
		}
	}

	/// <summary>A table, as the twins compare it.</summary>
	/// <param name="table">The table.</param>
	/// <returns>Its name, cells, header and totals rows, and columns.</returns>
	internal static string Describe(TablePart table) =>
		$"{table.Name} {table.Range} {table.HeaderRowCount} {table.TotalsRowCount} {CellValue.Show(string.Join("|", table.Columns))}";

	[Fact]
	public async Task ReadsBinaryXlsb()
	{
		using var source = await XlsbPackage.OpenFileAsync("excel/binary.xlsb", false);
		var japanese = new string([(char)0x65E5, (char)0x672C, (char)0x8A9E]);

		Assert.Equal(
			[
				"0 Data Visible Worksheet xl/worksheets/sheet1.bin",
				"1 Chart Visible Chartsheet xl/chartsheets/sheet1.bin",
				"2 Hidden Hidden Worksheet xl/worksheets/sheet2.bin",
				"3 VeryHidden VeryHidden Worksheet xl/worksheets/sheet3.bin",
				"4 Q1 Orders Visible Worksheet xl/worksheets/sheet4.bin",
				"5 Bob's Visible Worksheet xl/worksheets/sheet5.bin",
				$"6 {japanese} Visible Worksheet xl/worksheets/sheet6.bin",
			],
			source.Sheets.Select(Packages.Describe));
		Assert.False(source.Date1904);
		Assert.Empty(source.DefinedNames);
		Assert.Equal("xl/workbook.bin", source.Workbook.PartName);
		Assert.Equal("xl/styles.bin", source.Workbook.StylesPart);
		Assert.Equal("xl/sharedStrings.bin", source.Workbook.SharedStringsPart);
		Assert.Equal([ExternBookKind.Self], source.Workbook.Externs.Books.Select(b => b.Kind));
		Assert.Equal([(0, 2, 2), (0, 4, 4)], source.Workbook.Externs.Sheets.Select(s => (s.Book, s.First, s.Last)));
		Assert.Equal(source.Sheets.Select(s => s.Name), source.Workbook.SheetNames);
	}

	[Fact]
	public async Task ReadsTheSheetKindsFromTheirRelationships()
	{
		using var source = await XlsbPackage.OpenFileAsync("excel/dialog.xlsb", true);

		Assert.Equal(
			[
				"0 Plain Visible Worksheet xl/worksheets/sheet1.bin",
				"1 Dialog1 Visible DialogSheet xl/dialogsheets/sheet1.bin",
				"2 Macro1 Visible MacroSheet xl/macrosheets/sheet1.bin",
				"3 Intl1 Visible MacroSheet xl/macrosheets/intlsheet1.bin",
			],
			source.Sheets.Select(Packages.Describe));
	}

	[Fact]
	public async Task ReadsTheDateSystem()
	{
		using var plain = await XlsbPackage.OpenFileAsync("excel/typed.xlsb", false);
		using var mac = await XlsbPackage.OpenFileAsync("excel/typed-1904.xlsb", true);

		Assert.False(plain.Date1904);
		Assert.True(mac.Date1904);
	}

	[Fact]
	public async Task KeepsEveryNameAndExternSheetForTheDecompiler()
	{
		using var typed = await XlsbPackage.OpenFileAsync("excel/typed.xlsb", false);

		// Every name the part stores, the newer functions' and the undefined one among them, though only Rate is listed.
		Assert.Equal(
			[
				(0x0002000Bu, uint.MaxValue, "_xlfn._xlws.FILTER", "1C1D"),
				(0x0002000Bu, uint.MaxValue, "_xlfn.ANCHORARRAY", "1C1D"),
				(0x0002000Bu, uint.MaxValue, "_xlfn.SEQUENCE", "1C1D"),
				(0x0002000Bu, uint.MaxValue, "_xlfn.SINGLE", "1C1D"),
				(0x0002000Bu, uint.MaxValue, "_xlfn.XLOOKUP", "1C1D"),
				(0u, uint.MaxValue, "NOSUCHNAME", ""),
				(0u, uint.MaxValue, "Rate", "1F000000000000E03F"),
			],
			typed.Workbook.Names.Select(n => (n.Flags, n.Scope, n.Name, Hex(n.Formula))));
		Assert.All(typed.Workbook.Names, n => Assert.Empty(n.Extra));
		Assert.Equal([("Rate", "0.5")], typed.DefinedNames.Select(n => (n.Name, n.Text)));

		using var messy = await XlsbPackage.OpenFileAsync("excel/messy.xlsb", true);
		Assert.Equal([(0, 3, 3), (0, 0, 0), (0, -1, -1), (0, 2, 2), (0, 2, 3)], messy.Workbook.Externs.Sheets.Select(s => (s.Book, s.First, s.Last)));
		Assert.Equal(17, messy.Workbook.Names.Count);
		Assert.Equal(
			[
				"_xlnm._FilterDatabase 3 hidden =Filtered!$A$1:$C$10",
				"Columns workbook shown =Report!$B:$G",
				"Constant workbook shown =42",
				"Data workbook shown =Report!$B$4:$G$15",
				"Deleted workbook shown =#REF!",
				"Dynamic workbook shown =OFFSET(Report!$B$5,0,0,3,1)",
				"Formula workbook shown =SUM(Report!$E$5:$E$14)",
				"Local 0 shown =Report!$B$5:$B$7",
				"Local 2 shown =Tables!$A$1:$C$4",
				"_xlnm.Print_Area 0 shown =Report!$B$1:$G$15",
				"_xlnm.Print_Titles 0 shown =Report!$4:$4",
				"Relative workbook shown =Report!B5",
				"Rows workbook shown =Report!$4:$15",
				"Secret workbook hidden =Report!$B$2",
				"TableRef workbook shown =Sales[Qty]",
				"ThreeD workbook shown =Tables:Filtered!$A$1",
				"Union workbook shown =Report!$B$5,Report!$B$8",
			],
			messy.DefinedNames.Select(Describe));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LeavesOutTheNamesAnXlsxDoesntList(bool async)
	{
		var a1 = BiffBuilder.Ref3d(0, 0, 0);
		var names = new[]
		{
			BiffBuilder.Name(Biff12Name.FutureFunctionFlag | 0xB, uint.MaxValue, "_xlfn.XLOOKUP", [0x1C, 0x1D]),
			BiffBuilder.Name(Biff12Name.FutureFunctionFlag, uint.MaxValue, "Flagged", a1),
			BiffBuilder.Name(0, uint.MaxValue, "_XLFN.Unflagged", a1),
			BiffBuilder.Name(0x19, uint.MaxValue, "_xlpm.x", a1),
			BiffBuilder.Name(0, uint.MaxValue, "_xleta.SUM", a1),
			BiffBuilder.Name(0, uint.MaxValue, "Undefined", []),
			BiffBuilder.Name(0, uint.MaxValue, "Kept", a1),
			BiffBuilder.Name(0, uint.MaxValue, "_xlfnLookalike", a1),
		};
		using var source = await OpenAsync(Workbook([Sheet("Data")], [(0, 0, 0)], names), async);

		Assert.Equal(["Kept workbook shown =Data!$A$1", "_xlfnLookalike workbook shown =Data!$A$1"], source.DefinedNames.Select(Describe));
		Assert.Equal(8, source.Workbook.Names.Count);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task NamesBuiltInsAsAnXlsxDoes(bool async)
	{
		var names = new List<byte[]>
		{
			BiffBuilder.Name(Biff12Name.BuiltInFlag, 0, "Print_Area", BiffBuilder.Area3d(0, 0, 9, 0, 3)),
			BiffBuilder.Name(Biff12Name.BuiltInFlag | Biff12Name.HiddenFlag, 0, "_FilterDatabase", BiffBuilder.Area3d(0, 0, 9, 0, 2)),
			BiffBuilder.Name(0, 0, "Print_Titles", BiffBuilder.Area3d(0, 0, 0, 0, 16383)),
		};

		// Each of the 14 texts Excel's own save flags (session K1's probe A), as the workbook's: _xlnm. and the text. As Excel
		// reads them (session K2, K1's review's R2, the user's decision of 2026-12-01): a flagged text that isn't one of them is
		// plain, and a built-in's text without the flag is the built-in (Print_Area shown; Print_Titles and Auto_Open here
		// inferred), the unflagged Auto_Open repeating the flagged one, whose name and scope come first.
		using var probe = await XlsbPackage.OpenFileAsync("excel/builtin-names.xlsb", false);
		var texts = probe.Workbook.Names.Where(n => (n.Flags & Biff12Name.BuiltInFlag) != 0).Select(n => n.Name).Distinct(StringComparer.Ordinal).ToList();
		Assert.Equal(14, texts.Count);
		names.AddRange(texts.Select(t => BiffBuilder.Name(Biff12Name.BuiltInFlag, uint.MaxValue, t, BiffBuilder.Integer(1))));
		names.Add(BiffBuilder.Name(Biff12Name.BuiltInFlag, uint.MaxValue, "Not_Built_In", BiffBuilder.Integer(2)));
		names.Add(BiffBuilder.Name(0, uint.MaxValue, "Auto_Open", BiffBuilder.Integer(3)));
		using var source = await OpenAsync(Workbook([Sheet("Data")], [(0, 0, 0)], [.. names]), async);

		Assert.Equal(
			[
				"_xlnm.Print_Area 0 shown =Data!$A$1:$D$10", "_xlnm._FilterDatabase 0 hidden =Data!$A$1:$C$10", "_xlnm.Print_Titles 0 shown =Data!$1:$1",
				.. texts.Select(t => $"_xlnm.{t} workbook shown =1"), "Not_Built_In workbook shown =2",
			],
			source.DefinedNames.Select(Describe));
		Assert.Equal(["_xlnm.Auto_Open", "_xlnm.Auto_Open"], source.Workbook.Names.Where(n => n.Name == "Auto_Open").Select(n => BuiltInNames.FromBiff12(n.Name)));

		// As the workbook lists them: the prefix gone.
		using var workbook = new ExcelWorkbook(source, ExcelReaderOptions.Default, false);
		Assert.Equal(["Print_Area", "_FilterDatabase", "Print_Titles", .. texts, "Not_Built_In"], workbook.DefinedNames.Select(n => n.Name));
		Assert.Equal("A1:D10", workbook.DefinedNames[0].Range.ToString());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LeavesOutVbaModulesAndScopesNamesPastThem(bool async)
	{
		// Sheet 1 is a VBA module: very hidden, no relationship. Names scoped to sheets 0, 1 and 2 of the part.
		var sheets = new[] { Sheet("First", id: "rId1"), BiffBuilder.BundleSheet(2, null, "Module1"), Sheet("Third", id: "rId2") };
		var names = new[]
		{
			BiffBuilder.Name(0, 0, "OnFirst", BiffBuilder.Integer(1)),
			BiffBuilder.Name(0, 1, "OnModule", BiffBuilder.Integer(2)),
			BiffBuilder.Name(0, 2, "OnThird", BiffBuilder.Integer(3)),
			BiffBuilder.Name(0, uint.MaxValue, "Across", BiffBuilder.Area3d(0, 0, 0, 0, 0)),
		};
		using var source = await OpenAsync(Workbook(sheets, [(0, 0, 2)], names), async, ["worksheet", "worksheet"]);

		Assert.Equal(["0 First Visible Worksheet xl/worksheets/sheet1.bin", "1 Third Visible Worksheet xl/worksheets/sheet2.bin"], source.Sheets.Select(Packages.Describe));
		Assert.Equal(["First", "Module1", "Third"], source.Workbook.SheetNames);
		Assert.Equal(["OnFirst 0 shown =1", "OnThird 1 shown =3", "Across workbook shown =First:Third!$A$1:$A$1"], source.DefinedNames.Select(Describe));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RendersNamesThroughEverySupportingLink(bool async)
	{
		// The review's part: an add-in book (BrtSupAddin, 667) before the workbook's own, whose sheets are then book 1.
		var printArea = BiffBuilder.Name(Biff12Name.BuiltInFlag, 0, "Print_Area", BiffBuilder.Area3d(1, 0, 9, 0, 3));
		var addInFirst = Workbook([Sheet("Data")], [(0, -2, -2), (1, 0, 0)], [printArea], [BiffBuilder.Book(Biff12Type.AddInBook), BiffBuilder.Book(Biff12Type.SelfBook)]);
		Assert.Contains("9B0500E50200", BitConverter.ToString(addInFirst).Replace("-", ""));
		using (var source = await OpenAsync(addInFirst, async))
		{
			Assert.Equal(["_xlnm.Print_Area 0 shown =Data!$A$1:$D$10"], source.DefinedNames.Select(Describe));
			Assert.Equal([ExternBookKind.AddIn, ExternBookKind.Self], source.Workbook.Externs.Books.Select(b => b.Kind));
			using var workbook = new ExcelWorkbook(source, ExcelReaderOptions.Default, false);
			Assert.Equal("A1:D10", workbook.DefinedNames[0].Range.ToString());
		}

		// Every kind of link, in another producer's order: the add-in's names kept with it, the other workbook's relationship
		// id kept; a name after another book is no add-in's. Only the workbook's own sheets render.
		var books = new[]
		{
			BiffBuilder.Book(Biff12Type.AddInBook), BiffBuilder.PlaceholderName("MYFUNC"), BiffBuilder.PlaceholderName("OTHER"),
			BiffBuilder.Book(Biff12Type.SelfBook), BiffBuilder.Book(Biff12Type.SameBook), BiffBuilder.ExternalBook("rId9"),
			BiffBuilder.PlaceholderName("Stray"),
		};
		var names = new[]
		{
			BiffBuilder.Name(0, uint.MaxValue, "Own", BiffBuilder.Area3d(1, 0, 9, 0, 3)),
			BiffBuilder.Name(0, uint.MaxValue, "Both", BiffBuilder.Ref3d(4, 0, 0)),
			BiffBuilder.Name(0, uint.MaxValue, "Same", BiffBuilder.Ref3d(2, 0, 0)),
			BiffBuilder.Name(0, uint.MaxValue, "External", BiffBuilder.Ref3d(3, 0, 0)),
			BiffBuilder.Name(0, uint.MaxValue, "AddIn", BiffBuilder.Ref3d(0, 0, 0)),
		};
		var part = Workbook([Sheet("Data"), Sheet("Other", id: "rId2")], [(0, -2, -2), (1, 0, 0), (2, 0, 0), (3, 0, 0), (1, 0, 1)], names, books);
		using var mixed = await OpenAsync(part, async, ["worksheet", "worksheet"]);

		Assert.Equal(
			["Own workbook shown =Data!$A$1:$D$10", "Both workbook shown =Data:Other!$A$1", "Same workbook shown =", "External workbook shown =", "AddIn workbook shown ="],
			mixed.DefinedNames.Select(Describe));
		var externs = mixed.Workbook.Externs;
		Assert.Equal([ExternBookKind.AddIn, ExternBookKind.Self, ExternBookKind.Same, ExternBookKind.External], externs.Books.Select(b => b.Kind));
		Assert.Equal(["MYFUNC", "OTHER"], externs.Books[0].Names);
		Assert.Equal(new string?[] { null, null, null, "rId9" }, externs.Books.Select(b => b.Link));
		Assert.All(externs.Books.Skip(1), b => Assert.Empty(b.Names));
		Assert.Equal([(0, -2, -2), (1, 0, 0), (2, 0, 0), (3, 0, 0), (1, 0, 1)], externs.Sheets.Select(s => (s.Book, s.First, s.Last)));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task KeepsTheFirstOfTwoNamesInAScope(bool async)
	{
		var names = new[]
		{
			BiffBuilder.Name(0, uint.MaxValue, "Rate", BiffBuilder.Integer(1)),
			BiffBuilder.Name(0, uint.MaxValue, "RATE", BiffBuilder.Integer(2)),
			BiffBuilder.Name(0, 0, "rate", BiffBuilder.Integer(3)),
			BiffBuilder.Name(0, 0, "Rate", BiffBuilder.Integer(4)),
		};
		using var source = await OpenAsync(Workbook([Sheet("Data")], null, names), async);

		Assert.Equal(["Rate workbook shown =1", "rate 0 shown =3"], source.DefinedNames.Select(Describe));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ListsSheetsWhosePartsCantBeFound(bool async)
	{
		var sheets = new[]
		{
			Sheet("Missing", id: "rId9"),
			Sheet("NoId", id: null),
			Sheet("Styles", id: "rId4"),
			Sheet("Gone", id: "rId3"),
			Sheet("Hidden", state: 1, id: null),
		};
		var styles = new BiffBuilder().Record(Biff12Type.BeginStyleSheet).ToArray();
		var package = XlsbPackage.Create(Workbook(sheets), styles, null, "worksheet", "worksheet", "worksheet").Remove("xl/worksheets/sheet3.bin");
		using var source = await XlsbPackage.OpenAsync(package, async);

		Assert.Equal(
			[
				"0 Missing Visible Worksheet (its relationship rId9 is missing from xl/_rels/workbook.bin.rels)",
				"1 NoId Visible Worksheet (it has no relationship id (strRelID))",
				$"2 Styles Visible Worksheet (its relationship rId4 has the type {TestPackage.RelationshipType("styles")}, which is not a sheet's)",
				"3 Gone Visible Worksheet (its part xl/worksheets/sheet3.bin is missing)",
				"4 Hidden Hidden Worksheet (it has no relationship id (strRelID))",
			],
			source.Sheets.Select(Packages.Describe));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task SkipsWhatAnAlternateContentBlockHolds(bool async)
	{
		var workbook = new BiffBuilder()
			.Record(Biff12Type.BeginBook)
			.Record(Biff12Type.AlternateBegin).Record(Biff12Type.BundleSheet, Sheet("Alternate")).Record(Biff12Type.WorkbookProperties, BiffBuilder.WorkbookProperties(true)).Record(Biff12Type.AlternateEnd)
			.Record(Biff12Type.BundleSheet, Sheet("Data"))
			.Record(Biff12Type.FutureBegin).Record(Biff12Type.Name, BiffBuilder.Name(0, uint.MaxValue, "Future", BiffBuilder.Integer(1))).Record(Biff12Type.FutureEnd)
			.Record(Biff12Type.EndBook)
			.ToArray();
		using var source = await OpenAsync(workbook, async);

		Assert.Equal(["Data"], source.Sheets.Select(s => s.Name));
		Assert.False(source.Date1904);
		Assert.Empty(source.Workbook.Names);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAWorkbookPartThatIsntOne(bool async)
	{
		var cases = new (byte[] Part, string Message)[]
		{
			(new BiffBuilder().Record(Biff12Type.WorkbookProperties, BiffBuilder.WorkbookProperties(false)).Record(Biff12Type.EndBook).ToArray(),
				"at byte 0: the part's first record is of type 153, not BrtBeginBook (131)"),
			([], "at byte 0: the part has no BrtBeginBook, which starts a workbook part's records"),
			(new BiffBuilder().Record(Biff12Type.BeginBook).Record(Biff12Type.BundleSheet, Sheet("Data")).ToArray(),
				"at byte 3: the part ends without a BrtEndBook, which ends a workbook part's records"),
			(new BiffBuilder().Record(Biff12Type.BeginBook).Record(Biff12Type.BundleSheet, BiffBuilder.BundleSheet(3, "rId1", "Data")).ToArray(),
				"at byte 3: a BrtBundleSh's state (hsState), 3, is not a sheet state (0 visible, 1 hidden or 2 very hidden)"),
			(new BiffBuilder().Record(Biff12Type.BeginBook).Record(Biff12Type.Name, BiffBuilder.Name(0, uint.MaxValue, "", BiffBuilder.Integer(1))).ToArray(),
				"at byte 3: a BrtName has no name"),
			(new BiffBuilder().Record(Biff12Type.BeginBook).Record(Biff12Type.WorkbookProperties, 1, 0).ToArray(),
				"at byte 3: a BrtWbProp's flags needs 4 bytes, and the record has 2 left"),
		};
		foreach (var (part, message) in cases)
		{
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => OpenAsync(part, async));
			Assert.Equal($"The records of xl/workbook.bin can't be read {message}.", e.Message);
		}

		var package = XlsbPackage.Create(Workbook([Sheet("Data")]), null, null, "worksheet").Remove("xl/workbook.bin");
		var missing = await Assert.ThrowsAsync<InvalidDataException>(() => XlsbPackage.OpenAsync(package, async));
		Assert.Equal("The package has no workbook: its workbook part, xl/workbook.bin, is missing.", missing.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAScopePastTheSheets(bool async)
	{
		// Named at the name's record: the last before BrtEndBook's 3 bytes.
		var name = BiffBuilder.Name(0, 1, "Local", BiffBuilder.Integer(1));
		var length = new BiffBuilder().Record(Biff12Type.Name, name).Length;
		var part = Workbook([Sheet("Data")], null, [name]);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => OpenAsync(part, async));
		Assert.Equal(
			$"The records of xl/workbook.bin can't be read at byte {part.Length - 3 - length}: the defined name \"Local\" has the scope (itab) 1, which is not a sheet's index: its sheets are 0 to 0.",
			e.Message);

		part = Workbook([], null, [name]);
		e = await Assert.ThrowsAsync<InvalidDataException>(() => OpenAsync(part, async, []));
		Assert.Equal(
			$"The records of xl/workbook.bin can't be read at byte {part.Length - 3 - length}: the defined name \"Local\" has the scope (itab) 1, which is not a sheet's index: the workbook has no sheets.",
			e.Message);

		// A name the workbook doesn't list isn't checked.
		using var source = await OpenAsync(Workbook([Sheet("Data")], null, [BiffBuilder.Name(Biff12Name.FutureFunctionFlag, 7, "_xlfn.F", [0x1C, 0x1D])]), async);
		Assert.Empty(source.DefinedNames);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesFieldsPastTheirRecord(bool async)
	{
		var cases = new (byte[] Body, int Type, string Message)[]
		{
			(BiffBuilder.Concat(BiffBuilder.UInt32(0), BiffBuilder.Int32(1), BiffBuilder.WideString("rId1"), BiffBuilder.Int32(10), [0x41, 0]), Biff12Type.BundleSheet,
				"a BrtBundleSh's name (strName) needs 20 bytes, and the record has 2 left"),
			(BiffBuilder.Concat(BiffBuilder.UInt32(0), BiffBuilder.Int32(1), BiffBuilder.Int32(int.MaxValue)), Biff12Type.BundleSheet,
				"a BrtBundleSh's relationship id (strRelID) needs 4294967294 bytes, and the record has 0 left"),
			(BiffBuilder.Concat(BiffBuilder.UInt32(0), [0], BiffBuilder.UInt32(uint.MaxValue), BiffBuilder.WideString("A"), BiffBuilder.Int32(int.MaxValue), [0x1E]), Biff12Type.Name,
				"a BrtName's formula (rgce) needs 2147483647 bytes, and the record has 1 left"),
			(BiffBuilder.Concat(BiffBuilder.UInt32(0), [0], BiffBuilder.UInt32(uint.MaxValue), BiffBuilder.WideString("A"), BiffBuilder.Int32(0), BiffBuilder.UInt32(uint.MaxValue)), Biff12Type.Name,
				"a BrtName's formula's extra data (rgcb) needs 4294967295 bytes, and the record has 0 left"),
			(BiffBuilder.Concat(BiffBuilder.Int32(1 << 30), new byte[12]), Biff12Type.ExternSheet,
				"a BrtExternSheet's extern sheets (rgXti) needs 12884901888 bytes, and the record has 12 left"),
		};
		foreach (var (body, type, message) in cases)
		{
			var part = new BiffBuilder().Record(Biff12Type.BeginBook).Record(type, body).Record(Biff12Type.EndBook).ToArray();
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => OpenAsync(part, async));
			Assert.Equal($"The records of xl/workbook.bin can't be read at byte 3: {message}.", e.Message);
		}
	}

	/// <summary>A worksheet's <c>BrtBundleSh</c> body.</summary>
	/// <param name="name">The sheet's name.</param>
	/// <param name="state">The state.</param>
	/// <param name="id">The relationship id; <c>rId1</c> by default.</param>
	/// <returns>The body.</returns>
	internal static byte[] Sheet(string name, uint state = 0, string? id = "rId1") => BiffBuilder.BundleSheet(state, id, name);

	/// <summary>A workbook part's records (<see cref="XlsbPackage.Workbook"/>).</summary>
	/// <param name="sheets">The sheets' bodies.</param>
	/// <param name="externs">The extern sheets, or <see langword="null"/>.</param>
	/// <param name="names">The names' bodies, or <see langword="null"/>.</param>
	/// <param name="books">The supporting links' records, or <see langword="null"/> for <c>BrtSupSelf</c> alone.</param>
	/// <returns>The records.</returns>
	internal static byte[] Workbook(byte[][] sheets, (int, int, int)[]? externs = null, byte[][]? names = null, byte[][]? books = null) =>
		XlsbPackage.Workbook(sheets, externs, names, books: books);

	/// <summary>Opens a workbook part in a package of one worksheet, or of the sheets' kinds given.</summary>
	/// <param name="workbook">The workbook part's records.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="kinds">The sheets' kinds, or <see langword="null"/> for one worksheet.</param>
	/// <returns>The source.</returns>
	internal static Task<XlsbSource> OpenAsync(byte[] workbook, bool async, string[]? kinds = null) =>
		XlsbPackage.OpenAsync(XlsbPackage.Create(workbook, null, null, kinds ?? ["worksheet"]), async);

	/// <summary>Describes a name: <c>name scope shown|hidden =text</c>.</summary>
	/// <param name="name">The name.</param>
	/// <returns>The description.</returns>
	private static string Describe(WorkbookName name) => $"{name.Name} {name.LocalSheetId?.ToString() ?? "workbook"} {(name.Hidden ? "hidden" : "shown")} ={name.Text}";

	/// <summary>Bytes in hex, upper case.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The hex.</returns>
	private static string Hex(byte[] bytes) => BitConverter.ToString(bytes).Replace("-", "");
}
