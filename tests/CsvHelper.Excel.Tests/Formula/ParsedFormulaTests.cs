using CsvHelper.Excel.Tests.Biff;

namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// A record's parsed formula (<see cref="ParsedFormula"/>), bounded at the token (Phase 10's recommendation 26): BIFF12's
/// <c>cce</c> and <c>cb</c> of 4 bytes each, BIFF8's <c>cce</c> of 2 and its extra data to the record's end; and a group's
/// member, a <c>PtgExp</c> (or <c>PtgTbl</c>) alone, as Excel's fill.xlsb and fill.xls hold one.
/// </summary>
public class ParsedFormulaTests
{
	[Fact]
	public void ReadsBiff12sTokensAndExtraData()
	{
		var formula = new FormulaBuilder().Array([1.0]).Sum();
		var body = (byte[])[.. formula.Parsed(), 0xAA, 0xBB];
		Assert.True(ParsedFormula.TryRead(body, FormulaLayout.Biff12, out var tokens, out var extra, out var size, out var error));
		Assert.Null(error);
		Assert.Equal(formula.Tokens, tokens.ToArray());
		Assert.Equal(formula.Extra, extra.ToArray());
		Assert.Equal(body.Length - 2, size);
	}

	[Fact]
	public void ReadsBiff8sTokensAndTheRestAsExtraData()
	{
		var formula = new FormulaBuilder(FormulaLayout.Biff8).Array([1.0]).Sum();
		var body = formula.Parsed();
		Assert.True(ParsedFormula.TryRead(body, FormulaLayout.Biff8, out var tokens, out var extra, out var size, out _));
		Assert.Equal(formula.Tokens, tokens.ToArray());
		Assert.Equal(formula.Extra, extra.ToArray());
		Assert.Equal(body.Length, size);
	}

	[Theory]
	[InlineData(true, new byte[] { 1, 0, 0 }, "its formula's cce needs 4 bytes, and its record has 3 left")]
	[InlineData(false, new byte[] { 1 }, "its formula's cce needs 2 bytes, and its record has 1 left")]
	[InlineData(true, new byte[] { 0x01, 0x40, 0, 0 }, "its formula's cce, 16385, passes 16,384")]
	[InlineData(false, new byte[] { 0x01, 0x40 }, "its formula's cce, 16385, passes 16,384")]
	[InlineData(true, new byte[] { 0xFF, 0xFF, 0xFF, 0xFF }, "its formula's cce, 4294967295, passes 16,384")]
	[InlineData(true, new byte[] { 3, 0, 0, 0, 0x1E, 1 }, "its formula's cce, 3, passes the 2 bytes its record has left")]
	[InlineData(false, new byte[] { 3, 0, 0x1E, 1 }, "its formula's cce, 3, passes the 2 bytes its record has left")]
	[InlineData(true, new byte[] { 3, 0, 0, 0, 0x1E, 1, 0, 0, 0 }, "its formula's cb needs 4 bytes, and its record has 2 left")]
	[InlineData(true, new byte[] { 3, 0, 0, 0, 0x1E, 1, 0, 5, 0, 0, 0, 1, 2, 3, 4 }, "its formula's cb, 5, passes the 4 bytes its record has left")]
	[InlineData(true, new byte[] { 3, 0, 0, 0, 0x1E, 1, 0, 0xFF, 0xFF, 0xFF, 0xFF }, "its formula's cb, 4294967295, passes the 0 bytes its record has left")]
	public void RefusesCountsPastTheirBoundOrRecord(bool biff12, byte[] body, string error)
	{
		Assert.False(ParsedFormula.TryRead(body, biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8, out _, out _, out _, out var message));
		Assert.Equal(error, message);
	}

	[Fact]
	public void TakesCceUpToItsBound()
	{
		var body = (byte[])[.. FormulaBuilder.UInt32(ParsedFormula.MaxTokens), .. new byte[ParsedFormula.MaxTokens], .. FormulaBuilder.UInt32(0)];
		Assert.True(ParsedFormula.TryRead(body, FormulaLayout.Biff12, out var tokens, out var extra, out var size, out _));
		Assert.Equal(ParsedFormula.MaxTokens, tokens.Length);
		Assert.True(extra.IsEmpty);
		Assert.Equal(body.Length, size);
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void TellsAGroupsMemberAndItsAnchor(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;

		// fill's D2: PtgExp to D1 (row 0, column 3); the data table's K3: PtgTbl to K2.
		var member = new FormulaBuilder(layout).Exp(0, 3);
		Assert.True(ParsedFormula.TryReadAnchor(member.Tokens, member.Extra, layout, out var table, out var row, out var column));
		Assert.False(table);
		Assert.Equal((0, 3), (row, column));
		var cell = new FormulaBuilder(layout).Exp(1, 10, table: true);
		Assert.True(ParsedFormula.TryReadAnchor(cell.Tokens, cell.Extra, layout, out table, out row, out column));
		Assert.True(table);
		Assert.Equal((1, 10), (row, column));

		// Anything else is no member: another token, a PtgExp with more after it.
		Assert.False(ParsedFormula.TryReadAnchor(new FormulaBuilder(layout).Int(1).Tokens, [], layout, out _, out _, out _));
		Assert.False(ParsedFormula.TryReadAnchor(new FormulaBuilder(layout).Exp(0, 3).Int(1).Tokens, member.Extra, layout, out _, out _, out _));
		Assert.False(ParsedFormula.TryReadAnchor([], [], layout, out _, out _, out _));
	}

	[Fact]
	public void TakesABiff12AnchorsColumnFromItsExtraDataInTheGrid()
	{
		var member = new FormulaBuilder().Exp(1048575, 16383);
		Assert.True(ParsedFormula.TryReadAnchor(member.Tokens, member.Extra, FormulaLayout.Biff12, out _, out var row, out var column));
		Assert.Equal((1048575, 16383), (row, column));

		// No PtgExtraCol, or a row or column past the grid.
		Assert.False(ParsedFormula.TryReadAnchor(member.Tokens, [], FormulaLayout.Biff12, out _, out _, out _));
		Assert.False(ParsedFormula.TryReadAnchor(member.Tokens, FormulaBuilder.UInt32(16384), FormulaLayout.Biff12, out _, out _, out _));
		Assert.False(ParsedFormula.TryReadAnchor(new FormulaBuilder().Exp(1048576, 0).Tokens, FormulaBuilder.UInt32(0), FormulaLayout.Biff12, out _, out _, out _));
	}
}
