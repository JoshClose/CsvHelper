using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Package;
using CsvHelper.Excel.Tests.Xls;
using CsvHelper.Excel.Tests.Xml;

namespace CsvHelper.Excel.Tests.Sheet.Assembler;

/// <summary>
/// A way of reading a sheet in every format: synchronously or not, whole reads or a byte at a time (the <c>.xlsx</c> part
/// through <see cref="ScanMode"/>'s window, the fake sheet through its records, the BIFF12 part through a window of
/// <see cref="Biff12Records.MinimumSize"/> bytes that refills, compacts and grows at every record), and the records a fill
/// takes.
/// </summary>
/// <param name="Async">Whether to read asynchronously.</param>
/// <param name="Trickle">Whether the stream returns one byte per read.</param>
/// <param name="PerFill">The records a fill takes.</param>
internal sealed record AssemblyMode(bool Async, bool Trickle, int PerFill)
{
	/// <summary>Every mode: sync and async, whole and one-byte reads, fills of every record and of one.</summary>
	public static IReadOnlyList<AssemblyMode> All { get; } =
		[.. from trickle in new[] { false, true } from async in new[] { false, true } from perFill in new[] { int.MaxValue, 1 } select new AssemblyMode(async, trickle, perFill)];

	/// <summary>The <c>.xlsx</c> scan mode of the same reads, its fast paths on, as readers read.</summary>
	public ScanMode Xml => ScanMode.All[(Trickle ? 4 : 0) + (Async ? 1 : 0)];

	/// <inheritdoc/>
	public override string ToString() => $"{(Async ? "async" : "sync")}, {(Trickle ? "one byte a read" : "whole reads")}, {(PerFill == 1 ? "a record" : "every record")} a fill";
}

/// <summary>
/// A format <see cref="Assembled"/> reads a <see cref="SheetSpec"/> in: its name, its emitter, and the opener of its scanners
/// over the bytes it emits.
/// </summary>
/// <param name="Name">The format's name, for failures.</param>
/// <param name="Emit">Writes a sheet in the format.</param>
/// <param name="Opener">The opener of a scanner over the sheet's bytes, in a mode, with the shared strings and the sheet's name.</param>
internal sealed record SpecFormat(string Name, Func<SheetSpec, byte[]> Emit, Func<byte[], AssemblyMode, SharedStrings, string, ScannerOpener> Opener)
{
	/// <summary><c>.xlsx</c>, through <see cref="SheetScanner"/>: the reference the other formats are held to.</summary>
	public static SpecFormat Xlsx { get; } = new(".xlsx", s => Encoding.UTF8.GetBytes(s.Xml()), Assembled.XmlOpener);

	/// <summary>
	/// The test-only fake format, through <see cref="FakeSheetScanner"/> and <see cref="RowAssembler"/>. It holds a formula's
	/// saved value alone, so it holds no reading of formulas as text of a sheet with formulas (Phase 10's step 15b).
	/// </summary>
	public static SpecFormat Fake { get; } = new("fake", s => s.Fake(), Assembled.FakeOpener) { Holds = (s, reading) => !s.HasFormulas || reading?.Formulas != ExcelFormulas.FormulaText };

	/// <summary>
	/// <c>.xlsb</c>'s BIFF12, written by <see cref="XlsbSheets.Of"/>, through <see cref="XlsbSheetScanner"/> and
	/// <see cref="RowAssembler"/> (Phase 10's step 11). Its records are shorter than the <c>.xlsx</c> cells, so it charges
	/// alike only where no value has bytes beyond its record (<see cref="XlsbSheets.ChargesBeyondRecords"/>).
	/// </summary>
	public static SpecFormat Xlsb { get; } = new(".xlsb", XlsbSheets.Of, Assembled.XlsbOpener) { ChargesAlike = (s, strings) => !XlsbSheets.ChargesBeyondRecords(s, strings) };

	/// <summary>
	/// <c>.xls</c>'s BIFF8, written by <see cref="XlsSheets.Of"/>, through <see cref="XlsSheetScanner"/> and
	/// <see cref="RowAssembler"/> on the <c>.xls</c> grid (Phase 10's step 13). It holds only the sheets and readings within
	/// that grid (<see cref="XlsSheets.Holds"/>), and charges alike only where no value has bytes beyond its record, as BIFF12;
	/// <see cref="AssemblerFuzzTests"/> holds it to its own charges where one has.
	/// </summary>
	public static SpecFormat Xls { get; } = new(".xls", XlsSheets.Of, Assembled.XlsOpener)
	{
		ChargesAlike = (s, strings) => !XlsSheets.ChargesBeyondRecords(s, strings),
		Holds = (s, reading) => XlsSheets.Holds(s) && (reading?.Layout is null || (reading.Layout.FirstRow <= XlsSheets.GridRows && reading.Layout.FirstColumn < XlsSheets.GridColumns)),
	};

