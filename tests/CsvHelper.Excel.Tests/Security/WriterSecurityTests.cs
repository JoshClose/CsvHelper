using System.Buffers.Text;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using CsvHelper.Excel.Tests.Writing;
using Xunit.Abstractions;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>A record of one text, for the parallel record writes of long inline cells (<see cref="WriterSecurityTests"/>).</summary>
[CsvRecord]
public partial class LongTextRecord
{
	/// <summary>The text: 32,767 characters.</summary>
	public string Text { get; set; } = "";
}

/// <summary>
/// The writer's memory, as Phase 4's "Security and fuzzing" describes. With <see cref="ExcelStrings.Inline"/> strings, a
/// sheet of 32,767-character cells streams: what has been written but hasn't reached the stream stays within a flush, a
/// record, the records auto-fit holds (Phase 5) and the zip's own buffers, however many rows go before, and on .NET
/// writing more rows allocates nothing. Deflated in chunks (Phase 9's steps 9 and 10), at
/// <see cref="ExcelWriterOptions.CompressionThreads"/> 4 or through a parallel write at 4, it stays within what the chunk
/// stage may hold, two chunks of 1 MB a thread and the one being filled, and for a parallel write what core's ring of
/// batches holds, by its slots and its batches' sizes; not the sheet's size. A
/// million distinct <see cref="ExcelStrings.Shared"/> strings take the table's arena and its integers, at most twice the
/// strings' bytes and 32 bytes a string, and growing to it allocates at most twice that, in the table and through a whole
/// workbook.
/// </summary>
/// <param name="output">Shows the sizes measured.</param>
public class WriterSecurityTests(ITestOutputHelper output)
{
	/// <summary>A mebibyte.</summary>
	private const int MiB = 1 << 20;

	/// <summary>The characters of the longest cell.</summary>
	private const int MaxCell = 32767;

	/// <summary>The distinct shared strings of the shared-strings tests.</summary>
	private const int Strings = 1_000_000;

	/// <summary>
	/// The characters of each kind that a long text (<see cref="LongTexts"/>) has that its XML writes in more than one byte:
	/// euro signs (3 bytes), ampersands (5, as <c>&amp;amp;</c>) and CRs (7, as <c>_x000D_</c>).
	/// </summary>
	private const int Specials = 512;

	/// <summary>The bytes of a long text's XML: its 32,767 characters, of one byte but for <see cref="Specials"/> of each kind.</summary>
	private const int LongTextBytes = MaxCell - (3 * Specials) + (Specials * (3 + 5 + 7));

	/// <summary>The ring slots core's parallel write has a worker: how many batches the workers may run ahead of the sheet (core's <c>ParallelSlotsPerWorker</c>).</summary>
	private const int RingSlotsPerWorker = 4;

	/// <summary>The items of each batch of a parallel write until the first batch's output is known (core's <c>ParallelFirstBatchItems</c>).</summary>
	private const int FirstBatchItems = 64;

	/// <summary>The output a parallel write's batch aims for, once its items' output is known (core's <c>ParallelBatchBytes</c>).</summary>
	private const int BatchBytes = 128 * 1024;

	/// <summary>
	/// What a chunked bound allows for besides what it counts: the inflating stream's read (<see cref="InflatingStream.ReadSize"/>),
	/// the entry's buffers as its local header waits, and on .NET Framework what its one deflater holds of the appends it took.
	/// </summary>
	private const int Slack = MiB;

	/// <summary>
	/// The longest a chunk's deflate waits at its gate (<see cref="ChunkGate"/>) while the test hands the writer nothing more,
	/// before it goes on and the test fails: only a gate that is wrong holds a writer that long. It counts from the last
	/// text handed, not from the chunk's first poll, since a loaded machine may run the writer slowly but on, and it allows
	/// for a host the machine barely runs at all for a while: CI's net8.0 host once ran every test 25 times slower for
	/// minutes, and a chunk of the first test it ran waited out the 30 seconds this limit was then, from its first poll.
	/// </summary>
	private static readonly TimeSpan GateLimit = TimeSpan.FromMinutes(2);

	/// <summary>The threads a chunked sheet's stage has at most in the chunked tests: 4, or the suite mode's (<see cref="TestThreads"/>), which sizes their sheets.</summary>
	private static readonly int StageThreadsAtMost = Math.Max(4, TestThreads.Count);

