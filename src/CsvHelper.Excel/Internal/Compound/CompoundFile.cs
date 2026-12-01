using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// A compound file ([MS-CFB]), as password-protected workbooks and <c>.xls</c> workbooks are: its header, DIFAT, FAT, mini
/// FAT and directory, read at the open, and its streams by name, each a seekable <see cref="CompoundStream"/>. It owns its
/// <see cref="WorkbookInput"/>: disposing it disposes the input, the caller's stream unless that is left open.
/// </summary>
/// <remarks>
/// <para>
/// <b>What it holds.</b> The FAT, one entry per sector of the file and no more, however many FAT sectors the header
/// declares (Excel declares 3 for 46 sectors): the file's size / 128 in version 3, / 1,024 in version 4. The directory
/// and the mini FAT, each a held part under <see cref="PartLimits.MaxPartSize"/>. A visited set of the file's sectors, for
/// the chains' walks: a bit for each sector the input's length gives, held while the file is open, so a seekable stream
/// that claims a length its bytes don't have costs up to 256 MB for the most a FAT can hold (about 1 TB of 512-byte
/// sectors), and a longer one is refused before anything is allocated. Nothing else is allocated from a count or a size the
/// file or its input claims.
/// </para>
/// <para>
/// <b>What it accepts</b> (Phase 10's decisions 5 to 7): the oddities of every producer checked: Excel's extra FAT sectors
/// and red root, LibreOffice's all-red trees, POI's unbalanced all-black ones and its FAT sector every 128 sectors,
/// msoffcrypto-tool's DIFAT that lists one sector more than the header's count and ends in <c>FREESECT</c>, Excel 2007's
/// partial last sector, and version 3 sizes' high 32 bits, which are ignored. It refuses what safety or meaning needs:
/// a sector past the file, a chain that comes back to a sector or is short of its stream's size, a structure's sector cut
/// short, and a root that isn't the directory's first entry. The FAT's, DIFAT's and structures' sectors must be whole;
/// only a stream's last sector may be cut at the file's end.
/// </para>
/// <para>
/// <b>Finding streams.</b> A storage's tree is walked in full, in order, iteratively, with a visited set, comparing names
/// ignoring case: colours and order are never trusted, so an unsorted tree or a list a hundred thousand deep is walked
/// alike, and a link past the directory or back to an entry seen ends its branch. Of two entries of one name, the first in
/// the walk's order counts. A stream under 4,096 bytes is in the mini stream, whatever the header's cutoff says.
/// </para>
/// <para>
/// <b>Sync and async.</b> The open is written once for both modes, with an <c>async</c> flag, as the package layer's is;
/// the streams read synchronously or asynchronously as they are asked. One reader at a time.
/// </para>
/// </remarks>
internal sealed class CompoundFile : IDisposable, IAsyncDisposable
{
	/// <summary>The directory entry of the root storage.</summary>
	public const int RootId = 0;

	/// <summary>The size from which a stream is in the file's sectors rather than in the mini stream: always 4,096 (decision 6).</summary>
	public const int MiniStreamCutoff = 4096;

	/// <summary>The shift of the mini stream's sectors, 64 bytes each.</summary>
	private const int MiniSectorShift = 6;

	/// <summary>The most bytes of FAT sectors read at once, when they are consecutive.</summary>
	private const int FatReadSize = 65536;

	private readonly WorkbookInput input;
	private readonly int majorVersion;
	private readonly int sectorShift;
	private readonly long sectorCount;
	private readonly uint[] fat;
	private readonly uint[] miniFat;
	private readonly byte[] directory;
	private readonly VisitedSet visited;
	private CompoundStream? miniStream;
	private VisitedSet? miniVisited;
	private bool disposed;

