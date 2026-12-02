using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace CsvHelper.Excel;

/// <summary>
/// Reads the fields of a BIFF8 record's body in order, each checked against the bytes the record has left: a field cut
/// short, or a string longer than its record, throws <see cref="InvalidDataException"/> at the record
/// (<see cref="Biff8Records.Error(string)"/>), before anything is allocated from its count. A string's count and flags are
/// named for their messages (<c>field's length</c>, <c>field's flags</c>) only when they throw, so that a read allocates
/// nothing (step 18x's finding 1: the name was made for each string read, 48 bytes a text cell), through overloads of
/// their own, so that the other readers, which every cell calls, keep the IL they had (step 18x's review, B1).
/// </summary>
internal ref struct Biff8Body
{
	private readonly ReadOnlySpan<byte> body;
	private readonly Biff8Records records;
	private readonly string record;
	private int position;

	/// <summary>Creates the reader of a body.</summary>
	/// <param name="body">The record's body.</param>
	/// <param name="records">The records it was read from, for errors at its offset.</param>
	/// <param name="record">The record, for errors, such as "a BoundSheet8".</param>
	public Biff8Body(ReadOnlySpan<byte> body, Biff8Records records, string record)
	{
		this.body = body;
		this.records = records;
		this.record = record;
		position = 0;
	}

	/// <summary>The bytes of the body not read yet.</summary>
	public readonly int Remaining => body.Length - position;

	/// <summary>Reads a byte.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The record has no byte left.</exception>
	public byte ReadByte(string field) => Take(1, field)[0];

	/// <summary>Reads a 2-byte unsigned integer.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The record has fewer than 2 bytes left.</exception>
	public ushort ReadUInt16(string field) => BinaryPrimitives.ReadUInt16LittleEndian(Take(2, field));

	/// <summary>Reads a 2-byte signed integer.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The record has fewer than 2 bytes left.</exception>
	public short ReadInt16(string field) => BinaryPrimitives.ReadInt16LittleEndian(Take(2, field));

	/// <summary>Reads a 4-byte unsigned integer.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The record has fewer than 4 bytes left.</exception>
	public uint ReadUInt32(string field) => BinaryPrimitives.ReadUInt32LittleEndian(Take(4, field));

	/// <summary>Reads an 8-byte IEEE 754 double (<c>Xnum</c>).</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The value, whatever its bits are: a NaN or an infinity too.</returns>
	/// <exception cref="InvalidDataException">The record has fewer than 8 bytes left.</exception>
	public double ReadDouble(string field) => BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(Take(8, field)));

	/// <summary>Reads bytes whose count a field gave.</summary>
	/// <param name="count">The count.</param>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The bytes, in the body.</returns>
	/// <exception cref="InvalidDataException">The record has fewer bytes left than the count.</exception>
	public ReadOnlySpan<byte> ReadBytes(long count, string field) => Take(count, field);

	/// <summary>
	/// Reads the characters of a string in the record, after its count: its flags byte (<c>fHighByte</c>, bit 0: UTF-16 when
	/// set, else Latin-1, decision 31), then its characters, which must fit the record.
	/// </summary>
	/// <param name="count">The count of characters.</param>
	/// <param name="field">The field, for errors.</param>
	/// <param name="highByte">Whether the characters are UTF-16.</param>
	/// <returns>The characters' bytes, in the body.</returns>
	/// <exception cref="InvalidDataException">The flags byte or the characters are past the record.</exception>
	public ReadOnlySpan<byte> ReadCharacters(int count, string field, out bool highByte)
	{
		highByte = (Take(1, field, "'s flags")[0] & 1) != 0;

		return Take(highByte ? 2L * count : count, field);
	}

	/// <summary>Reads a <c>ShortXLUnicodeString</c> (a 1-byte count, the flags, the characters) into a string, lone surrogates U+FFFD.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The string.</returns>
	/// <exception cref="InvalidDataException">The string is past the record.</exception>
	public string ReadShortString(string field)
	{
		var count = Take(1, field, "'s length")[0];
		var bytes = ReadCharacters(count, field, out var high);

		return Biff8Text.Decode(bytes, high);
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
	/// <param name="part">The part of the field they are, for errors: <c>'s flags</c> or <c>'s length</c>.</param>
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
/// Reads a BIFF8 record and the <c>Continue</c> records after it as one ([MS-XLS] 2.1.5), from the chain
/// <see cref="Biff8Records.TryReadContinued"/> hands out, never joined into a buffer of its own: a field runs on from one
/// record's body into the next one's, but a string's characters, which start again after a flags byte at each record's start
/// (Latin-1 or UTF-16 by its bit 0), as [MS-XLS] 2.5.293 says. Every read is checked against the bytes the chain has left.
/// A string's count and flags are named for their messages only when they throw, through overloads of their own
/// (step 18x's finding 1 and its review, B1).
/// </summary>
internal ref struct ContinuedReader
{
	private readonly ReadOnlySpan<byte> chain;
	private readonly Biff8Records records;
	private readonly string record;
	// The place of the next byte, and the end of the body it is in.
	private int position;
	private int pieceEnd;

	/// <summary>Creates the reader of a record and its <c>Continue</c>s.</summary>
	/// <param name="chain">The record's header and body, then each <c>Continue</c>'s, as <see cref="Biff8Records.TryReadContinued"/> gives them.</param>
	/// <param name="records">The records they were read from, for errors at the record's offset.</param>
	/// <param name="record">The record, for errors, such as "a Lbl".</param>
	public ContinuedReader(ReadOnlySpan<byte> chain, Biff8Records records, string record)
	{
		this.chain = chain;
		this.records = records;
		this.record = record;
		position = Biff8Records.HeaderSize;
		pieceEnd = Biff8Records.HeaderSize + BinaryPrimitives.ReadUInt16LittleEndian(chain.Slice(2));
	}

	/// <summary>The bytes of the record and its <c>Continue</c>s not read yet, headers not counted.</summary>
	public readonly long Remaining
	{
		get
		{
			var left = (long)pieceEnd - position;
			for (var at = pieceEnd; at < chain.Length; at += Biff8Records.HeaderSize + BinaryPrimitives.ReadUInt16LittleEndian(chain.Slice(at + 2)))
			{
				left += BinaryPrimitives.ReadUInt16LittleEndian(chain.Slice(at + 2));
			}

			return left;
		}
	}

	/// <summary>Reads a byte, from the next <c>Continue</c> when the body before has none left.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The records have no byte left.</exception>
	public byte ReadByte(string field)
	{
		NextPiece(field, 1);

		return chain[position++];
	}

	/// <summary>Reads a 2-byte unsigned integer, its bytes in one body or two.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The records have fewer than 2 bytes left.</exception>
	public ushort ReadUInt16(string field) => (ushort)(ReadByte(field) | (ReadByte(field) << 8));

	/// <summary>Reads a 2-byte signed integer, its bytes in one body or two.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The records have fewer than 2 bytes left.</exception>
	public short ReadInt16(string field) => (short)ReadUInt16(field);

	/// <summary>Reads a 4-byte unsigned integer, its bytes in one body or more.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The records have fewer than 4 bytes left.</exception>
	public uint ReadUInt32(string field) => ReadUInt16(field) | ((uint)ReadUInt16(field) << 16);

	/// <summary>Skips bytes, across bodies: a field's that the reader doesn't need, such as rich text runs.</summary>
	/// <param name="count">The bytes.</param>
	/// <param name="field">The field, for errors.</param>
	/// <exception cref="InvalidDataException">The records have fewer bytes left.</exception>
	public void Skip(long count, string field)
	{
		var left = count;
		while (left > 0)
		{
			NextPiece(field, left);
			var take = (int)Math.Min(left, pieceEnd - position);
			position += take;
			left -= take;
		}
	}

	/// <summary>Takes the rest of the record and its <c>Continue</c>s, as bytes: a name's formula's extra data.</summary>
	/// <returns>The bytes.</returns>
	public byte[] ReadRest()
	{
		var rest = new byte[Remaining];
		var done = 0;
		while (done < rest.Length)
		{
			NextPiece("rest", rest.Length - done);
			var take = pieceEnd - position;
			chain.Slice(position, take).CopyTo(rest.AsSpan(done));
			position += take;
			done += take;
		}

		return rest;
	}

	/// <summary>Reads bytes into an array, across bodies: a name's formula's tokens.</summary>
	/// <param name="count">The bytes.</param>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The bytes.</returns>
	/// <exception cref="InvalidDataException">The records have fewer bytes left; checked before the array is made.</exception>
	public byte[] ReadBytes(int count, string field)
	{
		if (count > Remaining)
		{
			throw records.Error($"{record}'s {field} needs {count} bytes, and the record and its Continue records have {Remaining} left");
		}

		var bytes = new byte[count];
		var done = 0;
		while (done < count)
		{
			NextPiece(field, count - done);
			var take = Math.Min(count - done, pieceEnd - position);
			chain.Slice(position, take).CopyTo(bytes.AsSpan(done));
			position += take;
			done += take;
		}

		return bytes;
	}

	/// <summary>
	/// Reads a string's characters as UTF-8, after its count and its flags byte were read: Latin-1 or UTF-16 by the flags'
	/// bit 0, then, at each <c>Continue</c>'s start, a flags byte again, while characters are left. A surrogate pair split
	/// between two bodies is kept whole; a lone surrogate becomes U+FFFD.
	/// </summary>
	/// <param name="count">The count of characters.</param>
	/// <param name="highByte">Whether the first body's characters are UTF-16.</param>
	/// <param name="utf8">Where the UTF-8 goes: at least 3 bytes a character.</param>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The bytes written.</returns>
	/// <exception cref="InvalidDataException">The records have fewer characters left, or a UTF-16 character is split between two bodies.</exception>
	public int ReadText(int count, bool highByte, Span<byte> utf8, string field)
	{
		var written = 0;
		var held = '\0';
		var left = count;
		var high = highByte;
		while (left > 0)
		{
			if (position == pieceEnd)
			{
				// A new body: its characters start after a flags byte.
				NextPiece(field, left);
				high = (chain[position++] & 1) != 0;

				continue;
			}

			var available = pieceEnd - position;
			var take = Math.Min(left, high ? available / 2 : available);
			if (take == 0)
			{
				throw records.Error($"{record}'s {field} has a character split between two records");
			}

			var bytes = chain.Slice(position, high ? 2 * take : take);
			written += high ? Biff8Text.FromUtf16(bytes, ref held, left == take, utf8.Slice(written)) : Biff8Text.FromLatin1(bytes, ref held, utf8.Slice(written));
			position += bytes.Length;
			left -= take;
		}

		return written + Biff8Text.Flush(ref held, utf8.Slice(written));
	}

	/// <summary>Reads a string's characters into a string, as <see cref="ReadText"/> reads them.</summary>
	/// <param name="count">The count of characters.</param>
	/// <param name="highByte">Whether the first body's characters are UTF-16.</param>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The string.</returns>
	/// <exception cref="InvalidDataException">The records have fewer characters left, or a UTF-16 character is split between two bodies.</exception>
	public string ReadString(int count, bool highByte, string field)
	{
		if (count > Remaining)
		{
			throw records.Error($"{record}'s {field} has {count} characters, more than the record and its Continue records have bytes left, {Remaining}");
		}

		var utf8 = ArrayPool<byte>.Shared.Rent(3 * count);
		try
		{
			var written = ReadText(count, highByte, utf8, field);

			return Encoding.UTF8.GetString(utf8, 0, written);
		}
		finally
		{
			ArrayPool<byte>.Shared.Return(utf8);
		}
	}

	/// <summary>Reads an <c>XLUnicodeString</c>: a 2-byte count of characters, the flags byte, then the characters, into a string.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <returns>The string.</returns>
	/// <exception cref="InvalidDataException">The string is past the records.</exception>
	public string ReadUnicodeString(string field)
	{
		var count = ReadUInt16(field, "'s length");
		var high = (ReadByte(field, "'s flags") & 1) != 0;

		return ReadString(count, high, field);
	}

	/// <summary>Reads a byte of a field, from the next <c>Continue</c> when the body before has none left, the part joined to the field's name only when it is missing.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <param name="part">The part of the field it is, for errors: <c>'s flags</c> or <c>'s length</c>.</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The records have no byte left.</exception>
	private byte ReadByte(string field, string part)
	{
		NextPiece(field, 1, part);

		return chain[position++];
	}

	/// <summary>Reads a 2-byte unsigned integer of a field, its bytes in one body or two, the part joined to the field's name only when one is missing.</summary>
	/// <param name="field">The field, for errors.</param>
	/// <param name="part">The part of the field it is, for errors: <c>'s length</c>.</param>
	/// <returns>The value.</returns>
	/// <exception cref="InvalidDataException">The records have fewer than 2 bytes left.</exception>
	private ushort ReadUInt16(string field, string part) => (ushort)(ReadByte(field, part) | (ReadByte(field, part) << 8));

	/// <summary>Moves into the next body when the one being read has no byte left.</summary>
	/// <param name="field">The field being read, for errors.</param>
	/// <param name="needed">The bytes the field still needs, for errors.</param>
	/// <exception cref="InvalidDataException">There is no next body.</exception>
	private void NextPiece(string field, long needed)
	{
		while (position == pieceEnd)
		{
			if (pieceEnd >= chain.Length)
			{
				throw records.Error($"{record}'s {field} needs {needed} more bytes, and the record and its Continue records have none left");
			}

			position = pieceEnd + Biff8Records.HeaderSize;
			pieceEnd = position + BinaryPrimitives.ReadUInt16LittleEndian(chain.Slice(pieceEnd + 2));
		}
	}

	/// <summary>
	/// Moves into the next body when the one being read has no byte left, for a part of a field: <see cref="NextPiece(string, long)"/>,
	/// the part joined to the field's name only when there is no next body, for the string readers alone.
	/// </summary>
	/// <param name="field">The field being read, for errors.</param>
	/// <param name="needed">The bytes the field still needs, for errors.</param>
	/// <param name="part">The part of the field being read, for errors: <c>'s flags</c> or <c>'s length</c>.</param>
	/// <exception cref="InvalidDataException">There is no next body.</exception>
	private void NextPiece(string field, long needed, string part)
	{
		while (position == pieceEnd)
		{
			if (pieceEnd >= chain.Length)
			{
				throw records.Error($"{record}'s {field}{part} needs {needed} more bytes, and the record and its Continue records have none left");
			}

			position = pieceEnd + Biff8Records.HeaderSize;
			pieceEnd = position + BinaryPrimitives.ReadUInt16LittleEndian(chain.Slice(pieceEnd + 2));
		}
	}
}

/// <summary>
/// BIFF8's text as UTF-8 and as .NET strings: compressed characters are Latin-1 (decision 31: <c>CodePage</c> is ignored, as
/// [MS-XLS] says compressed characters have a high byte of 0), others UTF-16 in little-endian order, a surrogate that isn't
/// half of a pair U+FFFD, as BIFF12's and an <c>.xlsx</c>'s escaped one are. A string read in pieces, split by
/// <c>Continue</c> records, holds a high surrogate at a piece's end until the next piece's first character says whether it
/// pairs.
/// </summary>
internal static class Biff8Text
{
	/// <summary>The UTF-8 of U+FFFD, a lone surrogate's text.</summary>
	private static ReadOnlySpan<byte> Replacement => [0xEF, 0xBF, 0xBD];

	/// <summary>Decodes a string's characters, Latin-1 or UTF-16, into a string.</summary>
	/// <param name="bytes">The characters' bytes.</param>
	/// <param name="highByte">Whether they are UTF-16.</param>
	/// <returns>The string.</returns>
	public static string Decode(ReadOnlySpan<byte> bytes, bool highByte)
	{
		if (highByte)
		{
			return Biff12Text.Decode(bytes);
		}

		var chars = new char[bytes.Length];
		for (var i = 0; i < bytes.Length; i++)
		{
			chars[i] = (char)bytes[i];
		}

		return new string(chars);
	}

	/// <summary>The bytes Latin-1 text takes as UTF-8: one a character below 0x80, two from it.</summary>
	/// <param name="latin1">The text.</param>
	/// <returns>The bytes.</returns>
	public static int Latin1Length(ReadOnlySpan<byte> latin1)
	{
		var bytes = latin1.Length;
		foreach (var b in latin1)
		{
			if (b >= 0x80)
			{
				bytes++;
			}
		}

		return bytes;
	}

	/// <summary>Writes a piece of Latin-1 text as UTF-8, after a high surrogate held from the piece before, which is lone.</summary>
	/// <param name="latin1">The piece.</param>
	/// <param name="held">The high surrogate held from the piece before, or <c>\0</c>; cleared.</param>
	/// <param name="utf8">Where the UTF-8 goes: at least 2 bytes a character, and 3 for a held surrogate.</param>
	/// <returns>The bytes written.</returns>
	public static int FromLatin1(ReadOnlySpan<byte> latin1, ref char held, Span<byte> utf8)
	{
		var written = Flush(ref held, utf8);
		foreach (var b in latin1)
		{
			if (b < 0x80)
			{
				utf8[written++] = b;
			}
			else
			{
				utf8[written++] = (byte)(0xC0 | (b >> 6));
				utf8[written++] = (byte)(0x80 | (b & 0x3F));
			}
		}

		return written;
	}

	/// <summary>
	/// Writes a piece of UTF-16 text as UTF-8: a high surrogate held from the piece before first, as a pair with this one's
	/// first character when it is a low surrogate, else as U+FFFD; and this piece's last character held, when it is a high
	/// surrogate and more of the string follows.
	/// </summary>
	/// <param name="utf16">The piece, little-endian.</param>
	/// <param name="held">The high surrogate held from the piece before, or <c>\0</c>; on return, this piece's held, or <c>\0</c>.</param>
	/// <param name="last">Whether the piece ends the string: then its last surrogate is not held.</param>
	/// <param name="utf8">Where the UTF-8 goes: at least 3 bytes a character, and 3 for a held surrogate.</param>
	/// <returns>The bytes written.</returns>
	public static int FromUtf16(ReadOnlySpan<byte> utf16, ref char held, bool last, Span<byte> utf8)
	{
		var written = 0;
		var text = utf16;
		if (held != '\0')
		{
			var low = text.Length >= 2 ? (char)BinaryPrimitives.ReadUInt16LittleEndian(text) : '\0';
			if (char.IsLowSurrogate(low))
			{
				// The pair's code point, as UTF-8's four bytes.
				var point = 0x10000 + ((held - 0xD800) << 10) + (low - 0xDC00);
				utf8[0] = (byte)(0xF0 | (point >> 18));
				utf8[1] = (byte)(0x80 | ((point >> 12) & 0x3F));
				utf8[2] = (byte)(0x80 | ((point >> 6) & 0x3F));
				utf8[3] = (byte)(0x80 | (point & 0x3F));
				written += 4;
				text = text.Slice(2);
			}
			else
			{
				Replacement.CopyTo(utf8);
				written += 3;
			}

			held = '\0';
		}

		var count = text.Length / 2;
		if (!last && count > 0 && char.IsHighSurrogate((char)BinaryPrimitives.ReadUInt16LittleEndian(text.Slice(2 * (count - 1)))))
		{
			held = (char)BinaryPrimitives.ReadUInt16LittleEndian(text.Slice(2 * (count - 1)));
			text = text.Slice(0, 2 * (count - 1));
		}

		return written + Biff12Text.Transcode(text, utf8.Slice(written));
	}

	/// <summary>Writes a high surrogate held at a string's end, or before a piece that doesn't pair with it, as U+FFFD.</summary>
	/// <param name="held">The surrogate, or <c>\0</c>; cleared.</param>
	/// <param name="utf8">Where its 3 bytes go.</param>
	/// <returns>The bytes written: 3, or 0 when nothing is held.</returns>
	public static int Flush(ref char held, Span<byte> utf8)
	{
		if (held == '\0')
		{
			return 0;
		}

		held = '\0';
		Replacement.CopyTo(utf8);

		return 3;
	}
}
