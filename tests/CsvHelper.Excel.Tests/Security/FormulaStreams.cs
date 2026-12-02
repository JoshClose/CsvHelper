using System.Text;
using CsvHelper.Excel.Tests.Biff;
using static CsvHelper.Excel.Tests.Biff.FormulaBuilder;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>A formula a fuzzer made: its tokens and extra data, where each token starts, and how it was made.</summary>
/// <param name="Tokens">The tokens (<c>rgce</c>).</param>
/// <param name="Extra">The extra data (<c>rgcb</c>).</param>
/// <param name="Starts">Each token's offset among the tokens, in order.</param>
/// <param name="Aligned">Whether every token's bytes are as long as its own fields say, so that a reader's tokens start where <see cref="Starts"/> does.</param>
/// <param name="Steps">How it was made, for a failure.</param>
internal sealed record FormulaStream(byte[] Tokens, byte[] Extra, IReadOnlyList<int> Starts, bool Aligned, string Steps);

/// <summary>What a random formula's indexes are drawn near: the workbook's names, extern sheets and tables.</summary>
/// <param name="Names">The workbook's names.</param>
/// <param name="Externs">Its extern sheets.</param>
/// <param name="AddIns">An extern sheet of the add-ins' book, and that book's names, for a <c>PtgNameX</c> that renders.</param>
/// <param name="Tables">Its tables: each id and its columns.</param>
/// <param name="RenderingExterns">The extern sheets from 0 that a 3-D reference renders through: the workbook's sheets, ranges of them and a deleted one.</param>
/// <param name="RenderingTables">The tables whose every column a <c>PtgList</c> renders.</param>
internal sealed record FormulaTargets(
	int Names, int Externs, (int Ixti, int Names) AddIns, IReadOnlyList<(uint Id, int Columns)> Tables, int RenderingExterns, IReadOnlyList<uint> RenderingTables);

/// <summary>
/// Makes random token streams of either layout for the decompiler's fuzzer (Phase 10's step 18x, recommendation 43 of the
/// plan of steps 14 to 21): a formula in reverse Polish order drawn token by token, its operands mostly enough for each
/// operator and function and its value mostly one, of every token kind the decompiler reads and some it refuses. A wild
/// formula's fields are drawn near the edges that matter (the grid's, a workbook's names, extern sheets and tables, a
/// table's columns and forms, Excel's error codes, Ftab's ids and counts, an array's counts, a subexpression's size), and
/// one time in eight it is damaged: cut, a byte flipped, a byte put between two tokens, or its extra data cut. A tame one's
/// fields are within them, and it is closed to one value, for the formulas that should render. A valid one is tame and
/// draws only what renders at a cell (the extern sheets and tables that render, no missing argument), so that every one must
/// render (step 18x's review, R6). And names a token at an offset as [MS-XLS] and [MS-XLSB] do, for the fuzzer's check that
/// a failure names the token at its offset: the decompiler's own switch re-typed, independent code from one reading of the
/// specifications' token values, not an independent reading (the review's N3).
/// </summary>
internal sealed class FormulaStreams
{
	/// <summary>Excel's error codes (<c>BErr</c>): <c>#NULL!</c> to <c>#GETTING_DATA</c> (<c>XlsbSheets.Errors</c>).</summary>
	private static readonly byte[] Errors = [.. XlsbSheets.Errors.Values];

	/// <summary>The names of the tokens 0x03 to 0x16, which have no fields.</summary>
	private static readonly string[] Bare =
	[
		"PtgAdd", "PtgSub", "PtgMul", "PtgDiv", "PtgPower", "PtgConcat", "PtgLt", "PtgLe", "PtgEq", "PtgGe", "PtgGt", "PtgNe", "PtgIsect", "PtgUnion", "PtgRange",
		"PtgUplus", "PtgUminus", "PtgPercent", "PtgParen", "PtgMissArg",
	];

	/// <summary>The row kinds of a structured reference that [MS-XLSB] defines (bits 2-6 of <c>PtgList</c>'s flags).</summary>
	private static readonly int[] RowKinds = [0x00, 0x01, 0x02, 0x04, 0x06, 0x08, 0x0C, 0x10];

