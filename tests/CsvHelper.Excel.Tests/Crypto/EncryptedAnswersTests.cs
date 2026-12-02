using CsvHelper.Excel.Tests.Corpus;
using Xunit.Abstractions;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// The encrypted packages (<c>.xlsx</c>) that CsvHelper.Excel decrypts, read with their passwords against Excel 365's answers
/// about each and its CSV export, as the corpus workbooks are read (Phase 10's step 17b, recommendation 37 of the plan of
/// steps 14 to 21): every cell's kind, value and formula; its text under <see cref="ExcelText.Formatted"/>; Excel's CSV
/// export, converted under <see cref="ExcelText.Formatted"/>; the tables, names, merged ranges and hidden rows and columns;
/// and the cells Excel shows with the switches. The encrypted <c>.xlsb</c> and <c>.xls</c> are their formats' classes'
/// (<c>XlsbCorpusTests</c>, <c>XlsCorpusTests</c>). A class of its own, as the encryption's suites are: an agile package's
/// every open spins its hashes.
/// </summary>
public class EncryptedAnswersTests(ITestOutputHelper output)
{
	/// <summary>The encrypted packages CsvHelper.Excel decrypts, by path relative to the corpus folder.</summary>
	internal static IReadOnlyList<string> Packages { get; } =
		[.. EncryptedFiles.Decrypted.Select(f => f.File).Where(f => f.EndsWith(".xlsx", StringComparison.Ordinal)).OrderBy(f => f, StringComparer.Ordinal)];

	/// <summary>The encrypted packages, as theory data.</summary>
	public static TheoryData<string> Files => new(Packages);

	/// <summary>The encrypted packages, sync and async, as theory data.</summary>
	public static IEnumerable<object[]> FileModes => Packages.SelectMany(f => new[] { new object[] { f, false }, new object[] { f, true } });

	[Fact]
	public void TakesEveryEncryptedWorkbookExcelAnswered()
	{
		// Every encrypted workbook Excel answered about and CsvHelper.Excel decrypts is read against the answers, here or in its
		// format's class, and against Excel's export but session K1's probe B, which Excel isn't asked to export. Excel refused
		// LibreOffice's chart, whose answers and export say so: its oracle is its twin (EncryptedCorpusTests). The rest are
		// refused by CsvHelper.Excel: POI's four packages of other ciphers, chainings and hashes, and XOR obfuscation's .xls.
		Assert.Equal(
			[
				"encrypted/excel-long.xlsx", "encrypted/excel-unicode.xlsx", "encrypted/libreoffice.xlsx", "encrypted/msoffcrypto.xlsx",
				"encrypted/poi-agile-aes128-sha1.xlsx", "encrypted/poi-agile-aes192-sha256.xlsx", "encrypted/poi-agile-aes256-sha384.xlsx",
				"encrypted/poi-standard-aes128.xlsx", "encrypted/poi-standard-aes256.xlsx", "encrypted/poi-tiny-agile.xlsx", "encrypted/velvetsweatshop.xlsx",
				"encrypted/windows-v3.xlsx", "encrypted/windows-v4.xlsx", "excel/encrypted.xlsx",
			],
			Packages);
		var xls = Names(Xls.XlsCorpusTests.FilesWithEncrypted).Where(IsEncrypted).ToList();
		var xlsExported = Names(Xls.XlsCorpusTests.ExportedWithEncrypted).Where(IsEncrypted).ToList();
		var xlsb = Xlsb.XlsbCorpusTests.FileModes.Select(f => (string)f[0]).Distinct().Where(IsEncrypted).ToList();
		Assert.Equal(
			[
				"encrypted/excel-long.xls", "encrypted/excel-modify.xls", "encrypted/excel-unicode.xls", "encrypted/excel-velvet.xls", "encrypted/excel.xls",
				"encrypted/libreoffice.xls", "encrypted/poi-cryptoapi.xls", "encrypted/poi-rc4.xls",
			],
			xls.OrderBy(f => f, StringComparer.Ordinal));
		Assert.Equal(xls.Where(f => f != "encrypted/excel-modify.xls"), xlsExported);
		Assert.Equal(["encrypted/excel.xlsb"], xlsb);

		var answered = Packages.Concat(xls).Concat(xlsb).ToList();
		var exported = Packages.Concat(xlsExported).Concat(xlsb).ToList();
		var all = EncryptedFiles.All.Select(f => f.File).ToList();
		Assert.All(answered, f => Assert.False(ExcelAnswers.Load(f)!.Refused, f));
		Assert.All(exported, f => Assert.False(ExcelExport.Load(f)!.Refused, f));
		Assert.Equal(22, exported.Count);
		Assert.Null(ExcelExport.Load("encrypted/excel-modify.xls"));
		Assert.True(ExcelAnswers.Load("encrypted/libreoffice-chart.xls")!.Refused);
		Assert.True(ExcelExport.Load("encrypted/libreoffice-chart.xls")!.Refused);
		Assert.Equal(
			[
				"encrypted/libreoffice-chart.xls", "encrypted/poi-agile-3des.xlsx", "encrypted/poi-agile-cfb.xlsx", "encrypted/poi-agile-md5.xlsx",
				"encrypted/poi-agile-rc2.xlsx", "encrypted/xor-encryption-abc.xls",
			],
			all.Except(answered).OrderBy(f => f, StringComparer.Ordinal));
	}

