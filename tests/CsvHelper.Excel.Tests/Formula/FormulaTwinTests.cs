using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;

namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// The decompiler over Excel's own bytes (step 15a's review, risk 4): every formula of the corpus's Excel <c>.xlsb</c> and
/// <c>.xls</c> files, read from its records by this test's own minimal walk (the scanners give no tokens until step 15b),
/// rendered with the workbook's context, and compared with its <c>.xlsx</c> twin's stored text, read through
/// <c>FormulaText</c>. A shared group renders at each of its cells as a shared formula, an array group at its anchor; an
/// array's other cells and a data table's read values, as the <c>.xlsx</c>'s do. An <c>.xls</c>'s listed differences
/// (recommendation 36: structured references held as ranges, <c>LET</c> and <c>LAMBDA</c> held as <c>#VALUE!</c>) are
/// pinned as the file holds them.
/// </summary>
public class FormulaTwinTests
{
	/// <summary>The corpus's Excel workbooks with formulas, each saved as <c>.xlsx</c>, <c>.xlsb</c> and <c>.xls</c>.</summary>
	public static IEnumerable<object[]> Workbooks => new[] { "text", "fill", "typed", "typed-1904", "messy", "errors" }.Select(w => new object[] { w });

	/// <summary>The <c>.xls</c> formulas whose text the file holds otherwise than its twin: each cell, and the file's text.</summary>
	private static readonly Dictionary<string, string> XlsDifferences = new()
	{
		["text!Text!B25"] = "#VALUE!",
		["text!Text!B26"] = "#VALUE!",
		["text!Text!B36"] = "SUM(Data!$D$2:$D$4)",
		["text!Text!B37"] = "SUM(Data!$D$2:$E$4)",
		["text!Text!B38"] = "COUNTA(Data!$D$1:$F$1)",
		["text!Text!B39"] = "ROWS(Data!$D$1:$F$4)",
		["text!Text!B62"] = "#REF!",
		["text!Data!F2"] = "Data!$D2*Data!$E2",
		["text!Data!F3"] = "Data!$D3*Data!$E3",
		["text!Data!F4"] = "Data!$D4*Data!$E4",
		["typed!Formulas!D21"] = "Formulas!$B21*Formulas!$C21",
		["typed!Formulas!D22"] = "Formulas!$B22*Formulas!$C22",
		["typed!Formulas!D23"] = "Formulas!$B23*Formulas!$C23",
		["typed!Formulas!F21"] = "SUM(Formulas!$D$21:$D$23)",
		["typed-1904!Formulas!D21"] = "Formulas!$B21*Formulas!$C21",
		["typed-1904!Formulas!D22"] = "Formulas!$B22*Formulas!$C22",
		["typed-1904!Formulas!D23"] = "Formulas!$B23*Formulas!$C23",
		["typed-1904!Formulas!F21"] = "SUM(Formulas!$D$21:$D$23)",
		["messy!Tables!B5"] = "SUBTOTAL(109,B2:B4)",
		["messy!name TableRef"] = "Tables!$B$2:$B$4",
		["errors!Errors!E4"] = "#VALUE!",
	};

