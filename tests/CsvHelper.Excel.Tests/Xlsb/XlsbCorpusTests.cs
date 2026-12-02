using System.Globalization;
using System.Text;
using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Corpus;
using Xunit.Abstractions;

namespace CsvHelper.Excel.Tests.Xlsb;

/// <summary>
/// Excel's <c>.xlsb</c> files in the corpus read through the open's dispatch and <see cref="XlsbSheetScanner"/> (Phase 10's
/// step 11), against Excel 365's answers about each (step 3's, in <c>Files/excel-oracle</c>): every cell's kind and value
/// and the text of its booleans, errors and serials; its text under <see cref="ExcelText.Formatted"/> (<c>Range.Text</c>);
/// the tables, names, merged ranges and hidden rows and columns; the cells Excel shows with the switches; and Excel's CSV
/// export. Each is read as its <c>.xlsx</c> twin, cell for cell; the display set's copies show Excel's text, as their
/// <c>.xlsx</c> do; and the public entry points read an <c>.xlsb</c> as they read its twin. Their formulas read as text
/// through the decompiler (step 15b): every formula's text is its twin's, byte for byte, and Excel's answers, as Excel shows
/// it; and so do the names. Excel's encrypted <c>.xlsb</c> is read against its answers too, with its password: its cells,
/// merged ranges and hidden rows and columns through the corpus's own layers (step 14, the plan's recommendation 18), and
/// through the public API its text, tables, names, the cells Excel shows with the switches and Excel's CSV export (step
/// 17b, recommendation 37).
/// </summary>
public class XlsbCorpusTests(ITestOutputHelper output)
{
	/// <summary>The cells of <c>errors.xlsb</c> whose newer error Excel stores as <c>#VALUE!</c> after a rich value's metadata (decision 28).</summary>
	internal static readonly string[] RichValueErrors = ["Errors!E1", "Errors!E3", "Errors!E4", "Errors!E5", "Errors!B10", "Errors!B11", "Errors!B12", "Errors!B13", "Errors!B14", "Errors!B15"];

	/// <summary>Excel's encrypted <c>.xlsb</c>: agile, AES-256 and SHA-512, <c>excel/basic.xlsx</c>'s content.</summary>
	private const string Encrypted = "encrypted/excel.xlsb";

	/// <summary>
	/// Why Excel shows a this-row reference otherwise than <see cref="ExcelAnswersTests.Shown"/> maps it: outside its table it
	/// keeps the table's name.
	/// </summary>
	internal const string ThisRowOutside = "Excel shows a this-row reference outside its table with the table's name (Orders[@Qty]), which the comparison's mapping of the file's Orders[[#This Row],[Qty]] drops, as for one inside it";

	/// <summary>Why Excel shows the table's data alone otherwise than the file holds it (session K2's fidelity probe).</summary>
	private const string TableDataAlone = "Excel shows the table's data alone as T, which the file holds as T[] for =ROWS(T) and =ROWS(T[]) alike";

	/// <summary>Why Excel shows #This Row otherwise than the file holds it (session K2's fidelity probe).</summary>
	private const string ThisRowAt = "Excel shows #This Row as @ (T[@], T[@[Qty]:[Price]]), which the file holds as [#This Row], a form the comparison doesn't map";

	/// <summary>Why Excel shows a column's @ otherwise than the file holds it (session K2's fidelity probe).</summary>
	private const string AtEscaped = "Excel shows a column's @ escaped, T[a'@b], which the file holds unescaped, T[a@b]";

