using System.Buffers.Binary;
using CsvHelper.Excel.Corpus;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Crypto;
using CsvHelper.Excel.Tests.Encryptor;
using CsvHelper.Excel.Tests.Package;
using Xunit.Abstractions;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// Seeded fuzzing of the compound-file reader (Phase 10's design, "Fuzzing and security"; step 18p, recommendation 42 of
/// the plan of steps 14 to 21): every compound file of the corpus (olefile's listing, <c>Files/compound.json</c>, by
/// enumeration, recommendation 40) and synthetic files in every producer's layout (Excel's, LibreOffice's, POI's,
/// msoffcrypto-tool's, Windows' version 4, the XOR file's mini stream first, Excel 2007's partial last sector, a DIFAT
/// chain in version 3 and in version 4, picked one time in four), each mutated one to three times: a header field at its
/// edges; a FAT, DIFAT or mini FAT entry aimed at a loop, the file's end or a special value; a directory entry's links,
/// type, colour, name and sizes; flipped bytes; or a cut at a sector's boundary. The DIFAT's, mini FAT's and directory's
/// mutations aim at what the reader reads (<see cref="Mutate"/>), and an input of one mutation is tallied by whether its
/// walk differs from its source's, so that the run shows each kind reaching the reader. Each is opened by
/// <see cref="CompoundFile"/> and walked, every storage listed and every stream read to its end, and the <c>.xls</c> and
/// the encrypted packages at a spin of 1 are read through the public API too (<see cref="ContainerFuzz.OutcomeAsync"/>).
/// Each must end as a read or an exception <see cref="FuzzTests.IsExpected"/> takes, within the time limit, sync or async
/// by its seed; and on .NET the container's walk allocates within <see cref="Factor"/> times the file's length and
/// <see cref="Constant"/>, whatever the file claims. <c>CSVHELPER_EXCEL_FUZZ_COMPOUND</c> sets the number of inputs, and
/// <c>CSVHELPER_EXCEL_FUZZ_SEED</c> the first seed. And every synthetic file is cut at each sector's boundary and a byte
/// either side. The tests run alone (<see cref="TimedCollection"/>).
/// </summary>
/// <param name="output">Shows how the inputs ended.</param>
[Collection(TimedCollection.Name)]
public class CompoundFuzzTests(ITestOutputHelper output)
{
	/// <summary>The number of inputs a run reads, unless <c>CSVHELPER_EXCEL_FUZZ_COMPOUND</c> says otherwise.</summary>
	private const int DefaultInputs = 1000;

	/// <summary>The password of the synthetic encrypted files.</summary>
	private const string Password = "secret";

	/// <summary>The bytes the container's walk may allocate for each byte of the file: its FAT, directory and visited set are a fraction of it.</summary>
	private const long Factor = 4;

	/// <summary>The bytes the container's walk may allocate whatever the file: the header, the lists, the streams' maps and an exception.</summary>
	private const long Constant = 256 * 1024;

	/// <summary>The header's fields, by offset and width ([MS-CFB] 2.2), but the signature and the class id.</summary>
	private static readonly (int Offset, int Width, string Name)[] HeaderFields =
	[
		(0x18, 2, "minor version"), (0x1A, 2, "major version"), (0x1C, 2, "byte order"), (0x1E, 2, "sector shift"), (0x20, 2, "mini sector shift"),
		(0x28, 4, "directory sectors"), (0x2C, 4, "FAT sectors"), (0x30, 4, "first directory sector"), (0x34, 4, "transaction signature"),
		(0x38, 4, "mini stream cutoff"), (0x3C, 4, "first mini FAT sector"), (0x40, 4, "mini FAT sectors"), (0x44, 4, "first DIFAT sector"),
		(0x48, 4, "DIFAT sectors"),
	];

	/// <summary>The FAT's special values: <c>MAXREGSECT</c>, the reserved one, <c>DIFSECT</c>, <c>FATSECT</c>, <c>ENDOFCHAIN</c> and <c>FREESECT</c>.</summary>
	private static readonly uint[] Specials = [0xFFFFFFFA, 0xFFFFFFFB, 0xFFFFFFFC, 0xFFFFFFFD, 0xFFFFFFFE, 0xFFFFFFFF];