	[Theory]
	// Without auto-fit, which holds no more than the first data record, and with auto-fit over 8 records.
	[InlineData(false, 0)]
	[InlineData(true, 0)]
	[InlineData(false, 8)]
	[InlineData(true, 8)]
	public async Task StreamsSheetsOfLongInlineCellsInABoundedBuffer(bool async, int autoFit)
	{
		// Four cells of 32,767 characters a row, of one and three bytes, of seven as written (CR as _x000D_) and of five
		// (& as &amp;): 512 KiB of XML a row, 32 MiB in all.
		const int rows = 64;
		var texts = new[] { new string('x', MaxCell), new string((char)0x20AC, MaxCell), new string('\r', MaxCell), new string('&', MaxCell) };
		var rowBytes = MaxCell * (1L + 3 + 7 + 5);
		var stream = new CountingStream();
		var lag = 0L;
		long allocated = 0;
		var options = new ExcelWriterOptions { Strings = ExcelStrings.Inline, CompressionLevel = CompressionLevel.NoCompression, Sheets = new ExcelSheetOptions { AutoFit = autoFit } };
		var workbook = ExcelWorkbookWriter.Create(stream, options);
		var writer = workbook.AddSheet("Long");
		for (var r = 0; r < rows; r++)
		{
			// Past the rows held: the header and the records auto-fit measures, and the one after.
			if (r == Math.Max(rows / 8, autoFit + 2))
			{
				allocated = AllocatedBytes();
			}

			foreach (var text in texts)
			{
				writer.WriteField(text);
			}

			await Written.EndRecordAsync(writer, async);
			lag = Math.Max(lag, ((r + 1) * rowBytes) - stream.Count);
		}

		allocated = AllocatedBytes() - allocated;
		await Written.DisposeAsync(writer, async);
		if (async)
		{
			await workbook.DisposeAsync();
		}
		else
		{
			workbook.Dispose();
		}

		output.WriteLine($"{rows} rows of {rowBytes:N0} bytes of text: at most {lag:N0} bytes behind the stream; {allocated:N0} bytes allocated over the last {rows - (rows / 8)} rows; {stream.Count:N0} bytes in all.");
		Assert.True(stream.Count >= rows * rowBytes, $"{stream.Count:N0} bytes reached the stream, of {rows * rowBytes:N0}");

		// A flush (64 KiB), a record, the records held for their widths, and the zip's buffers, far from the 32 MiB that
		// holding the rows would take.
		Assert.True(lag <= SheetSink.FlushSize + ((2 + autoFit) * rowBytes) + MiB, $"{lag:N0} bytes behind");
#if NET
		if (!async)
		{
			Assert.True(allocated < MiB / 4, $"{allocated:N0} bytes allocated over the last rows");
		}
#endif
	}

	/// <summary>
	/// A sheet of long inline cells, four a row, written serially at <see cref="ExcelWriterOptions.CompressionThreads"/> 4,
	/// so that it is deflated in chunks of 1 MB on the stage's threads, which on net8.0 and net10.0 deflate a chunk only once
	/// the stage is full (<see cref="ChunkGate"/>), so that the writer is always held at the stage's bound, however fast
	/// either runs. What has been written but hasn't reached the stream, counted in XML (the stream inflates it,
	/// <see cref="InflatingStream"/>), stays within the sink's flush and a record, and what the stage may hold
	/// (<see cref="StageBound"/>), with <see cref="Slack"/>; and the sheet is at least four times that. On net8.0 and
	/// net10.0 the lag reaches nearly half of the stage's bound, so that the stage held the writer back. Every buffer,
	/// segment and stage thread is released once the workbook is disposed.
	/// </summary>
	/// <param name="async">Whether to write asynchronously.</param>
	/// <returns>A task that completes when the test is done.</returns>
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StreamsLongInlineCellsInChunksInABoundedBuffer(bool async)
	{
		// Four cells a row, each of 38,911 bytes of text: 320 rows, 50 MB, at 4 threads.
		const int cells = 4;
		var rows = 80 * StageThreadsAtMost;
		var texts = LongTexts(2 * cells, 11);
		var stream = new InflatingStream();
		var options = new ExcelWriterOptions { Strings = ExcelStrings.Inline, CompressionThreads = 4, Sheets = new ExcelSheetOptions { AutoFit = 0 } };
		var workbook = ExcelWorkbookWriter.Create(stream, options);
		var gate = new ChunkGate(workbook);
		var inflated = new long[rows];
		var writer = workbook.AddSheet("Long");
		for (var r = 0; r < rows; r++)
		{
			for (var c = 0; c < cells; c++)
			{
				writer.WriteField(texts[((r * cells) + c) % texts.Length]);
			}

			gate.Hand(cells * LongTextBytes);
			await Written.EndRecordAsync(writer, async);
			inflated[r] = stream.Inflated;
		}

		gate.Open();
		await Written.DisposeAsync(writer, async);
		await DisposeAsync(workbook, async);

		AssertInflated(stream, rows * cells);
		var rowBytes = RowBytes(stream, rows, cells);
		var lag = Enumerable.Range(0, rows).Max(r => ((r + 1) * rowBytes) - inflated[r]);
		var threads = StageThreads(gate);
		var bound = SheetSink.FlushSize + rowBytes + StageBound(threads, SheetSink.FlushSize + rowBytes) + Slack;
		output.WriteLine($"{rows} rows of {rowBytes:N0} bytes of XML at {threads} threads: at most {lag:N0} bytes behind the stream, within {bound:N0}; {rows * rowBytes:N0} bytes of XML, {stream.Count:N0} written.");
		Assert.True(rows * rowBytes >= 4 * bound, $"The sheet's {rows * rowBytes:N0} bytes of XML aren't four times the bound, {bound:N0}.");
		Assert.True(lag <= bound, $"{lag:N0} bytes behind, past {bound:N0}");
		AssertHeldBack(lag, threads);
		AssertReleased(workbook, gate);
	}

