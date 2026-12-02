using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace CsvHelper.Excel.Tests.Sheet.Assembler;

/// <summary>What a cell of a <see cref="SheetSpec"/> holds, as every format can store it.</summary>
internal enum SpecKind : byte
{
	/// <summary>A number, its text as stored; its kind is its style's (<see cref="StyleTable.NumberKind"/>).</summary>
	Number = 1,

	/// <summary>Text stored in the cell: an inline string in <c>.xlsx</c>.</summary>
	Text = 2,

	/// <summary>A shared string, by its index.</summary>
	Shared = 3,

	/// <summary>A boolean, <c>1</c> or <c>0</c>.</summary>
	Bool = 4,

	/// <summary>An error value, such as <c>#N/A</c>.</summary>
	Error = 5,

	/// <summary>No value: a cell with only a style.</summary>
	Empty = 6,
}

/// <summary>A cell of a <see cref="SheetSpec"/>: its column, what it holds, and its style.</summary>
/// <param name="Column">The column, from 0.</param>
/// <param name="Kind">What it holds.</param>
/// <param name="Value">Its value as text: a number's, a text, a shared string's index, <c>1</c> or <c>0</c>, an error; empty for none.</param>
/// <param name="Style">Its style: an index among the workbook's cell formats.</param>
internal sealed record SpecCell(int Column, SpecKind Kind, string Value, int Style)
{
	/// <summary>The cell's formula, whose saved value is <see cref="Value"/>, a number's (Phase 10's recommendation 35); <see langword="null"/> for none.</summary>
	public SpecFormula? Formula { get; init; }
}

/// <summary>
/// A cell's formula in a <see cref="SheetSpec"/> (Phase 10's step 15b, recommendation 35), as every format can store it: a
/// small subset of formulas (whole numbers and cells' references joined by <c>+</c>: <c>PtgInt</c>, <c>PtgRef</c>,
/// <c>PtgRefN</c> and <c>PtgAdd</c>), alone or as a shared group, so that formulas as text are placed alike in every format.
/// The <c>.xlsx</c> holds the text (<c>f</c>, a group's <c>t="shared"</c> with its <c>ref</c> and <c>si</c>); BIFF12 and BIFF8
/// hold the tokens (<see cref="SpecFormulas"/>), a group's member a <c>PtgExp</c> to its anchor, whose group record
/// (<c>BrtShrFmla</c>, <c>ShrFmla</c>) follows it; the fake format, which reads no formula, holds the saved value.
/// </summary>
/// <param name="Text">The formula as an <c>.xlsx</c> holds it, without <c>=</c>; empty for a group's member, which the <c>.xlsx</c> moves from its anchor's.</param>
/// <param name="Group">The shared group's index (<c>si</c>), or -1 for the cell's own formula.</param>
/// <param name="Range">The group's block at its anchor (<c>ref</c>), such as <c>D1:D10</c>; <see langword="null"/> for a member and an own formula.</param>
/// <param name="Anchor">The group's anchor, such as <c>D1</c>, which a member's <c>PtgExp</c> points at; <see langword="null"/> for an own formula.</param>
internal sealed record SpecFormula(string Text, int Group = -1, string? Range = null, string? Anchor = null);

/// <summary>A row of a <see cref="SheetSpec"/>: its number, its cells in order, and what hides it.</summary>
/// <param name="Number">The row's number, from 1 (or any, for an error).</param>
/// <param name="Cells">The cells, in the order the file holds them.</param>
internal sealed record SpecRow(long Number, IReadOnlyList<SpecCell> Cells)
{
	/// <summary>Whether the row's hidden flag is set.</summary>
	public bool Hidden { get; init; }

	/// <summary>The row's custom height in points (0, or at least a hundredth), or <see langword="null"/> for the default; 0 hides it in every format.</summary>
	public double? Height { get; init; }

	/// <summary>The row with its hidden flag set.</summary>
	/// <returns>The row.</returns>
	public SpecRow Hide() => this with { Hidden = true };

	/// <summary>The row with a custom height.</summary>
	/// <param name="height">The height in points.</param>
	/// <returns>The row.</returns>
	public SpecRow Tall(double height) => this with { Height = height };
}