	/// <summary>
	/// The formats read through <see cref="RowAssembler"/>, each held to <see cref="Xlsx"/>'s outcome: the fake format, BIFF8
	/// and BIFF12, last, so that the error and the charges a test is given are BIFF12's where it reads, as before step 13.
	/// </summary>
	public static IReadOnlyList<SpecFormat> Others { get; } = [Fake, Xls, Xlsb];

	/// <summary>
	/// Whether a sheet's charges in the format are the <c>.xlsx</c>'s, with these shared strings: the bytes a value has
	/// beyond its record depend on the record's length, which differs between the formats. Gaps, padding, missing rows and
	/// fills charge alike in every format; a format whose records are shorter than the <c>.xlsx</c>'s cells is compared under
	/// a budget only where no value has bytes beyond its record. Always, by default.
	/// </summary>
	public Func<SheetSpec, SharedStrings, bool> ChargesAlike { get; init; } = (_, _) => true;

	/// <summary>Whether the format can hold a sheet and its reading so that it reads as the <c>.xlsx</c> does. Always, by default.</summary>
	public Func<SheetSpec, CellReading?, bool> Holds { get; init; } = (_, _) => true;
}

/// <summary>Opens a sheet's scanner in one format, with a reading and a budget.</summary>
/// <param name="reading">The area, held record, hidden and merged cells, styles and formatter.</param>
/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
/// <param name="budget">The stream the scanner's charges count toward, or <see langword="null"/>.</param>
/// <returns>The scanner.</returns>
internal delegate ISheetScanner ScannerOpener(CellReading reading, bool skipEmptyRows, LimitedReadStream? budget);

/// <summary>
/// Reads a <see cref="SheetSpec"/> in every format, <c>.xlsx</c> through <see cref="SheetScanner"/> and the fake format and
/// BIFF12 through <see cref="RowAssembler"/>, in every <see cref="AssemblyMode"/>, and checks that they give the same outcome in
/// each: every fill's records, each record's row and each field's bytes, kind and style, the fields of a record an error
/// left unended, and the error (its type, its message but for the byte offset and the part's name, its location and its
/// line); under a budget, the same bytes charged. Their record is the suite's (Phase 10's recommendation 30).
/// </summary>
internal static class Assembled
{
	/// <summary>The window's size limit, and a record's.</summary>
	public const long MaxSize = 1 << 20;

	/// <summary>The part's name of a sheet in BIFF12: an <c>.xlsb</c>'s first worksheet's.</summary>
	public const string XlsbPartName = "xl/worksheets/sheet1.bin";

	/// <summary>The workbook whose budget the budget's charges count toward: its parts are never read.</summary>
	private static readonly TestPackage BudgetPackage = TestPackage.Workbook("Data");

	/// <summary>The byte offset and the part's name in a sheet's error message, which differ between the formats.</summary>
	private static readonly Regex Place = new(@"at byte \d+ of (.*?): ", RegexOptions.CultureInvariant);

	/// <summary>The part's name in a limit's message.</summary>
	private static readonly Regex LimitPart = new(@"^Reading (?:the Workbook stream|\S+) takes", RegexOptions.CultureInvariant);

	/// <summary>A BIFF12 column record's first column outside the grid, in its own words (from 0), which the <c>.xlsx</c> says of a <c>col</c>'s <c>min</c>.</summary>
	private static readonly Regex ColumnFirst = new(@"a BrtColInfo's first column \(colFirst\), (-?\d+), is not one of the grid's \(0 to (\d+)\)", RegexOptions.CultureInvariant);

	/// <summary>A shared string's index past BIFF8's signed range, which an <c>.xlsx</c> says as a negative number (<c>-1</c>).</summary>
	private static readonly Regex SharedIndex = new(@"its value, ""(\d+)"", is not a shared string index", RegexOptions.CultureInvariant);

	/// <summary>A binary column record's last column before its first, in its own words (from 0), which the <c>.xlsx</c> says of a <c>col</c>'s <c>max</c>.</summary>
	private static readonly Regex ColumnLast = new(@"a (?:BrtColInfo|ColInfo)'s last column \(colLast\), (-?\d+), is before its first, (-?\d+)", RegexOptions.CultureInvariant);

