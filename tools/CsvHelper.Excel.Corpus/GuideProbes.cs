using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// The patched guide probes of Phase 10's session K2 (the plan of steps 14 to 21, recommendation 51): copies of Excel's
/// own <c>.xls</c> files with one thing changed that Excel never writes, so that Excel's answer about each gives the guide
/// a fact no file showed: bit 15 of a row's <c>miyRw</c>, a <c>Row</c> record after its row's cells, compressed strings of
/// bytes 0x80 to 0x9F under a <c>CodePage</c> of 1200 and of 1252, a <c>Number</c> that is a NaN or an infinity, and a
/// <c>BoolErr</c> of an error byte outside [MS-XLS]'s table. Every patch keeps the <c>Workbook</c> stream's length, so the
/// copy is Excel's compound file with the stream written over in its own sectors (<see cref="CompoundExtents"/>). The
/// tests link this file, so it reads no file and needs nothing of Windows.
/// </summary>
internal static class GuideProbes
{
	/// <summary><c>Row</c>.</summary>
	public const ushort Row = 0x0208;

	/// <summary><c>Number</c>: a cell's 8-byte number.</summary>
	public const ushort Number = 0x0203;

	/// <summary><c>BoolErr</c>: a cell's boolean or error.</summary>
	public const ushort BoolErr = 0x0205;

	/// <summary><c>CodePage</c>: the globals' code page, 1200 in every file Excel writes.</summary>
	public const ushort CodePage = 0x0042;

	/// <summary>The record types of cells, each starting with its row: <c>Formula</c>, <c>Blank</c>, <c>Number</c>, <c>Label</c>, <c>BoolErr</c>, <c>RK</c>, <c>MulRk</c>, <c>MulBlank</c>, <c>LabelSst</c>, <c>RString</c>.</summary>
	private static readonly ushort[] Cells = [0x0006, 0x0201, 0x0203, 0x0204, 0x0205, 0x027E, 0x00BD, 0x00BE, 0x00FD, 0x00D6];

	/// <summary>A stream with rows' <c>miyRw</c> set, in place: each row's one <c>Row</c> record in the sheet.</summary>
	/// <param name="stream">The <c>Workbook</c> stream.</param>
	/// <param name="sheet">The sheet's name.</param>
	/// <param name="heights">Each 0-based row and its new <c>miyRw</c>, all 16 bits.</param>
	/// <returns>The new stream.</returns>
	/// <exception cref="InvalidOperationException">The sheet, or one <c>Row</c> record of a row, isn't there.</exception>
	public static byte[] SetRowHeights(byte[] stream, string sheet, IReadOnlyList<(int Row, ushort MiyRw)> heights)
	{
		var output = (byte[])stream.Clone();
		var records = SheetRecords(stream, sheet);
		foreach (var (row, miyRw) in heights)
		{
			// rw, colMic, colMac, then miyRw.
			BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(RowRecord(stream, records, row).Body + 6), miyRw);
		}

