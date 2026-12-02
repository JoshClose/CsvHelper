using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace CsvHelper.Excel;

/// <summary>
/// The BIFF12 record types the <c>.xlsb</c> reader reads or skips by name ([MS-XLSB] 2.3.2), and the short cell records,
/// which [MS-XLSB] doesn't list, by the names SheetJS's notes give them.
/// </summary>
internal static class Biff12Type
{
	/// <summary><c>BrtRowHdr</c>: a row's start.</summary>
	public const int RowHeader = 0;

	/// <summary><c>BrtCellBlank</c>: a cell with a style and no value.</summary>
	public const int CellBlank = 1;

	/// <summary><c>BrtCellRk</c>: a number as an RK.</summary>
	public const int CellRk = 2;

	/// <summary><c>BrtCellError</c>: an error.</summary>
	public const int CellError = 3;

	/// <summary><c>BrtCellBool</c>: a boolean.</summary>
	public const int CellBool = 4;

	/// <summary><c>BrtCellReal</c>: a number as a double.</summary>
	public const int CellReal = 5;

	/// <summary><c>BrtCellSt</c>: a string in the cell.</summary>
	public const int CellString = 6;

	/// <summary><c>BrtCellIsst</c>: a shared string.</summary>
	public const int CellIsst = 7;

	/// <summary><c>BrtFmlaString</c>: a formula whose saved value is a string.</summary>
	public const int FormulaString = 8;

	/// <summary><c>BrtFmlaNum</c>: a formula whose saved value is a number.</summary>
	public const int FormulaNumber = 9;

	/// <summary><c>BrtFmlaBool</c>: a formula whose saved value is a boolean.</summary>
	public const int FormulaBool = 10;

	/// <summary><c>BrtFmlaError</c>: a formula whose saved value is an error.</summary>
	public const int FormulaError = 11;

	/// <summary>
	/// <c>BrtShortBlank</c>: <see cref="CellBlank"/>'s body without the cell's column, which is the previous cell's + 1, as
	/// each short cell record's is (<see cref="ShortRk"/> to <see cref="ShortIsst"/>, the full type + 11).
	/// </summary>
	public const int ShortBlank = 12;

	/// <summary><c>BrtShortRk</c>: <see cref="CellRk"/>'s body without the cell's column.</summary>
	public const int ShortRk = 13;

	/// <summary><c>BrtShortError</c>: an error as <see cref="CellError"/>'s body without the cell's column, and 3 bytes after the error that Excel requires and ignores.</summary>
	public const int ShortError = 14;

	/// <summary><c>BrtShortBool</c>: <see cref="CellBool"/>'s body without the cell's column.</summary>
	public const int ShortBool = 15;

	/// <summary><c>BrtShortReal</c>: <see cref="CellReal"/>'s body without the cell's column.</summary>
	public const int ShortReal = 16;

	/// <summary><c>BrtShortSt</c>: <see cref="CellString"/>'s body without the cell's column.</summary>
	public const int ShortString = 17;

	/// <summary><c>BrtShortIsst</c>: <see cref="CellIsst"/>'s body without the cell's column.</summary>
	public const int ShortIsst = 18;

	/// <summary><c>BrtSSTItem</c>: a shared string.</summary>
	public const int SharedString = 19;

	/// <summary><c>BrtFRTBegin</c>: a block of future records begins.</summary>
	public const int FutureBegin = 35;

	/// <summary><c>BrtFRTEnd</c>: a block of future records ends.</summary>
	public const int FutureEnd = 36;

	/// <summary><c>BrtACBegin</c>: a block of alternate content begins.</summary>
	public const int AlternateBegin = 37;

	/// <summary><c>BrtACEnd</c>: a block of alternate content ends.</summary>
	public const int AlternateEnd = 38;

	/// <summary><c>BrtName</c>: a defined name.</summary>
	public const int Name = 39;

	/// <summary><c>BrtFmt</c>: a number format's code.</summary>
	public const int NumberFormat = 44;

	/// <summary><c>BrtXF</c>: a cell format.</summary>
	public const int CellFormat = 47;

