using CsvHelper.Excel.Corpus;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// The corpus's plain binary workbooks read by CsvHelper.Excel and by ExcelDataReader 3.9.0, cell by cell and structure by
/// structure, as <see cref="OracleTests"/> reads the <c>.xlsx</c> (Phase 10's step 17a, recommendations 37 and 38 of the
/// plan of steps 14 to 21): every <c>.xlsb</c> and <c>.xls</c> but the display set's copies, the encrypted workbooks and
/// the short records' probes. The sheets are compared both ways: a worksheet CsvHelper.Excel reads that ExcelDataReader
/// lacks, and a sheet ExcelDataReader reads something of that CsvHelper.Excel doesn't read, are differences. ExcelDataReader
/// must agree with CsvHelper.Excel but in the lines listed here, each a sheet or a cell with what both read there and why,
/// and fail as listed on the workbooks it can't read; Excel's own answers (<see cref="ExcelAnswersTests"/>) side with
/// CsvHelper.Excel in each listed cell, unless the binary corpus classes list it too.
/// </summary>
public class BinaryOracleTests
{
	/// <summary>ExcelDataReader decodes an <c>.xlsb</c> string's <c>_xHHHH_</c> as an <c>.xlsx</c>'s escape.</summary>
	private const string XlsbEscapes = "ExcelDataReader's .xlsb reader decodes _x0041_ in a string to A, as an .xlsx's escape; an .xlsb's strings have no escapes, and Excel shows _x0041_";

	/// <summary>ExcelDataReader fails on Windows' version 4 <c>.xls</c>.</summary>
	private const string Version4 =
		"ExcelDataReader 3.9.0 fails at the open on windows/legacy-v4.xls, the corpus's one version 4 .xls (4,096-byte sectors); it reads the same streams in Excel's version 3 file (excel/legacy.xls), and olefile, Excel and CsvHelper.Excel read both";

	/// <summary>The typed workbook's "Dates" cells where ExcelDataReader differs in the 1900 date system, for every producer, as in the <c>.xlsx</c>: each cell, what both read, and why.</summary>
	private static readonly (string Cell, string Found, string Reason)[] TypedDates =
	[
		("Dates!B67", "ours DateNumber:2024-01-15T12:00:00.000, theirs Number:45306.5", OracleTests.FormatSections),
		("Dates!B68", "ours DateNumber:2024-01-15T12:00:00.000, theirs Duration:45306.12:00:00", OracleTests.FormatSections),
		("Dates!B75", "ours Number:45306.5, theirs DateNumber:2024-01-15T12:00:00.000", OracleTests.FormatSections),
		("Dates!B95", "ours DateNumber:60, theirs DateNumber:1900-02-28T00:00:00.000", OracleTests.SerialSixty),
		("Dates!B96", "ours DateNumber:60.5, theirs DateNumber:1900-02-28T12:00:00.000", OracleTests.SerialSixty),
		("Dates!B100", "ours DateNumber:2958466, theirs Number:2958466", OracleTests.PastTheLastDay),
		("Dates!B101", "ours DateNumber:-1, theirs DateNumber:1899-12-29T00:00:00.000", OracleTests.NegativeSerials),
	];

	/// <summary>The 1904 typed workbook's "Dates" cells where ExcelDataReader differs, as in the <c>.xlsx</c>: each cell, what both read, and why.</summary>
	private static readonly (string Cell, string Found, string Reason)[] TypedDates1904 =
	[
		("Dates!B67", "ours DateNumber:2028-01-16T12:00:00.000, theirs Number:45306.5", OracleTests.FormatSections),
		("Dates!B68", "ours DateNumber:2028-01-16T12:00:00.000, theirs Duration:45306.12:00:00", OracleTests.FormatSections),
		("Dates!B75", "ours Number:45306.5, theirs DateNumber:2028-01-16T12:00:00.000", OracleTests.FormatSections),
		("Dates!B98", "ours DateNumber:2958465, theirs Number:2958465", OracleTests.PastTheLastDay),
		("Dates!B99", "ours DateNumber:2958465.99999999, theirs Number:2958465.99999999", OracleTests.PastTheLastDay),
		("Dates!B100", "ours DateNumber:2958466, theirs Number:2958466", OracleTests.PastTheLastDay),
		("Dates!B101", "ours DateNumber:-1, theirs DateNumber:1903-12-31T00:00:00.000", OracleTests.NegativeSerials),
	];

