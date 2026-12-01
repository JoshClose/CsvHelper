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
	/// patched copies, which show how Excel reads every built-in code and text), and POI's tiny workbook, which
	/// <c>encrypted/poi-tiny-agile.xlsx</c> encrypts. They are the formats set's, not corpus workbooks: the later steps read
	/// them against their binary and encrypted copies, and their ranged built-in names would fail the corpus's metadata
	/// tests (Phase 10's plan of steps 14 to 21, recommendation 5).
	/// </summary>
	public static readonly string[] Twins =
	[
		"excel/builtin-codes.xlsx", "excel/builtin-names.xlsx", "excel/builtin-texts.xlsx", "excel/dialog.xlsm", "excel/errors.xlsx", "excel/fill.xlsx", "excel/hidden.xlsx",
		"excel/text.xlsx", "poi/tiny.xlsx",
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

	/// <summary>Whether a file's name ends in one of the extensions, ignoring case.</summary>
	/// <param name="file">The file.</param>
	/// <param name="extensions">The extensions, each with its dot.</param>
	/// <returns>Whether it does.</returns>
	private static bool HasExtension(string file, string[] extensions) => extensions.Any(e => file.EndsWith(e, StringComparison.OrdinalIgnoreCase));
}
