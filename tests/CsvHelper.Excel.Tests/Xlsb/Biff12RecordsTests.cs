using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Xlsb;

/// <summary>
/// The BIFF12 record reader (Phase 10's step 10): the varint headers at their edges, records split at every byte across
/// refills, what is skipped and never held (other types, alternate-content and future-record blocks), the bounds on a
/// body, a part cut short, and going back to a marked record, sync and async.
/// </summary>
public class Biff12RecordsTests
{
	/// <summary>Types without bounds of their own, of one and two bytes, and two that have bounds.</summary>
	private static readonly Biff12Types Wanted = new(20, 21, 22, 128, 16383, Biff12Type.CellFormat, Biff12Type.CellRk);

	[Theory]
	[InlineData(0)]
	[InlineData(127)]
	[InlineData(128)]
	[InlineData(255)]
	[InlineData(16383)]
	public async Task ReadsTypesOfOneAndTwoBytes(int type)
	{
		foreach (var async in new[] { false, true })
		{
			var part = new BiffBuilder().Record(type, 1, 2, 3).Record(type).ToArray();
			var read = await ReadAllAsync(part, new Biff12Types(type), async);

			var header = type < 128 ? new[] { (byte)type, (byte)3 } : new[] { (byte)((type & 0x7F) | 0x80), (byte)(type >> 7), (byte)3 };
			Assert.Equal([(type, 0L, "010203"), (type, (long)header.Length + 3, "")], read);
			Assert.Equal(header, part.Take(header.Length));
		}
	}

	[Theory]
	[InlineData(0, 1)]
	[InlineData(127, 1)]
	[InlineData(128, 2)]
	[InlineData(16383, 2)]
	[InlineData(16384, 3)]
	[InlineData((1 << 21) - 1, 3)]
	[InlineData(1 << 21, 4)]
	public async Task ReadsSizesOfOneToFourBytes(int length, int bytes)
	{
		var body = Enumerable.Range(0, length).Select(i => (byte)i).ToArray();
		var part = new BiffBuilder().Record(20, body).Record(21, 9).ToArray();

		Assert.Equal(1 + bytes + length + 3, part.Length);
		var read = await ReadAllAsync(part, Wanted, true, initialSize: 64);
		Assert.Equal(2, read.Count);
		Assert.Equal(length, read[0].Body.Length / 2);
		Assert.Equal((21, (long)(1 + bytes + length), "09"), read[1]);
	}

