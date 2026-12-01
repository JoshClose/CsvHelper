using System;
using System.Buffers.Text;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// Reads the rows of an <c>.xlsb</c> worksheet part (<c>xl/worksheets/sheet1.bin</c>) into records, as
/// <see cref="SheetScanner"/> reads an <c>.xlsx</c>'s: the cell decoder of BIFF12 over <see cref="Biff12Records"/>, whose
/// rows and cells <see cref="RowAssembler"/> places (Phase 10's step 11). It reads forward only, and stops at
/// <c>BrtEndSheetData</c>, inflating nothing after it.
/// </summary>
/// <remarks>
/// <para>
/// <b>Records.</b> The part's first record read must be <c>BrtBeginSheet</c>. Before the rows, <c>BrtWsFmtInfo</c> (when
/// hidden rows or columns are skipped) and <c>BrtColInfo</c> (when hidden columns are) give what is hidden; then
/// <c>BrtBeginSheetData</c> begins the rows, each <c>BrtRowHdr</c> starts one, the cell records after it are its cells, and
/// <c>BrtEndSheetData</c> (or <c>BrtEndSheet</c>, for a sheet without rows) ends them. Every other record, and every record
/// in an alternate-content or future-record block, is skipped as its bytes arrive (<see cref="Biff12Records"/>): the
/// formulas' shared, array and data-table records, and <c>BrtCellMeta</c> and <c>BrtValueMeta</c> (decision 28).
/// </para>
/// <para>
/// <b>Cells.</b> Each cell record starts with its column (4 bytes) and its style (24 bits of the next 4). A short cell
/// record (decision 32 as built, from the step's probe of Excel 365 and LibreOffice: types 12 to 18, the full record's
/// type + 11) is the full record's body without the column, which is the previous cell record's in the row + 1,
/// whatever that record was (full, short, a formula's or a blank), after a gap too; a short error (14) is read only in
/// the 8 bytes Excel opens, its error the 5th and the 3 bytes after it ignored. What the two readers disagree on is
/// refused by name: a short error of another size (Excel refuses the file, LibreOffice reads 5 bytes), a short cell
/// that is its row's first (Excel places it after the row's first span, LibreOffice in column B), and
/// <c>BrtShortRString</c> (61, which Excel removes as damage and LibreOffice reads as a short rich string). A number
/// (<c>BrtCellRk</c>, <c>BrtCellReal</c>, a formula's <c>BrtFmlaNum</c>) is its shortest round-trip text (core's
/// <see cref="FloatFormatter"/>, decision 27; an integer RK's digits), with the kind its style gives
/// (<see cref="StyleTable.NumberKind"/>); a NaN or an infinity reads as <c>#NUM!</c> (decision 29). A boolean
/// (<c>BrtCellBool</c>, <c>BrtFmlaBool</c>) is <c>1</c> or <c>0</c>. An error (<c>BrtCellError</c>,
/// <c>BrtFmlaError</c>) is its text by its BErr byte, or valueless when error cells read as null. A string in the cell
/// (<c>BrtCellSt</c>, <c>BrtCellRString</c>'s text, <c>BrtFmlaString</c>) is transcoded from UTF-16, as stored: the
/// binary format has no escapes and no white space to trim. A shared string (<c>BrtCellIsst</c>) is the table's, the
/// bytes it has beyond its record charged toward the workbook's uncompressed size. Empty text, and <c>BrtCellBlank</c>,
/// are valueless. A formula's cell reads its saved value (<see cref="ExcelFormulas.CachedValue"/>); formulas as text
/// wait for the decompiler, step 15, and the source refuses them before a scanner is made (recommendation 36).
/// </para>
/// <para>
/// <b>Hidden rows and columns</b> (decision 34): a row of height 0 or with <c>fDyZero</c> is hidden, whatever its other
/// flags; a column with <c>fHidden</c> or of width 0; the columns no <c>BrtColInfo</c> covers when <c>BrtWsFmtInfo</c>'s
/// <c>dxGCol</c> is 0 (its <c>cchDefColWidth</c> of 0 hides nothing); the rows the file lacks when its <c>fDyZero</c> is
/// set. Excel's one oddity (a column with <c>fHidden</c>, <c>fUserSet</c> 0 and width 0, shown beside a default width not
/// 0) isn't emulated.
/// </para>
/// <para>
/// <b>Fills.</b> A fill ends after the row that fills the target, or at the end of the rows. When the row before ends the
/// fill, or the rows missing before a row fill it (<see cref="RowFate.Full"/>), the row's <c>BrtRowHdr</c> is read again
/// at the next fill: it is marked (<see cref="Biff12Records.Mark"/>) only while its fate is unknown, from when it is read
/// until <see cref="RowAssembler.StartRow"/> answers, so that the window never keeps what follows a row whose fate is known
/// (a mark keeps every byte after it, records skipped included).
/// </para>
/// <para>
/// <b>Errors.</b> A record that can't be read (cut short, past its type's bound, a field past its record), a cell or
/// row out of order or past the grid, a shared string past the table, a boolean or error byte Excel never writes, and
/// the short cell records refused throw <see cref="CsvFormatException"/> naming the cell (or the row, or the sheet),
/// the part and the byte offset, as <see cref="SheetScanner"/> names its cells: the row's only for a cell's record,
/// since a BIFF12 row has no end record. A limit throws <see cref="InvalidDataException"/>. After either, every fill
/// throws the same exception again. Under <c>CsvReader.ParallelEnumerate</c> it reads serially (decision 42).
/// </para>
/// </remarks>
internal sealed class XlsbSheetScanner : ISheetScanner
{
	/// <summary>The most characters a cell's string can have: Excel's limit.</summary>
	private const int MaxCharacters = 32767;

