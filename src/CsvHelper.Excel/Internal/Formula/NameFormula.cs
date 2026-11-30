using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;

namespace CsvHelper.Excel;

/// <summary>
/// The text of a defined name's formula before the formula decompiler (Phase 10's decision 23): a minimal renderer of the
/// one-token formulas a name most often is, giving the text an <c>.xlsx</c> of the same workbook holds, so that a name of a
/// block of cells reads (<see cref="ExcelDefinedName"/> parses the text) from the first step that lists names. Its tokens
/// are BIFF12's ([MS-XLSB] 2.5.98); step 12 adds BIFF8's layout, and step 15's decompiler takes over the rest.
/// </summary>
/// <remarks>
/// <para>
/// <b>What it renders.</b> A formula of exactly one token:
/// <list type="bullet">
/// <item>a 3-D reference to a cell or a block (<c>PtgRef3d</c>, <c>PtgArea3d</c>) of the workbook's own sheets, with its
/// <c>$</c>s, its sheet or range of sheets quoted as Excel quotes them (<c>Report!$B$4:$G$15</c>,
/// <c>Tables:Filtered!$A$1</c>, <c>'Q1 Orders'!B5</c>), and a block that spans the grid's rows or columns as whole columns
/// or rows (<c>Report!$B:$G</c>, <c>Report!$4:$4</c>). In a name a relative row is an offset from <c>A1</c>
/// (<c>RgceLocRel</c>, <c>RgceAreaRel</c>) that wraps at the grid's 2^20 rows, as a relative column wraps at its 2^14:
/// <c>-1</c> is the last row (<c>Data!XFD1048576</c>, as an <c>.xlsx</c> writes a name relative to <c>A1</c>). Whether
/// Excel stores such a row as -1 or as 0x000FFFFF isn't known; both read alike;</item>
/// <item>their <c>#REF!</c> forms (<c>PtgRefErr3d</c>, <c>PtgAreaErr3d</c>): <c>Report!#REF!</c>, or <c>#REF!</c> when the
/// extern sheet is a deleted sheet's;</item>
/// <item>a constant: a number (<c>PtgInt</c>, and <c>PtgNum</c> as Excel writes a formula's number, <see cref="FormulaConstants.Number"/>), a
/// string with its quotes doubled, <c>TRUE</c> or <c>FALSE</c>, or an error.</item>
/// </list>
/// </para>
/// <para>
/// <b>What it leaves.</b> Anything else (functions, operators, unions, names, table references, another workbook's sheets,
/// a token that doesn't fit its formula or the grid) has no text yet: <see cref="TryRender"/> gives <see langword="null"/>,
/// and the name's tokens are kept for step 15.
/// </para>
/// </remarks>
internal static class NameFormula
{
	/// <summary>The last row's index in BIFF12's grid: 1,048,575.</summary>
	private const int LastRow = CellReference.MaxRow - 1;

	/// <summary>The last column's index in BIFF12's grid: 16,383 (<c>XFD</c>).</summary>
	private const int LastColumn = CellReference.MaxColumns - 1;

