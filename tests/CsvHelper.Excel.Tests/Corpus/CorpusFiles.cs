using System.Text;
using CsvHelper.Excel.Corpus;
using CsvHelper.Excel.Tests.Package;
using CsvHelper.Excel.Tests.Sheet;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>A cell's value as a reader gives it: its text, and what kind of value it is.</summary>
/// <param name="text">The text: a number in invariant form, a boolean as <c>1</c> or <c>0</c>, an error such as <c>#N/A</c>.</param>
/// <param name="kind">What it is.</param>
internal readonly struct CellValue(string text, SheetCellKind kind) : IEquatable<CellValue>
{
	/// <summary>The text.</summary>
	public string Text => text;

	/// <summary>What it is.</summary>
	public SheetCellKind Kind => kind;

	/// <summary>Whether two values are the same text and kind.</summary>
	/// <param name="left">A value.</param>
	/// <param name="right">Another.</param>
	/// <returns>Whether they are equal.</returns>
	public static bool operator ==(CellValue left, CellValue right) => left.Equals(right);

	/// <summary>Whether two values differ.</summary>
	/// <param name="left">A value.</param>
	/// <param name="right">Another.</param>
	/// <returns>Whether they differ.</returns>
	public static bool operator !=(CellValue left, CellValue right) => !left.Equals(right);

	/// <inheritdoc/>
	public bool Equals(CellValue other) => Text == other.Text && Kind == other.Kind;

	/// <inheritdoc/>
	public override bool Equals(object? obj) => obj is CellValue other && Equals(other);

	/// <inheritdoc/>
	public override int GetHashCode() => (Text, Kind).GetHashCode();

	/// <inheritdoc/>
	public override string ToString() => $"{Kind}:{Show(Text)}";

	/// <summary>Text for a failure message: control characters escaped, and long text cut short.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The text to show.</returns>
	public static string Show(string text)
	{
		var shown = string.Concat(text.Select(c => c < ' ' ? $"<{(int)c:X2}>" : c.ToString()));

		return shown.Length > 60 ? $"{shown.Substring(0, 40)}...({text.Length} characters)" : shown;
	}
}

/// <summary>The cells with a value of each worksheet of a workbook, by sheet name and then by row and 0-based column.</summary>
internal sealed class SheetCells : Dictionary<string, Dictionary<(long Row, int Column), CellValue>>
{
}

/// <summary>A worksheet's hidden rows and columns and merged ranges, as CsvHelper.Excel reads them.</summary>
/// <param name="lastRow">The last row the file has: the rows that a read can say are hidden or shown are 1 to it.</param>
/// <param name="hiddenRows">The hidden rows, of 1 to <paramref name="lastRow"/>.</param>
/// <param name="hiddenColumns">Whether each column, from 0, is hidden.</param>
/// <param name="merged">The merged ranges of more than one cell, such as <c>B1:G1</c>, in the order they are filled.</param>
internal sealed class SheetStructure(long lastRow, HashSet<long> hiddenRows, bool[] hiddenColumns, IReadOnlyList<string> merged)
{
	/// <summary>The last row the file has.</summary>
	public long LastRow => lastRow;

	/// <summary>The hidden rows, of 1 to <see cref="LastRow"/>.</summary>
	public HashSet<long> HiddenRows => hiddenRows;

	/// <summary>Whether each column, from 0, is hidden.</summary>
	public bool[] HiddenColumns => hiddenColumns;

	/// <summary>The merged ranges of more than one cell, in the order they are filled.</summary>
	public IReadOnlyList<string> Merged => merged;
}

/// <summary>The committed corpus (<c>Files/</c>, see its <c>README.md</c>), and reading its workbooks with CsvHelper.Excel.</summary>
internal static class CorpusFiles
{
	/// <summary>The corpus folder in the test output.</summary>
	public static string Folder => Path.Combine(AppContext.BaseDirectory, "Files");

	/// <summary>Every file of the corpus, by path relative to <see cref="Folder"/>, with <c>/</c> between folders.</summary>
	public static IReadOnlyList<string> Files { get; } =
		[.. Directory.EnumerateFiles(Folder, "*", SearchOption.AllDirectories)
			.Select(p => p.Substring(Folder.Length + 1).Replace(Path.DirectorySeparatorChar, '/'))
			.OrderBy(p => p, StringComparer.Ordinal)];

