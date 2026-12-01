using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Xml.Linq;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// The formula cells of an Excel <c>.xlsb</c> package and an <c>.xls</c> <c>Workbook</c> stream as the corpus tool reads
/// them for session K2 (the plan of steps 14 to 21, recommendations 27, 30 and 31): each cell's sheet, place, cached number
/// and tokens, read by the tokens' sizes alone ([MS-XLSB] 2.5.97, [MS-XLS] 2.5.198), so that the catalog's check finds the
/// function each call stores, by its Ftab id or by the hidden name a future function is called through, and the fidelity
/// probe's copies get a number of 17 digits in place of a literal Excel typed. Nothing here renders a formula: that is
/// step 15's decompiler, which these readings check. The tests link this file, so it reads no file and needs nothing of
/// Windows.
/// </summary>
internal static class FormulaRecords
{
	/// <summary><c>BrtRowHdr</c>: a row's header, whose first 4 bytes are its row.</summary>
	private const int BrtRowHdr = 0;

	/// <summary><c>BrtFmlaString</c>: a formula whose value is text.</summary>
	private const int BrtFmlaString = 8;

	/// <summary><c>BrtFmlaNum</c>: a formula whose value is a number.</summary>
	private const int BrtFmlaNum = 9;

	/// <summary><c>BrtFmlaBool</c>: a formula whose value is a boolean.</summary>
	private const int BrtFmlaBool = 10;

	/// <summary><c>BrtFmlaError</c>: a formula whose value is an error.</summary>
	private const int BrtFmlaError = 11;

	/// <summary><c>BrtName</c>: a defined name of the workbook part.</summary>
	private const int BrtName = 39;

	/// <summary><c>BrtBundleSh</c>: a sheet of the workbook part, with its relationship's id and its name.</summary>
	private const int BrtBundleSh = 156;

	/// <summary>The <c>.xls</c> <c>Formula</c> record.</summary>
	private const ushort XlsFormula = 0x0006;

	/// <summary><c>PtgNum</c>: a number of 8 bytes.</summary>
	public const byte PtgNum = 0x1F;

	/// <summary>
	/// The formula cells of an <c>.xlsb</c> package: every <c>BrtFmla*</c> record of every worksheet part the workbook part
	/// names, by its sheet's name, with its tokens.
	/// </summary>
	/// <param name="package">The package's bytes.</param>
	/// <returns>The cells, sheet by sheet in the workbook's order, each sheet's in its records' order.</returns>
	/// <exception cref="InvalidOperationException">A part is missing or a record or a token passes its end.</exception>
	public static List<FormulaCell> ReadXlsb(byte[] package)
	{
		using var zip = new ZipArchive(new MemoryStream(package, false), ZipArchiveMode.Read);
		var workbook = ReadEntry(zip, "xl/workbook.bin");
		var targets = XDocument.Parse(Encoding.UTF8.GetString(ReadEntry(zip, "xl/_rels/workbook.bin.rels")))
			.Root!.Elements()
			.ToDictionary(e => (string)e.Attribute("Id")!, e => (string)e.Attribute("Target")!, StringComparer.Ordinal);
		var names = BuiltInNameCopies.XlsbNames(workbook).Select(n => n.Name).ToList();
		var cells = new List<FormulaCell>();
		foreach (var record in Biff12Records(workbook).Where(r => r.Type == BrtBundleSh))
		{
			// hsState and iTabID, then the relationship's id and the sheet's name, each a count and UTF-16.
			var body = workbook.AsSpan(record.Body, record.Length);
			var relationship = WideString(body, 8, out var next);
			var sheet = WideString(body, next, out _);
			var part = "xl/" + targets[relationship].TrimStart('/').Replace("xl/", "");
			if (!part.StartsWith("xl/worksheets/", StringComparison.Ordinal))
			{
				continue;
			}

			var bytes = ReadEntry(zip, part);
			var row = -1;
			foreach (var cell in Biff12Records(bytes))
			{
				var cellBody = bytes.AsSpan(cell.Body, cell.Length);
				if (cell.Type == BrtRowHdr)
				{
					row = (int)BinaryPrimitives.ReadUInt32LittleEndian(cellBody);
				}
				else if (cell.Type is BrtFmlaString or BrtFmlaNum or BrtFmlaBool or BrtFmlaError)
				{
					// The column and the style, the value, the flags, then cce and rgce; each inside the record (K2's review, N6).
					NeedFields(cellBody.Length, 12, sheet, part, cell.Body);
					var value = cell.Type switch
					{
						BrtFmlaNum => 8L,
						BrtFmlaString => 4 + 2L * BinaryPrimitives.ReadUInt32LittleEndian(cellBody.Slice(8)),
						_ => 1L,
					};
					NeedFields(cellBody.Length, 8 + value + 2 + 4, sheet, part, cell.Body);
					var at = (int)(8 + value + 2);
					var cce = BinaryPrimitives.ReadUInt32LittleEndian(cellBody.Slice(at));
					NeedFields(cellBody.Length, at + 4L + cce, sheet, part, cell.Body);
					var tokens = cellBody.Slice(at + 4, (int)cce).ToArray();
					double? number = cell.Type == BrtFmlaNum ? BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(cellBody.Slice(8))) : null;
					cells.Add(new FormulaCell(sheet, row, (int)BinaryPrimitives.ReadUInt32LittleEndian(cellBody), number, tokens, Tokens(tokens, true, i => Name(names, i)), part, cell.Body, cell.Body + at + 4));
				}
			}
		}

