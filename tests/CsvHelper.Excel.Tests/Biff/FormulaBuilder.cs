using System.Buffers.Binary;
using System.Text;

namespace CsvHelper.Excel.Tests.Biff;

/// <summary>
/// Builds a formula's tokens (<c>rgce</c>) and extra data (<c>rgcb</c>) in either layout, for the decompiler's tests and
/// fuzzers (Phase 10's step 15): each token as [MS-XLS] 2.5.198 or [MS-XLSB] 2.5.98 lays it out, in reverse Polish order as
/// a formula holds them, and the extra data of the tokens that have it in their order. It needs neither the suite's specs
/// nor xUnit, so that the benchmarks can link it.
/// </summary>
internal sealed class FormulaBuilder
{
	/// <summary>A token's reference class (bits 5-6): <c>R</c>.</summary>
	public const int Reference = 0x20;

	/// <summary>A token's value class: <c>V</c>.</summary>
	public const int Value = 0x40;

	/// <summary>A token's array class: <c>A</c>.</summary>
	public const int ArrayClass = 0x60;

	/// <summary>The tokens so far.</summary>
	private readonly List<byte> tokens = [];

	/// <summary>The extra data so far.</summary>
	private readonly List<byte> extra = [];

	/// <summary>Creates the builder of a formula.</summary>
	/// <param name="layout">The layout of its tokens.</param>
	public FormulaBuilder(FormulaLayout layout = FormulaLayout.Biff12)
	{
		Layout = layout;
	}

	/// <summary>The layout of the tokens.</summary>
	public FormulaLayout Layout { get; }

	/// <summary>The tokens written.</summary>
	public byte[] Tokens => [.. tokens];

	/// <summary>The extra data written.</summary>
	public byte[] Extra => [.. extra];

	/// <summary>Whether the tokens are BIFF12's.</summary>
	private bool Biff12 => Layout == FormulaLayout.Biff12;

	/// <summary>Writes bytes as they are, for tokens a test makes by hand.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Raw(params byte[] bytes)
	{
		tokens.AddRange(bytes);

		return this;
	}

	/// <summary>Writes extra data as it is.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder RawExtra(params byte[] bytes)
	{
		extra.AddRange(bytes);

		return this;
	}

	/// <summary>Writes a token without operands: an operator (<c>PtgAdd</c> 0x03 to <c>PtgParen</c> 0x15) or <c>PtgMissArg</c> (0x16).</summary>
	/// <param name="ptg">The token's byte.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Op(int ptg) => Raw((byte)ptg);

	/// <summary>A <c>PtgInt</c>.</summary>
	/// <param name="value">The value: 0 to 65,535.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Int(int value) => Raw([0x1E, .. UInt16(value)]);

	/// <summary>A <c>PtgNum</c>.</summary>
	/// <param name="value">The value.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Num(double value) => Raw([0x1F, .. Double(value)]);

	/// <summary>A <c>PtgBool</c>.</summary>
	/// <param name="value">The value, or a byte past 1.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Bool(int value) => Raw(0x1D, (byte)value);

	/// <summary>A <c>PtgErr</c>.</summary>
	/// <param name="code">The error's byte (<c>BErr</c>).</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Err(int code) => Raw(0x1C, (byte)code);

	/// <summary>
	/// A <c>PtgStr</c>: in BIFF12 a 2-byte count and UTF-16; in BIFF8 a 1-byte count, the flags, and Latin-1 characters, or
	/// UTF-16 when a character needs it or the test asks.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <param name="utf16">In BIFF8, whether the characters are UTF-16; <see langword="null"/> for UTF-16 only when a character is past Latin-1.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Str(string text, bool? utf16 = null)
	{
		if (Biff12)
		{
			return Raw([0x17, .. UInt16(text.Length), .. Encoding.Unicode.GetBytes(text)]);
		}

		var wide = utf16 ?? text.Any(c => c > 0xFF);

		return Raw([0x17, (byte)text.Length, (byte)(wide ? 1 : 0), .. Characters(text, wide)]);
	}

	/// <summary>A <c>PtgRef</c>, from its text: <c>K1</c>, <c>$K$1</c>, <c>K$1</c>, <c>$K1</c>.</summary>
	/// <param name="cell">The cell.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Ref(string cell, int ptgClass = Value) => Raw([(byte)(0x04 | ptgClass), .. Location(cell)]);

