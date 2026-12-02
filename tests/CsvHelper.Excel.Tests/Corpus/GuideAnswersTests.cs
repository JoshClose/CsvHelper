using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Encryptor;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// Session K2's guide probes (Phase 10's plan of steps 14 to 21, recommendation 51): the corpus tool's copies of Excel's
/// <c>excel/guide.xls</c> and <c>excel/hidden.xls</c> with one thing Excel never writes each, whose only oracle is Excel's
/// answer (<c>CorpusSets.AnswersOnly</c>, which the other readers' oracles leave out, and the user's decisions of
/// 2026-12-01). Each fact pins Excel's answer, the guide's evidence, beside CsvHelper.Excel's reading: the same, or the
/// difference the user decided, until the step that changes it.
/// </summary>
public class GuideAnswersTests
{
	/// <summary>The guide's sheet.</summary>
	private const string Guide = "Guide";

	/// <summary>The password of the encrypted copy.</summary>
	private const string Password = "secret";

	/// <summary>The copy of <c>hidden.xls</c> whose <c>Rows</c> has its <c>Row</c> records after its cells.</summary>
	private const string RowAfter = "excel/guide-rowafter.xls";

	/// <summary>The value copies whose numbers Excel and CsvHelper.Excel both read as <c>#NUM!</c> (decision 29): a quiet NaN and either infinity.</summary>
	public static TheoryData<string> NonFinite => new(["excel/guide-nan.xls", "excel/guide-infinity.xls", "excel/guide-minus-infinity.xls"]);

	/// <summary>The value copies of an error byte outside [MS-XLS]'s table, which Excel refuses whole and CsvHelper.Excel refuses at the cell (decision 29).</summary>
	public static TheoryData<string, string> RefusedBytes => new() { { "excel/guide-error2c.xls", "0x2C" }, { "excel/guide-errorff.xls", "0xFF" } };

	/// <summary>The code-page copies: bytes 0x80 to 0x9F in a compressed string under <c>CodePage</c> 1200 and 1252.</summary>
	public static TheoryData<string> CodePages => new(["excel/guide-cp1200.xls", "excel/guide-cp1252.xls"]);

	[Theory]
	[MemberData(nameof(NonFinite))]
	public void ReadsANaNOrAnInfinityAsExcelDoes(string file)
	{
		var cell = Answers(file).Sheets[Guide][(1, 1)];

		Assert.Equal(("error", "#NUM!"), (cell.Type, cell.Value2));
		Assert.Equal("#NUM!", Read(file, "B1"));
	}

	[Theory]
	[MemberData(nameof(RefusedBytes))]
	public void RefusesAnUnknownErrorByteAsExcelRefusesTheFile(string file, string code)
	{
		Assert.True(Answers(file).Refused);

		var message = Assert.Throws<CsvFormatException>(() => Read(file, "C1")).Message;
		Assert.Contains("Guide!C1", message);
		Assert.Contains(code, message);
	}

	[Fact]
	public void RefusesTheErrorByteExcelShowsAsValue()
	{
		// Excel opens the file of byte 0x01 and shows it as #VALUE!; decision 29 stays (the user's decision of 2026-12-01):
		// every unknown byte is refused, naming the cell and the byte.
		var answers = Answers("excel/guide-error01.xls");
		Assert.False(answers.Refused);
		Assert.Equal(("error", "#VALUE!"), (answers.Sheets[Guide][(1, 2)].Type, answers.Sheets[Guide][(1, 2)].Value2));

		var message = Assert.Throws<CsvFormatException>(() => Read("excel/guide-error01.xls", "C1")).Message;
		Assert.Contains("Guide!C1", message);
		Assert.Contains("0x01", message);
		Assert.Equal("#N/A", Read("excel/guide-error01.xls", "C2"));
	}

	[Theory]
	[MemberData(nameof(CodePages))]
	public void ReadsCompressedBytesAsLatin1UnderEitherCodePage(string file)
	{
		// Decision 31: CodePage ignored. Excel reads U+0080 to U+009F under 1200 and 1252 alike.
		var latin1 = new string([.. Enumerable.Range(0x80, 32).Select(c => (char)c)]);

		Assert.Equal(latin1, Answers(file).Sheets[Guide][(1, 0)].Value2);
		Assert.Equal(latin1, Read(file, "A1"));
	}

