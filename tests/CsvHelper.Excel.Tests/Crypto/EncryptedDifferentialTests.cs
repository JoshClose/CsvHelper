using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Encryptor;
using CsvHelper.Excel.Tests.Xls;
using CsvHelper.Excel.Tests.Xlsb;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// A differential beside the corpus (Phase 10's step 14, the plan's recommendation 19): every plain <c>.xls</c> of the
/// corpus, its <c>Workbook</c> stream encrypted by the test encryptor with binary RC4 and with RC4 CryptoAPI at 40, 56 and
/// 128 bits, and every Excel <c>.xlsb</c>, <c>.xlsm</c> and <c>.xltx</c> of the corpus encrypted agile at a spin of 1, each
/// read through <see cref="ExcelWorkbook"/> with its password as its plain file reads: the format, the date system, the
/// sheets, tables and names, and every worksheet's dimension and records, each field's text and kind as
/// <see cref="ParallelReads.Describe"/> gives them, and any error, with the default options, again with Excel's shown
/// text, hidden rows and columns skipped and merged cells filled, and again with formulas as text, so that an
/// <c>.xls</c> anchor's look at its group's record runs under every decryptor (step 15b's review, risk 6; Excel's
/// <c>fill.xls</c>, whose shared, array and data-table groups are checked under RC4 CryptoAPI on their own). The corpus's
/// own encrypted files are one producer's each; this puts every file the binary readers read behind every encryption
/// they decrypt, and covers the <c>.xlsm</c> and <c>.xltx</c> the Public API lists, which no producer's encrypted file
/// is, and an <c>.xltm</c> made from <c>macro.xlsm</c>, which the corpus lacks. And an encrypted <c>.xlsb</c> is held to
/// the open's limits as its plain file is.
/// </summary>
public class EncryptedDifferentialTests
{
	/// <summary>The password of every file.</summary>
	private const string Password = "secret";

	/// <summary>The encryptions of an <c>.xls</c> the differential makes, by name: <see cref="Encryptor"/>'s.</summary>
	public static readonly string[] XlsKinds = ["binary RC4", "40 bits", "56 bits", "128 bits"];

	/// <summary>The corpus's packages besides the <c>.xlsb</c> files: Excel's macro-enabled workbooks and template.</summary>
	private static readonly string[] OtherPackages = ["excel/dialog.xlsm", "excel/macro.xlsm", "excel/template.xltx"];

	/// <summary>A reader's options besides the defaults: Excel's shown text, hidden rows and columns skipped, merged cells filled.</summary>
	private static readonly ExcelReaderOptions Shown = ParallelReads.NoHeader with
	{
		Text = ExcelText.Formatted, SkipHiddenRows = true, SkipHiddenColumns = true, FillMergedCells = true,
	};

	/// <summary>A reader's options besides the defaults: formulas as text.</summary>
	private static readonly ExcelReaderOptions FormulaText = ParallelReads.NoHeader with { Formulas = ExcelFormulas.FormulaText };

	public static TheoryData<string, string> XlsCases()
	{
		var data = new TheoryData<string, string>();
		foreach (var file in ((IEnumerable<object?[]>)XlsWorkbookTests.Files).Select(f => (string)f[0]!))
		{
			foreach (var kind in XlsKinds)
			{
				data.Add(file, kind);
			}
		}

		return data;
	}

	public static TheoryData<string, bool> PackageCases()
	{
		var data = new TheoryData<string, bool>();
		foreach (var file in ((IEnumerable<object?[]>)XlsbWorkbookTests.Twins).Select(t => (string)t[0]!).Concat(OtherPackages))
		{
			data.Add(file, false);
			data.Add(file, true);
		}

		return data;
	}

	/// <summary>The test encryptor of an <c>.xls</c> kind: LibreOffice's binary RC4, POI's 40-bit RC4 CryptoAPI, or Excel's at another key size.</summary>
	/// <param name="kind">The kind: one of <see cref="XlsKinds"/>.</param>
	/// <returns>The encryptor.</returns>
	internal static TestEncryptor Encryptor(string kind) => kind switch
	{
		"binary RC4" => TestEncryptor.LibreOfficeXls,
		"40 bits" => TestEncryptor.PoiXls,
		"56 bits" => TestEncryptor.ExcelXls with { KeyBits = 56 },
		"128 bits" => TestEncryptor.ExcelXls,
		_ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not an .xls kind of the differential's."),
	};