	/// <summary>A <c>PtgArea</c>, from its text: <c>K1:K3</c>, <c>K$1:K$1048576</c>.</summary>
	/// <param name="area">The block.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Area(string area, int ptgClass = Reference) => Raw([(byte)(0x05 | ptgClass), .. Block(area)]);

	/// <summary>A <c>PtgRef</c> of a stored row and column word, for rows and columns past the grid.</summary>
	/// <param name="row">The row field.</param>
	/// <param name="word">The column word.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder RefWord(long row, int word, int ptgClass = Value) => Raw([(byte)(0x04 | ptgClass), .. RowField(row), .. UInt16(word)]);

	/// <summary>A <c>PtgRefN</c>: a relative row and column as offsets from the formula's cell, an absolute one as a place.</summary>
	/// <param name="row">The row's offset, or its index when absolute.</param>
	/// <param name="column">The column's offset, or its index when absolute.</param>
	/// <param name="rowRelative">Whether the row is relative.</param>
	/// <param name="columnRelative">Whether the column is relative.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder RefN(int row, int column, bool rowRelative = true, bool columnRelative = true, int ptgClass = Value) =>
		Raw([(byte)(0x0C | ptgClass), .. RowField(row), .. UInt16(OffsetWord(column, rowRelative, columnRelative))]);

	/// <summary>A <c>PtgAreaN</c>: each corner as <see cref="RefN"/> takes its cell.</summary>
	/// <param name="firstRow">The first row's offset or index.</param>
	/// <param name="firstColumn">The first column's offset or index.</param>
	/// <param name="lastRow">The last row's offset or index.</param>
	/// <param name="lastColumn">The last column's offset or index.</param>
	/// <param name="rowsRelative">Whether the rows are relative.</param>
	/// <param name="columnsRelative">Whether the columns are relative.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder AreaN(int firstRow, int firstColumn, int lastRow, int lastColumn, bool rowsRelative = true, bool columnsRelative = true, int ptgClass = Reference) =>
		Raw([(byte)(0x0D | ptgClass), .. RowField(firstRow), .. RowField(lastRow), .. UInt16(OffsetWord(firstColumn, rowsRelative, columnsRelative)), .. UInt16(OffsetWord(lastColumn, rowsRelative, columnsRelative))]);

	/// <summary>A <c>PtgRef3d</c>: an extern sheet, then a cell.</summary>
	/// <param name="ixti">The extern sheet.</param>
	/// <param name="cell">The cell.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Ref3d(int ixti, string cell, int ptgClass = Value) => Raw([(byte)(0x1A | ptgClass), .. UInt16(ixti), .. Location(cell)]);

	/// <summary>A <c>PtgArea3d</c>: an extern sheet, then a block.</summary>
	/// <param name="ixti">The extern sheet.</param>
	/// <param name="area">The block.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Area3d(int ixti, string area, int ptgClass = Reference) => Raw([(byte)(0x1B | ptgClass), .. UInt16(ixti), .. Block(area)]);

	/// <summary>A <c>PtgRefErr</c> or, with <paramref name="area"/>, a <c>PtgAreaErr</c>: unused bytes.</summary>
	/// <param name="area">Whether it is the block's form.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder RefErr(bool area = false, int ptgClass = Value) => Raw([(byte)((area ? 0x0B : 0x0A) | ptgClass), .. new byte[(area ? 2 : 1) * (Biff12 ? 6 : 4)]]);

	/// <summary>A <c>PtgRefErr3d</c> or, with <paramref name="area"/>, a <c>PtgAreaErr3d</c>: an extern sheet, then unused bytes.</summary>
	/// <param name="ixti">The extern sheet.</param>
	/// <param name="area">Whether it is the block's form.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder RefErr3d(int ixti, bool area = false, int ptgClass = Value) =>
		Raw([(byte)((area ? 0x1D : 0x1C) | ptgClass), .. UInt16(ixti), .. new byte[(area ? 2 : 1) * (Biff12 ? 6 : 4)]]);

	/// <summary>A <c>PtgName</c>: a defined name by its 1-based index.</summary>
	/// <param name="index">The index.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Name(long index, int ptgClass = Reference) => Raw([(byte)(0x03 | ptgClass), .. UInt32(index)]);

	/// <summary>A <c>PtgNameX</c>: an extern sheet's book's name, by its 1-based index.</summary>
	/// <param name="ixti">The extern sheet.</param>
	/// <param name="index">The name's index.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder NameX(int ixti, long index, int ptgClass = Reference) => Raw([(byte)(0x19 | ptgClass), .. UInt16(ixti), .. UInt32(index)]);

