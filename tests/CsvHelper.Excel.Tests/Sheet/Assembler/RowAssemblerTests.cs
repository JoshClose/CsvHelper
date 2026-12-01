using System.Buffers.Binary;
using System.Text;
using CsvHelper.Excel.Tests.Package;
using static CsvHelper.Excel.Tests.Sheet.Assembler.Spec;

namespace CsvHelper.Excel.Tests.Sheet.Assembler;

/// <summary>
/// <see cref="RowAssembler"/>'s own parameters and protocol (Phase 10's step 9): the grid and the part's name in its
/// errors, with the decoder's offsets; the bytes a field has beyond its record; rows read for their definitions; a row
/// started again after the rows missing before it fill the target; what must come before the rows; and the fake format's
/// scanner keeping its fault and reading no further than the rows need.
/// </summary>
public class RowAssemblerTests
{
	/// <summary>The workbook whose budget the tests' charges count toward.</summary>
	private static readonly TestPackage BudgetPackage = TestPackage.Workbook("Data");

	[Fact]
	public void NamesTheGridsRowsAndColumnsInItsErrors()
	{
		var outcome = new AssemblyOutcome(int.MaxValue);
		var target = new OutcomeTarget(outcome);
		var rows = new RowAssembler(SheetGrid.Xls, "Q1 Orders", "the Workbook stream", true, null);

		// The last row and column of an .xls are read; past them, the errors say the grid's.
		outcome.StartFill();
		Assert.Equal(RowFate.Write, rows.StartRow(target, 65536, false, 100));
		Assert.Equal(CellRole.Field, rows.StartCell(target, 255, 104));
		rows.Add(target, "x"u8, SheetCellKind.Text, 10);
		var e = Assert.Throws<CsvFormatException>(() => rows.StartCell(target, 256, 120));
		Assert.Equal("Row 'Q1 Orders'!65536:65536 can't be read at byte 120 of the Workbook stream: it is past the last column, IV.", e.Message);
		Assert.Equal("'Q1 Orders'!65536:65536", e.Location);
		Assert.Equal(65536, e.LineNumber);

		var past = new RowAssembler(SheetGrid.Xls, "Data", "the Workbook stream", true, null);
		e = Assert.Throws<CsvFormatException>(() => past.StartRow(target, 65537, false, 7));
		Assert.Equal("Sheet Data can't be read at byte 7 of the Workbook stream: its row number, 65537, is not one of a sheet's (1 to 65536).", e.Message);
		Assert.Null(e.Location);

		// Cells out of order name the cell, with the offset given.
		var order = new RowAssembler(SheetGrid.Xlsx, "Data", FakeFormat.PartName, true, null);
		Assert.Equal(RowFate.Write, order.StartRow(target, 3, false, 0));
		order.StartCell(target, 4, 10);
		e = Assert.Throws<CsvFormatException>(() => order.StartCell(target, 2, 30));
		Assert.Equal($"Cell Data!C3 can't be read at byte 30 of {FakeFormat.PartName}: it is not after the cell before it, E3: a row's cells must be in column order.", e.Message);
	}

