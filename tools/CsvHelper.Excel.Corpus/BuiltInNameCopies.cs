using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// The patched copies of probe A (Phase 10's plan, recommendation 9): built-in names no feature of Excel's makes, added to
/// Excel's own saves, so that Excel's <c>.xlsx</c> save of each copy shows how it reads every code and text. An
/// <c>.xls</c>'s <c>Lbl</c> flags a built-in name with <c>fBuiltin</c> (0x0020) and names it by a one-character code
/// ([MS-XLS] 2.4.150, 2.5.124's table of 14, codes 0 to 13); an <c>.xlsb</c>'s <c>BrtName</c> flags it with <c>fBuiltin</c>
/// (bit 5) and names it by its text ([MS-XLSB] 2.4.718). Each new name takes its formula from a name the workbook has, so
/// that it refers to what that name refers to, and goes after the workbook's last name, so that no formula's name index
/// moves. The tests link this file, so it reads no file and needs nothing of Windows.
/// </summary>
internal static class BuiltInNameCopies
{
	/// <summary>The built-in names' texts, by their <c>.xls</c> codes 0 to 13 ([MS-XLS] 2.5.124).</summary>
	public static readonly string[] Texts =
	[
		"Consolidate_Area", "Auto_Open", "Auto_Close", "Extract", "Database", "Criteria", "Print_Area", "Print_Titles", "Recorder", "Data_Form", "Auto_Activate",
		"Auto_Deactivate", "Sheet_Title", "_FilterDatabase",
	];

	/// <summary>An <c>.xls</c> name's <c>fBuiltin</c>.</summary>
	public const ushort XlsBuiltIn = 0x0020;

	/// <summary>An <c>.xlsb</c> name's <c>fBuiltin</c>.</summary>
	public const uint XlsbBuiltIn = 1 << 5;

	/// <summary>An <c>.xlsb</c> name's <c>fProc</c>, after whose comment more strings follow.</summary>
	private const uint XlsbProcedure = 1 << 3;

	/// <summary><c>BrtName</c>'s record type.</summary>
	private const int BrtName = 39;

	/// <summary>The <c>.xlsb</c> workbook part, as Excel names it.</summary>
	public const string XlsbWorkbookPart = "xl/workbook.bin";

	/// <summary>
	/// A <c>Workbook</c> stream with built-in names added after its last <c>Lbl</c> and its <c>Continue</c>s: each flagged
	/// <c>fBuiltin</c>, with its scope, and the formula (<c>rgce</c> and its extra data) of a name the workbook has, the
	/// stream's offsets moved past them (<see cref="XlsStream.Insert"/>).
	/// </summary>
	/// <param name="stream">The <c>Workbook</c> stream.</param>
	/// <param name="source">The name whose formula each new one takes: a name with no <c>Continue</c>.</param>
	/// <param name="names">Each new name: its text (a code is one character, such as <c>(char)6</c> for <c>Print_Area</c>) and scope (0 the workbook's, else a 1-based <c>BoundSheet8</c>).</param>
	/// <returns>The new stream.</returns>
	/// <exception cref="InvalidOperationException">
	/// The workbook has no such name, its name is followed by a <c>Continue</c>, or an offset doesn't land (<see cref="XlsStream.Insert"/>).
	/// </exception>
	public static byte[] PatchXls(byte[] stream, string source, IEnumerable<(string Name, int Scope)> names) =>
		PatchXls(stream, source, names.Select(n => (n.Name, n.Scope, XlsBuiltIn, (Func<byte[], byte[]>)(formula => formula))));

