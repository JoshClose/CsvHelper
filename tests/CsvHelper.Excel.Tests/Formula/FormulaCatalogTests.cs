using System.Buffers.Binary;
using System.IO.Compression;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;

namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// The catalog check of step 15b (Phase 10's recommendations 27, 30 and 36): every formula of session K2's function catalog
/// (<c>excel/catalog.xlsx</c>, saved by Excel as <c>.xlsb</c> and <c>.xls</c>; every function of Ftab and the future
/// functions, each in a valid call) read from the binary files' records by <see cref="FormulaTwinTests"/>' walk, rendered
/// with the workbook's context as its open makes it, and compared with the <c>.xlsx</c>'s stored text. Excel's own binary
/// saves are the arbiter of every Ftab entry and of recommendation 29's <c>_xlfn.</c> rule. Every difference and refusal is
/// gathered, not only the first, and grouped by the function the twin's text calls first (or the token the decompiler
/// names). Open question 5 counts the functions or token kinds the decompiler can't match once recommendation 36's listed
/// differences are set aside: more than about ten stops step 15b for the user's word, before decision 22's cut applies (the
/// user's reading, 2026-12-01). K2's commit put the files in the corpus; the theory, which skips itself without them, first
/// found 18 groups, of 14 functions, from two causes and with no refusal: the four future functions Excel 365's
/// <c>.xlsx</c> writes bare (both binaries), now rendered so (<c>FormulaContext.BareFutureFunctions</c>), and the
/// <c>.xls</c>'s 11 calls held as <c>#VALUE!</c>, recommendation 36's listed difference, listed as the file's truth; the user
/// signed it off. Its other expected groups, the <c>.xls</c>'s 24 hidden <c>_xlfn.</c> names, its 93 add-in
/// <c>PtgNameX</c> calls and the <c>.xlsb</c>'s <c>PtgAttrIfError</c>, rendered as the twin from the first.
/// </summary>
public class FormulaCatalogTests
{
	/// <summary>The catalog workbook's name in <c>Files/excel</c>, without its extension.</summary>
	public const string Catalog = "catalog";

	/// <summary>
	/// The <c>.xls</c> catalog's formulas whose text the file holds otherwise than its twin, by <c>Sheet!A1</c>, each with the
	/// file's text: recommendation 36's listed differences, <see cref="FormulaTwinTests.XlsDifferences"/>' of the catalog.
	/// Each is a call of <c>LET</c>, <c>LAMBDA</c> (two), <c>MAP</c>, <c>REDUCE</c>, <c>SCAN</c>, <c>MAKEARRAY</c>,
	/// <c>BYROW</c>, <c>BYCOL</c>, <c>GROUPBY</c> or <c>PIVOTBY</c> (<c>ISOMITTED</c> inside a <c>LAMBDA</c>), which Excel
	/// can't save in an <c>.xls</c> and stores as the error constant <c>#VALUE!</c> (<c>PtgErr</c> 0x0F; COM reads
	/// <c>=#VALUE!</c>): session K2's catalog, as its notes found.
	/// </summary>
	private static readonly Dictionary<string, string> XlsDifferences = FormulaTwinTests.XlsDifferences
		.Where(d => d.Key.StartsWith(Catalog + "!", StringComparison.Ordinal))
		.ToDictionary(d => d.Key.Substring(Catalog.Length + 1), d => d.Value);

	[CatalogTheory]
	[InlineData("xlsb")]
	[InlineData("xls")]
	public async Task RendersEveryCatalogFormulaAsItsTwinStoresIt(string format)
	{
		var twin = CorpusFiles.Read($"excel/{Catalog}.xlsx", out _, ExcelFormulas.FormulaText);
		var results = format == "xlsb" ? await Biff12Async() : await Biff8Async();
		var found = new List<(string Group, string Line)>();
		foreach (var (sheet, row, column, text, error) in results)
		{
			var cell = $"{SheetLocation.Quote(sheet)}!{CellReference.ColumnName(column)}{row + 1}";
			var expected = format == "xls" && XlsDifferences.TryGetValue(cell, out var listed) ? listed : FormulaTwinTests.Twin(twin, sheet, row, column);
			if (text != expected)
			{
				found.Add((error is null ? FirstFunction(expected) : TokenOf(error), $"{cell}: ours {text ?? "refused: " + error}, the .xlsx {expected}"));
			}
		}

		// Any difference fails. Open question 5 counts, in the message, the functions or token kinds not matched once
		// recommendation 36's listed differences are set aside: more than about ten stops the step for the user's word.
		var groups = found.GroupBy(f => f.Group).Select(g => $"{g.Key} ({g.Count()}): {string.Join("; ", g.Take(3).Select(f => f.Line))}").ToList();
		Assert.True(results.Count >= 200, $"{results.Count} formulas read: the catalog has every Ftab function.");
		Assert.True(groups.Count == 0, $"{format}: {groups.Count} groups of differences:\n{string.Join("\n", groups)}");
	}