	/// <summary><c>BrtColInfo</c>: a range of columns' width and state.</summary>
	public const int ColumnInfo = 60;

	/// <summary>
	/// <c>BrtShortRString</c>: <see cref="CellRichString"/>'s body without the cell's column, as LibreOffice reads it. Excel
	/// removes it as damage ("Removed Records: Cell information"), so the reader refuses it.
	/// </summary>
	public const int ShortRichString = 61;

	/// <summary><c>BrtCellRString</c>: a string in the cell, with rich text runs or phonetic data.</summary>
	public const int CellRichString = 62;

	/// <summary><c>BrtBeginSheet</c>: a sheet part's first record.</summary>
	public const int BeginSheet = 129;

	/// <summary><c>BrtEndSheet</c>: a sheet part's last record.</summary>
	public const int EndSheet = 130;

	/// <summary><c>BrtBeginBook</c>: the workbook part's first record.</summary>
	public const int BeginBook = 131;

	/// <summary><c>BrtEndBook</c>: the workbook part's last record.</summary>
	public const int EndBook = 132;

	/// <summary><c>BrtBeginSheetData</c>: a sheet's rows begin.</summary>
	public const int BeginSheetData = 145;

	/// <summary><c>BrtEndSheetData</c>: a sheet's rows end.</summary>
	public const int EndSheetData = 146;

	/// <summary><c>BrtWsDim</c>: a sheet's used range.</summary>
	public const int SheetDimension = 148;

	/// <summary><c>BrtWbProp</c>: the workbook's properties, its date system among them.</summary>
	public const int WorkbookProperties = 153;

	/// <summary><c>BrtBundleSh</c>: a sheet.</summary>
	public const int BundleSheet = 156;

	/// <summary><c>BrtBeginSst</c>: the shared strings part's first record.</summary>
	public const int BeginStrings = 159;

	/// <summary><c>BrtMergeCell</c>: a merged range.</summary>
	public const int MergeCell = 176;

	/// <summary><c>BrtBeginMergeCells</c>: a sheet's merged ranges begin.</summary>
	public const int BeginMergeCells = 177;

	/// <summary><c>BrtEndMergeCells</c>: a sheet's merged ranges end.</summary>
	public const int EndMergeCells = 178;

	/// <summary><c>BrtBeginStyleSheet</c>: the styles part's first record.</summary>
	public const int BeginStyleSheet = 278;

	/// <summary><c>BrtBeginList</c>: a table part's first record: the table's cells, header and totals rows, and names.</summary>
	public const int BeginList = 343;

	/// <summary><c>BrtBeginListCol</c>: a table's column, its names.</summary>
	public const int BeginListColumn = 347;

	/// <summary><c>BrtSupBookSrc</c>: another workbook that formulas refer to, through an external link part's relationship.</summary>
	public const int ExternalBook = 355;

	/// <summary><c>BrtSupSelf</c>: the workbook itself, as formulas refer to its sheets.</summary>
	public const int SelfBook = 357;

	/// <summary><c>BrtSupSame</c>: the same workbook, as a link to itself.</summary>
	public const int SameBook = 358;

	/// <summary><c>BrtPlaceholderName</c>: a name of the add-in book before it, which a formula's <c>PtgNameX</c> calls.</summary>
	public const int PlaceholderName = 361;

	/// <summary><c>BrtExternSheet</c>: the sheets 3-D references name, by book.</summary>
	public const int ExternSheet = 362;

	/// <summary><c>BrtArrFmla</c>: an array formula's block and tokens, after its anchor's formula record (Phase 10's step 15b).</summary>
	public const int ArrayFormula = 426;

	/// <summary><c>BrtShrFmla</c>: a shared formula's block and tokens, after its anchor's formula record (Phase 10's step 15b).</summary>
	public const int SharedFormula = 427;

	/// <summary>
	/// <c>BrtTable</c>: a data table's block (an <c>RfX</c> first, as Excel's <c>fill.xlsb</c> confirms), before the table's
	/// first cell, whose cells have no formula records and read their values (Phase 10's step 15b).
	/// </summary>
	public const int DataTable = 428;

