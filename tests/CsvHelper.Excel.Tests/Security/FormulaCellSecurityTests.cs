using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Formula;
using CsvHelper.Excel.Tests.Sheet;
using CsvHelper.Excel.Tests.Xls;
using CsvHelper.Excel.Tests.Xlsb;
using Xunit.Abstractions;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;
using static CsvHelper.Excel.Tests.Security.WriterFuzz;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// The binary scanners' formulas as text against hostile cells (Phase 10's step 18x, recommendation 43 of the plan of steps
/// 14 to 21), in both formats, sync and async, through <see cref="XlsbSheetScanner"/> and <see cref="XlsSheetScanner"/>
/// with <see cref="SheetFormulas"/>: random formulas (<see cref="FormulaStreams"/>) as a cell's own, a shared formula's and
/// an array formula's, each cell its text, <c>=</c> and the decompiler's rendering at its place, or the cell's
/// <see cref="CsvFormatException"/> naming the cell and ending in the decompiler's failure, which names the token, the read
/// stopping there; members whose <c>PtgExp</c> points at a group held before them, at a cell without one, at a later one or
/// past the grid, each read or refused naming the cell; <c>cce</c> past 16,384 and past its record, and BIFF12's <c>cb</c>
/// past its record, in a cell's record and a group's, refused naming the cell, without allocating from them; a cell's
/// text at 64 KB read and one byte more refused; and the tokens' bound in parentheses read in a cell on a thread of a
/// 256 KB stack. <c>CSVHELPER_EXCEL_FUZZ_FORMULA_CELLS</c> sets the random sheets of each format and mode (300 by default),
/// a seed a sheet; the tallies' reach is asserted only over a whole run from seed 1 (step 18x's review, B2). They run alone
/// (<see cref="TimedCollection"/>).
/// </summary>
/// <param name="output">Shows how the sheets ended.</param>
[Collection(TimedCollection.Name)]
public class FormulaCellSecurityTests(ITestOutputHelper output)
{
	/// <summary>The part's name of the <c>.xlsb</c> sheets read.</summary>
	private const string PartName = "xl/worksheets/sheet1.bin";

	/// <summary>The random sheets of each format and mode by default.</summary>
	private const int DefaultSheets = 300;

	/// <summary>
	/// What a read whose cell's formula is refused may allocate beyond a read of a valid one: the exceptions, their messages
	/// and their stack traces, a few KB, under the 16,385 bytes of the least count the cases claim (step 18x's review, R4).
	/// </summary>
	private const long RefusalAllocation = 8 * 1024;

	/// <summary>What the random formulas' indexes are drawn near: <see cref="TestContext"/>'s.</summary>
	private static readonly FormulaTargets Targets = DecompilerFuzzTests.Targets;

	/// <summary>The formats and modes: whether BIFF12's, and whether asynchronous.</summary>
	public static TheoryData<bool, bool> Modes => new() { { false, false }, { false, true }, { true, false }, { true, true } };

