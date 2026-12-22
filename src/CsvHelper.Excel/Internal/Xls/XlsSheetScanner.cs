using System;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// Reads the rows of an <c>.xls</c> worksheet (its substream of the <c>Workbook</c> stream, from its <c>BOF</c>) into records,
/// as <see cref="SheetScanner"/> reads an <c>.xlsx</c>'s: the cell decoder of BIFF8 over <see cref="Biff8Records"/>, whose
/// rows and cells <see cref="RowAssembler"/> places on the <c>.xls</c> grid, 65,536 rows by 256 columns (Phase 10's step 13).
/// It reads forward, but for going back to a record (a row's first cell after <see cref="RowFate.Full"/>, a formula before
/// its string, the cells after the sheet's default width is found), and stops at the first <c>Window2</c> or the sheet's
/// <c>EOF</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>Records.</b> The substream's first record must be a BIFF8 <c>BOF</c>. Before the cells, <c>DefaultRowHeight</c> (when
/// hidden rows are skipped), and <c>ColInfo</c> and <c>DxGCol</c> (when hidden columns are) give what is hidden; then
/// <c>Dimensions</c>, the first <c>Row</c> or the first cell begins the rows, and the first <c>Window2</c> or the sheet's
/// <c>EOF</c> ends them. A substream nested in the sheet's (a chart's, between its own <c>BOF</c> and <c>EOF</c>) is passed
/// over whole, its records counted by their types alone, never by a <c>BOF</c>'s body; nested deeper than 2 is damage.
/// <c>Index</c>, <c>DBCell</c> and every other record are passed over (decision 38).
/// </para>
/// <para>
/// <b>Rows</b> (recommendation 35). A row's cells name their row, and its <c>Row</c> record comes before them, in a
/// block of up to 32 rows' records and then their cells. So the scanner keeps two bitsets of the grid's 65,536 rows
/// from the <c>Row</c> records: which rows have one, and which of those it hides (a height, <c>miyRw</c>, of 0, or
/// <c>fDyZero</c>, decision 34). When a cell names a row after the one being read, the rows that have a <c>Row</c>
/// record between them are started first, in order, each a row without cells, and then the cell's row. A row whose
/// cells come without a <c>Row</c> record is hidden when the sheet's default row height
/// (<c>DefaultRowHeight.fDyZero</c>) hides the rows it lacks, as Excel hides it (recommendation 18's answer). At the
/// rows' end, the rows after the last one read that have a <c>Row</c> record are started too. A <c>Row</c> record of a
/// row already started, after its cells or a later row's, comes too late: the row was started as the sheet's default
/// row height has the rows without one. When hidden rows are skipped, one that changes that state (hides a row started
/// shown, or shows one started hidden) is the row's <see cref="CsvFormatException"/>, since Excel sets the row by it
/// (session K2's <c>guide-rowafter.xls</c>); otherwise, and in a row above the area, it is passed over, as every other
/// read's values match Excel's (the user's decision of 2026-12-01); a read that ends before the record never meets it.
/// Third-party writers may append a <c>Row</c> record after the data when a script hides a row late [from memory]. The
/// <c>Row</c> records must be in order, as the rows must (decision 35): one not after the one before it (out of order,
/// or repeated) is refused as an <c>.xlsx</c> refuses its row, once the rows before it are started
/// (<see cref="RowAssembler.StartRow"/>'s "it is not after the row before it"). No <c>Row</c> record is read twice:
/// the rows begin, with the <c>DxGCol</c> look and the held record's rewind, before the first record of them is read,
/// and the other rewinds go back to a cell's record or past the rows. A height is <c>miyRw</c>'s 16 bits as [MS-XLS]
/// has them: only 0 hides (POI writes 0x80FF for "the default height").
/// </para>
/// <para>
/// <b>Cells.</b> <c>Blank</c> and <c>MulBlank</c> have no value. <c>Number</c>, <c>RK</c> and <c>MulRk</c> (each of its
/// <c>RkRec</c>s with its own format) are numbers, as their shortest round-trip text (decision 27), an integer RK's digits;
/// a NaN or an infinity reads as <c>#NUM!</c> (decision 29). <c>BoolErr</c> is a boolean, <c>1</c> or <c>0</c>, or an error
/// by its byte, <c>#GETTING_DATA</c>'s 0x2B among them; a byte Excel never writes is the cell's error. <c>LabelSst</c> is the
/// table's string, its bytes beyond its record charged. <c>Label</c> and <c>RString</c> (decision 32) hold their text,
/// Latin-1 or UTF-16 (decision 31). A <c>Formula</c> reads its saved value (<see cref="ExcelFormulas.CachedValue"/>): a
/// number, a boolean, an error, an empty string, or a string in the <c>String</c> record after it, past at most one
/// <c>Array</c>, <c>Table</c> or <c>ShrFmla</c> and its <c>Continue</c>s ([MS-XLS]'s <c>Formula [Array / Table / ShrFmla]
/// [String *Continue]</c>), its own <c>Continue</c>s read with it; a <c>String</c> missing where one is due, or a second of
/// those records, is the cell's error, and so is damage to the <c>String</c>. The <c>String</c> is looked for before the
/// cell is placed, outside the area too, where its absence is no error. A number saved for a text result (LibreOffice's 0)
/// reads as stored.
/// </para>
/// <para>
/// <b>Formulas as text</b> (<see cref="ExcelFormulas.FormulaText"/>, Phase 10's step 15b, recommendation 33): a
/// <c>Formula</c> that is a field reads as an <c>.xlsx</c>'s cell does, a text field of <c>=</c> and the formula's text,
/// unstyled, its tokens (after its saved value, <c>grbit</c> and <c>chn</c>) rendered by the decompiler
/// (<see cref="FormulaDecompiler"/>) at the cell, its <c>String</c> passed over; a token it refuses is the cell's
/// <see cref="CsvFormatException"/>, naming the token (decision 22). Sharing comes from the tokens: a <c>PtgExp</c> alone
/// points at its group's anchor, whose <c>ShrFmla</c>, <c>Array</c> or <c>Table</c> follows the anchor's own
/// <c>Formula</c>: a cell of a <c>ShrFmla</c>'s block, and the first of an <c>Array</c>'s (a <c>Table</c>'s a <c>PtgTbl</c>, as Excel's <c>fill.xls</c> has
/// it); the scanner holds the groups by anchor (<see cref="FormulaGroups"/>), filled from those records in every row
/// whatever its fate, within the reader's part size limit. At an anchor, whose group no record before it gave, the scan
/// looks at the record after it first, as it looks for a string's <c>String</c>, and goes back; damage in that record is
/// the sheet's, as the scan's. A shared formula's cell,
/// the anchor too, reads the group's tokens moved to it (<see cref="FormulaPlace.Shared"/>); an array formula's anchor
/// reads its tokens; an array formula's other cells, a data table's (<c>PtgTbl</c>) and a cell of a <c>Table</c>'s group
/// read their saved values, as an <c>.xlsx</c>'s do. An anchor whose group's record doesn't follow it, or whose group's
/// block isn't at it (named), and a cell whose group no record before it gave, are the cell's errors. A group's formula is
/// its record's alone, without <c>Continue</c>s, which Excel's never have [inferred]: one cut there fails at a cell that
/// renders it, naming the token. Each text's bytes beyond the records it comes from (the <c>Formula</c>'s, and an anchor's
/// group record) are charged toward the workbook's uncompressed size, or its tokens' and extra data's when they are more
/// (<see cref="FormulaCharge"/>).
/// </para>
/// <para>
/// <b>Hidden rows and columns</b> (decision 34): a row by its <c>Row</c> record, as above; the rows the sheet lacks when its
/// default row height has <c>fDyZero</c>; a column whose <c>ColInfo</c> has <c>fHidden</c> or a width of 0, its last column
/// clamped to the grid's (Excel writes 256, decision 36); the columns no <c>ColInfo</c> covers when the sheet's
/// <c>DxGCol</c> is 0. Excel writes <c>DxGCol</c> after the cells, so when hidden columns are skipped and some column has no
/// <c>ColInfo</c>, the scanner looks for it from the rows' start to the sheet's <c>EOF</c>, and goes back.
/// </para>
/// <para>
/// <b>Fills.</b> A fill ends after the row that fills the target, or at the end of the rows. When the row before a cell ends
/// the fill, or the rows started before it fill the target (<see cref="RowFate.Full"/>), the scanner goes back to that cell's
/// record, which the next fill reads again; the rows already started stay so.
/// </para>
/// <para>
/// <b>Errors.</b> A record that can't be read, a cell or row out of order or past the grid, a shared string past the table, a
/// byte Excel never writes, a formula's missing string, and substreams nested too deep throw <see cref="CsvFormatException"/>
/// naming the cell (or the row, or the sheet), "the Workbook stream" and the byte offset, as <see cref="SheetScanner"/> names
/// its cells: the row's only for a cell's record of the row being read. A limit throws <see cref="InvalidDataException"/>.
/// After either, every fill throws the same exception again. Under <c>CsvReader.ParallelEnumerate</c> it reads serially
/// (decision 42).
/// </para>
/// </remarks>
internal sealed class XlsSheetScanner : ISheetScanner
{
	/// <summary>The most characters a cell's string can have: Excel's limit.</summary>
	private const int MaxCharacters = 32767;

