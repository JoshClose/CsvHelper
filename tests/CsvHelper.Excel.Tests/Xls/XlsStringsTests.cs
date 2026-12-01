using System.Text;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Xls;

/// <summary>
/// The shared strings of an <c>.xls</c> (Phase 10's step 12): <c>legacy.xls</c>'s, whose 32,767-character string crosses
/// four <c>Continue</c>s; strings split at every place, in characters (after a flags byte, Latin-1, UTF-16 and switching),
/// headers, rich text runs and phonetic data; counts that say more or fewer strings than there are; and what is refused, sync
/// and async.
/// </summary>
public class XlsStringsTests
{
	/// <summary>Strings of every shape: empty, Latin-1, UTF-16, a surrogate pair, rich, phonetic, both, long.</summary>
	private static readonly List<SstString> Mixed =
	[
		new(""),
		new("plain"),
		new("caf" + (char)0xE9 + " " + (char)0xFF),
		new("wide " + (char)0x65E5 + (char)0x672C),
		new("pair " + (char)0xD83D + (char)0xDE00 + " end"),
		new("rich text", Runs: 3),
		new("phonetic", Phonetic: 13),
		new("both", Runs: 2, Phonetic: 21),
		new("latin as UTF-16", Utf16: true),
		new(new string('L', 300)),
		new(string.Concat(Enumerable.Repeat("W" + (char)0x0416, 120))),
		new("", Runs: 1, Phonetic: 5),
	];

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsLegacysStringsAsItsTwinHasThem(bool async)
	{
		// Excel's SST of 58 strings and four Continues, its longest string of 32,767 characters across all four, each
		// starting with a flags byte.
		var stream = await XlsBook.WorkbookStreamAsync("excel/legacy.xls");
		var records = XlsBook.Records(stream).ToList();
		var sst = records.FindIndex(r => r.Type == Biff8Type.SharedStrings);
		Assert.Equal(Enumerable.Repeat(Biff8Type.Continue, 4), records.Skip(sst + 1).Take(4).Select(r => r.Type));
		Assert.NotEqual(Biff8Type.Continue, records[sst + 5].Type);

		using var source = await XlsBook.OpenFileAsync("excel/legacy.xls", async, windowSize: 7);
		var strings = await Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None));
		using var archive = await Packages.Run(async, a => PackageArchive.OpenAsync(CorpusFiles.PathOf("excel/basic.xlsx"), Packages.Limits, a, CancellationToken.None));
		var twin = await Packages.Run(async, a => SharedStrings.LoadAsync(archive, "xl/sharedStrings.xml", Packages.Limits, a, CancellationToken.None));

		Assert.Equal(58, strings.Count);
		Assert.Equal(Texts(twin), Texts(strings));
		Assert.Contains(Texts(strings), t => t.Length == 32767);
		Assert.Equal(XlsStrings.TableName, strings.PartName);
		Assert.Equal("it is shared string 58, past the last of the workbook's shared strings (SST), 57", strings.MissingDetail(58));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsStringsSplitAtEveryPlace(bool async)
	{
		// Records of 10 to 120 bytes cut the strings everywhere: in a count, between a count and its flags, in the runs'
		// and phonetic counts, at every character, in the runs and in the phonetic data.
		var expected = Mixed.Select(s => Expected(s.Text)).ToList();
		for (var size = 10; size <= 120; size++)
		{
			var strings = await LoadAsync(XlsBook.SharedStrings(Mixed, size), async, window: size % 3 == 0 ? Biff8Records.MinimumSize : Biff8Records.DefaultSize);
			Assert.Equal(expected, Texts(strings));
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task TakesTheStringsThereAreWhateverTheCountSays(bool async)
	{
		var texts = SstString.Of("one", "two", "three");

		// Fewer than it says: the cells past them fail; more: all are kept; a count of 2^31 - 1 only sizes the first room.
		Assert.Equal(["one", "two", "three"], Texts(await LoadAsync(XlsBook.SharedStrings(texts, unique: 10), async)));
		Assert.Equal(["one", "two", "three"], Texts(await LoadAsync(XlsBook.SharedStrings(texts, unique: 1), async)));
		Assert.Equal(["one", "two", "three"], Texts(await LoadAsync(XlsBook.SharedStrings(texts, unique: int.MaxValue), async)));
		Assert.Empty(Texts(await LoadAsync(XlsBook.SharedStrings([]), async)));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsLoneSurrogatesAsReplacementCharacters(bool async)
	{
		// A lone high surrogate at a string's end, before a Continue's Latin-1 half, and a lone low one, each U+FFFD.
		var lone = new SstString("a" + (char)0xD800);
		var low = new SstString((char)0xDC00 + "b");
		var strings = await LoadAsync(XlsBook.SharedStrings([lone, low]), async);

		Assert.Equal(["a" + (char)0xFFFD, (char)0xFFFD + "b"], Texts(strings));

		// A pair split by a Continue whose half is Latin-1: two lone halves.
		var split = Concat(
			XlsBook.Record(Biff8Type.SharedStrings, Concat(Int32(1), Int32(1), UInt16(3), [1], UInt16('x'), UInt16(0xD83D))),
			XlsBook.Record(Biff8Type.Continue, [0, (byte)'y']));
		Assert.Equal(["x" + (char)0xFFFD + "y"], Texts(await LoadAsync(split, async)));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesStringsTheRecordsCutShort(bool async)
	{
		var whole = XlsBook.SharedStrings(SstString.Of("first", "second"));

		// The second string's characters cut by the next record, ExtSST, at its offset (the load's stream starts 10 bytes before them).
		var cut = Concat(whole.AsSpan(0, whole.Length - 3).ToArray(), XlsBook.Record(XlsBook.ExtSst, 8, 0));
		cut[2] = (byte)(cut[2] - 3);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => LoadAsync(cut, async));
		Assert.Equal(
			$"The records of the Workbook stream can't be read at byte {10 + cut.Length - 6}: the shared strings (SST) end inside their string 1: its characters are cut short by the record after them.",
			e.Message);

		// A UTF-16 character cut between two records.
		var odd = Concat(XlsBook.Record(Biff8Type.SharedStrings, Concat(Int32(1), Int32(1), UInt16(2), [1], [0x41])), XlsBook.Record(Biff8Type.Continue, [1, 0, 0x42, 0]));
		e = await Assert.ThrowsAsync<InvalidDataException>(() => LoadAsync(odd, async));
		Assert.EndsWith("the shared strings' string 0 has a character split between two records.", e.Message);

		// Phonetic data whose count is negative, and phonetic data past the records.
		var negative = XlsBook.Record(Biff8Type.SharedStrings, Concat(Int32(1), Int32(1), UInt16(1), [0x04], Int32(-5), [0x41]));
		e = await Assert.ThrowsAsync<InvalidDataException>(() => LoadAsync(negative, async));
		Assert.EndsWith("the shared strings' string 0 has a negative count of phonetic bytes (cbExtRst), -5.", e.Message);
		var past = XlsBook.Record(Biff8Type.SharedStrings, Concat(Int32(1), Int32(1), UInt16(1), [0x0C], UInt16(5), Int32(int.MaxValue), [0x41], new byte[100]));
		e = await Assert.ThrowsAsync<InvalidDataException>(() => LoadAsync(past, async));
		Assert.Equal(
			$"The records of the Workbook stream can't be read at byte {10 + past.Length}: the shared strings (SST) end inside their string 0: its phonetic data are cut short by the stream's end.",
			e.Message);

		// The SST itself cut short.
		e = await Assert.ThrowsAsync<InvalidDataException>(() => LoadAsync(XlsBook.Record(Biff8Type.SharedStrings, 1, 0, 0, 0), async));
		Assert.EndsWith("the SST's count of strings (cstUnique) needs 4 bytes, and the record has 0 left.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StopsAtMaxPartSize(bool async)
	{
		// The records' bytes, and the table's text, which Latin-1 past ASCII doubles as UTF-8.
		var many = XlsBook.SharedStrings([.. Enumerable.Range(0, 200).Select(i => new SstString(new string('x', 50)))], maxBody: 1000);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => LoadAsync(many, async, maxPartSize: 5000));
		Assert.Contains("the shared strings (SST) and their Continue records take more than ExcelReaderOptions.MaxPartSize (5000 bytes)", e.Message);

		var doubled = XlsBook.SharedStrings([new SstString(new string((char)0xE9, 3000))]);
		Assert.True(doubled.Length < 4000);
		e = await Assert.ThrowsAsync<InvalidDataException>(() => LoadAsync(doubled, async, maxPartSize: 5000));
		Assert.Contains("ExcelReaderOptions.MaxPartSize", e.Message);
		Assert.Equal(new string((char)0xE9, 3000), Texts(await LoadAsync(doubled, async, maxPartSize: 6100)).Single());
	}

	/// <summary>The text a reader gives for a string: a lone surrogate as U+FFFD.</summary>
	/// <param name="text">The string.</param>
	/// <returns>The text.</returns>
	internal static string Expected(string text) => Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));

	/// <summary>A table's strings.</summary>
	/// <param name="strings">The table.</param>
	/// <returns>Its strings, in order.</returns>
	internal static List<string> Texts(SharedStrings strings) =>
		[.. Enumerable.Range(0, strings.Count).Select(i => strings.TryGet(i, out var text) ? Encoding.UTF8.GetString(text.ToArray()) : throw new InvalidOperationException())];

	/// <summary>Reads shared strings' records from the start of a stream, as the source reads them from the SST's offset.</summary>
	/// <param name="records">The SST and its Continues, perhaps with records after them.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="window">The size the window starts at.</param>
	/// <param name="maxPartSize">The limit of a held part.</param>
	/// <returns>The table.</returns>
	private static async Task<SharedStrings> LoadAsync(byte[] records, bool async, int window = Biff8Records.DefaultSize, long maxPartSize = 1 << 20)
	{
		var stream = Concat(new byte[10], records);
		var limits = new PartLimits(maxPartSize, 1L << 40);
		using var reader = new Biff8Records(new SeekableTrickle(stream, 9), maxPartSize, window);

		return await Packages.Run(async, a => XlsStrings.LoadAsync(reader, 10, records.Length, limits, a, CancellationToken.None));
	}
}
