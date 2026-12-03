using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Biff;

/// <summary>
/// <see cref="BiffBuilder"/>'s BIFF8 sheets (Phase 10's step 13, recommendation 30): the bodies of a worksheet's records
/// (rows, cells of every kind, column records, the defaults, merged ranges, the dimension), and the emitter of a
/// format-neutral sheet spec as an <c>.xls</c> worksheet's substream, as Excel writes one.
/// </summary>
/// <remarks>
/// This file is its record half, which the benchmarks link (Phase 10's step 19); the emitter of a <c>SheetSpec</c>
/// (<c>Of</c>), the rows it writes without a <c>Row</c> record, the cells it writes as formulas and the charges they imply
/// are the suite's half, <c>XlsSheets.Suite.cs</c>.
/// </remarks>
internal static partial class XlsSheets
{
	/// <summary>The default row height Excel writes, in twips: 14.5 points.</summary>
	public const int DefaultHeight = 290;

	/// <summary>The rows of the <c>.xls</c> grid.</summary>
	public const long GridRows = 65536;

	/// <summary>The columns of the <c>.xls</c> grid.</summary>
	public const int GridColumns = 256;

	/// <summary>A cell record's first 6 bytes: its row and column from 0, and its format.</summary>
	/// <param name="row">The row, from 0.</param>
	/// <param name="column">The column, from 0.</param>
	/// <param name="style">The format (<c>ixfe</c>).</param>
	/// <returns>The bytes.</returns>
	public static byte[] Cell(int row, int column, int style) => Concat(UInt16(row), UInt16(column), UInt16(style));

	/// <summary>A <c>Row</c>'s body as Excel writes it: the row, its columns, its height, the flags (<c>fDyZero</c> hides, <c>fUnsynced</c> a custom height).</summary>
	/// <param name="row">The row, from 0.</param>
	/// <param name="first">Its first column with a cell.</param>
	/// <param name="after">The column after its last.</param>
	/// <param name="height">The height in twips (<c>miyRw</c>): 0 hides the row.</param>
	/// <param name="hidden">Whether <c>fDyZero</c> is set, as Excel hides a row.</param>
	/// <param name="custom">Whether the height is a custom one (<c>fUnsynced</c>).</param>
	/// <returns>The body.</returns>
	public static byte[] Row(int row, int first = 0, int after = 0, int height = DefaultHeight, bool hidden = false, bool custom = false) =>
		Concat(UInt16(row), UInt16(first), UInt16(after), UInt16(height), UInt16(0), UInt16(0), [(byte)((hidden ? 0x20 : 0) | (custom ? 0x40 : 0)), 0x01], UInt16(0x000F));

	/// <summary>A <c>ColInfo</c>'s body: the columns, the width, a format and the flags (<c>fHidden</c>, and <c>fUserSet</c>).</summary>
	/// <param name="first">The first column, from 0.</param>
	/// <param name="last">The last column, from 0: Excel writes 256 for the grid's last.</param>
	/// <param name="width">The width in 256ths of a character (<c>coldx</c>): 0 hides the columns.</param>
	/// <param name="hidden">Whether <c>fHidden</c> is set.</param>
	/// <returns>The body.</returns>
	public static byte[] ColumnInfo(int first, int last, int width, bool hidden) => Concat(UInt16(first), UInt16(last), UInt16(width), UInt16(15), UInt16((hidden ? 1 : 0) | 2), UInt16(0));

	/// <summary>A <c>DefaultRowHeight</c>'s body: the flags (<c>fDyZero</c>, bit 1, hides the rows the sheet lacks) and the height.</summary>
	/// <param name="missingRowsHidden">Whether <c>fDyZero</c> is set.</param>
	/// <returns>The body.</returns>
	public static byte[] DefaultRowHeight(bool missingRowsHidden = false) => Concat(UInt16(missingRowsHidden ? 2 : 0), UInt16(DefaultHeight));

	/// <summary>A <c>Dimensions</c>' body: its first row and the row after its last (4 bytes each), its first column and the column after its last.</summary>
	/// <param name="firstRow">The first row, from 0.</param>
	/// <param name="afterRow">The row after the last.</param>
	/// <param name="firstColumn">The first column.</param>
	/// <param name="afterColumn">The column after the last.</param>
	/// <returns>The body.</returns>
	public static byte[] Dimensions(int firstRow, int afterRow, int firstColumn, int afterColumn) => Concat(Int32(firstRow), Int32(afterRow), UInt16(firstColumn), UInt16(afterColumn), UInt16(0));

	/// <summary>An <c>RK</c>'s body.</summary>
	/// <param name="row">The row, from 0.</param>
	/// <param name="column">The column.</param>
	/// <param name="rk">The RK.</param>
	/// <param name="style">The format.</param>
	/// <returns>The body.</returns>
	public static byte[] RkCell(int row, int column, uint rk, int style = 0) => Concat(Cell(row, column, style), UInt32(rk));

	/// <summary>A <c>Number</c>'s body.</summary>
	/// <param name="row">The row, from 0.</param>
	/// <param name="column">The column.</param>
	/// <param name="value">The number.</param>
	/// <param name="style">The format.</param>
	/// <returns>The body.</returns>
	public static byte[] NumberCell(int row, int column, double value, int style = 0) => Concat(Cell(row, column, style), XlsbSheets.Double(value));

