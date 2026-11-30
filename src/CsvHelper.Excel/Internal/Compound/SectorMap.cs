using System;
using System.Collections.Generic;
using System.IO;

namespace CsvHelper.Excel;

/// <summary>
/// A chain of a compound file's sectors as extents: runs of consecutive sectors, each with the offset in its stream where
/// it starts, so that a read at any offset finds its sectors by a binary search. Over the file's sectors (the FAT's
/// chains) or the mini stream's 64-byte mini sectors (the mini FAT's).
/// </summary>
/// <remarks>
/// <para>
/// A stream's chain is walked for exactly the sectors its size needs, whatever follows the last of them (decision 6):
/// <c>ENDOFCHAIN</c>, <c>FREESECT</c> or more sectors. A chain short of its size is <see cref="InvalidDataException"/>
/// naming the stream (decision 7), never a short read, and so is a sector past the file's or one the chain reached
/// already: the walk marks each sector in a visited set, which it clears when it ends, so a loop ends it and no chain is
/// walked longer than there are sectors. Nothing is allocated from the size the stream claims: a size that needs more
/// sectors than there are fails before the walk, and the extents grow as the chain's runs are found, one each for every
/// stream of Excel's and one per 127 sectors for POI's (a FAT sector every 128).
/// </para>
/// <para>
/// A chain without a size (the directory's and the mini FAT's) is walked to its <c>ENDOFCHAIN</c>, or a
/// <c>FREESECT</c> a writer ends it with, under a limit of bytes.
/// </para>
/// </remarks>
internal sealed class SectorMap
{
	/// <summary>The highest number a sector can have; the numbers above it are the special values.</summary>
	public const uint MaxRegularSector = 0xFFFFFFFA;

	/// <summary>The entry of a chain's last sector.</summary>
	public const uint EndOfChain = 0xFFFFFFFE;

	/// <summary>The entry of a sector no chain has.</summary>
	public const uint FreeSector = 0xFFFFFFFF;

	private readonly Extent[] extents;
	private readonly int shift;
	private readonly long bias;

	/// <summary>Creates the map.</summary>
	/// <param name="extents">The chain's runs of sectors, in the stream's order.</param>
	/// <param name="length">The stream's length.</param>
	/// <param name="shift">The shift of the sector size: the file's, or 6 for mini sectors.</param>
	/// <param name="fileSectors">Whether the sectors are the file's, whose sector 0 starts one sector in, after the header; rather than the mini stream's, whose mini sector 0 starts at 0.</param>
	private SectorMap(Extent[] extents, long length, int shift, bool fileSectors)
	{
		this.extents = extents;
		this.shift = shift;
		bias = fileSectors ? 1 : 0;
		Length = length;
	}

	/// <summary>The stream's length, in bytes.</summary>
	public long Length { get; }

	/// <summary>The chain's runs of consecutive sectors.</summary>
	public int ExtentCount => extents.Length;

	/// <summary>Walks a stream's chain for the sectors its size needs.</summary>
	/// <param name="table">The FAT or the mini FAT: each sector's next sector, or a special value. A sector past it has no next sector.</param>
	/// <param name="first">The stream's first sector.</param>
	/// <param name="length">The stream's size, in bytes.</param>
	/// <param name="shift">The shift of the sector size.</param>
	/// <param name="fileSectors">Whether the sectors are the file's, rather than the mini stream's.</param>
	/// <param name="sectorCount">The sectors there are: the file's, or the mini stream's.</param>
	/// <param name="visited">The sectors' visited set, clear; cleared again when the walk ends.</param>
	/// <param name="what">What the chain is, for errors, such as "stream Workbook".</param>
	/// <returns>The map.</returns>
	/// <exception cref="InvalidDataException">The chain is shorter than the size, reaches a sector past the file's or comes back to one.</exception>
	public static SectorMap Build(uint[] table, uint first, long length, int shift, bool fileSectors, long sectorCount, VisitedSet visited, string what)
	{
		var unit = fileSectors ? "sector" : "mini sector";
		var needed = length == 0 ? 0 : ((length - 1) >> shift) + 1;
		if (needed > sectorCount)
		{
			throw Damaged(what, $"its size of {length} bytes needs {needed} {unit}s, and there are {sectorCount}");
		}

		var runs = new List<Extent>();
		try
		{
			var sector = first;
			for (var k = 0L; k < needed; k++)
			{
				if (sector > MaxRegularSector || sector >= sectorCount)
				{
					throw sector is EndOfChain or FreeSector
						? Damaged(what, $"its chain of {unit}s ends after {k} of the {needed} its size of {length} bytes needs")
						: Damaged(what, $"its chain reaches {unit} {Show(sector)} after {k} of the {needed} its size needs, and there are {sectorCount}");
				}

				Add(runs, sector, k << shift, visited, what, unit);

				// The next sector, only while the size needs more: whatever follows the last is ignored.
				if (k + 1 < needed)
				{
					sector = sector < table.Length ? table[sector] : FreeSector;
				}
			}
		}
		finally
		{
			Clear(runs, visited);
		}

		return new SectorMap([.. runs], length, shift, fileSectors);
	}