	/// <summary>
	/// A sheet of long inline cells, one a row, written by <see cref="CsvWriter.ParallelWriteRecords{T}(IEnumerable{T}, int)"/>
	/// or <see cref="CsvWriter.ParallelWrite{T}(IEnumerable{T}, Action{CsvWriter, T}, int)"/> at 4, or their asynchronous
	/// forms, from a sequence that notes what has reached the stream as each item is taken (<see cref="Taken"/>); the sheet is
	/// deflated in chunks on the write's threads, a chunk only once the stage is full on net8.0 and net10.0
	/// (<see cref="ChunkGate"/>). What has been taken but hasn't reached the stream, counted in XML
	/// (<see cref="InflatingStream"/>), stays within what core's ring of batches holds, 4 batches a worker, and the sink's
	/// flush, a record and the stage's bound (<see cref="StageBound"/>), with <see cref="Slack"/>. The ring's batches have 64
	/// items each until the first one's output is known (core's <c>BatchSize</c>), then as many as make 128 KiB (one at
	/// least): from the item after the first ring of 64-item batches and a ring of the others, the tighter bound holds, and
	/// the sheet's XML after it is at least four times that. On net8.0 and net10.0 the lag there reaches nearly half of the
	/// stage's bound, so that the stage held the write back. Every buffer, segment and stage thread is released once the
	/// workbook is disposed.
	/// </summary>
	/// <param name="callback">Whether to write with the callback method, <see cref="CsvWriter.ParallelWrite{T}(IEnumerable{T}, Action{CsvWriter, T}, int)"/>, rather than the records'.</param>
	/// <param name="async">Whether to write asynchronously.</param>
	/// <returns>A task that completes when the test is done.</returns>
	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task WritesLongInlineCellsInParallelInABoundedBuffer(bool callback, bool async)
	{
		const int degree = 4;
		var slots = RingSlotsPerWorker * degree;
		var batch = Math.Max(1, BatchBytes / LongTextBytes);

		// The header and a first record written serially, then a ring of batches of 64 items and a ring of the others.
		var steadyFrom = 2 + (slots * FirstBatchItems) + (slots * batch);

		// One cell of 38,911 bytes of text a row: 2,610 rows, 100 MB, at 4 threads, 60 MB of it after the first rings.
		var rows = steadyFrom + (384 * StageThreadsAtMost);
		var texts = LongTexts(8, 12);
		var stream = new InflatingStream();
		var options = new ExcelWriterOptions { Strings = ExcelStrings.Inline, Sheets = new ExcelSheetOptions { AutoFit = 0 } };
		var workbook = ExcelWorkbookWriter.Create(stream, options);
		var gate = new ChunkGate(workbook);
		var inflated = new long[rows];
		var items = Taken(rows, texts, stream, inflated, gate);
		if (callback)
		{
			var writer = workbook.AddSheet("Long");
			writer.WriteField("Text");
			await Written.EndRecordAsync(writer, async);
			if (async)
			{
				await writer.ParallelWriteAsync(items, WriteText, degree);
			}
			else
			{
				writer.ParallelWrite(items, WriteText, degree);
			}

			await Written.DisposeAsync(writer, async);
		}
		else
		{
			var writer = workbook.AddSheet<LongTextRecord>("Long");
			var records = items.Select(t => new LongTextRecord { Text = t });
			if (async)
			{
				await writer.ParallelWriteRecordsAsync(records, degree);
			}
			else
			{
				writer.ParallelWriteRecords(records, degree);
			}

			await Written.DisposeAsync(writer, async);
		}

		await DisposeAsync(workbook, async);

		AssertInflated(stream, rows);
		var rowBytes = RowBytes(stream, rows, 1);
		var firstLag = Enumerable.Range(0, steadyFrom).Max(i => (i * rowBytes) - inflated[i]);
		var steadyLag = Enumerable.Range(steadyFrom, rows - steadyFrom).Max(i => (i * rowBytes) - inflated[i]);
		var threads = StageThreads(gate);
		var sink = SheetSink.FlushSize + rowBytes;
		var firstBound = (slots * FirstBatchItems * rowBytes) + sink + StageBound(threads, FirstBatchItems * rowBytes) + Slack;
		var steadyBound = (slots * batch * rowBytes) + sink + StageBound(threads, Math.Max(sink, batch * rowBytes)) + Slack;
		output.WriteLine($"{rows} rows of {rowBytes:N0} bytes of XML at {threads} threads, batches of {batch} from row {steadyFrom}: at most {firstLag:N0} bytes behind the stream before, within {firstBound:N0}, and {steadyLag:N0} after, within {steadyBound:N0}; {rows * rowBytes:N0} bytes of XML, {stream.Count:N0} written.");
		Assert.True((rows - steadyFrom) * rowBytes >= 4 * steadyBound, $"The sheet's {(rows - steadyFrom) * rowBytes:N0} bytes of XML after the first rings aren't four times the bound, {steadyBound:N0}.");
		Assert.True(firstLag <= firstBound, $"{firstLag:N0} bytes behind in the first rings, past {firstBound:N0}");
		Assert.True(steadyLag <= steadyBound, $"{steadyLag:N0} bytes behind after the first rings, past {steadyBound:N0}");
		AssertHeldBack(steadyLag, threads);
		AssertReleased(workbook, gate);
	}

	[Fact]
	public void KeepsAMillionDistinctSharedStringsInTheArena()
	{
		var table = new SharedStringTable();
		var item = new byte[32];
		long bytes = 0;
		var allocated = AllocatedBytes();
		for (var i = 0; i < Strings; i++)
		{
			var length = Item(i, item);
			if (table.IndexOf(item.AsSpan(0, length)) != i)
			{
				Assert.Fail($"String {i} has the index {table.IndexOf(item.AsSpan(0, length))}");
			}

			bytes += length;
		}

		allocated = AllocatedBytes() - allocated;
		output.WriteLine($"{Strings:N0} strings of {bytes:N0} bytes: the table holds {table.MemorySize:N0} bytes; growing it allocated {allocated:N0}.");
		Assert.Equal(Strings, table.Count);
		Assert.True(table.MemorySize <= (2 * bytes) + (32L * Strings), $"{table.MemorySize:N0} bytes for {bytes:N0} bytes of strings");
#if NET
		Assert.True(allocated <= (2 * table.MemorySize) + (64 << 10), $"{allocated:N0} bytes allocated for a table of {table.MemorySize:N0}");
#endif

		for (var i = 0; i < Strings; i += 99_991)
		{
			var length = Item(i, item);
			Assert.True(table[i].SequenceEqual(item.AsSpan(0, length)));
		}
	}