	/// <summary>Creates the file over what its open read.</summary>
	/// <param name="input">The input, which the file owns.</param>
	/// <param name="majorVersion">The major version, 3 or 4.</param>
	/// <param name="sectorShift">The shift of the sector size.</param>
	/// <param name="sectorCount">The sectors of the file, a partial last one included.</param>
	/// <param name="fat">The FAT, at most one entry per sector of the file.</param>
	/// <param name="miniFat">The mini FAT.</param>
	/// <param name="directory">The directory, whole entries, the root first.</param>
	/// <param name="visited">The visited set of the file's sectors, clear.</param>
	private CompoundFile(WorkbookInput input, int majorVersion, int sectorShift, long sectorCount, uint[] fat, uint[] miniFat, byte[] directory, VisitedSet visited)
	{
		this.input = input;
		this.majorVersion = majorVersion;
		this.sectorShift = sectorShift;
		this.sectorCount = sectorCount;
		this.fat = fat;
		this.miniFat = miniFat;
		this.directory = directory;
		this.visited = visited;
	}

	/// <summary>Whether the file is disposed: its streams' reads then throw <see cref="ObjectDisposedException"/>.</summary>
	public bool IsDisposed => disposed;

	/// <summary>The workbook's byte budget, the input's: it counts the copy of a non-seekable input.</summary>
	public InflateGuard Guard => input.Guard;

	/// <summary>The major version: 3 (512-byte sectors, as Excel writes) or 4.</summary>
	public int MajorVersion => majorVersion;

	/// <summary>The size of the file's sectors: 512 or 4,096 bytes.</summary>
	public int SectorSize => 1 << sectorShift;

	/// <summary>The entries of the directory, used and unused: whole entries only.</summary>
	public int EntryCount => directory.Length / DirectoryEntry.Size;

	/// <summary>The entries of the FAT held: at most one per sector of the file.</summary>
	internal int FatLength => fat.Length;

