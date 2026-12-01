using System.Text;
using CsvHelper.Excel.Tests.Package;
using CsvHelper.Excel.Tests.Xml;

namespace CsvHelper.Excel.Tests.Sheet;

/// <summary>
/// A way of reading a sheet: a <see cref="ScanMode"/>, with raw skips (<see cref="ScanMode.RawSkips"/>) and fast cells
/// (<see cref="ScanMode.FastCells"/>) on or off, the number of records after which a fill's target is full, and whether the
/// rows are read in segments (<see cref="SegmentTarget"/>).
/// </summary>
/// <param name="scan">How the part is read.</param>
/// <param name="recordsPerFill">The records a fill takes.</param>
/// <param name="segmentTarget">
/// 0 to read serially; otherwise the cut target of segments (<see cref="SegmentReads"/>): 1 cuts at every row start, 64 at
/// the first row start 64 bytes or more into each segment.
/// </param>
public sealed class SheetMode(ScanMode scan, int recordsPerFill, int segmentTarget = 0)
{
	/// <summary>
	/// Every scan mode with its fast paths on (raw skips and fast cells) and with both off, each with fills that take every
	/// record and fills that take one: 32 modes; and four segment modes, whole reads into a 64 KB window cut at every row
	/// start and at 64-byte targets, each with the fast paths on and off, a record a fill (<see cref="SegmentReads"/>): 36
	/// in all. A test that flips one switch alone does it with <see cref="WithRawSkips"/> or <see cref="WithFastCells"/>.
	/// </summary>
	public static IReadOnlyList<SheetMode> All { get; } =
	[
		.. ScanMode.All.SelectMany(s => new[] { s, s.WithRawSkips(false).WithFastCells(false) }).SelectMany(s => new[] { new SheetMode(s, int.MaxValue), new SheetMode(s, 1) }),
		.. new[] { 1, 64 }.SelectMany(t => new[] { new SheetMode(ScanMode.All[0], 1, t), new SheetMode(ScanMode.All[0].WithRawSkips(false).WithFastCells(false), 1, t) }),
	];

	/// <summary>How the part is read.</summary>
	public ScanMode Scan => scan;

	/// <summary>The records a fill takes.</summary>
	public int RecordsPerFill => recordsPerFill;

	/// <summary>0 for a serial read; otherwise the cut target of the segments the rows are read in (<see cref="SegmentReads"/>).</summary>
	public int SegmentTarget => segmentTarget;

	/// <summary>Whether the rows are read in segments once they can be (<see cref="SegmentReads"/>).</summary>
	public bool Segments => segmentTarget > 0;

	/// <summary>The same mode with raw skips on or off, and fast cells as they are.</summary>
	/// <param name="raw">Whether the sheet readers skip by a raw search.</param>
	/// <returns>The mode.</returns>
	public SheetMode WithRawSkips(bool raw) => new(scan.WithRawSkips(raw), recordsPerFill, segmentTarget);

	/// <summary>The same mode with fast cells on or off, and raw skips as they are.</summary>
	/// <param name="fast">Whether the sheet scanner reads the cells it can through its fast path.</param>
	/// <returns>The mode.</returns>
	public SheetMode WithFastCells(bool fast) => new(scan.WithFastCells(fast), recordsPerFill, segmentTarget);

	/// <inheritdoc/>
	public override string ToString() =>
		$"{scan.Name}, {Switches()}" + (recordsPerFill == int.MaxValue ? "" : $", {recordsPerFill} record per fill") +
		(segmentTarget switch { 0 => "", 1 => ", segments at every row start", _ => $", segments at {segmentTarget}-byte targets" });

	/// <summary>The switches, as <see cref="ToString"/> names them: both together when they agree.</summary>
	/// <returns>The description, such as <c>fast paths on</c>, or <c>raw skips on, fast cells off</c>.</returns>
	private string Switches()
	{
		if (scan.RawSkips == scan.FastCells)
		{
			return $"fast paths {(scan.RawSkips ? "on" : "off")} (raw skips and fast cells)";
		}

		return $"raw skips {(scan.RawSkips ? "on" : "off")}, fast cells {(scan.FastCells ? "on" : "off")}";
	}
}

