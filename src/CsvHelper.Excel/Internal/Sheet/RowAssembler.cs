using System;
using System.IO;
using System.Runtime.CompilerServices;

namespace CsvHelper.Excel;

/// <summary>
/// The format-neutral half of a sheet's scanner: places the rows and cells a format's cell decoder reads into records, as
/// <see cref="SheetScanner"/> places an <c>.xlsx</c> sheet's (Phase 10's decision 41). The decoder reads its format's
/// records and tells the assembler where each row and cell is and what each value is; the assembler decides which rows
/// are records and which cells are fields, writes the rows missing between them, the gaps and padding, the held first
/// record and merged ranges' fills, gives fields their styles under <see cref="ExcelText.Formatted"/>, charges what the
/// records don't hold toward the workbook's uncompressed size, and makes the sheet's errors.
/// </summary>
/// <remarks>
/// <para>
/// <b>The rules</b> are <see cref="SheetScanner"/>'s, copied (that scanner keeps its own, Phase 10's step 16 not kept, and
/// one suite holds the two to the same records): its "Placement", "Areas", "Hidden rows and columns", "Merged cells" and
/// "Styles". A row is a record when it has a value, or, with empty rows kept, always; rows missing before it are empty
/// records then, or records of merged fills; a valued cell in field <c>k</c> first adds an empty field for each field
/// skipped since the row's last; a row with a value is padded to the field count of the first record with a value (or of
/// the held record). An area's rows above it are skipped, the first row below it ends the rows once the rows that merged
/// ranges fill before it are written, and its columns outside are no fields. Hidden rows, when skipped, are no records,
/// and hidden columns no fields; a sheet that hides the rows it lacks writes none of them. Each empty field a gap or the
/// padding adds, each missing row, and each fill but a range's own top-left cell count toward the workbook's uncompressed
/// size, as do the bytes a field has beyond the record it comes from.
/// </para>
/// <para>
/// <b>The protocol.</b> Before the rows, the decoder gives what hides columns and missing rows
/// (<see cref="SetColumnsHidden"/>, <see cref="SetUncoveredColumnsHidden"/>, <see cref="SetMissingRowsHidden"/>); then, in
/// row order, each row (<see cref="StartRow"/>), which gives its fate (<see cref="RowFate"/>), and for a row read its cells
/// in column order (<see cref="StartCell"/>), which gives each its role (<see cref="CellRole"/>); a cell that is a field or
/// a merged range's top-left cell takes its value through
/// <see cref="Add{TTarget}(TTarget, ReadOnlySpan{byte}, SheetCellKind, int, int)"/>, or <see cref="FieldSpan"/> and then
/// <see cref="Commit{TTarget}(TTarget, int, SheetCellKind, int, int)"/>, or nothing when it has none; then
/// <see cref="EndRow"/>. After the last row, or a row below the area, <see cref="End"/> until it says the rows are done.
/// <see cref="BeginRows"/> begins the rows (the layout final, the held record written) when the decoder reaches them;
/// <see cref="StartRow"/> and <see cref="End"/> begin them first when it hasn't. A row started is ended before the next
/// starts or the rows end. <see cref="FieldSpan"/> is always followed by a commit: a decoder that takes the room and then
/// finds no value commits an empty field (length 0, <see cref="SheetCellKind.Empty"/>), as <see cref="SheetScanner"/> does
/// for a value that decodes to nothing.
/// </para>
/// <para>
/// <b>A value's record length</b> is the bytes of the file the value comes from, which what it has beyond them is charged
/// against: a cell record's whole length; for a record of many cells, the cell's own part (an <c>.xls</c> <c>MulRk</c>'s
/// <c>RkRec</c>, 6 bytes); for a value in more than one record, all of them (an <c>.xls</c> <c>Formula</c> and the
/// <c>String</c> after it). So a shared string's index, a number's few bytes or a shared formula's reference is charged the
/// bytes its value has beyond them, and a short record can't stand for a long value unchecked.
/// </para>
/// <para>
/// <b>Fills.</b> A target that fills ends the decoder's fill between records: <see cref="StartRow"/> says
/// <see cref="RowFate.Full"/> when the rows missing before the row (or the held record) fill it, and the row is started
/// again, from its start, in the next fill; <see cref="EndRow"/> and <see cref="BeginRows"/> say <see langword="false"/> after
/// the record that fills it, and the next fill goes on after it; <see cref="End"/> says <see langword="false"/> while the
/// rows that merged ranges fill after the last row are left, and is called again. A cell never waits: its fields come after
/// every missing row.
/// </para>
/// <para>
/// <b>How it differs from <see cref="SheetScanner"/>'s copy:</b> a binary format numbers every row before its cells, so the
/// rules for rows without <c>r</c> (numbered at their first cell) and the fast path's declines (each step idempotent for a
/// cell read again) aren't here, and no cell flushes missing rows; there are no segment or raw-skip hooks, and no fault:
/// the decoder keeps its own. The grid, the part's name and each error's offset are parameters, so an <c>.xls</c> sheet's
/// errors say "1 to 65536", "IV" and "the Workbook stream". A field's bytes beyond its record are charged from the record's
/// length, which the decoder gives, where <see cref="SheetScanner"/> measures the cell's XML. A column past the grid is
/// checked before the order of the cells, which is the same for any column in the grid.
/// </para>
/// </remarks>
internal sealed class RowAssembler
{
	private readonly SheetGrid grid;
	private readonly SheetLocation location;
	private readonly string partName;
	private readonly bool skipEmptyRows;
	private readonly LimitedReadStream? budget;
	// The workbook's budget of an .xls sheet, which has no part's stream to count by; null for the others.
	private readonly XlsBudget? streamBudget;
	// The row being read, and the last row read: 0 before the first.
	private long row;
	private long lastRow;
	// The column of the row's last cell (-1 before its first), and the number of fields the row has.
	private int lastColumn = -1;
	private int fields;
	// The field of the cell being read.
	private int cellField;
	// Whether the cell being read is a merged range's top-left cell, whose value goes to the range's store.
	private bool capturing;
	// Whether a row started (Write or ReadUnwritten) and not yet ended: for the decoder's misuse alone.
	private bool inRow;
	// The field count of the first record with a value, which shorter ones are padded to; -1 until then.
	private int width = -1;
	// The rows still to write as empty records before the current one: gapNext up to gapEnd.
	private long gapNext = 1;
	private long gapEnd = 1;
	// The area read, or null for the whole sheet, where field i is column i; final once the rows begin.
	private SheetLayout? layout;
	// The record to write before the rows, when they begin; null once it is written.
	private HeldRecord? held;
	// Whether the row being read is above the area or hidden, and read only for its definitions or merged top-left cells.
	private bool unwritten;
	// Whether hidden rows are skipped: a hidden row is then no record.
	private readonly bool skipHiddenRows;
	// Whether rows that are no records are read for the formulas their cells define: when formulas read as text.
	private readonly bool readsDefinitions;
	// The sheet's hidden columns, given before the rows, when hidden columns are skipped; null otherwise.
	private readonly HiddenColumns? hiddenColumns;
	// Whether the row being read is hidden, when hidden rows are skipped.
	private bool rowHidden;
	// Whether the rows the file lacks are written as empty records: with empty rows kept, unless the sheet hides them.
	private bool keepsMissingRows;
	// Whether the rows have begun: the layout is final, and the held record written.
	private bool rowsBegun;
	// The sheet's merged ranges when merged cells are filled, until the rows begin and the fill state takes them.
	private MergedCells? mergedCells;
	// The fill state of merged cells, from when the rows begin; null when merged cells aren't filled, or none fills a field.
	private MergedFill? merged;
	// Whether the rows the file lacks are hidden, when hidden rows are skipped: then no fill makes one a record.
	private bool missingRowsHidden;
	// The field from which the record being written has fills still to write.
	private int fillFrom;
	// How far the rows have ended.
	private Ending ending;
	// The formatter of the cells' styles under ExcelText.Formatted; null under Raw, when no field has a style.
	private readonly CellFormatter? formatter;
	// Whether a text or a boolean field can take a style: a formatter whose formats change text (CellFormatter.ChangesText).
	private readonly bool textStyles;

