using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The cell styles of an <c>.xlsb</c>, from its styles part (<c>xl/styles.bin</c>), as <see cref="StyleTable"/> reads an
/// <c>.xlsx</c>'s: the number format of each cell format (<c>BrtXF</c> between <c>BrtBeginCellXFs</c> and
/// <c>BrtEndCellXFs</c>, which a cell's style indexes) and the custom number formats (<c>BrtFmt</c>), into
/// <see cref="StyleTable.Create"/>.
/// </summary>
/// <remarks>
/// A <c>BrtFmt</c> overrides the built-in format of its id, as Excel writes them for the built-in currency formats (ids 5-8
/// and 41-44) when cells use them (Phase 10's "Checked on 2026-11-20", item 4); of two with one id the first counts, as in
/// an <c>.xlsx</c>. Its code is read as stored: the binary format has no <c>_xHHHH_</c> escapes. The cell style formats
/// (<c>BrtXF</c> between <c>BrtBeginCellStyleXFs</c> and its end) are not the cells'. The first of the records the reader reads
/// must be <c>BrtBeginStyleSheet</c> (records of other types before it are skipped, as everywhere); a field that doesn't fit
/// its record throws <see cref="InvalidDataException"/>.
/// </remarks>
internal static class XlsbStyles
{
	/// <summary>The records the styles part's reader reads.</summary>
	private static readonly Biff12Types Wanted = new(
		Biff12Type.BeginStyleSheet, Biff12Type.NumberFormat, Biff12Type.BeginCellFormats, Biff12Type.EndCellFormats, Biff12Type.CellFormat);

	/// <summary>Reads a workbook's styles part.</summary>
	/// <param name="archive">The package.</param>
	/// <param name="partName">The styles part; <see langword="null"/>, or a part that is missing, gives <see cref="StyleTable.Empty"/>.</param>
	/// <param name="limits">The limits of the call.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <param name="windowSize">The size the records' window starts at; smaller than <see cref="Biff12Records.DefaultSize"/> only for tests.</param>
	/// <returns>A task whose result is the styles.</returns>
	/// <exception cref="InvalidDataException">The part can't be read, passes a limit, or is damaged.</exception>
	public static async ValueTask<StyleTable> LoadAsync(
		PackageArchive archive, string? partName, PartLimits limits, bool async, CancellationToken cancellationToken, int windowSize = Biff12Records.DefaultSize)
	{
		// Styles only tell dates from numbers: a workbook that points at a missing styles part still reads, as an .xlsx does.
		if (partName is null || !archive.Contains(partName))
		{
			return StyleTable.Empty;
		}

		var reader = new Reader();
		await Biff12Records.ReadPartAsync(archive, partName, limits, reader.Read, async, cancellationToken, windowSize).ConfigureAwait(false);
		if (!reader.Begun)
		{
			throw RecordError.Create(partName, 0, $"the part has no BrtBeginStyleSheet ({Biff12Type.BeginStyleSheet}), which starts a styles part's records");
		}

		return StyleTable.Create([.. reader.Ids], reader.Codes);
	}

	/// <summary>Reads the styles part's records, as the window holds them, into the cell formats' ids and the codes.</summary>
	private sealed class Reader
	{
		// Whether the reader is between BrtBeginCellXFs and BrtEndCellXFs.
		private bool inCells;

		/// <summary>Whether the first record, <c>BrtBeginStyleSheet</c>, has been read.</summary>
		public bool Begun { get; private set; }

		/// <summary>The number format of each cell format, in order.</summary>
		public List<int> Ids { get; } = [];

		/// <summary>The custom number formats, by id: the first of each id.</summary>
		public Dictionary<int, string> Codes { get; } = [];

		/// <summary>Reads the records the window holds.</summary>
		/// <param name="records">The part's records.</param>
		/// <returns><see langword="false"/>: the part is read to its end.</returns>
		/// <exception cref="InvalidDataException">The first record is not <c>BrtBeginStyleSheet</c>, or a field doesn't fit its record.</exception>
		public bool Read(Biff12Records records)
		{
			while (records.TryRead(Wanted, out var type, out var body))
			{
				if (!Begun)
				{
					if (type != Biff12Type.BeginStyleSheet)
					{
						throw records.Error($"the part's first record is of type {type}, not BrtBeginStyleSheet ({Biff12Type.BeginStyleSheet})");
					}

					Begun = true;

					continue;
				}

				switch (type)
				{
					case Biff12Type.NumberFormat:
					{
						var format = new Biff12Body(body, records, "a BrtFmt");
						var id = format.ReadUInt16("id (ifmt)");
						var code = format.ReadString("code (stFmtCode)");
						Codes.TryAdd(id, code);

						break;
					}

					case Biff12Type.BeginCellFormats:
						inCells = true;

						break;
					case Biff12Type.EndCellFormats:
						inCells = false;

						break;
					case Biff12Type.CellFormat:
						if (inCells)
						{
							var format = new Biff12Body(body, records, "a BrtXF");
							format.ReadUInt16("parent (ixfeParent)");
							Ids.Add(format.ReadUInt16("number format (iFmt)"));
						}

						break;
				}
			}

			return false;
		}
	}
}