	/// <summary>Renders every formula cell of the <c>.xlsb</c> catalog: its own tokens, or its group's at it.</summary>
	/// <returns>Each cell's sheet, 0-based row and column, and its text or why it was refused.</returns>
	private static async Task<List<(string Sheet, int Row, int Column, string? Text, string? Error)>> Biff12Async()
	{
		var file = $"excel/{Catalog}.xlsb";
		using var source = await XlsbPackage.OpenFileAsync(file, false);
		using var zip = new ZipArchive(new MemoryStream(File.ReadAllBytes(CorpusFiles.PathOf(file))));
		var decompiler = new FormulaDecompiler(source.Workbook.Formulas);
		var results = new List<(string, int, int, string?, string?)>();
		foreach (var sheet in source.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet && s.PartName is not null))
		{
			var index = FormulaTwinTests.IndexOf(source.Workbook.SheetNames, sheet.Name);
			var cells = new List<(int Row, int Column, byte[] Tokens, byte[] Extra)>();
			var groups = new Dictionary<(int, int), (bool Array, byte[] Tokens, byte[] Extra)>();
			var row = 0;
			foreach (var (type, body) in FormulaTwinTests.Records12(FormulaTwinTests.Read(zip, sheet.PartName!)))
			{
				if (type == Biff12Type.RowHeader)
				{
					row = (int)BinaryPrimitives.ReadUInt32LittleEndian(body);
				}
				else if (type is >= Biff12Type.FormulaString and <= Biff12Type.FormulaError)
				{
					var value = type switch
					{
						Biff12Type.FormulaString => 4 + (2 * (int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(8))),
						Biff12Type.FormulaNumber => 8,
						_ => 1,
					};
					Assert.True(ParsedFormula.TryRead(body.AsSpan(8 + value + 2), FormulaLayout.Biff12, out var tokens, out var extra, out _, out var error), error);
					cells.Add((row, (int)BinaryPrimitives.ReadUInt32LittleEndian(body), tokens.ToArray(), extra.ToArray()));
				}
				else if (type is Biff12Type.ArrayFormula or Biff12Type.SharedFormula)
				{
					Assert.True(ParsedFormula.TryRead(body.AsSpan(type == Biff12Type.ArrayFormula ? 17 : 16), FormulaLayout.Biff12, out var tokens, out var extra, out _, out var error), error);
					groups[(cells[cells.Count - 1].Row, cells[cells.Count - 1].Column)] = (type == Biff12Type.ArrayFormula, tokens.ToArray(), extra.ToArray());
				}
			}

			results.AddRange(cells.Select(c => Render(decompiler, groups, sheet.Name, index, c.Row, c.Column, c.Tokens, c.Extra, FormulaLayout.Biff12)).Where(r => r is not null).Select(r => r!.Value));
		}