	/// <summary>
	/// Renders a name's formula when it is one token this renderer knows: a 3-D reference to the workbook's own sheets, its
	/// <c>#REF!</c> form, or a constant.
	/// </summary>
	/// <param name="tokens">The formula's tokens (<c>rgce</c>), BIFF12's.</param>
	/// <param name="externs">The workbook's extern sheets.</param>
	/// <param name="sheets">The names of the workbook's sheets, by their index in the workbook part, every one of them.</param>
	/// <returns>The formula's text as an <c>.xlsx</c> holds it, without <c>=</c>; <see langword="null"/> when it isn't one such token.</returns>
	public static string? TryRender(ReadOnlySpan<byte> tokens, ExternSheets externs, IReadOnlyList<string> sheets)
	{
		if (tokens.IsEmpty)
		{
			return null;
		}

		var ptg = tokens[0];
		var operands = tokens.Slice(1);
		switch (ptg)
		{
			case 0x17:
				// PtgStr: a 2-byte count of characters, then UTF-16.
				if (operands.Length < 2 || operands.Length != 2 + 2 * BinaryPrimitives.ReadUInt16LittleEndian(operands))
				{
					return null;
				}

				return "\"" + Biff12Text.Decode(operands.Slice(2)).Replace("\"", "\"\"") + "\"";
			case 0x1C:
				// PtgErr.
				return operands.Length == 1 ? FormulaConstants.Error(operands[0]) : null;
			case 0x1D:
				// PtgBool.
				return operands.Length == 1 && operands[0] <= 1 ? (operands[0] == 1 ? "TRUE" : "FALSE") : null;
			case 0x1E:
				// PtgInt: an unsigned 2-byte integer.
				return operands.Length == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(operands).ToString(CultureInfo.InvariantCulture) : null;
			case 0x1F:
				// PtgNum.
				return operands.Length == 8 ? FormulaConstants.Number(BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(operands))) : null;
		}

		// The reference tokens' three classes (reference, value, array) render alike.
		if (ptg < 0x20)
		{
			return null;
		}

