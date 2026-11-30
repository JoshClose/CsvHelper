using System.Buffers.Binary;
using System.Text;

namespace CsvHelper.Excel.Tests.Compound;

/// <summary>
/// A compound file ([MS-CFB]) built in memory for the tests: its storages and streams, in version 3 or 4, with the
/// layouts of the producers Phase 10 checked as knobs: Excel's extra FAT sectors and red root, LibreOffice's all-red tree,
/// POI's all-black unbalanced tree, minor version and FAT sector every 128 sectors, msoffcrypto-tool's DIFAT that lists one
/// sector more and ends in <c>FREESECT</c> and its small streams in regular sectors, a writer's mini stream first in the
/// file, and Excel 2007's partial last sector. Its <see cref="Built"/> says where everything went, so a test can damage
/// the file where it means to.
/// </summary>
internal sealed class TestCompoundFile
{
	/// <summary>A sector no chain has.</summary>
	public const uint FreeSector = 0xFFFFFFFF;

	/// <summary>The last sector of a chain.</summary>
	public const uint EndOfChain = 0xFFFFFFFE;

	/// <summary>A FAT sector's own entry.</summary>
	public const uint FatSector = 0xFFFFFFFD;

	/// <summary>A DIFAT sector's own entry.</summary>
	public const uint DifatSector = 0xFFFFFFFC;

	/// <summary>No entry: the end of a branch of a storage's tree.</summary>
	public const uint NoStream = 0xFFFFFFFF;

	/// <summary>The FAT sectors the header lists.</summary>
	public const int HeaderDifat = 109;

	private readonly List<Node> nodes = [new Node("Root Entry", -1, null)];
	private readonly Dictionary<string, int> storages = [];

	/// <summary>The major version, 3 or 4.</summary>
	public int Version { get; set; } = 3;

	/// <summary>The sector shift; 0 for the version's own, 9 or 12.</summary>
	public int SectorShift { get; set; }

	/// <summary>The minor version: Excel's <c>0x3E</c>, POI's <c>0x3B</c>, or another writer's <c>0x21</c>.</summary>
	public ushort MinorVersion { get; set; } = 0x3E;

	/// <summary>The shape of each storage's tree.</summary>
	public TreeShape Shape { get; set; } = TreeShape.Balanced;

	/// <summary>The entries' colours.</summary>
	public TreeColours Colours { get; set; } = TreeColours.Black;

	/// <summary>Where the FAT's sectors go.</summary>
	public FatPlacement Fat { get; set; } = FatPlacement.First;

	/// <summary>FAT sectors past those the file needs, their entries free, as Excel declares 3 for 46 sectors.</summary>
	public int ExtraFatSectors { get; set; }

	/// <summary>Whether the DIFAT lists one sector more than the header's count (the mini FAT's) and ends in <c>FREESECT</c>, as msoffcrypto-tool's does.</summary>
	public bool DifatListsOneMore { get; set; }

	/// <summary>Whether the directory comes first in the file, at sector 0, as POI puts its first directory sector.</summary>
	public bool DirectoryFirst { get; set; }

	/// <summary>Whether the mini stream comes first in the file, as in POI's XOR test file.</summary>
	public bool MiniStreamFirst { get; set; }

	/// <summary>Whether the file ends where its last stream does, in a partial sector, as Excel 2007's can.</summary>
	public bool CutLastSector { get; set; }

	/// <summary>Whether version 3's sizes have garbage in their high 32 bits, which readers ignore.</summary>
	public bool SizeHighBits { get; set; }

	/// <summary>Streams under 4,096 bytes stored in regular sectors anyway, where no reader looks, as msoffcrypto-tool's small packages are.</summary>
	public HashSet<string> InRegularSectors { get; } = [];

	/// <summary>The shapes of a storage's tree.</summary>
	public enum TreeShape
	{
		/// <summary>Sorted as the spec's order says, and balanced.</summary>
		Balanced,

		/// <summary>Balanced, but in the order the entries were added, not sorted.</summary>
		Unsorted,

		/// <summary>Sorted, each entry the right sibling of the one before: a list, unbalanced.</summary>
		RightChain,