	/// <summary>The room for an integer RK's text: a sign and 9 digits, as 30 bits have.</summary>
	private const int MaxIntegerLength = 11;

	/// <summary>The bit of <c>BrtWsFmtInfo</c>'s flags that hides the rows the file lacks: <c>fDyZero</c>.</summary>
	private const int MissingRowsHiddenFlag = 0x0002;

	/// <summary>The bit of <c>BrtRowHdr</c>'s second flags byte that hides the row: <c>fDyZero</c>.</summary>
	private const int RowHiddenFlag = 0x10;

	/// <summary>The bit of <c>BrtColInfo</c>'s flags that hides its columns: <c>fHidden</c>.</summary>
	private const int ColumnHiddenFlag = 0x0001;

	/// <summary>A short cell record's type less its full record's: <c>BrtShortRk</c> (13) is <c>BrtCellRk</c> (2) without the column.</summary>
	private const int ShortOffset = Biff12Type.ShortBlank - Biff12Type.CellBlank;

	/// <summary>The only size of a short error's body that Excel opens: the style, the flags, the error and 3 bytes it ignores.</summary>
	private const int ShortErrorSize = 8;

	/// <summary>The records the scanner reads: the sheet's start and end, what hides rows and columns, the rows' start and end, rows and cells, short ones too.</summary>
	private static readonly Biff12Types Wanted = new(
		Biff12Type.BeginSheet, Biff12Type.EndSheet, Biff12Type.SheetFormat, Biff12Type.ColumnInfo, Biff12Type.BeginSheetData, Biff12Type.EndSheetData,
		Biff12Type.RowHeader, Biff12Type.CellBlank, Biff12Type.CellRk, Biff12Type.CellError, Biff12Type.CellBool, Biff12Type.CellReal, Biff12Type.CellString,
		Biff12Type.CellIsst, Biff12Type.FormulaString, Biff12Type.FormulaNumber, Biff12Type.FormulaBool, Biff12Type.FormulaError, Biff12Type.CellRichString,
		Biff12Type.ShortBlank, Biff12Type.ShortRk, Biff12Type.ShortError, Biff12Type.ShortBool, Biff12Type.ShortReal, Biff12Type.ShortString, Biff12Type.ShortIsst,
		Biff12Type.ShortRichString);