	/// <summary>The functions of a fixed number of arguments, by that number (0 to 3): Ftab's ids a <c>PtgFunc</c> can call.</summary>
	private static readonly List<int>[] FixedFunctions = Fixed();

	/// <summary>Ftab's ids but the user-defined slot, for <c>PtgFuncVar</c>.</summary>
	private static readonly int[] Functions = [.. Enumerable.Range(0, FunctionTable.LastId + 1).Where(id => id != FunctionTable.UserDefined && FunctionTable.TryGet(id, out _, out _))];

	/// <summary>The characters a string is drawn from: quotes, ASCII, Latin-1, a line feed, a character past Latin-1, and a surrogate pair's halves (the last two BIFF12's).</summary>
	private static readonly char[] Characters = ['"', '"', '\'', 'a', 'Z', '0', ' ', '#', '!', '\n', (char)0x00E9, (char)0x00FF, (char)0x20AC, (char)0xD835, (char)0xDC9C];

	/// <summary>The random numbers.</summary>
	private readonly Random random;

	/// <summary>The formula being made.</summary>
	private readonly FormulaBuilder formula;

	/// <summary>Whether the tokens are BIFF12's.</summary>
	private readonly bool biff12;

	/// <summary>What the indexes are drawn near.</summary>
	private readonly FormulaTargets targets;

	/// <summary>Whether the fields are drawn within their bounds.</summary>
	private readonly bool tame;

	/// <summary>Whether only what renders at a cell is drawn.</summary>
	private readonly bool valid;

	/// <summary>How the formula was made, for a failure.</summary>
	private readonly StringBuilder made = new();

	/// <summary>Whether every token so far is as long as its fields say.</summary>
	private bool aligned = true;

	/// <summary>The values the formula leaves so far.</summary>
	private int depth;

	/// <summary>Creates the maker of one formula.</summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="layout">The layout.</param>
	/// <param name="targets">What the indexes are drawn near.</param>
	/// <param name="tame">Whether the fields are drawn within their bounds.</param>
	/// <param name="valid">Whether only what renders at a cell is drawn.</param>
	private FormulaStreams(Random random, FormulaLayout layout, FormulaTargets targets, bool tame, bool valid)
	{
		this.random = random;
		formula = new FormulaBuilder(layout);
		biff12 = layout == FormulaLayout.Biff12;
		this.targets = targets;
		this.tame = tame || valid;
		this.valid = valid;
	}

	/// <summary>
	/// Makes a formula of random numbers: <paramref name="steps"/> tokens, then operators and functions until one value is
	/// left (always when tame, else three times in four), then, for a wild one, the damage, if any.
	/// </summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="layout">The layout.</param>
	/// <param name="targets">What the tokens' indexes are drawn near: the workbook's names, extern sheets and tables.</param>
	/// <param name="steps">The tokens before the closing ones: at least 1.</param>
	/// <param name="tame">Whether the fields are drawn within their bounds, the formula closed to one value and never damaged.</param>
	/// <param name="valid">Whether only what renders at a cell is drawn (and the formula is tame): a formula that must render.</param>
	/// <returns>The formula.</returns>
	public static FormulaStream Make(Random random, FormulaLayout layout, FormulaTargets targets, int steps, bool tame = false, bool valid = false)
	{
		tame |= valid;
		var maker = new FormulaStreams(random, layout, targets, tame, valid);
		var starts = new List<int>();
		var length = 0;
		for (var i = 0; i < steps; i++)
		{
			starts.Add(length);
			maker.Next();
			length = maker.formula.Tokens.Length;
		}

		// A valid formula's tokens give a value: an operand after steps that wrote only tokens that write nothing.
		if (valid && maker.depth == 0)
		{
			starts.Add(length);
			maker.Operand();
			maker.depth++;
			length = maker.formula.Tokens.Length;
		}

		if (tame || random.Next(4) > 0)
		{
			while (maker.depth > 1)
			{
				starts.Add(length);
				maker.Close();
				length = maker.formula.Tokens.Length;
			}
		}

		var tokens = maker.formula.Tokens;
		var extra = maker.formula.Extra;
		var aligned = maker.aligned;
		var made = maker.made;
		if (!tame && random.Next(8) == 0 && tokens.Length > 0)
		{
			switch (random.Next(4))
			{
				case 0:
					// Cut: the tokens before it start where they did, and the last is cut short.
					var cut = random.Next(tokens.Length);
					tokens = tokens.AsSpan(0, cut).ToArray();
					starts = [.. starts.Where(s => s < cut)];
					made.Append($" | cut at {cut}");

					break;
				case 1:
					var at = random.Next(tokens.Length);
					var flip = (byte)random.Next(1, 256);
					tokens[at] ^= flip;
					aligned = false;
					made.Append($" | byte {at} ^ {flip:X2}");

					break;
				case 2:
					var into = starts[random.Next(starts.Count)];
					var value = (byte)random.Next(256);
					tokens = [.. tokens.AsSpan(0, into).ToArray(), value, .. tokens.AsSpan(into).ToArray()];
					aligned = false;
					made.Append($" | {value:X2} put at {into}");

					break;
				default:
					var keep = random.Next(extra.Length + 1);
					extra = extra.AsSpan(0, keep).ToArray();
					made.Append($" | extra cut at {keep}");

					break;
			}
		}

		return new FormulaStream(tokens, extra, starts, aligned, (valid ? "valid:" : tame ? "tame:" : "wild:") + made);
	}

