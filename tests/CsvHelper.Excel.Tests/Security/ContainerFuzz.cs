using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Crypto;
using Xunit.Abstractions;
using Xunit.Sdk;
using static CsvHelper.Excel.Tests.Security.WriterFuzz;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>An input of a seed: what it is, for a failure, and its run, whose result is how it ended, for the run's tally.</summary>
/// <param name="Description">What the input is.</param>
/// <param name="Run">Reads the input; its result is how it ended.</param>
internal sealed record FuzzInput(string Description, Func<Task<string>> Run);

/// <summary>How a workbook read through the public API ended.</summary>
/// <param name="Category">How it ended in short, for a run's tally: read, or which exception ended the open or a sheet.</param>
/// <param name="Text">
/// How it ended in full, for comparing it with its twin's: the format and the sheets, and each worksheet's records (their
/// count and the hash of their text) and the expected exception that ended it, by its type and message.
/// </param>
internal sealed record FuzzOutcome(string Category, string Text);

/// <summary>How long an input waited for a thread and ran, as <see cref="FuzzTests"/> notes it for an input out of time.</summary>
internal sealed class FuzzTiming
{
	/// <summary>The time since the input was queued.</summary>
	private readonly Stopwatch clock = Stopwatch.StartNew();

	/// <summary>The full collections there had been when it was queued.</summary>
	private readonly int collections = GC.CollectionCount(2);

	/// <summary>When it started, in milliseconds after it was queued; -1 until it starts.</summary>
	private long started = -1;

	/// <summary>Runs the input, noting when it starts.</summary>
	/// <typeparam name="T">The input's result.</typeparam>
	/// <param name="read">The input.</param>
	/// <returns>The input's task.</returns>
	public Task<T> Run<T>(Func<Task<T>> read)
	{
		Volatile.Write(ref started, clock.ElapsedMilliseconds);

		return read();
	}

	/// <summary>How long the input waited and ran, and the full collections there have been since it was queued.</summary>
	/// <returns>The description.</returns>
	public override string ToString()
	{
		var start = Volatile.Read(ref started);
		var times = start < 0 ? "it was still waiting for a thread" : $"it waited {start} ms for a thread and ran {clock.ElapsedMilliseconds - start} ms";

		return $"{times}, through {GC.CollectionCount(2) - collections} full garbage collections";
	}
}

