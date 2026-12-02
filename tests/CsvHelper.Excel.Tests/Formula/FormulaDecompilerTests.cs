using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;

namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// The formula decompiler (Phase 10's step 15a): each token in both layouts, rendered as an <c>.xlsx</c> holds it, over
/// <see cref="FormulaBuilder"/>'s token streams in <see cref="TestContext"/>'s workbook. The token shapes of Excel's own
/// formulas are those of the heavy check's dumps (lane X's notes cite them); the texts they must give are the committed
/// <c>text.xlsx</c>'s, read through the <c>.xlsx</c> reader.
/// </summary>
public class FormulaDecompilerTests
{
	/// <summary>
	/// text.xlsx's formulas on its <c>Text</c> and <c>Data</c> sheets, each with the tokens Excel's <c>.xlsb</c> (and, where
	/// it holds the same tokens, its <c>.xls</c>) holds for it: the cell, whether the <c>.xls</c> holds the same, and the
	/// tokens.
	/// </summary>
	private static readonly Dictionary<string, (bool InXls, Func<FormulaBuilder, FormulaBuilder> Tokens)> TextFormulas = new()
	{
		["Text!B1"] = (true, f => f.Num(1E+300)),
		["Text!B2"] = (true, f => f.Num(1E-300)),
		["Text!B3"] = (true, f => f.Num(0.1)),
		["Text!B4"] = (true, f => f.Num(1.23456789012345E+17)),
		["Text!B5"] = (true, f => f.Num(1.5E-07)),
		["Text!B6"] = (true, f => f.Num(1E-06)),
		["Text!B7"] = (true, f => f.Num(1E+21)),
		["Text!B8"] = (true, f => f.Int(1).Int(3).Op(0x06)),
		["Text!B9"] = (true, f => f.Num(12.5).Op(0x14)),
		["Text!B10"] = (true, f => f.Num(-0.5)),
		["Text!B11"] = (true, f => f.Num(0.3)),
		["Text!B12"] = (true, f => f.Int(1)),
		["Text!B13"] = (true, f => f.Num(65536)),
		["Text!B14"] = (true, f => f.Num(1E+15)),
		["Text!B15"] = (true, f => f.Ref("K1").Space(0, 2).Ref("L1").Space(0, 2).Op(0x03)),
		["Text!B16"] = (true, f => f.Ref("K1").Space(1, 1).Ref("L1").Op(0x03)),
		["Text!B17"] = (true, f => f.Space(0, 1).Area("K1:K3").Space(4, 1).Sum()),
		["Text!B18"] = (true, f => f.Ref("K1").Int(0).Op(0x0D).If(13).Space(0, 2).Str("x").Goto(16).Space(0, 1).Str("y").Goto(3).FuncVar(1, 3)),
		["Text!B19"] = (true, f => f.Space(0, 1).Ref("K1")),
		["Text!D1"] = (true, f => f.Name(TestContext.Name("_xlfn.SEQUENCE")).Int(2).FuncVar(255, 2)),
		["Text!D6"] = (true, f => f.Name(TestContext.Name("_xlfn._xlws.FILTER")).Area("K1:K3").Area("K1:K3", FormulaBuilder.ArrayClass).Int(1).Op(0x0D).FuncVar(255, 3)),
		["Text!D11"] = (true, f => f.Name(TestContext.Name("_xlfn._xlws.SORT")).Area("K1:K3", FormulaBuilder.ArrayClass).Int(1).Num(-1).FuncVar(255, 4)),
		["Text!D16"] = (true, f => f.Name(TestContext.Name("_xlfn.UNIQUE")).Area("K1:K3", FormulaBuilder.ArrayClass).FuncVar(255, 2)),
		["Text!B23"] = (true, f => f.Name(TestContext.Name("_xlfn.IFS")).Bool(1).Int(1).FuncVar(255, 3)),
		["Text!B24"] = (true, f => f.Name(TestContext.Name("_xlfn.TEXTJOIN")).Str(",").Bool(1).Area("K1:K3").FuncVar(255, 4)),
		["Text!B27"] = (true, f => f.Name(TestContext.Name("_xlfn.STDEV.S")).Area("K1:K3").FuncVar(255, 2)),
		["Text!B28"] = (true, f => f.Name(TestContext.Name("_xlfn.AGGREGATE")).Int(9).Int(6).Area("K1:K3").FuncVar(255, 4)),
		["Text!B29"] = (true, f => f.Name(TestContext.Name("_xlfn.ISOWEEKNUM")).Int(1).FuncVar(255, 2)),
		["Text!B47"] = (true, f => f.Area(f.Layout == FormulaLayout.Biff12 ? "K$1:K$1048576" : "K$1:K$65536").Sum()),
		["Text!B48"] = (true, f => f.Area(f.Layout == FormulaLayout.Biff12 ? "$A1:$XFD1" : "$A1:$IV1").Sum()),
		["Text!B21"] = (true, f => f.Name(TestContext.Name("_xlfn.XLOOKUP")).Int(2).Area("K1:K3").Area("L1:L3").FuncVar(255, 4)),
		["Text!D21"] = (true, f => f.Name(TestContext.Name("_xlfn.ANCHORARRAY")).Ref("D1", FormulaBuilder.Reference).FuncVar(255, 2, ptgClass: FormulaBuilder.Reference).Sum()),
		["Text!B22"] = (true, f => f.Name(TestContext.Name("_xlfn.CONCAT")).Str("a").Str("b").FuncVar(255, 3)),
		["Text!B25"] = (false, f => f.Name(TestContext.Name("_xlfn.LET")).Name(TestContext.Name("_xlpm.x")).Int(1).Name(TestContext.Name("_xlpm.x"), FormulaBuilder.Value).Int(1).Op(0x03).FuncVar(255, 4)),
		["Text!B26"] = (false, f => f.Name(TestContext.Name("_xlfn.LAMBDA")).Name(TestContext.Name("_xlpm.x")).Name(TestContext.Name("_xlpm.x"), FormulaBuilder.Value).Int(1).Op(0x03).FuncVar(255, 3).Int(2).FuncVar(255, 2)),
		["Text!B30"] = (true, f => f.Semi().Name(TestContext.Name("_xlfn.FORMULATEXT")).Ref("K1", FormulaBuilder.Reference).FuncVar(255, 2)),
		["Text!B31"] = (true, f => f.Name(TestContext.Name("NOSUCHFUNC")).Int(1).FuncVar(255, 2)),
		["Text!B32"] = (true, f => f.Name(TestContext.Name("Rate"), FormulaBuilder.Value).Int(2).Op(0x05)),
		["Text!B33"] = (true, f => f.Ref3d(1, "A1")),
		["Text!B34"] = (true, f => f.Ref3d(0, "A1").Ref3d(0, "$B$2").Op(0x03)),
		["Text!B35"] = (true, f => f.MemFunc(f.Layout == FormulaLayout.Biff12 ? 15 : 13).Name(TestContext.Name("Data")).Ref3d(1, "A1", FormulaBuilder.Reference).Op(0x11).Sum()),
		["Text!B36"] = (false, f => f.List(1, 0x0001).Sum()),
		["Text!B37"] = (false, f => f.List(1, 0x0002, 0, 1).Sum()),
		["Text!B38"] = (false, f => f.List(1, 0x0008).FuncVar(169, 1)),
		["Text!B39"] = (false, f => f.List(1, 0x0004).Func(76)),
		["Text!B40"] = (true, f => f.MemArea(f.Layout == FormulaLayout.Biff12 ? 27 : 19, (1, 1, 10, 10)).Area("K1:K2").Area("K2:L2").Op(0x0F)),
		["Text!B41"] = (true, f => f.MemArea(f.Layout == FormulaLayout.Biff12 ? 15 : 11, (0, 0, 10, 10), (2, 2, 10, 10)).Ref("K1", FormulaBuilder.Reference).Ref("K3", FormulaBuilder.Reference).Op(0x10).Op(0x15).Sum()),
		["Text!B42"] = (true, f => f.Ref("K1").Op(0x13)),
		["Text!B43"] = (true, f => f.Ref("K1").Op(0x12)),
		["Text!B44"] = (true, f => f.Ref("K1").Op(0x14)),
		["Text!B45"] = (true, f => f.Str("quo\"te")),
		["Text!B46"] = (true, f => f.Array([1.0, 2.0], [3.0, 4.0]).Sum()),
		["Text!B49"] = (true, f => f.Ref("$K$1").Ref("K$1").Op(0x03).Ref("$K1").Op(0x03)),
		["Text!B50"] = (true, f => f.Bool(1)),
		["Text!B51"] = (true, f => f.Err(0x2A)),
		["Text!B52"] = (true, f => f.Ref("K1").Int(1).Op(0x0C)),
		["Text!B53"] = (true, f => f.Ref("K1").Int(1).Op(0x0E)),
		["Text!B54"] = (true, f => f.Int(2).Int(3).Op(0x07)),
		["Text!B55"] = (true, f => f.Str("a").Str("b").Op(0x08)),
		["Text!B56"] = (true, f => f.Str("https://example.com").Str("x").FuncVar(359, 2)),
		["Text!B57"] = (true, f => f.Area3d(0, "A1:A3").Sum()),
		["Text!B58"] = (true, f => f.Ref("K1").Int(1).Op(0x0B).If(41).Ref("K2").Int(2).Op(0x0B).If(9).Str("a").Goto(12).Str("b").Goto(3).FuncVar(1, 3, ptgClass: FormulaBuilder.Reference).Goto(12).Str("c").Goto(3).FuncVar(1, 3)),
		["Text!B59"] = (true, f => f.Int(2).Choose(3).Str("a").Goto(21).Str("b").Goto(12).Str("c").Goto(3).FuncVar(100, 4)),
		["Text!B60"] = (true, f => f.Str("it's")),
		["Text!B61"] = (true, f => f.Ref("K1").Ref("L1").Op(0x03).Op(0x15).Op(0x15).Int(2).Op(0x05)),
		["Text!B62"] = (false, f => f.List(1, 0x0641)),
		["Data!F2"] = (false, f => f.List(1, 0x0641).List(1, 0x0641, 1, 1).Op(0x05)),
	};

