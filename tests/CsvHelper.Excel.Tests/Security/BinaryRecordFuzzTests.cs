using System.Buffers.Binary;
using System.IO.Compression;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Xls;
using CsvHelper.Excel.Tests.Xlsb;
using Xunit.Abstractions;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// The binary formats through the public API, their records duplicated, swapped, moved and dropped (Phase 10's step 18x,
/// recommendation 43 of the plan of steps 14 to 21), each workbook read with formulas as text and as values, as
/// <see cref="FuzzTests"/> reads the <c>.xlsx</c>: Excel's <c>.xlsb</c> files (<see cref="XlsbWorkbookTests.Twins"/>), a
/// part's records changed and the package zipped again; and every plain <c>.xls</c> of the corpus
/// (<see cref="XlsWorkbookTests.Files"/>), a substream's records changed, each <c>BoundSheet8</c> moved with its sheet
/// three times in four, and the stream put in a compound file again by <c>TestCompoundFile</c>. A sheet's records are, one
/// time in two, its formulas' and their groups' (<c>BrtFmla*</c>, <c>BrtShrFmla</c>, <c>BrtArrFmla</c>, <c>BrtTable</c>;
/// <c>Formula</c>, <c>ShrFmla</c>, <c>Array</c>, <c>Table</c>, <c>String</c>), and the globals' its names and external
/// references. Each input ends as a read or as an exception <see cref="FuzzTests.IsExpected"/> takes, never a bare
/// <see cref="IOException"/>, within <see cref="ContainerFuzz.TimeLimit"/> (<see cref="ContainerFuzz"/>). Seeded:
/// <c>CSVHELPER_EXCEL_FUZZ_SEED</c> sets the first seed, and <c>CSVHELPER_EXCEL_FUZZ_XLSB_RECORDS</c> and
/// <c>CSVHELPER_EXCEL_FUZZ_XLS_RECORDS</c> the inputs (200 each by default); the tallies' reach is asserted only over a whole
/// run from seed 1 (step 18x's review, B2). They run alone (<see cref="TimedCollection"/>).
/// </summary>
/// <param name="output">Shows how the inputs ended.</param>
[Collection(TimedCollection.Name)]
public class BinaryRecordFuzzTests(ITestOutputHelper output)
{
	/// <summary>The inputs of each test by default.</summary>
	private const int DefaultInputs = 200;

	/// <summary>BIFF12's formula and group records: <c>BrtFmlaString</c> to <c>BrtFmlaError</c>, <c>BrtArrFmla</c>, <c>BrtShrFmla</c>, <c>BrtTable</c>.</summary>
	private static readonly HashSet<int> Biff12Formulas = [8, 9, 10, 11, 426, 427, 428];

	/// <summary>BIFF8's formula and group records: <c>Formula</c>, <c>String</c>, <c>Array</c>, <c>Table</c>, <c>ShrFmla</c>.</summary>
	private static readonly HashSet<int> Biff8Formulas = [Biff8Type.Formula, Biff8Type.String, Biff8Type.Array, Biff8Type.Table, Biff8Type.SharedFormula];

	/// <summary>BIFF8's globals' names and external references: <c>Lbl</c>, <c>SupBook</c>, <c>ExternName</c>, <c>ExternSheet</c>.</summary>
	private static readonly HashSet<int> Biff8Names = [Biff8Type.Name, Biff8Type.SupportingBook, Biff8Type.ExternName, Biff8Type.ExternSheet];

	/// <summary>Excel's <c>.xlsb</c> files: each one's entries, by name, in order.</summary>
	private static readonly Lazy<List<(string File, List<(string Name, byte[] Bytes)> Entries)>> XlsbSources = new(() =>
		[.. ((IEnumerable<object?[]>)XlsbWorkbookTests.Twins).Select(t => (string)t[0]!).Select(f => (f, Entries(File.ReadAllBytes(CorpusFiles.PathOf(f)))))]);

	/// <summary>The corpus's plain <c>.xls</c> files: each one's <c>Workbook</c> stream.</summary>
	private static readonly Lazy<List<(string File, byte[] Stream)>> XlsSources = new(() =>
		[.. ((IEnumerable<object?[]>)XlsWorkbookTests.Files).Select(t => (string)t[0]!).Select(f => (f, XlsBook.WorkbookStreamAsync(f).GetAwaiter().GetResult()))]);

