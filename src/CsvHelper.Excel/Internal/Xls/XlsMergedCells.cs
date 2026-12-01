using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The merged ranges of an <c>.xls</c> worksheet (<c>MergeCells</c> records, after its cells and window): found by a walk of
/// the sheet's records from its <c>BOF</c> to its <c>EOF</c>, decoding nothing else (Phase 10's decision 38), before a
/// reader reads the sheet again. They are made into <see cref="MergedCells"/> by its factory, whose cap, sort and overlap
/// check are the <c>.xlsx</c> loader's.
/// </summary>
/// <remarks>
/// A range is a <c>Ref8</c>: its first and last rows and columns from 0, 2 bytes each, so its rows are always the grid's; a
/// column past the grid's 256 is the sheet's <see cref="CsvFormatException"/>, as an <c>.xlsx</c>'s range past the grid is,
/// and corners reversed are read as the block between them. A record's count of ranges (<c>cmcs</c>) must fit its bytes;
/// Excel writes at most 1,026 a record, and POI 1,027, so no more is asked. Substreams nested in the sheet's are passed over,
/// counted by their records' types; nested deeper than 2 is the sheet's damage, as the scanner has it. A stream that ends
/// before the sheet's <c>EOF</c>, or a record that can't be read, is the
/// sheet's <see cref="CsvFormatException"/> too, naming the stream and the byte; a limit is <see cref="InvalidDataException"/>.
/// </remarks>
internal static class XlsMergedCells
{
	/// <summary>The bytes of a <c>Ref8</c>.</summary>
	private const int RangeSize = 8;

	/// <summary>The columns of the <c>.xls</c> grid (<see cref="SheetGrid.Xls"/>).</summary>
	private static readonly int GridColumns = SheetGrid.Xls.MaxColumns;

	/// <summary>Finds the merged ranges of an <c>.xls</c> worksheet, walking its records; the caller disposes the records.</summary>
	/// <param name="records">The <c>Workbook</c> stream's records, at the sheet's <c>BOF</c>.</param>
	/// <param name="sheetName">The sheet's name, for errors.</param>
	/// <param name="maxSize">The most bytes the ranges can take: <c>ExcelReaderOptions.MaxPartSize</c>.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the ranges, or <see langword="null"/> when the sheet has none.</returns>
	/// <exception cref="CsvFormatException">A record can't be read, or the merged cells are not as Excel writes them.</exception>
	/// <exception cref="InvalidDataException">The stream passes a limit, or the ranges take more than <paramref name="maxSize"/>.</exception>
	public static async ValueTask<MergedCells?> ReadAsync(Biff8Records records, string sheetName, long maxSize, bool async, CancellationToken cancellationToken)
	{
		var walk = new Walk(new SheetLocation(sheetName), records.Name, maxSize);
		try
		{
			if (!await records.ReadAsync(walk.Read, async, cancellationToken).ConfigureAwait(false))
			{
				throw Error(walk.Location, records.Name, records.Position, "the stream ends before the sheet's EOF");
			}

			return walk.Result;
		}
		catch (InvalidDataException e) when (RecordError.TryGet(e, out var offset, out var detail))
		{
			throw Error(walk.Location, records.Name, offset, detail, e);
		}
	}

	/// <summary>Creates the exception for merged cells that can't be read, for the sheet, as <see cref="MergedCells"/> words it.</summary>
	/// <param name="location">The sheet's locations.</param>
	/// <param name="streamName">What the records are read from.</param>
	/// <param name="offset">The offset of what can't be read.</param>
	/// <param name="detail">What is wrong, as a clause.</param>
	/// <param name="inner">The records' error, if it is one.</param>
	/// <returns>The exception, to throw.</returns>
	private static CsvFormatException Error(SheetLocation location, string streamName, long offset, string detail, Exception? inner = null) =>
		new($"Sheet {location.QuotedName} can't be read at byte {offset} of {streamName}: {detail}.", 0, 0, inner);