	/// <summary>A <c>PtgFunc</c>: a function of a fixed number of arguments, by its Ftab id.</summary>
	/// <param name="id">The id.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Func(int id, int ptgClass = Value) => Raw([(byte)(0x01 | ptgClass), .. UInt16(id)]);

	/// <summary>A <c>PtgFuncVar</c>: a function by its Ftab id (or a macro command by its Cetab id), and its argument count.</summary>
	/// <param name="id">The id.</param>
	/// <param name="arguments">The arguments.</param>
	/// <param name="cetab">Whether the id is a macro command's (<c>fCeFunc</c>).</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder FuncVar(int id, int arguments, bool cetab = false, int ptgClass = Value) =>
		Raw([(byte)(0x02 | ptgClass), (byte)arguments, .. UInt16(id | (cetab ? 0x8000 : 0))]);

	/// <summary>A <c>PtgFuncVar</c> of the user-defined slot (255): its first operand called with the rest.</summary>
	/// <param name="operands">The operands, the function first.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Call(int operands) => FuncVar(255, operands);

	/// <summary>A <c>PtgAttrSum</c>.</summary>
	/// <returns>The builder.</returns>
	public FormulaBuilder Sum() => Attribute(0x10, 0);

	/// <summary>A <c>PtgAttrSemi</c>, the volatile mark.</summary>
	/// <returns>The builder.</returns>
	public FormulaBuilder Semi() => Attribute(0x01, 0);

	/// <summary>A <c>PtgAttrIf</c>.</summary>
	/// <param name="offset">Its jump.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder If(int offset) => Attribute(0x02, offset);

	/// <summary>A <c>PtgAttrGoto</c>.</summary>
	/// <param name="offset">Its jump.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Goto(int offset) => Attribute(0x08, offset);

	/// <summary>A <c>PtgAttrBaxcel</c>.</summary>
	/// <returns>The builder.</returns>
	public FormulaBuilder Baxcel() => Attribute(0x20, 0);

	/// <summary>A <c>PtgAttrChoose</c>: the count of choices, then a jump for each and one after.</summary>
	/// <param name="choices">The choices.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Choose(int choices) => Raw([0x19, 0x04, .. UInt16(choices), .. new byte[2 * (choices + 1)]]);

	/// <summary>A <c>PtgAttrSpace</c> (or, with <paramref name="semi"/>, <c>PtgAttrSpaceSemi</c>): a kind and a count.</summary>
	/// <param name="kind">0 spaces and 1 line breaks before the next token, 2 and 3 before <c>(</c>, 4 and 5 before <c>)</c>, 6 before <c>=</c>.</param>
	/// <param name="count">How many.</param>
	/// <param name="semi">Whether it is <c>PtgAttrSpaceSemi</c>, the volatile mark with spaces.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Space(int kind, int count, bool semi = false) => Raw(0x19, (byte)(semi ? 0x41 : 0x40), (byte)kind, (byte)count);

	/// <summary>A <c>PtgMemFunc</c>: the size of the subexpression after it.</summary>
	/// <param name="cce">The subexpression's bytes.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder MemFunc(int cce, int ptgClass = Reference) => Raw([(byte)(0x09 | ptgClass), .. UInt16(cce)]);

	/// <summary>A <c>PtgMemErr</c> (0x07) or <c>PtgMemNoMem</c> (0x08): unused bytes, then the subexpression's size.</summary>
	/// <param name="ptg">The token's base, 0x07 or 0x08.</param>
	/// <param name="cce">The subexpression's bytes.</param>
	/// <param name="ptgClass">The class.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Mem(int ptg, int cce, int ptgClass = Reference) => Raw([(byte)(ptg | ptgClass), 0, 0, 0, 0, .. UInt16(cce)]);

