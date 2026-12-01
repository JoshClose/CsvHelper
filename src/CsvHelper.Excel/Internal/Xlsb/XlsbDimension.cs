using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// Reads an <c>.xlsb</c> worksheet's <c>BrtWsDim</c>, the used range its producer states (inclusive, rows and columns from
/// 0), from the start of its part, as <see cref="SheetDimension"/> reads an <c>.xlsx</c>'s <c>dimension</c>: up to it, or
/// up to <c>BrtBeginSheetData</c> when the sheet has none. Nothing after that is read, so a few records are inflated
/// whatever the sheet's size.
/// </summary>
internal static class XlsbDimension
{
	/// <summary>The records the read reads: the dimension, and the rows' start, which ends the search.</summary>
	private static readonly Biff12Types Wanted = new(Biff12Type.SheetDimension, Biff12Type.BeginSheetData);

	/// <summary>Reads a worksheet's stated used range.</summary>
	/// <param name="archive">The package.</param>
	/// <param name="partName">The worksheet's part, normalized.</param>
	/// <param name="limits">The limits of the call.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <param name="windowSize">The size the records' window starts at; smaller than <see cref="Biff12Records.DefaultSize"/> only for tests.</param>
	/// <returns>
	/// A task whose result is the range, or <see langword="null"/> when the part states none before its rows, or one past
	/// the grid.
	/// </returns>
	/// <exception cref="InvalidDataException">The part is missing, can't be inflated or read, or passes a limit.</exception>
	public static async ValueTask<ExcelRange?> ReadAsync(
		PackageArchive archive, string partName, PartLimits limits, bool async, CancellationToken cancellationToken, int windowSize = Biff12Records.DefaultSize)
	{
		var stream = await archive.OpenPartAsync(partName, false, limits, async, cancellationToken).ConfigureAwait(false);
		var records = new Biff12Records(stream, partName, limits.MaxPartSize, windowSize);
		try
		{
			while (true)
			{
				if (Find(records, out var range))
				{
					return range;
				}

				if (records.IsEnd)
				{
					return null;
				}

				await records.RefillAsync(async, cancellationToken).ConfigureAwait(false);
			}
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

	/// <summary>Reads the records the window holds, until the dimension or the rows' start.</summary>
	/// <param name="records">The part's records.</param>
	/// <param name="range">The dimension's range, or <see langword="null"/> for none, or one past the grid.</param>
	/// <returns>Whether the search has ended; otherwise the window needs a refill, or the part has ended.</returns>
	/// <exception cref="InvalidDataException">A record can't be read.</exception>
	private static bool Find(Biff12Records records, out ExcelRange? range)
	{
		range = null;
		if (!records.TryRead(Wanted, out var type, out var body))
		{
			return false;
		}

		if (type == Biff12Type.SheetDimension)
		{
			var dimension = new Biff12Body(body, records, "a BrtWsDim");
			var firstRow = dimension.ReadUInt32("first row (rwFirst)");
			var lastRow = dimension.ReadUInt32("last row (rwLast)");
			var firstColumn = dimension.ReadUInt32("first column (colFirst)");
			var lastColumn = dimension.ReadUInt32("last column (colLast)");
			range = XlsbArea.TryCreate(firstRow, lastRow, firstColumn, lastColumn, out var block) ? block : null;
		}

		return true;
	}
}
