using System.Security.Cryptography;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Compound;

/// <summary>
/// A compound file's streams (<see cref="CompoundStream"/>): reads at random offsets and lengths equal to a sequential
/// read, across sector, run and mini sector boundaries, byte by byte, sync and async; seeks; and the two committed
/// compound files read as olefile 0.47 reads them.
/// </summary>
public class CompoundStreamTests
{
	/// <summary>The committed compound files' streams as olefile 0.47 lists them (<c>raise_defects=DEFECT_INCORRECT</c>, no issues): path, size and SHA-256.</summary>
	public static TheoryData<string, string, long, string> Committed => new()
	{
		{ "excel/encrypted.xlsx", Compounds.DataSpaces + "/DataSpaceInfo/StrongEncryptionDataSpace", 64, "167181108f6fd083cd67d569e9906a592ca923bc2d4c571ed1242caf92ed48f8" },
		{ "excel/encrypted.xlsx", Compounds.DataSpaces + "/DataSpaceMap", 112, "b520d7662070c97304b0bbff09af9f61baaa6872976663ed1a886abc7c29cb15" },
		{ "excel/encrypted.xlsx", Compounds.DataSpaces + "/TransformInfo/StrongEncryptionTransform/" + Compounds.Primary, 200, "990349482cd707ba3093d6fff5bb72167a38f0831e58789a92c25cdeb01f7f93" },
		{ "excel/encrypted.xlsx", Compounds.DataSpaces + "/Version", 76, "e81d2d7f4d8b4aa96a9d1ac9aad489caa06f24c3de2b66471479daf34672ce3a" },
		{ "excel/encrypted.xlsx", "EncryptedPackage", 17448, "2f425b42949a530a475f5404fafe86130ada814108688e6a98fa00a7a8b894ff" },
		{ "excel/encrypted.xlsx", "EncryptionInfo", 1289, "53ef77042372b052cae38c2f2761a8b72ed025e0faa850da6b4e037f118a646a" },
		{ "excel/legacy.xls", Compounds.DocumentSummaryInformation, 4096, "728f082ba1679866cc905245062ede87cffc5359ce59f837790554a670675107" },
		{ "excel/legacy.xls", Compounds.SummaryInformation, 4096, "c7788f7939f8026adf59d883f8151b9955870c58d6ccedb1b91604d99bb75d05" },
		{ "excel/legacy.xls", "Workbook", 57599, "772ce1edcb26d5b075cb3966a4aaeff93eb242b4f379c2cd764c1a500d63688e" },
	};

