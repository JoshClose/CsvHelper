using System.Text;

namespace CsvHelper.Excel.Tests.Package;

/// <summary>
/// Test packages in an <c>.xlsb</c>'s shape: a test workbook whose main part is <c>xl/workbook.bin</c>, its content type
/// given by an <c>Override</c>, by a <c>Default</c> for <c>bin</c> as Excel gives it, or not at all.
/// </summary>
internal static class BinaryPackages
{
	/// <summary>The message of the <see cref="NotSupportedException"/> an <c>.xlsb</c> throws.</summary>
	public const string Message = "The workbook is an Excel binary workbook (.xlsb), which CsvHelper.Excel doesn't read.";

	/// <summary>A workbook in an <c>.xlsb</c>'s shape.</summary>
	/// <param name="shape">
	/// How the main part's content type is given: <c>Override</c>; <c>Default</c>, for the <c>bin</c> extension;
	/// <c>Untyped</c>, by neither in content types that are there; <c>NoContentTypes</c>, with no
	/// <c>[Content_Types].xml</c>; or <c>UpperCase</c>, with none and the main part named <c>xl/Workbook.BIN</c>.
	/// </param>
	/// <returns>The package.</returns>
	public static TestPackage Of(string shape)
	{
		var main = shape == "UpperCase" ? "xl/Workbook.BIN" : "xl/workbook.bin";
		var package = TestPackage.Workbook("Data")
			.Rename("xl/workbook.xml", main)
			.Replace("_rels/.rels", "Target=\"xl/workbook.xml\"", $"Target=\"{main}\"");
		var workbookType = $"<Override PartName=\"/xl/workbook.xml\" ContentType=\"{ContentTypes.Workbook}\"/>";

		return shape switch
		{
			"Override" => package.Replace("[Content_Types].xml", workbookType, $"<Override PartName=\"/{main}\" ContentType=\"{ContentTypes.BinaryWorkbook}\"/>"),
			"Default" => package.Replace("[Content_Types].xml", workbookType, $"<Default Extension=\"bin\" ContentType=\"{ContentTypes.BinaryWorkbook}\"/>"),
			"Untyped" => package.Replace("[Content_Types].xml", workbookType, ""),
			"NoContentTypes" or "UpperCase" => package.Remove("[Content_Types].xml"),
			_ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "Not a shape."),
		};
	}
}