	/// <summary>
	/// The cells where Excel reads an <c>.xlsb</c> otherwise than CsvHelper.Excel, and why: those its <c>.xlsx</c> twin has,
	/// and the formulas Excel shows otherwise than the file stores them, which the twin would show alike (step 15b), each
	/// difference whole, as found, so that no other difference at its cell passes (<see cref="ExcelAnswersTests.IsListed"/>).
	/// </summary>
	internal static readonly (string File, string Cell, string Reason)[] Differences =
	[
		("excel/typed.xlsb", "Dates!B100", ExcelAnswersTests.PastTheLastDay),
		("excel/typed.xlsb", "Numbers!B45", ExcelAnswersTests.NewerErrors),
		("excel/typed-1904.xlsb", "Dates!B98", ExcelAnswersTests.PastTheLastDay),
		("excel/typed-1904.xlsb", "Dates!B99", ExcelAnswersTests.PastTheLastDay),
		("excel/typed-1904.xlsb", "Dates!B100", ExcelAnswersTests.PastTheLastDay),
		("excel/typed-1904.xlsb", "Dates!B101", ExcelAnswersTests.NegativeDates),
		("excel/typed-1904.xlsb", "Numbers!B45", ExcelAnswersTests.NewerErrors),
		.. RichValueErrors.Select(c => ("excel/errors.xlsb", c, ExcelAnswersTests.NewerErrors)),
		("excel/messy.xlsb", "Tables!B5: ours =SUBTOTAL(109,Sales[Qty]), Excel =SUBTOTAL(109,[Qty])", ExcelAnswersTests.OwnTable),
		("excel/text.xlsb", "Text!B62: ours =Orders[[#This Row],[Qty]], Excel =Orders[@Qty]", ThisRowOutside),
		("excel/fidelity.xlsb", "Lists!P1: ours =ROWS(T[]), Excel =ROWS(T)", TableDataAlone),
		("excel/fidelity.xlsb", "Lists!P2: ours =ROWS(T[]), Excel =ROWS(T)", TableDataAlone),
		("excel/fidelity.xlsb", "Lists!Q2: ours =T[[#This Row],[Qty]], Excel =T[@Qty]", ThisRowOutside),
		("excel/fidelity.xlsb", "Lists!Q3: ours =SUM(T[#This Row]), Excel =SUM(T[@])", ThisRowAt),
		("excel/fidelity.xlsb", "Lists!Q4: ours =SUM(T[[#This Row],[Qty]:[Price]]), Excel =SUM(T[@[Qty]:[Price]])", ThisRowAt),
		("excel/fidelity.xlsb", "Lists!M5: ours =SUBTOTAL(109,T[x\U0001D49C]), Excel =SUBTOTAL(109,[x\U0001D49C])", ExcelAnswersTests.OwnTable),
		("excel/fidelity.xlsb", "Lists!P20: ours =SUM(T[a@b]), Excel =SUM(T[a'@b])", AtEscaped),
		("excel/fidelity.xlsb", "Errors!D3: ours =#REF!*2, Excel =#REF!A1*2", ExcelAnswersTests.DeletedSheet),
		("excel/fidelity.xlsb", "Errors!D4: ours =SUM(#REF!), Excel =SUM(#REF!A1:B2)", ExcelAnswersTests.DeletedSheet),
	];

	/// <summary>The defined names where Excel's answers differ from CsvHelper.Excel's, and why.</summary>
	private static readonly (string File, string Name, string Reason)[] NameDifferences =
	[
		("excel/messy.xlsb", "Deleted", "Excel shows a name to a deleted sheet, which it stores as #REF!, as #REF!#REF!"),
		("excel/messy.xlsb", "Union", "Excel's RefersToRange gives a union (Report!$B$5,Report!$B$8) as a range of two areas; CsvHelper.Excel's Range is one block of cells (decision 5)"),
		("excel/messy.xlsb", "Dynamic", "Excel's RefersToRange evaluates a formula that gives a range (OFFSET); CsvHelper.Excel's Range is a reference alone (decision 5)"),
		("excel/messy.xlsb", "TableRef", "Excel's RefersToRange resolves a table reference (Sales[Qty]) to the column's data cells; CsvHelper.Excel doesn't resolve table references (decision 5)"),
		.. new[] { "excel/builtin-names.xlsb", "excel/builtin-texts.xlsb", "excel/builtin-texts-more.xlsb" }.Select(f => (f, "Data!Print_Titles", "Excel's RefersToRange gives a union (Data!$A:$A,Data!$1:$1) as a range of two areas; CsvHelper.Excel's Range is one block of cells (decision 5)")),
	];

