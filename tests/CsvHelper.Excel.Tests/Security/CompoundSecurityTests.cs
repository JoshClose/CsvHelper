using System.Buffers.Binary;
using System.Diagnostics;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// The compound-file reader against hostile files (Phase 10's "Limits"): nothing allocated from a count or a size a file
/// claims, but the visited set, sized by the input's length: up to 256 MB for a seekable stream that claims about 1 TB,
/// held while the workbook is open (step 18p); a directory a hundred thousand entries deep walked without recursion; and
/// every loop ended by its visited set, sync and async.
/// </summary>
public class CompoundSecurityTests
{
	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FailsAFileOfClaimsWithoutAllocatingFromThem(bool async)
	{
		foreach (var (name, bytes) in Claims())
		{
			var before = Allocated();
			var e = await Record.ExceptionAsync(() => Open(bytes, async));
			var allocated = Allocated() - before;

			Assert.True(e is InvalidDataException, $"{name}: {e}");
#if NET
			// The file is 2.5 KB: the header, the visited set, a few lists, and the exception, whatever it claims.
			Assert.True(allocated < 64 * 1024, $"{name}: {allocated} bytes");
#endif
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FailsAStreamThatClaimsMoreThanTheFileWithoutAllocatingFromIt(bool async)
	{
		// Version 4's 64-bit sizes: 2^62 bytes, past the file's sectors before any of its chain is walked.
		var built = new TestCompoundFile { Version = 4 }.Add("Workbook", Compounds.Pattern(5000, 1)).Add("small", Compounds.Pattern(100, 2)).Build();
		BinaryPrimitives.WriteUInt64LittleEndian(built.Bytes.AsSpan(built.EntryOffset(built.Ids["Workbook"]) + 0x78), 1UL << 62);
		BinaryPrimitives.WriteUInt64LittleEndian(built.Bytes.AsSpan(built.EntryOffset(0) + 0x78), 1UL << 62);
		using var file = await Compounds.OpenAsync(built.Bytes, async);

		// The stream's own map, and the small stream's through the mini stream's, the root's.
		foreach (var (stream, map) in new[] { ("Workbook", "stream Workbook"), ("small", "mini stream") })
		{
			var before = Allocated();
			var e = Assert.Throws<InvalidDataException>(() => file.OpenStream(Compounds.Find(file, stream)));
			var allocated = Allocated() - before;
			Assert.StartsWith($"The compound file's {map} is damaged: its size of 4611686018427387904 bytes needs 1125899906842624 sectors, and there are ", e.Message);
#if NET
			Assert.True(allocated < 64 * 1024, $"{stream}: {allocated} bytes");
#endif
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FailsALengthNoFatCanHoldWithoutAllocatingFromIt(bool async)
	{
		// A seekable stream that claims a length its bytes don't have, as a sparse file of that size would: just past the
		// FAT's most entries (about 1 TB of 512-byte sectors), and 16 TB. The open refuses it before the visited set is made.
		var bytes = new TestCompoundFile().Add("a", Compounds.Pattern(100, 1)).ToArray();
		foreach (var length in new[] { ((0x7FFFFFC7L + 1) * 512) + 512, 16L << 40 })
		{
			var sectors = ((length - 512 - 1) >> 9) + 1;
			var stream = new ClaimingStream(bytes, length);
			var input = await Packages.Run(async, a => WorkbookInput.OpenAsync(stream, false, Packages.Limits, a, CancellationToken.None));
			var before = Allocated();
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => Packages.Run(async, a => CompoundFile.OpenAsync(input, Packages.Limits, a, CancellationToken.None)));
			var allocated = Allocated() - before;

			Assert.Equal($"The compound file is too large: its {length} bytes are {sectors} sectors, more than a FAT of 2147483591 entries can hold.", e.Message);
#if NET
			Assert.True(allocated < 64 * 1024, $"{length}: {allocated} bytes");
#endif

			// Through the public API, which leaves the caller's stream open.
			var claimed = new ClaimingStream(bytes, length);
			var open = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(claimed) : ExcelWorkbook.Open(claimed));
			Assert.Equal(e.Message, open.Message);
			Assert.True(claimed.CanRead);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task HoldsALyingStreamsVisitedSetAtTheAcceptedBound(bool async)
	{
		// A seekable stream that claims the most a FAT can hold, 2,147,483,591 sectors (about 1 TB of 512-byte sectors), over
		// a small file: the open allocates the visited set for every sector claimed, 256 MB, as step 4's review accepted
		// (sizing it by the FAT read instead wasn't built), and no more; the file's own bytes then read as they are, sync and
		// async (step 18p, recommendation 42). It is the bound: a byte more is refused before anything is allocated.
		var bytes = new TestCompoundFile().Add("Workbook", Compounds.Pattern(5000, 1)).Add("small", Compounds.Pattern(100, 2)).ToArray();
		const long MostSectors = 0x7FFFFFC7;
		var length = (MostSectors * 512) + 512;
		var visitedSet = ((MostSectors + 63) >> 6) * 8;
		Assert.Equal(256L << 20, visitedSet);
		var stream = new ClaimingStream(bytes, length);
		var input = await Packages.Run(async, a => WorkbookInput.OpenAsync(stream, false, Packages.Limits, a, CancellationToken.None));
		var before = Allocated();
		using (var file = await Packages.Run(async, a => CompoundFile.OpenAsync(input, Packages.Limits, a, CancellationToken.None)))
		{
			var allocated = Allocated() - before;
			Assert.Equal(Compounds.Pattern(5000, 1), await Compounds.ReadAsync(file, "Workbook", async));
			Assert.Equal(Compounds.Pattern(100, 2), await Compounds.ReadAsync(file, "small", async));
#if NET
			Assert.InRange(allocated, visitedSet, visitedSet + (64 * 1024));
#endif
		}

		var past = new ClaimingStream(bytes, length + 1);
		var pastInput = await Packages.Run(async, a => WorkbookInput.OpenAsync(past, false, Packages.Limits, a, CancellationToken.None));
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Packages.Run(async, a => CompoundFile.OpenAsync(pastInput, Packages.Limits, a, CancellationToken.None)));
		Assert.StartsWith("The compound file is too large: ", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task WalksADirectoryAHundredThousandDeep(bool async)
	{
		// One branch of 100,000 entries, each the right sibling of the one before, and the same the other way: the walk is
		// iterative, so the stack doesn't grow with it.
		foreach (var shape in new[] { TestCompoundFile.TreeShape.RightChain, TestCompoundFile.TreeShape.LeftChain })
		{
			var compound = new TestCompoundFile { Shape = shape };
			for (var i = 0; i < 100_000; i++)
			{
				compound.Add("e" + i.ToString("D6", System.Globalization.CultureInfo.InvariantCulture), []);
			}

			compound.Add("Workbook", Compounds.Pattern(5000, 1));
			var watch = Stopwatch.StartNew();
			using var file = await Compounds.OpenAsync(compound.ToArray(), async);
			Assert.Equal(Compounds.Pattern(5000, 1), await Compounds.ReadAsync(file, "Workbook", async));
			Assert.True(file.TryFind(CompoundFile.RootId, "e099999", out _));
			Assert.False(file.TryFind(CompoundFile.RootId, "missing", out _));
			Assert.Equal(100_001, file.Children(CompoundFile.RootId).Count);
			Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), watch.Elapsed.ToString());
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task EndsEveryLoopOfAFileWhoseEveryChainLoops(bool async)
	{
		// Every FAT entry its own sector: the directory's chain comes back at once.
		var built = new TestCompoundFile().Add("a", Compounds.Pattern(5000, 1)).Build();
		for (var sector = 0; sector < (built.Bytes.Length / 512) - 1; sector++)
		{
			built.SetFat(sector, (uint)sector);
		}

		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Open(built.Bytes, async));
		Assert.StartsWith("The compound file's directory is damaged: its chain comes back to sector ", e.Message);

		// Every sibling link of every entry the root's child: the walk visits each entry once.
		built = new TestCompoundFile().Add("a", Compounds.Pattern(10, 1)).Add("b", Compounds.Pattern(10, 2)).Add("c", Compounds.Pattern(10, 3)).Build();
		foreach (var id in new[] { 1, 2, 3 })
		{
			built.SetEntry(id, 0x44, 1);
			built.SetEntry(id, 0x48, 1);
			built.SetEntry(id, 0x4C, 0);
		}

		built.SetEntry(0, 0x4C, 1);
		using var file = await Compounds.OpenAsync(built.Bytes, async);
		Assert.Single(file.Children(CompoundFile.RootId));
		Assert.False(file.TryFind(CompoundFile.RootId, "zzz", out _));
	}

	/// <summary>Files of five sectors that claim what they don't have, each to fail as damaged.</summary>
	/// <returns>Each file, named.</returns>
	private static IEnumerable<(string Name, byte[] Bytes)> Claims()
	{
		var plain = new TestCompoundFile().Add("a", Compounds.Pattern(100, 1)).ToArray();

		// The header's count of FAT sectors at its most, and its DIFAT listing sector after sector, to past the file.
		var fats = Copy(plain);
		BinaryPrimitives.WriteUInt32LittleEndian(fats.AsSpan(0x2C), 0xFFFFFFFF);
		for (var i = 0; i < 109; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(fats.AsSpan(0x4C + (i * 4)), (uint)i);
		}

		yield return ("FAT sectors", fats);

		// The header's DIFAT a special value after the FAT's sector, the count of FAT sectors at its most.
		var special = Copy(plain);
		BinaryPrimitives.WriteUInt32LittleEndian(special.AsSpan(0x2C), 0xFFFFFFFF);
		BinaryPrimitives.WriteUInt32LittleEndian(special.AsSpan(0x50), 0xFFFFFFF0);
		yield return ("a special value in the header's DIFAT", special);

		// A DIFAT chain that comes back to its first sector: its 127 FAT sectors after the header's 109, and the next pointer
		// to itself, with the counts of FAT and DIFAT sectors at their most.
		var chain = new TestCompoundFile { ExtraFatSectors = 240 }.Add("a", Compounds.Pattern(100, 1)).Build();
		var first = chain.DifatSectors[0];
		BinaryPrimitives.WriteUInt32LittleEndian(chain.Bytes.AsSpan(0x2C), 0xFFFFFFFF);
		BinaryPrimitives.WriteUInt32LittleEndian(chain.Bytes.AsSpan(0x48), 0xFFFFFFFF);
		BinaryPrimitives.WriteUInt32LittleEndian(chain.Bytes.AsSpan(chain.SectorOffset(first) + 508), (uint)first);
		yield return ("a DIFAT chain that loops", chain.Bytes);

		// A directory and a mini FAT whose first sectors are past any file, and counts of them at their most.
		var directory = Copy(plain);
		BinaryPrimitives.WriteUInt32LittleEndian(directory.AsSpan(0x28), 0xFFFFFFFF);
		BinaryPrimitives.WriteUInt32LittleEndian(directory.AsSpan(0x30), 0xFFFFFFF9);
		yield return ("directory", directory);

		var miniFat = Copy(plain);
		BinaryPrimitives.WriteUInt32LittleEndian(miniFat.AsSpan(0x3C), 0x7FFFFFFF);
		BinaryPrimitives.WriteUInt32LittleEndian(miniFat.AsSpan(0x40), 0xFFFFFFFF);
		yield return ("mini FAT", miniFat);
	}

	/// <summary>
	/// A seekable stream over bytes that claims a length they don't have; reads past the bytes find nothing. Its async reads
	/// complete at once, as a <see cref="MemoryStream"/>'s do, so that an async open stays on the thread whose allocations
	/// are counted.
	/// </summary>
	/// <param name="bytes">The bytes.</param>
	/// <param name="length">The length it claims.</param>
	private sealed class ClaimingStream(byte[] bytes, long length) : Stream
	{
		private readonly MemoryStream inner = new(bytes, false);

		/// <inheritdoc/>
		public override bool CanRead => inner.CanRead;

		/// <inheritdoc/>
		public override bool CanSeek => inner.CanSeek;

		/// <inheritdoc/>
		public override bool CanWrite => false;

		/// <inheritdoc/>
		public override long Length => length;

		/// <inheritdoc/>
		public override long Position
		{
			get => inner.Position;
			set => inner.Position = value;
		}

		/// <inheritdoc/>
		public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);

		/// <inheritdoc/>
		public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);

#if NET
		/// <inheritdoc/>
		public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
#endif

		/// <inheritdoc/>
		public override void Flush()
		{
		}

		/// <inheritdoc/>
		public override long Seek(long offset, SeekOrigin origin) => origin == SeekOrigin.End ? inner.Position = length + offset : inner.Seek(offset, origin);

		/// <inheritdoc/>
		public override void SetLength(long value) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		/// <inheritdoc/>
		protected override void Dispose(bool disposing)
		{
			inner.Dispose();
			base.Dispose(disposing);
		}
	}

	/// <summary>A copy of a file, for its header to claim things in.</summary>
	/// <param name="file">The file.</param>
	/// <returns>The copy.</returns>
	private static byte[] Copy(byte[] file) => (byte[])file.Clone();

	/// <summary>Opens a compound file and disposes it.</summary>
	/// <param name="bytes">The file.</param>
	/// <param name="async">Whether to open it asynchronously.</param>
	/// <returns>A task that completes when it is open and disposed.</returns>
	private static async Task Open(byte[] bytes, bool async)
	{
		using var file = await Compounds.OpenAsync(bytes, async);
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
}
