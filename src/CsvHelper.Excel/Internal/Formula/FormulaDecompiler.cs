using System;
using System.Buffers.Binary;
using System.Text;

namespace CsvHelper.Excel;

/// <summary>
/// The formula decompiler (Phase 10's decision 22, step 15): renders a formula's tokens, BIFF8's or BIFF12's, as the text an
/// <c>.xlsx</c> of the same workbook holds (without <c>=</c>), as UTF-8, for <c>FormulaText</c> and for defined names.
/// </summary>
/// <remarks>
/// <para>
/// <b>Two linear passes</b> (recommendation 25). The tokens are reverse Polish: each operand is pushed and each operator or
/// function pops its operands. The first pass reads the tokens into an array of nodes, each operator's operands linked to
/// it, through an explicit stack of node indexes; the second walks the nodes from the root with an explicit stack of
/// frames and writes each node's text in order. Neither recurses, and neither moves text already written, so a formula of
/// 16,384 nested parentheses takes no more stack than a short one, and the time is linear in its tokens. The arrays and
/// the text's buffer are the decompiler's own, grown to the largest formula it has rendered, so a cell allocates nothing
/// (but for a number's text on the .NET Framework and netstandard2.0 builds, <see cref="FormulaNumber"/>).
/// </para>
/// <para>
/// <b>The text</b> (the design's "Excel's <c>.xlsx</c> text"): operators between their operands with no spaces of their
/// own; <c>PtgParen</c>'s parentheses, which are the only ones; a function's name and its arguments in parentheses,
/// separated by <c>,</c>; <c>PtgAttrSum</c> as <c>SUM</c>; a <c>PtgFuncVar</c> of the user-defined slot as its first
/// argument (a name, such as <c>_xlfn.XLOOKUP</c>, or an expression, such as <c>LAMBDA(...)</c>) called with the rest;
/// <c>PtgAttrIf</c>, <c>PtgAttrChoose</c>, <c>PtgAttrGoto</c>, <c>PtgAttrSemi</c>, <c>PtgAttrBaxcel</c>, BIFF12's
/// <c>PtgAttrIfError</c> (session K2's catalog: <c>IFERROR</c> in an <c>.xlsb</c>, then a <c>PtgAttrGoto</c>) and the
/// <c>PtgMem*</c> tokens as nothing (their subexpressions follow them and render); numbers by
/// <see cref="FormulaNumber"/>; strings in quotes, their quotes doubled; references with <c>$</c> where absolute, a block
/// over the grid's every column as whole rows (<c>1:1</c>) and over its every row as whole columns (<c>K:K</c>); 3-D
/// references, names, add-in functions and tables through the <see cref="FormulaContext"/>; array constants from the
/// extra data, rows separated by <c>;</c> and columns by <c>,</c>. In a defined name (<see cref="FormulaPlace.Name"/>), a
/// <c>PtgRef</c> or <c>PtgArea</c>, which names no sheet, renders without one (<c>$B$1</c>) [inferred]: no file of the
/// corpus holds such a name, in any format, nor do Excel's answers, and an <c>.xlsx</c> may hold <c>!$B$1</c> instead
/// [from memory], so session K2's follow-up probes it (step 15b's review, risk 5).
/// </para>
/// <para>
/// <b>Spaces</b> (<c>PtgAttrSpace</c>) belong to the token after them that writes text: before an operand's text, before an
/// operator's symbol, and for a function or a parenthesis before its name or <c>(</c>, or, for the kinds that say so, before
/// its <c>(</c> or <c>)</c>. Spaces are written as spaces, and line breaks as LF, as the <c>.xlsx</c> reader gives
/// Excel's CR LF. Spaces before the formula's <c>=</c> (kind 6) have no place in an <c>.xlsx</c>'s text and are left out
/// [inferred]. That a space before a function's token belongs before its name is inferred: Excel's files hold spaces
/// before operands, operators and <c>)</c> only.
/// </para>
/// <para>
/// <b>What it refuses</b> (decision 22): a token it can't render is a failure naming the token and its offset among the
/// formula's tokens (<see cref="Error"/>), which the scanner makes the cell's <see cref="CsvFormatException"/>: a token
/// unknown, cut short, or past its formula's or extra data's end; too few operands, no value (a missing argument alone), or
/// more than one value left; a <c>PtgExp</c> or <c>PtgTbl</c> anywhere (the scanner resolves a group's member first,
/// <see cref="ParsedFormula"/>); a function not in <see cref="FunctionTable"/>, or a <c>PtgFunc</c> of one whose arguments
/// vary; a macro command (Cetab, recommendation 28), which only a macro sheet holds; a name, an extern sheet, a supporting
/// book's name or a table past the workbook's, or a name whose sheet is past the workbook's; a row or column past the grid;
/// an error byte that is no error's, a boolean other than 0 or 1, a NaN or infinite number; an array constant's counts past
/// its extra data, or its extra data out of step after a <c>PtgMemArea</c> without its own; and a text past
/// <see cref="MaxText"/> bytes.
/// </para>
/// <para>
/// <b>What it refuses rather than guess</b> (step 15a's review): forms no file of Excel's shows, each named in its failure.
/// A <c>PtgRef</c>, <c>PtgArea</c>, <c>PtgRef3d</c> or <c>PtgArea3d</c> with a relative row or column in a shared formula
/// (<see cref="FormulaPlace.Shared"/>): session K2 found that Excel 365 shares no formula with a 3-D reference, which
/// covers the <c>PtgRef3d</c> and <c>PtgArea3d</c>, and no file shows the others there; a structured reference with an
/// invalid reference's or another workbook's flag, or with a space inside the brackets around a lone row specifier or the
/// table's data alone (<see cref="WriteList"/>, whose other forms K2's fidelity probe shows or composes, the user's
/// decision of 2026-12-01); and another workbook's name (<see cref="FormulaContext"/>).
/// </para>
/// </remarks>
internal sealed class FormulaDecompiler
{
	/// <summary>The most bytes a formula's text takes, as UTF-8: past it the formula can't be rendered (recommendation 26).</summary>
	public const int MaxText = 65536;

	/// <summary><c>PtgAttrSpace</c> kinds written before an operand's text or an operator's symbol: 0 to 5.</summary>
	private const int SpacesAll = 0b111111;

	/// <summary>Kinds written before a function's name: spaces and line breaks before the next token (0, 1).</summary>
	private const int SpacesLead = 0b000011;

	/// <summary>Kinds written before a function's <c>(</c> (2, 3).</summary>
	private const int SpacesOpen = 0b001100;

	/// <summary>Kinds written before a parenthesis's <c>(</c>: before the next token and before <c>(</c> (0 to 3).</summary>
	private const int SpacesParen = 0b001111;

	/// <summary>Kinds written before a <c>)</c> (4, 5).</summary>
	private const int SpacesClose = 0b110000;

	/// <summary>The workbook's names, sheets, extern sheets and tables.</summary>
	private readonly FormulaContext context;

	/// <summary>Whether the tokens are BIFF12's.</summary>
	private readonly bool biff12;

	/// <summary>The grid's last row's index.</summary>
	private readonly int lastRow;

	/// <summary>The grid's last column's index.</summary>
	private readonly int lastColumn;

	/// <summary>The nodes of the formula being rendered.</summary>
	private Node[] nodes = new Node[16];

	/// <summary>The first pass's stack: the nodes whose values aren't operands of another yet.</summary>
	private int[] stack = new int[16];

	/// <summary>The second pass's stack: the nodes being written, the root first.</summary>
	private Frame[] frames = new Frame[16];

	/// <summary>The offsets of the formula's <c>PtgAttrSpace</c> tokens, in order.</summary>
	private int[] spaces = new int[8];

	/// <summary>The text.</summary>
	private byte[] text = new byte[256];

	/// <summary>The bytes of <see cref="text"/> written.</summary>
	private int length;

	/// <summary>Whether the text has passed <see cref="MaxText"/>: then nothing more is written.</summary>
	private bool full;

	/// <summary>Creates the decompiler of a workbook's formulas: one for each reader, since it holds the text it rendered last.</summary>
	/// <param name="context">The workbook's names, sheets, extern sheets and tables.</param>
	public FormulaDecompiler(FormulaContext context)
	{
		this.context = context;
		biff12 = context.Layout == FormulaLayout.Biff12;
		lastRow = biff12 ? CellReference.MaxRow - 1 : 65535;
		lastColumn = biff12 ? CellReference.MaxColumns - 1 : 255;
	}

	/// <summary>What a node of a formula is.</summary>
	private enum NodeKind : byte
	{
		/// <summary>An operand: a constant, a reference, a name, a table: its token's text.</summary>
		Operand,

		/// <summary>A missing argument (<c>PtgMissArg</c>): no text.</summary>
		Missing,

		/// <summary>An array constant (<c>PtgArray</c>), from the extra data.</summary>
		Array,

		/// <summary>A binary operator between its two operands.</summary>
		Binary,

		/// <summary><c>+</c> or <c>-</c> before its operand.</summary>
		Prefix,