		return (ptg & 0x1F) switch
		{
			0x1A => operands.Length == 8 ? Reference(operands, false, externs, sheets) : null,
			0x1B => operands.Length == 14 ? Reference(operands, true, externs, sheets) : null,
			0x1C or 0x1D => operands.Length == ((ptg & 0x1F) == 0x1C ? 8 : 14) ? ErrorReference(operands, externs, sheets) : null,
			_ => null,
		};
	}

	/// <summary>Renders a <c>PtgRef3d</c> or <c>PtgArea3d</c>: <c>ixti</c>, then a cell (<c>RgceLoc</c>) or a block (<c>RgceArea</c>).</summary>
	/// <param name="operands">The token's operands.</param>
	/// <param name="area">Whether it is a block.</param>
	/// <param name="externs">The workbook's extern sheets.</param>
	/// <param name="sheets">The names of the workbook's sheets.</param>
	/// <returns>The text, or <see langword="null"/> when it isn't the workbook's own sheets, or isn't in the grid.</returns>
	private static string? Reference(ReadOnlySpan<byte> operands, bool area, ExternSheets externs, IReadOnlyList<string> sheets)
	{
		var sheet = SheetText(BinaryPrimitives.ReadUInt16LittleEndian(operands), externs, sheets, out var deleted);
		if (sheet is null || deleted)
		{
			return null;
		}

		if (!area)
		{
			var column = BinaryPrimitives.ReadUInt16LittleEndian(operands.Slice(6));
			var cell = Cell(RowOf(BinaryPrimitives.ReadUInt32LittleEndian(operands.Slice(2)), column), column);

			return cell is null ? null : sheet + "!" + cell;
		}

		var firstColumn = BinaryPrimitives.ReadUInt16LittleEndian(operands.Slice(10));
		var lastColumn = BinaryPrimitives.ReadUInt16LittleEndian(operands.Slice(12));
		var firstRow = RowOf(BinaryPrimitives.ReadUInt32LittleEndian(operands.Slice(2)), firstColumn);
		var lastRow = RowOf(BinaryPrimitives.ReadUInt32LittleEndian(operands.Slice(6)), lastColumn);
		if (firstRow > LastRow || lastRow > LastRow)
		{
			return null;
		}

		// A block over every column is whole rows, and over every row whole columns, when its two ends are alike in being
		// relative: the grid's every cell is whole rows (1:1048576).
		if ((firstColumn & 0x3FFF) == 0 && (lastColumn & 0x3FFF) == LastColumn && (firstColumn & 0x4000) == (lastColumn & 0x4000))
		{
			return sheet + "!" + Row(firstRow, firstColumn) + ":" + Row(lastRow, lastColumn);
		}

		if (firstRow == 0 && lastRow == LastRow && (firstColumn & 0x8000) == (lastColumn & 0x8000))
		{
			return sheet + "!" + Column(firstColumn) + ":" + Column(lastColumn);
		}

		return sheet + "!" + Cell(firstRow, firstColumn) + ":" + Cell(lastRow, lastColumn);
	}

	/// <summary>Renders a <c>PtgRefErr3d</c> or <c>PtgAreaErr3d</c>: <c>Sheet!#REF!</c>, or <c>#REF!</c> for a deleted sheet's.</summary>
	/// <param name="operands">The token's operands: <c>ixti</c>, then bytes unused.</param>
	/// <param name="externs">The workbook's extern sheets.</param>
	/// <param name="sheets">The names of the workbook's sheets.</param>
	/// <returns>The text, or <see langword="null"/> when it isn't the workbook's own sheets.</returns>
	private static string? ErrorReference(ReadOnlySpan<byte> operands, ExternSheets externs, IReadOnlyList<string> sheets)
	{
		var sheet = SheetText(BinaryPrimitives.ReadUInt16LittleEndian(operands), externs, sheets, out var deleted);
		if (sheet is null)
		{
			return null;
		}

		return deleted ? "#REF!" : sheet + "!#REF!";
	}

	/// <summary>
	/// The sheet or range of sheets an extern sheet names, as a formula writes it: quoted as <see cref="SheetLocation.Quote"/>
	/// quotes a sheet, a range whole (<c>'Q1 Orders:Q2'</c>) when either of its sheets needs quotes. A range whose last sheet
	/// comes before its first, which [MS-XLSB]'s <c>Xti</c> says it must not, names none: what Excel would write for it isn't
	/// known.
	/// </summary>
	/// <param name="ixti">The extern sheet's index.</param>
	/// <param name="externs">The workbook's extern sheets.</param>
	/// <param name="sheets">The names of the workbook's sheets.</param>
	/// <param name="deleted">Whether the extern sheet is a deleted sheet's: then the text is empty.</param>
	/// <returns>The text, or <see langword="null"/> when the extern sheet isn't of the workbook's own sheets, or names none of them.</returns>
	private static string? SheetText(int ixti, ExternSheets externs, IReadOnlyList<string> sheets, out bool deleted)
	{
		deleted = false;
		if (ixti >= externs.Sheets.Count)
		{
			return null;
		}

		var named = externs.Sheets[ixti];
		if ((uint)named.Book >= (uint)externs.Books.Count || externs.Books[named.Book].Kind != ExternBookKind.Self)
		{
			return null;
		}

		if (named.First == -1 || named.Last == -1)
		{
			deleted = true;

			return "";
		}

		if ((uint)named.First >= (uint)sheets.Count || (uint)named.Last >= (uint)sheets.Count || named.Last < named.First)
		{
			return null;
		}

		var first = sheets[named.First];
		if (named.First == named.Last)
		{
			return SheetLocation.Quote(first);
		}

		var last = sheets[named.Last];
		if (SheetLocation.Quote(first) == first && SheetLocation.Quote(last) == last)
		{
			return first + ":" + last;
		}

		return "'" + first.Replace("'", "''") + ":" + last.Replace("'", "''") + "'";
	}

	/// <summary>
	/// A row's index as a name's token holds it: an absolute row as it is, and a relative one, an offset from <c>A1</c>
	/// (<c>RwRelNeg</c>), wrapped into the grid's 2^20 rows, so that -1 (or 0x000FFFFF) is the last.
	/// </summary>
	/// <param name="row">The row field.</param>
	/// <param name="column">The column word, whose top bit says whether the row is relative.</param>
	/// <returns>The row's index: past the grid only when it is absolute.</returns>
	private static uint RowOf(uint row, ushort column) => (column & 0x8000) != 0 ? row & LastRow : row;

	/// <summary>A cell's reference, with <c>$</c> before its column and row unless they are relative.</summary>
	/// <param name="row">The row's index.</param>
	/// <param name="column">The column word: the column's index in its low 14 bits, then whether it is relative, then whether the row is.</param>
	/// <returns>The reference, or <see langword="null"/> when the row is past the grid.</returns>
	private static string? Cell(uint row, ushort column) => row > LastRow ? null : Column(column) + Row(row, column);

	/// <summary>A column's letters, with <c>$</c> unless it is relative.</summary>
	/// <param name="column">The column word.</param>
	/// <returns>The letters.</returns>
	private static string Column(ushort column) => ((column & 0x4000) != 0 ? "" : "$") + CellReference.ColumnName(column & 0x3FFF);

	/// <summary>A row's number, with <c>$</c> unless the column word says it is relative.</summary>
	/// <param name="row">The row's index.</param>
	/// <param name="column">The column word, whose top bit says whether the row is relative.</param>
	/// <returns>The number.</returns>
	private static string Row(uint row, ushort column) => ((column & 0x8000) != 0 ? "" : "$") + (row + 1).ToString(CultureInfo.InvariantCulture);
}