	/// <summary>Each of Excel's <c>.xlsb</c> files in the corpus, and the <c>.xlsx</c> it was saved from.</summary>
	public static TheoryData<string, string> Twins => XlsbWorkbookTests.Twins;

	/// <summary>Each of Excel's <c>.xlsb</c> files in the corpus, and its encrypted one, sync and async.</summary>
	public static IEnumerable<object[]> FileModes => Names.Append(Encrypted).SelectMany(f => new[] { new object[] { f, false }, new object[] { f, true } });

	/// <summary>Each of Excel's <c>.xlsb</c> files in the corpus, and its encrypted one, read with its password.</summary>
	public static IEnumerable<object[]> FilesWithEncrypted => Names.Append(Encrypted).Select(f => new object[] { f });

	/// <summary>The files' names.</summary>
	private static IEnumerable<string> Names => ((IEnumerable<object?[]>)XlsbWorkbookTests.Twins).Select(t => (string)t[0]!);

	[Theory]
	[MemberData(nameof(FilesWithEncrypted))]
	public void ReadsEveryCellAsExcelDoes(string file) => ExcelAnswersTests.AssertReadsAsExcelDoes(file, fastCells: true, readsFormulas: true, Differences);

	[Theory]
	[MemberData(nameof(Twins))]
	public void ReadsAsItsXlsxTwin(string file, string twin)
	{
		// Every cell's kind and value (numbers by value: decision 27), every sheet's hidden rows and columns and merged ranges.
		var ours = CorpusFiles.Read(file, out var date1904);
		var theirs = CorpusFiles.Read(twin, out var twinDate1904);

		Assert.Equal(twinDate1904, date1904);
		Assert.Equal(theirs.Keys.OrderBy(k => k, StringComparer.Ordinal), ours.Keys.OrderBy(k => k, StringComparer.Ordinal));
		var differences = CorpusFiles.Differences(ours, theirs, ours.Keys);
		Assert.True(differences.Count == 0, $"{file} against {twin}:\n{string.Join("\n", differences.Take(30))}");
		Assert.Equal(CorpusFiles.Structures(twin).Select(Describe), CorpusFiles.Structures(file).Select(Describe));
	}

	[Theory]
	[MemberData(nameof(Twins))]
	public void ReadsFormulasAsItsXlsxTwin(string file, string twin)
	{
		// Step 15b (recommendation 36): every formula's text is its .xlsx twin's, byte for byte, and every other cell read with
		// formulas as text (an array's other cells, a spill's, a data table's, cells without formulas) is the twin's by kind
		// and value (step 15b's review, risk 4); ReadsEveryCellAsExcelDoes compares the same read with Excel's answers.
		var ours = FormulaCells(file);
		Assert.Equal(FormulaCells(twin), ours);
		if (file != "excel/binary.xlsb" && file != "excel/hidden.xlsb" && file != "excel/dialog.xlsb")
		{
			Assert.NotEmpty(ours);
		}

		var cells = CorpusFiles.Read(file, out _, ExcelFormulas.FormulaText);
		var twinCells = CorpusFiles.Read(twin, out _, ExcelFormulas.FormulaText);
		Assert.Equal(twinCells.Keys.OrderBy(k => k, StringComparer.Ordinal), cells.Keys.OrderBy(k => k, StringComparer.Ordinal));
		var differences = CorpusFiles.Differences(cells, twinCells, cells.Keys);
		Assert.True(differences.Count == 0, $"{file} against {twin} with formulas as text:\n{string.Join("\n", differences.Take(30))}");
	}

	[Theory]
	[MemberData(nameof(FilesWithEncrypted))]
	public void ShowsTheCellsAsExcelDoes(string file) => new ShownCorpusTests(output).ShowsTheCorpusAsExcelDoes(file);

	[Theory]
	[MemberData(nameof(FilesWithEncrypted))]
	public void ReadsTheTablesAsExcelDoes(string file) => new StructureAnswersTests().ReadsTheTablesAsExcelDoes(file);