	[Fact]
	public void WritesAMillionDistinctSharedStringsInTheTablesMemory()
	{
		// The table the workbook's strings make, built alongside: the sink keeps each string's <t> element in it.
		var twin = new SharedStringTable();
		var item = new byte[32];
		long bytes = 0;
		for (var i = 0; i < Strings; i++)
		{
			var length = Item(i, item);
			twin.IndexOf(item.AsSpan(0, length));
			bytes += length;
		}

		var stream = new CountingStream();
		var allocated = AllocatedBytes();
		// Without auto-fit, whose 100 held records of 1,000 cells would add their own buffers.
		var options = new ExcelWriterOptions { Strings = ExcelStrings.Shared, Csv = new CsvWriterOptions { HasHeader = false }, Sheets = new ExcelSheetOptions { AutoFit = 0 } };
		using (var workbook = ExcelWorkbookWriter.Create(stream, options))
		{
			using var writer = workbook.AddSheet("Strings");
			var text = new byte[16];
			text[0] = (byte)'s';
			for (var i = 0; i < Strings; i++)
			{
				Utf8Formatter.TryFormat(i, text.AsSpan(1), out var digits);
				writer.WriteField(new ReadOnlySpan<byte>(text, 0, 1 + digits));
				if (i % 1000 == 999)
				{
					writer.EndRecord();
				}
			}
		}

		allocated = AllocatedBytes() - allocated;
		output.WriteLine($"{Strings:N0} shared strings ({bytes:N0} bytes of XML, a table of {twin.MemorySize:N0}): {stream.Count:N0} bytes written, {allocated:N0} allocated.");
		Assert.Equal(Strings, twin.Count);
#if NET
		// The table's growth, and the writer's buffers and zip, which don't grow with the strings.
		Assert.True(allocated <= (2 * twin.MemorySize) + (8 * MiB), $"{allocated:N0} bytes allocated for a table of {twin.MemorySize:N0}");
#endif
	}

	/// <summary>A string's <c>t</c> element as the sink keeps it: <c>&lt;t&gt;s</c>, the number, <c>&lt;/t&gt;</c>.</summary>
	/// <param name="number">The string's number.</param>
	/// <param name="item">Where it goes.</param>
	/// <returns>Its length.</returns>
	private static int Item(int number, byte[] item)
	{
		"<t>s"u8.CopyTo(item);
		Utf8Formatter.TryFormat(number, item.AsSpan(4), out var digits);
		"</t>"u8.CopyTo(item.AsSpan(4 + digits));

		return 8 + digits;
	}

	/// <summary>The bytes this thread has allocated, on .NET; 0 on .NET Framework, which doesn't count them.</summary>
	/// <returns>The bytes.</returns>
	private static long AllocatedBytes()
	{
#if NET
		return GC.GetAllocatedBytesForCurrentThread();
#else
		return 0;
#endif
	}

	/// <summary>
	/// Distinct texts of 32,767 characters and <see cref="LongTextBytes"/> bytes of XML each: random letters and digits, and
	/// <see cref="Specials"/> euro signs, ampersands and CRs among them at random, but for the first and last characters, so
	/// that no text starts or ends with white space. Random text gives deflate few matches, so that a deflater emits its
	/// blocks as it goes and holds little, and a text's XML is past deflate's window, so that a cell matches none before it.
	/// </summary>
	/// <param name="count">The number of texts.</param>
	/// <param name="seed">The seed of their random characters.</param>
	/// <returns>The texts.</returns>
	private static string[] LongTexts(int count, int seed)
	{
		const string alphanumerics = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
		var random = new Random(seed);
		var texts = new string[count];
		for (var t = 0; t < count; t++)
		{
			var chars = new char[MaxCell];
			for (var i = 0; i < chars.Length; i++)
			{
				chars[i] = alphanumerics[random.Next(alphanumerics.Length)];
			}

			for (var i = 0; i < Specials; i++)
			{
				chars[1 + i] = (char)0x20AC;
				chars[1 + Specials + i] = '&';
				chars[1 + (2 * Specials) + i] = (char)0x0D;
			}

			// Shuffles all but the first and last characters.
			for (var i = chars.Length - 2; i > 1; i--)
			{
				var j = 1 + random.Next(i);
				(chars[i], chars[j]) = (chars[j], chars[i]);
			}

			texts[t] = new string(chars);
		}

		return texts;
	}