	/// <summary>
	/// Reads a sheet in both formats in every mode, checks that they agree, and gives the records of the first mode (all the
	/// modes give the same records); when the reads throw, throws the fake format's exception, after checking that every
	/// mode threw the same.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="reading">The reading, or <see langword="null"/> for <see cref="CellReading.Default"/>.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="strings">The shared strings, or <see langword="null"/> for none.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <param name="styled">Whether the descriptions have the fields' styles.</param>
	/// <returns>The records, described (<see cref="CapturedRecord.ToString"/>, or <see cref="CapturedRecord.Styled"/>).</returns>
	public static async Task<List<string>> ReadAsync(
		SheetSpec spec, CellReading? reading = null, bool skipEmptyRows = true, SharedStrings? strings = null, string sheetName = "Data", bool styled = false)
	{
		var (records, _) = await ReadChargedAsync(spec, reading, skipEmptyRows, strings, sheetName, styled, null);

		return records;
	}

	/// <summary>
	/// Reads a sheet in both formats in every mode, as <see cref="ReadAsync"/> does, under a budget of
	/// <paramref name="allowance"/> bytes (<see langword="null"/> for none), which only the scanners' charges count toward:
	/// the sheets' bytes are read uncounted.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="reading">The reading, or <see langword="null"/> for <see cref="CellReading.Default"/>.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="strings">The shared strings, or <see langword="null"/> for none.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <param name="styled">Whether the descriptions have the fields' styles.</param>
	/// <param name="allowance">The budget's bytes, or <see langword="null"/> for none.</param>
	/// <returns>The records, and the bytes charged (0 without a budget).</returns>
	public static async Task<(List<string> Records, long Charged)> ReadChargedAsync(
		SheetSpec spec, CellReading? reading, bool skipEmptyRows, SharedStrings? strings, string sheetName, bool styled, long? allowance)
	{
		reading ??= CellReading.Default;
		strings ??= SharedStrings.Empty;

		// Under a budget, a format is held to the .xlsx's charges where they are alike.
		return await CompareAsync(
			spec, styled, (format, bytes, mode) => ReadOneAsync(format.Opener(bytes, mode, strings, sheetName), reading, skipEmptyRows, mode, allowance),
			format => format.Holds(spec, reading) && (allowance is null || format.ChargesAlike(spec, strings)));
	}

	/// <summary>
	/// Reads a sheet's records after its header row in both formats in every mode, as opening a reader with
	/// <see cref="ExcelReaderOptions.HeaderRow"/> does (<see cref="Sheets.ReadAfterHeaderAsync"/>): a scanner of the rows the
	/// header can be in finds it (<see cref="HeaderSearch"/>), then a scanner of the rows after it reads them, the header
	/// first. Checks that the formats agree, as <see cref="ReadAsync"/> does.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="headerRow">The header row asked for.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="strings">The shared strings, or <see langword="null"/> for none.</param>
	/// <param name="reading">The reading, or <see langword="null"/> for <see cref="CellReading.Default"/>.</param>
	/// <param name="csv">The reader's options, which the search's probes read with; <see langword="null"/> for the defaults.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <param name="styled">Whether the descriptions have the fields' styles.</param>
	/// <returns>The records, described.</returns>
	public static async Task<List<string>> ReadAfterHeaderAsync(
		SheetSpec spec, ExcelHeaderRow headerRow, bool skipEmptyRows = true, SharedStrings? strings = null, CellReading? reading = null, CsvReaderOptions? csv = null,
		string sheetName = "Data", bool styled = false)
	{
		reading ??= CellReading.Default;
		strings ??= SharedStrings.Empty;
		var (records, _) = await CompareAsync(
			spec, styled, (format, bytes, mode) => ReadAfterHeaderOneAsync(format.Opener(bytes, mode, strings, sheetName), headerRow, reading, skipEmptyRows, csv, mode),
			format => format.Holds(spec, reading));

		return records;
	}