	/// <summary>
	/// A <c>Workbook</c> stream with names added as <see cref="PatchXls(byte[], string, IEnumerable{ValueTuple{string, int}})"/>
	/// adds them, each flagged <c>fBuiltin</c> or not, and each referring to a range of its own, <c>$A$1</c> down to its
	/// last row in the source name's first column (session K2's names probe, so that Excel's <c>.xlsx</c> tells the names
	/// apart, as K1's review's R1 asked).
	/// </summary>
	/// <param name="stream">The <c>Workbook</c> stream.</param>
	/// <param name="source">The name whose formula each new one takes: one <c>PtgArea3d</c> and nothing more, with no <c>Continue</c>.</param>
	/// <param name="names">Each new name.</param>
	/// <returns>The new stream.</returns>
	/// <exception cref="InvalidOperationException">
	/// The workbook has no such name, its formula isn't one <c>PtgArea3d</c>, or an offset doesn't land (<see cref="XlsStream.Insert"/>).
	/// </exception>
	public static byte[] PatchXlsRanges(byte[] stream, string source, IEnumerable<NameCopy> names) =>
		PatchXls(stream, source, names.Select(n => (n.Name, n.Scope, n.BuiltIn ? XlsBuiltIn : (ushort)0, (Func<byte[], byte[]>)(formula => WithLastRow(formula, false, n.LastRow)))));

