using System.Globalization;
using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Package;
using static CsvHelper.Excel.Tests.Sheet.Assembler.Spec;

namespace CsvHelper.Excel.Tests.Sheet.Assembler;

/// <summary>
/// <see cref="RowAssembler"/> against <see cref="SheetScanner"/>, seeded and deterministic (Phase 10's recommendation 30),
/// as Phase 9's differentials hold the fast path to the fallback: random <see cref="SheetSpec"/>s (rows with gaps, hidden
/// by their flag or a height of 0, cells of every kind in random columns and styles, shared strings shorter and longer
/// than their cells, column records that hide by their flag or a width of 0 and overlap, the defaults that hide missing
/// rows and uncovered columns, merged ranges, the fake format's rows' start record or none, and now and then rows or
/// cells out of order, a row past the grid, a shared string past the table, overlapping ranges or a column record Excel
/// can't open), each read as <c>.xlsx</c>, in the fake format and as BIFF12 (Phase 10's step 11) under a reading in turn
/// (areas, hidden rows and columns, merged cells, a held record, <see cref="ExcelText.Formatted"/> with and without
/// formats that change text, error cells as null), with empty rows kept or not as the seed draws it (every reading meets
/// both), in two of the <see cref="AssemblyMode"/>s: the same outcome (<see cref="Assembled"/>). Under budgets that trip at
/// each stage of the charges, the same trip after the same records, the bytes a string has beyond its cell included. And
/// through the workbook, under random reader options, the same records, a real <c>.xlsb</c> of the workbook among them. A
/// failure names the seed, the reading and the mode, and shows the sheet. Under a budget, BIFF12 is held to the
/// <c>.xlsx</c>'s charges where no value has bytes beyond its shorter record (<see cref="SpecFormat.ChargesAlike"/>); where
/// one has, to its own: the <c>.xlsx</c>'s total with each value's bytes beyond its record in place of those beyond its
/// cell, where every value is decoded, and a trip after a prefix of its own records under its own budgets.
/// </summary>
public class AssemblerFuzzTests
{
	/// <summary>The cases of <see cref="ReadsRandomSheetsAsSheetScannerDoes"/>.</summary>
	private const int Cases = 480;

	/// <summary>The cases of <see cref="TripsTheBudgetAsSheetScannerDoes"/>.</summary>
	private const int BudgetCases = 48;

	/// <summary>The cases of <see cref="ReadsRandomSheetsThroughTheWorkbookAsTheXlsxDoes"/>.</summary>
	private const int WorkbookCases = 64;

	/// <summary>
	/// The shared strings' texts: short ones, and two longer than any cell's record, which both formats charge the bytes
	/// they have beyond their cell (the fake format pads a shared cell's record to its <c>.xlsx</c> cell's length).
	/// </summary>
	internal static readonly string[] StringTexts = ["pear", "", "xyz", " pad ", "Note", new string('L', 40), new string('W', 300)];

	/// <summary>The shared strings of <see cref="StringTexts"/>.</summary>
	private static readonly SharedStrings Strings = Sheets.Strings(StringTexts);

	/// <summary>The styles of <see cref="FormattedTextTests.Formats"/>: dates, durations, and formats with text sections.</summary>
	private static readonly StyleTable TextStyles = FormattedTextTests.Book("").LoadStylesAsync(false).GetAwaiter().GetResult();

	/// <summary>The texts a generated text cell has.</summary>
	private static readonly string[] Texts = ["a", "pear", "x y", " pad ", "Total", "#N/A", "1", "TRUE", "q&a"];

	/// <summary>The numbers a generated number cell has.</summary>
	private static readonly string[] Numbers = ["1", "2.5", "-3", "45306", "0.125", "1E-05", "1234.5", "0"];

	/// <summary>The sync modes, which a case reads in one of.</summary>
	private static readonly AssemblyMode[] SyncModes = [.. AssemblyMode.All.Where(m => !m.Async)];