	/// <summary>The room for an integer RK's text: a sign and 9 digits, as 30 bits have.</summary>
	private const int MaxIntegerLength = 11;

	/// <summary>The rows of the grid (<see cref="SheetGrid.Xls"/>), and so the bits of each row bitset.</summary>
	private static readonly int GridRows = (int)SheetGrid.Xls.MaxRow;

	/// <summary>The columns of the grid (<see cref="SheetGrid.Xls"/>).</summary>
	private static readonly int GridColumns = SheetGrid.Xls.MaxColumns;

	/// <summary>The bit of <c>DefaultRowHeight</c>'s flags that hides the rows the sheet lacks: <c>fDyZero</c>.</summary>
	private const int MissingRowsHiddenFlag = 0x0002;

	/// <summary>The bit of a <c>Row</c> record's flags byte (its 13th) that hides the row: <c>fDyZero</c>.</summary>
	private const int RowHiddenFlag = 0x20;

	/// <summary>The bit of <c>ColInfo</c>'s flags that hides its columns: <c>fHidden</c>.</summary>
	private const int ColumnHiddenFlag = 0x0001;

	/// <summary>The bytes of a <c>MulRk</c>'s <c>RkRec</c>: its format and its RK.</summary>
	private const int RkRecordSize = 6;

	private readonly Biff8Records records;
	private readonly RowAssembler rows;
	private readonly SharedStrings strings;
	private readonly StyleTable styles;
	private readonly bool nullErrors;
	// Whether ColInfo and DxGCol are read: when hidden columns are skipped, as SheetScanner reads cols only then.
	private readonly bool readsColumns;
	// Whether DefaultRowHeight is read, and a late Row record refused: when hidden rows are skipped.
	private readonly bool readsRows;
	// The first row whose hidden state counts: the area's, or the sheet's first.
	private readonly long firstAreaRow;
	// The rows that have a Row record, and those of them it hides: a bit each, row r's at r - 1.
	private readonly ulong[] present = new ulong[GridRows / 64];
	private readonly ulong[] hiddenRows = new ulong[GridRows / 64];
	// The columns a ColInfo covers, when hidden columns are skipped.
	private readonly ulong[]? covered;
	// The exception a fill threw, thrown again by every later fill.
	private Exception? fault;
	// Where the scan is in the sheet's records.
	private Place place;
	// Whether the sheet's BOF has been read, and how many substreams are open: 1 in the sheet's own.
	private bool begun;
	private int depth;
	// Whether the sheet's default row height hides the rows it lacks.
	private bool missingRowsHidden;
	// Whether the columns no ColInfo covers are known to be hidden or shown: DxGCol was read, or looked for to the EOF.
	private bool widthKnown;
	// The record the look for DxGCol started at, which the scan goes back to.
	private long widthFrom;
	// The row whose cells are being read or passed over, and the last row started; 0 before the first.
	private long current;
	private long started;
	// The row of the last Row record read, which the next must be after.
	private long rowRecordNumber;
	// The column of the cell being decoded, for errors; -1 outside one.
	private int cellColumn = -1;
	// When formulas read as text: the decompiler, the groups by anchor, and the sheet's index among the workbook's; else null.
	private readonly FormulaDecompiler? decompiler;
	private readonly FormulaGroups? groups;
	private readonly int formulaSheet;
	// The cell of the last Formula record, in a row that is skipped too, from 0: a ShrFmla after it is anchored there. -1
	// before the first.
	private int formulaRow = -1;
	private int formulaColumn;

	/// <summary>Creates the scanner of an <c>.xls</c> worksheet.</summary>
	/// <param name="records">The <c>Workbook</c> stream's records, at the sheet's <c>BOF</c>; the scanner owns them, and their stream.</param>
	/// <param name="sheetName">The sheet's name, for errors and locations.</param>
	/// <param name="strings">The workbook's shared strings.</param>
	/// <param name="styles">The workbook's formats, which a cell's <c>ixfe</c> indexes.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="budget">
	/// What counts the records' bytes beyond them toward the workbook's uncompressed size: <see langword="null"/>, with
	/// <paramref name="streamBudget"/> its own, or a stream of a test's.
	/// </param>
	/// <param name="streamBudget">The workbook's budget, as the source gives it (<see cref="XlsBudget"/>); <see langword="null"/> to count nothing more.</param>
	/// <param name="errorCells">How cells holding errors read.</param>
	/// <param name="layout">The area read, or <see langword="null"/> for the whole sheet.</param>
	/// <param name="skipHiddenRows">Whether hidden rows are no records.</param>
	/// <param name="skipHiddenColumns">Whether hidden columns are no fields.</param>
	/// <param name="mergedCells">The sheet's merged ranges, to fill their cells with; <see langword="null"/> to fill none.</param>
	/// <param name="formatter">The formatter of the cells' styles under <see cref="ExcelText.Formatted"/>; <see langword="null"/> under <see cref="ExcelText.Raw"/>.</param>
	/// <param name="formulas">
	/// What formulas read as text with (<see cref="ExcelFormulas.FormulaText"/>): the workbook's context, BIFF8's, the sheet's
	/// index and the groups' limit; <see langword="null"/> to read their saved values.
	/// </param>
	/// <exception cref="ArgumentNullException"><paramref name="records"/>, <paramref name="sheetName"/>, <paramref name="strings"/> or <paramref name="styles"/> is <see langword="null"/>.</exception>
	/// <exception cref="ArgumentException"><paramref name="formulas"/>' context is not BIFF8's.</exception>
	public XlsSheetScanner(
		Biff8Records records, string sheetName, SharedStrings strings, StyleTable styles, bool skipEmptyRows, LimitedReadStream? budget, XlsBudget? streamBudget = null,
		ExcelErrorCells errorCells = ExcelErrorCells.Text, SheetLayout? layout = null, bool skipHiddenRows = false, bool skipHiddenColumns = false, MergedCells? mergedCells = null,
		CellFormatter? formatter = null, SheetFormulas? formulas = null)
	{
		ArgumentNullException.ThrowIfNull(records);
		ArgumentNullException.ThrowIfNull(sheetName);
		ArgumentNullException.ThrowIfNull(strings);
		ArgumentNullException.ThrowIfNull(styles);
		this.records = records;
		this.strings = strings;
		this.styles = styles;
		rows = new RowAssembler(
			SheetGrid.Xls, sheetName, records.Name, skipEmptyRows, budget, layout, skipHiddenRows, skipHiddenColumns, mergedCells, formatter, streamBudget: streamBudget);
		nullErrors = errorCells == ExcelErrorCells.Null;
		readsColumns = skipHiddenColumns;
		readsRows = skipHiddenRows;
		firstAreaRow = layout?.FirstRow ?? 1;
		if (skipHiddenColumns)
		{
			covered = new ulong[GridColumns / 64];
		}

		if (formulas is not null)
		{
			if (formulas.Context.Layout != FormulaLayout.Biff8)
			{
				throw new ArgumentException("An .xls's formulas are BIFF8's: the context is of another layout.", nameof(formulas));
			}

			decompiler = new FormulaDecompiler(formulas.Context);
			groups = new FormulaGroups(records.Name, formulas.MaxSize);
			formulaSheet = formulas.Sheet;
		}
	}

	/// <summary>Where the scan is in the sheet's records.</summary>
	private enum Place : byte
	{
		/// <summary>Before the rows: the sheet's defaults and its column records.</summary>
		Before,

		/// <summary>Looking for <c>DxGCol</c> past the cells, before the rows begin; the scan goes back after it.</summary>
		Width,

		/// <summary>Between rows.</summary>
		Rows,

		/// <summary>In a row that is read: its cells.</summary>
		InRow,

		/// <summary>In a row that is passed over: its cells skipped.</summary>
		Skipping,

		/// <summary>After the rows: ending them (<see cref="RowAssembler.End"/>).</summary>
		Ending,

		/// <summary>Done: nothing more is read.</summary>
		Done,
	}

	/// <summary>What a fill's scan stopped for.</summary>
	private enum Step : byte
	{
		/// <summary>The window holds no whole record: the stream must be read further.</summary>
		More,

		/// <summary>The target is full.</summary>
		Full,

		/// <summary>The rows have ended.</summary>
		Done,
	}

	/// <summary>What starting the rows up to a row came to.</summary>
	private enum Arrival : byte
	{
		/// <summary>The row is started: its cells are read or passed over.</summary>
		Started,

		/// <summary>The target filled first: the scan has gone back to the record that came to the row.</summary>
		Full,

		/// <summary>A row below the area ends the rows.</summary>
		Below,
	}

	/// <inheritdoc/>
	public SheetLocation Location => rows.Location;

	/// <inheritdoc/>
	public SheetLayout? Layout => rows.Layout;

	/// <inheritdoc/>
	public long FallbackCells => 0;

	/// <inheritdoc/>
	public void HoldFirstRecord(HeldRecord record) => rows.HoldFirstRecord(record);

