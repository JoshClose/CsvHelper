using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The tables of an <c>.xlsb</c>'s worksheets: each worksheet's <c>table</c> relationships whose parts exist, as an
/// <c>.xlsx</c>'s are found (not from the sheet's list parts, which come after its rows), and each table part
/// (<c>xl/tables/table1.bin</c>) read into a <see cref="TablePart"/> by its factory, with the <c>.xlsx</c> table's checks,
/// and its id (<c>idList</c>), by which a formula's <c>PtgList</c> names it (Phase 10's step 15b, recommendation 34).
/// </summary>
/// <remarks>
/// <para>
/// A table part's first record read must be <c>BrtBeginList</c>: the table's block (<c>rfxList</c>, rows and columns from
/// 0), its id (<c>idList</c>), its header and totals rows (<c>crwHeader</c>, <c>crwTotals</c>), and its names (<c>stName</c>, then
/// <c>stDisplayName</c>, which formulas use and which the table is named by, else <c>stName</c>). Each <c>BrtBeginListCol</c>
/// after it is a column, named by its caption (<c>stCaption</c>, the <c>.xlsx</c> column's name), else its <c>stName</c>,
/// as stored: Excel writes the caption and leaves <c>stName</c> null, and the binary format has no escapes, so a line break
/// is the raw character an <c>.xlsx</c> escapes as <c>_x000a_</c>. Reading stops at <c>BrtEndList</c>.
/// </para>
/// <para>
/// <b>Order.</b> A worksheet's tables are listed by their ids, those of one id in the order of the sheet's relationships:
/// Excel lists <c>messy.xlsb</c>'s tables in the order of their ids (<c>Sales</c>, <c>NoHeader</c>, <c>Wrapped</c>,
/// <c>Away</c>, its answers for all three of its formats), where its relationships give another (step 11's risk 6)
/// [inferred: that Excel orders every sheet's tables by id, which one workbook of four tables shows].
/// </para>
/// <para>
/// A part without <c>BrtBeginList</c>, a part that ends before <c>BrtEndList</c> (at its length, as an unclosed
/// <c>&lt;table&gt;</c> is an XML error), a block past the grid, a column without a name, a record cut short, or what
/// <see cref="TablePart.Create"/> refuses (no name, counts that aren't rows, or more header and totals rows than the block's)
/// throw <see cref="InvalidDataException"/> naming the part and the record's byte, as the package's damage does.
/// </para>
/// </remarks>
internal static class XlsbTables
{
	/// <summary><c>BrtEndList</c>: a table part's records end.</summary>
	private const int EndList = 344;

	/// <summary>The records a table part's read reads.</summary>
	private static readonly Biff12Types Wanted = new(Biff12Type.BeginList, Biff12Type.BeginListColumn, EndList);

	/// <summary>
	/// Reads each worksheet's tables: the parts of its <c>table</c> relationships that exist, listed by their ids, then in the
	/// order of its relationships. A copy of <see cref="WorkbookPart"/>'s walk, so that the <c>.xlsx</c> open is untouched.
	/// </summary>
	/// <param name="archive">The package.</param>
	/// <param name="sheets">The workbook's sheets, whose worksheets get their tables.</param>
	/// <param name="limits">The limits of the call.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <param name="windowSize">The size the records' windows start at; smaller than <see cref="Biff12Records.DefaultSize"/> only for tests.</param>
	/// <returns>A task whose result is every table read, with its id, for the formula decompiler's <c>PtgList</c> (<see cref="FormulaContext"/>).</returns>
	/// <exception cref="InvalidDataException">A relationships part or a table part can't be read, passes a limit, or describes no table.</exception>
	public static async ValueTask<List<FormulaTable>> LoadAsync(
		PackageArchive archive, IReadOnlyList<WorkbookSheet> sheets, PartLimits limits, bool async, CancellationToken cancellationToken, int windowSize = Biff12Records.DefaultSize)
	{
		var all = new List<FormulaTable>();
		foreach (var sheet in sheets)
		{
			if (sheet.Kind != ExcelSheetKind.Worksheet || sheet.PartName is null)
			{
				continue;
			}

			var relationships = await Relationships.LoadAsync(archive, sheet.PartName, limits, async, cancellationToken).ConfigureAwait(false);
			if (relationships is null)
			{
				continue;
			}

			List<(TablePart Table, uint Id)>? tables = null;
			foreach (var relationship in relationships.All)
			{
				if (relationship.TypeName == "table" && relationship.Target is not null && archive.Contains(relationship.Target))
				{
					(tables ??= []).Add(await LoadTableAsync(archive, relationship.Target, limits, async, cancellationToken, windowSize).ConfigureAwait(false));
				}
			}

			if (tables is not null)
			{
				// By id, a stable sort: those of one id keep the relationships' order.
				var ordered = tables.OrderBy(t => t.Id).ToList();
				sheet.Tables = [.. ordered.Select(t => t.Table)];
				all.AddRange(ordered.Select(t => new FormulaTable(t.Id, t.Table.Name, t.Table.Columns)));
			}
		}

		return all;
	}

	/// <summary>Reads a table part.</summary>
	/// <param name="archive">The package.</param>
	/// <param name="partName">The table's part, normalized; it must exist.</param>
	/// <param name="limits">The limits of the call.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <param name="windowSize">The size the records' window starts at; smaller than <see cref="Biff12Records.DefaultSize"/> only for tests.</param>
	/// <returns>A task whose result is the table, and its id (<c>idList</c>).</returns>
	/// <exception cref="InvalidDataException">The part can't be read, passes a limit, ends before <c>BrtEndList</c>, or describes no table.</exception>
	public static async ValueTask<(TablePart Table, uint Id)> LoadTableAsync(
		PackageArchive archive, string partName, PartLimits limits, bool async, CancellationToken cancellationToken, int windowSize = Biff12Records.DefaultSize)
	{
		var table = new TableReader(partName);
		var ended = await Biff12Records.ReadPartAsync(archive, partName, limits, table.Read, async, cancellationToken, windowSize).ConfigureAwait(false);

		return (table.Create(ended), table.Id);
	}

