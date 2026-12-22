using System;
using System.Collections.Generic;
using System.IO;

namespace CsvHelper.Excel;

/// <summary>What a group of a binary sheet's formulas is: the kind of its record.</summary>
internal enum FormulaGroupKind : byte
{
	/// <summary>A shared formula (<c>BrtShrFmla</c>, <c>ShrFmla</c>): each of its cells reads its tokens moved to it.</summary>
	Shared,

	/// <summary>An array formula (<c>BrtArrFmla</c>, <c>Array</c>): its anchor reads its tokens, and its other cells their values.</summary>
	Array,

	/// <summary>
	/// A data table (<c>BrtTable</c>, <c>Table</c>): its cells read their values. Excel's <c>.xlsb</c> writes <c>BrtTable</c>
	/// before the table's first cell, whose cells have no formula records (<c>fill.xlsb</c>); its <c>.xls</c> writes
	/// <c>Table</c> after the first cell's <c>Formula</c> (a <c>PtgTbl</c>, <c>fill.xls</c>).
	/// </summary>
	DataTable,
}

/// <summary>A group of a binary sheet's formulas, as <see cref="FormulaGroups"/> holds it.</summary>
internal readonly struct FormulaGroup
{
	/// <summary>Creates the group.</summary>
	/// <param name="kind">What the group is.</param>
	/// <param name="tokens">The group's tokens (<c>rgce</c>); empty for a data table, or when they can't be read.</param>
	/// <param name="extra">The group's extra data (<c>rgcb</c>).</param>
	/// <param name="error">Why the group's formula can't be read, as a clause, or <see langword="null"/> when it can.</param>
	/// <param name="recordLength">The bytes of the group's record, its header's included: an anchor's text is charged beyond them and its own record's.</param>
	public FormulaGroup(FormulaGroupKind kind, byte[] tokens, byte[] extra, string? error, int recordLength)
	{
		Kind = kind;
		Tokens = tokens;
		Extra = extra;
		Error = error;
		RecordLength = recordLength;
	}

	/// <summary>What the group is.</summary>
	public FormulaGroupKind Kind { get; }

	/// <summary>The group's tokens (<c>rgce</c>), of the sheet's layout.</summary>
	public byte[] Tokens { get; }

	/// <summary>The group's extra data (<c>rgcb</c>).</summary>
	public byte[] Extra { get; }

	/// <summary>Why the group's formula can't be read (its <c>cce</c> or <c>cb</c> past its record), or <see langword="null"/> when it can.</summary>
	public string? Error { get; }

	/// <summary>The bytes of the group's record, its header's included.</summary>
	public int RecordLength { get; }
}

/// <summary>
/// A binary sheet's groups of formulas by their anchors (Phase 10's recommendation 33): the shared and array formulas whose
/// records (<c>BrtShrFmla</c>, <c>BrtArrFmla</c>; <c>ShrFmla</c>, <c>Array</c>) follow their anchors' formula records, and
/// the data tables' (<c>BrtTable</c>, <c>Table</c>; see <see cref="FormulaGroupKind.DataTable"/> for where they are), so that
/// a cell whose formula is a <c>PtgExp</c> to an anchor reads its group's formula, moved to it, or its value. The store of
/// the binary formats' own: an <c>.xlsx</c>'s groups are numbered and hold text (<see cref="SharedFormulas"/>), a binary
/// file's are placed and hold tokens.
/// </summary>
/// <remarks>
/// <para>
/// <b>Anchors.</b> A group's anchor is the cell its members' <c>PtgExp</c> points at. A shared formula's is the cell of the
/// formula record that its own record follows, anywhere in its block (<see cref="AnchorOfShared"/>; [MS-XLS] 2.5.198.58,
/// [MS-XLSB]'s <c>PtgExp</c>): most often the block's first cell, but Excel leaves a block that began at cells since changed
/// as it was, and anchors it at a later one. An array formula's is its block's first cell (BIFF12's <c>RfX</c>, BIFF8's
/// <c>RefU</c>), and a data table is held there too. An array whose block doesn't start at its anchor, or a shared formula
/// whose block doesn't hold it, is refused by name, and no member reads another group's formula. The scanners fill the store from those records in every row whatever its fate (above an area, hidden,
/// or read), so that a member in the area reads its group wherever the anchor is, as an <c>.xlsx</c>'s rows are read for
/// their definitions. Of two groups at one anchor, the first is kept: a row read again after a fill ends at it
/// (<see cref="RowFate.Full"/>) gives its group records again, which neither replace nor count twice.
/// </para>
/// <para>
/// <b>Keys.</b> An anchor's key is its cell's index on the <c>.xlsx</c> grid, its row times 16,384 and its column
/// (<see cref="Key"/>), which hashes on the grid with at most 4 anchors to a hash code; only anchors on the grid are held
/// (the scanners refuse a block past it), and one past it is never found.
/// </para>
/// <para>
/// <b>Limits.</b> The groups are held while the sheet is read, so they count toward <c>ExcelReaderOptions.MaxPartSize</c>,
/// as <see cref="SharedFormulas"/>' do: each its tokens' and extra data's bytes and <see cref="GroupSize"/> more. Past the
/// limit, <see cref="Add"/> throws <see cref="InvalidDataException"/>. As in <see cref="SharedFormulas"/>, the 64 bytes
/// undercount a little what a group holds (its entry, its arrays' headers, the error text of a group whose formula doesn't
/// fit, at most a few hundred bytes); the formulas' work is charged toward the workbook's uncompressed size by the
/// scanners.
/// </para>
/// </remarks>
internal sealed class FormulaGroups
{
	/// <summary>The bytes a group counts for besides its tokens and extra data: its entry and its arrays' headers, as <see cref="SharedFormulas"/> counts.</summary>
	public const int GroupSize = 64;