	/// <summary>The opener of an <c>.xlsx</c> part's scanner, as <see cref="Sheets.Open"/> opens it, but with the budget apart from the part's stream.</summary>
	/// <param name="xml">The part.</param>
	/// <param name="mode">How to read it.</param>
	/// <param name="strings">The shared strings.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <returns>The opener.</returns>
	public static ScannerOpener XmlOpener(byte[] xml, AssemblyMode mode, SharedStrings strings, string sheetName) => (reading, skipEmptyRows, budget) =>
	{
		var scan = mode.Xml;
		Stream stream = scan.Trickle ? new TrickleStream(xml) : new MemoryStream(xml);
		var merged = reading.FillMergedCells ? Sheets.FindMergedCells(xml, scan, sheetName, MaxSize) : null;
		var scanner = new XmlScanner(new XmlWindow(stream, Sheets.PartName, MaxSize, scan.WindowSize)) { RawSkips = scan.RawSkips };
		var sheet = new SheetScanner(
			scanner, sheetName, strings, reading.Styles, skipEmptyRows, budget, reading.Date1904, reading.ErrorCells, reading.Formulas, reading.Layout, reading.SkipHiddenRows,
			reading.SkipHiddenColumns, merged, reading.Formatter, fastCells: scan.FastCells);
		if (reading.Held is not null)
		{
			sheet.HoldFirstRecord(reading.Held);
		}

		return sheet;
	};

	/// <summary>
	/// The opener of a BIFF12 sheet's scanner (<see cref="XlsbSheetScanner"/>), its merged ranges found first by the pre-pass
	/// when they fill (<see cref="XlsbMergedCells"/>); in the one-byte modes, its window starts at
	/// <see cref="Biff12Records.MinimumSize"/> bytes.
	/// </summary>
	/// <param name="part">The sheet's part.</param>
	/// <param name="mode">How to read it.</param>
	/// <param name="strings">The shared strings.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <returns>The opener.</returns>
	public static ScannerOpener XlsbOpener(byte[] part, AssemblyMode mode, SharedStrings strings, string sheetName) => (reading, skipEmptyRows, budget) =>
	{
		var window = mode.Trickle ? Biff12Records.MinimumSize : Biff12Records.DefaultSize;
		MergedCells? merged = null;
		if (reading.FillMergedCells)
		{
			using var records = new Biff12Records(new MemoryStream(part), XlsbPartName, MaxSize, window);
			merged = SyncOrAsync.Result(XlsbMergedCells.ReadAsync(records, sheetName, MaxSize, false, CancellationToken.None));
		}

		Stream stream = mode.Trickle ? new TrickleStream(part) : new MemoryStream(part);
		var sheet = new XlsbSheetScanner(
			new Biff12Records(stream, XlsbPartName, MaxSize, window), sheetName, strings, reading.Styles, skipEmptyRows, budget, reading.ErrorCells, reading.Layout,
			reading.SkipHiddenRows, reading.SkipHiddenColumns, merged, reading.Formatter, Formulas(FormulaLayout.Biff12, reading, sheetName));
		if (reading.Held is not null)
		{
			sheet.HoldFirstRecord(reading.Held);
		}

		return sheet;
	};

	/// <summary>
	/// The opener of a BIFF8 sheet's scanner (<see cref="XlsSheetScanner"/>) over its substream, its merged ranges found first
	/// by the walk when they fill (<see cref="XlsMergedCells"/>); in the one-byte modes, its window starts at
	/// <see cref="Biff8Records.MinimumSize"/> bytes, over a stream that gives a byte a read.
	/// </summary>
	/// <param name="substream">The sheet's substream, from its <c>BOF</c>.</param>
	/// <param name="mode">How to read it.</param>
	/// <param name="strings">The shared strings.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <returns>The opener.</returns>
	public static ScannerOpener XlsOpener(byte[] substream, AssemblyMode mode, SharedStrings strings, string sheetName) => (reading, skipEmptyRows, budget) =>
	{
		var window = mode.Trickle ? Biff8Records.MinimumSize : Biff8Records.DefaultSize;
		MergedCells? merged = null;
		if (reading.FillMergedCells)
		{
			using var records = new Biff8Records(new MemoryStream(substream), MaxSize, window);
			merged = SyncOrAsync.Result(XlsMergedCells.ReadAsync(records, sheetName, MaxSize, false, CancellationToken.None));
		}

		Stream stream = mode.Trickle ? new SeekableTrickle(substream, 1) : new MemoryStream(substream);
		var sheet = new XlsSheetScanner(
			new Biff8Records(stream, MaxSize, window), sheetName, strings, reading.Styles, skipEmptyRows, budget, null, reading.ErrorCells, reading.Layout, reading.SkipHiddenRows,
			reading.SkipHiddenColumns, merged, reading.Formatter, Formulas(FormulaLayout.Biff8, reading, sheetName));
		if (reading.Held is not null)
		{
			sheet.HoldFirstRecord(reading.Held);
		}

		return sheet;
	};

