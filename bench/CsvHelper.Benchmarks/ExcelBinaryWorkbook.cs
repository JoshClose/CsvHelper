using System.Globalization;
using System.IO.Compression;
using CsvHelper.Excel;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Compound;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Benchmarks;

/// <summary>
/// Writes rows of typed values as an <c>.xlsb</c> or an <c>.xls</c> workbook (Phase 10's step 19, lane X's half of the
/// plan's recommendation 47), with the tests' builders of BIFF12 and BIFF8 records (their record half, which the tests check
/// against Excel's own files), so that the benchmarks' binary copies are the same data as their <c>.xlsx</c> workbooks.
/// </summary>
/// <remarks>
/// <para>
/// The cells are those <see cref="ExcelTypedWorkbook"/> and <see cref="ExcelTextWorkbook"/> write in an <c>.xlsx</c>, as
/// Excel writes them in each format: a <see cref="string"/> is a shared string, in the order the cells first use them
/// (<c>BrtCellIsst</c>, <c>LabelSst</c>), and an empty one has no cell; a <see cref="double"/> is a number, an RK where one
/// holds it and a double otherwise (<c>BrtCellRk</c> or <c>BrtCellReal</c>; <c>RK</c>, a run of them in consecutive columns
/// a <c>MulRk</c>, or <c>Number</c>); a <see cref="bool"/> is a boolean (<c>BrtCellBool</c>, <c>BoolErr</c>); a
/// <see cref="BinaryFormula"/> is a formula with its saved number, a shared group's record after its anchor; and
/// <see langword="null"/> has no cell. Every cell has its sheet's cell format (<see cref="BinarySheet.Style"/>).
/// </para>
/// <para>
/// <b>The <c>.xlsb</c></b> is a package of Excel's parts, in Excel's order: the content types (the workbook's type for
/// <c>bin</c>, and an override for each other binary part), the relationships, the workbook part, each worksheet part, the
/// styles part and the shared strings part. A worksheet part has Excel's records around the cells: <c>BrtWsDim</c> (the
/// cells' block) and <c>BrtWsFmtInfo</c> before the rows, and before each row the block of alternate content and
/// <c>BrtRwDescent</c> Excel writes. No short cell record is written: Excel writes none. Theme, document properties and
/// Excel's binary index parts are left out, as the <c>.xlsx</c> writers leave out the theme and document properties.
/// </para>
/// <para>
/// <b>The <c>.xls</c></b> is a compound file of one <c>Workbook</c> stream (Excel's property sets are left out): the globals
/// (<c>BOF</c>, <c>CodePage</c>, <c>Date1904</c>, the number formats, 15 <c>XF</c>s where Excel's style formats are and
/// then the cell formats, the sheets, the <c>SST</c> in <c>Continue</c>s of Excel's size, a string that fits in a record
/// kept whole as Excel keeps it, <c>EOF</c>), then each
/// worksheet's substream: <c>BOF</c>, <c>DefaultRowHeight</c>, <c>WsBool</c>, <c>DefColWidth</c>, <c>Dimensions</c>, the
/// rows in blocks of 32 (the block's <c>Row</c> records, then its cells, then a <c>DBCell</c>), <c>Window2</c> and
/// <c>EOF</c>. It holds at most the <c>.xls</c> grid, 65,536 rows of 256 columns.
/// </para>
/// </remarks>
internal static class ExcelBinaryWorkbook
{
	/// <summary>The rows of the <c>.xls</c> grid: a header and 65,535 records at most.</summary>
	public const int XlsGridRows = 65_536;

	/// <summary>The columns of the <c>.xls</c> grid.</summary>
	public const int XlsGridColumns = 256;

	/// <summary>The text format, Excel's built-in <c>@</c>, which the package assets' cells have.</summary>
	public const int TextFormat = 49;

	/// <summary>The id of the first custom number format, after the built-in ones.</summary>
	public const int FirstCustomFormat = 164;

	/// <summary>
	/// The <c>XF</c>s an <c>.xls</c>'s globals hold before its cell formats, where Excel's 15 style formats are (<c>XF</c> 0
	/// to 14), so that the cell formats start at Excel's default cell format's index; they are written as cell formats
	/// (<c>fStyle</c> clear), which no reader here tells apart.
	/// </summary>
	private const int XlsStyleFormats = 15;