	/// <summary><c>BrtWsFmtInfo</c>: a sheet's defaults: the columns' width and the rows' height and state.</summary>
	public const int SheetFormat = 485;

	/// <summary><c>BrtBeginCellXFs</c>: the cell formats begin.</summary>
	public const int BeginCellFormats = 617;

	/// <summary><c>BrtEndCellXFs</c>: the cell formats end.</summary>
	public const int EndCellFormats = 618;

	/// <summary><c>BrtSupAddin</c>: the add-ins, whose functions formulas call; its names follow it (<see cref="PlaceholderName"/>).</summary>
	public const int AddInBook = 667;
}

/// <summary>
/// Reads the fields of a BIFF12 record's body in order, each checked against the bytes the record has left: a field cut
/// short, or a string longer than its record or than its type allows, throws <see cref="InvalidDataException"/> at the
/// record (<see cref="Biff12Records.Error(string)"/>), before anything is allocated from its count. A string's count is
/// named for its message (<c>field's length</c>) only when it throws, so that a read allocates nothing (step 18x's finding
/// 1: the name was made for each string read, 56 bytes a text cell), through overloads of their own, so that the other
/// readers, which every cell calls, keep the IL they had (step 18x's review, B1).
/// </summary>
internal ref struct Biff12Body
{
	private readonly ReadOnlySpan<byte> body;
	private readonly Biff12Records records;
	private readonly string record;
	private int position;

	/// <summary>Creates the reader of a body.</summary>
	/// <param name="body">The record's body.</param>
	/// <param name="records">The records it was read from, for errors at its offset.</param>
	/// <param name="record">The record, for errors, such as "a BrtBundleSh".</param>
	public Biff12Body(ReadOnlySpan<byte> body, Biff12Records records, string record)
	{
		this.body = body;
		this.records = records;
		this.record = record;
		position = 0;
	}

	/// <summary>The bytes of the body not read yet.</summary>
	public readonly int Remaining => body.Length - position;

	/// <summary>Reads a 4-byte unsigned integer.</summary>
	/// <param name="field">The field, for errors, such as "flags".</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The record has fewer than 4 bytes left.</exception>
	public uint ReadUInt32(string field) => BinaryPrimitives.ReadUInt32LittleEndian(Take(4, field));

	/// <summary>Reads a 4-byte signed integer.</summary>
	/// <param name="field">The field, for errors, such as "column".</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The record has fewer than 4 bytes left.</exception>
	public int ReadInt32(string field) => BinaryPrimitives.ReadInt32LittleEndian(Take(4, field));

	/// <summary>Reads an 8-byte IEEE 754 double (<c>Xnum</c>).</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The value, whatever its bits are: a NaN or an infinity too.</returns>
	/// <exception cref="InvalidDataException">The record has fewer than 8 bytes left.</exception>
	public double ReadDouble(string field) => BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(Take(8, field)));

	/// <summary>Reads a 2-byte unsigned integer.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The record has fewer than 2 bytes left.</exception>
	public ushort ReadUInt16(string field) => BinaryPrimitives.ReadUInt16LittleEndian(Take(2, field));

	/// <summary>Reads a byte.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The record has no byte left.</exception>
	public byte ReadByte(string field) => Take(1, field)[0];

	/// <summary>Reads bytes whose count a field gave.</summary>
	/// <param name="count">The count.</param>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The bytes, in the body.</returns>
	/// <exception cref="InvalidDataException">The record has fewer bytes left than the count.</exception>
	public ReadOnlySpan<byte> ReadBytes(long count, string field) => Take(count, field);

	/// <summary>Reads a string (<c>XLWideString</c>: a 4-byte count of characters, then UTF-16) as UTF-16 bytes, to be transcoded.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <param name="maxCharacters">The most characters the field can have.</param>
	/// <returns>The string's UTF-16 bytes, in the body.</returns>
	/// <exception cref="InvalidDataException">The count is past <paramref name="maxCharacters"/> or the record's bytes.</exception>
	public ReadOnlySpan<byte> ReadCharacters(string field, int maxCharacters) => Characters(ReadLength(field), field, maxCharacters);

	/// <summary>Reads a string (<c>XLWideString</c>), its lone surrogates made U+FFFD.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <param name="maxCharacters">The most characters the field can have: as many as its record holds by default.</param>
	/// <returns>The string.</returns>
	/// <exception cref="InvalidDataException">The count is past <paramref name="maxCharacters"/> or the record's bytes.</exception>
	public string ReadString(string field, int maxCharacters = int.MaxValue) => Biff12Text.Decode(ReadCharacters(field, maxCharacters));

	/// <summary>Reads a string that can be null (<c>XLNullableWideString</c>: a count of 0xFFFFFFFF is null).</summary>
	/// <param name="field">The field, for errors.</param>
	/// <param name="maxCharacters">The most characters the field can have: as many as its record holds by default.</param>
	/// <returns>The string, or <see langword="null"/>.</returns>
	/// <exception cref="InvalidDataException">The count is past <paramref name="maxCharacters"/> or the record's bytes.</exception>
	public string? ReadNullableString(string field, int maxCharacters = int.MaxValue)
	{
		var count = ReadLength(field);

		return count == uint.MaxValue ? null : Biff12Text.Decode(Characters(count, field, maxCharacters));
	}

	/// <summary>Reads a string's 4-byte count of characters, named for an error as the field's length (<c>name's length</c>).</summary>
	/// <param name="field">The string's field, for errors.</param>
	/// <returns>The count.</returns>
	/// <exception cref="InvalidDataException">The record has fewer than 4 bytes left.</exception>
	private uint ReadLength(string field) => BinaryPrimitives.ReadUInt32LittleEndian(Take(4, field, "'s length"));

	/// <summary>Takes a string's characters, once its count is read.</summary>
	/// <param name="count">The count of characters.</param>
	/// <param name="field">The field, for errors.</param>
	/// <param name="maxCharacters">The most characters the field can have.</param>
	/// <returns>The characters' UTF-16 bytes, in the body.</returns>
	/// <exception cref="InvalidDataException">The count is past <paramref name="maxCharacters"/> or the record's bytes.</exception>
	private ReadOnlySpan<byte> Characters(uint count, string field, int maxCharacters)
	{
		if (count > (uint)maxCharacters)
		{
			throw records.Error($"{record}'s {field} has {count} characters, more than the {maxCharacters} it can have");
		}

		return Take(2L * count, field);
	}

	/// <summary>Takes the body's next bytes.</summary>
	/// <param name="count">The bytes.</param>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The bytes, in the body.</returns>
	/// <exception cref="InvalidDataException">The record has fewer bytes left.</exception>
	private ReadOnlySpan<byte> Take(long count, string field)
	{
		if (count > Remaining)
		{
			throw records.Error($"{record}'s {field} needs {count} bytes, and the record has {Remaining} left");
		}

		var bytes = body.Slice(position, (int)count);
		position += (int)count;

		return bytes;
	}

	/// <summary>
	/// Takes the body's next bytes, a part of a field: <see cref="Take(long, string)"/>, the part joined to the field's name
	/// only when the bytes are missing, for the string readers alone.
	/// </summary>
	/// <param name="count">The bytes.</param>
	/// <param name="field">The field, for errors.</param>
	/// <param name="part">The part of the field they are, for errors: <c>'s length</c>.</param>
	/// <returns>The bytes, in the body.</returns>
	/// <exception cref="InvalidDataException">The record has fewer bytes left.</exception>
	private ReadOnlySpan<byte> Take(long count, string field, string part)
	{
		if (count > Remaining)
		{
			throw records.Error($"{record}'s {field}{part} needs {count} bytes, and the record has {Remaining} left");
		}

		var bytes = body.Slice(position, (int)count);
		position += (int)count;

		return bytes;
	}
}