	/// <summary>
	/// Opens the compound file of an input whose first bytes are a compound file's signature, as <see cref="WorkbookInput"/>
	/// checked them: reads its header, DIFAT, FAT, directory and mini FAT. The file owns the input: when the open fails,
	/// the input is disposed but for the caller's stream, which is the caller's to dispose then.
	/// </summary>
	/// <param name="input">The input, which can seek.</param>
	/// <param name="limits">The limits: the directory and the mini FAT are held parts under <see cref="PartLimits.MaxPartSize"/>.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous open.</param>
	/// <returns>A task whose result is the file.</returns>
	/// <exception cref="InvalidDataException">The file is damaged or cut short, or its directory or mini FAT passes <see cref="PartLimits.MaxPartSize"/>.</exception>
	public static async ValueTask<CompoundFile> OpenAsync(WorkbookInput input, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		try
		{
			return await ReadAsync(input, limits, async, cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			// Only what the open made: the caller's stream is the caller's to dispose when the open fails.
			input.LeaveOpen();
			if (async)
			{
				await input.DisposeAsync().ConfigureAwait(false);
			}
			else
			{
				input.Dispose();
			}

			throw;
		}
	}

	/// <summary>The entry of the directory with a number.</summary>
	/// <param name="id">The entry's number, less than <see cref="EntryCount"/>.</param>
	/// <returns>The entry.</returns>
	public DirectoryEntry Entry(int id) => new(directory, id);

	/// <summary>Finds an entry of a storage by its name, ignoring case: a stream or a storage, the first in the walk's order.</summary>
	/// <param name="storage">The storage's entry: <see cref="RootId"/>, or a storage found.</param>
	/// <param name="name">The name, such as <c>Workbook</c> or <c>\x06DataSpaces</c>.</param>
	/// <param name="id">The entry found.</param>
	/// <returns>Whether the storage has an entry of the name.</returns>
	public bool TryFind(int storage, string name, out int id)
	{
		id = Walk(storage, name, null);

		return id >= 0;
	}

	/// <summary>Finds a stream of a storage by its name, ignoring case: as <see cref="TryFind"/>, but only a stream.</summary>
	/// <param name="storage">The storage's entry.</param>
	/// <param name="name">The stream's name.</param>
	/// <param name="id">The stream's entry.</param>
	/// <returns>Whether the storage has a stream of the name.</returns>
	public bool TryFindStream(int storage, string name, out int id) => TryFind(storage, name, out id) && Entry(id).Type == DirectoryEntry.Stream;

	/// <summary>The entries of a storage, streams and storages, in the walk's order.</summary>
	/// <param name="storage">The storage's entry.</param>
	/// <returns>The entries' numbers.</returns>
	public List<int> Children(int storage)
	{
		var children = new List<int>();
		Walk(storage, null, children);

		return children;
	}

	/// <summary>The size of a stream: in version 3, its stored size's low 32 bits.</summary>
	/// <param name="id">The stream's entry.</param>
	/// <returns>The size, in bytes.</returns>
	public long SizeOf(int id)
	{
		var stored = Entry(id).StoredSize;

		if (majorVersion == 3)
		{
			return (long)(stored & 0xFFFFFFFF);
		}

		return stored > long.MaxValue ? long.MaxValue : (long)stored;
	}

	/// <summary>Opens a stream: its chain walked for the sectors its size needs, in the file or in the mini stream.</summary>
	/// <param name="id">The stream's entry.</param>
	/// <returns>The stream, at its start.</returns>
	/// <exception cref="InvalidOperationException">The entry is not a stream.</exception>
	/// <exception cref="InvalidDataException">The stream's chain, or the mini stream's, is short of its size, passes the file's sectors or comes back to one.</exception>
	/// <exception cref="ObjectDisposedException">The file is disposed.</exception>
	public CompoundStream OpenStream(int id)
	{
		if (disposed)
		{
			throw new ObjectDisposedException("ExcelWorkbook", "The workbook is disposed.");
		}

		var entry = Entry(id);
		if (entry.Type != DirectoryEntry.Stream)
		{
			throw new InvalidOperationException($"Entry {id} of the compound file is not a stream.");
		}

		var name = "stream " + Show(entry.Name);
		var size = SizeOf(id);
		if (size >= MiniStreamCutoff)
		{
			return new CompoundStream(this, input.Stream, SectorMap.Build(fat, entry.StartSector, size, sectorShift, true, sectorCount, visited, name), name);
		}

		if (size == 0)
		{
			return new CompoundStream(this, input.Stream, SectorMap.Build(fat, entry.StartSector, 0, sectorShift, true, sectorCount, visited, name), name);
		}

		var mini = MiniStream();
		var miniSectors = ((mini.Length - 1) >> MiniSectorShift) + 1;
		miniVisited ??= new VisitedSet(miniSectors);

		return new CompoundStream(this, mini, SectorMap.Build(miniFat, entry.StartSector, size, MiniSectorShift, false, miniSectors, miniVisited, name), name);
	}

	/// <summary>Makes disposing the file leave the caller's stream open, for an open that fails after the file's: a temporary copy is still deleted.</summary>
	public void LeaveInputOpen() => input.LeaveOpen();

	/// <summary>Disposes the file, and its input (a temporary copy is deleted, and the caller's stream disposed unless it is left open).</summary>
	public void Dispose()
	{
		if (disposed)
		{
			return;
		}

		disposed = true;
		input.Dispose();
	}

	/// <summary>Asynchronously disposes the file, and its input.</summary>
	/// <returns>A task that completes when they are disposed.</returns>
	public ValueTask DisposeAsync()
	{
		if (disposed)
		{
			return default;
		}

		disposed = true;

		return input.DisposeAsync();
	}

	/// <summary>
	/// The most bytes a held structure (the directory, the mini FAT) may take, and the limit's name for a message:
	/// <see cref="PartLimits.MaxPartSize"/>, or the largest array when that is less.
	/// </summary>
	/// <param name="maxPartSize">The limit of a held part.</param>
	/// <returns>The bytes, and the limit's name with its value.</returns>
	internal static (long Bytes, string Name) HeldLimit(long maxPartSize) =>
		maxPartSize <= Array.MaxLength
			? (maxPartSize, $"ExcelReaderOptions.MaxPartSize ({maxPartSize} bytes)")
			: (Array.MaxLength, $"the largest array .NET holds ({Array.MaxLength} bytes)");

	/// <summary>A name for a message: control characters, such as the <c>\x05</c> of property sets' names, written as <c>\x05</c>.</summary>
	/// <param name="name">The name.</param>
	/// <returns>Its text.</returns>
	internal static string Show(string name)
	{
		var text = new System.Text.StringBuilder(name.Length + 4);
		foreach (var c in name)
		{
			if (c < ' ')
			{
				text.Append("\\x").Append(((int)c).ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
			}
			else
			{
				text.Append(c);
			}
		}

		return text.ToString();
	}

	/// <summary>Reads the header, DIFAT, FAT, directory and mini FAT of the input.</summary>
	/// <param name="input">The input.</param>
	/// <param name="limits">The limits.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the file.</returns>
	/// <exception cref="InvalidDataException">The file is damaged or cut short, or passes a limit.</exception>
	private static async ValueTask<CompoundFile> ReadAsync(WorkbookInput input, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var stream = input.Stream;
		var length = stream.Length;
		var bytes = new byte[CompoundHeader.Length];
		if (await ReadAtAsync(stream, 0, bytes, bytes.Length, async, cancellationToken).ConfigureAwait(false) < bytes.Length)
		{
			throw new InvalidDataException($"The compound file is cut short: it is {length} bytes, shorter than its 512-byte header.");
		}

		var header = CompoundHeader.Parse(bytes);
		var shift = header.SectorShift;
		var sectorSize = 1 << shift;

		// Sector n starts at (n + 1) << shift, after the header's sector; a partial last sector counts. The count bounds the
		// visited set and the FAT, so a length past what a FAT can hold (a sparse file, or a stream that claims one) is
		// refused before anything is allocated from it.
		var sectorCount = length <= sectorSize ? 0 : ((length - sectorSize - 1) >> shift) + 1;
		if (sectorCount > Array.MaxLength)
		{
			throw new InvalidDataException(
				$"The compound file is too large: its {length} bytes are {sectorCount} sectors, more than a FAT of {Array.MaxLength} entries can hold.");
		}

		var visited = new VisitedSet(sectorCount);
		var fatSectors = await ReadDifatAsync(stream, header, sectorCount, visited, async, cancellationToken).ConfigureAwait(false);
		var fat = await ReadFatAsync(stream, fatSectors, shift, sectorCount, async, cancellationToken).ConfigureAwait(false);

		// Held whole, as parts are: under MaxPartSize, and an array's length.
		var (maxHeld, limit) = HeldLimit(limits.MaxPartSize);
		var directoryMap = SectorMap.Follow(fat, header.FirstDirectorySector, maxHeld, limit, shift, sectorCount, visited, "directory");
		var directory = await ReadAllAsync(stream, directoryMap, "directory", async, cancellationToken).ConfigureAwait(false);
		if (directory.Length < DirectoryEntry.Size || new DirectoryEntry(directory, RootId).Type != DirectoryEntry.Root)
		{
			throw new InvalidDataException("The compound file's directory is damaged: its first entry is not the root storage.");
		}

		var miniFatMap = SectorMap.Follow(fat, header.FirstMiniFatSector, maxHeld, limit, shift, sectorCount, visited, "mini FAT");
		var miniFatBytes = await ReadAllAsync(stream, miniFatMap, "mini FAT", async, cancellationToken).ConfigureAwait(false);
		var miniFat = new uint[miniFatBytes.Length / 4];
		for (var i = 0; i < miniFat.Length; i++)
		{
			miniFat[i] = BinaryPrimitives.ReadUInt32LittleEndian(miniFatBytes.AsSpan(i * 4));
		}

		return new CompoundFile(input, header.MajorVersion, shift, sectorCount, fat, miniFat, directory, visited);
	}

	/// <summary>
	/// Reads the DIFAT: the FAT sectors the header lists, then those of the DIFAT's chain, until the header's count of FAT
	/// sectors is found or the list ends (<c>FREESECT</c> or <c>ENDOFCHAIN</c>). Each FAT and DIFAT sector must be in the
	/// file and listed once, so there are at most as many as the file has sectors.
	/// </summary>
	/// <param name="stream">The file.</param>
	/// <param name="header">The header.</param>
	/// <param name="sectorCount">The file's sectors.</param>
	/// <param name="visited">The visited set, clear; cleared again when the read ends.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the FAT sectors, in the FAT's order.</returns>
	/// <exception cref="InvalidDataException">A FAT or DIFAT sector is past the file or listed twice, or the DIFAT is cut short.</exception>
	private static async ValueTask<List<uint>> ReadDifatAsync(Stream stream, CompoundHeader header, long sectorCount, VisitedSet visited, bool async, CancellationToken cancellationToken)
	{
		var wanted = header.FatSectorCount;
		var fatSectors = new List<uint>((int)Math.Min(wanted, CompoundHeader.DifatEntries));
		var difatSectors = new List<uint>();
		try
		{
			var ended = false;
			for (var i = 0; i < CompoundHeader.DifatEntries && fatSectors.Count < wanted && !ended; i++)
			{
				ended = !AddFatSector(fatSectors, header.Difat(i), sectorCount, visited);
			}

			var sectorSize = 1 << header.SectorShift;
			var perSector = (sectorSize / 4) - 1;
			var sector = header.FirstDifatSector;
			byte[]? buffer = null;
			while (!ended && fatSectors.Count < wanted && sector is not (SectorMap.EndOfChain or SectorMap.FreeSector))
			{
				cancellationToken.ThrowIfCancellationRequested();
				if (sector > SectorMap.MaxRegularSector || sector >= sectorCount || !visited.TrySet(sector))
				{
					throw new InvalidDataException($"The compound file's DIFAT is damaged: its chain reaches sector {sector}, past the file's {sectorCount} sectors or listed already.");
				}

				difatSectors.Add(sector);
				buffer ??= new byte[sectorSize];
				if (await ReadAtAsync(stream, (sector + 1L) << header.SectorShift, buffer, sectorSize, async, cancellationToken).ConfigureAwait(false) < sectorSize)
				{
					throw new InvalidDataException($"The compound file's DIFAT is cut short: the file ends inside its sector {sector}.");
				}

				for (var i = 0; i < perSector && fatSectors.Count < wanted && !ended; i++)
				{
					ended = !AddFatSector(fatSectors, BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i * 4)), sectorCount, visited);
				}

				sector = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(perSector * 4));
			}
		}
		finally
		{
			foreach (var sector in fatSectors)
			{
				visited.Clear(sector);
			}

			foreach (var sector in difatSectors)
			{
				visited.Clear(sector);
			}
		}