	/// <summary>
	/// What a binary scanner reads formulas as text with, when the reading asks (Phase 10's step 15b): a workbook of the one
	/// sheet, without names or extern sheets, whose groups take at most <see cref="MaxSize"/>.
	/// </summary>
	/// <param name="layout">The format's layout.</param>
	/// <param name="reading">The reading.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <returns>What the scanner takes, or <see langword="null"/> when formulas read as their values.</returns>
	public static SheetFormulas? Formulas(FormulaLayout layout, CellReading reading, string sheetName) =>
		reading.Formulas == ExcelFormulas.FormulaText ? new SheetFormulas(new FormulaContext(layout, [sheetName], [], ExternSheets.None), 0, MaxSize) : null;

	/// <summary>The opener of a fake sheet's scanner (<see cref="FakeSheetScanner"/>), its merged ranges found first when they fill.</summary>
	/// <param name="fake">The sheet's bytes.</param>
	/// <param name="mode">How to read it.</param>
	/// <param name="strings">The shared strings.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <returns>The opener.</returns>
	public static ScannerOpener FakeOpener(byte[] fake, AssemblyMode mode, SharedStrings strings, string sheetName) => (reading, skipEmptyRows, budget) =>
	{
		var merged = reading.FillMergedCells
			? SyncOrAsync.Result(FakeFormat.FindMergedCellsAsync(new MemoryStream(fake), FakeFormat.PartName, sheetName, MaxSize, false, CancellationToken.None))
			: null;
		Stream stream = mode.Trickle ? new TrickleStream(fake) : new MemoryStream(fake);
		var sheet = new FakeSheetScanner(
			stream, FakeFormat.PartName, sheetName, strings, reading.Styles, skipEmptyRows, budget, reading.ErrorCells, reading.Layout, reading.SkipHiddenRows,
			reading.SkipHiddenColumns, merged, reading.Formatter, MaxSize);
		if (reading.Held is not null)
		{
			sheet.HoldFirstRecord(reading.Held);
		}

		return sheet;
	};

	/// <summary>
	/// A sheet's error message without what differs between the formats: the byte offset and the part's name, the shared
	/// strings part's name an <c>.xlsb</c>'s message gives (<c>xl/sharedStrings.bin</c> for the <c>.xlsx</c>'s <c>.xml</c>),
	/// and a BIFF12 column record's words for its columns (<c>colFirst</c> and <c>colLast</c>, from 0) for the <c>.xlsx</c>'s.
	/// </summary>
	/// <param name="message">The message.</param>
	/// <returns>The message, its place replaced.</returns>
	public static string Normalize(string message)
	{
		var placeless = LimitPart.Replace(Place.Replace(message, "at byte # of #: "), "Reading # takes").Replace("xl/sharedStrings.bin", "xl/sharedStrings.xml")
			.Replace("the workbook's shared strings (SST)", "xl/sharedStrings.xml");
		placeless = SharedIndex.Replace(placeless, m => $"its value, \"{unchecked((int)uint.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))}\", is not a shared string index");
		placeless = ColumnFirst.Replace(placeless, m => $"the attribute min=\"{Number(m.Groups[1].Value) + 1}\" is not a column's number (1 to {Number(m.Groups[2].Value) + 1})");

		return ColumnLast.Replace(placeless, m => $"a col's max, {Number(m.Groups[1].Value) + 1}, is before its min, {Number(m.Groups[2].Value) + 1}");

		static long Number(string text) => long.Parse(text, CultureInfo.InvariantCulture);
	}

	/// <summary>Reads a sheet to its end, or to what it throws, and describes the outcome, under a budget when one is given.</summary>
	/// <param name="open">Opens the scanner.</param>
	/// <param name="reading">The reading.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="mode">How to read it.</param>
	/// <param name="allowance">The budget's bytes, or <see langword="null"/> for none.</param>
	/// <returns>A task whose result is the outcome.</returns>
	public static async Task<AssemblyOutcome> ReadOneAsync(ScannerOpener open, CellReading reading, bool skipEmptyRows, AssemblyMode mode, long? allowance)
	{
		var outcome = new AssemblyOutcome(mode.PerFill);
		PackageArchive? archive = null;
		try
		{
			LimitedReadStream? budget = null;
			var start = 0L;
			if (allowance is { } bytes)
			{
				archive = await BudgetPackage.OpenAsync(false);
				start = archive.Guard.Total;
				budget = new LimitedReadStream(new MemoryStream(), archive, Sheets.PartName, long.MaxValue, start + bytes);
			}

			try
			{
				using var sheet = open(reading, skipEmptyRows, budget);
				await FillAllAsync(sheet, outcome, mode.Async);
			}
			catch (Exception e) when (e is CsvFormatException or InvalidDataException)
			{
				outcome.Threw(e);
			}

			if (archive is not null)
			{
				outcome.Charged(archive.Guard.Total - start);
			}

			return outcome;
		}
		finally
		{
			archive?.Dispose();
		}
	}