	[Fact]
	public void HidesNoRowForBitFifteenOfItsHeight()
	{
		// miyRw 0x8000, 0x80FF and 0x8000 over 600 in rows 1, 2 and 7: Excel hides the rows hidden.xls hides, as CsvHelper.Excel.
		var answers = Answers("excel/guide-rowbit15.xls").Structures["Rows"];
		var hidden = Answers("excel/hidden.xls").Structures["Rows"];
		Assert.Equal(hidden.HiddenRows, answers.HiddenRows);

		Assert.Equal([3, 5, 9, 10], HiddenRows("excel/guide-rowbit15.xls"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesALateRowRecordThatExcelSetsItsRowByWhenHiddenRowsAreSkipped(bool async)
	{
		// Rows' Row records after its cells: Excel hides rows 3, 5, 9 and 10 by them. The user's decision of 2026-12-01: a late
		// Row record that changes its row's hidden state is the sheet's CsvFormatException naming the row on a read that skips
		// hidden rows, the first of them row 3's; every other read passes the late records over, its values Excel's, as the
		// base file's (hidden.xls, whose Row records come before their cells).
		Assert.Equal([(3L, 3L), (5L, 5L), (9L, 10L), (20L, 20L), (22L, 22L)], Answers(RowAfter).Structures["Rows"].HiddenRows);
		var file = File.ReadAllBytes(CorpusFiles.PathOf(RowAfter));
		var plain = new ExcelReaderOptions { Csv = new CsvReaderOptions { HasHeader = false } };
		var found = new ExcelReaderOptions { HeaderRow = ExcelHeaderRow.Find(["11"]) };

		// Reads that skip hidden rows: the whole sheet, merged cells filled and Formatted, an area through the rows, a header
		// search, and an encrypted copy (RC4 CryptoAPI, the decryptor under the same scanner).
		var encrypted = TestEncryptor.ExcelXls.EncryptXls(await XlsBook.WorkbookStreamAsync(RowAfter), Password);
		var refused = new (byte[] File, ExcelReaderOptions Options, string? Password)[]
		{
			(file, plain with { SkipHiddenRows = true }, null),
			(file, plain with { SkipHiddenRows = true, FillMergedCells = true, SkipHiddenColumns = true, Text = ExcelText.Formatted }, null),
			(file, plain with { SkipHiddenRows = true, Range = "A1:B12" }, null),
			(file, found with { SkipHiddenRows = true }, null),
			(encrypted, plain with { SkipHiddenRows = true }, Password),
		};
		foreach (var (bytes, options, password) in refused)
		{
			var e = await Assert.ThrowsAsync<CsvFormatException>(() => ReadRowsAsync(bytes, options, async, password));
			Assert.Equal("Rows!3:3", e.Location);
			Assert.Contains("its Row record, which hides it by fDyZero, comes after its cells or a later row's", e.Message);
		}

		using (var workbook = ExcelWorkbook.Open(new MemoryStream(file)))
		{
			using var reader = workbook.OpenReader("Rows", plain with { SkipHiddenRows = true });
			Assert.Equal("Rows!3:3", Assert.Throws<CsvFormatException>(() => reader.ParallelEnumerate(r => r.GetString(0), 2).ToList()).Location);
		}

		// Every other read: as the base file's, an area below the late records' rows skipping hidden rows among them, since
		// rows above an area keep no hidden state that counts.
		var basis = File.ReadAllBytes(CorpusFiles.PathOf("excel/hidden.xls"));
		var read = new[]
		{
			plain,
			plain with { Range = "A1:B12" },
			found,
			plain with { FillMergedCells = true, Text = ExcelText.Formatted },
			plain with { SkipHiddenRows = true, Range = "A13:B30" },
		};
		foreach (var options in read)
		{
			Assert.Equal(await ReadRowsAsync(basis, options, async), await ReadRowsAsync(file, options, async));
		}

		Assert.Equal(await ReadRowsAsync(file, plain, async), await ReadRowsAsync(encrypted, plain, async, Password));
		using (var workbook = ExcelWorkbook.Open(new MemoryStream(file)))
		{
			using var reader = workbook.OpenReader("Rows", plain);
			Assert.Equal((await ReadRowsAsync(file, plain, async)).Count, reader.ParallelEnumerate(r => r.GetString(0), 2).Count());
		}
	}

	/// <summary>Reads <c>Rows</c> of a workbook to its end: each record's fields joined.</summary>
	/// <param name="file">The workbook's bytes.</param>
	/// <param name="options">The reader's options.</param>
	/// <param name="async">Whether to open and read asynchronously.</param>
	/// <param name="password">The password to open it with, or <see langword="null"/>.</param>
	/// <returns>The records.</returns>
	private static async Task<List<string>> ReadRowsAsync(byte[] file, ExcelReaderOptions options, bool async, string? password = null)
	{
		using var workbook = async
			? await ExcelWorkbook.OpenAsync(new MemoryStream(file), new ExcelReaderOptions { Password = password })
			: ExcelWorkbook.Open(new MemoryStream(file), new ExcelReaderOptions { Password = password });
		using var reader = workbook.OpenReader("Rows", options);
		var records = new List<string>();
		while (async ? await reader.ReadAsync() : reader.Read())
		{
			records.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(reader.GetString)));
		}

		return records;
	}

	/// <summary>Excel's answers about a corpus file.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>The answers.</returns>
	private static ExcelAnswers Answers(string file) => ExcelAnswers.Load(file) ?? throw new InvalidOperationException($"No answer about {file}.");

	/// <summary>CsvHelper.Excel's text of one cell of the guide's sheet, read alone.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <param name="cell">The cell.</param>
	/// <returns>The text.</returns>
	private static string Read(string file, string cell)
	{
		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(file));
		using var reader = workbook.OpenReader(Guide, new ExcelReaderOptions { Range = cell, Csv = new CsvReaderOptions { HasHeader = false, SkipEmptyLines = false } });
		Assert.True(reader.Read());

		return reader.GetString(0);
	}

	/// <summary>
	/// The rows of <c>Rows</c> 1 to 12 that CsvHelper.Excel hides: those whose column A, each row's number times 10 and 1
	/// (<c>hidden.xls</c>'s), doesn't come back when hidden rows are skipped.
	/// </summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>The rows, in order.</returns>
	private static List<int> HiddenRows(string file)
	{
		var shown = new HashSet<string>(StringComparer.Ordinal);
		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(file));
		using var reader = workbook.OpenReader("Rows", new ExcelReaderOptions { SkipHiddenRows = true, Csv = new CsvReaderOptions { HasHeader = false, SkipEmptyLines = false } });
		while (reader.Read())
		{
			shown.Add(reader.GetString(0));
		}

		return [.. Enumerable.Range(1, 12).Where(r => !shown.Contains((r * 10 + 1).ToString(System.Globalization.CultureInfo.InvariantCulture)))];
	}
}
