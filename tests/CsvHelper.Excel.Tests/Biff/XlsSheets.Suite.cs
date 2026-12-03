using System.Globalization;
using CsvHelper.Excel.Tests.Sheet.Assembler;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Biff;

// The suite's half of XlsSheets (see XlsSheets.cs): a SheetSpec as an .xls worksheet's substream, the rows written without
// a Row record and the cells written as formulas, and what its cells charge, with xUnit's checks of what BIFF8 can store;
// the benchmarks don't link it.
internal static partial class XlsSheets
{
	/// <summary>
	/// Whether a sheet says in BIFF8 what it says in <c>.xlsx</c>: its rows from 1 to 65,536 (in any order: rows out of order
	/// or repeated are written each <c>Row</c> record before its cells, so the reader refuses them where the <c>.xlsx</c>
	/// does); its cells' columns and its merged ranges in the grid's 256; and its column records' first columns in it.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <returns>Whether it can be written as an <c>.xls</c> sheet that reads as the <c>.xlsx</c> does.</returns>
	public static bool Holds(SheetSpec spec) =>
		spec.Rows.All(row => row.Number >= 1 && row.Number <= GridRows && row.Cells.All(c => c.Column >= 0 && c.Column < GridColumns)) &&
		spec.Columns.All(c => c.First >= 0 && c.First < GridColumns && c.Last >= 0) &&
		spec.Merged.Select(ExcelRange.Parse).All(r => r.LastRow <= GridRows && r.LastColumnIndex < GridColumns);

	/// <summary>
	/// Whether <see cref="Of"/> leaves out a row's <c>Row</c> record: one row in three with cells, where the sheet's default
	/// says what its record would (hidden under a default that hides the rows a sheet lacks, else shown), so that the suite
	/// and the fuzzer read rows without one (recommendation 18) under every reading as the <c>.xlsx</c> reads its rows. Only
	/// in a sheet whose rows are in order: a row repeated is a new row only by its <c>Row</c> record.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="row">The row.</param>
	/// <returns>Whether it has no <c>Row</c> record.</returns>
	public static bool LeavesOutRowRecord(SheetSpec spec, SpecRow row) =>
		row.Cells.Count > 0 && row.Number % 3 == 2 && (row.Hidden || row.Height == 0) == spec.MissingRowsHidden && InOrder(spec);

	/// <summary>Whether a sheet's rows are in order, each once.</summary>
	/// <param name="spec">The sheet.</param>
	/// <returns>Whether they are.</returns>
	public static bool InOrder(SheetSpec spec) => spec.Rows.Zip(spec.Rows.Skip(1), (a, b) => a.Number < b.Number).All(x => x);

	/// <summary>
	/// A sheet as an <c>.xls</c> worksheet's substream, as Excel writes one: <c>BOF</c>; <c>DefaultRowHeight</c> (its
	/// <c>fDyZero</c> for the missing rows hidden); <c>WsBool</c>; <c>DefColWidth</c>; the column records; <c>Dimensions</c>; the
	/// rows in blocks of 32, each block's <c>Row</c> records and then their cells and a <c>DBCell</c>; <c>Window2</c>; then
	/// <c>DxGCol</c> (Excel writes it after the window) when the uncovered columns are hidden, the merged ranges and <c>EOF</c>.
	/// Rows out of order or repeated are written one at a time, each <c>Row</c> record before its cells, and some rows have no
	/// <c>Row</c> record (<see cref="LeavesOutRowRecord"/>).
	/// Numbers are RKs where one holds them (runs of them a <c>MulRk</c>), else <c>Number</c>s; text in the cell is a
	/// <c>Label</c>, or an <c>RString</c>; a shared string a <c>LabelSst</c>; a boolean or an error a <c>BoolErr</c>; a cell
	/// without a value a <c>Blank</c> (runs a <c>MulBlank</c>); and some cells formulas with their saved values
	/// (<see cref="IsFormula"/>), a text's in a <c>String</c> after it. A sheet without rows or the rows' start has no
	/// <c>Dimensions</c>, as its <c>.xlsx</c> has no <c>sheetData</c>.
	/// </summary>
	/// <param name="spec">The sheet, which <see cref="Holds"/>.</param>
	/// <returns>The substream's bytes.</returns>
	public static byte[] Of(SheetSpec spec)
	{
		Assert.True(Holds(spec), "A sheet BIFF8 can't hold.");
		var builder = new BiffBuilder().Record8(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Worksheet))
			.Record8(Biff8Type.DefaultRowHeight, DefaultRowHeight(spec.MissingRowsHidden))
			.Record8(Biff8Type.SheetFlags, UInt16(0x04C1))
			.Record8(Biff8Type.DefaultColumnWidth, UInt16(spec.CharWidthZero ? 0 : 8));
		foreach (var column in spec.Columns)
		{
			builder.Record8(Biff8Type.ColumnInfo, ColumnInfo(column.First, (int)Math.Min(column.Last, ushort.MaxValue), (int)Math.Min(Units(column.Width, 256), ushort.MaxValue), column.Hidden));
		}