	/// <summary>Fills a scanner until it has no more records, each fill into the outcome.</summary>
	/// <param name="sheet">The scanner.</param>
	/// <param name="outcome">Takes the records.</param>
	/// <param name="async">Whether to fill asynchronously.</param>
	/// <returns>A task that completes after the last fill.</returns>
	public static async Task FillAllAsync(ISheetScanner sheet, AssemblyOutcome outcome, bool async)
	{
		var target = new OutcomeTarget(outcome);
		var more = true;
		while (more)
		{
			outcome.StartFill();
			more = async ? await sheet.FillAsync(target, CancellationToken.None) : sheet.Fill(target);
			outcome.EndFill(more);
		}
	}

	/// <summary>Reads a sheet after its header row in one format, as <see cref="ReadAfterHeaderAsync"/> describes.</summary>
	/// <param name="open">Opens the scanners.</param>
	/// <param name="headerRow">The header row asked for.</param>
	/// <param name="reading">The reading.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="csv">The reader's options, or <see langword="null"/> for the defaults.</param>
	/// <param name="mode">How to read it.</param>
	/// <returns>A task whose result is the outcome.</returns>
	private static async Task<AssemblyOutcome> ReadAfterHeaderOneAsync(
		ScannerOpener open, ExcelHeaderRow headerRow, CellReading reading, bool skipEmptyRows, CsvReaderOptions? csv, AssemblyMode mode)
	{
		var outcome = new AssemblyOutcome(mode.PerFill);
		try
		{
			var area = reading.Layout ?? SheetLayout.Sheet;
			var searching = reading.With(HeaderSearch.SearchArea(headerRow, area), null, reading.SkipHiddenRows && headerRow.Row == 0);
			SheetLayout layout;
			HeldRecord held;
			using (var search = open(searching, true, null))
			{
				var options = new ExcelReaderOptions { ErrorCells = reading.ErrorCells, Formulas = reading.Formulas, Csv = csv ?? CsvReaderOptions.Default };
				(layout, held) = await HeaderSearch.RunAsync(search, headerRow, area, options, reading.Date1904, reading.Formatter, mode.Async, CancellationToken.None);
			}

			using var sheet = open(reading.With(layout, held, reading.SkipHiddenRows), skipEmptyRows, null);
			await FillAllAsync(sheet, outcome, mode.Async);
		}
		catch (Exception e) when (e is CsvFormatException or InvalidDataException or KeyNotFoundException)
		{
			outcome.Threw(e);
		}

		return outcome;
	}

	/// <summary>
	/// Reads in every mode in each format, fails with both outcomes where a format read through <see cref="RowAssembler"/>
	/// differs from <c>.xlsx</c>, and gives the first mode's records; when the reads threw, throws the last format's
	/// exception, every mode having thrown the same. A format <c>compares</c> leaves out isn't read.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="styled">Whether the descriptions have the fields' styles.</param>
	/// <param name="read">Reads the sheet's bytes in a format, in a mode.</param>
	/// <param name="compares">Whether a format is held to the <c>.xlsx</c>'s outcome for this sheet; the fake format always is, but for a sheet with formulas, which it holds as <c>compares</c> says.</param>
	/// <returns>A task whose result is the records and the bytes charged.</returns>
	private static async Task<(List<string> Records, long Charged)> CompareAsync(
		SheetSpec spec, bool styled, Func<SpecFormat, byte[], AssemblyMode, Task<AssemblyOutcome>> read, Func<SpecFormat, bool> compares)
	{
		var reference = SpecFormat.Xlsx.Emit(spec);
		var others = SpecFormat.Others.Where(f => (f == SpecFormat.Fake && !spec.HasFormulas) || compares(f)).Select(f => (Format: f, Bytes: f.Emit(spec))).ToList();
		List<string>? first = null;
		Exception? error = null;
		var charged = 0L;
		foreach (var mode in AssemblyMode.All)
		{
			var xlsx = await read(SpecFormat.Xlsx, reference, mode);
			AssemblyOutcome? last = null;
			foreach (var (format, bytes) in others)
			{
				last = await read(format, bytes, mode);
				AssertSame(xlsx, last, spec, mode, format);
			}

			var records = last!.Records.Select(r => styled ? r.Styled() : r.ToString()).ToList();
			if (first is null)
			{
				first = records;
				error = last.Error;
				charged = last.ChargedBytes;
			}
			else
			{
				Assert.True(first.SequenceEqual(records), $"In mode '{mode}', the records differ from the first mode's:\n{string.Join("\n", records)}\nagainst\n{string.Join("\n", first)}");
				Assert.True((error is null) == (last.Error is null) && (error is null || Normalize(error.Message) == Normalize(last.Error!.Message)), $"In mode '{mode}', the error differs from the first mode's.");
			}
		}

		if (error is not null)
		{
			System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
		}

		return (first!, charged);
	}

