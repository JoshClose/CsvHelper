using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Formula;
using Xunit.Abstractions;
using static CsvHelper.Excel.Tests.Security.WriterFuzz;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// The formula decompiler's fuzzer (Phase 10's step 18x, recommendation 43 of the plan of steps 14 to 21), in both layouts:
/// random token streams (<see cref="FormulaStreams"/>), each a rendering of valid UTF-8 within 64 KB, the same from a fresh
/// decompiler, or a failure that names the token at its offset (where every token is as long as its fields say, at a
/// token's start) or the formula as a whole, never another exception; the tokens that write nothing (the attributes and
/// the <c>PtgMem*</c> tokens) put between any two tokens of a formula that renders, leaving its text as it was whatever
/// their jumps, and their sizes past the formula refused naming them; every index past its table (<c>PtgName</c>,
/// <c>ixti</c>, <c>PtgNameX</c>, <c>PtgList</c>'s table and columns) refused naming it; an array constant's counts
/// against its values at their edges; formulas nested to the tokens' bound (16,382 parentheses, and the other shapes)
/// rendered on a thread of a 256 KB stack; the largest formula of each shape rendered within a ceiling of time, and in time
/// that grows as its tokens from an eighth of the bound to the bound; and every valid formula (tame, of what renders at a
/// cell) rendered. Seeded: <c>CSVHELPER_EXCEL_FUZZ_SEED</c> sets the first seed and <c>CSVHELPER_EXCEL_FUZZ_DECOMPILER</c>
/// the formulas a layout (20,000 by default; the metamorphic and the valid tests take a quarter), a seed a formula, so that
/// a failure's seed replays it; the tallies' reach is asserted only over a whole run from seed 1 (step 18x's review, B2).
/// They run alone (<see cref="TimedCollection"/>), since three measure time.
/// </summary>
/// <param name="output">Shows how the formulas ended.</param>
[Collection(TimedCollection.Name)]
public class DecompilerFuzzTests(ITestOutputHelper output)
{
	/// <summary>A failure that names a token: its name, its offset, and what is wrong with it.</summary>
	private static readonly Regex Named = new(@"^its formula's (?<name>.+?) at byte (?<at>\d+) (?<what>.+)$", RegexOptions.Singleline | RegexOptions.CultureInvariant);

	/// <summary>A failure of the formula as a whole, or of an array constant's value, which names no offset.</summary>
	private static readonly Regex Whole = new(
		@"^its formula( has no tokens|'s tokens, \d+ bytes, pass 16,384|'s tokens give no value|'s tokens leave \d+ values, not one|'s text passes 65,536 bytes" +
		@"|'s extra data, \d+ bytes, isn't the \d+ its tokens take: a PtgMemArea without its PtgExtraMem, before an array constant, isn't read" +
		@"|'s array constant has (a NaN or an infinity, which no formula holds|a boolean of \d+, not 0 or 1|error 0x[0-9A-F]{2}, which isn't one of Excel's))$",
		RegexOptions.CultureInvariant);

	/// <summary>UTF-8 that throws on bytes that aren't, for checking a rendering.</summary>
	private static readonly UTF8Encoding Strict = new(false, true);

	/// <summary>The formulas a layout of a run by default.</summary>
	private const int DefaultFormulas = 20000;

	/// <summary>The most formulas a seed of the metamorphic test draws for one that renders.</summary>
	private const int MostTries = 50;

	/// <summary>
	/// The most a shape's rendering time may grow from an eighth of the tokens' bound to the bound: 24 on .NET, without the
	/// collections' pauses; 40 on .NET Framework, with them.
	/// </summary>
#if NET
	private const double MostGrowth = 24;
#else
	private const double MostGrowth = 40;
#endif