	private readonly Biff12Records records;
	private readonly RowAssembler rows;
	private readonly SharedStrings strings;
	private readonly StyleTable styles;
	private readonly bool nullErrors;
	// Whether BrtColInfo is read: when hidden columns are skipped, as SheetScanner reads cols only then.
	private readonly bool readsColumns;
	// Whether BrtWsFmtInfo is read: when hidden rows or columns are skipped.
	private readonly bool readsFormat;
	// The exception a fill threw, thrown again by every later fill.
	private Exception? fault;
	// Where the scan is in the part's records.
	private Place place;
	// Whether the part's first record, BrtBeginSheet, has been read.
	private bool begun;
	// The column of the cell being decoded, for errors; -1 outside one.
	private int cellColumn = -1;
	// The column of the last cell record of the row being read, which a short cell record follows; -1 before its first.
	private int lastColumn = -1;

	/// <summary>Creates the scanner of an <c>.xlsb</c> worksheet part.</summary>
	/// <param name="records">The part's records, from its start; the scanner owns them, and their stream.</param>
	/// <param name="sheetName">The sheet's name, for errors and locations.</param>
	/// <param name="strings">The workbook's shared strings.</param>
	/// <param name="styles">The workbook's styles.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="budget">
	/// The stream that counts what the records don't hold toward the workbook's uncompressed size: the part's own
	/// (<see cref="Biff12Records.Budget"/>), or <see langword="null"/> to count nothing.
	/// </param>
	/// <param name="errorCells">How cells holding errors read.</param>
	/// <param name="layout">The area read, or <see langword="null"/> for the whole sheet.</param>
	/// <param name="skipHiddenRows">Whether hidden rows are no records.</param>
	/// <param name="skipHiddenColumns">Whether hidden columns are no fields.</param>
	/// <param name="mergedCells">The sheet's merged ranges, to fill their cells with; <see langword="null"/> to fill none.</param>
	/// <param name="formatter">The formatter of the cells' styles under <see cref="ExcelText.Formatted"/>; <see langword="null"/> under <see cref="ExcelText.Raw"/>.</param>
	/// <exception cref="ArgumentNullException"><paramref name="records"/>, <paramref name="sheetName"/>, <paramref name="strings"/> or <paramref name="styles"/> is <see langword="null"/>.</exception>
	public XlsbSheetScanner(
		Biff12Records records, string sheetName, SharedStrings strings, StyleTable styles, bool skipEmptyRows, LimitedReadStream? budget,
		ExcelErrorCells errorCells = ExcelErrorCells.Text, SheetLayout? layout = null, bool skipHiddenRows = false, bool skipHiddenColumns = false, MergedCells? mergedCells = null,
		CellFormatter? formatter = null)
	{
		ArgumentNullException.ThrowIfNull(records);
		ArgumentNullException.ThrowIfNull(sheetName);
		ArgumentNullException.ThrowIfNull(strings);
		ArgumentNullException.ThrowIfNull(styles);
		this.records = records;
		this.strings = strings;
		this.styles = styles;
		rows = new RowAssembler(
			SheetGrid.Xlsx, sheetName, records.PartName, skipEmptyRows, budget, layout, skipHiddenRows, skipHiddenColumns, mergedCells, formatter);
		nullErrors = errorCells == ExcelErrorCells.Null;
		readsColumns = skipHiddenColumns;
		readsFormat = skipHiddenRows || skipHiddenColumns;
	}

	/// <summary>Where the scan is in the part's records.</summary>
	private enum Place : byte
	{
		/// <summary>Before the rows: the sheet's defaults and its column records.</summary>
		Before,

		/// <summary>Between rows.</summary>
		Rows,

		/// <summary>In a row that is read: its cells.</summary>
		InRow,

		/// <summary>In a row that is skipped: its cells passed over.</summary>
		Skipping,

		/// <summary>After the rows: ending them (<see cref="RowAssembler.End"/>).</summary>
		Ending,

		/// <summary>Done: nothing more is read.</summary>
		Done,
	}

	/// <summary>What a fill's scan stopped for.</summary>
	private enum Step : byte
	{
		/// <summary>The window holds no whole record: the part must be read further.</summary>
		More,

		/// <summary>The target is full.</summary>
		Full,