/// <summary>A column record of a <see cref="SheetSpec"/>: the columns it covers, its hidden flag and its width.</summary>
/// <param name="First">The first column, from 0.</param>
/// <param name="Last">The last column, from 0: past the grid's last, it is clamped.</param>
/// <param name="Hidden">Whether its hidden flag is set.</param>
/// <param name="Width">Its width in characters (0, or at least a hundredth): 0 hides the columns.</param>
internal sealed record SpecColumn(int First, int Last, bool Hidden, double Width);

/// <summary>
/// A sheet described in a form that every format stores (Phase 10's recommendation 30): its rows (number, hidden flag,
/// height) and their cells (column, kind, value, style), its column records (columns, hidden flag, width), its defaults
/// (whether the rows it lacks are hidden, whether the columns no record covers are, and a default width in characters of
/// 0, which hides nothing), its merged ranges, and whether the fake format marks the rows' start. Emitters write it as an <c>.xlsx</c> worksheet part (<see cref="Xml"/>)
/// and as the test-only fake format (<see cref="Fake"/>); Phase 10's steps 11 and 13 add BIFF12 and BIFF8 beside them.
/// </summary>
/// <param name="Rows">The rows, in the order the file holds them.</param>
internal sealed record SheetSpec(IReadOnlyList<SpecRow> Rows)
{
	/// <summary>The column records, before the rows, in order: a later one decides the columns it covers.</summary>
	public IReadOnlyList<SpecColumn> Columns { get; init; } = [];

	/// <summary>The merged ranges, after the rows, such as <c>A1:B2</c>.</summary>
	public IReadOnlyList<string> Merged { get; init; } = [];

	/// <summary>Whether the rows the file lacks are hidden: <c>zeroHeight</c>, the binary formats' default <c>fDyZero</c>.</summary>
	public bool MissingRowsHidden { get; init; }

	/// <summary>Whether the columns no column record covers are hidden: a default width of 0 (<c>defaultColWidth</c>, <c>dxGCol</c>, <c>DxGCol</c>).</summary>
	public bool UncoveredColumnsHidden { get; init; }

	/// <summary>Whether the default width in characters is 0 (<c>baseColWidth</c>, <c>cchDefColWidth</c>, <c>DefColWidth</c>), which hides nothing.</summary>
	public bool CharWidthZero { get; init; }

	/// <summary>Whether a cell has a formula (<see cref="SpecCell.Formula"/>): the fake format then holds no reading of formulas as text.</summary>
	public bool HasFormulas => Rows.Any(r => r.Cells.Any(c => c.Formula is not null));

	/// <summary>
	/// Whether the fake format writes its rows' start record, as BIFF12 writes <c>BrtBeginSheetData</c> and BIFF8, which has
	/// none, <c>Dimensions</c>, which Excel writes before a sheet's rows; without it, the first row or the rows' end begins the
	/// rows (<see cref="RowAssembler.StartRow"/>, <see cref="RowAssembler.End"/>).
	/// Without it and without rows, the <c>.xlsx</c> part has no <c>sheetData</c>, as the two then begin the rows alike.
	/// </summary>
	public bool RowsStart { get; init; } = true;

	/// <summary>The sheet with column records.</summary>
	/// <param name="columns">The records.</param>
	/// <returns>The sheet.</returns>
	public SheetSpec WithColumns(params SpecColumn[] columns) => this with { Columns = columns };

	/// <summary>The sheet with merged ranges.</summary>
	/// <param name="ranges">The ranges' references.</param>
	/// <returns>The sheet.</returns>
	public SheetSpec WithMerged(params string[] ranges) => this with { Merged = ranges };

