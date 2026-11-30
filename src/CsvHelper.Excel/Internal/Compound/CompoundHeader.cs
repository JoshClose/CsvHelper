using System;
using System.Buffers.Binary;
using System.IO;

namespace CsvHelper.Excel;

/// <summary>
/// The 512-byte header of a compound file ([MS-CFB] 2.2), checked only for what reading it needs: the signature, the
/// major version (3 or 4), the sector shift (9 or 12) and the mini sector shift (6).
/// </summary>
/// <remarks>
/// What producers get wrong without harm is ignored (Phase 10's decision 6): the minor version (POI writes <c>0x3B</c>,
/// another writer <c>0x21</c>), the byte order, the CLSID, the reserved fields, the transaction signature, version 4's
/// count of directory sectors, the counts of mini FAT and DIFAT sectors (their chains end them), and the mini stream's
/// cutoff, which is 4,096 whatever the header says. Either version takes either sector shift, as decision 6 allows.
/// </remarks>
internal readonly struct CompoundHeader
{
	/// <summary>The bytes of the header.</summary>
	public const int Length = 512;

	/// <summary>The FAT sectors the header itself lists (its DIFAT entries); the DIFAT chain lists the rest.</summary>
	public const int DifatEntries = 109;

	/// <summary>Where the header's DIFAT entries start.</summary>
	private const int DifatOffset = 0x4C;

	/// <summary>The signature of a compound file, <c>D0 CF 11 E0 A1 B1 1A E1</c>.</summary>
	private static ReadOnlySpan<byte> Signature => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

	private readonly byte[] bytes;

	/// <summary>Creates the header over its bytes, checked.</summary>
	/// <param name="bytes">The header's 512 bytes, which the header keeps.</param>
	private CompoundHeader(byte[] bytes)
	{
		this.bytes = bytes;
		MajorVersion = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(0x1A));
		SectorShift = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(0x1E));
		FatSectorCount = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x2C));
		FirstDirectorySector = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x30));
		FirstMiniFatSector = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x3C));
		FirstDifatSector = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(0x44));
	}

	/// <summary>The major version: 3, whose streams' sizes are their low 32 bits, or 4.</summary>
	public int MajorVersion { get; }

	/// <summary>The shift of the sector size: 9 (512 bytes) or 12 (4,096 bytes).</summary>
	public int SectorShift { get; }

	/// <summary>The FAT sectors the header says the file has: the DIFAT is read until it has listed them.</summary>
	public uint FatSectorCount { get; }

	/// <summary>The first sector of the directory's chain.</summary>
	public uint FirstDirectorySector { get; }

	/// <summary>The first sector of the mini FAT's chain, or <c>ENDOFCHAIN</c> when there is none.</summary>
	public uint FirstMiniFatSector { get; }

	/// <summary>The first sector of the DIFAT's chain, or <c>ENDOFCHAIN</c> when the header lists every FAT sector.</summary>
	public uint FirstDifatSector { get; }

	/// <summary>Checks a compound file's header.</summary>
	/// <param name="bytes">The file's first 512 bytes, which the header keeps.</param>
	/// <returns>The header.</returns>
	/// <exception cref="InvalidDataException">The bytes are not a compound file's header, or name a version or a sector size it can't have.</exception>
	public static CompoundHeader Parse(byte[] bytes)
	{
		if (bytes.Length < Length || !bytes.AsSpan().StartsWith(Signature))
		{
			throw new InvalidDataException("The input is not a compound file: its header is not a compound file's.");
		}

		var header = new CompoundHeader(bytes);
		if (header.MajorVersion is not (3 or 4))
		{
			throw Damaged($"its major version is {header.MajorVersion}, where a compound file's is 3 or 4");
		}

		if (header.SectorShift is not (9 or 12))
		{
			throw Damaged($"its sector shift is {header.SectorShift}, where a compound file's is 9 (512-byte sectors) or 12 (4,096-byte sectors)");
		}

		var miniShift = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(0x20));
		if (miniShift != 6)
		{
			throw Damaged($"its mini sector shift is {miniShift}, where a compound file's is 6 (64-byte mini sectors)");
		}

		return header;
	}

	/// <summary>One of the FAT sectors the header lists.</summary>
	/// <param name="index">The entry, 0 to 108.</param>
	/// <returns>The sector, or <c>FREESECT</c> or <c>ENDOFCHAIN</c> past the last FAT sector.</returns>
	public uint Difat(int index) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(DifatOffset + (index * 4)));

	/// <summary>The exception for a header that names something a compound file can't have.</summary>
	/// <param name="what">What is wrong, such as "its major version is 2, ...".</param>
	/// <returns>The exception.</returns>
	private static InvalidDataException Damaged(string what) => new($"The compound file's header is damaged: {what}.");
}
