using System.Text;
using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Corpus;
using Xunit.Abstractions;

namespace CsvHelper.Excel.Tests.Xls;

/// <summary>
/// The three writers' <c>.xls</c> files in the corpus read through the open's dispatch and <see cref="XlsSheetScanner"/>
/// (Phase 10's step 13), against Excel 365's answers about each (step 3's, in <c>Files/excel-oracle</c>): every cell's kind
/// and value and the text of its booleans, errors and serials; its text under <see cref="ExcelText.Formatted"/>; the merged
/// ranges and hidden rows and columns; the cells Excel shows with the switches; and Excel's CSV export. Excel's own are read
/// as their <c>.xlsx</c> twins, cell for cell; the display set's <c>.xls</c> copies show Excel's text; and the public entry
/// points read an <c>.xls</c>, its grid's bounds (recommendation 38), its lack of tables (decision 37), formulas as text
/// (step 15b), <c>ParallelEnumerate</c> and <c>PoolStrings</c> (recommendation 37), and two readers in turn.
/// The encrypted <c>.xls</c> Excel answered about are read against those answers too, with their passwords: their cells,
/// merged ranges and hidden rows and columns through the corpus's own layers (step 14, the plan's recommendation 18), and
/// through the public API their text, the cells Excel shows with the switches, their lack of tables and Excel's CSV export
/// (step 17b, recommendation 37).
/// </summary>
public class XlsCorpusTests(ITestOutputHelper output)
{
	/// <summary>The cells where an <c>.xls</c> reads otherwise than its <c>.xlsx</c> twin, and why: each a cell (<c>Sheet!B2</c>) or a sheet (<c>Sheet!</c>).</summary>
	private static readonly (string File, string Cell, string Reason)[] TwinDifferences =
	[
		("excel/errors.xls", "Errors!B8", "an .xls keeps #GETTING_DATA (0x2B), which Excel saves in an .xlsx as #N/A; Excel reads the .xls's as #GETTING_DATA too"),
	];

	/// <summary>
	/// Why <c>hidden-norow.xls</c>'s structure differs from its twin's: it is <c>hidden.xls</c> with <c>Tail</c>'s row 5's
	/// <c>Row</c> record taken out, and Excel hides a row without one under a default row height that hides the rows a sheet
	/// lacks (recommendation 18; <c>Files/README.md</c>'s row probe).
	/// </summary>
	private const string RowProbe = "hidden-norow.xls's Tail has no Row record for row 5, which Excel hides under the sheet's default (recommendation 18)";

	/// <summary>The sheets whose stated dimension differs between an <c>.xls</c> and its <c>.xlsx</c> twin, and why.</summary>
	private static readonly (string File, string Sheet, string Reason)[] DimensionDifferences = [];

	/// <summary>Why Excel shows a formula another writer saved with <c>@</c>s: as a formula without Excel's dynamic-array flag.</summary>
	private const string ImplicitIntersection = "Excel shows @, implicit intersection, in a formula another writer saved without Excel's dynamic-array flag (and @@ before POI's add-in XLOOKUP), which the file doesn't hold";

	/// <summary>Why Excel shows the field value function otherwise than the file holds it.</summary>
	private const string FieldValue = "Excel shows the field value function the file holds, _FV(K1,\"Price\"), as K1.Price";