	/// <summary>Creates the assembler of a sheet's rows.</summary>
	/// <param name="grid">The rows and columns the format's sheets have.</param>
	/// <param name="sheetName">The sheet's name, for the locations of errors.</param>
	/// <param name="partName">What the sheet is read from, for errors: a part's name, or "the Workbook stream".</param>
	/// <param name="skipEmptyRows">Whether a row without a value is dropped, rather than read as a record of one empty field.</param>
	/// <param name="budget">The sheet's stream, to count what the records don't hold toward the workbook's uncompressed size; <see langword="null"/> to count nothing.</param>
	/// <param name="layout">The area to read, or <see langword="null"/> for the whole sheet.</param>
	/// <param name="skipHiddenRows">Whether the rows Excel hides are no records.</param>
	/// <param name="skipHiddenColumns">Whether the columns Excel hides are no fields.</param>
	/// <param name="mergedCells">The sheet's merged ranges, to fill their cells with; <see langword="null"/> to fill none.</param>
	/// <param name="formatter">
	/// The formatter of the cells' styles under <see cref="ExcelText.Formatted"/>, which gives the fields whose text their
	/// format can change a style; <see langword="null"/> under <see cref="ExcelText.Raw"/>.
	/// </param>
	/// <param name="readsDefinitions">
	/// Whether a row that is no record (above the area, or hidden) is read for the formulas its cells define, which cells
	/// written later use: when formulas read as text. Its cells are then no fields (<see cref="RowFate.ReadUnwritten"/>).
	/// </param>
	/// <param name="streamBudget">
	/// The workbook's budget of an <c>.xls</c> sheet (<see cref="XlsBudget"/>), which counts what <paramref name="budget"/>
	/// would when that is <see langword="null"/>: a compound file's stream has no part's stream to count by.
	/// </param>
	/// <exception cref="ArgumentNullException"><paramref name="grid"/>, <paramref name="sheetName"/> or <paramref name="partName"/> is <see langword="null"/>.</exception>
	public RowAssembler(
		SheetGrid grid, string sheetName, string partName, bool skipEmptyRows, LimitedReadStream? budget, SheetLayout? layout = null, bool skipHiddenRows = false,
		bool skipHiddenColumns = false, MergedCells? mergedCells = null, CellFormatter? formatter = null, bool readsDefinitions = false, XlsBudget? streamBudget = null)
	{
		ArgumentNullException.ThrowIfNull(grid);
		ArgumentNullException.ThrowIfNull(partName);
		this.grid = grid;
		location = new SheetLocation(sheetName);
		this.partName = partName;
		this.skipEmptyRows = skipEmptyRows;
		this.budget = budget;
		this.streamBudget = streamBudget;
		this.skipHiddenRows = skipHiddenRows;
		this.readsDefinitions = readsDefinitions;
		this.formatter = formatter;
		textStyles = formatter is not null && formatter.ChangesText;
		keepsMissingRows = !skipEmptyRows;
		if (skipHiddenColumns)
		{
			hiddenColumns = new HiddenColumns();
		}

		// Hidden cells are skipped, and merged cells filled, through a layout: the whole grid's, when no area is given.
		this.mergedCells = mergedCells;
		this.layout = layout ?? (skipHiddenRows || skipHiddenColumns || mergedCells is not null ? grid.Sheet : null);
		if (this.layout is not null)
		{
			gapNext = Math.Max(this.layout.FirstRow, 1);
		}
	}