	/// <summary>
	/// The core of the <c>.xls</c> patches: a <c>Workbook</c> stream with names added after its last <c>Lbl</c> and its
	/// <c>Continue</c>s, each with its flags, scope and a formula made from the source name's.
	/// </summary>
	/// <param name="stream">The <c>Workbook</c> stream.</param>
	/// <param name="source">The name whose formula each new one's is made from: a name with no <c>Continue</c>.</param>
	/// <param name="names">Each new name: its text, scope, flags, and how its formula is made from the source's.</param>
	/// <returns>The new stream.</returns>
	/// <exception cref="InvalidOperationException">
	/// The workbook has no such name, its name is followed by a <c>Continue</c>, or an offset doesn't land (<see cref="XlsStream.Insert"/>).
	/// </exception>
	private static byte[] PatchXls(byte[] stream, string source, IEnumerable<(string Name, int Scope, ushort Flags, Func<byte[], byte[]> Formula)> names)
	{
		var records = XlsStream.Records(stream);
		var lbls = records.Select((r, i) => (Record: r, Index: i)).Where(p => p.Record.Type == XlsStream.Lbl).ToList();
		var found = lbls.Where(p => XlsName(stream, p.Record) == source).ToList();
		if (found.Count == 0)
		{
			throw new InvalidOperationException($"The workbook has no name {source}.");
		}

		var (lbl, index) = found[0];
		if (index + 1 < records.Count && records[index + 1].Type == XlsStream.Continue)
		{
			throw new InvalidOperationException($"The name {source} runs on into a Continue record.");
		}

		// flags, chKey, cch, cce, reserved3, itab, reserved4-7, then the name's flags and characters, then rgce and rgcb.
		var body = stream.AsSpan(lbl.Body, lbl.Length);
		var cce = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(4));
		var formula = body.Slice(14 + 1 + body[3] * ((body[14] & 1) != 0 ? 2 : 1)).ToArray();
		var added = new MemoryStream();
		foreach (var (name, scope, flags, make) in names)
		{
			var characters = XlsStream.Characters(name, out var highByte);
			var own = make(formula);
			var record = new byte[14 + 1 + characters.Length + own.Length];
			BinaryPrimitives.WriteUInt16LittleEndian(record, flags);
			record[3] = (byte)name.Length;
			BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(4), cce);
			BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(8), (ushort)scope);
			record[14] = (byte)(highByte ? 1 : 0);
			characters.CopyTo(record, 15);
			own.CopyTo(record, 15 + characters.Length);
			var bytes = XlsStream.Record(XlsStream.Lbl, record);
			added.Write(bytes, 0, bytes.Length);
		}

		// After the last Lbl and its Continue records.
		var last = lbls[lbls.Count - 1].Index + 1;
		while (last < records.Count && records[last].Type == XlsStream.Continue)
		{
			last++;
		}

		return XlsStream.Insert(stream, last < records.Count ? records[last].Offset : stream.Length, added.ToArray());
	}

	/// <summary>The names of a <c>Workbook</c> stream's <c>Lbl</c>s, each with its flags, scope and formula's bytes, for checks.</summary>
	/// <param name="stream">The stream.</param>
	/// <returns>Each name's text (a code as its character), flags, scope and <c>rgce</c> with what follows it.</returns>
	/// <exception cref="InvalidOperationException">A record passes the stream's end.</exception>
	public static List<(string Name, ushort Flags, int Scope, byte[] Formula)> XlsNames(byte[] stream)
	{
		var names = new List<(string, ushort, int, byte[])>();
		foreach (var record in XlsStream.Records(stream).Where(r => r.Type == XlsStream.Lbl))
		{
			var body = stream.AsSpan(record.Body, record.Length);
			var formula = body.Slice(14 + 1 + body[3] * ((body[14] & 1) != 0 ? 2 : 1)).ToArray();
			names.Add((XlsName(stream, record), BinaryPrimitives.ReadUInt16LittleEndian(body), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(8)), formula));
		}

		return names;
	}

	/// <summary>
	/// An <c>.xlsb</c>'s workbook part with built-in names added after its last <c>BrtName</c>: each flagged
	/// <c>fBuiltin</c>, with its scope, and the rest (formula and comment) of a name the workbook has.
	/// </summary>
	/// <param name="part">The workbook part's bytes.</param>
	/// <param name="source">The name whose formula each new one takes: one without <c>fProc</c>.</param>
	/// <param name="names">Each new name: its text and scope (0xFFFFFFFF the workbook's, else a 0-based sheet's index).</param>
	/// <returns>The new part.</returns>
	/// <exception cref="InvalidOperationException">The part has no such name, or it has <c>fProc</c>.</exception>
	public static byte[] PatchXlsb(byte[] part, string source, IEnumerable<(string Name, uint Scope)> names) =>
		PatchXlsb(part, source, names.Select(n => (n.Name, n.Scope, XlsbBuiltIn, (Func<byte[], byte[]>)(rest => rest))));

	/// <summary>
	/// An <c>.xlsb</c>'s workbook part with names added as <see cref="PatchXlsb(byte[], string, IEnumerable{ValueTuple{string, uint}})"/>
	/// adds them, each flagged <c>fBuiltin</c> or not, and each referring to a range of its own, as
	/// <see cref="PatchXlsRanges"/> does.
	/// </summary>
	/// <param name="part">The workbook part's bytes.</param>
	/// <param name="source">The name whose formula each new one takes: one <c>PtgArea3d</c> and nothing more, without <c>fProc</c>.</param>
	/// <param name="names">Each new name, its scope 0xFFFFFFFF for the workbook's, else a 0-based sheet's index.</param>
	/// <returns>The new part.</returns>
	/// <exception cref="InvalidOperationException">The part has no such name, it has <c>fProc</c>, or its formula isn't one <c>PtgArea3d</c>.</exception>
	public static byte[] PatchXlsbRanges(byte[] part, string source, IEnumerable<NameCopy> names) =>
		PatchXlsb(part, source, names.Select(n => (n.Name, (uint)n.Scope, n.BuiltIn ? XlsbBuiltIn : 0u, (Func<byte[], byte[]>)(rest => WithLastRow(rest, true, n.LastRow)))));

	/// <summary>
	/// The core of the <c>.xlsb</c> patches: a workbook part with names added after its last <c>BrtName</c>, each with its
	/// flags, scope and the rest of its record (formula and comment) made from the source name's.
	/// </summary>
	/// <param name="part">The workbook part's bytes.</param>
	/// <param name="source">The name whose rest each new one's is made from: one without <c>fProc</c>.</param>
	/// <param name="names">Each new name: its text, scope, flags, and how its rest is made from the source's.</param>
	/// <returns>The new part.</returns>
	/// <exception cref="InvalidOperationException">The part has no such name, or it has <c>fProc</c>.</exception>
	private static byte[] PatchXlsb(byte[] part, string source, IEnumerable<(string Name, uint Scope, uint Flags, Func<byte[], byte[]> After)> names)
	{
		var records = XlsbRecords(part);
		var brtNames = records.Where(r => r.Type == BrtName).ToList();
		var found = brtNames.Where(r => XlsbName(part, r).Name == source).ToList();
		if (found.Count == 0)
		{
			throw new InvalidOperationException($"The workbook has no name {source}.");
		}

		var (_, flags, rest) = XlsbName(part, found[0]);
		if ((flags & XlsbProcedure) != 0)
		{
			throw new InvalidOperationException($"The name {source} is a procedure's, whose record holds more strings.");
		}

		var added = new MemoryStream();
		foreach (var (name, scope, nameFlags, make) in names)
		{
			// flags, chKey, itab, the name (a count of characters and UTF-16), then the source's formula and comment.
			var text = Encoding.Unicode.GetBytes(name);
			var own = make(rest);
			var body = new byte[4 + 1 + 4 + 4 + text.Length + own.Length];
			BinaryPrimitives.WriteUInt32LittleEndian(body, nameFlags);
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(5), scope);
			BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(9), (uint)name.Length);
			text.CopyTo(body, 13);
			own.CopyTo(body, 13 + text.Length);
			var bytes = XlsbRecordBytes(BrtName, body);
			added.Write(bytes, 0, bytes.Length);
		}

		var at = brtNames[brtNames.Count - 1].Offset + brtNames[brtNames.Count - 1].Size;
		var output = new byte[part.Length + added.Length];
		part.AsSpan(0, at).CopyTo(output);
		added.ToArray().CopyTo(output, at);
		part.AsSpan(at).CopyTo(output.AsSpan(at + (int)added.Length));

		return output;
	}

	/// <summary>The names of an <c>.xlsb</c>'s workbook part, each with its flags, scope and what follows its text, for checks.</summary>
	/// <param name="part">The part's bytes.</param>
	/// <returns>Each name's text, flags, scope and the record's bytes after its text.</returns>
	/// <exception cref="InvalidOperationException">A record passes the part's end.</exception>
	public static List<(string Name, uint Flags, uint Scope, byte[] After)> XlsbNames(byte[] part)
	{
		var names = new List<(string, uint, uint, byte[])>();
		foreach (var record in XlsbRecords(part).Where(r => r.Type == BrtName))
		{
			var (name, flags, rest) = XlsbName(part, record);
			names.Add((name, flags, BinaryPrimitives.ReadUInt32LittleEndian(part.AsSpan(record.Body + 5)), rest));
		}

		return names;
	}

	/// <summary>
	/// An <c>.xlsb</c> package with its workbook part replaced: every entry copied in order, by name, the part written
	/// anew, all deflated.
	/// </summary>
	/// <param name="package">The package's bytes.</param>
	/// <param name="patch">Makes the new workbook part from the old.</param>
	/// <returns>The new package's bytes.</returns>
	/// <exception cref="InvalidOperationException">The package has no workbook part.</exception>
	public static byte[] PatchPackage(byte[] package, Func<byte[], byte[]> patch) => PatchPackage(package, [XlsbWorkbookPart], (_, part) => patch(part));

	/// <summary>
	/// A package with parts replaced: every entry copied in order, by name, the parts named written anew, all deflated.
	/// </summary>
	/// <param name="package">The package's bytes.</param>
	/// <param name="parts">The parts to replace.</param>
	/// <param name="patch">Makes a new part from its name and its old bytes.</param>
	/// <returns>The new package's bytes.</returns>
	/// <exception cref="InvalidOperationException">The package lacks a part named.</exception>
	public static byte[] PatchPackage(byte[] package, IReadOnlyCollection<string> parts, Func<string, byte[], byte[]> patch)
	{
		using var input = new ZipArchive(new MemoryStream(package, false), ZipArchiveMode.Read);
		foreach (var name in parts)
		{
			if (input.GetEntry(name) is null)
			{
				throw new InvalidOperationException($"The package has no {name}.");
			}
		}

		var output = new MemoryStream();
		using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
		{
			foreach (var entry in input.Entries)
			{
				var bytes = new MemoryStream();
				using (var stream = entry.Open())
				{
					stream.CopyTo(bytes);
				}

				var data = parts.Contains(entry.FullName) ? patch(entry.FullName, bytes.ToArray()) : bytes.ToArray();
				var copy = zip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
				copy.LastWriteTime = entry.LastWriteTime;
				using var target = copy.Open();
				target.Write(data, 0, data.Length);
			}
		}

		return output.ToArray();
	}

	/// <summary>A part of a package, read whole.</summary>
	/// <param name="package">The package's bytes.</param>
	/// <param name="name">The part's name.</param>
	/// <returns>Its bytes.</returns>
	/// <exception cref="InvalidOperationException">The package has no such part.</exception>
	public static byte[] ReadPart(byte[] package, string name)
	{
		using var zip = new ZipArchive(new MemoryStream(package, false), ZipArchiveMode.Read);
		var entry = zip.GetEntry(name) ?? throw new InvalidOperationException($"The package has no {name}.");
		var bytes = new MemoryStream();
		using (var stream = entry.Open())
		{
			stream.CopyTo(bytes);
		}

		return bytes.ToArray();
	}

	/// <summary>
	/// A name's formula, one <c>PtgArea3d</c> and its extra data, made to refer to its first column from its first row down
	/// to another last row: BIFF8's <c>rgce</c> starts the bytes, BIFF12's comes after its 4-byte <c>cce</c>.
	/// </summary>
	/// <param name="formula">The formula's bytes, and what follows them in the record.</param>
	/// <param name="biff12">Whether it is an <c>.xlsb</c>'s, else an <c>.xls</c>'s.</param>
	/// <param name="lastRow">The 1-based last row.</param>
	/// <returns>The new bytes, the same length.</returns>
	/// <exception cref="InvalidOperationException">The formula isn't one <c>PtgArea3d</c>.</exception>
	private static byte[] WithLastRow(byte[] formula, bool biff12, int lastRow)
	{
		var output = (byte[])formula.Clone();
		var rgce = biff12 ? 4 : 0;
		var size = biff12 ? 15 : 11;
		if ((biff12 ? output.Length < rgce + size : output.Length != size) || output[rgce] != 0x3B || (biff12 && BinaryPrimitives.ReadUInt32LittleEndian(output) != size))
		{
			throw new InvalidOperationException("The source name's formula isn't one PtgArea3d.");
		}

		// ixti, rwFirst and rwLast (2 bytes each in BIFF8, 4 in BIFF12), colFirst and colLast.
		if (biff12)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(rgce + 7), (uint)(lastRow - 1));
			output.AsSpan(rgce + 11, 2).CopyTo(output.AsSpan(rgce + 13));
		}
		else
		{
			BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(rgce + 5), (ushort)(lastRow - 1));
			output.AsSpan(rgce + 7, 2).CopyTo(output.AsSpan(rgce + 9));
		}

		return output;
	}

	/// <summary>An <c>.xls</c> name's text: its characters, a code as one character.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="record">The <c>Lbl</c>.</param>
	/// <returns>The text.</returns>
	private static string XlsName(byte[] stream, XlsRecord record)
	{
		var body = stream.AsSpan(record.Body, record.Length);
		var count = body[3];
		var name = body.Slice(15);

		return (body[14] & 1) != 0
			? Encoding.Unicode.GetString(name.Slice(0, 2 * count).ToArray())
			: new string(name.Slice(0, count).ToArray().Select(b => (char)b).ToArray());
	}

	/// <summary>An <c>.xlsb</c> name's text, flags, and the record's bytes after its text.</summary>
	/// <param name="part">The part's bytes.</param>
	/// <param name="record">The <c>BrtName</c>.</param>
	/// <returns>The text, the flags and the rest.</returns>
	private static (string Name, uint Flags, byte[] After) XlsbName(byte[] part, XlsbRecord record)
	{
		var body = part.AsSpan(record.Body, record.Length);
		var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(9));

		return (Encoding.Unicode.GetString(body.Slice(13, 2 * count).ToArray()), BinaryPrimitives.ReadUInt32LittleEndian(body), body.Slice(13 + 2 * count).ToArray());
	}

	/// <summary>A BIFF12 part's records, each by its header: a type of 1 or 2 bytes and a size of 1 to 4, 7 bits a byte ([MS-XLSB] 2.1.4).</summary>
	/// <param name="part">The part's bytes.</param>
	/// <returns>The records.</returns>
	/// <exception cref="InvalidOperationException">A header or a body passes the part's end.</exception>
	private static List<XlsbRecord> XlsbRecords(byte[] part)
	{
		var records = new List<XlsbRecord>();
		for (var offset = 0; offset < part.Length;)
		{
			var at = offset;
			int Next() => at < part.Length ? part[at++] : throw new InvalidOperationException($"The record at {offset} passes the part's end.");

			var type = Next();
			if ((type & 0x80) != 0)
			{
				type = (type & 0x7F) | (Next() << 7);
			}

			var length = 0;
			for (var k = 0; k < 4; k++)
			{
				var b = Next();
				length |= (b & 0x7F) << (7 * k);
				if ((b & 0x80) == 0)
				{
					break;
				}
			}

			if (at + length > part.Length)
			{
				throw new InvalidOperationException($"The record {type} at {offset} passes the part's end.");
			}

			records.Add(new XlsbRecord(offset, type, at - offset + length, at, length));
			offset = at + length;
		}

		return records;
	}

	/// <summary>A BIFF12 record: its type and its size, 7 bits a byte, then its body.</summary>
	/// <param name="type">The type, under 16,384.</param>
	/// <param name="body">The body.</param>
	/// <returns>The record's bytes.</returns>
	private static byte[] XlsbRecordBytes(int type, byte[] body)
	{
		var bytes = new List<byte>();
		bytes.Add((byte)(type < 0x80 ? type : (type & 0x7F) | 0x80));
		if (type >= 0x80)
		{
			bytes.Add((byte)(type >> 7));
		}

		var length = body.Length;
		do
		{
			var b = (byte)(length & 0x7F);
			length >>= 7;
			bytes.Add((byte)(length > 0 ? b | 0x80 : b));
		}
		while (length > 0);

		bytes.AddRange(body);

		return [.. bytes];
	}

	/// <summary>A BIFF12 record of a part.</summary>
	/// <param name="Offset">The offset of its header.</param>
	/// <param name="Type">Its type.</param>
	/// <param name="Size">Its header's and body's bytes.</param>
	/// <param name="Body">The offset of its body.</param>
	/// <param name="Length">Its body's bytes.</param>
	private readonly record struct XlsbRecord(int Offset, int Type, int Size, int Body, int Length);
}

/// <summary>A name a patched copy adds (<see cref="BuiltInNameCopies.PatchXlsRanges"/>, <see cref="BuiltInNameCopies.PatchXlsbRanges"/>).</summary>
/// <param name="Name">Its text: an <c>.xls</c> code is one character, such as <c>(char)15</c>.</param>
/// <param name="Scope">Its scope: an <c>.xls</c>'s 1-based <c>BoundSheet8</c> or 0, an <c>.xlsb</c>'s 0-based sheet or -1 (0xFFFFFFFF).</param>
/// <param name="BuiltIn">Whether it is flagged <c>fBuiltin</c>.</param>
/// <param name="LastRow">The 1-based last row of its own range, <c>$A$1</c> down to it.</param>
internal readonly record struct NameCopy(string Name, int Scope, bool BuiltIn, int LastRow);