		return cells;
	}

	/// <summary>
	/// The formula cells of an <c>.xls</c> <c>Workbook</c> stream: every <c>Formula</c> record of every worksheet's
	/// substream, by its sheet's name (<c>BoundSheet8</c>), with its tokens.
	/// </summary>
	/// <param name="stream">The stream.</param>
	/// <returns>The cells, in the stream's order.</returns>
	/// <exception cref="InvalidOperationException">A record or a token passes its end.</exception>
	public static List<FormulaCell> ReadXls(byte[] stream)
	{
		var records = XlsStream.Records(stream);
		var names = BuiltInNameCopies.XlsNames(stream).Select(n => n.Name).ToList();
		var sheets = new Dictionary<int, string>();
		foreach (var record in records.Where(r => r.Type == XlsStream.BoundSheet))
		{
			// lbPlyPos, hsState, dt, then the name: a count, a flags byte and the characters.
			var body = stream.AsSpan(record.Body, record.Length);
			var count = body[6];
			var name = (body[7] & 1) != 0 ? Encoding.Unicode.GetString(body.Slice(8, 2 * count).ToArray()) : Latin1(body.Slice(8, count));
			sheets[(int)BinaryPrimitives.ReadUInt32LittleEndian(body)] = name;
		}

		var cells = new List<FormulaCell>();
		string? sheet = null;
		var depth = 0;
		foreach (var record in records)
		{
			if (record.Type == XlsStream.Bof)
			{
				depth++;
				sheet = depth == 1 && sheets.TryGetValue(record.Offset, out var found) ? found : depth == 1 ? null : sheet;
			}
			else if (record.Type == XlsStream.Eof)
			{
				depth--;
			}
			else if (record.Type == XlsFormula && sheet is not null && depth == 1)
			{
				// rw, col, ixfe, the value, grbit, chn, then cce and rgce; each inside the record (K2's review, N6).
				var body = stream.AsSpan(record.Body, record.Length);
				NeedFields(body.Length, 22, sheet, "Workbook", record.Body);
				var cce = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(20));
				NeedFields(body.Length, 22L + cce, sheet, "Workbook", record.Body);
				var tokens = body.Slice(22, cce).ToArray();
				var isNumber = BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(12)) != 0xFFFF;
				double? number = isNumber ? BitConverter.Int64BitsToDouble(BinaryPrimitives.ReadInt64LittleEndian(body.Slice(6))) : null;
				cells.Add(new FormulaCell(sheet, BinaryPrimitives.ReadUInt16LittleEndian(body), BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2)), number, tokens, Tokens(tokens, false, i => Name(names, i)), "Workbook", record.Body, record.Body + 22));
			}
		}

		return cells;
	}

	/// <summary>Fails unless a formula record holds the bytes its fields need.</summary>
	/// <param name="length">The record body's length.</param>
	/// <param name="needed">The bytes its fields need.</param>
	/// <param name="sheet">The record's sheet.</param>
	/// <param name="part">The part or stream that holds it.</param>
	/// <param name="offset">Its body's offset there.</param>
	/// <exception cref="InvalidOperationException">The fields pass the record's end.</exception>
	private static void NeedFields(int length, long needed, string sheet, string part, int offset)
	{
		if (needed > length)
		{
			throw new InvalidOperationException($"{sheet}'s formula record at byte {offset} of {part} is {length} bytes, short of its fields' {needed}.");
		}
	}

	/// <summary>
	/// A formula's tokens by their sizes, as far as this reads them: operands, operators, functions, names and attributes; a
	/// token it doesn't read (an array, a <c>PtgExp</c>, an extended token) ends the list with its kind, since what follows
	/// it can't be found.
	/// </summary>
	/// <param name="rgce">The tokens' bytes.</param>
	/// <param name="biff12">Whether they are BIFF12's (<c>.xlsb</c>), else BIFF8's (<c>.xls</c>).</param>
	/// <param name="name">A <c>PtgName</c>'s text by its 1-based index, or <see langword="null"/> when the workbook has none there.</param>
	/// <returns>The tokens.</returns>
	public static List<FormulaToken> Tokens(byte[] rgce, bool biff12, Func<int, string?> name)
	{
		var tokens = new List<FormulaToken>();
		var at = 0;
		while (at < rgce.Length)
		{
			var ptg = rgce[at];
			var kind = ptg < 0x20 ? ptg : (byte)((ptg & 0x1F) | 0x20);
			var start = at;
			at++;
			int Need(int size)
			{
				if (at + size > rgce.Length)
				{
					throw new InvalidOperationException($"The token 0x{ptg:X2} at {start} passes its formula's end.");
				}

				var place = at;
				at += size;

				return place;
			}

			switch (kind)
			{
				case >= 0x03 and <= 0x16:
					tokens.Add(new FormulaToken(start, kind == 0x15 ? "Paren" : kind == 0x16 ? "MissArg" : "Op", kind, null));

					break;
				case 0x17:
				{
					// A string: BIFF12's count of UTF-16 units, BIFF8's count and flags.
					if (biff12)
					{
						var units = BinaryPrimitives.ReadUInt16LittleEndian(rgce.AsSpan(Need(2)));
						Need(2 * units);
					}
					else
					{
						var count = rgce[Need(1)];
						var wide = (rgce[Need(1)] & 1) != 0;
						Need(wide ? 2 * count : count);
					}

					tokens.Add(new FormulaToken(start, "Str", 0, null));

					break;
				}

				case 0x19:
				{
					// An attribute: its type, 2 bytes, and a choose's offsets.
					var type = rgce[Need(1)];
					var data = BinaryPrimitives.ReadUInt16LittleEndian(rgce.AsSpan(Need(2)));
					if ((type & 0x04) != 0)
					{
						Need(2 * (data + 1));
					}

					tokens.Add(new FormulaToken(start, "Attr", type, null));

					break;
				}

				case 0x1C or 0x1D:
					Need(1);
					tokens.Add(new FormulaToken(start, kind == 0x1C ? "Err" : "Bool", 0, null));

					break;
				case 0x1E:
					tokens.Add(new FormulaToken(start, "Int", BinaryPrimitives.ReadUInt16LittleEndian(rgce.AsSpan(Need(2))), null));

					break;
				case PtgNum:
					Need(8);
					tokens.Add(new FormulaToken(start, "Num", 0, null));

					break;
				case 0x21:
					tokens.Add(new FormulaToken(start, "Func", BinaryPrimitives.ReadUInt16LittleEndian(rgce.AsSpan(Need(2))), null));

					break;
				case 0x22:
				{
					var count = rgce[Need(1)];
					var id = BinaryPrimitives.ReadUInt16LittleEndian(rgce.AsSpan(Need(2)));
					tokens.Add(new FormulaToken(start, "FuncVar", id, (count & (biff12 ? 0xFF : 0x7F)).ToString(CultureInfo.InvariantCulture)));

					break;
				}

				case 0x23:
				{
					var index = biff12 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(rgce.AsSpan(Need(4))) : BinaryPrimitives.ReadUInt16LittleEndian(rgce.AsSpan(Need(4)));
					tokens.Add(new FormulaToken(start, "Name", index, name(index)));

					break;
				}

				case 0x39:
				{
					// ixti, then the name's index: 4 bytes in BIFF12, 2 and 2 reserved in BIFF8.
					var ixti = BinaryPrimitives.ReadUInt16LittleEndian(rgce.AsSpan(Need(2)));
					var index = biff12 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(rgce.AsSpan(Need(4))) : BinaryPrimitives.ReadUInt16LittleEndian(rgce.AsSpan(Need(4)));
					tokens.Add(new FormulaToken(start, "NameX", index, ixti.ToString(CultureInfo.InvariantCulture)));

					break;
				}

				case 0x24 or 0x2A or 0x2C:
					Need(biff12 ? 6 : 4);
					tokens.Add(new FormulaToken(start, kind == 0x2A ? "RefErr" : "Ref", 0, null));

					break;
				case 0x25 or 0x2B or 0x2D:
					Need(biff12 ? 12 : 8);
					tokens.Add(new FormulaToken(start, kind == 0x2B ? "AreaErr" : "Area", 0, null));

					break;
				case 0x3A or 0x3C:
					Need(biff12 ? 8 : 6);
					tokens.Add(new FormulaToken(start, kind == 0x3C ? "RefErr3d" : "Ref3d", 0, null));

					break;
				case 0x3B or 0x3D:
					Need(biff12 ? 14 : 10);
					tokens.Add(new FormulaToken(start, kind == 0x3D ? "AreaErr3d" : "Area3d", 0, null));

					break;
				case 0x26 or 0x27 or 0x28:
					Need(6);
					tokens.Add(new FormulaToken(start, "Mem", kind, null));

					break;
				case 0x29 or 0x2E or 0x2F:
					Need(2);
					tokens.Add(new FormulaToken(start, "Mem", kind, null));

					break;
				default:
					tokens.Add(new FormulaToken(start, "Unread", ptg, null));

					return tokens;
			}
		}

		return tokens;
	}

	/// <summary>
	/// The functions a formula calls, in the order it calls them: each Ftab function by its id (<c>PtgFunc</c>,
	/// <c>PtgFuncVar</c>, and <c>SUM</c>'s <c>PtgAttrSum</c> as 4), and each call through a name (a <c>PtgFuncVar</c> of id
	/// 255, as the binary formats call a future function, a <c>LAMBDA</c> or an add-in's) by its callee, the first of its
	/// operands: a <c>PtgName</c>'s text, or <c>NameX(ixti,index)</c>. The operands are counted as the tokens evaluate,
	/// a <c>PtgFunc</c>'s by its function's fixed count.
	/// </summary>
	/// <param name="tokens">The formula's tokens.</param>
	/// <param name="fixedCount">A <c>PtgFunc</c>'s count of arguments by its id, or <see langword="null"/> when it isn't known.</param>
	/// <returns>Each function's id as text, or its callee; <c>?</c> once the operands can't be counted.</returns>
	public static List<string> Functions(IReadOnlyList<FormulaToken> tokens, Func<int, int?> fixedCount)
	{
		var functions = new List<string>();

		// Each operand on the stack is the index of its first token.
		var operands = new Stack<int>();
		bool Pop(int count, out int first)
		{
			first = -1;
			if (operands.Count < count)
			{
				return false;
			}

			for (var k = 0; k < count; k++)
			{
				first = operands.Pop();
			}

			return true;
		}

		for (var i = 0; i < tokens.Count; i++)
		{
			var token = tokens[i];
			int first;
			switch (token.Kind)
			{
				case "Op" when token.Value is >= 0x12 and <= 0x14:
				case "Attr" when token.Value == 0x10:
					if (!Pop(1, out first))
					{
						functions.Add("?");

						return functions;
					}

					operands.Push(first);
					if (token.Kind == "Attr")
					{
						functions.Add("4");
					}

					break;
				case "Op":
					if (!Pop(2, out first))
					{
						functions.Add("?");

						return functions;
					}

					operands.Push(first);

					break;
				case "Func":
					if (fixedCount(token.Value) is not { } count || !Pop(count, out first))
					{
						functions.Add(token.Value.ToString(CultureInfo.InvariantCulture));
						functions.Add("?");

						return functions;
					}

					functions.Add(token.Value.ToString(CultureInfo.InvariantCulture));
					operands.Push(count == 0 ? i : first);

					break;
				case "FuncVar":
				{
					var arguments = int.Parse(token.Text!, CultureInfo.InvariantCulture);
					if (!Pop(arguments, out first))
					{
						functions.Add("?");

						return functions;
					}

					if (token.Value != 255)
					{
						functions.Add(token.Value.ToString(CultureInfo.InvariantCulture));
					}
					else
					{
						var callee = first >= 0 ? tokens[first] : null;
						functions.Add(callee switch
						{
							{ Kind: "Name", Text: { } text } => text,
							{ Kind: "Name" } => $"Name({callee.Value})",
							{ Kind: "NameX" } => $"NameX({callee.Text},{callee.Value})",
							_ => "255",
						});
					}

					operands.Push(arguments == 0 ? i : first);

					break;
				}

				case "Attr" or "Paren" or "Mem":
					break;
				case "Unread":
					functions.Add("?");

					return functions;
				default:
					operands.Push(i);

					break;
			}
		}

		return functions;
	}

	/// <summary>A formula's tokens as a short text, such as <c>Ref Ref FuncVar(2,4)</c>, for the reports.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <returns>The text.</returns>
	public static string Describe(IReadOnlyList<FormulaToken> tokens) => string.Join(" ", tokens.Select(t => t.Kind switch
	{
		"Func" => $"Func({t.Value})",
		"FuncVar" => $"FuncVar({t.Text},{t.Value})",
		"Name" => $"Name({t.Text ?? t.Value.ToString(CultureInfo.InvariantCulture)})",
		"NameX" => $"NameX({t.Text},{t.Value})",
		"Attr" => $"Attr(0x{t.Value:X2})",
		"Int" => $"Int({t.Value})",
		"Mem" or "Unread" => $"{t.Kind}(0x{t.Value:X2})",
		_ => t.Kind,
	}));

	/// <summary>
	/// An <c>.xlsb</c> package with numbers of formulas replaced: each formula that is exactly a <c>PtgNum</c> of a literal
	/// given, its cached number that literal too, gets the new number in both, in place, the other parts' bytes kept.
	/// </summary>
	/// <param name="package">The package's bytes.</param>
	/// <param name="numbers">Each literal Excel stored and the number that takes its place.</param>
	/// <returns>The new package.</returns>
	/// <exception cref="InvalidOperationException">A literal isn't the whole formula of exactly one cell.</exception>
	public static byte[] PatchXlsbNumbers(byte[] package, IReadOnlyList<(double Literal, double Number)> numbers)
	{
		var cells = ReadXlsb(package);
		var patches = new Dictionary<string, List<(int Value, int Tokens, double Number)>>(StringComparer.Ordinal);
		foreach (var (literal, number) in numbers)
		{
			var cell = Single(cells, literal);
			if (!patches.TryGetValue(cell.Part, out var list))
			{
				patches[cell.Part] = list = [];
			}

			// The value follows the column and the style.
			list.Add((cell.Record + 8, cell.TokensAt, number));
		}

		return BuiltInNameCopies.PatchPackage(package, patches.Keys.ToList(), (name, part) =>
		{
			var bytes = (byte[])part.Clone();
			foreach (var (value, tokens, number) in patches[name])
			{
				BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(value), BitConverter.DoubleToInt64Bits(number));
				BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(tokens + 1), BitConverter.DoubleToInt64Bits(number));
			}

			return bytes;
		});
	}

	/// <summary>
	/// An <c>.xls</c> <c>Workbook</c> stream with numbers of formulas replaced, as <see cref="PatchXlsbNumbers"/> does: the
	/// <c>Formula</c> record's value and its <c>PtgNum</c>, in place, so that the stream keeps its length and offsets.
	/// </summary>
	/// <param name="stream">The stream.</param>
	/// <param name="numbers">Each literal Excel stored and the number that takes its place.</param>
	/// <returns>The new stream.</returns>
	/// <exception cref="InvalidOperationException">A literal isn't the whole formula of exactly one cell.</exception>
	public static byte[] PatchXlsNumbers(byte[] stream, IReadOnlyList<(double Literal, double Number)> numbers)
	{
		var cells = ReadXls(stream);
		var output = (byte[])stream.Clone();
		foreach (var (literal, number) in numbers)
		{
			var cell = Single(cells, literal);

			// The value follows rw, col and ixfe.
			BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(cell.Record + 6), BitConverter.DoubleToInt64Bits(number));
			BinaryPrimitives.WriteInt64LittleEndian(output.AsSpan(cell.TokensAt + 1), BitConverter.DoubleToInt64Bits(number));
		}

		return output;
	}

	/// <summary>The one cell whose formula is a <c>PtgNum</c> of a literal alone, and whose cached number is that literal.</summary>
	/// <param name="cells">The workbook's formula cells.</param>
	/// <param name="literal">The literal.</param>
	/// <returns>The cell.</returns>
	/// <exception cref="InvalidOperationException">No cell, or more than one, is.</exception>
	private static FormulaCell Single(List<FormulaCell> cells, double literal)
	{
		var bits = BitConverter.DoubleToInt64Bits(literal);
		var found = cells
			.Where(c => c.Rgce.Length == 9 && c.Rgce[0] == PtgNum && BinaryPrimitives.ReadInt64LittleEndian(c.Rgce.AsSpan(1)) == bits && c.Number is { } n && BitConverter.DoubleToInt64Bits(n) == bits)
			.ToList();

		return found.Count == 1
			? found[0]
			: throw new InvalidOperationException($"{found.Count} cells, not one, hold the formula ={literal.ToString("R", CultureInfo.InvariantCulture)} with its value.");
	}

	/// <summary>A name's text by its 1-based index, or <see langword="null"/>.</summary>
	/// <param name="names">The workbook's names, in order.</param>
	/// <param name="index">The index.</param>
	/// <returns>The text.</returns>
	private static string? Name(List<string> names, int index) => index >= 1 && index <= names.Count ? names[index - 1] : null;

	/// <summary>A BIFF12 wide string: a count of UTF-16 units, then the units.</summary>
	/// <param name="body">The record's body.</param>
	/// <param name="at">Where the string starts.</param>
	/// <param name="next">Where it ends.</param>
	/// <returns>The text.</returns>
	private static string WideString(ReadOnlySpan<byte> body, int at, out int next)
	{
		var count = (int)BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(at));
		next = at + 4 + 2 * count;

		return Encoding.Unicode.GetString(body.Slice(at + 4, 2 * count).ToArray());
	}

	/// <summary>Bytes as Latin-1, each its code point.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The text.</returns>
	private static string Latin1(ReadOnlySpan<byte> bytes)
	{
		var characters = new char[bytes.Length];
		for (var i = 0; i < bytes.Length; i++)
		{
			characters[i] = (char)bytes[i];
		}

		return new string(characters);
	}

	/// <summary>A package's entry, read whole.</summary>
	/// <param name="zip">The package.</param>
	/// <param name="name">The entry's name.</param>
	/// <returns>Its bytes.</returns>
	/// <exception cref="InvalidOperationException">The package has no such entry.</exception>
	private static byte[] ReadEntry(ZipArchive zip, string name)
	{
		var entry = zip.GetEntry(name) ?? throw new InvalidOperationException($"The package has no {name}.");
		var bytes = new MemoryStream();
		using (var stream = entry.Open())
		{
			stream.CopyTo(bytes);
		}

		return bytes.ToArray();
	}

	/// <summary>A BIFF12 part's records, by their headers ([MS-XLSB] 2.1.4).</summary>
	/// <param name="part">The part's bytes.</param>
	/// <returns>Each record's type, body and length.</returns>
	/// <exception cref="InvalidOperationException">A header or a body passes the part's end.</exception>
	internal static List<(int Type, int Body, int Length)> Biff12Records(byte[] part)
	{
		var records = new List<(int, int, int)>();
		for (var offset = 0; offset < part.Length;)
		{
			var at = offset;
			int Next() => at < part.Length ? part[at++] : throw new InvalidOperationException($"The record at {offset} passes the part's end.");

			var type = Next();
			if ((type & 0x80) != 0)
			{
				type = (type & 0x7F) | (Next() << 7);
			}

			var length = 0;
			for (var k = 0; k < 4; k++)
			{
				var b = Next();
				length |= (b & 0x7F) << (7 * k);
				if ((b & 0x80) == 0)
				{
					break;
				}
			}

			if (at + length > part.Length)
			{
				throw new InvalidOperationException($"The record {type} at {offset} passes the part's end.");
			}

			records.Add((type, at, length));
			offset = at + length;
		}

		return records;
	}
}