	/// <summary>The async modes, which a case reads in one of.</summary>
	private static readonly AssemblyMode[] AsyncModes = [.. AssemblyMode.All.Where(m => m.Async)];

	/// <summary>The readings, each with its name for failures.</summary>
	private static readonly (string Name, CellReading Reading)[] Readings =
	[
		("the whole sheet", new CellReading(TextStyles)),
		("B2:D9", new CellReading(TextStyles, layout: Area("B2:D9"))),
		("rows 3 on", new CellReading(TextStyles, layout: Area("A3:H30"))),
		("hidden rows skipped", new CellReading(TextStyles, skipHiddenRows: true)),
		("hidden columns skipped", new CellReading(TextStyles, skipHiddenColumns: true)),
		("hidden rows and columns skipped in B1:F30", new CellReading(TextStyles, layout: Area("B1:F30"), skipHiddenRows: true, skipHiddenColumns: true)),
		("merged cells filled", new CellReading(TextStyles, fillMergedCells: true)),
		("merged cells filled and hidden rows skipped in B2:G30", new CellReading(TextStyles, layout: Area("B2:G30"), skipHiddenRows: true, fillMergedCells: true)),
		("merged cells filled and hidden columns skipped", new CellReading(TextStyles, skipHiddenColumns: true, fillMergedCells: true)),
		("a held record over A2:F30", new CellReading(TextStyles, layout: Area("A2:F30"), held: HeldRecord.Names(["H1", "H2", "H3"], 0, 3, 1))),
		(
			"a held record over B3:H12 with hidden columns skipped and merged cells filled",
			new CellReading(TextStyles, layout: Area("B3:H12"), held: HeldRecord.Names(["H1", "", "H3", "H4"], 1, 7, 0), skipHiddenColumns: true, fillMergedCells: true)
		),
		("formatted, with formats that change text", new CellReading(TextStyles, formatter: new CellFormatter(TextStyles, DisplayCulture.Invariant, false))),
		(
			"formatted, with formats that change no text",
			new CellReading(StyledScannerTests.PlainStyles, formatter: new CellFormatter(StyledScannerTests.PlainStyles, DisplayCulture.Invariant, false))
		),
		("error cells as null", new CellReading(TextStyles, errorCells: ExcelErrorCells.Null)),
		(
			"formatted with merged cells filled and hidden rows skipped",
			new CellReading(TextStyles, skipHiddenRows: true, fillMergedCells: true, formatter: new CellFormatter(TextStyles, DisplayCulture.Invariant, false))
		),
	];

	/// <summary>The readings of the budget's cases: those that charge for gaps, padding, missing rows, fills and a held record.</summary>
	private static readonly (string Name, CellReading Reading)[] BudgetReadings =
	[
		("the whole sheet", new CellReading(TextStyles)),
		("merged cells filled", new CellReading(TextStyles, fillMergedCells: true)),
		("a held record over A2:F30", new CellReading(TextStyles, layout: Area("A2:F30"), held: HeldRecord.Names(["H1", "H2", "H3"], 0, 3, 1))),
		("merged cells filled and hidden rows skipped in B2:G30", new CellReading(TextStyles, layout: Area("B2:G30"), skipHiddenRows: true, fillMergedCells: true)),
	];

	[Fact]
	public async Task ReadsRandomSheetsAsSheetScannerDoes()
	{
		var met = new HashSet<(int Reading, bool SkipEmptyRows)>();
		for (var i = 0; i < Cases; i++)
		{
			var seed = 20000 + i;
			var spec = Generate(seed);
			var reading = i * 7 % Readings.Length;
			var skipEmptyRows = Choices(seed).Next(2) == 0;
			met.Add((reading, skipEmptyRows));
			foreach (var mode in ModesOf(i))
			{
				await AssertSameAsync(spec, Readings[reading].Reading, skipEmptyRows, mode, null, $"seed {seed}, {Readings[reading].Name}, {EmptyRows(skipEmptyRows)}");
			}
		}

		// Every reading with empty rows kept and skipped: whatever the seeds, the pairs aren't aliased.
		Assert.Equal(2 * Readings.Length, met.Count);
	}

