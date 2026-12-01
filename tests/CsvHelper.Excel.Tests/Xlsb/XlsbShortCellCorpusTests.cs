using System.IO.Compression;
using CsvHelper.Excel.Corpus;
using CsvHelper.Excel.Tests.Corpus;

namespace CsvHelper.Excel.Tests.Xlsb;

/// <summary>
/// Excel's probes of an <c>.xlsb</c>'s short cell records (Phase 10's step 11, decision 32 as built; the corpus's
/// <c>excel/short/</c>) against Excel 365's answers about each. The probes Excel opens read as it reads them: every cell's
/// kind and value, and each short cell's text under <see cref="ExcelText.Formatted"/> (<c>Range.Text</c>), which shows the
/// style its 3 bytes give. Where Excel and LibreOffice read a probe otherwise (a short error of other than 8 bytes, which
/// Excel refuses; record 61, which Excel removes by a repair; a short cell first in its row, which they place apart), the
/// reader refuses it by name, at its row, with the part and the record's offset, and Excel's verdict is pinned.
/// </summary>
public class XlsbShortCellCorpusTests
{
	/// <summary>
	/// The probes Excel opens as they are and the reader reads: each one's source in the corpus, and its short cells (and
	/// the cells around them that show where they landed), whose text is compared.
	/// </summary>
	private static readonly (string File, string Source, string Sheet, string[] Cells)[] ReadProbes =
	[
		("short12-blank", "typed", "Numbers", ["B2"]),
		("short13-rk", "typed", "Numbers", ["B5"]),
		("short15-bool", "typed", "Numbers", ["B30"]),
		("short16-real", "typed", "Numbers", ["B8"]),
		("short17-st", "typed", "Numbers", ["B47"]),
		("short18-isst", "typed", "Numbers", ["B46"]),
		("full06-st", "typed", "Numbers", ["B47"]),
		("full62-rstring", "typed", "Numbers", ["B49"]),
		("short14-len8-value", "typed", "Numbers", ["B37"]),
		("short14-len8-last", "typed", "Numbers", ["B37"]),
		("gap", "typed", "Formulas", ["F1", "K1"]),
		("run-values", "messy", "Report", ["C5", "D5", "E5", "F5"]),
		("run-blanks", "messy", "Report", ["C12", "D12", "E12", "F12"]),
		("after-formula", "text", "Text", ["B1", "C1"]),
	];

	/// <summary>
	/// The probes the reader refuses by name: the sheet and its part, the row, the record's type and what the message says,
	/// and Excel's verdict on the file.
	/// </summary>
	private static readonly (string File, string Sheet, string Part, int Row, int Type, string Detail, string Verdict)[] RefusedProbes =
	[
		("short14-error", "Numbers", "xl/worksheets/sheet2.bin", 31, Biff12Type.ShortError, "its record of type 14 (BrtShortError) has 5 bytes, where Excel reads only 8", "refused"),
		("short14-len9", "Numbers", "xl/worksheets/sheet2.bin", 37, Biff12Type.ShortError, "its record of type 14 has 9 bytes, more than the 8 that type can have", "refused"),
		(
			"short61-rstring", "Numbers", "xl/worksheets/sheet2.bin", 49, Biff12Type.ShortRichString,
			"its record of type 61 (BrtShortRString), which Excel removes as damage and LibreOffice reads as a rich string without its column, isn't read", "repaired"
		),
		("rowstart-only", "Report", "xl/worksheets/sheet1.bin", 2, Biff12Type.ShortIsst, RowStart(18, "BrtShortIsst"), "opens"),
		("rowstart-pair", "Numbers", "xl/worksheets/sheet2.bin", 3, Biff12Type.ShortIsst, RowStart(18, "BrtShortIsst"), "opens"),
	];

	/// <summary>The cells where Excel reads each source otherwise than CsvHelper.Excel, which its probes keep (<see cref="XlsbCorpusTests"/>'s).</summary>
	private static readonly (string Source, string Cell, string Reason)[] SourceDifferences =
	[
		("typed", "Dates!B100", ExcelAnswersTests.PastTheLastDay),
		("typed", "Numbers!B45", ExcelAnswersTests.NewerErrors),
	];

	/// <summary>The probes the reader reads.</summary>
	public static IEnumerable<object[]> Read => ReadProbes.Select(p => new object[] { p.File });

	/// <summary>The probes the reader refuses.</summary>
	public static IEnumerable<object[]> Refused => RefusedProbes.Select(p => new object[] { p.File });

	[Fact]
	public void TheProbesAreTheCorpus()
	{
		// Every probe in excel/short/ is read or refused here, each with Excel's answers.
		var files = CorpusFiles.Files.Where(CorpusSets.IsShortProbe).Where(f => f.EndsWith(".xlsb", StringComparison.Ordinal)).Select(f => Path.GetFileNameWithoutExtension(f));

		Assert.Equal(ReadProbes.Select(p => p.File).Concat(RefusedProbes.Select(p => p.File)).OrderBy(f => f, StringComparer.Ordinal), files.OrderBy(f => f, StringComparer.Ordinal));
	}