	/// <summary>Where things are in the sheet, for errors and the record source's <c>Locate</c>.</summary>
	public SheetLocation Location => location;

	/// <summary>
	/// The area read, or <see langword="null"/> for the whole sheet, where field <c>i</c> is column <c>i</c>: once the rows
	/// begin, without the hidden columns.
	/// </summary>
	public SheetLayout? Layout => layout;

	/// <summary>The row being read, or the last one read: 0 before the first.</summary>
	public long Row => row;

	/// <summary>Holds a record to write before the rows, when they begin, such as a table's column names.</summary>
	/// <param name="record">The record.</param>
	public void HoldFirstRecord(HeldRecord record) => held = record;

	/// <summary>
	/// Hides or shows columns, as a column record before the rows says, over what any before it said of them, when hidden
	/// columns are skipped. Otherwise the record is neither read nor checked, as <see cref="SheetScanner"/> reads
	/// <c>cols</c> only then. A last column past the grid is the grid's last, as Excel clamps an <c>.xls</c>
	/// <c>ColInfo</c>'s last column of 256 and an <c>.xlsx</c> <c>col</c>'s <c>max</c> past <c>XFD</c>; a first column outside
	/// the grid, or a last before the first, is the sheet's error, as Excel opens no such file: in the binary record's words
	/// (its <c>colFirst</c> and <c>colLast</c>, from 0) when <paramref name="record"/> names it, else in
	/// <see cref="SheetScanner"/>'s, for a <c>col</c>'s <c>min</c> and <c>max</c>.
	/// </summary>
	/// <param name="first">The first column, from 0.</param>
	/// <param name="last">The last column, from 0.</param>
	/// <param name="hidden">Whether the columns are hidden: by a hidden flag, or a width of 0.</param>
	/// <param name="offset">The offset of the column record, for errors.</param>
	/// <param name="record">The binary column record, for errors, such as "a BrtColInfo"; <see langword="null"/> for an <c>.xlsx</c> <c>col</c>'s words.</param>
	/// <exception cref="CsvFormatException">The first column is not one of the grid's, or the last is before it.</exception>
	/// <exception cref="InvalidOperationException">The rows have begun: the layout is final.</exception>
	public void SetColumnsHidden(int first, int last, bool hidden, long offset, string? record = null)
	{
		CheckBeforeRows();
		if (hiddenColumns is null)
		{
			return;
		}

		if ((uint)first >= (uint)grid.MaxColumns)
		{
			var detail = record is null
				? $"the attribute min=\"{(long)first + 1}\" is not a column's number (1 to {grid.MaxColumns})"
				: $"{record}'s first column (colFirst), {first}, is not one of the grid's (0 to {grid.MaxColumns - 1})";

			throw Error(offset, detail, -1, 0);
		}

		if (last < first)
		{
			var detail = record is null
				? $"a col's max, {(long)last + 1}, is before its min, {first + 1}"
				: $"{record}'s last column (colLast), {last}, is before its first, {first}";

			throw Error(offset, detail, -1, 0);
		}

		hiddenColumns.Set(first, Math.Min(last, grid.MaxColumns - 1), hidden);
	}

	/// <summary>
	/// Says whether the columns that no column record covers are hidden, when hidden columns are skipped: the sheet's default
	/// width is 0 (<c>.xlsx</c>'s <c>defaultColWidth</c>, <c>.xlsb</c>'s <c>dxGCol</c>, <c>.xls</c>'s <c>DxGCol</c>).
	/// </summary>
	/// <param name="hidden">Whether they are hidden.</param>
	/// <exception cref="InvalidOperationException">The rows have begun: the layout is final.</exception>
	public void SetUncoveredColumnsHidden(bool hidden)
	{
		CheckBeforeRows();
		if (hiddenColumns is not null)
		{
			hiddenColumns.HidesUncovered = hidden;
		}
	}

	/// <summary>
	/// Says whether the rows the file lacks are hidden (the default row's zero height: <c>.xlsx</c>'s <c>zeroHeight</c>, the
	/// binary formats' <c>fDyZero</c>), when hidden rows are skipped: then none of them is a record, filled or not.
	/// </summary>
	/// <param name="hidden">Whether they are hidden; <see langword="false"/> changes nothing.</param>
	/// <exception cref="InvalidOperationException">The rows have begun.</exception>
	public void SetMissingRowsHidden(bool hidden)
	{
		CheckBeforeRows();
		if (skipHiddenRows && hidden)
		{
			keepsMissingRows = false;
			missingRowsHidden = true;
		}
	}

	/// <summary>
	/// Begins the rows, if they haven't begun: the layout leaves out the hidden columns given before them, merged cells' fill
	/// state is made over it, and the held first record is written through it.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <returns><see langword="false"/> when the held record fills the target, so the fill ends; otherwise <see langword="true"/>.</returns>
	public bool BeginRows<TTarget>(TTarget target)
		where TTarget : struct, IRecordTarget
	{
		if (rowsBegun)
		{
			return true;
		}

		rowsBegun = true;
		if (hiddenColumns is not null)
		{
			layout = layout!.Without(hiddenColumns);
		}

		if (mergedCells is not null)
		{
			merged = MergedFill.Create(mergedCells, layout!);
			mergedCells = null;
		}

		if (held is not null)
		{
			var record = held;
			held = null;
			var written = record.WriteTo(target, layout);
			if (width < 0 && written > 0)
			{
				width = written;
			}

			return !target.IsFull;
		}

		return true;
	}

