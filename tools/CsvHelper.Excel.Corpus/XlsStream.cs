using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// An <c>.xls</c>'s <c>Workbook</c> stream as the corpus tool reads and patches it, by its BIFF8 records' 4-byte headers
/// ([MS-XLS] 2.1.4): whether it is encrypted, what its globals begin with and how its <c>FilePass</c> encrypts it, and
/// records inserted with the stream's offsets moved past them. The tests link this file, so it reads no file and needs
/// nothing of Windows.
/// </summary>
internal static class XlsStream
{
	/// <summary><c>BOF</c>.</summary>
	public const ushort Bof = 0x0809;

	/// <summary><c>EOF</c>.</summary>
	public const ushort Eof = 0x000A;

	/// <summary><c>FilePass</c>: the workbook's encryption.</summary>
	public const ushort FilePass = 0x002F;

	/// <summary><c>WriteProtect</c>: the workbook has a password to modify; [MS-XLS]'s globals begin <c>BOF [WriteProtect] [FilePass]</c>.</summary>
	public const ushort WriteProtect = 0x0086;

	/// <summary><c>FileSharing</c>: the password to modify's hash and the name of the user who saved it.</summary>
	public const ushort FileSharing = 0x005B;

	/// <summary><c>Lbl</c>: a defined name.</summary>
	public const ushort Lbl = 0x0018;

	/// <summary><c>Continue</c>: the rest of the record before it.</summary>
	public const ushort Continue = 0x003C;

	/// <summary><c>BoundSheet8</c>, whose first 4 bytes (<c>lbPlyPos</c>) are its sheet's <c>BOF</c>'s offset in the stream.</summary>
	public const ushort BoundSheet = 0x0085;

	/// <summary><c>Index</c>, whose <c>ibXF</c> (unless 0) and <c>rgibRw</c> are offsets in the stream.</summary>
	public const ushort Index = 0x020B;

	/// <summary><c>ExtSST</c>, whose strings' <c>ib</c> are offsets in the stream.</summary>
	public const ushort ExtSst = 0x00FF;

	/// <summary><c>SST</c>: the shared strings.</summary>
	public const ushort Sst = 0x00FC;

	/// <summary><c>DefColWidth</c>, which an <c>Index</c>'s <c>ibXF</c> points at.</summary>
	public const ushort DefColWidth = 0x0055;

	/// <summary><c>DBCell</c>, which each of an <c>Index</c>'s <c>rgibRw</c> points at.</summary>
	public const ushort DbCell = 0x00D7;

	/// <summary>The names of the records a workbook's globals begin with, for <see cref="Describe"/>.</summary>
	private static readonly Dictionary<ushort, string> RecordNames = new()
	{
		[Bof] = "BOF",
		[Eof] = "EOF",
		[FilePass] = "FilePass",
		[WriteProtect] = "WriteProtect",
		[FileSharing] = "FileSharing",
		[0x0060] = "Template",
		[0x00E1] = "InterfaceHdr",
		[0x00C1] = "Mms",
		[0x00E2] = "InterfaceEnd",
		[0x005C] = "WriteAccess",
		[0x0042] = "CodePage",
		[0x0161] = "DSF",
		[0x01C0] = "Excel9File",
		[0x013D] = "RRTabId",
		[0x00D3] = "ObProj",
		[0x009C] = "BuiltInFnGroupCount",
		[0x0194] = "UsrExcl",
		[0x0195] = "FileLock",
		[0x0019] = "WinProtect",
		[0x0012] = "Protect",
		[0x0013] = "Password",
		[0x01AF] = "Prot4Rev",
		[0x01BC] = "Prot4RevPass",
		[0x003D] = "Window1",
	};

	/// <summary>A stream's records, from its start, each by its header; trailing bytes too few for a header are left out.</summary>
	/// <param name="stream">The stream.</param>
	/// <returns>The records.</returns>
	/// <exception cref="InvalidOperationException">A record's body passes the stream's end.</exception>
	public static List<XlsRecord> Records(byte[] stream)
	{
		var records = new List<XlsRecord>();
		for (var offset = 0; offset + 4 <= stream.Length;)
		{
			var record = new XlsRecord(offset, BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(offset)), BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(offset + 2)));
			if (record.Body + record.Length > stream.Length)
			{
				throw new InvalidOperationException($"The record 0x{record.Type:X4} at {offset} passes the stream's end, {stream.Length}.");
			}