	[Fact]
	public async Task TripsTheBudgetAsSheetScannerDoes()
	{
		// Each sheet's charges in full, then budgets that trip before the first, within them, and at the last: the same trip
		// in both, after the same records, with the same bytes charged.
		var met = new HashSet<(int Reading, bool SkipEmptyRows)>();
		var modes = new HashSet<(int Reading, AssemblyMode Mode)>();
		var own = 0;
		var totals = 0;
		var ownXls = 0;
		var totalsXls = 0;
		for (var i = 0; i < BudgetCases; i++)
		{
			var seed = 30000 + i;
			var spec = Generate(seed, mutate: false);
			var reading = i % BudgetReadings.Length;
			var choices = Choices(seed);
			var skipEmptyRows = choices.Next(2) == 0;
			AssemblyMode[] pair = [SyncModes[choices.Next(SyncModes.Length)], AsyncModes[choices.Next(AsyncModes.Length)]];
			met.Add((reading, skipEmptyRows));
			foreach (var mode in pair)
			{
				modes.Add((reading, mode));
				var total = (await ReadOneAsync(spec, BudgetReadings[reading].Reading, skipEmptyRows, mode, long.MaxValue / 4, SpecFormat.Xlsx)).ChargedBytes;
				foreach (var allowance in new[] { 0, 1, total / 3, total / 2, total - 1, total }.Where(a => a >= 0).Distinct())
				{
					var what = $"seed {seed}, {BudgetReadings[reading].Name}, {EmptyRows(skipEmptyRows)}, a budget of {allowance} of {total} bytes";
					await AssertSameAsync(spec, BudgetReadings[reading].Reading, skipEmptyRows, mode, allowance, what);
				}

				if (!SpecFormat.Xlsb.ChargesAlike(spec, Strings))
				{
					own++;
					totals += await AssertOwnChargesAsync(spec, reading, skipEmptyRows, mode, total, $"seed {seed}, {BudgetReadings[reading].Name}, {EmptyRows(skipEmptyRows)}", SpecFormat.Xlsb, XlsbSheets.ChargeDifference) ? 1 : 0;
				}

				if (SpecFormat.Xls.Holds(spec, BudgetReadings[reading].Reading) && !SpecFormat.Xls.ChargesAlike(spec, Strings))
				{
					ownXls++;
					totalsXls += await AssertOwnChargesAsync(spec, reading, skipEmptyRows, mode, total, $"seed {seed}, {BudgetReadings[reading].Name}, {EmptyRows(skipEmptyRows)}", SpecFormat.Xls, XlsSheets.ChargeDifference) ? 1 : 0;
				}
			}
		}

		// Every reading with empty rows kept and skipped, and in more than one sync and one async mode; and BIFF12's own
		// charges, where values pass their records, in cases enough, their totals among them.
		Assert.Equal(2 * BudgetReadings.Length, met.Count);
		Assert.All(Enumerable.Range(0, BudgetReadings.Length), r => Assert.True(modes.Count(m => m.Reading == r) >= 4, $"Budget reading {r} meets too few modes."));
		Assert.True(own >= BudgetCases / 2 && totals >= BudgetCases / 4, $"BIFF12's own charges in {own} reads, its totals in {totals}.");
		Assert.True(ownXls >= BudgetCases / 4 && totalsXls >= BudgetCases / 8, $"BIFF8's own charges in {ownXls} reads, its totals in {totalsXls}.");
	}