	[Fact]
	public async Task EndsXlsbPartsWithRecordsDuplicatedAndSwappedAsAReadOrDamage()
	{
		var outcomes = await ContainerFuzz.RunAsync(output, "CSVHELPER_EXCEL_FUZZ_XLSB_RECORDS", DefaultInputs, seed =>
		{
			var random = new Random(Mix(seed));
			var (file, entries) = XlsbSources.Value[random.Next(XlsbSources.Value.Count)];
			var parts = entries.Where(e => e.Name.EndsWith(".bin", StringComparison.Ordinal)).Select(e => e.Name).ToList();
			var sheets = parts.Where(p => p.StartsWith("xl/worksheets/", StringComparison.Ordinal)).ToList();
			var pick = random.Next(6);
			var part = pick < 4 && sheets.Count > 0 ? sheets[random.Next(sheets.Count)] : pick == 4 ? "xl/workbook.bin" : parts[random.Next(parts.Count)];
			var bytes = entries.First(e => e.Name == part).Bytes;
			var records = Records12(bytes, out var tail);
			var steps = Mutate(random, records, (_, type) => part.StartsWith("xl/worksheets/", StringComparison.Ordinal) ? Biff12Formulas.Contains(type) : type == Biff12Type.Name);
			var mutated = Join(bytes, records, tail);
			var zip = Zip([.. entries.Select(e => e.Name == part ? (e.Name, mutated) : e)]);

			return new FuzzInput($"{file}, {part}: {steps}", () => BothAsync(zip, seed % 2 == 1));
		});

		AssertReach(outcomes, "CSVHELPER_EXCEL_FUZZ_XLSB_RECORDS");
	}

	[Fact]
	public async Task EndsXlsStreamsWithRecordsDuplicatedAndSwappedAsAReadOrDamage()
	{
		var outcomes = await ContainerFuzz.RunAsync(output, "CSVHELPER_EXCEL_FUZZ_XLS_RECORDS", DefaultInputs, seed =>
		{
			var random = new Random(Mix(seed) ^ 0x2545F491);
			var (file, stream) = XlsSources.Value[random.Next(XlsSources.Value.Count)];
			var all = XlsBook.Records(stream).ToList();
			var tail = stream.AsSpan(all.Count == 0 ? 0 : all[all.Count - 1].Offset + 4 + all[all.Count - 1].Body.Length).ToArray();

			// The substreams: the globals first, then each sheet's, from its BOF to its EOF.
			var starts = all.Select((r, i) => (r.Type, Index: i)).Where(r => r.Type == Biff8Type.BeginOfFile).Select(r => r.Index).ToList();
			var globals = random.Next(4) == 0 || starts.Count < 2;
			var which = globals ? 0 : 1 + random.Next(starts.Count - 1);
			var first = starts[which] + 1;
			var end = which + 1 < starts.Count ? starts[which + 1] - 1 : all.Count - 1;
			var records = all.Skip(first).Take(Math.Max(end - first, 0)).Select((r, i) => (Start: first + i, End: first + i + 1, r.Type)).ToList();
			var steps = Mutate(random, records, (_, type) => globals ? Biff8Names.Contains(type) : Biff8Formulas.Contains(type));
			var order = all.Take(first).Select((_, i) => i).Concat(records.Select(r => r.Start)).Concat(Enumerable.Range(first + Math.Max(end - first, 0), all.Count - first - Math.Max(end - first, 0))).ToList();
			var moved = random.Next(4) > 0;
			var rebuilt = Rebuild(all, order, tail, moved);

			return new FuzzInput($"{file}, {(globals ? "the globals" : $"substream {which}")}: {steps}{(moved ? "" : ", the BoundSheet8s left")}", () => BothAsync(XlsBook.Compound(rebuilt), seed % 2 == 1));
		});

		AssertReach(outcomes, "CSVHELPER_EXCEL_FUZZ_XLS_RECORDS");
	}