	/// <summary>Walks a chain without a size to its end: the directory's, or the mini FAT's.</summary>
	/// <param name="table">The FAT.</param>
	/// <param name="first">The chain's first sector; <see cref="EndOfChain"/> or <see cref="FreeSector"/> for an empty chain.</param>
	/// <param name="maxLength">The most bytes the chain's sectors may hold.</param>
	/// <param name="limit">The limit's name and value, for the error, such as "ExcelReaderOptions.MaxPartSize (1024 bytes)".</param>
	/// <param name="shift">The shift of the sector size.</param>
	/// <param name="sectorCount">The file's sectors.</param>
	/// <param name="visited">The sectors' visited set, clear; cleared again when the walk ends.</param>
	/// <param name="what">What the chain is, for errors, such as "directory".</param>
	/// <returns>The map, whose length is its sectors' bytes.</returns>
	/// <exception cref="InvalidDataException">The chain reaches a sector past the file's or comes back to one, or holds more than <paramref name="maxLength"/> bytes.</exception>
	public static SectorMap Follow(uint[] table, uint first, long maxLength, string limit, int shift, long sectorCount, VisitedSet visited, string what)
	{
		var runs = new List<Extent>();
		var length = 0L;
		try
		{
			var sector = first;
			while (sector is not (EndOfChain or FreeSector))
			{
				if (sector > MaxRegularSector || sector >= sectorCount)
				{
					throw Damaged(what, $"its chain reaches sector {Show(sector)}, and there are {sectorCount}");
				}

				length += 1L << shift;
				if (length > maxLength)
				{
					throw new InvalidDataException($"The compound file's {what} is larger than {limit}.");
				}

				Add(runs, sector, length - (1L << shift), visited, what, "sector");
				sector = sector < table.Length ? table[sector] : FreeSector;
			}
		}
		finally
		{
			Clear(runs, visited);
		}

		return new SectorMap([.. runs], length, shift, true);
	}

	/// <summary>Finds where a byte of the stream is in its base, and how many bytes from it are in the same run.</summary>
	/// <param name="position">The byte's offset in the stream, less than <see cref="Length"/>.</param>
	/// <param name="available">The bytes from it to the end of its run, or of the stream if that comes first.</param>
	/// <returns>The byte's offset in the base: the file, or the mini stream.</returns>
	public long Locate(long position, out long available)
	{
		// The last run that starts at or before the byte.
		var low = 0;
		var high = extents.Length - 1;
		while (low < high)
		{
			var middle = (low + high + 1) >> 1;
			if (extents[middle].Position <= position)
			{
				low = middle;
			}
			else
			{
				high = middle - 1;
			}
		}

		var run = extents[low];
		var within = position - run.Position;
		available = Math.Min(((long)run.Count << shift) - within, Length - position);

		return ((run.Sector + bias) << shift) + within;
	}

	/// <summary>Adds a sector to the chain's runs, after marking it visited.</summary>
	/// <param name="runs">The runs so far.</param>
	/// <param name="sector">The sector.</param>
	/// <param name="position">Its offset in the stream.</param>
	/// <param name="visited">The visited set.</param>
	/// <param name="what">What the chain is, for errors.</param>
	/// <param name="unit">"sector" or "mini sector", for errors.</param>
	/// <exception cref="InvalidDataException">The chain came back to the sector.</exception>
	private static void Add(List<Extent> runs, uint sector, long position, VisitedSet visited, string what, string unit)
	{
		if (!visited.TrySet(sector))
		{
			throw Damaged(what, $"its chain comes back to {unit} {sector}");
		}

		var last = runs.Count - 1;
		if (last >= 0 && runs[last].Sector + runs[last].Count == sector)
		{
			runs[last] = new Extent(runs[last].Position, runs[last].Sector, runs[last].Count + 1);
		}
		else
		{
			runs.Add(new Extent(position, sector, 1));
		}
	}

	/// <summary>Clears the sectors of runs from the visited set, for the next walk.</summary>
	/// <param name="runs">The runs.</param>
	/// <param name="visited">The visited set.</param>
	private static void Clear(List<Extent> runs, VisitedSet visited)
	{
		foreach (var run in runs)
		{
			for (var i = 0u; i < run.Count; i++)
			{
				visited.Clear(run.Sector + i);
			}
		}
	}

	/// <summary>A sector number for a message: a special value in hexadecimal.</summary>
	/// <param name="sector">The number.</param>
	/// <returns>Its text.</returns>
	private static string Show(uint sector) => sector > MaxRegularSector ? $"0x{sector:X8}" : sector.ToString(System.Globalization.CultureInfo.InvariantCulture);

	/// <summary>The exception for a chain that isn't as its stream needs.</summary>
	/// <param name="what">What the chain is.</param>
	/// <param name="problem">What is wrong with it.</param>
	/// <returns>The exception.</returns>
	private static InvalidDataException Damaged(string what, string problem) => new($"The compound file's {what} is damaged: {problem}.");

	/// <summary>A run of consecutive sectors.</summary>
	/// <param name="Position">The offset in the stream of the run's first byte.</param>
	/// <param name="Sector">The run's first sector.</param>
	/// <param name="Count">The run's sectors.</param>
	private readonly record struct Extent(long Position, uint Sector, uint Count);
}

/// <summary>A set of sectors or entries a walk has visited: one bit each, so that a loop ends the walk.</summary>
internal sealed class VisitedSet
{
	private readonly ulong[] bits;

	/// <summary>Creates the set, empty.</summary>
	/// <param name="count">The numbers it holds: 0 to one less.</param>
	public VisitedSet(long count) => bits = new ulong[(count + 63) >> 6];

	/// <summary>Marks a number visited.</summary>
	/// <param name="index">The number, less than the set's count.</param>
	/// <returns>Whether it wasn't marked already.</returns>
	public bool TrySet(uint index)
	{
		var word = index >> 6;
		var bit = 1UL << (int)(index & 63);
		if ((bits[word] & bit) != 0)
		{
			return false;
		}

		bits[word] |= bit;

		return true;
	}

	/// <summary>Clears a number's mark.</summary>
	/// <param name="index">The number, less than the set's count.</param>
	public void Clear(uint index) => bits[index >> 6] &= ~(1UL << (int)(index & 63));
}
