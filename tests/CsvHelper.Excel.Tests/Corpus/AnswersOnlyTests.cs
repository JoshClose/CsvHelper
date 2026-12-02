using CsvHelper.Excel.Corpus;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// Session K2's binary workbooks whose only oracle is Excel's answers (<c>CorpusSets.AnswersOnly</c>, which step 17a's
/// other readers leave out): CsvHelper.Excel reads each cell, hidden row and column and merged range as Excel's answer
/// has it, but the differences listed. The three copies of an error byte outside the table, which CsvHelper.Excel refuses
/// (decision 29), are <see cref="GuideAnswersTests"/>'s, which pins each refusal beside Excel's answer; so are the late
/// <c>Row</c> records' copy's hidden rows, which CsvHelper.Excel refuses to skip at the first late record that changes
/// a row's hidden state, its cells read here as Excel's (the user's decision of 2026-12-01).
/// </summary>
public class AnswersOnlyTests
{
	/// <summary>The copies whose cells CsvHelper.Excel refuses, by decision 29: <see cref="GuideAnswersTests"/>'s.</summary>
	private static readonly string[] Refused = ["excel/guide-error01.xls", "excel/guide-error2c.xls", "excel/guide-errorff.xls"];

	/// <summary>The copy whose hidden rows CsvHelper.Excel refuses to skip at a late <c>Row</c> record: <see cref="GuideAnswersTests"/>'s.</summary>
	private const string RowAfter = "excel/guide-rowafter.xls";

	/// <summary>
	/// The cells where CsvHelper.Excel reads a file of <c>CorpusSets.AnswersOnly</c> otherwise than Excel, and why: the
	/// subnormal's value, and, since step 15b reads the binaries' formulas, the formulas the 17-digit copies share with the
	/// fidelity probe they were made from, whose differences the corpus tests list.
	/// </summary>
	internal static readonly (string File, string Cell, string Reason)[] Differences =
	[
		("excel/digits-xlsb.xlsb", "Digits!A5", "the smallest subnormal (5E-324), stored as a formula's value: Excel's .xlsb reader shows 0, its .xls reader keeps it (digits-xls.xls); CsvHelper.Excel keeps the stored value in both (the user's decision of 2026-12-01)"),
		.. Xlsb.XlsbCorpusTests.Differences.Where(d => d.File == "excel/fidelity.xlsb").Select(d => ("excel/digits-xlsb.xlsb", d.Cell, d.Reason)),
		.. Xls.XlsCorpusTests.Differences.Where(d => d.File == "excel/fidelity.xls").Select(d => ("excel/digits-xls.xls", d.Cell, d.Reason)),
	];

	/// <summary>Every file of <c>CorpusSets.AnswersOnly</c> but <see cref="Refused"/>'s, with the scanner's fast path on and off.</summary>
	public static TheoryData<string, bool> Readable => Data(CorpusSets.AnswersOnly.Where(f => !Refused.Contains(f, StringComparer.Ordinal)).SelectMany(f => new[] { (f, true), (f, false) }));

	/// <summary>Every file of <c>CorpusSets.AnswersOnly</c> but <see cref="Refused"/>'s and <see cref="RowAfter"/>.</summary>
	public static TheoryData<string> Structured => new(CorpusSets.AnswersOnly.Where(f => !Refused.Contains(f, StringComparer.Ordinal) && f != RowAfter));

	[Fact]
	public void TakesEveryAnswersOnlyFile()
	{
		Assert.All(Refused, f => Assert.Contains(f, CorpusSets.AnswersOnly));
		Assert.Contains(RowAfter, CorpusSets.AnswersOnly);
		Assert.Equal(11, ((IEnumerable<object[]>)Readable).Count() / 2);
		Assert.All(Differences, d => Assert.Contains(d.File, CorpusSets.AnswersOnly));
	}

	[Theory]
	[MemberData(nameof(Readable))]
	public void ReadsEveryCellAsExcelDoes(string file, bool fastCells) => ExcelAnswersTests.AssertReadsAsExcelDoes(file, fastCells, readsFormulas: true, Differences);

	[Theory]
	[MemberData(nameof(Structured))]
	public void ReadsTheHiddenRowsAndColumnsAsExcelDoes(string file) => new StructureAnswersTests().ReadsTheHiddenRowsAndColumnsAsExcelDoes(file);

	[Theory]
	[MemberData(nameof(Structured))]
	public void ReadsTheMergedRangesAsExcelDoes(string file) => new StructureAnswersTests().ReadsTheMergedRangesAsExcelDoes(file);

	/// <summary>Theory data of pairs.</summary>
	/// <param name="rows">The pairs.</param>
	/// <returns>The data.</returns>
	private static TheoryData<string, bool> Data(IEnumerable<(string File, bool FastCells)> rows)
	{
		var data = new TheoryData<string, bool>();
		foreach (var (file, fastCells) in rows)
		{
			data.Add(file, fastCells);
		}

		return data;
	}
}
