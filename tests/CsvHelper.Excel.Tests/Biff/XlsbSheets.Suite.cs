using System.Globalization;
using CsvHelper.Excel.Tests.Sheet.Assembler;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Biff;

// The suite's half of XlsbSheets (see XlsbSheets.cs): a SheetSpec as an .xlsb worksheet part, the short records' rule, and
// what its cells charge, with xUnit's checks of what BIFF12 can store; the benchmarks don't link it.
internal static partial class XlsbSheets
{
	/// <summary>
	/// A sheet as an <c>.xlsb</c> worksheet part, as Excel writes one: <c>BrtBeginSheet</c>; <c>BrtWsFmtInfo</c> with the
	/// defaults; the column records; the rows' start; each row after an alternate-content block of <c>BrtRwDescent</c>, its
	/// <c>BrtRowHdr</c> (a custom height in twips, its hidden flag as <c>fDyZero</c>) and its cells; the rows' end; the merged
	/// ranges; <c>BrtEndSheet</c>. Numbers are RKs where one holds them, else doubles; text in the cell is <c>BrtCellSt</c>; a
	/// cell without a value <c>BrtCellBlank</c>; and some cells that follow the cell before them their short records
	/// (<see cref="IsShort"/>), which no writer is known to write but Excel reads. A sheet without rows or the rows' start has
	/// neither the rows' start nor their end, as its <c>.xlsx</c> has no <c>sheetData</c>.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <returns>The part's bytes.</returns>
	public static byte[] Of(SheetSpec spec)
	{
		var builder = new BiffBuilder().Record(Biff12Type.BeginSheet).Record(Biff12Type.SheetFormat, SheetFormat(
			spec.UncoveredColumnsHidden ? 0 : UnsetWidth, spec.CharWidthZero ? 0 : 8, spec.MissingRowsHidden));
		if (spec.Columns.Count > 0)
		{
			builder.Record(Brt.BeginColInfos);
			foreach (var column in spec.Columns)
			{
				builder.Record(Biff12Type.ColumnInfo, ColumnInfo(column.First, column.Last, Units(column.Width, 256), column.Hidden));
			}

			builder.Record(Brt.EndColInfos);
		}

		var hasRows = spec.RowsStart || spec.Rows.Count > 0;
		if (hasRows)
		{
			builder.Record(Biff12Type.BeginSheetData);
		}

		foreach (var row in spec.Rows)
		{
			builder.Record(Biff12Type.AlternateBegin, [1, 0, 2, 0x0E, 0, 0x80]).Record(Brt.RwDescent, UInt16(7)).Record(Biff12Type.AlternateEnd);
			var height = row.Height is { } points ? (int)Math.Min(Units(points, 20), 0xFFFF) : DefaultHeight;
			builder.Record(Biff12Type.RowHeader, RowHeader(unchecked((int)(row.Number - 1)), height, row.Hidden));
			for (var i = 0; i < row.Cells.Count; i++)
			{
				WriteCell(builder, row.Cells[i], IsShort(row, i));
			}
		}

		if (hasRows)
		{
			builder.Record(Biff12Type.EndSheetData);
		}

		if (spec.Merged.Count > 0)
		{
			builder.Record(Biff12Type.BeginMergeCells, Int32(spec.Merged.Count));
			foreach (var range in spec.Merged)
			{
				builder.Record(Biff12Type.MergeCell, Area(range));
			}

			builder.Record(Biff12Type.EndMergeCells);
		}

		return builder.Record(Biff12Type.EndSheet).ToArray();
	}

