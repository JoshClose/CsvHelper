using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Sheet;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;
using static CsvHelper.Excel.Tests.Xls.XlsSheetScannerTests;

namespace CsvHelper.Excel.Tests.Xls;

/// <summary>
/// <see cref="XlsSheetScanner"/> reading formulas as text (Phase 10's step 15b, recommendation 33), over hand-built BIFF8
/// substreams: a <c>Formula</c>'s own tokens, a shared group's anchor and members (<c>ShrFmla</c>), an array's anchor and
/// other cells (<c>Array</c>), a data table's (<c>PtgTbl</c>, <c>Table</c>), a string result's <c>String</c> after the group
/// record passed over or read for a value, the look at the record after an anchor across refills, the errors naming the
/// cell (an anchor without its group or with another cell's, a member before its group, a token the decompiler refuses, a
/// formula past its record), a shared group anchored past its block's first cell read by its members, and an array's
/// refused, damage in the record looked at the sheet's, the groups held within the part's size limit, and a text's bytes beyond its
/// records charged, or its tokens' when they are more, the same at every window. Each runs sync and async.
/// </summary>
public class XlsFormulaScannerTests
{
	/// <summary>The workbook the sheets are in: <c>Data</c> and <c>Other</c>, extern sheet 0 <c>Other</c>.</summary>
	private static readonly FormulaContext Context = new(FormulaLayout.Biff8, ["Data", "Other"], [new FormulaName("Rate")], new([new(ExternBookKind.Self)], [new(0, 1, 1)]));

	/// <summary>The window sizes the reads take: the smallest, over a stream that gives 3 bytes a read, a few, and the default.</summary>
	public static TheoryData<int, bool> Windows => new() { { Biff8Records.MinimumSize, false }, { Biff8Records.MinimumSize, true }, { 13, false }, { Biff8Records.DefaultSize, true } };