	[Theory]
	[MemberData(nameof(XlsCases))]
	public async Task ReadsEachXlsEncryptedAsItsPlainFile(string file, string kind)
	{
		// Its Workbook stream alone, in the encryptor's layout; synchronously or not by the kind, so that both run over every file.
		var plain = await XlsBook.WorkbookStreamAsync(file);
		var encryptor = Encryptor(kind);
		var bytes = encryptor.EncryptXls(plain, Password);
		Assert.NotEqual(plain, await XlsWorkbooks.ReadAsync(bytes, false));
		await AssertReadsAsPlainAsync(file, bytes, Array.IndexOf(XlsKinds, kind) % 2 == 1);
	}

	[Theory]
	[InlineData("40 bits", false)]
	[InlineData("128 bits", true)]
	public async Task ReadsAnXlsGroupsUnderCryptoApiAsItsPlainFile(string kind, bool async)
	{
		// Excel's fill.xls holds ShrFmla, Array and Table records after their anchors' Formulas: read with formulas as text
		// under RC4 CryptoAPI, each anchor's look decrypts its group's record once and seeks back inside the decrypted window
		// (step 15b's review, risk 6), and the sheets read as the plain file's, the groups' formulas rendered.
		const string Fill = "excel/fill.xls";
		var plain = await XlsBook.WorkbookStreamAsync(Fill);
		var types = XlsBook.Records(plain).Select(r => r.Type).ToList();
		Assert.Contains(Biff8Type.SharedFormula, types);
		Assert.Contains(Biff8Type.Array, types);
		Assert.Contains(Biff8Type.Table, types);
		var bytes = Encryptor(kind).EncryptXls(plain, Password);

		using var expected = ExcelWorkbook.Open(CorpusFiles.PathOf(Fill));
		using var workbook = async
			? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), new ExcelReaderOptions { Password = Password })
			: ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = Password });
		var formulas = 0;
		foreach (var sheet in workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
		{
			var theirs = await ParallelReads.ReadSequentiallyAsync(expected, expected.Sheets.Single(s => s.Name == sheet.Name), FormulaText, false);
			var ours = await ParallelReads.ReadSequentiallyAsync(workbook, sheet, FormulaText, async);
			Assert.Null(theirs.Error);
			var difference = ParallelReads.Difference(theirs, ours);
			Assert.True(difference is null, $"{sheet.Name}: {difference}");
			formulas += ours.Records.Sum(r => r.Split([" | "], StringSplitOptions.None).Count(f => f.StartsWith("=", StringComparison.Ordinal)));
		}

		Assert.True(formulas > 0, "no formula read as text");
	}

	[Theory]
	[MemberData(nameof(PackageCases))]
	public async Task ReadsEachPackageEncryptedAsItsPlainFile(string file, bool async)
	{
		var bytes = (TestEncryptor.Excel with { SpinCount = 1 }).Encrypt(File.ReadAllBytes(CorpusFiles.PathOf(file)), Password);
		await AssertReadsAsPlainAsync(file, bytes, async);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAnXltmEncryptedAsItsPlainFile(bool async)
	{
		// The corpus has no .xltm: macro.xlsm made one by its workbook part's content type, encrypted agile at a spin of 1,
		// reads as the plain .xltm does, which reads as an .xlsx.
		var plain = EncryptedFiles.PackageOf("excel/macro.xlsm", ".xltm");
		var bytes = (TestEncryptor.Excel with { SpinCount = 1 }).Encrypt(plain, Password);
		using var workbook = ExcelWorkbook.Open(new MemoryStream(plain));
		Assert.Equal(ExcelFileFormat.Xlsx, workbook.Format);

		await AssertReadsAsPlainAsync("excel/macro.xlsm as an .xltm", workbook, bytes, async);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task HoldsAnEncryptedXlsbToTheOpensLimits(bool async)
	{
		// A MaxPartSize its EncryptionInfo fits and its package's [Content_Types].xml doesn't: the decrypted .xlsb is opened
		// with the open's options, so it fails where the plain file fails, with the same message.
		var xlsb = File.ReadAllBytes(CorpusFiles.PathOf("excel/binary.xlsb"));
		var encryptor = TestEncryptor.Excel with { SpinCount = 1 };
		var (info, _) = encryptor.EncryptStreams(xlsb, Password);
		var options = new ExcelReaderOptions { Password = Password, MaxPartSize = 2000 };
		Assert.InRange(info.Length, 1, 1999);
		var bytes = encryptor.Encrypt(xlsb, Password);

		var plain = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(xlsb), options) : ExcelWorkbook.Open(new MemoryStream(xlsb), options));
		var encrypted = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), options) : ExcelWorkbook.Open(new MemoryStream(bytes), options));
		Assert.Contains("ExcelReaderOptions.MaxPartSize (2000 bytes", plain.Message);
		Assert.Equal(plain.Message, encrypted.Message);
		using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), options with { MaxPartSize = 100_000 }) : ExcelWorkbook.Open(new MemoryStream(bytes), options with { MaxPartSize = 100_000 });
		Assert.Equal(ExcelFileFormat.Xlsb, workbook.Format);
	}

	/// <summary>Checks that an encrypted copy of a corpus file reads, with its password, as the file reads.</summary>
	/// <param name="file">The plain file, relative to the corpus folder.</param>
	/// <param name="bytes">The encrypted copy.</param>
	/// <param name="async">Whether to open and read the copy asynchronously.</param>
	/// <returns>A task that completes when it is checked.</returns>
	private static async Task AssertReadsAsPlainAsync(string file, byte[] bytes, bool async)
	{
		using var plain = ExcelWorkbook.Open(CorpusFiles.PathOf(file));
		await AssertReadsAsPlainAsync(file, plain, bytes, async);
	}

	/// <summary>Checks that an encrypted copy of a plain workbook reads, with its password, as the workbook reads.</summary>
	/// <param name="file">What the plain workbook is, for failures.</param>
	/// <param name="plain">The plain workbook, open.</param>
	/// <param name="bytes">The encrypted copy.</param>
	/// <param name="async">Whether to open and read the copy asynchronously.</param>
	/// <returns>A task that completes when it is checked.</returns>
	private static async Task AssertReadsAsPlainAsync(string file, ExcelWorkbook plain, byte[] bytes, bool async)
	{
		using var workbook = async
			? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), new ExcelReaderOptions { Password = Password })
			: ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = Password });

		Assert.Equal(plain.Format, workbook.Format);
		Assert.Equal(plain.Date1904, workbook.Date1904);
		Assert.Equal(plain.Sheets.Select(s => (s.Name, s.Kind, s.Visibility)), workbook.Sheets.Select(s => (s.Name, s.Kind, s.Visibility)));
		Assert.Equal(CorpusFiles.Tables(plain), CorpusFiles.Tables(workbook));
		Assert.Equal(plain.DefinedNames.Select(n => $"{n} {CorpusFiles.NameText(n)} {n.Range}"), workbook.DefinedNames.Select(n => $"{n} {CorpusFiles.NameText(n)} {n.Range}"));
		var worksheets = workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet).ToList();
		Assert.NotEmpty(worksheets);
		foreach (var sheet in worksheets)
		{
			var expected = plain.Sheets.Single(s => s.Name == sheet.Name);
			Assert.Equal(expected.Dimension?.ToString(), sheet.Dimension?.ToString());
			foreach (var options in new[] { ParallelReads.NoHeader, Shown, FormulaText })
			{
				var theirs = await ParallelReads.ReadSequentiallyAsync(plain, expected, options, false);
				var ours = await ParallelReads.ReadSequentiallyAsync(workbook, sheet, options, async);
				var difference = ParallelReads.Difference(theirs, ours);
				Assert.True(difference is null, $"{file}, {sheet.Name}, {(options == Shown ? "shown" : options == FormulaText ? "formulas as text" : "default")}: {difference}");
			}
		}
	}
}
