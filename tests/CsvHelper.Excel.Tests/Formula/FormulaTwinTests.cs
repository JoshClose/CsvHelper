using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;

namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// The decompiler over Excel's own bytes (step 15a's review, risk 4): every formula of the corpus's Excel <c>.xlsb</c> and
/// <c>.xls</c> files, read from its records by this test's own minimal walk, apart from the scanners (which read them since
/// step 15b), rendered with the workbook's context as its open makes it (<see cref="XlsbWorkbook.Formulas"/>,
/// <see cref="XlsWorkbook.Formulas"/>; the <c>.xlsb</c> tables' ids checked against this test's own read of the table
/// parts), and compared with its <c>.xlsx</c> twin's stored text, read through <c>FormulaText</c>. A shared group renders at
/// each of its cells as a shared formula, an array group at its anchor; an array's other cells and a data table's read
/// values, as the <c>.xlsx</c>'s do. An <c>.xls</c>'s listed differences (recommendation 36: structured references held as
/// ranges, <c>LET</c> and <c>LAMBDA</c> held as <c>#VALUE!</c>, probe A's relative names wrapping at its grid) are pinned as
/// the file holds them. Probe A (session K1's <c>builtin-names</c>) joined at step 15b: its formulas name built-ins, and
/// another sheet's own names through the workbook's own book.
/// </summary>
public class FormulaTwinTests
{
	/// <summary>The corpus's Excel workbooks with formulas, each saved as <c>.xlsx</c>, <c>.xlsb</c> and <c>.xls</c>.</summary>
	public static IEnumerable<object[]> Workbooks => new[] { "text", "fill", "typed", "typed-1904", "messy", "errors", "builtin-names", "fidelity" }.Select(w => new object[] { w });

	/// <summary>
	/// The <c>.xls</c> formulas whose text the file holds otherwise than its twin: each cell (<c>workbook!Sheet!A1</c>), and
	/// the file's text; the corpus's twin theories list them too (<c>XlsCorpusTests</c>), and the catalog's theory its own
	/// (<see cref="FormulaCatalogTests"/>).
	/// </summary>
	internal static readonly Dictionary<string, string> XlsDifferences = new()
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
		["builtin-names!name Rel_Column"] = "Data!IV:IV",
		["builtin-names!name Rel_Left"] = "Data!IV1",
		["builtin-names!name Rel_Row"] = "Data!65536:65536",
		["builtin-names!name Rel_Up"] = "Data!A65536",
		["builtin-names!name Rel_UpLeft"] = "Data!IV65536",

		// Session K2's catalog: the calls Excel can't save in an .xls, held as #VALUE! (PtgErr 0x0F): LET, LAMBDA (two), MAP,
		// REDUCE, SCAN, MAKEARRAY, BYROW, BYCOL, GROUPBY and PIVOTBY (step 15b; FormulaCatalogTests reads these).
		["catalog!Future!C127"] = "#VALUE!",
		["catalog!Future!C128"] = "#VALUE!",
		["catalog!Future!C136"] = "#VALUE!",
		["catalog!Future!C139"] = "#VALUE!",
		["catalog!Future!C140"] = "#VALUE!",
		["catalog!Future!C141"] = "#VALUE!",
		["catalog!Future!C142"] = "#VALUE!",
		["catalog!Future!C143"] = "#VALUE!",
		["catalog!Future!C145"] = "#VALUE!",
		["catalog!Future!C147"] = "#VALUE!",
		["catalog!Future!C151"] = "#VALUE!",

