using System;
using System.Buffers.Binary;
using System.Text;

namespace CsvHelper.Excel;

/// <summary>
/// A 128-byte entry of a compound file's directory ([MS-CFB] 2.6.1), read from the held directory on demand: its name,
/// type, links in its storage's tree, first sector and size.
/// </summary>
internal readonly struct DirectoryEntry
{
	/// <summary>The bytes of an entry.</summary>
	public const int Size = 128;

	/// <summary>The link that ends a branch of a storage's tree: no entry.</summary>
	public const uint NoStream = 0xFFFFFFFF;

	/// <summary>The type of an unallocated entry.</summary>
	public const byte Unallocated = 0;

	/// <summary>The type of a storage, whose children are entries.</summary>
	public const byte Storage = 1;

	/// <summary>The type of a stream, whose bytes are in sectors.</summary>
	public const byte Stream = 2;

	/// <summary>The type of the root storage, entry 0, whose stream is the mini stream.</summary>
	public const byte Root = 5;

	/// <summary>The most bytes of a name, its terminating null included: 31 characters.</summary>
	private const int MaxNameLength = 64;

	private readonly byte[] directory;
	private readonly int offset;

	/// <summary>Creates the entry over the directory's bytes.</summary>
	/// <param name="directory">The directory, whole entries.</param>
	/// <param name="id">The entry's number, within the directory.</param>
	public DirectoryEntry(byte[] directory, int id)
	{
		this.directory = directory;
		offset = id * Size;
	}

	/// <summary>The entry's type: <see cref="Unallocated"/>, <see cref="Storage"/>, <see cref="Stream"/>, <see cref="Root"/>, or a value no entry may have.</summary>
	public byte Type => directory[offset + 0x42];

	/// <summary>The link to the entry's left sibling in its storage's tree, or <see cref="NoStream"/>.</summary>
	public uint Left => Read(0x44);

	/// <summary>The link to the entry's right sibling in its storage's tree, or <see cref="NoStream"/>.</summary>
	public uint Right => Read(0x48);

	/// <summary>The link to the top of a storage's tree of children, or <see cref="NoStream"/>.</summary>
	public uint Child => Read(0x4C);

	/// <summary>The first sector of a stream's chain, or of the mini stream's for the root.</summary>
	public uint StartSector => Read(0x74);

	/// <summary>The size as the entry stores it, 64 bits: version 3's streams take its low 32 bits.</summary>
	public ulong StoredSize => BinaryPrimitives.ReadUInt64LittleEndian(directory.AsSpan(offset + 0x78));

	/// <summary>
	/// The name's length in characters, without its terminating null; -1 for a length no name may have (odd, or past 64
	/// bytes with the null), whose entry no name matches.
	/// </summary>
	public int NameLength
	{
		get
		{
			var bytes = BinaryPrimitives.ReadUInt16LittleEndian(directory.AsSpan(offset + 0x40));
			if (bytes == 0)
			{
				return 0;
			}

			if (bytes > MaxNameLength || bytes % 2 != 0)
			{
				return -1;
			}

			return (bytes / 2) - 1;
		}
	}

	/// <summary>The entry's name, its UTF-16 code units as stored; empty for a length no name may have.</summary>
	public string Name
	{
		get
		{
			var length = NameLength;

			return length <= 0 ? "" : Encoding.Unicode.GetString(directory, offset, length * 2);
		}
	}

	/// <summary>
	/// Whether the entry's name is a name, ignoring case as the compound file's order does for the names looked up (ASCII,
	/// with a control character's prefix such as <c>\x05</c>).
	/// </summary>
	/// <param name="name">The name.</param>
	/// <returns>Whether they are the same, ignoring case.</returns>
	public bool HasName(string name) => NameLength == name.Length && string.Equals(Name, name, StringComparison.OrdinalIgnoreCase);

	/// <summary>Reads 4 bytes of the entry, little endian.</summary>
	/// <param name="at">Where in the entry.</param>
	/// <returns>The number.</returns>
	private uint Read(int at) => BinaryPrimitives.ReadUInt32LittleEndian(directory.AsSpan(offset + at));
}
