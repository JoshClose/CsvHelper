using System.Text;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Xlsb;

/// <summary>
/// The shared strings part of an <c>.xlsb</c> (Phase 10's step 10), built through <see cref="SharedStrings.Builder"/>:
/// Excel's files against their <c>.xlsx</c> twins' strings, the text as stored (UTF-16 to UTF-8, lone surrogates, no
/// escapes), runs and phonetic data skipped, the text's limit (<c>MaxPartSize</c>), and damage.
/// </summary>
public class XlsbStringsTests
{
	[Theory]
	[MemberData(nameof(XlsbWorkbookTests.Twins), MemberType = typeof(XlsbWorkbookTests))]
	public async Task ReadsWhatItsXlsxTwinHas(string file, string twin)
	{
		foreach (var async in new[] { false, true })
		{
			using var source = await XlsbPackage.OpenFileAsync(file, async);
			var strings = await Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None));
			using var archive = await Packages.Run(async, a => PackageArchive.OpenAsync(CorpusFiles.PathOf(twin), Packages.Limits, a, CancellationToken.None));
			var part = await Packages.Run(async, a => WorkbookPart.LoadAsync(archive, Packages.Limits, a, CancellationToken.None));
			var expected = await Packages.Run(async, a => SharedStrings.LoadAsync(archive, part.SharedStringsPart, Packages.Limits, a, CancellationToken.None));

