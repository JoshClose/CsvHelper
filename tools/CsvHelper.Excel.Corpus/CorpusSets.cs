using System;
using System.Linq;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Which of the corpus's files belong to which set, by path relative to the corpus folder with <c>/</c> between folders.
/// The tool's <c>oracle</c> and <c>exports</c> answer a set at a time, and the tests link this file, so that the
/// workbooks they read are the tool's (<c>Corpus/CorpusFiles.cs</c>). Nothing here reads a file.
/// </summary>
internal static class CorpusSets
{
	/// <summary>
	/// The plain twins of Excel's probes, saved from the workbooks the <c>excel-binary</c> and <c>excel-probes</c> commands
	/// build beside their <c>.xlsb</c> and <c>.xls</c> (the built-in names' probe, and Excel's <c>.xlsx</c> saves of its
	/// patched copies, which show how Excel reads every built-in code and text; session K2's catalog and fidelity probe, and
	/// Excel's <c>.xlsx</c> saves of their patched copies), and POI's tiny workbook, which
	/// <c>encrypted/poi-tiny-agile.xlsx</c> encrypts. They are the formats set's, not corpus workbooks: the later steps read
	/// them against their binary and encrypted copies, and their ranged built-in names, structured references and formulas
	/// without values would fail the corpus's theories (Phase 10's plan of steps 14 to 21, recommendation 5).
	/// </summary>
	public static readonly string[] Twins =
	[
		"excel/builtin-codes-more.xlsx", "excel/builtin-codes.xlsx", "excel/builtin-names.xlsx", "excel/builtin-texts-more.xlsx", "excel/builtin-texts.xlsx",
		"excel/catalog.xlsx", "excel/dialog.xlsm", "excel/digits-xls.xlsx", "excel/digits-xlsb.xlsx", "excel/errors.xlsx", "excel/fidelity.xlsx", "excel/fill.xlsx",
		"excel/hidden.xlsx", "excel/text.xlsx", "poi/tiny.xlsx",
	];

	/// <summary>
	/// Session K2's binary workbooks whose only oracle is Excel's answers, which the other readers' oracles over the plain
	/// binaries (step 17a's) leave out, as they leave out the short records' probes: the catalog, whose formulas Excel never
	/// computed and LibreOffice computes on each conversion, <c>NOW()</c> and <c>RAND()</c> among them, so that no difference
	/// of LibreOffice's could be listed; and the 12 copies the tool rewrote with what Excel never writes: six of one value
	/// each (Excel reads the NaN and either infinity as <c>#NUM!</c> and the error byte 0x01 as <c>#VALUE!</c>, and refuses
	/// the files of 0x2C and 0xFF), two of a code page, two of rows' records and two of numbers of 17 digits. The tests'
	/// <c>AnswersOnlyTests</c> and <c>GuideAnswersTests</c> read each against Excel's answers.
	/// </summary>
	public static readonly string[] AnswersOnly =
	[
		"excel/catalog.xls", "excel/catalog.xlsb", "excel/digits-xls.xls", "excel/digits-xlsb.xlsb", "excel/guide-cp1200.xls", "excel/guide-cp1252.xls",
		"excel/guide-error01.xls", "excel/guide-error2c.xls", "excel/guide-errorff.xls", "excel/guide-infinity.xls", "excel/guide-minus-infinity.xls",
		"excel/guide-nan.xls", "excel/guide-rowafter.xls", "excel/guide-rowbit15.xls",
	];

	/// <summary>
	/// The benchmarks' cross-checks, of 42,000 text cells, 12,000 typed cells and the report's 6,800 cells: corpus workbooks
	/// the tests read, which Excel isn't asked about.
	/// </summary>
	public static readonly string[] CrossChecks = ["excel/orders-1000.xlsx", "excel/packageassets-1695.xlsx", "excel/packageassets-report-250.xlsx"];

	/// <summary>
	/// The folder of Excel's probes of an <c>.xlsb</c>'s short cell records (Phase 10's step 11, 2026-11-30): Excel's own
	/// <c>.xlsb</c> files with cell records rewritten short, of the formats set. Excel is asked to read them
	/// (<c>oracle</c>) but not to export them: it refuses or repairs some, and the others differ from their sources in a
	/// cell or a few.
	/// </summary>
	public const string ShortProbes = "excel/short/";

	/// <summary>The extensions of the Office Open XML workbooks the corpus holds.</summary>
	private static readonly string[] OpenXml = [".xlsx", ".xlsm", ".xltx"];

	/// <summary>The extensions of the binary workbooks the corpus holds.</summary>
	private static readonly string[] Binary = [".xlsb", ".xls"];

