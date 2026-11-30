using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace CsvHelper.Excel.Tests.Sheet.Assembler;

/// <summary>
/// A test-only sheet format of binary records, as the binary formats have them, read through <see cref="RowAssembler"/>
/// (Phase 10's step 9): each record a type byte, its body's length in 4 bytes, little-endian, and its body. A sheet is a
/// <see cref="Format"/> record, its <see cref="Column"/> records, <see cref="BeginRows"/>, each row's <see cref="Row"/>
/// record and its <see cref="Cell"/> records (a row ends at the next row or at <see cref="EndRows"/>, as in BIFF12 and
/// BIFF8), <see cref="EndRows"/>, and its <see cref="Merged"/> ranges after the rows, which only the merged cells' read
/// reaches. <see cref="BeginRows"/> may be left out, as BIFF8 has no such record. Records of other types are passed over.
/// </summary>
internal static class FakeFormat
{
	/// <summary>The part name of a sheet in the fake format, beside its <c>.xlsx</c> twin: <see cref="Sheets.PartName"/> as <c>.fake</c>.</summary>
	public const string PartName = "xl/worksheets/sheet1.fake";

	/// <summary>The bytes of a record's header: its type, and its body's length.</summary>
	public const int HeaderSize = 5;

	/// <summary>The sheet's defaults: a flags byte (<see cref="MissingRowsHidden"/>, <see cref="UncoveredColumnsHidden"/>, <see cref="CharWidthZero"/>).</summary>
	public const byte Format = 1;

	/// <summary>A column record: the first and last columns (4 bytes each), a hidden flag byte, and the width in hundredths (4 bytes).</summary>
	public const byte Column = 2;

	/// <summary>The rows' start.</summary>
	public const byte BeginRows = 3;

	/// <summary>A row: its number (4 bytes), a hidden flag byte, and its height in hundredths of a point (4 bytes; -1 for the default).</summary>
	public const byte Row = 4;

	/// <summary>
	/// A cell: its column (4 bytes), its style (4 bytes), its <see cref="SpecKind"/> (a byte), and its value: a shared
	/// string's index in 4 bytes, and padding to the length of the <c>.xlsx</c> cell up to its <c>&lt;/v&gt;</c>, so that the
	/// two formats charge a string the same bytes beyond its cell; else UTF-8 to the body's end.
	/// </summary>
	public const byte Cell = 5;

	/// <summary>The rows' end: nothing after it is read.</summary>
	public const byte EndRows = 6;

	/// <summary>The merged ranges: their count (4 bytes), then each range's first and last rows and first and last columns (4 bytes each).</summary>
	public const byte Merged = 7;

	/// <summary>The flag of the defaults that hides the rows the file lacks.</summary>
	public const int MissingRowsHidden = 1;

	/// <summary>The flag of the defaults that hides the columns no column record covers: a default width of 0.</summary>
	public const int UncoveredColumnsHidden = 2;

	/// <summary>The flag of the defaults of a default width in characters of 0, which hides nothing.</summary>
	public const int CharWidthZero = 4;

	/// <summary>Writes a record.</summary>
	/// <param name="output">Where it goes.</param>
	/// <param name="type">Its type.</param>
	/// <param name="body">Its body.</param>
	public static void Write(Stream output, byte type, byte[] body)
	{
		var header = new byte[HeaderSize];
		header[0] = type;
		BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(1), body.Length);
		output.Write(header, 0, header.Length);
		output.Write(body, 0, body.Length);
	}

	/// <summary>
	/// Finds a fake sheet's merged ranges, reading its records through to them, as a binary format's pre-pass does: made
	/// into <see cref="MergedCells"/> through <see cref="MergedCells.ReadAsync"/> over the ranges as a <c>mergeCells</c>
	/// element, until Phase 10's step 10 gives <see cref="MergedCells"/> a factory, so that their checks and order are the
	/// <c>.xlsx</c> loader's.
	/// </summary>
	/// <param name="stream">The sheet's bytes, from its start; the caller disposes it.</param>
	/// <param name="partName">The part's name, for errors.</param>
	/// <param name="sheetName">The sheet's name, for errors.</param>
	/// <param name="maxSize">The most bytes the ranges, and a record, may take.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the ranges, or <see langword="null"/> when the sheet has none.</returns>
	public static async ValueTask<MergedCells?> FindMergedCellsAsync(Stream stream, string partName, string sheetName, long maxSize, bool async, CancellationToken cancellationToken)
	{
		var records = new FakeRecords(stream, partName, maxSize);
		while (true)
		{
			if (!records.TryRead(out var type, out _, out var body))
			{
				if (records.Ended)
				{
					return null;
				}

				await records.RefillAsync(async, cancellationToken);

				continue;
			}

			if (type != Merged)
			{
				continue;
			}

			var count = BinaryPrimitives.ReadInt32LittleEndian(body.Span);
			var refs = new StringBuilder();
			for (var i = 0; i < count; i++)
			{
				var at = body.Span.Slice(4 + (16 * i));
				var range = new ExcelRange(
					BinaryPrimitives.ReadInt32LittleEndian(at), BinaryPrimitives.ReadInt32LittleEndian(at.Slice(8)) + 1,
					BinaryPrimitives.ReadInt32LittleEndian(at.Slice(4)), BinaryPrimitives.ReadInt32LittleEndian(at.Slice(12)) + 1);
				refs.Append($"<mergeCell ref=\"{range}\"/>");
			}

			var xml = Encoding.UTF8.GetBytes($"<worksheet xmlns=\"{TestPackage.MainNamespace}\"><mergeCells>{refs}</mergeCells></worksheet>");
			using var scanner = new XmlScanner(new XmlWindow(new MemoryStream(xml), partName, Math.Max(maxSize, xml.Length)));

			return await MergedCells.ReadAsync(scanner, sheetName, maxSize, async, cancellationToken);
		}
	}
}