	/// <summary>The rows of an <c>.xls</c> block: the block's <c>Row</c> records, then its cells, then a <c>DBCell</c>.</summary>
	private const int XlsBlockRows = 32;

	/// <summary><c>PtgMul</c>, the multiplication's token.</summary>
	private const int Multiply = 0x05;

	/// <summary><c>ROUND</c>'s id in Ftab, a function of two arguments (the library's <c>FunctionTable</c>, checked against Apache POI's).</summary>
	private const int Round = 27;

	/// <summary>The bytes of records a builder gathers before they are written to the part or stream.</summary>
	private const int FlushBytes = 1 << 16;

	/// <summary>The content type of an <c>.xlsb</c>'s worksheet part, as Excel writes it.</summary>
	private const string WorksheetType = "application/vnd.ms-excel.worksheet";

	/// <summary>The content type of an <c>.xlsb</c>'s styles part, as Excel writes it.</summary>
	private const string StylesType = "application/vnd.ms-excel.styles";

	/// <summary>The content type of an <c>.xlsb</c>'s shared strings part, as Excel writes it.</summary>
	private const string SharedStringsType = "application/vnd.ms-excel.sharedStrings";

	/// <summary>The body of the alternate content's start Excel writes before each row of an <c>.xlsb</c>.</summary>
	private static readonly byte[] RowAlternate = [1, 0, 2, 0x0E, 0, 0x80];

	/// <summary>Gets the styles of the package assets' sheets: General, then the text format, which every cell has.</summary>
	public static BinaryStyles TextStyles { get; } = new([], [0, TextFormat]);

	/// <summary>Writes a workbook as an <c>.xlsb</c>.</summary>
	/// <param name="stream">The stream the package is written to. It is left open.</param>
	/// <param name="sheets">The worksheets, in order.</param>
	/// <param name="styles">The number formats and the cell formats the sheets' cells have.</param>
	/// <param name="level">The compression of every entry.</param>
	/// <exception cref="NotSupportedException">A value is of a type this writer doesn't write.</exception>
	public static void WriteXlsb(Stream stream, IReadOnlyList<BinarySheet> sheets, BinaryStyles styles, CompressionLevel level)
	{
		var shared = new ExcelTextWorkbook.SharedStrings();

		using var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);

		ExcelTextWorkbook.WriteEntry(archive, "[Content_Types].xml", level, writer => WriteContentTypes(writer, sheets.Count));
		ExcelTextWorkbook.WriteEntry(archive, "_rels/.rels", level, WritePackageRelationships);
		WriteEntry(archive, "xl/workbook.bin", level, output => Write(output, XlsbPackage.Workbook(sheets.Select((sheet, i) => BundleSheet(0, RelationshipId(i), sheet.Name, i + 1)))));
		ExcelTextWorkbook.WriteEntry(archive, "xl/_rels/workbook.bin.rels", level, writer => WriteWorkbookRelationships(writer, sheets.Count));
		for (var i = 0; i < sheets.Count; i++)
		{
			var sheet = sheets[i];
			WriteEntry(archive, $"xl/worksheets/sheet{Number(i + 1)}.bin", level, output => WriteXlsbSheet(output, sheet, shared));
		}