	/// <summary>
	/// Starts a row: checks its number, writes the rows missing before it, and gives its fate. The rows begin first, if they
	/// haven't.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="number">The row's number, from 1.</param>
	/// <param name="hidden">Whether Excel hides the row, as its format says (a hidden flag, or a height of 0).</param>
	/// <param name="offset">The offset of the row's record, for errors.</param>
	/// <returns>
	/// Its fate: <see cref="RowFate.Write"/> or <see cref="RowFate.ReadUnwritten"/> to read its cells and end it;
	/// <see cref="RowFate.Skip"/> to pass over its cells, after which it is over; <see cref="RowFate.Below"/> when the area
	/// has ended (call <see cref="End"/>); <see cref="RowFate.Full"/> to start it again in the next fill.
	/// </returns>
	/// <exception cref="CsvFormatException">The number is not one of the grid's, or not after the row before.</exception>
	/// <exception cref="InvalidDataException">The rows missing before it take the workbook past its uncompressed size.</exception>
	/// <exception cref="InvalidOperationException">The rows have ended, or the row before hasn't (a decoder's bug).</exception>
	public RowFate StartRow<TTarget>(TTarget target, long number, bool hidden, long offset)
		where TTarget : struct, IRecordTarget
	{
		if (ending != Ending.None || inRow)
		{
			throw new InvalidOperationException(inRow ? "The row before isn't ended: EndRow ends it before the next row starts." : "The rows have ended.");
		}

		if (!rowsBegun && !BeginRows(target))
		{
			return RowFate.Full;
		}

		if (number < 1 || number > grid.MaxRow)
		{
			throw Error(offset, $"its row number, {number}, is not one of a sheet's (1 to {grid.MaxRow})", -1, 0);
		}

		if (number <= lastRow)
		{
			throw Error(offset, $"it is not after the row before it, {lastRow}: rows must be in order", -1, number);
		}

		unwritten = false;
		rowHidden = skipHiddenRows && hidden;
		lastColumn = -1;
		fields = 0;
		fillFrom = 0;
		row = number;

		// With merged cells filled, a missing row can be a record of fills even when empty rows are skipped.
		if (keepsMissingRows || merged is not null)
		{
			gapNext = Math.Max(gapNext, lastRow + 1);
			gapEnd = number;
		}

		if (layout is not null && layout.Place(row) is var place && place != RowPlace.In && (place == RowPlace.Below || !ReadsUnwritten()))
		{
			if (place == RowPlace.Below)
			{
				// Nothing after it is read, once the rows that merged ranges fill before it are written.
				ending = merged is null ? Ending.Done : Ending.Tail;

				return RowFate.Below;
			}

			lastRow = row;

			return RowFate.Skip;
		}

		if (!FlushGaps(target))
		{
			// The row waits for the next fill, after the empty records before it.
			return RowFate.Full;
		}

		// Once the missing rows before it are written: a hidden row is no record.
		if (rowHidden && !ReadsUnwritten())
		{
			lastRow = row;

			return RowFate.Skip;
		}

		inRow = true;

		return unwritten ? RowFate.ReadUnwritten : RowFate.Write;
	}

	/// <summary>
	/// Starts a cell of the row being read: checks its column, writes the fills of merged ranges before it, and gives its
	/// role. A <see cref="CellRole.Field"/> or a <see cref="CellRole.Capture"/> takes its value, if it has one, through
	/// <see cref="Add{TTarget}(TTarget, ReadOnlySpan{byte}, SheetCellKind, int, int)"/> or <see cref="FieldSpan"/> and
	/// <see cref="Commit{TTarget}(TTarget, int, SheetCellKind, int, int)"/>; a <see cref="CellRole.NotField"/>'s value is not decoded.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="column">The cell's column, from 0.</param>
	/// <param name="offset">The offset of the cell's record, for errors.</param>
	/// <returns>The cell's role.</returns>
	/// <exception cref="CsvFormatException">The column is past the grid's last, or not after the row's cell before.</exception>
	/// <exception cref="InvalidDataException">The fills before it take the workbook past its uncompressed size.</exception>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	public CellRole StartCell<TTarget>(TTarget target, int column, long offset)
		where TTarget : struct, IRecordTarget
	{
		if ((uint)column >= (uint)grid.MaxColumns)
		{
			throw PastLastColumn(offset);
		}

		if (column <= lastColumn)
		{
			throw OutOfOrder(column, offset);
		}

		lastColumn = column;
		capturing = false;
		if (layout is null)
		{
			cellField = column;

			return CellRole.Field;
		}

		return PlaceCell(target, column);
	}

	/// <summary>Adds the value of the cell being read, with no style: such as a formula read as text.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="utf8">The value, as UTF-8.</param>
	/// <param name="kind">What the field holds.</param>
	/// <param name="recordLength">
	/// The bytes of the file the value comes from (see the remarks): a cell record's length, a <c>MulRk</c>'s <c>RkRec</c>'s, or
	/// a <c>Formula</c>'s and its <c>String</c>'s; what the value has beyond them is charged.
	/// </param>
	/// <exception cref="InvalidDataException">The gaps before it, or its bytes beyond its record, take the workbook past its uncompressed size.</exception>
	public void Add<TTarget>(TTarget target, ReadOnlySpan<byte> utf8, SheetCellKind kind, int recordLength)
		where TTarget : struct, IRecordTarget =>
		AddShown(target, utf8, kind, -1, recordLength);

