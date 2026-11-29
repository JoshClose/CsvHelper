using System.IO.Compression;
using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Package;
using Xunit.Abstractions;

namespace CsvHelper.Excel.Tests.Writing;

/// <summary>
/// A stream that fails under a workbook of <see cref="ExcelRowLimit.NewSheet"/>, whose sheets close as the next ones start:
/// at every write, closes too, the stream's own exception is the one that comes out of a <c>using</c> or
/// <c>await using</c> block, and a sheet's writer disposed after it, still holding the sheet's entry its failed close
/// closed, doesn't replace it. Under that, a closed entry of a faulted zip writer takes every kind of write and writes
/// nothing and throws nothing, and a closed entry of a writer that isn't faulted refuses each with
/// <see cref="ObjectDisposedException"/>.
/// </summary>
/// <param name="output">Shows where the failures surfaced.</param>
public class FaultedEntryTests(ITestOutputHelper output)
{
	/// <summary>The records of a sweep's workbook: five sheets of <see cref="SheetRows"/> rows, and a sixth of the rest.</summary>
	private const int Records = 1_000;

	/// <summary>The rows a sheet of the sweep holds, its header's included, before the next sheet starts.</summary>
	private const int SheetRows = 200;

	/// <summary>Deflated on the writing thread, deflated in chunks on 4 threads, and stored; with a stream that seeks and one that doesn't; synchronously and asynchronously.</summary>
	/// <returns>The cases.</returns>
	public static TheoryData<string, bool, bool> Sweeps()
	{
		var data = new TheoryData<string, bool, bool>();
		foreach (var compression in new[] { "deflated", "chunked", "stored" })
		{
			foreach (var seekable in new[] { false, true })
			{
				data.Add(compression, seekable, false);
				data.Add(compression, seekable, true);
			}
		}

		return data;
	}

