using CsvHelper.Excel.Tests.Biff;

namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// What the decompiler takes from a workbook (<see cref="FormulaContext"/>): sheets and ranges of sheets by one rule, names
/// and their scopes, a name of the workbook's own through its own book (step 15b), the add-ins' names and the tables. Step
/// 15a's differential against decision 23's renderer of one-token names went with that renderer at step 15b, which moved
/// names onto the decompiler; its cases stand in <c>NameFormulaTests</c> and <c>NameFormula8Tests</c>.
/// </summary>
public class FormulaContextTests
{
	[Fact]
	public void QuotesSheetsAndRangesOfSheets()
	{
		var context = TestContext.Of(FormulaLayout.Biff12);
		Assert.Equal("Text", Text(context, 6, out _).Split(':')[0]);
		Assert.Equal("Data", Text(context, 0, out var state));
		Assert.Equal(FormulaContext.ExternState.Sheets, state);
		Assert.Equal("'Other Sheet'", Text(context, 1, out _));
		Assert.Equal("'Bob''s'", Text(context, 3, out _));
		Assert.Equal("'Data:Other Sheet'", Text(context, 5, out _));
		Assert.Equal("Text:Data", Text(context, 6, out _));
		Assert.Equal("", Text(context, 4, out state));
		Assert.Equal(FormulaContext.ExternState.Deleted, state);
		Assert.Equal("", Text(context, 9, out state));
		Assert.Equal(FormulaContext.ExternState.Invalid, state);
	}

	[Fact]
	public void WritesSheetsAndRangesOfSheetsByOneRule()
	{
		// FormulaSheets, the one rule for cells' formulas and names' alike.
		Assert.Equal("Data", FormulaSheets.Text("Data", "Data"));
		Assert.Equal("'Q1 Orders'", FormulaSheets.Text("Q1 Orders", "Q1 Orders"));
		Assert.Equal("Text:Data", FormulaSheets.Text("Text", "Data"));
		Assert.Equal("'Data:Other Sheet'", FormulaSheets.Text("Data", "Other Sheet"));
		Assert.Equal("'Bob''s:Data'", FormulaSheets.Text("Bob's", "Data"));
		Assert.Equal("[1]Sheet1", FormulaSheets.Text("Sheet1", "Sheet1", "[1]"));
		Assert.Equal("'[2]My Sheet:Sheet1'", FormulaSheets.Text("My Sheet", "Sheet1", "[2]"));
	}

	[Fact]
	public void QuotesARangeOfSheetsWithQuotesInEitherName()
	{
		// text.xlsx's B35, SUM(Data:'Other Sheet'!A1), is no range of sheets: it is a name, Data, and a 3-D reference, joined by
		// PtgRange (the heavy check's dump), so that Excel's file is no sample of a range's quotes; probe A's ranges show the rule.
		var context = new FormulaContext(FormulaLayout.Biff12, ["it's", "Plain", "Q1 x"], [], new([new(ExternBookKind.Self)], [new(0, 0, 1), new(0, 1, 2), new(0, 1, 1)]));
		Assert.Equal("'it''s:Plain'", Text(context, 0, out _));
		Assert.Equal("'Plain:Q1 x'", Text(context, 1, out _));
		Assert.Equal("Plain", Text(context, 2, out _));
	}

	[Fact]
	public void TakesAnXlssExcel2007FunctionsWithoutTheirPrefix()
	{
		// And the field value function's _xlfn._FV is _FV in both, as Excel's errors.xlsx writes what errors.xlsb and .xls hold.
		string[] names = ["_xlfn.IFERROR", "_xlfn.COUNTIFS", "_xlfn.CUBEVALUE", "_xlfn.STDEV.S", "_xlfn._xlws.FILTER", "_xlfn.", "IFERROR", "_XLFN.IFERROR", "_xlfn._FV", "_xlfn._FVX"];
		var biff8 = new FormulaContext(FormulaLayout.Biff8, ["S"], [.. names.Select(n => new FormulaName(n))], ExternSheets.None);
		var biff12 = new FormulaContext(FormulaLayout.Biff12, ["S"], [.. names.Select(n => new FormulaName(n))], ExternSheets.None);
		string[] expected8 = ["IFERROR", "COUNTIFS", "CUBEVALUE", "_xlfn.STDEV.S", "_xlfn._xlws.FILTER", "_xlfn.", "IFERROR", "_XLFN.IFERROR", "_FV", "_xlfn._FVX"];
		string[] expected12 = [.. names.Take(8), "_FV", "_xlfn._FVX"];
		for (var i = 0; i < names.Length; i++)
		{
			Assert.Equal(expected8[i], System.Text.Encoding.UTF8.GetString(biff8.Name(i).ToArray()));
			Assert.Equal(expected12[i], System.Text.Encoding.UTF8.GetString(biff12.Name(i).ToArray()));
		}
	}

