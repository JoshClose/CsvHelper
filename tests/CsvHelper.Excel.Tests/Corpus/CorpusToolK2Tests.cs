using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CsvHelper.Excel.Corpus;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Xls;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// The corpus tool's code for Phase 10's session K2 that needs neither Excel nor Windows, which this project links
/// (<c>FunctionCatalog.cs</c>, <c>CatalogWorkbook.cs</c>, <c>FormulaRecords.cs</c>, <c>GuideProbes.cs</c>,
/// <c>ProbesK2.cs</c> and the names' additions to <c>BuiltInNameCopies.cs</c>): the catalog's lists and its source
/// workbook, which the library reads back as written; the binary formula cells' functions, read in Excel's own saves
/// against their twins' text; the copies with numbers of 17 digits; the names probe's copies of probe A; the guide probes'
/// patches, on Excel's files where the corpus has them and on streams the tests build where it hasn't; and each committed
/// copy, the tool's output of its base and the session's own lists.
/// </summary>
public class CorpusToolK2Tests
{
	/// <summary>A part of POI's Ftab, in its format: comments, an entry redefined by a later BIFF, a macro function.</summary>
	private const string PoiSample =
		"# Licensed to the Apache Software Foundation\n" +
		"#Columns: (index, name, minParams, maxParams, returnClass, paramClasses, isVolatile, hasFootnote )\n" +
		"\n" +
		"# Built-In Sheet Functions in BIFF2\n" +
		"0\tCOUNT\t0\t30\tV\tR\t\t\n" +
		"4\tSUM\t0\t30\tV\tR\t\t\n" +
		"14\tFIXED\t2\t2\tV\tV V\t\tx\n" +
		"53\tGOTO\t1\t1\tR\tR\t\t\n" +
		"74\tNOW\t0\t0\tV\t-\tx\t\n" +
		"125\tCELL\t1\t2\tV\tV R\tx\t\n" +
		"221\tTODAY\t0\t0\tV\t-\tx\t\n" +
		"244\tINFO\t1\t1\tV\tV\t\t\n" +
		"# New Built-In Sheet Functions in BIFF4\n" +
		"14\tFIXED\t1\t3\tV\tV V V\t\tx\n";

	/// <summary>POI's Ftab text's SHA-256, as lane X's check of step 15a read it from the pinned jar (its first 8 digits there).</summary>
	private const string PoiTextSha256Start = "37687034";

	/// <summary>The literal in B1 of Excel's text probe, a <c>PtgNum</c> alone, which the patch tests replace.</summary>
	private const double TextProbeLiteral = 1E+300;

	/// <summary>The formulas of Excel's text probe the function tests find in its twin, and the functions each calls, in order.</summary>
	public static TheoryData<string, string, string[]> TextProbeFunctions => new()
	{
		{ ".xlsb", "=_xlfn.XLOOKUP(2,K1:K3,L1:L3)", ["_xlfn.XLOOKUP"] },
		{ ".xls", "=_xlfn.XLOOKUP(2,K1:K3,L1:L3)", ["_xlfn.XLOOKUP"] },
		{ ".xlsb", "=SUM( K1:K3 )", ["4"] },
		{ ".xls", "=SUM( K1:K3 )", ["4"] },
		{ ".xlsb", "=IF(K1=1,IF(K2=2,\"a\",\"b\"),\"c\")", ["1", "1"] },
		{ ".xls", "=IF(K1=1,IF(K2=2,\"a\",\"b\"),\"c\")", ["1", "1"] },
		{ ".xlsb", "=CHOOSE(2,\"a\",\"b\",\"c\")", ["100"] },
		{ ".xls", "=CHOOSE(2,\"a\",\"b\",\"c\")", ["100"] },
		{ ".xlsb", "=_xlfn.STDEV.S(K1:K3)", ["_xlfn.STDEV.S"] },
		{ ".xls", "=_xlfn.STDEV.S(K1:K3)", ["_xlfn.STDEV.S"] },
		{ ".xlsb", "=_xlfn.AGGREGATE(9,6,K1:K3)", ["_xlfn.AGGREGATE"] },
		{ ".xlsb", "=HYPERLINK(\"https://example.com\",\"x\")", ["359"] },
		{ ".xls", "=HYPERLINK(\"https://example.com\",\"x\")", ["359"] },
		{ ".xlsb", "=_xlfn.CONCAT(\"a\",\"b\")", ["_xlfn.CONCAT"] },
		{ ".xls", "=_xlfn.TEXTJOIN(\",\",TRUE,K1:K3)", ["_xlfn.TEXTJOIN"] },
	};

	/// <summary>Excel's own <c>.xls</c> files whose worksheets' <c>DBCell</c>s the guide's rule writes again.</summary>
	public static TheoryData<string> DbCellFiles => new(["excel/hidden.xls", "excel/typed.xls", "excel/legacy.xls", "excel/messy.xls"]);

	[Fact]
	public void ReadsPoisFtabByTheLastDefinitionOfEachId()
	{
		var poi = FunctionCatalog.ReadPoi(PoiSample.Replace("\n", "\r\n"));

		Assert.Equal([0, 4, 14, 53, 74, 125, 221, 244], poi.Select(f => f.Id));
		Assert.Equal(new CatalogFunction(14, "FIXED", 1, 3), poi.Single(f => f.Id == 14));
		Assert.Equal(new CatalogFunction(4, "SUM", 0, 30), poi.Single(f => f.Id == 4));
		Assert.Throws<FormatException>(() => FunctionCatalog.ReadPoi("12\tSTDEV\n"));
	}

	[Theory]
	[InlineData(0, 0, 0)]
	[InlineData(0, 1, 1)]
	[InlineData(1, 1, 1)]
	[InlineData(0, 30, 2)]
	[InlineData(1, 2, 2)]
	[InlineData(2, 3, 2)]
	[InlineData(3, 6, 3)]
	[InlineData(8, 9, 8)]
	public void CallsAFunctionWithTwoArgumentsWhereItTakesTwo(int min, int max, int count)
	{
		Assert.Equal(count, FunctionCatalog.Count(min, max));
		Assert.Equal(count == 0 ? "PI()" : "PI(" + string.Join(",", Enumerable.Repeat("$E$1", count)) + ")", FunctionCatalog.Call("", "PI", min, max));
	}