/// <summary>
/// BIFF12's text, UTF-16 in little-endian order, as .NET strings and as UTF-8: a surrogate that isn't half of a pair becomes
/// U+FFFD, as <see cref="XmlText.DecodeEscapes"/> makes an escaped one. The binary format has no <c>_xHHHH_</c> escapes and
/// no white space to trim: its text is read as stored.
/// </summary>
internal static class Biff12Text
{
	/// <summary>Strings of at most this many characters ask a table for three bytes each, rather than counting their UTF-8 first.</summary>
	private const int Guessed = 256;

	/// <summary>Decodes UTF-16 text into a string.</summary>
	/// <param name="utf16">The text's bytes, little-endian.</param>
	/// <returns>The string.</returns>
	public static string Decode(ReadOnlySpan<byte> utf16)
	{
		return Encoding.Unicode.GetString(utf16);
	}

	/// <summary>The bytes UTF-16 text takes as UTF-8, a lone surrogate as U+FFFD's three.</summary>
	/// <param name="utf16">The text's bytes, little-endian.</param>
	/// <returns>The bytes.</returns>
	public static int Utf8Length(ReadOnlySpan<byte> utf16)
	{
		var bytes = 0;
		var count = utf16.Length / 2;
		for (var i = 0; i < count; i++)
		{
			var c = (int)BinaryPrimitives.ReadUInt16LittleEndian(utf16.Slice(2 * i));
			if (c < 0x80)
			{
				bytes++;
			}
			else if (c < 0x800)
			{
				bytes += 2;
			}
			else if (c is >= 0xD800 and <= 0xDBFF && i + 1 < count && BinaryPrimitives.ReadUInt16LittleEndian(utf16.Slice(2 * (i + 1))) is >= 0xDC00 and <= 0xDFFF)
			{
				bytes += 4;
				i++;
			}
			else
			{
				bytes += 3;
			}
		}

		return bytes;
	}

