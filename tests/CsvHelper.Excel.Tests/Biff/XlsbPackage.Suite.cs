using System.Text;
using Spec = CsvHelper.Excel.Tests.Sheet.Assembler.Spec;

namespace CsvHelper.Excel.Tests.Biff;

// The suite's half of XlsbPackage (see XlsbPackage.cs): packages of the parts' records as TestPackages, and the sources
// opened from them with xUnit's checks, which the benchmarks don't link.
internal static partial class XlsbPackage
{
	/// <summary>The relationship types of the sheets' kinds Excel writes in an <c>.xlsb</c>.</summary>
	private static readonly Dictionary<string, (string Type, string Folder)> Kinds = new()
	{
		["worksheet"] = (TestPackage.RelationshipType("worksheet"), "worksheets"),
		["chartsheet"] = (TestPackage.RelationshipType("chartsheet"), "chartsheets"),
		["dialogsheet"] = (TestPackage.RelationshipType("dialogsheet"), "dialogsheets"),
		["xlMacrosheet"] = ("http://schemas.microsoft.com/office/2006/relationships/xlMacrosheet", "macrosheets"),
		["xlIntlMacrosheet"] = ("http://schemas.microsoft.com/office/2006/relationships/xlIntlMacrosheet", "macrosheets"),
	};

	/// <summary>
	/// A package of a workbook part and its sheets: each kind's relationship <c>rId1</c>, <c>rId2</c>, ... and an empty part
	/// in its folder; then the styles and shared strings parts, when given, after them.
	/// </summary>
	/// <param name="workbook">The workbook part's records.</param>
	/// <param name="styles">The styles part's records, or <see langword="null"/> for none.</param>
	/// <param name="strings">The shared strings part's records, or <see langword="null"/> for none.</param>
	/// <param name="kinds">Each sheet's kind: worksheet, chartsheet, dialogsheet, xlMacrosheet or xlIntlMacrosheet.</param>
	/// <returns>The package.</returns>
	public static TestPackage Create(byte[] workbook, byte[]? styles, byte[]? strings, params string[] kinds)
	{
		var package = new TestPackage();
		var relationships = new StringBuilder();
		for (var i = 0; i < kinds.Length; i++)
		{
			var (type, folder) = Kinds[kinds[i]];
			relationships.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"{type}\" Target=\"{folder}/sheet{i + 1}.bin\"/>");
			package.Set($"xl/{folder}/sheet{i + 1}.bin", Array.Empty<byte>());
		}

		var next = kinds.Length + 1;
		if (styles is not null)
		{
			relationships.Append($"<Relationship Id=\"rId{next++}\" Type=\"{TestPackage.RelationshipType("styles")}\" Target=\"styles.bin\"/>");
			package.Set("xl/styles.bin", styles);
		}

		if (strings is not null)
		{
			relationships.Append($"<Relationship Id=\"rId{next}\" Type=\"{TestPackage.RelationshipType("sharedStrings")}\" Target=\"sharedStrings.bin\"/>");
			package.Set("xl/sharedStrings.bin", strings);
		}

		package.Set(
			"[Content_Types].xml",
			TestPackage.Declaration + $"<Types xmlns=\"{TestPackage.ContentTypesNamespace}\">" +
			$"<Default Extension=\"bin\" ContentType=\"{ContentTypes.BinaryWorkbook}\"/>" +
			"<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
			"<Default Extension=\"xml\" ContentType=\"application/xml\"/></Types>");
		package.Set(
			"_rels/.rels",
			TestPackage.Declaration + $"<Relationships xmlns=\"{TestPackage.PackageRelationshipsNamespace}\">" +
			$"<Relationship Id=\"rId1\" Type=\"{TestPackage.RelationshipType("officeDocument")}\" Target=\"xl/workbook.bin\"/></Relationships>");
		package.Set("xl/workbook.bin", workbook);
		package.Set("xl/_rels/workbook.bin.rels", TestPackage.Declaration + $"<Relationships xmlns=\"{TestPackage.PackageRelationshipsNamespace}\">{relationships}</Relationships>");