	/// <summary>
	/// A parallel write's items, a long text each, as a sequence that isn't an array or a list, so that core takes them on
	/// the writing thread as it fills its batches: as each is taken, the sheet's XML that has reached the stream is noted,
	/// and its text handed to the gate; once the last is taken, the gate opens.
	/// </summary>
	/// <param name="rows">The number of items.</param>
	/// <param name="texts">The texts, in turn.</param>
	/// <param name="stream">The stream the workbook is written to.</param>
	/// <param name="inflated">Takes, for each item, the XML that had reached the stream as it was taken.</param>
	/// <param name="gate">The gate of the workbook's chunks.</param>
	/// <returns>The items.</returns>
	private static IEnumerable<string> Taken(int rows, string[] texts, InflatingStream stream, long[] inflated, ChunkGate gate)
	{
		for (var i = 0; i < rows; i++)
		{
			inflated[i] = stream.Inflated;
			gate.Hand(LongTextBytes);

			yield return texts[i % texts.Length];
		}

		gate.Open();
	}

	/// <summary>Writes a row of one text and ends its record: the parallel callbacks' write.</summary>
	/// <param name="writer">The writer the callback got: the sheet's, or a worker's.</param>
	/// <param name="text">The text.</param>
	private static void WriteText(CsvWriter writer, string text)
	{
		writer.WriteField(text);
		writer.EndRecord();
	}

	/// <summary>The most threads a workbook's chunked parts deflated on, once it is written; fails unless one was chunked.</summary>
	/// <param name="gate">The gate of its chunks, which recorded the stages its chunked parts made.</param>
	/// <returns>The threads.</returns>
	private static int StageThreads(ChunkGate gate)
	{
		Assert.NotEmpty(gate.Stages);

		return gate.Stages.Max(s => s.Threads);
	}

	/// <summary>
	/// The most XML a chunked part's stage holds between the writer's calls, appended and not yet written: on net8.0 and
	/// net10.0, fewer than <see cref="DeflateSizes.ChunksPerThread"/> chunks of <see cref="DeflateSizes.ChunkSize"/> a
	/// thread cut and not yet written (as many make the writer wait for the oldest before it returns), and the chunk being
	/// filled; on .NET Framework, whose one deflater thread takes each append whole as a chunk, one append fewer than
	/// that many, and what its deflater holds, within <see cref="Slack"/>.
	/// </summary>
	/// <param name="threads">The stage's threads (<see cref="DeflateStage.Threads"/>).</param>
	/// <param name="append">The most XML an append hands the stage: a flush of the sink, or a parallel write's batch.</param>
	/// <returns>The bytes.</returns>
	private static long StageBound(int threads, long append)
	{
#if NET
		return (long)DeflateSizes.ChunksPerThread * threads * DeflateSizes.ChunkSize;
#else
		return ((DeflateSizes.ChunksPerThread * threads) - 1) * append;
#endif
	}

	/// <summary>
	/// The XML of a row of long texts, from the sheet's: its texts' bytes, and the rest of the sheet's XML (the row's tags,
	/// and its share of the sheet's start, header and end) spread over the rows.
	/// </summary>
	/// <param name="stream">The stream the workbook was written to, disposed.</param>
	/// <param name="rows">The rows of long texts.</param>
	/// <param name="cells">The long texts a row.</param>
	/// <returns>The bytes.</returns>
	private static long RowBytes(InflatingStream stream, int rows, int cells)
	{
		var text = (long)rows * cells * LongTextBytes;

		return ((long)cells * LongTextBytes) + ((stream.Inflated - text) / rows);
	}

	/// <summary>Fails unless the stream inflated its first entry, the sheet, without an error, and every long text is in it.</summary>
	/// <param name="stream">The stream the workbook was written to, disposed.</param>
	/// <param name="texts">The long texts written.</param>
	private static void AssertInflated(InflatingStream stream, int texts)
	{
		Assert.Null(stream.Error);
		Assert.Equal("xl/worksheets/sheet1.xml", stream.EntryName);
		Assert.True(stream.Inflated >= (long)texts * LongTextBytes, $"{stream.Inflated:N0} bytes of the sheet's XML inflated, of {(long)texts * LongTextBytes:N0} bytes of text.");
	}

	/// <summary>
	/// On net8.0 and net10.0, fails unless the lag reached half of what the stage may hold (<see cref="StageBound"/>) but
	/// half a chunk: the gate (<see cref="ChunkGate"/>) lets chunk <c>s</c> deflate only once <c>s + 2 × threads - 1</c>
	/// chunks of XML were handed to the writer, so that after any chunk is written at least <c>2 × threads - 2</c> chunks are
	/// behind the stream, however fast or slow the writer and the threads run. Checks nothing on .NET Framework, whose
	/// deflater isn't gated.
	/// </summary>
	/// <param name="lag">The most XML written that hadn't reached the stream.</param>
	/// <param name="threads">The stage's threads.</param>
	private static void AssertHeldBack(long lag, int threads)
	{
#if NET
		var least = ((long)threads * DeflateSizes.ChunkSize) - (DeflateSizes.ChunkSize / 2);
		Assert.True(lag >= least, $"{lag:N0} bytes behind at most, below {least:N0} for a stage of {threads} threads: the stage didn't hold the writer back.");
#endif
	}

	/// <summary>
	/// Fails unless a workbook's zip writer returned every buffer and segment it took, its stages' threads have all ended,
	/// and no chunk waited at its gate past <see cref="GateLimit"/>.
	/// </summary>
	/// <param name="workbook">The workbook's writer, disposed.</param>
	/// <param name="gate">The gate of its chunks, which recorded the stages its chunked parts made.</param>
	private static void AssertReleased(ExcelWorkbookWriter workbook, ChunkGate gate)
	{
		Assert.False(gate.TimedOut, $"{gate.TimeoutMessage}: the gate is wrong.");
		Assert.Equal((0, 0), (workbook.Package.Zip.RentedBuffers, workbook.Package.Zip.HeldSegments));
		Assert.All(gate.Stages.SelectMany(s => ((ThreadedDeflateStage)s).StartedThreads()), t => Assert.False(t.IsAlive, $"The stage's thread {t.Name} is alive after the workbook was disposed."));
	}

