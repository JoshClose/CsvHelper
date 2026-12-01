using System.Buffers.Binary;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Corpus;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>A BIFF8 record, as the tests' walk finds it: its offset in the stream, its type and its body's length.</summary>
/// <param name="Offset">The offset of its 4-byte header.</param>
/// <param name="Type">Its type.</param>
/// <param name="Length">Its body's bytes.</param>
internal readonly record struct BiffRecord(int Offset, ushort Type, int Length)
{
	/// <summary>The offset of its body.</summary>
	public int BodyOffset => Offset + 4;
}

/// <summary>
/// The tests' own walk of an <c>.xls</c>'s <c>Workbook</c> stream by its records' 4-byte headers (Phase 10's step 8, whose
/// decryptor is tested before step 12's reader is built), and what the tests of its encryption do with it: decrypt every
/// record after the <c>FilePass</c> through an <see cref="IBiff8Decryptor"/>, blank the <c>FilePass</c> as
/// msoffcrypto-tool does (the oracle of <c>Files/excel-encrypted.json</c>'s <c>workbook</c> hashes), and take it out,
/// moving the stream's offsets back, to compare the stream with its plain twin's.
/// </summary>
internal static class XlsWorkbooks
{
	/// <summary>The type of <c>BOF</c>.</summary>
	public const ushort Bof = 0x0809;

	/// <summary>The type of <c>FilePass</c>.</summary>
	public const ushort FilePass = 0x002F;

	/// <summary>
	/// The type of <c>WriteProtect</c>, which has no body: a workbook with a password to modify has it right after its
	/// globals' <c>BOF</c>, before its <c>FilePass</c> when it has a password to open too: [MS-XLS]'s globals begin
	/// <c>BOF [WriteProtect] [FilePass]</c>.
	/// </summary>
	public const ushort WriteProtect = 0x0086;

	/// <summary>The type of <c>BoundSheet8</c>, whose first 4 bytes are its sheet's offset.</summary>
	public const ushort BoundSheet = 0x0085;

	/// <summary>The type of <c>Index</c>, whose <c>ibXF</c> (unless 0) and <c>rgibRw</c> are offsets in the stream.</summary>
	public const ushort Index = 0x020B;

	/// <summary>The type of <c>ExtSST</c>, whose strings' <c>ib</c> are offsets in the stream.</summary>
	public const ushort ExtSst = 0x00FF;

	/// <summary>
	/// The records [MS-XLS] 2.2.10 leaves clear but <c>FilePass</c>, as <see cref="ClearRecordsStream"/> holds them: the shared
	/// workbook's <c>UsrExcl</c>, <c>FileLock</c>, <c>RRDInfo</c> and <c>RRDHead</c>, which no producer's file in the corpus
	/// has, <c>InterfaceHdr</c>, and a substream's <c>BOF</c>.
	/// </summary>
	public static readonly ushort[] ClearTypes = [0x0194, 0x0195, 0x00E1, 0x0196, 0x0138, Bof];