	/// <inheritdoc/>
	public bool Fill<TTarget>(TTarget target)
		where TTarget : struct, IRecordTarget
	{
		ThrowIfFaulted();
		try
		{
			while (true)
			{
				switch (Scan(target))
				{
					case Step.More:
						records.Refill();

						break;
					case Step.Full:
						return true;
					default:
						return false;
				}
			}
		}
		catch (Exception e) when (e is CsvFormatException or InvalidDataException)
		{
			fault = e;

			throw;
		}
	}

	/// <inheritdoc/>
	public async ValueTask<bool> FillAsync<TTarget>(TTarget target, CancellationToken cancellationToken)
		where TTarget : struct, IRecordTarget
	{
		ThrowIfFaulted();
		try
		{
			while (true)
			{
				switch (Scan(target))
				{
					case Step.More:
						await records.RefillAsync(cancellationToken).ConfigureAwait(false);

						break;
					case Step.Full:
						return true;
					default:
						return false;
				}
			}
		}
		catch (Exception e) when (e is CsvFormatException or InvalidDataException)
		{
			fault = e;

			throw;
		}
	}

	/// <summary>Disposes the records and their stream.</summary>
	public void Dispose() => records.Dispose();

	/// <summary>Asynchronously disposes the records and their stream.</summary>
	/// <returns>A task that completes when the stream is disposed.</returns>
	public ValueTask DisposeAsync() => records.DisposeAsync();

	/// <summary>The text of an error's byte ([MS-XLS] 2.5.198.2, <c>BErr</c>, and <c>#GETTING_DATA</c>, decision 28), or nothing for a byte that is no error's.</summary>
	/// <param name="code">The byte.</param>
	/// <returns>The text, as UTF-8; empty for a byte Excel never writes.</returns>
	private static ReadOnlySpan<byte> ErrorText(byte code) => code switch
	{
		0x00 => "#NULL!"u8,
		0x07 => "#DIV/0!"u8,
		0x0F => "#VALUE!"u8,
		0x17 => "#REF!"u8,
		0x1D => "#NAME?"u8,
		0x24 => "#NUM!"u8,
		0x2A => "#N/A"u8,
		0x2B => "#GETTING_DATA"u8,
		_ => default,
	};

	/// <summary>Whether a record is a cell's: one the scanner reads as cells.</summary>
	/// <param name="type">The record's type.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsCell(int type) => type is Biff8Type.Blank or Biff8Type.Number or Biff8Type.Label or Biff8Type.BoolErr or Biff8Type.Rk or Biff8Type.LabelSst
		or Biff8Type.RichString or Biff8Type.Formula or Biff8Type.MultipleRk or Biff8Type.MultipleBlank;

	/// <summary>A cell record's name, for errors.</summary>
	/// <param name="type">The record's type.</param>
	/// <returns>The name, such as "a LabelSst".</returns>
	private static string CellRecord(int type) => type switch
	{
		Biff8Type.Blank => "a Blank",
		Biff8Type.Number => "a Number",
		Biff8Type.Label => "a Label",
		Biff8Type.BoolErr => "a BoolErr",
		Biff8Type.Rk => "an RK",
		Biff8Type.LabelSst => "a LabelSst",
		Biff8Type.RichString => "an RString",
		Biff8Type.Formula => "a Formula",
		Biff8Type.MultipleRk => "a MulRk",
		_ => "a MulBlank",
	};

	/// <summary>Whether a record is a formulas' group's: <c>ShrFmla</c>, <c>Array</c> or <c>Table</c>.</summary>
	/// <param name="type">The record's type.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsGroup(int type) => type is Biff8Type.SharedFormula or Biff8Type.Array or Biff8Type.Table;

	/// <summary>A cell's reference, such as <c>D1</c>, for errors.</summary>
	/// <param name="row">The 0-based row.</param>
	/// <param name="column">The 0-based column.</param>
	/// <returns>The reference.</returns>
	private static string Reference(int row, int column) => CellReference.ColumnName(column) + (row + 1).ToString(CultureInfo.InvariantCulture);

	/// <summary>Whether a double is a number: not a NaN or an infinity.</summary>
	/// <param name="value">The value.</param>
	/// <returns>Whether it is finite.</returns>
#if NET || NETSTANDARD2_1
	private static bool IsFinite(double value) => double.IsFinite(value);
#else
	private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
#endif

	/// <summary>Whether a row's bit is set.</summary>
	/// <param name="bits">The bitset.</param>
	/// <param name="row">The row, from 1.</param>
	/// <returns>Whether it is.</returns>
	private static bool Has(ulong[] bits, long row) => (bits[(row - 1) >> 6] & (1UL << (int)((row - 1) & 63))) != 0;

	/// <summary>Sets or clears a row's bit.</summary>
	/// <param name="bits">The bitset.</param>
	/// <param name="row">The row, from 1.</param>
	/// <param name="value">Whether it is set.</param>
	private static void Set(ulong[] bits, long row, bool value)
	{
		var mask = 1UL << (int)((row - 1) & 63);
		bits[(row - 1) >> 6] = value ? bits[(row - 1) >> 6] | mask : bits[(row - 1) >> 6] & ~mask;
	}

	/// <summary>The count of a word's trailing zero bits.</summary>
	/// <param name="word">The word, not 0.</param>
	/// <returns>The count.</returns>
#if NET
	private static int TrailingZeros(ulong word) => System.Numerics.BitOperations.TrailingZeroCount(word);
#else
	private static int TrailingZeros(ulong word)
	{
		var count = 0;
		while ((word & 1) == 0)
		{
			word >>= 1;
			count++;
		}

		return count;
	}
#endif

	/// <summary>Throws the exception that a fill threw before, if one did: the scanner's state is then not to be trusted.</summary>
	private void ThrowIfFaulted()
	{
		if (fault is not null)
		{
			ExceptionDispatchInfo.Capture(fault).Throw();
		}
	}

	/// <summary>Scans what the window holds, turning the records' damage into the sheet's errors, at the cell or row being read.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <returns>Why the scan stopped.</returns>
	/// <exception cref="CsvFormatException">The sheet's content can't be read.</exception>
	/// <exception cref="InvalidDataException">The sheet passes a limit.</exception>
	private Step Scan<TTarget>(TTarget target)
		where TTarget : struct, IRecordTarget
	{
		try
		{
			return TryScan(target);
		}
		catch (InvalidDataException e) when (RecordError.TryGet(e, out var offset, out var detail))
		{
			// The records' damage; a limit's is not one. Only a cell's record of the row being read is the row's, and a
			// formula's String's (the cell being decoded, whose column is known) is the cell's.
			var inRow = place is Place.InRow or Place.Skipping && (IsCell(RecordError.TypeOf(e)) || cellColumn >= 0);

			throw rows.Error(offset, detail, inRow ? cellColumn : -1, inRow ? rows.Row : 0, e);
		}
	}