	[Fact]
	public void KeepsANamesScopeAndAnAddInsNames()
	{
		var context = TestContext.Of(FormulaLayout.Biff8);
		Assert.Equal(1, context.NameScope(9));
		Assert.Equal(-1, context.NameScope(0));
		Assert.True(context.TryGetExternName(9, 2, out var text, out _));
		Assert.Equal("EDATE", System.Text.Encoding.UTF8.GetString(text.ToArray()));
		Assert.Equal(5, context.SheetCount);
		Assert.Equal(23, context.NameCount);
		Assert.Equal(14, context.ExternCount);
		Assert.Null(context.FindTable(2));
		Assert.Equal("Orders", System.Text.Encoding.UTF8.GetString(context.FindTable(1)!.Name));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersANameThroughTheWorkbooksOwnBookWithItsSheet(bool biff12)
	{
		// Session K1's probe A: Excel writes a reference to another sheet's own name as a PtgNameX through the workbook's own
		// book (extern sheet 0 here, the book Self), whose index is the name's among the workbook's, in both formats, and its
		// .xlsx holds Sheet! and the name. Its text is the name's: a built-in's with _xlnm.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		FormulaName[] names = [new("Rate"), new("Local", 1), new("_xlnm.Print_Area", 3), new("Far", 9)];
		var context = new FormulaContext(layout, TestContext.Sheets, names, TestContext.Externs(layout));
		Assert.True(context.TryGetExternName(0, 2, out var text, out _));
		Assert.Equal("Data!Local", System.Text.Encoding.UTF8.GetString(text.ToArray()));
		Assert.True(context.TryGetExternName(5, 3, out text, out _));
		Assert.Equal("'Q1 Orders'!_xlnm.Print_Area", System.Text.Encoding.UTF8.GetString(text.ToArray()));
		Assert.Equal("ROWS('Q1 Orders'!_xlnm.Print_Area)", new FormulaDecompiler(context).Render(new FormulaBuilder(layout).NameX(0, 3).Func(76).Tokens, [], FormulaPlace.Cell(1, 0, 6)));

		// A name of the workbook through its own book: [0]! and the name, as Excel's .xlsx of POI's 56737.xls holds it.
		Assert.True(context.TryGetExternName(0, 1, out text, out _));
		Assert.Equal("[0]!Rate", System.Text.Encoding.UTF8.GetString(text.ToArray()));
		Assert.Equal("[0]!Rate", new FormulaDecompiler(context).Render(new FormulaBuilder(layout).NameX(0, 1).Tokens, [], FormulaPlace.Cell(1, 0, 6)));

		// A sheet past the workbook's; an index past the names.
		Assert.False(context.TryGetExternName(0, 4, out _, out var problem));
		Assert.Equal("names name 4 through extern sheet 0, whose sheet, 9, is past the workbook's 5", problem);
		Assert.False(context.TryGetExternName(0, 5, out _, out problem));
		Assert.Equal("names name 5 of the workbook through extern sheet 0, past the workbook's 4", problem);
		Assert.False(context.TryGetExternName(0, 0, out _, out problem));
		Assert.Equal("names name 0 of the workbook through extern sheet 0, past the workbook's 4", problem);

		// The workbook as a link to itself (BrtSupSame, extern sheet 12) names none.
		Assert.False(context.TryGetExternName(12, 1, out _, out problem));
		Assert.Equal("names a name through the workbook's link to itself, which isn't rendered", problem);
	}

	/// <summary>
	/// The texts made of the workbook's names count toward the limit: extern sheets of the same sheets share one, so that many
	/// of a long name take little; different ones, and names through the workbook's own book, are counted as they are made.
	/// </summary>
	/// <param name="biff12">Whether the layout is BIFF12.</param>
	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void HoldsTheTextsMadeOfNamesWithinTheLimit(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var sheet = new string('s', 1000);
		FormulaName[] names = [.. Enumerable.Range(0, 20).Select(i => new FormulaName("n" + i, 0))];
		var same = new ExternSheets([new(ExternBookKind.Self)], [.. Enumerable.Repeat(new ExternSheet(0, 0, 0), 100_000)]);
		var context = new FormulaContext(layout, [sheet], names, same, null, "the test", 8 * 1024);
		Assert.Equal(sheet, Text(context, 99_999, out _));

		// One text for the extern sheets, and then one a name, made once however often it is asked for.
		var made = 0;
		var e = Assert.Throws<InvalidDataException>(() =>
		{
			for (; made < names.Length; made++)
			{
				Assert.True(context.TryGetExternName(0, (uint)made + 1, out var text, out _));
				Assert.Equal(sheet + "!n" + made, System.Text.Encoding.UTF8.GetString(text.ToArray()));
				Assert.True(context.TryGetExternName(0, 1, out _, out _));
			}
		});
		Assert.Equal(7, made);
		Assert.Equal("The sheets' names in the formulas and defined names of the test take more than ExcelReaderOptions.MaxPartSize (8192 bytes).", e.Message);

		var different = new ExternSheets([new(ExternBookKind.Self)], [.. Enumerable.Range(0, 10).Select(i => new ExternSheet(0, 0, i))]);
		Assert.Throws<InvalidDataException>(() => new FormulaContext(layout, [.. Enumerable.Range(0, 10).Select(i => sheet + i)], [], different, null, "the test", 8 * 1024));
	}

	/// <summary>An extern sheet's text, as UTF-8 decoded.</summary>
	/// <param name="context">The context.</param>
	/// <param name="ixti">The extern sheet.</param>
	/// <param name="state">What it names.</param>
	/// <returns>The text.</returns>
	private static string Text(FormulaContext context, int ixti, out FormulaContext.ExternState state)
	{
		state = context.Extern(ixti, out var text, out _);

		return System.Text.Encoding.UTF8.GetString(text.ToArray());
	}
}