	/// <summary>
	/// Adds the value of the cell being read, with the style its cell's format gives it under <see cref="ExcelText.Formatted"/>
	/// (<see cref="CellFormatter.StyleOf"/>): a number, date or duration always, a text or a boolean when a format changes
	/// text; none without a formatter.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="utf8">The value, as UTF-8.</param>
	/// <param name="kind">What the field holds.</param>
	/// <param name="style">The cell's style: its index among the workbook's cell formats.</param>
	/// <param name="recordLength">
	/// The bytes of the file the value comes from (see the remarks): a cell record's length, a <c>MulRk</c>'s <c>RkRec</c>'s, or
	/// a <c>Formula</c>'s and its <c>String</c>'s; what the value has beyond them is charged.
	/// </param>
	/// <exception cref="InvalidDataException">The gaps before it, or its bytes beyond its record, take the workbook past its uncompressed size.</exception>
	public void Add<TTarget>(TTarget target, ReadOnlySpan<byte> utf8, SheetCellKind kind, int style, int recordLength)
		where TTarget : struct, IRecordTarget =>
		AddShown(target, utf8, kind, StyleFor(kind, style), recordLength);

	/// <summary>
	/// Gets room for the value of the cell being read, for the decoder to write it into: after the empty fields of the gap
	/// before it. <see cref="Commit{TTarget}(TTarget, int, SheetCellKind, int)"/> or <see cref="Commit{TTarget}(TTarget, int, SheetCellKind, int, int)"/>
	/// adds it, and one of them must follow: the gap is written, and the target is between its <c>GetFieldSpan</c> and its
	/// commit. A decoder that finds no value after taking the room commits an empty field (length 0,
	/// <see cref="SheetCellKind.Empty"/>).
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="sizeHint">The most bytes the value can take.</param>
	/// <returns>At least <paramref name="sizeHint"/> bytes, valid until the commit.</returns>
	/// <exception cref="InvalidDataException">The gaps before it take the workbook past its uncompressed size.</exception>
	public Span<byte> FieldSpan<TTarget>(TTarget target, int sizeHint)
		where TTarget : struct, IRecordTarget
	{
		if (capturing)
		{
			return merged!.CaptureSpan(sizeHint);
		}

		AddGap(target, cellField);

		return target.GetFieldSpan(sizeHint);
	}

	/// <summary>Adds the value written at the start of <see cref="FieldSpan"/>'s room, with no style.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="length">The number of bytes of the value.</param>
	/// <param name="kind">What the field holds.</param>
	/// <param name="recordLength">
	/// The bytes of the file the value comes from (see the remarks): a cell record's length, a <c>MulRk</c>'s <c>RkRec</c>'s, or
	/// a <c>Formula</c>'s and its <c>String</c>'s; what the value has beyond them is charged.
	/// </param>
	/// <exception cref="InvalidDataException">Its bytes beyond its record take the workbook past its uncompressed size.</exception>
	public void Commit<TTarget>(TTarget target, int length, SheetCellKind kind, int recordLength)
		where TTarget : struct, IRecordTarget =>
		CommitShown(target, length, kind, -1, recordLength);

	/// <summary>
	/// Adds the value written at the start of <see cref="FieldSpan"/>'s room, with the style its cell's format gives it under
	/// <see cref="ExcelText.Formatted"/>, as <see cref="Add{TTarget}(TTarget, ReadOnlySpan{byte}, SheetCellKind, int, int)"/> does.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="length">The number of bytes of the value.</param>
	/// <param name="kind">What the field holds.</param>
	/// <param name="style">The cell's style: its index among the workbook's cell formats.</param>
	/// <param name="recordLength">
	/// The bytes of the file the value comes from (see the remarks): a cell record's length, a <c>MulRk</c>'s <c>RkRec</c>'s, or
	/// a <c>Formula</c>'s and its <c>String</c>'s; what the value has beyond them is charged.
	/// </param>
	/// <exception cref="InvalidDataException">Its bytes beyond its record take the workbook past its uncompressed size.</exception>
	public void Commit<TTarget>(TTarget target, int length, SheetCellKind kind, int style, int recordLength)
		where TTarget : struct, IRecordTarget =>
		CommitShown(target, length, kind, StyleFor(kind, style), recordLength);

	/// <summary>
	/// Ends the row being read: writes the fills after its last cell, pads it and writes its record, or drops it when it has
	/// no value and empty rows are skipped, or when it is no record (<see cref="RowFate.ReadUnwritten"/>).
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <returns><see langword="false"/> when the target is full, so the fill ends after the row; otherwise <see langword="true"/>.</returns>
	/// <exception cref="InvalidDataException">The fills or the padding take the workbook past its uncompressed size.</exception>
	public bool EndRow<TTarget>(TTarget target)
		where TTarget : struct, IRecordTarget
	{
		inRow = false;
		if (unwritten || rowHidden)
		{
			// A row that is no record: above the area or hidden, read for its definitions or merged top-left cells.
			unwritten = false;
			lastRow = row;

			return true;
		}

		if (merged is not null)
		{
			// The fills after the row's last cell, or of a row without cells.
			merged.Advance(row);
			AddFills(target, int.MaxValue, row);
		}

		if (fields > 0)
		{
			if (width < 0)
			{
				width = fields;
			}
			else if (fields < width)
			{
				AddEmpty(target, width - fields);
			}

			target.EndRecord(row);
		}
		else if (!skipEmptyRows)
		{
			target.EndRecord(row);
		}

		lastRow = row;

		return !target.IsFull;
	}

