using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// An Excel table's part (<c>xl/tables/table1.xml</c>), which a worksheet's <c>table</c> relationship names: the table's
/// name, its block of cells, its header and totals rows, and its columns' names.
/// </summary>
/// <remarks>
/// <para>
/// The name is <c>displayName</c>, which formulas use (<c>=ROWS(Sales)</c>), else <c>name</c>; Excel writes the two alike.
/// <c>ref</c> holds the header row, the data rows and the totals row. <c>headerRowCount</c> is 1 unless the header row is
/// hidden (0); <c>totalsRowCount</c> is 0 unless the table shows totals (1). The columns' names are decoded for their
/// <c>_xHHHH_</c> escapes, as Excel escapes a line break in one.
/// </para>
/// <para>
/// A table without a name or a <c>ref</c>, a <c>ref</c> that is not a block, a count that is not one, or header and totals
/// rows that are more than the <c>ref</c>'s rows throw <see cref="InvalidDataException"/>, as the package's other
/// attributes do.
/// </para>
/// </remarks>
internal sealed class TablePart
{
	/// <summary>Creates the table.</summary>
	/// <param name="partName">The table's part.</param>
	/// <param name="name">The table's name.</param>
	/// <param name="range">The table's cells.</param>
	/// <param name="headerRowCount">The number of header rows.</param>
	/// <param name="totalsRowCount">The number of totals rows.</param>
	/// <param name="columns">The columns' names.</param>
	private TablePart(string partName, string name, ExcelRange range, int headerRowCount, int totalsRowCount, string[] columns)
	{
		PartName = partName;
		Name = name;
		Range = range;
		HeaderRowCount = headerRowCount;
		TotalsRowCount = totalsRowCount;
		Columns = new ReadOnlyCollection<string>(columns);
	}

	/// <summary>The table's part, such as <c>xl/tables/table1.xml</c>.</summary>
	public string PartName { get; }

	/// <summary>The table's name: its <c>displayName</c>, else its <c>name</c>.</summary>
	public string Name { get; }

	/// <summary>The table's cells (<c>ref</c>): its header, data and totals rows.</summary>
	public ExcelRange Range { get; }

	/// <summary>The number of header rows at the top of <see cref="Range"/>: 1, or 0 when the header row is hidden.</summary>
	public int HeaderRowCount { get; }

	/// <summary>The number of totals rows at the bottom of <see cref="Range"/>: 0, or 1 when the table shows totals.</summary>
	public int TotalsRowCount { get; }

	/// <summary>The columns' names, in order.</summary>
	public IReadOnlyList<string> Columns { get; }

	/// <summary>
	/// The table's <c>id</c>, by which a sheet lists its tables (<c>WorkbookPart</c>), or <see langword="null"/> when its part
	/// has none, or one that isn't digits alone making a number of 32 bits: <c>+2</c> and <c> 2 </c>, which
	/// <c>xsd:unsignedInt</c> takes, are none too, and go last [inferred: no file holds them]. An <c>.xlsx</c>'s part's
	/// only: an <c>.xlsb</c>'s table has none here, its id being <c>XlsbTables</c>', which orders its sheet's tables itself.
	/// </summary>
	public uint? Id { get; private init; }