	[Fact]
	public void ClampsColumnsToTheGrid()
	{
		// An .xls ColInfo's last column of 256, one past the grid, hides up to IV.
		var outcome = new AssemblyOutcome(int.MaxValue);
		var target = new OutcomeTarget(outcome);
		var rows = new RowAssembler(SheetGrid.Xls, "Data", "the Workbook stream", true, null, skipHiddenColumns: true);
		rows.SetColumnsHidden(1, 256, true, 0);
		outcome.StartFill();
		Assert.Equal(RowFate.Write, rows.StartRow(target, 1, false, 0));
		Assert.Equal(CellRole.Field, rows.StartCell(target, 0, 0));
		rows.Add(target, "a"u8, SheetCellKind.Text, 10);
		Assert.Equal(CellRole.NotField, rows.StartCell(target, 1, 0));
		Assert.Equal(CellRole.NotField, rows.StartCell(target, 255, 0));
		Assert.True(rows.EndRow(target));
		Assert.Equal(1, rows.Layout!.Width);
		Assert.Equal(255, rows.Layout.LastColumn);

		// One starting past the grid, or ending before its start, is the sheet's error at the record, in the grid's words:
		// an .xlsx col's, or a binary record's when it is named; unread, and unchecked, when hidden columns aren't skipped.
		var cases = new (int First, int Last, string Detail, string Binary)[]
		{
			(256, 300, "the attribute min=\"257\" is not a column's number (1 to 256)", "a ColInfo's first column (colFirst), 256, is not one of the grid's (0 to 255)"),
			(-1, 2, "the attribute min=\"0\" is not a column's number (1 to 256)", "a ColInfo's first column (colFirst), -1, is not one of the grid's (0 to 255)"),
			(
				int.MaxValue, int.MaxValue, "the attribute min=\"2147483648\" is not a column's number (1 to 256)",
				"a ColInfo's first column (colFirst), 2147483647, is not one of the grid's (0 to 255)"
			),
			(3, 2, "a col's max, 3, is before its min, 4", "a ColInfo's last column (colLast), 2, is before its first, 3"),
			(0, int.MinValue, "a col's max, -2147483647, is before its min, 1", "a ColInfo's last column (colLast), -2147483648, is before its first, 0"),
		};

		foreach (var (first, last, detail, binary) in cases)
		{
			var skipping = new RowAssembler(SheetGrid.Xls, "Data", "the Workbook stream", true, null, skipHiddenColumns: true);
			var e = Assert.Throws<CsvFormatException>(() => skipping.SetColumnsHidden(first, last, true, 1234));
			Assert.Equal($"Sheet Data can't be read at byte 1234 of the Workbook stream: {detail}.", e.Message);
			var named = new RowAssembler(SheetGrid.Xls, "Data", "the Workbook stream", true, null, skipHiddenColumns: true);
			e = Assert.Throws<CsvFormatException>(() => named.SetColumnsHidden(first, last, true, 1234, "a ColInfo"));
			Assert.Equal($"Sheet Data can't be read at byte 1234 of the Workbook stream: {binary}.", e.Message);
			new RowAssembler(SheetGrid.Xls, "Data", "the Workbook stream", true, null).SetColumnsHidden(first, last, true, 1234);
		}
	}

	[Fact]
	public async Task ChargesTheBytesAFieldHasBeyondItsRecord()
	{
		using var archive = await BudgetPackage.OpenAsync(false);
		var start = archive.Guard.Total;
		using var budget = new LimitedReadStream(new MemoryStream(), archive, FakeFormat.PartName, long.MaxValue, start + 1000);
		var outcome = new AssemblyOutcome(int.MaxValue);
		var target = new OutcomeTarget(outcome);
		var rows = new RowAssembler(SheetGrid.Xlsx, "Data", FakeFormat.PartName, true, budget, mergedCells: Merged("D1:E1"));
		outcome.StartFill();
		Assert.Equal(RowFate.Write, rows.StartRow(target, 1, false, 0));

		// A 14-byte record of a 100-byte string, as an .xlsb BrtCellIsst or an .xls LabelSst: 86 beyond it.
		rows.StartCell(target, 0, 0);
		rows.Add(target, Encoding.UTF8.GetBytes(new string('x', 100)), SheetCellKind.Text, 14);
		Assert.Equal(86, archive.Guard.Total - start);

		// A number of 24 bytes from a 16-byte record: 8; no more than its record, nothing.
		rows.StartCell(target, 1, 0);
		"-1.2345678901234567E-300"u8.CopyTo(rows.FieldSpan(target, 24));
		rows.Commit(target, 24, SheetCellKind.Number, 16);
		Assert.Equal(94, archive.Guard.Total - start);
		rows.StartCell(target, 2, 0);
		rows.Add(target, "short"u8, SheetCellKind.Text, 16);
		Assert.Equal(94, archive.Guard.Total - start);

		// A merged range's top-left cell is charged its bytes beyond its record too, and its fill its bytes.
		Assert.Equal(CellRole.Capture, rows.StartCell(target, 3, 0));
		rows.Add(target, "0123456789"u8, SheetCellKind.Text, 4);
		Assert.True(rows.EndRow(target));
		Assert.Equal(94 + 6 + 10, archive.Guard.Total - start);
		Assert.Equal(["1: " + new string('x', 100) + " | number:-1.2345678901234567E-300 | short | 0123456789 | 0123456789"], outcome.Records.Select(r => r.ToString()));
	}