	[Fact]
	public void MakesTheRowsFromPoisListExcel2007sAndTheFutureFunctions()
	{
		var poi = FunctionCatalog.ReadPoi(PoiSample);
		var rows = FunctionCatalog.Rows(poi, false);

		// The macro sheet's GOTO left out; each sheet from row 2; Excel 2007's by id, then the future functions with prefixes.
		Assert.Equal(["COUNT", "SUM", "FIXED", "NOW", "CELL", "TODAY", "INFO"], rows.Where(r => r.Sheet == FunctionCatalog.FtabSheet).Select(r => r.Name));
		Assert.Equal(Enumerable.Range(2, 7), rows.Where(r => r.Sheet == FunctionCatalog.FtabSheet).Select(r => r.Row));
		Assert.Equal("FIXED($E$1,$E$1)", rows.Single(r => r.Name == "FIXED").Formula);
		Assert.Equal(Enumerable.Range(2, FunctionCatalog.Excel2007.Count), rows.Where(r => r.Sheet == FunctionCatalog.Excel2007Sheet).Select(r => r.Row));
		Assert.Equal(Enumerable.Range(2, FunctionCatalog.Future.Count), rows.Where(r => r.Sheet == FunctionCatalog.FutureSheet).Select(r => r.Row));
		Assert.Equal(FunctionCatalog.Future.Count, rows.Count(r => r.Sheet == FunctionCatalog.FutureSheet));
		Assert.Equal("IFERROR($E$1,$E$1)", rows.Single(r => r.Name == "IFERROR").Formula);
		Assert.Equal(480, rows.Single(r => r.Name == "IFERROR").Id);
		Assert.Equal("_xlfn._xlws.FILTER($E$1,$E$1)", rows.Single(r => r.Name == "FILTER").Formula);
		Assert.Equal("_xlfn.LET(_xlpm.x,$E$1,_xlpm.x)", rows.Single(r => r.Name == "LET").Formula);
		Assert.Null(rows.Single(r => r.Name == "XLOOKUP").Id);
		Assert.Equal("_xlfn.", rows.Single(r => r.Name == "XLOOKUP").Prefix);

		// Without the path, time and network functions.
		var without = FunctionCatalog.Rows(poi, true);
		Assert.Equal(["COUNT", "SUM", "FIXED"], without.Where(r => r.Sheet == FunctionCatalog.FtabSheet).Select(r => r.Name));
		Assert.DoesNotContain(without, r => FunctionCatalog.PathTimeNetwork.Contains(r.Name));
		Assert.Contains(without, r => r.Name == "RANDBETWEEN");
		Assert.Equal(rows.Count - FunctionCatalog.PathTimeNetwork.Length, without.Count);

		// POI's list stops where Excel 2007's starts.
		Assert.Throws<InvalidOperationException>(() => FunctionCatalog.Rows([.. poi, new CatalogFunction(368, "BAHTTEXT", 1, 1)], false));
		Assert.Throws<InvalidOperationException>(() => FunctionCatalog.Rows([.. poi, new CatalogFunction(300, "SUM", 1, 1)], false));
	}

	[Fact]
	public void ListsExcel2007sIdsOnceEach()
	{
		Assert.Equal(Enumerable.Range(368, 117), FunctionCatalog.Excel2007.Select(f => f.Id));
		Assert.Equal(FunctionCatalog.Excel2007.Count, FunctionCatalog.Excel2007.Select(f => f.Name).Distinct().Count());
		Assert.All(FunctionCatalog.Excel2007, f => Assert.True(f.Min >= 0 && f.Min <= f.Max, f.Name));
		Assert.Equal(new CatalogFunction(480, "IFERROR", 2, 2), FunctionCatalog.Excel2007.Single(f => f.Name == "IFERROR"));
	}

	[Fact]
	public void ListsEachFutureFunctionOnce()
	{
		var names = FunctionCatalog.Future.Select(f => f.Name).ToList();
		Assert.Equal(names.Count, names.Distinct().Count());
		Assert.All(FunctionCatalog.Future, f => Assert.True(f.Prefix is FunctionCatalog.FuturePrefix or FunctionCatalog.WorksheetPrefix or "", f.Name));
		Assert.Equal(["ECMA.CEILING", "ISO.CEILING", "NETWORKDAYS.INTL", "WORKDAY.INTL"], FunctionCatalog.Future.Where(f => f.Prefix.Length == 0).Select(f => f.Name));
		Assert.All(FunctionCatalog.Future, f => Assert.True(f.Min >= 0 && f.Min <= f.Max, f.Name));

		// A call of its own names its function, with its prefix; the binary saves call each through _xlfn.'s name.
		Assert.Equal("_xlfn.ISO.CEILING", FunctionCatalog.BinaryName(new CatalogRow("Future", 2, null, "ISO.CEILING", "", "ISO.CEILING($E$1,$E$1)")));
		Assert.Equal("_xlfn._xlws.SORT", FunctionCatalog.BinaryName(new CatalogRow("Future", 2, null, "SORT", "_xlfn._xlws.", "")));
		Assert.Equal("480", FunctionCatalog.BinaryName(new CatalogRow("Excel2007", 2, 480, "IFERROR", "", "")));
		Assert.All(FunctionCatalog.Future.Where(f => f.Call is not null), f => Assert.Contains(f.Prefix + f.Name + "(", f.Call!));
		Assert.Empty(names.Intersect(FunctionCatalog.NeverCatalogued));
		Assert.Empty(names.Intersect(FunctionCatalog.Excel2007.Select(f => f.Name)));
		Assert.Empty(FunctionCatalog.MacroOnly.Intersect(FunctionCatalog.KeptDoubtful));
		Assert.All(FunctionCatalog.PathTimeNetwork.Where(n => n is not ("NOW" or "TODAY" or "INFO" or "CELL")), n => Assert.Contains(n, names));
	}