	/// <summary>
	/// The cells where Excel reads an <c>.xls</c> otherwise than CsvHelper.Excel, and why: a formula's difference whole, as
	/// found, so that no other difference at its cell passes (<see cref="ExcelAnswersTests.IsListed"/>).
	/// </summary>
	internal static readonly (string File, string Cell, string Reason)[] Differences =
	[
		("excel/typed.xls", "Dates!B100", ExcelAnswersTests.PastTheLastDay),
		("libreoffice/typed.xls", "Dates!B100", ExcelAnswersTests.PastTheLastDay),
		("encrypted/libreoffice.xls", "Dates!B100", ExcelAnswersTests.PastTheLastDay),
		("poi/typed.xls", "Dates!B100", ExcelAnswersTests.PastTheLastDay),
		("excel/typed-1904.xls", "Dates!B98", ExcelAnswersTests.PastTheLastDay),
		("excel/typed-1904.xls", "Dates!B99", ExcelAnswersTests.PastTheLastDay),
		("excel/typed-1904.xls", "Dates!B100", ExcelAnswersTests.PastTheLastDay),
		("excel/typed-1904.xls", "Dates!B101", ExcelAnswersTests.NegativeDates),
		("excel/errors.xls", "Errors!E5: ours =_FV(K1,\"Price\"), Excel =K1.Price", FieldValue),
		("libreoffice/typed.xls", "Numbers!B45: ours =_xlfn.FILTER(B2:B3,B2:B3>1E+300), Excel =@FILTER(B2:B3,@B2:B3>1E+300)", ImplicitIntersection),
		("encrypted/libreoffice.xls", "Numbers!B45: ours =_xlfn.FILTER(B2:B3,B2:B3>1E+300), Excel =@FILTER(B2:B3,@B2:B3>1E+300)", ImplicitIntersection),
		("poi/typed.xls", "Numbers!B43: ours =B2:B3 C2:C3, Excel =@B2:B3 @C2:C3", ImplicitIntersection),
		("poi/typed.xls", "Formulas!I14: ours =XLOOKUP(3,A1:A5,B1:B5), Excel =@@XLOOKUP(3,@A1:A5,@B1:B5)", ImplicitIntersection),
		("excel/fidelity.xls", "Errors!D3: ours =#REF!*2, Excel =#REF!A1*2", ExcelAnswersTests.DeletedSheet),
		("excel/fidelity.xls", "Errors!D4: ours =SUM(#REF!), Excel =SUM(#REF!A1:B2)", ExcelAnswersTests.DeletedSheet),
	];

	/// <summary>The tables Excel lists in the <c>.xls</c> files that have them, which CsvHelper.Excel doesn't (decision 37).</summary>
	private static readonly Dictionary<string, string[]> ExcelTables = new()
	{
		["excel/fidelity.xls"] = ["T"],
		["excel/messy.xls"] = ["Sales", "NoHeader", "Wrapped", "Away"],
		["excel/text.xls"] = ["Orders"],
		["excel/typed.xls"] = ["Orders"],
		["excel/typed-1904.xls"] = ["Orders"],
	};

	/// <summary>Excel's <c>.xls</c> files in the corpus, and the <c>.xlsx</c> each was saved from.</summary>
	public static TheoryData<string, string> Twins => XlsWorkbookTests.Twins;

	/// <summary>Every <c>.xls</c> of the corpus with Excel's answers, the encrypted ones read with their passwords.</summary>
	public static TheoryData<string> FilesWithEncrypted => XlsWorkbookTests.FilesWithEncrypted;

	/// <summary>
	/// Every <c>.xls</c> of the corpus with Excel's answers and its CSV export, the encrypted ones read with their passwords:
	/// each of <see cref="FilesWithEncrypted"/> but those Excel isn't asked to export (<c>Encrypted.cs</c>'s <c>MayPrompt</c>,
	/// session K1's probe B among them), by the corpus tool's own rule, so that a missing export fails rather than drops a
	/// file (step 17b and its review's N3).
	/// </summary>
	public static TheoryData<string> ExportedWithEncrypted =>
		new(((IEnumerable<object?[]>)FilesWithEncrypted).Select(f => (string)f[0]!).Where(f => CsvHelper.Excel.Corpus.Encrypted.Find(f) is not { MayPrompt: true }));

	/// <summary>Each file with Excel's answers, the encrypted ones too, sync and async.</summary>
	public static IEnumerable<object[]> FileModes => ((IEnumerable<object?[]>)FilesWithEncrypted).SelectMany(f => new[] { new object[] { f[0]!, false }, new object[] { f[0]!, true } });

	[Theory]
	[MemberData(nameof(FilesWithEncrypted))]
	public void ReadsEveryCellAsExcelDoes(string file) => ExcelAnswersTests.AssertReadsAsExcelDoes(file, fastCells: true, readsFormulas: true, Differences);