	/// <summary>
	/// Whether any cell of a sheet, as <see cref="Of"/> writes it, has bytes beyond its record, which the reader charges toward
	/// the workbook's uncompressed size: a shared string longer than its 14-byte record, a number's text longer than its RK's
	/// or double's record, an error's text longer than its record, or text whose UTF-8 is longer than its UTF-16 record. An
	/// <c>.xlsx</c> cell is longer than its value but for a shared string, so where none is, the two formats charge alike.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="strings">The shared strings its cells index.</param>
	/// <returns>Whether a cell's value has bytes beyond its record.</returns>
	public static bool ChargesBeyondRecords(SheetSpec spec, SharedStrings strings)
	{
		foreach (var row in spec.Rows)
		{
			for (var i = 0; i < row.Cells.Count; i++)
			{
				var (value, record) = ValueAndRecord(row, i, strings);
				if (value > record)
				{
					return true;
				}
			}
		}

		return false;
	}

	/// <summary>
	/// What a reader charges a sheet as <see cref="Of"/> writes it beyond what it charges the sheet's <c>.xlsx</c> for the
	/// values a reading decodes: each value's bytes beyond its record, less its bytes beyond its <c>.xlsx</c> cell (a shared
	/// string's beyond the cell's XML up to its <c>&lt;/v&gt;</c>; no other value is longer than its XML). Gaps, padding,
	/// missing rows and fills charge alike, so the BIFF12 total is the <c>.xlsx</c>'s plus this.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="strings">The shared strings its cells index.</param>
	/// <param name="decodes">Whether the reading decodes a cell, in a row: not one outside its area, or covered by a merged range it fills.</param>
	/// <returns>The bytes, which can be less than 0.</returns>
	public static long ChargeDifference(SheetSpec spec, SharedStrings strings, Func<long, SpecCell, bool> decodes)
	{
		var difference = 0L;
		foreach (var row in spec.Rows)
		{
			for (var i = 0; i < row.Cells.Count; i++)
			{
				var cell = row.Cells[i];
				if (!decodes(row.Number, cell))
				{
					continue;
				}

				var (value, record) = ValueAndRecord(row, i, strings);
				var xml = cell.Kind == SpecKind.Shared ? SheetSpec.ValueEnd(row.Number, cell) : int.MaxValue;
				difference += Math.Max(0, value - record) - Math.Max(0, value - xml);
			}
		}

		return difference;
	}

	/// <summary>
	/// A cell's value as a reader writes it, and its record as <see cref="Of"/> writes it, full or short: a shared string's
	/// text, a number's text against its RK's or double's record, an error's text, text's UTF-8 against its UTF-16 record; 0
	/// for a value without bytes.
	/// </summary>
	/// <param name="row">The cell's row.</param>
	/// <param name="index">The cell's index in the row.</param>
	/// <param name="strings">The shared strings.</param>
	/// <returns>The value's bytes, and the record's, its header's included.</returns>
	private static (int Value, int Record) ValueAndRecord(SpecRow row, int index, SharedStrings strings)
	{
		var cell = row.Cells[index];
		var (value, body) = cell.Kind switch
		{
			SpecKind.Shared when int.TryParse(cell.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var shared) && strings.TryGet(shared, out var text)
				=> (text.Length, 12),
			SpecKind.Number when cell.Value.Length > 0 => (cell.Value.Length, Rk(double.Parse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture)) is null ? 16 : 12),
			SpecKind.Error => (cell.Value.Length, 9),
			SpecKind.Text => (System.Text.Encoding.UTF8.GetByteCount(cell.Value), 12 + (2 * cell.Value.Length)),
			_ => (0, 0),
		};

		// A short record has no column, and a short error 3 bytes more after its error.
		if (value > 0 && IsShort(row, index))
		{
			body -= cell.Kind == SpecKind.Error ? 1 : 4;
		}

