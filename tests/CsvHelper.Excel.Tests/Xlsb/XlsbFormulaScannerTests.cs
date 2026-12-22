using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Package;
using CsvHelper.Excel.Tests.Sheet;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;
using static CsvHelper.Excel.Tests.Xlsb.XlsbSheetScannerTests;

namespace CsvHelper.Excel.Tests.Xlsb;

/// <summary>
/// <see cref="XlsbSheetScanner"/> reading formulas as text (Phase 10's step 15b, recommendation 33), over hand-built BIFF12
/// sheets: a cell's own formula, a shared group's anchor and members, an array's anchor and other cells, a data table's
/// cells, the anchor waiting for its group's record across refills, the errors naming the cell (an anchor without its
/// group, a member before its group, a token the decompiler refuses, a formula past its record, a group whose formula can't
/// be read), a shared group anchored past its block's first cell read by its members, and an array's refused, a block past
/// the grid the sheet's error, the groups held within the part's size limit, and a text's bytes beyond its records charged, or
/// its tokens' when they are more. Each runs sync and async.
/// </summary>
public class XlsbFormulaScannerTests
{
	/// <summary>The part's name of the sheets read.</summary>
	private const string PartName = Sheet.Assembler.Assembled.XlsbPartName;

	/// <summary>The workbook the sheets are in: <c>Data</c> and <c>Other</c>, extern sheet 0 <c>Other</c>.</summary>
	private static readonly FormulaContext Context = new(FormulaLayout.Biff12, ["Data", "Other"], [new FormulaName("Rate")], new([new(ExternBookKind.Self)], [new(0, 1, 1)]));

	/// <summary>The window sizes the reads take: the smallest, so that each record refills, and the default.</summary>
	public static TheoryData<int, bool> Windows => new() { { Biff12Records.MinimumSize, false }, { Biff12Records.MinimumSize, true }, { Biff12Records.DefaultSize, false }, { Biff12Records.DefaultSize, true } };