	/// <summary>The files the inputs start from, loaded once.</summary>
	private static readonly Lazy<List<Source>> Sources = new(LoadSources);

	[Fact]
	public async Task EndsEveryMutatedCompoundFileAsAReadOrDamage()
	{
		var outcomes = await ContainerFuzz.RunAsync(output, "CSVHELPER_EXCEL_FUZZ_COMPOUND", DefaultInputs, Input);

		// The mutations reach the reader (the review's B2): of the inputs of one mutation of each kind aimed at a table, at
		// least a quarter walk otherwise than their sources do, and of a DIFAT sector's, drawn less, one. Checked over a
		// whole run from seed 1, where the counts are enough to say so.
		if (WriterFuzz.Setting("CSVHELPER_EXCEL_FUZZ_COMPOUND", DefaultInputs) >= DefaultInputs && WriterFuzz.Setting("CSVHELPER_EXCEL_FUZZ_SEED", 1) == 1)
		{
			int Count(string key) => outcomes.TryGetValue(key, out var count) ? count : 0;
			foreach (var kind in new[] { "FAT entry", "header DIFAT entry", "DIFAT sector entry", "mini FAT entry", "flip", "cut" })
			{
				var changed = Count($"one {kind}: the walk changed");
				var all = changed + Count($"one {kind}: walks as unmutated");
				Assert.True(kind == "DIFAT sector entry" ? all >= 3 && changed >= 1 : all >= 4 && changed * 4 >= all, $"{kind}: {changed} of {all} inputs of it alone walk otherwise than their sources");
			}
		}
	}

	[Fact]
	public async Task EndsEveryCutAtASectorsBoundaryAsAReadOrDamage()
	{
		// Every synthetic source, in each producer's layout, cut at each of its sectors' boundaries and a byte either side
		// (which leaves a sector partly there: the FAT's, the directory's, a stream's): its container walked and its workbook
		// read, each within the time limit and the contract, sync and async in turn.
		var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);

		// The synthetic sources are named with their layouts; the corpus's by their paths alone.
		foreach (var source in Sources.Value.Where(s => s.Name.Contains(" ")))
		{
			var sectorSize = new Layout(source.Bytes).SectorSize;
			for (var boundary = sectorSize; boundary < source.Bytes.Length; boundary += sectorSize)
			{
				foreach (var length in new[] { boundary - 1, boundary, boundary + 1 })
				{
					var cut = source.Bytes.AsSpan(0, length).ToArray();
					WriterFuzz.Count(outcomes, await ContainerFuzz.WithinTheLimitAsync($"{source.Name} cut to {length} bytes", () => RunAsync(cut, source, length % 2 == 0, null)));
				}
			}
		}

