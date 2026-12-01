using CsvHelper.Excel.Tests.Biff;

namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// What the decompiler takes from a workbook (<see cref="FormulaContext"/>), and that it renders one-token names as decision
/// 23's renderer (<see cref="NameFormula"/>) does, wherever that renderer gives a text, in both layouts, so that step 15b can
/// move names onto it.
/// </summary>
public class FormulaContextTests
{
	[Fact]
	public void QuotesSheetsAndRangesOfSheetsAsNameFormulaDoes()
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
		// FormulaSheets, the one rule the follow-up can point NameFormula at.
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
		// PtgRange (the heavy check's dump), so that Excel's file is no sample of a range's quotes; NameFormula's rule stands.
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
	public void RendersOneTokenNamesAsNameFormulaDoes(bool biff12)
	{
		// Random 3-D references (every extern sheet, rows and columns at and past the grid, relative or not), their #REF!
		// forms, and constants: wherever NameFormula has a text, the decompiler's is the same.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var externs = TestContext.Externs(layout);
		var decompiler = new FormulaDecompiler(new FormulaContext(layout, TestContext.Sheets, [], externs));
		var random = new Random(biff12 ? 15012 : 15008);
		var compared = 0;
		for (var i = 0; i < 20000; i++)
		{
			var formula = new FormulaBuilder(layout);
			var ixti = random.Next(externs.Sheets.Count);
			var rowRelative = random.Next(2) == 0;
			var columnRelative = random.Next(2) == 0;
			var lastRow = biff12 ? 1048575 : 65535;
			var lastColumn = biff12 ? 16383 : 255;
			long Row() => random.Next(4) switch
			{
				0 => 0,
				1 => lastRow,
				2 => biff12 ? 0xFFFFFFFFL : 0xFFFF,
				_ => random.Next(lastRow + 1),
			};

			int Word(bool row, bool column) => (random.Next(4) switch
			{
				0 => 0,
				1 => lastColumn,
				2 => random.Next(0x4000),
				_ => random.Next(lastColumn + 1),
			}) | (column ? 0x4000 : 0) | (row ? 0x8000 : 0);
			switch (random.Next(6))
			{
				case 0:
					formula.Raw((byte)(0x3A + (0x20 * random.Next(3)))).Raw(FormulaBuilder.UInt16(ixti)).Raw(RowBytes(layout, Row())).Raw(FormulaBuilder.UInt16(Word(rowRelative, columnRelative)));

					break;
				case 1:
				case 2:
					var first = random.Next(2) == 0;
					formula.Raw((byte)(0x3B + (0x20 * random.Next(3)))).Raw(FormulaBuilder.UInt16(ixti)).Raw(RowBytes(layout, first ? 0 : Row())).Raw(RowBytes(layout, random.Next(2) == 0 ? lastRow : Row()))
						.Raw(FormulaBuilder.UInt16(random.Next(2) == 0 ? (columnRelative ? 0x4000 : 0) | (rowRelative ? 0x8000 : 0) : Word(rowRelative, columnRelative)))
						.Raw(FormulaBuilder.UInt16(random.Next(2) == 0 ? lastColumn | (columnRelative ? 0x4000 : 0) | (rowRelative ? 0x8000 : 0) : Word(rowRelative, columnRelative)));

					break;
				case 3:
					formula.RefErr3d(ixti, area: random.Next(2) == 0);

					break;
				case 4:
					formula.Num(random.Next(2) == 0 ? random.Next(-100000, 100000) / 7.0 : random.NextDouble() * Math.Pow(10, random.Next(-30, 30)));

					break;
				default:
					switch (random.Next(4))
					{
						case 0:
							formula.Int(random.Next(65536));

							break;
						case 1:
							formula.Bool(random.Next(2));

							break;
						case 2:
							formula.Err(new byte[] { 0x00, 0x07, 0x0F, 0x17, 0x1D, 0x24, 0x2A, 0x2B }[random.Next(8)]);

							break;
						default:
							formula.Str(new string((char)random.Next(0x20, 0x7F), random.Next(0, 5)) + "\"x");

							break;
					}

					break;
			}

			var tokens = formula.Tokens;
			var expected = biff12 ? NameFormula.TryRender(tokens, externs, TestContext.Sheets) : NameFormula.TryRenderBiff8(tokens, externs, TestContext.Sheets);
			if (expected is null)
			{
				continue;
			}

			compared++;
			Assert.Equal(expected, decompiler.Render(tokens, [], FormulaPlace.Name(-1)));
		}

		Assert.True(compared > 10000, compared.ToString());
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

	/// <summary>A row field of a layout.</summary>
	/// <param name="layout">The layout.</param>
	/// <param name="row">The row.</param>
	/// <returns>The bytes.</returns>
	private static byte[] RowBytes(FormulaLayout layout, long row) => layout == FormulaLayout.Biff12 ? FormulaBuilder.UInt32(row) : FormulaBuilder.UInt16((int)row);
}