		return results;
	}

	/// <summary>Renders every formula cell of the <c>.xls</c> catalog: its own tokens, or its group's at it.</summary>
	/// <returns>Each cell's sheet, 0-based row and column, and its text or why it was refused.</returns>
	private static async Task<List<(string Sheet, int Row, int Column, string? Text, string? Error)>> Biff8Async()
	{
		var file = $"excel/{Catalog}.xls";
		using var source = await XlsBook.OpenFileAsync(file, false);
		var decompiler = new FormulaDecompiler(source.Workbook.Formulas);
		var substreams = source.Sheets.Where(s => s.StreamOffset >= 0).ToDictionary(s => s.StreamOffset, s => s.Name);
		var results = new List<(string, int, int, string?, string?)>();
		var cells = new List<(string Sheet, int Row, int Column, byte[] Tokens, byte[] Extra)>();
		var groupsOf = new Dictionary<string, Dictionary<(int, int), (bool Array, byte[] Tokens, byte[] Extra)>>();
		string? sheet = null;
		foreach (var (offset, type, body) in XlsBook.Records(await XlsBook.WorkbookStreamAsync(file)))
		{
			if (type == Biff8Type.BeginOfFile && substreams.TryGetValue(offset, out var named))
			{
				sheet = named;
				groupsOf[sheet] = [];
			}
			else if (type == Biff8Type.Formula && sheet is not null)
			{
				Assert.True(ParsedFormula.TryRead(body.AsSpan(20), FormulaLayout.Biff8, out var tokens, out var extra, out _, out var error), error);
				cells.Add((sheet, BinaryPrimitives.ReadUInt16LittleEndian(body), BinaryPrimitives.ReadUInt16LittleEndian(body.AsSpan(2)), tokens.ToArray(), extra.ToArray()));
			}
			else if (type is Biff8Type.SharedFormula or Biff8Type.Array && sheet is not null)
			{
				Assert.True(ParsedFormula.TryRead(body.AsSpan(type == Biff8Type.SharedFormula ? 8 : 12), FormulaLayout.Biff8, out var tokens, out var extra, out _, out var error), error);
				groupsOf[sheet][(cells[cells.Count - 1].Row, cells[cells.Count - 1].Column)] = (type == Biff8Type.Array, tokens.ToArray(), extra.ToArray());
			}
		}

		foreach (var (cellSheet, row, column, tokens, extra) in cells)
		{
			if (Render(decompiler, groupsOf[cellSheet], cellSheet, FormulaTwinTests.IndexOf(source.Workbook.SheetNames, cellSheet), row, column, tokens, extra, FormulaLayout.Biff8) is { } result)
			{
				results.Add(result);
			}
		}

		return results;
	}

	/// <summary>Renders a cell's formula, as <see cref="FormulaTwinTests"/>' walk does, keeping a refusal rather than failing on it.</summary>
	/// <param name="decompiler">The decompiler.</param>
	/// <param name="groups">The sheet's groups by anchor.</param>
	/// <param name="sheetName">The sheet's name.</param>
	/// <param name="sheet">The sheet's index among the workbook's.</param>
	/// <param name="row">The cell's 0-based row.</param>
	/// <param name="column">The cell's column.</param>
	/// <param name="tokens">The cell's tokens.</param>
	/// <param name="extra">The cell's extra data.</param>
	/// <param name="layout">The layout.</param>
	/// <returns>
	/// The cell and its text or refusal, or <see langword="null"/> for a cell an <c>.xlsx</c> holds a value in. A cell whose
	/// group the walk doesn't find is a refusal of its <c>PtgExp</c>, not dropped (step 15b's review, nit 8).
	/// </returns>
	private static (string, int, int, string?, string?)? Render(
		FormulaDecompiler decompiler, Dictionary<(int, int), (bool Array, byte[] Tokens, byte[] Extra)> groups, string sheetName, int sheet, int row, int column, byte[] tokens, byte[] extra, FormulaLayout layout)
	{
		var place = FormulaPlace.Cell(sheet, row, column);
		if (ParsedFormula.TryReadAnchor(tokens, extra, layout, out var table, out var anchorRow, out var anchorColumn))
		{
			if (table)
			{
				return null;
			}

			if (!groups.TryGetValue((anchorRow, anchorColumn), out var group))
			{
				return (sheetName, row, column, null, $"its formula's PtgExp at byte 0 points at {CellReference.ColumnName(anchorColumn)}{anchorRow + 1}, whose group's record the walk didn't find");
			}

			if (group.Array && (anchorRow != row || anchorColumn != column))
			{
				return null;
			}

			(tokens, extra, place) = (group.Tokens, group.Extra, group.Array ? place : FormulaPlace.Shared(sheet, row, column));
		}

		var text = decompiler.Render(tokens, extra, place);

		return (sheetName, row, column, text, text is null ? decompiler.Error : null);
	}

	/// <summary>The first function a formula's text calls: its name before the first <c>(</c>, else the text itself.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The function.</returns>
	private static string FirstFunction(string text)
	{
		var match = System.Text.RegularExpressions.Regex.Match(text, @"([A-Za-z_][A-Za-z0-9_.]*)\(");

		return match.Success ? match.Groups[1].Value : text;
	}

	/// <summary>The token a refusal names: its words after "formula's", up to " at byte".</summary>
	/// <param name="error">The refusal.</param>
	/// <returns>The token.</returns>
	private static string TokenOf(string error)
	{
		var match = System.Text.RegularExpressions.Regex.Match(error, @"formula's (.+?) at byte");

		return match.Success ? match.Groups[1].Value : error;
	}
}

/// <summary>A theory that runs once session K2's function catalog is in the corpus (<c>Files/excel/catalog.xlsx</c>, <c>.xlsb</c> and <c>.xls</c>).</summary>
public sealed class CatalogTheoryAttribute : TheoryAttribute
{
	/// <summary>Creates the attribute, skipping the theory while the catalog is missing.</summary>
	public CatalogTheoryAttribute()
	{
		if (!new[] { ".xlsx", ".xlsb", ".xls" }.All(e => File.Exists(CorpusFiles.PathOf($"excel/{FormulaCatalogTests.Catalog}{e}"))))
		{
			Skip = "Session K2's function catalog (excel/catalog.xlsx, .xlsb and .xls) isn't in the corpus yet: step 15b's catalog check runs once it is.";
		}
	}
}