	[Theory]
	[MemberData(nameof(Windows))]
	public async Task ReadsFormulasGroupsAndTheirValues(int window, bool async)
	{
		var sheet = SheetOf(
			Row(0),
			Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, (5u << 2) | 2)),
			Formula(1, Biff12Type.FormulaNumber, XlsbSheets.Double(10), new FormulaBuilder().Ref("A1").Int(2).Op(0x05)),
			Formula(2, Biff12Type.FormulaNumber, XlsbSheets.Double(6), new FormulaBuilder().Exp(0, 2)),
			Raw(Biff12Type.SharedFormula, Concat(XlsbSheets.Area("C1:C2"), new FormulaBuilder().RefN(0, -2).Int(1).Op(0x03).Parsed())),
			Formula(3, Biff12Type.FormulaString, WideString("x"), new FormulaBuilder().Exp(0, 3)),
			Raw(Biff12Type.ArrayFormula, Concat(XlsbSheets.Area("D1:D2"), [1], new FormulaBuilder().Ref3d(0, "A1").Parsed())),
			Formula(4, Biff12Type.FormulaNumber, XlsbSheets.Double(7), new FormulaBuilder().Exp(0, 4, table: true)),
			Row(1),
			Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, (6u << 2) | 2)),
			Formula(2, Biff12Type.FormulaNumber, XlsbSheets.Double(7), new FormulaBuilder().Exp(0, 2)),
			Formula(3, Biff12Type.FormulaString, WideString("y"), new FormulaBuilder().Exp(0, 3)),
			Row(2),
			Formula(5, Biff12Type.FormulaBool, [1], new FormulaBuilder().Exp(2, 5)),
			Raw(Biff12Type.DataTable, Concat(XlsbSheets.Area("F3:F4"), new byte[8])),
			Row(3),
			Formula(5, Biff12Type.FormulaError, [0x07], new FormulaBuilder().Exp(2, 5)));

		var (records, error) = await ReadAsync(sheet, async, window);

		// Own and shared formulas as text, the array's at its anchor; its other cell, a PtgTbl's and a data table's cells their values.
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
	public async Task RefusesAnAnchorWithoutItsGroup(bool async)
	{
		var anchor = Formula(2, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(0, 2));

		// Another record after it, or the group of another cell.
		var e = await ErrorAsync(SheetOf(Row(0), anchor, Cell(Biff12Type.CellRk, XlsbSheets.RkCell(3, 2))), async);
		Assert.Equal("Data!C1", e.Location);
		Assert.EndsWith(
			"its formula makes it the first cell of a shared or array formula (a PtgExp to itself), and the record after it, of type 2, is no BrtShrFmla, BrtArrFmla or BrtTable.",
			e.Message);
		e = await ErrorAsync(SheetOf(Row(0), anchor, Raw(Biff12Type.SharedFormula, Concat(XlsbSheets.Area("D1:D2"), new FormulaBuilder().Int(1).Parsed()))), async);
		Assert.EndsWith("its formula makes it the first cell of a shared or array formula (a PtgExp to itself), and the BrtShrFmla after it begins at D1.", e.Message);

		// The next row's header, at the anchor's row.
		e = await ErrorAsync(SheetOf(Row(0), anchor, Row(1)), async);
		Assert.Equal("Data!C1", e.Location);
		Assert.Contains("of type 0, is no BrtShrFmla", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsASharedGroupAnchoredPastItsBlocksFirstCell(bool async)
	{
		// A shared formula's anchor is the cell of the formula record its BrtShrFmla follows, anywhere in its block
		// ([MS-XLSB]'s PtgExp), as in an .xls, where Excel's files have such blocks.
		var anchor = Formula(2, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(1, 2));
		var group = Raw(Biff12Type.SharedFormula, Concat(XlsbSheets.Area("C1:C3"), new FormulaBuilder().RefN(0, -2).Parsed()));
		var member = Formula(2, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(1, 2));

		// Another group, whose block begins at the same cell: each member reads its own.
		var other = Formula(2, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(3, 2));
		var otherGroup = Raw(Biff12Type.SharedFormula, Concat(XlsbSheets.Area("C1:C5"), new FormulaBuilder().Int(9).Parsed()));
		var otherMember = Formula(2, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(3, 2));
		var sheet = SheetOf(Row(1), anchor, group, Row(2), member, Row(3), other, otherGroup, Row(4), otherMember);
		foreach (var window in new[] { Biff12Records.MinimumSize, Biff12Records.DefaultSize })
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
		var anchor = Formula(2, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(1, 2));
		var member = Formula(2, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(1, 2));
		var array = Raw(Biff12Type.ArrayFormula, Concat(XlsbSheets.Area("C1:C3"), [1], new FormulaBuilder().Int(1).Parsed()));
		var shared = Raw(Biff12Type.SharedFormula, Concat(XlsbSheets.Area("C1:C1"), new FormulaBuilder().RefN(0, -2).Parsed()));
		foreach (var (group, name) in new[] { (array, "BrtArrFmla"), (shared, "BrtShrFmla") })
		{
			var sheet = SheetOf(Row(1), anchor, group, Row(2), member);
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
	public async Task RefusesABlockPastTheGrid(bool async)
	{
		// The sheet's error, as a BrtMergeCell's range past the grid is, whatever the anchor (step 15b's review, bug 1).
		var cases = new (int Type, byte[] Block, string Name, string Described)[]
		{
			(Biff12Type.SharedFormula, XlsbSheets.Area(0, 0, 16384, 16384), "BrtShrFmla", "rows 0 to 0 and columns 16384 to 16384"),
			(Biff12Type.ArrayFormula, XlsbSheets.Area(-1, 0, 0, 0), "BrtArrFmla", "rows 4294967295 to 0 and columns 0 to 0"),
			(Biff12Type.DataTable, XlsbSheets.Area(0, 1048576, 0, 0), "BrtTable", "rows 0 to 1048576 and columns 0 to 0"),
		};
		foreach (var (type, block, name, described) in cases)
		{
			var body = type switch
			{
				Biff12Type.SharedFormula => Concat(block, new FormulaBuilder().Int(1).Parsed()),
				Biff12Type.ArrayFormula => Concat(block, [0], new FormulaBuilder().Int(1).Parsed()),
				_ => Concat(block, new byte[8]),
			};
			var before = Concat(Raw(Biff12Type.BeginSheet), Raw(Biff12Type.BeginSheetData), Row(0), Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, 2)));
			var e = await ErrorAsync(SheetOf(Row(0), Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, 2)), Raw(type, body)), async);
			Assert.Equal(
				$"Sheet Data can't be read at byte {before.Length} of xl/worksheets/sheet1.bin: a {name}'s block, {described} from 0 (the grid's are 0 to 1048575 and 0 to 16383), is past the grid.",
				e.Message);
		}

		// The grid's last cell is on it.
		var last = Raw(Biff12Type.SharedFormula, Concat(XlsbSheets.Area(1048575, 1048575, 16383, 16383), new FormulaBuilder().Int(1).Parsed()));
		Assert.Null((await ReadAsync(SheetOf(Row(0), last), async)).Error);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesWhatItCantRenderNamingTheCell(bool async)
	{
		// A member before its group: the .xlsx's "uses shared formula N, which no cell before it defines".
		var e = await ErrorAsync(SheetOf(Row(1), Formula(2, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(5, 2))), async);
		Assert.Equal("Data!C2", e.Location);
		Assert.EndsWith("its formula is the shared or array formula at C6, which no record before it gives.", e.Message);
		Assert.StartsWith("Cell Data!C2 can't be read at byte ", e.Message);

		// A function not in Excel's table (decision 22: the cell's error, naming the token).
		e = await ErrorAsync(SheetOf(Row(0), Formula(0, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Int(1).Func(999))), async);
		Assert.Equal("Data!A1", e.Location);
		Assert.EndsWith("its formula's PtgFunc at byte 3 calls function 999, which isn't in Excel's function table.", e.Message);

		// A formula past its record.
		e = await ErrorAsync(SheetOf(Row(0), Raw(Biff12Type.FormulaNumber, Concat(XlsbSheets.Cell(0, 0), XlsbSheets.Double(1), UInt16(0), Int32(100), [0x1E, 1, 0]))), async);
		Assert.EndsWith("its formula's cce, 100, passes the 3 bytes its record has left.", e.Message);

		// A group whose formula can't be read, at a cell that renders it.
		var broken = Raw(Biff12Type.SharedFormula, Concat(XlsbSheets.Area("A1:A2"), Int32(100), [0x1E, 1, 0]));
		e = await ErrorAsync(SheetOf(Row(0), Formula(0, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(0, 0)), broken), async);
		Assert.Equal("Data!A1", e.Location);
		Assert.EndsWith("its formula is the shared formula at A1, whose record's formula can't be read: its formula's cce, 100, passes the 3 bytes its record has left.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LeavesWhatIsNoFieldUnread(bool async)
	{
		// Outside the area, a member before its group and a token past the table aren't decoded; the group in a row above the
		// area is held for the member in it.
		var sheet = SheetOf(
			Row(0),
			Formula(0, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(9, 9)),
			Formula(1, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(0, 1)),
			Raw(Biff12Type.SharedFormula, Concat(XlsbSheets.Area("B1:B2"), new FormulaBuilder().RefN(0, -1).Parsed())),
			Row(1),
			Formula(0, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Func(999)),
			Formula(1, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(0, 1)));
		var (records, error) = await ReadAsync(sheet, async, layout: SheetLayout.Of(ExcelRange.Parse("B2:B9")));

		Assert.Null(error);
		Assert.Equal(["2: =A2"], records);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task HoldsTheGroupsWithinTheLimit(bool async)
	{
		// 64 bytes a group and its tokens' and extra data's: 68 for each of these, of 4 bytes of tokens, so the 16th passes 1,024.
		var rows = Enumerable.Range(0, 20).Select(i => Concat(
			Row(i),
			Formula(0, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(i, 0)),
			Raw(Biff12Type.SharedFormula, Concat(XlsbSheets.Area($"A{i + 1}:A{i + 1}"), new FormulaBuilder().Int(i).Op(0x15).Parsed())))).ToArray();

		var (records, error) = await ReadAsync(SheetOf(rows), async, maxSize: 1024);
		Assert.Equal("The shared and array formulas of xl/worksheets/sheet1.bin take more than ExcelReaderOptions.MaxPartSize (1024 bytes).", Assert.IsType<InvalidDataException>(error).Message);
		Assert.False(RecordError.TryGet(error!, out _, out _));
		Assert.Equal(15, records.Count);

		(records, error) = await ReadAsync(SheetOf(rows), async, maxSize: 4096);
		Assert.Null(error);
		Assert.Equal(20, records.Count);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChargesATextsBytesBeyondItsRecords(bool async)
	{
		// A group of 100 terms of 65535: 599 bytes of text from 399 of tokens, at each of 100 members of 37-byte records.
		var formula = new FormulaBuilder().Int(65535);
		for (var i = 1; i < 100; i++)
		{
			formula.Int(65535).Op(0x03);
		}

		var member = Formula(0, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(0, 0));
		var group = Raw(Biff12Type.SharedFormula, Concat(XlsbSheets.Area("A1:A101"), formula.Parsed()));
		var anchor = Concat(Row(0), member, group);
		var sheet = SheetOf([anchor, .. Enumerable.Range(1, 100).Select(i => Concat(Row(i), member))]);
		var package = await TestPackage.Workbook("Data").OpenAsync(false);
		var start = package.Guard.Total;
		using (var budget = new LimitedReadStream(new MemoryStream(), package, PartName, long.MaxValue, long.MaxValue))
		{
			var (records, error) = await ReadAsync(sheet, async, budget: budget);
			Assert.Null(error);
			Assert.Equal(101, records.Count);
			// Each member's text beyond its record, and the anchor's beyond its record and its group's.
			Assert.Equal((100 * (600 - member.Length)) + Math.Max(0, 600 - member.Length - group.Length), package.Guard.Total - start);
		}

		using (var small = new LimitedReadStream(new MemoryStream(), package, PartName, long.MaxValue, package.Guard.Total + 20_000))
		{
			var (_, error) = await ReadAsync(sheet, async, budget: small);
			Assert.Contains("ExcelReaderOptions.MaxUncompressedSize", Assert.IsType<InvalidDataException>(error).Message);
		}

		package.Dispose();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChargesAMembersTokensWhenTheyPassItsText(bool async)
	{
		// A group of 1,000 PtgAttrSemi and a PtgInt, 4,003 bytes of tokens that render "=1", at each of 100 members of
		// 37-byte records: each member is charged its group's tokens beyond its record (step 15b's review, risk 1). The anchor's
		// records hold them.
		var formula = new FormulaBuilder();
		for (var i = 0; i < 1000; i++)
		{
			formula.Semi();
		}

		var member = Formula(0, Biff12Type.FormulaNumber, XlsbSheets.Double(1), new FormulaBuilder().Exp(0, 0));
		var group = Raw(Biff12Type.SharedFormula, Concat(XlsbSheets.Area("A1:A101"), formula.Int(1).Parsed()));
		var sheet = SheetOf([Concat(Row(0), member, group), .. Enumerable.Range(1, 100).Select(i => Concat(Row(i), member))]);
		using var package = await TestPackage.Workbook("Data").OpenAsync(false);
		var start = package.Guard.Total;
		using var budget = new LimitedReadStream(new MemoryStream(), package, PartName, long.MaxValue, long.MaxValue);
		var (records, error) = await ReadAsync(sheet, async, budget: budget);

		Assert.Null(error);
		Assert.Equal(101, records.Count);
		Assert.Equal("1: =1", records[0]);
		Assert.Equal(100 * (4003 - member.Length), package.Guard.Total - start);
	}

	[Fact]
	public void TakesOnlyBiff12sContext()
	{
		var context = new FormulaContext(FormulaLayout.Biff8, ["Data"], [], ExternSheets.None);
		using var records = new Biff12Records(new MemoryStream([]), PartName, 1024);
		var e = Assert.Throws<ArgumentException>(() => new XlsbSheetScanner(records, "Data", SharedStrings.Empty, StyleTable.Empty, true, null, formulas: new SheetFormulas(context, 0, 1024)));
		Assert.Equal("formulas", e.ParamName);
	}

	/// <summary>A formula's cell record: the cell, its saved value, <c>grbitFlags</c>, then the formula.</summary>
	/// <param name="column">The cell's column.</param>
	/// <param name="type">The record's type: <c>BrtFmlaNum</c> and the like.</param>
	/// <param name="value">The saved value's bytes.</param>
	/// <param name="formula">The formula.</param>
	/// <returns>The record.</returns>
	internal static byte[] Formula(int column, int type, byte[] value, FormulaBuilder formula) => Raw(type, Concat(XlsbSheets.Cell(column, 0), value, UInt16(0), formula.Parsed()));

	/// <summary>Reads a sheet part with formulas as text, to its end or its error.</summary>
	/// <param name="part">The part.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="window">The size the records' window starts at.</param>
	/// <param name="maxSize">The window's and the groups' limit.</param>
	/// <param name="budget">The budget, or <see langword="null"/>.</param>
	/// <param name="layout">The area, or <see langword="null"/>.</param>
	/// <returns>The records, described, and the error, if one.</returns>
	private static async Task<(List<string> Records, Exception? Error)> ReadAsync(
		byte[] part, bool async, int window = Biff12Records.DefaultSize, long maxSize = 1 << 20, LimitedReadStream? budget = null, SheetLayout? layout = null)
	{
		using var scanner = new XlsbSheetScanner(
			new Biff12Records(new MemoryStream(part), PartName, maxSize, window), "Data", SharedStrings.Empty, StyleTable.Empty, true, budget, layout: layout,
			formulas: new SheetFormulas(Context, 0, maxSize));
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

	/// <summary>Reads a sheet part that must fail with the sheet's error.</summary>
	/// <param name="part">The part.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>The error.</returns>
	private static async Task<CsvFormatException> ErrorAsync(byte[] part, bool async) => Assert.IsType<CsvFormatException>((await ReadAsync(part, async)).Error);
}