	[Theory]
	[MemberData(nameof(Modes))]
	public async Task EndsRandomFormulasInCellsAsTheirTextOrTheCellsError(bool biff12, bool async)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var context = TestContext.Of(layout);
		var decompiler = new FormulaDecompiler(context);
		var first = Setting("CSVHELPER_EXCEL_FUZZ_SEED", 1);
		var count = Setting("CSVHELPER_EXCEL_FUZZ_FORMULA_CELLS", DefaultSheets);
		var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);
		var failures = new List<string>();
		for (var seed = first; seed < first + count && failures.Count < MaxFailures; seed++)
		{
			var random = new Random(unchecked((seed * 7919) + (biff12 ? 17 : 0) + (async ? 3 : 0)));
			FormulaStream formula;
			do
			{
				formula = FormulaStreams.Make(random, layout, Targets, 1 + random.Next(30), random.Next(2) == 0);
			}
			while (ParsedFormula.TryReadAnchor(formula.Tokens, formula.Extra, layout, out _, out _, out _) || formula.Tokens.Length + formula.Extra.Length > 7000);

			var kind = random.Next(3);
			var sheet = random.Next(TestContext.Sheets.Length);
			var row = random.Next(3) == 0 ? (biff12 ? 1048570 : 65530) + random.Next(4) : random.Next(200);
			var column = random.Next(3) == 0 ? (biff12 ? 16380 : 252) + random.Next(3) : random.Next(20);
			var member = (Row: row + random.Next(2), Column: column + 1);
			var cells = new List<(int Row, int Column, string? Text, string? Error)>();
			var records = new List<byte[]>();
			string? Render(FormulaPlace place) => decompiler.Render(formula.Tokens, formula.Extra, place);
			if (kind == 0)
			{
				var text = Render(FormulaPlace.Cell(sheet, row, column));
				cells.Add((row, column, text is null ? null : "=" + text, text is null ? decompiler.Error : null));
				records.Add(Cell(biff12, row, column, formula.Tokens, formula.Extra));
			}
			else
			{
				var anchor = Anchor(biff12, row, column);
				var group = Group(biff12, kind == 1, row, member.Row, column, member.Column, formula.Tokens, formula.Extra);
				var anchorText = Render(kind == 1 ? FormulaPlace.Shared(sheet, row, column) : FormulaPlace.Cell(sheet, row, column));
				cells.Add((row, column, anchorText is null ? null : "=" + anchorText, anchorText is null ? decompiler.Error : null));
				var memberText = kind == 1 ? Render(FormulaPlace.Shared(sheet, member.Row, member.Column)) : "1";
				cells.Add((member.Row, member.Column, kind == 2 ? "1" : memberText is null ? null : "=" + memberText, kind == 1 && memberText is null ? decompiler.Error : null));
				records.Add(anchor);
				records.Add(group);
				records.Add(Anchor(biff12, row, column, member.Row, member.Column, member.Row != row));
			}

			var window = random.Next(2) == 0 ? (biff12 ? Biff12Records.MinimumSize : Biff8Records.MinimumSize) : (biff12 ? Biff12Records.DefaultSize : Biff8Records.DefaultSize);
			var (read, error) = await ReadAsync(biff12, Sheet(biff12, records), context, sheet, async, window);
			var problem = Compare(cells, read, error, biff12);
			Count(outcomes, $"{(kind == 0 ? "own" : kind == 1 ? "shared" : "array")} {(error is null ? "read" : "refused")}");
			if (problem is not null)
			{
				failures.Add($"Seed {seed}, {formula.Steps}, as {(kind == 0 ? "a cell's own" : kind == 1 ? "a shared formula" : "an array formula")} at {Located(row, column)} of sheet {sheet}, window {window}: {problem}\ntokens {Show(formula.Tokens)}\nextra {Show(formula.Extra)}");
			}
		}

		output.WriteLine(string.Join(", ", outcomes.Select(o => $"{o.Key} {o.Value}")));
		AssertNone(failures, "CSVHELPER_EXCEL_FUZZ_FORMULA_CELLS");
		if (count >= DefaultSheets && first == 1)
		{
			Assert.True(outcomes.Count >= 6, string.Join(", ", outcomes.Keys));
		}
	}

	[Theory]
	[MemberData(nameof(Modes))]
	public async Task ReadsAMemberThroughItsGroupOnlyWhenTheGroupCameBefore(bool biff12, bool async)
	{
		// Shared groups at a few anchors, then members pointing at a held anchor, at a cell without a group, at an anchor whose
		// group comes after them, or past the grid: each reads its group's formula at its cell, or is the cell's error, and the
		// read stops at the first such cell.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var context = TestContext.Of(layout);
		var decompiler = new FormulaDecompiler(context);
		var first = Setting("CSVHELPER_EXCEL_FUZZ_SEED", 1);
		var count = Setting("CSVHELPER_EXCEL_FUZZ_FORMULA_CELLS", DefaultSheets);
		var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);
		var failures = new List<string>();
		for (var seed = first; seed < first + count && failures.Count < MaxFailures; seed++)
		{
			var random = new Random(unchecked((seed * 104729) + (biff12 ? 5 : 0) + (async ? 11 : 0)));
			var anchors = Enumerable.Range(0, random.Next(1, 5)).Select(i => (Row: (i * 10) + random.Next(3), Column: random.Next(10))).ToList();
			var late = (Row: 400 + random.Next(10), Column: random.Next(10));
			var tokens = new FormulaBuilder(layout).RefN(0, -1, columnRelative: true).Int(7).Op(0x03);
			var records = new List<(int Row, int Column, byte[] Record)>();
			foreach (var (row, column) in anchors.Append(late))
			{
				records.Add((row, column, Concat(Anchor(biff12, row, column), Group(biff12, true, row, biff12 ? 1048575 : 65535, column, column + 30, tokens.Tokens, tokens.Extra))));
			}

			var cells = new List<(int Row, int Column, string? Text, string? Error)>();
			var kinds = new List<string>();
			for (var i = 0; i < random.Next(3, 12); i++)
			{
				var row = 100 + (i * 3);
				var column = 1 + random.Next(30);
				var pick = random.Next(10);
				if (pick < 6)
				{
					var (anchorRow, anchorColumn) = anchors[random.Next(anchors.Count)];
					records.Add((row, column, Anchor(biff12, anchorRow, anchorColumn, row, column)));
					var text = decompiler.Render(tokens.Tokens, tokens.Extra, FormulaPlace.Shared(0, row, column));
					cells.Add((row, column, "=" + text, null));
					kinds.Add("held");
				}
				else if (pick < 8)
				{
					var (target, kind) = pick == 6 ? ((Row: 300, Column: random.Next(20)), "none there") : (late, "later");
					records.Add((row, column, Anchor(biff12, target.Row, target.Column, row, column)));
					cells.Add((row, column, null, $"its formula is the shared or array formula at {Located(target.Row, target.Column)}, which no record before it gives"));
					kinds.Add(kind);
				}
				else
				{
					// Past the grid: BIFF12's row or column past it, or its column missing; BIFF8's column past its 256, on the .xlsx grid.
					var shape = random.Next(3);
					byte[] record;
					string refusal;
					if (biff12)
					{
						var exp = shape switch
						{
							0 => new FormulaBuilder(layout).Raw([0x01, .. FormulaBuilder.UInt32(1048576)]).RawExtra(FormulaBuilder.UInt32(0)),
							1 => new FormulaBuilder(layout).Raw([0x01, .. FormulaBuilder.UInt32(0)]).RawExtra(FormulaBuilder.UInt32(16384)),
							_ => new FormulaBuilder(layout).Raw([0x01, .. FormulaBuilder.UInt32(0)]),
						};
						record = Cell(biff12, row, column, exp.Tokens, exp.Extra);

						// Each said why, where all three said "isn't alone" (step 18x's finding 2, corrected with step 21).
						refusal = shape switch
						{
							0 => "its formula's PtgExp at byte 0 points at its group's anchor at row 1048577, past the grid's 1048576",
							1 => "its formula's PtgExp at byte 0 points at its group's anchor at column 16385, past the grid's 16384",
							_ => "its formula's PtgExp at byte 0 needs its PtgExtraCol's 4 bytes, and its formula's extra data has 0 left",
						};
					}
					else
					{
						var past = 256 + random.Next(1000);
						record = Anchor(biff12, 0, past, row, column);
						refusal = $"its formula is the shared or array formula at {Located(0, past)}, which no record before it gives";
					}

					records.Add((row, column, record));
					cells.Add((row, column, null, refusal));
					kinds.Add("past the grid");
				}
			}

			var part = Sheet(biff12, [.. records.OrderBy(r => r.Row).ThenBy(r => r.Column).Select(r => r.Record)]);
			var (read, error) = await ReadAsync(biff12, part, context, 0, async, random.Next(2) == 0 ? (biff12 ? Biff12Records.MinimumSize : Biff8Records.MinimumSize) : (biff12 ? Biff12Records.DefaultSize : Biff8Records.DefaultSize));
			var anchorCells = anchors.Select(a => (a.Row, a.Column, (string?)("=" + decompiler.Render(tokens.Tokens, tokens.Extra, FormulaPlace.Shared(0, a.Row, a.Column))), (string?)null));
			var expected = anchorCells.Concat(cells).Concat(cells.Any(c => c.Error is not null) ? [] : [(late.Row, late.Column, "=" + decompiler.Render(tokens.Tokens, tokens.Extra, FormulaPlace.Shared(0, late.Row, late.Column)), null)]).OrderBy(c => c.Row).ThenBy(c => c.Column).ToList();
			var problem = Compare(expected, read, error, biff12);
			var stop = cells.FindIndex(c => c.Error is not null);
			Count(outcomes, stop < 0 ? "read" : $"refused, {kinds[stop]}");
			if (problem is not null)
			{
				failures.Add($"Seed {seed}, groups at {string.Join(", ", anchors.Select(a => Located(a.Row, a.Column)))}, members {string.Join(", ", kinds)}: {problem}");
			}
		}

		output.WriteLine(string.Join(", ", outcomes.Select(o => $"{o.Key} {o.Value}")));
		AssertNone(failures, "CSVHELPER_EXCEL_FUZZ_FORMULA_CELLS");
		if (count >= DefaultSheets && first == 1)
		{
			Assert.Equal(4, outcomes.Count);
		}
	}

	[Theory]
	[MemberData(nameof(Modes))]
	public async Task RefusesACcePastItsBoundOrItsRecordNamingTheCell(bool biff12, bool async)
	{
		// A cell's own formula and a shared and an array group's, each with a cce past 16,384, past what its record has left,
		// or a record cut inside its counts, and BIFF12's cb past its record: the cell's error, naming the cell, with
		// ParsedFormula's clause; a group's at the member that renders it. Nothing is allocated from a count: a cell's own
		// allocates within RefusalAllocation of the same sheet with a valid formula, the least of two reads of each, under
		// the 16,385 bytes the least claim would take, and far under BIFF12's cb of 100,000,000 (the review's R4).
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var context = TestContext.Of(layout);
		byte[] Cce(uint value) => biff12 ? UInt32(value) : UInt16((int)value);
		var cases = new List<(string What, byte[] Parsed, string Error)>
		{
			("cce past 16,384", [.. Cce(16385), .. new byte[16385], .. biff12 ? Cce(0) : []], "its formula's cce, 16385, passes 16,384"),
			("cce at the field's largest", [.. Cce(biff12 ? uint.MaxValue : ushort.MaxValue), 0x1E, 1, 0], $"its formula's cce, {(biff12 ? uint.MaxValue : ushort.MaxValue)}, passes 16,384"),
			("cce past the record", [.. Cce(100), 0x1E, 1, 0], "its formula's cce, 100, passes the 3 bytes its record has left"),
			("cce cut short", [0x05], $"its formula's cce needs {(biff12 ? 4 : 2)} bytes, and its record has 1 left"),
		};
		if (biff12)
		{
			cases.Add(("cb past the record", [.. Cce(3), 0x1E, 1, 0, .. Cce(9), 0, 0], "its formula's cb, 9, passes the 2 bytes its record has left"));
			cases.Add(("cb past the record by less than its own 4 bytes", [.. Cce(3), 0x1E, 1, 0, .. Cce(4), 0, 0], "its formula's cb, 4, passes the 2 bytes its record has left"));
			cases.Add(("cb at the field's largest", [.. Cce(3), 0x1E, 1, 0, .. Cce(uint.MaxValue)], $"its formula's cb, {uint.MaxValue}, passes the 0 bytes its record has left"));
			cases.Add(("cb of 100,000,000", [.. Cce(3), 0x1E, 1, 0, .. Cce(100_000_000)], "its formula's cb, 100000000, passes the 0 bytes its record has left"));
			cases.Add(("cb cut short", [.. Cce(3), 0x1E, 1, 0, 0, 0], "its formula's cb needs 4 bytes, and its record has 2 left"));
		}

		// A cell's own: the record's body after its value and flags, read twice, the lesser allocation kept.
		async Task<(long Allocated, Exception? Error)> ReadOwnAsync(byte[] parsed)
		{
			var own = biff12
				? Concat(XlsbSheetScannerTests.Row(0), XlsbSheetScannerTests.Raw(Biff12Type.FormulaNumber, Concat(XlsbSheets.Cell(2, 0), XlsbSheets.Double(1), UInt16(0), parsed)))
				: XlsBook.Record(Biff8Type.Formula, Concat(XlsSheets.Cell(0, 2, 0), XlsSheets.FormulaNumber(1), UInt16(0), UInt32(0), parsed));
			var sheet = Sheet(biff12, [own]);
			var least = long.MaxValue;
			Exception? error = null;
			for (var i = 0; i < 2; i++)
			{
				var before = Allocated();
				(_, error) = await ReadAsync(biff12, sheet, context, 0, async, biff12 ? Biff12Records.DefaultSize : Biff8Records.DefaultSize);
				least = Math.Min(least, Allocated() - before);
			}

			return (least, error);
		}

		var (valid, validError) = await ReadOwnAsync([.. Cce(3), 0x1E, 1, 0, .. biff12 ? Cce(0) : []]);
		Assert.Null(validError);
		foreach (var (what, parsed, error) in cases)
		{
			var (allocated, ownError) = await ReadOwnAsync(parsed);
			var e = Assert.IsType<CsvFormatException>(ownError);
			Assert.Equal("Data!C1", e.Location);
			Assert.EndsWith($": {error}.", e.Message);
#if NET
			if (!async)
			{
				output.WriteLine($"{what}: {allocated:N0} bytes, {allocated - valid:N0} beyond a valid formula's read");
				Assert.True(allocated - valid < RefusalAllocation, $"{what}: {allocated:N0} bytes, against {valid:N0} with a valid formula");
			}
#endif

			// A group's, at its anchor and at a member: the group is held with its error, which the cell that renders it gives.
			foreach (var shared in new[] { true, false })
			{
				var group = biff12
					? XlsbSheetScannerTests.Raw(shared ? Biff12Type.SharedFormula : Biff12Type.ArrayFormula, Concat(XlsbSheets.Area(0, 1, 0, 0), shared ? [] : [0], parsed))
					: XlsBook.Record(shared ? Biff8Type.SharedFormula : Biff8Type.Array, Concat(UInt16(0), UInt16(1), [0, 0], shared ? [0, 2] : [.. UInt16(0), .. UInt32(0)], parsed));
				var sheet = Sheet(biff12, [Anchor(biff12, 0, 0), group, Anchor(biff12, 0, 0, 1, 0)]);
				var (records, groupError) = await ReadAsync(biff12, sheet, context, 0, async, biff12 ? Biff12Records.MinimumSize : Biff8Records.MinimumSize);
				e = Assert.IsType<CsvFormatException>(groupError);
				Assert.Equal("Data!A1", e.Location);
				Assert.EndsWith($"its formula is the {(shared ? "shared" : "array")} formula at A1, whose record's formula can't be read: {error}.", e.Message);
				Assert.Empty(records);
			}
		}

		// The bound itself reads: 16,384 bytes of tokens, BIFF12's, in a cell and in a group.
		var bound = new FormulaBuilder(FormulaLayout.Biff12).Bool(1);
		for (var i = 0; i < ParsedFormula.MaxTokens - 2; i++)
		{
			bound.Op(0x15);
		}

		if (biff12)
		{
			var (records, error) = await ReadAsync(true, Sheet(true, [Cell(true, 0, 0, bound.Tokens, bound.Extra)]), context, 0, async, Biff12Records.MinimumSize);
			Assert.Null(error);
			Assert.Equal("=" + new string('(', ParsedFormula.MaxTokens - 2) + "TRUE" + new string(')', ParsedFormula.MaxTokens - 2), Assert.Single(records).Fields[0].Text);
		}
	}

	[Theory]
	[MemberData(nameof(Modes))]
	public async Task ReadsACellsTextAt64KBAndRefusesItPast(bool biff12, bool async)
	{
		// Two names of 32,768 and 32,767 characters added: 65,536 bytes of text, its field 65,537 with its "=", in a cell's own
		// formula and at each of a shared group's members; one character more, the cell's error.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var formula = new FormulaBuilder(layout).Name(1).Name(2).Op(0x03);
		foreach (var longer in new[] { false, true })
		{
			var context = new FormulaContext(layout, ["Data"], [new(new string('a', 32768)), new(new string('b', longer ? 32768 : 32767))], ExternSheets.None);
			var sheet = Sheet(
				biff12,
				[
					Cell(biff12, 0, 0, formula.Tokens, formula.Extra),
					Anchor(biff12, 1, 0), Group(biff12, true, 1, 3, 0, 0, formula.Tokens, formula.Extra), Anchor(biff12, 1, 0, 2, 0), Anchor(biff12, 1, 0, 3, 0),
				]);
			var (records, error) = await ReadAsync(biff12, sheet, context, 0, async, biff12 ? Biff12Records.DefaultSize : Biff8Records.DefaultSize);
			if (longer)
			{
				var e = Assert.IsType<CsvFormatException>(error);
				Assert.Equal("Data!A1", e.Location);
				Assert.EndsWith(": its formula's text passes 65,536 bytes.", e.Message);
				Assert.Empty(records);
			}
			else
			{
				Assert.Null(error);
				Assert.Equal(4, records.Count);
				Assert.All(records, r => Assert.Equal("=" + new string('a', 32768) + "+" + new string('b', 32767), r.Fields[0].Text));
			}
		}
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void ReadsACellNestedToItsRecordsBoundOnASmallStack(bool biff12)
	{
		// The deepest parentheses a cell's record holds, read through the scanner on a thread of a 256 KB stack: BIFF12's
		// 16,384 bytes of tokens, and BIFF8's 8,202, all a Formula record of Excel's 8,224 bytes holds.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var depth = biff12 ? ParsedFormula.MaxTokens - 2 : 8200;
		var formula = new FormulaBuilder(layout).Bool(1);
		for (var i = 0; i < depth; i++)
		{
			formula.Op(0x15);
		}

		var record = Cell(biff12, 0, 0, formula.Tokens, formula.Extra);
		Assert.True(biff12 || record.Length - 4 <= 8224, record.Length.ToString());
		List<CapturedRecord>? records = null;
		Exception? error = null;
		var thread = new Thread(
			() =>
			{
				try
				{
					(records, error) = ReadAsync(biff12, Sheet(biff12, [record]), TestContext.Of(layout), 0, false, biff12 ? Biff12Records.DefaultSize : Biff8Records.DefaultSize).GetAwaiter().GetResult();
				}
				catch (Exception e)
				{
					error = e;
				}
			},
			256 * 1024);
		thread.Start();
		Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The read took more than a minute.");
		Assert.Null(error);
		Assert.Equal("=" + new string('(', depth) + "TRUE" + new string(')', depth), Assert.Single(records!).Fields[0].Text);
	}

	/// <summary>
	/// Compares a read with the cells expected of it, in order: each cell's text in its row's record, up to the first cell
	/// that is an error, which the read must end with, naming the cell, its message ending in the error; no record of that
	/// row or after.
	/// </summary>
	/// <param name="cells">The cells, in the sheet's order: each its text, or its error.</param>
	/// <param name="records">The records read.</param>
	/// <param name="error">The read's error, or <see langword="null"/>.</param>
	/// <param name="biff12">Whether the sheet is an <c>.xlsb</c>'s.</param>
	/// <returns>What differs, or <see langword="null"/>.</returns>
	private static string? Compare(IReadOnlyList<(int Row, int Column, string? Text, string? Error)> cells, List<CapturedRecord> records, Exception? error, bool biff12)
	{
		foreach (var (row, column, text, expectedError) in cells)
		{
			if (expectedError is not null)
			{
				var part = biff12 ? PartName : "the Workbook stream";
				if (error is not CsvFormatException e || e.Location != $"Data!{Located(row, column)}" || !e.Message.EndsWith($": {expectedError}.", StringComparison.Ordinal) || !e.Message.Contains(part))
				{
					return $"{Located(row, column)} should be refused with \"{expectedError}\", and the read ended {(error is null ? "without an error" : $"with {error.GetType().Name}: {error.Message}")}";
				}

				return records.Any(r => r.Row > row) ? $"records of row {row + 1} or after were read before the error at {Located(row, column)}" : null;
			}

			var record = records.FirstOrDefault(r => r.Row == row + 1);
			if (record is null || record.Fields.Count <= column || record.Fields[column].Text != text)
			{
				var found = record is null ? "no record" : record.Fields.Count <= column ? $"{record.Fields.Count} fields" : Show(record.Fields[column].Text);

				return $"{Located(row, column)} should read {Show(text ?? "")}, and read {found}; the read ended {(error is null ? "without an error" : $"with {error.GetType().Name}: {error.Message}")}";
			}
		}

		return error is null ? null : $"the read ended with {error.GetType().Name}: {error.Message}, where every cell reads";
	}

	/// <summary>Reads a sheet with formulas as text, to its end or its error.</summary>
	/// <param name="biff12">Whether the sheet is an <c>.xlsb</c>'s part, or else an <c>.xls</c>'s substream.</param>
	/// <param name="sheet">The part or substream.</param>
	/// <param name="context">The workbook's formula context.</param>
	/// <param name="index">The sheet's index among the workbook's.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="window">The size the records' window starts at.</param>
	/// <returns>The records, and the error, if one.</returns>
	private static async Task<(List<CapturedRecord> Records, Exception? Error)> ReadAsync(bool biff12, byte[] sheet, FormulaContext context, int index, bool async, int window)
	{
		var formulas = new SheetFormulas(context, index, 1 << 24);
		using ISheetScanner scanner = biff12
			? new XlsbSheetScanner(new Biff12Records(new MemoryStream(sheet), PartName, 1 << 24, window), "Data", SharedStrings.Empty, StyleTable.Empty, true, null, formulas: formulas)
			: new XlsSheetScanner(new Biff8Records(new MemoryStream(sheet), 1 << 24, window), "Data", SharedStrings.Empty, StyleTable.Empty, true, null, formulas: formulas);
		var captured = new Captured(int.MaxValue);
		try
		{
			await Sheets.FillAllAsync(scanner, captured, async);

			return (captured.Records, null);
		}
		catch (Exception e) when (e is CsvFormatException or InvalidDataException)
		{
			return (captured.Records, e);
		}
	}

	/// <summary>A sheet of records in order, each row's header (BIFF12) or <c>Row</c> record not needed: an <c>.xlsb</c>'s part, or an <c>.xls</c>'s substream.</summary>
	/// <param name="biff12">Whether it is an <c>.xlsb</c>'s.</param>
	/// <param name="records">The cells' and groups' records, in order; BIFF12's carry their rows' headers.</param>
	/// <returns>The bytes.</returns>
	internal static byte[] Sheet(bool biff12, IReadOnlyList<byte[]> records) =>
		biff12 ? XlsbSheetScannerTests.SheetOf([.. records]) : XlsSheetScannerTests.Sheet([.. records]);

	/// <summary>A cell's own formula: BIFF12's <c>BrtFmlaNum</c>, after its row's header, or BIFF8's <c>Formula</c>, its saved value 1.</summary>
	/// <param name="biff12">Whether it is BIFF12's.</param>
	/// <param name="row">The cell's row.</param>
	/// <param name="column">The cell's column.</param>
	/// <param name="tokens">The tokens.</param>
	/// <param name="extra">The extra data.</param>
	/// <param name="header">Whether a BIFF12 cell's row header goes before it: not for a second cell of a row.</param>
	/// <returns>The records.</returns>
	internal static byte[] Cell(bool biff12, int row, int column, byte[] tokens, byte[] extra, bool header = true) => biff12
		? Concat(header ? XlsbSheetScannerTests.Row(row) : [], XlsbSheetScannerTests.Raw(Biff12Type.FormulaNumber, Concat(XlsbSheets.Cell(column, 0), XlsbSheets.Double(1), UInt16(0), Int32(tokens.Length), tokens, Int32(extra.Length), extra)))
		: XlsBook.Record(Biff8Type.Formula, Concat(XlsSheets.Cell(row, column, 0), XlsSheets.FormulaNumber(1), UInt16(0), UInt32(0), UInt16(tokens.Length), tokens, extra));

	/// <summary>A group's member, or its anchor: a cell whose formula is a <c>PtgExp</c> to the anchor, its saved value 1.</summary>
	/// <param name="biff12">Whether it is BIFF12's.</param>
	/// <param name="row">The anchor's row.</param>
	/// <param name="column">The anchor's column.</param>
	/// <param name="atRow">The cell's row: the anchor's by default.</param>
	/// <param name="atColumn">The cell's column: the anchor's by default.</param>
	/// <param name="header">Whether a BIFF12 cell's row header goes before it: not for a second cell of a row.</param>
	/// <returns>The records.</returns>
	internal static byte[] Anchor(bool biff12, int row, int column, int atRow = -1, int atColumn = -1, bool header = true)
	{
		var exp = new FormulaBuilder(biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8).Exp(row, column);

		return Cell(biff12, atRow < 0 ? row : atRow, atColumn < 0 ? column : atColumn, exp.Tokens, exp.Extra, header);
	}

	/// <summary>A shared or array formula's group record, after its anchor: its block, then its formula.</summary>
	/// <param name="biff12">Whether it is BIFF12's (<c>BrtShrFmla</c>, <c>BrtArrFmla</c>), or BIFF8's (<c>ShrFmla</c>, <c>Array</c>).</param>
	/// <param name="shared">Whether it is a shared formula's.</param>
	/// <param name="firstRow">The block's first row.</param>
	/// <param name="lastRow">Its last row.</param>
	/// <param name="firstColumn">Its first column.</param>
	/// <param name="lastColumn">Its last column.</param>
	/// <param name="tokens">The tokens.</param>
	/// <param name="extra">The extra data.</param>
	/// <returns>The record.</returns>
	internal static byte[] Group(bool biff12, bool shared, int firstRow, int lastRow, int firstColumn, int lastColumn, byte[] tokens, byte[] extra)
	{
		if (biff12)
		{
			var parsed = Concat(Int32(tokens.Length), tokens, Int32(extra.Length), extra);

			return XlsbSheetScannerTests.Raw(shared ? Biff12Type.SharedFormula : Biff12Type.ArrayFormula, Concat(XlsbSheets.Area(firstRow, lastRow, firstColumn, lastColumn), shared ? [] : [0], parsed));
		}

		var block = Concat(UInt16(firstRow), UInt16(lastRow), [(byte)firstColumn, (byte)Math.Min(lastColumn, 255)]);
		var formula = Concat(UInt16(tokens.Length), tokens, extra);

		return XlsBook.Record(shared ? Biff8Type.SharedFormula : Biff8Type.Array, Concat(block, shared ? [0, 2] : [.. UInt16(0), .. UInt32(0)], formula));
	}

	/// <summary>A cell's A1 text.</summary>
	/// <param name="row">The 0-based row.</param>
	/// <param name="column">The 0-based column.</param>
	/// <returns>The text.</returns>
	internal static string Located(int row, int column) => CellReference.ColumnName(column) + (row + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);

	/// <summary>The bytes this thread has allocated, on .NET; 0 on .NET Framework, which doesn't count them.</summary>
	/// <returns>The bytes.</returns>
	private static long Allocated()
	{
#if NET
		return GC.GetAllocatedBytesForCurrentThread();
#else
		return 0;
#endif
	}
}