		/// <summary><c>%</c> after its operand.</summary>
		Percent,

		/// <summary>Its operand in parentheses.</summary>
		Paren,

		/// <summary>A function of the table, its arguments in parentheses.</summary>
		Function,

		/// <summary>The user-defined slot's call: its first operand, called with the rest.</summary>
		Call,
	}

	/// <summary>
	/// Why the last formula couldn't be rendered, as a clause naming the token and its offset among the formula's tokens
	/// (<c>its formula's PtgFunc at byte 7 calls function 999, which isn't in Excel's function table</c>), or
	/// <see langword="null"/> after a rendering.
	/// </summary>
	public string? Error { get; private set; }

	/// <summary>Renders a formula's tokens as an <c>.xlsx</c>'s text.</summary>
	/// <param name="tokens">The tokens (<c>rgce</c>), of the context's layout.</param>
	/// <param name="extra">The extra data (<c>rgcb</c>): array constants and the like, in their tokens' order.</param>
	/// <param name="place">Where the formula is: a cell, or a defined name.</param>
	/// <param name="rendered">The text, UTF-8, without <c>=</c>: the decompiler's own buffer, valid until its next call.</param>
	/// <returns>Whether the formula could be rendered; when not, <see cref="Error"/> says why.</returns>
	public bool TryRender(ReadOnlySpan<byte> tokens, ReadOnlySpan<byte> extra, FormulaPlace place, out ReadOnlySpan<byte> rendered)
	{
		rendered = default;
		Error = null;
		length = 0;
		full = false;
		try
		{
			var root = Parse(tokens, extra, out var trailing, out var trailingCount);
			Emit(tokens, extra, place, root);
			WriteSpaces(tokens, trailing, trailingCount, SpacesAll);
		}
		catch (FormulaFault fault)
		{
			Error = fault.Message;

			return false;
		}

		if (full)
		{
			Error = "its formula's text passes 65,536 bytes";

			return false;
		}

		rendered = text.AsSpan(0, length);

		return true;
	}

	/// <summary>Renders a formula's tokens as a string: a defined name's text, at the open.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="extra">The extra data.</param>
	/// <param name="place">Where the formula is.</param>
	/// <returns>The text, or <see langword="null"/> when it can't be rendered (<see cref="Error"/> says why).</returns>
	public string? Render(ReadOnlySpan<byte> tokens, ReadOnlySpan<byte> extra, FormulaPlace place) =>
		TryRender(tokens, extra, place, out _) ? Encoding.UTF8.GetString(text, 0, length) : null;