		Assert.True(outcomes.Values.Sum() > 3000, $"{outcomes.Values.Sum()} cuts");
		output.WriteLine(string.Join("\n", outcomes.Select(p => $"{p.Key}: {p.Value}")));
	}

	/// <summary>
	/// A seed's input: a source (one with a DIFAT chain one time in four, since the DIFAT's sectors are read only where a
	/// file has more FAT sectors than the header lists), mutated one to three times, read sync or async.
	/// </summary>
	/// <param name="seed">The seed.</param>
	/// <returns>The input.</returns>
	private static FuzzInput Input(int seed)
	{
		var random = new Random(seed);
		var sources = Sources.Value;
		var chained = sources.Where(s => s.HasDifat).ToList();
		var source = random.Next(4) == 0 && chained.Count > 0 ? chained[random.Next(chained.Count)] : sources[random.Next(sources.Count)];
		var bytes = (byte[])source.Bytes.Clone();
		var steps = new List<string>();
		var kinds = new List<string>();
		for (var i = random.Next(1, 4); i > 0; i--)
		{
			bytes = Mutate(random, bytes, steps, kinds);
		}

		var async = random.Next(2) == 0;

		return new($"{source.Name}, {string.Join("; ", steps)}, {(async ? "async" : "sync")}", () => RunAsync(bytes, source, async, kinds.Count == 1 ? kinds[0] : null));
	}

	/// <summary>
	/// Walks a mutated file's container, then reads it through the open when its source is a workbook read cheaply. An input
	/// of one mutation ends as whether it reached the reader: its walk compared with its source's, the same ending and the
	/// same bytes read, or not.
	/// </summary>
	/// <param name="bytes">The file.</param>
	/// <param name="source">Its source.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="kind">The kind of its one mutation, or <see langword="null"/> when it has more or none.</param>
	/// <returns>A task whose result is how it ended.</returns>
	private static async Task<string> RunAsync(byte[] bytes, Source source, bool async, string? kind)
	{
		var walk = await WalkAsync(bytes, async);
		if (kind is not null)
		{
			var reached = walk != source.Unmutated.Value;
			if (source.Readable)
			{
				await ContainerFuzz.OutcomeAsync(bytes, ContainerFuzz.Options(source.Password), async);
			}

			return $"one {kind}: {(reached ? "the walk changed" : "walks as unmutated")}";
		}

		var container = $"the container {walk.Ended}";
		if (!source.Readable)
		{
			return container;
		}

		var outcome = await ContainerFuzz.OutcomeAsync(bytes, ContainerFuzz.Options(source.Password), async);

		return $"{container}; through the open, {outcome.Category}";
	}

	/// <summary>
	/// Opens a file's container and walks it: every storage listed once, every stream read to its end once. On .NET the walk
	/// allocates within <see cref="Factor"/> times the file's length and <see cref="Constant"/>.
	/// </summary>
	/// <param name="bytes">The file.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>A task whose result is how the walk ended, and a checksum of the bytes it read.</returns>
	private static async Task<Walk> WalkAsync(byte[] bytes, bool async)
	{
		var limits = ContainerFuzz.Options(null).Limits;
		var buffer = new byte[4096];
		var capacity = (bytes.Length / 128) + 1;
		var storages = new Stack<int>(capacity);
		var seen = new HashSet<int>();
		var read = new HashSet<int>();
		for (var i = 0; i < capacity; i++)
		{
			seen.Add(i);
			read.Add(i);
		}

		seen.Clear();
		read.Clear();
		var before = Allocated();
		string ended;

		// FNV-1a over the streams' bytes, in the walk's order, with no allocation.
		var checksum = 14695981039346656037UL;
		try
		{
			var input = await Packages.Run(async, a => WorkbookInput.OpenAsync(new MemoryStream(bytes, false), false, limits, a, CancellationToken.None));
			if (!input.IsCompound)
			{
				input.Dispose();
				ended = "isn't a compound file";
			}
			else
			{
				using var file = await Packages.Run(async, a => CompoundFile.OpenAsync(input, limits, a, CancellationToken.None));
				storages.Push(CompoundFile.RootId);
				seen.Add(CompoundFile.RootId);
				while (storages.Count > 0)
				{
					foreach (var id in file.Children(storages.Pop()))
					{
						var type = file.Entry(id).Type;
						if (type == DirectoryEntry.Storage && seen.Add(id))
						{
							storages.Push(id);
						}
						else if (type == DirectoryEntry.Stream && read.Add(id))
						{
							using var stream = file.OpenStream(id);
							int count;
							while ((count = async ? await stream.ReadAsync(buffer, 0, buffer.Length) : stream.Read(buffer, 0, buffer.Length)) > 0)
							{
								for (var i = 0; i < count; i++)
								{
									checksum = (checksum ^ buffer[i]) * 1099511628211UL;
								}
							}
						}
					}
				}

				ended = "walked";
			}
		}
		catch (Exception e) when (FuzzTests.IsExpected(e))
		{
			ended = $"threw {e.GetType().Name}";
		}

		var allocated = Allocated() - before;
#if NET
		Assert.True(allocated <= (Factor * bytes.Length) + Constant, $"the container's walk {ended}, allocating {allocated:N0} bytes for a file of {bytes.Length:N0}");
#endif

		return new(ended, checksum);
	}

	/// <summary>
	/// Mutates a file once, as the random numbers say, and notes how. The DIFAT's, the mini FAT's and the directory's
	/// mutations aim, three times in four, at what the reader reads: the header's DIFAT slots up to one past the FAT sectors
	/// it lists, a DIFAT sector's entries up to one past those it lists and its next pointer, the mini FAT's entries that link
	/// the mini stream's sectors, and the directory's entries in use (step 18p's review, B2).
	/// </summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="bytes">The file, which may be changed in place.</param>
	/// <param name="steps">Takes the mutation's description.</param>
	/// <param name="kinds">Takes the mutation's kind.</param>
	/// <returns>The mutated file: the same array, or a shorter one for a cut.</returns>
	private static byte[] Mutate(Random random, byte[] bytes, List<string> steps, List<string> kinds)
	{
		var layout = new Layout(bytes);
		var kind = random.Next(100);
		if (kind < 15)
		{
			var (offset, width, name) = HeaderFields[random.Next(HeaderFields.Length)];
			var value = name.Contains("shift") ? new uint[] { 0, 6, 7, 9, 12, 13, 16, 31, 0xFFFF }[random.Next(9)] : Edge(random, layout.SectorCount);
			Write(bytes, offset, width, value);
			steps.Add($"the header's {name} {value}");
			kinds.Add("header field");

			return bytes;
		}

		if (kind < 30 && layout.FatSectors.Count > 0 && layout.SectorCount > 0)
		{
			var sector = random.Next(layout.SectorCount);
			var value = Aimed(random, sector, layout.SectorCount);
			var at = layout.FatEntryOffset(sector);
			if (at >= 0)
			{
				Write(bytes, at, 4, value);
				steps.Add($"FAT entry {sector} {value}");
				kinds.Add("FAT entry");

				return bytes;
			}
		}

		if (kind < 40)
		{
			var inSector = layout.DifatSectors.Count > 0 && random.Next(4) != 0;
			int at;
			if (inSector)
			{
				// A DIFAT sector lists perSector - 1 FAT sectors, then the next DIFAT sector.
				var perSector = layout.SectorSize / 4;
				var index = random.Next(layout.DifatSectors.Count);
				var listed = (int)Math.Max(0, Math.Min(perSector - 1, layout.FatSectorCount - 109 - ((long)index * (perSector - 1))));
				var slot = random.Next(4) == 0 ? perSector - 1 : random.Next(4) == 0 ? random.Next(perSector) : random.Next(Math.Min(perSector, listed + 1));
				at = layout.Offset(layout.DifatSectors[index]) + (4 * slot);
			}
			else
			{
				var listed = (int)Math.Min(109, layout.FatSectorCount);
				at = 0x4C + (4 * (random.Next(4) == 0 ? random.Next(109) : random.Next(Math.Min(109, listed + 1))));
			}

			var value = random.Next(4) switch
			{
				0 when layout.FatSectors.Count > 0 => (uint)layout.FatSectors[random.Next(layout.FatSectors.Count)],
				1 when layout.DifatSectors.Count > 0 => (uint)layout.DifatSectors[random.Next(layout.DifatSectors.Count)],
				_ => Edge(random, layout.SectorCount),
			};
			if (at + 4 <= bytes.Length)
			{
				Write(bytes, at, 4, value);
				steps.Add($"{(inSector ? "a DIFAT sector's" : "the header's")} DIFAT entry at {at} {value}");
				kinds.Add(inSector ? "DIFAT sector entry" : "header DIFAT entry");

				return bytes;
			}
		}

		if (kind < 50 && layout.MiniFatSectors.Count > 0)
		{
			// A chain's last entry isn't read (a stream's size says where it ends), so the entries that link one mini sector
			// to the next, most of the time.
			var perSector = layout.SectorSize / 4;
			var entries = layout.MiniFatSectors.Count * perSector;
			var used = (int)Math.Min(entries, Math.Max(1, (layout.MiniStreamSize + 63) / 64));
			var links = Enumerable.Range(0, used).Where(e => layout.MiniFatEntry(e) < used).ToList();
			var entry = random.Next(4) == 0 ? random.Next(entries) : links.Count > 0 && random.Next(4) != 0 ? links[random.Next(links.Count)] : random.Next(used);
			var at = layout.Offset(layout.MiniFatSectors[entry / perSector]) + (4 * (entry % perSector));
			var value = Aimed(random, entry, used);
			if (at + 4 <= bytes.Length)
			{
				Write(bytes, at, 4, value);
				steps.Add($"mini FAT entry {entry} {value}");
				kinds.Add("mini FAT entry");

				return bytes;
			}
		}

		if (kind < 75 && layout.EntryCount > 0)
		{
			var inUse = layout.EntriesInUse;
			var id = random.Next(4) != 0 && inUse.Count > 0 ? inUse[random.Next(inUse.Count)] : random.Next(layout.EntryCount);
			var entry = layout.EntryOffset(id);
			if (entry + 128 <= bytes.Length)
			{
				steps.Add($"directory entry {id}'s {MutateEntry(random, bytes, entry, id, layout, out var field)}");
				kinds.Add($"directory entry's {field}");

				return bytes;
			}
		}

		if (kind < 90 || layout.SectorCount == 0)
		{
			var count = random.Next(1, 9);
			for (var i = 0; i < count; i++)
			{
				bytes[random.Next(bytes.Length)] ^= (byte)random.Next(1, 256);
			}

			steps.Add($"{count} bytes flipped");
			kinds.Add("flip");

			return bytes;
		}

		var length = Math.Max(0, Math.Min(bytes.Length, ((random.Next(layout.SectorCount + 1) + 1) * layout.SectorSize) + random.Next(-1, 2)));
		steps.Add($"cut to {length} bytes");
		kinds.Add("cut");

		return bytes.AsSpan(0, length).ToArray();
	}

	/// <summary>Mutates a field of a directory entry: a link, the type, the colour, the name's length or a character, the first sector or the size.</summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="bytes">The file, changed in place.</param>
	/// <param name="entry">The entry's offset in the file.</param>
	/// <param name="id">The entry's number.</param>
	/// <param name="layout">The file's layout.</param>
	/// <param name="field">The field's kind: link, type, colour, name's length, name, first sector or size.</param>
	/// <returns>The field and its new value.</returns>
	private static string MutateEntry(Random random, byte[] bytes, int entry, int id, Layout layout, out string field)
	{
		var count = (uint)layout.EntryCount;
		switch (random.Next(7))
		{
			case 0:
				var link = new[] { (0x44, "left"), (0x48, "right"), (0x4C, "child") }[random.Next(3)];
				var target = new[] { (uint)id, 0u, (uint)Math.Max(0, id - 1), count - 1, count, count + 1, 0xFFFFFFFFu, 0x7FFFFFFFu, (uint)random.Next((int)count) }[random.Next(9)];
				Write(bytes, entry + link.Item1, 4, target);
				field = "link";

				return $"{link.Item2} link {target}";
			case 1:
				var type = (uint)new[] { 0, 1, 2, 3, 4, 5, 6, 0xFF }[random.Next(8)];
				Write(bytes, entry + 0x42, 1, type);
				field = "type";

				return $"type {type}";
			case 2:
				var colour = (uint)new[] { 0, 1, 2, 0xFF }[random.Next(4)];
				Write(bytes, entry + 0x43, 1, colour);
				field = "colour";

				return $"colour {colour}";
			case 3:
				var length = (uint)new[] { 0, 1, 2, 3, 63, 64, 65, 66, 0xFFFF }[random.Next(9)];
				Write(bytes, entry + 0x40, 2, length);
				field = "name's length";

				return $"name's length {length}";
			case 4:
				var at = random.Next(64);
				bytes[entry + at] = (byte)random.Next(256);
				field = "name";

				return $"name's byte {at} {bytes[entry + at]}";
			case 5:
				var start = Edge(random, layout.SectorCount);
				Write(bytes, entry + 0x74, 4, start);
				field = "first sector";

				return $"first sector {start}";
			default:
				var stored = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(entry + 0x78));
				var size = new[] { 0UL, 1UL, 63UL, 64UL, 4095UL, 4096UL, 4097UL, stored - 1, stored + 1, stored * 2, (1UL << 32) | stored, 1UL << 40, 1UL << 62, ulong.MaxValue }[random.Next(14)];
				BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(entry + 0x78), size);
				field = "size";

				return $"size {size}";
		}
	}

	/// <summary>A value for a field that holds a sector or a count: at the edges of the file's sectors and of 32 bits, or special.</summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="sectors">The file's sectors.</param>
	/// <returns>The value.</returns>
	private static uint Edge(Random random, int sectors) => random.Next(16) switch
	{
		0 => 0u,
		1 => 1u,
		2 => 2u,
		3 => 0x7Fu,
		4 => 0x100u,
		5 => 0xFFFFu,
		6 => 0x7FFFFFFFu,
		7 => (uint)Math.Max(0, sectors - 1),
		8 => (uint)sectors,
		9 => (uint)sectors + 1,
		10 => (uint)random.Next(Math.Max(1, sectors)),
		_ => Specials[random.Next(Specials.Length)],
	};

	/// <summary>A value for a chain's entry, aimed at a loop, the table's end or a special value.</summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="entry">The entry's own index.</param>
	/// <param name="count">The entries the table covers.</param>
	/// <returns>The value.</returns>
	private static uint Aimed(Random random, int entry, int count) => random.Next(8) switch
	{
		0 => (uint)entry,
		1 => (uint)random.Next(entry + 1),
		2 => (uint)Math.Max(0, count - 1),
		3 => (uint)count,
		4 => (uint)count + 1,
		5 => (uint)random.Next(Math.Max(1, count)),
		_ => Specials[random.Next(Specials.Length)],
	};

	/// <summary>Writes a little-endian value of 1, 2 or 4 bytes.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <param name="at">Where.</param>
	/// <param name="width">The width.</param>
	/// <param name="value">The value, cut to the width.</param>
	private static void Write(byte[] bytes, int at, int width, uint value)
	{
		if (at < 0 || at + width > bytes.Length)
		{
			return;
		}

		switch (width)
		{
			case 1:
				bytes[at] = (byte)value;

				break;
			case 2:
				BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), (ushort)value);

				break;
			default:
				BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);

				break;
		}
	}

	/// <summary>
	/// The files the inputs start from: the corpus's compound files, each with its password (the <c>.xls</c> read through
	/// the open too; the encrypted packages' spins of 100,000 would take an input's time, so only their containers are
	/// walked); and synthetic files in every producer's layout: a plain <c>.xls</c>'s <c>Workbook</c> beside a property set
	/// and a storage of a large and a small stream, an encrypted package at a spin of 1 in each preset's own layout, and an
	/// <c>.xls</c> in each <c>.xls</c> preset's.
	/// </summary>
	/// <returns>The sources.</returns>
	private static List<Source> LoadSources()
	{
		var sources = new List<Source>();
		foreach (var file in ((IEnumerable<object?[]>)CompoundStructureTests.Files).Select(f => (string)f[0]!))
		{
			sources.Add(new(file, File.ReadAllBytes(CorpusFiles.PathOf(file)), Encrypted.Find(file)?.Password, file.EndsWith(".xls", StringComparison.Ordinal)));
		}

		var workbook = XlsWorkbooks.ReadAsync("poi/hssf.xls", false).GetAwaiter().GetResult();
		var layouts = new (string Name, TestCompoundFile Layout)[]
		{
			("Excel's layout", new() { Colours = TestCompoundFile.TreeColours.RedRoot, ExtraFatSectors = 2 }),
			("LibreOffice's layout", new() { Colours = TestCompoundFile.TreeColours.AllRed, MinorVersion = 0x3B }),
			("POI's layout", new() { MinorVersion = 0x3B, DirectoryFirst = true, Fat = TestCompoundFile.FatPlacement.Every128, Shape = TestCompoundFile.TreeShape.RightChain }),
			("msoffcrypto-tool's layout", new() { DifatListsOneMore = true, Colours = TestCompoundFile.TreeColours.RedRoot }),
			("Windows' version 4", new() { Version = 4 }),
			("the XOR file's mini stream first", new() { MiniStreamFirst = true, MinorVersion = 0x21 }),
			("Excel 2007's partial last sector", new() { CutLastSector = true }),
			("version 3's sizes with high bits", new() { SizeHighBits = true }),
			("a DIFAT chain", new() { ExtraFatSectors = 240 }),
			("a DIFAT chain in version 4", new() { Version = 4, ExtraFatSectors = 120 }),
			("a tree listed the other way, the FAT last", new() { Shape = TestCompoundFile.TreeShape.LeftChain, Fat = TestCompoundFile.FatPlacement.Last }),
		};
		foreach (var (name, layout) in layouts)
		{
			// msoffcrypto-tool's layout alone keeps a small stream in regular sectors, where no reader looks: the walk, which
			// reads every stream, ends there as damage, as its source's own walk does; in every other layout the walk ends
			// whole, so that a mutation's reach shows.
			if (name.StartsWith("msoffcrypto", StringComparison.Ordinal))
			{
				layout.InRegularSectors.Add(Compounds.SummaryInformation);
			}

			var bytes = layout.Add("Workbook", workbook).Add(Compounds.SummaryInformation, Compounds.Pattern(200, 1)).Add("Storage/Large", Compounds.Pattern(5000, 2))
				.Add("Storage/Small", Compounds.Pattern(100, 3)).ToArray();
			sources.Add(new($"poi/hssf.xls in {name}", bytes, null, true));
		}

		var tiny = File.ReadAllBytes(CorpusFiles.PathOf("poi/tiny.xlsx"));
		foreach (var (name, encryptor) in new[] { ("Excel's", TestEncryptor.Excel), ("POI's", TestEncryptor.Poi), ("msoffcrypto-tool's", TestEncryptor.Msoffcrypto), ("LibreOffice's", TestEncryptor.LibreOffice) })
		{
			sources.Add(new($"poi/tiny.xlsx encrypted as {name}, spin 1", (encryptor with { SpinCount = 1 }).Encrypt(tiny, Password), Password, true));
		}

		foreach (var (name, encryptor) in new[] { ("Excel's", TestEncryptor.ExcelXls), ("POI's", TestEncryptor.PoiXls), ("LibreOffice's", TestEncryptor.LibreOfficeXls) })
		{
			sources.Add(new($"poi/hssf.xls encrypted as {name}", encryptor.EncryptXls(workbook, Password), Password, true));
		}

		return sources;
	}

	/// <summary>The bytes this thread has allocated, on .NET; 0 elsewhere.</summary>
	/// <returns>The bytes.</returns>
	private static long Allocated()
	{
#if NET
		return GC.GetAllocatedBytesForCurrentThread();
#else
		return 0;
#endif
	}

	/// <summary>How a container's walk ended, and a checksum of the bytes it read, so that a mutation's reach shows.</summary>
	/// <param name="Ended">How it ended: <c>walked</c>, or the exception's type.</param>
	/// <param name="Checksum">FNV-1a over every stream's bytes it read, in its order.</param>
	private readonly record struct Walk(string Ended, ulong Checksum);

	/// <summary>A file the inputs start from.</summary>
	/// <param name="Name">Where it comes from.</param>
	/// <param name="Bytes">Its bytes.</param>
	/// <param name="Password">Its password, or <see langword="null"/>.</param>
	/// <param name="Readable">Whether a mutated copy is read through the open too.</param>
	private sealed record Source(string Name, byte[] Bytes, string? Password, bool Readable)
	{
		/// <summary>Whether it has DIFAT sectors: more FAT sectors than the header lists.</summary>
		public bool HasDifat { get; } = new Layout(Bytes).DifatSectors.Count > 0;

		/// <summary>Its own walk, unmutated, made once.</summary>
		public Lazy<Walk> Unmutated { get; } = new(() => WalkAsync(Bytes, false).GetAwaiter().GetResult());
	}

	/// <summary>
	/// Where a compound file's structures are, as far as its header and FAT say, read leniently so that a file mutated
	/// already can be mutated again: its sector size (512 unless the header says 4,096), its sectors, its FAT sectors (those
	/// the header lists), and the chains of its DIFAT, directory and mini FAT, each followed until it leaves the file or
	/// comes back.
	/// </summary>
	private sealed class Layout
	{
		/// <summary>The file.</summary>
		private readonly byte[] bytes;

		/// <summary>Reads a file's layout.</summary>
		/// <param name="bytes">The file.</param>
		public Layout(byte[] bytes)
		{
			this.bytes = bytes;
			SectorSize = bytes.Length >= 0x20 && BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(0x1E)) == 12 ? 4096 : 512;
			SectorCount = bytes.Length <= SectorSize ? 0 : ((bytes.Length - SectorSize - 1) / SectorSize) + 1;
			if (bytes.Length < 512)
			{
				return;
			}

			var fatCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x2C));
			FatSectorCount = fatCount;
			for (var i = 0; i < 109 && i < fatCount; i++)
			{
				var sector = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x4C + (4 * i)));
				if (sector < SectorCount)
				{
					FatSectors.Add((int)sector);
				}
			}

			var difat = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x44));
			while (difat < SectorCount && !DifatSectors.Contains((int)difat) && Offset((int)difat) + SectorSize <= bytes.Length)
			{
				DifatSectors.Add((int)difat);
				difat = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(Offset((int)difat) + SectorSize - 4));
			}

			DirectorySectors = Chain(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x30)));
			MiniFatSectors = Chain(BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x3C)));
			for (var id = 0; id < EntryCount; id++)
			{
				var at = EntryOffset(id);
				if (at + 128 <= bytes.Length && bytes[at + 0x42] != 0)
				{
					EntriesInUse.Add(id);
				}
			}

			// The mini stream is the root's stream, its size the root entry's (version 3's low 32 bits).
			if (EntryCount > 0 && EntryOffset(0) + 128 <= bytes.Length)
			{
				var size = BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(EntryOffset(0) + 0x78));
				MiniStreamSize = SectorSize == 512 ? (long)(size & 0xFFFFFFFF) : (long)Math.Min(size, long.MaxValue);
			}
		}

		/// <summary>The sector size.</summary>
		public int SectorSize { get; }

		/// <summary>The file's sectors after the header's.</summary>
		public int SectorCount { get; }

		/// <summary>The FAT's sectors, as the header counts them.</summary>
		public long FatSectorCount { get; }

		/// <summary>The mini stream's bytes, as the root entry sizes it.</summary>
		public long MiniStreamSize { get; }

		/// <summary>The directory's entries in use: those of a type other than 0, unallocated.</summary>
		public List<int> EntriesInUse { get; } = [];

		/// <summary>The FAT's sectors the header lists.</summary>
		public List<int> FatSectors { get; } = [];

		/// <summary>The DIFAT's sectors.</summary>
		public List<int> DifatSectors { get; } = [];

		/// <summary>The directory's sectors.</summary>
		public List<int> DirectorySectors { get; } = [];

		/// <summary>The mini FAT's sectors.</summary>
		public List<int> MiniFatSectors { get; } = [];

		/// <summary>The directory's entries.</summary>
		public int EntryCount => DirectorySectors.Count * (SectorSize / 128);

		/// <summary>Where a sector starts.</summary>
		/// <param name="sector">The sector.</param>
		/// <returns>Its offset.</returns>
		public int Offset(int sector) => (sector + 1) * SectorSize;

		/// <summary>Where a directory entry starts.</summary>
		/// <param name="id">The entry.</param>
		/// <returns>Its offset.</returns>
		public int EntryOffset(int id) => Offset(DirectorySectors[id / (SectorSize / 128)]) + ((id % (SectorSize / 128)) * 128);

		/// <summary>A mini sector's mini FAT entry: its next mini sector, or a special value; <see cref="uint.MaxValue"/> where the file has none.</summary>
		/// <param name="entry">The mini sector.</param>
		/// <returns>The entry.</returns>
		public uint MiniFatEntry(int entry)
		{
			var perSector = SectorSize / 4;
			if (entry / perSector >= MiniFatSectors.Count)
			{
				return uint.MaxValue;
			}

			var at = Offset(MiniFatSectors[entry / perSector]) + (4 * (entry % perSector));

			return at + 4 <= bytes.Length ? BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at)) : uint.MaxValue;
		}

		/// <summary>Where a sector's FAT entry is, or -1 when no FAT sector the header lists holds it.</summary>
		/// <param name="sector">The sector.</param>
		/// <returns>The entry's offset, or -1.</returns>
		public int FatEntryOffset(int sector)
		{
			var index = sector / (SectorSize / 4);
			if (index >= FatSectors.Count)
			{
				return -1;
			}

			var at = Offset(FatSectors[index]) + ((sector % (SectorSize / 4)) * 4);

			return at + 4 <= bytes.Length ? at : -1;
		}

		/// <summary>A chain's sectors, from its first, through the FAT, until it ends, leaves the file or comes back.</summary>
		/// <param name="start">Its first sector.</param>
		/// <returns>The sectors.</returns>
		private List<int> Chain(uint start)
		{
			var chain = new List<int>();
			var sector = start;
			while (sector < SectorCount && !chain.Contains((int)sector) && Offset((int)sector) + SectorSize <= bytes.Length)
			{
				chain.Add((int)sector);
				var at = FatEntryOffset((int)sector);
				if (at < 0)
				{
					break;
				}

				sector = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at));
			}

			return chain;
		}
	}
}
