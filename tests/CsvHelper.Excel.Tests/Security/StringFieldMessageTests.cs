using CsvHelper.Excel.Tests.Biff;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// The binary formats' string fields name their parts only when they are missing (step 18x's fix of its finding 1, the
/// user's decision of 2026-12-02): <c>Biff12Body</c>'s and <c>Biff8Body</c>'s readers of a string's count and flags, and
/// <c>ContinuedReader</c>'s, give each message word for word as before (<c>a BrtCellSt's value's length needs 4 bytes</c>,
/// <c>a Label's value's flags needs 1 bytes</c>), and a string read allocates nothing, where each read had made its field's
/// name with <c>'s length</c> or <c>'s flags</c> for an error it didn't throw (56 bytes an <c>.xlsb</c> text cell, 48 an
/// <c>.xls</c> one). They run alone (<see cref="TimedCollection"/>), since one measures allocation.
/// </summary>
[Collection(TimedCollection.Name)]
public class StringFieldMessageTests
{
	/// <summary>The part the BIFF12 records are read from, for the messages.</summary>
	private const string PartName = "xl/worksheets/sheet1.bin";

	[Fact]
	public void NamesAStringsCountAndFlagsOnlyWhenTheyAreMissing()
	{
		var biff12 = $"The records of {PartName} can't be read at byte 0: ";
		Assert.Equal(biff12 + "a BrtCellSt's value's length needs 4 bytes, and the record has 2 left.", Biff12Error([1, 2], "a BrtCellSt", "characters", "value"));
		Assert.Equal(biff12 + "a BrtCellSt's value needs 6 bytes, and the record has 1 left.", Biff12Error([3, 0, 0, 0, 0x61], "a BrtCellSt", "characters", "value"));
		Assert.Equal(biff12 + "a BrtSSTItem's text has 9 characters, more than the 8 it can have.", Biff12Error([9, 0, 0, 0], "a BrtSSTItem", "characters", "text", 8));
		Assert.Equal(biff12 + "a BrtBeginList's name (stName)'s length needs 4 bytes, and the record has 3 left.", Biff12Error([0xFF, 0xFF, 0xFF], "a BrtBeginList", "nullable", "name (stName)"));
		Assert.Equal(biff12 + "a BrtName's name (strName)'s length needs 4 bytes, and the record has 0 left.", Biff12Error([], "a BrtName", "string", "name (strName)"));

		var biff8 = "The records of the Workbook stream can't be read at byte 0: ";
		Assert.Equal(biff8 + "a Label's value's flags needs 1 bytes, and the record has 0 left.", Biff8Error([], "a Label", "characters", "value"));
		Assert.Equal(biff8 + "a Label's value needs 6 bytes, and the record has 2 left.", Biff8Error([1, 0x61, 0], "a Label", "characters", "value"));
		Assert.Equal(biff8 + "a BoundSheet8's name (stName)'s length needs 1 bytes, and the record has 0 left.", Biff8Error([], "a BoundSheet8", "short", "name (stName)"));
		Assert.Equal(biff8 + "a BoundSheet8's name (stName)'s flags needs 1 bytes, and the record has 0 left.", Biff8Error([4], "a BoundSheet8", "short", "name (stName)"));
		Assert.Equal(biff8 + "a String's value's length needs 1 more bytes, and the record and its Continue records have none left.", ContinuedError([3]));
		Assert.Equal(biff8 + "a String's value's flags needs 1 more bytes, and the record and its Continue records have none left.", ContinuedError([3, 0]));
		Assert.Equal(biff8 + "a String's value has 3 characters, more than the record and its Continue records have bytes left, 1.", ContinuedError([3, 0, 0, 0x61]));
	}

#if NET
	[Fact]
	public void ReadsStringsWithoutAllocating()
	{
		// A thousand reads of a string's characters in each format, after a warm-up: nothing allocated, where each read had
		// allocated its field's name and "'s length" or "'s flags".
		var wide = Concat(Int32(5), System.Text.Encoding.Unicode.GetBytes("xpear"));
		var narrow = Concat([0], System.Text.Encoding.ASCII.GetBytes("xpear"));
		using var records12 = Records12(wide);
		using var records8 = Records8([1]);
		var characters = 0;
		long Read()
		{
			var before = GC.GetAllocatedBytesForCurrentThread();
			for (var i = 0; i < 1000; i++)
			{
				characters += new Biff12Body(wide, records12, "a BrtCellSt").ReadCharacters("value", 32767).Length;
				characters += new Biff8Body(narrow, records8, "a Label").ReadCharacters(5, "value", out _).Length;
			}

			return GC.GetAllocatedBytesForCurrentThread() - before;
		}

		Read();
		Assert.Equal(0, Read());
		Assert.Equal(2000 * (10 + 5), characters);
	}
#endif