	/// <summary>The sheet as an <c>.xlsx</c> worksheet part, as Excel writes one around its rows (<see cref="Sheets.Worksheet(string, string, string)"/>).</summary>
	/// <returns>The part's XML.</returns>
	public string Xml()
	{
		CheckExpressible();
		var format = new StringBuilder();
		if (MissingRowsHidden)
		{
			format.Append(" zeroHeight=\"1\"");
		}

		if (UncoveredColumnsHidden)
		{
			format.Append(" defaultColWidth=\"0\"");
		}

		if (CharWidthZero)
		{
			format.Append(" baseColWidth=\"0\"");
		}

		var cols = string.Concat(Columns.Select(c =>
			$"<col min=\"{c.First + 1}\" max=\"{c.Last + 1}\" width=\"{Text(c.Width)}\"{(c.Hidden ? " hidden=\"1\"" : "")} customWidth=\"1\"/>"));
		var rows = new StringBuilder();
		foreach (var row in Rows)
		{
			rows.Append("<row r=\"").Append(row.Number.ToString(CultureInfo.InvariantCulture)).Append('"');
			if (row.Hidden)
			{
				rows.Append(" hidden=\"1\"");
			}

			if (row.Height is { } height)
			{
				rows.Append(" ht=\"").Append(Text(height)).Append("\" customHeight=\"1\"");
			}

			rows.Append('>');
			foreach (var cell in row.Cells)
			{
				rows.Append(CellXml(row.Number, cell));
			}

			rows.Append("</row>");
		}

		var xml = Sheets.Worksheet(format.ToString().Trim(), cols, rows.ToString());
		var merges = Merged.Count == 0 ? "" : MergedScannerTests.Merges([.. Merged]);
		if (!RowsStart && Rows.Count == 0)
		{
			// No rows' start: in .xlsx, no sheetData, whose start tag would begin the rows (and end a fill a held record fills).
			// The merges go where they would follow it.
			return xml.Replace("<sheetData></sheetData>", "").Replace("<pageMargins", merges + "<pageMargins");
		}

		return xml.Replace("</sheetData>", "</sheetData>" + merges);
	}

	/// <summary>The sheet in the fake format (<see cref="FakeFormat"/>): its defaults, its column records, the rows and cells, and the merged ranges.</summary>
	/// <returns>The part's bytes.</returns>
	public byte[] Fake()
	{
		CheckExpressible();
		var output = new MemoryStream();
		var flags = (MissingRowsHidden ? FakeFormat.MissingRowsHidden : 0) | (UncoveredColumnsHidden ? FakeFormat.UncoveredColumnsHidden : 0) |
			(CharWidthZero ? FakeFormat.CharWidthZero : 0);
		FakeFormat.Write(output, FakeFormat.Format, [(byte)flags]);
		foreach (var column in Columns)
		{
			var body = new byte[13];
			BinaryPrimitives.WriteInt32LittleEndian(body, column.First);
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4), column.Last);
			body[8] = column.Hidden ? (byte)1 : (byte)0;
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(9), (int)Math.Round(column.Width * 100));
			FakeFormat.Write(output, FakeFormat.Column, body);
		}

		if (RowsStart)
		{
			FakeFormat.Write(output, FakeFormat.BeginRows, []);
		}

		foreach (var row in Rows)
		{
			var body = new byte[9];
			BinaryPrimitives.WriteInt32LittleEndian(body, checked((int)row.Number));
			body[4] = row.Hidden ? (byte)1 : (byte)0;
			BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(5), row.Height is { } height ? (int)Math.Round(height * 100) : -1);
			FakeFormat.Write(output, FakeFormat.Row, body);
			foreach (var cell in row.Cells)
			{
				var value = cell.Kind == SpecKind.Shared ? IndexBytes(cell.Value, row.Number, cell) : Encoding.UTF8.GetBytes(cell.Value);
				var record = new byte[9 + value.Length];
				BinaryPrimitives.WriteInt32LittleEndian(record, cell.Column);
				BinaryPrimitives.WriteInt32LittleEndian(record.AsSpan(4), cell.Style);
				record[8] = (byte)cell.Kind;
				value.CopyTo(record, 9);
				FakeFormat.Write(output, FakeFormat.Cell, record);
			}
		}

		FakeFormat.Write(output, FakeFormat.EndRows, []);
		if (Merged.Count > 0)
		{
			var body = new byte[4 + (16 * Merged.Count)];
			BinaryPrimitives.WriteInt32LittleEndian(body, Merged.Count);
			for (var i = 0; i < Merged.Count; i++)
			{
				var range = ExcelRange.Parse(Merged[i]);
				var at = body.AsSpan(4 + (16 * i));
				BinaryPrimitives.WriteInt32LittleEndian(at, range.FirstRow);
				BinaryPrimitives.WriteInt32LittleEndian(at.Slice(4), range.LastRow);
				BinaryPrimitives.WriteInt32LittleEndian(at.Slice(8), range.FirstColumnIndex);
				BinaryPrimitives.WriteInt32LittleEndian(at.Slice(12), range.LastColumnIndex);
			}

			FakeFormat.Write(output, FakeFormat.Merged, body);
		}

		return output.ToArray();
	}

	/// <inheritdoc/>
	public override string ToString() => Xml();

	/// <summary>A cell as <c>.xlsx</c> writes it: its reference (none past <c>XFD</c>, so that it follows the cell before), style and type, then its value.</summary>
	/// <param name="row">The cell's row.</param>
	/// <param name="cell">The cell.</param>
	/// <returns>The cell's XML.</returns>
	private static string CellXml(long row, SpecCell cell)
	{
		var reference = cell.Column < CellReference.MaxColumns ? $" r=\"{CellReference.ColumnName(cell.Column)}{row.ToString(CultureInfo.InvariantCulture)}\"" : "";
		var style = cell.Style == 0 ? "" : $" s=\"{cell.Style.ToString(CultureInfo.InvariantCulture)}\"";
		var value = Sheets.Escape(cell.Value);
		if (cell.Formula is { } f)
		{
			// The formula, then its saved value, a number's.
			var formula = f.Group < 0 ? $"<f>{Sheets.Escape(f.Text)}</f>"
				: f.Range is not null ? $"<f t=\"shared\" ref=\"{f.Range}\" si=\"{f.Group.ToString(CultureInfo.InvariantCulture)}\">{Sheets.Escape(f.Text)}</f>"
				: $"<f t=\"shared\" si=\"{f.Group.ToString(CultureInfo.InvariantCulture)}\"/>";

			return $"<c{reference}{style}>{formula}<v>{value}</v></c>";
		}

		return cell.Kind switch
		{
			SpecKind.Number => $"<c{reference}{style}><v>{value}</v></c>",
			SpecKind.Text when cell.Value.Length == 0 => $"<c{reference}{style} t=\"inlineStr\"><is><t/></is></c>",
			SpecKind.Text when cell.Value.Trim() != cell.Value => $"<c{reference}{style} t=\"inlineStr\"><is><t xml:space=\"preserve\">{value}</t></is></c>",
			SpecKind.Text => $"<c{reference}{style} t=\"inlineStr\"><is><t>{value}</t></is></c>",
			SpecKind.Shared => $"<c{reference}{style} t=\"s\"><v>{value}</v></c>",
			SpecKind.Bool => $"<c{reference}{style} t=\"b\"><v>{value}</v></c>",
			SpecKind.Error => $"<c{reference}{style} t=\"e\"><v>{value}</v></c>",
			_ => $"<c{reference}{style}/>",
		};
	}

	/// <summary>
	/// A shared string's index as the fake format stores it: 4 bytes, padded so that the cell's record is as long as the
	/// <c>.xlsx</c> cell up to the end of its <c>&lt;/v&gt;</c>, from which <see cref="SheetScanner"/> measures what a string
	/// has beyond its cell: the two then charge the same.
	/// </summary>
	/// <param name="index">The index, as text.</param>
	/// <param name="row">The cell's row.</param>
	/// <param name="cell">The cell.</param>
	/// <returns>The bytes.</returns>
	private static byte[] IndexBytes(string index, long row, SpecCell cell)
	{
		var source = ValueEnd(row, cell);
		var bytes = new byte[Math.Max(4, source - FakeFormat.HeaderSize - 9)];
		BinaryPrimitives.WriteInt32LittleEndian(bytes, int.Parse(index, CultureInfo.InvariantCulture));

		return bytes;
	}

	/// <summary>
	/// The bytes of a cell's <c>.xlsx</c> XML up to the end of its <c>&lt;/v&gt;</c>, from which <see cref="SheetScanner"/>
	/// measures what a shared string has beyond its cell.
	/// </summary>
	/// <param name="row">The cell's row.</param>
	/// <param name="cell">The cell: one with a <c>&lt;v&gt;</c>.</param>
	/// <returns>The bytes.</returns>
	public static int ValueEnd(long row, SpecCell cell)
	{
		var xml = CellXml(row, cell);

		return Encoding.UTF8.GetByteCount(xml.Substring(0, xml.IndexOf("</v>", StringComparison.Ordinal) + "</v>".Length));
	}

	/// <summary>
	/// Checks that the sheet says the same in both formats: heights and widths of 0 or at least a hundredth (the fake format's unit),
	/// so that only 0 hides in both; texts without <c>_xHHHH_</c> escapes or carriage returns, which <c>.xlsx</c> decodes;
	/// and shared strings' indexes that are numbers.
	/// </summary>
	private void CheckExpressible()
	{
		foreach (var row in Rows)
		{
			Assert.True(row.Height is null || HidesAlike(row.Height.Value), $"Row {row.Number}'s height is less than a hundredth: {row.Height}.");
			foreach (var cell in row.Cells)
			{
				Assert.True(cell.Kind != SpecKind.Text || (!cell.Value.Contains("_x") && cell.Value.IndexOf('\r') < 0), $"A text that .xlsx decodes: {cell.Value}.");
				Assert.True(cell.Kind != SpecKind.Shared || int.TryParse(cell.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _), $"A shared string's index that isn't one: {cell.Value}.");
			}
		}

		Assert.All(Columns, c => Assert.True(HidesAlike(c.Width), $"A width less than a hundredth: {c.Width}."));
	}

	/// <summary>Whether a height or width hides in the fake format, in hundredths, as it hides in <c>.xlsx</c>: only at 0.</summary>
	/// <param name="value">The height or width.</param>
	/// <returns>Whether it is 0 in both, or not 0 in both.</returns>
	private static bool HidesAlike(double value) => (value == 0) == (Math.Round(value * 100) == 0);

	/// <summary>A height or width as XML writes it.</summary>
	/// <param name="value">The value.</param>
	/// <returns>Its text.</returns>
	private static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);
}

