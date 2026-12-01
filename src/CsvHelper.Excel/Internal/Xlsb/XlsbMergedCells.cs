using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The merged ranges of an <c>.xlsb</c> worksheet (<c>BrtMergeCell</c>s between <c>BrtBeginMergeCells</c> and
/// <c>BrtEndMergeCells</c>), which come after its rows: found by a pre-pass that reads the part's record headers through,
/// skipping every other record as its bytes arrive and inflating nothing after <c>BrtEndMergeCells</c>, before a reader
/// reads the part again (Phase 10's "Internal design", the merged pre-pass). They are made into <see cref="MergedCells"/>
/// by its factory, whose cap, sort and overlap check are the <c>.xlsx</c> loader's.
/// </summary>
/// <remarks>
/// A range is an <c>RfX</c>: its first and last rows and columns from 0, 4 bytes each. One past the grid (rows 0 to
/// 1,048,575, columns 0 to 16,383) is the sheet's <see cref="CsvFormatException"/>, as an <c>.xlsx</c>'s range past the grid
/// is; one whose corners are reversed is read as the block between them, as an <c>.xlsx</c>'s reference is. A part that ends
/// inside the list, or a record that can't be read, is the sheet's <see cref="CsvFormatException"/> too, naming the part and
/// the byte; a limit is <see cref="InvalidDataException"/>.
/// </remarks>
internal static class XlsbMergedCells
{
	/// <summary>The records the pre-pass reads.</summary>
	private static readonly Biff12Types Wanted = new(Biff12Type.BeginMergeCells, Biff12Type.MergeCell, Biff12Type.EndMergeCells);

	/// <summary>Finds the merged ranges of an <c>.xlsb</c> worksheet, reading its part's records through.</summary>
	/// <param name="archive">The package.</param>
	/// <param name="partName">The worksheet's part, normalized.</param>
	/// <param name="sheetName">The sheet's name, for errors.</param>
	/// <param name="limits">The limits of the call.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <param name="windowSize">The size the records' window starts at; smaller than <see cref="Biff12Records.DefaultSize"/> only for tests.</param>
	/// <returns>A task whose result is the ranges, or <see langword="null"/> when the sheet has none.</returns>
	/// <exception cref="CsvFormatException">A record can't be read, or the merged cells are not as Excel writes them.</exception>
	/// <exception cref="InvalidDataException">The part is missing, passes a limit, or can't be inflated; or the ranges take more than <see cref="PartLimits.MaxPartSize"/>.</exception>
	public static async ValueTask<MergedCells?> LoadAsync(
		PackageArchive archive, string partName, string sheetName, PartLimits limits, bool async, CancellationToken cancellationToken, int windowSize = Biff12Records.DefaultSize)
	{
		var stream = await archive.OpenPartAsync(partName, false, limits, async, cancellationToken).ConfigureAwait(false);
		var records = new Biff12Records(stream, partName, limits.MaxPartSize, windowSize);
		try
		{
			return await ReadAsync(records, sheetName, limits.MaxPartSize, async, cancellationToken).ConfigureAwait(false);
		}
		finally
		{
			if (async)
			{
				await records.DisposeAsync().ConfigureAwait(false);
			}
			else
			{
				records.Dispose();
			}
		}
	}

	/// <summary>Reads the merged ranges of an <c>.xlsb</c> worksheet part, from its start; the caller disposes the records.</summary>
	/// <param name="records">The part's records, at its start.</param>
	/// <param name="sheetName">The sheet's name, for errors.</param>
	/// <param name="maxSize">The most bytes the ranges can take: <c>ExcelReaderOptions.MaxPartSize</c>.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the ranges, or <see langword="null"/> when the sheet has none.</returns>
	/// <exception cref="CsvFormatException">A record can't be read, or the merged cells are not as Excel writes them.</exception>
	/// <exception cref="InvalidDataException">The part passes a limit, or the ranges take more than <paramref name="maxSize"/>.</exception>
	public static async ValueTask<MergedCells?> ReadAsync(Biff12Records records, string sheetName, long maxSize, bool async, CancellationToken cancellationToken)
	{
		var list = new MergedList(new SheetLocation(sheetName), records.PartName, maxSize);
		try
		{
			while (!list.Read(records))
			{
				if (records.IsEnd)
				{
					return list.End(records);
				}

				await records.RefillAsync(async, cancellationToken).ConfigureAwait(false);
			}

			return list.Result;
		}
		catch (InvalidDataException e) when (RecordError.TryGet(e, out var offset, out var detail))
		{
			throw Error(list.Location, records.PartName, offset, detail, e);
		}
	}

	/// <summary>Creates the exception for merged cells that can't be read, for the sheet, as <see cref="MergedCells"/> words it.</summary>
	/// <param name="location">The sheet's locations.</param>
	/// <param name="partName">The part's name.</param>
	/// <param name="offset">The offset in the part of what can't be read.</param>
	/// <param name="detail">What is wrong, as a clause.</param>
	/// <param name="inner">The records' error, if it is one.</param>
	/// <returns>The exception, to throw.</returns>
	private static CsvFormatException Error(SheetLocation location, string partName, long offset, string detail, Exception? inner = null) =>
		new($"Sheet {location.QuotedName} can't be read at byte {offset} of {partName}: {detail}.", 0, 0, inner);

	/// <summary>A sheet's list of merged ranges as the pre-pass reads it.</summary>
	/// <param name="location">The sheet's locations, for errors.</param>
	/// <param name="partName">The part's name, for errors.</param>
	/// <param name="maxSize">The most bytes the ranges can take.</param>
	private sealed class MergedList(SheetLocation location, string partName, long maxSize)
	{
		// The ranges once BrtBeginMergeCells is read; null before.
		private List<ExcelRange>? ranges;
		// The offset of BrtBeginMergeCells, for the overlap's error.
		private long listOffset;

		/// <summary>The sheet's locations.</summary>
		public SheetLocation Location => location;

		/// <summary>The ranges, once the list has ended: <see langword="null"/> when it has none.</summary>
		public MergedCells? Result { get; private set; }

		/// <summary>Reads the records the window holds, until the list ends.</summary>
		/// <param name="records">The part's records.</param>
		/// <returns>Whether the list has ended; otherwise the window needs a refill, or the part has ended.</returns>
		/// <exception cref="CsvFormatException">A range is past the grid, or two overlap.</exception>
		/// <exception cref="InvalidDataException">A record can't be read, or the ranges take more than the limit.</exception>
		public bool Read(Biff12Records records)
		{
			while (records.TryRead(Wanted, out var type, out var body))
			{
				switch (type)
				{
					case Biff12Type.BeginMergeCells when ranges is null:
						ranges = [];
						listOffset = records.Offset;

						break;
					case Biff12Type.MergeCell when ranges is not null:
						MergedCells.CheckRoom(ranges.Count, maxSize, partName);
						ranges.Add(ReadRange(body, records));

						break;
					case Biff12Type.EndMergeCells when ranges is not null:
						// Nothing after the list is read.
						Result = ranges.Count == 0 ? null : MergedCells.Create([.. ranges], location, partName, listOffset, maxSize);

						return true;
				}
			}

			return false;
		}

		/// <summary>The ranges at the part's end: none, unless the list began and didn't end.</summary>
		/// <param name="records">The part's records, at its end.</param>
		/// <returns><see langword="null"/>: the sheet has no merged ranges.</returns>
		/// <exception cref="CsvFormatException">The part ends inside the list.</exception>
		public MergedCells? End(Biff12Records records)
		{
			if (ranges is not null)
			{
				throw Error(location, partName, records.Position, "the part ends inside its merged cells: BrtBeginMergeCells has no BrtEndMergeCells");
			}

			return null;
		}

		/// <summary>Reads a <c>BrtMergeCell</c>'s range: its <c>RfX</c>, rows and then columns, from 0.</summary>
		/// <param name="body">The record's body.</param>
		/// <param name="records">The part's records, for errors.</param>
		/// <returns>The range.</returns>
		/// <exception cref="CsvFormatException">The range is past the grid.</exception>
		/// <exception cref="InvalidDataException">A field is past the record.</exception>
		private ExcelRange ReadRange(ReadOnlySpan<byte> body, Biff12Records records)
		{
			var cell = new Biff12Body(body, records, "a BrtMergeCell");
			var firstRow = cell.ReadUInt32("first row (rwFirst)");
			var lastRow = cell.ReadUInt32("last row (rwLast)");
			var firstColumn = cell.ReadUInt32("first column (colFirst)");
			var lastColumn = cell.ReadUInt32("last column (colLast)");
			if (!XlsbArea.TryCreate(firstRow, lastRow, firstColumn, lastColumn, out var range))
			{
				throw Error(location, partName, records.Offset, $"a BrtMergeCell's range, {XlsbArea.Describe(firstRow, lastRow, firstColumn, lastColumn)}, is past the grid");
			}

			return range;
		}
	}
}

/// <summary>
/// A block of cells as BIFF12 stores it (<c>RfX</c>, and a table's <c>rfxList</c> and the dimension's): first and last rows
/// and columns from 0, each 4 bytes, unsigned. Made into an <see cref="ExcelRange"/> when it is within the grid, its
/// corners in either order, as an <c>.xlsx</c>'s reference is read.
/// </summary>
internal static class XlsbArea
{
	/// <summary>Makes the block of cells of an <c>RfX</c>, if it is within the grid.</summary>
	/// <param name="firstRow">The first row, from 0.</param>
	/// <param name="lastRow">The last row, from 0.</param>
	/// <param name="firstColumn">The first column, from 0.</param>
	/// <param name="lastColumn">The last column, from 0.</param>
	/// <param name="range">The block, its corners put in order.</param>
	/// <returns>Whether every row is below 1,048,576 and every column below 16,384.</returns>
	public static bool TryCreate(uint firstRow, uint lastRow, uint firstColumn, uint lastColumn, out ExcelRange range)
	{
		range = default;
		if (Math.Max(firstRow, lastRow) >= CellReference.MaxRow || Math.Max(firstColumn, lastColumn) >= CellReference.MaxColumns)
		{
			return false;
		}

		range = new ExcelRange(
			(int)Math.Min(firstRow, lastRow) + 1, (int)Math.Min(firstColumn, lastColumn) + 1, (int)Math.Max(firstRow, lastRow) + 1, (int)Math.Max(firstColumn, lastColumn) + 1);

		return true;
	}

	/// <summary>Describes an <c>RfX</c>'s numbers, for an error.</summary>
	/// <param name="firstRow">The first row, from 0.</param>
	/// <param name="lastRow">The last row, from 0.</param>
	/// <param name="firstColumn">The first column, from 0.</param>
	/// <param name="lastColumn">The last column, from 0.</param>
	/// <returns>The description, such as "rows 0 to 1048576 and columns 0 to 3 from 0 (the grid's are 0 to 1048575 and 0 to 16383)".</returns>
	public static string Describe(uint firstRow, uint lastRow, uint firstColumn, uint lastColumn) =>
		$"rows {firstRow} to {lastRow} and columns {firstColumn} to {lastColumn} from 0 (the grid's are 0 to {CellReference.MaxRow - 1} and 0 to {CellReference.MaxColumns - 1})";
}