			records.Add(record);
			offset = record.Body + record.Length;
		}

		return records;
	}

	/// <summary>
	/// Whether a <c>Workbook</c> stream is encrypted: its first record a <c>BOF</c>, and a <c>FilePass</c> among its globals'
	/// records before their <c>EOF</c>, as msoffcrypto-tool's <c>is_encrypted</c> has it. That is wider than [MS-XLS], whose
	/// <c>FilePass</c> comes right after the <c>BOF</c>, or after a <c>WriteProtect</c> there (a password to modify), which
	/// is the case it is for: the privacy check would rather take too many files for encrypted than too few.
	/// </summary>
	/// <param name="stream">The stream.</param>
	/// <returns>Whether it is.</returns>
	public static bool IsEncrypted(byte[] stream)
	{
		if (stream.Length < 4 || BinaryPrimitives.ReadUInt16LittleEndian(stream) != Bof)
		{
			return false;
		}

		for (var offset = 0; offset + 4 <= stream.Length;)
		{
			var type = BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(offset));
			if (type == FilePass)
			{
				return true;
			}

			if (type == Eof)
			{
				return false;
			}

			offset += 4 + BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(offset + 2));
		}

		return false;
	}

	/// <summary>The types of a stream's first records, by name where <see cref="RecordNames"/> has it, such as <c>BOF, WriteProtect, FilePass</c>.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="count">How many records.</param>
	/// <returns>The text.</returns>
	/// <exception cref="InvalidOperationException">A record passes the stream's end.</exception>
	public static string Describe(byte[] stream, int count) =>
		string.Join(", ", Records(stream).Take(count).Select(r => RecordNames.TryGetValue(r.Type, out var name) ? name : $"0x{r.Type:X4}"));

	/// <summary>
	/// How a <c>FilePass</c>'s body says the stream is encrypted ([MS-XLS] 2.4.117, [MS-OFFCRYPTO] 2.3.5 and 2.3.6): XOR
	/// obfuscation, binary RC4 (1.1), or RC4 CryptoAPI with its version and key size (2.2, 3.2 or 4.2; a key size of 0 is
	/// 40 bits).
	/// </summary>
	/// <param name="body">The body.</param>
	/// <returns>The text, such as <c>RC4 CryptoAPI 4.2, 128-bit</c>.</returns>
	public static string FilePassKind(byte[] body)
	{
		if (body.Length < 2)
		{
			return "too short";
		}

		var kind = BinaryPrimitives.ReadUInt16LittleEndian(body);
		if (kind == 0)
		{
			return "XOR obfuscation";
		}

		if (kind != 1 || body.Length < 6)
		{
			return $"type {kind}";
		}

		var major = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2));
		var minor = BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(4));
		if (major == 1 && minor == 1)
		{
			return "binary RC4 1.1";
		}

		if (major is not (2 or 3 or 4) || minor != 2 || body.Length < 34)
		{
			return $"RC4 {major}.{minor}";
		}

		// The version, the flags and the header's size; then the header, whose fifth field is the key's size.
		var bits = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(6 + 4 + 4 + 16));

		return $"RC4 CryptoAPI {major}.{minor}, {(bits == 0 ? 40 : bits)}-bit";
	}

	/// <summary>A record: its type, its body's length and its body.</summary>
	/// <param name="type">The type.</param>
	/// <param name="body">The body: at most 8,224 bytes.</param>
	/// <returns>The record's bytes.</returns>
	/// <exception cref="ArgumentException">The body is longer than a record holds.</exception>
	public static byte[] Record(ushort type, byte[] body)
	{
		if (body.Length > 8224)
		{
			throw new ArgumentException($"A record's body is at most 8,224 bytes, not {body.Length}.", nameof(body));
		}

		var record = new byte[4 + body.Length];
		BinaryPrimitives.WriteUInt16LittleEndian(record, type);
		BinaryPrimitives.WriteUInt16LittleEndian(record.AsSpan(2), (ushort)body.Length);
		body.CopyTo(record, 4);

		return record;
	}

	/// <summary>
	/// Inserts whole records into a stream at a record's start, and moves the stream's offsets at or past it as Excel writes
	/// them: each <c>BoundSheet8</c>'s <c>lbPlyPos</c>, each <c>Index</c>'s <c>ibXF</c> (unless 0) and <c>rgibRw</c>, and
	/// each <c>ExtSST</c> string's <c>ib</c>. Then each offset is checked: <c>lbPlyPos</c> at a <c>BOF</c>, <c>ibXF</c> at a
	/// <c>DefColWidth</c>, <c>rgibRw</c> at a <c>DBCell</c>, and <c>ib</c> less its <c>cbOffset</c> at an <c>SST</c> or a
	/// <c>Continue</c>.
	/// </summary>
	/// <param name="stream">The stream.</param>
	/// <param name="at">The offset of the record before which the records go, or the stream's length.</param>
	/// <param name="records">The records' bytes, headers and bodies.</param>
	/// <returns>The new stream.</returns>
	/// <exception cref="ArgumentException">The place isn't a record's start, or the records aren't whole.</exception>
	/// <exception cref="InvalidOperationException">A record passes its stream's end, or an offset doesn't point at the record it must.</exception>
	public static byte[] Insert(byte[] stream, int at, byte[] records)
	{
		var before = Records(stream);
		if (at != stream.Length && !before.Any(r => r.Offset == at))
		{
			throw new ArgumentException($"{at} isn't a record's start.", nameof(at));
		}

		if (Records(records).Sum(r => 4 + r.Length) != records.Length)
		{
			throw new ArgumentException("The records aren't whole.", nameof(records));
		}

		var output = new byte[stream.Length + records.Length];
		stream.AsSpan(0, at).CopyTo(output);
		records.CopyTo(output, at);
		stream.AsSpan(at).CopyTo(output.AsSpan(at + records.Length));
		foreach (var record in before)
		{
			var body = (record.Offset < at ? record.Offset : record.Offset + records.Length) + 4;
			foreach (var field in Offsets(output, record.Type, body, record.Length))
			{
				var offset = BinaryPrimitives.ReadUInt32LittleEndian(output.AsSpan(field));
				if (offset >= at)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(field), offset + (uint)records.Length);
				}
			}
		}

		CheckOffsets(output);

		return output;
	}

	/// <summary>Checks that a stream's offsets point at the records they must (see <see cref="Insert"/>).</summary>
	/// <param name="stream">The stream.</param>
	/// <exception cref="InvalidOperationException">One doesn't.</exception>
	public static void CheckOffsets(byte[] stream)
	{
		var records = Records(stream);
		var starts = records.ToDictionary(r => r.Offset, r => r.Type);
		foreach (var record in records)
		{
			foreach (var field in Offsets(stream, record.Type, record.Body, record.Length))
			{
				var offset = (int)BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(field));
				ushort[] expected;
				switch (record.Type)
				{
					case BoundSheet:
						expected = [Bof];

						break;
					case Index:
						expected = field == record.Body + 12 ? [DefColWidth] : [DbCell];

						break;
					default:
						// ExtSST: ib less cbOffset, the string's record.
						offset -= BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(field + 4));
						expected = [Sst, Continue];

						break;
				}

				if (!starts.TryGetValue(offset, out var type) || !expected.Contains(type))
				{
					throw new InvalidOperationException($"The record 0x{record.Type:X4} at {record.Offset} has an offset, {offset}, that isn't a 0x{expected[0]:X4}'s start.");
				}
			}
		}
	}

	/// <summary>
	/// The places of a record's offsets in the stream: <c>BoundSheet8</c>'s <c>lbPlyPos</c>; <c>Index</c>'s <c>ibXF</c>
	/// unless it is 0, and its <c>rgibRw</c>; <c>ExtSST</c>'s strings' <c>ib</c>. None for another record.
	/// </summary>
	/// <param name="stream">The stream.</param>
	/// <param name="type">The record's type.</param>
	/// <param name="body">Its body's offset.</param>
	/// <param name="length">Its body's length.</param>
	/// <returns>Each offset's place.</returns>
	private static IEnumerable<int> Offsets(byte[] stream, ushort type, int body, int length)
	{
		switch (type)
		{
			case BoundSheet when length >= 4:
				yield return body;

				break;
			case Index when length >= 16:
				if (BinaryPrimitives.ReadUInt32LittleEndian(stream.AsSpan(body + 12)) != 0)
				{
					yield return body + 12;
				}

				for (var at = 16; at + 4 <= length; at += 4)
				{
					yield return body + at;
				}

				break;
			case ExtSst:
				for (var at = 2; at + 8 <= length; at += 8)
				{
					yield return body + at;
				}

				break;
		}
	}

	/// <summary>A text as an <c>.xls</c> stores a name's or a user's characters: one byte each when every one is Latin-1, else UTF-16.</summary>
	/// <param name="text">The text.</param>
	/// <param name="highByte">Whether it is UTF-16.</param>
	/// <returns>The characters' bytes.</returns>
	public static byte[] Characters(string text, out bool highByte)
	{
		highByte = text.Any(c => c > 0xFF);

		return highByte ? Encoding.Unicode.GetBytes(text) : text.Select(c => (byte)c).ToArray();
	}
}

/// <summary>A BIFF8 record of a <c>Workbook</c> stream.</summary>
/// <param name="Offset">The offset of its 4-byte header.</param>
/// <param name="Type">Its type.</param>
/// <param name="Length">Its body's bytes.</param>
internal readonly record struct XlsRecord(int Offset, ushort Type, int Length)
{
	/// <summary>The offset of its body.</summary>
	public int Body => Offset + 4;
}