	/// <summary>A <c>PtgMemArea</c>, and its <c>PtgExtraMem</c> in the extra data: the blocks the subexpression gives.</summary>
	/// <param name="cce">The subexpression's bytes.</param>
	/// <param name="blocks">The blocks: rows and columns, 0-based.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder MemArea(int cce, params (int FirstRow, int LastRow, int FirstColumn, int LastColumn)[] blocks)
	{
		Raw([0x26, 0, 0, 0, 0, .. UInt16(cce)]);
		extra.AddRange(Biff12 ? UInt32(blocks.Length) : UInt16(blocks.Length));
		foreach (var (firstRow, lastRow, firstColumn, lastColumn) in blocks)
		{
			extra.AddRange(Biff12 ? [.. UInt32(firstRow), .. UInt32(lastRow), .. UInt32(firstColumn), .. UInt32(lastColumn)] : [.. UInt16(firstRow), .. UInt16(lastRow), .. UInt16(firstColumn), .. UInt16(lastColumn)]);
		}

		return this;
	}

	/// <summary>A <c>PtgList</c> (BIFF12): <c>ixti</c>, its flags, the table's id, and the first and last columns.</summary>
	/// <param name="table">The table's id.</param>
	/// <param name="flags">The flags: the columns in bits 0-1, the rows in bits 2-6, spaces in bits 7 and 8.</param>
	/// <param name="firstColumn">The first column's index in the table.</param>
	/// <param name="lastColumn">The last column's index.</param>
	/// <param name="ixti">The extern sheet.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder List(uint table, int flags, int firstColumn = 0, int lastColumn = 0, int ixti = 0) =>
		Raw([0x18, 0x19, .. UInt16(ixti), .. UInt16(flags), .. UInt32(table), .. UInt16(firstColumn), .. UInt16(lastColumn)]);

	/// <summary>
	/// A <c>PtgArray</c>, and its <c>PtgExtraArray</c> in the extra data: its rows of values, each a <see cref="double"/>, a
	/// <see cref="string"/>, a <see cref="bool"/>, an <see cref="ArrayError"/>, or (BIFF8) <see langword="null"/> for an
	/// empty value.
	/// </summary>
	/// <param name="rows">The rows.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Array(params object?[][] rows)
	{
		Raw([0x60, .. new byte[Biff12 ? 14 : 7]]);
		var columns = rows[0].Length;
		extra.AddRange(Biff12 ? [.. UInt32(rows.Length), .. UInt32(columns)] : [(byte)(columns - 1), .. UInt16(rows.Length - 1)]);
		foreach (var value in rows.SelectMany(r => r))
		{
			extra.AddRange(value switch
			{
				double number => [(byte)(Biff12 ? 0x00 : 0x01), .. Double(number)],
				string text when Biff12 => [0x01, .. UInt16(text.Length), .. Encoding.Unicode.GetBytes(text)],
				string text => [0x02, .. UInt16(text.Length), (byte)(text.Any(c => c > 0xFF) ? 1 : 0), .. Characters(text, text.Any(c => c > 0xFF))],
				bool flag when Biff12 => [0x02, (byte)(flag ? 1 : 0)],
				bool flag => [0x04, (byte)(flag ? 1 : 0), 0, 0, 0, 0, 0, 0, 0],
				ArrayError error when Biff12 => [0x04, error.Code, 0, 0, 0],
				ArrayError error => [0x10, error.Code, 0, 0, 0, 0, 0, 0, 0],
				null => [0x00, 0, 0, 0, 0, 0, 0, 0, 0],
				_ => throw new ArgumentException($"Not an array value: {value}.", nameof(rows)),
			});
		}

		return this;
	}

	/// <summary>A <c>PtgExp</c>: in BIFF8 the anchor's row and column, in BIFF12 its row, with its column in the extra data.</summary>
	/// <param name="row">The anchor's 0-based row.</param>
	/// <param name="column">The anchor's 0-based column.</param>
	/// <param name="table">Whether it is a data table's <c>PtgTbl</c>.</param>
	/// <returns>The builder.</returns>
	public FormulaBuilder Exp(int row, int column, bool table = false)
	{
		if (Biff12)
		{
			extra.AddRange(UInt32(column));

			return Raw([(byte)(table ? 0x02 : 0x01), .. UInt32(row)]);
		}

		return Raw([(byte)(table ? 0x02 : 0x01), .. UInt16(row), .. UInt16(column)]);
	}

	/// <summary>A BIFF12 parsed formula as a record holds it: <c>cce</c>, the tokens, <c>cb</c>, the extra data; or BIFF8's: <c>cce</c>, the tokens, the extra data.</summary>
	/// <returns>The bytes.</returns>
	public byte[] Parsed() => Biff12 ? [.. UInt32(tokens.Count), .. tokens, .. UInt32(extra.Count), .. extra] : [.. UInt16(tokens.Count), .. tokens, .. extra];

