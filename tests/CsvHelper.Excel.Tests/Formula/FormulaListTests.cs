using CsvHelper.Excel.Tests.Biff;

namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// Structured references (<c>PtgList</c>, BIFF12 only), in the long form an <c>.xlsx</c> holds: Excel's five forms in the
/// corpus (text.xlsx, typed.xlsx and messy.xlsx beside their <c>.xlsb</c> twins: <c>Orders[Qty]</c>,
/// <c>Orders[[Qty]:[Price]]</c>, <c>Orders[#Headers]</c>, <c>Orders[#All]</c>, <c>Orders[[#This Row],[Qty]]</c>) and those
/// session K2's fidelity probe shows (<c>fidelity.xlsx</c> beside <c>fidelity.xlsb</c>, step 15b): the table's data alone,
/// every row kind [MS-XLSB] defines alone, with a column or a range, the two space flags, and columns' names with
/// <c>'</c>, <c>[</c>, <c>]</c> and <c>#</c> escaped and every other character as it is. The flags no file shows (an
/// invalid reference, another workbook's table, bits 14 and 15), the row and column kinds [MS-XLSB] doesn't define and a
/// lone surrogate in a column's name are refused by name.
/// </summary>
public class FormulaListTests
{
	[Theory]
	[InlineData(0x0001, 0, 0, "Orders[Qty]")]
	[InlineData(0x0001, 2, 2, "Orders[Total]")]
	[InlineData(0x0002, 0, 1, "Orders[[Qty]:[Price]]")]
	[InlineData(0x0004, 0, 0, "Orders[#All]")]
	[InlineData(0x0008, 0, 0, "Orders[#Headers]")]
	[InlineData(0x0641, 0, 0, "Orders[[#This Row],[Qty]]")]
	[InlineData(0x0041, 1, 1, "Orders[[#This Row],[Price]]")]
	[InlineData(0x0E01, 1, 1, "Orders[Price]")]
	public void RendersExcelsForms(int flags, int first, int last, string text) =>
		Assert.Equal(text, TestContext.Render(new FormulaBuilder().List(1, flags, first, last)));

	[Theory]
	[InlineData(0x0000, 0, 0, "Orders[]")]
	[InlineData(0x0010, 0, 0, "Orders[#Data]")]
	[InlineData(0x0011, 0, 0, "Orders[[#Data],[Qty]]")]
	[InlineData(0x0020, 0, 0, "Orders[#Totals]")]
	[InlineData(0x0021, 0, 0, "Orders[[#Totals],[Qty]]")]
	[InlineData(0x0009, 0, 0, "Orders[[#Headers],[Qty]]")]
	[InlineData(0x0005, 0, 0, "Orders[[#All],[Qty]]")]
	[InlineData(0x0018, 0, 0, "Orders[[#Headers],[#Data]]")]
	[InlineData(0x0030, 0, 0, "Orders[[#Data],[#Totals]]")]
	[InlineData(0x0040, 0, 0, "Orders[#This Row]")]
	[InlineData(0x0042, 0, 1, "Orders[[#This Row],[Qty]:[Price]]")]
	[InlineData(0x0081, 0, 0, "Orders[ Qty ]")]
	[InlineData(0x0111, 0, 0, "Orders[[#Data], [Qty]]")]
	[InlineData(0x0191, 0, 0, "Orders[ [#Data], [Qty] ]")]
	public void RendersTheFidelityProbesForms(int flags, int first, int last, string text)
	{
		// fidelity.xlsx's Lists!P1 to P16 and Q2 to Q4, each form as the file holds it (T[] for both ROWS(T) and ROWS(T[])).
		Assert.Equal(text, TestContext.Render(new FormulaBuilder().List(1, flags, first, last)));
	}