/// <summary>Builds <see cref="SheetSpec"/>s, with cells named by their references, as the XML tests name them.</summary>
internal static class Spec
{
	/// <summary>A sheet of these rows.</summary>
	/// <param name="rows">The rows, in order.</param>
	/// <returns>The sheet.</returns>
	public static SheetSpec Rows(params SpecRow[] rows) => new(rows);

	/// <summary>A row of these cells.</summary>
	/// <param name="number">The row's number.</param>
	/// <param name="cells">The cells, in order.</param>
	/// <returns>The row.</returns>
	public static SpecRow Row(long number, params SpecCell[] cells) => new(number, cells);

	/// <summary>A row of text cells whose texts are their references, such as <c>B2</c>.</summary>
	/// <param name="number">The row's number.</param>
	/// <param name="columns">The columns' letters, one each, such as <c>ABC</c>.</param>
	/// <returns>The row.</returns>
	public static SpecRow Row(long number, string columns) =>
		new(number, [.. columns.Select(c => T($"{c}{number.ToString(CultureInfo.InvariantCulture)}"))]);

	/// <summary>A text cell.</summary>
	/// <param name="reference">The cell's reference, whose letters give its column.</param>
	/// <param name="text">The text; <see langword="null"/> for the reference itself.</param>
	/// <param name="style">The style.</param>
	/// <returns>The cell.</returns>
	public static SpecCell T(string reference, string? text = null, int style = 0) => new(ColumnOf(reference), SpecKind.Text, text ?? reference, style);