		if (spec.RowsStart || spec.Rows.Count > 0)
		{
			var cells = spec.Rows.SelectMany(r => r.Cells).ToList();
			builder.Record8(
				Biff8Type.Dimensions,
				spec.Rows.Count == 0 ? Dimensions(0, 0, 0, 0)
					: Dimensions((int)spec.Rows.Min(r => r.Number) - 1, (int)spec.Rows.Max(r => r.Number), cells.Count == 0 ? 0 : cells.Min(c => c.Column), cells.Count == 0 ? 0 : cells.Max(c => c.Column) + 1));
		}

		var size = InOrder(spec) ? 32 : 1;
		for (var block = 0; block < spec.Rows.Count; block += size)
		{
			var rows = spec.Rows.Skip(block).Take(size).ToList();
			foreach (var row in rows.Where(r => !LeavesOutRowRecord(spec, r)))
			{
				var height = row.Height is { } points ? (int)Math.Min(Units(points, 20), 0x7FFF) : DefaultHeight;
				var first = row.Cells.Count == 0 ? 0 : row.Cells.Min(c => c.Column);
				var after = row.Cells.Count == 0 ? 0 : row.Cells.Max(c => c.Column) + 1;
				builder.Record8(Biff8Type.Row, Row((int)row.Number - 1, first, after, height, row.Hidden, row.Height is not null));
			}

			foreach (var row in rows)
			{
				WriteCells(builder, row, !spec.HasFormulas);
			}

			builder.Record8(Biff8Type.RowBlock, new byte[4 + (2 * rows.Count)]);
		}

		builder.Record8(Biff8Type.Window2, new byte[18]);
		if (spec.UncoveredColumnsHidden)
		{
			builder.Record8(Biff8Type.DefaultWidth, UInt16(0));
		}

		if (spec.Merged.Count > 0)
		{
			builder.Record8(Biff8Type.MergeCells, MergeCells([.. spec.Merged]));
		}