	[Theory]
	[MemberData(nameof(Workbooks))]
	public async Task RendersEveryXlsbFormulaAsItsTwinStoresIt(string workbook)
	{
		var file = $"excel/{workbook}.xlsb";
		using var source = await XlsbPackage.OpenFileAsync(file, false);
		using var zip = new ZipArchive(new MemoryStream(File.ReadAllBytes(CorpusFiles.PathOf(file))));
		var tables = new List<FormulaTable>();
		foreach (var table in source.Sheets.SelectMany(s => s.Tables))
		{
			tables.Add(new FormulaTable(TableId(zip, table.Name), table.Name, table.Columns));
		}

		var names = source.Workbook.Names.Select(n => new FormulaName(n.Name, Scope(n.Scope))).ToList();
		var decompiler = new FormulaDecompiler(new FormulaContext(FormulaLayout.Biff12, source.Workbook.SheetNames, names, source.Workbook.Externs, tables));
		var twin = CorpusFiles.Read($"excel/{workbook}.xlsx", out _, ExcelFormulas.FormulaText);
		var rendered = 0;
		foreach (var sheet in source.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet && s.PartName is not null))
		{
			var index = IndexOf(source.Workbook.SheetNames, sheet.Name);
			var cells = new List<(int Row, int Column, byte[] Tokens, byte[] Extra)>();
			var groups = new Dictionary<(int, int), (bool Array, byte[] Tokens, byte[] Extra)>();
			var row = 0;
			foreach (var (type, body) in Records12(Read(zip, sheet.PartName!)))
			{
				if (type == 0)
				{
					row = (int)BinaryPrimitives.ReadUInt32LittleEndian(body);
				}
				else if (type is >= 8 and <= 11)
				{
					// BrtFmlaString, Num, Bool, Error: the cell, the value, grbitFlags, then the formula.
					var value = type switch
					{
						8 => 4 + (2 * (int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(8))),
						9 => 8,
						_ => 1,
					};

					Assert.True(ParsedFormula.TryRead(body.AsSpan(8 + value + 2), FormulaLayout.Biff12, out var tokens, out var extra, out _, out var error), error);
					cells.Add((row, (int)BinaryPrimitives.ReadUInt32LittleEndian(body), tokens.ToArray(), extra.ToArray()));
				}
				else if (type is 426 or 427)
				{
					// BrtArrFmla (its block, a flags byte, the formula) or BrtShrFmla (its block, the formula), after its anchor.
					Assert.True(ParsedFormula.TryRead(body.AsSpan(type == 426 ? 17 : 16), FormulaLayout.Biff12, out var tokens, out var extra, out _, out var error), error);
					groups[(cells[cells.Count - 1].Row, cells[cells.Count - 1].Column)] = (type == 426, tokens.ToArray(), extra.ToArray());
				}
			}

			foreach (var (cellRow, column, tokens, extra) in cells)
			{
				var text = Render(decompiler, groups, index, cellRow, column, tokens, extra, FormulaLayout.Biff12);
				if (text is not null)
				{
					Assert.Equal(Twin(twin, sheet.Name, cellRow, column), text);
					rendered++;
				}
			}
		}

