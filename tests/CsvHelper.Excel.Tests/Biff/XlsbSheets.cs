using System.Globalization;
using CsvHelper.Excel.Tests.Sheet.Assembler;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Biff;

/// <summary>
/// <see cref="BiffBuilder"/>'s BIFF12 sheets (Phase 10's step 11, recommendation 30): the bodies of a sheet part's records
/// (rows, cells of every kind, column records, the defaults, merged ranges, the dimension), the emitter of a format-neutral
/// <see cref="SheetSpec"/> as an <c>.xlsb</c> worksheet part (<see cref="Of"/>), as Excel writes one, and a table part's
/// records (<see cref="Table"/>).
/// </summary>
internal static class XlsbSheets
{
	/// <summary>The default row height Excel writes, in twips: 14.5 points.</summary>
	public const int DefaultHeight = 290;

	/// <summary><c>dxGCol</c> when the sheet's default width is unset, as Excel writes it: nothing is hidden.</summary>
	public const uint UnsetWidth = uint.MaxValue;

	/// <summary>The BErr bytes of Excel's error texts ([MS-XLSB] 2.5.97.2), and <c>#GETTING_DATA</c>'s.</summary>
	public static readonly IReadOnlyDictionary<string, byte> Errors = new Dictionary<string, byte>
	{
		["#NULL!"] = 0x00,
		["#DIV/0!"] = 0x07,
		["#VALUE!"] = 0x0F,
		["#REF!"] = 0x17,
		["#NAME?"] = 0x1D,
		["#NUM!"] = 0x24,
		["#N/A"] = 0x2A,
		["#GETTING_DATA"] = 0x2B,
	};

	/// <summary>The 8 bytes that start a cell record: its column, and its style in 24 bits.</summary>
	/// <param name="column">The column, from 0.</param>
	/// <param name="style">The style: an index among the cell formats.</param>
	/// <returns>The bytes.</returns>
	public static byte[] Cell(int column, int style) => Concat(Int32(column), UInt32((uint)style & 0xFFFFFF));

	/// <summary>A <c>BrtRowHdr</c>'s body as Excel writes it: the row, a format, a height, the flags, and a span of the columns.</summary>
	/// <param name="row">The row, from 0 (<c>rw</c>).</param>
	/// <param name="height">The height in twips (<c>miyRw</c>): 0 hides the row.</param>
	/// <param name="hidden">Whether <c>fDyZero</c> is set, as Excel hides a row.</param>
	/// <param name="spans">How many column spans follow (<c>ccolspan</c>), each 8 bytes.</param>
	/// <returns>The body.</returns>
	public static byte[] RowHeader(int row, int height = DefaultHeight, bool hidden = false, int spans = 1) =>
		Concat(Int32(row), UInt32(0), UInt16(height), [0, (byte)(hidden ? 0x10 : 0), 0], Int32(spans), new byte[8 * spans]);

	/// <summary>A <c>BrtColInfo</c>'s body: the columns, the width, a format and the flags (<c>fHidden</c>, and <c>fUserSet</c>).</summary>
	/// <param name="first">The first column, from 0.</param>
	/// <param name="last">The last column, from 0.</param>
	/// <param name="width">The width in 256ths of a character (<c>coldx</c>): 0 hides the columns.</param>
	/// <param name="hidden">Whether <c>fHidden</c> is set.</param>
	/// <returns>The body.</returns>
	public static byte[] ColumnInfo(int first, int last, uint width, bool hidden) => Concat(Int32(first), Int32(last), UInt32(width), UInt32(0), UInt16((hidden ? 1 : 0) | 2));

	/// <summary>A <c>BrtWsFmtInfo</c>'s body: the default width, in 256ths and in characters, the default height, the flags, the outline levels.</summary>
	/// <param name="width">The default width (<c>dxGCol</c>): 0 hides the columns no column record covers; <see cref="UnsetWidth"/> for none.</param>
	/// <param name="characters">The default width in characters (<c>cchDefColWidth</c>), which hides nothing at 0.</param>
	/// <param name="missingRowsHidden">Whether <c>fDyZero</c> is set, which hides the rows the file lacks.</param>
	/// <returns>The body.</returns>
	public static byte[] SheetFormat(uint width = UnsetWidth, int characters = 8, bool missingRowsHidden = false) =>
		Concat(UInt32(width), UInt16(characters), UInt16(DefaultHeight), UInt16(missingRowsHidden ? 2 : 0), [0, 0]);