	/// <summary>
	/// The name of the token at an offset, as [MS-XLS] (<paramref name="biff12"/> false) or [MS-XLSB] names it, without its
	/// class: <c>PtgFuncVar</c>, <c>PtgAttrChoose</c>, <c>PtgList</c>; a byte no specification names, <c>token 0x2E</c>; and
	/// BIFF8's 0x18 tokens, <c>extended token 0x18 0xNN</c>, the byte after it (FFFFFFFF when there is none).
	/// </summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The offset.</param>
	/// <param name="biff12">Whether the tokens are BIFF12's.</param>
	/// <returns>The name.</returns>
	public static string Name(byte[] tokens, int at, bool biff12)
	{
		var ptg = tokens[at];
		var next = at + 1 < tokens.Length ? tokens[at + 1] : -1;
		if (ptg is >= 0x03 and <= 0x16)
		{
			return Bare[ptg - 0x03];
		}

		switch (ptg)
		{
			case 0x01:
				return "PtgExp";
			case 0x02:
				return "PtgTbl";
			case 0x17:
				return "PtgStr";
			case 0x18:
				return biff12 && next == 0x19 ? "PtgList" : $"extended token 0x18 0x{next:X2}";
			case 0x19:
				return next switch
				{
					0x01 => "PtgAttrSemi",
					0x02 => "PtgAttrIf",
					0x04 => "PtgAttrChoose",
					0x08 => "PtgAttrGoto",
					0x10 => "PtgAttrSum",
					0x20 => "PtgAttrBaxcel",
					0x40 => "PtgAttrSpace",
					0x41 => "PtgAttrSpaceSemi",
					0x80 => "PtgAttrIfError",
					_ => "PtgAttr",
				};
			case 0x1C:
				return "PtgErr";
			case 0x1D:
				return "PtgBool";
			case 0x1E:
				return "PtgInt";
			case 0x1F:
				return "PtgNum";
		}

		if (ptg is < 0x20 or >= 0x80)
		{
			return $"token 0x{ptg:X2}";
		}

		return (ptg & 0x1F) switch
		{
			0x00 => "PtgArray",
			0x01 => "PtgFunc",
			0x02 => "PtgFuncVar",
			0x03 => "PtgName",
			0x04 => "PtgRef",
			0x05 => "PtgArea",
			0x06 => "PtgMemArea",
			0x07 => "PtgMemErr",
			0x08 => "PtgMemNoMem",
			0x09 => "PtgMemFunc",
			0x0A => "PtgRefErr",
			0x0B => "PtgAreaErr",
			0x0C => "PtgRefN",
			0x0D => "PtgAreaN",
			0x19 => "PtgNameX",
			0x1A => "PtgRef3d",
			0x1B => "PtgArea3d",
			0x1C => "PtgRefErr3d",
			0x1D => "PtgAreaErr3d",
			_ => $"token 0x{ptg:X2}",
		};
	}

