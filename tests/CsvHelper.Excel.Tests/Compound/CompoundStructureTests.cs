using System.Globalization;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using CsvHelper.Excel.Tests.Corpus;

namespace CsvHelper.Excel.Tests.Compound;

/// <summary>
/// Every compound file of the corpus as <see cref="CompoundFile"/> reads it, against olefile 0.47's listing of it
/// (<c>Files/compound.json</c>, made by the corpus tool's <c>compound</c> at <c>DEFECT_INCORRECT</c>, which noted no issue
/// in any): the header's major version and sector size, the root's class id, and every storage and stream by path, in
/// olefile's order, each stream's size and SHA-256, sync and async. This is the structure oracle of Phase 10's design
/// (its gate's "<c>CompoundFile</c> lists what olefile lists"; step 17a, recommendation 37 of the plan of steps 14 to 21).
/// </summary>
public class CompoundStructureTests
{
	/// <summary>The offset of a directory entry's class id, 16 bytes ([MS-CFB] 2.6.1).</summary>
	private const int ClsidOffset = 0x50;

	/// <summary>olefile's listings, by file relative to the corpus folder, read once.</summary>
	private static readonly Lazy<Dictionary<string, XElement>> Listings = new(Load);

	/// <summary>
	/// A compound file's held directory, read by reflection for an entry's class id: no reader needs the class id, so
	/// <see cref="DirectoryEntry"/> has no accessor for it.
	/// </summary>
	/// <remarks>
	/// The test moves to an internal <c>DirectoryEntry.Clsid</c> when a later step changes <see cref="DirectoryEntry"/> in
	/// <c>src/</c> (17b or 18, review R4 of step 17a), rather than adding library code for a test alone.
	/// </remarks>
	private static readonly FieldInfo HeldDirectory = typeof(CompoundFile).GetField("directory", BindingFlags.NonPublic | BindingFlags.Instance)!;

	/// <summary>Each compound file olefile listed, as theory data.</summary>
	public static TheoryData<string> Files => new(Listings.Value.Keys.OrderBy(f => f, StringComparer.Ordinal));

	[Fact]
	public void TakesOlefilesListingOfEveryCompoundFile()
	{
		// Every file of the corpus that begins with a compound file's signature, as this test reads the listing: 108 since
		// session K2 (93 since session K1). CorpusConsistencyTests checks the record's hashes.
		using var reader = JsonReaderWriterFactory.CreateJsonReader(File.ReadAllBytes(CorpusFiles.PathOf("compound.json")), XmlDictionaryReaderQuotas.Max);
		Assert.Equal("0.47", XElement.Load(reader).Element("olefile")!.Value);
		Assert.Equal(CorpusFiles.Files.Where(IsCompoundFile), Listings.Value.Keys.OrderBy(f => f, StringComparer.Ordinal));
		Assert.Equal(108, Listings.Value.Count);
		Assert.NotNull(HeldDirectory);

		// The fields compound.py writes, each compared by ListsWhatOlefileLists: one it adds later fails here until the test
		// compares it too.
		Assert.All(Listings.Value.Values, l => Assert.Equal(new[] { "file", "sha256", "version", "sectorSize", "clsid", "entries", "issues" }, l.Elements().Select(e => e.Name.LocalName)));
		Assert.All(
			Listings.Value.Values.SelectMany(l => l.Element("entries")!.Elements()),
			e => Assert.Equal(e.Element("type")!.Value == "stream" ? new[] { "path", "type", "size", "sha256" } : new[] { "path", "type" }, e.Elements().Select(n => n.Name.LocalName)));
	}

	[Theory]
	[MemberData(nameof(Files))]
	public async Task ListsWhatOlefileLists(string file)
	{
		var listing = Listings.Value[file];
		var bytes = File.ReadAllBytes(CorpusFiles.PathOf(file));
		Assert.Equal(listing.Element("sha256")!.Value, Sha256(bytes));
		Assert.Empty(listing.Element("issues")!.Elements());
		var expected = listing.Element("entries")!.Elements()
			.Select(e => Describe(e.Element("path")!.Value, e.Element("type")!.Value, e.Element("size")?.Value, e.Element("sha256")?.Value))
			.ToList();
		Assert.NotEmpty(expected);

		foreach (var async in new[] { false, true })
		{
			using var compound = await Compounds.OpenAsync(bytes, async);
			Assert.Equal(listing.Element("version")!.Value, compound.MajorVersion.ToString(CultureInfo.InvariantCulture));
			Assert.Equal(listing.Element("sectorSize")!.Value, compound.SectorSize.ToString(CultureInfo.InvariantCulture));
			Assert.Equal(listing.Element("clsid")!.Value, Clsid(compound, CompoundFile.RootId));
			var ours = new List<string>();
			await ListAsync(compound, CompoundFile.RootId, "", ours, async);
			Assert.Equal(expected, ours);
		}
	}