		/// <summary>The rows have ended.</summary>
		Done,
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

	/// <summary>Disposes the part's records and stream.</summary>
	public void Dispose() => records.Dispose();

	/// <summary>Asynchronously disposes the part's records and stream.</summary>
	/// <returns>A task that completes when the stream is disposed.</returns>
	public ValueTask DisposeAsync() => records.DisposeAsync();

	/// <summary>The text of an error cell's BErr byte ([MS-XLSB] 2.5.97.2, and <c>#GETTING_DATA</c>, decision 28), or nothing for a byte that is no error's.</summary>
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

	/// <summary>A cell record's name, for errors.</summary>
	/// <param name="type">The record's type.</param>
	/// <returns>The name, such as "a BrtCellRk".</returns>
	private static string CellRecord(int type) => type switch
	{
		Biff12Type.CellBlank => "a BrtCellBlank",
		Biff12Type.CellRk => "a BrtCellRk",
		Biff12Type.CellError => "a BrtCellError",
		Biff12Type.CellBool => "a BrtCellBool",
		Biff12Type.CellReal => "a BrtCellReal",
		Biff12Type.CellString => "a BrtCellSt",
		Biff12Type.CellIsst => "a BrtCellIsst",
		Biff12Type.FormulaString => "a BrtFmlaString",
		Biff12Type.FormulaNumber => "a BrtFmlaNum",
		Biff12Type.FormulaBool => "a BrtFmlaBool",
		Biff12Type.FormulaError => "a BrtFmlaError",
		Biff12Type.ShortBlank => "a BrtShortBlank",
		Biff12Type.ShortRk => "a BrtShortRk",
		Biff12Type.ShortError => "a BrtShortError",
		Biff12Type.ShortBool => "a BrtShortBool",
		Biff12Type.ShortReal => "a BrtShortReal",
		Biff12Type.ShortString => "a BrtShortSt",
		Biff12Type.ShortIsst => "a BrtShortIsst",
		Biff12Type.ShortRichString => "a BrtShortRString",
		_ => "a BrtCellRString",
	};

	/// <summary>Whether a record is a cell's.</summary>
	/// <param name="type">The record's type.</param>
	/// <returns>Whether it is one of the cell records read, short ones and <c>BrtShortRString</c> included.</returns>
	private static bool IsCell(int type) => type is >= Biff12Type.CellBlank and <= Biff12Type.ShortIsst or Biff12Type.ShortRichString or Biff12Type.CellRichString;

	/// <summary>Whether a cell record is a short one, without its column: 12 to 18, and <c>BrtShortRString</c>.</summary>
	/// <param name="type">The record's type.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsShort(int type) => type is >= Biff12Type.ShortBlank and <= Biff12Type.ShortIsst or Biff12Type.ShortRichString;

	/// <summary>Whether a double is a number: not a NaN or an infinity.</summary>
	/// <param name="value">The value.</param>
	/// <returns>Whether it is finite.</returns>
#if NET || NETSTANDARD2_1
	private static bool IsFinite(double value) => double.IsFinite(value);
#else
	private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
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
			// The records' damage; a limit's is not one, and the window doesn't refill in a scan. A BIFF12 row has no end
			// record, so only a cell's record is the row's: damage in the next row's header, or in any other record after a
			// row's cells, is the sheet's, as an .xlsx's is after </row>.
			var inRow = place is Place.InRow or Place.Skipping && IsCell(RecordError.TypeOf(e));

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

			if (!records.TryRead(Wanted, out var type, out var body))
			{
				if (!records.IsEnd)
				{
					return Step.More;
				}

				throw rows.Error(records.Position, begun ? "the part ends before its rows end" : "the part has no BrtBeginSheet, which starts a sheet part's records", -1, 0);
			}

			if (!begun)
			{
				if (type != Biff12Type.BeginSheet)
				{
					throw rows.Error(records.Offset, $"the part's first record is of type {type}, not BrtBeginSheet ({Biff12Type.BeginSheet})", -1, 0);
				}

				begun = true;

				continue;
			}