		/// <summary>Sorted, each entry the left sibling of the one after: a list the other way.</summary>
		LeftChain,
	}

	/// <summary>The entries' colours.</summary>
	public enum TreeColours
	{
		/// <summary>Every entry black, as Excel's <c>.xls</c> and POI's files.</summary>
		Black,

		/// <summary>Every entry red, as LibreOffice's files.</summary>
		AllRed,

		/// <summary>The root entry red, as Excel's encrypted files.</summary>
		RedRoot,
	}

	/// <summary>Where the FAT's sectors go.</summary>
	public enum FatPlacement
	{
		/// <summary>First in the file (after the directory or mini stream when those come first), with the DIFAT's.</summary>
		First,

		/// <summary>Last in the file, after the streams, with the DIFAT's.</summary>
		Last,

		/// <summary>One every 128 sectors (in version 3; 1,024 in version 4), at the start of the sectors it covers, as POI's.</summary>
		Every128,
	}

	/// <summary>Adds a stream, and the storages of its path.</summary>
	/// <param name="path">The stream's path, its storages' names before it, separated by <c>/</c>.</param>
	/// <param name="data">The stream's bytes.</param>
	/// <returns>This file.</returns>
	public TestCompoundFile Add(string path, byte[] data)
	{
		var parts = path.Split('/');
		var parent = Storage(parts, parts.Length - 1);
		nodes.Add(new Node(parts[parts.Length - 1], parent, data) { Path = path });

		return this;
	}

	/// <summary>Adds a storage, and the storages of its path.</summary>
	/// <param name="path">The storage's path.</param>
	/// <returns>This file.</returns>
	public TestCompoundFile AddStorage(string path)
	{
		var parts = path.Split('/');
		Storage(parts, parts.Length);

		return this;
	}

	/// <summary>The file's bytes.</summary>
	/// <returns>The bytes.</returns>
	public byte[] ToArray() => Build().Bytes;