	/// <summary>
	/// The workbooks CsvHelper.Excel reads, by path relative to <see cref="Folder"/>, with <c>/</c> between folders: the
	/// corpus tool's corpus workbooks (<see cref="CorpusSets.IsCorpusWorkbook"/>). Not the written set's filled templates
	/// (<c>excel-written/filled/</c>), which Excel saved from the set's own workbooks: the import's tests read them against
	/// Excel's answers about each text typed (<c>TemplateAnswersTests</c>). Nor the display set (<c>display/</c>), the probes
	/// of number formats, which <c>DisplayAnswersTests</c> reads against Excel's text. Nor Phase 10's encrypted workbooks
	/// (<c>excel/encrypted.xlsx</c> and <c>encrypted/</c>) and the probes' plain twins, which its later steps read against
	/// their binary and encrypted copies.
	/// </summary>
	public static IReadOnlyList<string> Workbooks { get; } = [.. Files.Where(CorpusSets.IsCorpusWorkbook)];

	/// <summary>The workbooks, as theory data.</summary>
	public static IEnumerable<object[]> WorkbookData => Workbooks.Select(w => new object[] { w });

	/// <summary>
	/// The binary workbooks the corpus-wide theories read beside <see cref="Workbooks"/>, by path relative to
	/// <see cref="Folder"/> (<see cref="CorpusSets.IsReadableBinary"/>, Phase 10's step 17b, the plan's recommendation 39):
	/// every plain <c>.xlsb</c> and <c>.xls</c> that the other readers' oracles read, and the encrypted <c>.xls</c> that
	/// CsvHelper.Excel decrypts, each opened with its password (<see cref="Options(string)"/>).
	/// </summary>
	public static IReadOnlyList<string> Binaries { get; } = [.. Files.Where(CorpusSets.IsReadableBinary)];

	/// <summary>The binary workbooks, as theory data.</summary>
	public static IEnumerable<object[]> BinaryData => Binaries.Select(b => new object[] { b });

	/// <summary>The binary workbooks, sync and async, as theory data.</summary>
	public static IEnumerable<object[]> BinaryModes => Binaries.SelectMany(b => new[] { new object[] { b, false }, new object[] { b, true } });

	/// <summary>The full path of a corpus file.</summary>
	/// <param name="file">The file, relative to <see cref="Folder"/>.</param>
	/// <returns>The path.</returns>
	public static string PathOf(string file) => Path.Combine(Folder, file);

	/// <summary>
	/// The options a corpus workbook opens with through the public API: none for a plain one, and for an encrypted one the
	/// password <c>Encrypted.cs</c> records (Phase 10's step 17b, so that the theories through the public API take the
	/// encrypted files too).
	/// </summary>
	/// <param name="file">The workbook, relative to <see cref="Folder"/>.</param>
	/// <returns>The options, or <see langword="null"/> for the defaults.</returns>
	public static ExcelReaderOptions? Options(string file) => Encrypted.Find(file)?.Password is { } password ? new ExcelReaderOptions { Password = password } : null;

	/// <summary>Options with a corpus workbook's password, which <c>Encrypted.cs</c> records for an encrypted one, as <see cref="Options(string)"/> gives it.</summary>
	/// <param name="file">The workbook, relative to <see cref="Folder"/>.</param>
	/// <param name="options">The options.</param>
	/// <returns>The options, with the password for an encrypted workbook, else as given.</returns>
	public static ExcelReaderOptions Options(string file, ExcelReaderOptions options) => Encrypted.Find(file)?.Password is { } password ? options with { Password = password } : options;

	/// <summary>Opens a corpus workbook by its path through the public API, an encrypted one with its password (<see cref="Options(string)"/>).</summary>
	/// <param name="file">The workbook, relative to <see cref="Folder"/>.</param>
	/// <returns>The workbook.</returns>
	public static ExcelWorkbook OpenWorkbook(string file) => ExcelWorkbook.Open(PathOf(file), Options(file));

	/// <summary>Opens a corpus workbook by its path through the public API, as <see cref="OpenWorkbook(string)"/> opens it, asynchronously or not.</summary>
	/// <param name="file">The workbook, relative to <see cref="Folder"/>.</param>
	/// <param name="async">Whether to open it asynchronously.</param>
	/// <returns>The workbook.</returns>
	public static async Task<ExcelWorkbook> OpenWorkbookAsync(string file, bool async) =>
		async ? await ExcelWorkbook.OpenAsync(PathOf(file), Options(file)) : ExcelWorkbook.Open(PathOf(file), Options(file));