	/// <summary>Writes one random token: an operand, an operator, a function, or a token that writes no text.</summary>
	private void Next()
	{
		var pick = random.Next(100);
		if (depth == 0 ? pick < 95 : pick < 40)
		{
			Operand();
			depth++;
		}
		else if (pick < 50)
		{
			Op(random.Next(0x12, 0x16), 0);
		}
		else if (pick < 68 && (depth >= 2 || !tame))
		{
			Op(random.Next(0x03, 0x12), 1);
		}
		else if (pick < 82)
		{
			Function();
		}
		else
		{
			Control();
		}
	}

	/// <summary>Writes an operator or a function that leaves the formula one value nearer to one: <c>SUM</c> of all, or an operator of two.</summary>
	private void Close()
	{
		if (random.Next(3) == 0)
		{
			var arguments = Math.Min(depth, biff12 ? 255 : 127);
			formula.FuncVar(4, arguments);
			made.Append($" SUM/{arguments}");
			depth -= arguments - 1;
		}
		else
		{
			Op(random.Next(0x03, 0x12), 1);
		}
	}

	/// <summary>Writes a token without fields: an operator, a unary one, or <c>PtgParen</c>.</summary>
	/// <param name="ptg">The token's byte.</param>
	/// <param name="pops">The values it takes, less the one it leaves.</param>
	private void Op(int ptg, int pops)
	{
		formula.Op(ptg);
		made.Append($" op{ptg:X2}");
		depth -= pops;
	}