/// <summary>
/// Reads a fake sheet's records from its stream, holding every byte read so that a fill can go back to a row's record:
/// a record is handed out once it is whole, and the stream is read only as far as the records read need.
/// </summary>
/// <param name="stream">The sheet's bytes.</param>
/// <param name="partName">The part's name, for errors.</param>
/// <param name="maxRecord">The most bytes a record's body may have: <see cref="ExcelReaderOptions.MaxPartSize"/>.</param>
internal sealed class FakeRecords(Stream stream, string partName, long maxRecord)
{
	/// <summary>The bytes the stream is asked for at a time.</summary>
	private const int ReadSize = 4096;

	private byte[] buffer = new byte[ReadSize];
	private int end;

	/// <summary>The offset of the next record: the bytes are held from the sheet's start.</summary>
	public int Position { get; set; }

	/// <summary>Whether the stream has ended.</summary>
	public bool Ended { get; private set; }

	/// <summary>The bytes read from the stream: the sheet's bytes up to there.</summary>
	public int Length => end;

	/// <summary>Reads the next record, if it is whole in the bytes read.</summary>
	/// <param name="type">The record's type.</param>
	/// <param name="offset">The record's offset in the sheet.</param>
	/// <param name="body">The record's body.</param>
	/// <returns>Whether a record was read; otherwise the stream must be read further, if it hasn't ended.</returns>
	/// <exception cref="InvalidDataException">The record's body is larger than the limit.</exception>
	public bool TryRead(out byte type, out int offset, out ReadOnlyMemory<byte> body)
	{
		type = 0;
		offset = Position;
		body = default;
		if (end - Position < FakeFormat.HeaderSize)
		{
			return false;
		}

		var length = BinaryPrimitives.ReadInt32LittleEndian(buffer.AsSpan(Position + 1));
		if (length < 0 || length > maxRecord)
		{
			throw new InvalidDataException($"The record at byte {Position} of {partName} has {length} bytes, more than ExcelReaderOptions.MaxPartSize ({maxRecord} bytes).");
		}

		if (end - Position - FakeFormat.HeaderSize < length)
		{
			return false;
		}

		type = buffer[Position];
		body = new ReadOnlyMemory<byte>(buffer, Position + FakeFormat.HeaderSize, length);
		Position += FakeFormat.HeaderSize + length;

		return true;
	}

	/// <summary>Reads more of the stream, synchronously or not.</summary>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task that completes when the bytes are read; <see cref="Ended"/> at the stream's end.</returns>
	public async ValueTask RefillAsync(bool async, CancellationToken cancellationToken)
	{
		if (buffer.Length - end < ReadSize)
		{
			Array.Resize(ref buffer, Math.Max(buffer.Length * 2, end + ReadSize));
		}

		var read = async ? await stream.ReadAsync(buffer, end, ReadSize, cancellationToken) : stream.Read(buffer, end, ReadSize);
		if (read == 0)
		{
			Ended = true;
		}

		end += read;
	}
}

