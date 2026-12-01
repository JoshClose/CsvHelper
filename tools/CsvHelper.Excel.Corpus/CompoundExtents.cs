using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Where a stream of a compound file's root lies in the file's bytes ([MS-CFB] 2.2 to 2.6), so that a stream can be
/// written over in place, its size and every other byte of the file kept: the producer's layout, which a copy through
/// Windows' structured storage would change. Regular sectors through the FAT, or mini sectors through the mini FAT in the
/// root's mini stream; a file with DIFAT sectors (past 6.8 MB of 512-byte sectors) is refused, since none of the tool's
/// is one. It also reads every stream whole, for the privacy check (<see cref="Streams"/>). The tests link this file, so
/// it reads no file and needs nothing of Windows.
/// </summary>
internal static class CompoundExtents
{
	/// <summary>A compound file's first 8 bytes.</summary>
	private const ulong Signature = 0xE11AB1A1E011CFD0;

	/// <summary>The end of a chain.</summary>
	private const uint EndOfChain = 0xFFFFFFFE;

	/// <summary>No entry: a directory link to nothing.</summary>
	private const uint NoStream = 0xFFFFFFFF;

	/// <summary>A directory entry's bytes.</summary>
	private const int EntrySize = 128;

	/// <summary>A stream's directory type.</summary>
	private const byte StreamType = 2;

	/// <summary>
	/// The runs of a root stream's bytes in the file, in the stream's order: each sector's (or mini sector's) place and the
	/// stream's bytes in it.
	/// </summary>
	/// <param name="file">The compound file's bytes.</param>
	/// <param name="stream">The stream's name, a child of the root.</param>
	/// <returns>Each run's offset in the file and length; together the stream's size.</returns>
	/// <exception cref="InvalidOperationException">The file isn't a compound file, has DIFAT sectors, has no such stream, or a chain is broken.</exception>
	public static List<(int Offset, int Length)> Of(byte[] file, string stream)
	{
		var layout = Parse(file);

		return Runs(file, layout, Find(layout.Directory, layout.Directory.Length / EntrySize, stream), stream);
	}

	/// <summary>
	/// Every stream of a compound file, each entry of its directory that is a stream, in whatever storage, read whole from
	/// its runs: for the privacy check, which must see a stream's bytes in order, not as the sectors they lie in.
	/// </summary>
	/// <param name="file">The compound file's bytes.</param>
	/// <returns>Each stream's name and bytes, in the directory's order.</returns>
	/// <exception cref="InvalidOperationException">The file isn't a compound file, has DIFAT sectors, or a chain is broken.</exception>
	public static List<(string Name, byte[] Bytes)> Streams(byte[] file)
	{
		var layout = Parse(file);
		var streams = new List<(string, byte[])>();
		for (var entry = 0; entry < layout.Directory.Length / EntrySize; entry++)
		{
			if (layout.Directory[entry * EntrySize + 0x42] == StreamType)
			{
				var name = Name(layout.Directory, entry);
				streams.Add((name, Gather(file, Runs(file, layout, entry, name))));
			}
		}

		return streams;
	}