/// <summary>
/// How a sheet's cells are read: the workbook's styles and date system, the error cells' policy, what cells with a formula
/// read as, the area read, and a record held to write first.
/// </summary>
/// <param name="styles">The workbook's styles, or <see langword="null"/> for none.</param>
/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
/// <param name="errorCells">How error cells read.</param>
/// <param name="formulas">What cells with a formula read as.</param>
/// <param name="layout">The area read, or <see langword="null"/> for the whole sheet.</param>
/// <param name="held">A record to write before the rows, or <see langword="null"/>.</param>
/// <param name="skipHiddenRows">Whether hidden rows are no records.</param>
/// <param name="skipHiddenColumns">Whether hidden columns are no fields.</param>
/// <param name="fillMergedCells">Whether merged ranges' cells read as their top-left cells: the part is read once first for its ranges.</param>
/// <param name="formatter">The formatter whose styles fields take under <see cref="ExcelText.Formatted"/>, or <see langword="null"/> for none.</param>
internal sealed class CellReading(
	StyleTable? styles = null, bool date1904 = false, ExcelErrorCells errorCells = ExcelErrorCells.Text, ExcelFormulas formulas = ExcelFormulas.CachedValue,
	SheetLayout? layout = null, HeldRecord? held = null, bool skipHiddenRows = false, bool skipHiddenColumns = false, bool fillMergedCells = false,
	CellFormatter? formatter = null)
{
	/// <summary>The formatter whose styles fields take under <see cref="ExcelText.Formatted"/>, or <see langword="null"/> for none.</summary>
	public CellFormatter? Formatter => formatter;

	/// <summary>The area read, or <see langword="null"/> for the whole sheet.</summary>
	public SheetLayout? Layout => layout;

	/// <summary>A record to write before the rows, or <see langword="null"/>.</summary>
	public HeldRecord? Held => held;

	/// <summary>Whether hidden rows are no records.</summary>
	public bool SkipHiddenRows => skipHiddenRows;

	/// <summary>Whether hidden columns are no fields.</summary>
	public bool SkipHiddenColumns => skipHiddenColumns;

	/// <summary>Whether merged ranges' cells read as their top-left cells.</summary>
	public bool FillMergedCells => fillMergedCells;

	/// <summary>Reads with merged cells filled, in an area, with hidden rows and columns skipped as <paramref name="rows"/> and <paramref name="columns"/> say.</summary>
	/// <param name="area">The area, such as <c>B2:D4</c>, or <see langword="null"/> for the whole sheet.</param>
	/// <param name="rows">Whether hidden rows are no records.</param>
	/// <param name="columns">Whether hidden columns are no fields.</param>
	/// <param name="formulas">What cells with a formula read as.</param>
	/// <param name="held">A record to write before the rows, or <see langword="null"/>.</param>
	/// <returns>The reading.</returns>
	public static CellReading Merged(string? area = null, bool rows = false, bool columns = false, ExcelFormulas formulas = ExcelFormulas.CachedValue, HeldRecord? held = null) =>
		new(formulas: formulas, layout: area is null ? null : SheetLayout.Of(ExcelRange.Parse(area)), held: held, skipHiddenRows: rows, skipHiddenColumns: columns, fillMergedCells: true);

	/// <summary>Reads with hidden rows and columns skipped, as <paramref name="rows"/> and <paramref name="columns"/> say.</summary>
	/// <param name="rows">Whether hidden rows are no records.</param>
	/// <param name="columns">Whether hidden columns are no fields.</param>
	/// <param name="area">The area, such as <c>B2:D4</c>, or <see langword="null"/> for the whole sheet.</param>
	/// <param name="formulas">What cells with a formula read as.</param>
	/// <param name="held">A record to write before the rows, or <see langword="null"/>.</param>
	/// <returns>The reading.</returns>
	public static CellReading Hidden(bool rows, bool columns, string? area = null, ExcelFormulas formulas = ExcelFormulas.CachedValue, HeldRecord? held = null) =>
		new(formulas: formulas, layout: area is null ? null : SheetLayout.Of(ExcelRange.Parse(area)), held: held, skipHiddenRows: rows, skipHiddenColumns: columns);

	/// <summary>Reads an area of the sheet, with the cells otherwise read by default.</summary>
	/// <param name="area">The area, such as <c>B2:D4</c>.</param>
	/// <param name="formulas">What cells with a formula read as.</param>
	/// <param name="held">A record to write before the rows, or <see langword="null"/>.</param>
	/// <returns>The reading.</returns>
	public static CellReading Area(string area, ExcelFormulas formulas = ExcelFormulas.CachedValue, HeldRecord? held = null) =>
		new(formulas: formulas, layout: SheetLayout.Of(ExcelRange.Parse(area)), held: held);

	/// <summary>No styles, the 1900 date system, error cells as text, and formulas as their values.</summary>
	public static CellReading Default { get; } = new();

	/// <summary>No styles, the 1900 date system, error cells as text, and formulas as text.</summary>
	public static CellReading FormulaText { get; } = new(formulas: ExcelFormulas.FormulaText);

	/// <summary>The workbook's styles.</summary>
	public StyleTable Styles => styles ?? StyleTable.Empty;

	/// <summary>Whether the workbook uses the 1904 date system.</summary>
	public bool Date1904 => date1904;

	/// <summary>How error cells read.</summary>
	public ExcelErrorCells ErrorCells => errorCells;

	/// <summary>What cells with a formula read as.</summary>
	public ExcelFormulas Formulas => formulas;

	/// <summary>The same reading of another area, with another held record and another choice for hidden rows.</summary>
	/// <param name="area">The area read, or <see langword="null"/> for the whole sheet.</param>
	/// <param name="record">A record to write before the rows, or <see langword="null"/>.</param>
	/// <param name="rows">Whether hidden rows are no records.</param>
	/// <returns>The reading.</returns>
	public CellReading With(SheetLayout? area, HeldRecord? record, bool rows) =>
		new(styles, date1904, errorCells, formulas, area, record, rows, skipHiddenColumns, fillMergedCells, formatter);
}