	/// <summary>Fails, with both outcomes and the sheet, when a format's outcome differs from <c>.xlsx</c>'s.</summary>
	/// <param name="xml">The <c>.xlsx</c> outcome.</param>
	/// <param name="fake">The other format's outcome.</param>
	/// <param name="spec">The sheet.</param>
	/// <param name="mode">The mode.</param>
	/// <param name="format">The other format; <see langword="null"/> for <see cref="SpecFormat.Fake"/>.</param>
	public static void AssertSame(AssemblyOutcome xml, AssemblyOutcome fake, SheetSpec spec, AssemblyMode mode, SpecFormat? format = null)
	{
		var xmlText = xml.ToString();
		var fakeText = fake.ToString();
		if (xmlText == fakeText)
		{
			return;
		}

		var xmlLines = xmlText.Split('\n');
		var fakeLines = fakeText.Split('\n');
		var line = 0;
		while (line < xmlLines.Length && line < fakeLines.Length && xmlLines[line] == fakeLines[line])
		{
			line++;
		}

		throw new Xunit.Sdk.XunitException(
			$"In mode '{mode}', SheetScanner and RowAssembler differ at line {line + 1}.\nSheetScanner (.xlsx):\n{xmlText}\nRowAssembler ({(format ?? SpecFormat.Fake).Name}):\n{fakeText}\nThe sheet:\n{spec}");
	}
}

/// <summary>
/// What a read gave, as <see cref="Assembled"/> compares it: each fill's records and fields (kind, style and bytes), an
/// unended record's fields, the error with its message's place normalized (<see cref="Assembled.Normalize"/>), its location
/// and line, and the bytes charged; and the records, for the suite's expectations. It checks the target's rules as
/// <see cref="Captured"/> does.
/// </summary>
/// <param name="perFill">The records a fill takes.</param>
internal sealed class AssemblyOutcome(int perFill)
{
	private readonly StringBuilder text = new();
	private List<(string Text, SheetCellKind Kind)> fields = [];
	private List<int> styles = [];
	private byte[]? room;
	private int recordsThisFill;

	/// <summary>The records ended, in order.</summary>
	public List<CapturedRecord> Records { get; } = [];

	/// <summary>What the read threw, or <see langword="null"/>.</summary>
	public Exception? Error { get; private set; }

	/// <summary>The bytes the budget was charged, or 0 without one.</summary>
	public long ChargedBytes { get; private set; }

	/// <summary>Whether the fill has written as many records as it takes.</summary>
	public bool IsFull => recordsThisFill >= perFill;

	/// <summary>Starts a fill.</summary>
	public void StartFill()
	{
		recordsThisFill = 0;
		text.Append("fill\n");
	}

	/// <summary>Checks a fill that returned: whole records, at least one when more are to come, no more than it takes.</summary>
	/// <param name="more">What the fill returned.</param>
	public void EndFill(bool more)
	{
		Assert.True(room is null && fields.Count == 0, "A fill left a record unended.");
		Assert.True(recordsThisFill <= perFill, $"A fill wrote {recordsThisFill} records, past the {perFill} it takes.");
		if (more)
		{
			Assert.True(recordsThisFill > 0, "A fill that said more records are to come wrote none.");
		}
	}

	/// <summary>Adds a field.</summary>
	/// <param name="utf8">The value.</param>
	/// <param name="kind">The kind.</param>
	/// <param name="style">The style, or -1 for none.</param>
	public void AddField(ReadOnlySpan<byte> utf8, SheetCellKind kind, int style)
	{
		Assert.True(room is null, "A call between GetFieldSpan and CommitField.");
		Field(utf8, kind, style);
	}

	/// <summary>Gives exactly the room asked for, so that a value longer than its hint fails.</summary>
	/// <param name="sizeHint">The room asked for.</param>
	/// <returns>The room.</returns>
	public Span<byte> GetFieldSpan(int sizeHint)
	{
		Assert.True(room is null, "A call between GetFieldSpan and CommitField.");
		Assert.True(sizeHint >= 0);
		room = new byte[sizeHint];

		return room;
	}

