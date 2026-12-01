using CsvHelper.Excel.Tests.Biff;

namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// Structured references (<c>PtgList</c>, BIFF12 only): Excel's five forms in the corpus (text.xlsx, typed.xlsx and
/// messy.xlsx beside their <c>.xlsb</c> twins: <c>Orders[Qty]</c>, <c>Orders[[Qty]:[Price]]</c>, <c>Orders[#Headers]</c>,
/// <c>Orders[#All]</c>, <c>Orders[[#This Row],[Qty]]</c>) render in the long form an <c>.xlsx</c> holds, and every other
/// form is refused by name (step 15a's review), for session K2's probe to settle (recommendation 31).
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
	[InlineData(0x0010, "rows 0x04 and columns of kind 0")]
	[InlineData(0x0011, "rows 0x04 and columns of kind 1")]
	[InlineData(0x0020, "rows 0x08 and columns of kind 0")]
	[InlineData(0x0040, "rows 0x10 and columns of kind 0")]
	[InlineData(0x0042, "rows 0x10 and columns of kind 2")]
	[InlineData(0x0005, "rows 0x01 and columns of kind 1")]
	[InlineData(0x0009, "rows 0x02 and columns of kind 1")]
	[InlineData(0x0018, "rows 0x06 and columns of kind 0")]
	[InlineData(0x0030, "rows 0x0C and columns of kind 0")]
	[InlineData(0x0000, "rows 0x00 and columns of kind 0")]
	[InlineData(0x0003, "rows 0x00 and columns of kind 3")]
	public void RefusesTheFormsNoFileOfExcelsShows(int flags, string form) =>
		Assert.Equal($"!its formula's PtgList at byte 0 is a structured reference of {form}, a form no file of Excel's shows, and isn't rendered", TestContext.Render(new FormulaBuilder().List(1, flags, 0, 0)));

	[Theory]
	[InlineData(0x0081, "0x0080")]
	[InlineData(0x0101, "0x0100")]
	[InlineData(0x01C1, "0x0180")]
	[InlineData(0x1001, "0x1000")]
	[InlineData(0x2001, "0x2000")]
	[InlineData(0x4001, "0x4000")]
	[InlineData(0x8001, "0x8000")]
	public void RefusesTheFlagsNoFileOfExcelsShows(int flags, string bits) =>
		Assert.Equal($"!its formula's PtgList at byte 0 has flags 0x{flags:X4}, whose bits {bits} (spaces, an invalid reference, another workbook's table) no file of Excel's shows, and isn't rendered", TestContext.Render(new FormulaBuilder().List(1, flags)));

	[Theory]
	[InlineData(0, 0x0020)]
	[InlineData(1, 0x005B)]
	[InlineData(2, 0x000A)]
	[InlineData(3, 0x0023)]
	[InlineData(4, 0x0027)]
	[InlineData(5, 0x0020)]
	[InlineData(6, 0x005F)]
	[InlineData(7, 0x0040)]
	[InlineData(8, 0x00E9)]
	[InlineData(9, 0x0025)]
	public void RefusesAColumnWhoseCharactersNoSampleShows(int column, int character)
	{
		// The escape of [ ] # ' and the double brackets of a column alone are inferred, and which characters take them unsure.
		var error = $"!its formula's PtgList at byte 0 names column {column}, whose name has U+{character:X4}, a character no structured reference of Excel's shows, and isn't rendered";
		Assert.Equal(error, TestContext.Render(new FormulaBuilder().List(3, 0x0001, column, column)));
		Assert.Equal(error, TestContext.Render(new FormulaBuilder().List(3, 0x0641, column, column)));
		Assert.Equal(error, TestContext.Render(new FormulaBuilder().List(3, 0x0002, column, 10)));
	}

	[Fact]
	public void RefusesARangeWhoseLastColumnsCharactersNoSampleShows() =>
		Assert.Equal("!its formula's PtgList at byte 0 names column 11, whose name has U+0020, a character no structured reference of Excel's shows, and isn't rendered", TestContext.Render(new FormulaBuilder().List(3, 0x0002, 10, 11)));

	[Fact]
	public void RendersColumnsOfLettersAndDigits()
	{
		Assert.Equal("Odd[Q1x]", TestContext.Render(new FormulaBuilder().List(3, 0x0001, 10, 10)));
		Assert.Equal("Odd[[#This Row],[Q1x]]", TestContext.Render(new FormulaBuilder().List(3, 0x0641, 10, 10)));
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