	/// <summary>A compound file's header, FAT and directory, as <see cref="Runs"/> follows them.</summary>
	/// <param name="file">The compound file's bytes.</param>
	/// <returns>The layout.</returns>
	/// <exception cref="InvalidOperationException">The file isn't a compound file, has DIFAT sectors, or a chain is broken.</exception>
	private static Layout Parse(byte[] file)
	{
		if (file.Length < 512 || BinaryPrimitives.ReadUInt64LittleEndian(file) != Signature)
		{
			throw new InvalidOperationException("The file isn't a compound file.");
		}

		var shift = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(0x1E));
		var miniShift = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(0x20));
		if (shift is not (9 or 12) || miniShift != 6)
		{
			throw new InvalidOperationException($"The file's sector shifts, {shift} and {miniShift}, aren't 9 or 12 and 6.");
		}

		if (BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(0x48)) != 0)
		{
			throw new InvalidOperationException("The file has DIFAT sectors, which the tool doesn't follow.");
		}

		var sectorSize = 1 << shift;
		var fatSectors = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(0x2C));
		if (fatSectors > 109)
		{
			throw new InvalidOperationException($"The file has {fatSectors} FAT sectors, more than its header lists.");
		}

		var fat = new List<uint>();
		for (var i = 0; i < fatSectors; i++)
		{
			var sector = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(0x4C + 4 * i));
			var at = Place(file, sector, sectorSize);
			for (var k = 0; k < sectorSize; k += 4)
			{
				fat.Add(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + k)));
			}
		}

		var directory = Bytes(file, Chain(fat, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(0x30))), sectorSize);

		return new Layout(shift, miniShift, fat, directory, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(0x38)));
	}

	/// <summary>
	/// The runs of a directory entry's stream in the file, in the stream's order: its regular sectors through the FAT, or
	/// its mini sectors through the mini FAT in the root's stream when it is smaller than the cutoff.
	/// </summary>
	/// <param name="file">The compound file's bytes.</param>
	/// <param name="layout">Its layout.</param>
	/// <param name="entry">The stream's directory entry.</param>
	/// <param name="stream">The stream's name, for errors.</param>
	/// <returns>Each run's offset in the file and length; together the stream's size.</returns>
	/// <exception cref="InvalidOperationException">A chain is broken, or ends before the stream's size.</exception>
	private static List<(int Offset, int Length)> Runs(byte[] file, Layout layout, int entry, string stream)
	{
		var (shift, miniShift, fat, directory, cutoff) = layout;
		var sectorSize = 1 << shift;
		var start = BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(entry * EntrySize + 0x74));
		var size = BinaryPrimitives.ReadUInt64LittleEndian(directory.AsSpan(entry * EntrySize + 0x78));
		if (shift == 9)
		{
			// A version 3 file's size is its low 32 bits.
			size &= 0xFFFFFFFF;
		}

		var runs = new List<(int, int)>();
		var left = (long)size;
		if (size >= cutoff)
		{
			foreach (var sector in Chain(fat, start))
			{
				if (left <= 0)
				{
					break;
				}

				var length = (int)Math.Min(left, sectorSize);
				runs.Add((Place(file, sector, sectorSize), length));
				left -= length;
			}
		}
		else if (left > 0)
		{
			// A mini stream: its mini sectors, 64 bytes each, through the mini FAT, in the root's stream of regular sectors.
			var miniFat = Bytes(file, Chain(fat, BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(0x3C))), sectorSize);
			var mini = new List<uint>();
			for (var k = 0; k + 4 <= miniFat.Length; k += 4)
			{
				mini.Add(BinaryPrimitives.ReadUInt32LittleEndian(miniFat.AsSpan(k)));
			}

			var root = Chain(fat, BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(0x74)));
			foreach (var miniSector in Chain(mini, start))
			{
				if (left <= 0)
				{
					break;
				}

				var offset = (long)miniSector << miniShift;
				var index = (int)(offset >> shift);
				if (index >= root.Count)
				{
					throw new InvalidOperationException($"The mini sector {miniSector} is past the mini stream.");
				}

				var length = (int)Math.Min(left, 1 << miniShift);
				runs.Add((Place(file, root[index], sectorSize) + (int)(offset & (sectorSize - 1)), length));
				left -= length;
			}
		}

		if (left > 0)
		{
			throw new InvalidOperationException($"The stream {stream}'s chain ends {left} bytes short of its size, {size}.");
		}

		return runs;
	}

	/// <summary>A root stream's bytes, read from its runs.</summary>
	/// <param name="file">The compound file's bytes.</param>
	/// <param name="stream">The stream's name.</param>
	/// <returns>The stream.</returns>
	/// <exception cref="InvalidOperationException">As <see cref="Of"/>.</exception>
	public static byte[] Read(byte[] file, string stream) => Gather(file, Of(file, stream));

	/// <summary>A stream's bytes, gathered from its runs in the file.</summary>
	/// <param name="file">The compound file's bytes.</param>
	/// <param name="runs">The runs.</param>
	/// <returns>The stream.</returns>
	private static byte[] Gather(byte[] file, List<(int Offset, int Length)> runs)
	{
		var bytes = new byte[runs.Sum(r => r.Length)];
		var at = 0;
		foreach (var (offset, length) in runs)
		{
			file.AsSpan(offset, length).CopyTo(bytes.AsSpan(at));
			at += length;
		}

		return bytes;
	}

	/// <summary>A copy of a compound file with a root stream's bytes written over in place, its size the same.</summary>
	/// <param name="file">The compound file's bytes.</param>
	/// <param name="stream">The stream's name.</param>
	/// <param name="bytes">The stream's new bytes.</param>
	/// <returns>The new file's bytes.</returns>
	/// <exception cref="ArgumentException">The new bytes aren't the stream's size.</exception>
	/// <exception cref="InvalidOperationException">As <see cref="Of"/>.</exception>
	public static byte[] Overwrite(byte[] file, string stream, byte[] bytes)
	{
		var runs = Of(file, stream);
		if (runs.Sum(r => r.Length) != bytes.Length)
		{
			throw new ArgumentException($"The stream {stream} has {runs.Sum(r => r.Length)} bytes, not {bytes.Length}.", nameof(bytes));
		}

		var output = (byte[])file.Clone();
		var at = 0;
		foreach (var (offset, length) in runs)
		{
			bytes.AsSpan(at, length).CopyTo(output.AsSpan(offset));
			at += length;
		}

		return output;
	}

	/// <summary>The place of a regular sector in the file, which must hold it whole.</summary>
	/// <param name="file">The file's bytes.</param>
	/// <param name="sector">The sector.</param>
	/// <param name="sectorSize">The sectors' size.</param>
	/// <returns>Its offset.</returns>
	/// <exception cref="InvalidOperationException">The sector is past the file's end.</exception>
	private static int Place(byte[] file, uint sector, int sectorSize)
	{
		var offset = ((long)sector + 1) * sectorSize;
		if (offset + sectorSize > file.Length)
		{
			throw new InvalidOperationException($"The sector {sector} is past the file's end.");
		}

		return (int)offset;
	}

	/// <summary>A chain of sectors through an allocation table, each sector once.</summary>
	/// <param name="table">The table: the FAT or the mini FAT.</param>
	/// <param name="start">The first sector, or the end of a chain.</param>
	/// <returns>The sectors.</returns>
	/// <exception cref="InvalidOperationException">The chain runs past the table, or loops.</exception>
	private static List<uint> Chain(List<uint> table, uint start)
	{
		var chain = new List<uint>();
		var seen = new HashSet<uint>();
		for (var sector = start; sector != EndOfChain;)
		{
			if (sector >= table.Count || !seen.Add(sector))
			{
				throw new InvalidOperationException($"A chain reaches the sector {sector}, past its table or again.");
			}

			chain.Add(sector);
			sector = table[(int)sector];
		}

		return chain;
	}

	/// <summary>The bytes of a chain of regular sectors, in order.</summary>
	/// <param name="file">The file's bytes.</param>
	/// <param name="chain">The sectors.</param>
	/// <param name="sectorSize">The sectors' size.</param>
	/// <returns>The bytes.</returns>
	/// <exception cref="InvalidOperationException">A sector is past the file's end.</exception>
	private static byte[] Bytes(byte[] file, List<uint> chain, int sectorSize)
	{
		var bytes = new byte[chain.Count * sectorSize];
		for (var i = 0; i < chain.Count; i++)
		{
			file.AsSpan(Place(file, chain[i], sectorSize), sectorSize).CopyTo(bytes.AsSpan(i * sectorSize));
		}

		return bytes;
	}

	/// <summary>A stream among the root's children: its tree walked from the root's child, each entry once.</summary>
	/// <param name="directory">The directory's bytes.</param>
	/// <param name="entries">Its entries.</param>
	/// <param name="name">The stream's name, compared as [MS-CFB] does: without regard to ASCII case.</param>
	/// <returns>The entry's index.</returns>
	/// <exception cref="InvalidOperationException">The root has no such stream, or a link is past the directory.</exception>
	private static int Find(byte[] directory, int entries, string name)
	{
		var pending = new Stack<uint>();
		var seen = new HashSet<uint>();
		pending.Push(BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(0x4C)));
		while (pending.Count > 0)
		{
			var id = pending.Pop();
			if (id == NoStream)
			{
				continue;
			}

			if (id >= entries || !seen.Add(id))
			{
				throw new InvalidOperationException($"A directory link reaches the entry {id}, past the directory or again.");
			}

			var entry = directory.AsSpan((int)id * EntrySize, EntrySize);
			if (entry[0x42] == StreamType && string.Equals(Name(directory, (int)id), name, StringComparison.OrdinalIgnoreCase))
			{
				return (int)id;
			}

			pending.Push(BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(0x44)));
			pending.Push(BinaryPrimitives.ReadUInt32LittleEndian(entry.Slice(0x48)));
		}

		throw new InvalidOperationException($"The file's root has no stream {name}.");
	}

	/// <summary>A directory entry's name: its UTF-16 characters, up to 31, without the terminating null.</summary>
	/// <param name="directory">The directory's bytes.</param>
	/// <param name="entry">The entry.</param>
	/// <returns>The name.</returns>
	private static string Name(byte[] directory, int entry)
	{
		var bytes = directory.AsSpan(entry * EntrySize, EntrySize);
		var length = Math.Min((int)BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(0x40)), 64);

		return Encoding.Unicode.GetString(bytes.Slice(0, Math.Max(0, length - 2)).ToArray());
	}

	/// <summary>A compound file's layout, as <see cref="Parse"/> reads it.</summary>
	/// <param name="Shift">The sector shift: 9 or 12.</param>
	/// <param name="MiniShift">The mini sector shift: 6.</param>
	/// <param name="Fat">The FAT.</param>
	/// <param name="Directory">The directory's bytes.</param>
	/// <param name="Cutoff">The size below which a stream is in the mini stream.</param>
	private sealed record Layout(int Shift, int MiniShift, List<uint> Fat, byte[] Directory, uint Cutoff);
}