	/// <summary>Writes a random operand: a constant, a reference of any kind, a name, a table, an array, a missing argument, or (wild) a group's token or a byte of its own.</summary>
	private void Operand()
	{
		var ptgClass = random.Next(3) switch
		{
			0 => Reference,
			1 => Value,
			_ => ArrayClass,
		};
		var kind = random.Next(biff12 ? 21 : 20);
		if (tame && kind is 15 or 16 or 17)
		{
			kind = 0;
		}

		switch (kind)
		{
			case 0:
				formula.Int(random.Next(65536));
				made.Append(" int");

				break;
			case 1:
				var number = random.Next(8) switch
				{
					0 when !tame => BitConverter.Int64BitsToDouble(((long)random.Next() << 32) | (uint)random.Next()),
					1 => double.Epsilon * random.Next(1, 4),
					2 => 1E+300 * random.Next(1, 100),
					_ => (random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-20, 21)),
				};
				formula.Num(number);
				made.Append($" num({number:R})");

				break;
			case 2:
				formula.Bool(!tame && random.Next(40) == 0 ? random.Next(2, 256) : random.Next(2));
				made.Append(" bool");

				break;
			case 3:
				formula.Err(!tame && random.Next(20) == 0 ? random.Next(256) : Errors[random.Next(Errors.Length)]);
				made.Append(" err");

				break;
			case 4:
				var text = new string([.. Enumerable.Range(0, random.Next(0, 24)).Select(_ => Characters[random.Next(biff12 ? Characters.Length : Characters.Length - 2)])]);
				formula.Str(text, biff12 ? null : text.Any(c => c > 0xFF) || random.Next(2) == 0);
				made.Append($" str({text.Length})");

				break;
			case 5:
			case 6:
				// A cell, or a block, at the grid's edges or (wild) past them; a place, or (one time in three) an offset.
				var cells = kind == 5 ? 1 : 2;
				var location = new List<byte>();
				for (var i = 0; i < cells; i++)
				{
					location.AddRange(RowField(Row()));
				}

				for (var i = 0; i < cells; i++)
				{
					location.AddRange(UInt16(Word()));
				}

				var offset = random.Next(3) == 0;
				formula.Raw([(byte)((kind == 5 ? (offset ? 0x0C : 0x04) : (offset ? 0x0D : 0x05)) | ptgClass), .. location]);
				made.Append($" {(kind == 5 ? "ref" : "area")}{(offset ? "N" : "")}");

				break;
			case 7:
			case 8:
				var ixti = valid ? random.Next(targets.RenderingExterns) : Index(targets.Externs, 0xFFFF);
				var three = new List<byte>(UInt16(ixti));
				var corners = kind == 7 ? 1 : 2;
				for (var i = 0; i < corners; i++)
				{
					three.AddRange(RowField(Row()));
				}

				for (var i = 0; i < corners; i++)
				{
					three.AddRange(UInt16(Word()));
				}

				formula.Raw([(byte)((kind == 7 ? 0x1A : 0x1B) | ptgClass), .. three]);
				made.Append($" {(kind == 7 ? "ref3d" : "area3d")}({ixti})");

				break;
			case 9:
				formula.RefErr(random.Next(2) == 0, ptgClass);
				made.Append(" refErr");

				break;
			case 10:
				var deleted = valid ? random.Next(targets.RenderingExterns) : Index(targets.Externs, 0xFFFF);
				formula.RefErr3d(deleted, random.Next(2) == 0, ptgClass);
				made.Append($" refErr3d({deleted})");

				break;
			case 11:
				var name = tame ? random.Next(1, targets.Names + 1) : (long)Index(targets.Names + 1, uint.MaxValue);
				formula.Name(name, ptgClass);
				made.Append($" name({name})");

				break;
			case 12:
				var (book, item) = tame ? (targets.AddIns.Ixti, random.Next(1, targets.AddIns.Names + 1)) : (Index(targets.Externs, 0xFFFF), Index(4, uint.MaxValue));
				formula.NameX(book, item, ptgClass);
				made.Append($" nameX({book}, {item})");

				break;
			case 13:
			case 14:
				Array();

				break;
			case 15:
				formula.Op(0x16);
				made.Append(" missArg");

				break;
			case 16:
				// A group's token, which a formula holds only alone.
				formula.Exp(random.Next(10), random.Next(10), random.Next(2) == 0);
				made.Append(" exp");

				break;
			case 17:
				// A byte of its own: a token of one byte, or none, starts where it is; any other may take what follows.
				var raw = (byte)random.Next(256);
				formula.Raw(raw);
				aligned &= raw is (>= 0x03 and <= 0x16) or 0x00 or 0x1A or 0x1B or >= 0x80 || (raw == 0x18 && !biff12);
				made.Append($" raw{raw:X2}");

				break;
			case 18:
			case 19:
				formula.Int(random.Next(100));
				made.Append(" int");

				break;
			default:
				List();

				break;
		}
	}

	/// <summary>
	/// Writes a BIFF12 structured reference: a table of the workbook's or (wild) not, a row kind and a column kind
	/// [MS-XLSB] defines or (wild) any flags, and columns within the table or (wild) near and past it.
	/// </summary>
	private void List()
	{
		var tables = valid ? targets.Tables.Where(t => targets.RenderingTables.Contains(t.Id)).ToList() : targets.Tables;
		var known = tables[random.Next(tables.Count)];
		var table = !tame && random.Next(4) == 0 ? (uint)random.Next() : known.Id;
		var columns = table == known.Id ? known.Columns : 0;
		var flags = !tame && random.Next(4) == 0
			? random.Next(65536)
			: random.Next(3) | (RowKinds[random.Next(RowKinds.Length)] << 2) | (random.Next(4) == 0 ? 0x0100 : 0) | (!tame && random.Next(8) == 0 ? 0x0080 : 0);
		var first = tame ? random.Next(Math.Max(columns, 1)) : random.Next(columns + 2);
		var last = tame ? first + random.Next(Math.Max(columns - first, 1)) : random.Next(columns + 2);
		formula.List(table, flags, first, last);
		made.Append($" list({table}, {flags:X4}, {first}, {last})");
	}

	/// <summary>
	/// Writes a random array constant: its values of every type (wild: a NaN, an error that is no error's), its counts the
	/// values' or (wild, one time in four) of their own: fewer, past them, and in BIFF12 up to 32 bits each.
	/// </summary>
	private void Array()
	{
		var rows = random.Next(1, 4);
		var columns = random.Next(1, 4);
		var values = new object?[rows][];
		for (var r = 0; r < rows; r++)
		{
			values[r] = new object?[columns];
			for (var c = 0; c < columns; c++)
			{
				values[r][c] = random.Next(biff12 ? 5 : 6) switch
				{
					0 => !tame && random.Next(20) == 0 ? double.NaN : random.NextDouble() * 1000,
					1 => new string('"', random.Next(3)) + "x",
					2 => random.Next(2) == 0,
					3 => new ArrayError(!tame && random.Next(20) == 0 ? (byte)random.Next(256) : Errors[random.Next(Errors.Length)]),
					4 => (double)random.Next(-5, 5),
					_ => null,
				};
			}
		}

		if (tame || random.Next(4) > 0)
		{
			formula.Array(values);
			made.Append($" array({rows}x{columns})");

			return;
		}

		var builder = new FormulaBuilder(formula.Layout).Array(values);
		var countRows = random.Next(2) == 0 ? random.Next(4) : biff12 ? (long)random.Next(int.MinValue, int.MaxValue) & 0xFFFFFFFFL : random.Next(65536);
		var countColumns = random.Next(2) == 0 ? random.Next(4) : biff12 ? (long)random.Next(int.MinValue, int.MaxValue) & 0xFFFFFFFFL : random.Next(256);
		byte[] counts = biff12 ? [.. UInt32(countRows), .. UInt32(countColumns)] : [(byte)countColumns, .. UInt16((int)countRows)];
		formula.Raw(builder.Tokens).RawExtra([.. counts, .. builder.Extra.AsSpan(counts.Length).ToArray()]);
		made.Append($" array({countRows}x{countColumns} of {rows}x{columns})");
	}

	/// <summary>
	/// Writes a random function: a <c>PtgFunc</c> of as many fixed arguments as there are values or fewer, a <c>PtgFuncVar</c>
	/// of Ftab, the user-defined slot's call, <c>PtgAttrSum</c>; or (wild) an id past Ftab, a macro command, a <c>PtgFunc</c> of
	/// a function whose arguments vary, or a count past the values there are.
	/// </summary>
	private void Function()
	{
		var ptgClass = random.Next(2) == 0 ? Value : Reference;
		var pick = random.Next(10);
		if (tame && pick >= 8)
		{
			pick = 3;
		}

		switch (pick)
		{
			case 0:
			case 1:
			case 2:
				var count = random.Next(Math.Min(depth, 3) + 1);
				var id = FixedFunctions[count][random.Next(FixedFunctions[count].Count)];
				formula.Func(id, ptgClass);
				made.Append($" func({id})");
				depth -= count - 1;

				break;
			case 3:
			case 4:
			case 5:
				var arguments = random.Next(Math.Min(depth, biff12 ? 255 : 127) + 1);
				var variable = Functions[random.Next(Functions.Length)];
				formula.FuncVar(variable, arguments, ptgClass: ptgClass);
				made.Append($" funcVar({variable}, {arguments})");
				depth -= arguments - 1;

				break;
			case 6:
				if (depth == 0)
				{
					Operand();
					depth++;
				}

				var call = random.Next(1, depth + 1);
				formula.Call(call);
				made.Append($" call({call})");
				depth -= call - 1;

				break;
			case 7:
				if (depth == 0)
				{
					Operand();
					depth++;
				}

				formula.Sum();
				made.Append(" sum");

				break;
			case 8:
				var odd = random.Next(3);
				if (odd == 0)
				{
					formula.Func(random.Next(65536), ptgClass);
				}
				else if (odd == 1)
				{
					formula.FuncVar(random.Next(32768), random.Next(Math.Min(depth, 3) + 1), true, ptgClass);
				}
				else
				{
					formula.Func(4, ptgClass);
				}

				made.Append($" oddFunc({odd})");

				break;
			default:
				var over = depth + random.Next(1, 3);
				formula.FuncVar(Functions[random.Next(Functions.Length)], over, ptgClass: ptgClass);
				made.Append($" funcVar(over {over})");
				depth = 1;

				break;
		}
	}

	/// <summary>
	/// Writes a random token that writes no text, or only spaces: the attributes (wild: of any type, and spaces of a kind
	/// past [MS-XLS]'s), and the <c>PtgMem*</c> tokens, of sizes past the formula when wild, else of none.
	/// </summary>
	private void Control()
	{
		switch (random.Next(12))
		{
			case 0:
				formula.Semi();
				made.Append(" semi");

				break;
			case 1:
				formula.If(random.Next(65536));
				made.Append(" if");

				break;
			case 2:
				formula.Goto(random.Next(65536));
				made.Append(" goto");

				break;
			case 3:
				var choices = random.Next(8);
				formula.Choose(choices);
				made.Append($" choose({choices})");

				break;
			case 4:
				formula.Baxcel();
				made.Append(" baxcel");

				break;
			case 5:
			case 6:
				var kind = !tame && random.Next(30) == 0 ? random.Next(7, 256) : random.Next(7);
				var count = random.Next(4) == 0 ? random.Next(256) : random.Next(1, 4);
				formula.Space(kind, count, random.Next(4) == 0);
				made.Append($" space({kind}, {count})");

				break;
			case 7:
				if (biff12 || !tame)
				{
					formula.Raw(0x19, 0x80, 0, 0);
					made.Append(" ifError");
				}
				else
				{
					formula.Semi();
					made.Append(" semi");
				}

				break;
			case 8:
				var cce = tame ? 0 : random.Next(4) == 0 ? random.Next(65536) : random.Next(12);
				formula.MemFunc(cce);
				made.Append($" memFunc({cce})");

				break;
			case 9:
				var memory = random.Next(2) == 0 ? 0x07 : 0x08;
				var size = tame ? 0 : random.Next(4) == 0 ? random.Next(65536) : random.Next(12);
				formula.Mem(memory, size);
				made.Append($" mem{memory:X2}({size})");

				break;
			case 10:
				var area = tame ? 0 : random.Next(12);
				formula.MemArea(area, [.. Enumerable.Range(0, random.Next(3)).Select(_ => (random.Next(100), random.Next(100), random.Next(100), random.Next(100)))]);
				made.Append($" memArea({area})");

				break;
			default:
				if (tame)
				{
					formula.Semi();
					made.Append(" semi");

					break;
				}

				// An attribute of any type: as PtgAttrChoose (0x04) its count is random, and its jumps take what follows.
				var type = (byte)random.Next(256);
				formula.Raw(0x19, type, (byte)random.Next(256), (byte)random.Next(256));
				aligned &= type != 0x04;
				made.Append($" attr{type:X2}");

				break;
		}
	}

	/// <summary>A row's field: 4 bytes in BIFF12, 2 in BIFF8.</summary>
	/// <param name="row">The row.</param>
	/// <returns>The bytes.</returns>
	private byte[] RowField(long row) => biff12 ? UInt32(row) : UInt16((int)row);

	/// <summary>A row field's value: the grid's first or last row, or one near the start; wild, also one past the grid, or the field's largest.</summary>
	/// <returns>The value.</returns>
	private long Row()
	{
		var last = biff12 ? 1048575L : 65535L;

		return random.Next(tame ? 4 : 6) switch
		{
			0 => 0,
			1 => last,
			4 => biff12 ? last + 1 : random.Next(65536),
			5 => biff12 ? uint.MaxValue : 65535,
			_ => random.Next(2000),
		};
	}

	/// <summary>A column word's value: a column at the grid's edges or (wild, BIFF8) past them, each of its row and column relative or not.</summary>
	/// <returns>The word.</returns>
	private int Word()
	{
		var column = random.Next(tame ? 4 : 5) switch
		{
			0 => 0,
			1 => biff12 ? 16383 : 255,
			4 => biff12 ? random.Next(0x4000) : 256 + random.Next(0x3F00),
			_ => random.Next(30),
		};

		return column | (random.Next(2) == 0 ? 0x4000 : 0) | (random.Next(2) == 0 ? 0x8000 : 0);
	}

	/// <summary>An index near a table's bounds: tame, one within it; wild, also 0, its count, one past it, or the field's largest.</summary>
	/// <param name="count">The table's count.</param>
	/// <param name="largest">The field's largest value.</param>
	/// <returns>The index.</returns>
	private int Index(int count, long largest) => random.Next(tame ? 4 : 8) switch
	{
		4 => 0,
		5 => count,
		6 => count + 1,
		7 => (int)Math.Min(largest, int.MaxValue),
		_ => random.Next(Math.Max(count, 1)),
	};

	/// <summary>Ftab's functions of fixed counts, by count (0 to 3), for <c>PtgFunc</c>.</summary>
	/// <returns>The lists.</returns>
	private static List<int>[] Fixed()
	{
		var lists = Enumerable.Range(0, 4).Select(_ => new List<int>()).ToArray();
		for (var id = 0; id <= FunctionTable.LastId; id++)
		{
			if (FunctionTable.TryGet(id, out _, out var count) && count is >= 0 and <= 3)
			{
				lists[count].Add(id);
			}
		}

		return lists;
	}
}