	/// <summary>Reads a BIFF12 body's string by one of <c>Biff12Body</c>'s readers, which must throw, and gives the message.</summary>
	/// <param name="body">The body.</param>
	/// <param name="record">The record, for the message.</param>
	/// <param name="reader">The reader: <c>characters</c>, <c>nullable</c> or <c>string</c>.</param>
	/// <param name="field">The field.</param>
	/// <param name="maxCharacters">The most characters the field can have.</param>
	/// <returns>The message.</returns>
	private static string Biff12Error(byte[] body, string record, string reader, string field, int maxCharacters = 32767)
	{
		using var records = Records12(body);
		try
		{
			var read = new Biff12Body(body, records, record);
			_ = reader switch
			{
				"characters" => read.ReadCharacters(field, maxCharacters).Length,
				"nullable" => read.ReadNullableString(field, maxCharacters)?.Length ?? -1,
				_ => read.ReadString(field, maxCharacters).Length,
			};
		}
		catch (InvalidDataException e)
		{
			return e.Message;
		}

		throw new Xunit.Sdk.XunitException($"{record}'s {field} read from {body.Length} bytes.");
	}

	/// <summary>Reads a BIFF8 body's string by one of <c>Biff8Body</c>'s readers, which must throw, and gives the message.</summary>
	/// <param name="body">The body: for <c>characters</c>, from the string's flags, its count 3.</param>
	/// <param name="record">The record, for the message.</param>
	/// <param name="reader">The reader: <c>characters</c> or <c>short</c>.</param>
	/// <param name="field">The field.</param>
	/// <returns>The message.</returns>
	private static string Biff8Error(byte[] body, string record, string reader, string field)
	{
		using var records = Records8(body);
		try
		{
			var read = new Biff8Body(body, records, record);
			_ = reader == "characters" ? read.ReadCharacters(3, field, out _).Length : read.ReadShortString(field).Length;
		}
		catch (InvalidDataException e)
		{
			return e.Message;
		}

		throw new Xunit.Sdk.XunitException($"{record}'s {field} read from {body.Length} bytes.");
	}

	/// <summary>Reads a <c>String</c> record's <c>XLUnicodeString</c> through <c>ContinuedReader</c>, which must throw, and gives the message.</summary>
	/// <param name="body">The record's body.</param>
	/// <returns>The message.</returns>
	private static string ContinuedError(byte[] body)
	{
		using var records = new Biff8Records(new MemoryStream(XlsBook.Record(Biff8Type.String, body)), 1 << 20);
		ReadOnlySpan<byte> chain;
		while (!records.TryRead(out _, out _) || !records.TryReadContinued(out chain))
		{
			records.Refill();
		}

		try
		{
			_ = new ContinuedReader(chain, records, "a String").ReadUnicodeString("value");
		}
		catch (InvalidDataException e)
		{
			return e.Message;
		}

		throw new Xunit.Sdk.XunitException($"A String of {body.Length} bytes read.");
	}

	/// <summary>A BIFF12 part of one record of the body, read to it, for its errors' offset.</summary>
	/// <param name="body">The body.</param>
	/// <returns>The records, at the record.</returns>
	private static Biff12Records Records12(byte[] body)
	{
		var records = new Biff12Records(new MemoryStream(new BiffBuilder().Record(Biff12Type.CellString, body).ToArray()), PartName, 1 << 20);
		var wanted = new Biff12Types(Biff12Type.CellString);
		while (!records.TryRead(wanted, out _, out _))
		{
			records.Refill();
		}

		return records;
	}

	/// <summary>A <c>Workbook</c> stream of one record of the body, read to it, for its errors' offset.</summary>
	/// <param name="body">The body.</param>
	/// <returns>The records, at the record.</returns>
	private static Biff8Records Records8(byte[] body)
	{
		var records = new Biff8Records(new MemoryStream(XlsBook.Record(Biff8Type.Label, body)), 1 << 20);
		while (!records.TryRead(out _, out _))
		{
			records.Refill();
		}

		return records;
	}
}