	/// <summary>A sheet's walk to its <c>EOF</c>, collecting its merged ranges.</summary>
	/// <param name="location">The sheet's locations, for errors.</param>
	/// <param name="streamName">What the records are read from, for errors.</param>
	/// <param name="maxSize">The most bytes the ranges can take.</param>
	private sealed class Walk(SheetLocation location, string streamName, long maxSize)
	{
		private readonly List<ExcelRange> ranges = [];
		// Whether the sheet's BOF has been read, how many substreams are open, and the first MergeCells' offset.
		private bool begun;
		private int depth;
		private long listOffset = -1;

		/// <summary>The sheet's locations.</summary>
		public SheetLocation Location => location;

		/// <summary>The ranges, once the walk has ended: <see langword="null"/> when the sheet has none.</summary>
		public MergedCells? Result { get; private set; }

		/// <summary>Reads the records the window holds, until the sheet's <c>EOF</c>.</summary>
		/// <param name="records">The stream's records.</param>
		/// <returns>Whether the sheet's <c>EOF</c> was read; otherwise the window needs a refill, or the stream has ended.</returns>
		/// <exception cref="CsvFormatException">A range is past the grid, or two overlap.</exception>
		/// <exception cref="InvalidDataException">A record can't be read, or the ranges take more than the limit.</exception>
		public bool Read(Biff8Records records)
		{
			while (records.TryRead(out var type, out var body))
			{
				if (!begun)
				{
					if (type != Biff8Type.BeginOfFile)
					{
						throw Error(location, streamName, records.Offset, $"the sheet's first record is of type 0x{type:X4}, not a BOF (0x{Biff8Type.BeginOfFile:X4})");
					}

					begun = true;
					depth = 1;

					continue;
				}

				switch (type)
				{
					case Biff8Type.BeginOfFile:
						// Nested deeper than 2 is the sheet's damage, as the scanner has it.
						if (++depth > 2)
						{
							throw Error(location, streamName, records.Offset, "its BOF opens a substream inside a substream inside the sheet's, deeper than substreams nest");
						}

						break;
					case Biff8Type.EndOfFile:
						depth--;
						if (depth == 0)
						{
							Result = ranges.Count == 0 ? null : MergedCells.Create([.. ranges], location, streamName, listOffset, maxSize);

							return true;
						}

						break;
					case Biff8Type.MergeCells when depth == 1:
						ReadRanges(new Biff8Body(body, records, "a MergeCells"), records);

						break;
				}
			}

			return false;
		}

		/// <summary>Reads a <c>MergeCells</c>' ranges: its count, then a <c>Ref8</c> each.</summary>
		/// <param name="body">The record's body.</param>
		/// <param name="records">The stream's records, for errors.</param>
		/// <exception cref="CsvFormatException">A range is past the grid.</exception>
		/// <exception cref="InvalidDataException">The count is past the record's bytes, or the ranges take more than the limit.</exception>
		private void ReadRanges(Biff8Body body, Biff8Records records)
		{
			if (listOffset < 0)
			{
				listOffset = records.Offset;
			}

			var count = body.ReadUInt16("count (cmcs)");
			var refs = body.ReadBytes((long)RangeSize * count, "ranges (rgref)");
			for (var i = 0; i < count; i++)
			{
				var range = refs.Slice(RangeSize * i);
				var firstRow = range[0] | (range[1] << 8);
				var lastRow = range[2] | (range[3] << 8);
				var firstColumn = range[4] | (range[5] << 8);
				var lastColumn = range[6] | (range[7] << 8);
				if (Math.Max(firstColumn, lastColumn) >= GridColumns)
				{
					throw Error(
						location, streamName, records.Offset,
						$"a MergeCells' range, rows {firstRow} to {lastRow} and columns {firstColumn} to {lastColumn} from 0, is past the grid (its columns are 0 to {GridColumns - 1})");
				}

				MergedCells.CheckRoom(ranges.Count, maxSize, streamName);
				ranges.Add(new ExcelRange(Math.Min(firstRow, lastRow) + 1, Math.Min(firstColumn, lastColumn) + 1, Math.Max(firstRow, lastRow) + 1, Math.Max(firstColumn, lastColumn) + 1));
			}
		}
	}
}

