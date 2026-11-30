using System.Buffers.Binary;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Compound;

/// <summary>
/// The compound-file reader over synthetic files (<see cref="TestCompoundFile"/>): both versions and sector sizes, streams at
/// the mini stream's cutoff, every producer's layout and tree checked in Phase 10, and each kind of damage: a short or
/// looping chain, a sector past the file, a DIFAT or directory that loops, a header a compound file can't have.
/// </summary>
public class CompoundFileTests
{
	/// <summary>The sizes of the streams of <see cref="Sized"/>: empty, mini sectors' edges, the cutoff's, sectors' edges.</summary>
	private static readonly int[] Sizes = [0, 1, 63, 64, 65, 511, 512, 513, 4095, 4096, 4097, 8192, 20_000];

	public static TheoryData<int, int, bool, bool> LargeSectorDifats => new()
	{
		{ 4, 110, false, false }, { 4, 110, false, true }, { 4, 240, false, true }, { 4, 240, true, false },
		{ 3, 110, false, true }, { 3, 240, true, true },
	};

	public static TheoryData<int, int, bool> Versions => new()
	{
		{ 3, 9, false }, { 3, 9, true }, { 4, 12, false }, { 4, 12, true },
		// Either version takes either sector shift (decision 6).
		{ 3, 12, false }, { 4, 9, true },
	};