	/// <summary>
	/// Asserts that the mutations reach the reader, at least three endings other than both reads whole, over a whole run from
	/// seed 1 only, where the counts are enough to say so: a replay of one seed is checked on its input alone (the review's
	/// B2, as <see cref="CompoundFuzzTests"/>).
	/// </summary>
	/// <param name="outcomes">The run's endings, counted.</param>
	/// <param name="variable">The variable that sets the run's inputs.</param>
	private static void AssertReach(SortedDictionary<string, int> outcomes, string variable)
	{
		if (WriterFuzz.Setting(variable, DefaultInputs) >= DefaultInputs && WriterFuzz.Setting("CSVHELPER_EXCEL_FUZZ_SEED", 1) == 1)
		{
			Assert.True(outcomes.Keys.Count(k => !k.StartsWith("text read; values read", StringComparison.Ordinal)) >= 3, string.Join(", ", outcomes.Keys));
		}
	}

	/// <summary>Reads a workbook with formulas as text and as values, each to the end of every worksheet, and says how both ended.</summary>
	/// <param name="bytes">The workbook's bytes.</param>
	/// <param name="async">Whether to open and read asynchronously.</param>
	/// <returns>A task whose result is how the two ended, for the run's tally.</returns>
	private static async Task<string> BothAsync(byte[] bytes, bool async)
	{
		var text = await ContainerFuzz.OutcomeAsync(bytes, ContainerFuzz.Options(null) with { Formulas = ExcelFormulas.FormulaText }, async);
		var values = await ContainerFuzz.OutcomeAsync(bytes, ContainerFuzz.Options(null), async);

		return $"text {text.Category}; values {values.Category}";
	}

	/// <summary>
	/// Changes a substream's or a part's records one to three times: a record duplicated after itself or at another place,
	/// two neighbours swapped, two anywhere swapped, one moved, or one dropped. One time in two the record changed first is
	/// one of those <paramref name="favoured"/> takes, when there is one.
	/// </summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="records">The records, each a piece of the original (<c>Start</c> and <c>End</c>) and its type, changed in place.</param>
	/// <param name="favoured">Whether a record (its index and type) is one to change first.</param>
	/// <returns>What was done, for a failure.</returns>
	private static string Mutate(Random random, List<(int Start, int End, int Type)> records, Func<int, int, bool> favoured)
	{
		if (records.Count == 0)
		{
			return "no records to change";
		}

		var steps = new List<string>();
		for (var step = random.Next(1, 4); step > 0 && records.Count > 0; step--)
		{
			var liked = records.Select((r, i) => (r, i)).Where(x => favoured(x.i, x.r.Type)).Select(x => x.i).ToList();
			var at = liked.Count > 0 && random.Next(2) == 0 ? liked[random.Next(liked.Count)] : random.Next(records.Count);
			var record = records[at];
			var to = random.Next(records.Count + 1);
			switch (random.Next(6))
			{
				case 0:
					records.Insert(at + 1, record);
					steps.Add($"{record.Type} at {at} doubled");

					break;
				case 1:
					records.Insert(to, record);
					steps.Add($"{record.Type} at {at} copied to {to}");

					break;
				case 2:
					if (at + 1 < records.Count)
					{
						(records[at], records[at + 1]) = (records[at + 1], records[at]);
					}

					steps.Add($"{record.Type} at {at} swapped with the next");

					break;
				case 3:
					var other = random.Next(records.Count);
					(records[at], records[other]) = (records[other], records[at]);
					steps.Add($"{record.Type} at {at} swapped with {other}");

					break;
				case 4:
					records.RemoveAt(at);
					records.Insert(Math.Min(to, records.Count), record);
					steps.Add($"{record.Type} at {at} moved to {to}");

					break;
				default:
					records.RemoveAt(at);
					steps.Add($"{record.Type} at {at} dropped");

					break;
			}
		}

		return string.Join(", ", steps);
	}

	/// <summary>A BIFF12 part's whole records, each its start, its end and its type, and the bytes after the last.</summary>
	/// <param name="part">The part.</param>
	/// <param name="tail">The bytes after the last whole record.</param>
	/// <returns>The records.</returns>
	private static List<(int Start, int End, int Type)> Records12(byte[] part, out byte[] tail)
	{
		var records = new List<(int Start, int End, int Type)>();
		var at = 0;
		while (at < part.Length)
		{
			var start = at;
			int type = part[at++];
			if ((type & 0x80) != 0 && at < part.Length)
			{
				type = (type & 0x7F) | ((part[at++] & 0x7F) << 7);
			}

			var size = 0;
			var whole = false;
			for (var i = 0; i < 4 && at < part.Length; i++)
			{
				var b = part[at++];
				size |= (b & 0x7F) << (7 * i);
				if ((b & 0x80) == 0)
				{
					whole = true;

					break;
				}
			}

			if (!whole || at + size > part.Length)
			{
				at = start;

				break;
			}

			at += size;
			records.Add((start, at, type));
		}

		tail = part.AsSpan(at).ToArray();

		return records;
	}