	[Fact]
	public void KnowsEveryFutureFunctionThatExcelsSavesInTheCorpusHold()
	{
		// Excel's .xlsx saves write a future function's call with its prefix, and its .xls saves name it in a hidden Lbl: each
		// must be in the list from memory, with that prefix (the lanes' rule 12).
		var call = new Regex(@"(_xlfn\.(?:_xlws\.)?)([A-Z][A-Z0-9.]*)\(", RegexOptions.CultureInvariant);
		var found = new HashSet<string>(StringComparer.Ordinal);
		foreach (var file in CorpusFiles.Files.Where(f => f.StartsWith("excel/", StringComparison.Ordinal) && !f.StartsWith("excel/short/", StringComparison.Ordinal) && !Encrypted.Files.Any(e => e.File == f)))
		{
			if (file.EndsWith(".xlsx", StringComparison.Ordinal))
			{
				using var zip = new ZipArchive(File.OpenRead(CorpusFiles.PathOf(file)), ZipArchiveMode.Read);
				foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal)))
				{
					using var reader = new StreamReader(entry.Open());
					foreach (Match match in call.Matches(reader.ReadToEnd()))
					{
						found.Add(match.Groups[1].Value + match.Groups[2].Value);
					}
				}
			}
			else if (file.EndsWith(".xls", StringComparison.Ordinal))
			{
				var stream = CompoundExtents.Read(File.ReadAllBytes(CorpusFiles.PathOf(file)), "Workbook");
				// But _xlfn._FV, a data type's field (K1.Price), which an .xlsx writes as _FV, bare (step 15a's decision 9).
				foreach (var (name, _, _, _) in BuiltInNameCopies.XlsNames(stream).Where(n => n.Name.StartsWith(FunctionCatalog.FuturePrefix, StringComparison.Ordinal)))
				{
					if (name != "_xlfn._FV")
					{
						found.Add(name);
					}
				}
			}
		}

		Assert.Contains("_xlfn._xlws.FILTER", found);
		Assert.Contains("_xlfn.XLOOKUP", found);

		// An .xls names Excel 2007's functions BIFF8's Ftab lacks the same way (the catalog's .xls: IFERROR, SUMIFS, the
		// cube and Thai functions; the plan's recommendation 29), which the .xlsx writes bare.
		Assert.Contains("_xlfn.IFERROR", found);
		var listed = new HashSet<string>(
			FunctionCatalog.Future.Select(f => f.Prefix + f.Name)
				.Concat(FunctionCatalog.Future.Select(f => FunctionCatalog.BinaryName(new CatalogRow("", 2, null, f.Name, f.Prefix, ""))))
				.Concat(FunctionCatalog.Excel2007.Select(f => FunctionCatalog.FuturePrefix + f.Name)),
			StringComparer.Ordinal);
		Assert.DoesNotContain(found, f => !listed.Contains(f));
	}

	[Fact]
	public void MakesTheMacroCheckAFunctionASheet()
	{
		var poi = FunctionCatalog.MacroOnly.Concat(FunctionCatalog.KeptDoubtful).Prepend("SUM").Select((n, i) => new CatalogFunction(i, n, 1, 1)).ToList();
		var rows = FunctionCatalog.MacroCheck(poi);

		Assert.Equal(Enumerable.Range(1, poi.Count).Select(i => "M" + i.ToString(CultureInfo.InvariantCulture)), rows.Select(r => r.Sheet));
		Assert.All(rows, r => Assert.Equal(2, r.Row));
		Assert.Equal("SUM", rows[0].Name);
		Assert.Equal("GET.CELL($E$1)", rows.Single(r => r.Name == "GET.CELL").Formula);
		Assert.Throws<InvalidOperationException>(() => FunctionCatalog.MacroCheck(poi.Where(f => f.Name != "EVALUATE").ToList()));
		Assert.Equal(["NOW()", "TODAY()", "RAND()"], FunctionCatalog.NowCheck().Select(r => r.Formula));
	}

	[PoiJarFact]
	public void ReadsPoisPinnedJar()
	{
		var jar = File.ReadAllBytes(PoiJarFactAttribute.Path!);
		var text = FunctionCatalog.ReadPoiText(jar);
		Assert.StartsWith(PoiTextSha256Start, Sha256(Encoding.UTF8.GetBytes(text)));
		var poi = FunctionCatalog.ReadPoi(text);

		// 270 ids of 0 to 367; the lists from memory name functions POI lists, and none of Excel 2007's or the future.
		Assert.Equal(270, poi.Count);
		Assert.Equal(367, poi.Max(f => f.Id));
		var names = poi.Select(f => f.Name).ToList();
		Assert.All(FunctionCatalog.MacroOnly.Concat(FunctionCatalog.KeptDoubtful).Concat(["NOW", "TODAY", "INFO", "CELL"]), n => Assert.Contains(n, names));
		Assert.Empty(names.Intersect(FunctionCatalog.Excel2007.Select(f => f.Name)));
		Assert.Empty(names.Intersect(FunctionCatalog.Future.Select(f => f.Name)));
		Assert.Equal(new CatalogFunction(14, "FIXED", 1, 3), poi.Single(f => f.Id == 14));
		Assert.Equal("DBCS", poi.Single(f => f.Id == 215).Name);

		var rows = FunctionCatalog.Rows(poi, false);
		Assert.Equal(270 - FunctionCatalog.MacroOnly.Length + FunctionCatalog.Excel2007.Count + FunctionCatalog.Future.Count, rows.Count);
		Assert.Equal(FunctionCatalog.MacroOnly.Length + FunctionCatalog.KeptDoubtful.Length + 1, FunctionCatalog.MacroCheck(poi).Count);
	}

	[Fact]
	public void WritesTheSourceWithFormulasAndNoValues()
	{
		var rows = new List<CatalogRow>
		{
			new("Ftab", 2, 4, "SUM", "", "SUM($E$1,$E$1)"),
			new("Ftab", 3, 74, "NOW", "", "NOW()"),
			new("Future", 2, null, "FILTER", "_xlfn._xlws.", "_xlfn._xlws.FILTER($E$1,$E$1)"),
			new("Future", 3, null, "LET", "_xlfn.", "_xlfn.LET(_xlpm.x,$E$1,_xlpm.x)"),
			new("Ftab", 4, 1, "IF", "", "IF($E$1<1,\"a&b\",$E$1)"),
		};
		var bytes = CatalogWorkbook.Write(rows);
		using var workbook = ExcelWorkbook.Open(new MemoryStream(bytes));
		Assert.Equal(["Ftab", "Future"], workbook.Sheets.Select(s => s.Name));
		var formulas = Read(bytes, "Ftab", ExcelFormulas.FormulaText);
		Assert.Equal(["id", "function", "call"], formulas[0]);
		Assert.Equal(["4", "SUM", "=SUM($E$1,$E$1)"], formulas[1]);
		Assert.Equal(["74", "NOW", "=NOW()"], formulas[2]);
		Assert.Equal(["1", "IF", "=IF($E$1<1,\"a&b\",$E$1)"], formulas[3]);
		Assert.Equal(["_xlfn._xlws.", "FILTER", "=_xlfn._xlws.FILTER($E$1,$E$1)"], Read(bytes, "Future", ExcelFormulas.FormulaText)[1]);

		// No values: the cached reading of every call is empty.
		Assert.All(Read(bytes, "Ftab", ExcelFormulas.CachedValue).Skip(1), r => Assert.Equal("", r[2]));

		// Calculation manual and not before a save, by Excel 365's engine; no property part, no name, no time.
		using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
		Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("docProps/", StringComparison.Ordinal));
		Assert.All(zip.Entries, e => Assert.Equal(1980, e.LastWriteTime.Year));
		using var reader = new StreamReader(zip.GetEntry("xl/workbook.xml")!.Open());
		Assert.Contains("<calcPr calcId=\"191029\" calcMode=\"manual\" calcOnSave=\"0\"/>", reader.ReadToEnd());
		Assert.Equal(bytes, CatalogWorkbook.Write(rows));
	}

	[Fact]
	public void RefusesTwoRowsInOnePlace()
	{
		Assert.Throws<ArgumentException>(() => CatalogWorkbook.Write([new("Ftab", 2, 4, "SUM", "", "SUM()"), new("Ftab", 2, 5, "AVERAGE", "", "AVERAGE()")]));
		Assert.Throws<ArgumentException>(() => CatalogWorkbook.Write([new("Ftab", 1, 4, "SUM", "", "SUM()")]));
	}

	[Theory]
	[MemberData(nameof(TextProbeFunctions))]
	public void ReadsTheFunctionsOfExcelsBinarySavesAsTheirTwinsCallThem(string extension, string formula, string[] functions)
	{
		// The row of the formula in the twin, then the same cell in Excel's binary save.
		var twin = Read(File.ReadAllBytes(CorpusFiles.PathOf("excel/text.xlsx")), "Text", ExcelFormulas.FormulaText);
		var row = twin.FindIndex(r => r.Length > 1 && r[1] == formula);
		Assert.True(row >= 0, formula);
		var cell = Cells("excel/text" + extension).Single(c => c.Sheet == "Text" && c.Row == row && c.Column == 1);

		Assert.Equal(functions, FormulaRecords.Functions(cell.Tokens, FixedCount));
		Assert.Equal("B" + (row + 1).ToString(CultureInfo.InvariantCulture), cell.Reference);
	}

	[Theory]
	[InlineData(".xlsb")]
	[InlineData(".xls")]
	public void ReadsEveryTokenOfExcelsTextProbe(string extension)
	{
		// Every token of the text probe's formulas reads, but an array constant's, a member's PtgExp and BIFF8's extended tokens.
		var cells = Cells("excel/text" + extension);
		Assert.True(cells.Count > 60);
		Assert.All(cells.SelectMany(c => c.Tokens).Where(t => t.Kind == "Unread"), t => Assert.Contains(t.Value, new[] { 0x01, 0x02, 0x18, 0x20, 0x40, 0x60 }));
		Assert.Contains(cells, c => c.Tokens.Any(t => t.Kind == "Unread"));
	}

	[Fact]
	public void ReadsTokensByTheirSizesInEachLayout()
	{
		// A BIFF12 formula: a name, a reference, an area, a 3-D reference, a string, a space, an operator, a call through the name.
		byte[] biff12 =
		[
			0x23, 2, 0, 0, 0, 0x24, 1, 0, 0, 0, 2, 0xC0, 0x25, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0x3A, 1, 0, 3, 0, 0, 0, 4, 0, 0x17, 2, 0, 0x61, 0, 0x62, 0,
			0x19, 0x40, 0, 1, 0x03, 0x42, 4, 0xFF, 0,
		];
		var tokens = FormulaRecords.Tokens(biff12, true, i => i == 2 ? "_xlfn.XLOOKUP" : null);
		Assert.Equal(["Name", "Ref", "Area", "Ref3d", "Str", "Attr", "Op", "FuncVar"], tokens.Select(t => t.Kind));
		Assert.Equal(["_xlfn.XLOOKUP"], FormulaRecords.Functions(tokens, FixedCount));
		Assert.Equal("Name(_xlfn.XLOOKUP) Ref Area Ref3d Str Attr(0x40) Op FuncVar(4,255)", FormulaRecords.Describe(tokens));

		// The same in BIFF8: smaller references, a string of a count and flags, a name of 2 and 2 reserved bytes.
		byte[] biff8 = [0x23, 2, 0, 0, 0, 0x44, 1, 0, 2, 0xC0, 0x25, 0, 0, 1, 0, 0, 0, 1, 0, 0x3A, 1, 0, 3, 0, 4, 0, 0x17, 2, 0, 0x61, 0x62, 0x19, 0x40, 0, 1, 0x03, 0x42, 0x84, 0xFF, 0];
		tokens = FormulaRecords.Tokens(biff8, false, i => i == 2 ? "_xlfn.XLOOKUP" : null);
		Assert.Equal(["Name", "Ref", "Area", "Ref3d", "Str", "Attr", "Op", "FuncVar"], tokens.Select(t => t.Kind));
		Assert.Equal("4", tokens[7].Text);
		Assert.Equal(["_xlfn.XLOOKUP"], FormulaRecords.Functions(tokens, FixedCount));

		// A choose's offsets; SUM's attribute; a fixed function by its count; a token not read ends the list.
		tokens = FormulaRecords.Tokens([0x1E, 2, 0, 0x19, 0x04, 1, 0, 4, 0, 8, 0, 0x1D, 1, 0x19, 0x08, 0, 0, 0x1C, 7, 0x19, 0x08, 0, 0, 0x42, 3, 100, 0, 0x1F, 0, 0, 0, 0, 0, 0, 0xF0, 0x3F, 0x41, 20, 0, 0x19, 0x10, 0, 0], false, _ => null);
		Assert.Equal(["Int", "Attr", "Bool", "Attr", "Err", "Attr", "FuncVar", "Num", "Func", "Attr"], tokens.Select(t => t.Kind));
		Assert.Equal(["100", "20", "4"], FormulaRecords.Functions(tokens, FixedCount));
		tokens = FormulaRecords.Tokens([0x1E, 1, 0, 0x40, 0, 0, 0, 0, 0, 0, 0, 0x1E, 1, 0], false, _ => null);
		Assert.Equal(["Int", "Unread"], tokens.Select(t => t.Kind));
		Assert.Equal(["?"], FormulaRecords.Functions(tokens, FixedCount));
		Assert.Throws<InvalidOperationException>(() => FormulaRecords.Tokens([0x24, 1, 0], false, _ => null));
	}

	[Theory]
	[InlineData(".xlsb")]
	[InlineData(".xls")]
	public void ReplacesALiteralAndItsValueBySeventeenDigits(string extension)
	{
		var file = File.ReadAllBytes(CorpusFiles.PathOf("excel/text" + extension));
		var number = 0.1 + 0.2;
		var patched = extension == ".xlsb"
			? FormulaRecords.PatchXlsbNumbers(file, [(TextProbeLiteral, number)])
			: CompoundExtents.Overwrite(file, "Workbook", FormulaRecords.PatchXlsNumbers(CompoundExtents.Read(file, "Workbook"), [(TextProbeLiteral, number)]));

		// Only B1 changed: its value and its PtgNum.
		var before = extension == ".xlsb" ? FormulaRecords.ReadXlsb(file) : FormulaRecords.ReadXls(CompoundExtents.Read(file, "Workbook"));
		var after = extension == ".xlsb" ? FormulaRecords.ReadXlsb(patched) : FormulaRecords.ReadXls(CompoundExtents.Read(patched, "Workbook"));
		Assert.Equal(before.Count, after.Count);
		for (var i = 0; i < before.Count; i++)
		{
			var b1 = before[i].Sheet == "Text" && before[i].Row == 0 && before[i].Column == 1;
			Assert.Equal(b1 ? number : before[i].Number, after[i].Number);
			Assert.Equal(b1 ? new[] { FormulaRecords.PtgNum }.Concat(BitConverter.GetBytes(number)).ToArray() : before[i].Rgce, after[i].Rgce);
		}

		if (extension == ".xls")
		{
			// The value's bytes and the literal's that differ, and no other byte of the file.
			var old = BitConverter.GetBytes(TextProbeLiteral);
			var replaced = BitConverter.GetBytes(number);
			Assert.Equal(file.Length, patched.Length);
			Assert.Equal(2 * Enumerable.Range(0, 8).Count(i => old[i] != replaced[i]), Enumerable.Range(0, file.Length).Count(i => file[i] != patched[i]));
		}
		else
		{
			// Every other part of the package as it was.
			using var zip = new ZipArchive(new MemoryStream(file), ZipArchiveMode.Read);
			using var copy = new ZipArchive(new MemoryStream(patched), ZipArchiveMode.Read);
			Assert.Equal(zip.Entries.Select(e => e.FullName), copy.Entries.Select(e => e.FullName));
			Assert.All(zip.Entries.Where(e => e.FullName != "xl/worksheets/sheet1.bin"), e => Assert.Equal(Bytes(e), Bytes(copy.GetEntry(e.FullName)!)));
		}

		// The library reads the number of 17 digits.
		Assert.Equal("0.30000000000000004", Read(patched, "Text", ExcelFormulas.CachedValue)[0][1]);
	}

	[Fact]
	public void RefusesALiteralThatIsntOneCellsWholeFormula()
	{
		var file = File.ReadAllBytes(CorpusFiles.PathOf("excel/text.xlsb"));
		Assert.Throws<InvalidOperationException>(() => FormulaRecords.PatchXlsbNumbers(file, [(0.123456789, 0.5)]));
		var stream = CompoundExtents.Read(File.ReadAllBytes(CorpusFiles.PathOf("excel/text.xls")), "Workbook");
		Assert.Throws<InvalidOperationException>(() => FormulaRecords.PatchXlsNumbers(stream, [(0.123456789, 0.5)]));
	}

	[Fact]
	public void AddsTheNamesProbesNamesToProbeAsXlsEachWithARangeOfItsOwn()
	{
		var file = File.ReadAllBytes(CorpusFiles.PathOf("excel/builtin-names.xls"));
		var stream = CompoundExtents.Read(file, "Workbook");
		var names = ProbesK2.XlsNames;
		var patched = BuiltInNameCopies.PatchXlsRanges(stream, "Simple", names);

		// The base's names first, unchanged; then each new one with its flags, scope and range, A1 down to its last row.
		var before = BuiltInNameCopies.XlsNames(stream);
		var after = BuiltInNameCopies.XlsNames(patched);
		Assert.Equal(before.Count + names.Length, after.Count);
		Assert.All(before.Zip(after, (b, a) => (b, a)), p => Assert.Equal((p.b.Name, p.b.Flags, p.b.Scope, Convert.ToBase64String(p.b.Formula)), (p.a.Name, p.a.Flags, p.a.Scope, Convert.ToBase64String(p.a.Formula))));
		var simple = before.Single(n => n.Name == "Simple").Formula;
		for (var i = 0; i < names.Length; i++)
		{
			var (name, flags, scope, formula) = after[before.Count + i];
			Assert.Equal(names[i].Name, name);
			Assert.Equal(names[i].BuiltIn ? BuiltInNameCopies.XlsBuiltIn : 0, flags);
			Assert.Equal(names[i].Scope, scope);
			Assert.Equal(simple.Length, formula.Length);
			Assert.Equal(names[i].LastRow - 1, BinaryPrimitives.ReadUInt16LittleEndian(formula.AsSpan(5)));
			Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(simple.AsSpan(7)), BinaryPrimitives.ReadUInt16LittleEndian(formula.AsSpan(9)));
			Assert.Equal(simple.Take(5).Concat(simple.Skip(7).Take(2)), formula.Take(5).Concat(formula.Skip(7).Take(2)));
		}

		// The library reads the copy, with one scope holding three names of one text, _Builtin0 (codes 15, 69 and 70), as
		// Excel's .xlsx holds them (the follow-up's review's R4, aligned with Excel after step 15b, the user's decision).
		using var workbook = ExcelWorkbook.Open(new MemoryStream(XlsBook.Compound(patched)));
		Assert.Equal(ExcelFileFormat.Xls, workbook.Format);
		Assert.Equal([("C D", "_Builtin0", 3)], workbook.DefinedNames.GroupBy(n => (n.Scope?.Name, n.Name)).Where(g => g.Count() > 1).Select(g => (g.Key.Item1, g.Key.Item2, g.Count())));
		Assert.Contains(workbook.DefinedNames, n => n.Scope?.Name == "A B" && n.Name == "Print_Area");
	}

	[Fact]
	public void AddsTheNamesProbesNamesToProbeAsXlsbEachWithARangeOfItsOwn()
	{
		var package = File.ReadAllBytes(CorpusFiles.PathOf("excel/builtin-names.xlsb"));
		var names = ProbesK2.XlsbNames;
		var patched = BuiltInNameCopies.PatchPackage(package, part => BuiltInNameCopies.PatchXlsbRanges(part, "Simple", names));
		var before = BuiltInNameCopies.XlsbNames(BuiltInNameCopies.ReadPart(package, BuiltInNameCopies.XlsbWorkbookPart));
		var after = BuiltInNameCopies.XlsbNames(BuiltInNameCopies.ReadPart(patched, BuiltInNameCopies.XlsbWorkbookPart));
		Assert.Equal(before.Count + names.Length, after.Count);
		var simple = before.Single(n => n.Name == "Simple").After;
		for (var i = 0; i < names.Length; i++)
		{
			var (name, flags, scope, rest) = after[before.Count + i];
			Assert.Equal(names[i].Name, name);
			Assert.Equal(names[i].BuiltIn ? BuiltInNameCopies.XlsbBuiltIn : 0u, flags);
			Assert.Equal((uint)names[i].Scope, scope);
			Assert.Equal(simple.Length, rest.Length);
			Assert.Equal((uint)(names[i].LastRow - 1), BinaryPrimitives.ReadUInt32LittleEndian(rest.AsSpan(4 + 7)));
			Assert.Equal(BinaryPrimitives.ReadUInt16LittleEndian(simple.AsSpan(4 + 11)), BinaryPrimitives.ReadUInt16LittleEndian(rest.AsSpan(4 + 13)));
			Assert.Equal(simple.Skip(4 + 15), rest.Skip(4 + 15));
		}

		using var workbook = ExcelWorkbook.Open(new MemoryStream(patched));
		Assert.Equal(ExcelFileFormat.Xlsb, workbook.Format);
		Assert.DoesNotContain(workbook.DefinedNames.GroupBy(n => (n.Scope?.Name, n.Name)), g => g.Count() > 1);
	}

	[Fact]
	public void RefusesANameWhoseFormulaIsntOneArea3d()
	{
		var stream = CompoundExtents.Read(File.ReadAllBytes(CorpusFiles.PathOf("excel/builtin-names.xls")), "Workbook");
		Assert.Throws<InvalidOperationException>(() => BuiltInNameCopies.PatchXlsRanges(stream, "Sheets_Both", [new NameCopy("F", 4, true, 2)]));
		var part = BuiltInNameCopies.ReadPart(File.ReadAllBytes(CorpusFiles.PathOf("excel/builtin-names.xlsb")), BuiltInNameCopies.XlsbWorkbookPart);
		Assert.Throws<InvalidOperationException>(() => BuiltInNameCopies.PatchXlsbRanges(part, "Sheets_Both", [new NameCopy("F", 3, true, 2)]));
	}

	[Fact]
	public void TheCommittedCopiesAreTheToolsOfTheirBasesAndLists()
	{
		// Each copy session K2 committed, made again from its committed base and ProbesK2's lists, as ExcelProbesK2 makes it:
		// a list changed before a run again shows here (K2's review, R6).
		var guide = File.ReadAllBytes(CorpusFiles.PathOf(ProbesK2.Guide));
		var stream = CompoundExtents.Read(guide, "Workbook");
		Assert.Equal(6, ProbesK2.GuideValues.Length);
		foreach (var (file, cell, number, error) in ProbesK2.GuideValues)
		{
			var patched = cell == "B1" ? GuideProbes.SetNumbers(stream, ProbesK2.GuideSheet, [(0, 1, number)]) : GuideProbes.SetErrors(stream, ProbesK2.GuideSheet, [(0, 2, error)]);
			AssertCopy(file, CompoundExtents.Overwrite(guide, "Workbook", patched));
		}

		var high = Enumerable.Range(0x80, ProbesK2.GuideText.Length).Select(b => (byte)b).ToArray();
		var strings = GuideProbes.ReplaceSharedString(stream, ProbesK2.GuideText, high);
		AssertCopy(ProbesK2.GuideCp1200, CompoundExtents.Overwrite(guide, "Workbook", strings));
		AssertCopy(ProbesK2.GuideCp1252, CompoundExtents.Overwrite(guide, "Workbook", GuideProbes.SetCodePage(strings, 1252)));
		var hidden = File.ReadAllBytes(CorpusFiles.PathOf("excel/hidden.xls"));
		var rows = CompoundExtents.Read(hidden, "Workbook");
		AssertCopy(ProbesK2.GuideRowBit15, CompoundExtents.Overwrite(hidden, "Workbook", GuideProbes.SetRowHeights(rows, "Rows", ProbesK2.RowHeights)));
		AssertCopy(ProbesK2.GuideRowAfter, CompoundExtents.Overwrite(hidden, "Workbook", GuideProbes.MoveRowRecordsAfterCells(rows, "Rows")));
		AssertPackage(ProbesK2.DigitsXlsb + ".xlsb", FormulaRecords.PatchXlsbNumbers(File.ReadAllBytes(CorpusFiles.PathOf(ProbesK2.Fidelity + ".xlsb")), ProbesK2.Digits));
		var fidelity = File.ReadAllBytes(CorpusFiles.PathOf(ProbesK2.Fidelity + ".xls"));
		AssertCopy(ProbesK2.DigitsXls + ".xls", CompoundExtents.Overwrite(fidelity, "Workbook", FormulaRecords.PatchXlsNumbers(CompoundExtents.Read(fidelity, "Workbook"), ProbesK2.Digits)));

		// The names' .xls copy is in a compound file Windows makes (StgCreateStorageEx), so its Workbook stream is compared.
		var names = CompoundExtents.Read(File.ReadAllBytes(CorpusFiles.PathOf("excel/builtin-names.xls")), "Workbook");
		Assert.True(
			BuiltInNameCopies.PatchXlsRanges(names, "Simple", ProbesK2.XlsNames).AsSpan().SequenceEqual(CompoundExtents.Read(File.ReadAllBytes(CorpusFiles.PathOf(ProbesK2.CodesMore + ".xls")), "Workbook")),
			$"{ProbesK2.CodesMore}.xls's Workbook stream isn't the tool's copy of probe A's and ProbesK2.XlsNames.");
		AssertPackage(ProbesK2.TextsMore + ".xlsb", BuiltInNameCopies.PatchPackage(File.ReadAllBytes(CorpusFiles.PathOf("excel/builtin-names.xlsb")), part => BuiltInNameCopies.PatchXlsbRanges(part, "Simple", ProbesK2.XlsbNames)));
	}

	[Fact]
	public void ClearsTheStagingFolderOfOwnerFilesAndLeftSaves()
	{
		// Excel's owner file, hidden and read-only as Excel leaves it, a save left by a failure, one in a folder, and one still
		// open, which stays to be counted (K2's review, R4).
		using var scratch = new ScratchFolder();
		var folder = Directory.CreateDirectory(scratch.PathOf("public")).FullName;
		var owner = Path.Combine(folder, "~$catalog.xlsx");
		try
		{
			File.WriteAllBytes(owner, [1, 2, 3]);
			File.SetAttributes(owner, FileAttributes.Hidden | FileAttributes.ReadOnly);
			File.WriteAllBytes(Path.Combine(folder, "catalog.xlsb"), [4]);
			File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(folder, "nested")).FullName, "catalog.xls"), [5]);
			using (new FileStream(Path.Combine(folder, "open.xls"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
			{
				Assert.Equal(3, StagingFolder.Clear(folder));
				Assert.Equal(1, StagingFolder.Count(folder));
			}

			Assert.Equal(1, StagingFolder.Clear(folder));
			Assert.Equal(0, StagingFolder.Count(folder));
			Assert.Equal(0, StagingFolder.Clear(Path.Combine(folder, "absent")));
			Assert.Equal(0, StagingFolder.Count(Path.Combine(folder, "absent")));
		}
		finally
		{
			// A read-only file left by a failure would keep the scratch folder from being deleted.
			if (File.Exists(owner))
			{
				File.SetAttributes(owner, FileAttributes.Normal);
			}
		}
	}

	[Fact]
	public void RefusesAFormulaRecordShorterThanItsFields()
	{
		// A Formula record without room for cce, and two whose cce passes their end: InvalidOperationException, as
		// FormulaRecords.ReadXls documents (K2's review, N6); and one that fits.
		static byte[] Formula(int length, ushort cce, params byte[] tokens)
		{
			var body = new byte[length];
			if (length >= 22)
			{
				BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(20), cce);
				tokens.CopyTo(body, 22);
			}

			return body;
		}

		static byte[] Stream(byte[] formula) => XlsBook.Stream(XlsGlobals.Of("Short"), XlsBook.Substream(XlsBook.Worksheet, XlsBook.Record(0x0006, formula)));

		Assert.All(new[] { Formula(21, 0), Formula(22, 1), Formula(24, 3, 0x1C, 0x2A) }, f => Assert.Throws<InvalidOperationException>(() => FormulaRecords.ReadXls(Stream(f))));
		var cell = Assert.Single(FormulaRecords.ReadXls(Stream(Formula(24, 2, 0x1C, 0x2A))));
		Assert.Equal(("Short", 0, 0), (cell.Sheet, cell.Row, cell.Column));
		Assert.Equal([0x1C, 0x2A], cell.Rgce);
	}

	[Fact]
	public void SetsBitFifteenOfRowsHeights()
	{
		var stream = CompoundExtents.Read(File.ReadAllBytes(CorpusFiles.PathOf("excel/hidden.xls")), "Workbook");
		var heights = ProbesK2.RowHeights;
		var patched = GuideProbes.SetRowHeights(stream, "Rows", heights);

		// Each row's miyRw, and no other byte.
		var records = GuideProbes.SheetRecords(patched, "Rows").Where(r => r.Type == GuideProbes.Row).ToDictionary(r => (int)BinaryPrimitives.ReadUInt16LittleEndian(patched.AsSpan(r.Body)));
		Assert.All(heights, h => Assert.Equal(h.MiyRw, BinaryPrimitives.ReadUInt16LittleEndian(patched.AsSpan(records[h.Row].Body + 6))));
		var fields = heights.SelectMany(h => new[] { records[h.Row].Body + 6, records[h.Row].Body + 7 }).ToList();
		Assert.All(Enumerable.Range(0, stream.Length).Where(i => stream[i] != patched[i]), i => Assert.Contains(i, fields));
		Assert.Throws<InvalidOperationException>(() => GuideProbes.SetRowHeights(stream, "Rows", [(30, 1)]));
		Assert.Throws<InvalidOperationException>(() => GuideProbes.SetRowHeights(stream, "Nowhere", [(0, 1)]));
	}

	[Fact]
	public void MovesRowRecordsAfterTheirCells()
	{
		var file = File.ReadAllBytes(CorpusFiles.PathOf("excel/hidden.xls"));
		var stream = CompoundExtents.Read(file, "Workbook");
		var patched = GuideProbes.MoveRowRecordsAfterCells(stream, "Rows");

		// The same length and records; every Row record, in its order, after the block's last cell and before its DBCell.
		Assert.Equal(stream.Length, patched.Length);
		var before = GuideProbes.SheetRecords(stream, "Rows");
		var records = GuideProbes.SheetRecords(patched, "Rows");
		Assert.Equal(before.Where(r => r.Type != GuideProbes.Row).Select(r => r.Type), records.Where(r => r.Type != GuideProbes.Row).Select(r => r.Type));
		int RowOf(byte[] bytes, XlsRecord r) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(r.Body));
		Assert.Equal(before.Where(r => r.Type == GuideProbes.Row).Select(r => RowOf(stream, r)), records.Where(r => r.Type == GuideProbes.Row).Select(r => RowOf(patched, r)));
		var firstRow = records.FindIndex(r => r.Type == GuideProbes.Row);
		var lastCell = records.FindLastIndex(r => r.Type == 0x00BD);
		Assert.Equal(lastCell + 1, firstRow);
		Assert.Equal(XlsStream.DbCell, records[records.FindLastIndex(r => r.Type == GuideProbes.Row) + 1].Type);
		Assert.Equal(14, records.Count(r => r.Type == GuideProbes.Row));

		// Outside the sheet nothing changed; the stream's offsets land; the library reads every sheet's values as the base's,
		// and takes no Row record after its row's cells for out of order; skipping hidden rows, it refuses Rows at the first
		// late Row record that changes its row's hidden state, row 3's (the user's decision of 2026-12-01, after step 15b).
		var start = records[0].Offset;
		var end = records[records.Count - 1].Offset + 4;
		Assert.Equal(stream.Take(start).Concat(stream.Skip(end)), patched.Take(start).Concat(patched.Skip(end)));
		XlsStream.CheckOffsets(patched);
		var copy = CompoundExtents.Overwrite(file, "Workbook", patched);
		foreach (var sheet in new[] { "Rows", "Tail", "Standard" })
		{
			Assert.Equal(Read(file, sheet, ExcelFormulas.CachedValue), Read(copy, sheet, ExcelFormulas.CachedValue));
		}

		using var workbook = ExcelWorkbook.Open(new MemoryStream(copy));
		using var reader = workbook.OpenReader("Rows", new ExcelReaderOptions { SkipHiddenRows = true });
		var e = Assert.Throws<CsvFormatException>(() =>
		{
			while (reader.Read())
			{
			}
		});
		Assert.Equal("Rows!3:3", e.Location);
		Assert.DoesNotContain("rows must be in order", e.Message);

		Assert.Throws<InvalidOperationException>(() => GuideProbes.MoveRowRecordsAfterCells(stream, "Nowhere"));
	}

	[Theory]
	[MemberData(nameof(DbCellFiles))]
	public void WritesEachDbCellOfExcelsFilesAsExcelDid(string file)
	{
		// The rule must give Excel's own DBCells back: with nothing moved, the stream comes back as it was.
		var stream = CompoundExtents.Read(File.ReadAllBytes(CorpusFiles.PathOf(file)), "Workbook");
		var sheets = XlsBook.Records(stream).Where(r => r.Type == XlsStream.BoundSheet && r.Body[5] == 0).Select(r => Name(r.Body)).ToList();
		Assert.NotEmpty(sheets);
		Assert.All(sheets, s => Assert.Equal(stream, GuideProbes.MoveRowRecords(stream, s, false)));
	}

	[Fact]
	public void ReplacesACompressedStringAndTheCodePage()
	{
		var stream = GuideStream();
		var high = Enumerable.Range(0x80, 32).Select(b => (byte)b).ToArray();
		var patched = GuideProbes.ReplaceSharedString(stream, Text32, high);
		Assert.Equal(32, Enumerable.Range(0, stream.Length).Count(i => stream[i] != patched[i]));
		var cp1252 = GuideProbes.SetCodePage(patched, 1252);
		var codePage = XlsBook.Records(cp1252).Single(r => r.Type == GuideProbes.CodePage);
		Assert.Equal(1252, BinaryPrimitives.ReadUInt16LittleEndian(codePage.Body));
		Assert.Equal(1, Enumerable.Range(0, stream.Length).Count(i => patched[i] != cp1252[i]));

		// The library reads the bytes as Latin-1 under either code page (the design's decision 31).
		var latin1 = new string([.. Enumerable.Range(0x80, 32).Select(c => (char)c)]);
		Assert.Equal(latin1, Read(XlsBook.Compound(patched), "Guide", ExcelFormulas.CachedValue)[0][0]);
		Assert.Equal(latin1, Read(XlsBook.Compound(cp1252), "Guide", ExcelFormulas.CachedValue)[0][0]);
		Assert.Throws<ArgumentException>(() => GuideProbes.ReplaceSharedString(stream, Text32, high.Take(31).ToArray()));
		Assert.Throws<InvalidOperationException>(() => GuideProbes.ReplaceSharedString(stream, "elsewhere", new byte[9]));
		var twice = XlsBook.Stream(XlsGlobals.Of("Guide") with { Strings = XlsBook.SharedStrings(SstString.Of(Text32, Text32)) }, XlsBook.EmptySheet());
		Assert.Throws<InvalidOperationException>(() => GuideProbes.ReplaceSharedString(twice, Text32, high));
	}

	[Fact]
	public void SetsNumbersAndErrorBytesExcelNeverWrites()
	{
		var stream = GuideStream();
		var numbers = GuideProbes.SetNumbers(stream, "Guide", [(0, 1, 0x7FF8000000000000), (1, 1, unchecked((long)0xFFF0000000000000))]);
		var errors = GuideProbes.SetErrors(numbers, "Guide", [(0, 2, 0x01), (1, 2, 0xFF)]);
		var cells = XlsBook.Records(errors).Where(r => r.Type is GuideProbes.Number or GuideProbes.BoolErr).ToList();
		Assert.True(double.IsNaN(BitConverter.ToDouble(cells.Single(c => c.Type == GuideProbes.Number && c.Body[0] == 0).Body, 6)));
		Assert.True(double.IsNegativeInfinity(BitConverter.ToDouble(cells.Single(c => c.Type == GuideProbes.Number && c.Body[0] == 1).Body, 6)));
		Assert.Equal([0x01, 0xFF, 0x2A, 0x01], cells.Where(c => c.Type == GuideProbes.BoolErr).OrderBy(c => c.Body[0]).Select(c => c.Body[6]));

		// Only the numbers' and the error bytes' bytes changed.
		var fields = cells.Where(c => c.Body[0] < 2 && (c.Type == GuideProbes.Number ? c.Body[2] == 1 : c.Body[2] == 2))
			.SelectMany(c => c.Type == GuideProbes.Number ? Enumerable.Range(c.Offset + 4 + 6, 8) : [c.Offset + 4 + 6])
			.ToList();
		Assert.Equal(2 * 8 + 2, fields.Count);
		Assert.All(Enumerable.Range(0, stream.Length).Where(i => stream[i] != errors[i]), i => Assert.Contains(i, fields));
		Assert.Throws<InvalidOperationException>(() => GuideProbes.SetNumbers(stream, "Guide", [(0, 2, 0)]));
		Assert.Throws<InvalidOperationException>(() => GuideProbes.SetErrors(stream, "Guide", [(3, 2, 1)]));
	}

	/// <summary>The guide's string, 32 letters and digits.</summary>
	private const string Text32 = "ABCDEFGHIJKLMNOPQRSTUVWXYZ012345";

	/// <summary>
	/// A <c>Workbook</c> stream shaped as the guide's: a sheet <c>Guide</c> with the string and <c>control</c> in A1 and A2,
	/// numbers in B1 and B2 and B3, <c>#N/A</c> in C1, C2 and C3, and a boolean in C4.
	/// </summary>
	/// <returns>The stream.</returns>
	private static byte[] GuideStream()
	{
		byte[] Cell(int row, int column, params byte[] value) => BiffBuilder.Concat(BiffBuilder.UInt16(row), BiffBuilder.UInt16(column), BiffBuilder.UInt16(15), value);

		var sheet = XlsBook.Substream(
			XlsBook.Worksheet,
			XlsBook.Record(0x0200, BiffBuilder.Concat(BiffBuilder.UInt32(0), BiffBuilder.UInt32(4), BiffBuilder.UInt16(0), BiffBuilder.UInt16(3), BiffBuilder.UInt16(0))),
			XlsBook.Record(0x00FD, Cell(0, 0, BiffBuilder.UInt32(0))),
			XlsBook.Record(GuideProbes.Number, Cell(0, 1, BitConverter.GetBytes(0.123456789))),
			XlsBook.Record(GuideProbes.BoolErr, Cell(0, 2, 0x2A, 1)),
			XlsBook.Record(0x00FD, Cell(1, 0, BiffBuilder.UInt32(1))),
			XlsBook.Record(GuideProbes.Number, Cell(1, 1, BitConverter.GetBytes(0.223456789))),
			XlsBook.Record(GuideProbes.BoolErr, Cell(1, 2, 0x2A, 1)),
			XlsBook.Record(GuideProbes.Number, Cell(2, 1, BitConverter.GetBytes(0.323456789))),
			XlsBook.Record(GuideProbes.BoolErr, Cell(2, 2, 0x2A, 1)),
			XlsBook.Record(GuideProbes.BoolErr, Cell(3, 2, 1, 0)));

		return XlsBook.Stream(XlsGlobals.Of("Guide") with { Strings = XlsBook.SharedStrings(SstString.Of(Text32, "control")) }, sheet);
	}

	/// <summary>
	/// Fails unless a committed <c>.xlsb</c> copy holds what the tool makes of its base and its list: the same entries, in
	/// the same order, with the same times and the same bytes once inflated. The deflated bytes are the runtime's (.NET 9's
	/// zlib-ng deflates otherwise than .NET 8's and .NET Framework's zlib), so they aren't compared.
	/// </summary>
	/// <param name="file">The copy, relative to the corpus folder.</param>
	/// <param name="made">What the tool makes.</param>
	private static void AssertPackage(string file, byte[] made)
	{
		static List<(string Name, DateTimeOffset Time, string Sha256)> Entries(byte[] package)
		{
			using var zip = new ZipArchive(new MemoryStream(package, false), ZipArchiveMode.Read);

			return [.. zip.Entries.Select(e => (e.FullName, e.LastWriteTime, Sha256(e)))];
		}

		static string Sha256(ZipArchiveEntry entry)
		{
			using var stream = entry.Open();
			using var sha = SHA256.Create();

			return Convert.ToBase64String(sha.ComputeHash(stream));
		}

		Assert.True(Entries(made).SequenceEqual(Entries(File.ReadAllBytes(CorpusFiles.PathOf(file)))), $"{file} isn't the tool's copy of its base and ProbesK2's list.");
	}

	/// <summary>Fails unless a committed copy is, byte for byte, what the tool makes of its base and its list.</summary>
	/// <param name="file">The copy, relative to the corpus folder.</param>
	/// <param name="made">What the tool makes.</param>
	private static void AssertCopy(string file, byte[] made) =>
		Assert.True(made.AsSpan().SequenceEqual(File.ReadAllBytes(CorpusFiles.PathOf(file))), $"{file} isn't the tool's copy of its base and ProbesK2's list.");

	/// <summary>A <c>PtgFunc</c>'s count of arguments, for the tests' formulas: <c>IF</c>'s and <c>CHOOSE</c>'s are <c>PtgFuncVar</c>s.</summary>
	/// <param name="id">The function's id.</param>
	/// <returns>Its count, or <see langword="null"/>.</returns>
	private static int? FixedCount(int id) => id switch
	{
		20 => 1,
		359 => 2,
		_ => null,
	};

	/// <summary>A corpus binary workbook's formula cells.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>The cells.</returns>
	private static List<FormulaCell> Cells(string file)
	{
		var bytes = File.ReadAllBytes(CorpusFiles.PathOf(file));

		return file.EndsWith(".xlsb", StringComparison.Ordinal) ? FormulaRecords.ReadXlsb(bytes) : FormulaRecords.ReadXls(CompoundExtents.Read(bytes, "Workbook"));
	}

	/// <summary>A worksheet's fields from A1, read through the library.</summary>
	/// <param name="file">The workbook's bytes.</param>
	/// <param name="sheet">The worksheet's name.</param>
	/// <param name="formulas">Whether formulas read their values or their text.</param>
	/// <returns>Each row's fields.</returns>
	private static List<string[]> Read(byte[] file, string sheet, ExcelFormulas formulas)
	{
		using var workbook = ExcelWorkbook.Open(new MemoryStream(file));
		using var reader = workbook.OpenReader(sheet, new ExcelReaderOptions { Formulas = formulas, Csv = new CsvReaderOptions { HasHeader = false, SkipEmptyLines = false } });
		var rows = new List<string[]>();
		while (reader.Read())
		{
			var fields = new string[reader.FieldCount];
			for (var i = 0; i < fields.Length; i++)
			{
				fields[i] = reader.GetString(i);
			}

			rows.Add(fields);
		}

		return rows;
	}

	/// <summary>A <c>BoundSheet8</c>'s sheet name.</summary>
	/// <param name="body">Its body.</param>
	/// <returns>The name.</returns>
	private static string Name(byte[] body) => (body[7] & 1) != 0 ? Encoding.Unicode.GetString(body, 8, 2 * body[6]) : new string([.. body.Skip(8).Take(body[6]).Select(b => (char)b)]);

	/// <summary>An entry's bytes.</summary>
	/// <param name="entry">The entry.</param>
	/// <returns>Its bytes.</returns>
	private static byte[] Bytes(ZipArchiveEntry entry)
	{
		using var stream = entry.Open();
		var bytes = new MemoryStream();
		stream.CopyTo(bytes);

		return bytes.ToArray();
	}

	/// <summary>A SHA-256 as lower-case hex.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The hash.</returns>
	private static string Sha256(byte[] bytes)
	{
		using var sha = SHA256.Create();

		return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
	}
}

/// <summary>
/// A fact that runs only where POI's pinned jar is, in the corpus tool's folder outside the repository: on the machine that
/// writes the corpus, not in CI.
/// </summary>
public sealed class PoiJarFactAttribute : FactAttribute
{
	/// <summary>Creates the attribute, skipping the fact when the jar is missing.</summary>
	public PoiJarFactAttribute()
	{
		if (Path is null)
		{
			Skip = "POI's jar isn't in %LOCALAPPDATA%\\CsvHelper.Excel.Corpus\\jars (the corpus tool's poi command fetches it).";
		}
	}

	/// <summary>The jar's path, or <see langword="null"/> when it isn't there.</summary>
	public static string? Path
	{
		get
		{
			var path = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CsvHelper.Excel.Corpus", "jars", FunctionCatalog.PoiJar);

			return File.Exists(path) ? path : null;
		}
	}
}