		return fatSectors;
	}

	/// <summary>Adds a FAT sector the DIFAT lists, unless the list ends there.</summary>
	/// <param name="fatSectors">The FAT sectors so far.</param>
	/// <param name="sector">The DIFAT's entry.</param>
	/// <param name="sectorCount">The file's sectors.</param>
	/// <param name="visited">The visited set.</param>
	/// <returns>Whether the entry was a sector; <see langword="false"/> at the list's end, <c>FREESECT</c> or <c>ENDOFCHAIN</c>.</returns>
	/// <exception cref="InvalidDataException">The sector is past the file, or listed already.</exception>
	private static bool AddFatSector(List<uint> fatSectors, uint sector, long sectorCount, VisitedSet visited)
	{
		if (sector is SectorMap.FreeSector or SectorMap.EndOfChain)
		{
			return false;
		}

		if (sector > SectorMap.MaxRegularSector || sector >= sectorCount || !visited.TrySet(sector))
		{
			throw new InvalidDataException($"The compound file's DIFAT is damaged: it lists FAT sector {sector}, past the file's {sectorCount} sectors or listed already.");
		}

		fatSectors.Add(sector);

		return true;
	}

	/// <summary>Reads the FAT: one entry per sector of the file at most; FAT sectors whose entries are all past the file aren't read.</summary>
	/// <param name="stream">The file.</param>
	/// <param name="fatSectors">The FAT sectors, in order.</param>
	/// <param name="shift">The shift of the sector size.</param>
	/// <param name="sectorCount">The file's sectors.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the FAT.</returns>
	/// <exception cref="InvalidDataException">The file ends inside a FAT sector.</exception>
	private static async ValueTask<uint[]> ReadFatAsync(Stream stream, List<uint> fatSectors, int shift, long sectorCount, bool async, CancellationToken cancellationToken)
	{
		var sectorSize = 1 << shift;
		var perSector = sectorSize / 4;
		// At most Array.MaxLength entries: the open refused more sectors than that.
		var length = Math.Min((long)fatSectors.Count * perSector, sectorCount);
		var fat = new uint[length];
		var used = (int)((length + perSector - 1) / perSector);
		byte[]? buffer = null;
		for (var first = 0; first < used;)
		{
			cancellationToken.ThrowIfCancellationRequested();

			// A run of consecutive FAT sectors, read at once.
			var run = 1;
			while (first + run < used && run < FatReadSize / sectorSize && fatSectors[first + run] == fatSectors[first] + run)
			{
				run++;
			}

			buffer ??= new byte[(int)Math.Min(FatReadSize, (long)used * sectorSize)];
			var bytes = run * sectorSize;
			if (await ReadAtAsync(stream, (fatSectors[first] + 1L) << shift, buffer, bytes, async, cancellationToken).ConfigureAwait(false) < bytes)
			{
				throw new InvalidDataException($"The compound file's FAT is cut short: the file ends inside its sector {fatSectors[first]}.");
			}

			var start = (long)first * perSector;
			var count = (int)Math.Min((long)run * perSector, length - start);
			for (var i = 0; i < count; i++)
			{
				fat[start + i] = BinaryPrimitives.ReadUInt32LittleEndian(buffer.AsSpan(i * 4));
			}

			first += run;
		}

		return fat;
	}

	/// <summary>Reads a structure held whole: the directory, or the mini FAT.</summary>
	/// <param name="stream">The file.</param>
	/// <param name="map">The structure's sectors.</param>
	/// <param name="what">What it is, for errors.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is its bytes, whole sectors.</returns>
	/// <exception cref="InvalidDataException">The file ends inside one of its sectors.</exception>
	private static async ValueTask<byte[]> ReadAllAsync(Stream stream, SectorMap map, string what, bool async, CancellationToken cancellationToken)
	{
		var bytes = new byte[map.Length];
		var done = 0;
		while (done < bytes.Length)
		{
			var at = map.Locate(done, out var available);
			var count = (int)available;
			if (await ReadAtAsync(stream, at, bytes, done, count, async, cancellationToken).ConfigureAwait(false) < count)
			{
				throw new InvalidDataException($"The compound file's {what} is cut short: the file ends inside it.");
			}

			done += count;
		}

		return bytes;
	}

	/// <summary>Reads bytes at an offset of the file into the start of a buffer, until they are read or the file ends.</summary>
	/// <param name="stream">The file.</param>
	/// <param name="offset">Where in the file.</param>
	/// <param name="buffer">Where the bytes go.</param>
	/// <param name="count">The bytes to read.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the bytes read: fewer than <paramref name="count"/> only at the file's end.</returns>
	private static ValueTask<int> ReadAtAsync(Stream stream, long offset, byte[] buffer, int count, bool async, CancellationToken cancellationToken) =>
		ReadAtAsync(stream, offset, buffer, 0, count, async, cancellationToken);

	/// <summary>Reads bytes at an offset of the file, until they are read or the file ends.</summary>
	/// <param name="stream">The file.</param>
	/// <param name="offset">Where in the file.</param>
	/// <param name="buffer">Where the bytes go.</param>
	/// <param name="start">Where in <paramref name="buffer"/> the first byte goes.</param>
	/// <param name="count">The bytes to read.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the bytes read: fewer than <paramref name="count"/> only at the file's end.</returns>
	private static async ValueTask<int> ReadAtAsync(Stream stream, long offset, byte[] buffer, int start, int count, bool async, CancellationToken cancellationToken)
	{
		if (offset >= stream.Length)
		{
			return 0;
		}

		stream.Position = offset;
		var done = 0;
		while (done < count)
		{
			var read = async
				? await stream.ReadAsync(buffer, start + done, count - done, cancellationToken).ConfigureAwait(false)
				: stream.Read(buffer, start + done, count - done);
			if (read == 0)
			{
				break;
			}

			done += read;
		}

		return done;
	}

	/// <summary>The mini stream: the root's stream, in the file's sectors, made at the first stream under the cutoff.</summary>
	/// <returns>The mini stream.</returns>
	/// <exception cref="InvalidDataException">The root's chain is short of its size, passes the file's sectors or comes back to one.</exception>
	private CompoundStream MiniStream()
	{
		if (miniStream is null)
		{
			var root = Entry(RootId);
			var size = SizeOf(RootId);
			var map = SectorMap.Build(fat, root.StartSector, size, sectorShift, true, sectorCount, visited, "mini stream");
			miniStream = new CompoundStream(this, input.Stream, map, "mini stream");
		}

		return miniStream;
	}

	/// <summary>
	/// Walks a storage's tree in order, iteratively, with a visited set: a link past the directory or back to an entry seen
	/// ends its branch. Finds the first entry of a name, a stream or a storage, or lists them all.
	/// </summary>
	/// <param name="storage">The storage's entry.</param>
	/// <param name="name">The name to find, or <see langword="null"/> to list.</param>
	/// <param name="children">Where the entries listed go, or <see langword="null"/> to find.</param>
	/// <returns>The entry found, or -1.</returns>
	private int Walk(int storage, string? name, List<int>? children)
	{
		var count = EntryCount;
		if (storage < 0 || storage >= count || Entry(storage).Type is not (DirectoryEntry.Storage or DirectoryEntry.Root))
		{
			return -1;
		}

		var seen = new VisitedSet(count);
		var stack = new Stack<int>();
		var node = Link(Entry(storage).Child, count);
		seen.TrySet((uint)storage);
		while (true)
		{
			while (node >= 0 && seen.TrySet((uint)node))
			{
				stack.Push(node);
				node = Link(Entry(node).Left, count);
			}

			if (stack.Count == 0)
			{
				return -1;
			}

			var current = stack.Pop();
			var entry = Entry(current);
			if (entry.Type is DirectoryEntry.Storage or DirectoryEntry.Stream)
			{
				if (name is null)
				{
					children!.Add(current);
				}
				else if (entry.HasName(name))
				{
					return current;
				}
			}

			node = Link(entry.Right, count);
		}
	}

	/// <summary>An entry's link in its storage's tree, as an entry's number.</summary>
	/// <param name="link">The link.</param>
	/// <param name="count">The directory's entries.</param>
	/// <returns>The entry, or -1 for none or one past the directory.</returns>
	private static int Link(uint link, int count) => link < (uint)count ? (int)link : -1;
}