	/// <summary>Adds the field written into the room.</summary>
	/// <param name="length">The value's length.</param>
	/// <param name="kind">The kind.</param>
	/// <param name="style">The style, or -1 for none.</param>
	public void CommitField(int length, SheetCellKind kind, int style)
	{
		Assert.True(room is not null, "CommitField without GetFieldSpan.");
		var written = room!;
		Assert.InRange(length, 0, written.Length);
		room = null;
		Field(written.AsSpan(0, length), kind, style);
	}

	/// <summary>Ends the record.</summary>
	/// <param name="row">Its row.</param>
	public void EndRecord(long row)
	{
		Assert.True(room is null, "A call between GetFieldSpan and CommitField.");
		text.Append(fields.Count == 0 ? "  (no fields)" : "").Append(" -> row ").Append(row.ToString(CultureInfo.InvariantCulture)).Append('\n');
		if (fields.Count == 0)
		{
			fields.Add(("", SheetCellKind.Empty));
			styles.Add(-1);
		}

		Records.Add(new CapturedRecord(row, fields, styles));
		fields = [];
		styles = [];
		recordsThisFill++;
	}

	/// <summary>Notes what the read threw, after the fields of a record it left unended, if any.</summary>
	/// <param name="e">The exception.</param>
	public void Threw(Exception e)
	{
		if (fields.Count > 0)
		{
			text.Append(" (unended)\n");
		}

		Error = e;
		var location = e is CsvFormatException format ? $" | location {format.Location ?? "none"} | line {format.LineNumber}" : "";
		text.Append($"threw {e.GetType().Name}: {Assembled.Normalize(e.Message)}{location}\n");
	}

	/// <summary>Notes the bytes the budget was charged.</summary>
	/// <param name="bytes">The bytes.</param>
	public void Charged(long bytes)
	{
		ChargedBytes = bytes;
		text.Append($"charged {bytes}\n");
	}

	/// <inheritdoc/>
	public override string ToString() => text.ToString();

	/// <summary>Writes a field: <c>Kind@style:bytes</c>, after a separator from the record's field before.</summary>
	/// <param name="utf8">The value.</param>
	/// <param name="kind">The kind.</param>
	/// <param name="style">The style, or -1 for none.</param>
	private void Field(ReadOnlySpan<byte> utf8, SheetCellKind kind, int style)
	{
		Assert.InRange(style, -1, (1 << 23) - 1);
		text.Append(fields.Count == 0 ? "  " : " | ").Append(kind);
		if (style >= 0)
		{
			text.Append('@').Append(style.ToString(CultureInfo.InvariantCulture));
		}

		var value = Encoding.UTF8.GetString(utf8.ToArray());
		text.Append(':');
		foreach (var c in value)
		{
			if (c < ' ' || c is '|' or '\\')
			{
				text.Append("\\x").Append(((int)c).ToString("X2", CultureInfo.InvariantCulture));
			}
			else
			{
				text.Append(c);
			}
		}

		fields.Add((value, kind));
		styles.Add(style);
	}
}

/// <summary>The <see cref="IRecordTarget"/> of <see cref="Assembled"/>'s reads: a struct over an <see cref="AssemblyOutcome"/>.</summary>
/// <param name="outcome">What it keeps the records in.</param>
internal readonly struct OutcomeTarget(AssemblyOutcome outcome) : IRecordTarget
{
	/// <inheritdoc/>
	public bool IsFull => outcome.IsFull;

	/// <inheritdoc/>
	public void AddField(ReadOnlySpan<byte> utf8, SheetCellKind kind) => outcome.AddField(utf8, kind, -1);

	/// <inheritdoc/>
	public void AddField(ReadOnlySpan<byte> utf8, SheetCellKind kind, int style)
	{
		Assert.True(style >= 0, "A field with a style of -1 given as styled.");
		outcome.AddField(utf8, kind, style);
	}

	/// <inheritdoc/>
	public Span<byte> GetFieldSpan(int sizeHint) => outcome.GetFieldSpan(sizeHint);

	/// <inheritdoc/>
	public void CommitField(int length, SheetCellKind kind) => outcome.CommitField(length, kind, -1);

	/// <inheritdoc/>
	public void CommitField(int length, SheetCellKind kind, int style)
	{
		Assert.True(style >= 0, "A field with a style of -1 given as styled.");
		outcome.CommitField(length, kind, style);
	}

	/// <inheritdoc/>
	public void EndRecord(long row) => outcome.EndRecord(row);
}