	/// <summary>A part's bytes from its records' pieces, in their order, and its tail.</summary>
	/// <param name="part">The original part.</param>
	/// <param name="records">The pieces.</param>
	/// <param name="tail">The bytes after the last whole record.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Join(byte[] part, List<(int Start, int End, int Type)> records, byte[] tail)
	{
		using var joined = new MemoryStream();
		foreach (var (start, end, _) in records)
		{
			joined.Write(part, start, end - start);
		}

		joined.Write(tail, 0, tail.Length);

		return joined.ToArray();
	}

	/// <summary>
	/// A <c>Workbook</c> stream of records in a new order, each <c>BoundSheet8</c>'s offset, when asked, moved to where its
	/// sheet's <c>BOF</c> is now (the first copy of it, if it was doubled; left where it was if it was dropped).
	/// </summary>
	/// <param name="records">The stream's records.</param>
	/// <param name="order">The records' indexes, in the new order.</param>
	/// <param name="tail">The bytes after the last whole record.</param>
	/// <param name="move">Whether to move the <c>BoundSheet8</c>s' offsets.</param>
	/// <returns>The stream.</returns>
	private static byte[] Rebuild(List<(int Offset, int Type, byte[] Body)> records, List<int> order, byte[] tail, bool move)
	{
		var placed = new Dictionary<int, int>();
		var at = 0;
		foreach (var index in order)
		{
			if (!placed.ContainsKey(records[index].Offset))
			{
				placed[records[index].Offset] = at;
			}

			at += 4 + records[index].Body.Length;
		}

		using var stream = new MemoryStream();
		foreach (var index in order)
		{
			var (_, type, body) = records[index];
			if (move && type == Biff8Type.BoundSheet && body.Length >= 4 && placed.TryGetValue((int)BinaryPrimitives.ReadUInt32LittleEndian(body), out var now))
			{
				body = (byte[])body.Clone();
				BinaryPrimitives.WriteUInt32LittleEndian(body, (uint)now);
			}

			var header = new byte[4];
			BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)type);
			BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), (ushort)body.Length);
			stream.Write(header, 0, 4);
			stream.Write(body, 0, body.Length);
		}

		stream.Write(tail, 0, tail.Length);

		return stream.ToArray();
	}

	/// <summary>A zip's entries, by name, in order.</summary>
	/// <param name="zip">The zip's bytes.</param>
	/// <returns>The entries.</returns>
	private static List<(string Name, byte[] Bytes)> Entries(byte[] zip)
	{
		using var archive = new ZipArchive(new MemoryStream(zip, false), ZipArchiveMode.Read);
		var entries = new List<(string Name, byte[] Bytes)>();
		foreach (var entry in archive.Entries)
		{
			using var stream = entry.Open();
			using var copy = new MemoryStream();
			stream.CopyTo(copy);
			entries.Add((entry.FullName, copy.ToArray()));
		}

		return entries;
	}

	/// <summary>A zip of entries, in order.</summary>
	/// <param name="entries">The entries.</param>
	/// <returns>The zip's bytes.</returns>
	private static byte[] Zip(List<(string Name, byte[] Bytes)> entries)
	{
		using var stream = new MemoryStream();
		using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
		{
			foreach (var (name, bytes) in entries)
			{
				using var entry = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
				entry.Write(bytes, 0, bytes.Length);
			}
		}

		return stream.ToArray();
	}

	/// <summary>A seed's number for its random numbers, its bits mixed (MurmurHash3's finalizer), so that near seeds draw apart.</summary>
	/// <param name="seed">The seed.</param>
	/// <returns>The number.</returns>
	private static int Mix(int seed)
	{
		var x = unchecked((uint)seed * 0x9E3779B9u);
		x ^= x >> 16;
		x = unchecked(x * 0x85EBCA6Bu);
		x ^= x >> 13;
		x = unchecked(x * 0xC2B2AE35u);
		x ^= x >> 16;

		return (int)(x & int.MaxValue);
	}
}