	/// <summary>
	/// Reads every worksheet of a workbook with CsvHelper.Excel's own layers (the workbook's source of its format, the
	/// styles, the shared strings and the format's sheet scanner), so that each cell's kind can be compared, not only its
	/// text.
	/// </summary>
	/// <param name="file">The workbook, relative to <see cref="Folder"/>.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	/// <param name="formulas">What cells with a formula read as: their cached values, or their formulas.</param>
	/// <param name="fastCells">Whether an <c>.xlsx</c>'s scanner reads the cells it can through its fast path, rather than every cell token by token.</param>
	/// <returns>The cells with a value of each worksheet.</returns>
	public static SheetCells Read(string file, out bool date1904, ExcelFormulas formulas = ExcelFormulas.CachedValue, bool fastCells = true)
	{
		using var source = OpenSource(file);
		var styles = SyncOrAsync.Result(source.LoadStylesAsync(Packages.Limits, false, CancellationToken.None));
		var strings = SyncOrAsync.Result(source.LoadSharedStringsAsync(Packages.Limits, false, CancellationToken.None));
		date1904 = source.Date1904;
		var result = new SheetCells();
		foreach (var sheet in source.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet && s.HasLocator))
		{
			var options = new SheetScanOptions { Limits = Packages.Limits, Formulas = formulas, SkipEmptyRows = true, Strings = strings, Styles = styles, FastCells = fastCells };
			using var scanner = SyncOrAsync.Result(source.OpenScannerAsync(sheet, options, false, CancellationToken.None));
			var captured = new Captured(int.MaxValue);
			Sheets.FillAllAsync(scanner, captured, false).GetAwaiter().GetResult();
			var cells = new Dictionary<(long, int), CellValue>();
			foreach (var record in captured.Records)
			{
				for (var column = 0; column < record.Fields.Count; column++)
				{
					var (text, kind) = record.Fields[column];
					if (kind != SheetCellKind.Empty)
					{
						cells[(record.Row, column)] = new CellValue(text, kind);
					}
				}
			}

			result[sheet.Name] = cells;
		}

