using System.Diagnostics;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Security;

namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// The decompiler's bounds at the token (Phase 10's recommendation 26) and its refusals (decision 22): each a failure naming
/// the token and its offset, never another exception; the text's cap of 64 KB; formulas nested 16,384 bytes deep without
/// recursion, in linear time; nothing allocated for each formula. They run alone (<see cref="TimedCollection"/>), since two
/// measure time and allocation.
/// </summary>
[Collection(TimedCollection.Name)]
public class FormulaBoundsTests
{
	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RefusesTokensItCantRenderNamingEach(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var grid = biff12 ? "1048576" : "65536";
		var cases = new (Func<FormulaBuilder, FormulaBuilder> Tokens, string Error)[]
		{
			(f => f, "its formula has no tokens"),
			(f => f.Op(0x03), "its formula's PtgAdd at byte 0 takes 2 operands, and its formula has 0 before it"),
			(f => f.Int(1).Op(0x15).Op(0x15).Op(0x03), "its formula's PtgAdd at byte 5 takes 2 operands, and its formula has 1 before it"),
			(f => f.Int(1).Int(2), "its formula's tokens leave 2 values, not one"),
			(f => f.Semi(), "its formula's tokens give no value"),
			(f => f.Op(0x16), "its formula's tokens give no value"),
			(f => f.Space(0, 1).Op(0x16), "its formula's tokens give no value"),
			// Alone, its anchor read (a cell's reader takes it to its group, so only a name's or a group's formula brings it here),
			// and BIFF12's anchor past the grid or without its PtgExtraCol, each said why (step 18x's finding 2, step 21). BIFF8's
			// anchor isn't checked here: its reader refuses a group that no record gave.
			(f => f.Exp(0, 0), "its formula's PtgExp at byte 0 is alone, and has no text of its own: a cell of a group holds it as its whole formula, for its group's formula, and nothing else does"),
			(f => f.Exp(0, 0, table: true), "its formula's PtgTbl at byte 0 is alone, and has no text of its own: a cell of a group holds it as its whole formula, for its group's formula, and nothing else does"),
			(f => biff12 ? f.Raw([0x01, .. FormulaBuilder.UInt32(1048576)]).RawExtra(FormulaBuilder.UInt32(0)) : f.Exp(65535, 255), biff12 ? "its formula's PtgExp at byte 0 points at its group's anchor at row 1048577, past the grid's 1048576" : "its formula's PtgExp at byte 0 is alone, and has no text of its own: a cell of a group holds it as its whole formula, for its group's formula, and nothing else does"),
			(f => biff12 ? f.Raw([0x01, .. FormulaBuilder.UInt32(0)]).RawExtra(FormulaBuilder.UInt32(16384)) : f.Exp(0, 256), biff12 ? "its formula's PtgExp at byte 0 points at its group's anchor at column 16385, past the grid's 16384" : "its formula's PtgExp at byte 0 is alone, and has no text of its own: a cell of a group holds it as its whole formula, for its group's formula, and nothing else does"),
			(f => biff12 ? f.Raw([0x02, .. FormulaBuilder.UInt32(0)]).RawExtra(1, 0) : f.Exp(0, 0, table: true), biff12 ? "its formula's PtgTbl at byte 0 needs its PtgExtraCol's 4 bytes, and its formula's extra data has 2 left" : "its formula's PtgTbl at byte 0 is alone, and has no text of its own: a cell of a group holds it as its whole formula, for its group's formula, and nothing else does"),
			(f => biff12 ? f.Exp(1048575, 16383) : f.Exp(65535, 0), "its formula's PtgExp at byte 0 is alone, and has no text of its own: a cell of a group holds it as its whole formula, for its group's formula, and nothing else does"),
			(f => f.Int(1).Exp(0, 0, table: true), "its formula's PtgTbl at byte 3 isn't alone: a cell of a group holds it as its whole formula, for its group's formula, and nothing else does"),
			(f => f.Exp(0, 0).Int(1).Op(0x03), "its formula's PtgExp at byte 0 isn't alone: a cell of a group holds it as its whole formula, for its group's formula, and nothing else does"),
			(f => f.Raw(0x00), "its formula's token 0x00 at byte 0 is no token of " + (biff12 ? "[MS-XLSB]'s" : "[MS-XLS]'s")),
			(f => f.Raw(0x1A), "its formula's token 0x1A at byte 0 is no token of " + (biff12 ? "[MS-XLSB]'s" : "[MS-XLS]'s")),
			(f => f.Raw(0x2E, 0, 0), "its formula's token 0x2E at byte 0 is no token of " + (biff12 ? "[MS-XLSB]'s" : "[MS-XLS]'s")),
			(f => f.Raw(0x80), "its formula's token 0x80 at byte 0 is no token of " + (biff12 ? "[MS-XLSB]'s" : "[MS-XLS]'s")),
			// PtgAttrIfError (0x80) is BIFF12's alone [from memory]; an attribute of type 0 is no one's.
			(f => biff12 ? f.Raw(0x19, 0x80, 0, 0) : f.Int(1).Raw(0x19, 0x80, 0, 0), biff12 ? "its formula's tokens give no value" : "its formula's PtgAttrIfError at byte 3 is of type 0x80, which isn't one of [MS-XLS]'s"),
			(f => f.Raw(0x19, 0x00, 0, 0), "its formula's PtgAttr at byte 0 is of type 0x00, which isn't one of " + (biff12 ? "[MS-XLSB]'s" : "[MS-XLS]'s")),
			(f => f.Int(1).Space(7, 1), "its formula's PtgAttrSpace at byte 3 is of kind 7, which isn't one of " + (biff12 ? "[MS-XLSB]'s" : "[MS-XLS]'s")),
			(f => f.Int(1).Func(4), "its formula's PtgFunc at byte 3 calls SUM, whose number of arguments varies, so that only a PtgFuncVar can count them"),
			(f => f.Int(1).Func(255), "its formula's PtgFunc at byte 3 calls function 255, which isn't in Excel's function table"),
			(f => f.Int(1).Func(485), "its formula's PtgFunc at byte 3 calls function 485, which isn't in Excel's function table"),
			(f => f.Int(1).FuncVar(202, 1), "its formula's PtgFuncVar at byte 3 calls function 202, which isn't in Excel's function table"),
			(f => f.Int(1).FuncVar(31, 1, cetab: true), "its formula's PtgFuncVar at byte 3 calls macro command 31 (Cetab), which only a macro sheet holds"),
			(f => f.Call(0), "its formula's PtgFuncVar at byte 0 calls the user-defined slot without naming its function"),
			(f => f.Int(1).FuncVar(4, 2), "its formula's PtgFuncVar at byte 3 takes 2 operands, and its formula has 1 before it"),
			(f => f.MemFunc(10).Int(1), "its formula's PtgMemFunc at byte 0 has a subexpression of 10 bytes, and its formula has 3 after it"),
			(f => f.Mem(0x07, 4).Int(1), "its formula's PtgMemErr at byte 0 has a subexpression of 4 bytes, and its formula has 3 after it"),
			(f => f.Mem(0x08, 4).Int(1), "its formula's PtgMemNoMem at byte 0 has a subexpression of 4 bytes, and its formula has 3 after it"),
			(f => f.Raw(0x26, 0, 0, 0, 0, 0, 0).Int(1).RawExtra(1), "its formula's PtgMemArea at byte 0 needs its PtgExtraMem's count, and its formula's extra data has 1 bytes left"),
			(f => f.Raw(0x26, 0, 0, 0, 0, 0, 0).Int(1).RawExtra(biff12 ? [2, 0, 0, 0] : [2, 0]), $"its formula's PtgMemArea at byte 0 has a PtgExtraMem of 2 blocks, {(biff12 ? 36 : 18)} bytes, and its formula's extra data has {(biff12 ? 4 : 2)} left"),
			(f => f.Raw(0x60).Raw(new byte[biff12 ? 14 : 7]), $"its formula's PtgArray at byte 0 needs its PtgExtraArray's {(biff12 ? 8 : 3)} bytes of counts, and its formula's extra data has 0 left"),
			(f => f.Raw(0x60).Raw(new byte[biff12 ? 14 : 7]).RawExtra(biff12 ? [0, 1, 0, 0, 255, 255, 0, 0] : [255, 255, 0]), $"its formula's PtgArray at byte 0 has {(biff12 ? 256 : 256)} rows by {(biff12 ? 65535 : 256)} columns of values, and its formula's extra data has 0 bytes for them"),
			(f => f.Raw(0x60).Raw(new byte[biff12 ? 14 : 7]).RawExtra(biff12 ? [0, 0, 0, 0, 1, 0, 0, 0] : [0, 0, 0]), biff12 ? "its formula's PtgArray at byte 0 has 0 rows by 1 columns of values, and its formula's extra data has 0 bytes for them" : "its formula's PtgArray at byte 0 has 1 rows by 1 columns of values, and its formula's extra data has 0 bytes for them"),
			(f => f.Raw(0x60).Raw(new byte[biff12 ? 14 : 7]).RawExtra([.. (biff12 ? new byte[] { 1, 0, 0, 0, 1, 0, 0, 0 } : [0, 0, 0]), 0x08, 0, 0, 0, 0, 0, 0, 0, 0]), "its formula's PtgArray at byte 0 has a value of type 0x08, which is no value's"),
			(f => f.Raw(0x60).Raw(new byte[biff12 ? 14 : 7]).RawExtra([.. (biff12 ? new byte[] { 1, 0, 0, 0, 1, 0, 0, 0 } : [0, 0, 0]), (byte)(biff12 ? 0x01 : 0x02), 9, 0, 0, 0]), $"its formula's PtgArray at byte 0 has a value of {(biff12 ? 21 : 13)} bytes, and its formula's extra data has 5 left"),
			// An array constant's value names its PtgArray and its offset, as every token's failure does (step 18x's finding 3,
			// step 21).
			(f => f.Array([double.NaN]), "its formula's PtgArray at byte 0 has a NaN or an infinity, which no formula holds"),
			(f => f.Array([new ArrayError(0x01)]), "its formula's PtgArray at byte 0 has error 0x01, which isn't one of Excel's"),
			(f => f.Raw(0x60).Raw(new byte[biff12 ? 14 : 7]).RawExtra([.. (biff12 ? new byte[] { 1, 0, 0, 0, 1, 0, 0, 0 } : [0, 0, 0]), (byte)(biff12 ? 0x02 : 0x04), 2, 0, 0, 0, 0, 0, 0, 0]), "its formula's PtgArray at byte 0 has a boolean of 2, not 0 or 1"),
			(f => f.Int(1).Array([1.0, double.PositiveInfinity]).Op(0x03), "its formula's PtgArray at byte 3 has a NaN or an infinity, which no formula holds"),
			(f => f.Bool(2), "its formula's PtgBool at byte 0 is 2, not 0 or 1"),
			(f => f.Err(0x01), "its formula's PtgErr at byte 0 is error 0x01, which isn't one of Excel's"),
			(f => f.Num(double.NaN), "its formula's PtgNum at byte 0 is a NaN or an infinity, which no formula holds"),
			(f => f.Num(double.NegativeInfinity), "its formula's PtgNum at byte 0 is a NaN or an infinity, which no formula holds"),
			(f => f.Name(0), "its formula's PtgName at byte 0 names name 0, past the workbook's 23"),
			(f => f.Name(24), "its formula's PtgName at byte 0 names name 24, past the workbook's 23"),
			(f => f.Ref3d(14, "A1"), "its formula's PtgRef3d at byte 0 names extern sheet 14, past the workbook's 14"),
			(f => f.RefErr3d(60000), "its formula's PtgRefErr3d at byte 0 names extern sheet 60000, past the workbook's 14"),
			(f => f.Ref3d(9, "A1"), "its formula's PtgRef3d at byte 0 names extern sheet 9, which is the add-ins', which have no sheets"),
			(f => f.Area3d(10, "A1:B2"), "its formula's PtgArea3d at byte 0 names extern sheet 10, which names a range of sheets whose last is before its first"),
			(f => f.Ref3d(11, "A1"), "its formula's PtgRef3d at byte 0 names extern sheet 11, which is of book 9, past the workbook's 4"),
			(f => f.RefErr3d(12), "its formula's PtgRefErr3d at byte 0 names extern sheet 12, which is the workbook's link to itself, which isn't rendered"),
			(f => f.NameX(9, 3), "its formula's PtgNameX at byte 0 names name 3 of extern sheet 9's book, which has 2"),
			(f => f.NameX(9, 0), "its formula's PtgNameX at byte 0 names name 0 of extern sheet 9's book, which has 2"),
			(f => f.NameX(0, 1), "its formula's PtgNameX at byte 0 names name 1, the workbook's, through extern sheet 0, the workbook's own book, a form no file shows, and isn't rendered"),
			(f => f.NameX(0, 24), "its formula's PtgNameX at byte 0 names name 24 of the workbook through extern sheet 0, past the workbook's 23"),
			(f => f.NameX(12, 1), "its formula's PtgNameX at byte 0 names a name through the workbook's link to itself, which isn't rendered"),
			(f => f.NameX(14, 1), "its formula's PtgNameX at byte 0 names extern sheet 14, past the workbook's 14"),
			(f => f.NameX(7, 1), "its formula's PtgNameX at byte 0 names another workbook's name, whose form in an .xlsx no sample shows (its sheet's scope, a DDE or OLE link's item), and isn't rendered"),
			(f => f.MemArea(biff12 ? 15 : 11, (0, 0, 0, 0)).Ref("A1", FormulaBuilder.Reference).Ref("A1", FormulaBuilder.Reference).Op(0x0F).Array([1.0]).Op(0x03).RawExtra(0), $"its formula's extra data, {(biff12 ? 38 : 23)} bytes, isn't the {(biff12 ? 37 : 22)} its tokens take: a PtgMemArea without its PtgExtraMem, before an array constant, isn't read"),
			(f => f.RefWord(biff12 ? 1048576 : 0, biff12 ? 0 : 256), biff12 ? $"its formula's PtgRef at byte 0 points at row 1048577, past the grid's {grid}" : "its formula's PtgRef at byte 0 points at column 257, past the grid's 256"),
		};

		foreach (var (tokens, error) in cases)
		{
			var formula = tokens(new FormulaBuilder(layout));
			var decompiler = new FormulaDecompiler(TestContext.Of(layout));
			Assert.False(decompiler.TryRender(formula.Tokens, formula.Extra, FormulaPlace.Cell(0, 1, 1), out var text));
			Assert.Equal(error, decompiler.Error);
			Assert.True(text.IsEmpty);
		}
	}

