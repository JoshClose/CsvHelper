namespace CsvHelper.Excel;

/// <summary>
/// The rows and columns a format's sheets have, for <see cref="RowAssembler"/>'s checks and messages: an <c>.xlsx</c> or
/// <c>.xlsb</c> sheet's 1,048,576 rows by 16,384 columns (<c>A</c> to <c>XFD</c>), or an <c>.xls</c> sheet's 65,536 rows by
/// 256 columns (<c>A</c> to <c>IV</c>). It is immutable, so the workers of a parallel read can share it.
/// </summary>
internal sealed class SheetGrid
{
	/// <summary>Creates a grid.</summary>
	/// <param name="maxRow">The number of rows, and so the last row's number.</param>
	/// <param name="maxColumns">The number of columns: at most <see cref="CellReference.MaxColumns"/>.</param>
	/// <param name="sheet">The layout of the whole grid: every row and column.</param>
	private SheetGrid(long maxRow, int maxColumns, SheetLayout sheet)
	{
		MaxRow = maxRow;
		MaxColumns = maxColumns;
		LastColumnName = CellReference.ColumnName(maxColumns - 1);
		Sheet = sheet;
	}

	/// <summary>The grid of an <c>.xlsx</c> or <c>.xlsb</c> sheet: rows 1 to 1,048,576, columns <c>A</c> to <c>XFD</c>.</summary>
	public static SheetGrid Xlsx { get; } = new(CellReference.MaxRow, CellReference.MaxColumns, SheetLayout.Sheet);

	/// <summary>The grid of an <c>.xls</c> sheet: rows 1 to 65,536, columns <c>A</c> to <c>IV</c>.</summary>
	public static SheetGrid Xls { get; } = new(65536, 256, new SheetLayout(1, 65536, 0, 255));

	/// <summary>The number of rows, and so the last row's number.</summary>
	public long MaxRow { get; }

	/// <summary>The number of columns.</summary>
	public int MaxColumns { get; }

	/// <summary>The letters of the last column, for messages: <c>XFD</c> or <c>IV</c>.</summary>
	public string LastColumnName { get; }

	/// <summary>The layout of the whole grid, which a reader of a whole sheet that skips hidden cells or fills merged ones reads through.</summary>
	public SheetLayout Sheet { get; }
}