	/// <summary>Reads a table part.</summary>
	/// <param name="archive">The package.</param>
	/// <param name="partName">The table's part, normalized; it must exist.</param>
	/// <param name="limits">The limits of the call.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the table.</returns>
	/// <exception cref="InvalidDataException">The part can't be read, passes a limit, or describes no table.</exception>
	public static async ValueTask<TablePart> LoadAsync(PackageArchive archive, string partName, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var scanner = await archive.OpenXmlAsync(partName, true, limits, async, cancellationToken).ConfigureAwait(false);
		try
		{
			await scanner.ReadRootAsync(async, cancellationToken).ConfigureAwait(false);
			if (!scanner.IsStartTag("table"u8))
			{
				throw scanner.Error("its root element is not table");
			}

			string? displayName = null;
			string? name = null;
			uint? id = null;
			ExcelRange? range = null;
			var headerRowCount = 1;
			var totalsRowCount = 0;
			var attributes = scanner.Attributes;
			while (attributes.MoveNext())
			{
				if (attributes.IsName("displayName"u8))
				{
					displayName = attributes.DecodeValue();
				}
				else if (attributes.IsName("name"u8))
				{
					name = attributes.DecodeValue();
				}
				else if (attributes.IsName("id"u8))
				{
					// As when it was ignored, a bad id is no error: one that isn't a number is none.
					id = uint.TryParse(attributes.DecodeValue(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
				}
				else if (attributes.IsName("ref"u8))
				{
					range = AreaReference.TryParseArea(attributes.DecodeValue().AsSpan(), out var value)
						? value
						: throw attributes.InvalidValue("a range of cells, such as A1:D10");
				}
				else if (attributes.IsName("headerRowCount"u8))
				{
					headerRowCount = ReadCount(attributes);
				}
				else if (attributes.IsName("totalsRowCount"u8))
				{
					totalsRowCount = ReadCount(attributes);
				}
			}

			// Checked before the columns are read, at the table's start tag.
			var tableName = Check(displayName, name, range, headerRowCount, totalsRowCount, scanner.Error);
			var columns = new List<string>();
			var depth = scanner.ElementDepth;
			while (await scanner.ReadChildAsync(depth, async, cancellationToken).ConfigureAwait(false))
			{
				if (scanner.IsStartTag("tableColumns"u8))
				{
					var listDepth = scanner.ElementDepth;
					while (await scanner.ReadChildAsync(listDepth, async, cancellationToken).ConfigureAwait(false))
					{
						if (scanner.IsStartTag("tableColumn"u8))
						{
							columns.Add(ReadColumnName(scanner));
						}

						await scanner.SkipElementAsync(async, cancellationToken).ConfigureAwait(false);
					}

					continue;
				}

				// autoFilter, sortState, tableStyleInfo, extLst.
				await scanner.SkipElementAsync(async, cancellationToken).ConfigureAwait(false);
			}

			return new TablePart(partName, tableName, range!.Value, headerRowCount, totalsRowCount, [.. columns]) { Id = id };
		}
		finally
		{
			await scanner.DisposeAsync(async).ConfigureAwait(false);
		}
	}

	/// <summary>
	/// Makes a table from what its part gives, whatever the format, with the checks an <c>.xlsx</c>'s table part has: a name
	/// (the display name, else the name), a block of cells, and header and totals rows that are numbers of rows and fit in the
	/// block. An <c>.xlsb</c>'s columns are given as they are stored, with no escapes to decode.
	/// </summary>
	/// <param name="partName">The table's part.</param>
	/// <param name="displayName">The table's display name, which formulas use, or <see langword="null"/>.</param>
	/// <param name="name">The table's name, or <see langword="null"/>: used when it has no display name.</param>
	/// <param name="range">The table's cells, or <see langword="null"/> when the part gives none.</param>
	/// <param name="headerRowCount">The number of header rows.</param>
	/// <param name="totalsRowCount">The number of totals rows.</param>
	/// <param name="columns">The columns' names, in order.</param>
	/// <param name="error">Makes the exception for a table that fails a check, from what is wrong as a clause, in its part.</param>
	/// <returns>The table.</returns>
	/// <exception cref="Exception">What <paramref name="error"/> makes, when the table fails a check.</exception>
	public static TablePart Create(
		string partName, string? displayName, string? name, ExcelRange? range, int headerRowCount, int totalsRowCount, IEnumerable<string> columns,
		Func<string, Exception> error)
	{
		var tableName = Check(displayName, name, range, headerRowCount, totalsRowCount, error);

		return new TablePart(partName, tableName, range!.Value, headerRowCount, totalsRowCount, [.. columns]);
	}

	/// <summary>
	/// Checks a table's name, block and row counts: it has a name (its display name, else its name), it has a block of cells,
	/// its counts are 0 or more, and its header and totals rows are no more than the block's rows.
	/// </summary>
	/// <param name="displayName">The table's display name, or <see langword="null"/>.</param>
	/// <param name="name">The table's name, or <see langword="null"/>.</param>
	/// <param name="range">The table's cells, or <see langword="null"/>.</param>
	/// <param name="headerRowCount">The number of header rows.</param>
	/// <param name="totalsRowCount">The number of totals rows.</param>
	/// <param name="error">Makes the exception for a check that fails, from what is wrong as a clause.</param>
	/// <returns>The table's name.</returns>
	/// <exception cref="Exception">What <paramref name="error"/> makes, when a check fails.</exception>
	private static string Check(string? displayName, string? name, ExcelRange? range, int headerRowCount, int totalsRowCount, Func<string, Exception> error)
	{
		var tableName = string.IsNullOrEmpty(displayName) ? name : displayName;
		if (string.IsNullOrEmpty(tableName))
		{
			throw error("the table has no name");
		}

		if (range is null)
		{
			throw error("the table has no ref");
		}

		// An .xlsx's counts are checked as attributes are, as they are read; a binary part's are 4-byte integers.
		if (headerRowCount < 0 || totalsRowCount < 0)
		{
			throw error($"its {(headerRowCount < 0 ? "header" : "totals")} rows, {(headerRowCount < 0 ? headerRowCount : totalsRowCount)}, are not a number of rows (0 or more)");
		}

		if ((long)headerRowCount + totalsRowCount > range.Value.RowCount)
		{
			throw error(
				$"its header and totals rows, {(long)headerRowCount + totalsRowCount}, are more than the {range.Value.RowCount} rows of its ref, {range.Value}");
		}

		return tableName!;
	}

	/// <summary>Reads a row count: an integer 0 or more.</summary>
	/// <param name="attributes">The attributes, at the count.</param>
	/// <returns>The count.</returns>
	/// <exception cref="InvalidDataException">The value is not an integer 0 or more.</exception>
	private static int ReadCount(XmlAttributes attributes)
	{
		var count = attributes.GetInt32();
		if (count < 0)
		{
			throw attributes.InvalidValue("a number of rows (0 or more)");
		}

		return count;
	}

	/// <summary>Reads a <c>tableColumn</c>'s name, with its XML and its <c>_xHHHH_</c> escapes decoded.</summary>
	/// <param name="scanner">The scanner, at the element's start tag.</param>
	/// <returns>The name.</returns>
	/// <exception cref="InvalidDataException">The column has no name, or its name can't be decoded.</exception>
	private static string ReadColumnName(XmlScanner scanner)
	{
		var attributes = scanner.Attributes;
		while (attributes.MoveNext())
		{
			if (attributes.IsName("name"u8))
			{
				var name = new byte[attributes.Value.Length];
				var length = XmlText.DecodeEscapes(name.AsSpan(0, attributes.DecodeValue(name)));

				return Encoding.UTF8.GetString(name, 0, length);
			}
		}

		throw scanner.Error("a table column has no name");
	}
}