	/// <summary>Transcodes UTF-16 text into UTF-8.</summary>
	/// <param name="utf16">The text's bytes, little-endian.</param>
	/// <param name="utf8">Where the UTF-8 goes: at least <see cref="Utf8Length"/> bytes, or three a character.</param>
	/// <returns>The bytes written.</returns>
	/// <exception cref="ArgumentException"><paramref name="utf8"/> is too small.</exception>
	public static int Transcode(ReadOnlySpan<byte> utf16, Span<byte> utf8)
	{
		var count = utf16.Length / 2;
		if (count == 0)
		{
			return 0;
		}

		ReadOnlySpan<char> chars;
		if (BitConverter.IsLittleEndian)
		{
			chars = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(utf16.Slice(0, 2 * count));
		}
		else
		{
			var swapped = new char[count];
			for (var i = 0; i < count; i++)
			{
				swapped[i] = (char)BinaryPrimitives.ReadUInt16LittleEndian(utf16.Slice(2 * i));
			}

			chars = swapped;
		}

		if (System.Text.Unicode.Utf8.FromUtf16(chars, utf8, out _, out var written) != OperationStatus.Done)
		{
			throw new ArgumentException("The UTF-8 doesn't fit.", nameof(utf8));
		}

		return written;
	}

	/// <summary>
	/// Adds UTF-16 text to the current string of a table being built, as UTF-8: three bytes asked a character for a short
	/// string, and for a long one, or one near the table's limit, its UTF-8's exact bytes, so that a table at its limit takes
	/// what fits.
	/// </summary>
	/// <param name="utf16">The text's bytes, little-endian.</param>
	/// <param name="builder">The table.</param>
	/// <exception cref="InvalidDataException">The text passes what the table can hold, or its limit.</exception>
	public static void Append(ReadOnlySpan<byte> utf16, SharedStrings.Builder builder)
	{
		var count = utf16.Length / 2;
		if (count == 0)
		{
			return;
		}

		var room = 3L * count;
		if (count > Guessed || room > builder.Room)
		{
			room = Utf8Length(utf16);
		}

		builder.Advance(Transcode(utf16, builder.GetSpan((int)room)));
	}
}