	/// <summary>A table part's records as they are read: the table's, then its columns'.</summary>
	/// <param name="partName">The part's name, for errors.</param>
	private sealed class TableReader(string partName)
	{
		private readonly List<string> columns = [];
		// Whether BrtBeginList has been read, and its offset, for the table's checks.
		private bool begun;
		private long listOffset;
		// The part's length, once its end is read: where a part that ends before BrtEndList is damaged.
		private long length;
		private string? name;
		private string? displayName;
		private ExcelRange? range;
		private int headerRowCount;
		private int totalsRowCount;

		/// <summary>The table's id (<c>idList</c>), once <c>BrtBeginList</c> is read.</summary>
		public uint Id { get; private set; }

		/// <summary>Reads the records the window holds, until <c>BrtEndList</c>.</summary>
		/// <param name="records">The part's records.</param>
		/// <returns>Whether <c>BrtEndList</c> was read; otherwise the window needs a refill, or the part has ended.</returns>
		/// <exception cref="InvalidDataException">A record can't be read, the first isn't <c>BrtBeginList</c>, the block is past the grid, or a column has no name.</exception>
		public bool Read(Biff12Records records)
		{
			while (records.TryRead(Wanted, out var type, out var body))
			{
				if (!begun)
				{
					if (type != Biff12Type.BeginList)
					{
						throw records.Error($"the part's first record is of type {type}, not BrtBeginList ({Biff12Type.BeginList})");
					}

					begun = true;
					listOffset = records.Offset;
					ReadList(new Biff12Body(body, records, "a BrtBeginList"), records);

					continue;
				}

				if (type == EndList)
				{
					return true;
				}

				if (type == Biff12Type.BeginListColumn)
				{
					ReadColumn(new Biff12Body(body, records, "a BrtBeginListCol"), records);
				}
			}

			if (records.IsEnd)
			{
				length = records.Position;
			}

			return false;
		}

		/// <summary>Makes the table from what was read, with <see cref="TablePart"/>'s checks, their errors at <c>BrtBeginList</c>.</summary>
		/// <param name="ended">Whether <c>BrtEndList</c> was read; otherwise the part ended first, and the columns read so far aren't the table's.</param>
		/// <returns>The table.</returns>
		/// <exception cref="InvalidDataException">The part has no <c>BrtBeginList</c>, ends before <c>BrtEndList</c>, or the table fails a check.</exception>
		public TablePart Create(bool ended)
		{
			if (!begun)
			{
				throw RecordError.Create(partName, 0, $"the part has no BrtBeginList ({Biff12Type.BeginList}), which starts a table part's records");
			}

			if (!ended)
			{
				throw RecordError.Create(partName, length, $"the part ends before BrtEndList ({EndList}), which ends a table part's records");
			}

			return TablePart.Create(partName, displayName, name, range, headerRowCount, totalsRowCount, columns, detail => RecordError.Create(partName, listOffset, detail));
		}

		/// <summary>Reads <c>BrtBeginList</c>: the block, the header and totals rows, and the names.</summary>
		/// <param name="list">The record's body.</param>
		/// <param name="records">The part's records, for errors.</param>
		/// <exception cref="InvalidDataException">A field is past the record, or the block is past the grid.</exception>
		private void ReadList(Biff12Body list, Biff12Records records)
		{
			var firstRow = list.ReadUInt32("first row (rwFirst)");
			var lastRow = list.ReadUInt32("last row (rwLast)");
			var firstColumn = list.ReadUInt32("first column (colFirst)");
			var lastColumn = list.ReadUInt32("last column (colLast)");
			if (!XlsbArea.TryCreate(firstRow, lastRow, firstColumn, lastColumn, out var block))
			{
				throw records.Error($"a BrtBeginList's block (rfxList), {XlsbArea.Describe(firstRow, lastRow, firstColumn, lastColumn)}, is past the grid");
			}

			range = block;
			list.ReadUInt32("type (lt)");
			Id = list.ReadUInt32("id (idList)");
			headerRowCount = list.ReadInt32("header rows (crwHeader)");
			totalsRowCount = list.ReadInt32("totals rows (crwTotals)");

			// The flags, six formats' ids (nDxfHeader to nDxfAggBorder) and a connection's (dwConnID), then the names.
			list.ReadBytes(4 + (6 * 4) + 4, "flags and formats");
			name = list.ReadNullableString("name (stName)");
			displayName = list.ReadNullableString("display name (stDisplayName)");
		}

		/// <summary>Reads <c>BrtBeginListCol</c>: the column's name, its caption else its <c>stName</c>.</summary>
		/// <param name="column">The record's body.</param>
		/// <param name="records">The part's records, for errors.</param>
		/// <exception cref="InvalidDataException">A field is past the record, or the column has no name.</exception>
		private void ReadColumn(Biff12Body column, Biff12Records records)
		{
			// The field's id, its totals function, three formats' ids and a query field's, then the names.
			column.ReadBytes(6 * 4, "ids and formats");
			var stored = column.ReadNullableString("name (stName)");
			var caption = column.ReadNullableString("caption (stCaption)");
			columns.Add(caption ?? stored ?? throw records.Error("a table column (BrtBeginListCol) has no name: neither stCaption nor stName"));
		}
	}
}