	/// <summary>A number cell.</summary>
	/// <param name="reference">The cell's reference.</param>
	/// <param name="number">The number's text.</param>
	/// <param name="style">The style.</param>
	/// <returns>The cell.</returns>
	public static SpecCell N(string reference, string number, int style = 0) => new(ColumnOf(reference), SpecKind.Number, number, style);

	/// <summary>A shared string cell.</summary>
	/// <param name="reference">The cell's reference.</param>
	/// <param name="index">The string's index.</param>
	/// <param name="style">The style.</param>
	/// <returns>The cell.</returns>
	public static SpecCell S(string reference, int index, int style = 0) => new(ColumnOf(reference), SpecKind.Shared, index.ToString(CultureInfo.InvariantCulture), style);

	/// <summary>A boolean cell.</summary>
	/// <param name="reference">The cell's reference.</param>
	/// <param name="value">The boolean.</param>
	/// <param name="style">The style.</param>
	/// <returns>The cell.</returns>
	public static SpecCell B(string reference, bool value, int style = 0) => new(ColumnOf(reference), SpecKind.Bool, value ? "1" : "0", style);

	/// <summary>An error cell.</summary>
	/// <param name="reference">The cell's reference.</param>
	/// <param name="error">The error, such as <c>#N/A</c>.</param>
	/// <param name="style">The style.</param>
	/// <returns>The cell.</returns>
	public static SpecCell E(string reference, string error, int style = 0) => new(ColumnOf(reference), SpecKind.Error, error, style);