	/// <summary>
	/// Ends the rows, after the last one or at a row below the area: a sheet without rows begins them first, so that the
	/// held first record is written; when merged cells are filled, the rows after the last one read, up to the area's last,
	/// that ranges with a value cover are written then, as missing rows, filled.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <returns>
	/// <see langword="true"/> when the rows are done; <see langword="false"/> when the target fills first, so the fill ends,
	/// and the next one calls this again.
	/// </returns>
	/// <exception cref="InvalidDataException">The filled rows take the workbook past its uncompressed size.</exception>
	/// <exception cref="InvalidOperationException">A row started isn't ended (a decoder's bug).</exception>
	public bool End<TTarget>(TTarget target)
		where TTarget : struct, IRecordTarget
	{
		if (inRow)
		{
			throw new InvalidOperationException("The last row isn't ended: EndRow ends it before the rows end.");
		}

		if (ending == Ending.Done)
		{
			return true;
		}

		if (ending == Ending.None)
		{
			// Its held record is written, whether it fills the target or not: the tail checks the target before each row.
			BeginRows(target);
			if (merged is null)
			{
				ending = Ending.Done;

				return true;
			}

			ending = Ending.Tail;
		}

		// The fill state is at the last row read, and the ranges closed during the rows written stay closed, so the last
		// filled row is the same when a fill goes on with them.
		var last = Math.Min(layout!.LastRow, merged!.LastFilledRow());
		if (last > lastRow)
		{
			// Not up to a row below the area that ended it, whose number set the gap's end.
			gapNext = Math.Max(gapNext, lastRow + 1);
			gapEnd = last + 1;
			if (!FlushGaps(target))
			{
				return false;
			}
		}

		ending = Ending.Done;

		return true;
	}

	/// <summary>
	/// Creates the exception for sheet content that can't be read, at a cell (<c>Cell Orders!C14</c>), a row
	/// (<c>Row Orders!14:14</c>), or the sheet itself, naming what it is read from and the offset in it.
	/// </summary>
	/// <param name="offset">The offset of what can't be read.</param>
	/// <param name="detail">What is wrong, as a clause.</param>
	/// <param name="column">The cell's column, or -1 for the row.</param>
	/// <param name="atRow">The row, or 0 for the sheet.</param>
	/// <param name="inner">The exception that says why, if there is one.</param>
	/// <returns>The exception, to throw.</returns>
	public CsvFormatException Error(long offset, string detail, int column, long atRow, Exception? inner = null)
	{
		var where = atRow <= 0 ? null : column < 0 ? location.Row(atRow) : location.Cell(column, atRow);
		var subject = where is null ? "Sheet " + location.QuotedName : (column < 0 ? "Row " : "Cell ") + where;
		var message = $"{subject} can't be read at byte {offset} of {partName}: {detail}.";

		return new CsvFormatException(message, 0, 0, inner)
		{
			LineNumber = Math.Max(atRow, 0),
			Location = where,
		};
	}

	/// <summary>Fails when the rows have begun, for what must come before them.</summary>
	/// <exception cref="InvalidOperationException">The rows have begun.</exception>
	private void CheckBeforeRows()
	{
		if (rowsBegun)
		{
			throw new InvalidOperationException("The rows have begun: the columns and the missing rows are given before them.");
		}
	}

	/// <summary>
	/// Whether a row that is no record (above the area, or hidden) is read on: when formulas read as text, for the formulas
	/// its cells may define; and when merged cells are filled and a range that fills fields starts in it, for the range's
	/// top-left cell. Nothing of it is written.
	/// </summary>
	/// <returns>Whether the row is read.</returns>
	private bool ReadsUnwritten()
	{
		unwritten = readsDefinitions || (merged is not null && merged.StartsAt(row));

		return unwritten;
	}

	/// <summary>The cell's role in a layout: no field outside it or in a row that is no record, a merged top-left cell, or a field after the fills before it.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="column">The cell's column, from 0.</param>
	/// <returns>The role.</returns>
	/// <exception cref="InvalidDataException">The fills before it take the workbook past its uncompressed size.</exception>
	private CellRole PlaceCell<TTarget>(TTarget target, int column)
		where TTarget : struct, IRecordTarget
	{
		var field = unwritten ? -1 : layout!.FieldOf(column);
		if (merged is not null)
		{
			merged.Advance(row);
			if (merged.IsTopLeft(column))
			{
				// A merged range's top-left cell, wherever it is: read into the range's store, and written as its fills.
				capturing = true;

				return CellRole.Capture;
			}

			if (field >= 0)
			{
				if (merged.Covers(field))
				{
					// Another cell of an open range: it reads as the range's top-left cell, so its own value is not decoded.
					field = -1;
				}
				else
				{
					// The fills of the fields before it come first.
					AddFills(target, field, row);
				}
			}
		}

		if (field < 0)
		{
			return CellRole.NotField;
		}

		cellField = field;

		return CellRole.Field;
	}

	/// <summary>The exception for a cell past the grid's last column, at its row, as <see cref="SheetScanner"/> names a cell without <c>r</c> after <c>XFD</c>.</summary>
	/// <param name="offset">The offset of the cell's record.</param>
	/// <returns>The exception, to throw.</returns>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private CsvFormatException PastLastColumn(long offset) => Error(offset, $"it is past the last column, {grid.LastColumnName}", -1, row);