	/// <summary>text.xlsx's formulas, read once through the <c>.xlsx</c> reader with <c>FormulaText</c>.</summary>
	private static readonly Lazy<SheetCells> TextXlsx = new(() => CorpusFiles.Read("excel/text.xlsx", out _, ExcelFormulas.FormulaText));

	/// <summary>The cells of <see cref="TextFormulas"/>, as theory data.</summary>
	public static IEnumerable<object[]> TextCells => TextFormulas.Keys.Select(k => new object[] { k });

	[Theory]
	[MemberData(nameof(TextCells))]
	public void RendersTextXlsxsFormulasFromExcelsTokens(string cell)
	{
		var (inXls, tokens) = TextFormulas[cell];
		var (sheet, column, row) = Split(cell);
		var expected = TextXlsx.Value[sheet][(row, column)].Text;
		Assert.StartsWith("=", expected);
		var place = FormulaPlace.Cell(System.Array.IndexOf(TestContext.Sheets, sheet), (int)row - 1, column);
		Assert.Equal(expected.Substring(1), TestContext.Render(tokens(new FormulaBuilder(FormulaLayout.Biff12)), place));
		if (inXls)
		{
			Assert.Equal(expected.Substring(1), TestContext.Render(tokens(new FormulaBuilder(FormulaLayout.Biff8)), place));
		}
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersErrorsXlsxsFieldValueFromExcelsTokens(bool biff12)
	{
		// errors.xlsx's E5, K1.Price as the file holds it: errors.xlsb and errors.xls hold _xlfn._FV called (the heavy check's dump).
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var expected = CorpusFiles.Read("excel/errors.xlsx", out _, ExcelFormulas.FormulaText)["Errors"][(5, 4)].Text;
		var formula = new FormulaBuilder(layout).Name(1).Ref("K1").Str("Price").Call(3);
		var decompiler = new FormulaDecompiler(new FormulaContext(layout, ["Errors"], [new("_xlfn._FV")], ExternSheets.None));
		Assert.Equal(expected, "=" + decompiler.Render(formula.Tokens, formula.Extra, FormulaPlace.Cell(0, 4, 4)));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersConstants(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		Assert.Equal("0", Render(layout, f => f.Int(0)));
		Assert.Equal("65535", Render(layout, f => f.Int(65535)));
		Assert.Equal("0", Render(layout, f => f.Num(-0.0)));
		Assert.Equal("-1.23456789012345E-06", Render(layout, f => f.Num(-1.23456789012345E-06)));
		Assert.Equal("TRUE", Render(layout, f => f.Bool(1)));
		Assert.Equal("FALSE", Render(layout, f => f.Bool(0)));
		Assert.Equal("\"\"", Render(layout, f => f.Str("")));
		Assert.Equal("\"\"\"\"", Render(layout, f => f.Str("\"")));
		Assert.Equal("\"caf\u00E9\"", Render(layout, f => f.Str("caf\u00E9")));
		Assert.Equal("\"caf\u00E9\"", Render(layout, f => f.Str("caf\u00E9", utf16: true)));
		Assert.Equal("\"\u20AC \"\" \uD83D\uDE00\"", Render(layout, f => f.Str("\u20AC \" \uD83D\uDE00")));
		foreach (var (code, text) in new[] { (0x00, "#NULL!"), (0x07, "#DIV/0!"), (0x0F, "#VALUE!"), (0x17, "#REF!"), (0x1D, "#NAME?"), (0x24, "#NUM!"), (0x2A, "#N/A"), (0x2B, "#GETTING_DATA") })
		{
			Assert.Equal(text, Render(layout, f => f.Err(code)));
		}
	}

	[Fact]
	public void WritesALoneSurrogateAsTheReplacementCharacter()
	{
		// As BIFF12's strings and an .xlsx's escaped one read.
		var tokens = new FormulaBuilder().Raw(0x17, 2, 0, 0x3D, 0xD8, 0x41, 0x00);
		Assert.Equal("\"\uFFFDA\"", TestContext.Render(tokens));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersOperatorsBetweenTheirOperands(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var symbols = new[] { "+", "-", "*", "/", "^", "&", "<", "<=", "=", ">=", ">", "<>" };
		for (var i = 0; i < symbols.Length; i++)
		{
			Assert.Equal("1" + symbols[i] + "2", Render(layout, f => f.Int(1).Int(2).Op(0x03 + i)));
		}

		Assert.Equal("A1:B2 B2:C3", Render(layout, f => f.Area("A1:B2").Area("B2:C3").Op(0x0F)));
		Assert.Equal("A1,C3", Render(layout, f => f.Ref("A1").Ref("C3").Op(0x10)));
		Assert.Equal("A1:C3", Render(layout, f => f.Ref("A1").Ref("C3").Op(0x11)));
		Assert.Equal("+-1%", Render(layout, f => f.Int(1).Op(0x14).Op(0x13).Op(0x12)));
		Assert.Equal("(1+2)*3", Render(layout, f => f.Int(1).Int(2).Op(0x03).Op(0x15).Int(3).Op(0x05)));
		Assert.Equal("1-(2-3)", Render(layout, f => f.Int(1).Int(2).Int(3).Op(0x04).Op(0x15).Op(0x04)));
		Assert.Equal("1-2-3", Render(layout, f => f.Int(1).Int(2).Op(0x04).Int(3).Op(0x04)));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersFunctionsAndTheirArguments(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		// PtgFunc of a fixed count, PtgFuncVar of its own, a function of no arguments, a missing argument, and PtgAttrSum.
		Assert.Equal("SQRT(4)", Render(layout, f => f.Int(4).Func(20)));
		Assert.Equal("ROUND(1,2)", Render(layout, f => f.Int(1).Int(2).Func(27)));
		Assert.Equal("MID(\"abc\",1,2)", Render(layout, f => f.Str("abc").Int(1).Int(2).Func(31)));
		Assert.Equal("NOW()", Render(layout, f => f.Func(74)));
		Assert.Equal("PI()*2", Render(layout, f => f.Func(19).Int(2).Op(0x05)));
		Assert.Equal("SUM(1,2,3)", Render(layout, f => f.Int(1).Int(2).Int(3).FuncVar(4, 3)));
		Assert.Equal("ROW()", Render(layout, f => f.FuncVar(8, 0)));
		Assert.Equal("IF(,1)", Render(layout, f => f.Op(0x16).Int(1).FuncVar(1, 2)));
		Assert.Equal("IF(1,,)", Render(layout, f => f.Int(1).Op(0x16).Op(0x16).FuncVar(1, 3)));
		Assert.Equal("SUM(A1:A3)", Render(layout, f => f.Area("A1:A3").Sum()));
		Assert.Equal("SUM(SUM(1),MAX(2,3))", Render(layout, f => f.Int(1).Sum().Int(2).Int(3).FuncVar(7, 2).FuncVar(4, 2)));

		// The control tokens write nothing: PtgAttrIf, Goto, Choose, Semi, Baxcel.
		Assert.Equal("NOW()", Render(layout, f => f.Semi().Baxcel().Func(74)));
		Assert.Equal("CHOOSE(1,2,3)", Render(layout, f => f.Int(1).Choose(2).Int(2).Goto(0).Int(3).Goto(0).FuncVar(100, 3)));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void CallsTheUserDefinedSlotsFirstOperand(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		// A name: a future function, kept with its prefix, or one the workbook doesn't define.
		Assert.Equal("_xlfn.XLOOKUP(1,A1:A2,B1:B2)", Render(layout, f => f.Name(2).Int(1).Area("A1:A2").Area("B1:B2").Call(4)));
		Assert.Equal("NOSUCHFUNC()", Render(layout, f => f.Name(9).Call(1)));

		// An add-in's function, through PtgNameX (POI's XLOOKUP).
		Assert.Equal("XLOOKUP(1)", Render(layout, f => f.NameX(9, 1).Int(1).Call(2)));
		Assert.Equal("EDATE(1,2)", Render(layout, f => f.NameX(9, 2).Int(1).Int(2).Call(3)));

		// A call's result called again: LAMBDA(...)(2).
		Assert.Equal("_xlfn.LAMBDA(_xlpm.x,_xlpm.x)(2)(3)", Render(layout, f => f.Name(6).Name(7).Name(7).Call(3).Int(2).Call(2).Int(3).Call(2)));
	}

	[Fact]
	public void WritesExcel2007sFunctionsInAnXlsWithoutTheirPrefix()
	{
		// Recommendation 29 [inferred until K2]: an .xls holds IFERROR as a name _xlfn.IFERROR, where the .xlsx writes IFERROR;
		// LibreOffice's filter marks the five so. A function newer than Ftab keeps it, in both formats; BIFF12 keeps any.
		Assert.Equal("IFERROR(1,2)", Render(FormulaLayout.Biff8, f => f.Name(11).Int(1).Int(2).Call(3)));
		Assert.Equal("SUMIFS(1)", Render(FormulaLayout.Biff8, f => f.Name(16).Int(1).Call(2)));
		Assert.Equal("_xlfn.STDEV.S(1)", Render(FormulaLayout.Biff8, f => f.Name(12).Int(1).Call(2)));
		Assert.Equal("_xlfn.IFERROR(1,2)", Render(FormulaLayout.Biff12, f => f.Name(11).Int(1).Int(2).Call(3)));
		Assert.Equal("IFERROR(1,2)", Render(FormulaLayout.Biff12, f => f.Int(1).Int(2).Func(480)));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersNamesWithTheirSheetWhenUsedElsewhere(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		Assert.Equal("Rate*2", Render(layout, f => f.Name(1).Int(2).Op(0x05)));

		// Local belongs to Data (sheet 1), Mine to Text (sheet 0) [inferred: Sheet!Name on another sheet].
		Assert.Equal("Data!Local", TestContext.Render(new FormulaBuilder(layout).Name(10), 1, 1, 0));
		Assert.Equal("Local", TestContext.Render(new FormulaBuilder(layout).Name(10), 1, 1, 1));
		Assert.Equal("Text!Mine", TestContext.Render(new FormulaBuilder(layout).Name(15), 1, 1, 1));
		Assert.Equal("Data!Local", TestContext.Render(new FormulaBuilder(layout).Name(10), FormulaPlace.Name(-1)));
		Assert.Equal("Local", TestContext.Render(new FormulaBuilder(layout).Name(10), FormulaPlace.Name(1)));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersReferencesInACell(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		Assert.Equal("A1", Render(layout, f => f.Ref("A1")));
		Assert.Equal("$IV$65536", Render(layout, f => f.Ref("$IV$65536")));
		Assert.Equal("$B$4:$G$15", Render(layout, f => f.Area("$B$4:$G$15")));
		Assert.Equal("#REF!", Render(layout, f => f.RefErr()));
		Assert.Equal("#REF!", Render(layout, f => f.RefErr(area: true)));
		Assert.Equal("#REF!+1", Render(layout, f => f.RefErr().Int(1).Op(0x03)));

		// A relative reference in a cell's formula is where it points, whatever the cell.
		Assert.Equal("C3", TestContext.Render(new FormulaBuilder(layout).Ref("C3"), 100, 100));
	}

	[Fact]
	public void RendersTheGridsWholeRowsAndColumns()
	{
		// As Excel's typed.xlsb and text.xlsb store them (K$1:K$1048576, $A1:$XFD1), and the .xls on its grid.
		Assert.Equal("K:K", Render(FormulaLayout.Biff12, f => f.Area("K$1:K$1048576")));
		Assert.Equal("1:1", Render(FormulaLayout.Biff12, f => f.Area("$A1:$XFD1")));
		Assert.Equal("$K:$L", Render(FormulaLayout.Biff12, f => f.Area("$K$1:$L$1048576")));
		Assert.Equal("$2:$3", Render(FormulaLayout.Biff12, f => f.Area("$A$2:$XFD$3")));
		Assert.Equal("1:1048576", Render(FormulaLayout.Biff12, f => f.Area("$A1:$XFD1048576")));
		Assert.Equal("K:K", Render(FormulaLayout.Biff8, f => f.Area("K$1:K$65536")));
		Assert.Equal("1:1", Render(FormulaLayout.Biff8, f => f.Area("$A1:$IV1")));
		Assert.Equal("Data!K:K", Render(FormulaLayout.Biff8, f => f.Area3d(0, "K$1:K$65536")));

		// Not whole: a grid's short of its end, or ends unlike in being relative.
		Assert.Equal("K1:K65536", Render(FormulaLayout.Biff12, f => f.Area("K1:K65536")));
		Assert.Equal("$A1:$IV1", Render(FormulaLayout.Biff12, f => f.Area("$A1:$IV1")));
		Assert.Equal("K$1:K1048576", Render(FormulaLayout.Biff12, f => f.Area("K$1:K1048576")));
		Assert.Equal("$A1:XFD1", Render(FormulaLayout.Biff12, f => f.Area("$A1:XFD1")));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersASharedFormulasOffsetsAtItsCell(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		// fill.xlsb's D1:D10 (A1+B1 shared): RefN of row 0 and columns -3 and -2, rendered at D1 and D5.
		Assert.Equal("A1+B1", TestContext.Render(new FormulaBuilder(layout).RefN(0, -3).RefN(0, -2).Op(0x03), 0, 3));
		Assert.Equal("A5+B5", TestContext.Render(new FormulaBuilder(layout).RefN(0, -3).RefN(0, -2).Op(0x03), 4, 3));

		// fill's C2:C10 ($A$1+A2): an absolute PtgRef beside the offset.
		Assert.Equal("$A$1+A7", TestContext.Render(new FormulaBuilder(layout).Ref("$A$1").RefN(0, -2).Op(0x03), 6, 2));

		// An absolute row or column of a PtgRefN is a place; offsets above and left of the grid wrap, as Excel wraps them.
		Assert.Equal("A$1", TestContext.Render(new FormulaBuilder(layout).RefN(0, -1, rowRelative: false), 9, 1));
		Assert.Equal("$C9", TestContext.Render(new FormulaBuilder(layout).RefN(-1, 2, columnRelative: false), 9, 1));
		var lastRow = layout == FormulaLayout.Biff12 ? "1048576" : "65536";
		var lastColumn = layout == FormulaLayout.Biff12 ? "XFD" : "IV";
		Assert.Equal(lastColumn + lastRow, TestContext.Render(new FormulaBuilder(layout).RefN(-1, -1), 0, 0));
		Assert.Equal("A1", TestContext.Render(new FormulaBuilder(layout).RefN(1, 1), layout == FormulaLayout.Biff12 ? 1048575 : 65535, layout == FormulaLayout.Biff12 ? 16383 : 255));

		// PtgAreaN: SUM(A$1:A1) moved, and whole columns.
		Assert.Equal("SUM(A$1:A5)", TestContext.Render(new FormulaBuilder(layout).Raw(0x2D).Raw(Biff(layout, 0, 0, 0x4000 | Col(layout, -7), 0xC000 | Col(layout, -7))).Sum(), 4, 7));
		Assert.Equal("SUM(K:K)", TestContext.Render(new FormulaBuilder(layout).Raw(0x2D).Raw(Biff(layout, 0, layout == FormulaLayout.Biff12 ? 1048575 : 65535, 0x4000 | Col(layout, 3), 0x4000 | Col(layout, 3))).Sum(), 4, 7));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersANamesRelativeReferencesFromA1(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		// As NameFormula renders one: a relative row or column wraps into the grid, so -1 is the last.
		var lastRow = layout == FormulaLayout.Biff12 ? 1048575 : 65535;
		var minusOne = layout == FormulaLayout.Biff12 ? 0xFFFFFFFFL : 0xFFFF;
		Assert.Equal("Data!B" + (lastRow + 1), Render(layout, f => f.Raw(0x3A).Raw(FormulaBuilder.UInt16(0)).Raw(Row(layout, minusOne)).Raw(FormulaBuilder.UInt16(0xC001)), FormulaPlace.Name(-1)));
		Assert.Equal("B2", Render(layout, f => f.Ref("B2"), FormulaPlace.Name(-1)));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersThreeDReferencesThroughTheExternSheets(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		Assert.Equal("Data!A1", Render(layout, f => f.Ref3d(0, "A1")));
		Assert.Equal("'Other Sheet'!$A$1:B2", Render(layout, f => f.Area3d(1, "$A$1:B2")));
		Assert.Equal("'Q1 Orders'!C3", Render(layout, f => f.Ref3d(2, "C3")));
		Assert.Equal("'Bob''s'!C3", Render(layout, f => f.Ref3d(3, "C3")));

		// A range of sheets: whole in quotes when either sheet needs them, as NameFormula quotes one.
		Assert.Equal("'Data:Other Sheet'!A1", Render(layout, f => f.Ref3d(5, "A1")));
		Assert.Equal("Text:Data!A1", Render(layout, f => f.Ref3d(6, "A1")));

		// A deleted sheet: #REF! alone, as Excel's .xlsx holds it (session K2's fidelity probe, Errors!D3 and D4, where COM shows
		// #REF!A1), and #REF! for its #REF! form; the others' #REF! forms after their sheets.
		Assert.Equal("#REF!", Render(layout, f => f.Ref3d(4, "A1")));
		Assert.Equal("#REF!", Render(layout, f => f.Area3d(4, "A1:B2")));
		Assert.Equal("#REF!*2", Render(layout, f => f.Ref3d(4, "A1").Int(2).Op(0x05)));
		Assert.Equal("#REF!", Render(layout, f => f.RefErr3d(4)));
		Assert.Equal("Data!#REF!", Render(layout, f => f.RefErr3d(0)));
		Assert.Equal("'Q1 Orders'!#REF!", Render(layout, f => f.RefErr3d(2, area: true)));
	}

	[Fact]
	public void RendersAnotherWorkbooksSheetsAndNamesFromAnXls()
	{
		// [inferred, recommendation 32] [n] counts the external books; BIFF12's other workbooks name no sheets here.
		Assert.Equal("[1]Sheet1!A1", Render(FormulaLayout.Biff8, f => f.Ref3d(7, "A1")));
		Assert.Equal("'[1]My Sheet'!A1", Render(FormulaLayout.Biff8, f => f.Ref3d(8, "A1")));
		Assert.Equal("'[1]Sheet1:My Sheet'!A1", Render(FormulaLayout.Biff8, f => f.Ref3d(13, "A1")));
		Assert.StartsWith("!its formula's PtgNameX at byte 0 names another workbook's name", Render(FormulaLayout.Biff8, f => f.NameX(7, 2)));
		Assert.StartsWith("!its formula's PtgRef3d at byte 0 names extern sheet 7, which is another workbook's, whose sheets the workbook part doesn't name", Render(FormulaLayout.Biff12, f => f.Ref3d(7, "A1")));
		Assert.StartsWith("!its formula's PtgNameX at byte 0 names another workbook's name", Render(FormulaLayout.Biff12, f => f.NameX(7, 1)));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersArrayConstantsFromTheExtraData(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		Assert.Equal("{1}", Render(layout, f => f.Array([1.0])));
		Assert.Equal("{1,2,3;4,5,6}", Render(layout, f => f.Array([1.0, 2.0, 3.0], [4.0, 5.0, 6.0])));
		Assert.Equal("{1;2;3}", Render(layout, f => f.Array([1.0], [2.0], [3.0])));
		Assert.Equal("{-1.5,\"a\"\"b\",TRUE,FALSE,#N/A,#DIV/0!}", Render(layout, f => f.Array([-1.5, "a\"b", true, false, new ArrayError(0x2A), new ArrayError(0x07)])));
		Assert.Equal("{\"\u20AC\"}", Render(layout, f => f.Array(["\u20AC"])));

		// Two arrays take their extra data in order, after a PtgMemArea's.
		Assert.Equal("SUM({1},{2;3})+(A1:A2 A2)", Render(layout, f => f.Array([1.0]).Array([2.0], [3.0]).FuncVar(4, 2).MemArea(layout == FormulaLayout.Biff12 ? 21 : 15, (1, 1, 0, 0)).Area("A1:A2").Ref("A2", FormulaBuilder.Reference).Op(0x0F).Op(0x15).Op(0x03)));
		Assert.Equal("{1}*(A1 A1)+{2}", Render(layout, f => f.Array([1.0]).MemArea(layout == FormulaLayout.Biff12 ? 15 : 11, (0, 0, 0, 0)).Ref("A1", FormulaBuilder.Reference).Ref("A1", FormulaBuilder.Reference).Op(0x0F).Op(0x15).Op(0x05).Array([2.0]).Op(0x03)));
	}

	[Fact]
	public void RendersAnXlssEmptyArrayValueAsNothing()
	{
		// Its 9 bytes, wherever it is.
		Assert.Equal("{1,}", Render(FormulaLayout.Biff8, f => f.Array([1.0, null])));
		Assert.Equal("{,1;2,}", Render(FormulaLayout.Biff8, f => f.Array([null, 1.0], [2.0, null])));
		Assert.Equal("{,1}+{2}", Render(FormulaLayout.Biff8, f => f.Array([null, 1.0]).Array([2.0]).Op(0x03)));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void DoublesOnlyTheQuoteCharacterNotAUnitWhoseLowByteIsOne(bool biff12)
	{
		// U+2022's UTF-16 bytes are 22 20: its low byte is a quote's, its unit isn't.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		Assert.Equal("\"\u2022\"\"\u0122\"", Render(layout, f => f.Str("\u2022\"\u0122", utf16: true)));
		Assert.Equal("{\"\u2022\"\"\"}", Render(layout, f => f.Array(["\u2022\""])));
	}

	[Fact]
	public void CountsAnXlssFunctionsArgumentsInSevenBits()
	{
		// BIFF8's PtgFuncVar: bit 7 of the count is fPrompt; BIFF12's count is the whole byte, up to 255 arguments.
		Assert.Equal("SUM(1,2)", Render(FormulaLayout.Biff8, f => f.Int(1).Int(2).FuncVar(4, 0x82)));
		Assert.Equal("!its formula's PtgFuncVar at byte 6 takes 130 operands, and its formula has 2 before it", Render(FormulaLayout.Biff12, f => f.Int(1).Int(2).FuncVar(4, 0x82)));
	}

	[Fact]
	public void SkipsBiff12sIfErrorMark()
	{
		// PtgAttrIfError [from memory: [MS-XLSB]'s, IFERROR's as PtgAttrIf is IF's]: a control token that writes nothing.
		Assert.Equal("IFERROR(1/0,2)", Render(FormulaLayout.Biff12, f => f.Int(1).Int(0).Op(0x06).Raw(0x19, 0x80, 7, 0).Int(2).Goto(3).Func(480)));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RefusesRelativeReferencesASharedFormulaDoesntWriteAsOffsets(bool biff12)
	{
		// Step 15a's review: whether a shared formula's PtgRef3d holds a place or an offset no file shows; Excel's relative
		// references there are PtgRefN and PtgAreaN, and its absolute ones places.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var shared = FormulaPlace.Shared(0, 4, 3);
		Assert.Equal("A5+B5", Render(layout, f => f.RefN(0, -3).RefN(0, -2).Op(0x03), shared));
		Assert.Equal("$A$1+Data!$B$2+'Other Sheet'!$A$1:$C$3+Data!#REF!", Render(layout, f => f.Ref("$A$1").Ref3d(0, "$B$2").Op(0x03).Area3d(1, "$A$1:$C$3").Op(0x03).RefErr3d(0).Op(0x03), shared));
		var refused = "has a relative row or column in a shared formula, where Excel's are PtgRefN and PtgAreaN; whether it holds a place or an offset isn't known, and it isn't rendered";
		Assert.Equal("!its formula's PtgRef at byte 0 " + refused, Render(layout, f => f.Ref("A$1"), shared));
		Assert.Equal("!its formula's PtgArea at byte 0 " + refused, Render(layout, f => f.Area("$A$1:$B2"), shared));
		Assert.Equal("!its formula's PtgRef3d at byte 0 " + refused, Render(layout, f => f.Ref3d(0, "A1"), shared));
		Assert.Equal("!its formula's PtgArea3d at byte 0 " + refused, Render(layout, f => f.Area3d(0, "$A1:$B$2"), shared));

		// The same tokens in a cell's own formula are places.
		Assert.Equal("Data!A1", Render(layout, f => f.Ref3d(0, "A1"), FormulaPlace.Cell(0, 4, 3)));
	}

	[Fact]
	public void RefusesANameWhoseSheetIsPastTheWorkbooks()
	{
		var decompiler = new FormulaDecompiler(new FormulaContext(FormulaLayout.Biff12, ["S"], [new("Local", 1)], ExternSheets.None));
		var formula = new FormulaBuilder().Name(1);
		Assert.Null(decompiler.Render(formula.Tokens, formula.Extra, FormulaPlace.Cell(0, 0, 0)));
		Assert.Equal("its formula's PtgName at byte 0 names name 1, whose sheet, 1, is past the workbook's 1", decompiler.Error);
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void SkipsTheMemoryTokensAndRendersTheirSubexpressions(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var size = layout == FormulaLayout.Biff12 ? 7 : 5;
		Assert.Equal("SUM(A1)", Render(layout, f => f.MemFunc(size).Ref("A1", FormulaBuilder.Reference).Sum()));
		Assert.Equal("SUM(A1)", Render(layout, f => f.Mem(0x07, size).Ref("A1", FormulaBuilder.Reference).Sum()));
		Assert.Equal("SUM(A1)", Render(layout, f => f.Mem(0x08, size).Ref("A1", FormulaBuilder.Reference).Sum()));
		Assert.Equal("SUM(A1,B1)", Render(layout, f => f.MemArea(2 * size + 1, (0, 0, 0, 0), (0, 0, 1, 1)).Ref("A1", FormulaBuilder.Reference).Ref("B1", FormulaBuilder.Reference).Op(0x10).Sum()));

		// POI's HSSF writes a PtgMemArea without its PtgExtraMem (poi/typed.xls's Numbers!B43): with no extra data left, it has none.
		Assert.Equal("B2:B3 C2:C3", Render(layout, f => f.Raw(0x26, 0, 0, 0, 0).Raw(FormulaBuilder.UInt16(2 * (biff12 ? 13 : 9) + 1)).Area("B2:B3").Area("C2:C3").Op(0x0F)));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void WritesSpacesWhereTheirKindsBelong(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		// Before an operand, an operator, a function's name and its parentheses, a parenthesis's; line breaks as LF.
		Assert.Equal("  1", Render(layout, f => f.Space(0, 2).Int(1)));
		Assert.Equal("\n\n1", Render(layout, f => f.Space(1, 2).Int(1)));
		Assert.Equal("1 + 2", Render(layout, f => f.Int(1).Space(0, 1).Int(2).Space(0, 1).Op(0x03)));
		Assert.Equal("1\n+2", Render(layout, f => f.Int(1).Int(2).Space(1, 1).Op(0x03)));
		Assert.Equal("- 1%", Render(layout, f => f.Space(0, 1).Int(1).Op(0x14).Op(0x13)));
		Assert.Equal("1 %", Render(layout, f => f.Int(1).Space(0, 1).Op(0x14)));
		Assert.Equal(" SUM (1 )", Render(layout, f => f.Int(1).Space(0, 1).Space(2, 1).Space(4, 1).FuncVar(4, 1)));
		Assert.Equal("\nSUM\n(1\n)", Render(layout, f => f.Int(1).Space(1, 1).Space(3, 1).Space(5, 1).Sum()));
		Assert.Equal("  ( 1 )", Render(layout, f => f.Space(0, 1).Int(1).Space(0, 1).Space(2, 1).Space(4, 1).Op(0x15)));
		Assert.Equal(" X(1 )", Render(layout, f => f.NameX(9, 1).Int(1).Space(0, 1).Space(4, 1).Call(2)).Replace("XLOOKUP", "X"));

		// Spaces before control tokens wait for the next token that writes text; spaces at the end follow the formula.
		Assert.Equal("IF(1,  2)", Render(layout, f => f.Int(1).If(0).Space(0, 2).Semi().Int(2).Goto(0).FuncVar(1, 2)));
		Assert.Equal("1  ", Render(layout, f => f.Int(1).Space(0, 2)));
		Assert.Equal("1", Render(layout, f => f.Int(1).Space(6, 3)));
		Assert.Equal(" 1", Render(layout, f => f.Space(0, 1, semi: true).Int(1)));
	}

	[Fact]
	public void KeepsNoStateBetweenFormulas()
	{
		// One decompiler renders formula after formula, a failure between them.
		var decompiler = new FormulaDecompiler(TestContext.Of(FormulaLayout.Biff12));
		var place = FormulaPlace.Cell(0, 0, 0);
		var first = new FormulaBuilder().Space(0, 1).Int(1).Int(2).Op(0x03);
		Assert.Equal(" 1+2", decompiler.Render(first.Tokens, first.Extra, place));
		Assert.Null(decompiler.Render(new FormulaBuilder().Op(0x03).Tokens, [], place));
		Assert.NotNull(decompiler.Error);
		var second = new FormulaBuilder().Array([7.0]).Str("x").Op(0x08);
		Assert.Equal("{7}&\"x\"", decompiler.Render(second.Tokens, second.Extra, place));
		Assert.Null(decompiler.Error);
		Assert.True(decompiler.TryRender(first.Tokens, first.Extra, place, out var text));
		Assert.Equal(" 1+2", System.Text.Encoding.UTF8.GetString(text.ToArray()));
	}

	/// <summary>Renders tokens of a layout at <c>Text!B2</c>.</summary>
	/// <param name="layout">The layout.</param>
	/// <param name="tokens">Writes the tokens.</param>
	/// <returns>The text, or the error after <c>!</c>.</returns>
	private static string Render(FormulaLayout layout, Func<FormulaBuilder, FormulaBuilder> tokens) => TestContext.Render(tokens(new FormulaBuilder(layout)));

	/// <summary>Renders tokens of a layout at a place.</summary>
	/// <param name="layout">The layout.</param>
	/// <param name="tokens">Writes the tokens.</param>
	/// <param name="place">The place.</param>
	/// <returns>The text, or the error after <c>!</c>.</returns>
	private static string Render(FormulaLayout layout, Func<FormulaBuilder, FormulaBuilder> tokens, FormulaPlace place) => TestContext.Render(tokens(new FormulaBuilder(layout)), place);

	/// <summary>A row field of a layout.</summary>
	/// <param name="layout">The layout.</param>
	/// <param name="row">The row.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Row(FormulaLayout layout, long row) => layout == FormulaLayout.Biff12 ? FormulaBuilder.UInt32(row) : FormulaBuilder.UInt16((int)row);

	/// <summary>A relative column offset's bits in a layout's column word.</summary>
	/// <param name="layout">The layout.</param>
	/// <param name="offset">The offset.</param>
	/// <returns>The bits.</returns>
	private static int Col(FormulaLayout layout, int offset) => offset & (layout == FormulaLayout.Biff12 ? 0x3FFF : 0xFF);

	/// <summary>A block's fields of a layout: two rows, two column words.</summary>
	/// <param name="layout">The layout.</param>
	/// <param name="firstRow">The first row field.</param>
	/// <param name="lastRow">The last row field.</param>
	/// <param name="firstWord">The first column word.</param>
	/// <param name="lastWord">The last column word.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Biff(FormulaLayout layout, long firstRow, long lastRow, int firstWord, int lastWord) =>
		[.. Row(layout, firstRow), .. Row(layout, lastRow), .. FormulaBuilder.UInt16(firstWord), .. FormulaBuilder.UInt16(lastWord)];

	/// <summary>Splits a cell's name: <c>Text!B2</c>.</summary>
	/// <param name="cell">The cell.</param>
	/// <returns>Its sheet, 0-based column and 1-based row.</returns>
	private static (string Sheet, int Column, long Row) Split(string cell)
	{
		var at = cell.IndexOf('!');
		var reference = cell.Substring(at + 1);
		Assert.True(CellReference.TryParse(System.Text.Encoding.ASCII.GetBytes(reference), out var column, out var row));

		return (cell.Substring(0, at), column, row);
	}
}