		WriteEntry(archive, "xl/styles.bin", level, output => Write(output, XlsbPackage.Styles(styles.Formats, [.. styles.CellFormats])));
		WriteEntry(archive, "xl/sharedStrings.bin", level, output => WriteXlsbStrings(output, shared));
	}

	/// <summary>Writes a workbook as an <c>.xls</c>: a compound file of its <c>Workbook</c> stream.</summary>
	/// <param name="stream">The stream the file is written to. It is left open.</param>
	/// <param name="sheets">The worksheets, in order.</param>
	/// <param name="styles">The number formats and the cell formats the sheets' cells have.</param>
	/// <exception cref="NotSupportedException">A sheet is past the <c>.xls</c> grid, or a value is of a type this writer doesn't write.</exception>
	public static void WriteXls(Stream stream, IReadOnlyList<BinarySheet> sheets, BinaryStyles styles)
	{
		var shared = new ExcelTextWorkbook.SharedStrings();
		var substreams = sheets.Select(sheet => XlsSubstream(sheet, shared)).ToArray();
		var globals = new XlsGlobals([.. sheets.Select(sheet => (sheet.Name, 0, 0))])
		{
			Formats = styles.Formats,
			CellFormats = [.. Enumerable.Repeat(0, XlsStyleFormats), .. styles.CellFormats],
			Strings = XlsBook.SharedStrings([.. shared.Strings.Select(text => new SstString(text))], total: shared.Count, wholeStrings: true),
		};

		var file = new TestCompoundFile().Add("Workbook", XlsBook.Stream(globals, substreams)).ToArray();
		stream.Write(file, 0, file.Length);
	}

	/// <summary>
	/// Worksheets <c>Sheet1</c>, <c>Sheet2</c>, ... that hold <paramref name="copies"/> copies of the same rows between them,
	/// each sheet as many copies, every cell in the text format: so that workbooks of any number of sheets hold the same
	/// cells, the same strings first seen in the same order, and the same shared strings, byte for byte, and differ in their
	/// sheets alone (an open's cost a sheet, <c>ExcelBinaryOpen</c>).
	/// </summary>
	/// <param name="records">The rows of a copy: the header, then the data rows; an empty field has no cell.</param>
	/// <param name="copies">The copies of the rows, which <paramref name="sheets"/> divides.</param>
	/// <param name="sheets">The sheets.</param>
	/// <returns>The sheets.</returns>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="sheets"/> doesn't divide <paramref name="copies"/>.</exception>
	public static List<BinarySheet> CopiesSheets(IReadOnlyList<string[]> records, int copies, int sheets)
	{
		if (sheets < 1 || copies % sheets != 0)
		{
			throw new ArgumentOutOfRangeException(nameof(sheets), sheets, $"The sheets must divide the {Number(copies)} copies.");
		}

		var each = copies / sheets;

		return [.. Enumerable.Range(1, sheets).Select(i => TextSheet($"Sheet{Number(i)}", [.. Enumerable.Range(0, each).SelectMany(_ => records)]))];
	}

	/// <summary>
	/// The package assets' header and data rows as a sheet, every cell in the text format (<see cref="TextStyles"/>), as
	/// <see cref="ExcelTextWorkbook"/> writes them with shared strings.
	/// </summary>
	/// <param name="name">The sheet's name.</param>
	/// <param name="records">The header, then the data rows; an empty field has no cell.</param>
	/// <returns>The sheet.</returns>
	public static BinarySheet TextSheet(string name, IReadOnlyList<string[]> records) => new(name, records, (_, _) => 1);

	/// <summary>
	/// A sheet of typed rows whose columns have number formats below row 1, the header, as <see cref="ExcelTypedWorkbook"/>
	/// writes them: each distinct format a custom one (<see cref="FirstCustomFormat"/> on) with a cell format of its own, in
	/// the order the columns first use them, and a cell in General without a style.
	/// </summary>
	/// <param name="name">The sheet's name.</param>
	/// <param name="rows">The rows, from row 1.</param>
	/// <param name="formats">The number format code of each column's cells below row 1, or <see langword="null"/> for General; columns past its end are General.</param>
	/// <returns>The sheet and its styles.</returns>
	public static (BinarySheet Sheet, BinaryStyles Styles) TypedSheet(string name, IReadOnlyList<object?[]> rows, IReadOnlyList<string?> formats)
	{
		var codes = new List<string>();
		var columns = new int[formats.Count];
		for (var i = 0; i < formats.Count; i++)
		{
			if (formats[i] is not { } code)
			{
				continue;
			}

			var index = codes.IndexOf(code);
			if (index < 0)
			{
				index = codes.Count;
				codes.Add(code);
			}

			columns[i] = index + 1;
		}

		var styles = new BinaryStyles(
			[.. codes.Select((code, i) => (FirstCustomFormat + i, code))],
			[0, .. codes.Select((_, i) => FirstCustomFormat + i)]);

		return (new BinarySheet(name, rows, (row, column) => row > 0 && column < columns.Length ? columns[column] : 0), styles);
	}

	/// <summary>
	/// The orders with two columns of formulas after <see cref="ExcelOrders.Header"/>'s twelve, for the decompiler's cost
	/// (<see cref="ExcelFormulas.FormulaText"/>): <c>Taxed</c> in <c>M</c>, each cell's own formula <c>ROUND(F2*1.2,2)</c>
	/// (its row's <c>Total</c> with a tax of 20%), and <c>Weighted</c> in <c>N</c>, one shared formula over every data row,
	/// <c>G2*H2</c> at its anchor (<c>Weight</c> times <c>Quantity</c>), as a fill makes it. Each has its value saved.
	/// </summary>
	/// <param name="orders">The orders, as <see cref="ExcelOrders.Generate"/> gives them.</param>
	/// <returns>The rows, from row 1: the header, then each order's cells and its two formulas.</returns>
	public static List<object?[]> FormulaRows(IReadOnlyList<OrderRecord> orders)
	{
		var rows = new List<object?[]>(orders.Count + 1);
		rows.Add([.. ExcelOrders.Header, "Taxed", "Weighted"]);

		// Taxed after the orders' columns, then Weighted, a shared group whose anchor is its first data row's cell.
		var total = Array.IndexOf(ExcelOrders.Header, "Total");
		var weight = Array.IndexOf(ExcelOrders.Header, "Weight");
		var quantity = Array.IndexOf(ExcelOrders.Header, "Quantity");
		var weighted = ExcelOrders.Header.Length + 1;
		var anchor = (Row: 1, Column: weighted);
		var range = $"{ExcelTextWorkbook.ColumnName(weighted)}2:{ExcelTextWorkbook.ColumnName(weighted)}{Number(orders.Count + 1)}";
		for (var i = 0; i < orders.Count; i++)
		{
			var order = orders[i];
			var cells = ExcelOrders.Cells(order);
			var totalCell = $"{ExcelTextWorkbook.ColumnName(total)}{Number(i + 2)}";
			var own = new BinaryFormula(
				Math.Round((double)order.Total * 1.2, 2, MidpointRounding.AwayFromZero),
				layout => new FormulaBuilder(layout).Ref(totalCell).Num(1.2).Op(Multiply).Int(2).Func(Round));
			var member = new BinaryFormula(
				order.Weight * order.Quantity,
				layout => new FormulaBuilder(layout).Exp(anchor.Row, anchor.Column),
				true,
				i == 0 ? range : null,
				i == 0 ? layout => new FormulaBuilder(layout).RefN(0, weight - weighted).RefN(0, quantity - weighted).Op(Multiply) : null);
			rows.Add([.. cells, own, member]);
		}

		return rows;
	}

	/// <summary>Writes an <c>.xlsb</c>'s worksheet part, adding its strings to the shared strings.</summary>
	/// <param name="output">The part's stream.</param>
	/// <param name="sheet">The sheet.</param>
	/// <param name="shared">The shared strings.</param>
	/// <exception cref="NotSupportedException">A value is of a type this writer doesn't write.</exception>
	private static void WriteXlsbSheet(Stream output, BinarySheet sheet, ExcelTextWorkbook.SharedStrings shared)
	{
		var (firstRow, lastRow, firstColumn, lastColumn) = Extent(sheet.Rows);
		var builder = new BiffBuilder().Record(Biff12Type.BeginSheet)
			.Record(Biff12Type.SheetDimension, XlsbSheets.Area(Math.Max(firstRow, 0), Math.Max(lastRow, 0), Math.Max(firstColumn, 0), Math.Max(lastColumn, 0)))
			.Record(Biff12Type.SheetFormat, XlsbSheets.SheetFormat())
			.Record(Biff12Type.BeginSheetData);
		for (var r = 0; r < sheet.Rows.Count; r++)
		{
			var row = sheet.Rows[r];
			if (!HasCells(row))
			{
				continue;
			}

			builder.Record(Biff12Type.AlternateBegin, RowAlternate).Record(Brt.RwDescent, UInt16(7)).Record(Biff12Type.AlternateEnd)
				.Record(Biff12Type.RowHeader, XlsbSheets.RowHeader(r));
			for (var c = 0; c < row.Length; c++)
			{
				WriteXlsbCell(builder, row[c], c, sheet.Style(r, c), shared);
			}

			builder = Flush(output, builder);
		}

		Write(output, builder.Record(Biff12Type.EndSheetData).Record(Biff12Type.EndSheet).ToArray());
	}

	/// <summary>Writes an <c>.xlsb</c> cell's record, if the value has one, adding a string to the shared strings.</summary>
	/// <param name="builder">The sheet's records.</param>
	/// <param name="value">The value.</param>
	/// <param name="column">The cell's column, from 0.</param>
	/// <param name="style">The cell's format.</param>
	/// <param name="shared">The shared strings.</param>
	/// <exception cref="NotSupportedException">The value is of a type this writer doesn't write.</exception>
	private static void WriteXlsbCell(BiffBuilder builder, object? value, int column, int style, ExcelTextWorkbook.SharedStrings shared)
	{
		switch (value)
		{
			case null:
			case string { Length: 0 }:
				break;
			case string text:
				builder.Record(Biff12Type.CellIsst, XlsbSheets.SharedCell(column, shared.IndexOf(text), style));

				break;
			case double number:
				if (XlsbSheets.Rk(number) is { } rk)
				{
					builder.Record(Biff12Type.CellRk, XlsbSheets.RkCell(column, rk, style));
				}
				else
				{
					builder.Record(Biff12Type.CellReal, XlsbSheets.RealCell(column, number, style));
				}

				break;
			case bool flag:
				builder.Record(Biff12Type.CellBool, XlsbSheets.ByteCell(column, flag ? (byte)1 : (byte)0, style));

				break;
			case BinaryFormula formula:
				// BrtFmlaNum: the cell, its saved number, grbitFlags, the formula; after a group's anchor, its BrtShrFmla.
				builder.Record(Biff12Type.FormulaNumber, Concat(XlsbSheets.Cell(column, style), XlsbSheets.Double(formula.Value), UInt16(0), formula.Tokens(FormulaLayout.Biff12).Parsed()));
				if (formula.GroupRange is { } range)
				{
					builder.Record(Biff12Type.SharedFormula, Concat(XlsbSheets.Area(range), formula.Group!(FormulaLayout.Biff12).Parsed()));
				}

				break;
			default:
				throw new NotSupportedException($"A value of type {value.GetType()} isn't written.");
		}
	}

	/// <summary>Writes an <c>.xlsb</c>'s shared strings part: <c>BrtBeginSst</c> with its counts, a <c>BrtSSTItem</c> a string, <c>BrtEndSst</c>.</summary>
	/// <param name="output">The part's stream.</param>
	/// <param name="shared">The shared strings the sheets filled.</param>
	private static void WriteXlsbStrings(Stream output, ExcelTextWorkbook.SharedStrings shared)
	{
		var builder = new BiffBuilder().Record(Biff12Type.BeginStrings, BeginStrings(shared.Count, shared.Strings.Count));
		foreach (var text in shared.Strings)
		{
			builder = Flush(output, builder.Record(Biff12Type.SharedString, StringItem(text)));
		}

		Write(output, builder.Record(Brt.EndSst).ToArray());
	}

	/// <summary>An <c>.xls</c> worksheet's substream, adding its strings to the shared strings.</summary>
	/// <param name="sheet">The sheet.</param>
	/// <param name="shared">The shared strings.</param>
	/// <returns>The substream's bytes, from its <c>BOF</c> to its <c>EOF</c>.</returns>
	/// <exception cref="NotSupportedException">The sheet is past the <c>.xls</c> grid, or a value is of a type this writer doesn't write.</exception>
	private static byte[] XlsSubstream(BinarySheet sheet, ExcelTextWorkbook.SharedStrings shared)
	{
		if (sheet.Rows.Count > XlsGridRows || sheet.Rows.Any(row => row.Length > XlsGridColumns))
		{
			throw new NotSupportedException($"The sheet {sheet.Name} is past the .xls grid of {Number(XlsGridRows)} rows and {Number(XlsGridColumns)} columns.");
		}

		var (firstRow, lastRow, firstColumn, lastColumn) = Extent(sheet.Rows);
		var builder = new BiffBuilder().Record8(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Worksheet))
			.Record8(Biff8Type.DefaultRowHeight, XlsSheets.DefaultRowHeight())
			.Record8(Biff8Type.SheetFlags, UInt16(0x04C1))
			.Record8(Biff8Type.DefaultColumnWidth, UInt16(8))
			.Record8(Biff8Type.Dimensions, lastRow < 0 ? XlsSheets.Dimensions(0, 0, 0, 0) : XlsSheets.Dimensions(firstRow, lastRow + 1, firstColumn, lastColumn + 1));
		for (var start = 0; start < sheet.Rows.Count; start += XlsBlockRows)
		{
			var block = Enumerable.Range(start, Math.Min(XlsBlockRows, sheet.Rows.Count - start)).Where(r => HasCells(sheet.Rows[r])).ToList();
			if (block.Count == 0)
			{
				continue;
			}

			foreach (var r in block)
			{
				var (first, last) = Span(sheet.Rows[r]);
				builder.Record8(Biff8Type.Row, XlsSheets.Row(r, first, last + 1));
			}

			foreach (var r in block)
			{
				WriteXlsCells(builder, sheet, r, shared);
			}

			builder.Record8(Biff8Type.RowBlock, new byte[4 + (2 * block.Count)]);
		}

		return builder.Record8(Biff8Type.Window2, new byte[18]).Record8(Biff8Type.EndOfFile).ToArray();
	}

	/// <summary>
	/// Writes an <c>.xls</c> row's cells' records, adding its strings to the shared strings: a run of numbers an RK holds in
	/// consecutive columns as a <c>MulRk</c>, as Excel writes them.
	/// </summary>
	/// <param name="builder">The substream's records.</param>
	/// <param name="sheet">The sheet.</param>
	/// <param name="r">The row's index, from 0.</param>
	/// <param name="shared">The shared strings.</param>
	/// <exception cref="NotSupportedException">A value is of a type this writer doesn't write.</exception>
	private static void WriteXlsCells(BiffBuilder builder, BinarySheet sheet, int r, ExcelTextWorkbook.SharedStrings shared)
	{
		var row = sheet.Rows[r];
		for (var c = 0; c < row.Length; c++)
		{
			var style = XlsStyleFormats + sheet.Style(r, c);
			switch (row[c])
			{
				case null:
				case string { Length: 0 }:
					break;
				case string text:
					builder.Record8(Biff8Type.LabelSst, XlsSheets.SharedCell(r, c, shared.IndexOf(text), style));

					break;
				case double number when XlsbSheets.Rk(number) is { } rk:
				{
					var run = 1;
					while (c + run < row.Length && row[c + run] is double next && XlsbSheets.Rk(next) is not null)
					{
						run++;
					}

					if (run == 1)
					{
						builder.Record8(Biff8Type.Rk, XlsSheets.RkCell(r, c, rk, style));

						break;
					}

					var cells = Enumerable.Range(c, run).Select(i => (XlsStyleFormats + sheet.Style(r, i), XlsbSheets.Rk((double)row[i]!)!.Value)).ToArray();
					builder.Record8(Biff8Type.MultipleRk, XlsSheets.MultipleRk(r, c, cells));
					c += run - 1;

					break;
				}

				case double number:
					builder.Record8(Biff8Type.Number, XlsSheets.NumberCell(r, c, number, style));

					break;
				case bool flag:
					builder.Record8(Biff8Type.BoolErr, XlsSheets.BoolErrCell(r, c, flag ? (byte)1 : (byte)0, false, style));

					break;
				case BinaryFormula formula:
					WriteXlsFormula(builder, formula, r, c, style);

					break;
				default:
					throw new NotSupportedException($"A value of type {row[c]!.GetType()} isn't written.");
			}
		}
	}

	/// <summary>
	/// Writes an <c>.xls</c> formula's records: its <c>Formula</c> (the cell, its saved number, its flags, with
	/// <c>fShrFmla</c> for a shared group's cell, the cache's 4 bytes and the formula), and after a group's anchor its
	/// <c>ShrFmla</c> (its block, a reserved byte, its cells' count up to 255, the group's formula).
	/// </summary>
	/// <param name="builder">The substream's records.</param>
	/// <param name="formula">The formula.</param>
	/// <param name="r">The cell's row, from 0.</param>
	/// <param name="c">The cell's column, from 0.</param>
	/// <param name="style">The cell's format, among the <c>XF</c>s.</param>
	private static void WriteXlsFormula(BiffBuilder builder, BinaryFormula formula, int r, int c, int style)
	{
		builder.Record8(
			Biff8Type.Formula,
			Concat(XlsSheets.Cell(r, c, style), XlsSheets.FormulaNumber(formula.Value), UInt16(formula.InGroup ? 0x0008 : 0), UInt32(0), formula.Tokens(FormulaLayout.Biff8).Parsed()));
		if (formula.GroupRange is not { } range)
		{
			return;
		}

		var block = ExcelRange.Parse(range);
		var uses = (int)Math.Min((long)(block.LastRow - block.FirstRow + 1) * (block.LastColumnIndex - block.FirstColumnIndex + 1), 255);
		builder.Record8(
			Biff8Type.SharedFormula,
			Concat(UInt16(block.FirstRow - 1), UInt16(block.LastRow - 1), [(byte)block.FirstColumnIndex, (byte)block.LastColumnIndex, 0, (byte)uses], formula.Group!(FormulaLayout.Biff8).Parsed()));
	}

	/// <summary>Writes the content types of an <c>.xlsb</c>'s parts, as Excel writes them.</summary>
	/// <param name="writer">The entry's writer.</param>
	/// <param name="sheets">The number of worksheets.</param>
	private static void WriteContentTypes(TextWriter writer, int sheets)
	{
		writer.Write("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">");
		writer.Write($"<Default Extension=\"bin\" ContentType=\"{ContentTypes.BinaryWorkbook}\"/>");
		writer.Write("<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>");
		writer.Write("<Default Extension=\"xml\" ContentType=\"application/xml\"/>");
		for (var i = 0; i < sheets; i++)
		{
			writer.Write($"<Override PartName=\"/xl/worksheets/sheet{Number(i + 1)}.bin\" ContentType=\"{WorksheetType}\"/>");
		}

		writer.Write($"<Override PartName=\"/xl/styles.bin\" ContentType=\"{StylesType}\"/>");
		writer.Write($"<Override PartName=\"/xl/sharedStrings.bin\" ContentType=\"{SharedStringsType}\"/>");
		writer.Write("</Types>");
	}

	/// <summary>Writes an <c>.xlsb</c> package's relationships: the workbook part.</summary>
	/// <param name="writer">The entry's writer.</param>
	private static void WritePackageRelationships(TextWriter writer)
	{
		writer.Write($"<Relationships xmlns=\"{ExcelTextWorkbook.PackageRelationships}\">");
		writer.Write($"<Relationship Id=\"rId1\" Type=\"{ExcelTextWorkbook.Relationships}/officeDocument\" Target=\"xl/workbook.bin\"/>");
		writer.Write("</Relationships>");
	}

	/// <summary>Writes the workbook part's relationships: each worksheet's, then the styles' and the shared strings'.</summary>
	/// <param name="writer">The entry's writer.</param>
	/// <param name="sheets">The number of worksheets.</param>
	private static void WriteWorkbookRelationships(TextWriter writer, int sheets)
	{
		writer.Write($"<Relationships xmlns=\"{ExcelTextWorkbook.PackageRelationships}\">");
		for (var i = 0; i < sheets; i++)
		{
			writer.Write($"<Relationship Id=\"{RelationshipId(i)}\" Type=\"{ExcelTextWorkbook.Relationships}/worksheet\" Target=\"worksheets/sheet{Number(i + 1)}.bin\"/>");
		}

		writer.Write($"<Relationship Id=\"{RelationshipId(sheets)}\" Type=\"{ExcelTextWorkbook.Relationships}/styles\" Target=\"styles.bin\"/>");
		writer.Write($"<Relationship Id=\"{RelationshipId(sheets + 1)}\" Type=\"{ExcelTextWorkbook.Relationships}/sharedStrings\" Target=\"sharedStrings.bin\"/>");
		writer.Write("</Relationships>");
	}

	/// <summary>Writes a binary entry of a package.</summary>
	/// <param name="archive">The package.</param>
	/// <param name="name">The entry's name.</param>
	/// <param name="level">The entry's compression.</param>
	/// <param name="write">Writes the entry's bytes.</param>
	private static void WriteEntry(ZipArchive archive, string name, CompressionLevel level, Action<Stream> write)
	{
		var entry = archive.CreateEntry(name, level);

		using var output = entry.Open();

		write(output);
	}

	/// <summary>Writes a builder's records to a stream once they reach <see cref="FlushBytes"/>.</summary>
	/// <param name="output">The stream.</param>
	/// <param name="builder">The records gathered.</param>
	/// <returns>The builder to go on with: the same, or a new one once its records are written.</returns>
	private static BiffBuilder Flush(Stream output, BiffBuilder builder)
	{
		if (builder.Length < FlushBytes)
		{
			return builder;
		}

		Write(output, builder.ToArray());

		return new BiffBuilder();
	}

	/// <summary>Writes bytes to a stream.</summary>
	/// <param name="output">The stream.</param>
	/// <param name="bytes">The bytes.</param>
	private static void Write(Stream output, byte[] bytes) => output.Write(bytes, 0, bytes.Length);

	/// <summary>The relationship id of a workbook part's relationship: <c>rId1</c> for the first.</summary>
	/// <param name="index">The relationship's index, from 0.</param>
	/// <returns>The id.</returns>
	private static string RelationshipId(int index) => $"rId{Number(index + 1)}";

	/// <summary>Whether a value makes a cell: anything but <see langword="null"/> and the empty string.</summary>
	/// <param name="value">The value.</param>
	/// <returns>Whether it has a cell.</returns>
	private static bool HasValue(object? value) => value is not (null or string { Length: 0 });

	/// <summary>Whether a row has a cell.</summary>
	/// <param name="row">The row.</param>
	/// <returns>Whether any of its values makes a cell.</returns>
	private static bool HasCells(object?[] row) => row.Any(HasValue);

	/// <summary>A row's first and last columns with a cell, from 0.</summary>
	/// <param name="row">The row, which has a cell.</param>
	/// <returns>The columns.</returns>
	private static (int First, int Last) Span(object?[] row) => (Array.FindIndex(row, HasValue), Array.FindLastIndex(row, HasValue));

	/// <summary>The block of a sheet's cells: its first and last rows and columns, from 0, or -1 for each without a cell.</summary>
	/// <param name="rows">The rows.</param>
	/// <returns>The block.</returns>
	private static (int FirstRow, int LastRow, int FirstColumn, int LastColumn) Extent(IReadOnlyList<object?[]> rows)
	{
		var (firstRow, lastRow, firstColumn, lastColumn) = (-1, -1, int.MaxValue, -1);
		for (var r = 0; r < rows.Count; r++)
		{
			if (!HasCells(rows[r]))
			{
				continue;
			}

			var (first, last) = Span(rows[r]);
			firstRow = firstRow < 0 ? r : firstRow;
			lastRow = r;
			firstColumn = Math.Min(firstColumn, first);
			lastColumn = Math.Max(lastColumn, last);
		}

		return (firstRow, lastRow, lastRow < 0 ? -1 : firstColumn, lastColumn);
	}

	/// <summary>A number's digits, in the invariant culture.</summary>
	/// <param name="value">The number.</param>
	/// <returns>Its digits.</returns>
	private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>A worksheet <see cref="ExcelBinaryWorkbook"/> writes.</summary>
/// <param name="Name">The sheet's name.</param>
/// <param name="Rows">
/// The rows, from row 1. Value i is column i: a <see cref="string"/>, a <see cref="double"/>, a <see cref="bool"/>, a
/// <see cref="BinaryFormula"/>, or <see langword="null"/> or an empty string for no cell.
/// </param>
/// <param name="Style">Each cell's format, by its row's index (from 0, the header's) and its column: an index into <see cref="BinaryStyles.CellFormats"/>.</param>
internal sealed record BinarySheet(string Name, IReadOnlyList<object?[]> Rows, Func<int, int, int> Style);

/// <summary>The number formats and cell formats of a workbook <see cref="ExcelBinaryWorkbook"/> writes.</summary>
/// <param name="Formats">The custom number formats, each id (164 on) and code, in order.</param>
/// <param name="CellFormats">Each cell format's number format id, in order: the first, General's (0), is the cells' default.</param>
internal sealed record BinaryStyles(IReadOnlyList<(int Id, string Code)> Formats, IReadOnlyList<int> CellFormats);

/// <summary>
/// A formula cell <see cref="ExcelBinaryWorkbook"/> writes: its saved number and its tokens in each layout; a shared group's
/// anchor also gives the group's block and formula, which its record after the anchor holds.
/// </summary>
/// <param name="Value">The saved number.</param>
/// <param name="Tokens">The cell's own tokens in a layout: its formula, or a shared group's cell's <c>PtgExp</c> to the anchor.</param>
/// <param name="InGroup">Whether the cell is a shared group's, its tokens a <c>PtgExp</c>: an <c>.xls</c>'s <c>Formula</c> then has <c>fShrFmla</c>.</param>
/// <param name="GroupRange">The block of the group whose anchor this cell is, such as <c>N2:N65536</c>, or <see langword="null"/>.</param>
/// <param name="Group">The group's formula in a layout, its relative references as offsets from the anchor, for an anchor; else <see langword="null"/>.</param>
internal sealed record BinaryFormula(
	double Value, Func<FormulaLayout, FormulaBuilder> Tokens, bool InGroup = false, string? GroupRange = null, Func<FormulaLayout, FormulaBuilder>? Group = null);