		return result;
	}

	/// <summary>
	/// Reads every worksheet's hidden rows and columns and merged ranges with CsvHelper.Excel's own layers: the rows a read
	/// that keeps empty rows gives, less those a read that skips hidden rows gives; the columns the layout of a read that
	/// skips hidden columns leaves out; and the ranges the workbook's source finds (<see cref="MergedCells"/>, or an
	/// <c>.xlsb</c>'s pre-pass).
	/// </summary>
	/// <param name="file">The workbook, relative to <see cref="Folder"/>.</param>
	/// <param name="fastCells">Whether an <c>.xlsx</c>'s scanners read the cells they can through their fast path, rather than every cell token by token.</param>
	/// <returns>Each worksheet's structure, by name.</returns>
	public static Dictionary<string, SheetStructure> Structures(string file, bool fastCells = true)
	{
		using var source = OpenSource(file);

		return Structures(source, fastCells);
	}

	/// <summary>Reads every worksheet's hidden rows and columns and merged ranges of a workbook's source, as <see cref="Structures(string, bool)"/> reads a corpus file's.</summary>
	/// <param name="source">The workbook's source, which the caller disposes.</param>
	/// <param name="fastCells">Whether an <c>.xlsx</c>'s scanners read the cells they can through their fast path, rather than every cell token by token.</param>
	/// <returns>Each worksheet's structure, by name.</returns>
	public static Dictionary<string, SheetStructure> Structures(WorkbookSource source, bool fastCells = true)
	{
		var styles = SyncOrAsync.Result(source.LoadStylesAsync(Packages.Limits, false, CancellationToken.None));
		var strings = SyncOrAsync.Result(source.LoadSharedStringsAsync(Packages.Limits, false, CancellationToken.None));
		var result = new Dictionary<string, SheetStructure>();
		foreach (var sheet in source.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet && s.HasLocator))
		{
			List<CapturedRecord> Records(bool skipHidden, out SheetLayout? layout)
			{
				var options = new SheetScanOptions
				{
					Limits = Packages.Limits, Layout = skipHidden ? SheetLayout.Sheet : null, SkipHiddenRows = skipHidden, SkipHiddenColumns = skipHidden, Strings = strings,
					Styles = styles, FastCells = fastCells,
				};
				using var scanner = SyncOrAsync.Result(source.OpenScannerAsync(sheet, options, false, CancellationToken.None));
				var captured = new Captured(int.MaxValue);
				Sheets.FillAllAsync(scanner, captured, false).GetAwaiter().GetResult();
				layout = scanner.Layout;

				return captured.Records;
			}

			var all = Records(false, out _);
			var shownRows = new HashSet<long>(Records(true, out var shown).Select(r => r.Row));
			var lastRow = all.Count == 0 ? 0 : all[all.Count - 1].Row;
			var hiddenRows = new HashSet<long>(Enumerable.Range(1, (int)lastRow).Select(r => (long)r).Where(r => !shownRows.Contains(r)));
			var hiddenColumns = Enumerable.Repeat(true, CellReference.MaxColumns).ToArray();
			for (var field = 0; field < shown!.Width; field++)
			{
				hiddenColumns[shown.ColumnOf(field)] = false;
			}

			var merged = SyncOrAsync.Result(source.LoadMergedCellsAsync(sheet, Packages.Limits, true, false, CancellationToken.None));
			var ranges = merged?.Ranges.Where(r => r.RowCount > 1 || r.ColumnCount > 1).Select(r => r.ToString()) ?? [];
			result[sheet.Name] = new SheetStructure(lastRow, hiddenRows, hiddenColumns, [.. ranges]);
		}

		return result;
	}

	/// <summary>
	/// Opens a corpus workbook's source, of its format (<see cref="WorkbookSource.OpenAsync"/>), under <see cref="Packages.Limits"/>,
	/// as an open through the public API makes it; an encrypted one with the password <c>Encrypted.cs</c> records for it, so
	/// that the binary formats' corpus theories read the encrypted files too (Phase 10's step 14, the plan's recommendation 18).
	/// </summary>
	/// <param name="file">The workbook, relative to <see cref="Folder"/>.</param>
	/// <returns>The source, which owns the file.</returns>
	public static WorkbookSource OpenSource(string file)
	{
		var options = new ExcelReaderOptions
		{
			MaxPartSize = Packages.Limits.MaxPartSize, MaxUncompressedSize = Packages.Limits.MaxUncompressedSize, Password = Encrypted.Find(file)?.Password,
		};
		var input = SyncOrAsync.Result(WorkbookInput.OpenAsync(PathOf(file), options.Limits, false, CancellationToken.None));

		return SyncOrAsync.Result(WorkbookSource.OpenAsync(input, options, false, CancellationToken.None));
	}

	/// <summary>
	/// The cells the sheet scanner's fallback began reading in each worksheet of a workbook, with the fast path on
	/// (<see cref="SheetScanner.FallbackCells"/>): the cells the fast path declined. Each part is inflated into memory first,
	/// and read whole into a 64 KB window, as <c>ScanMode.All[0]</c> reads, so that the window's only cuts are at its
	/// 64 KB boundaries, wherever the inflater's reads would end; the whole sheet, with the defaults (formulas as their
	/// values, error cells as text, no formatter, empty rows skipped).
	/// </summary>
	/// <param name="file">The workbook, relative to <see cref="Folder"/>.</param>
	/// <returns>The count of each worksheet, by name, in the workbook's order.</returns>
	public static List<(string Sheet, long Cells)> FallbackCells(string file)
	{
		using var archive = SyncOrAsync.Result(PackageArchive.OpenAsync(PathOf(file), Packages.Limits, false, CancellationToken.None));
		var workbook = SyncOrAsync.Result(WorkbookPart.LoadAsync(archive, Packages.Limits, false, CancellationToken.None));
		var styles = SyncOrAsync.Result(StyleTable.LoadAsync(archive, workbook.StylesPart, Packages.Limits, false, CancellationToken.None));
		var strings = SyncOrAsync.Result(SharedStrings.LoadAsync(archive, workbook.SharedStringsPart, Packages.Limits, false, CancellationToken.None));
		var counts = new List<(string Sheet, long Cells)>();
		foreach (var sheet in workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet && s.PartName is not null))
		{
			var part = new MemoryStream();
			using (var stream = SyncOrAsync.Result(archive.OpenPartAsync(sheet.PartName!, false, Packages.Limits, false, CancellationToken.None)))
			{
				stream.CopyTo(part);
			}

			var xml = new XmlScanner(new XmlWindow(new MemoryStream(part.ToArray(), false), sheet.PartName!, Packages.Limits.MaxPartSize));
			using var scanner = new SheetScanner(xml, sheet.Name, strings, styles, true, null, workbook.Date1904, fastCells: true);
			var captured = new Captured(int.MaxValue);
			Sheets.FillAllAsync(scanner, captured, false).GetAwaiter().GetResult();
			counts.Add((sheet.Name, scanner.FallbackCells));
		}

		return counts;
	}

	/// <summary>A workbook's tables as CsvHelper.Excel reads them, each as <see cref="TableText"/> writes it, in order.</summary>
	/// <param name="workbook">The workbook.</param>
	/// <returns>The tables.</returns>
	public static List<string> Tables(ExcelWorkbook workbook) =>
		[.. workbook.Tables.Select(t => TableText(t.Sheet.Name, t.Name, t.Range.ToString(), t.HeaderRowCount, t.TotalsRowCount, t.Columns)).OrderBy(t => t, StringComparer.Ordinal)];

	/// <summary>A table, as the oracle tests compare it.</summary>
	/// <param name="sheet">Its sheet's name.</param>
	/// <param name="name">Its name.</param>
	/// <param name="range">Its range's text.</param>
	/// <param name="headerRows">Its header rows.</param>
	/// <param name="totalsRows">Its totals rows.</param>
	/// <param name="columns">Its column names.</param>
	/// <returns>The description, such as <c>Tables!Sales A1:C5 header 1 totals 1 Item|Qty|Price</c>.</returns>
	public static string TableText(string sheet, string name, string range, int headerRows, int totalsRows, IEnumerable<string> columns) =>
		$"{sheet}!{name} {range} header {headerRows} totals {totalsRows} {CellValue.Show(string.Join("|", columns))}";

	/// <summary>A defined name, as the oracle tests compare it: whether it is hidden, and what it refers to.</summary>
	/// <param name="name">The name.</param>
	/// <returns>The description, such as <c>shown =Report!$B$4:$G$15</c>.</returns>
	public static string NameText(ExcelDefinedName name) => $"{(name.Hidden ? "hidden" : "shown")} ={name.RefersTo}";

	/// <summary>Describes the differences between two readings of a workbook, one line per cell, ordered.</summary>
	/// <param name="ours">CsvHelper.Excel's cells.</param>
	/// <param name="theirs">An oracle's cells, each with a value or the reason it can't be compared.</param>
	/// <param name="sheets">The sheets to compare: those both have.</param>
	/// <returns>The differences, such as <c>Data!B3: ours Number:42, theirs Text:42</c>.</returns>
	public static List<string> Differences(SheetCells ours, SheetCells theirs, IEnumerable<string> sheets)
	{
		var differences = new List<string>();
		foreach (var sheet in sheets)
		{
			var mine = ours.TryGetValue(sheet, out var a) ? a : [];
			var other = theirs.TryGetValue(sheet, out var b) ? b : [];
			foreach (var key in mine.Keys.Union(other.Keys).OrderBy(k => k.Row).ThenBy(k => k.Column))
			{
				var hasMine = mine.TryGetValue(key, out var x);
				var hasOther = other.TryGetValue(key, out var y);
				if (hasMine && hasOther && Same(x, y))
				{
					continue;
				}

				var location = new SheetLocation(sheet).Cell(key.Column, key.Row);
				differences.Add($"{location}: ours {(hasMine ? x.ToString() : "valueless")}, theirs {(hasOther ? y.ToString() : "valueless")}");
			}
		}

		return differences;
	}

	/// <summary>
	/// Whether an oracle's value is ours: the same text and kind, or the same number of the same kind. A date or duration
	/// an oracle gives as a .NET value is the same as our serial within a few milliseconds, since the .NET value is
	/// rounded to the millisecond.
	/// </summary>
	/// <param name="ours">CsvHelper.Excel's value.</param>
	/// <param name="theirs">The oracle's value.</param>
	/// <returns>Whether they are the same.</returns>
	public static bool Same(CellValue ours, CellValue theirs)
	{
		if (ours == theirs)
		{
			return true;
		}

		if (ours.Kind != theirs.Kind || ours.Kind is not (SheetCellKind.Number or SheetCellKind.DateNumber or SheetCellKind.Duration)
			|| !double.TryParse(ours.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var a)
			|| !double.TryParse(theirs.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var b))
		{
			return false;
		}

		return ours.Kind == SheetCellKind.Number ? a == b : Math.Abs(a - b) < 1e-7;
	}

	/// <summary>
	/// The cells with dates and durations as .NET values, as the public reader converts them (<c>TryParse&lt;DateTime&gt;</c>
	/// and <c>TryParse&lt;TimeSpan&gt;</c>), for oracles that give .NET values: a date's text is <see cref="DateText"/>, a
	/// duration's <see cref="DurationText"/>. A cell that doesn't convert, such as serial 60 (1900-02-29), keeps its serial.
	/// </summary>
	/// <param name="file">The workbook, relative to <see cref="Folder"/>.</param>
	/// <param name="cells">Its cells, as <see cref="Read"/> gives them.</param>
	/// <returns>The cells, each date and duration converted.</returns>
	public static SheetCells AsDotNet(string file, SheetCells cells)
	{
		using var workbook = OpenWorkbook(file);
		var result = new SheetCells();
		var options = new ExcelReaderOptions { Csv = new CsvReaderOptions { HasHeader = false, SkipEmptyLines = false } };
		foreach (var sheet in workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet && cells.ContainsKey(s.Name)))
		{
			var source = cells[sheet.Name];
			var converted = new Dictionary<(long Row, int Column), CellValue>(source);
			using var reader = workbook.OpenReader(sheet, options);
			var row = 0L;
			while (reader.Read())
			{
				row++;
				for (var column = 0; column < reader.FieldCount; column++)
				{
					if (!source.TryGetValue((row, column), out var value))
					{
						continue;
					}

					if (value.Kind == SheetCellKind.DateNumber && reader.TryParse<DateTime>(column, out var date))
					{
						converted[(row, column)] = new CellValue(DateText(date), SheetCellKind.DateNumber);
					}
					else if (value.Kind == SheetCellKind.Duration && reader.TryParse<TimeSpan>(column, out var duration))
					{
						converted[(row, column)] = new CellValue(DurationText(duration), SheetCellKind.Duration);
					}
				}
			}

			result[sheet.Name] = converted;
		}

		return result;
	}

	/// <summary>A date as the .NET oracles are compared: ISO 8601 to the millisecond.</summary>
	/// <param name="date">The date.</param>
	/// <returns>The text.</returns>
	public static string DateText(DateTime date) => date.ToString("yyyy-MM-dd'T'HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture);

	/// <summary>A duration as the .NET oracles are compared: .NET's constant form (<c>1.12:00:00</c>).</summary>
	/// <param name="duration">The duration.</param>
	/// <returns>The text.</returns>
	public static string DurationText(TimeSpan duration) => duration.ToString("c", System.Globalization.CultureInfo.InvariantCulture);

	/// <summary>
	/// The cells with dates and durations as numbers, for an oracle that reads cells without their number formats (the
	/// Open XML SDK's): which formats are dates is <c>NumberFormatsTests</c>' to check, against Excel's answers.
	/// </summary>
	/// <param name="cells">The cells.</param>
	/// <returns>The same cells, each date or duration a number.</returns>
	public static SheetCells WithoutDates(SheetCells cells)
	{
		var result = new SheetCells();
		foreach (var sheet in cells)
		{
			result[sheet.Key] = sheet.Value.ToDictionary(
				pair => pair.Key,
				pair => pair.Value.Kind is SheetCellKind.DateNumber or SheetCellKind.Duration ? new CellValue(pair.Value.Text, SheetCellKind.Number) : pair.Value);
		}

		return result;
	}

	/// <summary>Decodes the <c>_xHHHH_</c> escapes of a text with a regular expression, then as UTF-8 (a lone surrogate becomes U+FFFD).</summary>
	/// <param name="text">The text, with its XML decoded.</param>
	/// <returns>The decoded text.</returns>
	public static string DecodeEscapes(string text)
	{
		var decoded = System.Text.RegularExpressions.Regex.Replace(text, "_x([0-9A-Fa-f]{4})_", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());

		return Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(decoded));
	}
}