/// <summary>A formula cell of a binary workbook, as <see cref="FormulaRecords"/> reads it.</summary>
/// <param name="Sheet">Its sheet's name.</param>
/// <param name="Row">Its 0-based row.</param>
/// <param name="Column">Its 0-based column.</param>
/// <param name="Number">Its cached number, or <see langword="null"/> when its value is another type's.</param>
/// <param name="Rgce">Its tokens' bytes.</param>
/// <param name="Tokens">Its tokens.</param>
/// <param name="Part">The part (<c>.xlsb</c>) or stream (<c>Workbook</c>) its record is in.</param>
/// <param name="Record">Where its record's body starts there.</param>
/// <param name="TokensAt">Where its tokens start there.</param>
internal sealed record FormulaCell(string Sheet, int Row, int Column, double? Number, byte[] Rgce, List<FormulaToken> Tokens, string Part, int Record, int TokensAt)
{
	/// <summary>Its A1 reference, such as <c>C2</c>.</summary>
	public string Reference
	{
		get
		{
			var letters = "";
			for (var column = Column + 1; column > 0; column = (column - 1) / 26)
			{
				letters = (char)('A' + (column - 1) % 26) + letters;
			}

			return letters + (Row + 1).ToString(CultureInfo.InvariantCulture);
		}
	}
}

/// <summary>A token of a formula, as <see cref="FormulaRecords.Tokens"/> reads it.</summary>
/// <param name="Offset">Its offset in the formula.</param>
/// <param name="Kind">Its kind, such as <c>Ref</c>, <c>FuncVar</c> or <c>Attr</c>.</param>
/// <param name="Value">A function's id, an attribute's type, a name's index, an integer, or an unread token's byte.</param>
/// <param name="Text">A <c>PtgName</c>'s text, a <c>PtgFuncVar</c>'s count, or a <c>PtgNameX</c>'s <c>ixti</c>.</param>
internal sealed record FormulaToken(int Offset, string Kind, int Value, string? Text);
