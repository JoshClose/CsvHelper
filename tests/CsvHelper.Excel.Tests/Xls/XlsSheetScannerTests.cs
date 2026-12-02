using System.Buffers.Binary;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Package;
using CsvHelper.Excel.Tests.Sheet;
using CsvHelper.Excel.Tests.Sheet.Assembler;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Xls;

/// <summary>
/// The <c>.xls</c> sheet's scanner (Phase 10's step 13): every cell record, a formula's string after it, rows from the two
/// bitsets (a row with a <c>Row</c> record and no cells; a row with cells and no <c>Row</c> record under a default that hides
/// missing rows), the rewind after <see cref="RowFate.Full"/>, hidden columns with <c>DxGCol</c> after the cells, nested
/// substreams, the rows' end at <c>Window2</c>, damage named at the cell, row or sheet, the charges beyond a record, the merged
/// walk and the dimension, sync and async.
/// </summary>
public class XlsSheetScannerTests
{
	/// <summary>The tests' shared strings.</summary>
	private static readonly SharedStrings Strings = Sheets.Strings("pear", "", new string('x', 100));

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsEveryKindOfCell(bool async)
	{
		var nan = BitConverter.Int64BitsToDouble(0x7FF8000000000001);
		var sheet = Sheet(
			Rec(Biff8Type.Row, XlsSheets.Row(0)),
			Rec(Biff8Type.Row, XlsSheets.Row(1)),
			Rec(Biff8Type.Row, XlsSheets.Row(2)),
			Rec(Biff8Type.Blank, XlsSheets.Cell(0, 0, 1)),
			Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 1, (42u << 2) | 2)),
			Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 2, (1234u << 2) | 3)),
			Rec(Biff8Type.MultipleRk, XlsSheets.MultipleRk(0, 3, (0, 0x3FF80000), (0, 0x3FF80000 | 1), (0, (7u << 2) | 2))),
			Rec(Biff8Type.Number, XlsSheets.NumberCell(0, 6, 0.1)),
			Rec(Biff8Type.Number, XlsSheets.NumberCell(0, 7, nan)),
			Rec(Biff8Type.Number, XlsSheets.NumberCell(0, 8, 1e-5)),
			Rec(Biff8Type.BoolErr, XlsSheets.BoolErrCell(1, 0, 0x2A, true)),
			Rec(Biff8Type.BoolErr, XlsSheets.BoolErrCell(1, 1, 0x2B, true)),
			Rec(Biff8Type.BoolErr, XlsSheets.BoolErrCell(1, 2, 1, false)),
			Rec(Biff8Type.MultipleBlank, XlsSheets.MultipleBlank(1, 3, 0, 0)),
			Rec(Biff8Type.Label, XlsSheets.LabelCell(1, 5, "caf" + (char)0xE9)),
			Rec(Biff8Type.Label, XlsSheets.LabelCell(1, 6, "wide" + (char)0x65E5, utf16: true)),
			Rec(Biff8Type.LabelSst, XlsSheets.SharedCell(1, 7, 0)),
			Rec(Biff8Type.LabelSst, XlsSheets.SharedCell(1, 8, 1)),
			Rec(Biff8Type.RichString, XlsSheets.RichCell(1, 9, "rich", runs: 2)),
			Rec(Biff8Type.Formula, XlsSheets.FormulaCell(2, 0, XlsSheets.FormulaValue(0))),
			Rec(Biff8Type.SharedFormula, new byte[10]),
			Rec(Biff8Type.String, XlsBook.UnicodeString("text result")),
			Rec(Biff8Type.Formula, XlsSheets.FormulaCell(2, 1, XlsSheets.FormulaNumber(2.5))),
			Rec(Biff8Type.Formula, XlsSheets.FormulaCell(2, 2, XlsSheets.FormulaValue(1, 1))),
			Rec(Biff8Type.Formula, XlsSheets.FormulaCell(2, 3, XlsSheets.FormulaValue(2, 0x07))),
			Rec(Biff8Type.Formula, XlsSheets.FormulaCell(2, 4, XlsSheets.FormulaValue(3))),
			Rec(Biff8Type.Formula, XlsSheets.FormulaCell(2, 5, XlsSheets.FormulaValue(0))),
			Rec(Biff8Type.Table, new byte[16]),
			Rec(Biff8Type.String, XlsBook.UnicodeString("")));

		var (records, error) = await ReadAsync(sheet, async);
		Assert.Null(error);
		Assert.Equal(
			[
				"1: () | number:42 | number:12.34 | number:1.5 | number:0.015 | number:7 | number:0.1 | error:#NUM! | number:1E-05",
				"2: error:#N/A | error:#GETTING_DATA | bool:1 | () | () | caf" + (char)0xE9 + " | wide" + (char)0x65E5 + " | pear | () | rich",
				"3: text result | number:2.5 | bool:1 | error:#DIV/0! | () | () | () | () | ()",
			],
			records);
	}

	[Theory]
	[MemberData(nameof(Windows))]
	public async Task ReadsAFormulasStringAcrossRefillsAndContinues(int window)
	{
		// A String of 20,000 characters, through its Continues, each starting with a flags byte, after a ShrFmla.
		var text = new string('y', 20_000);
		var body = Concat(UInt16(text.Length), [0], XlsBook.Latin1(text));
		var fixedUp = InsertFlags(XlsBook.Continued(Biff8Type.String, body, XlsBook.MaxExcelBody));
		var sheet = Sheet(Rec(Biff8Type.Formula, XlsSheets.FormulaCell(0, 0, XlsSheets.FormulaValue(0))), Rec(Biff8Type.SharedFormula, new byte[10]), fixedUp, Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 1, (5u << 2) | 2)));
		foreach (var async in new[] { false, true })
		{
			var (records, error) = await ReadAsync(sheet, async, window: window);
			Assert.Null(error);
			Assert.Equal([$"1: {text} | number:5"], records);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAFormulaWithoutItsString(bool async)
	{
		// The record after the formula a cell's; and the stream's end after it, the sheet's EOF missing too.
		var sheet = Sheet(Rec(Biff8Type.Formula, XlsSheets.FormulaCell(0, 2, XlsSheets.FormulaValue(0))), Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 3, 2)));
		var e = await ErrorAsync(sheet, async);
		Assert.Equal("Data!C1", e.Location);
		Assert.EndsWith("its formula's string value, a String record, is missing: the record after it is of type 0x027E.", e.Message);

		// Outside the area, a formula's missing string isn't looked for.
		var (records, error) = await ReadAsync(sheet, async, layout: new SheetLayout(1, 9, 3, 3));
		Assert.Null(error);
		Assert.Equal(["1: number:0"], records);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StartsTheRowsTheRowRecordsHaveInOrder(bool async)
	{
		// Row 2 hidden and row 3 shown, neither with cells; row 6 with cells but no Row record; rows 8 and 9 after the last
		// cell, each with a Row record, 9 hidden.
		var rows = new[]
		{
			Rec(Biff8Type.Row, XlsSheets.Row(0)), Rec(Biff8Type.Row, XlsSheets.Row(1, hidden: true)), Rec(Biff8Type.Row, XlsSheets.Row(2)),
			Rec(Biff8Type.Row, XlsSheets.Row(3, height: 0)), Rec(Biff8Type.Row, XlsSheets.Row(7)), Rec(Biff8Type.Row, XlsSheets.Row(8, hidden: true)),
		};
		var cells = new[] { Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 0, (1u << 2) | 2)), Rec(Biff8Type.Rk, XlsSheets.RkCell(3, 0, (4u << 2) | 2)), Rec(Biff8Type.Rk, XlsSheets.RkCell(5, 0, (6u << 2) | 2)) };

		// Every row kept: rows 1 to 9, the missing ones empty records.
		var (all, _) = await ReadAsync(Sheet([.. rows, .. cells]), async, skipEmptyRows: false);
		Assert.Equal(["1: number:1", "2: ()", "3: ()", "4: number:4", "5: ()", "6: number:6", "7: ()", "8: ()", "9: ()"], all);

		// Hidden rows skipped: 2 (fDyZero), 4 (height 0) and 9 aren't records; the missing ones are.
		var (shown, _) = await ReadAsync(Sheet([.. rows, .. cells]), async, skipEmptyRows: false, skipHiddenRows: true);
		Assert.Equal(["1: number:1", "3: ()", "5: ()", "6: number:6", "7: ()", "8: ()"], shown);

		// Under a default that hides the rows the sheet lacks: the rows without a Row record, row 6's cells among them, are
		// hidden (Excel's answer, recommendation 18), and those with one shown unless they hide.
		var hiding = Sheet([Rec(Biff8Type.DefaultRowHeight, XlsSheets.DefaultRowHeight(missingRowsHidden: true)), .. rows, .. cells]);
		var (lacking, _) = await ReadAsync(hiding, async, skipEmptyRows: false, skipHiddenRows: true);
		Assert.Equal(["1: number:1", "3: ()", "8: ()"], lacking);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesRowRecordsOutOfOrderAsAnXlsxRefusesItsRows(bool async)
	{
		// The review's input: Row records of rows 5 and 3, then a cell of row 5. The rows before the second record are started
		// (5, empty), and then its row is refused as an .xlsx refuses a row out of order (decision 35).
		var (records, error) = await ReadAsync(Sheet(Rec(Biff8Type.Row, XlsSheets.Row(4)), Rec(Biff8Type.Row, XlsSheets.Row(2)), Rec(Biff8Type.Rk, XlsSheets.RkCell(4, 0, (1u << 2) | 2))), async, skipEmptyRows: false);
		Assert.Equal(["1: ()", "2: ()", "3: ()", "4: ()", "5: ()"], records);
		var e = Assert.IsType<CsvFormatException>(error);
		Assert.Equal(("Data!3:3", 3L), (e.Location, e.LineNumber));
		Assert.EndsWith("it is not after the row before it, 5: rows must be in order.", e.Message);

		// A Row record repeated, after its row's cells: refused at the row.
		var (_, repeated) = await ReadAsync(Sheet(Rec(Biff8Type.Row, XlsSheets.Row(2)), Rec(Biff8Type.Rk, XlsSheets.RkCell(2, 0, 2)), Rec(Biff8Type.Row, XlsSheets.Row(2))), async);
		e = Assert.IsType<CsvFormatException>(repeated);
		Assert.Equal("Data!3:3", e.Location);
		Assert.EndsWith("it is not after the row before it, 3: rows must be in order.", e.Message);

		// Row records in order around the DxGCol look and the rewinds after a full target, at every window: no refusal.
		var columns = Rec(Biff8Type.ColumnInfo, XlsSheets.ColumnInfo(1, 1, 2000, false));
		var rows = Enumerable.Range(0, 4).Select(r => Rec(Biff8Type.Row, XlsSheets.Row(r))).ToArray();
		var cells = Enumerable.Range(0, 4).Select(r => Rec(Biff8Type.Rk, XlsSheets.RkCell(r, 1, ((uint)r << 2) | 2))).ToArray();
		var sheet = Sheet([columns, .. rows, .. cells], [Rec(Biff8Type.DefaultWidth, UInt16(0))]);
		foreach (var window in new[] { Biff8Records.MinimumSize, Biff8Records.DefaultSize })
		{
			var (read, none) = await ReadAsync(sheet, async, perFill: 1, window: window, skipHiddenColumns: true);
			Assert.Null(none);
			Assert.Equal(["1: number:0", "2: number:1", "3: number:2", "4: number:3"], read);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesALateRowRecordThatChangesARowsHiddenStateWhenHiddenRowsAreSkipped(bool async)
	{
		// The user's decision of 2026-12-01 (session K2's guide-rowafter.xls, where Excel sets rows by Row records after their
		// cells): a Row record of a row already started that changes the state the row was started with, the sheet's default,
		// is the row's error when hidden rows are skipped; every other read passes it over, its values Excel's.
		var cells = Enumerable.Range(0, 3).Select(r => Rec(Biff8Type.Rk, XlsSheets.RkCell(r, 0, ((uint)r + 1 << 2) | 2))).ToArray();
		var hidingDefault = Rec(Biff8Type.DefaultRowHeight, XlsSheets.DefaultRowHeight(missingRowsHidden: true));
		string[] all = ["1: number:1", "2: number:2", "3: number:3"];

		async Task<List<string>> ReadsAsync(byte[] sheet, bool skipHiddenRows = false, SheetLayout? layout = null)
		{
			var (records, error) = await ReadAsync(sheet, async, skipHiddenRows: skipHiddenRows, layout: layout);
			Assert.Null(error);

			return records;
		}

		// Hides by a height of 0, after the row's cells: refused when hidden rows are skipped; read as before otherwise.
		var hiding = Sheet([.. cells, Rec(Biff8Type.Row, XlsSheets.Row(0)), Rec(Biff8Type.Row, XlsSheets.Row(1, height: 0))]);
		var e = Assert.IsType<CsvFormatException>((await ReadAsync(hiding, async, skipHiddenRows: true)).Error);
		Assert.Equal(("Data!2:2", 2L), (e.Location, e.LineNumber));
		Assert.EndsWith(
			"its Row record, which hides it by a height (miyRw) of 0, comes after its cells or a later row's, and Excel sets the row by it: when hidden rows are skipped, a row's Row record must come before its cells.",
			e.Message);
		Assert.Equal(all, await ReadsAsync(hiding));

		// Hides by fDyZero, of the row being read; and a row without cells, after a later row's.
		e = Assert.IsType<CsvFormatException>((await ReadAsync(Sheet([.. cells, Rec(Biff8Type.Row, XlsSheets.Row(2, hidden: true))]), async, skipHiddenRows: true)).Error);
		Assert.Equal("Data!3:3", e.Location);
		Assert.Contains("which hides it by fDyZero,", e.Message);
		var empty = Sheet(cells[0], cells[2], Rec(Biff8Type.Row, XlsSheets.Row(1, hidden: true)));
		Assert.Equal("Data!2:2", Assert.IsType<CsvFormatException>((await ReadAsync(empty, async, skipHiddenRows: true)).Error).Location);
		Assert.Equal(["1: number:1", "3: number:3"], await ReadsAsync(empty));

		// Shows a row the sheet's default hides (the review's B1): refused when hidden rows are skipped, where the row was
		// started hidden; read as before otherwise.
		var showing = Sheet([hidingDefault, .. cells, Rec(Biff8Type.Row, XlsSheets.Row(0, hidden: true)), Rec(Biff8Type.Row, XlsSheets.Row(1))]);
		e = Assert.IsType<CsvFormatException>((await ReadAsync(showing, async, skipHiddenRows: true)).Error);
		Assert.Equal("Data!2:2", e.Location);
		Assert.Contains("which shows it, where the sheet's default row height (fDyZero) hides the rows without one,", e.Message);
		Assert.Equal(all, await ReadsAsync(showing));

		// A late record that changes nothing is passed over everywhere: shown under a default that shows, hidden under one that
		// hides, a custom height among them.
		var same = Sheet([.. cells, Rec(Biff8Type.Row, XlsSheets.Row(0)), Rec(Biff8Type.Row, XlsSheets.Row(1, height: 600, custom: true)), Rec(Biff8Type.Row, XlsSheets.Row(2))]);
		Assert.Equal(all, await ReadsAsync(same, skipHiddenRows: true));
		var sameHidden = Sheet([hidingDefault, .. cells, Rec(Biff8Type.Row, XlsSheets.Row(0, hidden: true)), Rec(Biff8Type.Row, XlsSheets.Row(1, height: 0))]);
		Assert.Empty(await ReadsAsync(sameHidden, skipHiddenRows: true));

		// An area: a row above it is passed over, its hidden state unused; a row in it is refused.
		var area = SheetLayout.Of(ExcelRange.Parse("A2:A3"));
		var above = Sheet([.. cells, Rec(Biff8Type.Row, XlsSheets.Row(0, height: 0))]);
		Assert.Equal(["2: number:2", "3: number:3"], await ReadsAsync(above, skipHiddenRows: true, layout: area));
		Assert.Equal("Data!2:2", Assert.IsType<CsvFormatException>((await ReadAsync(hiding, async, skipHiddenRows: true, layout: area)).Error).Location);
		Assert.Equal(["2: number:2", "3: number:3"], await ReadsAsync(hiding, layout: area));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task HidesARowByAHeightOfZeroAlone(bool async)
	{
		// miyRw's 16 bits as [MS-XLS] has them: 0x8000 (bit 15 alone) and POI's 0x80FF ("the default height") don't hide; 0 does.
		var sheet = Sheet(
			Rec(Biff8Type.Row, XlsSheets.Row(0, height: 0x8000)), Rec(Biff8Type.Row, XlsSheets.Row(1, height: 0x80FF)), Rec(Biff8Type.Row, XlsSheets.Row(2, height: 0)),
			Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 0, (1u << 2) | 2)), Rec(Biff8Type.Rk, XlsSheets.RkCell(1, 0, (2u << 2) | 2)), Rec(Biff8Type.Rk, XlsSheets.RkCell(2, 0, (3u << 2) | 2)));
		var (records, error) = await ReadAsync(sheet, async, skipHiddenRows: true);
		Assert.Null(error);
		Assert.Equal(["1: number:1", "2: number:2"], records);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LooksForAFormulasStringPastOneArrayTableOrShrFmla(bool async)
	{
		// [MS-XLS]: Formula [Array / Table / ShrFmla] [String *Continue]. One of them, with a Continue of its own, is passed
		// over; a second is the String missing, at the cell.
		var formula = Rec(Biff8Type.Formula, XlsSheets.FormulaCell(0, 0, XlsSheets.FormulaValue(0)));
		var text = Rec(Biff8Type.String, XlsBook.UnicodeString("value"));
		var (records, error) = await ReadAsync(Sheet(formula, Rec(Biff8Type.SharedFormula, new byte[10]), Rec(Biff8Type.Continue, new byte[3]), text), async);
		Assert.Null(error);
		Assert.Equal(["1: value"], records);

		var (_, second) = await ReadAsync(Sheet(formula, Rec(Biff8Type.SharedFormula, new byte[10]), Rec(Biff8Type.Array, new byte[14]), text), async);
		var e = Assert.IsType<CsvFormatException>(second);
		Assert.Equal("Data!A1", e.Location);
		Assert.EndsWith("its formula's string value, a String record, is missing: a second Array, Table or ShrFmla (of type 0x0221) comes after it, where one at most may.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task NamesAFormulasStringsDamageAtItsCell(bool async)
	{
		// The review's input: a String of 3 characters with 2; and a String the stream ends inside. Each the formula's cell's.
		var formula = Rec(Biff8Type.Formula, XlsSheets.FormulaCell(0, 2, XlsSheets.FormulaValue(0)));
		var (_, cutShort) = await ReadAsync(Sheet(formula, Rec(Biff8Type.String, [3, 0, 0, 0x61, 0x62])), async);
		var e = Assert.IsType<CsvFormatException>(cutShort);
		Assert.Equal("Data!C1", e.Location);
		Assert.EndsWith("a String's value needs 1 more bytes, and the record and its Continue records have none left.", e.Message);

		var cut = Concat(XlsBook.Record(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Worksheet)), formula, Rec(Biff8Type.String, XlsBook.UnicodeString("value")).AsSpan(0, 8).ToArray());
		var (_, ended) = await ReadAsync(cut, async);
		e = Assert.IsType<CsvFormatException>(ended);
		Assert.Equal("Data!C1", e.Location);
		Assert.EndsWith("the stream ends inside a record of type 0x0207: it has 4 of its 8 bytes.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task GoesBackToARowsFirstCellAfterAFullTarget(bool async)
	{
		// A record a fill: each fill ends at a row's start, the rows between with a Row record started first, and the next
		// fill reads the cell's record again; through a window of 4 bytes, so that the records are read again from the stream.
		var sheet = Sheet(
			Rec(Biff8Type.Row, XlsSheets.Row(0)), Rec(Biff8Type.Row, XlsSheets.Row(2)), Rec(Biff8Type.Row, XlsSheets.Row(3)),
			Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 0, (1u << 2) | 2)), Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 1, (2u << 2) | 2)),
			Rec(Biff8Type.Rk, XlsSheets.RkCell(4, 1, (5u << 2) | 2)), Rec(Biff8Type.Rk, XlsSheets.RkCell(9, 0, (10u << 2) | 2)));
		foreach (var window in new[] { Biff8Records.MinimumSize, Biff8Records.DefaultSize })
		{
			var (records, error) = await ReadAsync(sheet, async, skipEmptyRows: false, perFill: 1, window: window);
			Assert.Null(error);
			Assert.Equal(["1: number:1 | number:2", "2: ()", "3: ()", "4: ()", "5: () | number:5", "6: ()", "7: ()", "8: ()", "9: ()", "10: number:10 | ()"], records);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task HidesColumnsByColInfoAndDxGColAfterTheCells(bool async)
	{
		// B hidden, D of width 0, F to 256 (the grid's last, clamped) hidden; DxGCol 0 after the window hides the columns no
		// ColInfo covers (A, C, E), which the scanner finds past the cells and comes back from.
		var columns = new[]
		{
			Rec(Biff8Type.ColumnInfo, XlsSheets.ColumnInfo(1, 1, 2000, true)), Rec(Biff8Type.ColumnInfo, XlsSheets.ColumnInfo(3, 3, 0, false)),
			Rec(Biff8Type.ColumnInfo, XlsSheets.ColumnInfo(5, 256, 2000, true)),
		};
		var cells = Enumerable.Range(0, 7).Select(c => Rec(Biff8Type.Rk, XlsSheets.RkCell(0, c, ((uint)c << 2) | 2))).ToArray();
		var (shown, error) = await ReadAsync(Sheet([.. columns, Rec(Biff8Type.Row, XlsSheets.Row(0)), .. cells]), async, skipHiddenColumns: true);
		Assert.Null(error);
		Assert.Equal(["1: number:0 | number:2 | number:4"], shown);

		var hidingRest = Sheet([.. columns, Rec(Biff8Type.Row, XlsSheets.Row(0)), .. cells], after: [Rec(Biff8Type.DefaultWidth, UInt16(0))]);
		foreach (var window in new[] { Biff8Records.MinimumSize, Biff8Records.DefaultSize })
		{
			var (none, _) = await ReadAsync(hidingRest, async, skipHiddenColumns: true, skipEmptyRows: false, window: window);
			Assert.Equal(["1: ()"], none);
		}

		// Every column covered: DxGCol isn't looked for, and changes nothing.
		var covered = Sheet([Rec(Biff8Type.ColumnInfo, XlsSheets.ColumnInfo(0, 256, 2000, false)), Rec(Biff8Type.Row, XlsSheets.Row(0)), .. cells], after: [Rec(Biff8Type.DefaultWidth, UInt16(0))]);
		Assert.Equal(["1: number:0 | number:1 | number:2 | number:3 | number:4 | number:5 | number:6"], (await ReadAsync(covered, async, skipHiddenColumns: true)).Records);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task PassesOverNestedSubstreamsAndStopsAtTheWindow(bool async)
	{
		// A chart nested in the sheet, its cached values a Number and a Label among its records, and a BOF whose body is
		// garbled; then cells after the window, which aren't read.
		var chart = Concat(XlsBook.Record(Biff8Type.BeginOfFile, Enumerable.Repeat((byte)0xA5, 16).ToArray()), XlsBook.Record(Biff8Type.Number, XlsSheets.NumberCell(0, 5, 9)),
			XlsBook.Record(Biff8Type.Label, XlsSheets.LabelCell(0, 6, "series")), XlsBook.Record(Biff8Type.EndOfFile));
		var sheet = Sheet([Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 0, (1u << 2) | 2)), chart, Rec(Biff8Type.Rk, XlsSheets.RkCell(1, 0, (2u << 2) | 2))], after: [Rec(Biff8Type.Rk, XlsSheets.RkCell(2, 0, (3u << 2) | 2))]);
		var (records, error) = await ReadAsync(sheet, async);
		Assert.Null(error);
		Assert.Equal(["1: number:1", "2: number:2"], records);

		// Nested three deep: the sheet's error at the third BOF.
		var deep = Sheet(Rec(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Chart)), Rec(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Chart)), Rec(Biff8Type.EndOfFile), Rec(Biff8Type.EndOfFile));
		var e = await ErrorAsync(deep, async);
		Assert.Null(e.Location);
		Assert.EndsWith("its BOF opens a substream inside a substream inside the sheet's, deeper than substreams nest.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task NamesTheCellTheRowOrTheSheetForDamage(bool async)
	{
		// A cell's byte Excel never writes: the cell; a MulRk whose cells aren't its columns: the row; a Number cut short in a
		// row: the row; the stream's end before the sheet's EOF: the sheet; and a past-the-grid column: the row.
		var boolean = await ErrorAsync(Sheet(Rec(Biff8Type.BoolErr, XlsSheets.BoolErrCell(2, 1, 2, false))), async);
		Assert.Equal(("Data!B3", 3L), (boolean.Location, boolean.LineNumber));
		Assert.EndsWith("its boolean, 2, is not 0 or 1.", boolean.Message);
		Assert.Contains("can't be read at byte ", boolean.Message);
		Assert.Contains(" of the Workbook stream: ", boolean.Message);

		var error = await ErrorAsync(Sheet(Rec(Biff8Type.BoolErr, XlsSheets.BoolErrCell(0, 0, 0x30, true))), async);
		Assert.EndsWith("its error, 0x30, is not one of Excel's.", error.Message);

		var kind = await ErrorAsync(Sheet(Rec(Biff8Type.BoolErr, Concat(XlsSheets.Cell(0, 0, 0), [1, 2]))), async);
		Assert.EndsWith("its BoolErr's kind (fError), 2, is not 0 or 1.", kind.Message);

		var multiple = await ErrorAsync(Sheet(Rec(Biff8Type.MultipleRk, Concat(XlsSheets.MultipleRk(4, 0, (0, 2), (0, 6)).AsSpan(0, 10).ToArray(), UInt16(3)))), async);
		Assert.Equal("Data!5:5", multiple.Location);
		Assert.EndsWith("its MulRk has 6 bytes of cells, which are not 6 each for its columns 0 to 3.", multiple.Message);

		var cut = await ErrorAsync(Sheet(Rec(Biff8Type.Rk, XlsSheets.RkCell(1, 0, 2)), Rec(Biff8Type.Number, XlsSheets.Cell(1, 1, 0))), async);
		Assert.Equal("Data!B2", cut.Location);
		Assert.EndsWith("a Number's value (num) needs 8 bytes, and the record has 0 left.", cut.Message);

		var ended = await ErrorAsync(XlsBook.Substream(XlsBook.Worksheet).AsSpan(0, 20).ToArray(), async);
		Assert.Null(ended.Location);
		Assert.EndsWith("the stream ends before the sheet's EOF.", ended.Message);

		var past = await ErrorAsync(Sheet(Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 256, 2))), async);
		Assert.Equal("Data!1:1", past.Location);
		Assert.EndsWith("it is past the last column, IV.", past.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task KeepsItsFaultAndThrowsItAgain(bool async)
	{
		using var scanner = Open(Sheet(Rec(Biff8Type.BoolErr, XlsSheets.BoolErrCell(0, 0, 9, false))));
		var captured = new Captured(int.MaxValue);
		var first = await Assert.ThrowsAsync<CsvFormatException>(() => Sheets.FillAllAsync(scanner, captured, async));
		var second = await Assert.ThrowsAsync<CsvFormatException>(() => Sheets.FillAllAsync(scanner, captured, async));
		Assert.Same(first, second);
		Assert.Equal(0, scanner.FallbackCells);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChargesWhatAValueHasBeyondItsRecord(bool async)
	{
		// The 100-character shared string from a LabelSst of 14 bytes: 86 more; a MulRk's number from its RkRec's 6 bytes:
		// "12.34" is 5, so nothing; 12 missing rows, 1 each; and row 14's two padding fields, 1 each.
		var sheet = Sheet(Rec(Biff8Type.LabelSst, XlsSheets.SharedCell(0, 0, 2)), Rec(Biff8Type.MultipleRk, XlsSheets.MultipleRk(0, 1, (0, (1234u << 2) | 3), (0, (1u << 2) | 2))), Rec(Biff8Type.Rk, XlsSheets.RkCell(13, 0, 2)));
		var guard = new InflateGuard();
		var budget = new XlsBudget(guard, 1000, Biff8Records.StreamName);
		var (_, error) = await ReadAsync(sheet, async, skipEmptyRows: false, streamBudget: budget);
		Assert.Null(error);
		Assert.Equal(86 + 12 + 2, guard.Total);

		// Past the budget: a limit, naming the stream.
		var small = new XlsBudget(new InflateGuard(), 50, Biff8Records.StreamName);
		var (_, limit) = await ReadAsync(sheet, async, streamBudget: small);
		Assert.Equal("Reading the Workbook stream takes the workbook past ExcelReaderOptions.MaxUncompressedSize (50 bytes uncompressed).", Assert.IsType<InvalidDataException>(limit).Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task WalksToTheMergedRangesAndReadsTheDimension(bool async)
	{
		var sheet = Sheet(
			[Rec(Biff8Type.Dimensions, XlsSheets.Dimensions(1, 9, 0, 3)), Rec(Biff8Type.Rk, XlsSheets.RkCell(1, 0, 2))],
			after: [Rec(Biff8Type.MergeCells, XlsSheets.MergeCells("A2:B3", "C5:C9")), Rec(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Chart)), Rec(Biff8Type.MergeCells, XlsSheets.MergeCells("A1:A2")), Rec(Biff8Type.EndOfFile), Rec(Biff8Type.MergeCells, XlsSheets.MergeCells("E1:F1"))]);
		using (var records = new Biff8Records(new MemoryStream(sheet), 1 << 20, 8))
		{
			var merged = await XlsMergedCells.ReadAsync(records, "Data", 1 << 20, async, CancellationToken.None);
			Assert.Equal(["A2:B3", "C5:C9", "E1:F1"], merged!.Ranges.Select(r => r.ToString()).OrderBy(r => r, StringComparer.Ordinal));
		}

		using (var records = new Biff8Records(new MemoryStream(sheet), 1 << 20, 8))
		{
			Assert.Equal("A2:C9", (await XlsDimension.ReadAsync(records, async, CancellationToken.None))?.ToString());
		}

		// A range past the grid's columns, and none at all.
		var past = Sheet([], after: [Rec(Biff8Type.MergeCells, Patch(XlsSheets.MergeCells("A1:B1"), 8, 256))]);
		using (var records = new Biff8Records(new MemoryStream(past), 1 << 20))
		{
			var e = await Assert.ThrowsAsync<CsvFormatException>(async () => await XlsMergedCells.ReadAsync(records, "Data", 1 << 20, async, CancellationToken.None));
			Assert.EndsWith("a MergeCells' range, rows 0 to 0 and columns 0 to 256 from 0, is past the grid (its columns are 0 to 255).", e.Message);
		}

		using (var records = new Biff8Records(new MemoryStream(Sheet()), 1 << 20))
		{
			Assert.Null(await XlsMergedCells.ReadAsync(records, "Data", 1 << 20, async, CancellationToken.None));
		}

		// Substreams nested deeper than 2: the sheet's damage, as the scanner has it (the review's risk 8).
		var chart = Rec(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Chart));
		var deep = Sheet([chart, chart, Rec(Biff8Type.EndOfFile), Rec(Biff8Type.EndOfFile)], [Rec(Biff8Type.MergeCells, XlsSheets.MergeCells("A1:B1"))]);
		using (var records = new Biff8Records(new MemoryStream(deep), 1 << 20))
		{
			var e = await Assert.ThrowsAsync<CsvFormatException>(async () => await XlsMergedCells.ReadAsync(records, "Data", 1 << 20, async, CancellationToken.None));
			Assert.Equal("Sheet Data can't be read at byte 40 of the Workbook stream: its BOF opens a substream inside a substream inside the sheet's, deeper than substreams nest.", e.Message);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task IgnoresReservedFields(bool async)
	{
		// Reserved bytes and bits set, as a writer may leave them, or leave them unencrypted in an encrypted file (step 8's
		// review: LibreOffice's chart records, Excel's two uninitialized bytes): the BOF's build fields, a Row's, a ColInfo's,
		// a Dimensions', a DefaultRowHeight's and a formula's saved value's and cache's (chn). Each reads as with zeros.
		var bof = Concat(UInt16(Biff8Type.Biff8Version), UInt16(XlsBook.Worksheet), Filled(12));
		var row = XlsSheets.Row(0);
		Filled(4).CopyTo(row, 8);
		row[12] |= 0x08;
		row[13] = 0xA5;
		row[15] |= 0x80;
		var hidden = XlsSheets.Row(1, hidden: true);
		Filled(4).CopyTo(hidden, 8);
		hidden[13] = 0xA5;
		var column = XlsSheets.ColumnInfo(1, 1, 2000, true);
		UInt16(BinaryPrimitives.ReadUInt16LittleEndian(column.AsSpan(8)) | 0xE0F0).CopyTo(column, 8);
		Filled(2).CopyTo(column, 10);
		var dimensions = XlsSheets.Dimensions(0, 2, 0, 3);
		Filled(2).CopyTo(dimensions, 12);
		var rowHeight = XlsSheets.DefaultRowHeight();
		UInt16(0xFFF0).CopyTo(rowHeight, 0);
		var value = XlsSheets.FormulaValue(1, 1);
		value[1] = value[3] = value[4] = value[5] = 0xA5;
		var formula = XlsSheets.FormulaCell(0, 2, value);
		Filled(4).CopyTo(formula, 16);
		var sheet = Concat(
			Rec(Biff8Type.BeginOfFile, bof), Rec(Biff8Type.DefaultRowHeight, rowHeight), Rec(Biff8Type.ColumnInfo, column), Rec(Biff8Type.Dimensions, dimensions),
			Rec(Biff8Type.Row, row), Rec(Biff8Type.Row, hidden), Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 0, (1u << 2) | 2)), Rec(Biff8Type.Rk, XlsSheets.RkCell(0, 1, (2u << 2) | 2)),
			Rec(Biff8Type.Formula, formula), Rec(Biff8Type.Rk, XlsSheets.RkCell(1, 0, (3u << 2) | 2)), Rec(Biff8Type.Window2, new byte[18]), Rec(Biff8Type.EndOfFile));
		var (records, error) = await ReadAsync(sheet, async, skipHiddenRows: true, skipHiddenColumns: true);
		Assert.Null(error);
		Assert.Equal(["1: number:1 | bool:1"], records);
		var (all, _) = await ReadAsync(sheet, async);
		Assert.Equal(["1: number:1 | number:2 | bool:1", "2: number:3 | () | ()"], all);
	}

	/// <summary>The window sizes the scanner reads at.</summary>
	public static TheoryData<int> Windows => new() { Biff8Records.MinimumSize, 13, Biff8Records.DefaultSize };

	/// <summary>A record's bytes.</summary>
	/// <param name="type">The type.</param>
	/// <param name="body">The body.</param>
	/// <returns>The bytes.</returns>
	internal static byte[] Rec(int type, params byte[] body) => XlsBook.Record(type, body);

	/// <summary>A worksheet's substream of records, then its window, then more records, then its <c>EOF</c>.</summary>
	/// <param name="records">The records before the window.</param>
	/// <param name="after">The records after it.</param>
	/// <returns>The substream.</returns>
	internal static byte[] Sheet(byte[][] records, byte[][] after) => XlsBook.Substream(XlsBook.Worksheet, [.. records, Rec(Biff8Type.Window2, new byte[18]), .. after]);

	/// <summary>A worksheet's substream of records, then its window and its <c>EOF</c>.</summary>
	/// <param name="records">The records.</param>
	/// <returns>The substream.</returns>
	internal static byte[] Sheet(params byte[][] records) => Sheet(records, []);

	/// <summary>Opens a scanner over a sheet's substream.</summary>
	/// <param name="sheet">The substream.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="window">The size the window starts at.</param>
	/// <param name="layout">The area, or <see langword="null"/>.</param>
	/// <param name="skipHiddenRows">Whether hidden rows are skipped.</param>
	/// <param name="skipHiddenColumns">Whether hidden columns are skipped.</param>
	/// <param name="streamBudget">The workbook's budget, or <see langword="null"/>.</param>
	/// <param name="strings">The shared strings, or <see langword="null"/> for the tests' own.</param>
	/// <returns>The scanner.</returns>
	internal static XlsSheetScanner Open(
		byte[] sheet, bool skipEmptyRows = true, int window = Biff8Records.DefaultSize, SheetLayout? layout = null, bool skipHiddenRows = false, bool skipHiddenColumns = false,
		XlsBudget? streamBudget = null, SharedStrings? strings = null) =>
		new(new Biff8Records(new SeekableTrickle(sheet, window == Biff8Records.MinimumSize ? 3 : int.MaxValue), 1 << 20, window), "Data", strings ?? Strings, StyleTable.Empty, skipEmptyRows,
			null, streamBudget, layout: layout, skipHiddenRows: skipHiddenRows, skipHiddenColumns: skipHiddenColumns);

	/// <summary>Reads a sheet's substream to its end or its error.</summary>
	/// <param name="sheet">The substream.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="perFill">The records a fill takes.</param>
	/// <param name="window">The size the window starts at.</param>
	/// <param name="layout">The area, or <see langword="null"/>.</param>
	/// <param name="skipHiddenRows">Whether hidden rows are skipped.</param>
	/// <param name="skipHiddenColumns">Whether hidden columns are skipped.</param>
	/// <param name="streamBudget">The workbook's budget, or <see langword="null"/>.</param>
	/// <param name="strings">The shared strings, or <see langword="null"/> for the tests' own.</param>
	/// <returns>The records, described, and the error, if one.</returns>
	internal static async Task<(List<string> Records, Exception? Error)> ReadAsync(
		byte[] sheet, bool async, bool skipEmptyRows = true, int perFill = int.MaxValue, int window = Biff8Records.DefaultSize, SheetLayout? layout = null, bool skipHiddenRows = false,
		bool skipHiddenColumns = false, XlsBudget? streamBudget = null, SharedStrings? strings = null)
	{
		using var scanner = Open(sheet, skipEmptyRows, window, layout, skipHiddenRows, skipHiddenColumns, streamBudget, strings);
		var captured = new Captured(perFill);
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

	/// <summary>Reads a sheet's substream that must fail with the sheet's error.</summary>
	/// <param name="sheet">The substream.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>The error.</returns>
	private static async Task<CsvFormatException> ErrorAsync(byte[] sheet, bool async) => Assert.IsType<CsvFormatException>((await ReadAsync(sheet, async)).Error);

	/// <summary>Bytes of 0xA5, as reserved fields a writer leaves set.</summary>
	/// <param name="count">The bytes.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Filled(int count) => Enumerable.Repeat((byte)0xA5, count).ToArray();

	/// <summary>A body with a 2-byte value put at a place.</summary>
	/// <param name="body">The body.</param>
	/// <param name="at">The place.</param>
	/// <param name="value">The value.</param>
	/// <returns>The body, changed.</returns>
	private static byte[] Patch(byte[] body, int at, int value)
	{
		UInt16(value).CopyTo(body, at);

		return body;
	}

	/// <summary>
	/// A <c>String</c> and its <c>Continue</c>s, with the flags byte a <c>Continue</c> of characters starts with put in:
	/// Latin-1 characters, so 0.
	/// </summary>
	/// <param name="records">The records, as <see cref="XlsBook.Continued"/> cut them.</param>
	/// <returns>The records with the flags bytes.</returns>
	private static byte[] InsertFlags(byte[] records)
	{
		var builder = new BiffBuilder();
		foreach (var (_, type, body) in XlsBook.Records(records))
		{
			builder.Record8(type, type == Biff8Type.Continue ? Concat([0], body) : body);
		}

		return builder.ToArray();
	}
}