	[Fact]
	public async Task ReadsRandomSheetsThroughTheWorkbookAsTheXlsxDoes()
	{
		for (var i = 0; i < WorkbookCases; i++)
		{
			var seed = 40000 + i;
			var choices = Choices(seed);

			// The strings the sheets' indexes are drawn from; a few sheets end in one past them, for the error, in column A.
			var spec = Generate(seed, pastTheTable: i % 16 == 5);
			var options = new ExcelReaderOptions
			{
				Csv = new() { HasHeader = choices.Next(2) == 0, SkipEmptyLines = choices.Next(2) == 0 },
				SkipHiddenRows = choices.Next(3) == 0,
				SkipHiddenColumns = choices.Next(3) == 0,
				FillMergedCells = choices.Next(2) == 0,
				Text = choices.Next(3) == 0 ? ExcelText.Formatted : ExcelText.Raw,
				ErrorCells = (ExcelErrorCells)choices.Next(3),
				Range = choices.Next(4) == 0 ? "B2:F12" : null,
				HeaderRow = choices.Next(5) == 0 ? ExcelHeaderRow.Find([]) : null,
			};
			if (options.HeaderRow is not null)
			{
				options = options with { Csv = options.Csv with { HasHeader = true } };
			}

			if (options.Range is null && options.HeaderRow is null)
			{
				options = choices.Next(6) switch
				{
					0 => options with { Table = "Orders" },
					1 => options with { DefinedName = "Block" },
					_ => options,
				};
			}

			if (i % 16 == 5)
			{
				// The sheet's last row is read and its cell decoded: no area, no hidden column and no range over it.
				options = options with { Range = null, Table = null, DefinedName = null, SkipHiddenColumns = false, FillMergedCells = false };
			}

			await AssemblerWorkbookTests.AssertSameAsync(spec, StringTexts, options, i % 2 == 1, $"seed {seed}, {options}");
		}
	}

	/// <summary>The area of a reference, such as <c>B2:D5</c>, as a layout.</summary>
	/// <param name="reference">The reference.</param>
	/// <returns>The layout.</returns>
	private static SheetLayout Area(string reference) => SheetLayout.Of(ExcelRange.Parse(reference));

	/// <summary>
	/// The generator of a case's choices besides its sheet (whether empty rows are kept, modes, options): seeded from the
	/// case's seed, but apart from the sheet's generator, so that the choices don't follow the sheet's first draws.
	/// </summary>
	/// <param name="seed">The case's seed.</param>
	/// <returns>The generator.</returns>
	private static Random Choices(int seed) => new(unchecked((seed * 7919) + 104729));

	/// <summary>How a case's empty rows read, for failures.</summary>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <returns>The description.</returns>
	private static string EmptyRows(bool skipEmptyRows) => skipEmptyRows ? "empty rows skipped" : "empty rows kept";

	/// <summary>The two modes a case reads in: the eight in turn, so that each case has one sync and one async.</summary>
	/// <param name="index">The case's index.</param>
	/// <returns>The modes.</returns>
	private static IEnumerable<AssemblyMode> ModesOf(int index) => [SyncModes[index % SyncModes.Length], AsyncModes[(index / SyncModes.Length) % AsyncModes.Length]];

	/// <summary>Reads a case in one format.</summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="reading">The reading.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="mode">The mode.</param>
	/// <param name="allowance">The budget's bytes, or <see langword="null"/>.</param>
	/// <param name="format">The format.</param>
	/// <returns>A task whose result is the outcome.</returns>
	private static Task<AssemblyOutcome> ReadOneAsync(SheetSpec spec, CellReading reading, bool skipEmptyRows, AssemblyMode mode, long? allowance, SpecFormat format) =>
		Assembled.ReadOneAsync(format.Opener(format.Emit(spec), mode, Strings, "Data"), reading, skipEmptyRows, mode, allowance);