	/// <summary>Reads records from the window until it needs a refill, the target is full, or the rows end.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <returns>Why the scan stopped.</returns>
	/// <exception cref="CsvFormatException">The sheet's content can't be read.</exception>
	/// <exception cref="InvalidDataException">A record can't be read, or the sheet passes a limit.</exception>
	private Step TryScan<TTarget>(TTarget target)
		where TTarget : struct, IRecordTarget
	{
		while (true)
		{
			if (place == Place.Done)
			{
				return Step.Done;
			}

			if (place == Place.Ending)
			{
				if (!rows.End(target))
				{
					return Step.Full;
				}

				place = Place.Done;

				return Step.Done;
			}

			if (!records.TryRead(out var type, out var body))
			{
				if (!records.IsEnd)
				{
					return Step.More;
				}

				throw rows.Error(records.Position, begun ? "the stream ends before the sheet's EOF" : "the sheet's substream has no BOF", -1, 0);
			}

			if (!begun)
			{
				var bof = new Biff8Body(body, records, "the sheet's BOF");
				if (type != Biff8Type.BeginOfFile || bof.ReadUInt16("version (vers)") != Biff8Type.Biff8Version)
				{
					throw rows.Error(records.Offset, $"the sheet's first record is of type 0x{type:X4}, not a BIFF8 BOF (0x{Biff8Type.BeginOfFile:X4}, version 0x{Biff8Type.Biff8Version:X4})", -1, 0);
				}

				begun = true;
				depth = 1;

				continue;
			}

			// Nested substreams are counted by their records' types alone.
			if (type == Biff8Type.BeginOfFile)
			{
				if (++depth > 2)
				{
					throw rows.Error(records.Offset, "its BOF opens a substream inside a substream inside the sheet's, deeper than substreams nest", -1, 0);
				}

				continue;
			}

			var sheetEnd = false;
			if (type == Biff8Type.EndOfFile)
			{
				if (--depth > 0)
				{
					continue;
				}

				// The sheet's own EOF: the scan doesn't read past it, and may come back to it.
				depth = 1;
				sheetEnd = true;
			}
			else if (depth > 1)
			{
				continue;
			}

			if (place == Place.Width)
			{
				if (sheetEnd || type == Biff8Type.DefaultWidth)
				{
					// Found, or not there: back to where the rows begin.
					if (!sheetEnd)
					{
						ReadWidth(body);
					}

					widthKnown = true;
					place = Place.Before;
					records.Seek(widthFrom);
				}

				continue;
			}

			if (sheetEnd || type == Biff8Type.Window2)
			{
				if (place == Place.Before && !Begin(target, sheetEnd, true, out var begin))
				{
					if (begin == Step.Full)
					{
						return Step.Full;
					}

					continue;
				}

				if (!EndRows(target))
				{
					return Step.Full;
				}

				continue;
			}

			if (IsCell(type))
			{
				if (place == Place.Before && !Begin(target, false, false, out var begin))
				{
					if (begin == Step.Full)
					{
						return Step.Full;
					}

					continue;
				}

				var step = ReadCell(target, type, body);
				if (step != Step.Done)
				{
					return step;
				}

				continue;
			}

			switch (type)
			{
				case Biff8Type.Row:
				{
					if (place == Place.Before && !Begin(target, false, false, out var begin))
					{
						if (begin == Step.Full)
						{
							return Step.Full;
						}

						// The DxGCol look starts here, and comes back to this record.
						continue;
					}

					// Begun above, before the record is read: so no Row record is read twice (a rewind after a full target comes
					// back to this one only when it is refused).
					var number = new Biff8Body(body, records, "a Row").ReadUInt16("row (rw)") + 1L;
					if (number <= rowRecordNumber && place is not Place.Ending)
					{
						// Out of order or repeated: the rows before it started, then refused at it as an .xlsx row is.
						var refused = RefuseRow(target, number);
						if (refused != Step.Done)
						{
							return refused;
						}

						break;
					}

					rowRecordNumber = number;
					ReadRow(body);

					break;
				}

				case Biff8Type.Dimensions when place == Place.Before:
					if (!Begin(target, false, false, out var dimensions) && dimensions == Step.Full)
					{
						return Step.Full;
					}

					break;
				case Biff8Type.DefaultRowHeight when place == Place.Before && readsRows:
					missingRowsHidden = (new Biff8Body(body, records, "a DefaultRowHeight").ReadUInt16("flags") & MissingRowsHiddenFlag) != 0;
					rows.SetMissingRowsHidden(missingRowsHidden);

					break;
				case Biff8Type.ColumnInfo when place == Place.Before && readsColumns:
					ReadColumns(body);

					break;
				case Biff8Type.DefaultWidth when place == Place.Before && readsColumns:
					ReadWidth(body);
					widthKnown = true;

					break;
				case Biff8Type.SharedFormula or Biff8Type.Array or Biff8Type.Table when groups is not null && place is Place.InRow or Place.Skipping:
					// In every row whatever its fate; an anchor's look ahead has held it already, which the store keeps.
					ReadGroup(type, body);

					break;
			}
		}
	}

	/// <summary>
	/// Begins the rows at the first record of them, the rows' end, or a record that comes after them, once what hides columns
	/// is known: when hidden columns are skipped, some column has no <c>ColInfo</c> and no <c>DxGCol</c> came before, the scan
	/// first looks for one past the cells and comes back. When the held record fills the target, the scan goes back to the
	/// record, which the next fill reads again; but a sheet without rows begins them as it ends them
	/// (<see cref="RowAssembler.End"/>), whose held record is written whether it fills the target or not, as an <c>.xlsx</c>
	/// without <c>sheetData</c> is read.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="atEnd">Whether the record is the sheet's <c>EOF</c>: no <c>DxGCol</c> is left to look for.</param>
	/// <param name="endsRows">Whether the record ends the rows (<c>Window2</c> or the <c>EOF</c>), which the caller then ends.</param>
	/// <param name="step">When the rows haven't begun: <see cref="Step.Full"/> when the target filled, <see cref="Step.More"/> when the look for <c>DxGCol</c> has started.</param>
	/// <returns>Whether the rows have begun, and the record is to be read now.</returns>
	private bool Begin<TTarget>(TTarget target, bool atEnd, bool endsRows, out Step step)
		where TTarget : struct, IRecordTarget
	{
		step = Step.Done;
		if (readsColumns && !widthKnown && !atEnd && HasUncovered())
		{
			widthFrom = records.Offset;
			place = Place.Width;
			step = Step.More;

			return false;
		}

		widthKnown = true;
		place = Place.Rows;
		if (!endsRows && !rows.BeginRows(target))
		{
			records.Seek(records.Offset);
			step = Step.Full;

			return false;
		}

		return true;
	}

	/// <summary>Whether a column of the grid has no <c>ColInfo</c>, so that <c>DxGCol</c> decides whether it is hidden.</summary>
	/// <returns>Whether one has none.</returns>
	private bool HasUncovered()
	{
		foreach (var word in covered!)
		{
			if (word != ulong.MaxValue)
			{
				return true;
			}
		}

		return false;
	}

	/// <summary>Reads <c>DxGCol</c>: the columns no <c>ColInfo</c> covers are hidden when the sheet's default width is 0.</summary>
	/// <param name="body">The record's body.</param>
	/// <exception cref="InvalidDataException">A field is past the record.</exception>
	private void ReadWidth(ReadOnlySpan<byte> body) => rows.SetUncoveredColumnsHidden(new Biff8Body(body, records, "a DxGCol").ReadUInt16("default width (dxGCol)") == 0);

	/// <summary>Reads <c>ColInfo</c>: its columns hide by <c>fHidden</c> or a width (<c>coldx</c>) of 0; its last is clamped to the grid's.</summary>
	/// <param name="body">The record's body.</param>
	/// <exception cref="InvalidDataException">A field is past the record.</exception>
	/// <exception cref="CsvFormatException">Its first column is outside the grid, or its last is before it.</exception>
	private void ReadColumns(ReadOnlySpan<byte> body)
	{
		var info = new Biff8Body(body, records, "a ColInfo");
		var first = info.ReadUInt16("first column (colFirst)");
		var last = info.ReadUInt16("last column (colLast)");
		var width = info.ReadUInt16("width (coldx)");
		info.ReadUInt16("format (ixfe)");
		var flags = info.ReadUInt16("flags");
		rows.SetColumnsHidden(first, last, (flags & ColumnHiddenFlag) != 0 || width == 0, records.Offset, "a ColInfo");
		for (var column = first; column <= Math.Min((int)last, GridColumns - 1); column++)
		{
			covered![column >> 6] |= 1UL << (column & 63);
		}
	}

	/// <summary>
	/// Reads a <c>Row</c> record: its row has one, hidden by a height (<c>miyRw</c>) of 0 or <c>fDyZero</c>. A record of a row
	/// already started, after the row's cells or a later row's, is read too late for its row, which was started as the
	/// sheet's default row height has the rows without one: when hidden rows are skipped, one that changes that state (hides
	/// a row started shown, or shows one started hidden) is refused, naming the row, since Excel sets the row by it (session
	/// K2's <c>guide-rowafter.xls</c>); otherwise, and in a row above the area, it is passed over, the row keeping what it
	/// was started with, which every other read's values don't depend on (the user's decision of 2026-12-01).
	/// </summary>
	/// <param name="body">The record's body.</param>
	/// <exception cref="InvalidDataException">A field is past the record.</exception>
	/// <exception cref="CsvFormatException">Hidden rows are skipped, and the record comes after its row was started and changes its hidden state.</exception>
	private void ReadRow(ReadOnlySpan<byte> body)
	{
		var row = new Biff8Body(body, records, "a Row");
		var number = row.ReadUInt16("row (rw)") + 1L;
		row.ReadUInt16("first column (colMic)");
		row.ReadUInt16("column after the last (colMac)");
		var height = row.ReadUInt16("height (miyRw)");
		row.ReadBytes(4, "reserved bytes");
		var flags = row.ReadByte("flags");
		var hides = height == 0 || (flags & RowHiddenFlag) != 0;
		if (number > started)
		{
			Set(present, number, true);
			Set(hiddenRows, number, hides);
		}
		else if (readsRows && number >= firstAreaRow && hides != missingRowsHidden)
		{
			// The row was started as the sheet's default has the rows without a Row record, which this one changes.
			var what = !hides ? "shows it, where the sheet's default row height (fDyZero) hides the rows without one"
				: height == 0 ? "hides it by a height (miyRw) of 0" : "hides it by fDyZero";

			throw rows.Error(
				records.Offset,
				$"its Row record, which {what}, comes after its cells or a later row's, and Excel sets the row by it: when hidden rows are skipped, a row's Row record must come before its cells",
				-1,
				number);
		}
	}