	/// <summary>The exception for a cell not after the row's cell before it.</summary>
	/// <param name="column">The cell's column.</param>
	/// <param name="offset">The offset of the cell's record.</param>
	/// <returns>The exception, to throw.</returns>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private CsvFormatException OutOfOrder(int column, long offset) =>
		Error(offset, $"it is not after the cell before it, {CellReference.ColumnName(lastColumn)}{row}: a row's cells must be in column order", column, row);

	/// <summary>The style a field takes under <see cref="ExcelText.Formatted"/>, or -1 for none: always none without a formatter.</summary>
	/// <param name="kind">What the field holds.</param>
	/// <param name="style">The cell's style.</param>
	/// <returns>The style, or -1.</returns>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private int StyleFor(SheetCellKind kind, int style) => formatter is null ? -1 : ShownStyle(kind, style);

	/// <summary>
	/// The style a field takes under a formatter (<see cref="CellFormatter.StyleOf"/>): a text or a boolean takes one only
	/// from a format that changes text, so without one it is not looked up. Kept out of its callers, so that reading without
	/// a formatter costs them only the formatter's test.
	/// </summary>
	/// <param name="kind">What the field holds.</param>
	/// <param name="style">The cell's style.</param>
	/// <returns>The style, or -1.</returns>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private int ShownStyle(SheetCellKind kind, int style) => !textStyles && (kind is SheetCellKind.Text or SheetCellKind.Bool) ? -1 : formatter!.StyleOf(kind, style);

	/// <summary>Adds a value with its style, into the record after the gap before it, or into a merged range's store.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="utf8">The value, as UTF-8.</param>
	/// <param name="kind">What the field holds.</param>
	/// <param name="shown">The field's style, or -1 for none.</param>
	/// <param name="recordLength">The bytes of the record the value comes from.</param>
	/// <exception cref="InvalidDataException">The gaps before it, or its bytes beyond its record, take the workbook past its uncompressed size.</exception>
	private void AddShown<TTarget>(TTarget target, ReadOnlySpan<byte> utf8, SheetCellKind kind, int shown, int recordLength)
		where TTarget : struct, IRecordTarget
	{
		if (capturing)
		{
			// Written as a record's field would be, but with no gap before it, and the row's fields as they were.
			Charge(utf8.Length - recordLength);
			utf8.CopyTo(merged!.CaptureSpan(utf8.Length));
			merged.Commit(utf8.Length, kind, shown);
			capturing = false;

			return;
		}

		AddGap(target, cellField);
		Charge(utf8.Length - recordLength);
		if (shown < 0)
		{
			target.AddField(utf8, kind);
		}
		else
		{
			target.AddField(utf8, kind, shown);
		}

		fields = cellField + 1;
	}

	/// <summary>Commits a value with its style, into the record or into a merged range's store.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="length">The number of bytes of the value.</param>
	/// <param name="kind">What the field holds.</param>
	/// <param name="shown">The field's style, or -1 for none.</param>
	/// <param name="recordLength">The bytes of the record the value comes from.</param>
	/// <exception cref="InvalidDataException">Its bytes beyond its record take the workbook past its uncompressed size.</exception>
	private void CommitShown<TTarget>(TTarget target, int length, SheetCellKind kind, int shown, int recordLength)
		where TTarget : struct, IRecordTarget
	{
		Charge(length - recordLength);
		if (capturing)
		{
			merged!.Commit(length, kind, shown);
			capturing = false;

			return;
		}

		if (shown < 0)
		{
			target.CommitField(length, kind);
		}
		else
		{
			target.CommitField(length, kind, shown);
		}

		fields = cellField + 1;
	}

	/// <summary>
	/// Writes the empty records of the rows missing before the current one, while the target has room, or, when merged
	/// cells are filled, the records of their fills. They come before the row's first field, so a fill can end after them.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <returns>
	/// Whether the row can go on in this fill: <see langword="false"/> when the target is full before they are all written,
	/// or after them.
	/// </returns>
	/// <remarks>
	/// Every row asks, and almost always no row is missing, so the test is inlined into its callers and the writing is a
	/// method of its own (<see cref="WriteGaps"/>), as <see cref="SheetScanner"/>'s is (Phase 3's step 8).
	/// </remarks>
	/// <exception cref="InvalidDataException">The rows take the workbook past its uncompressed size.</exception>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private bool FlushGaps<TTarget>(TTarget target)
		where TTarget : struct, IRecordTarget =>
		gapNext >= gapEnd || WriteGaps(target);

	/// <summary>
	/// Writes the rows missing before the current one, for <see cref="FlushGaps"/>, when at least one is: empty records, or
	/// records of fills.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <returns>
	/// Whether the row can go on in this fill: <see langword="false"/> when the target is full before they are all written,
	/// or after them.
	/// </returns>
	/// <exception cref="InvalidDataException">The rows take the workbook past its uncompressed size.</exception>
	private bool WriteGaps<TTarget>(TTarget target)
		where TTarget : struct, IRecordTarget
	{
		var wrote = false;
		while (gapNext < gapEnd)
		{
			// Never at the start of a fill, whose target is empty: each fill writes at least one record.
			if (target.IsFull)
			{
				return false;
			}

			if (merged is not null)
			{
				merged.Advance(gapNext);
				if (!missingRowsHidden && merged.HasFills)
				{
					WriteFilledRow(target);
					wrote = true;

					continue;
				}

				if (!keepsMissingRows)
				{
					// No range opened in a missing row has a value, so none of the rest is filled.
					gapNext = gapEnd;

					break;
				}
			}

			// Counted before it is written, so that the limit stops a million missing rows at the first past it.
			Charge(1);
			target.EndRecord(gapNext++);
			wrote = true;
		}

		// When they fill the target, the row waits for the next fill. A row's fields never wait: nothing is missing then.
		return !wrote || !target.IsFull;
	}