	/// <summary>
	/// Holds a binary format to its own charges where a value passes its record, which <see cref="AssertSameAsync"/> leaves
	/// out under a budget (Phase 10's step 11 review, risk 2, for BIFF12; step 13's, risk 2, for BIFF8): where the reading
	/// decodes every value but those merged ranges cover, its unbounded total is the <c>.xlsx</c>'s, each value's bytes beyond
	/// its record in place of those beyond its cell (<see cref="XlsbSheets.ChargeDifference"/>,
	/// <see cref="XlsSheets.ChargeDifference"/>); and under allowances from none to that total, each read gives a prefix of
	/// its unbounded records and trips <see cref="ExcelReaderOptions.MaxUncompressedSize"/>, but for the whole total, which
	/// reads as unbounded.
	/// </summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="reading">The budget reading's index.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="mode">The mode.</param>
	/// <param name="xlsxTotal">The <c>.xlsx</c>'s unbounded charges.</param>
	/// <param name="what">The case, for failures.</param>
	/// <param name="format">The binary format.</param>
	/// <param name="difference">What it charges beyond the <c>.xlsx</c> for the values a reading decodes.</param>
	/// <returns>A task whose result is whether the total was compared: the reading decodes every value.</returns>
	private static async Task<bool> AssertOwnChargesAsync(
		SheetSpec spec, int reading, bool skipEmptyRows, AssemblyMode mode, long xlsxTotal, string what, SpecFormat format, Func<SheetSpec, SharedStrings, Func<long, SpecCell, bool>, long> difference)
	{
		var cellReading = BudgetReadings[reading].Reading;
		var whole = await ReadOneAsync(spec, cellReading, skipEmptyRows, mode, long.MaxValue / 4, format);
		var total = whole.ChargedBytes;
		var merged = spec.Merged.Select(r => ExcelRange.Parse(r)).ToList();
		Func<long, SpecCell, bool>? decodes = reading switch
		{
			0 => (_, _) => true,
			1 => (row, cell) => !merged.Any(m =>
				row >= m.FirstRow && row <= m.LastRow && cell.Column >= m.FirstColumnIndex && cell.Column <= m.LastColumnIndex && (row != m.FirstRow || cell.Column != m.FirstColumnIndex)),
			_ => null,
		};
		if (decodes is not null)
		{
			var expected = xlsxTotal + difference(spec, Strings, decodes);
			Assert.True(expected == total, $"{what}, {mode}: {format.Name} charged {total} bytes, where the .xlsx's {xlsxTotal} and the values' bytes beyond their records make {expected}.\n{spec}");
		}

		var all = whole.Records.Select(r => r.Styled()).ToList();
		foreach (var allowance in new[] { 0, 1, total / 3, total / 2, total - 1, total }.Where(a => a >= 0).Distinct())
		{
			var run = await ReadOneAsync(spec, cellReading, skipEmptyRows, mode, allowance, format);
			var records = run.Records.Select(r => r.Styled()).ToList();
			var budget = $"{what}, {mode}, {format.Name} under a budget of {allowance} of its {total} bytes";
			Assert.True(records.Count <= all.Count && records.SequenceEqual(all.Take(records.Count)), $"{budget}: its records aren't a prefix of its unbounded ones.\n{spec}");
			if (allowance >= total)
			{
				Assert.True(records.Count == all.Count && run.Error?.Message == whole.Error?.Message, $"{budget}: it doesn't read as unbounded.\n{spec}");
			}
			else
			{
				Assert.True(run.Error is InvalidDataException && run.Error.Message.Contains("ExcelReaderOptions.MaxUncompressedSize"), $"{budget}: {run.Error?.Message ?? "it read"}.\n{spec}");
			}
		}

		return decodes is not null;
	}

	/// <summary>Reads a case as <c>.xlsx</c> and in each other format, and fails with both outcomes where one differs.</summary>
	/// <param name="spec">The sheet.</param>
	/// <param name="reading">The reading.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="mode">The mode.</param>
	/// <param name="allowance">The budget's bytes, or <see langword="null"/>.</param>
	/// <param name="what">The case, for failures.</param>
	/// <returns>A task that completes when they are the same.</returns>
	private static async Task AssertSameAsync(SheetSpec spec, CellReading reading, bool skipEmptyRows, AssemblyMode mode, long? allowance, string what)
	{
		var xml = await ReadOneAsync(spec, reading, skipEmptyRows, mode, allowance, SpecFormat.Xlsx);
		foreach (var format in SpecFormat.Others.Where(f => f.Holds(spec, reading) && (allowance is null || f.ChargesAlike(spec, Strings))))
		{
			var other = await ReadOneAsync(spec, reading, skipEmptyRows, mode, allowance, format);
			try
			{
				Assembled.AssertSame(xml, other, spec, mode, format);
			}
			catch (Xunit.Sdk.XunitException e)
			{
				throw new Xunit.Sdk.XunitException($"{what}: {e.Message}");
			}
		}
	}