	[Fact]
	public async Task ReadsSizesWrittenInMoreBytesThanTheyNeed()
	{
		// 5 in two, three and four bytes; the fourth's high bit is ignored, so 85 80 80 80 is 5 too, and nothing follows.
		var part = new BiffBuilder()
			.Raw(20).Raw(BiffBuilder.Size(5, 2)).Raw(1, 2, 3, 4, 5)
			.Raw(20).Raw(BiffBuilder.Size(5, 4)).Raw(6, 7, 8, 9, 10)
			.Raw(20, 0x85, 0x80, 0x80, 0x80).Raw(11, 12, 13, 14, 15)
			.ToArray();
		var read = await ReadAllAsync(part, Wanted, false);

		Assert.Equal([(20, 0L, "0102030405"), (20, 8L, "060708090A"), (20, 18L, "0B0C0D0E0F")], read);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task TakesTheFourthBytesHighBitAsNothing(bool async)
	{
		// FF FF FF FF is 2^28 - 1, the most a size can be: the part ends long before the body does.
		var part = new BiffBuilder().Raw(20, 0xFF, 0xFF, 0xFF, 0xFF, 1, 2, 3).ToArray();
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAllAsync(part, Wanted, async, maxSize: 1L << 30));

		Assert.Equal("The records of test.bin can't be read at byte 0: the part ends inside a record of type 20: it has 3 of its 268435455 bytes.", e.Message);

		// Skipped, the same.
		e = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAllAsync(part, new Biff12Types(), async));
		Assert.Equal("The records of test.bin can't be read at byte 0: the part ends inside a record of type 20: it has 268435452 bytes fewer than its size says.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAThirdTypeByte(bool async)
	{
		var part = new BiffBuilder().Record(20, 1).Raw(0x81, 0x80, 0x01, 0).ToArray();
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAllAsync(part, Wanted, async));

		Assert.Equal("The records of test.bin can't be read at byte 3: its type's bytes, 0x81 0x80, go on into a third, which no record type has.", e.Message);
		Assert.True(RecordError.TryGet(e, out var offset, out var detail));
		Assert.Equal(3, offset);
		Assert.StartsWith("its type's bytes", detail);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsRecordsSplitAtEveryByte(bool async)
	{
		var part = Mixed();
		var expected = await ReadAllAsync(part, Wanted, false);
		Assert.Equal(8, expected.Count);

		// One byte a read, from a window of the fewest bytes a header takes; and a read of a part at a time.
		Assert.Equal(expected, await ReadAllAsync(part, Wanted, async, initialSize: Biff12Records.MinimumSize, chunk: 1));
		for (var chunk = 2; chunk < 40; chunk += 3)
		{
			Assert.Equal(expected, await ReadAllAsync(part, Wanted, async, initialSize: 8, chunk: chunk));
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task SkipsTheTypesItDoesntRead(bool async)
	{
		var part = Mixed();
		var read = await ReadAllAsync(part, new Biff12Types(21), async, initialSize: 6, chunk: 1);

		Assert.Equal([21, 21], read.Select(r => r.Type));
		Assert.Empty(await ReadAllAsync(part, new Biff12Types(), async, initialSize: 6, chunk: 1));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task SkipsALongRecordWithoutHoldingIt(bool async)
	{
		// 16 MB of a type not read, then a record that is: read through a window of 64 bytes, which never grows.
		// A memory stream's reads complete at once, so that the allocations are all this thread's, async too.
		var part = new BiffBuilder().Record(9, new byte[16 << 20]).Record(20, 42).ToArray();
		using var records = new Biff12Records(new MemoryStream(part), "test.bin", 1L << 30, 64);
		var before = Allocated();
		var read = await DrainAsync(records, Wanted, async);
		var allocated = Allocated() - before;

		Assert.Equal([(20, (long)(part.Length - 3), "2A")], read);
#if NET
		Assert.True(allocated < 256 * 1024, $"{allocated} bytes");
#endif
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task SkipsEverythingInABlock(bool async)
	{
		// AC and FRT blocks, nested and of either kind, hold wanted types that aren't read; the counter closes them in any order.
		var part = new BiffBuilder()
			.Record(20, 1)
			.Record(Biff12Type.AlternateBegin, 1, 0, 0, 0x10, 0, 0x80).Record(20, 2).Record(Biff12Type.FutureBegin).Record(21, 3).Record(Biff12Type.AlternateEnd).Record(22, 4).Record(Biff12Type.FutureEnd)
			.Record(21, 5)
			.Record(Biff12Type.FutureBegin, 1, 2, 3, 4).Record(20, 6).Record(Biff12Type.FutureEnd)
			.Record(22, 7)
			.ToArray();
		var read = await ReadAllAsync(part, new Biff12Types(20, 21, 22, Biff12Type.AlternateBegin, Biff12Type.FutureEnd), async, initialSize: 6, chunk: 1);

		Assert.Equal(["01", "05", "07"], read.Select(r => r.Body));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesBlocksThatDontPair(bool async)
	{
		var stray = new BiffBuilder().Record(20, 1).Record(Biff12Type.AlternateEnd).ToArray();
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAllAsync(stray, Wanted, async));
		Assert.Equal("The records of test.bin can't be read at byte 3: its record of type 38 ends a block of records, and none is open.", e.Message);

		var open = new BiffBuilder().Record(20, 1).Record(Biff12Type.FutureBegin).Record(Biff12Type.AlternateBegin).Record(20, 2).Record(Biff12Type.AlternateEnd).ToArray();
		e = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAllAsync(open, Wanted, async));
		Assert.Equal("The records of test.bin can't be read at byte 3: the part ends inside the block of records that begins there.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesABodyPastItsTypesMost(bool async)
	{
		var fits = new BiffBuilder().Record(Biff12Type.CellFormat, new byte[16]).Record(Biff12Type.CellRk, new byte[12]).ToArray();
		Assert.Equal(2, (await ReadAllAsync(fits, Wanted, async)).Count);

		var over = new BiffBuilder().Record(Biff12Type.CellFormat, new byte[16]).Record(Biff12Type.CellFormat, new byte[17]).ToArray();
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAllAsync(over, Wanted, async));
		Assert.Equal("The records of test.bin can't be read at byte 18: its record of type 47 has 17 bytes, more than the 16 that type can have.", e.Message);

		// A type not read is skipped whatever its size.
		Assert.Empty(await ReadAllAsync(over, new Biff12Types(Biff12Type.CellRk, 1), async));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesARecordPastTheWindowsLimit(bool async)
	{
		var part = new BiffBuilder().Record(20, new byte[100]).Record(21, new byte[101]).ToArray();
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAllAsync(part, Wanted, async, initialSize: 8, maxSize: 102, chunk: 7));

		Assert.Equal("The records of test.bin can't be read at byte 102: its record of type 21 has 101 bytes, more than ExcelReaderOptions.MaxPartSize (102 bytes).", e.Message);

		// Within it, the window grows to hold the record whole.
		Assert.Equal(2, (await ReadAllAsync(part, Wanted, async, initialSize: 8, maxSize: 103, chunk: 7)).Count);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAPartCutShort(bool async)
	{
		var whole = new BiffBuilder().Record(20, 1).Record(128, 1, 2, 3, 4).ToArray();
		var cases = new (int Length, string Message)[]
		{
			(4, "at byte 3: the part ends inside a record's header"),
			(5, "at byte 3: the part ends inside a record's header"),
			(6, "at byte 3: the part ends inside a record of type 128: it has 0 of its 4 bytes"),
			(9, "at byte 3: the part ends inside a record of type 128: it has 3 of its 4 bytes"),
		};
		foreach (var (length, message) in cases)
		{
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAllAsync(whole.AsSpan(0, length).ToArray(), Wanted, async, chunk: 1, initialSize: 6));
			Assert.Equal($"The records of test.bin can't be read {message}.", e.Message);
		}

		// A record skipped, cut short too.
		var skipped = await Assert.ThrowsAsync<InvalidDataException>(() => ReadAllAsync(whole.AsSpan(0, 8).ToArray(), new Biff12Types(20), async, chunk: 1, initialSize: 6));
		Assert.Equal("The records of test.bin can't be read at byte 3: the part ends inside a record of type 128: it has 2 bytes fewer than its size says.", skipped.Message);

		// Whole, it ends at a record's end: nothing more, and no error.
		Assert.Equal(2, (await ReadAllAsync(whole, Wanted, async)).Count);
		Assert.Empty(await ReadAllAsync([], Wanted, async));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAMarkedRecordAgain(bool async)
	{
		var part = Mixed();
		var all = await ReadAllAsync(part, Wanted, false);
		foreach (var (size, chunk) in new[] { (6, 1), (8, 5), (64 * 1024, 4096) })
		{
			using var records = new Biff12Records(new TrickleStream(part, chunk), "test.bin", 1L << 20, size);
			var read = new List<(int, long, string)>();
			var rewound = false;
			while (true)
			{
				if (!records.TryRead(Wanted, out var type, out var body))
				{
					if (records.IsEnd)
					{
						if (rewound)
						{
							break;
						}

						// Back to the third record, after the part has ended: it and the rest again.
						records.Rewind();
						rewound = true;

						continue;
					}

					await records.RefillAsync(async, CancellationToken.None);

					continue;
				}

				read.Add((type, records.Offset, Hex(body)));
				if (read.Count == 3)
				{
					records.Mark();
				}
			}

			Assert.Equal([.. all, .. all.Skip(2)], read);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task GoesBackOnlyToAMarkTheWindowKept(bool async)
	{
		// Three records of 3 bytes, through a window of 6.
		var part = new BiffBuilder().Record(20, 1).Record(21, 2).Record(22, 3).ToArray();
		using var records = new Biff12Records(new MemoryStream(part), "test.bin", 1024, 6);
		Assert.Throws<InvalidOperationException>(records.Mark);
		Assert.Throws<InvalidOperationException>(records.Rewind);

		// The first two are read, then a refill drops them: too late to mark the second.
		Assert.False(records.TryRead(Wanted, out _, out _));
		await records.RefillAsync(async, CancellationToken.None);
		Assert.True(records.TryRead(Wanted, out var type, out _));
		Assert.True(records.TryRead(Wanted, out type, out _));
		Assert.Equal(21, type);
		Assert.False(records.TryRead(Wanted, out _, out _));
		await records.RefillAsync(async, CancellationToken.None);
		var e = Assert.Throws<InvalidOperationException>(records.Mark);
		Assert.Equal("A record is marked when it is read, before the next refill.", e.Message);

		// Marked, the third is read again after the part's end.
		Assert.True(records.TryRead(Wanted, out type, out _));
		Assert.Equal(22, type);
		records.Mark();
		Assert.False(records.TryRead(Wanted, out _, out _));
		Assert.False(records.IsEnd);
		await records.RefillAsync(async, CancellationToken.None);
		Assert.False(records.TryRead(Wanted, out _, out _));
		Assert.True(records.IsEnd);
		records.Rewind();
		Assert.False(records.IsEnd);
		Assert.True(records.TryRead(Wanted, out type, out var body));
		Assert.Equal((22, 6L, (byte)3), (type, records.Offset, body[0]));

		// Unmarked, there is nothing to go back to.
		records.Unmark();
		Assert.Throws<InvalidOperationException>(records.Rewind);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task KeepsWhatItSkipsAfterAMark(bool async)
	{
		// A mark keeps every byte after it, the records skipped too, since the stream can't go back: a record of a type not
		// read, longer than the window, grows it to keep the record, and reading the mark again skips it again. Step 11's
		// Full marks a row; a row is followed by its cells, never by more than MaxPartSize skipped.
		var part = new BiffBuilder().Record(20, 1).Record(9, new byte[1000]).Record(21, 2).ToArray();
		using (var records = new Biff12Records(new MemoryStream(part), "test.bin", 1L << 20, 8))
		{
			var read = new List<int>();
			var marked = false;
			while (read.Count < 4)
			{
				if (!records.TryRead(Wanted, out var type, out _))
				{
					await records.RefillAsync(async, CancellationToken.None);

					continue;
				}

				read.Add(type);
				if (type == 20 && !marked)
				{
					records.Mark();
					marked = true;
				}
				else if (type == 21 && read.Count == 2)
				{
					Assert.True(records.Capacity >= part.Length, $"{records.Capacity} bytes");
					records.Rewind();
				}
			}

			Assert.Equal([20, 21, 20, 21], read);
		}

		// Past MaxPartSize, the window can't keep it: the error names the mark's place.
		using var small = new Biff12Records(new MemoryStream(part), "test.bin", 512, 8);
		var e = await Assert.ThrowsAsync<InvalidDataException>(async () =>
		{
			var marked = false;
			while (true)
			{
				if (!small.TryRead(Wanted, out var type, out _))
				{
					await small.RefillAsync(async, CancellationToken.None);

					continue;
				}

				if (!marked)
				{
					small.Mark();
					marked = true;
				}
			}
		});
		Assert.Equal("The records of test.bin can't be read at byte 0: the records from there take more than ExcelReaderOptions.MaxPartSize (512 bytes).", e.Message);
	}

	[Fact]
	public async Task GivesThePartsStreamAsItsBudget()
	{
		var package = new TestPackage().Set("a.bin", new BiffBuilder().Record(20, 1).ToArray());
		using var archive = await package.OpenAsync(false);
		using (var records = new Biff12Records(await archive.OpenPartAsync("a.bin", true, Packages.Limits, false, CancellationToken.None), "a.bin", 1024))
		{
			Assert.NotNull(records.Budget);
			Assert.Equal("a.bin", records.Budget.PartName);
		}

		using var plain = new Biff12Records(new MemoryStream(), "b.bin", 1024);
		Assert.Null(plain.Budget);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task DisposesItsStream(bool async)
	{
		var stream = new TrickleStream(new BiffBuilder().Record(20, 1).ToArray());
		var records = new Biff12Records(stream, "test.bin", 1024);
		if (async)
		{
			await records.DisposeAsync();
			await records.DisposeAsync();
		}
		else
		{
			records.Dispose();
			records.Dispose();
		}

		Assert.True(stream.Disposed);
		Assert.Throws<ObjectDisposedException>(() => records.TryRead(Wanted, out _, out _));
		Assert.Throws<ObjectDisposedException>(records.Refill);
	}

	[Fact]
	public void BoundsEachTypesBody()
	{
		Assert.Equal(17 + 16 * 8, Biff12Records.MaxBody(Biff12Type.RowHeader));
		Assert.Equal(8, Biff12Records.MaxBody(Biff12Type.CellBlank));
		Assert.Equal(12, Biff12Records.MaxBody(Biff12Type.CellIsst));
		Assert.Equal(16, Biff12Records.MaxBody(Biff12Type.CellReal));
		Assert.Equal(12 + (2 * 32767), Biff12Records.MaxBody(Biff12Type.CellString));
		Assert.Equal(18, Biff12Records.MaxBody(Biff12Type.ColumnInfo));
		Assert.Equal(16, Biff12Records.MaxBody(Biff12Type.CellFormat));
		Assert.Equal(Biff12Records.MaxLength, Biff12Records.MaxBody(Biff12Type.Name));
		Assert.Equal(Biff12Records.MaxLength, Biff12Records.MaxBody(Biff12Type.SharedString));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task GrowsOnlyAsARecordsBytesArrive(bool async)
	{
		// A header that claims 256 MB, and 1 KB of body: the window holds what came, not what was claimed. A memory stream's
		// reads complete at once, so that the allocations are all this thread's, async too.
		var part = new BiffBuilder().Raw(20, 0xFF, 0xFF, 0xFF, 0x7F).Raw(new byte[1024]).ToArray();
		using var records = new Biff12Records(new MemoryStream(part), "test.bin", 1L << 30, 64);
		var before = Allocated();
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => DrainAsync(records, Wanted, async));
		var allocated = Allocated() - before;

		Assert.Equal("The records of test.bin can't be read at byte 0: the part ends inside a record of type 20: it has 1024 of its 268435455 bytes.", e.Message);

		// The window doubled from 64 to hold the 1,029 bytes that came; the pool may give an array it had already.
		Assert.Equal(2048, records.Capacity);
#if NET
		Assert.True(allocated < 64 * 1024, $"{allocated} bytes");
#endif
	}

	[Fact]
	public void TakesOnlyTypesARecordCanHave()
	{
		var set = new Biff12Types(0, 63, 64, 16383);
		Assert.True(set.Contains(0) && set.Contains(63) && set.Contains(64) && set.Contains(16383));
		Assert.False(set.Contains(1) || set.Contains(65) || set.Contains(16382));
		Assert.Throws<ArgumentOutOfRangeException>(() => new Biff12Types(16384));
		Assert.Throws<ArgumentOutOfRangeException>(() => new Biff12Types(-1));
	}

	/// <summary>A part of records of every size of header, types read and not, and an alternate-content block.</summary>
	/// <returns>The part.</returns>
	private static byte[] Mixed() => new BiffBuilder()
		.Record(20, 1, 2, 3)
		.Record(128, [.. Enumerable.Range(0, 200).Select(i => (byte)i)])
		.Record(9, new byte[300])
		.Record(Biff12Type.AlternateBegin).Record(20, 9).Record(Biff12Type.AlternateEnd)
		.Record(21)
		.Record(16383, [.. Enumerable.Range(0, 17000).Select(i => (byte)(i * 7))])
		.Record(22, 4)
		.Record(Biff12Type.CellFormat, new byte[16])
		.Record(Biff12Type.CellRk, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12)
		.Record(21, 5)
		.Record(23, 6)
		.ToArray();

	/// <summary>Reads a part's records through, each as its type, offset and body in hex.</summary>
	/// <param name="part">The part's bytes.</param>
	/// <param name="wanted">The types read.</param>
	/// <param name="async">Whether to refill asynchronously.</param>
	/// <param name="initialSize">The window's first size.</param>
	/// <param name="maxSize">The window's limit.</param>
	/// <param name="chunk">The most bytes a read of the stream gives.</param>
	/// <returns>The records.</returns>
	private static async Task<List<(int Type, long Offset, string Body)>> ReadAllAsync(
		byte[] part, Biff12Types wanted, bool async, int initialSize = Biff12Records.DefaultSize, long maxSize = 1L << 26, int chunk = int.MaxValue)
	{
		using var records = new Biff12Records(new TrickleStream(part, Math.Min(chunk, Math.Max(part.Length, 1))), "test.bin", maxSize, initialSize);

		return await DrainAsync(records, wanted, async);
	}

	/// <summary>Reads records to the part's end.</summary>
	/// <param name="records">The records.</param>
	/// <param name="wanted">The types read.</param>
	/// <param name="async">Whether to refill asynchronously.</param>
	/// <returns>Each record's type, offset and body in hex.</returns>
	private static async Task<List<(int Type, long Offset, string Body)>> DrainAsync(Biff12Records records, Biff12Types wanted, bool async)
	{
		var read = new List<(int Type, long Offset, string Body)>();
		while (true)
		{
			if (records.TryRead(wanted, out var type, out var body))
			{
				read.Add((type, records.Offset, Hex(body)));

				continue;
			}

			if (records.IsEnd)
			{
				return read;
			}

			if (async)
			{
				await records.RefillAsync(CancellationToken.None);
			}
			else
			{
				records.Refill();
			}
		}
	}

	/// <summary>Bytes in hex, upper case.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The hex.</returns>
	private static string Hex(ReadOnlySpan<byte> bytes) => BitConverter.ToString(bytes.ToArray()).Replace("-", "");

	/// <summary>The bytes this thread has allocated: 0 where the count isn't available (.NET Framework).</summary>
	/// <returns>The bytes.</returns>
	private static long Allocated()
	{
#if NET
		return GC.GetAllocatedBytesForCurrentThread();
#else
		return 0;
#endif
	}
}