/// <summary>
/// Finding a package's main part and its workbook's format (<see cref="WorkbookPart.FindMainAsync"/>, Phase 10's decision
/// 26): the content type decides, and without one the main part's extension, <c>.bin</c> being an <c>.xlsb</c>'s; and the
/// open reading each of its parts once. Each test runs synchronously and asynchronously.
/// </summary>
public class WorkbookFormatTests
{
	[Theory]
	[InlineData(ContentTypes.Workbook)]
	[InlineData(ContentTypes.Template)]
	[InlineData(ContentTypes.MacroEnabledWorkbook)]
	[InlineData(ContentTypes.MacroEnabledTemplate)]
	[InlineData(ContentTypes.AddIn)]
	public async Task FindsTheMainPartOfEachKindOfXlsx(string contentType)
	{
		var package = TestPackage.Workbook("Data").Replace("[Content_Types].xml", ContentTypes.Workbook, contentType);

		foreach (var async in new[] { false, true })
		{
			var main = await FindMainAsync(package, async);

			Assert.Equal("xl/workbook.xml", main.PartName);
			Assert.Equal(ExcelFileFormat.Xlsx, main.Format);
			Assert.Equal(contentType, main.ContentTypes!.Of("xl/workbook.xml"));
			Assert.Equal("xl/workbook.xml", main.PackageRelationships!.FindType("officeDocument")!.Target);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FindsTheMainPartWithoutContentTypesOrRelationships(bool async)
	{
		// Without content types, a main part whose name isn't .bin is an .xlsx's.
		var untyped = await FindMainAsync(TestPackage.Workbook("Data").Remove("[Content_Types].xml"), async);
		Assert.Equal("xl/workbook.xml", untyped.PartName);
		Assert.Equal(ExcelFileFormat.Xlsx, untyped.Format);
		Assert.Null(untyped.ContentTypes);

		// Without relationships, the main part is xl/workbook.xml, whatever is in the package: an .xlsb without them has no workbook.
		var unrelated = await FindMainAsync(TestPackage.Workbook("Data").Remove("_rels/.rels"), async);
		Assert.Equal("xl/workbook.xml", unrelated.PartName);
		Assert.Equal(ExcelFileFormat.Xlsx, unrelated.Format);
		Assert.Null(unrelated.PackageRelationships);

		var binary = BinaryPackages.Of("NoContentTypes").Remove("_rels/.rels");
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => binary.LoadWorkbookAsync(async));
		Assert.Equal("The package has no workbook: its workbook part, xl/workbook.xml, is missing.", e.Message);
	}

	[Theory]
	[InlineData("Override", false)]
	[InlineData("Override", true)]
	[InlineData("Default", false)]
	[InlineData("Default", true)]
	[InlineData("Untyped", false)]
	[InlineData("Untyped", true)]
	[InlineData("NoContentTypes", false)]
	[InlineData("NoContentTypes", true)]
	[InlineData("UpperCase", false)]
	[InlineData("UpperCase", true)]
	public async Task TellsAnXlsbByItsContentTypeOrItsName(string shape, bool async)
	{
		var package = BinaryPackages.Of(shape);

		var main = await FindMainAsync(package, async);
		Assert.Equal(ExcelFileFormat.Xlsb, main.Format);
		Assert.Equal(shape == "UpperCase" ? "xl/Workbook.BIN" : "xl/workbook.bin", main.PartName);

		// The load of an .xlsx's workbook part throws for it, before reading it.
		var e = await Assert.ThrowsAsync<NotSupportedException>(() => package.LoadWorkbookAsync(async));
		Assert.Equal(BinaryPackages.Message, e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LetsTheContentTypeDecide(bool async)
	{
		// A .bin main part typed as a workbook's is an .xlsx's, and its XML is read.
		var typed = BinaryPackages.Of("Override").Replace("[Content_Types].xml", ContentTypes.BinaryWorkbook, ContentTypes.Workbook);
		Assert.Equal(ExcelFileFormat.Xlsx, (await FindMainAsync(typed, async)).Format);
		var workbook = await typed.LoadWorkbookAsync(async);
		Assert.Equal("xl/workbook.bin", workbook.PartName);
		Assert.Equal(["Data"], workbook.Sheets.Select(s => s.Name));

		// An .xml main part typed as an .xlsb's is an .xlsb's.
		var binary = TestPackage.Workbook("Data").Replace("[Content_Types].xml", ContentTypes.Workbook, ContentTypes.BinaryWorkbook);
		Assert.Equal(ExcelFileFormat.Xlsb, (await FindMainAsync(binary, async)).Format);

		// A .bin main part of another type is no spreadsheet.
		var other = BinaryPackages.Of("Override").Replace("[Content_Types].xml", ContentTypes.BinaryWorkbook, "application/octet-stream");
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => FindMainAsync(other, async));
		Assert.Equal("The package is not a spreadsheet: its main part, xl/workbook.bin, has the content type application/octet-stream.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsEachPartOfTheOpenOnce(bool async)
	{
		var package = TestPackage.Workbook("Data", "More");
		using var archive = await package.OpenAsync(async);

		var options = new ExcelReaderOptions { MaxPartSize = Packages.Limits.MaxPartSize, MaxUncompressedSize = Packages.Limits.MaxUncompressedSize };
		using (var source = await Packages.Run(async, a => WorkbookSource.OpenPackageAsync(archive, options, a, CancellationToken.None)))
		{
			Assert.Equal(ExcelFileFormat.Xlsx, source.Format);
			Assert.Equal(["Data", "More"], source.Sheets.Select(s => s.Name));
		}

		// The content types, the package's relationships, the workbook part and its relationships; the sheets have none.
		string[] parts = ["[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/_rels/workbook.xml.rels"];
		Assert.Equal(parts.Sum(p => (long)Encoding.UTF8.GetByteCount(package.Text(p))), archive.Guard.Total);
	}

	/// <summary>Finds a package's main part.</summary>
	/// <param name="package">The package.</param>
	/// <param name="async">Whether to open and read asynchronously.</param>
	/// <returns>The main part.</returns>
	private static async Task<MainPart> FindMainAsync(TestPackage package, bool async)
	{
		using var archive = await package.OpenAsync(async);

		return await Packages.Run(async, a => WorkbookPart.FindMainAsync(archive, Packages.Limits, a, CancellationToken.None));
	}
}