	/// <summary>
	/// Makes the sheet of a seed: up to 14 rows from row 1 to 3 on, with gaps of up to 4 rows and now and then 12, some
	/// hidden by their flag or a height of 0; up to 6 cells a row in columns A to H, and now and then one in BM to BP, of every
	/// kind, their shared strings any of <see cref="StringTexts"/>; up to 3 column records; the defaults now and then; up to
	/// 3 merged ranges that don't overlap; and, unless <paramref name="mutate"/> is off, one time in eight, one of: rows out
	/// of order, a row twice, cells out of order, a cell twice, row 0, a row past the grid, a shared string past the table,
	/// a column record whose last column is before its first, one whose first is outside the grid, overlapping ranges.
	/// </summary>
	/// <param name="seed">The seed.</param>
	/// <param name="mutate">Whether the sheet may have content that can't be read.</param>
	/// <param name="pastTheTable">Whether the sheet ends in a row whose cell is a shared string past the table.</param>
	/// <returns>The sheet.</returns>
	private static SheetSpec Generate(int seed, bool mutate = true, bool pastTheTable = false)
	{
		var random = new Random(seed);
		var rows = new List<SpecRow>();
		var number = (long)random.Next(1, 4);
		for (var r = random.Next(15); r > 0; r--)
		{
			var cells = new List<SpecCell>();
			var column = random.Next(-1, 2);
			for (var c = random.Next(7); c > 0; c--)
			{
				column += random.Next(1, 3);
				if (column > 7)
				{
					break;
				}

				cells.Add(Cell(random, column));
			}

			if (random.Next(10) == 0)
			{
				cells.Add(Cell(random, 64 + random.Next(4)));
			}

			var row = new SpecRow(number, cells) { Hidden = random.Next(7) == 0 };
			row = random.Next(12) switch
			{
				0 => row.Tall(0),
				1 => row.Tall(15),
				_ => row,
			};
			rows.Add(row);
			number += random.Next(10) == 0 ? 12 : random.Next(1, 5);
		}

		var columns = new List<SpecColumn>();
		for (var c = random.Next(4); c > 0; c--)
		{
			var first = random.Next(8);
			columns.Add(new SpecColumn(first, random.Next(10) == 0 ? CellReference.MaxColumns + 5 : first + random.Next(3), random.Next(2) == 0, random.Next(3) == 0 ? 0 : 9));
		}

		var merged = new List<ExcelRange>();
		for (var m = random.Next(4); m > 0; m--)
		{
			var firstRow = random.Next(1, 20);
			var firstColumn = random.Next(1, 8);
			var range = new ExcelRange(firstRow, firstColumn, firstRow + random.Next(4), firstColumn + random.Next(3));
			if (!merged.Any(o => Overlap(o, range)))
			{
				merged.Add(range);
			}
		}

		var spec = new SheetSpec(rows)
		{
			Columns = columns,
			Merged = [.. merged.Select(m => m.ToString())],
			MissingRowsHidden = random.Next(7) == 0,
			UncoveredColumnsHidden = random.Next(9) == 0,
			CharWidthZero = random.Next(15) == 0,
			RowsStart = random.Next(4) != 0,
		};
		if (mutate && random.Next(8) == 0)
		{
			spec = Mutate(random, spec);
		}

		return pastTheTable ? spec with { Rows = [.. spec.Rows, Row(number, S("A1", StringTexts.Length))] } : spec;
	}