/// <summary>Reads sheets with <see cref="SheetScanner"/> into <see cref="Captured"/> records.</summary>
internal static class Sheets
{
	/// <summary>The part name of the tests' sheets: <see cref="TestPackage.Workbook(TestSheet[])"/>'s first sheet.</summary>
	public const string PartName = "xl/worksheets/sheet1.xml";

	/// <summary>A worksheet part as Excel writes one, around these rows.</summary>
	/// <param name="rows">The content of <c>sheetData</c>.</param>
	/// <returns>The part's XML.</returns>
	public static string Worksheet(string rows) =>
		TestPackage.Declaration +
		$"<worksheet xmlns=\"{TestPackage.MainNamespace}\" xmlns:r=\"{TestPackage.RelationshipsNamespace}\" xmlns:x14ac=\"http://schemas.microsoft.com/office/spreadsheetml/2009/9/ac\">" +
		"<dimension ref=\"A1:C2\"/><sheetViews><sheetView tabSelected=\"1\" workbookViewId=\"0\"><selection activeCell=\"A1\" sqref=\"A1\"/></sheetView></sheetViews>" +
		"<sheetFormatPr defaultRowHeight=\"14.4\" x14ac:dyDescent=\"0.3\"/><cols><col min=\"1\" max=\"1\" width=\"12\" customWidth=\"1\"/></cols>" +
		$"<sheetData>{rows}</sheetData>" +
		"<pageMargins left=\"0.7\" right=\"0.7\" top=\"0.75\" bottom=\"0.75\" header=\"0.3\" footer=\"0.3\"/></worksheet>";