	[Fact]
	public async Task ChargesAnEmptyFillOneByte()
	{
		// A top-left cell whose value is empty text (in .xlsx, a reference that decodes to nothing): each other fill counts 1.
		using var archive = await BudgetPackage.OpenAsync(false);
		var start = archive.Guard.Total;
		using var budget = new LimitedReadStream(new MemoryStream(), archive, FakeFormat.PartName, long.MaxValue, start + 1000);
		var outcome = new AssemblyOutcome(int.MaxValue);
		var target = new OutcomeTarget(outcome);
		var rows = new RowAssembler(SheetGrid.Xlsx, "Data", FakeFormat.PartName, true, budget, mergedCells: Merged("A1:C1"));
		outcome.StartFill();
		Assert.Equal(RowFate.Write, rows.StartRow(target, 1, false, 0));
		Assert.Equal(CellRole.Capture, rows.StartCell(target, 0, 0));
		rows.Add(target, default, SheetCellKind.Empty, 10);
		Assert.True(rows.EndRow(target));
		Assert.Equal(2, archive.Guard.Total - start);
		Assert.Equal(["1: () | () | ()"], outcome.Records.Select(r => r.ToString()));
	}

	[Fact]
	public void BeginsTheRowsAtTheirEnd()
	{
		// A sheet without rows, whose decoder begins none (BIFF8 has no rows' start): the rows' end writes the held record.
		var outcome = new AssemblyOutcome(int.MaxValue);
		var target = new OutcomeTarget(outcome);
		var rows = new RowAssembler(SheetGrid.Xls, "Data", "the Workbook stream", true, null, skipHiddenColumns: true);
		rows.HoldFirstRecord(HeldRecord.Names(["Id", "Secret", "Name"], 0, 3, 1));
		rows.SetColumnsHidden(1, 1, true, 0);
		outcome.StartFill();
		Assert.True(rows.End(target));
		Assert.Equal(["1: Id | Name"], outcome.Records.Select(r => r.ToString()));
	}

	[Fact]
	public void ReadsRowsThatAreNoRecordsForTheirDefinitions()
	{
		// When formulas read as text, a row above the area or hidden is read (its cells no fields), and no record.
		var outcome = new AssemblyOutcome(int.MaxValue);
		var target = new OutcomeTarget(outcome);
		var rows = new RowAssembler(SheetGrid.Xlsx, "Data", FakeFormat.PartName, true, null, SheetLayout.Of(ExcelRange.Parse("A3:B9")), skipHiddenRows: true, readsDefinitions: true);
		outcome.StartFill();
		Assert.Equal(RowFate.ReadUnwritten, rows.StartRow(target, 1, false, 0));
		Assert.Equal(CellRole.NotField, rows.StartCell(target, 0, 0));
		Assert.True(rows.EndRow(target));
		Assert.Equal(RowFate.Write, rows.StartRow(target, 3, false, 0));
		Assert.Equal(CellRole.Field, rows.StartCell(target, 0, 0));
		rows.Add(target, "a"u8, SheetCellKind.Text, 10);
		Assert.True(rows.EndRow(target));
		Assert.Equal(RowFate.ReadUnwritten, rows.StartRow(target, 4, true, 0));
		Assert.Equal(CellRole.NotField, rows.StartCell(target, 0, 0));
		Assert.True(rows.EndRow(target));
		Assert.Equal(RowFate.Below, rows.StartRow(target, 10, false, 0));
		Assert.True(rows.End(target));
		Assert.Equal(["3: a"], outcome.Records.Select(r => r.ToString()));

		// Without them, those rows are skipped.
		var plain = new RowAssembler(SheetGrid.Xlsx, "Data", FakeFormat.PartName, true, null, SheetLayout.Of(ExcelRange.Parse("A3:B9")), skipHiddenRows: true);
		Assert.Equal(RowFate.Skip, plain.StartRow(target, 1, false, 0));
		Assert.Equal(RowFate.Skip, plain.StartRow(target, 4, true, 0));
	}