	[Theory]
	[MemberData(nameof(FilesWithEncrypted))]
	public void ListsTheTablesInExcelsOrder(string file)
	{
		// By their ids (step 15b, recommendation 34): messy.xlsb's Sales, NoHeader, Wrapped and Away, as Excel answers, where
		// its relationships give NoHeader, Sales, Away, Wrapped.
		using var workbook = CorpusFiles.OpenWorkbook(file);
		Assert.Equal(ExcelAnswers.Load(file)!.Tables.Select(t => t.Name), workbook.Tables.Select(t => t.Name));
	}

	[Theory]
	[MemberData(nameof(FilesWithEncrypted))]
	public void ReadsTheNamesAsExcelDoes(string file)
	{
		var answers = ExcelAnswers.Load(file)!;
		using var workbook = CorpusFiles.OpenWorkbook(file);

		// Excel lists the hidden names of a formula's newer functions, parameters and eta-reduced functions in a binary file,
		// which no .xlsx lists and decision 24 leaves out.
		var helpers = answers.Names.Where(n => n.Name.StartsWith("_xlfn.", StringComparison.Ordinal) || n.Name.StartsWith("_xlpm.", StringComparison.Ordinal) || n.Name.StartsWith("_xleta.", StringComparison.Ordinal)).ToList();
		Assert.All(helpers, n => Assert.False(n.Visible));
		var excel = Xls.XlsWorkbookTests.Lists(answers.Names.Except(helpers).Select(n => (n.Name, $"{(n.Visible ? "shown" : "hidden")} {n.RefersTo} {(n.Range is null ? "no range" : n.Sheet + "!" + n.Range)}")));
		var ours = Xls.XlsWorkbookTests.Lists(workbook.DefinedNames.Select(n => (n.ToString(), $"{CorpusFiles.NameText(n)} {(n.Range is { } range ? n.Sheet!.Name + "!" + range : "no range")}")));

		Assert.Equal(excel.Keys.OrderBy(k => k, StringComparer.Ordinal), ours.Keys.OrderBy(k => k, StringComparer.Ordinal));
		var differences = excel.Keys.Where(k => excel[k] != ours[k]).OrderBy(k => k, StringComparer.Ordinal).Select(k => $"{k}: ours {ours[k]}, Excel {excel[k]}").ToList();
		var listed = NameDifferences.Where(d => d.File == file).Select(d => d.Name).OrderBy(n => n, StringComparer.Ordinal);
		Assert.True(
			listed.SequenceEqual(differences.Select(d => d.Substring(0, d.IndexOf(':')))),
			$"{file}: expected differences in [{string.Join(", ", listed)}], found:\n{string.Join("\n", differences)}");
	}

	[Theory]
	[MemberData(nameof(FilesWithEncrypted))]
	public void ReadsTheMergedRangesAsExcelDoes(string file) => new StructureAnswersTests().ReadsTheMergedRangesAsExcelDoes(file);

	[Theory]
	[MemberData(nameof(FilesWithEncrypted))]
	public void ReadsTheHiddenRowsAndColumnsAsExcelDoes(string file) => new StructureAnswersTests().ReadsTheHiddenRowsAndColumnsAsExcelDoes(file);

	[Theory]
	[MemberData(nameof(FileModes))]
	public Task ReadsWithTheSwitchesAsExcelShowsTheCells(string file, bool async) => new StructureAnswersTests().ReadsWithTheSwitchesAsExcelShowsTheCells(file, async);