	[Theory]
	[MemberData(nameof(Twins))]
	public void ReadsAsItsXlsxTwin(string file, string twin)
	{
		// Every cell's kind and value (numbers by value: decision 27), every sheet's hidden rows and columns of the .xls grid
		// and merged ranges.
		var ours = CorpusFiles.Read(file, out var date1904);
		var theirs = CorpusFiles.Read(twin, out var twinDate1904);

		Assert.Equal(twinDate1904, date1904);
		Assert.Equal(theirs.Keys.OrderBy(k => k, StringComparer.Ordinal), ours.Keys.OrderBy(k => k, StringComparer.Ordinal));
		var all = CorpusFiles.Differences(ours, theirs, ours.Keys);
		var differences = all.Where(d => !Listed(file, d)).ToList();
		Assert.True(differences.Count == 0, $"{file} against {twin}:\n{string.Join("\n", differences.Take(30))}");

		// Each listed difference is found.
		var unseen = TwinDifferences.Where(d => d.File == file && !all.Any(a => a.StartsWith(d.Cell, StringComparison.Ordinal))).Select(d => d.Cell).ToList();
		Assert.True(unseen.Count == 0, $"{file}: listed but not found: [{string.Join(", ", unseen)}]");
		var expected = CorpusFiles.Structures(twin).Select(Describe).ToList();
		if (file == "excel/hidden-norow.xls")
		{
			// RowProbe.
			var tail = expected.FindIndex(s => s.StartsWith("Tail: ", StringComparison.Ordinal));
			Assert.StartsWith("Tail: 10 rows [] ", expected[tail]);
			expected[tail] = expected[tail].Replace("Tail: 10 rows [] ", "Tail: 10 rows [5] ");
		}

		Assert.Equal(expected, CorpusFiles.Structures(file).Select(Describe));
	}

	[Theory]
	[MemberData(nameof(Twins))]
	public void ReadsFormulasAsItsXlsxTwinButTheListedDifferences(string file, string twin)
	{
		// Step 15b (recommendation 36): every formula's text is its .xlsx twin's, but where the .xls holds it otherwise
		// (FormulaTwinTests.XlsDifferences: LET and LAMBDA as #VALUE!, structured references as ranges), the file's truth.
		var workbook = Path.GetFileNameWithoutExtension(twin);
		var expected = Xlsb.XlsbCorpusTests.FormulaCells(twin).Select(c =>
		{
			var cell = c.Substring(0, c.IndexOf(' '));
			var key = $"{workbook}!{cell}";

			return file.StartsWith("excel/", StringComparison.Ordinal) && Formula.FormulaTwinTests.XlsDifferences.TryGetValue(key, out var listed) ? $"{cell} ={listed}" : c;
		});
		var ours = Xlsb.XlsbCorpusTests.FormulaCells(file);
		Assert.Equal(expected, ours);
		Assert.True(ours.Count > 0 || file is "excel/basic.xls" or "excel/hidden.xls" or "excel/hidden-norow.xls" or "excel/dialog.xls", file);
	}