		return builder.Record8(Biff8Type.EndOfFile).ToArray();
	}

	/// <summary>
	/// Whether <see cref="Of"/> writes a cell as a formula with its saved value: one in five of the cells of a number, text, a
	/// boolean or an error, so that the suite and the fuzzer meet formulas' values, a text's <c>String</c> among them; but not
	/// in a sheet with formulas of its own (<see cref="SheetSpec.HasFormulas"/>), which formulas as text read, where such a
	/// cell's <c>=1</c> isn't the <c>.xlsx</c>'s value.
	/// </summary>
	/// <param name="row">The cell's row.</param>
	/// <param name="cell">The cell.</param>
	/// <returns>Whether it is written as a formula.</returns>
	public static bool IsFormula(long row, SpecCell cell) =>
		cell.Kind is SpecKind.Number or SpecKind.Text or SpecKind.Bool or SpecKind.Error && cell.Value.Length > 0 && ((row * 7) + cell.Column) % 5 == 0;

	/// <summary>
	/// Whether any cell of a sheet, as <see cref="Of"/> writes it, has bytes beyond its record, which the reader charges toward
	/// the workbook's uncompressed size: a shared string longer than its 14-byte record, a number's text longer than its
	/// record or its <c>MulRk</c>'s 6 bytes, and the like. An <c>.xlsx</c> cell is longer than its value but for a shared
	/// string, so where none is, the two formats charge alike.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="strings">The shared strings its cells index.</param>
	/// <returns>Whether a cell's value has bytes beyond its record.</returns>
	public static bool ChargesBeyondRecords(SheetSpec spec, SharedStrings strings) =>
		spec.Rows.Any(row => Records(row, !spec.HasFormulas).Any(r => r.Cells.Any(c => ValueLength(c, strings) > r.Length)));

	/// <summary>
	/// What a reader charges a sheet as <see cref="Of"/> writes it beyond what it charges the sheet's <c>.xlsx</c> for the
	/// values a reading decodes, as <see cref="XlsbSheets.ChargeDifference"/> has it for BIFF12: each value's bytes beyond the
	/// bytes it comes from (its record's, a <c>MulRk</c>'s <c>RkRec</c>'s 6, a formula's with its <c>String</c>), less its bytes
	/// beyond its <c>.xlsx</c> cell (a shared string's beyond the cell's XML up to its <c>&lt;/v&gt;</c>).
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="strings">The shared strings its cells index.</param>
	/// <param name="decodes">Whether the reading decodes a cell, in a row.</param>
	/// <returns>The bytes, which can be less than 0.</returns>
	public static long ChargeDifference(SheetSpec spec, SharedStrings strings, Func<long, SpecCell, bool> decodes)
	{
		var difference = 0L;
		foreach (var row in spec.Rows)
		{
			foreach (var (_, _, cells, length) in Records(row, !spec.HasFormulas))
			{
				foreach (var cell in cells.Where(c => decodes(row.Number, c)))
				{
					var value = ValueLength(cell, strings);
					var xml = cell.Kind == SpecKind.Shared ? SheetSpec.ValueEnd(row.Number, cell) : int.MaxValue;
					difference += Math.Max(0, value - length) - Math.Max(0, value - xml);
				}
			}
		}

		return difference;
	}

	/// <summary>
	/// The records <see cref="Of"/> writes for a row's cells, each with the cells it holds and the bytes each cell's value
	/// comes from: a cell's formula (<see cref="SpecFormula"/>) a <c>Formula</c> of its saved number and tokens, after a
	/// group's anchor its <c>ShrFmla</c>.
	/// </summary>
	/// <param name="row">The row.</param>
	/// <param name="disguise">Whether some cells of values are written as formulas (<see cref="IsFormula"/>): not in a sheet with formulas.</param>
	/// <returns>The records: their type, body, and cells with the bytes they're charged against.</returns>
	internal static List<(int Type, byte[] Body, List<SpecCell> Cells, int Length)> Records(SpecRow row, bool disguise = true)
	{
		var records = new List<(int Type, byte[] Body, List<SpecCell> Cells, int Length)>();
		var r = (int)row.Number - 1;
		for (var i = 0; i < row.Cells.Count; i++)
		{
			var cell = row.Cells[i];
			if (cell.Formula is { } own)
			{
				var tokens = own.Anchor is null ? SpecFormulas.Own(own.Text, FormulaLayout.Biff8) : SpecFormulas.Member(own.Anchor, FormulaLayout.Biff8);
				var formulaBody = Concat(Cell(r, cell.Column, cell.Style), FormulaNumber(double.Parse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture)), UInt16(own.Anchor is null ? 0 : 0x0008), UInt32(0), tokens.Parsed());
				records.Add((Biff8Type.Formula, formulaBody, [cell], 4 + formulaBody.Length));
				if (own.Range is not null)
				{
					// ShrFmla: its block (RefU), a reserved byte, its cells' count (cUse), then the formula.
					var block = ExcelRange.Parse(own.Range);
					var uses = (int)Math.Min((long)(block.LastRow - block.FirstRow + 1) * (block.LastColumnIndex - block.FirstColumnIndex + 1), 255);
					records.Add((Biff8Type.SharedFormula, Concat(UInt16(block.FirstRow - 1), UInt16(block.LastRow - 1), [(byte)block.FirstColumnIndex, (byte)block.LastColumnIndex, 0, (byte)uses], SpecFormulas.Shared(own.Text, own.Anchor!, FormulaLayout.Biff8).Parsed()), [], 0));
				}

				continue;
			}

			if (disguise && IsFormula(row.Number, cell))
			{
				var (value, text) = cell.Kind switch
				{
					SpecKind.Number => (FormulaNumber(double.Parse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture)), (byte[]?)null),
					SpecKind.Bool => (FormulaValue(1, cell.Value == "1" ? (byte)1 : (byte)0), null),
					SpecKind.Error => (FormulaValue(2, XlsbSheets.Errors[cell.Value]), null),
					_ => (FormulaValue(0), XlsBook.Record(Biff8Type.String, XlsBook.UnicodeString(cell.Value))),
				};
				var body = FormulaCell(r, cell.Column, value, cell.Style);
				var formula = XlsBook.Record(Biff8Type.Formula, body);
				records.Add((Biff8Type.Formula, Concat(body), [cell], formula.Length + (text?.Length ?? 0)));
				if (text is not null)
				{
					records.Add((-1, text, [], 0));
				}

				continue;
			}

			// A run of RK numbers in consecutive columns is a MulRk, and of cells without a value a MulBlank, as Excel writes them.
			var run = 1;
			while (i + run < row.Cells.Count && row.Cells[i + run].Column == cell.Column + run && SameRun(cell, row.Cells[i + run], row.Number, disguise))
			{
				run++;
			}

			if (run > 1 && IsRk(cell))
			{
				var cells = row.Cells.Skip(i).Take(run).ToList();
				records.Add((Biff8Type.MultipleRk, MultipleRk(r, cell.Column, [.. cells.Select(c => (c.Style, XlsbSheets.Rk(Value(c))!.Value))]), cells, 6));
				i += run - 1;

				continue;
			}

			if (run > 1 && IsBlank(cell))
			{
				var cells = row.Cells.Skip(i).Take(run).ToList();
				records.Add((Biff8Type.MultipleBlank, MultipleBlank(r, cell.Column, [.. cells.Select(c => c.Style)]), cells, 2));
				i += run - 1;

				continue;
			}

			var (type, single) = Single(r, cell, row.Number);
			records.Add((type, single, [cell], 4 + single.Length));
		}

		return records;
	}

	/// <summary>A size in a format's units: 0 stays 0, which hides, and any other at least 1, which doesn't.</summary>
	/// <param name="value">The size: a height in points, a width in characters.</param>
	/// <param name="units">The units in one: 20 twips a point, 256 a character.</param>
	/// <returns>The size in units.</returns>
	private static long Units(double value, int units) => value == 0 ? 0 : Math.Max(1, (long)Math.Round(value * units));

	/// <summary>Writes a row's cells' records.</summary>
	/// <param name="builder">The sheet's records.</param>
	/// <param name="row">The row.</param>
	/// <param name="disguise">Whether some cells of values are written as formulas (<see cref="IsFormula"/>).</param>
	private static void WriteCells(BiffBuilder builder, SpecRow row, bool disguise)
	{
		foreach (var (type, body, _, _) in Records(row, disguise))
		{
			if (type < 0)
			{
				builder.Raw(body);
			}
			else
			{
				builder.Record8(type, body);
			}
		}
	}

	/// <summary>Whether two cells go in one run's record: both numbers an RK holds, or both without a value, and neither a formula.</summary>
	/// <param name="first">The run's first cell.</param>
	/// <param name="next">The next cell.</param>
	/// <param name="row">Their row.</param>
	/// <param name="disguise">Whether some cells of values are written as formulas (<see cref="IsFormula"/>).</param>
	/// <returns>Whether they do.</returns>
	private static bool SameRun(SpecCell first, SpecCell next, long row, bool disguise) =>
		next.Formula is null && !(disguise && IsFormula(row, next)) && ((IsRk(first) && IsRk(next)) || (IsBlank(first) && IsBlank(next)));

	/// <summary>Whether a cell is a number an RK holds.</summary>
	/// <param name="cell">The cell.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsRk(SpecCell cell) => cell.Kind == SpecKind.Number && cell.Value.Length > 0 && XlsbSheets.Rk(Value(cell)) is not null;

	/// <summary>Whether a cell has no value: a <c>Blank</c>'s.</summary>
	/// <param name="cell">The cell.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsBlank(SpecCell cell) => cell.Kind == SpecKind.Empty || (cell.Kind == SpecKind.Number && cell.Value.Length == 0);

	/// <summary>A number cell's value.</summary>
	/// <param name="cell">The cell.</param>
	/// <returns>The number.</returns>
	private static double Value(SpecCell cell)
	{
		var value = double.Parse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
#if !NETFRAMEWORK
		// The reader writes a number's shortest round-trip text, so only such a text says the same in both formats.
		Assert.True(value.ToString("R", CultureInfo.InvariantCulture) == cell.Value, $"A number's text that BIFF8 can't store: {cell.Value}.");
#endif

		return value;
	}

	/// <summary>The record Excel writes for a cell alone.</summary>
	/// <param name="row">The row, from 0.</param>
	/// <param name="cell">The cell.</param>
	/// <param name="number">The row's number, which says whether a text is a <c>Label</c> or an <c>RString</c>.</param>
	/// <returns>The record's type and body.</returns>
	private static (int Type, byte[] Body) Single(int row, SpecCell cell, long number)
	{
		switch (cell.Kind)
		{
			case SpecKind.Number when cell.Value.Length > 0:
			{
				var value = Value(cell);

				return XlsbSheets.Rk(value) is { } rk ? (Biff8Type.Rk, RkCell(row, cell.Column, rk, cell.Style)) : (Biff8Type.Number, NumberCell(row, cell.Column, value, cell.Style));
			}

			case SpecKind.Text:
				return (number + cell.Column) % 3 == 1 ? (Biff8Type.RichString, RichCell(row, cell.Column, cell.Value, 1, cell.Style)) : (Biff8Type.Label, LabelCell(row, cell.Column, cell.Value, cell.Style));
			case SpecKind.Shared:
				return (Biff8Type.LabelSst, SharedCell(row, cell.Column, int.Parse(cell.Value, CultureInfo.InvariantCulture), cell.Style));
			case SpecKind.Bool:
				return (Biff8Type.BoolErr, BoolErrCell(row, cell.Column, cell.Value == "1" ? (byte)1 : (byte)0, false, cell.Style));
			case SpecKind.Error:
				Assert.True(XlsbSheets.Errors.ContainsKey(cell.Value), $"An error BIFF8 has no byte for: {cell.Value}.");

				return (Biff8Type.BoolErr, BoolErrCell(row, cell.Column, XlsbSheets.Errors[cell.Value], true, cell.Style));
			default:
				return (Biff8Type.Blank, Cell(row, cell.Column, cell.Style));
		}
	}

	/// <summary>A cell's value's bytes as a reader writes it: a shared string's text, a number's, an error's, a text's UTF-8; 0 for none.</summary>
	/// <param name="cell">The cell.</param>
	/// <param name="strings">The shared strings.</param>
	/// <returns>The bytes.</returns>
	private static int ValueLength(SpecCell cell, SharedStrings strings) => cell.Kind switch
	{
		SpecKind.Shared when int.TryParse(cell.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var index) && strings.TryGet(index, out var text) => text.Length,
		SpecKind.Text => System.Text.Encoding.UTF8.GetByteCount(cell.Value),
		_ => cell.Value.Length,
	};
}
