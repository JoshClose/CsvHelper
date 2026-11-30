using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Writes <c>excel/hidden-norow.xls</c>, the <c>.xls</c> probe of a row with cells but no <c>Row</c> record: Excel's
/// <c>hidden.xls</c> with the <c>Row</c> records of <c>Rows</c>' row 2, under a default height that shows missing rows,
/// and of <c>Tail</c>'s row 5, under one that hides them (<c>DefaultRowHeight.fDyZero</c>), taken out, their cells kept.
/// Excel never writes such a file, and other writers may; the <c>oracle</c> command asks Excel whether it hides each row.
/// What points past the records is fixed as Excel writes it: each <c>BoundSheet8</c>'s <c>lbPlyPos</c>, each <c>Index</c>'s
/// file positions, and each changed block's <c>DBCell</c>. The compound file is Windows' (<see cref="Storage"/>), a copy
/// of Excel's with the new <c>Workbook</c> stream.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class XlsRowProbe
{
	/// <summary>The probe's rows without a <c>Row</c> record: each sheet's name and 0-based row.</summary>
	public static readonly (string Sheet, int Row)[] Rows = [("Rows", 1), ("Tail", 4)];

	/// <summary><c>BOF</c>.</summary>
	private const ushort Bof = 0x0809;

	/// <summary><c>EOF</c>.</summary>
	private const ushort Eof = 0x000A;

	/// <summary><c>BoundSheet8</c>.</summary>
	private const ushort BoundSheet = 0x0085;

	/// <summary><c>Index</c>.</summary>
	private const ushort Index = 0x020B;

	/// <summary><c>Row</c>.</summary>
	private const ushort Row = 0x0208;

	/// <summary><c>DBCell</c>.</summary>
	private const ushort DbCell = 0x00D7;

	/// <summary>The record types of cells, each starting with its row: <c>Formula</c>, <c>Blank</c>, <c>Number</c>, <c>Label</c>, <c>BoolErr</c>, <c>RK</c>, <c>MulRk</c>, <c>MulBlank</c>, <c>LabelSst</c>, <c>RString</c>.</summary>
	private static readonly ushort[] Cells = [0x0006, 0x0201, 0x0203, 0x0204, 0x0205, 0x027E, 0x00BD, 0x00BE, 0x00FD, 0x00D6];

	/// <summary>Writes the probe from <c>excel/hidden.xls</c>.</summary>
	/// <param name="folder">The corpus's <c>excel/</c> folder.</param>
	public static void Write(string folder)
	{
		var source = Path.Combine(folder, "hidden.xls");
		var target = Path.Combine(folder, "hidden-norow.xls");
		var stream = Storage.ReadStream(source, "Workbook") ?? throw new InvalidOperationException($"{source} has no Workbook stream.");

		// The fixes rebuild every DBCell and file position; with nothing taken out, they must give Excel's own stream back.
		if (!RemoveRows(stream, []).AsSpan().SequenceEqual(stream))
		{
			throw new InvalidOperationException($"Rebuilding {source}'s Workbook stream doesn't give it back: its DBCell or Index records aren't as Excel writes them.");
		}

		Storage.CopyReplacing(source, target, 512, "Workbook", RemoveRows(stream, Rows));
		Console.WriteLine($"  {target}");
	}

	/// <summary>Takes the <c>Row</c> records of rows out of a <c>Workbook</c> stream, keeping their cells.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="rows">Each row's sheet name and 0-based row.</param>
	/// <returns>The new stream.</returns>
	/// <exception cref="InvalidOperationException">A sheet or row isn't there, or a block would have no <c>Row</c> left.</exception>
	public static byte[] RemoveRows(byte[] stream, IReadOnlyList<(string Sheet, int Row)> rows)
	{
		var records = Records(stream);
		var byOffset = records.Select((r, i) => (r.Offset, Index: i)).ToDictionary(p => p.Offset, p => p.Index);
		var sheets = records.Where(r => r.Type == BoundSheet).ToDictionary(r => SheetName(stream, r), r => (int)BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(r.Body, 4)));
		var removed = new HashSet<int>();
		foreach (var (sheet, row) in rows)
		{
			var index = sheets.TryGetValue(sheet, out var bof) ? byOffset[bof] : throw new InvalidOperationException($"The workbook has no sheet {sheet}.");
			var found = Substream(records, index).FirstOrDefault(i => records[i].Type == Row && RowOf(stream, records[i]) == row, -1);
			removed.Add(found >= 0 ? found : throw new InvalidOperationException($"{sheet} has no Row record of row {row + 1}."));
		}

		// Each DBCell's block: the Row records since the last DBCell (or the substream's start), and its new length.
		var blocks = new Dictionary<int, List<int>>();
		var pending = new List<int>();
		for (var i = 0; i < records.Count; i++)
		{
			if (records[i].Type is Bof or Eof)
			{
				pending.Clear();
			}
			else if (records[i].Type == Row && !removed.Contains(i))
			{
				pending.Add(i);
			}
			else if (records[i].Type == DbCell)
			{
				blocks[i] = pending.Count > 0 ? [.. pending] : throw new InvalidOperationException($"The block before the DBCell at {records[i].Offset} would have no Row record.");
				pending.Clear();
			}
		}

		// The new position of every record kept.
		var length = new int[records.Count];
		var position = new int[records.Count];
		var next = 0;
		for (var i = 0; i < records.Count; i++)
		{
			length[i] = removed.Contains(i) ? 0 : records[i].Type == DbCell ? 4 + 4 + 2 * blocks[i].Count : 4 + records[i].Length;
			position[i] = next;
			next += length[i];
		}

		int Moved(uint offset) => byOffset.TryGetValue((int)offset, out var i) && !removed.Contains(i) ? position[i] : throw new InvalidOperationException($"No record kept starts at {offset}.");

		var output = new byte[next];
		for (var i = 0; i < records.Count; i++)
		{
			if (removed.Contains(i))
			{
				continue;
			}

			var record = records[i];
			var body = output.AsSpan(position[i] + 4, length[i] - 4);
			BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(position[i]), record.Type);
			BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(position[i] + 2), (ushort)body.Length);
			if (record.Type == DbCell)
			{
				WriteDbCell(stream, records, i, blocks[i], position, body);

				continue;
			}

			stream.AsSpan(record.Body, record.Length).CopyTo(body);
			if (record.Type == BoundSheet)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)Moved(BinaryPrimitives.ReadUInt32LittleEndian(body)));
			}
			else if (record.Type == Index)
			{
				// reserved, rwMic and rwMac, then ibXF (the DefColWidth record's position) and each DBCell's position.
				for (var at = 12; at + 4 <= body.Length; at += 4)
				{
					var offset = BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(at));
					if (offset != 0)
					{
						BinaryPrimitives.WriteUInt32LittleEndian(body.Slice(at), (uint)Moved(offset));
					}
				}
			}
		}

		return output;
	}

	/// <summary>
	/// Writes a <c>DBCell</c>'s body as Excel does: <c>dbRtrw</c>, from the record back to its block's first <c>Row</c>
	/// record; then for each <c>Row</c> record, the offset of its row's first cell (or of where it would be, the next row's
	/// first cell or the <c>DBCell</c>), from the second <c>Row</c> record for the first and from the row before's for the rest.
	/// </summary>
	/// <param name="stream">The stream.</param>
	/// <param name="records">Its records.</param>
	/// <param name="dbCell">The <c>DBCell</c>'s index.</param>
	/// <param name="rows">Its block's <c>Row</c> records' indexes, those kept.</param>
	/// <param name="position">Each record's new position.</param>
	/// <param name="body">The body to write.</param>
	private static void WriteDbCell(byte[] stream, List<Record> records, int dbCell, List<int> rows, int[] position, Span<byte> body)
	{
		BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)(position[dbCell] - position[rows[0]]));

		// The block's cells: from the record after its last Row record to the DBCell.
		var cells = Enumerable.Range(rows[^1] + 1, dbCell - rows[^1] - 1).Where(i => Cells.Contains(records[i].Type)).ToList();
		int FirstCell(int row) => cells.Where(i => RowOf(stream, records[i]) >= row).Select(i => position[i]).DefaultIfEmpty(position[dbCell]).First();

		var previous = rows.Count > 1 ? position[rows[1]] : position[rows[0]] + 20;
		for (var k = 0; k < rows.Count; k++)
		{
			var first = FirstCell(RowOf(stream, records[rows[k]]));
			BinaryPrimitives.WriteUInt16LittleEndian(body.Slice(4 + 2 * k), (ushort)(first - previous));
			previous = first;
		}
	}

	/// <summary>The indexes of a sheet's substream's records, from its <c>BOF</c> to its <c>EOF</c>, nested substreams left out.</summary>
	/// <param name="records">The stream's records.</param>
	/// <param name="bof">The index of the sheet's <c>BOF</c>.</param>
	/// <returns>The indexes.</returns>
	private static IEnumerable<int> Substream(List<Record> records, int bof)
	{
		var depth = 0;
		for (var i = bof; i < records.Count; i++)
		{
			depth += records[i].Type == Bof ? 1 : 0;
			if (depth == 1)
			{
				yield return i;
			}

			if (records[i].Type == Eof && --depth == 0)
			{
				yield break;
			}
		}
	}

	/// <summary>The row of a <c>Row</c> or cell record: its first two bytes.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="record">The record.</param>
	/// <returns>The 0-based row.</returns>
	private static int RowOf(byte[] stream, Record record) => BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(record.Body, 2));

	/// <summary>A <c>BoundSheet8</c>'s sheet name: a <c>ShortXLUnicodeString</c> after the position, the state and the type.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="record">The record.</param>
	/// <returns>The name.</returns>
	private static string SheetName(byte[] stream, Record record)
	{
		var count = stream[record.Body + 6];
		var wide = (stream[record.Body + 7] & 1) != 0;

		return wide ? Encoding.Unicode.GetString(stream, record.Body + 8, 2 * count) : Encoding.Latin1.GetString(stream, record.Body + 8, count);
	}

	/// <summary>A stream's records, each a 2-byte type, a 2-byte length and its body.</summary>
	/// <param name="stream">The stream.</param>
	/// <returns>The records.</returns>
	private static List<Record> Records(byte[] stream)
	{
		var records = new List<Record>();
		for (var offset = 0; offset + 4 <= stream.Length;)
		{
			var length = BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(offset + 2));
			records.Add(new Record(offset, BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(offset)), length));
			offset += 4 + length;
		}

		return records;
	}

	/// <summary>A record of a <c>Workbook</c> stream.</summary>
	/// <param name="Offset">Its position in the stream.</param>
	/// <param name="Type">Its type.</param>
	/// <param name="Length">Its body's length.</param>
	private readonly record struct Record(int Offset, ushort Type, int Length)
	{
		/// <summary>The position of its body.</summary>
		public int Body => Offset + 4;
	}
}