/// <summary>
/// The scanner of a fake sheet (<see cref="FakeFormat"/>): the cell decoder of a test-only format over
/// <see cref="RowAssembler"/>, so that the assembler is read through the record source every format uses. A row's
/// fate and a cell's role come from the assembler; a row hides by its flag or a height of 0, and a column by its flag or a
/// width of 0, as Excel reads the binary formats (Phase 10's decision 34). A number's kind is its style's; a shared
/// string's index past the table is the error <see cref="SheetScanner"/> gives; error cells read as null are valueless. It
/// reads formulas as nothing (the format has none), keeps its fault and throws it again, and reads serially under
/// <c>ParallelEnumerate</c>.
/// </summary>
internal sealed class FakeSheetScanner : ISheetScanner
{
	private readonly Stream stream;
	private readonly FakeRecords records;
	private readonly RowAssembler rows;
	private readonly SharedStrings strings;
	private readonly StyleTable styles;
	private readonly bool nullErrors;
	private Exception? fault;
	private Place place;

	/// <summary>Creates the scanner of a fake sheet.</summary>
	/// <param name="stream">The sheet's bytes, from its start; the scanner owns it.</param>
	/// <param name="partName">The part's name, for errors.</param>
	/// <param name="sheetName">The sheet's name, for locations.</param>
	/// <param name="strings">The workbook's shared strings.</param>
	/// <param name="styles">The workbook's styles.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="budget">The stream that counts what the records don't hold, or <see langword="null"/>.</param>
	/// <param name="errorCells">How error cells read.</param>
	/// <param name="layout">The area read, or <see langword="null"/>.</param>
	/// <param name="skipHiddenRows">Whether hidden rows are no records.</param>
	/// <param name="skipHiddenColumns">Whether hidden columns are no fields.</param>
	/// <param name="mergedCells">The sheet's merged ranges, to fill their cells with, or <see langword="null"/>.</param>
	/// <param name="formatter">The formatter under <see cref="ExcelText.Formatted"/>, or <see langword="null"/>.</param>
	/// <param name="maxRecord">The most bytes a record's body may have.</param>
	/// <param name="grid">The grid, or <see langword="null"/> for <see cref="SheetGrid.Xlsx"/>'s.</param>
	public FakeSheetScanner(
		Stream stream, string partName, string sheetName, SharedStrings strings, StyleTable styles, bool skipEmptyRows, LimitedReadStream? budget, ExcelErrorCells errorCells,
		SheetLayout? layout, bool skipHiddenRows, bool skipHiddenColumns, MergedCells? mergedCells, CellFormatter? formatter, long maxRecord, SheetGrid? grid = null)
	{
		this.stream = stream;
		records = new FakeRecords(stream, partName, maxRecord);
		rows = new RowAssembler(grid ?? SheetGrid.Xlsx, sheetName, partName, skipEmptyRows, budget, layout, skipHiddenRows, skipHiddenColumns, mergedCells, formatter);
		this.strings = strings;
		this.styles = styles;
		nullErrors = errorCells == ExcelErrorCells.Null;
	}

	/// <summary>Where the scanner is in the sheet's records.</summary>
	private enum Place
	{
		/// <summary>Before the rows: the defaults and the column records.</summary>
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
	private enum Step
	{
		/// <summary>The bytes read hold no whole record: the stream must be read further.</summary>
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
		where TTarget : struct, IRecordTarget =>
		FillAsync(target, false, CancellationToken.None).GetAwaiter().GetResult();

	/// <inheritdoc/>
	public ValueTask<bool> FillAsync<TTarget>(TTarget target, CancellationToken cancellationToken)
		where TTarget : struct, IRecordTarget =>
		FillAsync(target, true, cancellationToken);

	/// <inheritdoc/>
	public void Dispose() => stream.Dispose();

	/// <inheritdoc/>
	public ValueTask DisposeAsync()
	{
		stream.Dispose();

		return default;
	}