	/// <summary>The cells where ExcelDataReader reads a plain binary workbook otherwise: each cell, what both read, and why.</summary>
	private static readonly (string File, string Cell, string Found, string Reason)[] Differences =
	[
		("excel/binary.xlsb", "Data!B20", "ours Text:_x0041_, theirs Text:A", XlsbEscapes),
		.. new[] { "excel/typed.xlsb", "excel/typed.xls", "poi/typed.xls" }.SelectMany(f => TypedDates.Select(d => (f, d.Cell, d.Found, d.Reason))),
		.. TypedDates.Where(d => d.Cell != "Dates!B68").Select(d => ("libreoffice/typed.xls", d.Cell, d.Found, d.Reason)),
		("poi/typed.xls", "Dates!B41", "ours DateNumber:2024-01-15T12:00:00.000, theirs Duration:45306.12:00:00", OracleTests.IdsSeventyNineAndEighty),
		("poi/typed.xls", "Dates!B42", "ours Duration:1.12:00:00, theirs DateNumber:1900-01-01T12:00:00.000", OracleTests.IdsSeventyNineAndEighty),
		.. new[] { "excel/typed-1904.xlsb", "excel/typed-1904.xls" }.SelectMany(f => TypedDates1904.Select(d => (f, d.Cell, d.Found, d.Reason))),
	];

	/// <summary>The structures where ExcelDataReader reads a plain binary workbook otherwise: none.</summary>
	private static readonly (string File, string Cell, string Found, string Reason)[] StructureDifferences = [];

	/// <summary>
	/// The plain binary workbooks ExcelDataReader 3.9.0 fails on: the exception's type and message, the rows it read whole of
	/// the sheet it failed in (0 at the open), and why.
	/// </summary>
	private static readonly (string File, string Exception, string Message, long Rows, string Reason)[] Failures =
	[
		("windows/legacy-v4.xls", "ExcelDataReader.Exceptions.CompoundDocumentException", "Cyclic sector chain in compound document.", 0, Version4),
	];

	/// <summary>The corpus's plain binary workbooks, by path relative to the corpus folder.</summary>
	internal static IReadOnlyList<string> PlainBinaries { get; } = [.. CorpusFiles.Files.Where(IsPlainBinary)];

	/// <summary>The plain binary workbooks, as theory data.</summary>
	public static TheoryData<string> Files => new(PlainBinaries);

	[Fact]
	public void TakesEveryPlainBinaryWorkbook()
	{
		// Excel's nine .xlsb and eighteen .xls of three writers and Windows' compound file, session K1's built-in names (two
		// .xlsb and two .xls), whose cells read alike whatever their names say, and session K2's fidelity probe, names probe
		// and guide.xls (two .xlsb and three .xls), with no difference to list; K2's other binaries are CorpusSets.AnswersOnly.
		Assert.Equal(13, PlainBinaries.Count(f => f.EndsWith(".xlsb", StringComparison.Ordinal)));
		Assert.Equal(23, PlainBinaries.Count(f => f.EndsWith(".xls", StringComparison.Ordinal)));
		Assert.All(PlainBinaries, f => Assert.Equal(f.EndsWith(".xlsb", StringComparison.Ordinal) ? ExcelFileFormat.Xlsb : ExcelFileFormat.Xls, Format(f)));
		Assert.All(Differences.Select(d => d.File).Concat(Failures.Select(f => f.File)), f => Assert.Contains(f, PlainBinaries));

		// A workbook not listed as one ExcelDataReader fails on is read whole and compared, never taken for one.
		ReadAsListed("excel/legacy.xls", Failures, out var cut);
		Assert.Null(cut);
	}