	/// <summary>A random cell.</summary>
	/// <param name="random">The seed's generator.</param>
	/// <param name="column">The cell's column.</param>
	/// <returns>The cell.</returns>
	private static SpecCell Cell(Random random, int column)
	{
		var style = random.Next(3) == 0 ? random.Next(18) : 0;

		return random.Next(8) switch
		{
			0 or 1 => new SpecCell(column, SpecKind.Number, Numbers[random.Next(Numbers.Length)], style),
			2 or 3 => new SpecCell(column, SpecKind.Text, random.Next(12) == 0 ? "" : Texts[random.Next(Texts.Length)], style),
			4 => new SpecCell(column, SpecKind.Shared, random.Next(StringTexts.Length).ToString(CultureInfo.InvariantCulture), style),
			5 => new SpecCell(column, SpecKind.Bool, random.Next(2).ToString(CultureInfo.InvariantCulture), style),
			6 => new SpecCell(column, SpecKind.Error, random.Next(2) == 0 ? "#N/A" : "#DIV/0!", style),
			_ => new SpecCell(column, SpecKind.Empty, "", random.Next(1, 18)),
		};
	}

	/// <summary>Whether two ranges share a cell.</summary>
	/// <param name="a">A range.</param>
	/// <param name="b">Another range.</param>
	/// <returns>Whether they overlap.</returns>
	private static bool Overlap(ExcelRange a, ExcelRange b) =>
		a.FirstRow <= b.LastRow && b.FirstRow <= a.LastRow && a.FirstColumn <= b.LastColumn && b.FirstColumn <= a.LastColumn;

	/// <summary>Gives a sheet one thing that can't be read, if it has what that needs.</summary>
	/// <param name="random">The seed's generator.</param>
	/// <param name="spec">The sheet.</param>
	/// <returns>The sheet, mutated.</returns>
	private static SheetSpec Mutate(Random random, SheetSpec spec)
	{
		var rows = spec.Rows.ToList();
		var withCells = rows.FindIndex(r => r.Cells.Count >= 2);
		switch (random.Next(10))
		{
			case 0 when rows.Count >= 2:
				(rows[0], rows[1]) = (rows[1], rows[0]);

				break;
			case 1 when rows.Count >= 2:
				rows[1] = rows[1] with { Number = rows[0].Number };

				break;
			case 2 when withCells >= 0:
			{
				var cells = rows[withCells].Cells.ToList();
				(cells[0], cells[1]) = (cells[1], cells[0]);
				rows[withCells] = rows[withCells] with { Cells = cells };

				break;
			}

			case 3 when withCells >= 0:
			{
				var cells = rows[withCells].Cells.ToList();
				cells[1] = cells[1] with { Column = cells[0].Column };
				rows[withCells] = rows[withCells] with { Cells = cells };

				break;
			}

			case 4:
				rows.Insert(0, Row(0, T("A1", "zero")));

				break;
			case 5:
				rows.Add(Row(1048577, T("A1", "past")));

				break;
			case 6 when withCells >= 0:
			{
				var cells = rows[withCells].Cells.ToList();
				cells[cells.Count - 1] = cells[cells.Count - 1] with { Kind = SpecKind.Shared, Value = "9" };
				rows[withCells] = rows[withCells] with { Cells = cells };

				break;
			}

			case 7:
			{
				// A record whose last column is before its first: an error only where hidden columns are skipped.
				var first = random.Next(2, 8);

				return spec with { Columns = [.. spec.Columns, new SpecColumn(first, first - 1 - random.Next(2), random.Next(2) == 0, 9)] };
			}

			case 8:
			{
				// A record whose first column is outside the grid, before it or past it.
				var first = random.Next(2) == 0 ? -1 - random.Next(2) : CellReference.MaxColumns + random.Next(2);

				return spec with { Columns = [new SpecColumn(first, first + 3, true, 0), .. spec.Columns] };
			}

			default:
				return spec with { Merged = [.. spec.Merged, "A1:H30"] };
		}

		return spec with { Rows = rows };
	}
}