	/// <summary>A cell with a formula of its own (<see cref="SpecFormula"/>), its saved value a number.</summary>
	/// <param name="reference">The cell's reference.</param>
	/// <param name="text">The formula, without <c>=</c>: whole numbers and references joined by <c>+</c>.</param>
	/// <param name="value">The saved value's text.</param>
	/// <param name="style">The style.</param>
	/// <returns>The cell.</returns>
	public static SpecCell F(string reference, string text, string value = "0", int style = 0) => N(reference, value, style) with { Formula = new(text) };

	/// <summary>A shared group's anchor: its formula, and the group's block.</summary>
	/// <param name="reference">The cell's reference.</param>
	/// <param name="text">The formula, without <c>=</c>, as the anchor holds it.</param>
	/// <param name="group">The group's index (<c>si</c>).</param>
	/// <param name="range">The group's block, which starts at the cell.</param>
	/// <param name="value">The saved value's text.</param>
	/// <returns>The cell.</returns>
	public static SpecCell Anchor(string reference, string text, int group, string range, string value = "0") =>
		N(reference, value) with { Formula = new(text, group, range, reference) };

	/// <summary>A shared group's member, whose formula is its anchor's moved to it.</summary>
	/// <param name="reference">The cell's reference.</param>
	/// <param name="group">The group's index (<c>si</c>).</param>
	/// <param name="anchor">The group's anchor's reference.</param>
	/// <param name="value">The saved value's text.</param>
	/// <returns>The cell.</returns>
	public static SpecCell Member(string reference, int group, string anchor, string value = "0") => N(reference, value) with { Formula = new("", group, null, anchor) };

	/// <summary>A cell without a value.</summary>
	/// <param name="reference">The cell's reference.</param>
	/// <param name="style">The style.</param>
	/// <returns>The cell.</returns>
	public static SpecCell Blank(string reference, int style = 1) => new(ColumnOf(reference), SpecKind.Empty, "", style);

	/// <summary>A column record over columns by their letters.</summary>
	/// <param name="first">The first column's letters.</param>
	/// <param name="last">The last column's letters.</param>
	/// <param name="hidden">Whether its hidden flag is set.</param>
	/// <param name="width">Its width: 0 hides.</param>
	/// <returns>The record.</returns>
	public static SpecColumn Col(string first, string last, bool hidden = false, double width = 9) => new(ColumnOf(first), ColumnOf(last), hidden, width);

	/// <summary>The column of a reference's letters, such as 1 for <c>B2</c> or <c>B</c>.</summary>
	/// <param name="reference">The reference.</param>
	/// <returns>The column, from 0.</returns>
	public static int ColumnOf(string reference)
	{
		var letters = string.Concat(reference.TakeWhile(char.IsLetter));
		Assert.True(CellReference.TryParse(Encoding.ASCII.GetBytes(letters + "1"), out var column, out _), $"{reference} has no column.");

		return column;
	}
}