	/// <summary>Builds the file.</summary>
	/// <returns>The file's bytes, and where everything went.</returns>
	public Built Build()
	{
		var shift = SectorShift == 0 ? (Version == 4 ? 12 : 9) : SectorShift;
		var sectorSize = 1 << shift;
		var perFat = sectorSize / 4;
		var perDirectory = sectorSize / 128;

		// The mini stream: each small stream in whole 64-byte mini sectors, in the order the streams were added.
		var miniFat = new List<uint>();
		var mini = new MemoryStream();
		foreach (var node in nodes.Where(n => n.Data is { Length: > 0 and < 4096 } && !InRegularSectors.Contains(n.Path!)))
		{
			var count = (node.Data!.Length + 63) / 64;
			node.Start = (uint)miniFat.Count;
			node.InMini = true;
			for (var i = 0; i < count; i++)
			{
				miniFat.Add(i + 1 < count ? (uint)(miniFat.Count + 1) : EndOfChain);
			}

			mini.Write(node.Data, 0, node.Data.Length);
			mini.Write(new byte[(count * 64) - node.Data.Length], 0, (count * 64) - node.Data.Length);
		}

		var miniBytes = mini.ToArray();

		// The parts of the file in sectors, in order, but for the FAT and the DIFAT.
		var directoryBytes = Directory(perDirectory);
		var miniFatBytes = Entries(miniFat, sectorSize);
		var parts = new List<(string Name, byte[] Data)>();
		if (MiniStreamFirst)
		{
			parts.Add(("mini stream", miniBytes));
		}

		if (DirectoryFirst)
		{
			parts.Add(("directory", directoryBytes));
		}

		var tail = new List<(string Name, byte[] Data)>();
		if (!DirectoryFirst)
		{
			tail.Add(("directory", directoryBytes));
		}

		tail.Add(("mini FAT", miniFatBytes));
		if (!MiniStreamFirst)
		{
			tail.Add(("mini stream", miniBytes));
		}

		foreach (var node in nodes.Where(n => n.Data is { Length: > 0 } && !n.InMini))
		{
			tail.Add((node.Path!, node.Data!));
		}

		// The FAT's and DIFAT's sectors, which count themselves.
		var data = parts.Concat(tail).Sum(p => Sectors(p.Data.Length, sectorSize));
		var fatCount = 1;
		var difatCount = 0;
		while (true)
		{
			var total = data + fatCount + difatCount;
			var fat = ((total + perFat - 1) / perFat) + ExtraFatSectors;
			var listed = fat + (DifatListsOneMore ? 1 : 0);
			var difat = listed > HeaderDifat ? (listed - HeaderDifat + perFat - 2) / (perFat - 1) : 0;
			if (fat == fatCount && difat == difatCount)
			{
				break;
			}

			(fatCount, difatCount) = (fat, difat);
		}

		// Each sector's owner, in the file's order.
		var owners = new List<string>();
		var fatSectors = new List<int>();
		var difatSectors = new List<int>();
		var placed = new Dictionary<string, List<int>>();
		void Place(string name, int sectors)
		{
			var list = placed.TryGetValue(name, out var found) ? found : placed[name] = [];
			for (var i = 0; i < sectors; i++)
			{
				if (Fat == FatPlacement.Every128)
				{
					while (owners.Count % perFat == 0 && fatSectors.Count < fatCount)
					{
						fatSectors.Add(owners.Count);
						owners.Add("FAT");
					}
				}

				list.Add(owners.Count);
				owners.Add(name);
			}
		}

		void PlaceFat()
		{
			for (var i = 0; i < fatCount; i++)
			{
				fatSectors.Add(owners.Count);
				owners.Add("FAT");
			}

			for (var i = 0; i < difatCount; i++)
			{
				difatSectors.Add(owners.Count);
				owners.Add("DIFAT");
			}
		}

		foreach (var (name, bytes) in parts)
		{
			Place(name, Sectors(bytes.Length, sectorSize));
		}

		if (Fat == FatPlacement.First)
		{
			PlaceFat();
		}

		if (Fat == FatPlacement.Every128)
		{
			Place("DIFAT", difatCount);
			difatSectors.AddRange(placed["DIFAT"]);
		}

		foreach (var (name, bytes) in tail)
		{
			Place(name, Sectors(bytes.Length, sectorSize));
		}

		if (Fat == FatPlacement.Last)
		{
			PlaceFat();
		}

		while (fatSectors.Count < fatCount)
		{
			fatSectors.Add(owners.Count);
			owners.Add("FAT");
		}

		// The FAT: each part's chain, the FAT's and DIFAT's sectors marked.
		var table = Enumerable.Repeat(FreeSector, fatCount * perFat).ToArray();
		foreach (var list in placed.Where(p => p.Key != "DIFAT").Select(p => p.Value))
		{
			for (var i = 0; i < list.Count; i++)
			{
				table[list[i]] = i + 1 < list.Count ? (uint)list[i + 1] : EndOfChain;
			}
		}

		fatSectors.ForEach(s => table[s] = FatSector);
		difatSectors.ForEach(s => table[s] = DifatSector);

		// Each stream's first sector, and the root's (the mini stream's).
		uint First(string name) => placed.TryGetValue(name, out var list) && list.Count > 0 ? (uint)list[0] : EndOfChain;
		foreach (var node in nodes.Where(n => n.Data is not null && !n.InMini))
		{
			node.Start = node.Data!.Length == 0 ? EndOfChain : First(node.Path!);
		}

		nodes[0].Start = First("mini stream");
		directoryBytes = Directory(perDirectory, miniBytes.Length);

		// The file: the header's sector, then each sector's bytes.
		var file = new byte[(owners.Count + 1L) * sectorSize];
		var offsets = new Dictionary<string, int>();
		var contents = parts.Concat(tail).ToDictionary(p => p.Name, p => p.Name == "directory" ? directoryBytes : p.Data);
		for (var sector = 0; sector < owners.Count; sector++)
		{
			var owner = owners[sector];
			var at = (sector + 1) * sectorSize;
			if (owner == "FAT")
			{
				var index = fatSectors.IndexOf(sector);
				for (var i = 0; i < perFat; i++)
				{
					BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + (i * 4)), table[(index * perFat) + i]);
				}
			}
			else if (owner != "DIFAT")
			{
				var nth = offsets.TryGetValue(owner, out var n) ? n : 0;
				offsets[owner] = nth + 1;
				var bytes = contents[owner];
				var start = nth * sectorSize;
				Array.Copy(bytes, start, file, at, Math.Min(sectorSize, bytes.Length - start));
			}
		}

		// The DIFAT: the header's 109 entries, then its sectors, each ending with the next one's number.
		var listedSectors = fatSectors.Select(s => (uint)s).ToList();
		if (DifatListsOneMore)
		{
			listedSectors.Add(First("mini FAT") == EndOfChain ? First("directory") : First("mini FAT"));
		}

		var header = Header(shift, fatCount, difatCount, First("directory"), First("mini FAT"), miniFat.Count, difatSectors, listedSectors);
		header.CopyTo(file, 0);
		for (var d = 0; d < difatSectors.Count; d++)
		{
			var at = (difatSectors[d] + 1) * sectorSize;
			for (var i = 0; i < perFat - 1; i++)
			{
				var index = HeaderDifat + (d * (perFat - 1)) + i;
				BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + (i * 4)), index < listedSectors.Count ? listedSectors[index] : FreeSector);
			}

			var next = d + 1 < difatSectors.Count ? (uint)difatSectors[d + 1] : (DifatListsOneMore ? FreeSector : EndOfChain);
			BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + sectorSize - 4), next);
		}

		if (CutLastSector)
		{
			var last = owners[owners.Count - 1];
			var bytes = contents[last];
			var used = bytes.Length - ((Sectors(bytes.Length, sectorSize) - 1) * sectorSize);
			Array.Resize(ref file, file.Length - sectorSize + used);
		}

		return new Built(file, sectorSize, nodes.Select((n, i) => (n, i)).ToDictionary(p => p.n.Path ?? p.n.Name, p => p.i), fatSectors, difatSectors, placed);
	}

	/// <summary>The sectors bytes take.</summary>
	/// <param name="length">The bytes.</param>
	/// <param name="sectorSize">The sector size.</param>
	/// <returns>The sectors.</returns>
	private static int Sectors(int length, int sectorSize) => (length + sectorSize - 1) / sectorSize;

	/// <summary>A table's entries as bytes, padded with <see cref="FreeSector"/> to whole sectors.</summary>
	/// <param name="entries">The entries.</param>
	/// <param name="sectorSize">The sector size.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Entries(List<uint> entries, int sectorSize)
	{
		var bytes = new byte[Sectors(entries.Count * 4, sectorSize) * sectorSize];
		for (var i = 0; i < bytes.Length / 4; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), i < entries.Count ? entries[i] : FreeSector);
		}

		return bytes;
	}

	/// <summary>The order of a storage's children, as [MS-CFB] says: the shorter name first, then by upper case.</summary>
	/// <param name="a">A name.</param>
	/// <param name="b">Another.</param>
	/// <returns>Their order.</returns>
	private static int Compare(string a, string b) =>
		a.Length != b.Length ? a.Length.CompareTo(b.Length) : string.CompareOrdinal(a.ToUpperInvariant(), b.ToUpperInvariant());

	/// <summary>The storage of a path's first parts, made where it is missing.</summary>
	/// <param name="parts">The path's names.</param>
	/// <param name="count">How many of them name storages.</param>
	/// <returns>The storage's entry.</returns>
	private int Storage(string[] parts, int count)
	{
		var parent = 0;
		for (var i = 0; i < count; i++)
		{
			var path = string.Join("/", parts.Take(i + 1));
			if (!storages.TryGetValue(path, out var found))
			{
				nodes.Add(new Node(parts[i], parent, null) { Path = path });
				found = storages[path] = nodes.Count - 1;
			}

			parent = found;
		}

		return parent;
	}

	/// <summary>The directory's bytes: every entry, then unused ones to whole sectors.</summary>
	/// <param name="perSector">The entries of a sector.</param>
	/// <param name="miniLength">The mini stream's size, the root's.</param>
	/// <returns>The bytes.</returns>
	private byte[] Directory(int perSector, int miniLength = 0)
	{
		var count = ((nodes.Count + perSector - 1) / perSector) * perSector;
		var bytes = new byte[count * 128];
		var left = Enumerable.Repeat(NoStream, nodes.Count).ToArray();
		var right = Enumerable.Repeat(NoStream, nodes.Count).ToArray();
		var child = Enumerable.Repeat(NoStream, nodes.Count).ToArray();
		var byParent = Enumerable.Range(1, nodes.Count - 1).ToLookup(i => nodes[i].Parent);
		for (var storage = 0; storage < nodes.Count; storage++)
		{
			var children = byParent[storage].ToList();
			if (Shape != TreeShape.Unsorted)
			{
				children.Sort((a, b) => Compare(nodes[a].Name, nodes[b].Name));
			}

			child[storage] = Tree(children, 0, children.Count - 1, left, right);
		}

		for (var id = 0; id < count; id++)
		{
			var entry = bytes.AsSpan(id * 128, 128);
			if (id >= nodes.Count)
			{
				BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x44), NoStream);
				BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x48), NoStream);
				BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x4C), NoStream);
				continue;
			}

			var node = nodes[id];
			var name = Encoding.Unicode.GetBytes(node.Name);
			name.CopyTo(entry);
			BinaryPrimitives.WriteUInt16LittleEndian(entry.Slice(0x40), (ushort)(name.Length + 2));
			entry[0x42] = (byte)(id == 0 ? 5 : node.Data is null ? 1 : 2);
			entry[0x43] = (byte)(Colours == TreeColours.AllRed || (Colours == TreeColours.RedRoot && id == 0) ? 0 : 1);
			BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x44), left[id]);
			BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x48), right[id]);
			BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x4C), child[id]);
			var size = (ulong)(id == 0 ? miniLength : node.Data?.Length ?? 0);
			if (SizeHighBits && Version == 3 && size > 0)
			{
				size |= 0xDEADBEEF00000000;
			}

			BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x74), id == 0 || node.Data is not null ? node.Start : 0);
			BinaryPrimitives.WriteUInt64LittleEndian(entry.Slice(0x78), size);
		}

		return bytes;
	}

	/// <summary>Links a storage's children, a range of them, as the tree's shape says.</summary>
	/// <param name="children">The children, in order.</param>
	/// <param name="low">The range's first.</param>
	/// <param name="high">The range's last.</param>
	/// <param name="left">The entries' left links.</param>
	/// <param name="right">The entries' right links.</param>
	/// <returns>The range's top, or <see cref="NoStream"/>.</returns>
	private uint Tree(List<int> children, int low, int high, uint[] left, uint[] right)
	{
		if (low > high)
		{
			return NoStream;
		}

		// The lists are linked in a loop, so that a branch a hundred thousand deep doesn't need as deep a stack.
		if (Shape == TreeShape.RightChain)
		{
			for (var i = low; i < high; i++)
			{
				right[children[i]] = (uint)children[i + 1];
			}

			return (uint)children[low];
		}

		if (Shape == TreeShape.LeftChain)
		{
			for (var i = high; i > low; i--)
			{
				left[children[i]] = (uint)children[i - 1];
			}

			return (uint)children[high];
		}

		var middle = (low + high) / 2;
		left[children[middle]] = Tree(children, low, middle - 1, left, right);
		right[children[middle]] = Tree(children, middle + 1, high, left, right);

		return (uint)children[middle];
	}

	/// <summary>The header's sector: 512 bytes, then zeros to the sector's end.</summary>
	/// <param name="shift">The sector shift.</param>
	/// <param name="fatCount">The FAT sectors the header declares.</param>
	/// <param name="difatCount">The DIFAT sectors.</param>
	/// <param name="directory">The directory's first sector.</param>
	/// <param name="miniFat">The mini FAT's first sector.</param>
	/// <param name="miniSectors">The mini stream's sectors.</param>
	/// <param name="difatSectors">The DIFAT's sectors.</param>
	/// <param name="listed">The FAT sectors the DIFAT lists.</param>
	/// <returns>The bytes.</returns>
	private byte[] Header(int shift, int fatCount, int difatCount, uint directory, uint miniFat, int miniSectors, List<int> difatSectors, List<uint> listed)
	{
		var header = new byte[1 << shift];
		new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(header, 0);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x18), MinorVersion);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x1A), (ushort)Version);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x1C), 0xFFFE);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x1E), (ushort)shift);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x20), 6);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x28), Version == 4 ? (uint)DirectorySectors(directory) : 0);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x2C), (uint)fatCount);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x30), directory);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x38), 4096);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x3C), miniFat);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x40), miniFat == EndOfChain ? 0 : (uint)Sectors(miniSectors * 4, 1 << shift));
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x44), difatCount > 0 ? (uint)difatSectors[0] : EndOfChain);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x48), (uint)difatCount);
		for (var i = 0; i < HeaderDifat; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0x4C + (i * 4)), i < listed.Count ? listed[i] : FreeSector);
		}

		return header;

		int DirectorySectors(uint first) => first == EndOfChain ? 0 : Sectors(((nodes.Count + (1 << (shift - 7)) - 1) >> (shift - 7)) << 7, 1 << shift);
	}

	/// <summary>A storage or a stream.</summary>
	/// <param name="Name">Its name.</param>
	/// <param name="Parent">Its storage's entry; -1 for the root.</param>
	/// <param name="Data">A stream's bytes; <see langword="null"/> for a storage.</param>
	private sealed record Node(string Name, int Parent, byte[]? Data)
	{
		/// <summary>Its path, its storages' names and its own separated by <c>/</c>; <see langword="null"/> for the root.</summary>
		public string? Path { get; init; }

		/// <summary>Its first sector, or mini sector.</summary>
		public uint Start { get; set; } = EndOfChain;

		/// <summary>Whether it is in the mini stream.</summary>
		public bool InMini { get; set; }
	}

	/// <summary>A file built: its bytes, and where its parts are.</summary>
	/// <param name="Bytes">The file's bytes.</param>
	/// <param name="SectorSize">The sector size.</param>
	/// <param name="Ids">Each entry's number, by path; the root's by its name, <c>Root Entry</c>.</param>
	/// <param name="FatSectors">The FAT's sectors, in order.</param>
	/// <param name="DifatSectors">The DIFAT's sectors, in order.</param>
	/// <param name="Sectors">The sectors of each part in regular sectors: the directory, the mini FAT, the mini stream, and each stream by its path.</param>
	internal sealed record Built(byte[] Bytes, int SectorSize, Dictionary<string, int> Ids, List<int> FatSectors, List<int> DifatSectors, Dictionary<string, List<int>> Sectors)
	{
		/// <summary>Where a sector starts in the file.</summary>
		/// <param name="sector">The sector.</param>
		/// <returns>Its offset.</returns>
		public int SectorOffset(int sector) => (sector + 1) * SectorSize;

		/// <summary>Where a directory entry starts in the file.</summary>
		/// <param name="id">The entry.</param>
		/// <returns>Its offset.</returns>
		public int EntryOffset(int id) => SectorOffset(Sectors["directory"][id / (SectorSize / 128)]) + ((id % (SectorSize / 128)) * 128);

		/// <summary>Sets a sector's FAT entry.</summary>
		/// <param name="sector">The sector.</param>
		/// <param name="next">Its next sector, or a special value.</param>
		public void SetFat(int sector, uint next) =>
			BinaryPrimitives.WriteUInt32LittleEndian(Bytes.AsSpan(SectorOffset(FatSectors[sector / (SectorSize / 4)]) + ((sector % (SectorSize / 4)) * 4)), next);

		/// <summary>Sets 4 bytes of the header.</summary>
		/// <param name="offset">Where in the header.</param>
		/// <param name="value">The value.</param>
		public void SetHeader(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Bytes.AsSpan(offset), value);

		/// <summary>Sets 4 bytes of a directory entry.</summary>
		/// <param name="id">The entry.</param>
		/// <param name="offset">Where in the entry: <c>0x44</c> left, <c>0x48</c> right, <c>0x4C</c> child, <c>0x74</c> the first sector, <c>0x78</c> the size's low half.</param>
		/// <param name="value">The value.</param>
		public void SetEntry(int id, int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(Bytes.AsSpan(EntryOffset(id) + offset), value);

		/// <summary>The file as a stream.</summary>
		/// <returns>A stream over the bytes.</returns>
		public MemoryStream ToStream() => new(Bytes, false);
	}
}