	private readonly Dictionary<long, FormulaGroup> groups = [];
	private readonly string partName;
	private readonly long maxSize;
	// The bytes counted toward the limit.
	private long size;

	/// <summary>Creates the store of a sheet's groups.</summary>
	/// <param name="partName">What the sheet is read from, for the limit's error: its part's name, or "the Workbook stream".</param>
	/// <param name="maxSize">The most bytes the groups can take: <c>ExcelReaderOptions.MaxPartSize</c>.</param>
	public FormulaGroups(string partName, long maxSize)
	{
		this.partName = partName;
		this.maxSize = maxSize;
	}

	/// <summary>The number of groups held.</summary>
	public int Count => groups.Count;

	/// <summary>Adds a group at its anchor, unless one is held there already, whose place it keeps.</summary>
	/// <param name="row">The anchor's 0-based row.</param>
	/// <param name="column">The anchor's 0-based column.</param>
	/// <param name="kind">What the group is.</param>
	/// <param name="tokens">Its tokens; empty for a data table.</param>
	/// <param name="extra">Its extra data.</param>
	/// <param name="error">Why its formula can't be read, or <see langword="null"/>.</param>
	/// <param name="recordLength">The bytes of its record, its header's included.</param>
	/// <returns>Whether it was added: <see langword="false"/> when a group is held at the anchor.</returns>
	/// <exception cref="InvalidDataException">The groups pass the limit.</exception>
	/// <exception cref="ArgumentOutOfRangeException">The anchor is past the grid (a scanner's bug: it refuses such a block).</exception>
	public bool Add(int row, int column, FormulaGroupKind kind, ReadOnlySpan<byte> tokens, ReadOnlySpan<byte> extra, string? error, int recordLength)
	{
		if (!OnTheGrid(row, column))
		{
			throw new ArgumentOutOfRangeException(nameof(row), $"The anchor (row {row}, column {column}) is past the grid.");
		}

		var key = Key(row, column);
		if (groups.ContainsKey(key))
		{
			return false;
		}

		var bytes = (long)tokens.Length + extra.Length + GroupSize;
		if (bytes > maxSize - size)
		{
			throw new InvalidDataException($"The shared and array formulas of {partName} take more than ExcelReaderOptions.MaxPartSize ({maxSize} bytes).");
		}

		size += bytes;
		groups.Add(key, new FormulaGroup(kind, tokens.ToArray(), extra.ToArray(), error, recordLength));

		return true;
	}

	/// <summary>
	/// The anchor of a shared formula: the cell of the last formula record before the group's, which it follows, when its block
	/// holds that cell; else the block's first cell, which a damaged file's members can point at.
	/// </summary>
	/// <param name="formulaRow">The last formula record's 0-based row, or -1 before any.</param>
	/// <param name="formulaColumn">Its 0-based column.</param>
	/// <param name="firstRow">The block's 0-based first row.</param>
	/// <param name="lastRow">Its last row.</param>
	/// <param name="firstColumn">Its 0-based first column.</param>
	/// <param name="lastColumn">Its last column.</param>
	/// <returns>The anchor's 0-based row and column.</returns>
	public static (int Row, int Column) AnchorOfShared(int formulaRow, int formulaColumn, int firstRow, int lastRow, int firstColumn, int lastColumn) =>
		formulaRow >= firstRow && formulaRow <= lastRow && formulaColumn >= firstColumn && formulaColumn <= lastColumn
			? (formulaRow, formulaColumn)
			: (firstRow, firstColumn);