		Assert.True(rendered >= 10, rendered.ToString());
		CompareNames(workbook, source.Workbook.Names.Select(n => (n.Name, Scope(n.Scope), decompiler.Render(n.Formula, n.Extra, FormulaPlace.Name(Scope(n.Scope))))), source.Workbook.SheetNames, false);
	}

	[Theory]
	[MemberData(nameof(Workbooks))]
	public async Task RendersEveryXlsFormulaAsItsTwinStoresItButTheListedDifferences(string workbook)
	{
		var file = $"excel/{workbook}.xls";
		using var source = await XlsBook.OpenFileAsync(file, false);
		var names = source.Workbook.Names.Select(n => new FormulaName(n.Name, n.Scope - 1)).ToList();
		var decompiler = new FormulaDecompiler(new FormulaContext(FormulaLayout.Biff8, source.Workbook.SheetNames, names, source.Workbook.Externs));
		var twin = CorpusFiles.Read($"excel/{workbook}.xlsx", out _, ExcelFormulas.FormulaText);
		var substreams = source.Sheets.Where(s => s.StreamOffset >= 0).ToDictionary(s => s.StreamOffset, s => s.Name);
		var records = XlsBook.Records(await XlsBook.WorkbookStreamAsync(file)).ToList();
		var cells = new List<(string Sheet, int Row, int Column, byte[] Tokens, byte[] Extra)>();
		var groups = new Dictionary<(int, int), (bool Array, byte[] Tokens, byte[] Extra)>();
		var groupsOf = new Dictionary<string, Dictionary<(int, int), (bool Array, byte[] Tokens, byte[] Extra)>>();
		string? sheet = null;
		foreach (var (offset, type, body) in records)
		{
			if (type == 0x0809 && substreams.TryGetValue(offset, out var named))
			{
				sheet = named;
				groupsOf[sheet] = groups = new();
			}
			else if (type == 0x0006 && sheet is not null)
			{
				// Formula: the cell, the value, grbit, chn, then the formula.
				Assert.True(ParsedFormula.TryRead(body.AsSpan(20), FormulaLayout.Biff8, out var tokens, out var extra, out _, out var error), error);
				cells.Add((sheet, BinaryPrimitives.ReadUInt16LittleEndian(body), BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2)), tokens.ToArray(), extra.ToArray()));
			}
			else if (type is 0x04BC or 0x0221 && sheet is not null)
			{
				// ShrFmla (its block, a reserved byte, cUse, the formula) or Array (its block, flags, 4 unused, the formula).
				Assert.True(ParsedFormula.TryRead(body.AsSpan(type == 0x04BC ? 8 : 12), FormulaLayout.Biff8, out var tokens, out var extra, out _, out var error), error);
				groups[(cells[cells.Count - 1].Row, cells[cells.Count - 1].Column)] = (type == 0x0221, tokens.ToArray(), extra.ToArray());
			}
		}

		var rendered = 0;
		foreach (var (cellSheet, row, column, tokens, extra) in cells)
		{
			var text = Render(decompiler, groupsOf[cellSheet], IndexOf(source.Workbook.SheetNames, cellSheet), row, column, tokens, extra, FormulaLayout.Biff8);
			if (text is not null)
			{
				var key = $"{workbook}!{cellSheet}!{CellReference.ColumnName(column)}{row + 1}";
				Assert.Equal(XlsDifferences.TryGetValue(key, out var listed) ? listed : Twin(twin, cellSheet, row, column), text);
				rendered++;
			}
		}

		Assert.True(rendered >= 10, rendered.ToString());
		CompareNames(workbook, source.Workbook.Names.Select(n => (n.Name, n.Scope - 1, decompiler.Render(n.Formula, n.Extra, FormulaPlace.Name(n.Scope - 1)))), source.Workbook.SheetNames, true);
	}

	/// <summary>Renders a cell's formula: its own tokens, or its group's at it, or nothing for an array's other cells and a data table's.</summary>
	/// <param name="decompiler">The decompiler.</param>
	/// <param name="groups">The sheet's groups by anchor.</param>
	/// <param name="sheet">The sheet's index among the workbook's.</param>
	/// <param name="row">The cell's row.</param>
	/// <param name="column">The cell's column.</param>
	/// <param name="tokens">The cell's tokens.</param>
	/// <param name="extra">The cell's extra data.</param>
	/// <param name="layout">The layout.</param>
	/// <returns>The text, or <see langword="null"/> for a cell an <c>.xlsx</c> holds a value in.</returns>
	private static string? Render(FormulaDecompiler decompiler, Dictionary<(int, int), (bool Array, byte[] Tokens, byte[] Extra)> groups, int sheet, int row, int column, byte[] tokens, byte[] extra, FormulaLayout layout)
	{
		var text = decompiler.Render(tokens, extra, FormulaPlace.Cell(sheet, row, column));
		if (ParsedFormula.TryReadAnchor(tokens, extra, layout, out var table, out var anchorRow, out var anchorColumn))
		{
			if (table)
			{
				return null;
			}

			Assert.True(groups.TryGetValue((anchorRow, anchorColumn), out var group), $"no group at {anchorRow}, {anchorColumn}");
			if (group.Array && (anchorRow != row || anchorColumn != column))
			{
				return null;
			}

			text = decompiler.Render(group.Tokens, group.Extra, group.Array ? FormulaPlace.Cell(sheet, row, column) : FormulaPlace.Shared(sheet, row, column));
		}

		Assert.True(text is not null, decompiler.Error);

		return text;
	}

	/// <summary>A cell's text in the twin, without <c>=</c>.</summary>
	/// <param name="twin">The twin's cells, read with <c>FormulaText</c>.</param>
	/// <param name="sheet">The sheet.</param>
	/// <param name="row">The 0-based row.</param>
	/// <param name="column">The 0-based column.</param>
	/// <returns>The formula's text.</returns>
	private static string Twin(SheetCells twin, string sheet, int row, int column)
	{
		var text = twin[sheet][(row + 1, column)].Text;
		Assert.StartsWith("=", text);

		return text.Substring(1);
	}

	/// <summary>Compares the names whose formulas render with the twin's defined names of the same name and scope.</summary>
	/// <param name="workbook">The workbook.</param>
	/// <param name="names">Each name, its scope and its rendering.</param>
	/// <param name="sheets">The workbook's sheets.</param>
	/// <param name="xls">Whether the names are an <c>.xls</c>'s, whose listed differences hold.</param>
	private static void CompareNames(string workbook, IEnumerable<(string Name, int Scope, string? Text)> names, IReadOnlyList<string> sheets, bool xls)
	{
		using var twin = CorpusFiles.OpenSource($"excel/{workbook}.xlsx");
		var defined = twin.DefinedNames.ToDictionary(n => (Plain(n.Name), n.LocalSheetId is { } id ? twin.Sheets[id].Name : null), n => n.Text);
		foreach (var (name, scope, text) in names)
		{
			if (defined.TryGetValue((Plain(name), scope < 0 ? null : sheets[scope]), out var expected))
			{
				Assert.Equal(xls && XlsDifferences.TryGetValue($"{workbook}!name {name}", out var listed) ? listed : expected, text);
			}
		}
	}

	/// <summary>A name without the built-in names' <c>_xlnm.</c>.</summary>
	/// <param name="name">The name.</param>
	/// <returns>The plain name.</returns>
	private static string Plain(string name) => name.StartsWith("_xlnm.", StringComparison.Ordinal) ? name.Substring(6) : name;

	/// <summary>A BIFF12 name's scope as a sheet's index, or -1 for the workbook's.</summary>
	/// <param name="scope">The stored scope.</param>
	/// <returns>The index.</returns>
	private static int Scope(uint scope) => scope == Biff12Name.WorkbookScope ? -1 : (int)scope;

	/// <summary>A sheet's index among the workbook's sheets.</summary>
	/// <param name="sheets">The sheets.</param>
	/// <param name="name">The sheet's name.</param>
	/// <returns>The index.</returns>
	private static int IndexOf(IReadOnlyList<string> sheets, string name) => sheets.ToList().IndexOf(name);

	/// <summary>A table's id (<c>BrtBeginList.idList</c>, body offset 20), found by its display name in the package's table parts.</summary>
	/// <param name="zip">The package.</param>
	/// <param name="name">The table's display name.</param>
	/// <returns>The id.</returns>
	private static uint TableId(ZipArchive zip, string name)
	{
		foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("xl/tables/", StringComparison.Ordinal)))
		{
			foreach (var (type, body) in Records12(Read(zip, entry.FullName)).Where(r => r.Type == 343))
			{
				// rfxList 16, lt 4, idList 4, crwHeader 4, crwTotals 4, flags 4, six formats 24, dwConnID 4: then stName, stDisplayName.
				var at = 64;
				var count = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at));
				at += 4 + (count == uint.MaxValue ? 0 : 2 * (int)count);
				var display = Encoding.Unicode.GetString(body, at + 4, 2 * (int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(at)));
				if (display == name)
				{
					return BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(20));
				}
			}
		}

		throw new InvalidOperationException($"No table part names {name}.");
	}

	/// <summary>A package part's bytes.</summary>
	/// <param name="zip">The package.</param>
	/// <param name="part">The part's name.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Read(ZipArchive zip, string part)
	{
		using var stream = zip.GetEntry(part.TrimStart('/'))!.Open();
		using var memory = new MemoryStream();
		stream.CopyTo(memory);

		return memory.ToArray();
	}

	/// <summary>A BIFF12 part's records: a type of 1 or 2 bytes, a size of 1 to 4, then the body.</summary>
	/// <param name="part">The part's bytes.</param>
	/// <returns>Each record's type and body.</returns>
	private static IEnumerable<(int Type, byte[] Body)> Records12(byte[] part)
	{
		var at = 0;
		while (at < part.Length)
		{
			var type = (int)part[at++];
			if ((type & 0x80) != 0)
			{
				type = (type & 0x7F) | (part[at++] << 7);
			}

			var size = 0;
			for (var i = 0; i < 4; i++)
			{
				var b = part[at++];
				size |= (b & 0x7F) << (7 * i);
				if ((b & 0x80) == 0)
				{
					break;
				}
			}

			yield return (type, part.AsSpan(at, size).ToArray());
			at += size;
		}
	}
}