	[Theory]
	[MemberData(nameof(Versions))]
	public async Task ReadsEveryStreamOfEachVersion(int version, int shift, bool async)
	{
		var built = Sized(new TestCompoundFile { Version = version, SectorShift = shift }).Build();

		using var file = await Compounds.OpenAsync(built.Bytes, async);

		Assert.Equal(version, file.MajorVersion);
		Assert.Equal(1 << shift, file.SectorSize);
		foreach (var size in Sizes)
		{
			Assert.Equal(Compounds.Pattern(size, size), await Compounds.ReadAsync(file, "s" + size, async));
		}

		Assert.Equal(Compounds.Pattern(777, 1), await Compounds.ReadAsync(file, "Storage/Inner/Nested", async));
		Assert.Equal(Compounds.Pattern(5000, 2), await Compounds.ReadAsync(file, "Storage/Big", async));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task TakesTheCutoffAs4096WhateverTheHeaderSays(bool async)
	{
		foreach (var cutoff in new uint[] { 0, 4095, 4097, 8192, 0xFFFFFFFF })
		{
			var built = Sized(new TestCompoundFile()).Build();
			built.SetHeader(0x38, cutoff);

			using var file = await Compounds.OpenAsync(built.Bytes, async);
			foreach (var size in Sizes)
			{
				Assert.Equal(Compounds.Pattern(size, size), await Compounds.ReadAsync(file, "s" + size, async));
			}
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsStreamsUnderTheCutoffFromTheMiniStream(bool async)
	{
		// With the root's mini stream emptied, every stream under 4,096 bytes but the empty one fails, and the rest read.
		var built = Sized(new TestCompoundFile()).Build();
		built.SetEntry(CompoundFile.RootId, 0x78, 0);

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		foreach (var size in Sizes)
		{
			var id = Compounds.Find(file, "s" + size);
			if (size is > 0 and < 4096)
			{
				var e = Assert.Throws<InvalidDataException>(() => file.OpenStream(id));
				Assert.StartsWith($"The compound file's stream s{size} is damaged: its size of {size} bytes needs", e.Message);
				Assert.EndsWith("mini sectors, and there are 0.", e.Message);
			}
			else
			{
				Assert.Equal(Compounds.Pattern(size, size), await Compounds.ReadAsync(file, "s" + size, async));
			}
		}
	}

	[Theory]
	[InlineData("Balanced", "Black")]
	[InlineData("Balanced", "RedRoot")]
	[InlineData("Balanced", "AllRed")]
	[InlineData("Unsorted", "Black")]
	[InlineData("RightChain", "Black")]
	[InlineData("LeftChain", "AllRed")]
	public async Task FindsStreamsInAnyTreeIgnoringCaseAndColour(string shapeName, string coloursName)
	{
		var shape = (TestCompoundFile.TreeShape)Enum.Parse(typeof(TestCompoundFile.TreeShape), shapeName);
		var colours = (TestCompoundFile.TreeColours)Enum.Parse(typeof(TestCompoundFile.TreeColours), coloursName);
		// Names out of the spec's order, so that only a walk of the whole tree finds each.
		var names = new[] { "Zeta", "a", "Workbook", "EncryptionInfo", "EncryptedPackage", "b2", Compounds.SummaryInformation, "Mid", "c" };
		var compound = new TestCompoundFile { Shape = shape, Colours = colours };
		for (var i = 0; i < names.Length; i++)
		{
			compound.Add(names[i], Compounds.Pattern(100 + i, i));
		}

		compound.Add(Compounds.DataSpaces + "/DataSpaceInfo/StrongEncryptionDataSpace", Compounds.Pattern(64, 99));

		foreach (var async in new[] { false, true })
		{
			using var file = await Compounds.OpenAsync(compound.ToArray(), async);
			for (var i = 0; i < names.Length; i++)
			{
				foreach (var name in new[] { names[i], names[i].ToUpperInvariant(), names[i].ToLowerInvariant() })
				{
					Assert.True(file.TryFindStream(CompoundFile.RootId, name, out var id), name);
					Assert.Equal(names[i], file.Entry(id).Name);
					using var stream = file.OpenStream(id);
					Assert.Equal(Compounds.Pattern(100 + i, i), await Compounds.ReadAllAsync(stream, async));
				}
			}

			Assert.False(file.TryFind(CompoundFile.RootId, "Missing", out _));
			Assert.False(file.TryFind(CompoundFile.RootId, "Workboo", out _));
			Assert.False(file.TryFindStream(CompoundFile.RootId, Compounds.DataSpaces, out _));
			Assert.Equal(Compounds.Pattern(64, 99), await Compounds.ReadAsync(file, Compounds.DataSpaces + "/dataspaceinfo/StrongEncryptionDataSpace", async));
			Assert.Equal(names.Length + 1, file.Children(CompoundFile.RootId).Count);
		}
	}

	[Theory]
	[InlineData(0x3E)]
	[InlineData(0x3B)]
	[InlineData(0x21)]
	[InlineData(0xFFFF)]
	public async Task IgnoresTheMinorVersionAndTheFieldsItDoesntNeed(int minor)
	{
		var built = Sized(new TestCompoundFile { MinorVersion = (ushort)minor }).Build();

		// The byte order, the CLSID, the reserved bytes and the transaction signature, which no reader needs.
		built.Bytes[0x1C] = 0xFF;
		built.Bytes[0x1D] = 0xFF;
		built.Bytes[0x08] = 0x42;
		built.Bytes[0x23] = 1;
		built.SetHeader(0x34, 7);

		using var file = await Compounds.OpenAsync(built.Bytes, true);
		Assert.Equal(Compounds.Pattern(4095, 4095), await Compounds.ReadAsync(file, "s4095", true));
		Assert.Equal(Compounds.Pattern(20_000, 20_000), await Compounds.ReadAsync(file, "s20000", false));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CapsTheFatAtTheFilesSectors(bool async)
	{
		// Excel declares 3 FAT sectors for 46 sectors: the FAT held has an entry per sector of the file, no more.
		var built = Sized(new TestCompoundFile { ExtraFatSectors = 2 }).Build();
		Assert.Equal(Sized(new TestCompoundFile()).Build().FatSectors.Count + 2, built.FatSectors.Count);

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		var sectors = (built.Bytes.Length / 512) - 1;
		Assert.Equal(sectors, file.FatLength);
		Assert.True(sectors < built.FatSectors.Count * 128);
		Assert.Equal(Compounds.Pattern(20_000, 20_000), await Compounds.ReadAsync(file, "s20000", async));
	}

	[Theory]
	[InlineData(110, false, false)]
	[InlineData(110, false, true)]
	[InlineData(240, true, false)]
	[InlineData(240, true, true)]
	public async Task ReadsADifatPastTheHeadersFatSectors(int extra, bool oneMore, bool async)
	{
		// Extra FAT sectors past the header's 109, in one DIFAT sector or two; with msoffcrypto-tool's list, one sector more
		// than the header's count and a FREESECT for the DIFAT's next sector.
		var built = Sized(new TestCompoundFile { ExtraFatSectors = extra, DifatListsOneMore = oneMore }).Build();
		Assert.True(built.FatSectors.Count > TestCompoundFile.HeaderDifat);
		Assert.NotEmpty(built.DifatSectors);

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		foreach (var size in Sizes)
		{
			Assert.Equal(Compounds.Pattern(size, size), await Compounds.ReadAsync(file, "s" + size, async));
		}
	}

	[Theory]
	[MemberData(nameof(LargeSectorDifats))]
	public async Task ReadsADifatInSectorsOf4096Bytes(int version, int extra, bool oneMore, bool async)
	{
		// 4,096-byte sectors hold 1,024 FAT entries and 1,023 DIFAT entries: 110 extra FAT sectors put two in a DIFAT sector,
		// and 240 more than 127 there, past where a 512-byte DIFAT sector would end.
		var built = Sized(new TestCompoundFile { Version = version, SectorShift = 12, ExtraFatSectors = extra, DifatListsOneMore = oneMore }).Build();
		Assert.Single(built.DifatSectors);
		Assert.True(built.FatSectors.Count - TestCompoundFile.HeaderDifat > (extra > 200 ? 127 : 1));

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		Assert.Equal(4096, file.SectorSize);
		foreach (var size in Sizes)
		{
			Assert.Equal(Compounds.Pattern(size, size), await Compounds.ReadAsync(file, "s" + size, async));
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAVersion4StreamPastOneFatSector(bool async)
	{
		// More than 1,024 sectors, a FAT sector every 1,024 (POI's layout in version 4): a second FAT sector, read past what a
		// 512-byte sector would hold, and a stream in two runs.
		var big = Compounds.Pattern(4_500_000, 4);
		var built = new TestCompoundFile { Version = 4, Fat = TestCompoundFile.FatPlacement.Every128 }.Add("Workbook", big).Add("small", Compounds.Pattern(300, 5)).Build();
		Assert.Equal([0, 1024], built.FatSectors);

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		Assert.Equal((built.Bytes.Length / 4096) - 1, file.FatLength);
		using var stream = file.OpenStream(Compounds.Find(file, "Workbook"));
		Assert.Equal(2, stream.ExtentCount);
		Assert.Equal(big, await Compounds.ReadAllAsync(stream, async, 70_000));

		// Reads across the runs' boundary, the FAT sector at 1,024 between them.
		var boundary = (1024 - built.Sectors["Workbook"][0]) * 4096;
		foreach (var start in new[] { boundary - 1, boundary - 100, boundary - 4096 })
		{
			stream.Position = start;
			var buffer = new byte[5000];
			var count = async ? await stream.ReadAsync(buffer, 0, buffer.Length) : stream.Read(buffer, 0, buffer.Length);
			Assert.Equal(5000, count);
			Assert.Equal(big.AsSpan(start, 5000).ToArray(), buffer);
		}

		Assert.Equal(Compounds.Pattern(300, 5), await Compounds.ReadAsync(file, "small", async));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAStreamWhoseFatSectorIsLateInAVersion4Difat(bool async)
	{
		// A 4,096-byte DIFAT sector lists 1,023 FAT sectors, a 512-byte one 127. Here the FAT sector listed 129th in the
		// DIFAT sector (its 238th in all) holds the entries of a stream's sectors, so the stream reads only if the whole
		// DIFAT sector is read. FAT sector 237 covers sectors 242,688 on, about 1 GB into the file, so the file is sparse:
		// only its header, two FAT sectors, the DIFAT sector, the directory and the stream hold bytes; the rest read as zeros.
		const int Size = 4096;
		const uint Difat = 241;
		const uint Directory = 242;
		const uint First = (237 * 1024) + 5;
		var data = Compounds.Pattern(8192, 7);
		static long Offset(uint sector) => (sector + 1L) * Size;
		static void Write(byte[] bytes, int index, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index * 4), value);

		// The header: version 4, 241 FAT sectors, the first 109 of them listed here, the rest in the DIFAT sector.
		var header = new byte[Size];
		new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(header, 0);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x18), 0x3E);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x1A), 4);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x1C), 0xFFFE);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x1E), 12);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(0x20), 6);
		Write(header, 0x28 / 4, 1);
		Write(header, 0x2C / 4, 241);
		Write(header, 0x30 / 4, Directory);
		Write(header, 0x38 / 4, 4096);
		Write(header, 0x3C / 4, TestCompoundFile.EndOfChain);
		Write(header, 0x44 / 4, Difat);
		Write(header, 0x48 / 4, 1);
		for (var i = 0; i < TestCompoundFile.HeaderDifat; i++)
		{
			Write(header, (0x4C / 4) + i, (uint)i);
		}

		// FAT sector 0: the FAT's sectors, the DIFAT's and the directory's; FAT sector 237: the stream's two sectors.
		var fat0 = Enumerable.Repeat((byte)0xFF, Size).ToArray();
		for (var i = 0; i < 241; i++)
		{
			Write(fat0, i, TestCompoundFile.FatSector);
		}

		Write(fat0, (int)Difat, TestCompoundFile.DifatSector);
		Write(fat0, (int)Directory, TestCompoundFile.EndOfChain);
		var fat237 = Enumerable.Repeat((byte)0xFF, Size).ToArray();
		Write(fat237, (int)(First % 1024), First + 1);
		Write(fat237, (int)(First % 1024) + 1, TestCompoundFile.EndOfChain);

		// The DIFAT sector: FAT sectors 109 to 240, then free entries, and no next DIFAT sector.
		var difat = Enumerable.Repeat((byte)0xFF, Size).ToArray();
		for (var i = 0; i < 132; i++)
		{
			Write(difat, i, (uint)(109 + i));
		}

		Write(difat, 1023, TestCompoundFile.EndOfChain);

		// The directory: the root, and the stream, its child.
		var directory = new byte[Size];
		for (var id = 0; id < 32; id++)
		{
			Write(directory, (id * 32) + (0x44 / 4), TestCompoundFile.NoStream);
			Write(directory, (id * 32) + (0x48 / 4), TestCompoundFile.NoStream);
			Write(directory, (id * 32) + (0x4C / 4), TestCompoundFile.NoStream);
		}

		foreach (var (id, name, type, start, size) in new[] { (0, "Root Entry", 5, TestCompoundFile.EndOfChain, 0), (1, "Workbook", 2, First, data.Length) })
		{
			var entry = directory.AsSpan(id * 128, 128);
			System.Text.Encoding.Unicode.GetBytes(name).CopyTo(entry);
			BinaryPrimitives.WriteUInt16LittleEndian(entry.Slice(0x40), (ushort)((name.Length + 1) * 2));
			entry[0x42] = (byte)type;
			entry[0x43] = 1;
			BinaryPrimitives.WriteUInt32LittleEndian(entry.Slice(0x74), start);
			BinaryPrimitives.WriteUInt64LittleEndian(entry.Slice(0x78), (ulong)size);
		}

		Write(directory, 0x4C / 4, 1);

		var regions = new Dictionary<long, byte[]>
		{
			[0] = header,
			[Offset(0)] = fat0,
			[Offset(237)] = fat237,
			[Offset(Difat)] = difat,
			[Offset(Directory)] = directory,
			[Offset(First)] = data,
		};
		var length = Offset(First + 2);
		var input = await Packages.Run(async, a => WorkbookInput.OpenAsync(new SparseStream(regions, length), false, Packages.Limits, a, CancellationToken.None));
		using var file = await Packages.Run(async, a => CompoundFile.OpenAsync(input, Packages.Limits, a, CancellationToken.None));

		Assert.Equal((length / Size) - 1, file.FatLength);
		Assert.Equal(data, await Compounds.ReadAsync(file, "Workbook", async));
	}

	[Fact]
	public void NamesTheLimitOfAHeldStructure()
	{
		// MaxPartSize, or the largest array when MaxPartSize is past it.
		Assert.Equal((1024L, "ExcelReaderOptions.MaxPartSize (1024 bytes)"), CompoundFile.HeldLimit(1024));
		Assert.Equal((0x7FFFFFC7L, "ExcelReaderOptions.MaxPartSize (2147483591 bytes)"), CompoundFile.HeldLimit(0x7FFFFFC7));
		Assert.Equal((0x7FFFFFC7L, "the largest array .NET holds (2147483591 bytes)"), CompoundFile.HeldLimit(long.MaxValue));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAFileLargeEnoughForADifat(bool async)
	{
		// 109 FAT sectors of 128 entries cover about 7.1 MB: past it, the FAT's sectors are in the DIFAT too.
		var big = Compounds.Pattern(7_300_000, 7);
		var built = new TestCompoundFile().Add("Workbook", big).Add("small", Compounds.Pattern(100, 3)).Build();
		Assert.True(built.FatSectors.Count > TestCompoundFile.HeaderDifat);

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		Assert.Equal(big, await Compounds.ReadAsync(file, "Workbook", async));
		Assert.Equal(Compounds.Pattern(100, 3), await Compounds.ReadAsync(file, "small", async));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StopsTheDifatAtTheHeadersCount(bool async)
	{
		// msoffcrypto-tool's DIFAT, in the header: the FAT sectors, then the mini FAT's sector as one more.
		var built = Sized(new TestCompoundFile { DifatListsOneMore = true }).Build();
		Assert.NotEqual(TestCompoundFile.FreeSector, BitConverter.ToUInt32(built.Bytes, 0x4C + (4 * built.FatSectors.Count)));

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		Assert.Equal(Compounds.Pattern(4097, 4097), await Compounds.ReadAsync(file, "s4097", async));

		// And a header's count of more FAT sectors than the DIFAT lists, which stops at its FREESECT.
		built = Sized(new TestCompoundFile()).Build();
		built.SetHeader(0x2C, 0xFFFFFFFF);
		using var claimed = await Compounds.OpenAsync(built.Bytes, async);
		Assert.Equal(Compounds.Pattern(4097, 4097), await Compounds.ReadAsync(claimed, "s4097", async));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsPoisLayout(bool async)
	{
		// A FAT sector every 128 sectors, so that a stream is a run per 127 sectors; all black and unbalanced; minor 0x3B.
		var big = Compounds.Pattern(300_000, 5);
		var compound = new TestCompoundFile { Fat = TestCompoundFile.FatPlacement.Every128, Shape = TestCompoundFile.TreeShape.RightChain, MinorVersion = 0x3B };
		var built = compound.Add("EncryptedPackage", big).Add("EncryptionInfo", Compounds.Pattern(1289, 6)).Build();
		Assert.All(built.FatSectors, s => Assert.Equal(0, s % 128));

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		Assert.True(file.TryFindStream(CompoundFile.RootId, "EncryptedPackage", out var id));
		using var stream = file.OpenStream(id);
		Assert.True(stream.ExtentCount >= 300_000 / 512 / 127, $"{stream.ExtentCount} runs");
		Assert.Equal(big, await Compounds.ReadAllAsync(stream, async, 1000));
		Assert.Equal(Compounds.Pattern(1289, 6), await Compounds.ReadAsync(file, "EncryptionInfo", async));

		// POI's small files: the directory at sector 0, before the FAT.
		built = new TestCompoundFile { DirectoryFirst = true, MinorVersion = 0x3B }.Add("EncryptedPackage", Compounds.Pattern(8000, 1)).Build();
		Assert.Equal(0, built.Sectors["directory"][0]);
		using var small = await Compounds.OpenAsync(built.Bytes, async);
		Assert.Equal(Compounds.Pattern(8000, 1), await Compounds.ReadAsync(small, "EncryptedPackage", async));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAWorkbookInAMiniStreamThatComesFirst(bool async)
	{
		// POI's XOR test file: its Workbook of 1,620 bytes in the mini stream, the mini stream at sector 0, minor 0x21.
		var compound = new TestCompoundFile { MiniStreamFirst = true, MinorVersion = 0x21, Fat = TestCompoundFile.FatPlacement.Last };
		var built = compound.Add("Workbook", Compounds.Pattern(1620, 8)).Build();
		Assert.Equal(0, built.Sectors["mini stream"][0]);

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		Assert.Equal(Compounds.Pattern(1620, 8), await Compounds.ReadAsync(file, "Workbook", async));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAPartialLastSectorThatEndsAtAStreamsEnd(bool async)
	{
		// Excel 2007's: the file ends where its last stream does, 168 bytes into the last sector.
		var package = Compounds.Pattern((23 * 512) + 168, 9);
		var built = new TestCompoundFile { CutLastSector = true }.Add("EncryptionInfo", Compounds.Pattern(224, 1)).Add("EncryptedPackage", package).Build();
		Assert.NotEqual(0, built.Bytes.Length % 512);

		using (var file = await Compounds.OpenAsync(built.Bytes, async))
		{
			Assert.Equal(package, await Compounds.ReadAsync(file, "EncryptedPackage", async));
		}

		// One byte fewer, and the stream is cut short.
		using var cut = await Compounds.OpenAsync(built.Bytes.AsSpan(0, built.Bytes.Length - 1).ToArray(), async);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.ReadAsync(cut, "EncryptedPackage", async));
		Assert.Equal("The compound file's stream EncryptedPackage is cut short: the file ends inside it.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsVersion3SizesLow32Bits(bool async)
	{
		var built = Sized(new TestCompoundFile { SizeHighBits = true }).Build();

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		foreach (var size in Sizes)
		{
			Assert.Equal(Compounds.Pattern(size, size), await Compounds.ReadAsync(file, "s" + size, async));
		}

		// Version 4's sizes are 64 bits: high bits make a size no file has.
		var four = Sized(new TestCompoundFile { Version = 4 }).Build();
		four.SetEntry(four.Ids["s20000"], 0x7C, 1);
		using var v4 = await Compounds.OpenAsync(four.Bytes, async);
		var e = Assert.Throws<InvalidDataException>(() => v4.OpenStream(Compounds.Find(v4, "s20000")));
		Assert.StartsWith("The compound file's stream s20000 is damaged: its size of 4294987296 bytes needs", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesASmallStreamInRegularSectors(bool async)
	{
		// msoffcrypto-tool's small packages: 3,304 bytes, under the cutoff, but in regular sectors, where no reader looks.
		// The mini stream holds only what else is small, so the stream's size needs more mini sectors than there are.
		var compound = new TestCompoundFile().Add("EncryptionInfo", Compounds.Pattern(1289, 1)).Add("EncryptedPackage", Compounds.Pattern(3304, 2));
		compound.InRegularSectors.Add("EncryptedPackage");

		using var file = await Compounds.OpenAsync(compound.ToArray(), async);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.ReadAsync(file, "EncryptedPackage", async));
		Assert.Equal("The compound file's stream EncryptedPackage is damaged: its size of 3304 bytes needs 52 mini sectors, and there are 21.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAChainShortOfItsSize(bool async)
	{
		var built = Sized(new TestCompoundFile()).Build();
		var sectors = built.Sectors["s20000"];
		built.SetFat(sectors[10], TestCompoundFile.EndOfChain);

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.ReadAsync(file, "s20000", async));
		Assert.Equal("The compound file's stream s20000 is damaged: its chain of sectors ends after 11 of the 40 its size of 20000 bytes needs.", e.Message);

		// A chain that goes on past its size is read for its size alone.
		built = Sized(new TestCompoundFile()).Build();
		built.SetFat(built.Sectors["s4097"].Last(), (uint)built.Sectors["s20000"][0]);
		using var longer = await Compounds.OpenAsync(built.Bytes, async);
		Assert.Equal(Compounds.Pattern(4097, 4097), await Compounds.ReadAsync(longer, "s4097", async));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAChainThatLoops(bool async)
	{
		var built = Sized(new TestCompoundFile()).Build();
		var sectors = built.Sectors["s20000"];
		built.SetFat(sectors[20], (uint)sectors[5]);

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.ReadAsync(file, "s20000", async));
		Assert.Equal($"The compound file's stream s20000 is damaged: its chain comes back to sector {sectors[5]}.", e.Message);

		// A sector its own next one; and the other streams read after the walks that failed.
		built.SetFat(sectors[20], (uint)sectors[20]);
		using var self = await Compounds.OpenAsync(built.Bytes, async);
		e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.ReadAsync(self, "s20000", async));
		Assert.Equal($"The compound file's stream s20000 is damaged: its chain comes back to sector {sectors[20]}.", e.Message);
		Assert.Equal(Compounds.Pattern(8192, 8192), await Compounds.ReadAsync(self, "s8192", async));
		await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.ReadAsync(self, "s20000", async));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAChainPastTheFile(bool async)
	{
		var built = Sized(new TestCompoundFile()).Build();
		var sectors = built.Sectors["s20000"];
		var count = (built.Bytes.Length / 512) - 1;
		foreach (var next in new[] { (uint)count, 0xFFFFFFF9, TestCompoundFile.FatSector })
		{
			built.SetFat(sectors[3], next);
			using var file = await Compounds.OpenAsync(built.Bytes, async);
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.ReadAsync(file, "s20000", async));
			Assert.StartsWith("The compound file's stream s20000 is damaged: its chain reaches sector ", e.Message);
			Assert.EndsWith($" after 4 of the 40 its size needs, and there are {count}.", e.Message);
		}

		// A mini stream's chain, in the mini FAT.
		var mini = new TestCompoundFile().Add("a", Compounds.Pattern(1000, 1)).Add("b", Compounds.Pattern(1000, 2)).Build();
		mini.SetEntry(mini.Ids["b"], 0x74, 9999);
		using var miniFile = await Compounds.OpenAsync(mini.Bytes, async);
		var miniError = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.ReadAsync(miniFile, "b", async));
		Assert.Equal("The compound file's stream b is damaged: its chain reaches mini sector 9999 after 0 of the 16 its size needs, and there are 32.", miniError.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesADifatThatLoopsOrLeavesTheFile(bool async)
	{
		// A DIFAT sector that is its own next one; a FAT sector listed twice; one past the file.
		var built = Sized(new TestCompoundFile { ExtraFatSectors = 240 }).Build();
		var difat = built.DifatSectors[0];
		BitConverter.GetBytes((uint)difat).CopyTo(built.Bytes, built.SectorOffset(difat) + 508);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(built.Bytes, async));
		Assert.Equal($"The compound file's DIFAT is damaged: its chain reaches sector {difat}, past the file's {(built.Bytes.Length / 512) - 1} sectors or listed already.", e.Message);

		built = Sized(new TestCompoundFile()).Build();
		built.SetHeader(0x2C, 2);
		built.SetHeader(0x50, (uint)built.FatSectors[0]);
		e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(built.Bytes, async));
		Assert.StartsWith($"The compound file's DIFAT is damaged: it lists FAT sector {built.FatSectors[0]}, past the file's", e.Message);

		built = Sized(new TestCompoundFile()).Build();
		built.SetHeader(0x4C, 100_000);
		e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(built.Bytes, async));
		Assert.StartsWith("The compound file's DIFAT is damaged: it lists FAT sector 100000, past the file's", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesADirectoryThatLoopsOrPassesTheLimit(bool async)
	{
		var built = Sized(new TestCompoundFile()).Build();
		var directory = built.Sectors["directory"];
		built.SetFat(directory.Last(), (uint)directory[0]);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(built.Bytes, async));
		Assert.Equal($"The compound file's directory is damaged: its chain comes back to sector {directory[0]}.", e.Message);

		// The directory is a held part, under MaxPartSize: 18 entries in 5 sectors of 512 bytes.
		built = Sized(new TestCompoundFile()).Build();
		e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(built.Bytes, async, new PartLimits(2559, 1L << 40)));
		Assert.Equal("The compound file's directory is larger than ExcelReaderOptions.MaxPartSize (2559 bytes).", e.Message);
		using (await Compounds.OpenAsync(built.Bytes, async, new PartLimits(2560, 1L << 40)))
		{
		}

		// Version 4: a directory sector of 4,096 bytes, past a limit of 4,095.
		var v4 = new TestCompoundFile { Version = 4 }.Add("m", Compounds.Pattern(64, 1)).ToArray();
		e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(v4, async, new PartLimits(4095, 1L << 40)));
		Assert.Equal("The compound file's directory is larger than ExcelReaderOptions.MaxPartSize (4095 bytes).", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAMiniFatPastTheLimit(bool async)
	{
		// 10 streams of 4,095 bytes: 640 mini sectors, so 2,560 bytes of mini FAT in 5 sectors; the directory's 11 entries take 3.
		var compound = new TestCompoundFile();
		for (var i = 0; i < 10; i++)
		{
			compound.Add("m" + i, Compounds.Pattern(4095, i));
		}

		var bytes = compound.ToArray();
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(bytes, async, new PartLimits(2048, 1L << 40)));
		Assert.Equal("The compound file's mini FAT is larger than ExcelReaderOptions.MaxPartSize (2048 bytes).", e.Message);

		using var file = await Compounds.OpenAsync(bytes, async, new PartLimits(2560, 1L << 40));
		Assert.Equal(Compounds.Pattern(4095, 9), await Compounds.ReadAsync(file, "m9", async));

		// A mini FAT whose chain comes back to its first sector.
		var built = compound.Build();
		built.SetFat(built.Sectors["mini FAT"].Last(), (uint)built.Sectors["mini FAT"][0]);
		e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(built.Bytes, async));
		Assert.Equal($"The compound file's mini FAT is damaged: its chain comes back to sector {built.Sectors["mini FAT"][0]}.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAHeaderACompoundFileCantHave(bool async)
	{
		var cases = new (int Offset, ushort Value, string Message)[]
		{
			(0x1A, 2, "its major version is 2, where a compound file's is 3 or 4"),
			(0x1A, 5, "its major version is 5, where a compound file's is 3 or 4"),
			(0x1E, 10, "its sector shift is 10, where a compound file's is 9 (512-byte sectors) or 12 (4,096-byte sectors)"),
			(0x1E, 0, "its sector shift is 0, where a compound file's is 9 (512-byte sectors) or 12 (4,096-byte sectors)"),
			(0x20, 7, "its mini sector shift is 7, where a compound file's is 6 (64-byte mini sectors)"),
		};
		foreach (var (offset, value, message) in cases)
		{
			var bytes = Sized(new TestCompoundFile()).ToArray();
			BitConverter.GetBytes(value).CopyTo(bytes, offset);
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(bytes, async));
			Assert.Equal($"The compound file's header is damaged: {message}.", e.Message);
		}

		// A header cut short.
		var whole = Sized(new TestCompoundFile()).ToArray();
		var cut = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(whole.AsSpan(0, 300).ToArray(), async));
		Assert.Equal("The compound file is cut short: it is 300 bytes, shorter than its 512-byte header.", cut.Message);

	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesEachStructureCutShort(bool async)
	{
		// Each structure the last sector of its file, which ends a byte early: a FAT sector (the FAT last), the directory
		// (nothing in sectors after it), the mini FAT (the mini stream first, so nothing after the mini FAT) and a DIFAT
		// sector (the FAT and DIFAT last).
		var fat = new TestCompoundFile { Fat = TestCompoundFile.FatPlacement.Last }.Add("a", Compounds.Pattern(5000, 1)).Build();
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(Cut(fat.Bytes), async));
		Assert.Equal($"The compound file's FAT is cut short: the file ends inside its sector {fat.FatSectors.Last()}.", e.Message);

		var directory = new TestCompoundFile().Add("empty", []).Build();
		Assert.Equal((directory.Bytes.Length / 512) - 2, directory.Sectors["directory"].Last());
		e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(Cut(directory.Bytes), async));
		Assert.Equal("The compound file's directory is cut short: the file ends inside it.", e.Message);

		var miniFat = new TestCompoundFile { MiniStreamFirst = true }.Add("small", Compounds.Pattern(100, 1)).Build();
		Assert.Equal((miniFat.Bytes.Length / 512) - 2, miniFat.Sectors["mini FAT"].Last());
		e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(Cut(miniFat.Bytes), async));
		Assert.Equal("The compound file's mini FAT is cut short: the file ends inside it.", e.Message);

		var difat = new TestCompoundFile { Fat = TestCompoundFile.FatPlacement.Last, ExtraFatSectors = 110 }.Add("a", Compounds.Pattern(5000, 1)).Build();
		Assert.Equal((difat.Bytes.Length / 512) - 2, difat.DifatSectors.Last());
		e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(Cut(difat.Bytes), async));
		Assert.Equal($"The compound file's DIFAT is cut short: the file ends inside its sector {difat.DifatSectors.Last()}.", e.Message);

		// Whole, each opens.
		foreach (var whole in new[] { fat, directory, miniFat, difat })
		{
			using var file = await Compounds.OpenAsync(whole.Bytes, async);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesADamagedRootChain(bool async)
	{
		// The root's chain is the mini stream's: 32 mini sectors of two streams, 2,048 bytes in 4 sectors. Ended at once,
		// and coming back to its first sector, it fails the first small stream opened, as the mini stream.
		var built = new TestCompoundFile().Add("a", Compounds.Pattern(1000, 1)).Add("b", Compounds.Pattern(1000, 2)).Add("big", Compounds.Pattern(5000, 3)).Build();
		var ended = built with { Bytes = (byte[])built.Bytes.Clone() };
		ended.SetEntry(CompoundFile.RootId, 0x74, TestCompoundFile.EndOfChain);
		using (var file = await Compounds.OpenAsync(ended.Bytes, async))
		{
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.ReadAsync(file, "a", async));
			Assert.Equal("The compound file's mini stream is damaged: its chain of sectors ends after 0 of the 4 its size of 2048 bytes needs.", e.Message);
			Assert.Equal(Compounds.Pattern(5000, 3), await Compounds.ReadAsync(file, "big", async));
		}

		var mini = built.Sectors["mini stream"];
		built.SetFat(mini[1], (uint)mini[0]);
		using var looped = await Compounds.OpenAsync(built.Bytes, async);
		var loop = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.ReadAsync(looped, "b", async));
		Assert.Equal($"The compound file's mini stream is damaged: its chain comes back to sector {mini[0]}.", loop.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesADirectoryWithoutItsRootFirst(bool async)
	{
		var built = Sized(new TestCompoundFile()).Build();
		built.Bytes[built.EntryOffset(0) + 0x42] = 1;

		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Compounds.OpenAsync(built.Bytes, async));
		Assert.Equal("The compound file's directory is damaged: its first entry is not the root storage.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task EndsABranchAtALinkPastTheDirectoryOrBackToAnEntry(bool async)
	{
		var built = new TestCompoundFile { Shape = TestCompoundFile.TreeShape.RightChain }
			.Add("a", Compounds.Pattern(10, 1)).Add("bb", Compounds.Pattern(10, 2)).Add("ccc", Compounds.Pattern(10, 3)).Add("dddd", Compounds.Pattern(10, 4)).Build();

		// "bb" links back to "a", the tree's top, and to an entry past the directory: the walk ends each branch and goes on.
		built.SetEntry(built.Ids["bb"], 0x44, (uint)built.Ids["a"]);
		built.SetEntry(built.Ids["ccc"], 0x44, 1_000_000);

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		foreach (var name in new[] { "a", "bb", "ccc", "dddd" })
		{
			Assert.True(file.TryFindStream(CompoundFile.RootId, name, out _), name);
		}

		Assert.Equal(4, file.Children(CompoundFile.RootId).Count);

		// The root's child pointing at the root itself.
		built.SetEntry(0, 0x4C, 0);
		using var self = await Compounds.OpenAsync(built.Bytes, async);
		Assert.Empty(self.Children(CompoundFile.RootId));
		Assert.False(self.TryFind(CompoundFile.RootId, "a", out _));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task SkipsEntriesOfAnotherTypeOrABadNameAndTakesTheFirstOfTwoNames(bool async)
	{
		var built = new TestCompoundFile { Shape = TestCompoundFile.TreeShape.RightChain }
			.Add("Workbook", Compounds.Pattern(10, 1)).Add("WORKBOOK", Compounds.Pattern(10, 2)).Add("x", Compounds.Pattern(10, 3)).Add("y", Compounds.Pattern(10, 4)).Build();

		// Two of one name, ignoring case: the first in the walk's order. An odd name length, and a type no entry has.
		built.Bytes[built.EntryOffset(built.Ids["x"]) + 0x40] = 3;
		built.Bytes[built.EntryOffset(built.Ids["y"]) + 0x42] = 7;

		using var file = await Compounds.OpenAsync(built.Bytes, async);
		Assert.True(file.TryFindStream(CompoundFile.RootId, "workbook", out var id));
		var named = file.Children(CompoundFile.RootId).Where(c => file.Entry(c).HasName("Workbook")).ToList();
		Assert.Equal(2, named.Count);
		Assert.Equal(named[0], id);
		using var stream = file.OpenStream(id);
		Assert.Equal(Compounds.Pattern(10, file.Entry(id).Name == "Workbook" ? 1 : 2), await Compounds.ReadAllAsync(stream, async));
		Assert.False(file.TryFind(CompoundFile.RootId, "x", out _));
		Assert.False(file.TryFind(CompoundFile.RootId, "y", out _));
		Assert.Equal(3, file.Children(CompoundFile.RootId).Count);
		Assert.Throws<InvalidOperationException>(() => file.OpenStream(CompoundFile.RootId));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task OwnsItsInput(bool async)
	{
		var bytes = Sized(new TestCompoundFile()).ToArray();

		// Disposed, it disposes the caller's stream, and its streams' reads throw.
		var stream = new MemoryStream(bytes);
		var input = await Packages.Run(async, a => WorkbookInput.OpenAsync(stream, false, Packages.Limits, a, CancellationToken.None));
		var file = await Packages.Run(async, a => CompoundFile.OpenAsync(input, Packages.Limits, a, CancellationToken.None));
		var opened = file.OpenStream(Compounds.Find(file, "s20000"));
		if (async)
		{
			await file.DisposeAsync();
		}
		else
		{
			file.Dispose();
		}

		Assert.True(file.IsDisposed);
		Assert.False(stream.CanRead);
		var e = Assert.Throws<ObjectDisposedException>(() => opened.ReadByte());
		Assert.Equal("ExcelWorkbook", e.ObjectName);
		Assert.False(opened.CanRead);
		Assert.False(opened.CanSeek);
		Assert.Equal("ExcelWorkbook", Assert.Throws<ObjectDisposedException>(() => file.OpenStream(1)).ObjectName);

		// Left open, it leaves the caller's stream open.
		stream = new MemoryStream(bytes);
		input = await Packages.Run(async, a => WorkbookInput.OpenAsync(stream, false, Packages.Limits, a, CancellationToken.None));
		file = await Packages.Run(async, a => CompoundFile.OpenAsync(input, Packages.Limits, a, CancellationToken.None));
		file.LeaveInputOpen();
		file.Dispose();
		Assert.True(stream.CanRead);

		// When the open fails, the caller's stream is the caller's to dispose.
		bytes[0x1A] = 9;
		stream = new MemoryStream(bytes);
		input = await Packages.Run(async, a => WorkbookInput.OpenAsync(stream, false, Packages.Limits, a, CancellationToken.None));
		await Assert.ThrowsAsync<InvalidDataException>(() => Packages.Run(async, a => CompoundFile.OpenAsync(input, Packages.Limits, a, CancellationToken.None)));
		Assert.True(stream.CanRead);
	}

	[Fact]
	public async Task CancelsAnAsynchronousOpen()
	{
		var bytes = Sized(new TestCompoundFile()).ToArray();
		var input = await WorkbookInput.OpenAsync(new MemoryStream(bytes), false, Packages.Limits, true, CancellationToken.None);
		using var cancelled = new CancellationTokenSource();
		cancelled.Cancel();

		await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CompoundFile.OpenAsync(input, Packages.Limits, true, cancelled.Token).AsTask());
	}

	/// <summary>
	/// A seekable stream of a length whose bytes are zeros but for some regions, as a sparse file reads. Its async reads
	/// complete at once.
	/// </summary>
	/// <param name="regions">The bytes at their offsets, apart from one another.</param>
	/// <param name="length">The stream's length.</param>
	private sealed class SparseStream(Dictionary<long, byte[]> regions, long length) : Stream
	{
		private long position;

		/// <inheritdoc/>
		public override bool CanRead => true;

		/// <inheritdoc/>
		public override bool CanSeek => true;

		/// <inheritdoc/>
		public override bool CanWrite => false;

		/// <inheritdoc/>
		public override long Length => length;

		/// <inheritdoc/>
		public override long Position
		{
			get => position;
			set => position = value;
		}

		/// <inheritdoc/>
		public override int Read(byte[] buffer, int offset, int count)
		{
			var read = (int)Math.Max(0, Math.Min(count, length - position));
			Array.Clear(buffer, offset, read);
			foreach (var region in regions)
			{
				var start = region.Key;
				var bytes = region.Value;
				var from = Math.Max(start, position);
				var to = Math.Min(start + bytes.Length, position + read);
				if (from < to)
				{
					Array.Copy(bytes, from - start, buffer, offset + (from - position), to - from);
				}
			}

			position += read;

			return read;
		}

		/// <inheritdoc/>
		public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => Task.FromResult(Read(buffer, offset, count));

		/// <inheritdoc/>
		public override void Flush()
		{
		}

		/// <inheritdoc/>
		public override long Seek(long offset, SeekOrigin origin) => position = origin switch
		{
			SeekOrigin.Begin => offset,
			SeekOrigin.Current => position + offset,
			_ => length + offset,
		};

		/// <inheritdoc/>
		public override void SetLength(long value) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}

	/// <summary>A file's bytes but its last.</summary>
	/// <param name="bytes">The file.</param>
	/// <returns>A copy, a byte shorter.</returns>
	private static byte[] Cut(byte[] bytes) => bytes.AsSpan(0, bytes.Length - 1).ToArray();

	/// <summary>A file of a stream of each of <see cref="Sizes"/>, each named <c>s</c> and its size, and two in storages.</summary>
	/// <param name="compound">The file, with its knobs.</param>
	/// <returns>The file.</returns>
	private static TestCompoundFile Sized(TestCompoundFile compound)
	{
		foreach (var size in Sizes)
		{
			compound.Add("s" + size, Compounds.Pattern(size, size));
		}

		return compound.Add("Storage/Inner/Nested", Compounds.Pattern(777, 1)).Add("Storage/Big", Compounds.Pattern(5000, 2));
	}
}