	/// <summary>Writes the next records, reading the sheet synchronously or not; a fault is kept and thrown again.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is whether more records may follow.</returns>
	private async ValueTask<bool> FillAsync<TTarget>(TTarget target, bool async, CancellationToken cancellationToken)
		where TTarget : struct, IRecordTarget
	{
		if (fault is not null)
		{
			System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(fault).Throw();
		}

		try
		{
			while (true)
			{
				switch (Scan(target))
				{
					case Step.More:
						await records.RefillAsync(async, cancellationToken);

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

	/// <summary>Reads the records the bytes read hold, until a fill's end.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <returns>Why the scan stopped.</returns>
	private Step Scan<TTarget>(TTarget target)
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

			var start = records.Position;
			if (!records.TryRead(out var type, out var offset, out var memory))
			{
				if (!records.Ended)
				{
					return Step.More;
				}

				throw rows.Error(start, records.Length == start ? "it ends before its rows end" : "it ends inside a record", -1, 0);
			}

			var body = memory.Span;
			switch (type)
			{
				case FakeFormat.Format when place == Place.Before:
					rows.SetMissingRowsHidden((body[0] & FakeFormat.MissingRowsHidden) != 0);
					rows.SetUncoveredColumnsHidden((body[0] & FakeFormat.UncoveredColumnsHidden) != 0);

					break;
				case FakeFormat.Column when place == Place.Before:
					rows.SetColumnsHidden(
						BinaryPrimitives.ReadInt32LittleEndian(body), BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4)),
						body[8] != 0 || BinaryPrimitives.ReadInt32LittleEndian(body.Slice(9)) == 0, offset);

					break;
				case FakeFormat.BeginRows when place == Place.Before:
					place = Place.Rows;
					if (!rows.BeginRows(target))
					{
						return Step.Full;
					}

					break;
				case FakeFormat.Row:
					if (place == Place.InRow && !rows.EndRow(target))
					{
						// The row that fills the target ends the fill: the next starts at this one.
						records.Position = start;
						place = Place.Rows;

						return Step.Full;
					}

					place = Place.Rows;
					switch (rows.StartRow(target, BinaryPrimitives.ReadInt32LittleEndian(body), body[4] != 0 || BinaryPrimitives.ReadInt32LittleEndian(body.Slice(5)) == 0, offset))
					{
						case RowFate.Full:
							records.Position = start;

							return Step.Full;
						case RowFate.Below:
							place = Place.Ending;

							break;
						case RowFate.Skip:
							place = Place.Skipping;

							break;
						default:
							place = Place.InRow;

							break;
					}

					break;
				case FakeFormat.Cell when place == Place.InRow:
					ReadCell(target, offset, FakeFormat.HeaderSize + body.Length, body);

					break;
				case FakeFormat.Cell when place != Place.Skipping:
					throw rows.Error(offset, "a cell is outside a row", -1, 0);
				case FakeFormat.EndRows:
					if (place == Place.InRow && !rows.EndRow(target))
					{
						records.Position = start;
						place = Place.Rows;

						return Step.Full;
					}

					place = Place.Ending;

					break;
			}
		}
	}

	/// <summary>Reads a cell of a row that is read: its role, then its value, as <see cref="SheetScanner"/> reads the same cell's XML.</summary>
	/// <typeparam name="TTarget">The target's type.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="offset">The cell's record's offset.</param>
	/// <param name="length">The cell's record's bytes.</param>
	/// <param name="body">The cell's record's body.</param>
	/// <exception cref="CsvFormatException">The cell is out of order or past the grid, or its shared string isn't the table's.</exception>
	private void ReadCell<TTarget>(TTarget target, int offset, int length, ReadOnlySpan<byte> body)
		where TTarget : struct, IRecordTarget
	{
		var column = BinaryPrimitives.ReadInt32LittleEndian(body);
		var style = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(4));
		var kind = (SpecKind)body[8];
		var value = body.Slice(9);
		if (rows.StartCell(target, column, offset) == CellRole.NotField)
		{
			return;
		}

		switch (kind)
		{
			case SpecKind.Number:
				if (!value.IsEmpty)
				{
					value.CopyTo(rows.FieldSpan(target, value.Length));
					rows.Commit(target, value.Length, styles.NumberKind(style), style, length);
				}

				break;
			case SpecKind.Text:
			case SpecKind.Bool:
				if (!value.IsEmpty)
				{
					rows.Add(target, value, kind == SpecKind.Text ? SheetCellKind.Text : SheetCellKind.Bool, style, length);
				}

				break;
			case SpecKind.Error:
				if (!value.IsEmpty && !nullErrors)
				{
					rows.Add(target, value, SheetCellKind.Error, style, length);
				}

				break;
			case SpecKind.Shared:
			{
				var index = BinaryPrimitives.ReadInt32LittleEndian(value);
				if (index < 0)
				{
					throw rows.Error(offset, $"its value, \"{index.ToString(CultureInfo.InvariantCulture)}\", is not a shared string index", column, rows.Row);
				}

				if (!strings.TryGet(index, out var text))
				{
					var detail = strings.PartName is null ? $"it is shared string {index}, and the workbook has no shared strings"
						: strings.Count == 0 ? $"it is shared string {index}, and {strings.PartName} has no strings"
						: $"it is shared string {index}, past the last of {strings.PartName}, {strings.Count - 1}";

					throw rows.Error(offset, detail, column, rows.Row);
				}

				if (!text.IsEmpty)
				{
					rows.Add(target, text, SheetCellKind.Text, style, length);
				}

				break;
			}
		}
	}
}
