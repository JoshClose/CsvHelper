using CsvHelper.Excel.Tests.Corpus;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// The corpus's encrypted workbooks that CsvHelper.Excel decrypts, read with their passwords by CsvHelper.Excel and by
/// ExcelDataReader 3.9.0, which decrypts them too (<c>ExcelReaderConfiguration.Password</c>), cell by cell and structure by
/// structure, as <see cref="BinaryOracleTests"/> reads the plain binary workbooks (Phase 10's step 17b, recommendation 37 of
/// the plan of steps 14 to 21): every encrypted package, the <c>.xlsb</c> among them, and every encrypted <c>.xls</c> but XOR
/// obfuscation's. The sheets are compared both ways. ExcelDataReader must agree with CsvHelper.Excel but in the lines listed
/// here, each a cell with what both read there and why, the plain twin's own where the file has one, and fail as listed on
/// the workbooks it can't read. A class of its own, as the encryption's suites are: an agile package's open spins its
/// hashes on each side.
/// </summary>
public class EncryptedOracleTests
{
	/// <summary>The typed workbook's "Dates" cells where ExcelDataReader differs, as <see cref="BinaryOracleTests"/> lists them for <c>libreoffice/typed.xls</c>, the twin of <c>encrypted/libreoffice.xls</c>.</summary>
	private static readonly (string Cell, string Found, string Reason)[] LibreOfficeTypedDates =
	[
		("Dates!B67", "ours DateNumber:2024-01-15T12:00:00.000, theirs Number:45306.5", OracleTests.FormatSections),
		("Dates!B75", "ours Number:45306.5, theirs DateNumber:2024-01-15T12:00:00.000", OracleTests.FormatSections),
		("Dates!B95", "ours DateNumber:60, theirs DateNumber:1900-02-28T00:00:00.000", OracleTests.SerialSixty),
		("Dates!B96", "ours DateNumber:60.5, theirs DateNumber:1900-02-28T12:00:00.000", OracleTests.SerialSixty),
		("Dates!B100", "ours DateNumber:2958466, theirs Number:2958466", OracleTests.PastTheLastDay),
		("Dates!B101", "ours DateNumber:-1, theirs DateNumber:1899-12-29T00:00:00.000", OracleTests.NegativeSerials),
	];

	/// <summary>
	/// ExcelDataReader fails on Windows' version 4 compound file of Excel's encrypted package, as on Windows' version 4
	/// <c>.xls</c> (<see cref="BinaryOracleTests.Version4"/>): the corpus's two version 4 files, and it reads the same
	/// streams in version 3 (<c>encrypted/windows-v3.xlsx</c>).
	/// </summary>
	private const string Version4 = "ExcelDataReader 3.9.0 fails at the open on encrypted/windows-v4.xlsx, Windows' version 4 compound file (4,096-byte sectors) of Excel's encrypted package; it decrypts the same streams in version 3 (encrypted/windows-v3.xlsx), as it fails on windows/legacy-v4.xls and reads excel/legacy.xls";

	/// <summary>The cells where ExcelDataReader reads an encrypted workbook otherwise: each cell, what both read, and why, as for its plain twin.</summary>
	private static readonly (string File, string Cell, string Found, string Reason)[] Differences =
	[
		("encrypted/excel.xlsb", "Data!B20", "ours Text:_x0041_, theirs Text:A", BinaryOracleTests.XlsbEscapes),
		.. LibreOfficeTypedDates.Select(d => ("encrypted/libreoffice.xls", d.Cell, d.Found, d.Reason)),
	];

	/// <summary>The structures where ExcelDataReader reads an encrypted workbook otherwise: none.</summary>
	private static readonly (string File, string Cell, string Found, string Reason)[] StructureDifferences = [];

	/// <summary>
	/// The encrypted workbooks ExcelDataReader 3.9.0 fails on: the exception's type and message, the rows it read whole of the
	/// sheet it failed in (0 at the open), and why.
	/// </summary>
	private static readonly (string File, string Exception, string Message, long Rows, string Reason)[] Failures =
	[
		("encrypted/windows-v4.xlsx", "ExcelDataReader.Exceptions.CompoundDocumentException", "Cyclic sector chain in compound document.", 0, Version4),
	];

	/// <summary>Every encrypted workbook CsvHelper.Excel decrypts, by path relative to the corpus folder.</summary>
	internal static IReadOnlyList<string> Decrypted { get; } = [.. EncryptedFiles.Decrypted.Concat(EncryptedFiles.DecryptedXls).Select(f => f.File).OrderBy(f => f, StringComparer.Ordinal)];

	/// <summary>The encrypted workbooks, as theory data.</summary>
	public static TheoryData<string> Files => new(Decrypted);

	[Fact]
	public void TakesEveryEncryptedWorkbookItDecrypts()
	{
		// 14 .xlsx and an .xlsb, agile and standard, and 9 .xls of binary RC4 and RC4 CryptoAPI: every encrypted workbook of
		// excel-encrypted.json but POI's four packages of other ciphers, chainings and hashes, and XOR obfuscation's .xls.
		Assert.Equal(24, Decrypted.Count);
		Assert.Equal(
			["encrypted/poi-agile-3des.xlsx", "encrypted/poi-agile-cfb.xlsx", "encrypted/poi-agile-md5.xlsx", "encrypted/poi-agile-rc2.xlsx", "encrypted/xor-encryption-abc.xls"],
			EncryptedFiles.All.Select(f => f.File).Except(Decrypted).OrderBy(f => f, StringComparer.Ordinal));
		Assert.All(Differences.Select(d => d.File).Concat(Failures.Select(f => f.File)), f => Assert.Contains(f, Decrypted));
	}

	[Theory]
	[MemberData(nameof(Files))]
	public void MatchesExcelDataReadersValues(string file)
	{
		var ours = CorpusFiles.AsDotNet(file, CorpusFiles.Read(file, out _));
		var theirs = BinaryOracleTests.ReadAsListed(file, Failures, out var cut);

		BinaryOracleTests.AssertListed(file, Differences, BinaryOracleTests.ValueDifferences(ours, theirs, CorpusFiles.Same, cut));
	}

	[Theory]
	[MemberData(nameof(Files))]
	public void MatchesExcelDataReadersStructures(string file)
	{
		if (Failures.Where(f => f.File == file).Select(f => $"{f.Exception}: {f.Message}").SingleOrDefault() is { } failure)
		{
			// It fails at the open, so it has no structures: MatchesExcelDataReadersValues pins where.
			var e = Assert.ThrowsAny<Exception>(() => Oracles.ExcelDataReaderStructure(file));
			Assert.Equal(failure, $"{e.GetType().FullName}: {e.Message}");

			return;
		}

		// Read after the failure's branch, which needs none of it (the review's N8): an agile open spins.
		var ours = CorpusFiles.Structures(file);
		using var workbook = CorpusFiles.OpenWorkbook(file);
		BinaryOracleTests.AssertListed(file, StructureDifferences, BinaryOracleTests.StructureDifferencesOf(workbook, ours, Oracles.ExcelDataReaderStructure(file)));
	}
}