			if (IsCell(type))
			{
				if (place == Place.InRow)
				{
					ReadCell(target, type, body);
				}
				else if (place != Place.Skipping)
				{
					throw rows.Error(records.Offset, $"its cell record of type {type} is outside a row", -1, 0);
				}

				continue;
			}

			switch (type)
			{
				case Biff12Type.RowHeader:
				{
					// Marked while its fate is unknown: the row before may end the fill, or the rows missing before it fill the target.
					records.Mark();
					if (place == Place.InRow && !rows.EndRow(target))
					{
						records.Rewind();
						place = Place.Rows;

						return Step.Full;
					}

					place = Place.Rows;
					var (number, hidden) = ReadRow(body);
					var fate = rows.StartRow(target, number, hidden, records.Offset);
					if (fate == RowFate.Full)
					{
						records.Rewind();

						return Step.Full;
					}

					records.Unmark();
					lastColumn = -1;
					place = fate switch
					{
						RowFate.Below => Place.Ending,
						RowFate.Skip => Place.Skipping,
						_ => Place.InRow,
					};

					break;
				}

				case Biff12Type.EndSheetData:
				case Biff12Type.EndSheet:
				{
					// The rows end, after the row being read; the next fill ends them, if the row fills this one.
					var room = place != Place.InRow || rows.EndRow(target);
					place = Place.Ending;
					if (!room)
					{
						return Step.Full;
					}

					break;
				}

				case Biff12Type.BeginSheetData when place == Place.Before:
					place = Place.Rows;
					if (!rows.BeginRows(target))
					{
						return Step.Full;
					}

					break;
				case Biff12Type.SheetFormat when place == Place.Before && readsFormat:
					ReadFormat(body);

					break;
				case Biff12Type.ColumnInfo when place == Place.Before && readsColumns:
					ReadColumns(body);

					break;
			}
		}
	}

	/// <summary>Reads <c>BrtWsFmtInfo</c>: whether the columns no column record covers are hidden (<c>dxGCol</c> 0), and the rows the file lacks (<c>fDyZero</c>).</summary>
	/// <param name="body">The record's body.</param>
	/// <exception cref="InvalidDataException">A field is past the record.</exception>
	private void ReadFormat(ReadOnlySpan<byte> body)
	{
		var format = new Biff12Body(body, records, "a BrtWsFmtInfo");
		var width = format.ReadUInt32("default width (dxGCol)");
		format.ReadUInt16("default width in characters (cchDefColWidth)");
		format.ReadUInt16("default height (miyDefRwHeight)");
		var flags = format.ReadUInt16("flags");
		rows.SetUncoveredColumnsHidden(width == 0);
		rows.SetMissingRowsHidden((flags & MissingRowsHiddenFlag) != 0);
	}

	/// <summary>Reads <c>BrtColInfo</c>: its columns hide by <c>fHidden</c> or a width (<c>coldx</c>) of 0.</summary>
	/// <param name="body">The record's body.</param>
	/// <exception cref="InvalidDataException">A field is past the record.</exception>
	/// <exception cref="CsvFormatException">Its first column is outside the grid, or its last is before it.</exception>
	private void ReadColumns(ReadOnlySpan<byte> body)
	{
		var info = new Biff12Body(body, records, "a BrtColInfo");
		var first = info.ReadInt32("first column (colFirst)");
		var last = info.ReadInt32("last column (colLast)");
		var width = info.ReadUInt32("width (coldx)");
		info.ReadUInt32("format (ixfe)");
		var flags = info.ReadUInt16("flags");
		rows.SetColumnsHidden(first, last, (flags & ColumnHiddenFlag) != 0 || width == 0, records.Offset, "a BrtColInfo");
	}

	/// <summary>Reads <c>BrtRowHdr</c>: its row's number, and whether Excel hides it (a height, <c>miyRw</c>, of 0, or <c>fDyZero</c>).</summary>
	/// <param name="body">The record's body.</param>
	/// <returns>The row's number from 1 (its 0-based <c>rw</c>, signed, plus 1, so that a <c>rw</c> past the grid is a number past it), and whether it is hidden.</returns>
	/// <exception cref="InvalidDataException">A field is past the record.</exception>
	private (long Number, bool Hidden) ReadRow(ReadOnlySpan<byte> body)
	{
		var header = new Biff12Body(body, records, "a BrtRowHdr");
		var index = header.ReadInt32("row (rw)");
		header.ReadUInt32("format (ixfe)");
		var height = header.ReadUInt16("height (miyRw)");
		header.ReadByte("flags");
		var flags = header.ReadByte("flags");

		return ((long)index + 1, height == 0 || (flags & RowHiddenFlag) != 0);
	}

	/// <summary>
	/// Reads a cell record of the row being read: its column (a short record's, the last cell record's + 1) and style, its
	/// role, then its value, when it is a field or a merged range's top-left cell, by its full record's type.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="type">The record's type.</param>
	/// <param name="body">The record's body.</param>
	/// <exception cref="CsvFormatException">
	/// The cell is out of order or past the grid, its value isn't one Excel writes, or it is a short record that Excel and
	/// LibreOffice read otherwise.
	/// </exception>
	/// <exception cref="InvalidDataException">A field is past the record, or the cell's bytes take the workbook past its uncompressed size.</exception>
	private void ReadCell<TTarget>(TTarget target, int type, ReadOnlySpan<byte> body)
		where TTarget : struct, IRecordTarget
	{
		var cell = new Biff12Body(body, records, CellRecord(type));
		var column = IsShort(type) ? ShortColumn(type, body.Length) : cell.ReadInt32("column");
		var style = (int)(cell.ReadUInt32("style (iStyleRef)") & 0xFFFFFF);
		lastColumn = column;
		cellColumn = column;
		if (rows.StartCell(target, column, records.Offset) == CellRole.NotField)
		{
			// Outside the area, hidden, covered by a merged range, or in a row that is no record: not decoded.
			cellColumn = -1;

			return;
		}

		var length = records.RecordSize;
		switch (IsShort(type) ? type - ShortOffset : type)
		{
			case Biff12Type.CellBlank:
				break;
			case Biff12Type.CellRk:
				AddRk(target, cell.ReadUInt32("value (RkNumber)"), style, length);

				break;
			case Biff12Type.CellReal:
			case Biff12Type.FormulaNumber:
				AddNumber(target, cell.ReadDouble("value (Xnum)"), style, length);

				break;
			case Biff12Type.CellBool:
			case Biff12Type.FormulaBool:
				AddBool(target, cell.ReadByte("value"), style, length);

				break;
			case Biff12Type.CellError:
			case Biff12Type.FormulaError:
				AddError(target, cell.ReadByte("value (BErr)"), style, length);

				break;
			case Biff12Type.CellIsst:
				AddShared(target, cell.ReadInt32("value (isst)"), style, length);

				break;
			case Biff12Type.CellRichString:
				// RichStr: its flags (runs and phonetic data, which the record's end bounds), then its text.
				cell.ReadByte("flags");
				AddText(target, cell.ReadCharacters("value", MaxCharacters), style, length);

				break;
			default:
				// BrtCellSt, and BrtFmlaString's value before its formula.
				AddText(target, cell.ReadCharacters("value", MaxCharacters), style, length);

				break;
		}

		cellColumn = -1;
	}

	/// <summary>
	/// The column of a short cell record: the last cell record's in the row + 1, as Excel and LibreOffice both read it.
	/// Where they read it otherwise, the record is refused by name: <c>BrtShortRString</c>, a short cell first in its
	/// row, and a short error whose body isn't the 8 bytes Excel opens (one longer fails its bound before).
	/// </summary>
	/// <param name="type">The record's type.</param>
	/// <param name="size">The bytes of its body.</param>
	/// <returns>The column, from 0: past the grid after a cell in its last column, which the row's assembler refuses.</returns>
	/// <exception cref="CsvFormatException">The record is one of those refused.</exception>
	private int ShortColumn(int type, int size)
	{
		if (type == Biff12Type.ShortRichString)
		{
			throw rows.Error(
				records.Offset, $"its record of type {type} (BrtShortRString), which Excel removes as damage and LibreOffice reads as a rich string without its column, isn't read", -1, rows.Row);
		}

		if (lastColumn < 0)
		{
			throw rows.Error(
				records.Offset,
				$"its record of type {type} ({CellRecord(type).Substring(2)}), a cell without its column, is the row's first cell, which Excel places after the row's first span and LibreOffice in column B: it isn't read",
				-1,
				rows.Row);
		}

		if (type == Biff12Type.ShortError && size != ShortErrorSize)
		{
			throw rows.Error(records.Offset, $"its record of type {type} (BrtShortError) has {size} bytes, where Excel reads only {ShortErrorSize}", -1, rows.Row);
		}

		return lastColumn + 1;
	}

	/// <summary>
	/// Adds an RK number ([MS-XLSB] 2.5.122): bit 0 divides by 100, bit 1 makes the 30 bits above them an integer, else the
	/// high 30 bits of a double. An integer's text is its digits; any other number's goes through <see cref="AddNumber"/>.
	/// </summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="rk">The RK.</param>
	/// <param name="style">The cell's style.</param>
	/// <param name="length">The bytes of the cell's record.</param>
	/// <exception cref="InvalidDataException">The gaps before it take the workbook past its uncompressed size.</exception>
	private void AddRk<TTarget>(TTarget target, uint rk, int style, int length)
		where TTarget : struct, IRecordTarget
	{
		var integer = (rk & 2) != 0;
		var hundredths = (rk & 1) != 0;
		if (integer && !hundredths)
		{
			// The 30 bits, signed: an arithmetic shift of the whole.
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

	/// <summary>Adds a number as its shortest round-trip text, with the kind its style gives; a NaN or an infinity as <c>#NUM!</c> (decision 29).</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="value">The number.</param>
	/// <param name="style">The cell's style.</param>
	/// <param name="length">The bytes of the cell's record.</param>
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
	/// <param name="style">The cell's style.</param>
	/// <param name="length">The bytes of the cell's record.</param>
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

	/// <summary>Adds an error by its BErr byte, or nothing when error cells read as null.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="code">The BErr byte.</param>
	/// <param name="style">The cell's style.</param>
	/// <param name="length">The bytes of the cell's record.</param>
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
	/// <param name="style">The cell's style.</param>
	/// <param name="length">The bytes of the cell's record.</param>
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
	/// <param name="style">The cell's style.</param>
	/// <param name="length">The bytes of the cell's record.</param>
	/// <exception cref="CsvFormatException">The index is not one of the table's.</exception>
	/// <exception cref="InvalidDataException">The gaps before it, or the string's bytes beyond its record, take the workbook past its uncompressed size.</exception>
	private void AddShared<TTarget>(TTarget target, int index, int style, int length)
		where TTarget : struct, IRecordTarget
	{
		if (index < 0)
		{
			throw rows.Error(records.Offset, $"its value, \"{index.ToString(CultureInfo.InvariantCulture)}\", is not a shared string index", cellColumn, rows.Row);
		}

		if (!strings.TryGet(index, out var text))
		{
			throw rows.Error(records.Offset, strings.MissingDetail(index), cellColumn, rows.Row);
		}

		if (!text.IsEmpty)
		{
			rows.Add(target, text, SheetCellKind.Text, style, length);
		}
	}

	/// <summary>Adds a string stored in the cell, transcoded from UTF-16 into the field (three bytes a code unit at most); an empty one is valueless.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="utf16">The string's UTF-16 bytes.</param>
	/// <param name="style">The cell's style.</param>
	/// <param name="length">The bytes of the cell's record.</param>
	/// <exception cref="InvalidDataException">The gaps before it take the workbook past its uncompressed size.</exception>
	private void AddText<TTarget>(TTarget target, ReadOnlySpan<byte> utf16, int style, int length)
		where TTarget : struct, IRecordTarget
	{
		if (utf16.IsEmpty)
		{
			return;
		}

		var span = rows.FieldSpan(target, utf16.Length / 2 * 3);
		var written = Biff12Text.Transcode(utf16, span);
		rows.Commit(target, written, SheetCellKind.Text, style, length);
	}
}