		return (value, Header(Biff12Type.CellBlank, body).Length + body);
	}

	/// <summary>A size in a format's units: 0 stays 0, which hides, and any other at least 1, which doesn't.</summary>
	/// <param name="value">The size: a height in points, a width in characters.</param>
	/// <param name="units">The units in one: 20 twips a point, 256 a character.</param>
	/// <returns>The size in units.</returns>
	private static uint Units(double value, int units) => value == 0 ? 0 : (uint)Math.Max(1, Math.Round(value * units));

	/// <summary>
	/// Whether <see cref="Of"/> writes a row's cell as a short record, without its column (decision 32 as built): two in
	/// three of the cells that follow the cell before them in the row, one column on, so that the suite and the fuzzer meet
	/// both forms, runs of short cells and full cells after short ones. A row's first cell is never short.
	/// </summary>
	/// <param name="row">The row.</param>
	/// <param name="index">The cell's index in the row.</param>
	/// <returns>Whether it is written short.</returns>
	public static bool IsShort(SpecRow row, int index) =>
		index > 0 && row.Cells[index].Formula is null && row.Cells[index].Column == unchecked(row.Cells[index - 1].Column + 1) && (row.Number + row.Cells[index].Column) % 3 != 0;

	/// <summary>Writes a cell of a <see cref="SheetSpec"/> as the record Excel writes for its value, or as its short record.</summary>
	/// <param name="builder">The sheet's records.</param>
	/// <param name="cell">The cell.</param>
	/// <param name="shortForm">Whether it is written short (<see cref="IsShort"/>).</param>
	private static void WriteCell(BiffBuilder builder, SpecCell cell, bool shortForm)
	{
		if (cell.Formula is { } formula)
		{
			// A formula's record (BrtFmlaNum: its saved number, grbitFlags, the formula); after a group's anchor, its BrtShrFmla.
			var tokens = formula.Anchor is null ? SpecFormulas.Own(formula.Text, FormulaLayout.Biff12) : SpecFormulas.Member(formula.Anchor, FormulaLayout.Biff12);
			var value = double.Parse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
			builder.Record(Biff12Type.FormulaNumber, Concat(Cell(cell.Column, cell.Style), Double(value), UInt16(0), tokens.Parsed()));
			if (formula.Range is not null)
			{
				builder.Record(Biff12Type.SharedFormula, Concat(Area(formula.Range), SpecFormulas.Shared(formula.Text, formula.Anchor!, FormulaLayout.Biff12).Parsed()));
			}

			return;
		}

		var (type, body) = FullRecord(cell);
		if (shortForm)
		{
			(type, body) = Short(type, body);
		}

		builder.Record(type, body);
	}

	/// <summary>The full record Excel writes for a cell of a <see cref="SheetSpec"/>.</summary>
	/// <param name="cell">The cell.</param>
	/// <returns>The record's type and body.</returns>
	private static (int Type, byte[] Body) FullRecord(SpecCell cell)
	{
		switch (cell.Kind)
		{
			case SpecKind.Number when cell.Value.Length > 0:
			{
				var value = double.Parse(cell.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
#if !NETFRAMEWORK
				// The reader writes a number's shortest round-trip text, so only such a text says the same in both formats.
				Assert.True(value.ToString("R", CultureInfo.InvariantCulture) == cell.Value, $"A number's text that BIFF12 can't store: {cell.Value}.");
#endif

				return Rk(value) is { } rk ? (Biff12Type.CellRk, RkCell(cell.Column, rk, cell.Style)) : (Biff12Type.CellReal, RealCell(cell.Column, value, cell.Style));
			}

			case SpecKind.Text:
				return (Biff12Type.CellString, StringCell(cell.Column, cell.Value, cell.Style));
			case SpecKind.Shared:
				return (Biff12Type.CellIsst, SharedCell(cell.Column, int.Parse(cell.Value, CultureInfo.InvariantCulture), cell.Style));
			case SpecKind.Bool:
				return (Biff12Type.CellBool, ByteCell(cell.Column, cell.Value == "1" ? (byte)1 : (byte)0, cell.Style));
			case SpecKind.Error:
				Assert.True(Errors.ContainsKey(cell.Value), $"An error BIFF12 has no byte for: {cell.Value}.");

				return (Biff12Type.CellError, ByteCell(cell.Column, Errors[cell.Value], cell.Style));
			default:
				// A number without a value, as the .xlsx's <v></v>, and a cell without one.
				return (Biff12Type.CellBlank, Cell(cell.Column, cell.Style));
		}
	}
}