	[Theory]
	[InlineData(0x0019, 0, 0, "Orders[[#Headers],[#Data],[Qty]]")]
	[InlineData(0x0032, 0, 2, "Orders[[#Data],[#Totals],[Qty]:[Total]]")]
	[InlineData(0x0006, 0, 1, "Orders[[#All],[Qty]:[Price]]")]
	[InlineData(0x01A1, 1, 1, "Orders[ [#Totals], [Price] ]")]
	[InlineData(0x0118, 0, 0, "Orders[[#Headers], [#Data]]")]
	[InlineData(0x0098, 0, 0, "Orders[ [#Headers],[#Data] ]")]
	[InlineData(0x0082, 0, 1, "Orders[ [Qty]:[Price] ]")]
	[InlineData(0x0182, 0, 1, "Orders[ [Qty]:[Price] ]")]
	[InlineData(0x0101, 0, 0, "Orders[Qty]")]
	[InlineData(0x0110, 0, 0, "Orders[#Data]")]
	[InlineData(0x0100, 0, 0, "Orders[]")]
	public void RendersTheFormsComposedOfThem(int flags, int first, int last, string text)
	{
		// No file holds these [inferred], the user's decision of 2026-12-01: two specifiers with a column or a range (as
		// fidelity.xlsb's P11 and P12 lay out their specifiers and P4 and Q4 a specifier's column and range, and as the grammar
		// [from memory] puts a keyword list before a column range); one row kind with a range (Q4, P13); the space flags on
		// forms of two or more items and on a range (P14 to P16, the grammar's spaced brackets and commas); and the comma's
		// space on a form without a comma, which writes nothing.
		Assert.Equal(text, TestContext.Render(new FormulaBuilder().List(1, flags, first, last)));
	}

	[Theory]
	[InlineData(0x0080, "the table's data alone")]
	[InlineData(0x0180, "the table's data alone")]
	[InlineData(0x0084, "a lone row specifier")]
	[InlineData(0x0088, "a lone row specifier")]
	[InlineData(0x0090, "a lone row specifier")]
	[InlineData(0x01A0, "a lone row specifier")]
	[InlineData(0x00C0, "a lone row specifier")]
	public void RefusesASpaceAroundALoneSpecifierOrNone(int flags, string form)
	{
		// The two guesses, refused by name (the user's decision of 2026-12-01): T[ #Data ], where the grammar [from memory] gives
		// T[ [#Data] ] and P14's analog T[ #Data ], and T[  ], which no grammar form has; no file shows either.
		Assert.Equal(
			$"!its formula's PtgList at byte 0 has flags 0x{flags:X4}, whose space inside the brackets (0x0080) around {form} no file of Excel's shows, and isn't rendered",
			TestContext.Render(new FormulaBuilder().List(1, flags, 0, 0)));
	}

	[Fact]
	public void EscapesAHashPastANamesFirstCharacter()
	{
		// Inferred (the user's decision): escaped as fidelity.xlsb's P24 escapes a first one, '#x, and as the grammar escapes a
		// # wherever it is [from memory].
		Assert.Equal("Items[Item '#]", TestContext.Render(new FormulaBuilder().List(5, 0x0001, 0, 0)));
		Assert.Equal("Items[[#This Row],[a'#b]]", TestContext.Render(new FormulaBuilder().List(5, 0x0641, 1, 1)));
		Assert.Equal("Items[[Item '#]:[a'#b]]", TestContext.Render(new FormulaBuilder().List(5, 0x0002, 0, 1)));
	}

	[Theory]
	[InlineData(0x000C, "rows 0x03 and columns of kind 0")]
	[InlineData(0x0014, "rows 0x05 and columns of kind 0")]
	[InlineData(0x0049, "rows 0x12 and columns of kind 1")]
	[InlineData(0x007C, "rows 0x1F and columns of kind 0")]
	[InlineData(0x0003, "rows 0x00 and columns of kind 3")]
	public void RefusesTheFormsMsXlsbDoesntDefine(int flags, string form) =>
		Assert.Equal($"!its formula's PtgList at byte 0 is a structured reference of {form}, which [MS-XLSB] doesn't define, and isn't rendered", TestContext.Render(new FormulaBuilder().List(1, flags, 0, 0)));

	[Theory]
	[InlineData(0x1001, "0x1000")]
	[InlineData(0x2001, "0x2000")]
	[InlineData(0x4001, "0x4000")]
	[InlineData(0x8001, "0x8000")]
	[InlineData(0x3181, "0x3000")]
	public void RefusesTheFlagsNoFileOfExcelsShows(int flags, string bits) =>
		Assert.Equal($"!its formula's PtgList at byte 0 has flags 0x{flags:X4}, whose bits {bits} (an invalid reference, another workbook's table) no file of Excel's shows, and isn't rendered", TestContext.Render(new FormulaBuilder().List(1, flags)));