	/// <summary>An <c>RfX</c>: first and last rows, first and last columns, from 0.</summary>
	/// <param name="firstRow">The first row.</param>
	/// <param name="lastRow">The last row.</param>
	/// <param name="firstColumn">The first column.</param>
	/// <param name="lastColumn">The last column.</param>
	/// <returns>The bytes.</returns>
	public static byte[] Area(int firstRow, int lastRow, int firstColumn, int lastColumn) => Concat(Int32(firstRow), Int32(lastRow), Int32(firstColumn), Int32(lastColumn));

	/// <summary>An <c>RfX</c> of a block of cells, such as <c>B2:D5</c>.</summary>
	/// <param name="reference">The block.</param>
	/// <returns>The bytes.</returns>
	public static byte[] Area(string reference)
	{
		var range = ExcelRange.Parse(reference);

		return Area(range.FirstRow - 1, range.LastRow - 1, range.FirstColumnIndex, range.LastColumnIndex);
	}

	/// <summary>A <c>BrtCellRk</c>'s body.</summary>
	/// <param name="column">The column.</param>
	/// <param name="rk">The RK.</param>
	/// <param name="style">The style.</param>
	/// <returns>The body.</returns>
	public static byte[] RkCell(int column, uint rk, int style = 0) => Concat(Cell(column, style), UInt32(rk));

	/// <summary>A <c>BrtCellReal</c>'s (or, with a formula's type, <c>BrtFmlaNum</c>'s value's) body.</summary>
	/// <param name="column">The column.</param>
	/// <param name="value">The number.</param>
	/// <param name="style">The style.</param>
	/// <returns>The body.</returns>
	public static byte[] RealCell(int column, double value, int style = 0) => Concat(Cell(column, style), Double(value));

	/// <summary>A <c>BrtCellIsst</c>'s body.</summary>
	/// <param name="column">The column.</param>
	/// <param name="index">The shared string's index.</param>
	/// <param name="style">The style.</param>
	/// <returns>The body.</returns>
	public static byte[] SharedCell(int column, int index, int style = 0) => Concat(Cell(column, style), Int32(index));

	/// <summary>A <c>BrtCellSt</c>'s body.</summary>
	/// <param name="column">The column.</param>
	/// <param name="text">The text.</param>
	/// <param name="style">The style.</param>
	/// <returns>The body.</returns>
	public static byte[] StringCell(int column, string text, int style = 0) => Concat(Cell(column, style), WideString(text));

	/// <summary>A <c>BrtCellBool</c>'s or <c>BrtCellError</c>'s body: the cell, then a byte.</summary>
	/// <param name="column">The column.</param>
	/// <param name="value">The byte: a boolean's 0 or 1, an error's BErr.</param>
	/// <param name="style">The style.</param>
	/// <returns>The body.</returns>
	public static byte[] ByteCell(int column, byte value, int style = 0) => Concat(Cell(column, style), [value]);

	/// <summary>
	/// A formula cell's body (<c>BrtFmlaString</c>, <c>BrtFmlaNum</c>, <c>BrtFmlaBool</c> or <c>BrtFmlaError</c>): the cell, its
	/// saved value, the flags, and the formula (its tokens, counted, then their extra data, counted).
	/// </summary>
	/// <param name="column">The column.</param>
	/// <param name="value">The saved value's bytes, as the record's type stores it.</param>
	/// <param name="tokens">The formula's tokens.</param>
	/// <param name="style">The style.</param>
	/// <returns>The body.</returns>
	public static byte[] FormulaCell(int column, byte[] value, byte[] tokens, int style = 0) => Concat(Cell(column, style), value, UInt16(0), Int32(tokens.Length), tokens, Int32(0));

	/// <summary>A <c>BrtCellRString</c>'s body: the cell, then a <c>RichStr</c> with rich text runs.</summary>
	/// <param name="column">The column.</param>
	/// <param name="text">The text.</param>
	/// <param name="runs">The rich text runs.</param>
	/// <param name="style">The style.</param>
	/// <returns>The body.</returns>
	public static byte[] RichCell(int column, string text, int runs = 1, int style = 0) => Concat(Cell(column, style), StringItem(text, runs));

	/// <summary>An 8-byte double, little-endian.</summary>
	/// <param name="value">The value.</param>
	/// <returns>The bytes.</returns>
	public static byte[] Double(double value)
	{
		var bytes = new byte[8];
		System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(bytes, BitConverter.DoubleToInt64Bits(value));

		return bytes;
	}