	/// <summary>A worksheet part as Excel writes one, with this <c>sheetFormatPr</c> and these <c>cols</c>, around these rows.</summary>
	/// <param name="format">The attributes of <c>sheetFormatPr</c> after <c>defaultRowHeight</c>, such as <c>zeroHeight="1"</c>; when it sets <c>defaultRowHeight</c>, that one alone.</param>
	/// <param name="cols">The content of <c>cols</c>, or empty for none.</param>
	/// <param name="rows">The content of <c>sheetData</c>.</param>
	/// <returns>The part's XML.</returns>
	public static string Worksheet(string format, string cols, string rows) =>
		TestPackage.Declaration +
		$"<worksheet xmlns=\"{TestPackage.MainNamespace}\" xmlns:r=\"{TestPackage.RelationshipsNamespace}\" xmlns:x14ac=\"http://schemas.microsoft.com/office/spreadsheetml/2009/9/ac\">" +
		"<dimension ref=\"A1:C2\"/><sheetViews><sheetView tabSelected=\"1\" workbookViewId=\"0\"><selection activeCell=\"A1\" sqref=\"A1\"/></sheetView></sheetViews>" +
		$"<sheetFormatPr {(format.Contains("defaultRowHeight") ? format : $"defaultRowHeight=\"14.4\" {format}")} x14ac:dyDescent=\"0.3\"/>" +
		(cols.Length == 0 ? "" : $"<cols>{cols}</cols>") +
		$"<sheetData>{rows}</sheetData>" +
		"<pageMargins left=\"0.7\" right=\"0.7\" top=\"0.75\" bottom=\"0.75\" header=\"0.3\" footer=\"0.3\"/></worksheet>";

	/// <summary>Shared strings with these texts.</summary>
	/// <param name="texts">The texts, plain.</param>
	/// <returns>The shared strings.</returns>
	public static SharedStrings Strings(params string[] texts)
	{
		var items = texts.Select(t => t.Length == 0 ? "<si><t/></si>" : $"<si><t xml:space=\"preserve\">{Escape(t)}</t></si>");
		var bytes = Encoding.UTF8.GetBytes($"<sst xmlns=\"{TestPackage.MainNamespace}\">{string.Concat(items)}</sst>");
		using var scanner = XmlScan.Open(bytes, ScanMode.All[0]);

		return SyncOrAsync.Result(SharedStrings.ReadAsync(scanner, bytes.Length, false, CancellationToken.None));
	}

	/// <summary>Escapes text for XML: <c>&amp;</c>, <c>&lt;</c> and <c>&gt;</c>.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The XML.</returns>
	public static string Escape(string text) => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

	/// <summary>
	/// Opens a sheet scanner over a part's XML, as <paramref name="mode"/> says, its raw skips and fast cells included; with
	/// merged cells filled, the part's ranges are found first, with the same raw skips.
	/// </summary>
	/// <param name="xml">The part.</param>
	/// <param name="mode">How to read it.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="strings">The shared strings, or <see langword="null"/> for none.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <param name="maxSize">The window's size limit.</param>
	/// <param name="reading">The styles, date system, error policy and formulas, or <see langword="null"/> for <see cref="CellReading.Default"/>.</param>
	/// <param name="budget">
	/// Wraps the part's stream in the stream that counts its bytes, and the scanner's charges, toward a workbook's budget;
	/// <see langword="null"/> to count nothing.
	/// </param>
	/// <returns>The scanner.</returns>
	public static SheetScanner Open(
		string xml, ScanMode mode, bool skipEmptyRows = true, SharedStrings? strings = null, string sheetName = "Data", long maxSize = 1 << 20, CellReading? reading = null,
		Func<Stream, LimitedReadStream>? budget = null)
	{
		var bytes = Encoding.UTF8.GetBytes(xml);
		Stream stream = mode.Trickle ? new TrickleStream(bytes) : new MemoryStream(bytes);
		var limited = budget?.Invoke(stream);
		var scanner = new XmlScanner(new XmlWindow(limited ?? stream, PartName, maxSize, mode.WindowSize)) { RawSkips = mode.RawSkips };
		reading ??= CellReading.Default;
		var merged = reading.FillMergedCells ? FindMergedCells(bytes, mode, sheetName, maxSize) : null;
		var sheet = new SheetScanner(
			scanner, sheetName, strings ?? SharedStrings.Empty, reading.Styles, skipEmptyRows, limited, reading.Date1904, reading.ErrorCells, reading.Formulas, reading.Layout,
			reading.SkipHiddenRows, reading.SkipHiddenColumns, merged, reading.Formatter, fastCells: mode.FastCells);
		if (reading.Held is not null)
		{
			sheet.HoldFirstRecord(reading.Held);
		}

		return sheet;
	}

	/// <summary>
	/// Finds a part's merged ranges, reading it through as <paramref name="mode"/> says (its <c>sheetData</c> skipped raw or
	/// token by token, as the mode's raw skips say), as opening a reader does.
	/// </summary>
	/// <param name="bytes">The part.</param>
	/// <param name="mode">How to read it.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <param name="maxSize">The window's size limit, and the ranges'.</param>
	/// <returns>The ranges, or <see langword="null"/> when the part has none.</returns>
	public static MergedCells? FindMergedCells(byte[] bytes, ScanMode mode, string sheetName = "Data", long maxSize = 1 << 20)
	{
		Stream stream = mode.Trickle ? new TrickleStream(bytes) : new MemoryStream(bytes);
		using var scanner = new XmlScanner(new XmlWindow(stream, PartName, maxSize, mode.WindowSize)) { RawSkips = mode.RawSkips };

		return SyncOrAsync.Result(MergedCells.ReadAsync(scanner, sheetName, maxSize, false, CancellationToken.None));
	}

	/// <summary>Reads a sheet's records, described (<see cref="CapturedRecord.ToString"/>, or <see cref="CapturedRecord.Styled"/>).</summary>
	/// <param name="xml">The part.</param>
	/// <param name="mode">How to read it.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="strings">The shared strings, or <see langword="null"/> for none.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <param name="maxSize">The window's size limit.</param>
	/// <param name="reading">The styles, date system, error policy and formulas, or <see langword="null"/> for <see cref="CellReading.Default"/>.</param>
	/// <param name="styled">Whether the descriptions have the fields' styles.</param>
	/// <returns>The records.</returns>
	public static async Task<List<string>> ReadAsync(
		string xml, SheetMode mode, bool skipEmptyRows = true, SharedStrings? strings = null, string sheetName = "Data", long maxSize = 1 << 20, CellReading? reading = null,
		bool styled = false)
	{
		var records = await ReadRecordsAsync(xml, mode, skipEmptyRows, strings, sheetName, maxSize, reading);

		return [.. records.Select(r => styled ? r.Styled() : r.ToString())];
	}

	/// <summary>Reads a sheet's records; in a segment mode, through segments once they can begin (<see cref="SegmentReads"/>).</summary>
	/// <param name="xml">The part.</param>
	/// <param name="mode">How to read it.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="strings">The shared strings, or <see langword="null"/> for none.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <param name="maxSize">The window's size limit.</param>
	/// <param name="reading">The styles, date system, error policy and formulas, or <see langword="null"/> for <see cref="CellReading.Default"/>.</param>
	/// <returns>The records.</returns>
	public static async Task<List<CapturedRecord>> ReadRecordsAsync(
		string xml, SheetMode mode, bool skipEmptyRows = true, SharedStrings? strings = null, string sheetName = "Data", long maxSize = 1 << 20, CellReading? reading = null)
	{
		if (mode.Segments)
		{
			return SegmentReads.Read(xml, mode, skipEmptyRows, strings, sheetName, maxSize, reading).Records;
		}

		using var sheet = Open(xml, mode.Scan, skipEmptyRows, strings, sheetName, maxSize, reading);
		var captured = new Captured(mode.RecordsPerFill);
		await FillAllAsync(sheet, captured, mode.Scan.Async);

		return captured.Records;
	}

	/// <summary>
	/// Reads a sheet's records after its header row, as opening a reader with <see cref="ExcelReaderOptions.HeaderRow"/>
	/// does: a scanner of the rows the header can be in finds it (<see cref="HeaderSearch"/>), then a scanner of the rows
	/// after it, in its columns, reads them with the header first.
	/// </summary>
	/// <param name="xml">The part.</param>
	/// <param name="mode">How to read it.</param>
	/// <param name="headerRow">The header row asked for.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="strings">The shared strings, or <see langword="null"/> for none.</param>
	/// <param name="reading">The styles, date system, error policy, formulas, area and hidden and merged cells, or <see langword="null"/> for <see cref="CellReading.Default"/>.</param>
	/// <param name="csv">The reader's options, which the search's probes read with; <see langword="null"/> for the defaults.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <param name="styled">Whether the descriptions have the fields' styles.</param>
	/// <returns>The records, described (<see cref="CapturedRecord.ToString"/>, or <see cref="CapturedRecord.Styled"/>).</returns>
	public static async Task<List<string>> ReadAfterHeaderAsync(
		string xml, SheetMode mode, ExcelHeaderRow headerRow, bool skipEmptyRows = true, SharedStrings? strings = null, CellReading? reading = null,
		CsvReaderOptions? csv = null, string sheetName = "Data", bool styled = false)
	{
		reading ??= CellReading.Default;
		var area = reading.Layout ?? SheetLayout.Sheet;
		var searching = reading.With(HeaderSearch.SearchArea(headerRow, area), null, reading.SkipHiddenRows && headerRow.Row == 0);
		SheetLayout layout;
		HeldRecord held;
		using (var search = Open(xml, mode.Scan, true, strings, sheetName, reading: searching))
		{
			var options = new ExcelReaderOptions { ErrorCells = reading.ErrorCells, Formulas = reading.Formulas, Csv = csv ?? CsvReaderOptions.Default };
			(layout, held) = await HeaderSearch.RunAsync(search, headerRow, area, options, reading.Date1904, reading.Formatter, mode.Scan.Async, CancellationToken.None);
		}

		return await ReadAsync(xml, mode, skipEmptyRows, strings, sheetName, reading: reading.With(layout, held, reading.SkipHiddenRows), styled: styled);
	}

	/// <summary>Fills until the sheet has no more records, checking each fill.</summary>
	/// <param name="sheet">The scanner.</param>
	/// <param name="captured">Takes the records.</param>
	/// <param name="async">Whether to fill asynchronously.</param>
	/// <returns>A task that completes after the last fill.</returns>
	public static async Task FillAllAsync(ISheetScanner sheet, Captured captured, bool async)
	{
		var target = new CapturingTarget(captured);
		while (true)
		{
			captured.StartFill();
			var more = async ? await sheet.FillAsync(target, CancellationToken.None) : sheet.Fill(target);
			captured.EndFill(more);
			if (!more)
			{
				return;
			}
		}
	}

	/// <summary>
	/// Reads the first sheet of a package through the package layer, so that gap fields, and shared strings and moved
	/// shared formulas longer than their cells, count toward the workbook's uncompressed size.
	/// </summary>
	/// <param name="package">The package.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="limits">The limits of the read.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="sharedStrings">Whether to load the package's shared strings first, which count toward the total too.</param>
	/// <param name="formulas">What cells with a formula read as.</param>
	/// <param name="fillMergedCells">Whether to find the part's merged ranges first, reading it through, and fill their cells.</param>
	/// <param name="layout">The area read, or <see langword="null"/> for the whole sheet.</param>
	/// <param name="rawSkips">Whether the merged cells' read and the scanner skip by a raw search (<see cref="XmlScanner.RawSkips"/>), rather than token by token.</param>
	/// <param name="fastCells">Whether the scanner reads the cells it can through its fast path, rather than every cell token by token.</param>
	/// <returns>The records, and the workbook's uncompressed total after them.</returns>
	public static async Task<(List<CapturedRecord> Records, long Total)> ReadPackageAsync(
		TestPackage package, bool async, PartLimits limits, bool skipEmptyRows = true, bool sharedStrings = false, ExcelFormulas formulas = ExcelFormulas.CachedValue,
		bool fillMergedCells = false, SheetLayout? layout = null, bool rawSkips = true, bool fastCells = true)
	{
		using var archive = await package.OpenAsync(async);
		var strings = sharedStrings ? await Packages.Run(async, a => SharedStrings.LoadAsync(archive, "xl/sharedStrings.xml", limits, a, CancellationToken.None)) : SharedStrings.Empty;
		var merged = fillMergedCells ? await Packages.Run(async, a => MergedCells.LoadAsync(archive, PartName, "Data", limits, a, CancellationToken.None, rawSkips)) : null;
		var stream = await Packages.Run(async, a => archive.OpenPartAsync(PartName, false, limits, a, CancellationToken.None));
		using var sheet = new SheetScanner(
			new XmlScanner(new XmlWindow(stream, PartName, limits.MaxPartSize)) { RawSkips = rawSkips }, "Data", strings, StyleTable.Empty, skipEmptyRows, stream, formulas: formulas,
			layout: layout, mergedCells: merged, fastCells: fastCells);
		var captured = new Captured(int.MaxValue);
		await FillAllAsync(sheet, captured, async);

		return (captured.Records, archive.Guard.Total);
	}

	/// <summary>Runs <paramref name="test"/> in every <see cref="SheetMode"/>, and says which mode failed.</summary>
	/// <param name="test">The test, for one mode.</param>
	/// <returns>A task that completes when every mode has passed.</returns>
	public static async Task InEveryModeAsync(Func<SheetMode, Task> test)
	{
		foreach (var mode in SheetMode.All)
		{
			try
			{
				await test(mode);
			}
			catch (Exception e)
			{
				throw new Xunit.Sdk.XunitException($"In mode '{mode}': {e.Message}", e);
			}
		}
	}
}