	/// <summary>
	/// Refuses a <c>Row</c> record that isn't after the one before it (decision 35): the rows up to that one's are started, as
	/// the records before say, and then this one's, which <see cref="RowAssembler.StartRow"/> refuses as it refuses an
	/// <c>.xlsx</c>'s row out of order, at the row. When the target fills first, the scan goes back to this record.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="number">The record's row, from 1.</param>
	/// <returns><see cref="Step.Full"/> when the target filled; <see cref="Step.Done"/> when the rows ended before it (a row below the area).</returns>
	/// <exception cref="CsvFormatException">The row is not after the row before it.</exception>
	/// <exception cref="InvalidDataException">The rows take the workbook past its uncompressed size.</exception>
	private Step RefuseRow<TTarget>(TTarget target, long number)
		where TTarget : struct, IRecordTarget
	{
		var trigger = records.Offset;
		var arrival = StartRowsBefore(target, rowRecordNumber + 1, trigger);
		if (arrival == Arrival.Started)
		{
			arrival = Arrive(target, number);
		}

		if (arrival == Arrival.Full)
		{
			return Step.Full;
		}

		if (arrival == Arrival.Below)
		{
			return Step.Done;
		}

		throw rows.Error(trigger, $"its Row record, of row {number}, is not after the one before it, of row {rowRecordNumber}: rows must be in order", -1, number);
	}

	/// <summary>Whether Excel hides a row: by its <c>Row</c> record, or, without one, as the sheet hides the rows it lacks.</summary>
	/// <param name="row">The row, from 1.</param>
	/// <returns>Whether it is hidden.</returns>
	private bool IsHidden(long row) => Has(present, row) ? Has(hiddenRows, row) : missingRowsHidden;

	/// <summary>
	/// Comes to a cell's row after the one being read: ends that row, starts the rows between that have a <c>Row</c> record,
	/// and starts the cell's. When the target fills first, the scan goes back to the cell's record.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="row">The cell's row, from 1.</param>
	/// <returns>What it came to.</returns>
	/// <exception cref="CsvFormatException">The row is not after the row before it.</exception>
	/// <exception cref="InvalidDataException">The rows take the workbook past its uncompressed size.</exception>
	private Arrival Arrive<TTarget>(TTarget target, long row)
		where TTarget : struct, IRecordTarget
	{
		var trigger = records.Offset;
		var arrival = StartRowsBefore(target, row, trigger);
		if (arrival != Arrival.Started)
		{
			return arrival;
		}

		var fate = rows.StartRow(target, row, IsHidden(row), trigger);
		switch (fate)
		{
			case RowFate.Full:
				records.Seek(trigger);

				return Arrival.Full;
			case RowFate.Below:
				place = Place.Ending;

				return Arrival.Below;
			case RowFate.Skip:
				place = Place.Skipping;

				break;
			default:
				place = Place.InRow;

				break;
		}

		current = row;
		started = row;

		return Arrival.Started;
	}

	/// <summary>
	/// Ends the row being read, and starts each row before a row that has a <c>Row</c> record and isn't started yet, in order,
	/// each a row without cells.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="before">The row they come before: the next one with cells, or one past the grid at the rows' end.</param>
	/// <param name="trigger">The offset of the record that came to them, which the scan goes back to when the target fills.</param>
	/// <returns><see cref="Arrival.Started"/> when they are all started, else why not.</returns>
	/// <exception cref="InvalidDataException">The rows take the workbook past its uncompressed size.</exception>
	private Arrival StartRowsBefore<TTarget>(TTarget target, long before, long trigger)
		where TTarget : struct, IRecordTarget
	{
		if (place == Place.InRow)
		{
			place = Place.Rows;
			if (!rows.EndRow(target))
			{
				records.Seek(trigger);

				return Arrival.Full;
			}
		}

		place = Place.Rows;
		for (var row = NextPresent(started + 1, before); row > 0; row = NextPresent(started + 1, before))
		{
			var fate = rows.StartRow(target, row, Has(hiddenRows, row), trigger);
			if (fate == RowFate.Full)
			{
				records.Seek(trigger);

				return Arrival.Full;
			}

			if (fate == RowFate.Below)
			{
				place = Place.Ending;

				return Arrival.Below;
			}

			started = row;
			if (fate != RowFate.Skip && !rows.EndRow(target))
			{
				records.Seek(trigger);

				return Arrival.Full;
			}
		}

		return Arrival.Started;
	}

	/// <summary>The first row from a row on, before another, that has a <c>Row</c> record, a word of the bitset at a time.</summary>
	/// <param name="from">The first row to look at, from 1.</param>
	/// <param name="before">The row to stop before.</param>
	/// <returns>The row, or 0 when none is.</returns>
	private long NextPresent(long from, long before)
	{
		var end = Math.Min(before, GridRows + 1L);
		for (var row = from; row < end;)
		{
			var word = present[(row - 1) >> 6] >> (int)((row - 1) & 63);
			if (word != 0)
			{
				var found = row + TrailingZeros(word);

				return found < end ? found : 0;
			}

			row = ((row - 1) | 63) + 2;
		}

		return 0;
	}

	/// <summary>
	/// Ends the rows at the first <c>Window2</c> or the sheet's <c>EOF</c>: the row being read, then the rows after it that
	/// have a <c>Row</c> record. When the target fills first, the scan goes back to the record.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <returns><see langword="false"/> when the target filled first.</returns>
	/// <exception cref="InvalidDataException">The rows take the workbook past its uncompressed size.</exception>
	private bool EndRows<TTarget>(TTarget target)
		where TTarget : struct, IRecordTarget
	{
		if (place is Place.Rows or Place.InRow or Place.Skipping)
		{
			var arrival = StartRowsBefore(target, GridRows + 1L, records.Offset);
			if (arrival == Arrival.Full)
			{
				return false;
			}
		}

		place = Place.Ending;

		return true;
	}

	/// <summary>
	/// Reads a cell record: comes to its row when it is another than the one being read, then reads its cells when the row is
	/// read, or passes over them.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="type">The record's type.</param>
	/// <param name="body">The record's body.</param>
	/// <returns><see cref="Step.Done"/> to go on; <see cref="Step.Full"/> when the target filled; <see cref="Step.More"/> when a formula's string isn't in the window yet.</returns>
	/// <exception cref="CsvFormatException">A cell can't be read.</exception>
	/// <exception cref="InvalidDataException">A field is past the record, or a limit is passed.</exception>
	private Step ReadCell<TTarget>(TTarget target, int type, ReadOnlySpan<byte> body)
		where TTarget : struct, IRecordTarget
	{
		var cell = new Biff8Body(body, records, CellRecord(type));
		var row = cell.ReadUInt16("row (rw)") + 1L;
		if (type == Biff8Type.Formula && groups is not null && body.Length >= 4)
		{
			// Before the row's fate is known: a skipped row's cells aren't decoded, but a group can be anchored at one.
			formulaRow = (int)(row - 1);
			formulaColumn = body[2] | (body[3] << 8);
		}

		if (place is not (Place.InRow or Place.Skipping) || row != current)
		{
			var arrival = Arrive(target, row);
			if (arrival != Arrival.Started)
			{
				return arrival == Arrival.Full ? Step.Full : Step.Done;
			}
		}

		if (place == Place.Skipping)
		{
			// A row that is no record: its cells aren't decoded.
			return Step.Done;
		}

		switch (type)
		{
			case Biff8Type.MultipleRk:
				ReadMultipleRk(target, body);

				return Step.Done;
			case Biff8Type.MultipleBlank:
				ReadMultipleBlank(target, body);

				return Step.Done;
			case Biff8Type.Formula:
				return decompiler is null ? ReadFormula(target, body) : ReadFormulaText(target, body);
		}

		var column = cell.ReadUInt16("column (col)");
		var style = cell.ReadUInt16("format (ixfe)");
		if (!StartCell(target, column, records.Offset))
		{
			return Step.Done;
		}

		var length = records.RecordSize;
		switch (type)
		{
			case Biff8Type.Number:
				AddNumber(target, cell.ReadDouble("value (num)"), style, length);

				break;
			case Biff8Type.Rk:
				AddRk(target, cell.ReadUInt32("value (RkNumber)"), style, length);

				break;
			case Biff8Type.LabelSst:
				AddShared(target, cell.ReadUInt32("value (isst)"), style, length);

				break;
			case Biff8Type.BoolErr:
			{
				var value = cell.ReadByte("value (bBoolErr)");
				var kind = cell.ReadByte("kind (fError)");
				if (kind > 1)
				{
					throw rows.Error(records.Offset, $"its BoolErr's kind (fError), {kind}, is not 0 or 1", cellColumn, rows.Row);
				}

				if (kind == 0)
				{
					AddBool(target, value, style, length);
				}
				else
				{
					AddError(target, value, style, length);
				}

				break;
			}

			case Biff8Type.Label:
			case Biff8Type.RichString:
			{
				// An XLUnicodeString: its count, its flags, its characters; an RString's runs after them are left.
				var count = cell.ReadUInt16("value's length");
				if (count > MaxCharacters)
				{
					throw rows.Error(records.Offset, $"its value has {count} characters, more than the {MaxCharacters} a cell can have", cellColumn, rows.Row);
				}

				var characters = cell.ReadCharacters(count, "value", out var high);
				AddText(target, characters, high, style, length);

				break;
			}
		}

		cellColumn = -1;

		return Step.Done;
	}