	/// <summary>
	/// Lists a storage's entries as olefile does: depth first, each storage's entries sorted by name (olefile sorts them by
	/// Python's string order, the code points'), a storage before its own entries. Each entry is also found by its path, as
	/// the readers find streams, and each stream is read whole.
	/// </summary>
	/// <remarks>
	/// <see cref="StringComparer.Ordinal"/> orders UTF-16 units, which differ from code points' order only between a name
	/// with a character of U+E000 to U+FFFF and one with a character past U+FFFF; no corpus name has a character from
	/// U+D800 on.
	/// </remarks>
	/// <param name="compound">The compound file.</param>
	/// <param name="storage">The storage's entry.</param>
	/// <param name="prefix">The storage's path and a <c>/</c>, or nothing for the root.</param>
	/// <param name="entries">Where each entry's description goes, as <see cref="Describe"/> writes it.</param>
	/// <param name="async">Whether to read the streams asynchronously.</param>
	/// <returns>A task that completes when the storage is listed.</returns>
	private static async Task ListAsync(CompoundFile compound, int storage, string prefix, List<string> entries, bool async)
	{
		foreach (var id in compound.Children(storage).OrderBy(i => compound.Entry(i).Name, StringComparer.Ordinal))
		{
			var entry = compound.Entry(id);
			var path = prefix + entry.Name;
			Assert.True(Compounds.Find(compound, path) == id, $"{CompoundFile.Show(path)} is found as entry {Compounds.Find(compound, path)}, listed as {id}.");
			if (entry.Type == DirectoryEntry.Storage)
			{
				entries.Add(Describe(path, "storage", null, null));
				await ListAsync(compound, id, path + "/", entries, async);

				continue;
			}

			Assert.Equal(DirectoryEntry.Stream, entry.Type);
			var size = compound.SizeOf(id);
			using var stream = compound.OpenStream(id);
			Assert.Equal(size, stream.Length);
			var data = await Compounds.ReadAllAsync(stream, async);
			Assert.Equal(size, data.Length);
			entries.Add(Describe(path, "stream", size.ToString(CultureInfo.InvariantCulture), Sha256(data)));
		}
	}

	/// <summary>An entry, as the test compares olefile's and <see cref="CompoundFile"/>'s: its path, type, and a stream's size and SHA-256.</summary>
	/// <param name="path">The entry's path, its storages' names and its own separated by <c>/</c>.</param>
	/// <param name="type">Its type: <c>storage</c> or <c>stream</c>.</param>
	/// <param name="size">A stream's size, or <see langword="null"/>.</param>
	/// <param name="sha256">A stream's SHA-256 in lowercase hexadecimal, or <see langword="null"/>.</param>
	/// <returns>The description, such as <c>\x05SummaryInformation stream 4096 c778...</c>.</returns>
	private static string Describe(string path, string type, string? size, string? sha256) => $"{CompoundFile.Show(path)} {type} {size} {sha256}".TrimEnd();

	/// <summary>An entry's class id as olefile gives it: a GUID's text in capitals, or nothing when its 16 bytes are zeros.</summary>
	/// <param name="compound">The compound file.</param>
	/// <param name="id">The entry.</param>
	/// <returns>The class id's text, such as <c>00020820-0000-0000-C000-000000000046</c>.</returns>
	private static string Clsid(CompoundFile compound, int id)
	{
		var directory = (byte[])HeldDirectory.GetValue(compound)!;
		var bytes = new byte[16];
		Array.Copy(directory, (id * DirectoryEntry.Size) + ClsidOffset, bytes, 0, bytes.Length);

		return bytes.All(b => b == 0) ? "" : new Guid(bytes).ToString("D").ToUpperInvariant();
	}

	/// <summary>The SHA-256 of bytes, in lowercase hexadecimal, as <c>compound.json</c> writes it.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The hash's text.</returns>
	private static string Sha256(byte[] bytes)
	{
		using var sha = SHA256.Create();

		return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
	}

	/// <summary>Whether a corpus file begins with a compound file's signature, <c>D0 CF 11 E0 A1 B1 1A E1</c>.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>Whether it does.</returns>
	private static bool IsCompoundFile(string file)
	{
		using var stream = File.OpenRead(CorpusFiles.PathOf(file));
		var start = new byte[8];
		var read = 0;
		while (read < start.Length && stream.Read(start, read, start.Length - read) is var count and > 0)
		{
			read += count;
		}

		return read == start.Length && BitConverter.ToUInt64(start, 0) == 0xE11AB1A1E011CFD0;
	}

	/// <summary>Reads olefile's listings from <c>compound.json</c>, read as XML (<see cref="JsonReaderWriterFactory"/>), which every target has.</summary>
	/// <returns>Each file's listing, by file.</returns>
	private static Dictionary<string, XElement> Load()
	{
		using var reader = JsonReaderWriterFactory.CreateJsonReader(File.ReadAllBytes(CorpusFiles.PathOf("compound.json")), XmlDictionaryReaderQuotas.Max);

		return XElement.Load(reader).Element("files")!.Elements("item").ToDictionary(f => f.Element("file")!.Value, StringComparer.Ordinal);
	}
}