		return package;
	}

	/// <summary>
	/// A workbook of one worksheet, <c>Data</c>, whose part holds a sheet's records (<see cref="XlsbSheets"/>), with a styles
	/// and a shared strings part when given, and names and extern sheets when given.
	/// </summary>
	/// <param name="sheet">The worksheet's records.</param>
	/// <param name="strings">The shared strings part's records, or <see langword="null"/> for none.</param>
	/// <param name="styles">The styles part's records, or <see langword="null"/> for none.</param>
	/// <param name="names">Each name's <c>BrtName</c> body, or <see langword="null"/> for none.</param>
	/// <param name="externs">The extern sheets, through a <c>BrtSupSelf</c>, or <see langword="null"/> for no externals.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	/// <returns>The package.</returns>
	public static TestPackage Sheet(
		byte[] sheet, byte[]? strings = null, byte[]? styles = null, IEnumerable<byte[]>? names = null, (int Book, int First, int Last)[]? externs = null, bool date1904 = false) =>
		Create(Workbook([BiffBuilder.BundleSheet(0, "rId1", "Data")], externs, names, date1904), styles, strings, "worksheet").Set("xl/worksheets/sheet1.bin", sheet);

	/// <summary>Adds a table part to a worksheet, as Excel does: <c>xl/tables/tableN.bin</c>, numbered across the package, and a <c>table</c> relationship from the sheet.</summary>
	/// <param name="package">The package.</param>
	/// <param name="sheetPart">The worksheet's part, such as <c>xl/worksheets/sheet1.bin</c>.</param>
	/// <param name="table">The table part's records (<see cref="XlsbSheets.Table"/>).</param>
	/// <returns>The package.</returns>
	public static TestPackage WithTable(this TestPackage package, string sheetPart, byte[] table)
	{
		var number = package.Names.Count(n => n.StartsWith("xl/tables/", StringComparison.Ordinal)) + 1;

		return package.Set($"xl/tables/table{number}.bin", table).Relate(sheetPart, TestPackage.RelationshipType("table"), $"../tables/table{number}.bin");
	}

	/// <summary>
	/// A workbook of BIFF12 parts whose worksheet, <c>Data</c>, has <c>A1:B2</c> with their references as text, its main
	/// part's type given as <c>BinaryPackages</c> gives an XML part's: <c>Default</c> for <c>bin</c>, as Excel writes it; an
	/// <c>Override</c>; <c>Untyped</c>; <c>NoContentTypes</c>; or <c>UpperCase</c>, without them and the main part named
	/// <c>xl/Workbook.BIN</c>.
	/// </summary>
	/// <param name="shape">The shape.</param>
	/// <returns>The package.</returns>
	public static TestPackage Shaped(string shape)
	{
		var package = Sheet(XlsbSheets.Of(Spec.Rows(Spec.Row(1, "AB"), Spec.Row(2, "AB"))));
		var typed = $"<Default Extension=\"bin\" ContentType=\"{ContentTypes.BinaryWorkbook}\"/>";

		return shape switch
		{
			"Default" => package,
			"Override" => package.Replace("[Content_Types].xml", typed, $"<Override PartName=\"/xl/workbook.bin\" ContentType=\"{ContentTypes.BinaryWorkbook}\"/>"),
			"Untyped" => package.Replace("[Content_Types].xml", typed, ""),
			"NoContentTypes" => package.Remove("[Content_Types].xml"),
			"UpperCase" => package.Remove("[Content_Types].xml").Rename("xl/workbook.bin", "xl/Workbook.BIN").Rename("xl/_rels/workbook.bin.rels", "xl/_rels/Workbook.BIN.rels")
				.Replace("_rels/.rels", "Target=\"xl/workbook.bin\"", "Target=\"xl/Workbook.BIN\""),
			_ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "Not a shape."),
		};
	}

	/// <summary>Opens a package's workbook as an <c>.xlsb</c>'s source, as the open's dispatch does since step 11.</summary>
	/// <param name="package">The package.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="options">The open's options, or <see langword="null"/> for the defaults.</param>
	/// <param name="windowSize">The size the parts' records' windows start at: their default, or small, so that small parts refill.</param>
	/// <returns>The source, which owns the package's archive.</returns>
	public static Task<XlsbSource> OpenAsync(TestPackage package, bool async, ExcelReaderOptions? options = null, int windowSize = Biff12Records.DefaultSize) =>
		OpenAsync(package.ToStream(), async, options, windowSize);

	/// <summary>Opens a workbook's stream as an <c>.xlsb</c>'s source.</summary>
	/// <param name="stream">The package's bytes.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="options">The open's options, or <see langword="null"/> for the defaults.</param>
	/// <param name="windowSize">The size the parts' records' windows start at: their default, or small, so that small parts refill.</param>
	/// <returns>The source, which owns the package's archive.</returns>
	public static async Task<XlsbSource> OpenAsync(Stream stream, bool async, ExcelReaderOptions? options = null, int windowSize = Biff12Records.DefaultSize)
	{
		var settings = options ?? ExcelReaderOptions.Default;
		var archive = await Package.Packages.Run(async, a => PackageArchive.OpenAsync(stream, false, settings.Limits, a, CancellationToken.None));
		try
		{
			var main = await Package.Packages.Run(async, a => WorkbookPart.FindMainAsync(archive, settings.Limits, a, CancellationToken.None));
			Assert.Equal(ExcelFileFormat.Xlsb, main.Format);

			return await Package.Packages.Run(async, a => XlsbSource.LoadAsync(archive, main, settings, a, CancellationToken.None, windowSize));
		}
		catch
		{
			archive.Dispose();

			throw;
		}
	}

	/// <summary>Opens a corpus file as an <c>.xlsb</c>'s source.</summary>
	/// <param name="file">The file, relative to the corpus folder, such as <c>excel/binary.xlsb</c>.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="options">The open's options, or <see langword="null"/> for the defaults.</param>
	/// <returns>The source.</returns>
	public static Task<XlsbSource> OpenFileAsync(string file, bool async, ExcelReaderOptions? options = null) =>
		OpenAsync(new MemoryStream(File.ReadAllBytes(Corpus.CorpusFiles.PathOf(file))), async, options);
}