	/// <summary>Disposes a workbook's writer as the mode says.</summary>
	/// <param name="workbook">The writer.</param>
	/// <param name="async">Whether to dispose it asynchronously.</param>
	/// <returns>A task that completes when it is disposed.</returns>
	private static async Task DisposeAsync(ExcelWorkbookWriter workbook, bool async)
	{
		if (async)
		{
			await workbook.DisposeAsync();
		}
		else
		{
			workbook.Dispose();
		}
	}

	/// <summary>A stream that counts the bytes written to it and drops them, and can't seek, as a network stream can't.</summary>
	private sealed class CountingStream : Stream
	{
		/// <summary>The bytes written.</summary>
		public long Count { get; private set; }

		/// <inheritdoc/>
		public override bool CanRead => false;

		/// <inheritdoc/>
		public override bool CanSeek => false;

		/// <inheritdoc/>
		public override bool CanWrite => true;

		/// <inheritdoc/>
		public override long Length => throw new NotSupportedException();

		/// <inheritdoc/>
		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		/// <inheritdoc/>
		public override void Flush()
		{
		}

		/// <inheritdoc/>
		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override void SetLength(long value) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override void Write(byte[] buffer, int offset, int count) => Count += count;

#if NET
		/// <inheritdoc/>
		public override void Write(ReadOnlySpan<byte> buffer) => Count += buffer.Length;
#endif

		/// <inheritdoc/>
		public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
		{
			Count += count;

			return Task.CompletedTask;
		}
	}

	/// <summary>
	/// Records the deflate stages a workbook's chunked parts make, and on net8.0 and net10.0 gates each chunk's deflate
	/// (<see cref="ThreadedDeflateStage.BeforeDeflate"/>), on its stage's thread: chunk <c>s</c> waits until its stage is
	/// full (<see cref="DeflateStage.MustWait"/>: the writer waits for its oldest chunk, or is about to) and the test has
	/// handed the writer <c>s + ChunksPerThread × threads - 1</c> chunks' worth of text, or until the test has handed it
	/// everything (<see cref="Open"/>). So the stage's threads run only while the writer is held at the stage's bound, and
	/// what the writer holds is that bound, whichever is faster: a stage that never filled, or didn't bound its chunks,
	/// would deflate nothing until the end, and its lag would be the sheet's. It doesn't deadlock: the writer waits only
	/// with the stage full, its oldest chunk <c>s</c> and the <c>ChunksPerThread × threads - 1</c> after it cut, so it has
	/// been handed more than <c>s + ChunksPerThread × threads - 1</c> chunks (the text handed falls short of the XML by
	/// the rows' tags, far less than a chunk). A gate polls every millisecond, and goes on once the test has handed nothing
	/// more for <see cref="GateLimit"/>, noting it (<see cref="TimedOut"/>, <see cref="TimeoutMessage"/>), and from then on
	/// every gate is open. Set before the first part.
	/// </summary>
	private sealed class ChunkGate
	{
		/// <summary>The stages made, in order.</summary>
		private readonly List<DeflateStage> stages = [];

		/// <summary>The input a chunk takes: the workbook's chunk size.</summary>
		private readonly long chunkSize;

		/// <summary>The bytes of text handed to the writer so far.</summary>
		private long handed;

		/// <summary>Whether every byte has been handed, so that every chunk may deflate.</summary>
		private volatile bool open;

		/// <summary>Whether a chunk waited past <see cref="GateLimit"/> with nothing more handed.</summary>
		private volatile bool timedOut;

		/// <summary>How the chunk that timed out waited, for the failure's message; <see langword="null"/> while none has.</summary>
		private volatile string? timeout;

		/// <summary>Gates a workbook's chunks, before its first part.</summary>
		/// <param name="workbook">The workbook's writer.</param>
		public ChunkGate(ExcelWorkbookWriter workbook)
		{
			chunkSize = workbook.ChunkSize;
			workbook.Package.Zip.StageCreated = stage =>
			{
				lock (stages)
				{
					stages.Add(stage);
				}

#if NET
				((ThreadedDeflateStage)stage).BeforeDeflate = sequence => Wait(stage, sequence);
#endif
			};
		}

		/// <summary>The stages the workbook's chunked parts made.</summary>
		public List<DeflateStage> Stages => stages;

		/// <summary>Whether a chunk waited past <see cref="GateLimit"/> with nothing more handed, which only a wrong gate does.</summary>
		public bool TimedOut => timedOut;

		/// <summary>How the chunk that timed out waited: its sequence number, how long, and the gate's state; <see langword="null"/> while none has.</summary>
		public string? TimeoutMessage => timeout;

		/// <summary>Counts text handed to the writer: before the call that takes it.</summary>
		/// <param name="bytes">The text's bytes of XML.</param>
		public void Hand(long bytes) => Interlocked.Add(ref handed, bytes);

		/// <summary>Lets every chunk deflate: every byte has been handed, and the parts close.</summary>
		public void Open() => open = true;