	[Theory]
	[InlineData(0, "Odd[Unit $]", "Odd[[#This Row],[Unit $]]")]
	[InlineData(1, "Odd[a'[b']]", "Odd[[#This Row],[a'[b']]]")]
	[InlineData(2, "Odd[First\nline]", "Odd[[#This Row],[First\nline]]")]
	[InlineData(3, "Odd['#x]", "Odd[[#This Row],['#x]]")]
	[InlineData(4, "Odd[it''s]", "Odd[[#This Row],[it''s]]")]
	[InlineData(5, "Odd[Plain Name]", "Odd[[#This Row],[Plain Name]]")]
	[InlineData(6, "Odd[Under_score]", "Odd[[#This Row],[Under_score]]")]
	[InlineData(7, "Odd[a@b]", "Odd[[#This Row],[a@b]]")]
	[InlineData(8, "Odd[caf\u00E9]", "Odd[[#This Row],[caf\u00E9]]")]
	[InlineData(9, "Odd[Margin%]", "Odd[[#This Row],[Margin%]]")]
	[InlineData(10, "Odd[Q1x]", "Odd[[#This Row],[Q1x]]")]
	public void RendersColumnsAsExcelsFileWritesThem(int column, string alone, string thisRow)
	{
		// As fidelity.xlsx holds its columns: T[Margin %], T[a'[b']], T[it''s], T['#x], T[a@b], a line feed and U+00E9 as they are.
		Assert.Equal(alone, TestContext.Render(new FormulaBuilder().List(3, 0x0001, column, column)));
		Assert.Equal(thisRow, TestContext.Render(new FormulaBuilder().List(3, 0x0641, column, column)));
	}

	[Fact]
	public void RendersARangeOfEscapedColumns()
	{
		Assert.Equal("Odd[['#x]:[it''s]]", TestContext.Render(new FormulaBuilder().List(3, 0x0002, 3, 4)));
		Assert.Equal("Odd[[Q1x]:[Tail $]]", TestContext.Render(new FormulaBuilder().List(3, 0x0002, 10, 11)));
	}

	[Fact]
	public void RendersAColumnPastTheBmpAndRefusesALoneSurrogate()
	{
		// The lone surrogate's refusal is a guard: a file's column names are decoded with U+FFFD in its place (Biff12Text).
		// As fidelity.xlsx's column of x and U+1D49C, a surrogate pair in UTF-16; a lone surrogate UTF-8 can't write.
		Assert.Equal("Lone[x\U0001D49C]", TestContext.Render(new FormulaBuilder().List(4, 0x0001, 1, 1)));
		Assert.Equal("!its formula's PtgList at byte 0 names column 0, whose name holds a lone surrogate, U+D800, which no text can hold, and isn't rendered", TestContext.Render(new FormulaBuilder().List(4, 0x0001, 0, 0)));
		Assert.Equal("!its formula's PtgList at byte 0 names column 0, whose name holds a lone surrogate, U+D800, which no text can hold, and isn't rendered", TestContext.Render(new FormulaBuilder().List(4, 0x0002, 0, 1)));
	}

	[Fact]
	public void RendersATableInAFormula()
	{
		// messy.xlsb's Tables!B5: SUBTOTAL(109,Sales[Qty]), the table's ixti its sheet's.
		Assert.Equal("SUBTOTAL(109,Sales[Qty])", TestContext.Render(new FormulaBuilder().Int(109).List(7, 0x0001, 1, 1, ixti: 3).FuncVar(344, 2)));
	}

	[Fact]
	public void RefusesWhatItCantName()
	{
		Assert.Equal("!its formula's PtgList at byte 0 names table 99, which the workbook doesn't have", TestContext.Render(new FormulaBuilder().List(99, 0x0001)));
		Assert.Equal("!its formula's PtgList at byte 0 names column 3, past the table's 3", TestContext.Render(new FormulaBuilder().List(1, 0x0001, 3, 3)));
		Assert.Equal("!its formula's PtgList at byte 0 names columns 1 to 3 of the table's 3", TestContext.Render(new FormulaBuilder().List(1, 0x0002, 1, 3)));
		Assert.Equal("!its formula's PtgList at byte 0 names columns 2 to 1 of the table's 3", TestContext.Render(new FormulaBuilder().List(1, 0x0002, 2, 1)));

		// BIFF8's extended tokens aren't a cell's, and BIFF12's other extended tokens aren't read.
		Assert.Equal("!its formula's extended token 0x18 0x19 at byte 0 is one of [MS-XLS]'s extended tokens (PtgElf, PtgSxName), which a cell's formula doesn't hold, and isn't read", TestContext.Render(new FormulaBuilder(FormulaLayout.Biff8).Raw(0x18, 0x19, 0, 0, 1, 0, 1, 0, 0, 0, 0, 0, 0, 0)));
		Assert.Equal("!its formula's extended token 0x18 0x1D at byte 0 isn't a PtgList, the one extended token of a cell's formula", TestContext.Render(new FormulaBuilder().Raw(0x18, 0x1D, 0, 0)));
	}
}