	/// <summary>
	/// Writes a missing row that merged ranges with a value cover, at <see cref="gapNext"/>: a record of their fills, padded
	/// as a row is, counted as a missing row is. The current row has no fields yet: the missing rows come before them.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the record.</param>
	/// <exception cref="InvalidDataException">The row takes the workbook past its uncompressed size.</exception>
	private void WriteFilledRow<TTarget>(TTarget target)
		where TTarget : struct, IRecordTarget
	{
		Charge(1);
		fields = 0;
		fillFrom = 0;
		AddFills(target, int.MaxValue, gapNext);
		if (width < 0)
		{
			width = fields;
		}
		else if (fields < width)
		{
			AddEmpty(target, width - fields);
		}

		target.EndRecord(gapNext++);
		fields = 0;
		fillFrom = 0;
	}

	/// <summary>
	/// Writes the fills of the merged ranges with a value whose runs start from <see cref="fillFrom"/> up to a field, each
	/// after an empty field for each field skipped since the row's last one: every field of a run is the range's top-left
	/// cell's field. Each fill but the top-left cell's own counts its bytes, at least 1, toward the uncompressed size first.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the fields.</param>
	/// <param name="before">The field the runs start before: a field the row writes next, which no run covers, or <see cref="int.MaxValue"/> for the rest.</param>
	/// <param name="atRow">The row written.</param>
	/// <exception cref="InvalidDataException">The fills take the workbook past its uncompressed size.</exception>
	private void AddFills<TTarget>(TTarget target, int before, long atRow)
		where TTarget : struct, IRecordTarget
	{
		var fill = merged!;
		for (var first = fill.NextFill(fillFrom); first >= 0 && first < before; first = fill.NextFill(fillFrom))
		{
			var last = fill.LastField(first);
			var value = fill.Value(first);
			var kind = fill.Kind(first);
			var style = fill.Style(first);
			var counted = last - first + 1 - (fill.IsOwnCell(first, atRow) ? 1 : 0);
			Charge((long)Math.Max(value.Length, 1) * counted);
			AddGap(target, first);
			for (var field = first; field <= last; field++)
			{
				if (style < 0)
				{
					target.AddField(value, kind);
				}
				else
				{
					target.AddField(value, kind, style);
				}
			}

			fields = last + 1;
			fillFrom = last + 1;
		}
	}

	/// <summary>Adds an empty field for each field skipped since the row's last one: the columns between them.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="field">The field that follows them.</param>
	/// <exception cref="InvalidDataException">The fields take the workbook past its uncompressed size.</exception>
	private void AddGap<TTarget>(TTarget target, int field)
		where TTarget : struct, IRecordTarget
	{
		if (field > fields)
		{
			AddEmpty(target, field - fields);
		}
	}

	/// <summary>Adds empty fields, counting each as one byte toward the workbook's uncompressed size before adding them.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="count">The number of fields.</param>
	/// <exception cref="InvalidDataException">The fields take the workbook past its uncompressed size.</exception>
	private void AddEmpty<TTarget>(TTarget target, int count)
		where TTarget : struct, IRecordTarget
	{
		Charge(count);
		for (var i = 0; i < count; i++)
		{
			target.AddField(default, SheetCellKind.Empty);
		}
	}

	/// <summary>
	/// Counts bytes that the records don't hold toward the workbook's uncompressed size, when there is a budget: the part's
	/// stream, or an <c>.xls</c>'s workbook budget.
	/// </summary>
	/// <param name="count">The number of bytes; nothing is counted for 0 or less.</param>
	/// <exception cref="InvalidDataException">The workbook passes its uncompressed size.</exception>
	private void Charge(long count)
	{
		if (count > 0)
		{
			if (budget is not null)
			{
				budget.Charge(count);
			}
			else
			{
				streamBudget?.Charge(count);
			}
		}
	}

	/// <summary>How far the rows have ended.</summary>
	private enum Ending : byte
	{
		/// <summary>They haven't: rows can still start.</summary>
		None,

		/// <summary>The rows that merged ranges fill after the last row read are being written.</summary>
		Tail,

		/// <summary>They have: nothing more is written.</summary>
		Done,
	}
}

/// <summary>What <see cref="RowAssembler.StartRow"/> makes of a row.</summary>
internal enum RowFate : byte
{
	/// <summary>A row of records: its cells are read, then it ends (<see cref="RowAssembler.EndRow"/>).</summary>
	Write,

	/// <summary>
	/// A row that is no record (above the area, or hidden) but is read for its merged ranges' top-left cells or, when
	/// formulas read as text, the formulas its cells define: its cells are read (no field among them), then it ends.
	/// </summary>
	ReadUnwritten,

	/// <summary>A row that is no record: its cells are passed over unread, and it is over; it doesn't end.</summary>
	Skip,

	/// <summary>A row below the area: nothing more of the sheet is read; <see cref="RowAssembler.End"/> ends the rows.</summary>
	Below,

	/// <summary>The rows missing before the row (or the held record) filled the target: the fill ends, and the row is started again in the next.</summary>
	Full,
}

/// <summary>What <see cref="RowAssembler.StartCell"/> makes of a cell.</summary>
internal enum CellRole : byte
{
	/// <summary>A field: its value, if it has one, is added.</summary>
	Field,

	/// <summary>No field (outside the area, in a hidden column, covered by a merged range, or in a row that is no record): its value is not decoded.</summary>
	NotField,

	/// <summary>A merged range's top-left cell: its value, if it has one, is added into the range's store, and written as its fills.</summary>
	Capture,
}