		// Session K2's fidelity probe: an .xls holds no structured reference, each a reference to the table's cells.
		["fidelity!Lists!P1"] = "ROWS(Lists!$A$2:$M$4)",
		["fidelity!Lists!P2"] = "ROWS(Lists!$A$2:$M$4)",
		["fidelity!Lists!Q2"] = "Lists!$A2",
		["fidelity!Lists!P3"] = "ROWS(Lists!$A$2:$M$4)",
		["fidelity!Lists!Q3"] = "SUM(Lists!$A3:$M3)",
		["fidelity!Lists!P4"] = "SUM(Lists!$A$2:$A$4)",
		["fidelity!Lists!Q4"] = "SUM(Lists!$A4:$B4)",
		["fidelity!Lists!M5"] = "SUBTOTAL(109,M2:M4)",
		["fidelity!Lists!P5"] = "SUM(Lists!$A$5:$M$5)",
		["fidelity!Lists!P6"] = "SUM(Lists!$A$5)",
		["fidelity!Lists!P7"] = "ROWS(Lists!$A$1:$M$1)",
		["fidelity!Lists!P8"] = "COUNTA(Lists!$A$1)",
		["fidelity!Lists!P9"] = "ROWS(Lists!$A$1:$M$5)",
		["fidelity!Lists!P10"] = "ROWS(Lists!$A$1:$A$5)",
		["fidelity!Lists!P11"] = "ROWS(Lists!$A$1:$M$4)",
		["fidelity!Lists!P12"] = "ROWS(Lists!$A$2:$M$5)",
		["fidelity!Lists!P13"] = "SUM(Lists!$A$2:$B$4)",
		["fidelity!Lists!P14"] = "SUM(Lists!$A$2:$A$4)",
		["fidelity!Lists!P15"] = "SUM(Lists!$A$2:$A$4)",
		["fidelity!Lists!P16"] = "SUM(Lists!$A$2:$A$4)",
		["fidelity!Lists!P17"] = "SUM(Lists!$C$2:$C$4)",
		["fidelity!Lists!P18"] = "SUM(Lists!$D$2:$D$4)",
		["fidelity!Lists!P19"] = "SUM(Lists!$E$2:$E$4)",
		["fidelity!Lists!P20"] = "SUM(Lists!$F$2:$F$4)",
		["fidelity!Lists!P21"] = "SUM(Lists!$G$2:$G$4)",
		["fidelity!Lists!P22"] = "SUM(Lists!$H$2:$H$4)",
		["fidelity!Lists!P23"] = "SUM(Lists!$I$2:$I$4)",
		["fidelity!Lists!P24"] = "SUM(Lists!$J$2:$J$4)",
		["fidelity!Lists!P25"] = "SUM(Lists!$K$2:$K$4)",
		["fidelity!Lists!P26"] = "SUM(Lists!$L$2:$L$4)",
		["fidelity!Lists!P27"] = "SUM(Lists!$M$2:$M$4)",
		["fidelity!Other!A1"] = "SUM(Lists!$A$2:$A$4)",
		["fidelity!Other!A2"] = "ROWS(Lists!$A$1:$M$5)",
	};

	[Theory]
	[MemberData(nameof(Workbooks))]
	public async Task RendersEveryXlsbFormulaAsItsTwinStoresIt(string workbook)
	{
		var file = $"excel/{workbook}.xlsb";
		using var source = await XlsbPackage.OpenFileAsync(file, false);
		using var zip = new ZipArchive(new MemoryStream(File.ReadAllBytes(CorpusFiles.PathOf(file))));
		foreach (var table in source.Sheets.SelectMany(s => s.Tables))
		{
			// The open's context reaches each table by the id this test reads from its part.
			Assert.Equal(table.Name, System.Text.Encoding.UTF8.GetString(source.Workbook.Formulas.FindTable(TableId(zip, table.Name))!.Name));
		}

		var decompiler = new FormulaDecompiler(source.Workbook.Formulas);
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
		CompareNames(
			workbook,
			source.Workbook.Names.Select(n => ((n.Flags & Biff12Name.BuiltInFlag) != 0 ? BuiltInNames.FromBiff12(n.Name) : n.Name, Scope(n.Scope), decompiler.Render(n.Formula, n.Extra, FormulaPlace.Name(Scope(n.Scope))))),
			source.Workbook.SheetNames,
			false);
	}

	[Theory]
	[MemberData(nameof(Workbooks))]
	public async Task RendersEveryXlsFormulaAsItsTwinStoresItButTheListedDifferences(string workbook)
	{
		var file = $"excel/{workbook}.xls";
		using var source = await XlsBook.OpenFileAsync(file, false);
		var decompiler = new FormulaDecompiler(source.Workbook.Formulas);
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
	internal static string Twin(SheetCells twin, string sheet, int row, int column)
	{
		var text = twin[sheet][(row + 1, column)].Text;
		Assert.StartsWith("=", text);

		return text.Substring(1);
	}

	/// <summary>
	/// Compares the names whose formulas render with the twin's defined name of the same name and scope, each name as the
	/// <c>.xlsx</c> holds it (a built-in's with <c>_xlnm.</c>), so that a built-in and a plain name of its text are two names
	/// (the <c>_xlnm.</c> follow-up's review, R4) whose texts can't swap unseen (step 15b's review, nit 3).
	/// </summary>
	/// <param name="workbook">The workbook.</param>
	/// <param name="names">Each name as the <c>.xlsx</c> holds it, its scope and its rendering.</param>
	/// <param name="sheets">The workbook's sheets.</param>
	/// <param name="xls">Whether the names are an <c>.xls</c>'s, whose listed differences hold.</param>
	private static void CompareNames(string workbook, IEnumerable<(string Name, int Scope, string? Text)> names, IReadOnlyList<string> sheets, bool xls)
	{
		using var twin = CorpusFiles.OpenSource($"excel/{workbook}.xlsx");
		// By the name as the .xlsx holds it, a built-in's with _xlnm., so that a built-in and a plain name of one text can't
		// swap texts unseen (step 15b's review, nit 3); two of one name and scope throw.
		var defined = twin.DefinedNames.ToDictionary(n => (n.Name, n.LocalSheetId is { } id ? twin.Sheets[id].Name : null), n => n.Text);
		var compared = 0;
		foreach (var (name, scope, text) in names)
		{
			if (!defined.TryGetValue((name, scope < 0 ? null : sheets[scope]), out var expected))
			{
				continue;
			}

			compared++;
			if (xls && XlsDifferences.TryGetValue($"{workbook}!name {name}", out var listed))
			{
				Assert.Equal(listed, text);
			}
			else
			{
				Assert.Equal(expected, text);
			}
		}

		Assert.True(compared > 0 || twin.DefinedNames.Count == 0, workbook);
	}

	/// <summary>A BIFF12 name's scope as a sheet's index, or -1 for the workbook's.</summary>
	/// <param name="scope">The stored scope.</param>
	/// <returns>The index.</returns>
	private static int Scope(uint scope) => scope == Biff12Name.WorkbookScope ? -1 : (int)scope;

	/// <summary>A sheet's index among the workbook's sheets.</summary>
	/// <param name="sheets">The sheets.</param>
	/// <param name="name">The sheet's name.</param>
	/// <returns>The index.</returns>
	internal static int IndexOf(IReadOnlyList<string> sheets, string name) => sheets.ToList().IndexOf(name);

	/// <summary>A table's id (<c>BrtBeginList.idList</c>, body offset 20), found by its display name in the package's table parts.</summary>
	/// <param name="zip">The package.</param>
	/// <param name="name">The table's display name.</param>
	/// <returns>The id.</returns>
	internal static uint TableId(ZipArchive zip, string name)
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
	internal static byte[] Read(ZipArchive zip, string part)
	{
		using var stream = zip.GetEntry(part.TrimStart('/'))!.Open();
		using var memory = new MemoryStream();
		stream.CopyTo(memory);

		return memory.ToArray();
	}

	/// <summary>A BIFF12 part's records: a type of 1 or 2 bytes, a size of 1 to 4, then the body.</summary>
	/// <param name="part">The part's bytes.</param>
	/// <returns>Each record's type and body.</returns>
	internal static IEnumerable<(int Type, byte[] Body)> Records12(byte[] part)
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