	/// <summary>Finds the group at an anchor.</summary>
	/// <param name="row">The anchor's 0-based row.</param>
	/// <param name="column">The anchor's 0-based column.</param>
	/// <param name="group">The group, when one is held there.</param>
	/// <returns>Whether one is; never for an anchor past the grid.</returns>
	public bool TryGet(int row, int column, out FormulaGroup group)
	{
		if (!OnTheGrid(row, column))
		{
			group = default;

			return false;
		}

		return groups.TryGetValue(Key(row, column), out group);
	}

	/// <summary>
	/// The key of an anchor on the grid: its cell's index, its row times 16,384 and its column, so that no two anchors share a
	/// key and at most 4 a hash code (step 15b's review, bug 1: a row in the high word and a column in the low hashed to
	/// <c>row ^ column</c>, which a crafted sheet's diagonal of anchors made one).
	/// </summary>
	/// <param name="row">The 0-based row, below 1,048,576.</param>
	/// <param name="column">The 0-based column, below 16,384.</param>
	/// <returns>The key.</returns>
	internal static long Key(int row, int column) => ((long)row * CellReference.MaxColumns) + column;

	/// <summary>Whether a cell is on the <c>.xlsx</c> grid, which holds the <c>.xls</c> grid.</summary>
	/// <param name="row">The 0-based row.</param>
	/// <param name="column">The 0-based column.</param>
	/// <returns>Whether it is.</returns>
	private static bool OnTheGrid(int row, int column) => (uint)row < CellReference.MaxRow && (uint)column < CellReference.MaxColumns;
}

/// <summary>
/// What a binary sheet's scanner reads formulas as text with (<see cref="ExcelFormulas.FormulaText"/>, Phase 10's step
/// 15b): the workbook's formula context, made once at the open, the sheet's index among the workbook's sheets (VBA modules
/// included), which its cells' formulas are placed in, and the most bytes its groups can take.
/// </summary>
internal sealed class SheetFormulas
{
	/// <summary>Creates what a sheet's scanner reads formulas with.</summary>
	/// <param name="context">The workbook's names, sheets, extern sheets and tables.</param>
	/// <param name="sheet">The sheet's index among every sheet of the workbook (<c>BrtBundleSh</c>s or <c>BoundSheet8</c>s, VBA modules included).</param>
	/// <param name="maxSize">The most bytes the sheet's groups can take: <c>ExcelReaderOptions.MaxPartSize</c>.</param>
	/// <exception cref="ArgumentNullException"><paramref name="context"/> is <see langword="null"/>.</exception>
	public SheetFormulas(FormulaContext context, int sheet, long maxSize)
	{
		ArgumentNullException.ThrowIfNull(context);
		Context = context;
		Sheet = sheet;
		MaxSize = maxSize;
	}

	/// <summary>The workbook's names, sheets, extern sheets and tables.</summary>
	public FormulaContext Context { get; }

	/// <summary>The sheet's index among every sheet of the workbook, VBA modules included.</summary>
	public int Sheet { get; }

	/// <summary>The most bytes the sheet's groups can take: <c>ExcelReaderOptions.MaxPartSize</c>.</summary>
	public long MaxSize { get; }
}

/// <summary>
/// What a binary sheet's formula text is charged as toward <c>ExcelReaderOptions.MaxUncompressedSize</c> beyond its records:
/// its bytes, or its tokens' and extra data's when they are more (step 15b's review, risk 1).
/// </summary>
/// <remarks>
/// Rendering walks the tokens, and a shared formula's member renders its group's, which its record doesn't hold: a group of
/// 16 KB of <c>PtgAttrSemi</c> and a <c>PtgInt</c> renders <c>=1</c> at each 37-byte member. Charging the larger of the two
/// bounds that work by the budget, as an <c>.xlsx</c>'s moved text is bounded by the text charged; a cell's own formula,
/// whose tokens are in its record, is charged as before.
/// </remarks>
internal static class FormulaCharge
{
	/// <summary>
	/// The record length to commit a formula's text with, so that <c>RowAssembler.Commit</c>, which charges the text's bytes
	/// beyond it, charges the larger of the text's and the tokens' beyond the records.
	/// </summary>
	/// <param name="text">The text's bytes: <c>=</c> and the rendering.</param>
	/// <param name="tokens">The bytes of the tokens and extra data rendered.</param>
	/// <param name="length">The bytes of the records the formula comes from.</param>
	/// <returns>The record length: <paramref name="length"/>, less what the tokens have beyond the text.</returns>
	public static int RecordLength(int text, int tokens, int length) => tokens > text ? length - (tokens - text) : length;
}