	[Fact]
	public void StartsARowAgainAfterTheMissingRowsFillTheTarget()
	{
		// A record a fill: the missing rows before row 4 each end a fill, and the row starts again after them.
		var outcome = new AssemblyOutcome(1);
		var target = new OutcomeTarget(outcome);
		var rows = new RowAssembler(SheetGrid.Xlsx, "Data", FakeFormat.PartName, false, null);
		rows.HoldFirstRecord(HeldRecord.Names(["h"], 0, 1, 0));
		outcome.StartFill();
		Assert.Equal(RowFate.Full, rows.StartRow(target, 1, false, 0));
		outcome.EndFill(true);
		outcome.StartFill();
		Assert.Equal(RowFate.Write, rows.StartRow(target, 1, false, 0));
		Assert.False(rows.EndRow(target));
		outcome.EndFill(true);
		for (var missing = 2; missing <= 3; missing++)
		{
			outcome.StartFill();
			Assert.Equal(RowFate.Full, rows.StartRow(target, 4, false, 0));
			outcome.EndFill(true);
		}

		outcome.StartFill();
		Assert.Equal(RowFate.Write, rows.StartRow(target, 4, false, 0));
		rows.StartCell(target, 0, 0);
		rows.Add(target, "d"u8, SheetCellKind.Text, 10);
		Assert.False(rows.EndRow(target));
		outcome.EndFill(true);
		outcome.StartFill();
		Assert.True(rows.End(target));
		outcome.EndFill(false);
		Assert.Equal(["0: h", "1: ()", "2: ()", "3: ()", "4: d"], outcome.Records.Select(r => r.ToString()));
	}

