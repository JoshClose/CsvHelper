using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Compound;

/// <summary>Opens compound files with <see cref="CompoundFile"/>, and reads their streams, synchronously or asynchronously.</summary>
internal static class Compounds
{
	/// <summary>The name of the property set every Office file has, <c>\x05SummaryInformation</c>.</summary>
	public static readonly string SummaryInformation = (char)5 + "SummaryInformation";

	/// <summary>The name of the other property set, <c>\x05DocumentSummaryInformation</c>.</summary>
	public static readonly string DocumentSummaryInformation = (char)5 + "DocumentSummaryInformation";

	/// <summary>The name of an encrypted package's storage of data spaces, <c>\x06DataSpaces</c>.</summary>
	public static readonly string DataSpaces = (char)6 + "DataSpaces";

	/// <summary>The name of a transform's primary stream, <c>\x06Primary</c>.</summary>
	public static readonly string Primary = (char)6 + "Primary";

	/// <summary>The name of rights management's protected content, <c>\x09DRMContent</c>.</summary>
	public static readonly string DrmContent = (char)9 + "DRMContent";

	/// <summary>Opens a compound file in bytes, through its <see cref="WorkbookInput"/>.</summary>
	/// <param name="bytes">The file.</param>
	/// <param name="async">Whether to open it asynchronously.</param>
	/// <param name="limits">The limits, or <see langword="null"/> for <see cref="Packages.Limits"/>.</param>
	/// <returns>The file.</returns>
	public static async Task<CompoundFile> OpenAsync(byte[] bytes, bool async, PartLimits? limits = null)
	{
		var input = await Packages.Run(async, a => WorkbookInput.OpenAsync(new MemoryStream(bytes, false), false, limits ?? Packages.Limits, a, CancellationToken.None));
		Assert.True(input.IsCompound);

		return await Packages.Run(async, a => CompoundFile.OpenAsync(input, limits ?? Packages.Limits, a, CancellationToken.None));
	}

	/// <summary>Finds an entry by its path from the root, its storages' names and its own separated by <c>/</c>.</summary>
	/// <param name="file">The file.</param>
	/// <param name="path">The path.</param>
	/// <returns>The entry, or -1.</returns>
	public static int Find(CompoundFile file, string path)
	{
		var id = CompoundFile.RootId;
		foreach (var name in path.Split('/'))
		{
			if (!file.TryFind(id, name, out id))
			{
				return -1;
			}
		}

		return id;
	}

	/// <summary>Reads a stream whole, by its path.</summary>
	/// <param name="file">The file.</param>
	/// <param name="path">The stream's path.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>Its bytes.</returns>
	public static async Task<byte[]> ReadAsync(CompoundFile file, string path, bool async)
	{
		var id = Find(file, path);
		Assert.True(id >= 0, $"No {path}.");
		using var stream = file.OpenStream(id);

		return await ReadAllAsync(stream, async);
	}

	/// <summary>Reads a stream from where it is to its end, in reads of a size.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="size">The bytes each read asks for.</param>
	/// <returns>The bytes read.</returns>
	public static async Task<byte[]> ReadAllAsync(Stream stream, bool async, int size = 81920)
	{
		var output = new MemoryStream();
		var buffer = new byte[size];
		while (true)
		{
			var count = async ? await stream.ReadAsync(buffer, 0, buffer.Length) : stream.Read(buffer, 0, buffer.Length);
			if (count == 0)
			{
				break;
			}

			output.Write(buffer, 0, count);
		}

		return output.ToArray();
	}

	/// <summary>Bytes of a pattern, each byte its offset's low bits mixed with a seed, so that a misplaced read shows.</summary>
	/// <param name="length">The bytes.</param>
	/// <param name="seed">The seed.</param>
	/// <returns>The bytes.</returns>
	public static byte[] Pattern(int length, int seed)
	{
		var bytes = new byte[length];
		for (var i = 0; i < length; i++)
		{
			bytes[i] = (byte)((i * 31) ^ (i >> 8) ^ (seed * 97));
		}

		return bytes;
	}
}
