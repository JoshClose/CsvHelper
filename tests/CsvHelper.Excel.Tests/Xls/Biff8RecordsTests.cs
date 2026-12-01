using System.Buffers.Binary;
using CsvHelper.Excel.Tests.Biff;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Xls;

/// <summary>
/// The BIFF8 record reader (Phase 10's step 12): records whole at every window size and split at every byte across refills,
/// seeks inside and outside the window, a record's <c>Continue</c>s handed out with it, the stream cut short, the window's
/// limit, and the decryptor's hook (recommendation 3), through a decryptor of the tests' own, sync and async.
/// </summary>
public class Biff8RecordsTests
{
	/// <summary>The window sizes the reads start at: a header's 4 bytes, odd sizes, and the default.</summary>
	public static TheoryData<int> WindowSizes => new() { Biff8Records.MinimumSize, 5, 7, 64, Biff8Records.DefaultSize };

	[Theory]
	[MemberData(nameof(WindowSizes))]
	public async Task ReadsEveryRecordWholeAtEveryWindowSize(int window)
	{
		// Bodies of 0 to 300 bytes, one of 8,224 and one of 65,535, the most a size can say.
		var builder = new BiffBuilder();
		var sizes = Enumerable.Range(0, 301).Append(XlsBook.MaxExcelBody).Append(ushort.MaxValue).ToArray();
		foreach (var size in sizes)
		{
			builder.Record8(0x100 + (size % 0x700), Enumerable.Range(0, size).Select(i => (byte)(i + size)).ToArray());
		}

		var stream = builder.ToArray();
		var expected = XlsBook.Records(stream).Select(r => ((long)r.Offset, r.Type, Hex(r.Body))).ToList();
		foreach (var async in new[] { false, true })
		{
			foreach (var trickle in new[] { false, true })
			{
				var read = await ReadAllAsync(trickle ? new SeekableTrickle(stream, 3) : new MemoryStream(stream), async, window);
				Assert.Equal(expected, read.Select(r => (r.Offset, r.Type, r.Body)));
			}
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task NamesTheStreamAndTheRecordWhereTheStreamEnds(bool async)
	{
		var stream = new BiffBuilder().Record8(0x0201, 1, 2, 3, 4, 5, 6).Record8(0x0203, new byte[14]).ToArray();
		for (var length = 11; length < stream.Length; length++)
		{
			var cut = stream.AsSpan(0, length).ToArray();
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAllAsync(new MemoryStream(cut), async, Biff8Records.MinimumSize));
			var detail = length < 14 ? "the stream ends inside a record's header" : $"the stream ends inside a record of type 0x0203: it has {length - 14} of its 14 bytes";

			Assert.Equal($"The records of the Workbook stream can't be read at byte 10: {detail}.", e.Message);
			Assert.True(RecordError.TryGet(e, out var offset, out _));
			Assert.Equal(10, offset);
			Assert.Equal(length < 14 ? -1 : 0x0203, RecordError.TypeOf(e));
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StopsARecordPastTheWindowsLimitAsALimit(bool async)
	{
		var stream = new BiffBuilder().Record8(1, new byte[50]).Record8(2, new byte[300]).ToArray();
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAllAsync(new MemoryStream(stream), async, Biff8Records.MinimumSize, maxSize: 200));

		Assert.Equal("The records of the Workbook stream can't be read at byte 54: its record of type 0x0002 has 300 bytes, more than ExcelReaderOptions.MaxPartSize (200 bytes).", e.Message);
		Assert.False(RecordError.TryGet(e, out _, out _));

		// The window grows as bytes arrive, never past what it has had to hold twice over, whatever a record claims.
		using var records = new Biff8Records(new SeekableTrickle(new BiffBuilder().Record8(3, new byte[1000]).ToArray(), 7), 1 << 20, Biff8Records.MinimumSize);
		while (!records.TryRead(out _, out _))
		{
			records.Refill();
			Assert.True(records.Capacity <= 2048, $"The window is {records.Capacity} bytes.");
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task SeeksInsideAndOutsideTheWindow(bool async)
	{
		var stream = new BiffBuilder().Record8(1, 1).Record8(2, 2, 2).Record8(3, new byte[100]).Record8(4, 4).ToArray();
		var counting = new SeekableTrickle(stream, int.MaxValue);
		using var records = new Biff8Records(counting, 1 << 20);
		await records.RefillAsync(async, CancellationToken.None);
		var offsets = new List<long>();
		while (records.TryRead(out _, out _))
		{
			offsets.Add(records.Offset);
		}

		Assert.Equal([0L, 5, 11, 115], offsets);

		// Back inside the window, before a refill drops what was read, as a scanner goes back to a row: no read of the stream.
		var reads = counting.Reads;
		records.Seek(offsets[3]);
		Assert.True(records.TryRead(out var type, out var body));
		Assert.Equal((4, "04"), (type, Hex(body.ToArray())));
		records.Seek(offsets[1]);
		Assert.True(records.TryRead(out type, out _));
		Assert.Equal(2, type);
		Assert.Equal(reads, counting.Reads);

		// Outside it, once a refill has dropped what was read, as a sheet's substream is sought: the stream is read again.
		var read = await ReadAllAsync(records, async);
		Assert.Equal([3, 4], read.Select(r => r.Type));
		records.Seek(offsets[1]);
		var again = await ReadAllAsync(records, async);
		Assert.Equal([5L, 11, 115], again.Select(r => r.Offset));
		Assert.True(counting.Reads > reads);
		Assert.Throws<ArgumentOutOfRangeException>(() => records.Seek(-1));
	}

	[Theory]
	[MemberData(nameof(WindowSizes))]
	public async Task HandsOutARecordWithItsContinues(int window)
	{
		// A Lbl-like record and its two Continues, an empty one between, then a record of another type.
		var continued = XlsBook.Continued(Biff8Type.Name, Enumerable.Range(0, 30).Select(i => (byte)i).ToArray(), 10, 10, 25);
		var stream = Concat(continued, XlsBook.Record(0x0201, 9, 9));
		foreach (var async in new[] { false, true })
		{
			using var records = new Biff8Records(new SeekableTrickle(stream, 5), 1 << 20, window);
			var chains = new List<string>();
			var others = new List<int>();
			while (true)
			{
				if (records.TryRead(out var type, out _))
				{
					if (type != Biff8Type.Name)
					{
						others.Add(type);

						continue;
					}

					if (records.TryReadContinued(out var chain))
					{
						var reader = new ContinuedReader(chain, records, "a Lbl");
						Assert.Equal(30, reader.Remaining);
						chains.Add(Hex(reader.ReadBytes(30, "everything")));
						Assert.Equal(continued.Length, records.ChainSize);

						continue;
					}

					// Not whole yet: the reader is back at the record, for a refill.
				}
				else if (records.IsEnd)
				{
					break;
				}

				await records.RefillAsync(async, CancellationToken.None);
			}

			Assert.Equal([Hex([.. Enumerable.Range(0, 30).Select(i => (byte)i)])], chains);
			Assert.Equal([0x0201], others);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesContinuesCutShortOrPastTheLimit(bool async)
	{
		var continued = XlsBook.Continued(Biff8Type.Name, new byte[40], 20);
		var cut = continued.AsSpan(0, continued.Length - 3).ToArray();
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => ReadChainsAsync(cut, async, 1 << 20));
		Assert.Equal("The records of the Workbook stream can't be read at byte 24: the stream ends inside a record of type 0x003C (Continue): it has 17 of its 20 bytes.", e.Message);

		var limit = await Assert.ThrowsAsync<InvalidDataException>(() => ReadChainsAsync(continued, async, 30));
		Assert.Equal("The records of the Workbook stream can't be read at byte 0: its record of type 0x0018 and its Continue records take more than ExcelReaderOptions.MaxPartSize (30 bytes).", limit.Message);
	}

	[Theory]
	[MemberData(nameof(WindowSizes))]
	public async Task CallsTheDecryptorForEveryRecordAfterTheFilePassInStreamOrder(int window)
	{
		// A BoundSheet8 among them, whose body reaches the decryptor whole, with its offset, so that its clear 4 bytes count from
		// its start; a Continue as a record of its own; never a header.
		var plain = new BiffBuilder().Record8(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Globals)).Record8(Biff8Type.FilePass, 1, 2, 3, 4).Record8(XlsBook.CodePage, 0xB0, 0x04)
			.Record8(Biff8Type.BoundSheet, XlsBook.BoundSheet(0x01020304, "Sheet"))
			.Raw(XlsBook.Continued(Biff8Type.Name, Enumerable.Range(0, 40).Select(i => (byte)i).ToArray(), 15)).Record8(0x0201, 7, 7, 7).Record8(Biff8Type.EndOfFile).ToArray();
		var encrypted = TestDecryptor.Encrypt(plain);
		var expected = XlsBook.Records(plain).ToList();
		foreach (var async in new[] { false, true })
		{
			var decryptor = new TestDecryptor();
			using var records = new Biff8Records(new SeekableTrickle(encrypted, 6), 1 << 20, window, decryptor);
			var read = await ReadAllAsync(records, async);

			// Every record but the BOF and the FilePass, once each, in stream order, at its body's offset; the bodies plain.
			Assert.Equal(expected.Select(r => ((long)r.Offset, r.Type, Hex(r.Body))), read.Select(r => (r.Offset, r.Type, r.Body)));
			Assert.Equal(expected.Skip(2).Select(r => ((ushort)r.Type, (long)r.Offset + 4, r.Body.Length)), decryptor.Calls);
			Assert.Equal(expected[2].Offset, records.DecryptFrom);
		}

		// The Lbl handed out with its Continue (TryReadContinued): both decrypted before the chain is, each by its own offset.
		var name = expected.FindIndex(r => r.Type == Biff8Type.Name);
		Assert.Equal(Biff8Type.Continue, expected[name + 1].Type);
		var plainChain = plain.AsSpan(expected[name].Offset, expected[name + 2].Offset - expected[name].Offset).ToArray();
		foreach (var async in new[] { false, true })
		{
			var decryptor = new TestDecryptor();
			using var records = new Biff8Records(new SeekableTrickle(encrypted, 6), 1 << 20, window, decryptor);
			Assert.Equal(Hex(plainChain), await ReadChainAsync(records, Biff8Type.Name, async));
			Assert.Equal([((ushort)Biff8Type.Name, (long)expected[name].Offset + 4), ((ushort)Biff8Type.Continue, (long)expected[name + 1].Offset + 4)], decryptor.Calls.Skip(name - 2).Take(2).Select(c => (c.Type, c.Offset)));
		}

		// Back inside the window, before a refill drops what was read: decrypted already, so not again.
		var once = new TestDecryptor();
		using (var records = new Biff8Records(new MemoryStream(encrypted), 1 << 20, Biff8Records.DefaultSize, once))
		{
			records.Refill();
			while (records.TryRead(out _, out _))
			{
			}

			var calls = once.Calls.Count;
			records.Seek(expected[3].Offset);
			Assert.True(records.TryRead(out var type, out var body));
			Assert.Equal((expected[3].Type, Hex(expected[3].Body)), (type, Hex(body.ToArray())));
			Assert.Equal(calls, once.Calls.Count);
		}

		// A sheet's reader starts at its substream, the FilePass behind it, from the offset the globals found; after a seek
		// outside the window, the bytes read again are decrypted again, at the same offsets.
		var from = expected[2].Offset;
		var sheet = new TestDecryptor();
		using (var records = new Biff8Records(new MemoryStream(encrypted), 1 << 20, Biff8Records.MinimumSize, sheet, from))
		{
			records.Seek(expected[4].Offset);
			var read = await ReadAllAsync(records, false);
			Assert.Equal(expected.Skip(4).Select(r => (r.Type, Hex(r.Body))), read.Select(r => (r.Type, r.Body)));
			records.Seek(expected[2].Offset);
			read = await ReadAllAsync(records, true);
			Assert.Equal(expected.Skip(2).Select(r => (r.Type, Hex(r.Body))), read.Select(r => (r.Type, r.Body)));
			Assert.Equal(expected.Skip(4).Concat(expected.Skip(2)).Select(r => ((ushort)r.Type, (long)r.Offset + 4)), sheet.Calls.Select(c => (c.Type, c.Offset)));
		}

		// Without a decryptor, nothing is decrypted, and none is said to be.
		using var unencrypted = new Biff8Records(new MemoryStream(encrypted), 1 << 20);
		Assert.Equal(XlsBook.Records(encrypted).Select(r => Hex(r.Body)), (await ReadAllAsync(unencrypted, false)).Select(r => r.Body));
		Assert.Equal(-1, unencrypted.DecryptFrom);
		Assert.False(unencrypted.HasDecryptor);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task TakesAFilePassOnlyRightAfterTheFirstBofOrAWriteProtectThere(bool async)
	{
		// [MS-XLS]'s globals begin BOF [WriteProtect] [FilePass]: Excel writes a WriteProtect for a password to modify. (Step 12
		// first took a FilePass only right after the BOF, a rule relayed from lane P's notes, which the review corrected toward
		// the spec.) The records after the FilePass are decrypted, whichever comes first.
		var bof = XlsBook.Record(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Globals));
		var filePass = XlsBook.Record(Biff8Type.FilePass, 1, 0, 1, 0);
		var code = XlsBook.Record(XlsBook.CodePage, 0xB0, 0x04);
		var protect = XlsBook.Record(Biff8Type.WriteProtect);
		foreach (var (stream, decryptFrom) in new[] { (Concat(bof, filePass, code), 28), (Concat(bof, protect, filePass, code), 32), (Concat(bof, filePass, protect, code), 28) })
		{
			var plain = XlsBook.Records(stream).ToList();
			var decryptor = new TestDecryptor();
			using var records = new Biff8Records(new MemoryStream(TestDecryptor.Encrypt(stream)), 1 << 20, Biff8Records.DefaultSize, decryptor);
			var read = await ReadAllAsync(records, async);
			Assert.Equal(plain.Select(r => (r.Type, Hex(r.Body))), read.Select(r => (r.Type, r.Body)));
			Assert.Equal(decryptFrom, records.DecryptFrom);
			Assert.All(decryptor.Calls, c => Assert.True(c.Offset >= decryptFrom));
		}

		// After another record, first, after a second BOF, after two WriteProtects, after a WriteProtect that isn't right after
		// the BOF, and where a reader starts past the first BOF, as a sheet's does.
		var refused = new[]
		{
			(Concat(bof, code, filePass), 0, 26), (Concat(filePass, bof), 0, 0), (Concat(bof, code, bof, filePass), 0, 46), (Concat(bof, protect, protect, filePass), 0, 28),
			(Concat(bof, code, protect, filePass), 0, 30), (Concat(bof, filePass), 20, 20),
		};
		foreach (var (stream, from, at) in refused)
		{
			using var records = new Biff8Records(new MemoryStream(stream), 1 << 20, Biff8Records.DefaultSize, new TestDecryptor());
			records.Seek(from);
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAllAsync(records, async));
			Assert.Equal(
				$"The records of the Workbook stream can't be read at byte {at}: its FilePass is not right after the globals' BOF (or a WriteProtect after it), where an encrypted workbook's is.",
				e.Message);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task DecryptsTheRecordsASeekForwardPassedWhenASeekComesBack(bool async)
	{
		// A seek forward inside the window, past records not yet read, then back to them: they are decrypted when read, as
		// the globals' reader seeks to sheets out of tab order (the review's bug 3), not handed out as they are.
		var plain = new BiffBuilder().Record8(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Globals)).Record8(Biff8Type.FilePass, 1, 2, 3, 4)
			.Record8(0x0201, 1, 1, 1).Record8(0x0202, 2, 2, 2).Record8(0x0203, 3, 3, 3).Record8(Biff8Type.EndOfFile).ToArray();
		var expected = XlsBook.Records(plain).ToList();
		var decryptor = new TestDecryptor();
		using var records = new Biff8Records(new MemoryStream(TestDecryptor.Encrypt(plain)), 1 << 20, Biff8Records.DefaultSize, decryptor);
		await records.RefillAsync(async, CancellationToken.None);
		Assert.True(records.TryRead(out _, out _));
		Assert.True(records.TryRead(out _, out _));
		records.Seek(expected[4].Offset);
		Assert.Equal((expected[4].Type, Hex(expected[4].Body)), await ReadOneAsync(records, async));
		records.Seek(expected[2].Offset);
		Assert.Equal((expected[2].Type, Hex(expected[2].Body)), await ReadOneAsync(records, async));
		Assert.Equal((expected[3].Type, Hex(expected[3].Body)), await ReadOneAsync(records, async));

		// Each body decrypted at its own offset, as it is read from the stream.
		Assert.Equal([expected[4].Offset + 4L, expected[2].Offset + 4L, expected[3].Offset + 4L], decryptor.Calls.Select(c => c.Offset));
	}

	[Fact]
	public void ReadsFieldsAcrossContinues()
	{
		// A 4-byte field cut 1 and 3, a 2-byte one cut 1 and 1, then a skip across two bodies.
		var body = Concat(UInt32(0x01020304), UInt16(0x0506), new byte[20], [0x7F]);
		var chain = XlsBook.Continued(Biff8Type.Name, body, 1, 5, 10, 20);
		using var records = new Biff8Records(new MemoryStream(chain), 1 << 20);
		ReadOnlySpan<byte> span;
		while (!records.TryRead(out _, out _) || !records.TryReadContinued(out span))
		{
			records.Refill();
		}

		var reader = new ContinuedReader(span, records, "a Lbl");

		Assert.Equal(0x01020304u, reader.ReadUInt32("first"));
		Assert.Equal(0x0506, reader.ReadUInt16("second"));
		reader.Skip(20, "skipped");
		Assert.Equal(1, reader.Remaining);
		Assert.Equal(0x7F, reader.ReadByte("last"));
		var copy = span.ToArray();
		var e = Assert.Throws<InvalidDataException>(() => new ContinuedReader(copy, records, "a Lbl").ReadBytes(28, "too much"));
		Assert.Equal("The records of the Workbook stream can't be read at byte 0: a Lbl's too much needs 28 bytes, and the record and its Continue records have 27 left.", e.Message);
	}

	[Theory]
	[InlineData(0)]
	[InlineData(1)]
	[InlineData(2)]
	[InlineData(3)]
	public void ReadsTextSplitAtEveryPlaceWithAFlagsByteAtEachContinue(int which)
	{
		var text = Texts[which];
		// Each split of the characters into two records, the second starting with a flags byte; and the same with the second
		// half written the other way (UTF-16 after Latin-1, or Latin-1 after UTF-16, where it fits).
		foreach (var wide in new[] { false, true })
		{
			if (!wide && text.Any(c => c > 0xFF))
			{
				continue;
			}

			for (var split = 0; split <= text.Length; split++)
			{
				foreach (var switched in new[] { false, true })
				{
					var second = text.Substring(split);
					var secondWide = switched ? !wide : wide;
					if (!secondWide && second.Any(c => c > 0xFF))
					{
						continue;
					}

					var first = Concat(UInt16(text.Length), XlsBook.Characters(text.Substring(0, split), wide));
					var rest = XlsBook.Characters(second, secondWide);
					var stream = Concat(XlsBook.Record(Biff8Type.String, first), XlsBook.Record(Biff8Type.Continue, rest));
					var expected = Sanitize(text, wide, secondWide, split);
					Assert.Equal(expected, ReadText(stream));
				}
			}
		}
	}

	/// <summary>
	/// Texts split between two records: ASCII; Latin-1 past ASCII (<c>caf&#xE9; na&#xEF;ve &#xFF;</c>); UTF-16 (three CJK
	/// characters and an <c>&#xE9;</c>); and a surrogate pair (U+1F600) in the middle.
	/// </summary>
	private static readonly string[] Texts =
	[
		"plain ASCII text",
		"Latin-1: caf" + (char)0xE9 + " na" + (char)0xEF + "ve " + (char)0xFF,
		"UTF-16: " + (char)0x65E5 + (char)0x672C + (char)0x8A9E + " and " + (char)0xE9,
		"a pair: " + (char)0xD83D + (char)0xDE00 + " in the middle",
	];

	[Fact]
	public void RefusesAUtf16CharacterSplitBetweenTwoRecords()
	{
		var first = Concat(UInt16(2), [1], [0x41]);
		var stream = Concat(XlsBook.Record(Biff8Type.String, first), XlsBook.Record(Biff8Type.Continue, [0, 1, 0x42, 0]));

		var e = Assert.Throws<InvalidDataException>(() => ReadText(stream));
		Assert.Equal("The records of the Workbook stream can't be read at byte 0: a String's value has a character split between two records.", e.Message);
	}

	[Fact]
	public void RefusesTextPastItsRecords()
	{
		var stream = XlsBook.Record(Biff8Type.String, Concat(UInt16(10), [0], XlsBook.Latin1("short")));

		var e = Assert.Throws<InvalidDataException>(() => ReadText(stream));
		Assert.Equal("The records of the Workbook stream can't be read at byte 0: a String's value has 10 characters, more than the record and its Continue records have bytes left, 5.", e.Message);
	}

	/// <summary>Reads every record of a stream, refilling as it needs.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="async">Whether to refill asynchronously.</param>
	/// <param name="window">The size the window starts at.</param>
	/// <param name="maxSize">The window's limit.</param>
	/// <returns>Each record's offset, type and body in hex.</returns>
	internal static async Task<List<(long Offset, int Type, string Body)>> ReadAllAsync(Stream stream, bool async, int window = Biff8Records.DefaultSize, long maxSize = 1 << 20)
	{
		using var records = new Biff8Records(stream, maxSize, window);

		return await ReadAllAsync(records, async);
	}

	/// <summary>Reads every record from where the reader is, refilling as it needs.</summary>
	/// <param name="records">The reader.</param>
	/// <param name="async">Whether to refill asynchronously.</param>
	/// <returns>Each record's offset, type and body in hex.</returns>
	internal static async Task<List<(long Offset, int Type, string Body)>> ReadAllAsync(Biff8Records records, bool async)
	{
		var read = new List<(long Offset, int Type, string Body)>();
		while (true)
		{
			while (records.TryRead(out var type, out var body))
			{
				read.Add((records.Offset, type, Hex(body.ToArray())));
			}

			if (records.IsEnd)
			{
				return read;
			}

			await records.RefillAsync(async, CancellationToken.None);
		}
	}

	/// <summary>Reads each <c>Lbl</c>'s chain of a stream, the window at its smallest.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="async">Whether to refill asynchronously.</param>
	/// <param name="maxSize">The window's limit.</param>
	/// <returns>A task that completes when the stream is read.</returns>
	private static async Task ReadChainsAsync(byte[] stream, bool async, long maxSize)
	{
		using var records = new Biff8Records(new MemoryStream(stream), maxSize, Biff8Records.MinimumSize);
		while (true)
		{
			if (records.TryRead(out var type, out _))
			{
				if (type != Biff8Type.Name || records.TryReadContinued(out _))
				{
					continue;
				}
			}
			else if (records.IsEnd)
			{
				return;
			}

			await records.RefillAsync(async, CancellationToken.None);
		}
	}

	/// <summary>Reads the next record, refilling as it needs.</summary>
	/// <param name="records">The records.</param>
	/// <param name="async">Whether to refill asynchronously.</param>
	/// <returns>The record's type and body, as hex.</returns>
	private static async Task<(int Type, string Body)> ReadOneAsync(Biff8Records records, bool async)
	{
		while (true)
		{
			if (TryReadOne(records, out var record))
			{
				return record;
			}

			Assert.False(records.IsEnd, "The stream ended.");
			await records.RefillAsync(async, CancellationToken.None);
		}
	}

	/// <summary>Reads the next record if it is whole in the window.</summary>
	/// <param name="records">The records.</param>
	/// <param name="record">The record's type and body, as hex.</param>
	/// <returns>Whether it was.</returns>
	private static bool TryReadOne(Biff8Records records, out (int Type, string Body) record)
	{
		record = default;
		if (!records.TryRead(out var type, out var body))
		{
			return false;
		}

		record = (type, Hex(body.ToArray()));

		return true;
	}

	/// <summary>Reads the first record of a type with its <c>Continue</c>s (<see cref="Biff8Records.TryReadContinued"/>), refilling as it needs.</summary>
	/// <param name="records">The records.</param>
	/// <param name="wanted">The record's type.</param>
	/// <param name="async">Whether to refill asynchronously.</param>
	/// <returns>The chain's bytes, headers and bodies, as hex.</returns>
	private static async Task<string> ReadChainAsync(Biff8Records records, int wanted, bool async)
	{
		while (true)
		{
			var hex = TryReadChain(records, wanted);
			if (hex is not null)
			{
				return hex;
			}

			if (records.IsEnd)
			{
				throw new InvalidOperationException($"The stream has no record of type 0x{wanted:X4}.");
			}

			await records.RefillAsync(async, CancellationToken.None);
		}
	}

	/// <summary>Reads to the first record of a type in the window, and its <c>Continue</c>s when they are whole there.</summary>
	/// <param name="records">The records.</param>
	/// <param name="wanted">The record's type.</param>
	/// <returns>The chain's bytes as hex, or <see langword="null"/> when the window needs a refill.</returns>
	private static string? TryReadChain(Biff8Records records, int wanted)
	{
		while (records.TryRead(out var type, out _))
		{
			if (type == wanted)
			{
				return records.TryReadContinued(out var chain) ? Hex(chain.ToArray()) : null;
			}
		}

		return null;
	}

	/// <summary>Reads a <c>String</c> record and its <c>Continue</c>s as an <c>XLUnicodeString</c>, through <see cref="ContinuedReader.ReadUnicodeString"/>.</summary>
	/// <param name="stream">The records.</param>
	/// <returns>The text.</returns>
	private static string ReadText(byte[] stream)
	{
		using var records = new Biff8Records(new MemoryStream(stream), 1 << 20);
		ReadOnlySpan<byte> chain;
		while (!records.TryRead(out _, out _) || !records.TryReadContinued(out chain))
		{
			// Whether a Continue follows is known once the stream's end is.
			records.Refill();
		}

		return new ContinuedReader(chain, records, "a String").ReadUnicodeString("value");
	}

	/// <summary>
	/// A text as the reader reads it when its two halves are written in either form: a surrogate pair whose halves are
	/// written in two forms is two lone surrogates, each U+FFFD, since a Latin-1 half can't hold one.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <param name="wide">Whether its first half is UTF-16.</param>
	/// <param name="secondWide">Whether its second half is.</param>
	/// <param name="split">Where it is split.</param>
	/// <returns>The text read.</returns>
	private static string Sanitize(string text, bool wide, bool secondWide, int split)
	{
		if (split > 0 && split < text.Length && char.IsHighSurrogate(text[split - 1]) && char.IsLowSurrogate(text[split]) && wide != secondWide)
		{
			return text.Substring(0, split - 1) + (char)0xFFFD + (char)0xFFFD + text.Substring(split + 1);
		}

		return text;
	}

	/// <summary>Bytes as hex.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>Their hex.</returns>
	internal static string Hex(byte[] bytes) => string.Concat(bytes.Select(b => b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture)));
}

/// <summary>
/// A decryptor of the tests' own (Phase 10's recommendation 3): its "encryption" XORs each body byte with a key byte made
/// from the byte's offset in the stream, which is its own inverse; it leaves the records the interface says stay clear
/// (<c>BOF</c>, <c>FilePass</c>, <c>UsrExcl</c>, <c>FileLock</c>, <c>InterfaceHdr</c>, <c>RRDInfo</c>, <c>RRDHead</c>) and a
/// <c>BoundSheet8</c>'s first 4 bytes clear, and logs each call.
/// </summary>
internal sealed class TestDecryptor : IBiff8Decryptor
{
	/// <summary>The records left clear ([MS-XLS] 2.2.10).</summary>
	private static readonly HashSet<int> Clear = [0x0809, 0x002F, 0x0194, 0x0195, 0x00E1, 0x0138, 0x0196];

	/// <summary>Each call: the record's type, its body's offset and its length.</summary>
	public List<(ushort Type, long Offset, int Length)> Calls { get; } = [];

	/// <summary>The key byte of a byte's offset.</summary>
	/// <param name="offset">The offset.</param>
	/// <returns>The key byte.</returns>
	public static byte Key(long offset) => (byte)((offset * 151) ^ (offset >> 8) ^ 0x5A);

	/// <summary>"Encrypts" a stream as an encrypted <c>.xls</c>'s is: every record after the first <c>FilePass</c>, but those left clear.</summary>
	/// <param name="plain">The stream.</param>
	/// <returns>The encrypted stream.</returns>
	public static byte[] Encrypt(byte[] plain)
	{
		var encrypted = plain.ToArray();
		var after = false;
		foreach (var (offset, type, body) in XlsBook.Records(plain))
		{
			if (after)
			{
				Apply((ushort)type, offset + 4, encrypted.AsSpan(offset + 4, body.Length));
			}

			after |= type == Biff8Type.FilePass;
		}

		return encrypted;
	}

	/// <inheritdoc/>
	public void Decrypt(ushort type, long bodyOffset, Span<byte> body)
	{
		Calls.Add((type, bodyOffset, body.Length));
		Apply(type, bodyOffset, body);
	}

	/// <summary>XORs a body with its key bytes, but what stays clear.</summary>
	/// <param name="type">The record's type.</param>
	/// <param name="bodyOffset">The body's offset.</param>
	/// <param name="body">The body.</param>
	private static void Apply(ushort type, long bodyOffset, Span<byte> body)
	{
		if (Clear.Contains(type))
		{
			return;
		}

		for (var i = type == Biff8Type.BoundSheet ? 4 : 0; i < body.Length; i++)
		{
			body[i] ^= Key(bodyOffset + i);
		}
	}
}

/// <summary>A seekable stream over bytes that gives at most a few bytes a read, and counts its reads.</summary>
/// <param name="bytes">The bytes.</param>
/// <param name="perRead">The most bytes a read gives.</param>
internal sealed class SeekableTrickle(byte[] bytes, int perRead) : MemoryStream(bytes, false)
{
	/// <summary>The reads made.</summary>
	public int Reads { get; private set; }

	/// <inheritdoc/>
	public override int Read(byte[] buffer, int offset, int count)
	{
		Reads++;

		return base.Read(buffer, offset, Math.Min(count, perRead));
	}

	/// <inheritdoc/>
	public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
		Task.FromResult(Read(buffer, offset, count));

#if NET
	/// <inheritdoc/>
	public override int Read(Span<byte> buffer)
	{
		Reads++;

		return base.Read(buffer.Slice(0, Math.Min(buffer.Length, perRead)));
	}

	/// <inheritdoc/>
	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
		new(Read(buffer.Span));
#endif
}