	[Theory]
	[MemberData(nameof(Files))]
	public void ReadsEveryCellAsExcelDoes(string file) => ExcelAnswersTests.AssertReadsAsExcelDoes(file, fastCells: true, readsFormulas: true, []);

	[Theory]
	[MemberData(nameof(Files))]
	public void ShowsTheCellsAsExcelDoes(string file) => new ShownCorpusTests(output).ShowsTheCorpusAsExcelDoes(file);

	[Theory]
	[MemberData(nameof(Files))]
	public Task ConvertsAsExcelExportsIt(string file) => new ExportAnswersTests(output).ConvertsTheCorpusAsExcelExportsIt(file);

	[Theory]
	[MemberData(nameof(Files))]
	public void ReadsTheTablesAsExcelDoes(string file) => new StructureAnswersTests().ReadsTheTablesAsExcelDoes(file);

	[Theory]
	[MemberData(nameof(Files))]
	public void ListsTheTablesInExcelsOrder(string file) => new StructureAnswersTests().ListsTheTablesInExcelsOrder(file);

	[Theory]
	[MemberData(nameof(Files))]
	public void ReadsTheNamesAsExcelDoes(string file) => new StructureAnswersTests().ReadsTheNamesAsExcelDoes(file);

	[Theory]
	[MemberData(nameof(Files))]
	public void ReadsTheMergedRangesAsExcelDoes(string file) => new StructureAnswersTests().ReadsTheMergedRangesAsExcelDoes(file);

	[Theory]
	[MemberData(nameof(Files))]
	public void ReadsTheHiddenRowsAndColumnsAsExcelDoes(string file) => new StructureAnswersTests().ReadsTheHiddenRowsAndColumnsAsExcelDoes(file);

	[Theory]
	[MemberData(nameof(FileModes))]
	public Task ReadsWithTheSwitchesAsExcelShowsTheCells(string file, bool async) => new StructureAnswersTests().ReadsWithTheSwitchesAsExcelShowsTheCells(file, async);

	/// <summary>The files of theory data of one column.</summary>
	/// <param name="data">The data.</param>
	/// <returns>The files.</returns>
	private static IEnumerable<string> Names(TheoryData<string> data) => ((IEnumerable<object?[]>)data).Select(d => (string)d[0]!);

	/// <summary>Whether a corpus file is one of the encrypted workbooks.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsEncrypted(string file) => EncryptedFiles.All.Any(f => f.File == file);
}