	/// <summary>Starts a cell of the row being read: its role, and its column kept for errors while it is decoded.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="column">The cell's column, from 0.</param>
	/// <param name="offset">The offset of the cell's record, for errors.</param>
	/// <returns>Whether its value is to be decoded: a field, or a merged range's top-left cell.</returns>
	/// <exception cref="CsvFormatException">The column is past the grid, or not after the cell before.</exception>
	/// <exception cref="InvalidDataException">The fills before it take the workbook past its uncompressed size.</exception>
	private bool StartCell<TTarget>(TTarget target, int column, long offset)
		where TTarget : struct, IRecordTarget
	{
		cellColumn = column;
		if (rows.StartCell(target, column, offset) == CellRole.NotField)
		{
			cellColumn = -1;

			return false;
		}

		return true;
	}

	/// <summary>Reads a <c>MulRk</c>: its row, its first column, an <c>RkRec</c> (a format and an RK) a column, its last column.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="body">The record's body.</param>
	/// <exception cref="CsvFormatException">Its numbers aren't its columns', or a cell can't be read.</exception>
	/// <exception cref="InvalidDataException">A field is past the record, or a limit is passed.</exception>
	private void ReadMultipleRk<TTarget>(TTarget target, ReadOnlySpan<byte> body)
		where TTarget : struct, IRecordTarget
	{
		var (first, count) = Columns(body, RkRecordSize, "a MulRk");
		for (var i = 0; i < count; i++)
		{
			var record = body.Slice(4 + (RkRecordSize * i), RkRecordSize);
			if (StartCell(target, first + i, records.Offset))
			{
				AddRk(target, BinaryPrimitives.ReadUInt32LittleEndian(record.Slice(2)), BinaryPrimitives.ReadUInt16LittleEndian(record), RkRecordSize);
				cellColumn = -1;
			}
		}
	}

	/// <summary>Reads a <c>MulBlank</c>: its row, its first column, a format a column, its last column; no value.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="body">The record's body.</param>
	/// <exception cref="CsvFormatException">Its formats aren't its columns', or a cell is out of order or past the grid.</exception>
	/// <exception cref="InvalidDataException">The fills before a cell take the workbook past its uncompressed size.</exception>
	private void ReadMultipleBlank<TTarget>(TTarget target, ReadOnlySpan<byte> body)
		where TTarget : struct, IRecordTarget
	{
		var (first, count) = Columns(body, 2, "a MulBlank");
		for (var i = 0; i < count; i++)
		{
			StartCell(target, first + i, records.Offset);
			cellColumn = -1;
		}
	}

	/// <summary>
	/// The columns of a record of many cells: its first column, after its row, and its last, its last 2 bytes; the cells
	/// between, each of a size, must be as many as the columns.
	/// </summary>
	/// <param name="body">The record's body.</param>
	/// <param name="size">The bytes of each cell.</param>
	/// <param name="record">The record, for errors.</param>
	/// <returns>The first column and the count of cells.</returns>
	/// <exception cref="CsvFormatException">The cells are not as many as the columns.</exception>
	/// <exception cref="InvalidDataException">The record is shorter than its row and columns.</exception>
	private (int First, int Count) Columns(ReadOnlySpan<byte> body, int size, string record)
	{
		var fields = new Biff8Body(body, records, record);
		fields.ReadUInt16("row (rw)");
		var first = fields.ReadUInt16("first column (colFirst)");
		if (body.Length < 6)
		{
			throw records.Error($"{record}'s last column (colLast) needs 2 bytes, and the record has {body.Length - 4} left");
		}

		var last = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(body.Length - 2));
		var count = (body.Length - 6) / size;
		if ((body.Length - 6) % size != 0 || last < first || count != last - first + 1)
		{
			throw rows.Error(records.Offset, $"its {record.Substring(record.IndexOf(' ') + 1)} has {body.Length - 6} bytes of cells, which are not {size} each for its columns {first} to {last}", -1, rows.Row);
		}