	/// <summary>
	/// The RK of a number, as Excel writes the numbers that fit one ([MS-XLSB] 2.5.122): an integer of 30 bits; a hundredth of
	/// one; a double whose low 34 bits are 0; or a hundredth of such a double; each only when it reads back as the number.
	/// </summary>
	/// <param name="value">The number.</param>
	/// <returns>The RK, or <see langword="null"/> when none holds the number.</returns>
	public static uint? Rk(double value)
	{
		var negativeZero = value == 0 && BitConverter.DoubleToInt64Bits(value) < 0;
		if (!negativeZero && value == Math.Floor(value) && value >= -(1 << 29) && value < (1 << 29))
		{
			return ((uint)(int)value << 2) | 2;
		}

		var hundred = value * 100;
		if (!negativeZero && hundred == Math.Floor(hundred) && hundred >= -(1 << 29) && hundred < (1 << 29) && (int)hundred / 100.0 == value)
		{
			return ((uint)(int)hundred << 2) | 3;
		}

		var bits = (ulong)BitConverter.DoubleToInt64Bits(value);
		if ((bits & 0x3FFFFFFFFUL) == 0)
		{
			return (uint)(bits >> 32);
		}

		var hundredBits = (ulong)BitConverter.DoubleToInt64Bits(hundred);
		if ((hundredBits & 0x3FFFFFFFFUL) == 0 && BitConverter.Int64BitsToDouble((long)hundredBits) / 100 == value)
		{
			return (uint)(hundredBits >> 32) | 1;
		}

		return null;
	}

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
	/// A table part's records as Excel writes them: <c>BrtBeginList</c> (the block, the header and totals rows, the name
	/// and display name), <c>BrtBeginListCols</c>, each column's <c>BrtBeginListCol</c> (its <c>stName</c> and
	/// <c>stCaption</c>) and <c>BrtEndListCol</c>, <c>BrtEndListCols</c>, <c>BrtEndList</c>.
	/// </summary>
	/// <param name="name">The table's name (<c>stName</c>), or <see langword="null"/>.</param>
	/// <param name="displayName">Its display name (<c>stDisplayName</c>), or <see langword="null"/>.</param>
	/// <param name="area">Its block (<c>rfxList</c>): <see cref="Area(string)"/>'s, or bytes of a test's own.</param>
	/// <param name="headerRows">Its header rows (<c>crwHeader</c>).</param>
	/// <param name="totalsRows">Its totals rows (<c>crwTotals</c>).</param>
	/// <param name="columns">Its columns: each one's <c>stName</c> and <c>stCaption</c>, either <see langword="null"/>.</param>
	/// <returns>The records.</returns>
	public static byte[] Table(string? name, string? displayName, byte[] area, int headerRows, int totalsRows, params (string? Name, string? Caption)[] columns)
	{
		var none = UInt32(uint.MaxValue);
		var list = Concat(
			area, Int32(0), Int32(1), Int32(headerRows), Int32(totalsRows), Int32(0), Concat([.. Enumerable.Repeat(none, 6)]), Int32(0), WideString(name), WideString(displayName),
			WideString(null), WideString(null), WideString(null), WideString(null));
		var builder = new BiffBuilder().Record(Biff12Type.BeginList, list).Record(Brt.BeginListCols, Int32(columns.Length));
		for (var i = 0; i < columns.Length; i++)
		{
			var column = Concat(Int32(i + 1), Int32(0), none, none, none, Int32(0), WideString(columns[i].Name), WideString(columns[i].Caption), WideString(null), WideString(null), WideString(null), WideString(null));
			builder.Record(Biff12Type.BeginListColumn, column).Record(Brt.EndListCol);
		}

		return builder.Record(Brt.EndListCols).Record(Brt.EndList).ToArray();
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

	/// <summary>
	/// A short cell record's body from its full record's: without the cell's column, and a short error with the 3 bytes
	/// Excel requires after its error (<c>BrtShortError</c> of 8 bytes).
	/// </summary>
	/// <param name="type">The full record's type.</param>
	/// <param name="body">The full record's body.</param>
	/// <returns>The short record's type and body.</returns>
	public static (int Type, byte[] Body) Short(int type, byte[] body) =>
		(type + Biff12Type.ShortBlank - Biff12Type.CellBlank, type == Biff12Type.CellError ? Concat(body.AsSpan(4).ToArray(), [0, 0, 0]) : body.AsSpan(4).ToArray());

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