	/// <summary>A <c>LabelSst</c>'s body.</summary>
	/// <param name="row">The row, from 0.</param>
	/// <param name="column">The column.</param>
	/// <param name="index">The shared string's index.</param>
	/// <param name="style">The format.</param>
	/// <returns>The body.</returns>
	public static byte[] SharedCell(int row, int column, int index, int style = 0) => Concat(Cell(row, column, style), Int32(index));

	/// <summary>A <c>Label</c>'s body: the cell, then an <c>XLUnicodeString</c>, Latin-1 where it fits unless UTF-16 is asked for.</summary>
	/// <param name="row">The row, from 0.</param>
	/// <param name="column">The column.</param>
	/// <param name="text">The text.</param>
	/// <param name="style">The format.</param>
	/// <param name="utf16">Whether to write UTF-16 whatever the characters.</param>
	/// <returns>The body.</returns>
	public static byte[] LabelCell(int row, int column, string text, int style = 0, bool? utf16 = null) => Concat(Cell(row, column, style), XlsBook.UnicodeString(text, utf16));

	/// <summary>An <c>RString</c>'s body: a <c>Label</c>'s, then a count of rich text runs and the runs.</summary>
	/// <param name="row">The row, from 0.</param>
	/// <param name="column">The column.</param>
	/// <param name="text">The text.</param>
	/// <param name="runs">The runs, 4 bytes each.</param>
	/// <param name="style">The format.</param>
	/// <returns>The body.</returns>
	public static byte[] RichCell(int row, int column, string text, int runs = 1, int style = 0) => Concat(LabelCell(row, column, text, style), UInt16(runs), new byte[4 * runs]);

	/// <summary>A <c>BoolErr</c>'s body: the cell, the value, and whether it is an error.</summary>
	/// <param name="row">The row, from 0.</param>
	/// <param name="column">The column.</param>
	/// <param name="value">The boolean's 0 or 1, or the error's byte.</param>
	/// <param name="error">Whether it is an error (<c>fError</c>).</param>
	/// <param name="style">The format.</param>
	/// <returns>The body.</returns>
	public static byte[] BoolErrCell(int row, int column, byte value, bool error, int style = 0) => Concat(Cell(row, column, style), [value, error ? (byte)1 : (byte)0]);

	/// <summary>
	/// A <c>Formula</c>'s body: the cell, its saved value (<c>FormulaValue</c>: a number's 8 bytes, or a kind with 0xFFFF in the
	/// last two), the flags, the cache's 4 bytes, and the formula's tokens, counted.
	/// </summary>
	/// <param name="row">The row, from 0.</param>
	/// <param name="column">The column.</param>
	/// <param name="value">The saved value's 8 bytes (<see cref="FormulaNumber"/> and the like).</param>
	/// <param name="style">The format.</param>
	/// <param name="tokens">The tokens, or <see langword="null"/> for a <c>PtgInt</c> of 1.</param>
	/// <returns>The body.</returns>
	public static byte[] FormulaCell(int row, int column, byte[] value, int style = 0, byte[]? tokens = null)
	{
		var rgce = tokens ?? Integer(1);

		return Concat(Cell(row, column, style), value, UInt16(0), UInt32(0), UInt16(rgce.Length), rgce);
	}

	/// <summary>A formula's saved number.</summary>
	/// <param name="value">The number.</param>
	/// <returns>The 8 bytes.</returns>
	public static byte[] FormulaNumber(double value) => XlsbSheets.Double(value);

	/// <summary>A formula's saved value of a kind: 0 a string in the <c>String</c> after it, 1 a boolean, 2 an error, 3 an empty string.</summary>
	/// <param name="kind">The kind.</param>
	/// <param name="value">A boolean's 0 or 1, or an error's byte.</param>
	/// <returns>The 8 bytes.</returns>
	public static byte[] FormulaValue(int kind, byte value = 0) => [(byte)kind, 0, value, 0, 0, 0, 0xFF, 0xFF];

	/// <summary>A <c>MulRk</c>'s body: the row, the first column, an <c>RkRec</c> (format and RK) each, the last column.</summary>
	/// <param name="row">The row, from 0.</param>
	/// <param name="first">The first column.</param>
	/// <param name="cells">Each cell's format and RK.</param>
	/// <returns>The body.</returns>
	public static byte[] MultipleRk(int row, int first, params (int Style, uint Rk)[] cells) =>
		Concat([UInt16(row), UInt16(first), .. cells.Select(c => Concat(UInt16(c.Style), UInt32(c.Rk))), UInt16(first + cells.Length - 1)]);

	/// <summary>A <c>MulBlank</c>'s body: the row, the first column, a format each, the last column.</summary>
	/// <param name="row">The row, from 0.</param>
	/// <param name="first">The first column.</param>
	/// <param name="styles">Each cell's format.</param>
	/// <returns>The body.</returns>
	public static byte[] MultipleBlank(int row, int first, params int[] styles) => Concat([UInt16(row), UInt16(first), .. styles.Select(UInt16), UInt16(first + styles.Length - 1)]);

	/// <summary>A <c>MergeCells</c>' body: its count, then each range's rows and columns from 0, 2 bytes each.</summary>
	/// <param name="ranges">The ranges, such as <c>A1:B2</c>.</param>
	/// <returns>The body.</returns>
	public static byte[] MergeCells(params string[] ranges) =>
		Concat([UInt16(ranges.Length), .. ranges.Select(ExcelRange.Parse).Select(r => Concat(UInt16(r.FirstRow - 1), UInt16(r.LastRow - 1), UInt16(r.FirstColumnIndex), UInt16(r.LastColumnIndex)))]);
}