	[Theory]
	[MemberData(nameof(Twins))]
	public void StatesTheDimensionsItsTwinStates(string file, string twin)
	{
		// ExcelSheet.Dimension, an .xls's Dimensions against its .xlsx's <dimension ref>: alike, but where an .xls states an
		// empty sheet as no rows (null) and an .xlsx as A1, and the listed differences (the review's risk 7).
		using var legacy = ExcelWorkbook.Open(CorpusFiles.PathOf(file));
		using var plain = ExcelWorkbook.Open(CorpusFiles.PathOf(twin));
		var differences = new List<string>();
		foreach (var sheet in legacy.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
		{
			var ours = sheet.Dimension;
			var theirs = plain.Sheets.Single(s => s.Name == sheet.Name).Dimension;
			if (ours?.ToString() != theirs?.ToString() && !(ours is null && theirs?.ToString() == "A1"))
			{
				differences.Add($"{sheet.Name}: .xls {ours?.ToString() ?? "none"}, .xlsx {theirs?.ToString() ?? "none"}");
			}
		}

		var listed = DimensionDifferences.Where(d => d.File == file).Select(d => d.Sheet).ToList();
		Assert.Equal(listed, differences.Select(d => d.Substring(0, d.IndexOf(':'))));
	}

	[Theory]
	[MemberData(nameof(ExportedWithEncrypted))]
	public void ShowsTheCellsAsExcelDoes(string file) => new ShownCorpusTests(output).ShowsTheCorpusAsExcelDoes(file);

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
	[MemberData(nameof(ExportedWithEncrypted))]
	public Task ConvertsAsExcelExportsIt(string file) => new ExportAnswersTests(output).ConvertsTheCorpusAsExcelExportsIt(file);

	[Theory]
	[MemberData(nameof(FilesWithEncrypted))]
	public void ListsNoTables(string file)
	{
		// Excel reads the tables an .xls holds (FeatHdr11, Feature11, List12), as its answers about Excel's four with tables
		// say; decision 37 leaves them for later, and says so.
		var excel = ExcelAnswers.Load(file)!.Tables.Select(t => t.Name).ToList();
		Assert.Equal(ExcelTables.TryGetValue(file, out var tables) ? tables : [], excel);
		using var workbook = CorpusFiles.OpenWorkbook(file);
		Assert.Equal(ExcelFileFormat.Xls, workbook.Format);
		Assert.Empty(workbook.Tables);
		var e = Assert.Throws<ArgumentException>(() => workbook.OpenReader(new ExcelReaderOptions { Table = "Orders" }));
		Assert.StartsWith("The workbook has no table named \"Orders\". It is an Excel 97-2003 workbook (.xls), whose tables CsvHelper.Excel doesn't read.", e.Message);
		Assert.Equal("options", e.ParamName);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ShowsTheDisplaySetAsExcelDoes(bool async)
	{
		// Each display workbook's .xls copy, under Formatted, against Excel's text of its .xlsx, or of the copy where Excel
		// shows the copy otherwise (excel-display-binary.json: minutes7.xls's three [s] m cases, in General, which CsvHelper
		// shows as it shows the .xlsx's: the listed difference, its 3 cases).
		var copies = CopyAnswers();
		var failures = new List<string>();
		var listed = new int[DisplayAnswersTests.Differences.Length];
		var answered = 0;
		var cases = 0;
		foreach (var workbook in DisplayAnswers.Instance.Workbooks)
		{
			var file = Path.ChangeExtension(workbook.File, ".xls");
			var shown = await ReadDisplayAsync(file, ExcelText.Formatted, async);
			var raw = await ReadDisplayAsync(file, ExcelText.Raw, async);
			foreach (var cell in workbook.Cells)
			{
				cases++;
				var ours = shown.TryGetValue(cell.Row, out var text) ? text : null;
				var expected = cell.Expected ?? (raw.TryGetValue(cell.Row, out var own) ? own : null);
				if (copies.TryGetValue((file, cell.Row), out var copyText))
				{
					answered++;
					expected = copyText;
				}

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
		Assert.Equal(3, answered);
		for (var i = 0; i < listed.Length; i++)
		{
			var (reason, _, count) = DisplayAnswersTests.Differences[i];
			Assert.True(count == listed[i], $"{reason}: {listed[i]} cases, listed {count}");
		}

		Assert.Equal(10_639, cases);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAsItsTwinThroughEveryEntryPoint(bool async)
	{
		// basic.xls is basic.xlsx saved by Excel: every record alike through each entry point, but the small number, whose
		// text is its shortest round trip (1E-05) where the .xlsx stores Excel's 17 digits (decision 27).
		var xls = CorpusFiles.PathOf("excel/basic.xls");
		var xlsx = CorpusFiles.PathOf("excel/basic.xlsx");
		var expected = await RecordsAsync(async () => async ? await ExcelReader.FromFileAsync(xlsx) : ExcelReader.FromFile(xlsx), async);
		var fromFile = await RecordsAsync(async () => async ? await ExcelReader.FromFileAsync(xls) : ExcelReader.FromFile(xls), async);
		var fromStream = await RecordsAsync(async () => async ? await ExcelReader.CreateAsync(File.OpenRead(xls)) : ExcelReader.Create(File.OpenRead(xls)), async);
		var small = expected.FindIndex(r => r.StartsWith("small|", StringComparison.Ordinal));
		Assert.Equal("small|1.0000000000000001E-5|", expected[small]);
		expected[small] = "small|1E-05|";
		Assert.Equal(expected, fromFile);
		Assert.Equal(expected, fromStream);

		// The conversion to CSV, under Formatted, as the twin's.
		var options = new ExcelToCsvOptions { Excel = new ExcelReaderOptions { Text = ExcelText.Formatted } };
		Assert.Equal(await ConvertAsync(xlsx, options, async), await ConvertAsync(xls, options, async));

		// A header row searched for, from the workbook, as the twin's.
		var search = new ExcelReaderOptions { HeaderRow = ExcelHeaderRow.Find(["Value", "More"]) };
		using var legacy = async ? await ExcelWorkbook.OpenAsync(xls) : ExcelWorkbook.Open(xls);
		using var plain = async ? await ExcelWorkbook.OpenAsync(xlsx) : ExcelWorkbook.Open(xlsx);
		Assert.Equal(ExcelFileFormat.Xls, legacy.Format);
		using var found = await legacy.OpenReaderAsync(async, search);
		using var twinFound = await plain.OpenReaderAsync(async, search);
		var records = await found.ReadAllAsync(async);
		Assert.Equal(twinFound.Headers, found.Headers);
		Assert.Equal((await twinFound.ReadAllAsync(async)).Select(r => r.Replace("1.0000000000000001E-5", "1E-05")), records);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FitsAnAreaToTheGrid(bool async)
	{
		// Whole columns end at row 65,536 and whole rows at IV; an area past the grid is refused as a range past an .xlsx's is.
		var path = CorpusFiles.PathOf("excel/basic.xls");
		using var workbook = async ? await ExcelWorkbook.OpenAsync(path) : ExcelWorkbook.Open(path);
		using var plain = async ? await ExcelWorkbook.OpenAsync(CorpusFiles.PathOf("excel/basic.xlsx")) : ExcelWorkbook.Open(CorpusFiles.PathOf("excel/basic.xlsx"));
		foreach (var range in new[] { "A:B", "1:5", "A1:B65536", "A1:IV5" })
		{
			var options = new ExcelReaderOptions { Range = range, Csv = new() { HasHeader = false } };
			using var reader = await workbook.OpenReaderAsync(async, options);
			using var twin = await plain.OpenReaderAsync(async, options);
			Assert.Equal((await twin.ReadAllAsync(async)).Select(r => r.Replace("1.0000000000000001E-5", "1E-05")), await reader.ReadAllAsync(async));
		}

		// A header row not found names the rows searched as an .xlsx does: whole rows of the .xls grid as rows.
		var notFound = await Assert.ThrowsAsync<KeyNotFoundException>(() => workbook.OpenReaderAsync(async, new ExcelReaderOptions { HeaderRow = ExcelHeaderRow.Find(["Nothing"]) }));
		var twinNotFound = await Assert.ThrowsAsync<KeyNotFoundException>(() => plain.OpenReaderAsync(async, new ExcelReaderOptions { HeaderRow = ExcelHeaderRow.Find(["Nothing"]) }));
		Assert.Equal(twinNotFound.Message, notFound.Message);
		Assert.Contains("!1:", notFound.Message);

		foreach (var range in new[] { "A1:Z70000", "A65537:B65540", "IW1:IX5", "A1:XFC9" })
		{
			var e = await Assert.ThrowsAsync<ArgumentException>(() => workbook.OpenReaderAsync(async, new ExcelReaderOptions { Range = range }));
			Assert.StartsWith($"ExcelReaderOptions.Range, \"{range}\", is past an .xls sheet's grid, whose rows are 1 to 65536 and columns A to IV.", e.Message);
			Assert.Equal("options", e.ParamName);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsFormulasAsTextThroughTheWorkbook(bool async)
	{
		// Step 15b, where recommendation 36 refused them before: fill.xls's shared, array and data-table formulas read as its
		// .xlsx twin's do, through a workbook opened with formulas as text and through a reader asking for them.
		var path = CorpusFiles.PathOf("excel/fill.xls");
		var text = new ExcelReaderOptions { Formulas = ExcelFormulas.FormulaText, Csv = new() { HasHeader = false } };
		using var twin = ExcelWorkbook.Open(CorpusFiles.PathOf("excel/fill.xlsx"));
		using var twinReader = await twin.OpenReaderAsync(async, "Fill", text);
		var expected = await twinReader.ReadAllAsync(async);
		Assert.Contains(expected, r => r.Contains("|=A1*2|=$A$1+A1|=A1+B1|", StringComparison.Ordinal));

		using (var opened = async ? await ExcelWorkbook.OpenAsync(path, text) : ExcelWorkbook.Open(path, text))
		{
			using var reader = await opened.OpenReaderAsync(async, "Fill");
			Assert.Equal(expected, await reader.ReadAllAsync(async));
		}

		using var workbook = async ? await ExcelWorkbook.OpenAsync(path) : ExcelWorkbook.Open(path);
		using (var reader = await workbook.OpenReaderAsync(async, "Fill", text))
		{
			Assert.Equal(expected, await reader.ReadAllAsync(async));
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsTwoReadersInTurn(bool async)
	{
		// Two readers of one .xls, each with a stream of its own over the compound file, a record from each in turn: each reads
		// as it reads alone (recommendation 38).
		var path = CorpusFiles.PathOf("excel/typed.xls");
		using var workbook = async ? await ExcelWorkbook.OpenAsync(path) : ExcelWorkbook.Open(path);
		var options = new ExcelReaderOptions { Csv = new() { HasHeader = false } };
		List<string> dates;
		List<string> numbers;
		using (var reader = await workbook.OpenReaderAsync(async, "Dates", options))
		{
			dates = await reader.ReadAllAsync(async);
		}

		using (var reader = await workbook.OpenReaderAsync(async, "Numbers", options))
		{
			numbers = await reader.ReadAllAsync(async);
		}

		using var first = await workbook.OpenReaderAsync(async, "Dates", options);
		using var second = await workbook.OpenReaderAsync(async, "Numbers", options);
		var (a, b) = (new List<string>(), new List<string>());
		var more = (First: true, Second: true);
		while (more.First || more.Second)
		{
			if (more.First && (more.First = async ? await first.ReadAsync() : first.Read()))
			{
				a.Add(Workbooks.Fields(first));
			}

			if (more.Second && (more.Second = async ? await second.ReadAsync() : second.Read()))
			{
				b.Add(Workbooks.Fields(second));
			}
		}

		Assert.Equal(dates, a);
		Assert.Equal(numbers, b);
		Assert.NotEmpty(a);
		Assert.NotEmpty(b);
	}

	[Theory]
	[InlineData(2, false)]
	[InlineData(4, true)]
	public async Task ReadsSeriallyUnderParallelEnumerate(int degree, bool async)
	{
		// Every worksheet of messy.xls: ParallelEnumerate's records are the sequential read's, and no segment begins (decision 42).
		var path = CorpusFiles.PathOf("excel/messy.xls");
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
		var path = CorpusFiles.PathOf("excel/legacy.xls");
		using var workbook = async ? await ExcelWorkbook.OpenAsync(path) : ExcelWorkbook.Open(path);
		var pooled = new ExcelReaderOptions { Csv = new() { PoolStrings = true, HasHeader = false } };
		var plain = new ExcelReaderOptions { Csv = new() { PoolStrings = false, HasHeader = false } };
		using var first = await workbook.OpenReaderAsync(async, "Data", pooled);
		using var second = await workbook.OpenReaderAsync(async, "Data", plain);
		var records = await second.ReadAllAsync(async);
		Assert.NotEmpty(records);
		Assert.Equal(records, await first.ReadAllAsync(async));

		// ExcelReaderOptions.PoolStrings (in place of Csv's): pooled, a column's text met twice is one string; not pooled, two
		// (messy.xls's Report, whose products repeat).
		using var messy = async ? await ExcelWorkbook.OpenAsync(CorpusFiles.PathOf("excel/messy.xls")) : ExcelWorkbook.Open(CorpusFiles.PathOf("excel/messy.xls"));
		Assert.True(await RepeatsAsOneStringAsync(messy, new ExcelReaderOptions { PoolStrings = true, Csv = new() { HasHeader = false } }, async));
		Assert.False(await RepeatsAsOneStringAsync(messy, new ExcelReaderOptions { PoolStrings = false, Csv = new() { HasHeader = false } }, async));
	}

	/// <summary>Whether a difference between an <c>.xls</c> and its twin is one <see cref="TwinDifferences"/> lists.</summary>
	/// <param name="file">The <c>.xls</c>.</param>
	/// <param name="difference">The difference, as <see cref="CorpusFiles.Differences"/> words it.</param>
	/// <returns>Whether it is listed.</returns>
	private static bool Listed(string file, string difference) => TwinDifferences.Any(d => d.File == file && difference.StartsWith(d.Cell, StringComparison.Ordinal));

	/// <summary>The cases of the display set's <c>.xls</c> copies that Excel shows otherwise than their <c>.xlsx</c>: by file and row, its text.</summary>
	/// <returns>The cases.</returns>
	private static Dictionary<(string File, long Row), string> CopyAnswers()
	{
		var json = File.ReadAllBytes(CorpusFiles.PathOf("excel-display-binary.json"));
		using var reader = System.Runtime.Serialization.Json.JsonReaderWriterFactory.CreateJsonReader(json, System.Xml.XmlDictionaryReaderQuotas.Max);
		var root = System.Xml.Linq.XElement.Load(reader);
		var cases = new Dictionary<(string File, long Row), string>();
		foreach (var workbook in root.Element("workbooks")!.Elements("item").Where(w => w.Element("file")!.Value.EndsWith(".xls", StringComparison.Ordinal)))
		{
			var file = workbook.Element("file")!.Value;
			foreach (var cell in workbook.Element("cells")!.Elements("item"))
			{
				cases[(file, long.Parse(cell.Element("row")!.Value, System.Globalization.CultureInfo.InvariantCulture))] = cell.Element("text")!.Value;
			}
		}

		Assert.Equal(["minutes7.xls"], cases.Keys.Select(k => k.File).Distinct());

		return cases;
	}

	/// <summary>Whether messy.xls's Report's products, its column C, read "apple" twice as one string object.</summary>
	/// <param name="workbook">The workbook.</param>
	/// <param name="options">The reader's options.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>Whether it does.</returns>
	private static async Task<bool> RepeatsAsOneStringAsync(ExcelWorkbook workbook, ExcelReaderOptions options, bool async)
	{
		using var reader = await workbook.OpenReaderAsync(async, "Report", options);
		string? first = null;
		while (async ? await reader.ReadAsync() : reader.Read())
		{
			var product = reader.FieldCount > 2 ? reader.GetString(2) : "";
			if (product == "apple")
			{
				if (first is not null)
				{
					return ReferenceEquals(first, product);
				}

				first = product;
			}
		}

		throw new InvalidOperationException("No product met twice.");
	}

	/// <summary>A display workbook's copy's column C, the cases' values, by row, as a reader of this text gives them.</summary>
	/// <param name="file">The copy, in the display folder.</param>
	/// <param name="text">How the cells read.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>Each row's column C.</returns>
	private static async Task<Dictionary<long, string>> ReadDisplayAsync(string file, ExcelText text, bool async)
	{
		using var workbook = async ? await ExcelWorkbook.OpenAsync(DisplayAnswers.PathOf(file)) : ExcelWorkbook.Open(DisplayAnswers.PathOf(file));
		Assert.Equal(ExcelFileFormat.Xls, workbook.Format);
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

	/// <summary>A sheet's structure, as the twins compare it, over the <c>.xls</c> grid's columns.</summary>
	/// <param name="pair">The sheet's name and structure.</param>
	/// <returns>Its last row, hidden rows and columns of the grid's 256, and merged ranges.</returns>
	private static string Describe(KeyValuePair<string, SheetStructure> pair) =>
		$"{pair.Key}: {pair.Value.LastRow} rows [{string.Join(",", pair.Value.HiddenRows.Where(r => r <= 65536).OrderBy(r => r))}] columns " +
		$"[{string.Join(",", Enumerable.Range(0, 256).Where(c => pair.Value.HiddenColumns[c]))}] merged [{string.Join(",", pair.Value.Merged)}]";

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
