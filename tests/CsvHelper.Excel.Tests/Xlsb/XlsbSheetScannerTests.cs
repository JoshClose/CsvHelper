using System.Buffers.Binary;
using System.IO.Compression;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;
using CsvHelper.Excel.Tests.Sheet;
using CsvHelper.Excel.Tests.Sheet.Assembler;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Xlsb;

/// <summary>
/// <see cref="XlsbSheetScanner"/> (Phase 10's step 11) over hand-built BIFF12 sheets: every cell record and what it reads
/// as (the RK's four forms, doubles' shortest text, NaN as <c>#NUM!</c>, the BErr table, booleans, text in the cell and
/// shared, formulas' saved values, rich strings, the short cell records' column after the cell before them, and those
/// refused by name), the records it skips (metadata, shared and array formulas, alternate content and future records,
/// anything after the rows), the hidden state Excel reads (the heavy check's patched copies of <c>hidden.xlsb</c>), the
/// mark of a row only while its fate is unknown, the errors naming the cell, row or sheet with the part and byte, a limit's
/// <see cref="InvalidDataException"/>, a fault thrown again; and the merged pre-pass, the dimension and the table parts,
/// one cut at a record's end. Each runs sync and async where it reads.
/// </summary>
public class XlsbSheetScannerTests
{
	/// <summary>The part's name of the sheets read.</summary>
	private const string PartName = Assembled.XlsbPartName;

	/// <summary>The shared strings of the sheets read: <c>pear</c>, empty text, and 100 <c>x</c>s.</summary>
	private static readonly SharedStrings Strings = Sheets.Strings("pear", "", new string('x', 100));

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsEveryKindOfCell(bool async)
	{
		var nan = BitConverter.Int64BitsToDouble(0x7FF8000000000001);
		var sheet = SheetOf(
			Row(0),
			Cell(Biff12Type.CellBlank, XlsbSheets.Cell(0, 1)),
			Cell(Biff12Type.CellRk, XlsbSheets.RkCell(1, (42u << 2) | 2)),
			Cell(Biff12Type.CellRk, XlsbSheets.RkCell(2, (1234u << 2) | 3)),
			Cell(Biff12Type.CellRk, XlsbSheets.RkCell(3, 0x3FF80000)),
			Cell(Biff12Type.CellRk, XlsbSheets.RkCell(4, 0x3FF80000 | 1)),
			Cell(Biff12Type.CellReal, XlsbSheets.RealCell(5, 0.1)),
			Cell(Biff12Type.CellReal, XlsbSheets.RealCell(6, nan)),
			Cell(Biff12Type.CellReal, XlsbSheets.RealCell(7, double.NegativeInfinity)),
			Cell(Biff12Type.CellReal, XlsbSheets.RealCell(8, 1e-5)),
			Row(1),
			Cell(Biff12Type.CellError, XlsbSheets.ByteCell(0, 0x2A)),
			Cell(Biff12Type.CellError, XlsbSheets.ByteCell(1, 0x2B)),
			Cell(Biff12Type.CellBool, XlsbSheets.ByteCell(2, 1)),
			Cell(Biff12Type.CellBool, XlsbSheets.ByteCell(3, 0)),
			Cell(Biff12Type.CellString, XlsbSheets.StringCell(4, "in the cell")),
			Cell(Biff12Type.CellString, XlsbSheets.StringCell(5, "")),
			Cell(Biff12Type.CellIsst, XlsbSheets.SharedCell(6, 0)),
			Cell(Biff12Type.CellIsst, XlsbSheets.SharedCell(7, 1)),
			Cell(Biff12Type.CellRichString, XlsbSheets.RichCell(8, "rich", runs: 2)),
			Row(2),
			Cell(Biff12Type.FormulaString, XlsbSheets.FormulaCell(0, WideString("text result"), [0x17, 1, 0, (byte)'a', 0])),
			Cell(Biff12Type.FormulaNumber, XlsbSheets.FormulaCell(1, XlsbSheets.Double(2.5), [0x1E, 7, 0])),
			Cell(Biff12Type.FormulaBool, XlsbSheets.FormulaCell(2, [1], [0x1D, 1])),
			Cell(Biff12Type.FormulaError, XlsbSheets.FormulaCell(3, [0x07], [0x1C, 0x07])),
			Cell(Biff12Type.FormulaString, XlsbSheets.FormulaCell(4, WideString(""), [])));

		var (records, error) = await ReadAsync(sheet, async);
		Assert.Null(error);
		Assert.Equal(
			[
				"1: () | number:42 | number:12.34 | number:1.5 | number:0.015 | number:0.1 | error:#NUM! | error:#NUM! | number:1E-05",
				"2: error:#N/A | error:#GETTING_DATA | bool:1 | bool:0 | in the cell | () | pear | () | rich",
				"3: text result | number:2.5 | bool:1 | error:#DIV/0! | () | () | () | () | ()",
			],
			records);
	}

