using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Xlsb;

/// <summary>
/// The styles part of an <c>.xlsb</c> (Phase 10's step 10): Excel's files against their <c>.xlsx</c> twins' styles, and
/// synthetic parts for the codes that override built-in ids, the style formats that aren't the cells', and damage.
/// </summary>
public class XlsbStylesTests
{
	[Theory]
	[MemberData(nameof(XlsbWorkbookTests.Twins), MemberType = typeof(XlsbWorkbookTests))]
	public async Task ReadsWhatItsXlsxTwinHas(string file, string twin)
	{
		foreach (var async in new[] { false, true })
		{
			using var source = await XlsbPackage.OpenFileAsync(file, async);
			var styles = await Packages.Run(async, a => source.LoadStylesAsync(Packages.Limits, a, CancellationToken.None));
			using var archive = await Packages.Run(async, a => PackageArchive.OpenAsync(CorpusFiles.PathOf(twin), Packages.Limits, a, CancellationToken.None));
			var part = await Packages.Run(async, a => WorkbookPart.LoadAsync(archive, Packages.Limits, a, CancellationToken.None));
			var expected = await Packages.Run(async, a => StyleTable.LoadAsync(archive, part.StylesPart, Packages.Limits, a, CancellationToken.None));

			// The number formats the cell formats use, in order, each as its code with its kind: Excel merges cell formats that are
			// alike when it loads an .xlsx (typed's 36 are 35), so the formats are compared, not each index.
			Assert.Equal(Formats(expected).Distinct(), Formats(styles).Distinct());
			Assert.Equal(expected.NumberFormatCount, styles.NumberFormatCount);
			Assert.True(styles.Count <= expected.Count);
			if (styles.Count == expected.Count)
			{
				Assert.Equal(Formats(expected), Formats(styles));
				Assert.Equal(Enumerable.Range(0, expected.Count).Select(expected.NumberFormatIndex), Enumerable.Range(0, styles.Count).Select(styles.NumberFormatIndex));
			}
		}
	}