	/// <summary>The name of a token, for errors: [MS-XLS]'s or [MS-XLSB]'s, without its class.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The token's offset.</param>
	/// <returns>The name.</returns>
	private string TokenName(ReadOnlySpan<byte> tokens, int at)
	{
		var ptg = tokens[at];
		var next = at + 1 < tokens.Length ? tokens[at + 1] : -1;

		return ptg switch
		{
			0x01 => "PtgExp",
			0x02 => "PtgTbl",
			0x03 => "PtgAdd",
			0x04 => "PtgSub",
			0x05 => "PtgMul",
			0x06 => "PtgDiv",
			0x07 => "PtgPower",
			0x08 => "PtgConcat",
			0x09 => "PtgLt",
			0x0A => "PtgLe",
			0x0B => "PtgEq",
			0x0C => "PtgGe",
			0x0D => "PtgGt",
			0x0E => "PtgNe",
			0x0F => "PtgIsect",
			0x10 => "PtgUnion",
			0x11 => "PtgRange",
			0x12 => "PtgUplus",
			0x13 => "PtgUminus",
			0x14 => "PtgPercent",
			0x15 => "PtgParen",
			0x16 => "PtgMissArg",
			0x17 => "PtgStr",
			0x18 => biff12 && next == 0x19 ? "PtgList" : $"extended token 0x18 0x{next:X2}",
			0x19 => next switch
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
			},
			0x1C => "PtgErr",
			0x1D => "PtgBool",
			0x1E => "PtgInt",
			0x1F => "PtgNum",
			>= 0x20 and < 0x80 => (ptg & 0x1F) switch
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
			},
			_ => $"token 0x{ptg:X2}",
		};
	}

	/// <summary>The failure of a token.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The token's offset.</param>
	/// <param name="what">What is wrong with it, as a predicate: <c>calls function 999, which ...</c>.</param>
	/// <returns>The failure, to throw.</returns>
	private FormulaFault Fault(ReadOnlySpan<byte> tokens, int at, string what) => new($"its formula's {TokenName(tokens, at)} at byte {at} {what}");

	/// <summary>
	/// The failure of a group's token alone (a <c>PtgExp</c>, or a data table's <c>PtgTbl</c>). A reader takes such a cell to
	/// its group when <see cref="ParsedFormula.TryReadAnchor"/> reads its anchor, so the token reaches the decompiler only
	/// when that fails (BIFF12's anchor past the grid, or without its <c>PtgExtraCol</c>) or in a formula that isn't a cell's
	/// own (a name's, a group's); the failure says which, where it once said "isn't alone" (step 18x's finding 2, corrected
	/// with step 21).
	/// </summary>
	/// <param name="tokens">The tokens: the one token, 5 bytes.</param>
	/// <param name="extra">The extra data.</param>
	/// <returns>The failure, to throw.</returns>
	private FormulaFault AloneFault(ReadOnlySpan<byte> tokens, ReadOnlySpan<byte> extra)
	{
		if (biff12)
		{
			var stored = UInt32(tokens, 1);
			if (stored > lastRow)
			{
				return Fault(tokens, 0, $"points at its group's anchor at row {(long)stored + 1}, past the grid's {lastRow + 1}");
			}

			if (extra.Length < 4)
			{
				return Fault(tokens, 0, $"needs its PtgExtraCol's 4 bytes, and its formula's extra data has {extra.Length} left");
			}

			var column = UInt32(extra, 0);
			if (column > lastColumn)
			{
				return Fault(tokens, 0, $"points at its group's anchor at column {(long)column + 1}, past the grid's {lastColumn + 1}");
			}
		}

		return Fault(tokens, 0, "is alone, and has no text of its own: a cell of a group holds it as its whole formula, for its group's formula, and nothing else does");
	}

	/// <summary>The layout's specification, for errors: "[MS-XLS]'s" or "[MS-XLSB]'s".</summary>
	private string Specification => biff12 ? "[MS-XLSB]'s" : "[MS-XLS]'s";

	/// <summary>The bytes of a reference's row field: 4 in BIFF12, 2 in BIFF8.</summary>
	private int RowSize => biff12 ? 4 : 2;

	/// <summary>Reads a 2-byte unsigned integer.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <param name="at">Its offset.</param>
	/// <returns>The value.</returns>
	private static ushort UInt16(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt16LittleEndian(bytes.Slice(at));

	/// <summary>Reads a 4-byte unsigned integer.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <param name="at">Its offset.</param>
	/// <returns>The value.</returns>
	private static uint UInt32(ReadOnlySpan<byte> bytes, int at) => BinaryPrimitives.ReadUInt32LittleEndian(bytes.Slice(at));

	/// <summary>The first pass: the tokens into nodes, each operator's operands linked to it.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="extra">The extra data.</param>
	/// <param name="trailing">The first of the spaces after the last token that writes text, in <see cref="spaces"/>.</param>
	/// <param name="trailingCount">How many there are.</param>
	/// <returns>The root node: the formula's value.</returns>
	/// <exception cref="FormulaFault">A token can't be rendered.</exception>
	private int Parse(ReadOnlySpan<byte> tokens, ReadOnlySpan<byte> extra, out int trailing, out int trailingCount)
	{
		if (tokens.IsEmpty)
		{
			throw new FormulaFault("its formula has no tokens");
		}

		if (tokens.Length > ParsedFormula.MaxTokens)
		{
			throw new FormulaFault($"its formula's tokens, {tokens.Length} bytes, pass 16,384");
		}

		var count = 0;
		var depth = 0;
		var spaceCount = 0;
		var pending = 0;
		var extraAt = 0;
		var position = 0;
		var memory = false;
		var arrayAfterMemory = false;
		while (position < tokens.Length)
		{
			var start = position;
			var ptg = tokens[start];
			var size = Size(tokens, start);
			position += size;
			var kind = NodeKind.Operand;
			var operands = 0;
			var info = 0;
			switch (ptg)
			{
				case 0x01:
				case 0x02:
					throw start == 0 && position == tokens.Length ? AloneFault(tokens, extra) : Fault(tokens, start, "isn't alone: a cell of a group holds it as its whole formula, for its group's formula, and nothing else does");
				case >= 0x03 and <= 0x11:
					kind = NodeKind.Binary;
					operands = 2;

					break;
				case 0x12:
				case 0x13:
					kind = NodeKind.Prefix;
					operands = 1;

					break;
				case 0x14:
					kind = NodeKind.Percent;
					operands = 1;

					break;
				case 0x15:
					kind = NodeKind.Paren;
					operands = 1;

					break;
				case 0x16:
					kind = NodeKind.Missing;

					break;
				case 0x19:
					var attribute = tokens[start + 1];
					if (attribute is 0x40 or 0x41)
					{
						if (tokens[start + 2] > 6)
						{
							throw Fault(tokens, start, $"is of kind {tokens[start + 2]}, which isn't one of {Specification}");
						}

						if (spaceCount == spaces.Length)
						{
							Array.Resize(ref spaces, 2 * spaces.Length);
						}

						spaces[spaceCount++] = start;

						continue;
					}

					if (attribute != 0x10)
					{
						// PtgAttrSemi, If, IfError, Choose, Goto and Baxcel write nothing.
						continue;
					}

					kind = NodeKind.Function;
					operands = 1;
					info = 4;

					break;
				case >= 0x20:
					switch (ptg & 0x1F)
					{
						case 0x00:
							kind = NodeKind.Array;
							info = extraAt;
							extraAt += ArraySize(tokens, start, extra, extraAt);
							arrayAfterMemory |= memory;

							break;
						case 0x01:
							info = UInt16(tokens, start + 1);
							if (info == FunctionTable.UserDefined || !FunctionTable.TryGet(info, out _, out operands))
							{
								throw Fault(tokens, start, $"calls function {info}, which isn't in Excel's function table");
							}

							if (operands == FunctionTable.Variable)
							{
								throw Fault(tokens, start, $"calls {FunctionTable.Name(info)}, whose number of arguments varies, so that only a PtgFuncVar can count them");
							}

							kind = NodeKind.Function;

							break;
						case 0x02:
							operands = biff12 ? tokens[start + 1] : tokens[start + 1] & 0x7F;
							var tab = UInt16(tokens, start + 2);
							if ((tab & 0x8000) != 0)
							{
								throw Fault(tokens, start, $"calls macro command {tab & 0x7FFF} (Cetab), which only a macro sheet holds");
							}

							info = tab;
							if (info == FunctionTable.UserDefined)
							{
								if (operands == 0)
								{
									throw Fault(tokens, start, "calls the user-defined slot without naming its function");
								}

								kind = NodeKind.Call;
							}
							else if (FunctionTable.TryGet(info, out _, out _))
							{
								kind = NodeKind.Function;
							}
							else
							{
								throw Fault(tokens, start, $"calls function {info}, which isn't in Excel's function table");
							}

							break;
						case 0x06:
							memory = true;
							extraAt += MemorySize(tokens, start, extra, extraAt);
							CheckSubexpression(tokens, start, size, UInt16(tokens, start + 5));

							continue;
						case 0x07:
						case 0x08:
							CheckSubexpression(tokens, start, size, UInt16(tokens, start + 5));

							continue;
						case 0x09:
							CheckSubexpression(tokens, start, size, UInt16(tokens, start + 1));

							continue;
					}

					break;
			}

			if (depth < operands)
			{
				throw Fault(tokens, start, $"takes {operands} operands, and its formula has {depth} before it");
			}

			if (count == nodes.Length)
			{
				Array.Resize(ref nodes, 2 * nodes.Length);
			}

			ref var node = ref nodes[count];
			node.Kind = kind;
			node.Token = start;
			node.Info = info;
			node.First = -1;
			node.Next = -1;
			node.Spaces = pending;
			node.SpaceCount = spaceCount - pending;
			pending = spaceCount;
			if (operands > 0)
			{
				var from = depth - operands;
				node.First = stack[from];
				for (var i = from; i < depth - 1; i++)
				{
					nodes[stack[i]].Next = stack[i + 1];
				}

				depth = from;
			}

			if (depth == stack.Length)
			{
				Array.Resize(ref stack, 2 * stack.Length);
			}

			stack[depth++] = count++;
		}

		if (depth != 1 || nodes[stack[0]].Kind == NodeKind.Missing)
		{
			throw new FormulaFault(depth <= 1 ? "its formula's tokens give no value" : $"its formula's tokens leave {depth} values, not one");
		}

		// An array constant after a PtgMemArea takes its extra data only if the PtgMemArea had its own: POI's HSSF writes none,
		// and the array would read the wrong bytes. Excel's extra data is exactly what its tokens take.
		if (arrayAfterMemory && extraAt != extra.Length)
		{
			throw new FormulaFault($"its formula's extra data, {extra.Length} bytes, isn't the {extraAt} its tokens take: a PtgMemArea without its PtgExtraMem, before an array constant, isn't read");
		}

		if (frames.Length < count + 1)
		{
			frames = new Frame[Math.Max(count + 1, 2 * frames.Length)];
		}

		trailing = pending;
		trailingCount = spaceCount - pending;

		return stack[0];
	}

	/// <summary>A token's size, its type byte included, checked against the bytes the formula has left.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The token's offset.</param>
	/// <returns>The size.</returns>
	/// <exception cref="FormulaFault">The token is unknown, or runs past the formula's end.</exception>
	private int Size(ReadOnlySpan<byte> tokens, int at)
	{
		var ptg = tokens[at];
		var left = tokens.Length - at;
		var size = ptg switch
		{
			0x01 or 0x02 => 5,
			>= 0x03 and <= 0x16 => 1,
			0x17 => 3,
			0x18 when biff12 => 2,
			0x19 => 4,
			0x1C or 0x1D => 2,
			0x1E => 3,
			0x1F => 9,
			>= 0x20 and < 0x80 => (ptg & 0x1F) switch
			{
				0x00 => biff12 ? 15 : 8,
				0x01 => 3,
				0x02 => 4,
				0x03 => 5,
				0x04 or 0x0A or 0x0C => biff12 ? 7 : 5,
				0x05 or 0x0B or 0x0D => biff12 ? 13 : 9,
				0x06 or 0x07 or 0x08 => 7,
				0x09 => 3,
				0x19 => 7,
				0x1A or 0x1C => biff12 ? 9 : 7,
				0x1B or 0x1D => biff12 ? 15 : 11,
				_ => 0,
			},
			_ => 0,
		};

		if (size == 0 && ptg == 0x18)
		{
			throw Fault(tokens, at, "is one of [MS-XLS]'s extended tokens (PtgElf, PtgSxName), which a cell's formula doesn't hold, and isn't read");
		}

		if (size == 0)
		{
			throw Fault(tokens, at, $"is no token of {Specification}");
		}

		if (size > left)
		{
			throw Fault(tokens, at, $"needs {size} bytes, and its formula has {left} left");
		}

		// The sizes that the token's first bytes give.
		switch (ptg)
		{
			case 0x17:
				size = biff12 ? 3 + (2 * UInt16(tokens, at + 1)) : 3 + ((tokens[at + 2] & 1) != 0 ? 2 : 1) * tokens[at + 1];

				break;
			case 0x18:
				if (tokens[at + 1] != 0x19)
				{
					throw Fault(tokens, at, "isn't a PtgList, the one extended token of a cell's formula");
				}

				size = 14;

				break;
			case 0x19:
				var attribute = tokens[at + 1];
				if (attribute == 0x04)
				{
					size = 4 + (2 * (UInt16(tokens, at + 2) + 1));
				}
				else if (attribute is not (0x01 or 0x02 or 0x08 or 0x10 or 0x20 or 0x40 or 0x41) && !(biff12 && attribute == 0x80))
				{
					// [MS-XLSB]'s PtgAttrIfError (0x80), IFERROR's mark as PtgAttrIf is IF's, is BIFF12's alone (session K2's catalog.xlsb).
					throw Fault(tokens, at, $"is of type 0x{attribute:X2}, which isn't one of {Specification}");
				}

				break;
		}

		if (size > left)
		{
			throw Fault(tokens, at, $"needs {size} bytes, and its formula has {left} left");
		}

		return size;
	}

	/// <summary>Checks that a <c>PtgMem*</c> token's subexpression, which follows it, ends within the formula.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The token's offset.</param>
	/// <param name="size">The token's size.</param>
	/// <param name="cce">The subexpression's bytes.</param>
	/// <exception cref="FormulaFault">The subexpression runs past the formula's end.</exception>
	private void CheckSubexpression(ReadOnlySpan<byte> tokens, int at, int size, int cce)
	{
		var left = tokens.Length - at - size;
		if (cce > left)
		{
			throw Fault(tokens, at, $"has a subexpression of {cce} bytes, and its formula has {left} after it");
		}
	}

	/// <summary>
	/// The size of a <c>PtgMemArea</c>'s extra data (<c>PtgExtraMem</c>): a count, then that many blocks. Excel writes one for
	/// each <c>PtgMemArea</c>; POI's HSSF writes none (<c>poi/typed.xls</c>'s <c>Numbers!B43</c>), so a <c>PtgMemArea</c>
	/// with no extra data left has none. The blocks are never rendered: the subexpression after the token is.
	/// </summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The token's offset.</param>
	/// <param name="extra">The extra data.</param>
	/// <param name="from">Where its extra data starts.</param>
	/// <returns>The size: 0 when the extra data has ended.</returns>
	/// <exception cref="FormulaFault">The extra data runs past its end.</exception>
	private int MemorySize(ReadOnlySpan<byte> tokens, int at, ReadOnlySpan<byte> extra, int from)
	{
		var left = extra.Length - from;
		var countSize = biff12 ? 4 : 2;
		if (left == 0)
		{
			return 0;
		}

		if (left < countSize)
		{
			throw Fault(tokens, at, $"needs its PtgExtraMem's count, and its formula's extra data has {left} bytes left");
		}

		var blocks = biff12 ? UInt32(extra, from) : UInt16(extra, from);
		var size = countSize + ((long)blocks * (biff12 ? 16 : 8));
		if (size > left)
		{
			throw Fault(tokens, at, $"has a PtgExtraMem of {blocks} blocks, {size} bytes, and its formula's extra data has {left} left");
		}

		return (int)size;
	}

	/// <summary>
	/// The size of a <c>PtgArray</c>'s extra data (<c>PtgExtraArray</c>), each value checked: in BIFF12 the rows and the
	/// columns, 4 bytes each, then each value's type and value (a number 8 bytes, a string a 2-byte count and UTF-16, a
	/// boolean 1 byte, an error 1 byte and 3 unused [the sizes of the boolean and the error from memory]); in BIFF8 the
	/// columns less 1 in a byte and the rows less 1 in 2 bytes, then each value's type and 8 bytes (an empty value, a number,
	/// a boolean or an error, the last two padded) or a string (a 2-byte count, flags, Latin-1 or UTF-16).
	/// </summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The token's offset.</param>
	/// <param name="extra">The extra data.</param>
	/// <param name="from">Where its extra data starts.</param>
	/// <returns>The size.</returns>
	/// <exception cref="FormulaFault">The counts pass what the extra data holds, or a value is of no type, or runs past its end.</exception>
	private int ArraySize(ReadOnlySpan<byte> tokens, int at, ReadOnlySpan<byte> extra, int from)
	{
		var left = extra.Length - from;
		var header = biff12 ? 8 : 3;
		if (left < header)
		{
			throw Fault(tokens, at, $"needs its PtgExtraArray's {header} bytes of counts, and its formula's extra data has {left} left");
		}

		var rows = biff12 ? (long)UInt32(extra, from) : UInt16(extra, from + 1) + 1L;
		var columns = biff12 ? (long)UInt32(extra, from + 4) : extra[from] + 1L;
		// Each value takes at least 2 bytes (BIFF12's boolean) or 4 (BIFF8's empty string). Bounded without multiplying the
		// counts, whose product passes a long's range.
		var budget = (left - header) / (biff12 ? 2 : 4);
		if (rows == 0 || columns == 0 || rows > budget || columns > budget / rows)
		{
			throw Fault(tokens, at, $"has {rows} rows by {columns} columns of values, and its formula's extra data has {left - header} bytes for them");
		}

		var position = from + header;
		for (var i = 0L; i < rows * columns; i++)
		{
			position += ValueSize(tokens, at, extra, position);
		}

		return position - from;
	}

	/// <summary>The size of an array constant's value (<c>SerAr</c>), its type byte included.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The <c>PtgArray</c>'s offset.</param>
	/// <param name="extra">The extra data.</param>
	/// <param name="from">The value's offset.</param>
	/// <returns>The size.</returns>
	/// <exception cref="FormulaFault">The value is of no type, or runs past the extra data's end.</exception>
	private int ValueSize(ReadOnlySpan<byte> tokens, int at, ReadOnlySpan<byte> extra, int from)
	{
		var left = extra.Length - from;
		if (left < 1)
		{
			throw Fault(tokens, at, "has a value past its formula's extra data");
		}

		var type = extra[from];
		var size = biff12
			? type switch
			{
				0x00 => 9,
				0x01 => left >= 3 ? 3 + (2 * UInt16(extra, from + 1)) : 3,
				0x02 => 2,
				0x04 => 5,
				_ => 0,
			}
			: type switch
			{
				0x00 or 0x01 or 0x04 or 0x10 => 9,
				0x02 => left >= 4 ? 4 + ((extra[from + 3] & 1) != 0 ? 2 : 1) * UInt16(extra, from + 1) : 4,
				_ => 0,
			};

		if (size == 0)
		{
			throw Fault(tokens, at, $"has a value of type 0x{type:X2}, which is no value's");
		}

		if (size > left)
		{
			throw Fault(tokens, at, $"has a value of {size} bytes, and its formula's extra data has {left} left");
		}

		return size;
	}

	/// <summary>The second pass: each node's text in order, from the root, through an explicit stack.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="extra">The extra data.</param>
	/// <param name="place">Where the formula is.</param>
	/// <param name="root">The root node.</param>
	/// <exception cref="FormulaFault">A token can't be rendered.</exception>
	private void Emit(ReadOnlySpan<byte> tokens, ReadOnlySpan<byte> extra, FormulaPlace place, int root)
	{
		var top = 0;
		frames[top++] = new Frame(root);
		while (top > 0)
		{
			ref var frame = ref frames[top - 1];
			ref var node = ref nodes[frame.Node];
			switch (node.Kind)
			{
				case NodeKind.Operand:
					WriteSpaces(tokens, node.Spaces, node.SpaceCount, SpacesAll);
					WriteOperand(tokens, node.Token, place);
					top--;

					break;
				case NodeKind.Missing:
					WriteSpaces(tokens, node.Spaces, node.SpaceCount, SpacesAll);
					top--;

					break;
				case NodeKind.Array:
					WriteSpaces(tokens, node.Spaces, node.SpaceCount, SpacesAll);
					WriteArray(tokens, node.Token, extra, node.Info);
					top--;

					break;
				case NodeKind.Binary:
					if (frame.Stage == 0)
					{
						frame.Stage = 1;
						frames[top++] = new Frame(node.First);
					}
					else if (frame.Stage == 1)
					{
						frame.Stage = 2;
						WriteSpaces(tokens, node.Spaces, node.SpaceCount, SpacesAll);
						WriteOperator(tokens[node.Token]);
						frames[top++] = new Frame(nodes[node.First].Next);
					}
					else
					{
						top--;
					}

					break;
				case NodeKind.Prefix:
					if (frame.Stage == 0)
					{
						frame.Stage = 1;
						WriteSpaces(tokens, node.Spaces, node.SpaceCount, SpacesAll);
						Write(tokens[node.Token] == 0x12 ? (byte)'+' : (byte)'-');
						frames[top++] = new Frame(node.First);
					}
					else
					{
						top--;
					}

					break;
				case NodeKind.Percent:
					if (frame.Stage == 0)
					{
						frame.Stage = 1;
						frames[top++] = new Frame(node.First);
					}
					else
					{
						WriteSpaces(tokens, node.Spaces, node.SpaceCount, SpacesAll);
						Write((byte)'%');
						top--;
					}

					break;
				case NodeKind.Paren:
					if (frame.Stage == 0)
					{
						frame.Stage = 1;
						WriteSpaces(tokens, node.Spaces, node.SpaceCount, SpacesParen);
						Write((byte)'(');
						frames[top++] = new Frame(node.First);
					}
					else
					{
						WriteSpaces(tokens, node.Spaces, node.SpaceCount, SpacesClose);
						Write((byte)')');
						top--;
					}

					break;
				case NodeKind.Function:
					if (frame.Stage == 0)
					{
						frame.Stage = 1;
						frame.Child = node.First;
						WriteSpaces(tokens, node.Spaces, node.SpaceCount, SpacesLead);
						FunctionTable.TryGet(node.Info, out var name, out _);
						Write(name);
						WriteSpaces(tokens, node.Spaces, node.SpaceCount, SpacesOpen);
						Write((byte)'(');
					}
					else
					{
						top = Argument(tokens, ref frame, node.First, node.Spaces, node.SpaceCount, top);
					}

					break;
				default:
					// The user-defined slot's call: the function first, then its arguments.
					if (frame.Stage == 0)
					{
						frame.Stage = 1;
						WriteSpaces(tokens, node.Spaces, node.SpaceCount, SpacesLead);
						frames[top++] = new Frame(node.First);
					}
					else if (frame.Stage == 1)
					{
						frame.Stage = 2;
						frame.Child = nodes[node.First].Next;
						WriteSpaces(tokens, node.Spaces, node.SpaceCount, SpacesOpen);
						Write((byte)'(');
					}
					else
					{
						top = Argument(tokens, ref frame, nodes[node.First].Next, node.Spaces, node.SpaceCount, top);
					}

					break;
			}
		}
	}

	/// <summary>Goes on with a function's arguments: the next one after a <c>,</c>, or the <c>)</c> after the last.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="frame">The function's frame, whose <see cref="Frame.Child"/> is the next argument.</param>
	/// <param name="first">The function's first argument, which has no <c>,</c> before it.</param>
	/// <param name="firstSpace">The function's first space, in <see cref="spaces"/>.</param>
	/// <param name="spaceCount">Its spaces.</param>
	/// <param name="top">The frames on the stack.</param>
	/// <returns>The frames on the stack after.</returns>
	private int Argument(ReadOnlySpan<byte> tokens, ref Frame frame, int first, int firstSpace, int spaceCount, int top)
	{
		if (frame.Child < 0)
		{
			WriteSpaces(tokens, firstSpace, spaceCount, SpacesClose);
			Write((byte)')');

			return top - 1;
		}

		if (frame.Child != first)
		{
			Write((byte)',');
		}

		var child = frame.Child;
		frame.Child = nodes[child].Next;
		frames[top] = new Frame(child);

		return top + 1;
	}

	/// <summary>Writes the spaces and line breaks of a node's <c>PtgAttrSpace</c> tokens of the kinds asked.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="first">The node's first space, in <see cref="spaces"/>.</param>
	/// <param name="count">Its spaces.</param>
	/// <param name="kinds">The kinds to write, a bit each.</param>
	private void WriteSpaces(ReadOnlySpan<byte> tokens, int first, int count, int kinds)
	{
		for (var i = first; i < first + count; i++)
		{
			var at = spaces[i];
			var kind = tokens[at + 2];
			if (((kinds >> kind) & 1) == 0)
			{
				continue;
			}

			var character = (kind & 1) == 0 ? (byte)' ' : (byte)'\n';
			for (var n = 0; n < tokens[at + 3]; n++)
			{
				Write(character);
			}
		}
	}

	/// <summary>Writes a binary operator's symbol.</summary>
	/// <param name="ptg">The token's byte: 0x03 to 0x11.</param>
	private void WriteOperator(byte ptg)
	{
		switch (ptg)
		{
			case 0x03:
				Write((byte)'+');

				break;
			case 0x04:
				Write((byte)'-');

				break;
			case 0x05:
				Write((byte)'*');

				break;
			case 0x06:
				Write((byte)'/');

				break;
			case 0x07:
				Write((byte)'^');

				break;
			case 0x08:
				Write((byte)'&');

				break;
			case 0x09:
				Write((byte)'<');

				break;
			case 0x0A:
				Write("<="u8);

				break;
			case 0x0B:
				Write((byte)'=');

				break;
			case 0x0C:
				Write(">="u8);

				break;
			case 0x0D:
				Write((byte)'>');

				break;
			case 0x0E:
				Write("<>"u8);

				break;
			case 0x0F:
				Write((byte)' ');

				break;
			case 0x10:
				Write((byte)',');

				break;
			default:
				Write((byte)':');

				break;
		}
	}

	/// <summary>Writes an operand's text: a constant, a reference, a name or a table.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The token's offset.</param>
	/// <param name="place">Where the formula is.</param>
	/// <exception cref="FormulaFault">The token can't be rendered.</exception>
	private void WriteOperand(ReadOnlySpan<byte> tokens, int at, FormulaPlace place)
	{
		var ptg = tokens[at];
		switch (ptg)
		{
			case 0x17:
				WriteString(tokens, at);

				return;
			case 0x18:
				WriteList(tokens, at);

				return;
			case 0x1C:
				var error = FormulaConstants.Error(tokens[at + 1]) ?? throw Fault(tokens, at, $"is error 0x{tokens[at + 1]:X2}, which isn't one of Excel's");
				WriteAscii(error);

				return;
			case 0x1D:
				if (tokens[at + 1] > 1)
				{
					throw Fault(tokens, at, $"is {tokens[at + 1]}, not 0 or 1");
				}

				Write(tokens[at + 1] == 1 ? "TRUE"u8 : "FALSE"u8);

				return;
			case 0x1E:
				WriteNumber(UInt16(tokens, at + 1));

				return;
			case 0x1F:
				Span<byte> number = stackalloc byte[FormulaNumber.MaxLength];
				if (!FormulaNumber.TryFormat(BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(tokens.Slice(at + 1))), number, out var written))
				{
					throw Fault(tokens, at, "is a NaN or an infinity, which no formula holds");
				}

				Write(number.Slice(0, written));

				return;
		}

		switch (ptg & 0x1F)
		{
			case 0x03:
				WriteName(tokens, at, place);

				break;
			case 0x19:
				if (!context.TryGetExternName(UInt16(tokens, at + 1), UInt32(tokens, at + 3), out var name, out var problem))
				{
					throw Fault(tokens, at, problem!);
				}

				Write(name);

				break;
			case 0x04:
				RefuseRelativeInShared(tokens, at, at + 1 + RowSize, 1, place);
				WriteCell(tokens, at, at + 1, place, false);

				break;
			case 0x05:
				RefuseRelativeInShared(tokens, at, at + 1 + (2 * RowSize), 2, place);
				WriteArea(tokens, at, at + 1, place, false);

				break;
			case 0x0C:
				WriteCell(tokens, at, at + 1, place, true);

				break;
			case 0x0D:
				WriteArea(tokens, at, at + 1, place, true);

				break;
			case 0x1A:
			case 0x1B:
				RefuseRelativeInShared(tokens, at, at + 3 + ((ptg & 0x1F) == 0x1A ? RowSize : 2 * RowSize), (ptg & 0x1F) == 0x1A ? 1 : 2, place);
				if (!WriteSheets(tokens, at))
				{
					// A deleted sheet's: #REF! alone, as Excel's .xlsx holds it (the fidelity probe's Errors!D3 and D4).
					Write("#REF!"u8);

					break;
				}

				if ((ptg & 0x1F) == 0x1A)
				{
					WriteCell(tokens, at, at + 3, place, false);
				}
				else
				{
					WriteArea(tokens, at, at + 3, place, false);
				}

				break;
			case 0x1C:
			case 0x1D:
				WriteSheets(tokens, at);
				Write("#REF!"u8);

				break;
			default:
				// PtgRefErr and PtgAreaErr.
				Write("#REF!"u8);

				break;
		}
	}

	/// <summary>Writes a 3-D reference's sheets and <c>!</c>, through its extern sheet.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The token's offset: <c>ixti</c> follows its byte.</param>
	/// <returns>Whether it wrote them; <see langword="false"/> for a deleted sheet's, which writes nothing.</returns>
	/// <exception cref="FormulaFault">The extern sheet is past the workbook's, or names nothing a reference can render.</exception>
	private bool WriteSheets(ReadOnlySpan<byte> tokens, int at)
	{
		var ixti = UInt16(tokens, at + 1);
		if (ixti >= context.ExternCount)
		{
			throw Fault(tokens, at, $"names extern sheet {ixti}, past the workbook's {context.ExternCount}");
		}

		switch (context.Extern(ixti, out var sheets, out var problem))
		{
			case FormulaContext.ExternState.Sheets:
				Write(sheets);
				Write((byte)'!');

				return true;
			case FormulaContext.ExternState.Deleted:
				return false;
			default:
				throw Fault(tokens, at, $"names extern sheet {ixti}, which {problem}");
		}
	}

	/// <summary>Writes a defined name: <c>Sheet!</c> before a sheet's name used on another sheet.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The token's offset.</param>
	/// <param name="place">Where the formula is.</param>
	/// <exception cref="FormulaFault">The index is past the workbook's names.</exception>
	private void WriteName(ReadOnlySpan<byte> tokens, int at, FormulaPlace place)
	{
		var index = UInt32(tokens, at + 1);
		if (index == 0 || index > context.NameCount)
		{
			throw Fault(tokens, at, $"names name {index}, past the workbook's {context.NameCount}");
		}

		var scope = context.NameScope((int)index - 1);
		if (scope >= context.SheetCount)
		{
			throw Fault(tokens, at, $"names name {index}, whose sheet, {scope}, is past the workbook's {context.SheetCount}");
		}

		if (scope >= 0 && scope != place.Sheet)
		{
			Write(context.Sheet(scope));
			Write((byte)'!');
		}

		Write(context.Name((int)index - 1));
	}

	/// <summary>Writes a cell's reference: its column and row, each with <c>$</c> unless relative.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="token">The token's offset, for errors.</param>
	/// <param name="at">The location's offset: a row, then a column word.</param>
	/// <param name="place">Where the formula is.</param>
	/// <param name="offset">Whether the relative row and column are offsets from the place (<c>PtgRefN</c>).</param>
	/// <exception cref="FormulaFault">The cell is past the grid.</exception>
	private void WriteCell(ReadOnlySpan<byte> tokens, int token, int at, FormulaPlace place, bool offset)
	{
		var stored = biff12 ? UInt32(tokens, at) : UInt16(tokens, at);
		var word = UInt16(tokens, at + (biff12 ? 4 : 2));
		var row = Row(tokens, token, stored, word, place, offset);
		var column = Column(tokens, token, word, place, offset);
		WriteColumn(column, word);
		WriteRow(row, word);
	}

	/// <summary>
	/// Writes a block's reference: <c>A1:B2</c>, or whole rows (<c>1:1</c>) when it covers every column and its columns are
	/// alike in being relative, or whole columns (<c>K:K</c>) when it covers every row and its rows are alike, as decision
	/// 23's renderer of names judged them.
	/// </summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="token">The token's offset, for errors.</param>
	/// <param name="at">The block's offset: two rows, then two column words.</param>
	/// <param name="place">Where the formula is.</param>
	/// <param name="offset">Whether the relative rows and columns are offsets from the place (<c>PtgAreaN</c>).</param>
	/// <exception cref="FormulaFault">A corner is past the grid.</exception>
	private void WriteArea(ReadOnlySpan<byte> tokens, int token, int at, FormulaPlace place, bool offset)
	{
		var rowSize = biff12 ? 4 : 2;
		var firstStored = biff12 ? UInt32(tokens, at) : UInt16(tokens, at);
		var lastStored = biff12 ? UInt32(tokens, at + 4) : UInt16(tokens, at + 2);
		var firstWord = UInt16(tokens, at + (2 * rowSize));
		var lastWord = UInt16(tokens, at + (2 * rowSize) + 2);
		var firstRow = Row(tokens, token, firstStored, firstWord, place, offset);
		var lastRowOf = Row(tokens, token, lastStored, lastWord, place, offset);
		var firstColumn = Column(tokens, token, firstWord, place, offset);
		var lastColumnOf = Column(tokens, token, lastWord, place, offset);
		if (firstColumn == 0 && lastColumnOf == lastColumn && (firstWord & 0x4000) == (lastWord & 0x4000))
		{
			WriteRow(firstRow, firstWord);
			Write((byte)':');
			WriteRow(lastRowOf, lastWord);

			return;
		}

		if (firstRow == 0 && lastRowOf == lastRow && (firstWord & 0x8000) == (lastWord & 0x8000))
		{
			WriteColumn(firstColumn, firstWord);
			Write((byte)':');
			WriteColumn(lastColumnOf, lastWord);

			return;
		}

		WriteColumn(firstColumn, firstWord);
		WriteRow(firstRow, firstWord);
		Write((byte)':');
		WriteColumn(lastColumnOf, lastWord);
		WriteRow(lastRowOf, lastWord);
	}

	/// <summary>
	/// A reference's row: where it points in a cell's formula; for a relative one in a name, its offset from <c>A1</c>
	/// wrapped into the grid; for a relative one of a <c>PtgRefN</c> or <c>PtgAreaN</c>, its signed offset from the place's
	/// row, wrapped into the grid as Excel wraps a shared formula's.
	/// </summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="token">The token's offset, for errors.</param>
	/// <param name="stored">The row field.</param>
	/// <param name="word">The column word, whose bit 15 says whether the row is relative.</param>
	/// <param name="place">Where the formula is.</param>
	/// <param name="offset">Whether a relative row is an offset from the place.</param>
	/// <returns>The row's 0-based index.</returns>
	/// <exception cref="FormulaFault">The row is past the grid.</exception>
	private int Row(ReadOnlySpan<byte> tokens, int token, uint stored, ushort word, FormulaPlace place, bool offset)
	{
		if ((word & 0x8000) != 0)
		{
			if (offset)
			{
				var rows = lastRow + 1L;
				var delta = biff12 ? (long)(int)stored : (short)stored;

				return (int)((((place.Row + delta) % rows) + rows) % rows);
			}

			if (place.IsName)
			{
				return (int)(stored & (uint)lastRow);
			}
		}

		if (stored > lastRow)
		{
			throw Fault(tokens, token, $"points at row {(long)stored + 1}, past the grid's {lastRow + 1}");
		}

		return (int)stored;
	}

	/// <summary>
	/// A reference's column, as <see cref="Row"/> takes its row: in BIFF12 a 14-bit column (a signed offset when relative),
	/// in BIFF8 an 8-bit one (a signed byte when relative), an absolute one's 14 bits in the grid.
	/// </summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="token">The token's offset, for errors.</param>
	/// <param name="word">The column word: the column, then whether it (bit 14) and the row (bit 15) are relative.</param>
	/// <param name="place">Where the formula is.</param>
	/// <param name="offset">Whether a relative column is an offset from the place.</param>
	/// <returns>The column's 0-based index.</returns>
	/// <exception cref="FormulaFault">The column is past the grid.</exception>
	private int Column(ReadOnlySpan<byte> tokens, int token, ushort word, FormulaPlace place, bool offset)
	{
		if ((word & 0x4000) != 0)
		{
			if (offset)
			{
				var columns = lastColumn + 1;
				var delta = biff12 ? ((word & 0x3FFF) ^ 0x2000) - 0x2000 : (sbyte)(word & 0xFF);

				return (((place.Column + delta) % columns) + columns) % columns;
			}

			if (place.IsName)
			{
				return word & lastColumn;
			}
		}

		var column = word & 0x3FFF;
		if (column > lastColumn)
		{
			throw Fault(tokens, token, $"points at column {column + 1}, past the grid's {lastColumn + 1}");
		}

		return column;
	}

	/// <summary>Writes a column's letters, with <c>$</c> unless its word says it is relative.</summary>
	/// <param name="column">The column's index.</param>
	/// <param name="word">The column word, whose bit 14 says whether the column is relative.</param>
	private void WriteColumn(int column, ushort word)
	{
		if ((word & 0x4000) == 0)
		{
			Write((byte)'$');
		}

		// Bijective base 26: A is 1 and Z is 26, so AA follows Z.
		Span<byte> letters = stackalloc byte[3];
		var i = letters.Length;
		var n = column + 1;
		while (n > 0)
		{
			n--;
			letters[--i] = (byte)('A' + (n % 26));
			n /= 26;
		}

		Write(letters.Slice(i));
	}

	/// <summary>Writes a row's number, with <c>$</c> unless the column word says it is relative.</summary>
	/// <param name="row">The row's 0-based index.</param>
	/// <param name="word">The column word, whose bit 15 says whether the row is relative.</param>
	private void WriteRow(int row, ushort word)
	{
		if ((word & 0x8000) == 0)
		{
			Write((byte)'$');
		}

		WriteNumber((uint)row + 1);
	}

	/// <summary>Writes an unsigned integer's digits.</summary>
	/// <param name="value">The value.</param>
	private void WriteNumber(uint value)
	{
		Span<byte> digits = stackalloc byte[10];
		var i = digits.Length;
		do
		{
			digits[--i] = (byte)('0' + (value % 10));
			value /= 10;
		}
		while (value != 0);

		Write(digits.Slice(i));
	}

	/// <summary>Writes a <c>PtgStr</c> in quotes, its quotes doubled: BIFF12's UTF-16, or BIFF8's Latin-1 or UTF-16.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The token's offset.</param>
	private void WriteString(ReadOnlySpan<byte> tokens, int at)
	{
		ReadOnlySpan<byte> characters;
		bool utf16;
		if (biff12)
		{
			characters = tokens.Slice(at + 3, 2 * UInt16(tokens, at + 1));
			utf16 = true;
		}
		else
		{
			utf16 = (tokens[at + 2] & 1) != 0;
			characters = tokens.Slice(at + 3, utf16 ? 2 * tokens[at + 1] : tokens[at + 1]);
		}

		Write((byte)'"');
		WriteText(characters, utf16, true);
		Write((byte)'"');
	}

	/// <summary>Writes text as UTF-8, a lone surrogate as U+FFFD, each <c>"</c> doubled when asked.</summary>
	/// <param name="characters">The characters: UTF-16, little-endian, or Latin-1.</param>
	/// <param name="utf16">Whether they are UTF-16.</param>
	/// <param name="doubleQuotes">Whether to double each <c>"</c>, as a string constant does.</param>
	private void WriteText(ReadOnlySpan<byte> characters, bool utf16, bool doubleQuotes)
	{
		var unit = utf16 ? 2 : 1;
		var start = 0;
		for (var i = 0; i <= characters.Length; i += unit)
		{
			var end = i == characters.Length;
			var quote = !end && doubleQuotes && characters[i] == (byte)'"' && (!utf16 || characters[i + 1] == 0);
			if (!end && !quote)
			{
				continue;
			}

			// The characters before it, then the doubled quote.
			var piece = characters.Slice(start, i - start);
			var bytes = utf16 ? Biff12Text.Utf8Length(piece) : Biff8Text.Latin1Length(piece);
			if (Room(bytes))
			{
				var held = '\0';
				length += utf16 ? Biff12Text.Transcode(piece, text.AsSpan(length)) : Biff8Text.FromLatin1(piece, ref held, text.AsSpan(length));
			}

			if (quote)
			{
				Write("\"\""u8);
			}

			start = i + unit;
		}
	}

	/// <summary>Writes an array constant from its <c>PtgExtraArray</c>: <c>{1,2;3,4}</c>.</summary>
	/// <param name="tokens">The tokens, for a failure's name.</param>
	/// <param name="token">The <c>PtgArray</c>'s offset, which a failure names.</param>
	/// <param name="extra">The extra data.</param>
	/// <param name="from">Where its <c>PtgExtraArray</c> starts, its values checked by <see cref="ArraySize"/>.</param>
	/// <exception cref="FormulaFault">A value can't be rendered.</exception>
	private void WriteArray(ReadOnlySpan<byte> tokens, int token, ReadOnlySpan<byte> extra, int from)
	{
		var rows = biff12 ? (long)UInt32(extra, from) : UInt16(extra, from + 1) + 1L;
		var columns = biff12 ? (long)UInt32(extra, from + 4) : extra[from] + 1L;
		var position = from + (biff12 ? 8 : 3);
		Write((byte)'{');
		for (var row = 0L; row < rows; row++)
		{
			if (row > 0)
			{
				Write((byte)';');
			}

			for (var column = 0L; column < columns; column++)
			{
				if (column > 0)
				{
					Write((byte)',');
				}

				position += WriteValue(tokens, token, extra, position);
			}
		}

		Write((byte)'}');
	}

	/// <summary>Writes an array constant's value (<c>SerAr</c>).</summary>
	/// <param name="tokens">The tokens, for a failure's name.</param>
	/// <param name="token">The <c>PtgArray</c>'s offset, which a failure names (step 18x's finding 3, corrected with step 21).</param>
	/// <param name="extra">The extra data.</param>
	/// <param name="at">The value's offset: its type byte.</param>
	/// <returns>The value's size, its type byte included.</returns>
	/// <exception cref="FormulaFault">The value is an error that is no error's, a boolean other than 0 or 1, or a NaN or an infinity.</exception>
	private int WriteValue(ReadOnlySpan<byte> tokens, int token, ReadOnlySpan<byte> extra, int at)
	{
		var type = extra[at];
		var number = biff12 ? 0x00 : 0x01;
		var boolean = biff12 ? 0x02 : 0x04;
		var error = biff12 ? 0x04 : 0x10;
		if (type == number)
		{
			Span<byte> digits = stackalloc byte[FormulaNumber.MaxLength];
			if (!FormulaNumber.TryFormat(BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(extra.Slice(at + 1))), digits, out var written))
			{
				throw Fault(tokens, token, "has a NaN or an infinity, which no formula holds");
			}

			Write(digits.Slice(0, written));

			return 9;
		}

		if (type == boolean)
		{
			if (extra[at + 1] > 1)
			{
				throw Fault(tokens, token, $"has a boolean of {extra[at + 1]}, not 0 or 1");
			}

			Write(extra[at + 1] == 1 ? "TRUE"u8 : "FALSE"u8);

			return biff12 ? 2 : 9;
		}

		if (type == error)
		{
			var text = FormulaConstants.Error(extra[at + 1]) ?? throw Fault(tokens, token, $"has error 0x{extra[at + 1]:X2}, which isn't one of Excel's");
			WriteAscii(text);

			return biff12 ? 5 : 9;
		}

		if (type == 0x00)
		{
			// BIFF8's empty value.
			return 9;
		}

		// A string.
		ReadOnlySpan<byte> characters;
		bool utf16;
		int size;
		if (biff12)
		{
			characters = extra.Slice(at + 3, 2 * UInt16(extra, at + 1));
			utf16 = true;
			size = 3 + characters.Length;
		}
		else
		{
			utf16 = (extra[at + 3] & 1) != 0;
			var count = UInt16(extra, at + 1);
			characters = extra.Slice(at + 4, utf16 ? 2 * count : count);
			size = 4 + characters.Length;
		}

		Write((byte)'"');
		WriteText(characters, utf16, true);
		Write((byte)'"');

		return size;
	}

	/// <summary>
	/// Writes a <c>PtgList</c> (BIFF12), a structured reference, in the long form an <c>.xlsx</c> holds, as Excel's files show
	/// it (text.xlsx, typed.xlsx and messy.xlsx beside their <c>.xlsb</c> twins, and session K2's fidelity probe,
	/// <c>fidelity.xlsx</c> beside <c>fidelity.xlsb</c>): the table's data alone (<c>T[]</c>); one item alone in the outer
	/// brackets, a column (<c>T[Qty]</c>) or a row specifier (<c>T[#Data]</c>, <c>T[#This Row]</c>); else each item in its
	/// own brackets, separated by commas, the specifiers first, a range of columns <c>[Qty]:[Price]</c>
	/// (<c>T[[#Headers],[#Data]]</c>, <c>T[[#This Row],[Qty]:[Price]]</c>).
	/// </summary>
	/// <remarks>
	/// <para>
	/// The flags word, as [MS-XLSB]'s <c>PtgList</c> lays it out [from memory] and <c>fidelity.xlsb</c> shows it: bits 0-1
	/// the columns (none, one, a range); bits 2-6 the rows, one of eight kinds, each in the file (none, <c>#All</c>,
	/// <c>#Headers</c>, <c>#Data</c>, <c>#Headers</c> and <c>#Data</c>, <c>#Totals</c>, <c>#Data</c> and <c>#Totals</c>,
	/// <c>#This Row</c>: P1, P9, P7, P3, P11, P5, P12 and Q3); bit 7 a space inside the outer brackets (<c>T[ Qty ]</c>,
	/// P14) and bit 8 one after each comma (<c>T[[#Data], [Qty]]</c>, P15), both together as <c>T[ [#Data], [Qty] ]</c>
	/// (P16); bits 9-11, which Excel sets in <c>#This Row</c>'s form (9 and 10) and which write nothing, the token's class
	/// [from 15a's reading; LibreOffice's import names 0x0200 and 0x0400 a row's and a cell's flags, from memory].
	/// </para>
	/// <para>
	/// A column's name is written as Excel's file writes it: <c>'</c> before each <c>'</c>, <c>[</c>, <c>]</c> and
	/// <c>#</c> (<c>T[it''s]</c>, <c>T[a'[b']]</c>, <c>T['#x]</c>, P22 to P24), every other character as it is
	/// (<c>T[Margin %]</c>, <c>T[a@b]</c>, a line feed, <c>T[Caf&#xE9;]</c>, characters past the BMP, P17 to P27).
	/// </para>
	/// <para>
	/// <b>Inferred</b> (the user's decision of 2026-12-01: rendered where backed): a <c>#</c> past a name's first character,
	/// escaped as the first one is (P24) and as the grammar of [MS-XLSX]'s structure references escapes it wherever it is
	/// [from memory]; two row specifiers with a column or a range (<c>T[[#Headers],[#Data],[Qty]]</c>), and one row kind
	/// with a range (<c>T[[#All],[Qty]:[Price]]</c>), composed as P11, P12, P4 and Q4 lay out their parts and as the grammar
	/// [from memory] puts a keyword list before a column range; bit 7 on forms of two or more items and on a range, and bit 8
	/// on any form with a comma, as P14 to P16 lay them out and as the grammar's spaced brackets and commas [from memory]
	/// allow; bit 8 on a form without a comma, which writes nothing; and characters the probe doesn't hold, such as a
	/// carriage return, a tab, other controls and spaces at a name's ends, written as they are, as P25's line feed is.
	/// </para>
	/// <para>
	/// <b>Refused</b>, naming the form, as forms no file of Excel's shows: bits 12 (an invalid reference) and 13 (another
	/// workbook's table), 14 and 15; rows or columns outside the eight kinds; and bit 7 around a lone row specifier
	/// (<c>T[ #Data ]</c>, where the grammar [from memory] and P14's analog disagree) or the table's data alone
	/// (<c>T[  ]</c>, which no grammar form has), the user's decision of 2026-12-01. A column whose name holds a lone
	/// surrogate is refused too, a guard only: a file's names are decoded with U+FFFD in its place, so only a context made by
	/// hand holds one.
	/// </para>
	/// </remarks>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The token's offset.</param>
	/// <exception cref="FormulaFault">The form isn't one the file or its composition shows, the table isn't the workbook's, or a column is past it or has a lone surrogate.</exception>
	private void WriteList(ReadOnlySpan<byte> tokens, int at)
	{
		var flags = UInt16(tokens, at + 4);
		var id = UInt32(tokens, at + 6);
		var firstColumn = UInt16(tokens, at + 10);
		var lastColumnOf = UInt16(tokens, at + 12);
		var unconfirmed = flags & 0xF000;
		if (unconfirmed != 0)
		{
			throw Fault(tokens, at, $"has flags 0x{flags:X4}, whose bits 0x{unconfirmed:X4} (an invalid reference, another workbook's table) no file of Excel's shows, and isn't rendered");
		}

		var columns = flags & 3;
		var rows = (flags >> 2) & 0x1F;
		if (columns == 3 || rows is not (0x00 or 0x01 or 0x02 or 0x04 or 0x06 or 0x08 or 0x0C or 0x10))
		{
			throw Fault(tokens, at, $"is a structured reference of rows 0x{rows:X2} and columns of kind {columns}, which [MS-XLSB] doesn't define, and isn't rendered");
		}

		var specifiers = rows is 0x06 or 0x0C ? 2 : rows == 0 ? 0 : 1;
		if ((flags & 0x0080) != 0 && columns == 0 && specifiers < 2)
		{
			// A space inside the brackets around one specifier or none: no file shows where it goes (the user's decision).
			var form = specifiers == 0 ? "the table's data alone" : "a lone row specifier";

			throw Fault(tokens, at, $"has flags 0x{flags:X4}, whose space inside the brackets (0x0080) around {form} no file of Excel's shows, and isn't rendered");
		}

		var table = context.FindTable(id) ?? throw Fault(tokens, at, $"names table {id}, which the workbook doesn't have");
		if (columns > 0 && firstColumn >= table.Columns.Length)
		{
			throw Fault(tokens, at, $"names column {firstColumn}, past the table's {table.Columns.Length}");
		}

		if (columns == 2 && (lastColumnOf >= table.Columns.Length || lastColumnOf < firstColumn))
		{
			throw Fault(tokens, at, $"names columns {firstColumn} to {lastColumnOf} of the table's {table.Columns.Length}");
		}

		if (columns > 0)
		{
			CheckColumn(tokens, at, table, firstColumn);
		}

		if (columns == 2)
		{
			CheckColumn(tokens, at, table, lastColumnOf);
		}

		var outerSpace = (flags & 0x0080) != 0;
		var commaSpace = (flags & 0x0100) != 0;
		Write(table.Name);
		Write((byte)'[');
		if (outerSpace)
		{
			Write((byte)' ');
		}

		if (specifiers + (columns == 0 ? 0 : 1) == 1 && columns != 2)
		{
			// One item alone: a column, or a row specifier.
			if (columns == 1)
			{
				Write(table.Columns[firstColumn]);
			}
			else
			{
				WriteSpecifier(rows);
			}
		}
		else
		{
			var first = true;
			if (rows is 0x06 or 0x0C)
			{
				WriteItem(rows == 0x06 ? 0x02 : 0x04, ref first, commaSpace);
				WriteItem(rows == 0x06 ? 0x04 : 0x08, ref first, commaSpace);
			}
			else if (rows != 0)
			{
				WriteItem(rows, ref first, commaSpace);
			}

			if (columns > 0)
			{
				if (!first)
				{
					WriteComma(commaSpace);
				}

				Write((byte)'[');
				Write(table.Columns[firstColumn]);
				Write((byte)']');
				if (columns == 2)
				{
					Write(":["u8);
					Write(table.Columns[lastColumnOf]);
					Write((byte)']');
				}
			}
		}

		if (outerSpace)
		{
			Write((byte)' ');
		}

		Write((byte)']');
	}

	/// <summary>Writes a row specifier in its brackets, after a comma when an item came before it.</summary>
	/// <param name="rows">The specifier: one of <c>PtgList</c>'s single row kinds.</param>
	/// <param name="first">Whether no item came before it; cleared.</param>
	/// <param name="commaSpace">Whether a space follows each comma.</param>
	private void WriteItem(int rows, ref bool first, bool commaSpace)
	{
		if (!first)
		{
			WriteComma(commaSpace);
		}

		first = false;
		Write((byte)'[');
		WriteSpecifier(rows);
		Write((byte)']');
	}

	/// <summary>Writes the comma between a structured reference's items, and its space when the flags ask for one.</summary>
	/// <param name="commaSpace">Whether a space follows the comma.</param>
	private void WriteComma(bool commaSpace)
	{
		Write((byte)',');
		if (commaSpace)
		{
			Write((byte)' ');
		}
	}

	/// <summary>Writes a row specifier's text, as an <c>.xlsx</c> holds it.</summary>
	/// <param name="rows">The specifier: 0x01, 0x02, 0x04, 0x08 or 0x10.</param>
	private void WriteSpecifier(int rows) => Write(rows switch
	{
		0x01 => "#All"u8,
		0x02 => "#Headers"u8,
		0x04 => "#Data"u8,
		0x08 => "#Totals"u8,
		_ => "#This Row"u8,
	});

	/// <summary>
	/// Checks that a column's name can be written: that it holds no lone surrogate, which UTF-8 can't write. A guard: a file's
	/// names are decoded with U+FFFD in a lone surrogate's place (<c>Biff12Text</c>), so only a context made by hand holds one.
	/// </summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The <c>PtgList</c>'s offset.</param>
	/// <param name="table">The table.</param>
	/// <param name="column">The column's index.</param>
	/// <exception cref="FormulaFault">The name holds a lone surrogate.</exception>
	private void CheckColumn(ReadOnlySpan<byte> tokens, int at, FormulaContext.Table table, int column)
	{
		var lone = table.LoneSurrogates[column];
		if (lone != '\0')
		{
			throw Fault(tokens, at, $"names column {column}, whose name holds a lone surrogate, U+{(int)lone:X4}, which no text can hold, and isn't rendered");
		}
	}

	/// <summary>
	/// Refuses a reference with a relative row or column in a shared formula (<see cref="FormulaPlace.Shared"/>): Excel writes
	/// a shared formula's relative references as <c>PtgRefN</c> and <c>PtgAreaN</c>, and whether a <c>PtgRef</c>,
	/// <c>PtgArea</c>, <c>PtgRef3d</c> or <c>PtgArea3d</c> there holds a place or an offset no file shows (step 15a's
	/// review; session K2's probe). An absolute one is a place either way.
	/// </summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="at">The token's offset.</param>
	/// <param name="words">The offset of its first column word.</param>
	/// <param name="count">Its column words: 1 for a cell, 2 for a block.</param>
	/// <param name="place">Where the formula is.</param>
	/// <exception cref="FormulaFault">The place is a shared formula's, and a row or column is relative.</exception>
	private void RefuseRelativeInShared(ReadOnlySpan<byte> tokens, int at, int words, int count, FormulaPlace place)
	{
		if (!place.IsShared)
		{
			return;
		}

		for (var i = 0; i < count; i++)
		{
			if ((UInt16(tokens, words + (2 * i)) & 0xC000) != 0)
			{
				throw Fault(tokens, at, "has a relative row or column in a shared formula, where Excel's are PtgRefN and PtgAreaN; whether it holds a place or an offset isn't known, and it isn't rendered");
			}
		}
	}

	/// <summary>Writes ASCII text: an error's.</summary>
	/// <param name="ascii">The text.</param>
	private void WriteAscii(string ascii)
	{
		if (!Room(ascii.Length))
		{
			return;
		}

		foreach (var c in ascii)
		{
			text[length++] = (byte)c;
		}
	}

	/// <summary>Writes bytes.</summary>
	/// <param name="bytes">The bytes.</param>
	private void Write(ReadOnlySpan<byte> bytes)
	{
		if (Room(bytes.Length))
		{
			bytes.CopyTo(text.AsSpan(length));
			length += bytes.Length;
		}
	}

	/// <summary>Writes a byte.</summary>
	/// <param name="value">The byte.</param>
	private void Write(byte value)
	{
		if (Room(1))
		{
			text[length++] = value;
		}
	}

	/// <summary>Makes room for bytes in the text, up to <see cref="MaxText"/>: past it the text is full, and nothing more is written.</summary>
	/// <param name="bytes">The bytes to write.</param>
	/// <returns>Whether they fit.</returns>
	private bool Room(int bytes)
	{
		if (full)
		{
			return false;
		}

		if (length + bytes > MaxText)
		{
			full = true;

			return false;
		}

		if (length + bytes > text.Length)
		{
			Array.Resize(ref text, Math.Min(MaxText, Math.Max(length + bytes, 2 * text.Length)));
		}

		return true;
	}

	/// <summary>A node of a formula: a token that writes text, and its operands.</summary>
	private struct Node
	{
		/// <summary>What the node is.</summary>
		public NodeKind Kind;

		/// <summary>Its token's offset among the formula's tokens.</summary>
		public int Token;

		/// <summary>Its first operand, or -1.</summary>
		public int First;

		/// <summary>The next operand of the node it is an operand of, or -1.</summary>
		public int Next;

		/// <summary>A function's id, or an array constant's offset in the extra data.</summary>
		public int Info;

		/// <summary>Its first space, in <see cref="spaces"/>: the <c>PtgAttrSpace</c>s since the node before that writes text.</summary>
		public int Spaces;

		/// <summary>Its spaces.</summary>
		public int SpaceCount;
	}

	/// <summary>A node being written: how far its text has gone.</summary>
	private struct Frame
	{
		/// <summary>Creates the frame of a node not begun.</summary>
		/// <param name="node">The node.</param>
		public Frame(int node)
		{
			Node = node;
			Stage = 0;
			Child = -1;
		}

		/// <summary>The node.</summary>
		public int Node;

		/// <summary>How far its text has gone: 0 not begun, then a stage of its kind's.</summary>
		public int Stage;

		/// <summary>A function's next argument to write, or -1 after the last.</summary>
		public int Child;
	}

	/// <summary>A token that can't be rendered: its message is <see cref="Error"/>.</summary>
	private sealed class FormulaFault : Exception
	{
		/// <summary>Creates the failure.</summary>
		/// <param name="message">What is wrong, as a clause naming the token.</param>
		public FormulaFault(string message)
			: base(message)
		{
		}
	}
}