	[Theory]
	[MemberData(nameof(FilesWithEncrypted))]
	public Task ConvertsAsExcelExportsIt(string file) => new ExportAnswersTests(output).ConvertsTheCorpusAsExcelExportsIt(file);

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ShowsTheDisplaySetAsExcelDoes(bool async)
	{
		// Each display workbook's .xlsb copy, under Formatted, against Excel's text of its .xlsx (the copies have other format
		// ids, and Excel shows them alike), but minutes7.xlsb's cases, which Excel answered after repairing it.
		var repaired = RepairedDisplayCases();
		var failures = new List<string>();
		var listed = new int[DisplayAnswersTests.Differences.Length];
		var repairs = 0;
		var cases = 0;
		foreach (var workbook in DisplayAnswers.Instance.Workbooks)
		{
			var file = Path.ChangeExtension(workbook.File, ".xlsb");
			var shown = await ReadDisplayAsync(file, ExcelText.Formatted, async);
			var raw = await ReadDisplayAsync(file, ExcelText.Raw, async);
			foreach (var cell in workbook.Cells)
			{
				cases++;
				var ours = shown.TryGetValue(cell.Row, out var text) ? text : null;
				if (repaired.TryGetValue((file, cell.Row), out var repairedText))
				{
					// Excel's General after its repair; the file's bytes hold the code s\ [], which isn't read as General.
					Assert.NotEqual(repairedText, ours);
					repairs++;

					continue;
				}

				var expected = cell.Expected ?? (raw.TryGetValue(cell.Row, out var own) ? own : null);
				if (ours == expected)
				{
					continue;
				}

				var difference = Array.FindIndex(DisplayAnswersTests.Differences, d => d.Applies(cell));
				if (difference >= 0)
				{
					listed[difference]++;
				}
				else
				{
					failures.Add($"{file} {cell}: Excel '{CellValue.Show(expected ?? "(none)")}', ours '{CellValue.Show(ours ?? "(none)")}'");
				}
			}
		}

		Assert.True(failures.Count == 0, $"{failures.Count} of {cases}:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
		Assert.Equal(3, repairs);
		for (var i = 0; i < listed.Length; i++)
		{
			// The [s] m cases are minutes7's, which the repair answers.
			var (reason, _, count) = DisplayAnswersTests.Differences[i];
			var expected = reason.StartsWith("Excel reads [s] m", StringComparison.Ordinal) ? 0 : count;
			Assert.True(expected == listed[i], $"{reason}: {listed[i]} cases, listed {expected}");
		}

		Assert.Equal(10_639, cases);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAsItsTwinThroughEveryEntryPoint(bool async)
	{
		// binary.xlsb is basic.xlsx saved by Excel: every record alike through each entry point, but the small number, whose
		// text is its shortest round trip (1E-05) where the .xlsx stores Excel's 17 digits (decision 27).
		var xlsb = CorpusFiles.PathOf("excel/binary.xlsb");
		var xlsx = CorpusFiles.PathOf("excel/basic.xlsx");
		var expected = await RecordsAsync(async () => async ? await ExcelReader.FromFileAsync(xlsx) : ExcelReader.FromFile(xlsx), async);
		var fromFile = await RecordsAsync(async () => async ? await ExcelReader.FromFileAsync(xlsb) : ExcelReader.FromFile(xlsb), async);
		var fromStream = await RecordsAsync(async () => async ? await ExcelReader.CreateAsync(File.OpenRead(xlsb)) : ExcelReader.Create(File.OpenRead(xlsb)), async);
		var small = expected.FindIndex(r => r.StartsWith("small|", StringComparison.Ordinal));
		Assert.Equal("small|1.0000000000000001E-5|", expected[small]);
		expected[small] = "small|1E-05|";
		Assert.Equal(expected, fromFile);
		Assert.Equal(expected, fromStream);

		// The conversion to CSV, under Formatted, as the twin's.
		var options = new ExcelToCsvOptions { Excel = new ExcelReaderOptions { Text = ExcelText.Formatted } };
		Assert.Equal(await ConvertAsync(xlsx, options, async), await ConvertAsync(xlsb, options, async));

		// A header row searched for, from the workbook, as the twin's.
		var search = new ExcelReaderOptions { HeaderRow = ExcelHeaderRow.Find(["Value", "More"]) };
		using var binary = async ? await ExcelWorkbook.OpenAsync(xlsb) : ExcelWorkbook.Open(xlsb);
		using var plain = async ? await ExcelWorkbook.OpenAsync(xlsx) : ExcelWorkbook.Open(xlsx);
		using var found = await binary.OpenReaderAsync(async, search);
		using var twinFound = await plain.OpenReaderAsync(async, search);
		var records = await found.ReadAllAsync(async);
		var twinRecords = await twinFound.ReadAllAsync(async);
		Assert.Equal(twinFound.Headers, found.Headers);
		Assert.Equal(twinRecords.Select(r => r.Replace("1.0000000000000001E-5", "1E-05")), records);
	}

	[Theory]
	[InlineData(2, false)]
	[InlineData(4, true)]
	public async Task ReadsSeriallyUnderParallelEnumerate(int degree, bool async)
	{
		// Every worksheet of messy.xlsb: ParallelEnumerate's records are the sequential read's, and no segment begins (decision 42).
		var path = CorpusFiles.PathOf("excel/messy.xlsb");
		using var workbook = async ? await ExcelWorkbook.OpenAsync(path) : ExcelWorkbook.Open(path);
		ParallelReads.Force(workbook, 1);
		foreach (var sheet in workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
		{
			var sequential = await ParallelReads.ReadSequentiallyAsync(workbook, sheet, ParallelReads.NoHeader, async);
			var parallel = await ParallelReads.ReadInParallelAsync(workbook, sheet, ParallelReads.NoHeader, degree, async);
			Assert.Null(ParallelReads.Difference(sequential, parallel));
			Assert.Equal(0, parallel.Counts.Starts);
			Assert.NotEmpty(sequential.Records);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task PoolsStringsAsCoreSays(bool async)
	{
		// PoolStrings is core's option (recommendation 37): pooled or not, the same strings.
		var path = CorpusFiles.PathOf("excel/binary.xlsb");
		using var workbook = async ? await ExcelWorkbook.OpenAsync(path) : ExcelWorkbook.Open(path);
		var pooled = new ExcelReaderOptions { Csv = new() { PoolStrings = true, HasHeader = false } };
		var plain = new ExcelReaderOptions { Csv = new() { PoolStrings = false, HasHeader = false } };
		using var first = await workbook.OpenReaderAsync(async, "Data", pooled);
		using var second = await workbook.OpenReaderAsync(async, "Data", plain);
		var records = await second.ReadAllAsync(async);
		Assert.NotEmpty(records);
		Assert.Equal(records, await first.ReadAllAsync(async));
	}

	/// <summary>Every formula cell of a workbook read with formulas as text through its source's scanners, as <c>Sheet!A1 =text</c>, in order.</summary>
	/// <param name="file">The workbook.</param>
	/// <returns>The formula cells.</returns>
	internal static List<string> FormulaCells(string file) =>
		[.. CorpusFiles.Read(file, out _, ExcelFormulas.FormulaText)
			.OrderBy(s => s.Key, StringComparer.Ordinal)
			.SelectMany(s => s.Value.Where(c => c.Value.Kind == SheetCellKind.Text && c.Value.Text.StartsWith("=", StringComparison.Ordinal)).OrderBy(c => c.Key.Row).ThenBy(c => c.Key.Column)
				.Select(c => $"{new SheetLocation(s.Key).Cell(c.Key.Column, c.Key.Row)} {c.Value.Text}"))];

	/// <summary>The cases of the display set's <c>.xlsb</c> copies that Excel answered after repairing the file: by file and row, its text.</summary>
	/// <returns>The repaired cases.</returns>
	private static Dictionary<(string File, long Row), string> RepairedDisplayCases()
	{
		var json = File.ReadAllBytes(CorpusFiles.PathOf("excel-display-binary.json"));
		using var reader = System.Runtime.Serialization.Json.JsonReaderWriterFactory.CreateJsonReader(json, System.Xml.XmlDictionaryReaderQuotas.Max);
		var root = System.Xml.Linq.XElement.Load(reader);
		var cases = new Dictionary<(string File, long Row), string>();
		foreach (var workbook in root.Element("workbooks")!.Elements("item").Where(w => w.Element("repaired") is not null))
		{
			var file = workbook.Element("file")!.Value;
			foreach (var cell in workbook.Element("cells")!.Elements("item"))
			{
				cases[(file, long.Parse(cell.Element("row")!.Value, CultureInfo.InvariantCulture))] = cell.Element("text")!.Value;
			}
		}

		Assert.Equal(["minutes7.xlsb"], cases.Keys.Select(k => k.File).Distinct());

		return cases;
	}

	/// <summary>A display workbook's copy's column C, the cases' values, by row, as a reader of this text gives them.</summary>
	/// <param name="file">The copy, in the display folder.</param>
	/// <param name="text">How the cells read.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>Each row's column C.</returns>
	private static async Task<Dictionary<long, string>> ReadDisplayAsync(string file, ExcelText text, bool async)
	{
		using var workbook = async ? await ExcelWorkbook.OpenAsync(DisplayAnswers.PathOf(file)) : ExcelWorkbook.Open(DisplayAnswers.PathOf(file));
		Assert.Equal(ExcelFileFormat.Xlsb, workbook.Format);
		using var reader = await workbook.OpenReaderAsync(async, new ExcelReaderOptions { Text = text, Csv = new CsvReaderOptions { HasHeader = false } });
		var texts = new Dictionary<long, string>();
		while (async ? await reader.ReadAsync() : reader.Read())
		{
			if (reader.FieldCount > 2)
			{
				texts[reader.LineNumber] = reader.GetString(2);
			}
		}

		return texts;
	}

	/// <summary>A sheet's structure, as the twins compare it.</summary>
	/// <param name="pair">The sheet's name and structure.</param>
	/// <returns>Its last row, hidden rows and columns (every one, as runs), and merged ranges.</returns>
	private static string Describe(KeyValuePair<string, SheetStructure> pair) =>
		$"{pair.Key}: {pair.Value.LastRow} rows [{string.Join(",", pair.Value.HiddenRows.OrderBy(r => r))}] columns " +
		$"[{string.Join(",", Runs(pair.Value.HiddenColumns))}] merged [{string.Join(",", pair.Value.Merged)}]";

	/// <summary>The runs of hidden columns, such as <c>2-4</c> or <c>7</c>, so that a sheet's 16,384 columns hidden read short.</summary>
	/// <param name="hidden">Whether each column is hidden.</param>
	/// <returns>The runs, from 0.</returns>
	private static IEnumerable<string> Runs(bool[] hidden)
	{
		for (var start = 0; start < hidden.Length; start++)
		{
			if (!hidden[start])
			{
				continue;
			}

			var end = start;
			while (end + 1 < hidden.Length && hidden[end + 1])
			{
				end++;
			}

			yield return end == start ? $"{start}" : $"{start}-{end}";
			start = end;
		}
	}

	/// <summary>Reads a reader's records, each its fields joined by <c>|</c>, the header first.</summary>
	/// <param name="open">Opens the reader.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>The records.</returns>
	private static async Task<List<string>> RecordsAsync(Func<Task<CsvReader>> open, bool async)
	{
		using var reader = await open();
		var records = await reader.ReadAllAsync(async);
		records.Insert(0, string.Join("|", reader.Headers ?? []));

		return records;
	}

	/// <summary>Converts a workbook's default sheet to CSV.</summary>
	/// <param name="path">The workbook.</param>
	/// <param name="options">The conversion's options.</param>
	/// <param name="async">Whether to convert asynchronously.</param>
	/// <returns>The CSV.</returns>
	private static async Task<string> ConvertAsync(string path, ExcelToCsvOptions options, bool async)
	{
		var csv = new MemoryStream();
		using (var excel = File.OpenRead(path))
		{
			if (async)
			{
				await ExcelConvert.ToCsvAsync(excel, csv, options);
			}
			else
			{
				ExcelConvert.ToCsv(excel, csv, options);
			}
		}

		return Encoding.UTF8.GetString(csv.ToArray());
	}
}