/// <summary>
/// What step 18p's fuzzers of the compound file and the encryptions share (Phase 10's plan of steps 14 to 21,
/// recommendations 41 and 42): a run of seeded inputs, each within a time limit on a thread of the pool (an input out of
/// time is left running there, as <see cref="FuzzTests"/> leaves it, and the run stops), its failures named with their seed
/// and input and replayed by <c>CSVHELPER_EXCEL_FUZZ_SEED</c>; and a workbook read through the public API to the end of
/// every worksheet, under small limits, whose every exception must be one <see cref="FuzzTests.IsExpected"/> takes (never
/// a bare <see cref="IOException"/>), with how it ended, so that an encrypted copy can be held to its plain twin's ending.
/// </summary>
internal static class ContainerFuzz
{
	/// <summary>How long one input may take: a small workbook reads in milliseconds.</summary>
	public static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5);

	/// <summary>A byte offset in a message, as the binary readers write it: "at byte 54", "byte 20 of the Workbook stream".</summary>
	private static readonly Regex ByteOffset = new(@"(?<=\bbyte )\d+", RegexOptions.CultureInvariant);

	/// <summary>
	/// The reading options of every fuzzed read: no header, so that every row is a record, and FuzzTests' small limits, so
	/// that a claim stops early.
	/// </summary>
	/// <param name="password">The password, or <see langword="null"/>.</param>
	/// <returns>The options.</returns>
	public static ExcelReaderOptions Options(string? password) => new()
	{
		Csv = CsvReaderOptions.Default with { HasHeader = false },
		MaxPartSize = 1 << 20,
		MaxUncompressedSize = 16 << 20,
		Password = password,
	};

	/// <summary>
	/// Runs a fuzzer's seeds, from <c>CSVHELPER_EXCEL_FUZZ_SEED</c> (1 by default), as many as its variable says: each
	/// input on a thread of the pool, within <see cref="TimeLimit"/>, its result counted; an exception, or an input out of
	/// time, is a failure with its seed and description, and for an input out of time how long it waited for a thread and
	/// ran (<see cref="FuzzTiming"/>). The run stops after <see cref="WriterFuzz.MaxFailures"/> failures, or at the first
	/// input out of time, whose thread may still be using a core.
	/// </summary>
	/// <param name="output">Shows how the inputs ended.</param>
	/// <param name="variable">The variable that sets the number of inputs, such as <c>CSVHELPER_EXCEL_FUZZ_COMPOUND</c>.</param>
	/// <param name="defaultInputs">The number of inputs when it isn't set.</param>
	/// <param name="input">Makes a seed's input.</param>
	/// <returns>A task whose result is the run's tally, how many inputs ended each way; it fails with the run's failures.</returns>
	public static async Task<SortedDictionary<string, int>> RunAsync(ITestOutputHelper output, string variable, int defaultInputs, Func<int, FuzzInput> input)
	{
		var inputs = Setting(variable, defaultInputs);
		var first = Setting("CSVHELPER_EXCEL_FUZZ_SEED", 1);
		var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);
		var failures = new List<string>();
		for (var seed = first; seed < first + inputs && failures.Count < MaxFailures; seed++)
		{
			FuzzInput made;
			try
			{
				made = input(seed);
			}
			catch (Exception e)
			{
				failures.Add($"Seed {seed}, making its input: {Describe(e)}");

				continue;
			}

			var timing = new FuzzTiming();
			var run = Task.Run(() => timing.Run(made.Run));
			using (var stop = new CancellationTokenSource())
			{
				var finished = await Task.WhenAny(run, Task.Delay(TimeLimit, stop.Token));
				stop.Cancel();
				if (finished != run)
				{
					failures.Add($"Seed {seed}, {made.Description}: still running after {TimeLimit.TotalSeconds} s; {timing}");

					break;
				}
			}

			try
			{
				Count(outcomes, await run);
			}
			catch (Exception e)
			{
				failures.Add($"Seed {seed}, {made.Description}: {(e is XunitException ? e.Message : Describe(e))}");
			}
		}

		output.WriteLine($"Seeds {first} to {first + inputs - 1}:");
		foreach (var pair in outcomes)
		{
			output.WriteLine($"  {pair.Key}: {pair.Value}");
		}

		AssertNone(failures, variable);

		return outcomes;
	}

	/// <summary>
	/// Runs one input on a thread of the pool within <see cref="TimeLimit"/>, for the tests that read their inputs in a loop
	/// of their own: an input out of time fails with how long it waited for a thread and ran, and any failure names the
	/// input.
	/// </summary>
	/// <typeparam name="T">The input's result.</typeparam>
	/// <param name="what">The input, its seed and how it was made, for a failure.</param>
	/// <param name="read">Reads the input.</param>
	/// <returns>A task whose result is the input's.</returns>
	/// <exception cref="XunitException">The input ran out of time, or failed.</exception>
	public static async Task<T> WithinTheLimitAsync<T>(string what, Func<Task<T>> read)
	{
		var timing = new FuzzTiming();
		var run = Task.Run(() => timing.Run(read));
		using (var stop = new CancellationTokenSource())
		{
			var finished = await Task.WhenAny(run, Task.Delay(TimeLimit, stop.Token));
			stop.Cancel();
			if (finished != run)
			{
				throw new XunitException($"{what}: still running after {TimeLimit.TotalSeconds} s; {timing}");
			}
		}

		try
		{
			return await run;
		}
		catch (Exception e)
		{
			throw new XunitException($"{what}: {(e is XunitException ? e.Message : Describe(e))}");
		}
	}

	/// <summary>
	/// Opens a workbook and reads every worksheet to its end, each in a reader of its own, and says how it ended: any
	/// exception <see cref="FuzzTests.IsExpected"/> takes ends the open or that sheet; any other escapes, a failure.
	/// </summary>
	/// <param name="bytes">The workbook's bytes.</param>
	/// <param name="options">The options (<see cref="Options"/>).</param>
	/// <param name="async">Whether to open and read asynchronously.</param>
	/// <returns>A task whose result is how it ended.</returns>
	public static async Task<FuzzOutcome> OutcomeAsync(byte[] bytes, ExcelReaderOptions options, bool async)
	{
		ExcelWorkbook workbook;
		try
		{
			workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes, false), options) : ExcelWorkbook.Open(new MemoryStream(bytes, false), options);
		}
		catch (Exception e) when (FuzzTests.IsExpected(e))
		{
			return new($"the open threw {e.GetType().Name}", $"the open threw {Ended(e)}");
		}

		using (workbook)
		{
			var text = new StringBuilder($"{workbook.Format}: {string.Join(", ", workbook.Sheets.Select(s => $"{s.Name} ({s.Kind}, {s.Visibility})"))}");
			var category = "read";
			foreach (var sheet in workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
			{
				var records = new StringBuilder();
				var count = 0;
				string? ended = null;
				try
				{
					using var reader = await workbook.OpenReaderAsync(async, sheet, options);
					while (async ? await reader.ReadAsync() : reader.Read())
					{
						records.Append(reader.LineNumber).Append(": ").Append(Workbooks.Fields(reader)).Append('\n');
						count++;
					}
				}
				catch (Exception e) when (FuzzTests.IsExpected(e))
				{
					ended = Ended(e);
					category = category == "read" ? $"a sheet threw {e.GetType().Name}" : category;
				}

				text.Append($"\n{sheet.Name}: {count} records, {EncryptedFiles.Sha256(Encoding.UTF8.GetBytes(records.ToString())).Substring(0, 16)}");
				if (ended is not null)
				{
					text.Append(", then ").Append(ended);
				}
			}

			return new(category, text.ToString());
		}
	}

	/// <summary>
	/// A binary workbook's outcome as its plain twin would give it: each byte offset at or past where the encryption put its
	/// <c>FilePass</c> moved back by the record's bytes, since the plain stream has no such record.
	/// </summary>
	/// <param name="text">The encrypted copy's outcome (<see cref="FuzzOutcome.Text"/>).</param>
	/// <param name="at">Where the <c>FilePass</c> record starts in the encrypted stream.</param>
	/// <param name="length">The <c>FilePass</c> record's bytes, its header's 4 too.</param>
	/// <returns>The outcome, its offsets the plain stream's.</returns>
	public static string WithoutFilePass(string text, int at, int length) =>
		ByteOffset.Replace(text, m =>
		{
			var offset = long.Parse(m.Value, CultureInfo.InvariantCulture);

			return (offset >= at + length ? offset - length : offset).ToString(CultureInfo.InvariantCulture);
		});

	/// <summary>An expected exception, as an outcome holds it: its type and its message.</summary>
	/// <param name="e">The exception.</param>
	/// <returns>The text.</returns>
	private static string Ended(Exception e) => $"{e.GetType().Name}: {e.Message}";
}