/// <summary>The text of a formula's constants as an <c>.xlsx</c> holds them: numbers, errors.</summary>
internal static class FormulaConstants
{
	/// <summary>The most characters a number takes written plainly, its sign not counted, before Excel writes it with an exponent.</summary>
	private const int MaxPlain = 21;

	/// <summary>
	/// A number in a formula as Excel writes it in an <c>.xlsx</c> (Phase 10's "Checked on 2026-11-20", item 7): rounded to
	/// 15 significant digits, written plainly when that takes at most 21 characters, its sign not counted, else as
	/// <c>d.ddd</c>, <c>E</c>, the exponent's sign and at least two digits (<c>1E-20</c>, <c>1.23456789012345E-06</c>,
	/// <c>1E+21</c>). The heavy check's rule, which gave Excel's text for all 142 numbers of its probe.
	/// </summary>
	/// <param name="value">The number.</param>
	/// <returns>The text, or <see langword="null"/> for a NaN or an infinity, which no formula holds.</returns>
	public static string? Number(double value)
	{
		if (double.IsNaN(value) || double.IsInfinity(value))
		{
			return null;
		}

		if (value == 0)
		{
			return "0";
		}

		// d.ddddddddddddddE+ddd: the 15 digits, rounded, and the exponent.
		var scientific = Math.Abs(value).ToString("E14", CultureInfo.InvariantCulture);
		var exponentAt = scientific.IndexOf('E');
		var digits = (scientific.Substring(0, 1) + scientific.Substring(2, exponentAt - 2)).TrimEnd('0');
		var exponent = int.Parse(scientific.Substring(exponentAt + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
		var sign = value < 0 ? "-" : "";
		string plain;
		if (exponent >= 0)
		{
			plain = digits.Length <= exponent + 1 ? digits + new string('0', exponent + 1 - digits.Length) : digits.Substring(0, exponent + 1) + "." + digits.Substring(exponent + 1);
		}
		else
		{
			plain = "0." + new string('0', -exponent - 1) + digits;
		}

		if (plain.Length <= MaxPlain)
		{
			return sign + plain;
		}

		var mantissa = digits.Length > 1 ? digits.Substring(0, 1) + "." + digits.Substring(1) : digits;

		return sign + mantissa + "E" + (exponent < 0 ? "-" : "+") + Math.Abs(exponent).ToString("00", CultureInfo.InvariantCulture);
	}

	/// <summary>An error's text, by its byte (<c>BErr</c>, [MS-XLSB] 2.5.98.2; the same in BIFF8): <c>#GETTING_DATA</c> is written only in an <c>.xls</c>.</summary>
	/// <param name="value">The byte.</param>
	/// <returns>The text, or <see langword="null"/> for a byte that is no error's.</returns>
	public static string? Error(byte value) => value switch
	{
		0x00 => "#NULL!",
		0x07 => "#DIV/0!",
		0x0F => "#VALUE!",
		0x17 => "#REF!",
		0x1D => "#NAME?",
		0x24 => "#NUM!",
		0x2A => "#N/A",
		0x2B => "#GETTING_DATA",
		_ => null,
	};
}