	[Fact]
	public void RefusesWhatComesAfterItsTime()
	{
		var outcome = new AssemblyOutcome(int.MaxValue);
		var target = new OutcomeTarget(outcome);
		var rows = new RowAssembler(SheetGrid.Xlsx, "Data", FakeFormat.PartName, true, null, skipHiddenColumns: true, skipHiddenRows: true);
		outcome.StartFill();
		Assert.True(rows.BeginRows(target));
		Assert.Throws<InvalidOperationException>(() => rows.SetColumnsHidden(0, 1, true, 0));
		Assert.Throws<InvalidOperationException>(() => rows.SetUncoveredColumnsHidden(true));
		Assert.Throws<InvalidOperationException>(() => rows.SetMissingRowsHidden(true));

		// A row started must end before the next starts, or the rows end: a decoder's bug, which would drop the row.
		Assert.Equal(RowFate.Write, rows.StartRow(target, 1, false, 0));
		Assert.Throws<InvalidOperationException>(() => rows.StartRow(target, 2, false, 0));
		Assert.Throws<InvalidOperationException>(() => rows.End(target));
		Assert.True(rows.EndRow(target));
		Assert.Equal(RowFate.Write, rows.StartRow(target, 2, false, 0));
		Assert.True(rows.EndRow(target));

		// Rows skipped, below the area or full aren't started, so nothing is left to end.
		Assert.Equal(RowFate.Skip, rows.StartRow(target, 3, true, 0));
		Assert.Equal(RowFate.Write, rows.StartRow(target, 4, false, 0));
		Assert.True(rows.EndRow(target));
		Assert.True(rows.End(target));
		Assert.Throws<InvalidOperationException>(() => rows.StartRow(target, 5, false, 0));
		Assert.True(rows.End(target));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task KeepsItsFault(bool async)
	{
		var bytes = Rows(Row(2, "A"), Row(1, "A")).Fake();
		using var sheet = Open(bytes, CellReading.Default);
		var target = new OutcomeTarget(new AssemblyOutcome(int.MaxValue));
		var first = await Record.ExceptionAsync(async () => _ = async ? await sheet.FillAsync(target, CancellationToken.None) : sheet.Fill(target));
		var second = await Record.ExceptionAsync(async () => _ = async ? await sheet.FillAsync(target, CancellationToken.None) : sheet.Fill(target));

		var e = Assert.IsType<CsvFormatException>(first);
		Assert.Same(first, second);

		// At the second row's record, in the fake part.
		Assert.Equal($"Row Data!1:1 can't be read at byte {RecordOffsets(bytes, FakeFormat.Row)[1]} of {FakeFormat.PartName}: it is not after the row before it, 2: rows must be in order.", e.Message);
		Assert.Equal(0, sheet.FallbackCells);
	}

	[Fact]
	public async Task ReadsNothingAfterTheRowsItNeeds()
	{
		// A byte a read: the rows' end, or the first row below the area, is the last record read.
		var spec = Rows([.. Enumerable.Range(1, 3).Select(r => Row(r, "AB")), .. Enumerable.Range(5, 1000).Select(r => Row(r, "AB"))]);
		var bytes = spec.Fake();
		var rows = RecordOffsets(bytes, FakeFormat.Row);
		foreach (var (reading, records, end) in new[] { (CellReading.Area("A1:B4"), 3, rows[3] + FakeFormat.HeaderSize + 9), (CellReading.Default, 1003, RecordOffsets(bytes, FakeFormat.EndRows)[0] + FakeFormat.HeaderSize) })
		{
			var stream = new TrickleStream(bytes);
			var outcome = new AssemblyOutcome(int.MaxValue);
			using (var sheet = Open(stream, reading))
			{
				await Assembled.FillAllAsync(sheet, outcome, false);
			}

			Assert.Equal(records, outcome.Records.Count);
			Assert.InRange(stream.Delivered, 0, end);
		}

		// What follows the row below the area, even what can't be read, isn't read.
		var cut = Rows(Row(1, "A"), Row(5, "A")).Fake();
		var garbage = cut.Take(RecordOffsets(cut, FakeFormat.Row)[1] + 14).Concat(new byte[] { FakeFormat.Cell, 0xFF, 0xFF, 0xFF, 0x7F }).ToArray();
		var read = new AssemblyOutcome(int.MaxValue);
		using (var sheet = Open(garbage, CellReading.Area("A1:A4")))
		{
			await Assembled.FillAllAsync(sheet, read, false);
		}

		Assert.Equal(["1: A1"], read.Records.Select(r => r.ToString()));
	}

	[Fact]
	public async Task FailsAtAPartThatEndsEarly()
	{
		var bytes = Rows(Row(1, "AB")).Fake();
		var cases = new (byte[] Bytes, string Detail)[]
		{
			(bytes.Take(bytes.Length - FakeFormat.HeaderSize).ToArray(), "it ends before its rows end"),
			(bytes.Take(bytes.Length - 8).ToArray(), "it ends inside a record"),
		};

		foreach (var (part, detail) in cases)
		{
			using var sheet = Open(part, CellReading.Default);
			var e = await Assert.ThrowsAsync<CsvFormatException>(() => Assembled.FillAllAsync(sheet, new AssemblyOutcome(int.MaxValue), true));
			Assert.EndsWith($"of {FakeFormat.PartName}: {detail}.", e.Message);
		}
	}

	/// <summary>A fake sheet's scanner over its bytes, read whole.</summary>
	/// <param name="bytes">The sheet's bytes.</param>
	/// <param name="reading">The reading.</param>
	/// <returns>The scanner.</returns>
	private static FakeSheetScanner Open(byte[] bytes, CellReading reading) => Open(new MemoryStream(bytes), reading);

	/// <summary>A fake sheet's scanner over a stream.</summary>
	/// <param name="stream">The sheet's bytes.</param>
	/// <param name="reading">The reading.</param>
	/// <returns>The scanner.</returns>
	private static FakeSheetScanner Open(Stream stream, CellReading reading) => new(
		stream, FakeFormat.PartName, "Data", SharedStrings.Empty, reading.Styles, true, null, reading.ErrorCells, reading.Layout, reading.SkipHiddenRows, reading.SkipHiddenColumns, null,
		reading.Formatter, Assembled.MaxSize);

	/// <summary>The offsets of a fake sheet's records of a type.</summary>
	/// <param name="bytes">The sheet's bytes.</param>
	/// <param name="type">The records' type.</param>
	/// <returns>The offsets, in order.</returns>
	private static List<int> RecordOffsets(byte[] bytes, byte type)
	{
		var offsets = new List<int>();
		for (var at = 0; at < bytes.Length; at += FakeFormat.HeaderSize + BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(at + 1)))
		{
			if (bytes[at] == type)
			{
				offsets.Add(at);
			}
		}

		return offsets;
	}

	/// <summary>Merged ranges, as a sheet's are found.</summary>
	/// <param name="refs">The ranges' references.</param>
	/// <returns>The ranges.</returns>
	private static MergedCells Merged(params string[] refs) =>
		SyncOrAsync.Result(FakeFormat.FindMergedCellsAsync(new MemoryStream(Rows().WithMerged(refs).Fake()), FakeFormat.PartName, "Data", Assembled.MaxSize, false, CancellationToken.None))!;
}