	[Theory]
	[MemberData(nameof(Read))]
	public void ReadsEveryCellAsExcelDoes(string name)
	{
		var (file, source, sheet, cells) = ReadProbes.Single(p => p.File == name);
		var path = CorpusSets.ShortProbes + file + ".xlsb";
		var answers = ExcelAnswers.Load(path)!;
		Assert.False(answers.Refused);
		Assert.Empty(answers.Repaired);

		// Every cell of every sheet, as Excel reads it, but where it reads the source otherwise too.
		var differences = SourceDifferences.Where(d => d.Source == source).Select(d => (path, d.Cell, d.Reason)).ToList();
		ExcelAnswersTests.AssertReadsAsExcelDoes(path, fastCells: true, readsFormulas: false, differences);

		// The short cells' text, which their styles' formats give (an empty cell shows nothing).
		var shown = Shown(path, sheet, cells.Select(Position));
		foreach (var cell in cells)
		{
			var expected = answers.Sheets[sheet].TryGetValue(Position(cell), out var answer) ? answer.Text : "";
			Assert.True(expected == shown[Position(cell)], $"{path} {sheet}!{cell}: ours {shown[Position(cell)]}, Excel {expected}");
		}
	}

	[Theory]
	[MemberData(nameof(Refused))]
	public void RefusesByNameWhatExcelAndLibreOfficeReadOtherwise(string name)
	{
		var (file, sheet, part, row, type, detail, verdict) = RefusedProbes.Single(p => p.File == name);
		var path = CorpusSets.ShortProbes + file + ".xlsb";
		var answers = ExcelAnswers.Load(path)!;
		Assert.Equal(verdict, answers.Refused ? "refused" : answers.Repaired.Count > 0 ? "repaired" : "opens");

		// The workbook opens; its sheet's read stops at the record, the row named.
		var offset = XlsbSheetScannerTests.Records(Part(path, part)).First(r => r.Type == type).Start;
		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(path));
		using var reader = workbook.OpenReader(new ExcelReaderOptions { Sheet = sheet, Csv = new CsvReaderOptions { HasHeader = false } });
		var e = Assert.Throws<CsvFormatException>(() =>
		{
			while (reader.Read())
			{
			}
		});

		Assert.Equal($"Row {sheet}!{row}:{row} can't be read at byte {offset} of {part}: {detail}.", e.Message);
		Assert.Equal($"{sheet}!{row}:{row}", e.Location);
		Assert.Equal(row, e.LineNumber);
	}

	/// <summary>The detail of a short cell first in its row.</summary>
	/// <param name="type">The record's type.</param>
	/// <param name="record">The record's name.</param>
	/// <returns>The detail.</returns>
	private static string RowStart(int type, string record) =>
		$"its record of type {type} ({record}), a cell without its column, is the row's first cell, which Excel places after the row's first span and LibreOffice in column B: it isn't read";

	/// <summary>A cell's row from 1 and column from 0, from its reference, such as <c>B5</c>.</summary>
	/// <param name="cell">The reference.</param>
	/// <returns>The position.</returns>
	private static (long Row, int Column) Position(string cell)
	{
		var letters = cell.TakeWhile(char.IsLetter).Count();
		var column = cell.Take(letters).Aggregate(0, (n, c) => (n * 26) + (c - 'A' + 1)) - 1;

		return (long.Parse(cell.Substring(letters), System.Globalization.CultureInfo.InvariantCulture), column);
	}

	/// <summary>Reads cells of a sheet under <see cref="ExcelText.Formatted"/>.</summary>
	/// <param name="path">The workbook, in the corpus.</param>
	/// <param name="sheet">The sheet.</param>
	/// <param name="cells">The cells.</param>
	/// <returns>Each cell's text, empty for an empty cell.</returns>
	private static Dictionary<(long Row, int Column), string> Shown(string path, string sheet, IEnumerable<(long Row, int Column)> cells)
	{
		var wanted = cells.ToList();
		var shown = wanted.ToDictionary(c => c, _ => "");
		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(path));
		using var reader = workbook.OpenReader(new ExcelReaderOptions { Sheet = sheet, Text = ExcelText.Formatted, Csv = new CsvReaderOptions { HasHeader = false } });
		while (reader.Read())
		{
			foreach (var cell in wanted.Where(c => c.Row == reader.LineNumber && c.Column < reader.FieldCount))
			{
				shown[cell] = reader.GetString(cell.Column) ?? "";
			}
		}

		return shown;
	}

	/// <summary>A part of a corpus workbook.</summary>
	/// <param name="path">The workbook, in the corpus.</param>
	/// <param name="part">The part's name.</param>
	/// <returns>Its bytes.</returns>
	private static byte[] Part(string path, string part)
	{
		using var zip = new ZipArchive(File.OpenRead(CorpusFiles.PathOf(path)), ZipArchiveMode.Read);
		using var stream = zip.GetEntry(part)!.Open();
		using var bytes = new MemoryStream();
		stream.CopyTo(bytes);

		return bytes.ToArray();
	}
}