		/// <summary>
		/// Waits on a stage's thread until chunk <paramref name="sequence"/> may deflate. It reads the stage's
		/// <see cref="DeflateStage.MustWait"/> without the stage's lock, a count the writing thread changes: a stale read
		/// only puts the chunk off to the next poll, while the writer waits with the count fixed. The limit counts from the
		/// last change of the text handed: while the writer takes items it isn't held, however slowly it runs, and a wrong
		/// gate holds it with nothing more handed. Once a chunk has timed out, every gate is open, so that a wrong gate
		/// costs the test <see cref="GateLimit"/> once rather than for each chunk.
		/// </summary>
		/// <param name="stage">The stage.</param>
		/// <param name="sequence">The chunk's sequence number.</param>
		private void Wait(DeflateStage stage, long sequence)
		{
			var waited = Stopwatch.StartNew();
			var still = Stopwatch.StartNew();
			var seen = Interlocked.Read(ref handed);
			while (!open && !timedOut)
			{
				var now = Interlocked.Read(ref handed);
				var needed = (sequence + (DeflateSizes.ChunksPerThread * stage.Threads) - 1) * chunkSize;
				var full = stage.MustWait;
				if (full && now >= needed)
				{
					return;
				}

				if (now != seen)
				{
					seen = now;
					still.Restart();
				}
				else if (still.Elapsed > GateLimit)
				{
					timeout = $"Chunk {sequence} waited at its gate {waited.Elapsed.TotalSeconds:N1} seconds, the last {GateLimit.TotalSeconds} with nothing more handed ({now:N0} bytes, of {needed:N0}; the stage {(full ? "full" : "not full")}, at {stage.Threads} threads)";
					timedOut = true;

					return;
				}

				Thread.Sleep(1);
			}
		}
	}

	/// <summary>
	/// A stream that can't seek, as a network stream can't, which counts the bytes written to it and drops them, but first
	/// inflates the package's first entry, a sheet, so that the XML of it that has reached the stream is known as it is
	/// written (<see cref="Inflated"/>). The entry's local header is read (its signature, method, name and extra field), and
	/// its data, raw deflate, is inflated on a thread of the stream's own until its final block. Each write returns once the
	/// thread has read every byte of the entry written so far and waits for more, so that <see cref="Inflated"/> is all the
	/// XML they hold but at most one of the thread's reads (<see cref="ReadSize"/>, which .NET Framework's inflater fills
	/// before it returns). Disposing it ends the thread.
	/// </summary>
	private sealed class InflatingStream : Stream
	{
		/// <summary>The bytes the thread inflates into at a time: the most XML <see cref="Inflated"/> may lack between writes.</summary>
		public const int ReadSize = 64 * 1024;

		/// <summary>The bytes of a local header before its name.</summary>
		private const int HeaderSize = 30;

		/// <summary>The lock of the data waiting for the thread, and of the thread's state.</summary>
		private readonly object gate = new();

		/// <summary>The entry's data written and not yet read by the thread, in order.</summary>
		private readonly Queue<byte[]> unread = new();

		/// <summary>The entry's local header as it arrives: its 30 bytes, then its name and extra field.</summary>
		private readonly List<byte> header = [];

		/// <summary>The thread that inflates the entry's data.</summary>
		private readonly Thread thread;

		/// <summary>The bytes of the first array of <see cref="unread"/> the thread has read.</summary>
		private int readOfFirst;

		/// <summary>The bytes of the entry's name, once its header's first 30 bytes have arrived.</summary>
		private int nameLength;

		/// <summary>The bytes of the local header with its name and extra field, once its first 30 bytes have arrived; 0 before.</summary>
		private int headerLength;

		/// <summary>Whether the thread waits for data, having read all that was written.</summary>
		private bool idle;

		/// <summary>Whether the thread has ended: the entry's final block inflated, or a failure.</summary>
		private bool ended;

		/// <summary>Whether the stream is disposed, so that the thread's next read ends its data.</summary>
		private bool closed;

		/// <summary>The bytes inflated.</summary>
		private long inflated;

		/// <summary>Creates the stream, and starts its thread, which waits for the entry's data.</summary>
		public InflatingStream()
		{
			thread = new Thread(Inflate) { IsBackground = true, Name = "Inflating test stream" };
			thread.Start();
		}

		/// <summary>The bytes written.</summary>
		public long Count { get; private set; }

		/// <summary>The bytes of the first entry's data inflated so far: the sheet's XML that has reached the stream.</summary>
		public long Inflated => Interlocked.Read(ref inflated);

		/// <summary>The first entry's name, once its header has arrived; <see langword="null"/> before.</summary>
		public string? EntryName { get; private set; }

		/// <summary>The exception that ended the thread's inflate, or <see langword="null"/>: read once the stream is disposed.</summary>
		public Exception? Error { get; private set; }

		/// <inheritdoc/>
		public override bool CanRead => false;

		/// <inheritdoc/>
		public override bool CanSeek => false;

		/// <inheritdoc/>
		public override bool CanWrite => true;

		/// <inheritdoc/>
		public override long Length => throw new NotSupportedException();

		/// <inheritdoc/>
		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		/// <inheritdoc/>
		public override void Flush()
		{
		}

		/// <inheritdoc/>
		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override void SetLength(long value) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override void Write(byte[] buffer, int offset, int count) => Take(new ReadOnlySpan<byte>(buffer, offset, count));

#if NET
		/// <inheritdoc/>
		public override void Write(ReadOnlySpan<byte> buffer) => Take(buffer);