	/// <summary>A <c>Workbook</c> stream: a globals <c>BOF</c> of BIFF8, the records given, and an <c>EOF</c>.</summary>
	/// <param name="records">Each record's type and body.</param>
	/// <returns>The stream.</returns>
	public static byte[] Build(params (ushort Type, byte[] Body)[] records)
	{
		var stream = new MemoryStream();
		void Write(ushort type, byte[] body)
		{
			var header = new byte[4];
			BinaryPrimitives.WriteUInt16LittleEndian(header, type);
			BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), (ushort)body.Length);
			stream.Write(header, 0, 4);
			stream.Write(body, 0, body.Length);
		}

		Write(Bof, [0, 6, 5, 0, .. new byte[12]]);
		foreach (var (type, body) in records)
		{
			Write(type, body);
		}

		Write(0x000A, []);

		return stream.ToArray();
	}

	/// <summary>
	/// A stream of every record of <see cref="ClearTypes"/>, each after a <c>CodePage</c>-typed record of 1,500 bytes, so that
	/// the clear ones fall in several blocks; then a <c>BoundSheet8</c>, whose first 4 bytes stay clear, and a
	/// <c>Continue</c>, which is encrypted.
	/// </summary>
	/// <returns>The plain stream.</returns>
	public static byte[] ClearRecordsStream()
	{
		var records = new List<(ushort Type, byte[] Body)>();
		foreach (var type in ClearTypes)
		{
			records.Add((0x0042, Compounds.Pattern(1500, type)));
			records.Add((type, Compounds.Pattern(40, type + 1)));
		}

		records.Add((BoundSheet, Compounds.Pattern(20, 5)));
		records.Add((0x003C, Compounds.Pattern(300, 6)));

		return Build([.. records]);
	}

	/// <summary>The records of a stream, from its start, each by its header; the last must end where the stream does.</summary>
	/// <param name="stream">The stream.</param>
	/// <returns>The records.</returns>
	public static List<BiffRecord> Records(byte[] stream)
	{
		var records = new List<BiffRecord>();
		var at = 0;
		while (at + 4 <= stream.Length)
		{
			var record = new BiffRecord(at, BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(at)), BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(at + 2)));
			Assert.True(record.BodyOffset + record.Length <= stream.Length, $"The record at {at} passes the stream's end.");
			records.Add(record);
			at = record.BodyOffset + record.Length;
		}

		Assert.Equal(stream.Length, at);

		return records;
	}

	/// <summary>A compound file's <c>Workbook</c> stream, read through <see cref="CompoundFile"/>.</summary>
	/// <param name="file">The file's bytes.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>The stream's bytes.</returns>
	public static async Task<byte[]> ReadAsync(byte[] file, bool async)
	{
		using var compound = await Compounds.OpenAsync(file, async);

		return await Compounds.ReadAsync(compound, "Workbook", async);
	}

	/// <summary>A corpus file's <c>Workbook</c> stream.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>The stream's bytes.</returns>
	public static Task<byte[]> ReadAsync(string file, bool async) => ReadAsync(File.ReadAllBytes(CorpusFiles.PathOf(file)), async);

	/// <summary>
	/// The body of a stream's <c>FilePass</c>, which must be its second record, right after the globals' <c>BOF</c>, or its
	/// third, after a <c>WriteProtect</c> there (<see cref="FollowsWriteProtect"/>).
	/// </summary>
	/// <param name="stream">The stream.</param>
	/// <returns>The body.</returns>
	public static byte[] FilePassBody(byte[] stream)
	{
		var records = Records(stream);
		Assert.Equal(Bof, records[0].Type);
		var filePass = records[records[1].Type == WriteProtect ? 2 : 1];
		Assert.Equal(FilePass, filePass.Type);

		return stream.AsSpan(filePass.BodyOffset, filePass.Length).ToArray();
	}

	/// <summary>
	/// Whether a stream's <c>FilePass</c> follows a <c>WriteProtect</c> right after the globals' <c>BOF</c>, as in Excel's save
	/// with a password to open and one to modify (session K1's probe B), rather than coming right after the <c>BOF</c>.
	/// </summary>
	/// <param name="stream">The stream.</param>
	/// <returns>Whether its second record is a <c>WriteProtect</c>, and its third a <c>FilePass</c>.</returns>
	public static bool FollowsWriteProtect(byte[] stream)
	{
		var records = Records(stream);

		return records.Count > 2 && records[1].Type == WriteProtect && records[2].Type == FilePass;
	}

	/// <summary>
	/// A stream decrypted: a copy, each record after its <c>FilePass</c> given to the decryptor, in stream order, with its
	/// type and its body's offset, as step 12's reader gives them.
	/// </summary>
	/// <param name="stream">The encrypted stream.</param>
	/// <param name="decryptor">The decryptor.</param>
	/// <returns>The decrypted stream.</returns>
	public static byte[] Decrypt(byte[] stream, IBiff8Decryptor decryptor)
	{
		var decrypted = (byte[])stream.Clone();
		var after = false;
		foreach (var record in Records(decrypted))
		{
			if (after)
			{
				decryptor.Decrypt(record.Type, record.BodyOffset, decrypted.AsSpan(record.BodyOffset, record.Length));
			}

			after |= record.Type == FilePass;
		}

		return decrypted;
	}

	/// <summary>A decrypted stream with its <c>FilePass</c> blanked, as msoffcrypto-tool writes it: type 0 and a body of zeros, the size kept.</summary>
	/// <param name="decrypted">The decrypted stream.</param>
	/// <returns>The stream, blanked.</returns>
	public static byte[] Blanked(byte[] decrypted)
	{
		var blanked = (byte[])decrypted.Clone();
		var filePass = Records(blanked).Single(r => r.Type == FilePass);
		blanked.AsSpan(filePass.Offset, 2).Clear();
		blanked.AsSpan(filePass.BodyOffset, filePass.Length).Clear();

		return blanked;
	}

	/// <summary>
	/// A decrypted stream as its plain twin would be: the <c>FilePass</c> taken out, and the offsets after it moved back by
	/// its record's bytes: each <c>BoundSheet8</c>'s <c>lbPlyPos</c>, <c>Index</c>'s <c>ibXF</c> (unless 0) and
	/// <c>rgibRw</c>, and <c>ExtSST</c>'s strings' <c>ib</c>.
	/// </summary>
	/// <param name="decrypted">The decrypted stream.</param>
	/// <returns>The plain stream.</returns>
	public static byte[] Plain(byte[] decrypted)
	{
		var records = Records(decrypted);
		var filePass = records[1];
		Assert.Equal(FilePass, filePass.Type);
		var moved = 4 + filePass.Length;
		var output = new MemoryStream(decrypted.Length - moved);
		foreach (var record in records.Where(r => r.Offset != filePass.Offset))
		{
			var bytes = decrypted.AsSpan(record.Offset, 4 + record.Length).ToArray();
			void Back(int at) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4 + at), BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4 + at)) - (uint)moved);

			switch (record.Type)
			{
				case BoundSheet:
					Back(0);

					break;
				case Index:
					if (BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4 + 12)) != 0)
					{
						Back(12);
					}

					for (var at = 16; at + 4 <= record.Length; at += 4)
					{
						Back(at);
					}

					break;
				case ExtSst:
					for (var at = 2; at + 8 <= record.Length; at += 8)
					{
						Back(at);
					}

					break;
			}

			output.Write(bytes, 0, bytes.Length);
		}

		return output.ToArray();
	}

	/// <summary>
	/// Two streams compared record for record: their records' types must be the same, in the same order; each record
	/// whose body differs is listed as its type, its offset, and its first and last differing bytes, such as
	/// <c>0x1025 at 52790: 28-29</c>.
	/// </summary>
	/// <param name="stream">The stream.</param>
	/// <param name="twin">The stream it is compared with.</param>
	/// <returns>The records that differ.</returns>
	public static List<string> Differences(byte[] stream, byte[] twin)
	{
		var mine = Records(stream);
		var theirs = Records(twin);
		Assert.Equal(theirs.Select(r => r.Type), mine.Select(r => r.Type));
		var differences = new List<string>();
		foreach (var (a, b) in mine.Zip(theirs, (a, b) => (a, b)))
		{
			Assert.Equal(b.Length, a.Length);
			var differing = Enumerable.Range(0, a.Length).Where(i => stream[a.BodyOffset + i] != twin[b.BodyOffset + i]).ToList();
			if (differing.Count > 0)
			{
				differences.Add($"0x{a.Type:X4} at {a.Offset}: {differing[0]}-{differing[differing.Count - 1]}");
			}
		}

		return differences;
	}
}