	[Theory]
	[InlineData(0, "0")]
	[InlineData((1 << 29) - 1, "536870911")]
	[InlineData(-(1 << 29), "-536870912")]
	[InlineData(-1, "-1")]
	public async Task ReadsAnIntegerRksThirtyBits(int value, string text)
	{
		var sheet = SheetOf(Row(0), Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, ((uint)value << 2) | 2)), Cell(Biff12Type.CellRk, XlsbSheets.RkCell(1, ((uint)value << 2) | 3)));
		var hundredths = (value / 100.0).ToString("R", System.Globalization.CultureInfo.InvariantCulture);

		Assert.Equal([$"1: number:{text} | number:{hundredths}"], (await ReadAsync(sheet, false)).Records);
	}

	[Fact]
	public async Task ReadsEveryNumberAsItsShortestText()
	{
		// RKs where they hold the number, doubles elsewhere, as the emitter writes them: each read back to its shortest text.
		// Then the edges: the smallest subnormal and normal, the largest double, ties to even (1E+23), the switches to and
		// from an exponent, 2^53 + 1, and 17 digits.
		var random = new Random(1111);
		double[] edges =
		[
			double.Epsilon, BitConverter.Int64BitsToDouble(1L << 52), double.MaxValue, -double.MaxValue, 1E+23, 0.1, 1.0 / 3, 0.0001, 1E-05, 999999999999999.9,
			1E+15, 123456789012345680, 9007199254740993, 5E-324 * 3, BitConverter.Int64BitsToDouble(0x7FEFFFFFFFFFFFFE),
		];
		var values = Enumerable.Range(0, 2000).Select(i => (i % 5) switch
		{
			0 => random.Next(-100000, 100000),
			1 => random.Next(-100000, 100000) / 100.0,
			2 => HighBits(random),
			3 => HighBits(random) / 100,
			_ => (random.NextDouble() - 0.5) * Math.Pow(10, random.Next(-20, 20)),
		}).Concat(edges).ToArray();
		var cells = values.Select((v, i) => XlsbSheets.Rk(v) is { } rk ? Cell(Biff12Type.CellRk, XlsbSheets.RkCell(i % 100, rk)) : Cell(Biff12Type.CellReal, XlsbSheets.RealCell(i % 100, v)));
		var rows = cells.Select((c, i) => i % 100 == 0 ? Concat(Row(i / 100), c) : c);
		var (records, error) = await ReadAsync(SheetOf([.. rows]), false);

		Assert.Null(error);
		var read = records.SelectMany(r => r.Substring(r.IndexOf(": ", StringComparison.Ordinal) + 2).Split([" | "], StringSplitOptions.None)).ToList();
		// The last row is padded to the first's 100 fields.
		Assert.Equal((values.Length + 99) / 100 * 100, read.Count);
		Assert.All(read.Skip(values.Length), f => Assert.Equal("()", f));
		for (var i = 0; i < values.Length; i++)
		{
			// Exactly, on every target: .NET Framework's double.Parse and "R" aren't correctly rounded, so the text is held
			// to the decimal worked out with BigInteger, which .NET's own "R" and parse are held to where they are right.
			Assert.Equal("number:" + RoundTripText.Of(values[i]), read[i]);
#if !NETFRAMEWORK
			Assert.Equal(values[i].ToString("R", System.Globalization.CultureInfo.InvariantCulture), RoundTripText.Of(values[i]));
			Assert.Equal(values[i], double.Parse(read[i].Substring("number:".Length), System.Globalization.CultureInfo.InvariantCulture));
#endif
		}

		Assert.Contains(values, v => XlsbSheets.Rk(v) is null);
		Assert.Contains(values, v => XlsbSheets.Rk(v) is { } rk && (rk & 3) == 1);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task SkipsWhatItDoesntRead(bool async)
	{
		var sheet = SheetOf(
			Row(0),
			Raw(Brt.CellMeta, Int32(0)),
			Raw(Brt.ValueMeta, Int32(0)),
			Cell(Biff12Type.CellError, XlsbSheets.ByteCell(0, 0x0F)),
			Cell(Biff12Type.FormulaNumber, XlsbSheets.FormulaCell(1, XlsbSheets.Double(3), [0x01, 0, 0, 0, 0, 0, 0])),
			Raw(Brt.ShrFmla, Concat(XlsbSheets.Area("B1:B3"), Int32(0), Int32(0))),
			Raw(Biff12Type.AlternateBegin, [1, 0, 2, 0x0E, 0, 0x80]),
			Cell(Biff12Type.CellIsst, XlsbSheets.SharedCell(2, 0)),
			Raw(Biff12Type.FutureBegin),
			Row(5),
			Raw(Biff12Type.FutureEnd),
			Raw(Biff12Type.AlternateEnd),
			Raw(Biff12Type.ShortRk, Concat(UInt32(0), UInt32((7u << 2) | 2))),
			Raw(3000, new byte[5000]),
			Cell(Biff12Type.CellRk, XlsbSheets.RkCell(3, (9u << 2) | 2)));

		// After the rows, nothing is read: not a cell, nor bytes that aren't records. The short RK follows the formula's B1,
		// not the shared string's C1, which was alternate content, so it is C1.
		sheet = Concat(sheet, Raw(Biff12Type.CellBool, XlsbSheets.ByteCell(0, 9)), [0xFF, 0xFF, 0xFF]);
		var (records, error) = await ReadAsync(sheet, async);

		Assert.Null(error);
		Assert.Equal(["1: error:#VALUE! | number:3 | number:7 | number:9"], records);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsTheShortCellsAsExcelDoes(bool async)
	{
		// Decision 32 as built (the step's probe of Excel 365 and LibreOffice): each short record is its full record's body
		// without the column, which is the previous cell record's + 1, whatever it was (a blank, a formula, a short cell),
		// after a gap too; a short error has 8 bytes, its error the 5th, the 3 after it ignored.
		var sheet = SheetOf(
			Row(0),
			Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, (1u << 2) | 2)),
			Short(Biff12Type.CellBlank, XlsbSheets.Cell(0, 1)),
			Short(Biff12Type.CellRk, XlsbSheets.RkCell(0, (42u << 2) | 2)),
			Raw(Biff12Type.ShortError, [0, 0, 0, 0, 0x07, 0x2A, 0xFF, 0x80]),
			Short(Biff12Type.CellBool, XlsbSheets.ByteCell(0, 1)),
			Short(Biff12Type.CellReal, XlsbSheets.RealCell(0, 0.5)),
			Short(Biff12Type.CellString, XlsbSheets.StringCell(0, "short")),
			Short(Biff12Type.CellIsst, XlsbSheets.SharedCell(0, 0)),
			Cell(Biff12Type.FormulaNumber, XlsbSheets.FormulaCell(10, XlsbSheets.Double(2.5), [0x1E, 7, 0])),
			Short(Biff12Type.CellRk, XlsbSheets.RkCell(0, (11u << 2) | 2)),
			Row(1),
			Cell(Biff12Type.CellBlank, XlsbSheets.Cell(2, 0)),
			Short(Biff12Type.CellBlank, XlsbSheets.Cell(0, 0)),
			Short(Biff12Type.CellError, XlsbSheets.ByteCell(0, 0x2A)),
			Row(2),
			Cell(Biff12Type.CellBlank, XlsbSheets.Cell(CellReference.MaxColumns - 2, 0)),
			Short(Biff12Type.CellRk, XlsbSheets.RkCell(0, (16384u << 2) | 2)));

		var (records, error) = await ReadAsync(sheet, async);
		Assert.Null(error);
		Assert.Equal(
			[
				"1: number:1 | () | number:42 | error:#DIV/0! | bool:1 | number:0.5 | short | pear | () | () | number:2.5 | number:11",
				// Padded to the first record's 12 fields.
				"2: () | () | () | () | error:#N/A | () | () | () | () | () | () | ()",
				$"3: {string.Concat(Enumerable.Repeat("() | ", CellReference.MaxColumns - 1))}number:16384",
			],
			records);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesTheShortCellsExcelAndLibreOfficeReadOtherwise(bool async)
	{
		// By name, at the row: a short cell that is its row's first (Excel places it after the row's first span, LibreOffice
		// in B), even after another row's cells; BrtShortRString (61), which Excel removes as damage; a short error of other
		// than Excel's 8 bytes, one shorter by name, one longer by the type's bound.
		var full = Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, (1u << 2) | 2));
		var first = SheetOf(Row(2), Short(Biff12Type.CellRk, XlsbSheets.RkCell(0, 6)));
		var cases = new (byte[] Part, string Subject, string Detail)[]
		{
			(first, "Row Data!3:3", "its record of type 13 (BrtShortRk), a cell without its column, is the row's first cell, which Excel places after the row's first span and LibreOffice in column B: it isn't read"),
			(
				SheetOf(Row(0), full, Row(1), Short(Biff12Type.CellIsst, XlsbSheets.SharedCell(0, 0))), "Row Data!2:2",
				"its record of type 18 (BrtShortIsst), a cell without its column, is the row's first cell, which Excel places after the row's first span and LibreOffice in column B: it isn't read"
			),
			(
				SheetOf(Row(0), full, Raw(Biff12Type.ShortRichString, Concat(UInt32(0), [0], WideString("x")))), "Row Data!1:1",
				"its record of type 61 (BrtShortRString), which Excel removes as damage and LibreOffice reads as a rich string without its column, isn't read"
			),
			(SheetOf(Row(0), full, Raw(Biff12Type.ShortError, [0, 0, 0, 0, 0x2A])), "Row Data!1:1", "its record of type 14 (BrtShortError) has 5 bytes, where Excel reads only 8"),
			(SheetOf(Row(0), full, Raw(Biff12Type.ShortError, [0, 0, 0, 0, 0x2A, 0, 0, 0, 0])), "Row Data!1:1", "its record of type 14 has 9 bytes, more than the 8 that type can have"),
		};
		foreach (var (part, subject, detail) in cases)
		{
			var e = await ErrorAsync(part, async);
			Assert.Matches($@"^{System.Text.RegularExpressions.Regex.Escape(subject)} can't be read at byte \d+ of xl/worksheets/sheet1\.bin: ", e.Message);
			Assert.EndsWith(detail + ".", e.Message);
			Assert.Equal(subject.Substring(4), e.Location);
		}

		// Their offsets: the record's. A short cell past the grid fails as a full one there does; one cut short at its cell.
		var at = Concat(Raw(Biff12Type.BeginSheet), Raw(Biff12Type.BeginSheetData), Row(2)).Length;
		Assert.StartsWith($"Row Data!3:3 can't be read at byte {at} of", (await ErrorAsync(first, async)).Message);
		var past = await ErrorAsync(SheetOf(Row(0), Cell(Biff12Type.CellBlank, XlsbSheets.Cell(CellReference.MaxColumns - 1, 0)), Short(Biff12Type.CellBlank, XlsbSheets.Cell(0, 0))), async);
		var fullPast = await ErrorAsync(SheetOf(Row(0), Cell(Biff12Type.CellBlank, XlsbSheets.Cell(CellReference.MaxColumns, 0))), async);
		Assert.EndsWith("it is past the last column, XFD.", past.Message);
		Assert.Equal(Regex(fullPast.Message), Regex(past.Message));
		var cut = await ErrorAsync(SheetOf(Row(0), full, Raw(Biff12Type.ShortRk, [0, 0, 0, 0, 1, 2, 3])), async);
		Assert.Matches(@"^Cell Data!B1 can't be read at byte \d+ of xl/worksheets/sheet1\.bin: a BrtShortRk's value \(RkNumber\) needs 4 bytes, and the record has 3 left\.$", cut.Message);
		var longer = await ErrorAsync(SheetOf(Row(0), full, Raw(Biff12Type.ShortRk, new byte[9])), async);
		Assert.EndsWith("its record of type 13 has 9 bytes, more than the 8 that type can have.", longer.Message);

		static string Regex(string message) => System.Text.RegularExpressions.Regex.Replace(message, @"at byte \d+", "at byte #");
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task MarksARowOnlyWhileItsFateIsUnknown(bool async)
	{
		// Fills of one record, empty rows kept so that the rows missing before row 5 fill each fill, through an 8-byte window
		// under a MaxPartSize of 1 KB: a skipped record of 2,000 bytes after each row would pass it if a mark kept it.
		var big = Raw(3000, new byte[2000]);
		var sheet = SheetOf(Row(0), Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, (1u << 2) | 2)), big, Row(4), big, Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, (5u << 2) | 2)), big, Row(5), big);

		var (records, error) = await ReadAsync(sheet, async, skipEmptyRows: false, perFill: 1, window: 8, maxSize: 1024);
		Assert.Null(error);
		Assert.Equal(["1: number:1", "2: ()", "3: ()", "4: ()", "5: number:5", "6: ()"], records);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task NamesTheCellOrRowOfDamage(bool async)
	{
		// A field past its record: the cell, by its column. A record past its type's bound: the row it is in.
		var cut = SheetOf(Row(0), Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, 2)), Raw(Biff12Type.CellRk, Concat(XlsbSheets.Cell(1, 0), [0, 0])));
		var e = await ErrorAsync(cut, async);
		Assert.Equal("Data!B1", e.Location);
		Assert.Equal(1, e.LineNumber);
		Assert.Matches(@"^Cell Data!B1 can't be read at byte \d+ of xl/worksheets/sheet1\.bin: a BrtCellRk's value \(RkNumber\) needs 4 bytes, and the record has 2 left\.$", e.Message);
		Assert.True(RecordError.TryGet(e.InnerException!, out _, out _));

		var long1 = SheetOf(Row(2), Raw(Biff12Type.CellRk, Concat(XlsbSheets.Cell(1, 0), new byte[5])));
		e = await ErrorAsync(long1, async);
		Assert.Equal("Data!3:3", e.Location);
		Assert.Matches(@"^Row Data!3:3 can't be read at byte \d+ of xl/worksheets/sheet1\.bin: its record of type 2 has 13 bytes, more than the 12 that type can have\.$", e.Message);

		// Values Excel never writes, at their cells (decision 29).
		e = await ErrorAsync(SheetOf(Row(0), Cell(Biff12Type.CellError, XlsbSheets.ByteCell(2, 0x05))), async);
		Assert.Matches(@"^Cell Data!C1 can't be read at byte \d+ of xl/worksheets/sheet1\.bin: its error, 0x05, is not one of Excel's\.$", e.Message);
		e = await ErrorAsync(SheetOf(Row(0), Cell(Biff12Type.FormulaBool, XlsbSheets.FormulaCell(3, [2], []))), async);
		Assert.Matches(@"^Cell Data!D1 can't be read at byte \d+ of xl/worksheets/sheet1\.bin: its boolean, 2, is not 0 or 1\.$", e.Message);
		e = await ErrorAsync(SheetOf(Row(0), Cell(Biff12Type.CellIsst, XlsbSheets.SharedCell(0, 3))), async);
		Assert.EndsWith("it is shared string 3, past the last of test.xml, 2.", e.Message);
		e = await ErrorAsync(SheetOf(Row(0), Cell(Biff12Type.CellIsst, XlsbSheets.SharedCell(0, -1))), async);
		Assert.EndsWith("its value, \"-1\", is not a shared string index.", e.Message);
		e = await ErrorAsync(SheetOf(Row(0), Cell(Biff12Type.CellString, Concat(XlsbSheets.Cell(0, 0), UInt32(32768), new byte[8]))), async);
		Assert.EndsWith("a BrtCellSt's value has 32768 characters, more than the 32767 it can have.", e.Message);

		// The grid and the order, as SheetScanner says them.
		e = await ErrorAsync(SheetOf(Row(CellReference.MaxRow)), async);
		Assert.EndsWith("its row number, 1048577, is not one of a sheet's (1 to 1048576).", e.Message);
		e = await ErrorAsync(SheetOf(Row(-1)), async);
		Assert.EndsWith("its row number, 0, is not one of a sheet's (1 to 1048576).", e.Message);
		e = await ErrorAsync(SheetOf(Row(4), Row(2)), async);
		Assert.EndsWith("it is not after the row before it, 5: rows must be in order.", e.Message);
		e = await ErrorAsync(SheetOf(Row(0), Cell(Biff12Type.CellBlank, XlsbSheets.Cell(CellReference.MaxColumns, 0))), async);
		Assert.EndsWith("it is past the last column, XFD.", e.Message);
		e = await ErrorAsync(SheetOf(Row(0), Cell(Biff12Type.CellBlank, XlsbSheets.Cell(-1, 0))), async);
		Assert.EndsWith("it is past the last column, XFD.", e.Message);
		e = await ErrorAsync(SheetOf(Row(0), Cell(Biff12Type.CellBlank, XlsbSheets.Cell(2, 0)), Cell(Biff12Type.CellBlank, XlsbSheets.Cell(1, 0))), async);
		Assert.EndsWith("it is not after the cell before it, C1: a row's cells must be in column order.", e.Message);

		// The sheet's own records.
		e = await ErrorAsync(SheetOf(Cell(Biff12Type.CellBlank, XlsbSheets.Cell(0, 0))), async);
		Assert.Matches(@"^Sheet Data can't be read at byte \d+ of xl/worksheets/sheet1\.bin: its cell record of type 1 is outside a row\.$", e.Message);
		e = await ErrorAsync(new BiffBuilder().Record(Biff12Type.BeginSheetData).ToArray(), async);
		Assert.Equal("Sheet Data can't be read at byte 0 of xl/worksheets/sheet1.bin: the part's first record is of type 145, not BrtBeginSheet (129).", e.Message);
		e = await ErrorAsync([], async);
		Assert.Equal("Sheet Data can't be read at byte 0 of xl/worksheets/sheet1.bin: the part has no BrtBeginSheet, which starts a sheet part's records.", e.Message);
		var open = new BiffBuilder().Record(Biff12Type.BeginSheet).Record(Biff12Type.BeginSheetData).Record(Biff12Type.RowHeader, XlsbSheets.RowHeader(0)).ToArray();
		e = await ErrorAsync(open, async);
		Assert.Equal($"Sheet Data can't be read at byte {open.Length} of xl/worksheets/sheet1.bin: the part ends before its rows end.", e.Message);
		e = await ErrorAsync(open.AsSpan(0, open.Length - 3).ToArray(), async);
		Assert.Matches(@"^Sheet Data can't be read at byte 6 of xl/worksheets/sheet1\.bin: the part ends inside a record of type 0: it has \d+ of its 25 bytes\.$", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task NamesTheSheetForDamageAfterARowsCells(bool async)
	{
		// A BIFF12 row has no end record: damage in the next row's header, or in any record after a row's cells but a
		// cell's, is the sheet's, as an .xlsx's is after </row>. The merged pre-pass says the same of the headers' damage,
		// which it reads too (the bounds of types it skips aren't its to check); a cell's record cut short is still its
		// row's, where the pre-pass, which skips it, names the sheet, as an .xlsx's raw skip of a cut sheetData does.
		var cells = Concat(Row(2), Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, 6)));
		var head = Concat(Raw(Biff12Type.BeginSheet), Raw(Biff12Type.BeginSheetData), cells);
		var at = head.Length;
		var cases = new (byte[] Part, string Detail, bool PrePass)[]
		{
			(SheetOf(cells, Raw(Biff12Type.RowHeader, new byte[146])), "its record of type 0 has 146 bytes, more than the 145 that type can have", false),
			(Concat(head, [0x00]), "the part ends inside a record's header", true),
			(Concat(head, [0x81, 0x81, 0x01, 0x00]), "its type's bytes, 0x81 0x81, go on into a third, which no record type has", true),
			(Concat(head, Raw(Brt.CellMeta, Int32(0)).AsSpan(0, 4).ToArray()), "the part ends inside a record of type 49: it has 2 bytes fewer than its size says", true),
			(SheetOf(cells, Raw(Biff12Type.AlternateEnd)), "its record of type 38 ends a block of records, and none is open", true),
			(SheetOf(cells, Raw(Biff12Type.ColumnInfo, new byte[19])), "its record of type 60 has 19 bytes, more than the 18 that type can have", false),
		};
		foreach (var (part, detail, prePass) in cases)
		{
			var e = await ErrorAsync(part, async);
			Assert.Equal($"Sheet Data can't be read at byte {at} of xl/worksheets/sheet1.bin: {detail}.", e.Message);
			Assert.Null(e.Location);
			Assert.Equal(0, e.LineNumber);
			if (prePass)
			{
				Assert.Equal(e.Message, (await Assert.ThrowsAsync<CsvFormatException>(() => MergedAsync(part, async))).Message);
			}
			else
			{
				Assert.Null(await MergedAsync(part, async));
			}
		}

		var cut = Concat(head, Cell(Biff12Type.CellRk, XlsbSheets.RkCell(1, 6)).AsSpan(0, 5).ToArray());
		var row = await ErrorAsync(cut, async);
		Assert.Equal($"Row Data!3:3 can't be read at byte {at} of xl/worksheets/sheet1.bin: the part ends inside a record of type 2: it has 3 of its 12 bytes.", row.Message);
		Assert.Equal("Data!3:3", row.Location);
		Assert.Equal(3, row.LineNumber);
		var merged = await Assert.ThrowsAsync<CsvFormatException>(() => MergedAsync(cut, async));
		Assert.Equal($"Sheet Data can't be read at byte {at} of xl/worksheets/sheet1.bin: the part ends inside a record of type 2: it has 9 bytes fewer than its size says.", merged.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ThrowsItsFaultAgain(bool async)
	{
		var sheet = SheetOf(Row(0), Cell(Biff12Type.CellRk, XlsbSheets.RkCell(0, 6)), Row(1), Cell(Biff12Type.CellError, XlsbSheets.ByteCell(0, 0x99)));
		using var scanner = Open(sheet, perFill: 1);
		var captured = new Captured(1);
		var target = new CapturingTarget(captured);
		Assert.True(async ? await scanner.FillAsync(target, CancellationToken.None) : scanner.Fill(target));
		var first = await Assert.ThrowsAsync<CsvFormatException>(async () => _ = async ? await scanner.FillAsync(target, CancellationToken.None) : scanner.Fill(target));
		var again = await Assert.ThrowsAsync<CsvFormatException>(async () => _ = async ? await scanner.FillAsync(target, CancellationToken.None) : scanner.Fill(target));
		Assert.Same(first, again);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FailsALimitAsALimit(bool async)
	{
		// A formula's record past MaxPartSize, a type without a bound of its own: InvalidDataException, not the sheet's content.
		var formula = Cell(Biff12Type.FormulaNumber, XlsbSheets.FormulaCell(0, XlsbSheets.Double(1), new byte[2000]));
		var (_, error) = await ReadAsync(SheetOf(Row(0), formula), async, maxSize: 1024);
		Assert.IsType<InvalidDataException>(error);
		Assert.Contains("more than ExcelReaderOptions.MaxPartSize (1024 bytes)", error!.Message);
		Assert.False(RecordError.TryGet(error, out _, out _));

		// A shared string longer than its record: the bytes beyond it count toward the workbook's uncompressed size.
		var shared = Enumerable.Range(0, 1000).Select(i => Concat(Row(i), Cell(Biff12Type.CellIsst, XlsbSheets.SharedCell(0, 2)))).ToArray();
		var package = await TestPackage.Workbook("Data").OpenAsync(false);
		using var budget = new LimitedReadStream(new MemoryStream(), package, PartName, long.MaxValue, package.Guard.Total + 50_000);
		(_, error) = await ReadAsync(SheetOf(shared), async, budget: budget);
		Assert.IsType<InvalidDataException>(error);
		Assert.Contains("ExcelReaderOptions.MaxUncompressedSize", error!.Message);
		package.Dispose();
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ChargesAStringTheBytesItHasBeyondItsRecord(bool async)
	{
		// 100 bytes against a record of 14 (a 2-byte header and 12 bytes), and nothing for one shorter.
		var package = await TestPackage.Workbook("Data").OpenAsync(false);
		var start = package.Guard.Total;
		using var budget = new LimitedReadStream(new MemoryStream(), package, PartName, long.MaxValue, long.MaxValue);
		var (records, error) = await ReadAsync(SheetOf(Row(0), Cell(Biff12Type.CellIsst, XlsbSheets.SharedCell(0, 0)), Cell(Biff12Type.CellIsst, XlsbSheets.SharedCell(1, 2))), async, budget: budget);

		Assert.Null(error);
		Assert.Single(records);
		Assert.Equal(100 - 14, package.Guard.Total - start);
		package.Dispose();
	}

	[Theory]
	[InlineData("y1", "Rows", "row 4")]
	[InlineData("y6", "Rows", "row 6")]
	[InlineData("y2", "Rows", "column E")]
	[InlineData("y8", "Rows", "")]
	[InlineData("y11", "Rows", "")]
	[InlineData("y4", "Rows", "")]
	[InlineData("y7", "Rows", "every column without a record")]
	[InlineData("y3", "Standard", "no column")]
	[InlineData("y9", "Tail", "")]
	[InlineData("y10", "Tail", "")]
	public async Task HidesWhatExcelHides(string variant, string sheet, string change)
	{
		// The heavy check's copies of hidden.xlsb, each one field changed, against what Excel hid in each (p10-excel.md, section 2):
		// a row of height 0 whatever its flags (y1, y6); a column of width 0 whatever fHidden and fUserSet say (y2, y8, y11);
		// the columns no record covers when dxGCol is 0 (y7), not when it is unset (y3, y9, y10); cchDefColWidth 0 hides
		// nothing (y4).
		var parts = new Dictionary<string, string> { ["Rows"] = "xl/worksheets/sheet1.bin", ["Tail"] = "xl/worksheets/sheet2.bin", ["Standard"] = "xl/worksheets/sheet3.bin" };
		Func<byte[], byte[]> edit = variant switch
		{
			"y1" => p => Patch(p, Biff12Type.RowHeader, b => Rw(b) == 3, b => { BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(8), 0); b[11] = (byte)((b[11] | 0x20) & ~0x10); }),
			"y6" => p => Patch(p, Biff12Type.RowHeader, b => Rw(b) == 5, b => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(8), 0)),
			"y2" => p => Patch(p, Biff12Type.ColumnInfo, b => Rw(b) == 4, b => BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), 0)),
			"y8" => p => Patch(p, Biff12Type.ColumnInfo, b => Rw(b) == 1, b => b[16] &= unchecked((byte)~1)),
			"y11" => p => Patch(p, Biff12Type.ColumnInfo, b => Rw(b) == 1, b => b[16] &= unchecked((byte)~2)),
			"y4" => p => Patch(p, Biff12Type.SheetFormat, _ => true, b => BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(4), 0)),
			"y7" => p => Patch(p, Biff12Type.SheetFormat, _ => true, b => BinaryPrimitives.WriteUInt32LittleEndian(b, 0)),
			"y9" or "y3" => p => Patch(p, Biff12Type.SheetFormat, _ => true, b => BinaryPrimitives.WriteUInt32LittleEndian(b, uint.MaxValue)),
			_ => p => Patch(p, Biff12Type.SheetFormat, _ => true, b => BinaryPrimitives.WriteUInt32LittleEndian(b, 2234)),
		};

		var before = await StructuresAsync(Patched("excel/hidden.xlsb", parts[sheet], p => p));
		var after = await StructuresAsync(Patched("excel/hidden.xlsb", parts[sheet], edit));
		var columns = Enumerable.Range(0, CellReference.MaxColumns);
		var (rows, hidden) = (before[sheet].HiddenRows, columns.Where(c => before[sheet].HiddenColumns[c]).ToList());
		var (rowsAfter, hiddenAfter) = (after[sheet].HiddenRows, columns.Where(c => after[sheet].HiddenColumns[c]).ToList());
		switch (change)
		{
			case "row 4" or "row 6":
				Assert.Equal(rows.Append(change == "row 4" ? 4 : 6).OrderBy(r => r), rowsAfter.OrderBy(r => r));
				Assert.Equal(hidden, hiddenAfter);

				break;
			case "column E":
				Assert.Equal(rows, rowsAfter);
				Assert.Equal(hidden.Append(4).OrderBy(c => c), hiddenAfter);

				break;
			case "every column without a record":
				Assert.Equal(columns.Where(c => c != 4), hiddenAfter);

				break;
			case "no column":
				Assert.Equal(columns.Where(c => c != 1), hidden);
				Assert.Empty(hiddenAfter);

				break;
			default:
				Assert.Equal(rows, rowsAfter);
				Assert.Equal(hidden, hiddenAfter);
				Assert.NotEmpty(hidden);

				break;
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FindsTheMergedRanges(bool async)
	{
		// Out of order and reversed, read as blocks in order; nothing after the list read.
		var sheet = SheetOf(Row(0)).Concat(Merged(XlsbSheets.Area(4, 2, 1, 1), XlsbSheets.Area("A1:B1"))).Concat(new byte[] { 0xFF, 0xFF, 0xFF }).ToArray();
		var merged = await MergedAsync(sheet, async);
		Assert.Equal(["A1:B1", "B3:B5"], merged!.Ranges.Select(r => r.ToString()));

		// None, or an empty list.
		Assert.Null(await MergedAsync(SheetOf(Row(0)), async));
		Assert.Null(await MergedAsync(Concat(SheetOf(Row(0)), Merged()), async));

		// Past the grid, overlapping, cut short, or a list that doesn't end: the sheet's errors.
		var e = await Assert.ThrowsAsync<CsvFormatException>(() => MergedAsync(Concat(SheetOf(), Merged(XlsbSheets.Area(0, CellReference.MaxRow, 0, 0))), async));
		Assert.Matches(@"^Sheet Data can't be read at byte \d+ of xl/worksheets/sheet1\.bin: a BrtMergeCell's range, rows 0 to 1048576 and columns 0 to 0 from 0 \(the grid's are 0 to 1048575 and 0 to 16383\), is past the grid\.$", e.Message);
		e = await Assert.ThrowsAsync<CsvFormatException>(() => MergedAsync(Concat(SheetOf(), Merged(XlsbSheets.Area("A1:B2"), XlsbSheets.Area("B2:C3"))), async));
		Assert.EndsWith("its merged cells A1:B2 and B2:C3 overlap.", e.Message);
		var cut = new BiffBuilder().Record(Biff12Type.BeginMergeCells, Int32(1)).Record(Biff12Type.MergeCell, new byte[12]).ToArray();
		e = await Assert.ThrowsAsync<CsvFormatException>(() => MergedAsync(Concat(SheetOf(), cut), async));
		Assert.EndsWith("a BrtMergeCell's last column (colLast) needs 4 bytes, and the record has 0 left.", e.Message);
		var open = new BiffBuilder().Record(Biff12Type.BeginMergeCells, Int32(1)).Record(Biff12Type.MergeCell, XlsbSheets.Area("A1:B2")).ToArray();
		e = await Assert.ThrowsAsync<CsvFormatException>(() => MergedAsync(Concat(SheetOf(), open), async));
		Assert.EndsWith("the part ends inside its merged cells: BrtBeginMergeCells has no BrtEndMergeCells.", e.Message);

		// Each range counts toward MaxPartSize as it is collected.
		var many = Merged([.. Enumerable.Range(0, 10).Select(i => XlsbSheets.Area(i, i, 0, 1))]);
		var limit = await Assert.ThrowsAsync<InvalidDataException>(() => MergedAsync(Concat(SheetOf(), many), async, maxSize: 100));
		Assert.Equal("The merged cells of xl/worksheets/sheet1.bin take more than ExcelReaderOptions.MaxPartSize (100 bytes).", limit.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsTheDimension(bool async)
	{
		var head = new BiffBuilder().Record(Biff12Type.BeginSheet).Record(Brt.WsProp, new byte[23]);
		async Task<ExcelRange?> DimensionAsync(byte[] dimension)
		{
			var sheet = head.ToArray().Concat(dimension).Concat(new BiffBuilder().Record(Biff12Type.BeginSheetData).Record(Biff12Type.EndSheetData).Record(Biff12Type.EndSheet).ToArray()).ToArray();
			using var source = await XlsbPackage.OpenAsync(XlsbPackage.Sheet(sheet), async);

			return await Packages.Run(async, a => source.ReadDimensionAsync(source.Sheets[0], Packages.Limits, a, CancellationToken.None));
		}

		Assert.Equal(ExcelRange.Parse("B1:G15"), await DimensionAsync(Raw(Biff12Type.SheetDimension, XlsbSheets.Area(0, 14, 1, 6))));
		Assert.Equal(ExcelRange.Parse("B1:G15"), await DimensionAsync(Raw(Biff12Type.SheetDimension, XlsbSheets.Area(14, 0, 6, 1))));
		Assert.Null(await DimensionAsync(Raw(Biff12Type.SheetDimension, XlsbSheets.Area(0, 0, 0, CellReference.MaxColumns))));
		Assert.Null(await DimensionAsync([]));
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => DimensionAsync(Raw(Biff12Type.SheetDimension, new byte[12])));
		Assert.EndsWith("a BrtWsDim's last column (colLast) needs 4 bytes, and the record has 0 left.", e.Message);

		// After the rows' start, a dimension isn't looked for; through the workbook, damage reads as none.
		var after = new BiffBuilder().Record(Biff12Type.BeginSheet).Record(Biff12Type.BeginSheetData).Record(Biff12Type.SheetDimension, XlsbSheets.Area("A1:B2")).Record(Biff12Type.EndSheetData).Record(Biff12Type.EndSheet).ToArray();
		using var workbook = new ExcelWorkbook(await XlsbPackage.OpenAsync(XlsbPackage.Sheet(after), async), ExcelReaderOptions.Default, false);
		Assert.Null(workbook.Sheets[0].Dimension);
		using var damaged = new ExcelWorkbook(await XlsbPackage.OpenAsync(XlsbPackage.Sheet(Concat(head.ToArray(), Raw(Biff12Type.SheetDimension, new byte[3]))), async), ExcelReaderOptions.Default, false);
		Assert.Null(damaged.Sheets[0].Dimension);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsTheTableParts(bool async)
	{
		// A caption, else stName; the display name, else the name; in the order of the sheet's relationships.
		var orders = XlsbSheets.Table("Orders1", "Orders", XlsbSheets.Area("B2:D6"), 1, 1, (null, "Item"), ("Qty", null), ("x", "Line" + '\n' + "break"));
		var plain = XlsbSheets.Table("Plain", null, XlsbSheets.Area("F1:F3"), 0, 0, (null, "Only"));
		var package = XlsbPackage.Sheet(SheetOf(Row(0)))
			.WithTable("xl/worksheets/sheet1.bin", orders)
			.WithTable("xl/worksheets/sheet1.bin", plain);
		using (var workbook = new ExcelWorkbook(await XlsbPackage.OpenAsync(package, async), ExcelReaderOptions.Default, false))
		{
			Assert.Equal(
				["Data!Orders B2:D6 header 1 totals 1 Item|Qty|Line<0A>break", "Data!Plain F1:F3 header 0 totals 0 Only"],
				CorpusFiles.Tables(workbook));
			Assert.Equal(["xl/tables/table1.bin", "xl/tables/table2.bin"], workbook.Sheets[0].Part.Tables.Select(t => t.PartName));
		}

		// Damage, at the part's BrtBeginList.
		var cases = new (byte[] Table, string Detail)[]
		{
			(XlsbSheets.Table("T", "T", XlsbSheets.Area("A1:B2"), 1, 0, (null, null)), "a table column (BrtBeginListCol) has no name: neither stCaption nor stName"),
			(XlsbSheets.Table(null, null, XlsbSheets.Area("A1:B2"), 1, 0, (null, "A")), "the table has no name"),
			(XlsbSheets.Table("T", "T", XlsbSheets.Area("A1:A2"), 1, 2, (null, "A")), "its header and totals rows, 3, are more than the 2 rows of its ref, A1:A2"),
			(XlsbSheets.Table("T", "T", XlsbSheets.Area("A1:A2"), -1, 0, (null, "A")), "its header rows, -1, are not a number of rows (0 or more)"),
			(XlsbSheets.Table("T", "T", XlsbSheets.Area(0, CellReference.MaxRow, 0, 0), 1, 0, (null, "A")), "a BrtBeginList's block (rfxList), rows 0 to 1048576 and columns 0 to 0 from 0 (the grid's are 0 to 1048575 and 0 to 16383), is past the grid"),
			(new BiffBuilder().Record(Biff12Type.BeginListColumn, new byte[24]).ToArray(), "the part's first record is of type 347, not BrtBeginList (343)"),
			([], "the part has no BrtBeginList (343), which starts a table part's records"),
		};
		foreach (var (table, detail) in cases)
		{
			var damaged = XlsbPackage.Sheet(SheetOf(Row(0))).WithTable("xl/worksheets/sheet1.bin", table);
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => XlsbPackage.OpenAsync(damaged, async));
			Assert.Matches(@"^The records of xl/tables/table1\.bin can't be read at byte \d+: ", e.Message);
			Assert.EndsWith(detail + ".", e.Message);
		}

		// A part that ends before BrtEndList, even at a record's end, is damage at its length, as an unclosed <table> is, not
		// a table of the columns read so far: messy.xlsb's first table cut after its first column.
		var length = 0;
		var cutTable = Patched("excel/messy.xlsb", "xl/tables/table1.bin", bytes =>
		{
			length = Records(bytes).First(r => r.Type == Biff12Type.BeginListColumn).End;

			return bytes.AsSpan(0, length).ToArray();
		});
		var ended = await Assert.ThrowsAsync<InvalidDataException>(() => XlsbPackage.OpenAsync(new MemoryStream(cutTable), async));
		Assert.Equal($"The records of xl/tables/table1.bin can't be read at byte {length}: the part ends before BrtEndList (344), which ends a table part's records.", ended.Message);

		// A relationship to a part that isn't there lists no table, as an .xlsx's.
		var missing = XlsbPackage.Sheet(SheetOf(Row(0))).Relate("xl/worksheets/sheet1.bin", TestPackage.RelationshipType("table"), "../tables/table9.bin");
		using var none = await XlsbPackage.OpenAsync(missing, async);
		Assert.Empty(none.Sheets[0].Tables);
	}

	/// <summary>A random double whose low 34 bits are 0, as a float RK holds.</summary>
	/// <param name="random">The generator.</param>
	/// <returns>The double.</returns>
	private static double HighBits(Random random) => BitConverter.Int64BitsToDouble((long)((((ulong)random.Next() & 0x3FFFF) << 34) | ((ulong)random.Next(0x3FF - 30, 0x3FF + 30) << 52)));

	/// <summary>
	/// The records of a BIFF12 part, as the heavy check's decoder walks them: each one's type, where it starts and ends, and
	/// the alternate-content and future-record blocks open after it.
	/// </summary>
	/// <param name="part">The part, whole.</param>
	/// <returns>The records, in order.</returns>
	internal static List<(int Type, int Start, int End, int Depth)> Records(byte[] part)
	{
		var records = new List<(int Type, int Start, int End, int Depth)>();
		var depth = 0;
		var i = 0;
		while (i < part.Length)
		{
			var start = i;
			var type = (int)part[i++];
			if ((type & 0x80) != 0)
			{
				type = (type & 0x7F) | ((part[i++] & 0x7F) << 7);
			}

			var length = 0;
			for (var k = 0; k < 4; k++)
			{
				var b = part[i++];
				length |= (b & 0x7F) << (7 * k);
				if ((b & 0x80) == 0)
				{
					break;
				}
			}

			i += length;
			depth += type is Biff12Type.AlternateBegin or Biff12Type.FutureBegin ? 1 : type is Biff12Type.AlternateEnd or Biff12Type.FutureEnd ? -1 : 0;
			records.Add((type, start, i, depth));
		}

		return records;
	}

	/// <summary>A short cell record (decision 32 as built) from its full record's type and body (<see cref="XlsbSheets.Short"/>).</summary>
	/// <param name="type">The full record's type.</param>
	/// <param name="body">The full record's body: its column is dropped.</param>
	/// <returns>The record.</returns>
	internal static byte[] Short(int type, byte[] body)
	{
		var (shortType, shortBody) = XlsbSheets.Short(type, body);

		return Raw(shortType, shortBody);
	}

	/// <summary>A sheet part of records: <c>BrtBeginSheet</c>, the rows' start, the records given, the rows' end and <c>BrtEndSheet</c>.</summary>
	/// <param name="records">The rows' records, each whole.</param>
	/// <returns>The part's bytes.</returns>
	internal static byte[] SheetOf(params byte[][] records) =>
		Concat(Raw(Biff12Type.BeginSheet), Raw(Biff12Type.BeginSheetData), Concat(records), Raw(Biff12Type.EndSheetData), Raw(Biff12Type.EndSheet));

	/// <summary>A record: its header, then its body.</summary>
	/// <param name="type">The type.</param>
	/// <param name="body">The body.</param>
	/// <returns>The record.</returns>
	internal static byte[] Raw(int type, params byte[] body) => new BiffBuilder().Record(type, body).ToArray();

	/// <summary>A cell record.</summary>
	/// <param name="type">The cell's record type.</param>
	/// <param name="body">Its body (<see cref="XlsbSheets"/>).</param>
	/// <returns>The record.</returns>
	internal static byte[] Cell(int type, byte[] body) => Raw(type, body);

	/// <summary>A <c>BrtRowHdr</c> record.</summary>
	/// <param name="row">The row, from 0.</param>
	/// <returns>The record.</returns>
	internal static byte[] Row(int row) => Raw(Biff12Type.RowHeader, XlsbSheets.RowHeader(row));

	/// <summary>The records of a sheet's merged ranges: <c>BrtBeginMergeCells</c>, a <c>BrtMergeCell</c> each, <c>BrtEndMergeCells</c>.</summary>
	/// <param name="ranges">The ranges' <c>RfX</c>s.</param>
	/// <returns>The records.</returns>
	internal static byte[] Merged(params byte[][] ranges)
	{
		var builder = new BiffBuilder().Record(Biff12Type.BeginMergeCells, Int32(ranges.Length));
		foreach (var range in ranges)
		{
			builder.Record(Biff12Type.MergeCell, range);
		}

		return builder.Record(Biff12Type.EndMergeCells).ToArray();
	}

	/// <summary>Opens a scanner of a sheet part.</summary>
	/// <param name="part">The part.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="perFill">The records a fill takes; for the target, not the scanner.</param>
	/// <param name="window">The size the records' window starts at.</param>
	/// <param name="maxSize">The window's limit.</param>
	/// <param name="budget">The budget, or <see langword="null"/>.</param>
	/// <returns>The scanner.</returns>
	private static XlsbSheetScanner Open(byte[] part, bool skipEmptyRows = true, int perFill = int.MaxValue, int window = Biff12Records.DefaultSize, long maxSize = 1 << 20, LimitedReadStream? budget = null)
	{
		_ = perFill;

		return new XlsbSheetScanner(new Biff12Records(new MemoryStream(part), PartName, maxSize, window), "Data", Strings, StyleTable.Empty, skipEmptyRows, budget);
	}

	/// <summary>Reads a sheet part to its end or its error.</summary>
	/// <param name="part">The part.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="skipEmptyRows">Whether rows without a value are dropped.</param>
	/// <param name="perFill">The records a fill takes.</param>
	/// <param name="window">The size the records' window starts at.</param>
	/// <param name="maxSize">The window's limit.</param>
	/// <param name="budget">The budget, or <see langword="null"/>.</param>
	/// <returns>The records, described, and the error, if one.</returns>
	private static async Task<(List<string> Records, Exception? Error)> ReadAsync(
		byte[] part, bool async, bool skipEmptyRows = true, int perFill = int.MaxValue, int window = Biff12Records.DefaultSize, long maxSize = 1 << 20, LimitedReadStream? budget = null)
	{
		using var scanner = Open(part, skipEmptyRows, perFill, window, maxSize, budget);
		var captured = new Captured(perFill);
		Exception? error = null;
		try
		{
			await Sheets.FillAllAsync(scanner, captured, async);
		}
		catch (Exception e) when (e is CsvFormatException or InvalidDataException)
		{
			error = e;
		}

		return ([.. captured.Records.Select(r => r.ToString())], error);
	}

	/// <summary>Reads a sheet part that must fail with the sheet's error.</summary>
	/// <param name="part">The part.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>The error.</returns>
	private static async Task<CsvFormatException> ErrorAsync(byte[] part, bool async) => Assert.IsType<CsvFormatException>((await ReadAsync(part, async)).Error);

	/// <summary>Finds a sheet part's merged ranges by the pre-pass.</summary>
	/// <param name="part">The part.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="maxSize">The window's and the ranges' limit.</param>
	/// <returns>The ranges, or <see langword="null"/>.</returns>
	private static async Task<MergedCells?> MergedAsync(byte[] part, bool async, long maxSize = 1 << 20)
	{
		using var records = new Biff12Records(new MemoryStream(part), PartName, maxSize, 8);

		return await XlsbMergedCells.ReadAsync(records, "Data", maxSize, async, CancellationToken.None);
	}

	/// <summary>The first 4 bytes of a body, as the row of a <c>BrtRowHdr</c> or the first column of a <c>BrtColInfo</c>.</summary>
	/// <param name="body">The body.</param>
	/// <returns>The value.</returns>
	private static int Rw(byte[] body) => BinaryPrimitives.ReadInt32LittleEndian(body);

	/// <summary>
	/// Changes the body of the first record of a type that a test picks in a part, as the heavy check's <c>patch_hidden.py</c>
	/// patched its copies, the record's length the same.
	/// </summary>
	/// <param name="part">The part.</param>
	/// <param name="type">The record's type.</param>
	/// <param name="picks">Whether a record's body is the one.</param>
	/// <param name="edit">Changes the body in place.</param>
	/// <returns>The part, changed.</returns>
	private static byte[] Patch(byte[] part, int type, Func<byte[], bool> picks, Action<byte[]> edit)
	{
		var copy = (byte[])part.Clone();
		var i = 0;
		while (i < copy.Length)
		{
			var recordType = (int)copy[i++];
			if ((recordType & 0x80) != 0)
			{
				recordType = (recordType & 0x7F) | ((copy[i++] & 0x7F) << 7);
			}

			var length = 0;
			for (var k = 0; k < 4; k++)
			{
				var b = copy[i++];
				length |= (b & 0x7F) << (7 * k);
				if ((b & 0x80) == 0)
				{
					break;
				}
			}

			var body = copy.AsSpan(i, length).ToArray();
			if (recordType == type && picks(body))
			{
				edit(body);
				body.CopyTo(copy, i);

				return copy;
			}

			i += length;
		}

		throw new InvalidOperationException($"No record of type {type} to patch.");
	}

	/// <summary>A corpus <c>.xlsb</c> with one part changed.</summary>
	/// <param name="file">The file.</param>
	/// <param name="part">The part.</param>
	/// <param name="edit">Changes the part's bytes.</param>
	/// <returns>The package's bytes.</returns>
	private static byte[] Patched(string file, string part, Func<byte[], byte[]> edit)
	{
		var output = new MemoryStream();
		using (var source = new ZipArchive(File.OpenRead(CorpusFiles.PathOf(file)), ZipArchiveMode.Read))
		using (var target = new ZipArchive(output, ZipArchiveMode.Create, true))
		{
			foreach (var entry in source.Entries)
			{
				using var read = entry.Open();
				using var bytes = new MemoryStream();
				read.CopyTo(bytes);
				var data = entry.FullName == part ? edit(bytes.ToArray()) : bytes.ToArray();
				using var write = target.CreateEntry(entry.FullName).Open();
				write.Write(data, 0, data.Length);
			}
		}

		return output.ToArray();
	}

	/// <summary>Reads each worksheet's hidden rows and columns of a package (<see cref="CorpusFiles.Structures(WorkbookSource, bool)"/>).</summary>
	/// <param name="package">The package's bytes.</param>
	/// <returns>Each worksheet's structure, by name.</returns>
	private static async Task<Dictionary<string, SheetStructure>> StructuresAsync(byte[] package)
	{
		using var source = await XlsbPackage.OpenAsync(new MemoryStream(package), false);

		return CorpusFiles.Structures(source);
	}
}