/// <summary>
/// The used range an <c>.xls</c> worksheet states (<c>Dimensions</c>, before its cells), for <see cref="ExcelSheet.Dimension"/>:
/// its first row and column and the row and column after its last, from 0, so its ends made inclusive.
/// </summary>
/// <remarks>
/// A sheet without cells states none (<c>rwMac</c> or <c>colMac</c> 0), and one past the <c>.xls</c> grid isn't a block of its
/// cells: both are <see langword="null"/>, as is a sheet whose <c>Dimensions</c> doesn't come before its rows, its window or
/// its <c>EOF</c>. A record that can't be read throws <see cref="InvalidDataException"/>, which the workbook takes as no range.
/// </remarks>
internal static class XlsDimension
{
	/// <summary>Reads the used range a worksheet states, from its <c>BOF</c>; the caller disposes the records.</summary>
	/// <param name="records">The <c>Workbook</c> stream's records, at the sheet's <c>BOF</c>.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the range, or <see langword="null"/>.</returns>
	/// <exception cref="InvalidDataException">A record can't be read, or the stream passes a limit.</exception>
	public static async ValueTask<ExcelRange?> ReadAsync(Biff8Records records, bool async, CancellationToken cancellationToken)
	{
		var reader = new Reader();
		await records.ReadAsync(reader.Read, async, cancellationToken).ConfigureAwait(false);

		return reader.Result;
	}

	/// <summary>Reads a sheet's records up to its <c>Dimensions</c>, or the first record after where it would be.</summary>
	private sealed class Reader
	{
		private int depth;

		/// <summary>The range, once read.</summary>
		public ExcelRange? Result { get; private set; }

		/// <summary>Reads the records the window holds.</summary>
		/// <param name="records">The stream's records.</param>
		/// <returns>Whether the reading is done; otherwise the window needs a refill, or the stream has ended.</returns>
		/// <exception cref="InvalidDataException">A field is past its record.</exception>
		public bool Read(Biff8Records records)
		{
			while (records.TryRead(out var type, out var body))
			{
				switch (type)
				{
					case Biff8Type.BeginOfFile:
						depth++;

						break;
					case Biff8Type.EndOfFile:
						if (--depth <= 0)
						{
							return true;
						}

						break;
					case Biff8Type.Dimensions when depth == 1:
						Result = Range(new Biff8Body(body, records, "a Dimensions"));

						return true;
					case Biff8Type.Row or Biff8Type.Window2 when depth == 1:
						return true;
				}
			}

			return false;
		}

		/// <summary>The block a <c>Dimensions</c> states: its rows and columns from 0, the second of each one past the last.</summary>
		/// <param name="body">The record's body.</param>
		/// <returns>The block, or <see langword="null"/> when it states none, or one past the grid.</returns>
		/// <exception cref="InvalidDataException">A field is past the record.</exception>
		private static ExcelRange? Range(Biff8Body body)
		{
			var firstRow = body.ReadUInt32("first row (rwMic)");
			var afterRow = body.ReadUInt32("row after the last (rwMac)");
			var firstColumn = body.ReadUInt16("first column (colMic)");
			var afterColumn = body.ReadUInt16("column after the last (colMac)");
			if (afterRow == 0 || afterColumn == 0 || firstRow >= afterRow || firstColumn >= afterColumn || afterRow > 65536 || afterColumn > 256)
			{
				return null;
			}

			return new ExcelRange((int)firstRow + 1, firstColumn + 1, (int)afterRow, afterColumn);
		}
	}
}