	[Theory]
	[MemberData(nameof(Windows))]
	public async Task ReadsFormulasGroupsAndTheirValues(int window, bool async)
	{
		var sheet = XlsSheetScannerTests.Sheet(
			Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 0, (5u << 2) | 2)),
			Formula(0, 1, XlsSheets.FormulaNumber(10), new FormulaBuilder(FormulaLayout.Biff8).Ref("A1").Int(2).Op(0x05)),
			Formula(0, 2, XlsSheets.FormulaValue(0), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 2), 0x0008),
			Rec(Biff8Type.SharedFormula, Concat(UInt16(0), UInt16(1), [2, 2, 0, 2], new FormulaBuilder(FormulaLayout.Biff8).RefN(0, -2).Int(1).Op(0x03).Parsed())),
			Rec(Biff8Type.String, XlsBook.UnicodeString("six")),
			Formula(0, 3, XlsSheets.FormulaValue(0), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 3)),
			Rec(Biff8Type.Array, Concat(UInt16(0), UInt16(1), [3, 3], UInt16(1), UInt32(0), new FormulaBuilder(FormulaLayout.Biff8).Ref3d(0, "A1").Parsed())),
			Rec(Biff8Type.String, XlsBook.UnicodeString("x")),
			Formula(0, 4, XlsSheets.FormulaNumber(7), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 4, table: true)),
			Rec(Biff8Type.Rk, XlsSheets.RkCell(1, 0, (6u << 2) | 2)),
			Formula(1, 2, XlsSheets.FormulaNumber(7), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 2), 0x0008),
			Formula(1, 3, XlsSheets.FormulaValue(0), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 3)),
			Rec(Biff8Type.String, XlsBook.UnicodeString("y")),
			Formula(2, 5, XlsSheets.FormulaValue(1, 1), new FormulaBuilder(FormulaLayout.Biff8).Exp(2, 5)),
			Rec(Biff8Type.Table, Concat(UInt16(2), UInt16(3), [5, 5], new byte[10])),
			Formula(3, 5, XlsSheets.FormulaValue(2, 0x07), new FormulaBuilder(FormulaLayout.Biff8).Exp(2, 5)));

		var (records, error) = await ReadAsync(sheet, async, window);

		// Own and shared formulas as text, the array's at its anchor; its other cell's string, a PtgTbl's and a data table's
		// cells their values; the anchors' strings passed over.
		Assert.Null(error);
		Assert.Equal(
			[
				"1: number:5 | =A1*2 | =A1+1 | =Other!A1 | number:7",
				"2: number:6 | () | =A2+1 | y | ()",
				"3: () | () | () | () | () | bool:1",
				"4: () | () | () | () | () | error:#DIV/0!",
			],
			records);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesWhatItCantRenderNamingTheCell(bool async)
	{
		// An anchor whose group's record doesn't follow it.
		var e = await ErrorAsync(XlsSheetScannerTests.Sheet(Formula(0, 2, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 2)), Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 3, 2))), async);
		Assert.Equal("Data!C1", e.Location);
		Assert.EndsWith("its formula makes it the first cell of a shared or array formula (a PtgExp to itself), and the record after it is no ShrFmla, Array or Table.", e.Message);

		// The group of another cell after it, named, as the .xlsb names it (step 15b's review, nit 1).
		e = await ErrorAsync(XlsSheetScannerTests.Sheet(Formula(0, 2, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 2)), Rec(Biff8Type.Array, Concat(UInt16(0), UInt16(1), [3, 3], UInt16(1), UInt32(0), new FormulaBuilder(FormulaLayout.Biff8).Int(1).Parsed()))), async);
		Assert.Equal("Data!C1", e.Location);
		Assert.EndsWith("its formula makes it the first cell of a shared or array formula (a PtgExp to itself), and the Array after it begins at D1.", e.Message);

		// A member before its group.
		e = await ErrorAsync(XlsSheetScannerTests.Sheet(Formula(1, 2, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(5, 2))), async);
		Assert.Equal("Data!C2", e.Location);
		Assert.EndsWith("its formula is the shared or array formula at C6, which no record before it gives.", e.Message);

		// A function not in Excel's table, and a formula past its record.
		e = await ErrorAsync(XlsSheetScannerTests.Sheet(Formula(0, 0, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Int(1).Func(999))), async);
		Assert.EndsWith("its formula's PtgFunc at byte 3 calls function 999, which isn't in Excel's function table.", e.Message);
		e = await ErrorAsync(XlsSheetScannerTests.Sheet(Rec(Biff8Type.Formula, Concat(XlsSheets.Cell(0, 0, 0), XlsSheets.FormulaNumber(1), UInt16(0), UInt32(0), UInt16(100), [0x1E, 1, 0]))), async);
		Assert.Equal("Data!A1", e.Location);
		Assert.EndsWith("its formula's cce, 100, passes the 3 bytes its record has left.", e.Message);

		// A group whose formula can't be read, at a cell that renders it.
		e = await ErrorAsync(XlsSheetScannerTests.Sheet(Formula(0, 0, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 0)), Rec(Biff8Type.SharedFormula, Concat(UInt16(0), UInt16(1), [0, 0, 0, 2], UInt16(100), [0x1E, 1, 0]))), async);
		Assert.EndsWith("its formula is the shared formula at A1, whose record's formula can't be read: its formula's cce, 100, passes the 3 bytes its record has left.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsASharedGroupAnchoredPastItsBlocksFirstCell(bool async)
	{
		// A shared formula's anchor is the cell of the Formula its ShrFmla follows, anywhere in its block ([MS-XLS]
		// 2.5.198.58). Excel writes such blocks: E5:N6 anchored at G5, in Apache POI's test file ex45046-21984.xls.
		var anchor = Formula(1, 2, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(1, 2), 0x0008);
		var group = Rec(Biff8Type.SharedFormula, Concat(UInt16(0), UInt16(2), [2, 2, 0, 3], new FormulaBuilder(FormulaLayout.Biff8).RefN(0, -2).Parsed()));
		var member = Formula(2, 2, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(1, 2), 0x0008);

		// Another group, whose block begins at the same cell: each member reads its own.
		var other = Formula(3, 2, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(3, 2), 0x0008);
		var otherGroup = Rec(Biff8Type.SharedFormula, Concat(UInt16(0), UInt16(4), [2, 2, 0, 2], new FormulaBuilder(FormulaLayout.Biff8).Int(9).Parsed()));
		var otherMember = Formula(4, 2, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(3, 2), 0x0008);
		var sheet = XlsSheetScannerTests.Sheet(anchor, group, member, other, otherGroup, otherMember);
		foreach (var window in new[] { Biff8Records.MinimumSize, Biff8Records.DefaultSize })
		{
			var (records, error) = await ReadAsync(sheet, async, window);
			Assert.Null(error);
			Assert.Equal(["2: () | () | =A2", "3: () | () | =A3", "4: () | () | =9", "5: () | () | =9"], records);
		}

		// With the anchor in a row above the area, whose cells aren't decoded, its member still reads its formula.
		var (below, none) = await ReadAsync(sheet, async, layout: SheetLayout.Of(ExcelRange.Parse("C3:C9")));
		Assert.Null(none);
		Assert.Equal(["3: =A3", "4: =9", "5: =9"], below);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAGroupWhoseBlockIsNotAtItsAnchor(bool async)
	{
		// An array's block begins at its anchor, by the same rule, and a shared formula's holds it: each other is refused, naming
		// where the block begins, and so is its member with the anchor outside the area.
		var anchor = Formula(1, 2, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(1, 2), 0x0008);
		var member = Formula(2, 2, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(1, 2), 0x0008);
		var array = Rec(Biff8Type.Array, Concat(UInt16(0), UInt16(2), [2, 2], UInt16(1), UInt32(0), new FormulaBuilder(FormulaLayout.Biff8).Int(1).Parsed()));
		var shared = Rec(Biff8Type.SharedFormula, Concat(UInt16(0), UInt16(0), [2, 2, 0, 3], new FormulaBuilder(FormulaLayout.Biff8).RefN(0, -2).Parsed()));
		foreach (var (group, name) in new[] { (array, "Array"), (shared, "ShrFmla") })
		{
			var sheet = XlsSheetScannerTests.Sheet(anchor, group, member);
			var e = await ErrorAsync(sheet, async);
			Assert.Equal("Data!C2", e.Location);
			Assert.EndsWith($"its formula makes it the first cell of a shared or array formula (a PtgExp to itself), and the {name} after it begins at C1.", e.Message);

			var (_, error) = await ReadAsync(sheet, async, layout: SheetLayout.Of(ExcelRange.Parse("C3:C9")));
			e = Assert.IsType<CsvFormatException>(error);
			Assert.Equal("Data!C3", e.Location);
			Assert.EndsWith("its formula is the shared or array formula at C2, which no record before it gives.", e.Message);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task MakesDamageInTheRecordLookedAtTheSheets(bool async)
	{
		// A ShrFmla after an anchor whose block is cut: the sheet's error, as the scan's own read of it is, not the anchor's
		// (step 15b's review, nit 7).
		var sheet = XlsSheetScannerTests.Sheet(Formula(0, 2, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 2), 0x0008), Rec(Biff8Type.SharedFormula, [0, 0, 0]));
		var e = await ErrorAsync(sheet, async);
		Assert.StartsWith("Sheet Data can't be read at byte ", e.Message);
		Assert.Contains("a ShrFmla", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task HoldsTheGroupsWithinTheLimit(bool async)
	{
		// 64 bytes a group and its tokens' and extra data's: 68 for each of these, of 4 bytes of tokens, so the 16th passes
		// 1,024 (step 15b's review, nit 5: decision 8's "the Workbook stream").
		var cells = Enumerable.Range(0, 20).SelectMany(i => new[]
		{
			Formula(i, 0, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(i, 0), 0x0008),
			Rec(Biff8Type.SharedFormula, Concat(UInt16(i), UInt16(i), [0, 0, 0, 1], new FormulaBuilder(FormulaLayout.Biff8).Int(i).Op(0x15).Parsed())),
		}).ToArray();

		var (records, error) = await ReadAsync(XlsSheetScannerTests.Sheet(cells), async, maxSize: 1024);
		Assert.Equal("The shared and array formulas of the Workbook stream take more than ExcelReaderOptions.MaxPartSize (1024 bytes).", Assert.IsType<InvalidDataException>(error).Message);
		Assert.False(RecordError.TryGet(error!, out _, out _));
		Assert.Equal(15, records.Count);

		(records, error) = await ReadAsync(XlsSheetScannerTests.Sheet(cells), async, maxSize: 4096);
		Assert.Null(error);
		Assert.Equal(20, records.Count);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChargesATextsBytesBeyondItsRecords(bool async)
	{
		// A group of 100 terms of 65535: 599 bytes of text from 399 of tokens, at each of 100 members, each Formula 31 bytes.
		var formula = new FormulaBuilder(FormulaLayout.Biff8).Int(65535);
		for (var i = 1; i < 100; i++)
		{
			formula.Int(65535).Op(0x03);
		}

		var group = Rec(Biff8Type.SharedFormula, Concat(UInt16(0), UInt16(100), [0, 0, 0, 101], formula.Parsed()));
		var members = Enumerable.Range(1, 100).Select(i => Formula(i, 0, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 0), 0x0008)).ToArray();
		var sheet = XlsSheetScannerTests.Sheet([Formula(0, 0, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 0), 0x0008), group, .. members]);
		var guard = new InflateGuard();
		var (records, error) = await ReadAsync(sheet, async, budget: new XlsBudget(guard, long.MaxValue, Biff8Records.StreamName));
		Assert.Null(error);
		Assert.Equal(101, records.Count);
		Assert.Equal((100 * (600 - members[0].Length)) + Math.Max(0, 600 - members[0].Length - group.Length), guard.Total);

		var (_, limit) = await ReadAsync(sheet, async, budget: new XlsBudget(new InflateGuard(), 20_000, Biff8Records.StreamName));
		Assert.Equal("Reading the Workbook stream takes the workbook past ExcelReaderOptions.MaxUncompressedSize (20000 bytes uncompressed).", Assert.IsType<InvalidDataException>(limit).Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChargesAMembersTokensWhenTheyPassItsText(bool async)
	{
		// A group of 1,000 PtgAttrSemi and a PtgInt, 4,003 bytes of tokens that render "=1", at each of 100 members of 31-byte
		// Formulas: each member is charged its group's tokens beyond its record (step 15b's review, risk 1). The anchor's
		// records hold them.
		var formula = new FormulaBuilder(FormulaLayout.Biff8);
		for (var i = 0; i < 1000; i++)
		{
			formula.Semi();
		}

		var group = Rec(Biff8Type.SharedFormula, Concat(UInt16(0), UInt16(100), [0, 0, 0, 101], formula.Int(1).Parsed()));
		var members = Enumerable.Range(1, 100).Select(i => Formula(i, 0, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 0), 0x0008)).ToArray();
		var sheet = XlsSheetScannerTests.Sheet([Formula(0, 0, XlsSheets.FormulaNumber(1), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 0), 0x0008), group, .. members]);
		var guard = new InflateGuard();
		var (records, error) = await ReadAsync(sheet, async, budget: new XlsBudget(guard, long.MaxValue, Biff8Records.StreamName));

		Assert.Null(error);
		Assert.Equal(101, records.Count);
		Assert.Equal("1: =1", records[0]);
		Assert.Equal(100 * (4003 - members[0].Length), guard.Total);
	}

	[Theory]
	[MemberData(nameof(Windows))]
	public async Task ChargesAnAnchorTheSameAtEveryWindow(int window, bool async)
	{
		// An anchor reached by its own PtgExp whose group is a Table, its value a String of 200 Latin-1 characters of two
		// UTF-8 bytes each: read again after a refill for its String, it is credited with its group's record still (step 15b's
		// review, nit 6), so the charge is the text's beyond the Formula, the Table and the String at every window.
		var anchor = Formula(0, 0, XlsSheets.FormulaValue(0), new FormulaBuilder(FormulaLayout.Biff8).Exp(0, 0));
		var table = Rec(Biff8Type.Table, Concat(UInt16(0), UInt16(1), [0, 0], new byte[10]));
		var text = Rec(Biff8Type.String, XlsBook.UnicodeString(new string((char)0xE9, 200)));
		var guard = new InflateGuard();
		var (records, error) = await ReadAsync(XlsSheetScannerTests.Sheet(anchor, table, text), async, window, new XlsBudget(guard, long.MaxValue, Biff8Records.StreamName));

		Assert.Null(error);
		Assert.Single(records);
		Assert.Equal(400 - anchor.Length - table.Length - text.Length, guard.Total);
	}

	[Fact]
	public void TakesOnlyBiff8sContext()
	{
		var context = new FormulaContext(FormulaLayout.Biff12, ["Data"], [], ExternSheets.None);
		using var records = new Biff8Records(new MemoryStream([]), 1024);
		var e = Assert.Throws<ArgumentException>(() => new XlsSheetScanner(records, "Data", SharedStrings.Empty, StyleTable.Empty, true, null, formulas: new SheetFormulas(context, 0, 1024)));
		Assert.Equal("formulas", e.ParamName);
	}

	/// <summary>A <c>Formula</c>: its cell, its saved value, <c>grbit</c>, <c>chn</c>, then the formula.</summary>
	/// <param name="row">The row, from 0.</param>
	/// <param name="column">The column.</param>
	/// <param name="value">The saved value's 8 bytes.</param>
	/// <param name="formula">The formula.</param>
	/// <param name="flags">The flags (<c>grbit</c>): 0x0008 for a shared formula's cell.</param>
	/// <returns>The record.</returns>
	private static byte[] Formula(int row, int column, byte[] value, FormulaBuilder formula, int flags = 0) =>
		Rec(Biff8Type.Formula, Concat(XlsSheets.Cell(row, column, 0), value, UInt16(flags), UInt32(0), formula.Parsed()));

	/// <summary>Reads a substream with formulas as text, to its end or its error.</summary>
	/// <param name="sheet">The substream.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="window">The size the window starts at: at <see cref="Biff8Records.MinimumSize"/>, over a stream that gives 3 bytes a read.</param>
	/// <param name="budget">The workbook's budget, or <see langword="null"/>.</param>
	/// <param name="maxSize">The groups' limit.</param>
	/// <param name="layout">The area, or <see langword="null"/>.</param>
	/// <returns>The records, described, and the error, if one.</returns>
	private static async Task<(List<string> Records, Exception? Error)> ReadAsync(
		byte[] sheet, bool async, int window = Biff8Records.DefaultSize, XlsBudget? budget = null, long maxSize = 1 << 20, SheetLayout? layout = null)
	{
		using var scanner = new XlsSheetScanner(
			new Biff8Records(new SeekableTrickle(sheet, window == Biff8Records.MinimumSize ? 3 : int.MaxValue), 1 << 20, window), "Data", SharedStrings.Empty, StyleTable.Empty, true, null, budget,
			layout: layout, formulas: new SheetFormulas(Context, 0, maxSize));
		var captured = new Captured(int.MaxValue);
		Exception? error = null;
		try
		{
			await Sheets.FillAllAsync(scanner, captured, async);
		}
		catch (Exception e) when (e is CsvFormatException or InvalidDataException)
		{
			error = e;
		}

		return ([.. captured.Records.Select(r => r.ToString())], error);
	}

	/// <summary>Reads a substream that must fail with the sheet's error.</summary>
	/// <param name="sheet">The substream.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>The error.</returns>
	private static async Task<CsvFormatException> ErrorAsync(byte[] sheet, bool async) => Assert.IsType<CsvFormatException>((await ReadAsync(sheet, async)).Error);
}