	[Fact]
	public void ComparesTheSheetsBothWays()
	{
		// basic.xls's Data dropped by CsvHelper.Excel, or by ExcelDataReader: each a difference, of the values and of the
		// structures.
		var file = "excel/basic.xls";
		var ours = CorpusFiles.AsDotNet(file, CorpusFiles.Read(file, out _));
		var theirs = Oracles.ExcelDataReader(file);
		Assert.Empty(ValueDifferences(ours, theirs, CorpusFiles.Same));
		Assert.Equal(["Data!: ours none, theirs a sheet with values"], ValueDifferences(Without(ours, "Data"), theirs, CorpusFiles.Same));
		Assert.Equal(["Data!: ours a worksheet, theirs none"], ValueDifferences(ours, Without(theirs, "Data"), CorpusFiles.Same));

		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(file));
		var structures = CorpusFiles.Structures(file);
		var oracle = Oracles.ExcelDataReaderStructure(file);
		var rows = oracle.Rows["Data"];
		Assert.True(rows > 0);
		Assert.Empty(StructureDifferencesOf(workbook, structures, oracle));
		Assert.Equal([$"Data!: ours none, theirs a sheet of {rows} rows"], StructureDifferencesOf(workbook, structures.Where(s => s.Key != "Data").ToDictionary(s => s.Key, s => s.Value), oracle));
		oracle.Merged.Remove("Data");
		oracle.HiddenRows.Remove("Data");
		oracle.Rows.Remove("Data");
		Assert.Equal(["Data!: ours a worksheet, theirs none"], StructureDifferencesOf(workbook, structures, oracle));
	}

	[Fact]
	public void PinsWhatEachReaderGaveAtAListedCell()
	{
		// A listed line is a cell and what both readers gave there: another difference at the cell, or none, fails.
		(string File, string Cell, string Found, string Reason)[] listed = [("f.xls", "Data!B8", "ours Bool:1, theirs Number:1", "a reason")];
		AssertListed("f.xls", listed, ["Data!B8: ours Bool:1, theirs Number:1"]);
		Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertListed("f.xls", listed, ["Data!B8: ours Bool:0, theirs Number:1"]));
		Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertListed("f.xls", listed, []));
		Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertListed("f.xls", [], ["Data!B8: ours Bool:1, theirs Number:1"]));
	}

	[Theory]
	[MemberData(nameof(Files))]
	public void MatchesExcelDataReadersValues(string file)
	{
		var ours = CorpusFiles.AsDotNet(file, CorpusFiles.Read(file, out _));
		var theirs = ReadAsListed(file, Failures, out var cut);

		AssertListed(file, Differences, ValueDifferences(ours, theirs, CorpusFiles.Same, cut));
	}

	[Theory]
	[MemberData(nameof(Files))]
	public void MatchesExcelDataReadersStructures(string file)
	{
		var ours = CorpusFiles.Structures(file);
		if (Failures.Where(f => f.File == file).Select(f => $"{f.Exception}: {f.Message}").SingleOrDefault() is { } failure)
		{
			// It fails at the open, so it has no structures: MatchesExcelDataReadersValues pins where.
			var e = Assert.ThrowsAny<Exception>(() => Oracles.ExcelDataReaderStructure(file));
			Assert.Equal(failure, $"{e.GetType().FullName}: {e.Message}");

			return;
		}

		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(file));
		AssertListed(file, StructureDifferences, StructureDifferencesOf(workbook, ours, Oracles.ExcelDataReaderStructure(file)));
	}

	/// <summary>
	/// Reads a workbook with ExcelDataReader up to the first exception it throws (<see cref="Oracles.ExcelDataReaderUntilFailure"/>),
	/// and checks that it fails as listed, or not at all when the workbook isn't listed: the exception's type and message, and
	/// the rows it read whole of the sheet it failed in.
	/// </summary>
	/// <param name="file">The workbook, relative to the corpus folder.</param>
	/// <param name="failures">The workbooks ExcelDataReader fails on, with the exception's type and message and the rows it read.</param>
	/// <param name="cut">Where ExcelDataReader stopped, the sheet it failed in (or nothing, at the open) and the rows it read whole of it; <see langword="null"/> when it read the whole workbook.</param>
	/// <returns>The cells ExcelDataReader read.</returns>
	internal static SheetCells ReadAsListed(string file, (string File, string Exception, string Message, long Rows, string Reason)[] failures, out (string Sheet, long Rows)? cut)
	{
		var theirs = Oracles.ExcelDataReaderUntilFailure(file, out var failure, out var sheet, out var rows);
		var listed = failures.Where(f => f.File == file).ToList();
		if (listed.Count == 0)
		{
			Assert.True(failure is null, $"{file}: ExcelDataReader failed after {rows} rows of {sheet}: {failure}");
			cut = null;

			return theirs;
		}

		var (_, exception, message, expectedRows, _) = listed.Single();
		Assert.True(failure is not null, $"{file}: ExcelDataReader read the whole workbook, listed as failing with {exception}");
		Assert.Equal($"{exception}: {message} after {expectedRows} rows", $"{failure!.GetType().FullName}: {failure.Message} after {rows} rows");
		cut = (sheet ?? "", rows);

		return theirs;
	}

	/// <summary>
	/// The differences between CsvHelper.Excel's cells and an oracle's, one line each, its sheet or cell first: a worksheet
	/// CsvHelper.Excel reads that the oracle doesn't have; a sheet the oracle has with values that CsvHelper.Excel doesn't
	/// read; and each cell where they differ, in the sheets both have. After the oracle failed (<paramref name="cut"/>), the
	/// sheets it didn't reach aren't compared, nor the rows past those it read of the sheet it failed in.
	/// </summary>
	/// <param name="ours">CsvHelper.Excel's cells.</param>
	/// <param name="theirs">The oracle's cells.</param>
	/// <param name="same">Whether the oracle's value of a cell is CsvHelper.Excel's: the first argument ours, the second theirs.</param>
	/// <param name="cut">Where the oracle stopped, as <see cref="ReadAsListed"/> gives it, or <see langword="null"/> when it read the whole workbook.</param>
	/// <returns>The differences, such as <c>Data!B3: ours Number:42, theirs Text:42</c>.</returns>
	internal static List<string> ValueDifferences(SheetCells ours, SheetCells theirs, Func<CellValue, CellValue, bool> same, (string Sheet, long Rows)? cut = null)
	{
		var differences = new List<string>();
		if (cut is null)
		{
			differences.AddRange(ours.Keys.Where(s => !theirs.ContainsKey(s)).OrderBy(s => s, StringComparer.Ordinal).Select(s => $"{new SheetLocation(s).QuotedName}!: ours a worksheet, theirs none"));
		}

		differences.AddRange(theirs.Where(s => !ours.ContainsKey(s.Key) && s.Value.Count > 0).Select(s => s.Key).OrderBy(s => s, StringComparer.Ordinal)
			.Select(s => $"{new SheetLocation(s).QuotedName}!: ours none, theirs a sheet with values"));
		foreach (var sheet in ours.Keys.Where(theirs.ContainsKey).OrderBy(s => s, StringComparer.Ordinal))
		{
			var location = new SheetLocation(sheet);
			var mine = ours[sheet];
			var other = theirs[sheet];
			var last = cut is { } stop && stop.Sheet == sheet ? stop.Rows : long.MaxValue;
			foreach (var key in mine.Keys.Union(other.Keys).Where(k => k.Row <= last).OrderBy(k => k.Row).ThenBy(k => k.Column))
			{
				var hasMine = mine.TryGetValue(key, out var x);
				var hasOther = other.TryGetValue(key, out var y);
				if (hasMine && hasOther && same(x, y))
				{
					continue;
				}

				differences.Add($"{location.Cell(key.Column, key.Row)}: ours {(hasMine ? x.ToString() : "valueless")}, theirs {(hasOther ? y.ToString() : "valueless")}");
			}
		}

		return differences;
	}

	/// <summary>
	/// Checks that an oracle differs from CsvHelper.Excel in exactly the lines listed for a file: each a sheet or a cell and
	/// what both read there, so that another difference at a listed cell fails as an unlisted one does.
	/// </summary>
	/// <param name="file">The workbook.</param>
	/// <param name="listed">The differences listed, by file: the sheet or cell, what both read (<c>ours ..., theirs ...</c>), and why.</param>
	/// <param name="differences">The differences found, each its sheet or cell, a colon, and what both read.</param>
	internal static void AssertListed(string file, (string File, string Cell, string Found, string Reason)[] listed, List<string> differences)
	{
		var expected = listed.Where(l => l.File == file).Select(l => $"{l.Cell}: {l.Found}").OrderBy(l => l, StringComparer.Ordinal).ToList();
		var found = differences.OrderBy(d => d, StringComparer.Ordinal).ToList();

		Assert.True(
			expected.SequenceEqual(found),
			$"{file}: listed but not found:\n{string.Join("\n", expected.Except(found))}\nfound but not listed:\n{string.Join("\n", found.Except(expected))}");
	}

	/// <summary>
	/// The differences between CsvHelper.Excel's structures and ExcelDataReader's, one line each: a worksheet CsvHelper.Excel
	/// reads that ExcelDataReader doesn't list; a sheet ExcelDataReader read rows, merged ranges or hidden rows of that
	/// CsvHelper.Excel doesn't read; and <see cref="OracleTests.StructureDifferences"/>'s, of the sheets both have.
	/// </summary>
	/// <param name="workbook">The workbook, for its tables and names.</param>
	/// <param name="ours">CsvHelper.Excel's structures of its worksheets.</param>
	/// <param name="theirs">ExcelDataReader's.</param>
	/// <returns>The differences.</returns>
	private static List<string> StructureDifferencesOf(ExcelWorkbook workbook, Dictionary<string, SheetStructure> ours, OracleStructure theirs)
	{
		var differences = ours.Keys.Where(s => !theirs.Merged.ContainsKey(s)).OrderBy(s => s, StringComparer.Ordinal)
			.Select(s => $"{new SheetLocation(s).QuotedName}!: ours a worksheet, theirs none").ToList();
		differences.AddRange(theirs.Merged.Keys
			.Where(s => !ours.ContainsKey(s) && (theirs.Rows[s] > 0 || theirs.Merged[s].Count > 0 || theirs.HiddenRows[s].Count > 0))
			.OrderBy(s => s, StringComparer.Ordinal)
			.Select(s => $"{new SheetLocation(s).QuotedName}!: ours none, theirs a sheet of {theirs.Rows[s]} rows"));
		differences.AddRange(OracleTests.StructureDifferences(workbook, ours, theirs));

		return differences;
	}

	/// <summary>A workbook's cells without one sheet's, as a reader that dropped the sheet would give them.</summary>
	/// <param name="cells">The cells.</param>
	/// <param name="sheet">The sheet to leave out.</param>
	/// <returns>A copy without it.</returns>
	internal static SheetCells Without(SheetCells cells, string sheet)
	{
		var copy = new SheetCells();
		foreach (var pair in cells.Where(p => p.Key != sheet))
		{
			copy[pair.Key] = pair.Value;
		}

		return copy;
	}

	/// <summary>
	/// Whether a corpus file is a plain binary workbook: an <c>.xlsb</c> or <c>.xls</c> outside <c>display/</c>,
	/// <c>encrypted/</c>, the short records' probes and session K2's files whose only oracle is Excel's answers
	/// (<see cref="CorpusSets.AnswersOnly"/>).
	/// </summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>Whether it is one.</returns>
	private static bool IsPlainBinary(string file) =>
		(file.EndsWith(".xlsb", StringComparison.Ordinal) || file.EndsWith(".xls", StringComparison.Ordinal))
		&& !file.StartsWith("display/", StringComparison.Ordinal)
		&& !file.StartsWith("encrypted/", StringComparison.Ordinal)
		&& !CorpusSets.IsShortProbe(file)
		&& !CorpusSets.AnswersOnly.Contains(file, StringComparer.Ordinal);

	/// <summary>The format CsvHelper.Excel opens a corpus workbook as.</summary>
	/// <param name="file">The workbook, relative to the corpus folder.</param>
	/// <returns>Its format.</returns>
	private static ExcelFileFormat Format(string file)
	{
		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(file));

		return workbook.Format;
	}
}