		return (first, count);
	}

	/// <summary>
	/// Reads a <c>Formula</c>'s saved value (<c>FormulaValue</c>): a number, or, when its last 2 bytes are 0xFFFF, by its first
	/// byte a string (in the <c>String</c> record after it), a boolean, an error, or an empty string. A string's
	/// <c>String</c> is found first, before the cell is placed, so that a refill can come back to the formula.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="body">The record's body.</param>
	/// <returns><see cref="Step.Done"/> to go on; <see cref="Step.More"/> when the string's records aren't whole in the window yet.</returns>
	/// <exception cref="CsvFormatException">The saved value isn't one Excel writes, or its string is missing.</exception>
	/// <exception cref="InvalidDataException">A field is past the records, or a limit is passed.</exception>
	private Step ReadFormula<TTarget>(TTarget target, ReadOnlySpan<byte> body)
		where TTarget : struct, IRecordTarget
	{
		var formula = new Biff8Body(body, records, "a Formula");
		formula.ReadUInt16("row (rw)");
		var column = formula.ReadUInt16("column (col)");
		var style = formula.ReadUInt16("format (ixfe)");
		var value = formula.ReadBytes(8, "saved value (val)");

		return ReadFormulaValue(target, column, style, value, records.Offset, records.RecordSize);
	}

	/// <summary>
	/// Reads a <c>Formula</c>'s saved value, once its fields are read: <see cref="ReadFormula"/>'s, and a cell's whose value
	/// reads when formulas read as text (an array formula's other cell, a data table's). The scan is after the
	/// <c>Formula</c>, or after an anchor's look at its group's record, which then goes back to that record: a string's
	/// <c>String</c> is looked for from there, past the group's record.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="column">The cell's column.</param>
	/// <param name="style">The cell's format.</param>
	/// <param name="value">The saved value (<c>val</c>), 8 bytes.</param>
	/// <param name="formulaOffset">The <c>Formula</c>'s offset, which a refill comes back to.</param>
	/// <param name="length">The <c>Formula</c>'s bytes.</param>
	/// <returns><see cref="Step.Done"/> to go on; <see cref="Step.More"/> when the string's records aren't whole in the window yet.</returns>
	/// <exception cref="CsvFormatException">The saved value isn't one Excel writes, or its string is missing.</exception>
	/// <exception cref="InvalidDataException">A field is past the records, or a limit is passed.</exception>
	private Step ReadFormulaValue<TTarget>(TTarget target, int column, int style, ReadOnlySpan<byte> value, long formulaOffset, int length)
		where TTarget : struct, IRecordTarget
	{
		if (BinaryPrimitives.ReadUInt16LittleEndian(value.Slice(6)) != 0xFFFF)
		{
			if (StartCell(target, column, formulaOffset))
			{
				AddNumber(target, BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(value)), style, length);
			}

			cellColumn = -1;

			return Step.Done;
		}

		var kind = value[0];
		var result = value[2];
		if (kind != 0)
		{
			if (StartCell(target, column, formulaOffset))
			{
				switch (kind)
				{
					case 1:
						AddBool(target, result, style, length);

						break;
					case 2:
						AddError(target, result, style, length);

						break;
					case 3:
						// An empty string: no value.
						break;
					default:
						throw rows.Error(records.Offset, $"its formula's saved value is of type {kind}, which Excel never writes", cellColumn, rows.Row);
				}
			}

			cellColumn = -1;

			return Step.Done;
		}

		// A string: in the String after the formula, past at most one Array, Table or ShrFmla and its Continues, with its own
		// Continues. Damage to them is the cell's: its column is known.
		cellColumn = column;
		var missing = -1;
		var passed = false;
		var chain = default(ReadOnlySpan<byte>);
		while (true)
		{
			if (!records.TryRead(out var next, out _))
			{
				if (!records.IsEnd)
				{
					cellColumn = -1;
					records.Seek(formulaOffset);

					return Step.More;
				}

				missing = -2;

				break;
			}

			if (next is Biff8Type.Array or Biff8Type.Table or Biff8Type.SharedFormula && !passed)
			{
				passed = true;
				if (!records.TryReadContinued(out _))
				{
					cellColumn = -1;
					records.Seek(formulaOffset);

					return Step.More;
				}

				continue;
			}

			if (next != Biff8Type.String)
			{
				// Read again by the scan, as the record after the cell; a second Array, Table or ShrFmla as well.
				missing = next;
				records.Seek(records.Offset);

				break;
			}

			if (!records.TryReadContinued(out chain))
			{
				cellColumn = -1;
				records.Seek(formulaOffset);

				return Step.More;
			}

			break;
		}

		if (!StartCell(target, column, formulaOffset))
		{
			return Step.Done;
		}

		if (missing != -1)
		{
			var after = missing switch
			{
				-2 => "the stream ends after it",
				Biff8Type.Array or Biff8Type.Table or Biff8Type.SharedFormula when passed => $"a second Array, Table or ShrFmla (of type 0x{missing:X4}) comes after it, where one at most may",
				_ => $"the record after it is of type 0x{missing:X4}",
			};

			throw rows.Error(formulaOffset, $"its formula's string value, a String record, is missing: {after}", cellColumn, rows.Row);
		}

		var text = new ContinuedReader(chain, records, "a String");
		var count = text.ReadUInt16("value's length");
		var high = (text.ReadByte("value's flags") & 1) != 0;
		if (count > MaxCharacters)
		{
			throw rows.Error(formulaOffset, $"its formula's string value has {count} characters, more than the {MaxCharacters} a cell can have", cellColumn, rows.Row);
		}

		if (count > 0)
		{
			var span = rows.FieldSpan(target, 3 * count);
			var written = text.ReadText(count, high, span, "value");
			rows.Commit(target, written, SheetCellKind.Text, style, length + records.ChainSize);
		}

		cellColumn = -1;

		return Step.Done;
	}

	/// <summary>
	/// Adds an RK number ([MS-XLS] 2.5.217): bit 0 divides by 100, bit 1 makes the 30 bits above them an integer, else the
	/// high 30 bits of a double. An integer's text is its digits; any other number's goes through <see cref="AddNumber"/>.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="rk">The RK.</param>
	/// <param name="style">The cell's format.</param>
	/// <param name="length">The bytes the value comes from: the record's, or a <c>MulRk</c>'s <c>RkRec</c>'s 6.</param>
	/// <exception cref="InvalidDataException">The gaps before it take the workbook past its uncompressed size.</exception>
	private void AddRk<TTarget>(TTarget target, uint rk, int style, int length)
		where TTarget : struct, IRecordTarget
	{
		var integer = (rk & 2) != 0;
		var hundredths = (rk & 1) != 0;
		if (integer && !hundredths)
		{
			var span = rows.FieldSpan(target, MaxIntegerLength);
			Utf8Formatter.TryFormat((int)rk >> 2, span, out var written);
			rows.Commit(target, written, styles.NumberKind(style), style, length);

			return;
		}

		var value = integer ? (int)rk >> 2 : BitConverter.Int64BitsToDouble((long)(rk & 0xFFFFFFFCu) << 32);
		if (hundredths)
		{
			value /= 100;
		}

		AddNumber(target, value, style, length);
	}

	/// <summary>Adds a number as its shortest round-trip text, with the kind its format gives; a NaN or an infinity as <c>#NUM!</c> (decision 29).</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="value">The number.</param>
	/// <param name="style">The cell's format.</param>
	/// <param name="length">The bytes the value comes from.</param>
	/// <exception cref="InvalidDataException">The gaps before it take the workbook past its uncompressed size.</exception>
	private void AddNumber<TTarget>(TTarget target, double value, int style, int length)
		where TTarget : struct, IRecordTarget
	{
		if (!IsFinite(value))
		{
			AddErrorText(target, "#NUM!"u8, style, length);

			return;
		}

		var span = rows.FieldSpan(target, FloatFormatter.MaxDoubleLength);
		FloatFormatter.TryFormat(value, span, out var written);
		rows.Commit(target, written, styles.NumberKind(style), style, length);
	}

	/// <summary>Adds a boolean, <c>1</c> or <c>0</c>.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="value">The byte stored.</param>
	/// <param name="style">The cell's format.</param>
	/// <param name="length">The bytes the value comes from.</param>
	/// <exception cref="CsvFormatException">The byte is neither 0 nor 1, which Excel never writes.</exception>
	/// <exception cref="InvalidDataException">The gaps before it take the workbook past its uncompressed size.</exception>
	private void AddBool<TTarget>(TTarget target, byte value, int style, int length)
		where TTarget : struct, IRecordTarget
	{
		if (value > 1)
		{
			throw rows.Error(records.Offset, $"its boolean, {value}, is not 0 or 1", cellColumn, rows.Row);
		}

		rows.Add(target, value == 0 ? "0"u8 : "1"u8, SheetCellKind.Bool, style, length);
	}

	/// <summary>Adds an error by its byte, or nothing when error cells read as null.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="code">The byte.</param>
	/// <param name="style">The cell's format.</param>
	/// <param name="length">The bytes the value comes from.</param>
	/// <exception cref="CsvFormatException">The byte is no error's (decision 29).</exception>
	/// <exception cref="InvalidDataException">The gaps before it take the workbook past its uncompressed size.</exception>
	private void AddError<TTarget>(TTarget target, byte code, int style, int length)
		where TTarget : struct, IRecordTarget
	{
		var text = ErrorText(code);
		if (text.IsEmpty)
		{
			throw rows.Error(records.Offset, $"its error, 0x{code:X2}, is not one of Excel's", cellColumn, rows.Row);
		}

		AddErrorText(target, text, style, length);
	}

	/// <summary>Adds an error's text, or nothing when error cells read as null: valueless, as a cell without a value is.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="text">The error's text.</param>
	/// <param name="style">The cell's format.</param>
	/// <param name="length">The bytes the value comes from.</param>
	/// <exception cref="InvalidDataException">The gaps before it take the workbook past its uncompressed size.</exception>
	private void AddErrorText<TTarget>(TTarget target, ReadOnlySpan<byte> text, int style, int length)
		where TTarget : struct, IRecordTarget
	{
		if (!nullErrors)
		{
			rows.Add(target, text, SheetCellKind.Error, style, length);
		}
	}

	/// <summary>Adds a shared string, its bytes beyond its record charged; an empty one is valueless.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="index">The string's index (<c>isst</c>).</param>
	/// <param name="style">The cell's format.</param>
	/// <param name="length">The bytes of the cell's record.</param>
	/// <exception cref="CsvFormatException">The index is not one of the table's.</exception>
	/// <exception cref="InvalidDataException">The gaps before it, or the string's bytes beyond its record, take the workbook past its uncompressed size.</exception>
	private void AddShared<TTarget>(TTarget target, uint index, int style, int length)
		where TTarget : struct, IRecordTarget
	{
		if (index > int.MaxValue || !strings.TryGet((int)index, out var text))
		{
			var detail = index > int.MaxValue ? $"its value, \"{index.ToString(CultureInfo.InvariantCulture)}\", is not a shared string index" : strings.MissingDetail((int)index);

			throw rows.Error(records.Offset, detail, cellColumn, rows.Row);
		}

		if (!text.IsEmpty)
		{
			rows.Add(target, text, SheetCellKind.Text, style, length);
		}
	}

	/// <summary>Adds a string stored in the cell, Latin-1 or UTF-16, as UTF-8 into the field; an empty one is valueless.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="characters">The string's characters' bytes.</param>
	/// <param name="highByte">Whether they are UTF-16.</param>
	/// <param name="style">The cell's format.</param>
	/// <param name="length">The bytes of the cell's record.</param>
	/// <exception cref="InvalidDataException">The gaps before it take the workbook past its uncompressed size.</exception>
	private void AddText<TTarget>(TTarget target, ReadOnlySpan<byte> characters, bool highByte, int style, int length)
		where TTarget : struct, IRecordTarget
	{
		if (characters.IsEmpty)
		{
			return;
		}

		var held = '\0';
		var span = rows.FieldSpan(target, highByte ? characters.Length / 2 * 3 : characters.Length * 2);
		var written = highByte ? Biff8Text.FromUtf16(characters, ref held, true, span) : Biff8Text.FromLatin1(characters, ref held, span);
		rows.Commit(target, written, SheetCellKind.Text, style, length);
	}

	/// <summary>
	/// Reads a <c>Formula</c> when formulas read as text: its fields, its formula (after <c>grbit</c> and <c>chn</c>), and,
	/// at an anchor whose group no record before it gave, the record after it; then its text, its group's, or its saved
	/// value (<see cref="ReadFormulaValue"/>). Nothing is placed before the looks ahead, so that a refill comes back to it.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="body">The record's body.</param>
	/// <returns><see cref="Step.Done"/> to go on; <see cref="Step.More"/> when the record after an anchor, or a value's string, isn't whole in the window yet.</returns>
	/// <exception cref="CsvFormatException">
	/// The formula doesn't fit its record, the decompiler refuses it, it is a group's whose record no record before it gave,
	/// or it is an anchor whose group's record doesn't follow it; or its saved value, read instead, isn't one Excel writes.
	/// </exception>
	/// <exception cref="InvalidDataException">A field is past the records, or a limit is passed.</exception>
	private Step ReadFormulaText<TTarget>(TTarget target, ReadOnlySpan<byte> body)
		where TTarget : struct, IRecordTarget
	{
		var formula = new Biff8Body(body, records, "a Formula");
		var row = formula.ReadUInt16("row (rw)");
		var column = formula.ReadUInt16("column (col)");
		var style = formula.ReadUInt16("format (ixfe)");
		var value = formula.ReadBytes(8, "saved value (val)");
		formula.ReadUInt16("flags (grbit)");
		formula.ReadBytes(4, "reserved (chn)");
		var formulaOffset = records.Offset;
		var length = records.RecordSize;
		var parsed = ParsedFormula.TryRead(formula.ReadBytes(formula.Remaining, "formula"), FormulaLayout.Biff8, out var tokens, out var extra, out _, out var error);
		var member = false;
		var found = false;
		var group = default(FormulaGroup);
		var anchorRow = 0;
		var anchorColumn = 0;
		var lookedType = 0;
		var lookedRow = 0;
		var lookedColumn = 0;
		if (parsed && ParsedFormula.TryReadAnchor(tokens, extra, FormulaLayout.Biff8, out var table, out anchorRow, out anchorColumn))
		{
			if (table)
			{
				// A data table's cell (PtgTbl): its value, as an .xlsx's.
				return ReadFormulaValue(target, column, style, value, formulaOffset, length);
			}

			member = true;
			found = groups!.TryGet(anchorRow, anchorColumn, out group);
			if (!found && anchorRow == row && anchorColumn == column)
			{
				// The anchor: its group's record is the next one, held now and read again by the scan after the cell.
				if (LookAtGroup(formulaOffset, out lookedType, out lookedRow, out lookedColumn) == Step.More)
				{
					return Step.More;
				}

				found = groups.TryGet(anchorRow, anchorColumn, out group);
			}

			if (found && anchorRow == row && anchorColumn == column)
			{
				// The anchor's records are its own and its group's, whether the look read the group now or before a refill.
				length += group.RecordLength;
			}

			if (found && (group.Kind == FormulaGroupKind.DataTable || (group.Kind == FormulaGroupKind.Array && (anchorRow != row || anchorColumn != column))))
			{
				// An array formula's other cell, or a data table's: its value, as an .xlsx's.
				return ReadFormulaValue(target, column, style, value, formulaOffset, length);
			}
		}

		if (!StartCell(target, column, formulaOffset))
		{
			return Step.Done;
		}

		if (!parsed)
		{
			throw rows.Error(formulaOffset, error!, cellColumn, rows.Row);
		}

		if (!member)
		{
			AddFormulaText(target, tokens, extra, FormulaPlace.Cell(formulaSheet, row, column), length, formulaOffset);
		}
		else if (!found)
		{
			var detail = anchorRow != row || anchorColumn != column
				? $"its formula is the shared or array formula at {Reference(anchorRow, anchorColumn)}, which no record before it gives"
				: lookedType == 0
				? "its formula makes it the first cell of a shared or array formula (a PtgExp to itself), and the record after it is no ShrFmla, Array or Table"
				: $"its formula makes it the first cell of a shared or array formula (a PtgExp to itself), and the {GroupName(lookedType)} after it begins at {Reference(lookedRow, lookedColumn)}";

			throw rows.Error(formulaOffset, detail, cellColumn, rows.Row);
		}
		else if (group.Error is not null)
		{
			var kind = group.Kind == FormulaGroupKind.Shared ? "shared formula at" : "array formula at";

			throw rows.Error(formulaOffset, $"its formula is the {kind} {Reference(anchorRow, anchorColumn)}, whose record's formula can't be read: {group.Error}", cellColumn, rows.Row);
		}
		else
		{
			var place = group.Kind == FormulaGroupKind.Shared ? FormulaPlace.Shared(formulaSheet, row, column) : FormulaPlace.Cell(formulaSheet, row, column);
			AddFormulaText(target, group.Tokens, group.Extra, place, length, formulaOffset);
		}

		cellColumn = -1;

		return Step.Done;
	}

	/// <summary>
	/// Looks at the record after an anchor's <c>Formula</c>, its group's when Excel writes it: holds it when it is a
	/// <c>ShrFmla</c>, <c>Array</c> or <c>Table</c>, then goes back to it, which the scan reads again after the cell. Damage in
	/// it is what the scan would make of it (the sheet's, in a group's record: step 15b's review, nit 7), so no cell is named.
	/// </summary>
	/// <param name="formulaOffset">The <c>Formula</c>'s offset, which a refill comes back to.</param>
	/// <param name="groupType">The record's type when it is a group's; else 0.</param>
	/// <param name="firstRow">The group's block's first row, from 0, when it is one.</param>
	/// <param name="firstColumn">The group's block's first column, when it is one.</param>
	/// <returns><see cref="Step.More"/> when the record isn't whole in the window yet; else <see cref="Step.Done"/>.</returns>
	/// <exception cref="InvalidDataException">The record can't be read, or the groups pass the limit.</exception>
	private Step LookAtGroup(long formulaOffset, out int groupType, out int firstRow, out int firstColumn)
	{
		groupType = 0;
		firstRow = 0;
		firstColumn = 0;
		if (!records.TryRead(out var next, out var body))
		{
			if (!records.IsEnd)
			{
				records.Seek(formulaOffset);

				return Step.More;
			}

			return Step.Done;
		}

		var offset = records.Offset;
		if (IsGroup(next))
		{
			groupType = next;
			(firstRow, firstColumn) = ReadGroup(next, body);
		}

		records.Seek(offset);

		return Step.Done;
	}

	/// <summary>
	/// Reads a group's record (<c>ShrFmla</c>, <c>Array</c> or <c>Table</c>): its block (<c>RefU</c>), whose first cell is its
	/// anchor but for a <c>ShrFmla</c>'s (<see cref="FormulaGroups.AnchorOfShared"/>), then a <c>ShrFmla</c>'s reserved byte and use count (<c>cUse</c>) or an <c>Array</c>'s flags and unused bytes,
	/// and its formula, held by its anchor; a group at an anchor held already is left.
	/// </summary>
	/// <param name="type">The record's type.</param>
	/// <param name="body">The record's body.</param>
	/// <returns>The block's first cell: its row, from 0, and its column.</returns>
	/// <exception cref="InvalidDataException">The block is past the record, or the groups pass the limit.</exception>
	/// <remarks>
	/// A <c>RefU</c>'s rows are 16 bits and its columns 8, so its block is on the BIFF8 grid (65,536 rows, 256 columns): no
	/// block is past it, as a <c>BrtShrFmla</c>'s can be.
	/// </remarks>
	private (int Row, int Column) ReadGroup(int type, ReadOnlySpan<byte> body)
	{
		var (kind, name) = type switch
		{
			Biff8Type.SharedFormula => (FormulaGroupKind.Shared, "a ShrFmla"),
			Biff8Type.Array => (FormulaGroupKind.Array, "an Array"),
			_ => (FormulaGroupKind.DataTable, "a Table"),
		};
		var group = new Biff8Body(body, records, name);
		var firstRow = group.ReadUInt16("first row (rwFirst)");
		var lastRow = group.ReadUInt16("last row (rwLast)");
		var firstColumn = group.ReadByte("first column (colFirst)");
		var lastColumn = group.ReadByte("last column (colLast)");
		var tokens = default(ReadOnlySpan<byte>);
		var extra = default(ReadOnlySpan<byte>);
		string? error = null;
		if (kind != FormulaGroupKind.DataTable)
		{
			group.ReadBytes(kind == FormulaGroupKind.Shared ? 2 : 6, kind == FormulaGroupKind.Shared ? "reserved byte and use count (cUse)" : "flags and unused bytes");
			if (!ParsedFormula.TryRead(group.ReadBytes(group.Remaining, "formula"), FormulaLayout.Biff8, out tokens, out extra, out _, out error))
			{
				tokens = default;
				extra = default;
			}
		}

		var (anchorRow, anchorColumn) = kind == FormulaGroupKind.Shared
			? FormulaGroups.AnchorOfShared(formulaRow, formulaColumn, firstRow, lastRow, firstColumn, lastColumn)
			: (firstRow, firstColumn);
		groups!.Add(anchorRow, anchorColumn, kind, tokens, extra, error, records.RecordSize);

		return (firstRow, firstColumn);
	}

	/// <summary>The name of a group's record, for errors.</summary>
	/// <param name="type">The record's type: <c>ShrFmla</c>, <c>Array</c> or <c>Table</c>.</param>
	/// <returns>The name.</returns>
	private static string GroupName(int type) => type switch
	{
		Biff8Type.SharedFormula => "ShrFmla",
		Biff8Type.Array => "Array",
		_ => "Table",
	};

	/// <summary>
	/// Adds a formula's text, <c>=</c> and the decompiler's rendering, as an unstyled text field, its bytes beyond its records
	/// charged: the text's, or the tokens' and extra data's when they are more (<see cref="FormulaCharge"/>).
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="tokens">The formula's tokens.</param>
	/// <param name="extra">Its extra data.</param>
	/// <param name="place">Where it is rendered.</param>
	/// <param name="length">The bytes of the records the formula comes from.</param>
	/// <param name="offset">The offset of the cell's <c>Formula</c>, for errors.</param>
	/// <exception cref="CsvFormatException">The decompiler refuses the formula, naming the token.</exception>
	/// <exception cref="InvalidDataException">The text's bytes take the workbook past its uncompressed size.</exception>
	private void AddFormulaText<TTarget>(TTarget target, ReadOnlySpan<byte> tokens, ReadOnlySpan<byte> extra, FormulaPlace place, int length, long offset)
		where TTarget : struct, IRecordTarget
	{
		if (!decompiler!.TryRender(tokens, extra, place, out var text))
		{
			throw rows.Error(offset, decompiler.Error!, cellColumn, rows.Row);
		}

		var span = rows.FieldSpan(target, text.Length + 1);
		span[0] = (byte)'=';
		text.CopyTo(span.Slice(1));
		rows.Commit(target, text.Length + 1, SheetCellKind.Text, FormulaCharge.RecordLength(text.Length + 1, tokens.Length + extra.Length, length));
	}
}