	/// <summary>
	/// A workbook of <see cref="ExcelRowLimit.NewSheet"/> sheets, links in each (so that parts follow each sheet), written in
	/// a <c>using</c> or <c>await using</c> block to a stream that fails at each of its writes in turn: the stream's own
	/// exception comes out of the block, and nothing replaces it; the writer tries no write after the one that failed; the
	/// stream is disposed; and every buffer and segment returns. Some of the failures are in the call, as a full sheet's
	/// entry closes and the parts after it are written, and the sheet's writer is disposed then with the entry it held.
	/// </summary>
	/// <param name="compression">How the parts are written: <c>deflated</c> on the writing thread, <c>chunked</c> on 4 threads, or <c>stored</c>.</param>
	/// <param name="seekable">Whether the stream seeks.</param>
	/// <param name="async">Whether to write and dispose asynchronously.</param>
	/// <returns>A task that completes when the test is done.</returns>
	[Theory]
	[MemberData(nameof(Sweeps))]
	public async Task SurfacesTheStreamsExceptionAtEveryWriteOfNewSheets(string compression, bool seekable, bool async)
	{
		var records = ParallelWrites.Orders(Records);
		var options = new ExcelWriterOptions
		{
			RowLimit = ExcelRowLimit.NewSheet,
			Links = ExcelLinks.Web,
			CompressionLevel = compression == "stored" ? CompressionLevel.NoCompression : CompressionLevel.Fastest,
			CompressionThreads = compression == "chunked" ? 4 : 1,
		};
		var plain = new ZipTestStream(seekable);
		Assert.Null(await WriteAsync(plain, records, options, async));
		var inCall = 0;
		var failures = new List<string>();
		for (var failAt = 1; failAt <= plain.Attempts; failAt++)
		{
			var stream = new ZipTestStream(seekable) { FailAt = failAt };
			var caught = await WriteAsync(stream, records, options, async);
			if (caught is null || !ReferenceEquals(caught.Error, stream.Failure))
			{
				failures.Add($"Failing at write {failAt} of {plain.Attempts}, the block threw {(caught is null ? "nothing" : caught.Error.ToString())}");
			}
			else if (stream.Attempts != failAt || !stream.Disposed)
			{
				failures.Add($"Failing at write {failAt} of {plain.Attempts}, the writer tried {stream.Attempts} writes, and the stream {(stream.Disposed ? "was" : "wasn't")} disposed.");
			}
			else if (caught.InCall)
			{
				inCall++;
			}
		}

		output.WriteLine($"{plain.Attempts} writes; the stream's exception surfaced from the call at {inCall} of them, and from the disposes at the others.");
		Assert.True(failures.Count == 0, string.Join("\n\n", failures));
		Assert.True(inCall > 0, "No failure was in the call, where full sheets close.");
	}

	/// <summary>Closed entries of a faulted writer and of one that isn't, chunked or not.</summary>
	/// <returns>The cases.</returns>
	public static TheoryData<bool, bool> Entries()
	{
		var data = new TheoryData<bool, bool>();
		foreach (var chunked in new[] { false, true })
		{
			data.Add(chunked, false);
			data.Add(chunked, true);
		}

		return data;
	}

	/// <summary>
	/// An entry closed, chunked on 4 threads or not, then written every way an entry is: synchronous and asynchronous
	/// writes of arrays (and of spans and memory on .NET), and appends of a segment and of the empty segment, each
	/// synchronous and asynchronous. When its close failed, so that the writer is faulted, each writes nothing and throws
	/// nothing; when it closed and the writer isn't faulted, each throws <see cref="ObjectDisposedException"/>. Either way
	/// the stream gets no write, and every segment returns.
	/// </summary>
	/// <param name="chunked">Whether the entry is chunked (<see cref="PackageWriter.TakesSegments"/>).</param>
	/// <param name="faulted">Whether the entry's close fails, faulting the writer.</param>
	/// <returns>A task that completes when the test is done.</returns>
	[Theory]
	[MemberData(nameof(Entries))]
	public async Task ThrowsForAClosedEntryOnlyWhileTheWriterIsntFaulted(bool chunked, bool faulted)
	{
		var bytes = ZipPackages.RandomBytes(1_000, 3);
		var stream = new ZipTestStream(false) { FailAt = faulted ? 1 : int.MaxValue };
		var package = new PackageWriter(stream, leaveOpen: true, CompressionLevel.Fastest, chunked ? 4 : 1);
		var entry = await package.OpenPartAsync("a.xml", chunked, false, CancellationToken.None);
		Assert.Equal(chunked, PackageWriter.TakesSegments(entry));
		entry.Write(bytes, 0, bytes.Length);
		var closing = await Record(async () => await PackageWriter.CloseAsync(entry, false));
		if (faulted)
		{
			Assert.Same(stream.Failure, closing);
		}
		else
		{
			Assert.Null(closing);
		}

		Assert.Equal(faulted, package.Zip.Faulted);
		Assert.False(entry.CanWrite);
		var attempts = stream.Attempts;

		foreach (var (way, error) in await WriteEveryWayAsync(entry, bytes))
		{
			if (faulted)
			{
				Assert.True(error is null, $"{way}: {error}");
			}
			else
			{
				Assert.True(error is ObjectDisposedException, $"{way}: {error?.ToString() ?? "nothing thrown"}");
			}
		}

		Assert.Equal(attempts, stream.Attempts);
		Assert.Equal(0, package.Zip.HeldSegments);
	}

	/// <summary>
	/// Writes a workbook of the orders to a stream in a <c>using</c> or <c>await using</c> block, as a caller would: its
	/// sheets of <see cref="SheetRows"/> rows each, in a sheet's writer in a block of its own; and catches what comes out.
	/// Every buffer and segment the package held has returned at the end.
	/// </summary>
	/// <param name="stream">The stream, which the workbook's writer disposes.</param>
	/// <param name="records">The orders.</param>
	/// <param name="options">The options.</param>
	/// <param name="async">Whether to write and dispose asynchronously.</param>
	/// <returns>A task whose result is what came out of the block, and whether the write's call had thrown it; or <see langword="null"/>.</returns>
	private static async Task<Caught?> WriteAsync(ZipTestStream stream, ParallelOrder[] records, ExcelWriterOptions options, bool async)
	{
		var called = false;
		ExcelWorkbookWriter? written = null;
		try
		{
			if (async)
			{
				await using var book = ExcelWorkbookWriter.Create(stream, options);
				written = book;
				book.MaxRows = SheetRows;
				await using var sheet = book.AddSheet<ParallelOrder>("Orders");
				await sheet.WriteRecordsAsync(records);
				called = true;
			}
			else
			{
				using var book = ExcelWorkbookWriter.Create(stream, options);
				written = book;
				book.MaxRows = SheetRows;
				using var sheet = book.AddSheet<ParallelOrder>("Orders");
				sheet.WriteRecords(records);
				called = true;
			}
		}
		catch (Exception e)
		{
			Assert.Equal((0, 0), (written!.Package.Zip.RentedBuffers, written.Package.Zip.HeldSegments));

			return new Caught(e, !called);
		}

		Assert.Equal((0, 0), (written.Package.Zip.RentedBuffers, written.Package.Zip.HeldSegments));

		return null;
	}

	/// <summary>
	/// Writes a closed entry every way an entry is written, catching what each throws: <c>Write</c> and <c>WriteAsync</c> of
	/// an array, of a span and of memory on .NET, and <see cref="PackageWriter.AppendAsync"/> of a segment and of the empty
	/// segment, synchronously and asynchronously.
	/// </summary>
	/// <param name="entry">The entry.</param>
	/// <param name="bytes">Bytes to write: 100 or more.</param>
	/// <returns>A task whose result is each way, and what it threw or <see langword="null"/>.</returns>
	private static async Task<List<(string Way, Exception? Error)>> WriteEveryWayAsync(Stream entry, byte[] bytes)
	{
		var results = new List<(string, Exception?)>
		{
			("Write(byte[])", await Record(() =>
			{
				entry.Write(bytes, 0, 100);

				return Task.CompletedTask;
			})),
			("WriteAsync(byte[])", await Record(() => entry.WriteAsync(bytes, 0, 100))),
		};
#if NET
		results.Add(("Write(span)", await Record(() =>
		{
			entry.Write(new ReadOnlySpan<byte>(bytes, 0, 100));

			return Task.CompletedTask;
		})));
		results.Add(("WriteAsync(memory)", await Record(async () => await entry.WriteAsync(new ReadOnlyMemory<byte>(bytes, 0, 100)))));
#endif
		foreach (var async in new[] { false, true })
		{
			results.Add(($"AppendAsync(segment, async: {async})", await Record(async () => await PackageWriter.AppendAsync(entry, ZipChunkedTests.Segment(bytes, 0, 100), async, CancellationToken.None))));
			results.Add(($"AppendAsync(empty, async: {async})", await Record(async () => await PackageWriter.AppendAsync(entry, default, async, CancellationToken.None))));
		}

		return results;
	}

	/// <summary>Runs an action, catching what it throws.</summary>
	/// <param name="action">The action.</param>
	/// <returns>A task whose result is the exception, or <see langword="null"/>.</returns>
	private static async Task<Exception?> Record(Func<Task> action)
	{
		try
		{
			await action();
		}
		catch (Exception e)
		{
			return e;
		}

		return null;
	}

	/// <summary>What came out of a workbook's <c>using</c> block.</summary>
	/// <param name="Error">The exception.</param>
	/// <param name="InCall">Whether the write's call threw it, rather than a dispose.</param>
	private sealed record Caught(Exception Error, bool InCall);
}