			// The .xlsx's escapes decoded, its spaces kept: the same text, string for string.
			Assert.Equal(Packages.Strings(expected), Packages.Strings(strings));
			Assert.Equal(expected.PartName is null ? null : "xl/sharedStrings.bin", strings.PartName);
		}
	}

	[Fact]
	public async Task ReadsBinaryXlsbsStrings()
	{
		using var source = await XlsbPackage.OpenFileAsync("excel/binary.xlsb", false);
		var strings = Packages.Strings(await Packages.Run(false, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None)));

		// 58 strings, among them literal text that looks like an escape, a control character, spaces kept, a rich text's
		// text, an emoji and the longest a cell holds.
		Assert.Equal(58, strings.Count);
		Assert.Contains("_x0041_", strings);
		Assert.Contains("a" + (char)1 + "b", strings);
		Assert.Contains("  leading and trailing  ", strings);
		Assert.Contains("bold and plain", strings);
		Assert.Contains(char.ConvertFromUtf32(0x1F600) + char.ConvertFromUtf32(0x1F44D) + char.ConvertFromUtf32(0x1F3FD), strings);
		Assert.Contains(strings, s => s.Length == 32767);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsTheTextAsStored(bool async)
	{
		var strings = await LoadAsync(XlsbPackage.Strings("plain", "", "_x0041_", " spaced ", "line\nbreak", "caf" + (char)0xE9, new string((char)0x65E5, 3), char.ConvertFromUtf32(0x1F600), ""), async);

		Assert.Equal(["plain", "", "_x0041_", " spaced ", "line\nbreak", "caf" + (char)0xE9, new string((char)0x65E5, 3), char.ConvertFromUtf32(0x1F600), ""], Packages.Strings(strings));
		Assert.Equal("xl/sharedStrings.bin", strings.PartName);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task MakesLoneSurrogatesTheReplacementCharacter(bool async)
	{
		var part = new BiffBuilder()
			.Record(Biff12Type.BeginStrings, BiffBuilder.BeginStrings(5, 5))
			.Record(Biff12Type.SharedString, BiffBuilder.StringItemUnits(0xD800))
			.Record(Biff12Type.SharedString, BiffBuilder.StringItemUnits(0x41, 0xDC00, 0x42))
			.Record(Biff12Type.SharedString, BiffBuilder.StringItemUnits(0xD83D, 0xDE00))
			.Record(Biff12Type.SharedString, BiffBuilder.StringItemUnits(0x41, 0xD83D))
			.Record(Biff12Type.SharedString, BiffBuilder.StringItemUnits(0xDE00, 0xD83D))
			.ToArray();
		var strings = await LoadAsync(part, async);

		Assert.Equal(["EFBFBD", "41EFBFBD42", "F09F9880", "41EFBFBD", "EFBFBDEFBFBD"], Enumerable.Range(0, strings.Count).Select(i => Hex(strings, i)));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task SkipsRichTextRunsAndPhoneticData(bool async)
	{
		var part = new BiffBuilder()
			.Record(Biff12Type.BeginStrings, BiffBuilder.BeginStrings(3, 3))
			.Record(Biff12Type.SharedString, BiffBuilder.StringItem("bold and plain", runs: 2))
			.Record(Biff12Type.SharedString, BiffBuilder.StringItem(new string((char)0x6771, 2), phonetic: new string((char)0x30C8, 3)))
			.Record(Biff12Type.SharedString, BiffBuilder.StringItem("both", runs: 0x7FFF, phonetic: "x"))
			.ToArray();

		Assert.Equal(["bold and plain", new string((char)0x6771, 2), "both"], Packages.Strings(await LoadAsync(part, async)));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task TakesTheCountsAsHintsOnly(bool async)
	{
		// More strings than BrtBeginSst says, and fewer; and a part ending without BrtEndSst.
		foreach (var unique in new[] { 0, 1, 1000, int.MaxValue, -1 })
		{
			var part = new BiffBuilder().Record(Biff12Type.BeginStrings, BiffBuilder.BeginStrings(unique, unique));
			foreach (var text in new[] { "a", "b", "c" })
			{
				part.Record(Biff12Type.SharedString, BiffBuilder.StringItem(text));
			}

			Assert.Equal(["a", "b", "c"], Packages.Strings(await LoadAsync(part.ToArray(), async)));
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task HasNoStringsWithoutAPart(bool async)
	{
		using var none = await XlsbPackage.OpenAsync(XlsbPackage.Create(XlsbWorkbookTests.Workbook([XlsbWorkbookTests.Sheet("Data")]), null, null, "worksheet"), async);
		Assert.Same(SharedStrings.Empty, await Packages.Run(async, a => none.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None)));

		var package = XlsbPackage.Create(XlsbWorkbookTests.Workbook([XlsbWorkbookTests.Sheet("Data")]), null, XlsbPackage.Strings("a"), "worksheet").Remove("xl/sharedStrings.bin");
		using var missing = await XlsbPackage.OpenAsync(package, async);
		Assert.Same(SharedStrings.Empty, await Packages.Run(async, a => missing.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None)));

		// BrtBeginSst alone: a table of none.
		var empty = await LoadAsync(new BiffBuilder().Record(Biff12Type.BeginStrings, BiffBuilder.BeginStrings(0, 0)).ToArray(), async);
		Assert.Equal(0, empty.Count);
		Assert.Equal("xl/sharedStrings.bin", empty.PartName);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task KeepsTheTextWithinMaxPartSize(bool async)
	{
		// Five strings of 200 characters of 3 UTF-8 bytes each (2 in the part), then one of 102 bytes, a character of 3 and 99
		// of 1, that a guess of 3 bytes a character would take past the limit: 3,102 bytes of text in a part of about 2,200.
		var strings = Enumerable.Repeat(new string((char)0x65E5, 200), 5).Append((char)0x65E5 + new string('a', 99)).ToArray();
		var part = XlsbPackage.Strings(strings);
		Assert.True(part.Length < 3000);

		Assert.Equal(strings, Packages.Strings(await LoadAsync(part, async, 3102)));
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => LoadAsync(part, async, 3101));
		Assert.Equal(
			$"The records of xl/sharedStrings.bin can't be read at byte {part.Length - 3 - 208}: its strings come to more than ExcelReaderOptions.MaxPartSize (3101 bytes) as UTF-8.",
			e.Message);

		// Past it in the fifth string.
		e = await Assert.ThrowsAsync<InvalidDataException>(() => LoadAsync(part, async, 2999));
		Assert.StartsWith("The records of xl/sharedStrings.bin can't be read at byte ", e.Message);
		Assert.EndsWith(": its strings come to more than ExcelReaderOptions.MaxPartSize (2999 bytes) as UTF-8.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAStringsPartThatIsntOne(bool async)
	{
		var begin = new BiffBuilder().Record(Biff12Type.BeginStrings, BiffBuilder.BeginStrings(1, 1)).ToArray();
		var cases = new (byte[] Part, string Message)[]
		{
			(new BiffBuilder().Record(Biff12Type.SharedString, BiffBuilder.StringItem("a")).ToArray(), "at byte 0: the part's first record is of type 19, not BrtBeginSst (159)"),
			([], "at byte 0: the part has no BrtBeginSst (159), which starts a shared strings part's records"),
			(new BiffBuilder().Record(Biff12Type.BeginStrings, 1, 0, 0, 0).ToArray(), "at byte 0: a BrtBeginSst's count of strings (cstUnique) needs 4 bytes, and the record has 0 left"),
			(BiffBuilder.Concat(begin, new BiffBuilder().Record(Biff12Type.SharedString, BiffBuilder.Concat([0], BiffBuilder.Int32(32768), new byte[65536])).ToArray()),
				"at byte 11: a BrtSSTItem's text has 32768 characters, more than the 32767 it can have"),
			(BiffBuilder.Concat(begin, new BiffBuilder().Record(Biff12Type.SharedString, BiffBuilder.Concat([0], BiffBuilder.Int32(5), [0x41, 0])).ToArray()),
				"at byte 11: a BrtSSTItem's text needs 10 bytes, and the record has 2 left"),
			(BiffBuilder.Concat(begin, new BiffBuilder().Record(Biff12Type.SharedString, BiffBuilder.Concat([1], BiffBuilder.WideString("a"), BiffBuilder.Int32(0x8000))).ToArray()),
				"at byte 11: a BrtSSTItem's count of rich text runs (dwSizeStrRun), 32768, is more than the 32767 a string can have"),
			(BiffBuilder.Concat(begin, new BiffBuilder().Record(Biff12Type.SharedString, BiffBuilder.Concat([1], BiffBuilder.WideString("a"), BiffBuilder.Int32(3), new byte[8])).ToArray()),
				"at byte 11: a BrtSSTItem's rich text runs (rgsStrRun) needs 12 bytes, and the record has 8 left"),
			(BiffBuilder.Concat(begin, new BiffBuilder().Record(Biff12Type.SharedString).ToArray()), "at byte 11: a BrtSSTItem's flags needs 1 bytes, and the record has 0 left"),
		};
		foreach (var (part, message) in cases)
		{
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => LoadAsync(part, async));
			Assert.Equal($"The records of xl/sharedStrings.bin can't be read {message}.", e.Message);
		}

		// The longest a string can be.
		var longest = await LoadAsync(BiffBuilder.Concat(begin, new BiffBuilder().Record(Biff12Type.SharedString, BiffBuilder.StringItem(new string('x', 32767))).ToArray()), async);
		Assert.Equal(32767, Packages.Strings(longest)[0].Length);
	}

	/// <summary>Loads a shared strings part, in a package of one worksheet.</summary>
	/// <param name="strings">The part's records.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="maxPartSize">The load's <c>MaxPartSize</c>; 256 MiB by default.</param>
	/// <returns>The strings.</returns>
	internal static async Task<SharedStrings> LoadAsync(byte[] strings, bool async, long maxPartSize = 256L << 20)
	{
		using var source = await XlsbPackage.OpenAsync(XlsbPackage.Create(XlsbWorkbookTests.Workbook([XlsbWorkbookTests.Sheet("Data")]), null, strings, "worksheet"), async);
		var limits = new PartLimits(maxPartSize, Packages.Limits.MaxUncompressedSize);

		return await Packages.Run(async, a => source.LoadSharedStringsAsync(limits, a, CancellationToken.None));
	}

	/// <summary>A string's UTF-8 in hex.</summary>
	/// <param name="table">The strings.</param>
	/// <param name="index">The string's index.</param>
	/// <returns>The hex.</returns>
	private static string Hex(SharedStrings table, int index)
	{
		Assert.True(table.TryGet(index, out var text));

		return BitConverter.ToString(text.ToArray()).Replace("-", "");
	}
}