		return output;
	}

	/// <summary>
	/// A stream with a sheet's <c>Row</c> records moved after its cells: in each block, every <c>Row</c> record, in its order,
	/// from before the block's cells to just before its <c>DBCell</c>, so that each comes after its row's cells and after the
	/// <c>Row</c> record before it. Each block's <c>DBCell</c> is written again by Excel's rule, which must give each block's
	/// own back before the move; its offsets from a <c>Row</c> record to the cells before it wrap, since [MS-XLS] has no
	/// <c>Row</c> record there. Nothing else moves, since each record stays in its block.
	/// </summary>
	/// <param name="stream">The <c>Workbook</c> stream.</param>
	/// <param name="sheet">The sheet's name.</param>
	/// <returns>The new stream, the same length.</returns>
	/// <exception cref="InvalidOperationException">The sheet isn't there, or the rule doesn't give a <c>DBCell</c> back.</exception>
	public static byte[] MoveRowRecordsAfterCells(byte[] stream, string sheet) => MoveRowRecords(stream, sheet, true);

	/// <summary>
	/// Writes a sheet's records again in their place: in each block, the <c>Row</c> records moved to just before the block's
	/// <c>DBCell</c> when asked, and every <c>DBCell</c> written again by Excel's rule, which must give each one back as it was
	/// first.
	/// </summary>
	/// <param name="stream">The <c>Workbook</c> stream.</param>
	/// <param name="sheet">The sheet's name.</param>
	/// <param name="move">Whether the <c>Row</c> records move; without, the stream comes back as it was.</param>
	/// <returns>The new stream, the same length.</returns>
	/// <exception cref="InvalidOperationException">The sheet isn't there, or the rule doesn't give a <c>DBCell</c> back.</exception>
	public static byte[] MoveRowRecords(byte[] stream, string sheet, bool move)
	{
		var all = XlsStream.Records(stream);
		var records = SheetRecords(stream, sheet);
		foreach (var dbCell in records.Where(r => r.Type == XlsStream.DbCell))
		{
			if (!DbCellBody(stream, records, records.IndexOf(dbCell)).AsSpan().SequenceEqual(stream.AsSpan(dbCell.Body, dbCell.Length)))
			{
				throw new InvalidOperationException($"The DBCell at {dbCell.Offset} isn't as Excel's rule writes it.");
			}
		}

		// The sheet's records in their new order: each block's Row records, in order, before its DBCell.
		var order = new List<XlsRecord>();
		var pending = new List<XlsRecord>();
		foreach (var record in records)
		{
			if (move && record.Type == Row)
			{
				pending.Add(record);

				continue;
			}

			if (record.Type == XlsStream.DbCell)
			{
				order.AddRange(pending);
				pending.Clear();
			}

			order.Add(record);
		}

		if (pending.Count > 0)
		{
			throw new InvalidOperationException($"{sheet} has Row records after its last DBCell.");
		}

		var output = (byte[])stream.Clone();
		var at = records[0].Offset;
		var moved = new List<XlsRecord>();
		foreach (var record in order)
		{
			stream.AsSpan(record.Offset, 4 + record.Length).CopyTo(output.AsSpan(at));
			moved.Add(new XlsRecord(at, record.Type, record.Length));
			at += 4 + record.Length;
		}

		foreach (var dbCell in moved.Where(r => r.Type == XlsStream.DbCell))
		{
			DbCellBody(output, moved, moved.IndexOf(dbCell)).CopyTo(output, dbCell.Body);
		}

		if (XlsStream.Records(output).Count != all.Count)
		{
			throw new InvalidOperationException("The move changed the stream's records.");
		}

		return output;
	}

	/// <summary>
	/// A stream with one compressed string of the shared strings replaced by bytes of the same count, in place: the string
	/// of ASCII given, whose header (its count, then flags 0, compressed and plain) must occur once in the stream, inside an
	/// <c>SST</c> record.
	/// </summary>
	/// <param name="stream">The <c>Workbook</c> stream.</param>
	/// <param name="text">The string, ASCII.</param>
	/// <param name="bytes">Its new bytes, one a character.</param>
	/// <returns>The new stream.</returns>
	/// <exception cref="ArgumentException">The bytes aren't the string's count.</exception>
	/// <exception cref="InvalidOperationException">The string isn't once in an <c>SST</c> record.</exception>
	public static byte[] ReplaceSharedString(byte[] stream, string text, byte[] bytes)
	{
		if (bytes.Length != text.Length)
		{
			throw new ArgumentException($"The new bytes are {bytes.Length}, not the string's {text.Length}.", nameof(bytes));
		}

		var pattern = new byte[3 + text.Length];
		BinaryPrimitives.WriteUInt16LittleEndian(pattern, (ushort)text.Length);
		Encoding.ASCII.GetBytes(text).CopyTo(pattern, 3);
		var found = new List<int>();
		for (var at = stream.AsSpan().IndexOf(pattern); at >= 0;)
		{
			found.Add(at);
			var next = stream.AsSpan(at + 1).IndexOf(pattern);
			at = next < 0 ? -1 : at + 1 + next;
		}

		var sst = XlsStream.Records(stream).Where(r => r.Type == XlsStream.Sst).ToList();
		if (found.Count != 1 || !sst.Any(r => found[0] >= r.Body && found[0] + pattern.Length <= r.Body + r.Length))
		{
			throw new InvalidOperationException($"The string {text} is {found.Count} times in the stream, not once inside an SST record.");
		}

		var output = (byte[])stream.Clone();
		bytes.CopyTo(output, found[0] + 3);

		return output;
	}

	/// <summary>A stream with its globals' one <c>CodePage</c> set, in place.</summary>
	/// <param name="stream">The <c>Workbook</c> stream.</param>
	/// <param name="codePage">The code page.</param>
	/// <returns>The new stream.</returns>
	/// <exception cref="InvalidOperationException">The globals don't have one <c>CodePage</c>.</exception>
	public static byte[] SetCodePage(byte[] stream, ushort codePage)
	{
		var records = XlsStream.Records(stream);
		var end = records.FindIndex(r => r.Type == XlsStream.Eof);
		var found = records.Take(end < 0 ? records.Count : end).Where(r => r.Type == CodePage && r.Length == 2).ToList();
		if (found.Count != 1)
		{
			throw new InvalidOperationException($"The globals have {found.Count} CodePage records, not one.");
		}

		var output = (byte[])stream.Clone();
		BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(found[0].Body), codePage);

		return output;
	}

	/// <summary>A stream with cells' numbers set to any 64 bits, in place: each cell's one <c>Number</c> record in the sheet.</summary>
	/// <param name="stream">The <c>Workbook</c> stream.</param>
	/// <param name="sheet">The sheet's name.</param>
	/// <param name="numbers">Each 0-based row and column, and the number's bits.</param>
	/// <returns>The new stream.</returns>
	/// <exception cref="InvalidOperationException">The sheet, or one <c>Number</c> record of a cell, isn't there.</exception>
	public static byte[] SetNumbers(byte[] stream, string sheet, IReadOnlyList<(int Row, int Column, long Bits)> numbers)
	{
		var output = (byte[])stream.Clone();
		var records = SheetRecords(stream, sheet);
		foreach (var (row, column, bits) in numbers)
		{
			// rw, col, ixfe, then num.
			BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(CellRecord(stream, records, Number, row, column).Body + 6), bits);
		}

		return output;
	}

	/// <summary>A stream with cells' error bytes set, in place: each cell's one <c>BoolErr</c> record in the sheet, an error's.</summary>
	/// <param name="stream">The <c>Workbook</c> stream.</param>
	/// <param name="sheet">The sheet's name.</param>
	/// <param name="errors">Each 0-based row and column, and the error byte.</param>
	/// <returns>The new stream.</returns>
	/// <exception cref="InvalidOperationException">The sheet, or one error's <c>BoolErr</c> record of a cell, isn't there.</exception>
	public static byte[] SetErrors(byte[] stream, string sheet, IReadOnlyList<(int Row, int Column, byte Code)> errors)
	{
		var output = (byte[])stream.Clone();
		var records = SheetRecords(stream, sheet);
		foreach (var (row, column, code) in errors)
		{
			// rw, col, ixfe, then bBoolErr and fError.
			var record = CellRecord(stream, records, BoolErr, row, column);
			if (stream[record.Body + 7] != 1)
			{
				throw new InvalidOperationException($"{sheet}'s cell at row {row + 1}, column {column + 1} holds a boolean, not an error.");
			}

			output[record.Body + 6] = code;
		}

		return output;
	}

	/// <summary>A sheet's substream's records, from its <c>BOF</c> to its <c>EOF</c>, nested substreams' included.</summary>
	/// <param name="stream">The <c>Workbook</c> stream.</param>
	/// <param name="sheet">The sheet's name, as its <c>BoundSheet8</c> has it.</param>
	/// <returns>The records.</returns>
	/// <exception cref="InvalidOperationException">The workbook has no such sheet.</exception>
	public static List<XlsRecord> SheetRecords(byte[] stream, string sheet)
	{
		var records = XlsStream.Records(stream);
		var bof = -1;
		foreach (var record in records.Where(r => r.Type == XlsStream.BoundSheet))
		{
			var body = stream.AsSpan(record.Body, record.Length);
			var count = body[6];
			var name = (body[7] & 1) != 0 ? Encoding.Unicode.GetString(body.Slice(8, 2 * count).ToArray()) : new string(body.Slice(8, count).ToArray().Select(b => (char)b).ToArray());
			if (name == sheet)
			{
				bof = (int)BinaryPrimitives.ReadUInt32LittleEndian(body);
			}
		}

		var start = records.FindIndex(r => r.Offset == bof);
		if (start < 0)
		{
			throw new InvalidOperationException($"The workbook has no sheet {sheet}.");
		}

		var depth = 0;
		for (var i = start; i < records.Count; i++)
		{
			depth += records[i].Type == XlsStream.Bof ? 1 : records[i].Type == XlsStream.Eof ? -1 : 0;
			if (depth == 0)
			{
				return records.GetRange(start, i - start + 1);
			}
		}

		throw new InvalidOperationException($"The sheet {sheet} has no EOF.");
	}

	/// <summary>
	/// A <c>DBCell</c>'s body by Excel's rule: <c>dbRtrw</c>, from the record back to its block's first <c>Row</c>
	/// record; then for each <c>Row</c> record of the block, in row order, the offset of its row's first cell (or of where
	/// it would be: the next row's first cell, or the <c>DBCell</c>), from the block's second <c>Row</c> record for the first
	/// and from the row before's for the rest. A block is the records after the sheet's previous <c>DBCell</c>, or from its
	/// first <c>Row</c> record.
	/// </summary>
	/// <param name="stream">The stream.</param>
	/// <param name="records">The sheet's records, in the stream's order.</param>
	/// <param name="dbCell">The <c>DBCell</c>'s index among them.</param>
	/// <returns>The body.</returns>
	private static byte[] DbCellBody(byte[] stream, List<XlsRecord> records, int dbCell)
	{
		var start = records.FindLastIndex(dbCell - 1, r => r.Type == XlsStream.DbCell) + 1;
		var block = records.GetRange(start, dbCell - start);
		var rows = block.Where(r => r.Type == Row).ToList();
		var cells = block.Where(r => Cells.Contains(r.Type)).ToList();
		var body = new byte[4 + 2 * rows.Count];
		BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)(records[dbCell].Offset - rows[0].Offset));
		int FirstCell(int row) => cells.Where(c => RowOf(stream, c) >= row).Select(c => c.Offset).DefaultIfEmpty(records[dbCell].Offset).First();

		var previous = rows.Count > 1 ? rows[1].Offset : rows[0].Offset + 20;
		var k = 0;
		foreach (var row in rows.OrderBy(r => RowOf(stream, r)))
		{
			var first = FirstCell(RowOf(stream, row));
			BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4 + 2 * k++), unchecked((ushort)(first - previous)));
			previous = first;
		}

		return body;
	}

	/// <summary>A row's one <c>Row</c> record in a sheet.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="records">The sheet's records.</param>
	/// <param name="row">The 0-based row.</param>
	/// <returns>The record.</returns>
	/// <exception cref="InvalidOperationException">The sheet hasn't one.</exception>
	private static XlsRecord RowRecord(byte[] stream, List<XlsRecord> records, int row)
	{
		var found = records.Where(r => r.Type == Row && RowOf(stream, r) == row).ToList();

		return found.Count == 1 ? found[0] : throw new InvalidOperationException($"The sheet has {found.Count} Row records of row {row + 1}, not one.");
	}

	/// <summary>A cell's one record of a type in a sheet.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="records">The sheet's records.</param>
	/// <param name="type">The record's type.</param>
	/// <param name="row">The 0-based row.</param>
	/// <param name="column">The 0-based column.</param>
	/// <returns>The record.</returns>
	/// <exception cref="InvalidOperationException">The sheet hasn't one.</exception>
	private static XlsRecord CellRecord(byte[] stream, List<XlsRecord> records, ushort type, int row, int column)
	{
		var found = records.Where(r => r.Type == type && RowOf(stream, r) == row && BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(r.Body + 2)) == column).ToList();

		return found.Count == 1 ? found[0] : throw new InvalidOperationException($"The sheet has {found.Count} records 0x{type:X4} at row {row + 1}, column {column + 1}, not one.");
	}

	/// <summary>The row of a <c>Row</c> or cell record: its first two bytes.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="record">The record.</param>
	/// <returns>The 0-based row.</returns>
	private static int RowOf(byte[] stream, XlsRecord record) => BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(record.Body));
}