	[Fact]
	public async Task ReadsBinaryXlsbsFormats()
	{
		using var source = await XlsbPackage.OpenFileAsync("excel/binary.xlsb", false);
		var styles = await Packages.Run(false, a => source.LoadStylesAsync(Packages.Limits, a, CancellationToken.None));

		Assert.Equal([0, 0, 0, 14, 164, 21, 165, 166], Enumerable.Range(0, styles.Count).Select(styles.NumberFormatId));
		Assert.Equal(@"yyyy\-mm\-dd\ hh:mm:ss", styles.FormatCode(164));
		Assert.Equal(@"dd\ mmm\ yyyy", styles.FormatCode(165));
		Assert.Equal(@"yyyy\-mm\-dd", styles.FormatCode(166));
		Assert.Equal(
			[SheetCellKind.Number, SheetCellKind.Number, SheetCellKind.Number, SheetCellKind.DateNumber, SheetCellKind.DateNumber, SheetCellKind.DateNumber, SheetCellKind.DateNumber, SheetCellKind.DateNumber],
			Enumerable.Range(0, styles.Count).Select(styles.NumberKind));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LetsACodeOverrideItsBuiltInId(bool async)
	{
		// Id 14 is a date built in; given 0.00, it is a number. Of two codes with one id, the first; the second id 165's is kept.
		var styles = await LoadAsync(XlsbPackage.Styles([(14, "0.00"), (165, "yyyy"), (165, "0"), (166, "[h]:mm")], 14, 165, 166, 15), async);

		Assert.Equal([SheetCellKind.Number, SheetCellKind.DateNumber, SheetCellKind.Duration, SheetCellKind.DateNumber], Enumerable.Range(0, styles.Count).Select(styles.NumberKind));
		Assert.Equal("0.00", styles.FormatCode(14));
		Assert.Equal("yyyy", styles.FormatCode(165));
		Assert.Null(styles.FormatCode(15));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsOnlyTheCellsFormats(bool async)
	{
		// A style format (before BrtBeginCellXFs), a format after the cells' end, and one in an alternate-content block: none is a cell's.
		var part = new BiffBuilder()
			.Record(Biff12Type.BeginStyleSheet)
			.Record(Biff12Type.CellFormat, BiffBuilder.CellFormat(14))
			.Record(Biff12Type.BeginCellFormats, BiffBuilder.Int32(2))
			.Record(Biff12Type.CellFormat, BiffBuilder.CellFormat(0))
			.Record(Biff12Type.AlternateBegin).Record(Biff12Type.CellFormat, BiffBuilder.CellFormat(22)).Record(Biff12Type.NumberFormat, BiffBuilder.NumberFormat(0, "@")).Record(Biff12Type.AlternateEnd)
			.Record(Biff12Type.CellFormat, BiffBuilder.CellFormat(14))
			.Record(Biff12Type.EndCellFormats)
			.Record(Biff12Type.CellFormat, BiffBuilder.CellFormat(22))
			.Record(Brt.EndStyleSheet)
			.ToArray();
		var styles = await LoadAsync(part, async);

		Assert.Equal([0, 14], Enumerable.Range(0, styles.Count).Select(styles.NumberFormatId));
		Assert.Null(styles.FormatCode(0));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task HasOnlyGeneralWithoutAStylesPart(bool async)
	{
		using var none = await XlsbPackage.OpenAsync(XlsbPackage.Create(XlsbWorkbookTests.Workbook([XlsbWorkbookTests.Sheet("Data")]), null, null, "worksheet"), async);
		Assert.Same(StyleTable.Empty, await Packages.Run(async, a => none.LoadStylesAsync(Packages.Limits, a, CancellationToken.None)));

		var package = XlsbPackage.Create(XlsbWorkbookTests.Workbook([XlsbWorkbookTests.Sheet("Data")]), XlsbPackage.Styles([], 0), null, "worksheet").Remove("xl/styles.bin");
		using var missing = await XlsbPackage.OpenAsync(package, async);
		Assert.Same(StyleTable.Empty, await Packages.Run(async, a => missing.LoadStylesAsync(Packages.Limits, a, CancellationToken.None)));

		// A part of no cell formats: General only.
		var empty = await LoadAsync(XlsbPackage.Styles([]), async);
		Assert.Equal(0, empty.Count);
		Assert.Equal(SheetCellKind.Number, empty.NumberKind(5));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesAStylesPartThatIsntOne(bool async)
	{
		var cases = new (byte[] Part, string Message)[]
		{
			(new BiffBuilder().Record(Biff12Type.BeginCellFormats, BiffBuilder.Int32(0)).ToArray(), "at byte 0: the part's first record is of type 617, not BrtBeginStyleSheet (278)"),
			([], "at byte 0: the part has no BrtBeginStyleSheet (278), which starts a styles part's records"),
			(new BiffBuilder().Record(Biff12Type.BeginStyleSheet).Record(Biff12Type.NumberFormat, BiffBuilder.Concat(BiffBuilder.UInt16(164), BiffBuilder.Int32(5))).ToArray(),
				"at byte 3: a BrtFmt's code (stFmtCode) needs 10 bytes, and the record has 0 left"),
			(new BiffBuilder().Record(Biff12Type.BeginStyleSheet).Record(Biff12Type.BeginCellFormats, BiffBuilder.Int32(1)).Record(Biff12Type.CellFormat, 0, 0, 1).ToArray(),
				"at byte 10: a BrtXF's number format (iFmt) needs 2 bytes, and the record has 1 left"),
			(new BiffBuilder().Record(Biff12Type.BeginStyleSheet).Record(Biff12Type.CellFormat, new byte[17]).ToArray(),
				"at byte 3: its record of type 47 has 17 bytes, more than the 16 that type can have"),
		};
		foreach (var (part, message) in cases)
		{
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => LoadAsync(part, async));
			Assert.Equal($"The records of xl/styles.bin can't be read {message}.", e.Message);
		}
	}

	/// <summary>
	/// Each cell format's number format as its code, with its kind: the code the part gives, wherever either twin gives one
	/// (an <c>.xlsb</c>'s <c>BrtFmt</c> overrides a built-in id, as Excel writes them for ids 5-8 and 41-44), else the built-in
	/// id's en-US code (an <c>.xlsx</c> can give General's id 0 the code "General" where its <c>.xlsb</c> gives none), else
	/// the id.
	/// </summary>
	/// <param name="styles">The styles.</param>
	/// <returns>The formats, in the cell formats' order.</returns>
	private static List<(string Format, SheetCellKind Kind)> Formats(StyleTable styles) =>
		[.. Enumerable.Range(0, styles.Count).Select(s => (Code(styles, styles.NumberFormatId(s)), styles.NumberKind(s)))];

	/// <summary>A number format's code: the part's, or a built-in id's en-US code, or the id.</summary>
	/// <param name="styles">The styles.</param>
	/// <param name="id">The number format's id.</param>
	/// <returns>The code.</returns>
	private static string Code(StyleTable styles, int id) => styles.FormatCode(id) ?? (id < BuiltInFormats.FirstCustom ? BuiltInFormats.English(id) : "#" + id);

	/// <summary>Loads a styles part, in a package of one worksheet.</summary>
	/// <param name="styles">The part's records.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>The styles.</returns>
	private static async Task<StyleTable> LoadAsync(byte[] styles, bool async)
	{
		using var source = await XlsbPackage.OpenAsync(XlsbPackage.Create(XlsbWorkbookTests.Workbook([XlsbWorkbookTests.Sheet("Data")]), styles, null, "worksheet"), async);

		return await Packages.Run(async, a => source.LoadStylesAsync(Packages.Limits, a, CancellationToken.None));
	}
}