	/// <summary>
	/// What the random formulas' indexes are drawn near: <see cref="TestContext"/>'s names, 14 extern sheets and tables, the
	/// extern sheets 0 to 6 rendering (its sheets, a deleted one and two ranges), and every table but <c>Lone</c>, whose
	/// column holds a lone surrogate.
	/// </summary>
	internal static readonly FormulaTargets Targets = new(TestContext.Names.Length, 14, (9, 2), [.. TestContext.Tables.Select(t => (t.Id, t.Columns.Count))], 7, [1, 7, 3, 5]);

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void EndsRandomTokenStreamsInARenderingOrAFailureNamingTheToken(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var context = TestContext.Of(layout);
		var decompiler = new FormulaDecompiler(context);
		var first = Setting("CSVHELPER_EXCEL_FUZZ_SEED", 1);
		var count = Setting("CSVHELPER_EXCEL_FUZZ_DECOMPILER", 20000);
		var outcomes = new SortedDictionary<string, int>(StringComparer.Ordinal);
		var failures = new List<string>();
		for (var seed = first; seed < first + count && failures.Count < MaxFailures; seed++)
		{
			var random = new Random(Mix(seed, biff12));
			var formula = FormulaStreams.Make(random, layout, Targets, 1 + random.Next(random.Next(10) == 0 ? 300 : 40), random.Next(2) == 0);
			var place = Place(random, biff12);
			var problem = Check(decompiler, context, formula, place, biff12, out var outcome);
			Count(outcomes, outcome);
			if (problem is not null)
			{
				failures.Add($"Seed {seed}, {formula.Steps}, at {Located(place)}: {problem}\ntokens {Show(formula.Tokens)}\nextra {Show(formula.Extra)}");
			}
		}

		output.WriteLine($"Seeds {first} to {first + count - 1}:");
		foreach (var pair in outcomes)
		{
			output.WriteLine($"  {pair.Key}: {pair.Value}");
		}

		AssertNone(failures, "CSVHELPER_EXCEL_FUZZ_DECOMPILER");

		// The reach, over a whole run from seed 1 only, where the counts are enough to say so: a replay of one seed is
		// checked on its input alone (the review's B2, as CompoundFuzzTests).
		if (count >= DefaultFormulas && first == 1)
		{
			Assert.True(outcomes.TryGetValue("rendered", out var rendered) && rendered >= count / 10, $"{rendered} of {count} rendered");
			Assert.True(outcomes.Keys.Count(k => k.StartsWith("Ptg", StringComparison.Ordinal)) >= 15, string.Join(", ", outcomes.Keys));
		}
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersTheSameWithTokensThatWriteNothingBetweenAnyTwo(bool biff12)
	{
		// Each formula that renders, with a token that writes nothing put at any token's start or at its end: the same text,
		// whatever PtgAttrIf's and PtgAttrGoto's jumps (past the formula too), PtgAttrChoose's table, and a PtgMem* size within
		// the formula; a PtgMem* size past it, and a PtgAttrChoose whose table passes it, refused naming the token, word for word.
		// A seed a formula: its random numbers draw tame formulas until one renders, at most MostTries (the review's R2: a
		// decompiler that rendered nothing fails here, naming the seed, rather than spinning), then the token to put in it.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var context = TestContext.Of(layout);
		var decompiler = new FormulaDecompiler(context);
		var first = Setting("CSVHELPER_EXCEL_FUZZ_SEED", 1);
		var all = Setting("CSVHELPER_EXCEL_FUZZ_DECOMPILER", DefaultFormulas);
		var count = Math.Max(all / 4, 1);
		var failures = new List<string>();
		var kinds = new SortedDictionary<string, int>(StringComparer.Ordinal);
		for (var seed = first; seed < first + count && failures.Count < MaxFailures; seed++)
		{
			var random = new Random(Mix(seed, !biff12));
			FormulaStream? formula = null;
			var place = default(FormulaPlace);
			string? text = null;
			for (var tries = 0; tries < MostTries && text is null; tries++)
			{
				formula = FormulaStreams.Make(random, layout, Targets, 1 + random.Next(30), tame: true);
				place = Place(random, biff12);
				text = decompiler.Render(formula.Tokens, formula.Extra, place);
			}

			if (text is null || formula is null)
			{
				failures.Add($"Seed {seed}: none of {MostTries} tame formulas rendered; the last, {formula?.Steps}, at {Located(place)}: {decompiler.Error}");

				continue;
			}

			var pick = random.Next(formula.Starts.Count + 1);
			var at = pick < formula.Starts.Count ? formula.Starts[pick] : formula.Tokens.Length;
			var after = formula.Tokens.Length - at;
			var (kind, token, error) = Silent(random, biff12, at, after);
			Count(kinds, kind);
			var tokens = formula.Tokens.AsSpan(0, at).ToArray().Concat(token).Concat(formula.Tokens.AsSpan(at).ToArray()).ToArray();
			var rendered = decompiler.Render(tokens, formula.Extra, place);
			var expected = error is null ? text : null;
			if (rendered != expected || (error is not null && decompiler.Error != error))
			{
				failures.Add($"Seed {seed}, {formula.Steps} at {Located(place)}, {kind} {Show(token)} put at {at}: {Show(rendered ?? "!" + decompiler.Error)}, not {Show(expected ?? "!" + error)}\ntokens {Show(formula.Tokens)}");
			}
		}

		output.WriteLine(string.Join(", ", kinds.Select(k => $"{k.Key} {k.Value}")));
		AssertNone(failures, "CSVHELPER_EXCEL_FUZZ_DECOMPILER");
		if (all >= DefaultFormulas && first == 1)
		{
			Assert.True(kinds.Count >= (biff12 ? 11 : 10), string.Join(", ", kinds.Keys));
		}
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersEveryValidTokenStream(bool biff12)
	{
		// The guard against refusing what is valid (the review's R6): valid formulas (tame, of the extern sheets, tables and
		// tokens that render at a cell, no missing argument), each of a seed, at a cell of any sheet, the grid's edges among
		// them: every one renders, as valid UTF-8 within 64 KB that a fresh decompiler renders the same.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var context = TestContext.Of(layout);
		var decompiler = new FormulaDecompiler(context);
		var first = Setting("CSVHELPER_EXCEL_FUZZ_SEED", 1);
		var count = Math.Max(Setting("CSVHELPER_EXCEL_FUZZ_DECOMPILER", DefaultFormulas) / 4, 1);
		var failures = new List<string>();
		var tokens = new SortedSet<string>(StringComparer.Ordinal);
		for (var seed = first; seed < first + count && failures.Count < MaxFailures; seed++)
		{
			var random = new Random(Mix(seed, biff12) ^ 0x3C6EF372);
			var formula = FormulaStreams.Make(random, layout, Targets, 1 + random.Next(random.Next(10) == 0 ? 200 : 30), valid: true);
			var place = Place(random, biff12);
			place = FormulaPlace.Cell(place.IsName ? 0 : place.Sheet, place.Row, place.Column);
			var problem = Check(decompiler, context, formula, place, biff12, out var outcome);
			if (problem is not null || outcome != "rendered")
			{
				failures.Add($"Seed {seed}, {formula.Steps}, at {Located(place)}: {problem ?? decompiler.Error}\ntokens {Show(formula.Tokens)}\nextra {Show(formula.Extra)}");

				continue;
			}

			foreach (var at in formula.Starts)
			{
				tokens.Add(FormulaStreams.Name(formula.Tokens, at, biff12));
			}
		}

		output.WriteLine($"{count} valid formulas rendered, of {tokens.Count} tokens: {string.Join(", ", tokens)}");
		AssertNone(failures, "CSVHELPER_EXCEL_FUZZ_DECOMPILER");
		if (count * 4 >= DefaultFormulas && first == 1)
		{
			// Every kind the valid formulas draw rendered in one of them: an operand, a function and an attribute of each kind.
			string[] kinds =
			[
				"PtgInt", "PtgNum", "PtgBool", "PtgErr", "PtgStr", "PtgRef", "PtgArea", "PtgRefN", "PtgAreaN", "PtgRef3d", "PtgArea3d", "PtgRefErr",
				"PtgAreaErr", "PtgRefErr3d", "PtgAreaErr3d", "PtgName", "PtgNameX", "PtgArray", "PtgFunc", "PtgFuncVar", "PtgAttrSum", "PtgAttrSemi",
				"PtgAttrIf", "PtgAttrGoto", "PtgAttrChoose", "PtgAttrBaxcel", "PtgAttrSpace", "PtgAttrSpaceSemi", "PtgMemFunc", "PtgMemErr",
				"PtgMemNoMem", "PtgMemArea", "PtgAdd", "PtgRange", "PtgUminus", "PtgPercent", "PtgParen",
			];
			var missing = kinds.Concat(biff12 ? ["PtgList", "PtgAttrIfError"] : []).Where(k => !tokens.Contains(k)).ToList();
			Assert.True(missing.Count == 0, "No valid formula rendered with " + string.Join(", ", missing));
		}
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RefusesEveryIndexPastItsTableNamingTheToken(bool biff12)
	{
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var place = FormulaPlace.Cell(0, 1, 1);
		var names = TestContext.Names.Length;

		// Names: 0 and past the workbook's refused, every other read or refused for another reason.
		foreach (var index in new[] { 0L, 1, names, names + 1, names + 2, 0xFFFF, 0x7FFFFFFF, 0xFFFFFFFF })
		{
			var past = index == 0 || index > names;
			AssertRefused(new FormulaBuilder(layout).Name(index), place, past ? $"its formula's PtgName at byte 0 names name {index}, past the workbook's {names}" : null, "past the workbook's");
		}

		// Extern sheets, through each token that names one.
		foreach (var ixti in new[] { 0, 13, 14, 15, 0x7FFF, 0xFFFF })
		{
			var past = ixti >= 14;
			var message = past ? $"names extern sheet {ixti}, past the workbook's 14" : null;
			AssertRefused(new FormulaBuilder(layout).Raw([0x3A, .. FormulaBuilder.UInt16(ixti), .. new byte[biff12 ? 6 : 4]]), place, message is null ? null : "its formula's PtgRef3d at byte 0 " + message, "past the workbook's");
			AssertRefused(new FormulaBuilder(layout).Raw([0x3B, .. FormulaBuilder.UInt16(ixti), .. new byte[biff12 ? 12 : 8]]), place, message is null ? null : "its formula's PtgArea3d at byte 0 " + message, "past the workbook's");
			AssertRefused(new FormulaBuilder(layout).RefErr3d(ixti), place, message is null ? null : "its formula's PtgRefErr3d at byte 0 " + message, "past the workbook's");
			AssertRefused(new FormulaBuilder(layout).RefErr3d(ixti, area: true), place, message is null ? null : "its formula's PtgAreaErr3d at byte 0 " + message, "past the workbook's");
			AssertRefused(new FormulaBuilder(layout).NameX(ixti, 1), place, message is null ? null : "its formula's PtgNameX at byte 0 " + message, "past the workbook's");
		}

		// A supporting book's names: the add-ins' two (extern sheet 9), and the workbook's own (extern sheet 0).
		foreach (var index in new[] { 0L, 1, 2, 3, 0xFFFF, 0xFFFFFFFF })
		{
			AssertRefused(new FormulaBuilder(layout).NameX(9, index), place, index is 1 or 2 ? null : $"its formula's PtgNameX at byte 0 names name {index} of extern sheet 9's book, which has 2", "which has");
		}

		foreach (var index in new[] { 0L, 10, names, names + 1, 0xFFFFFFFF })
		{
			AssertRefused(new FormulaBuilder(layout).NameX(0, index), place, index == 0 || index > names ? $"its formula's PtgNameX at byte 0 names name {index} of the workbook through extern sheet 0, past the workbook's {names}" : null, "past the workbook's");
		}

		if (!biff12)
		{
			return;
		}

		// BIFF12's tables: an id the workbook doesn't have, and each table's columns past it, alone and as a range.
		foreach (var id in new uint[] { 0, 2, 6, 8, 0xFFFFFFFF })
		{
			AssertRefused(new FormulaBuilder(layout).List(id, 0x0001), place, $"its formula's PtgList at byte 0 names table {id}, which the workbook doesn't have", null);
		}

		foreach (var table in TestContext.Tables)
		{
			var columns = table.Columns.Count;
			foreach (var column in new[] { columns, columns + 1, 0xFFFF })
			{
				AssertRefused(new FormulaBuilder(layout).List(table.Id, 0x0001, column), place, $"its formula's PtgList at byte 0 names column {column}, past the table's {columns}", null);
				AssertRefused(new FormulaBuilder(layout).List(table.Id, 0x0002, 0, column), place, $"its formula's PtgList at byte 0 names columns 0 to {column} of the table's {columns}", null);
			}

			if (columns > 1)
			{
				AssertRefused(new FormulaBuilder(layout).List(table.Id, 0x0002, 1, 0), place, $"its formula's PtgList at byte 0 names columns 1 to 0 of the table's {columns}", null);
			}
		}
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void ReadsAnArraysCountsWithinItsValuesAndRefusesThemPast(bool biff12)
	{
		// TRUE values, BIFF12's 2 bytes each and BIFF8's 9: an array reads exactly when its rows times its columns are at least
		// 1 and at most the values there, its counts BIFF12's 32 bits or BIFF8's column byte and row word (each less 1).
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var decompiler = new FormulaDecompiler(TestContext.Of(layout));
		var place = FormulaPlace.Cell(0, 1, 1);
		var checks = 0;
		foreach (var values in new[] { 1, 6, 64 })
		{
			var edges = biff12
				? new[] { 0L, 1, 2, 3, values, values + 1, 255, 256, 65535, 65536, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFF }
				: [1L, 2, 3, values, values + 1, 255, 256, 65535, 65536];
			foreach (var rows in edges)
			{
				foreach (var columns in edges.Where(c => biff12 || c <= 256))
				{
					byte[] counts = biff12 ? [.. FormulaBuilder.UInt32(rows), .. FormulaBuilder.UInt32(columns)] : [(byte)(columns - 1), .. FormulaBuilder.UInt16((int)(rows - 1))];
					var value = biff12 ? new byte[] { 0x02, 0x01 } : [0x04, 0x01, 0, 0, 0, 0, 0, 0, 0];
					var formula = new FormulaBuilder(layout).Raw([0x60, .. new byte[biff12 ? 14 : 7]]).RawExtra([.. counts, .. Enumerable.Repeat(value, values).SelectMany(v => v)]);
					var reads = rows >= 1 && columns >= 1 && rows <= values && columns <= values / rows;
					var text = decompiler.Render(formula.Tokens, formula.Extra, place);
					if (reads)
					{
						Assert.Equal("{" + string.Join(";", Enumerable.Repeat(string.Join(",", Enumerable.Repeat("TRUE", (int)columns)), (int)rows)) + "}", text);
					}
					else
					{
						Assert.True(text is null, $"{rows} by {columns} of {values}: {text}");
						Assert.StartsWith("its formula's PtgArray at byte 0 ", decompiler.Error);
					}

					checks++;
				}
			}
		}

		Assert.True(checks >= (biff12 ? 500 : 150), checks.ToString());
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersFormulasNestedToTheTokensBoundOnASmallStack(bool biff12)
	{
		// On a thread of 256 KB, a renderer that recursed once a token would overflow its stack: 16,382 parentheses take more
		// than 300 KB at 20 bytes a frame. Each shape fills the tokens' bound, 16,384 bytes, or comes within a token of it.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var results = new List<string>();
		Exception? error = null;
		var thread = new Thread(
			() =>
			{
				try
				{
					var decompiler = new FormulaDecompiler(TestContext.Of(layout));
					foreach (var (name, formula, expected) in Shapes(layout))
					{
						Assert.True(formula.Tokens.Length is > ParsedFormula.MaxTokens - 4 and <= ParsedFormula.MaxTokens, $"{name}: {formula.Tokens.Length} bytes");
						var text = decompiler.Render(formula.Tokens, formula.Extra, FormulaPlace.Cell(0, 0, 0));
						Assert.Equal(expected, text);
						results.Add(name);
					}
				}
				catch (Exception e)
				{
					error = e;
				}
			},
			256 * 1024);
		thread.Start();
		Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "The renders took more than a minute.");
		Assert.Null(error);
		Assert.Equal(["parentheses", "minus signs", "percent signs", "functions", "operators to the right", "operators to the left"], results);
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersTheLargestFormulaOfEachShapeInLinearTime(bool biff12)
	{
		// Each shape at the tokens' bound, rendered 20 times: a renderer linear in its tokens and its extra data takes
		// milliseconds; one that searched its nodes for each token, or allocated its text again for each, would take minutes.
		// A ceiling only: RendersEachShapeInTimeThatGrowsAsItsTokens holds the growth.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var shapes = Scaled(layout, 1);
		var timer = Stopwatch.StartNew();
		foreach (var (name, formula, context) in shapes)
		{
			var decompiler = new FormulaDecompiler(context);
			var tokens = formula.Tokens;
			var extra = formula.Extra;
			Assert.True(tokens.Length <= ParsedFormula.MaxTokens, $"{name}: {tokens.Length} bytes");
			var start = timer.Elapsed;
			for (var i = 0; i < 20; i++)
			{
				if (!decompiler.TryRender(tokens, extra, FormulaPlace.Cell(0, 0, 0), out var text))
				{
					Assert.True(decompiler.Error is "its formula's text passes 65,536 bytes", $"{name}: {decompiler.Error}");
				}
				else
				{
					Assert.True(text.Length > 0, name);
				}
			}

			output.WriteLine($"{name}: {tokens.Length:N0} bytes of tokens and {extra.Length:N0} of extra data, 20 renders in {(timer.Elapsed - start).TotalMilliseconds:N0} ms");
		}

		Assert.True(timer.Elapsed < TimeSpan.FromSeconds(20), $"{shapes.Count} shapes took {timer.Elapsed}");
	}

	[Theory]
	[MemberData(nameof(TestContext.Layouts), MemberType = typeof(TestContext))]
	public void RendersEachShapeInTimeThatGrowsAsItsTokens(bool biff12)
	{
		// The review's R1: each shape at an eighth of the tokens' bound and at the bound (and an array of an eighth of the
		// values and of all of them), each the least of five batches of 20 renders after a batch of the eighth to warm up, a
		// fresh decompiler for each render so that the buffers' growth counts, the collections' pauses during a batch taken
		// out of its time on .NET: linear time grows about 8 times, quadratic time 64 times. The bound of 24 is three times
		// linear's, for a host whose large batches run slow against the small ones, milliseconds apart, alone in
		// TimedCollection; and under half quadratic's, for a renderer that moved its text or grew its buffers by what it
		// wrote. At the bound a render allocates its node list on the large object heap, whose collections, on .NET
		// Framework, which doesn't count their pauses, took one shape to 22.6 times in a suite's run: the bound is 40 there.
		// The machine's speed cancels in the ratio, where the ceiling above measures it. A shape whose batch at the bound
		// takes under a millisecond (a PtgAttrChoose's jumps, skipped whole) is too fast to time and to matter: a quadratic
		// at the bound takes tens of milliseconds a render.
		var layout = biff12 ? FormulaLayout.Biff12 : FormulaLayout.Biff8;
		var small = Scaled(layout, 8);
		var large = Scaled(layout, 1);
		var slow = new List<string>();
		for (var i = 0; i < large.Count; i++)
		{
			Least(small[i].Formula, small[i].Context, 1);
			var few = Least(small[i].Formula, small[i].Context, 5);
			var many = Least(large[i].Formula, large[i].Context, 5);
			var ratio = many.TotalMilliseconds / Math.Max(few.TotalMilliseconds, 0.001);
			output.WriteLine($"{large[i].Name}: {few.TotalMilliseconds:N3} ms at an eighth, {many.TotalMilliseconds:N3} ms at the bound, {ratio:N1} times");
			if (ratio >= MostGrowth && many >= TimeSpan.FromMilliseconds(1))
			{
				slow.Add($"{large[i].Name}: {ratio:N1} times ({few.TotalMilliseconds:N3} ms and {many.TotalMilliseconds:N3} ms)");
			}
		}

		Assert.True(slow.Count == 0, "Rendering grows faster than the tokens: " + string.Join("; ", slow));
	}

	/// <summary>
	/// Every shape of formula the linear-time tests render, at a divisor of the tokens' bound (and of the array's values):
	/// the six of <see cref="Shapes"/>, 4,095 spaces of 255 before one number, a union of names of 32 KB, functions of the
	/// most arguments in a call of them, a <c>PtgAttrChoose</c> of every jump that fits, <c>PtgMemFunc</c> tokens before one
	/// number, and an array constant of many values (200,000 in BIFF12, BIFF8's 65,536 rows).
	/// </summary>
	/// <param name="layout">The layout.</param>
	/// <param name="divisor">The divisor: 1 for the bound itself.</param>
	/// <returns>Each shape's name, formula, and the context it renders in.</returns>
	private static List<(string Name, FormulaBuilder Formula, FormulaContext Context)> Scaled(FormulaLayout layout, int divisor)
	{
		var biff12 = layout == FormulaLayout.Biff12;
		var max = ParsedFormula.MaxTokens / divisor;
		var longNames = new FormulaContext(layout, TestContext.Sheets, [new(new string('n', 32768))], ExternSheets.None);
		var shapes = Shapes(layout, max).Select(s => (s.Name, s.Formula, Context: TestContext.Of(layout))).ToList();
		var spaces = new FormulaBuilder(layout);
		for (var i = 0; i < (max - 3) / 4; i++)
		{
			spaces.Space(i % 6, 255);
		}

		shapes.Add(("spaces", spaces.Int(1), TestContext.Of(layout)));
		var union = new FormulaBuilder(layout).Name(1);
		for (var i = 0; i < (max - 5) / 6; i++)
		{
			union.Name(1).Op(0x10);
		}

		shapes.Add(("a union of long names", union, longNames));
		var wide = new FormulaBuilder(layout);
		var arguments = biff12 ? 255 : 127;
		var calls = 0;
		var length = 0;
		while (length + (3 * arguments) + 4 + 4 <= max)
		{
			for (var i = 0; i < arguments; i++)
			{
				wide.Int(i);
			}

			wide.FuncVar(4, arguments);
			length += (3 * arguments) + 4;
			calls++;
		}

		shapes.Add(("wide functions", wide.FuncVar(4, calls), TestContext.Of(layout)));
		shapes.Add(("a long choice", new FormulaBuilder(layout).Choose((max - 8) / 2).Bool(1), TestContext.Of(layout)));
		var memory = new FormulaBuilder(layout);
		for (var i = 0; i < (max - 3) / 3; i++)
		{
			memory.MemFunc(0);
		}

		shapes.Add(("PtgMemFunc tokens", memory.Int(1), TestContext.Of(layout)));
		var values = (biff12 ? 200000 : 65536) / divisor;
		var array = new FormulaBuilder(layout).Raw([0x60, .. new byte[biff12 ? 14 : 7]])
			.RawExtra([.. biff12 ? [.. FormulaBuilder.UInt32(values), .. FormulaBuilder.UInt32(1)] : (byte[])[0, .. FormulaBuilder.UInt16(values - 1)], .. Enumerable.Repeat(biff12 ? new byte[] { 0x02, 0x01 } : [0x04, 0x01, 0, 0, 0, 0, 0, 0, 0], values).SelectMany(v => v)]);
		shapes.Add(("an array constant of many values", array, TestContext.Of(layout)));

		return shapes;
	}

	/// <summary>
	/// The least time of batches of 20 renders of a formula, each on a fresh decompiler, on .NET without the collections'
	/// pauses: as many batches as asked, fewer once they have taken a second, as only a slow renderer's do, so that a
	/// quadratic one fails in seconds, not minutes.
	/// </summary>
	/// <param name="formula">The formula.</param>
	/// <param name="context">The context it renders in.</param>
	/// <param name="batches">The batches.</param>
	/// <returns>The time.</returns>
	private static TimeSpan Least(FormulaBuilder formula, FormulaContext context, int batches)
	{
		var tokens = formula.Tokens;
		var extra = formula.Extra;
		var least = TimeSpan.MaxValue;
		var spent = Stopwatch.StartNew();
		for (var batch = 0; batch < batches && (batch == 0 || spent.Elapsed < TimeSpan.FromSeconds(1)); batch++)
		{
#if NET
			var paused = GC.GetTotalPauseDuration();
#endif
			var timer = Stopwatch.StartNew();
			for (var i = 0; i < 20; i++)
			{
				new FormulaDecompiler(context).TryRender(tokens, extra, FormulaPlace.Cell(0, 0, 0), out _);
			}

			var elapsed = timer.Elapsed;
#if NET
			elapsed -= GC.GetTotalPauseDuration() - paused;
#endif
			if (elapsed < least)
			{
				least = elapsed;
			}
		}

		return least;
	}

	/// <summary>
	/// The deepest formulas of each shape within a number of bytes of tokens, and the text each renders as: parentheses, minus
	/// signs and percent signs around one value; functions nested in their argument; and operators nested to the right
	/// (<c>1+(1+(...))</c>, without parentheses) and to the left.
	/// </summary>
	/// <param name="layout">The layout.</param>
	/// <param name="max">The bytes of tokens: the tokens' bound by default.</param>
	/// <returns>Each shape's name, formula and text.</returns>
	private static IEnumerable<(string Name, FormulaBuilder Formula, string Text)> Shapes(FormulaLayout layout, int max = ParsedFormula.MaxTokens)
	{
		var parentheses = new FormulaBuilder(layout).Bool(1);
		for (var i = 0; i < max - 2; i++)
		{
			parentheses.Op(0x15);
		}

		yield return ("parentheses", parentheses, new string('(', max - 2) + "TRUE" + new string(')', max - 2));
		foreach (var (name, ptg, text) in new[] { ("minus signs", 0x13, "-"), ("percent signs", 0x14, "%") })
		{
			var signs = new FormulaBuilder(layout).Int(1);
			for (var i = 0; i < max - 3; i++)
			{
				signs.Op(ptg);
			}

			var many = string.Concat(Enumerable.Repeat(text, max - 3));

			yield return (name, signs, ptg == 0x13 ? many + "1" : "1" + many);
		}

		var functions = new FormulaBuilder(layout).Int(4);
		var depth = (max - 3) / 3;
		for (var i = 0; i < depth; i++)
		{
			functions.Func(24);
		}

		yield return ("functions", functions, string.Concat(Enumerable.Repeat("ABS(", depth)) + "4" + new string(')', depth));
		var count = (max + 1) / 4;
		var right = new FormulaBuilder(layout);
		for (var i = 0; i < count; i++)
		{
			right.Int(1);
		}

		for (var i = 1; i < count; i++)
		{
			right.Op(0x03);
		}

		var sum = string.Join("+", Enumerable.Repeat("1", count));

		yield return ("operators to the right", right, sum);
		var left = new FormulaBuilder(layout).Int(1);
		for (var i = 1; i < count; i++)
		{
			left.Int(1).Op(0x03);
		}

		yield return ("operators to the left", left, sum);
	}

	/// <summary>
	/// Checks one formula's ending: a rendering of valid UTF-8 within 64 KB that a fresh decompiler renders the same, or a
	/// failure that names its token at the token's offset (at one of <see cref="FormulaStream.Starts"/> when the formula is
	/// aligned) or names the formula as a whole; never another exception.
	/// </summary>
	/// <param name="decompiler">The decompiler, used for every formula of a run.</param>
	/// <param name="context">Its context, for the fresh decompiler.</param>
	/// <param name="formula">The formula.</param>
	/// <param name="place">Where it is.</param>
	/// <param name="biff12">Whether its tokens are BIFF12's.</param>
	/// <param name="outcome">How it ended, for the run's tally: <c>rendered</c>, the token named, or the whole formula's failure.</param>
	/// <returns>What is wrong, or <see langword="null"/>.</returns>
	private static string? Check(FormulaDecompiler decompiler, FormulaContext context, FormulaStream formula, FormulaPlace place, bool biff12, out string outcome)
	{
		outcome = "threw";
		bool rendered;
		byte[] text;
		try
		{
			rendered = decompiler.TryRender(formula.Tokens, formula.Extra, place, out var span);
			text = span.ToArray();
		}
		catch (Exception e)
		{
			return Describe(e);
		}

		if (rendered)
		{
			outcome = "rendered";
			if (text.Length > FormulaDecompiler.MaxText)
			{
				return $"rendered {text.Length} bytes, past 65,536";
			}

			try
			{
				Strict.GetString(text);
			}
			catch (ArgumentException)
			{
				return $"rendered bytes that aren't UTF-8: {Show(text)}";
			}

			var fresh = new FormulaDecompiler(context);
			var again = fresh.Render(formula.Tokens, formula.Extra, place);

			return again == Encoding.UTF8.GetString(text) ? null : $"rendered {Show(Encoding.UTF8.GetString(text))}, and a fresh decompiler {Show(again ?? "!" + fresh.Error)}";
		}

		var error = decompiler.Error ?? "";
		if (Whole.IsMatch(error))
		{
			outcome = Regex.Replace(Regex.Replace(error, "0x[0-9A-F]+", "0xNN"), @"\d+", "N");

			return null;
		}

		var match = Named.Match(error);
		if (!match.Success)
		{
			return $"failed naming no token: {error}";
		}

		var at = int.Parse(match.Groups["at"].Value, System.Globalization.CultureInfo.InvariantCulture);
		if (at >= formula.Tokens.Length)
		{
			return $"failed naming byte {at}, past its {formula.Tokens.Length}: {error}";
		}

		var name = FormulaStreams.Name(formula.Tokens, at, biff12);
		outcome = name.StartsWith("token ", StringComparison.Ordinal) ? "no token" : name.StartsWith("extended ", StringComparison.Ordinal) ? "an extended token" : name;
		if (match.Groups["name"].Value != name)
		{
			return $"failed naming {match.Groups["name"].Value} at byte {at}, where the token is {name}: {error}";
		}

		return !formula.Aligned || formula.Starts.Contains(at) ? null : $"failed naming byte {at}, which starts no token ({string.Join(", ", formula.Starts)}): {error}";
	}

	/// <summary>
	/// A token that writes nothing, to put at an offset of a formula that renders, and the failure it must make: none for the
	/// attributes and a <c>PtgMem*</c> whose subexpression is within the formula; a <c>PtgMem*</c> whose subexpression passes
	/// it, or a <c>PtgAttrChoose</c> whose table passes it, refused naming it.
	/// </summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="biff12">Whether the tokens are BIFF12's.</param>
	/// <param name="at">Where it goes.</param>
	/// <param name="after">The formula's bytes after it.</param>
	/// <returns>Its kind, its bytes, and the failure it makes, or <see langword="null"/>.</returns>
	private static (string Kind, byte[] Token, string? Error) Silent(Random random, bool biff12, int at, int after)
	{
		var jump = FormulaBuilder.UInt16(random.Next(65536));
		var kinds = biff12 ? 11 : 10;
		switch (random.Next(kinds))
		{
			case 0:
				return ("PtgAttrSemi", [0x19, 0x01, 0, 0], null);
			case 1:
				return ("PtgAttrIf", [0x19, 0x02, .. jump], null);
			case 2:
				return ("PtgAttrGoto", [0x19, 0x08, .. jump], null);
			case 3:
				var choices = random.Next(7);

				return ("PtgAttrChoose", [0x19, 0x04, .. FormulaBuilder.UInt16(choices), .. Enumerable.Range(0, choices + 1).SelectMany(_ => FormulaBuilder.UInt16(random.Next(65536)))], null);
			case 4:
				return ("PtgAttrBaxcel", [0x19, 0x20, 0, 0], null);
			case 5:
				var within = random.Next(after + 1);

				return ("PtgMemFunc", [0x29, .. FormulaBuilder.UInt16(within)], null);
			case 6:
				var size = random.Next(after + 1);

				return (random.Next(2) == 0 ? "PtgMemErr" : "PtgMemNoMem", [(byte)(random.Next(2) == 0 ? 0x27 : 0x28), 0, 0, 0, 0, .. FormulaBuilder.UInt16(size)], null);
			case 7:
				var past = Math.Min(after + 1 + random.Next(100), 65535);

				return ("PtgMemFunc past", [0x29, .. FormulaBuilder.UInt16(past)], $"its formula's PtgMemFunc at byte {at} has a subexpression of {past} bytes, and its formula has {after} after it");
			case 8:
				var beyond = Math.Min(after + 1 + random.Next(100), 65535);
				var memory = random.Next(2) == 0 ? 0x27 : 0x28;

				return ("PtgMemErr past", [(byte)memory, 0, 0, 0, 0, .. FormulaBuilder.UInt16(beyond)], $"its formula's {(memory == 0x27 ? "PtgMemErr" : "PtgMemNoMem")} at byte {at} has a subexpression of {beyond} bytes, and its formula has {after} after it");
			case 9:
				// The table's jumps would be the tokens after it, and pass the formula's end.
				var count = (after / 2) + random.Next(100);

				return ("PtgAttrChoose past", [0x19, 0x04, .. FormulaBuilder.UInt16(count)], $"its formula's PtgAttrChoose at byte {at} needs {4 + (2 * (count + 1))} bytes, and its formula has {4 + after} left");
			default:
				return ("PtgAttrIfError", [0x19, 0x80, 0, 0], null);
		}
	}

	/// <summary>
	/// Checks that a one-token formula is refused with a message, or, when none is given, renders or is refused for a reason
	/// other than the one given.
	/// </summary>
	/// <param name="formula">The formula.</param>
	/// <param name="place">Where it is.</param>
	/// <param name="error">The failure, or <see langword="null"/> when the index is within its table.</param>
	/// <param name="notFor">What a failure of an index within its table may not say, or <see langword="null"/>.</param>
	private static void AssertRefused(FormulaBuilder formula, FormulaPlace place, string? error, string? notFor)
	{
		var decompiler = new FormulaDecompiler(TestContext.Of(formula.Layout));
		var text = decompiler.Render(formula.Tokens, formula.Extra, place);
		if (error is not null)
		{
			Assert.True(text is null, $"{Show(formula.Tokens)} rendered {text}, where {error}");
			Assert.Equal(error, decompiler.Error);
		}
		else if (text is null && notFor is not null)
		{
			Assert.DoesNotContain(notFor, decompiler.Error);
		}
	}

	/// <summary>A random place: a cell's formula, a shared formula's at a cell, or a defined name's of a scope.</summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="biff12">Whether the grid is BIFF12's.</param>
	/// <returns>The place.</returns>
	private static FormulaPlace Place(Random random, bool biff12)
	{
		var rows = biff12 ? 1 << 20 : 1 << 16;
		var columns = biff12 ? 1 << 14 : 1 << 8;
		var row = random.Next(4) == 0 ? rows - 1 - random.Next(3) : random.Next(100);
		var column = random.Next(4) == 0 ? columns - 1 - random.Next(3) : random.Next(30);

		return random.Next(3) switch
		{
			0 => FormulaPlace.Cell(random.Next(TestContext.Sheets.Length), row, column),
			1 => FormulaPlace.Shared(random.Next(TestContext.Sheets.Length), row, column),
			_ => FormulaPlace.Name(random.Next(-1, TestContext.Sheets.Length)),
		};
	}

	/// <summary>A place, for a failure.</summary>
	/// <param name="place">The place.</param>
	/// <returns>The description.</returns>
	private static string Located(FormulaPlace place) =>
		place.IsName ? $"a name of scope {place.Sheet}" : $"{(place.IsShared ? "a shared formula's" : "a cell's")} {CellReference.ColumnName(place.Column)}{place.Row + 1} of sheet {place.Sheet}";

	/// <summary>A seed's number for its random numbers, its bits mixed (MurmurHash3's finalizer), so that near seeds draw apart.</summary>
	/// <param name="seed">The seed.</param>
	/// <param name="biff12">Whether the run is BIFF12's, which draws otherwise than BIFF8's.</param>
	/// <returns>The number.</returns>
	private static int Mix(int seed, bool biff12)
	{
		var x = unchecked(((uint)seed * 0x9E3779B9u) ^ (biff12 ? 0x5BD1E995u : 0u));
		x ^= x >> 16;
		x = unchecked(x * 0x85EBCA6Bu);
		x ^= x >> 13;
		x = unchecked(x * 0xC2B2AE35u);
		x ^= x >> 16;

		return (int)(x & int.MaxValue);
	}
}