	/// <summary>
	/// Whether a file is a corpus workbook, which CsvHelper.Excel reads and the tests compare with every oracle: an
	/// <c>.xlsx</c>, <c>.xlsm</c> or <c>.xltx</c> but the encrypted ones (<c>excel/encrypted.xlsx</c> and
	/// <c>encrypted/</c>), the twins, the written set's (<c>excel-written/</c>) and the display set (<c>display/</c>).
	/// </summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>Whether it is one.</returns>
	public static bool IsCorpusWorkbook(string file) =>
		HasExtension(file, OpenXml)
		&& file != "excel/encrypted.xlsx"
		&& !file.StartsWith("encrypted/", StringComparison.Ordinal)
		&& !file.StartsWith("excel-written/", StringComparison.Ordinal)
		&& !file.StartsWith("display/", StringComparison.Ordinal)
		&& !Twins.Contains(file, StringComparer.Ordinal);

	/// <summary>
	/// Whether a file is a corpus workbook Excel is asked about (<c>oracle --set corpus</c>, <c>exports --set corpus</c>):
	/// one of <see cref="IsCorpusWorkbook"/> but the benchmarks' cross-checks.
	/// </summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>Whether it is one.</returns>
	public static bool IsAnsweredCorpusWorkbook(string file) => IsCorpusWorkbook(file) && !CrossChecks.Contains(file, StringComparer.Ordinal);

	/// <summary>
	/// Whether a file is of Phase 10's other formats (<c>oracle --set formats</c>, <c>exports --set formats</c>): an
	/// <c>.xlsb</c> or <c>.xls</c> outside the display set, an encrypted workbook (<c>excel/encrypted.xlsx</c> and
	/// <c>encrypted/</c>), or a twin.
	/// </summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>Whether it is one.</returns>
	public static bool IsFormatsWorkbook(string file) =>
		(HasExtension(file, Binary) && !file.StartsWith("display/", StringComparison.Ordinal))
		|| file == "excel/encrypted.xlsx"
		|| (file.StartsWith("encrypted/", StringComparison.Ordinal) && HasExtension(file, OpenXml.Concat(Binary).ToArray()))
		|| Twins.Contains(file, StringComparer.Ordinal);

	/// <summary>Whether a file is one of the short cell records' probes (<see cref="ShortProbes"/>), which Excel doesn't export.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>Whether it is one.</returns>
	public static bool IsShortProbe(string file) => file.StartsWith(ShortProbes, StringComparison.Ordinal);

	/// <summary>
	/// Whether a file is a plain binary workbook: an <c>.xlsb</c> or <c>.xls</c> outside the display set (<c>display/</c>),
	/// the encrypted workbooks (<c>encrypted/</c>), the short records' probes and <see cref="AnswersOnly"/>, whose only oracle
	/// is Excel's answers. The other readers' oracles read them (Phase 10's step 17a), and so do the corpus-wide theories
	/// (<see cref="IsReadableBinary"/>).
	/// </summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>Whether it is one.</returns>
	public static bool IsPlainBinary(string file) =>
		HasExtension(file, Binary)
		&& !file.StartsWith("display/", StringComparison.Ordinal)
		&& !file.StartsWith("encrypted/", StringComparison.Ordinal)
		&& !IsShortProbe(file)
		&& !AnswersOnly.Contains(file, StringComparer.Ordinal);

	/// <summary>
	/// Whether a file is a binary workbook the corpus-wide theories read beside the corpus workbooks (Phase 10's step 17b, the
	/// plan of steps 14 to 21, recommendation 39): a plain binary workbook (<see cref="IsPlainBinary"/>), or an encrypted
	/// <c>.xls</c> that CsvHelper.Excel decrypts, read with the password <see cref="Encrypted"/> records (binary RC4 or RC4
	/// CryptoAPI: every one but XOR obfuscation's). Not the encrypted packages, the <c>.xlsb</c> among them, whose agile opens
	/// spin 100,000 hashes each: they stay in the encryption's own suites.
	/// </summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>Whether it is one.</returns>
	public static bool IsReadableBinary(string file) =>
		IsPlainBinary(file)
		|| (file.StartsWith("encrypted/", StringComparison.Ordinal)
			&& HasExtension(file, [".xls"])
			&& Encrypted.Find(file) is { } encrypted
			&& !encrypted.Encryption.StartsWith("XOR", StringComparison.Ordinal));

	/// <summary>Whether a file's name ends in one of the extensions, ignoring case.</summary>
	/// <param name="file">The file.</param>
	/// <param name="extensions">The extensions, each with its dot.</param>
	/// <returns>Whether it does.</returns>
	private static bool HasExtension(string file, string[] extensions) => extensions.Any(e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase));
}