	[Theory]
	[InlineData(3, false)]
	[InlineData(3, true)]
	[InlineData(4, false)]
	[InlineData(4, true)]
	public async Task ReadsAtRandomAsSequentially(int version, bool async)
	{
		// A regular stream in runs (a FAT sector every 128 sectors) and a stream in the mini stream, both read in pieces of
		// random offsets and lengths, and from every boundary of their sectors.
		var big = Compounds.Pattern(400_000, 1);
		var small = Compounds.Pattern(4000, 2);
		var compound = new TestCompoundFile { Version = version, Fat = TestCompoundFile.FatPlacement.Every128 }
			.Add("pad", Compounds.Pattern(3000, 3)).Add("big", big).Add("small", small);
		using var file = await Compounds.OpenAsync(compound.ToArray(), async);
		var random = new Random(version);
		foreach (var (name, expected, unit) in new[] { ("big", big, file.SectorSize), ("small", small, 64) })
		{
			using var stream = file.OpenStream(Compounds.Find(file, name));
			Assert.Equal(expected.Length, stream.Length);
			for (var round = 0; round < 300; round++)
			{
				var offset = random.Next(0, expected.Length + 10);
				var count = random.Next(0, Math.Min(3 * unit, 20_000));
				await CheckAsync(stream, expected, offset, count, async);
			}

			// Each boundary, a byte either side.
			for (var edge = unit; edge < expected.Length; edge += unit)
			{
				await CheckAsync(stream, expected, edge - 1, 2, async);
				await CheckAsync(stream, expected, edge - 3, unit + 6, async);
			}
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsByteByByte(bool async)
	{
		var data = Compounds.Pattern(5000, 4);
		var mini = Compounds.Pattern(700, 5);
		using var file = await Compounds.OpenAsync(new TestCompoundFile().Add("a", data).Add("b", mini).ToArray(), async);

		foreach (var (name, expected) in new[] { ("a", data), ("b", mini) })
		{
			using var stream = file.OpenStream(Compounds.Find(file, name));
			Assert.Equal(expected, await Compounds.ReadAllAsync(stream, async, 1));
			Assert.Equal(-1, stream.ReadByte());
		}
	}

	[Fact]
	public async Task SeeksAsAStreamDoes()
	{
		var data = Compounds.Pattern(5000, 6);
		using var file = await Compounds.OpenAsync(new TestCompoundFile().Add("a", data).ToArray(), false);
		using var stream = file.OpenStream(Compounds.Find(file, "a"));

		Assert.True(stream.CanRead);
		Assert.True(stream.CanSeek);
		Assert.False(stream.CanWrite);
		Assert.Equal(4000, stream.Seek(4000, SeekOrigin.Begin));
		Assert.Equal(4100, stream.Seek(100, SeekOrigin.Current));
		Assert.Equal(data[4100], stream.ReadByte());
		Assert.Equal(4990, stream.Seek(-10, SeekOrigin.End));
		Assert.Equal(data.AsSpan(4990).ToArray(), await Compounds.ReadAllAsync(stream, false));

		// Past the end reads nothing; before the start can't be.
		stream.Position = 6000;
		Assert.Equal(0, stream.Read(new byte[10], 0, 10));
		Assert.Equal(0, await stream.ReadAsync(new byte[10], 0, 10));
		Assert.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin));
		Assert.Throws<ArgumentOutOfRangeException>(() => stream.Position = -1);
		Assert.Throws<ArgumentOutOfRangeException>(() => stream.Read(new byte[10], 5, 6));
		Assert.Throws<NotSupportedException>(() => stream.Write(new byte[1], 0, 1));
		Assert.Throws<NotSupportedException>(() => stream.SetLength(1));

		// Disposed, it reads no more, but the file's other streams do.
		stream.Dispose();
		Assert.False(stream.CanRead);
		Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
		using var again = file.OpenStream(Compounds.Find(file, "a"));
		Assert.Equal(data, await Compounds.ReadAllAsync(again, true));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsTwoStreamsInTurn(bool async)
	{
		// Each read seeks the base, so streams of one file, regular and mini, can be read alternately.
		var a = Compounds.Pattern(9000, 7);
		var b = Compounds.Pattern(3000, 8);
		var c = Compounds.Pattern(2000, 9);
		using var file = await Compounds.OpenAsync(new TestCompoundFile().Add("a", a).Add("b", b).Add("c", c).ToArray(), async);
		var streams = new[] { "a", "b", "c" }.Select(n => file.OpenStream(Compounds.Find(file, n))).ToArray();
		var outputs = streams.Select(_ => new MemoryStream()).ToArray();
		var buffer = new byte[333];
		var done = false;
		while (!done)
		{
			done = true;
			for (var i = 0; i < streams.Length; i++)
			{
				var count = async ? await streams[i].ReadAsync(buffer, 0, buffer.Length) : streams[i].Read(buffer, 0, buffer.Length);
				outputs[i].Write(buffer, 0, count);
				done &= count == 0;
			}
		}

		Assert.Equal(a, outputs[0].ToArray());
		Assert.Equal(b, outputs[1].ToArray());
		Assert.Equal(c, outputs[2].ToArray());
	}

	[Fact]
	public async Task ReadsAsynchronouslyThroughout()
	{
		// Over a seekable stream that reads only asynchronously, the async open and every stream's reads, in the file's
		// sectors and in the mini stream, never read synchronously.
		var data = Compounds.Pattern(20_000, 1);
		var mini = Compounds.Pattern(1000, 2);
		var bytes = new TestCompoundFile().Add("big", data).Add("mini", mini).ToArray();
		var input = await WorkbookInput.OpenAsync(new AsyncOnlySeekableStream(bytes), false, Packages.Limits, true, CancellationToken.None);
		using var file = await CompoundFile.OpenAsync(input, Packages.Limits, true, CancellationToken.None);

		Assert.Equal(data, await Compounds.ReadAsync(file, "big", true));
		Assert.Equal(mini, await Compounds.ReadAsync(file, "mini", true));
		using var stream = file.OpenStream(Compounds.Find(file, "big"));
		Assert.Throws<NotSupportedException>(() => stream.ReadByte());
	}

	[Theory]
	[MemberData(nameof(Committed))]
	public async Task ReadsTheCommittedFilesAsOlefileDoes(string path, string stream, long size, string sha256)
	{
		var bytes = File.ReadAllBytes(CorpusFiles.PathOf(path));
		foreach (var async in new[] { false, true })
		{
			using var file = await Compounds.OpenAsync(bytes, async);
			var id = Compounds.Find(file, stream);
			Assert.True(id >= 0);
			Assert.Equal(size, file.SizeOf(id));
			using var opened = file.OpenStream(id);
			using var sha = SHA256.Create();
			Assert.Equal(sha256, BitConverter.ToString(sha.ComputeHash(await Compounds.ReadAllAsync(opened, async, 1000))).Replace("-", "").ToLowerInvariant());
		}
	}

	[Fact]
	public async Task ListsTheCommittedFilesEntries()
	{
		// Every entry, walked from the root, as olefile lists them: encrypted.xlsx's data spaces in storages, and
		// legacy.xls's three streams. Excel's FAT sectors past the file's 46 sectors aren't held.
		using var encrypted = await Compounds.OpenAsync(File.ReadAllBytes(CorpusFiles.PathOf("excel/encrypted.xlsx")), false);
		Assert.Equal(
			[
				Compounds.DataSpaces,
				Compounds.DataSpaces + "/DataSpaceInfo",
				Compounds.DataSpaces + "/DataSpaceInfo/StrongEncryptionDataSpace",
				Compounds.DataSpaces + "/DataSpaceMap",
				Compounds.DataSpaces + "/TransformInfo",
				Compounds.DataSpaces + "/TransformInfo/StrongEncryptionTransform",
				Compounds.DataSpaces + "/TransformInfo/StrongEncryptionTransform/" + Compounds.Primary,
				Compounds.DataSpaces + "/Version",
				"EncryptedPackage",
				"EncryptionInfo",
			],
			Paths(encrypted).OrderBy(p => p, StringComparer.Ordinal));
		Assert.Equal(12, encrypted.EntryCount);
		Assert.Equal(46, encrypted.FatLength);
		using (var package = encrypted.OpenStream(Compounds.Find(encrypted, "EncryptedPackage")))
		{
			Assert.Equal(1, package.ExtentCount);
		}

		using var legacy = await Compounds.OpenAsync(File.ReadAllBytes(CorpusFiles.PathOf("excel/legacy.xls")), true);
		Assert.Equal([Compounds.DocumentSummaryInformation, Compounds.SummaryInformation, "Workbook"], Paths(legacy).OrderBy(p => p, StringComparer.Ordinal));
		Assert.Equal(132, legacy.FatLength);
		using var workbook = legacy.OpenStream(Compounds.Find(legacy, "Workbook"));
		Assert.Equal(1, workbook.ExtentCount);
	}

	/// <summary>Reads at an offset, and checks the bytes against the stream's.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="expected">The stream's bytes.</param>
	/// <param name="offset">Where to read.</param>
	/// <param name="count">The bytes to ask for.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>A task that completes when it is checked.</returns>
	private static async Task CheckAsync(Stream stream, byte[] expected, int offset, int count, bool async)
	{
		stream.Position = offset;
		var buffer = new byte[count + 2];
		var read = async ? await stream.ReadAsync(buffer, 1, count) : stream.Read(buffer, 1, count);
		var available = Math.Max(0, Math.Min(count, expected.Length - offset));
		Assert.Equal(available, read);
		Assert.Equal(expected.AsSpan(Math.Min(offset, expected.Length), available).ToArray(), buffer.AsSpan(1, read).ToArray());
		Assert.Equal(0, buffer[0]);
		Assert.Equal(0, buffer[count + 1]);
		Assert.Equal(offset + read, stream.Position);
	}

	/// <summary>A seekable stream over bytes that reads only asynchronously: a synchronous read throws.</summary>
	/// <param name="bytes">The bytes.</param>
	private sealed class AsyncOnlySeekableStream(byte[] bytes) : Stream
	{
		private readonly MemoryStream inner = new(bytes, false);

		/// <inheritdoc/>
		public override bool CanRead => true;

		/// <inheritdoc/>
		public override bool CanSeek => true;

		/// <inheritdoc/>
		public override bool CanWrite => false;

		/// <inheritdoc/>
		public override long Length => inner.Length;

		/// <inheritdoc/>
		public override long Position
		{
			get => inner.Position;
			set => inner.Position = value;
		}

		/// <inheritdoc/>
		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("The stream reads only asynchronously.");

		/// <inheritdoc/>
		public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
		{
			await Task.Yield();

			return inner.Read(buffer, offset, count);
		}

#if NET
		/// <inheritdoc/>
		public override int Read(Span<byte> buffer) => throw new NotSupportedException("The stream reads only asynchronously.");

		/// <inheritdoc/>
		public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
		{
			await Task.Yield();

			return inner.Read(buffer.Span);
		}
#endif

		/// <inheritdoc/>
		public override void Flush()
		{
		}

		/// <inheritdoc/>
		public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

		/// <inheritdoc/>
		public override void SetLength(long value) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
	}

	/// <summary>The paths of every entry of a file, walked from the root.</summary>
	/// <param name="file">The file.</param>
	/// <returns>The paths, their names separated by <c>/</c>.</returns>
	private static List<string> Paths(CompoundFile file)
	{
		var paths = new List<string>();
		var pending = new Stack<(int Id, string Path)>();
		pending.Push((CompoundFile.RootId, ""));
		while (pending.Count > 0)
		{
			var (id, path) = pending.Pop();
			foreach (var child in file.Children(id))
			{
				var name = path + file.Entry(child).Name;
				paths.Add(name);
				if (file.Entry(child).Type == 1)
				{
					pending.Push((child, name + "/"));
				}
			}
		}

		return paths;
	}
}