	[Theory]
	[InlineData(0xFFFFFFFFL, 0xFFFFFFFFL, 0)]
	[InlineData(0xFFFFFFFFL, 0x80000001L, 0)]
	[InlineData(0x80000000L, 0x80000000L, 0)]
	[InlineData(0x00010000L, 0x00010000L, 30)]
	[InlineData(2L, 0x80000000L, 30)]
	[InlineData(1L, 5L, 9)]
	[InlineData(3L, 1L, 5)]
	public void RefusesArrayCountsPastWhatTheExtraDataHolds(long rows, long columns, int values)
	{
		// Step 15a's review: rows times columns wrapped past a long, the bound passed, and the second pass read past the extra
		// data. BIFF12's counts are 32 bits; BIFF8's (at most 65,536 by 256) can't overflow. Each value takes 2 bytes or more.
		var formula = new FormulaBuilder().Raw([0x60, .. new byte[14]]).RawExtra([.. FormulaBuilder.UInt32(rows), .. FormulaBuilder.UInt32(columns), .. new byte[values]]);
		var decompiler = new FormulaDecompiler(TestContext.Of(FormulaLayout.Biff12));
		Assert.False(decompiler.TryRender(formula.Tokens, formula.Extra, FormulaPlace.Cell(0, 0, 0), out _));
		Assert.Equal($"its formula's PtgArray at byte 0 has {rows} rows by {columns} columns of values, and its formula's extra data has {values} bytes for them", decompiler.Error);
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RefusesEveryTokenCutShort(bool biff12)
	{
		// Each token whole, then cut at every length: a failure naming it, from what its formula has left.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var tokens = new Func<FormulaBuilder, FormulaBuilder>[]
		{
			f => f.Str("abc"), f => f.Str("\u20AC"), f => f.Int(1), f => f.Num(1), f => f.Bool(1), f => f.Err(7), f => f.Ref("A1"), f => f.Area("A1:B2"),
			f => f.RefN(1, 1), f => f.AreaN(0, 0, 1, 1), f => f.Ref3d(0, "A1"), f => f.Area3d(0, "A1:B2"), f => f.RefErr(), f => f.RefErr(area: true),
			f => f.RefErr3d(0), f => f.RefErr3d(0, area: true), f => f.Name(1), f => f.NameX(9, 1), f => f.Func(74), f => f.FuncVar(74, 0), f => f.Choose(2).Func(74),
			f => f.Space(0, 1).Int(1), f => f.Sum(), f => f.MemFunc(0).Int(1), f => f.Mem(0x07, 0).Int(1),
		};

		foreach (var make in tokens)
		{
			var whole = make(new FormulaBuilder(layout)).Tokens;
			for (var length = 1; length < whole.Length; length++)
			{
				var cut = whole.AsSpan(0, length).ToArray();
				var decompiler = new FormulaDecompiler(TestContext.Of(layout));
				if (!decompiler.TryRender(cut, [], FormulaPlace.Cell(0, 1, 1), out _))
				{
					Assert.StartsWith("its formula", decompiler.Error);
				}
			}
		}

		Assert.Equal($"!its formula's PtgStr at byte 0 needs {(biff12 ? 9 : 6)} bytes, and its formula has 5 left", CutStr(layout));
		Assert.Equal($"!its formula's PtgRef at byte 0 needs {(biff12 ? 7 : 5)} bytes, and its formula has 3 left", TestContext.Render(new FormulaBuilder(layout).Raw(0x44, 0, 0)));
		Assert.Equal("!its formula's PtgAttrChoose at byte 0 needs 10 bytes, and its formula has 8 left", TestContext.Render(new FormulaBuilder(layout).Raw(0x19, 0x04, 2, 0, 0, 0, 0, 0)));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void CapsTheTokensAtTheirBoundAndTheTextAt64KB(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var decompiler = new FormulaDecompiler(TestContext.Of(layout));
		Assert.False(decompiler.TryRender(new byte[ParsedFormula.MaxTokens + 1], [], FormulaPlace.Cell(0, 0, 0), out _));
		Assert.Equal("its formula's tokens, 16385 bytes, pass 16,384", decompiler.Error);

		// Two names of 32,768 and 32,767 bytes and the + between them fill the text exactly; one byte more passes it.
		var place = FormulaPlace.Cell(0, 0, 0);
		var formula = new FormulaBuilder(layout).Name(1).Name(2).Op(0x03);
		var exact = new FormulaDecompiler(new FormulaContext(layout, TestContext.Sheets, [new(new string('a', 32768)), new(new string('b', 32767))], ExternSheets.None));
		Assert.True(exact.TryRender(formula.Tokens, formula.Extra, place, out var text));
		Assert.Equal(FormulaDecompiler.MaxText, text.Length);
		var over = new FormulaDecompiler(new FormulaContext(layout, TestContext.Sheets, [new(new string('a', 32768)), new(new string('b', 32768))], ExternSheets.None));
		Assert.False(over.TryRender(formula.Tokens, formula.Extra, place, out _));
		Assert.Equal("its formula's text passes 65,536 bytes", over.Error);

		// A long name repeated thousands of times stops at the cap, and the decompiler renders after it as before.
		var many = new FormulaBuilder(layout).Name(1);
		for (var i = 0; i < 2000; i++)
		{
			many.Name(1).Op(0x03);
		}

		Assert.False(over.TryRender(many.Tokens, many.Extra, place, out _));
		Assert.Equal("its formula's text passes 65,536 bytes", over.Error);
		var small = new FormulaBuilder(layout).Int(7);
		Assert.True(over.TryRender(small.Tokens, small.Extra, place, out text));
		Assert.Equal("7", System.Text.Encoding.ASCII.GetString(text.ToArray()));
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersFormulasNestedToTheTokensBoundWithoutRecursion(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var place = FormulaPlace.Cell(0, 0, 0);
		var decompiler = new FormulaDecompiler(TestContext.Of(layout));
		var timer = Stopwatch.StartNew();

		// 16,381 parentheses around one number: a chain of nodes as deep as the tokens allow.
		var parens = new FormulaBuilder(layout).Int(1);
		for (var i = 0; i < ParsedFormula.MaxTokens - 3; i++)
		{
			parens.Op(0x15);
		}

		Assert.True(decompiler.TryRender(parens.Tokens, [], place, out var text));
		Assert.Equal(new string('(', ParsedFormula.MaxTokens - 3) + "1" + new string(')', ParsedFormula.MaxTokens - 3), System.Text.Encoding.ASCII.GetString(text.ToArray()));

		// Functions nested in their first argument, and operators nested to the right: 1+(1+(1+...)) without parentheses.
		var functions = new FormulaBuilder(layout).Int(4);
		for (var i = 0; i < (ParsedFormula.MaxTokens - 3) / 3; i++)
		{
			functions.Func(20);
		}

		Assert.True(decompiler.TryRender(functions.Tokens, [], place, out text));
		Assert.Equal(((ParsedFormula.MaxTokens - 3) / 3 * 6) + 1, text.Length);
		var right = new FormulaBuilder(layout);
		var count = (ParsedFormula.MaxTokens + 1) / 4;
		for (var i = 0; i < count; i++)
		{
			right.Int(1);
		}

		for (var i = 1; i < count; i++)
		{
			right.Op(0x03);
		}

		Assert.True(decompiler.TryRender(right.Tokens, [], place, out text));
		Assert.Equal((2 * count) - 1, text.Length);

		// Linear: the three take far less than a second, where moving text per token would take minutes.
		Assert.True(timer.Elapsed < TimeSpan.FromSeconds(5), timer.Elapsed.ToString());
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void EndsRandomTokensInARenderingOrAFailure(bool biff12)
	{
		// Random bytes, random tokens, and Excel's formulas cut and flipped: each a rendering, or a failure naming its formula,
		// never another exception; seeded.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var random = new Random(biff12 ? 20261201 : 20261202);
		var decompiler = new FormulaDecompiler(TestContext.Of(layout));
		var seeds = new[]
		{
			new FormulaBuilder(layout).Ref("K1").Int(0).Op(0x0D).If(13).Space(0, 2).Str("x").Goto(16).Space(0, 1).Str("y").Goto(3).FuncVar(1, 3),
			new FormulaBuilder(layout).Array([1.0, "a"], [true, new ArrayError(7)]).MemArea(biff12 ? 15 : 11, (0, 0, 0, 0)).Ref("A1", FormulaBuilder.Reference).Ref("A1", FormulaBuilder.Reference).Op(0x0F).Op(0x15).FuncVar(4, 2),
			new FormulaBuilder(layout).Name(2).Ref3d(5, "A1").Area3d(4, "A1:B2").NameX(9, 1).Call(1).RefN(-1, -1).AreaN(0, 0, 1, 1).Call(6),
			biff12 ? new FormulaBuilder(layout).List(1, 0x0641).List(3, 0x0002, 0, 4).Op(0x05) : new FormulaBuilder(layout).Err(7).Bool(1).Op(0x03),
		};

		for (var i = 0; i < 20000; i++)
		{
			byte[] tokens;
			byte[] extra;
			var kind = i % 4;
			if (kind == 3)
			{
				// An array constant as the formula's last token, its counts often large: their product once wrapped (review bug 1).
				tokens = [.. (random.Next(2) == 0 ? new FormulaBuilder(layout).Space(0, 1).Tokens : []), 0x60, .. new byte[biff12 ? 14 : 7]];
				var counts = new byte[biff12 ? 8 : 3];
				random.NextBytes(counts);
				if (random.Next(2) == 0)
				{
					counts[0] = 1;
				}

				var values = new byte[random.Next(0, 64)];
				random.NextBytes(values);
				extra = [.. counts, .. values];
			}
			else if (kind == 0)
			{
				tokens = new byte[random.Next(1, 40)];
				random.NextBytes(tokens);
				extra = new byte[random.Next(0, 40)];
				random.NextBytes(extra);
			}
			else
			{
				var seed = seeds[random.Next(seeds.Length)];
				tokens = seed.Tokens;
				extra = seed.Extra;
				if (kind == 1)
				{
					tokens = tokens.AsSpan(0, random.Next(1, tokens.Length + 1)).ToArray();
					extra = extra.AsSpan(0, random.Next(0, extra.Length + 1)).ToArray();
				}
				else
				{
					var target = random.Next(2) == 0 || extra.Length == 0 ? tokens : extra;
					target[random.Next(target.Length)] = (byte)random.Next(256);
				}
			}

			var place = (i / 4 % 3) switch
			{
				0 => FormulaPlace.Cell(random.Next(5), random.Next(1, 100), random.Next(1, 100)),
				1 => FormulaPlace.Shared(random.Next(5), random.Next(1, 100), random.Next(1, 100)),
				_ => FormulaPlace.Name(random.Next(-1, 5)),
			};

			if (!decompiler.TryRender(tokens, extra, place, out _))
			{
				Assert.StartsWith("its formula", decompiler.Error);
			}
		}
	}

#if NET
	[Fact]
	public void AllocatesNothingForAFormula()
	{
		// Every kind of token, a number, a string, an array and a table among them, rendered again and again.
		var formula = new FormulaBuilder()
			.Space(0, 1).Ref("$K$1").Num(0.1).Op(0x03).Str("a\"b").Op(0x08).Name(1).Op(0x05).Ref3d(5, "A1").Area3d(4, "A1:B2").Op(0x0F).Op(0x15)
			.Array([1.5, "x"], [true, new ArrayError(7)]).NameX(9, 1).Call(1).List(1, 0x0641).RefN(-1, 2).AreaN(0, 0, 1, 1).FuncVar(4, 7).Op(0x13).Op(0x14);
		var decompiler = new FormulaDecompiler(TestContext.Of(FormulaLayout.Biff12));
		var place = FormulaPlace.Cell(0, 5, 5);
		var tokens = formula.Tokens;
		var extra = formula.Extra;
		Assert.True(decompiler.TryRender(tokens, extra, place, out _));
		var before = GC.GetAllocatedBytesForCurrentThread();
		for (var i = 0; i < 1000; i++)
		{
			decompiler.TryRender(tokens, extra, place, out _);
		}

		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

		// BIFF8: Latin-1 and UTF-16 strings, an array with an empty value and a string, a 3-D reference, a shared formula's place.
		var biff8 = new FormulaBuilder(FormulaLayout.Biff8)
			.Str("caf\u00E9 \"x\"").Str("\u20AC", utf16: true).Op(0x08).Array([null, "a\"b", 2.5], [true, new ArrayError(0x2A), -1.0]).Ref3d(0, "$A$1").RefN(-1, -1)
			.FuncVar(4, 4).Num(1E-300).Op(0x03);
		var decompiler8 = new FormulaDecompiler(TestContext.Of(FormulaLayout.Biff8));
		var place8 = FormulaPlace.Shared(0, 5, 5);
		var tokens8 = biff8.Tokens;
		var extra8 = biff8.Extra;
		Assert.True(decompiler8.TryRender(tokens8, extra8, place8, out _));
		before = GC.GetAllocatedBytesForCurrentThread();
		for (var i = 0; i < 1000; i++)
		{
			decompiler8.TryRender(tokens8, extra8, place8, out _);
		}

		Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
	}
#endif

	/// <summary>A <c>PtgStr</c> of three characters cut to five bytes, rendered.</summary>
	/// <param name="layout">The layout.</param>
	/// <returns>The error, after <c>!</c>.</returns>
	private static string CutStr(FormulaLayout layout) => TestContext.Render(new FormulaBuilder(layout).Raw(new FormulaBuilder(layout).Str("abc").Tokens.AsSpan(0, 5).ToArray()));
}