	/// <summary>A 2-byte little-endian integer.</summary>
	/// <param name="value">The value.</param>
	/// <returns>The bytes.</returns>
	public static byte[] UInt16(int value)
	{
		var bytes = new byte[2];
		BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)value);

		return bytes;
	}

	/// <summary>A 4-byte little-endian integer.</summary>
	/// <param name="value">The value.</param>
	/// <returns>The bytes.</returns>
	public static byte[] UInt32(long value)
	{
		var bytes = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)value);

		return bytes;
	}

	/// <summary>A double's 8 bytes.</summary>
	/// <param name="value">The value.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Double(double value)
	{
		var bytes = new byte[8];
		BinaryPrimitives.WriteInt64LittleEndian(bytes, BitConverter.DoubleToInt64Bits(value));

		return bytes;
	}

	/// <summary>A string's characters: Latin-1, or UTF-16.</summary>
	/// <param name="text">The text.</param>
	/// <param name="utf16">Whether they are UTF-16.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Characters(string text, bool utf16) => utf16 ? Encoding.Unicode.GetBytes(text) : [.. text.Select(c => (byte)c)];

	/// <summary>An attribute token of 2 bytes of data.</summary>
	/// <param name="kind">The attribute's byte.</param>
	/// <param name="data">The data.</param>
	/// <returns>The builder.</returns>
	private FormulaBuilder Attribute(int kind, int data) => Raw([0x19, (byte)kind, .. UInt16(data)]);

	/// <summary>A row field: 4 bytes in BIFF12, 2 in BIFF8.</summary>
	/// <param name="row">The row.</param>
	/// <returns>The bytes.</returns>
	private byte[] RowField(long row) => Biff12 ? UInt32(row) : UInt16((int)row);

	/// <summary>A column word of a relative reference: an offset's bits (14 in BIFF12, 8 in BIFF8) when relative, else the column, and the flags.</summary>
	/// <param name="column">The offset, or the column.</param>
	/// <param name="rowRelative">Whether the row is relative.</param>
	/// <param name="columnRelative">Whether the column is relative.</param>
	/// <returns>The word.</returns>
	private int OffsetWord(int column, bool rowRelative, bool columnRelative) =>
		(column & (columnRelative ? (Biff12 ? 0x3FFF : 0xFF) : 0x3FFF)) | (columnRelative ? 0x4000 : 0) | (rowRelative ? 0x8000 : 0);

	/// <summary>A cell's row field and column word, from its text.</summary>
	/// <param name="cell">The cell: <c>K1</c>, <c>$K$1</c>.</param>
	/// <returns>The bytes.</returns>
	private byte[] Location(string cell)
	{
		var (row, word) = Parse(cell);

		return [.. RowField(row), .. UInt16(word)];
	}

	/// <summary>A block's two row fields and two column words, from its text.</summary>
	/// <param name="area">The block: <c>K1:K3</c>.</param>
	/// <returns>The bytes.</returns>
	private byte[] Block(string area)
	{
		var at = area.IndexOf(':');
		var (firstRow, firstWord) = Parse(area.Substring(0, at));
		var (lastRow, lastWord) = Parse(area.Substring(at + 1));

		return [.. RowField(firstRow), .. RowField(lastRow), .. UInt16(firstWord), .. UInt16(lastWord)];
	}

	/// <summary>Parses a cell's text: its column's letters and row's number, each relative unless after <c>$</c>.</summary>
	/// <param name="cell">The cell.</param>
	/// <returns>The 0-based row, and the column word.</returns>
	private static (long Row, int Word) Parse(string cell)
	{
		var i = 0;
		var columnAbsolute = cell[i] == '$';
		if (columnAbsolute)
		{
			i++;
		}

		var column = 0;
		while (char.IsLetter(cell[i]))
		{
			column = (column * 26) + (cell[i] - 'A' + 1);
			i++;
		}

		var rowAbsolute = cell[i] == '$';
		if (rowAbsolute)
		{
			i++;
		}

		var row = long.Parse(cell.Substring(i), System.Globalization.CultureInfo.InvariantCulture);

		return (row - 1, (column - 1) | (columnAbsolute ? 0 : 0x4000) | (rowAbsolute ? 0 : 0x8000));
	}
}

/// <summary>An error in an array constant, for <see cref="FormulaBuilder.Array"/>.</summary>
/// <param name="Code">The error's byte.</param>
internal sealed record ArrayError(byte Code);