		/// <inheritdoc/>
		public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
		{
			Take(buffer.Span);

			return default;
		}
#endif

		/// <inheritdoc/>
		public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
		{
			Take(new ReadOnlySpan<byte>(buffer, offset, count));

			return Task.CompletedTask;
		}

		/// <summary>
		/// Gives the thread's inflater the entry's data written, in order, waiting while there is none (and the writer waits
		/// for the thread to want more): on the thread.
		/// </summary>
		/// <param name="buffer">Where the data goes.</param>
		/// <param name="offset">The first byte.</param>
		/// <param name="count">The most bytes.</param>
		/// <returns>The bytes given; 0 once the stream is disposed and every byte written given.</returns>
		public int Give(byte[] buffer, int offset, int count)
		{
			lock (gate)
			{
				while (unread.Count == 0 && !closed)
				{
					idle = true;
					Monitor.PulseAll(gate);
					Monitor.Wait(gate);
				}

				idle = false;
				if (unread.Count == 0)
				{
					return 0;
				}

				var first = unread.Peek();
				var n = Math.Min(count, first.Length - readOfFirst);
				Buffer.BlockCopy(first, readOfFirst, buffer, offset, n);
				readOfFirst += n;
				if (readOfFirst == first.Length)
				{
					unread.Dequeue();
					readOfFirst = 0;
				}

				return n;
			}
		}

		/// <summary>Ends the thread's data, and waits for the thread to end.</summary>
		/// <param name="disposing">Whether it is disposed rather than finalized.</param>
		protected override void Dispose(bool disposing)
		{
			if (disposing)
			{
				lock (gate)
				{
					closed = true;
					Monitor.PulseAll(gate);
				}

				thread.Join();
			}

			base.Dispose(disposing);
		}

		/// <summary>Counts bytes written, reads the first entry's local header from them, and hands its data to the thread.</summary>
		/// <param name="bytes">The bytes.</param>
		private void Take(ReadOnlySpan<byte> bytes)
		{
			Count += bytes.Length;
			while (!bytes.IsEmpty && (headerLength == 0 || header.Count < headerLength))
			{
				header.Add(bytes[0]);
				bytes = bytes.Slice(1);
				if (header.Count == HeaderSize)
				{
					headerLength = ReadHeader();
				}

				if (headerLength > 0 && header.Count == HeaderSize + nameLength)
				{
					EntryName = Encoding.ASCII.GetString([.. header], HeaderSize, nameLength);
				}
			}

			if (!bytes.IsEmpty)
			{
				Feed(bytes);
			}
		}

		/// <summary>Reads the local header's first 30 bytes: a deflated entry's, with its name's and extra field's lengths.</summary>
		/// <returns>The length of the header, its name and extra field.</returns>
		/// <exception cref="InvalidDataException">They aren't a deflated entry's local header.</exception>
		private int ReadHeader()
		{
			if (UInt16At(0) != 0x4B50 || UInt16At(2) != 0x0403 || UInt16At(8) != 8)
			{
				throw new InvalidDataException("The package's first bytes aren't a deflated entry's local header.");
			}

			nameLength = UInt16At(26);

			return HeaderSize + nameLength + UInt16At(28);
		}

		/// <summary>A little-endian 16-bit field of the local header.</summary>
		/// <param name="at">Its offset.</param>
		/// <returns>Its value.</returns>
		private int UInt16At(int at) => header[at] | (header[at + 1] << 8);

		/// <summary>Hands the entry's data to the thread, and waits until it has read every byte written and wants more, or has ended.</summary>
		/// <param name="bytes">The data.</param>
		private void Feed(ReadOnlySpan<byte> bytes)
		{
			lock (gate)
			{
				if (ended)
				{
					return;
				}

				unread.Enqueue(bytes.ToArray());
				Monitor.PulseAll(gate);
				while (!ended && !(idle && unread.Count == 0))
				{
					Monitor.Wait(gate);
				}
			}
		}

		/// <summary>The thread: inflates the entry's data as it comes, counting the bytes, until its final block or a failure.</summary>
		private void Inflate()
		{
			try
			{
				using var deflate = new DeflateStream(new Pipe(this), CompressionMode.Decompress);
				var buffer = new byte[ReadSize];
				while (true)
				{
					var n = deflate.Read(buffer, 0, buffer.Length);
					if (n == 0)
					{
						break;
					}

					Interlocked.Add(ref inflated, n);
				}
			}
			catch (Exception e)
			{
				Error = e;
			}
			finally
			{
				lock (gate)
				{
					ended = true;
					Monitor.PulseAll(gate);
				}
			}
		}
	}

	/// <summary>The data side of an <see cref="InflatingStream"/>, which its thread's inflater reads (<see cref="InflatingStream.Give"/>).</summary>
	/// <param name="owner">The stream.</param>
	private sealed class Pipe(InflatingStream owner) : Stream
	{
		/// <inheritdoc/>
		public override bool CanRead => true;

		/// <inheritdoc/>
		public override bool CanSeek => false;

		/// <inheritdoc/>
		public override bool CanWrite => false;

		/// <inheritdoc/>
		public override long Length => throw new NotSupportedException();

		/// <inheritdoc/>
		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		/// <inheritdoc/>
		public override void Flush()
		{
		}

		/// <inheritdoc/>
		public override int Read(byte[] buffer, int offset, int count) => owner.Give(buffer, offset, count);

		/// <inheritdoc/>
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override void SetLength(long value) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}
}
