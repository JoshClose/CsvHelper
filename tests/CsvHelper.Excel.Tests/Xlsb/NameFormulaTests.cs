using System.Globalization;
using System.Text;
using CsvHelper.Excel.Tests.Biff;

namespace CsvHelper.Excel.Tests.Xlsb;

/// <summary>
/// A defined name's text in BIFF12's layout: the cases of decision 23's renderer (Phase 10's step 10), each with the text an
/// <c>.xlsx</c> holds, now rendered by the formula decompiler at a name's place (step 15b, which retired that renderer and
/// renders every name through the decompiler); the formulas the old renderer left without text and the decompiler renders
/// have their texts here, and those it refuses still have none.
/// </summary>
public class NameFormulaTests
{
	/// <summary>The sheets of the tests' workbook, by their index in its workbook part.</summary>
	private static readonly string[] Sheets = ["Report", "Q1 Orders", "Bob's", "2024", "A1", "Tables", "Filtered"];

	/// <summary>
	/// The tests' extern sheets: the workbook's own sheets one at a time (0 to 6), a deleted sheet (7), ranges of sheets (8, 9),
	/// another book's (10), the add-ins' (11), the book as a whole (12), and a sheet past the workbook's (13).
	/// </summary>
	private static readonly ExternSheets Externs = new(
		[new(ExternBookKind.Self), new(ExternBookKind.External, "rId1"), new(ExternBookKind.AddIn, names: ["F"])],
		[
			new(0, 0, 0), new(0, 1, 1), new(0, 2, 2), new(0, 3, 3), new(0, 4, 4), new(0, 5, 5), new(0, 6, 6),
			new(0, -1, -1), new(0, 5, 6), new(0, 0, 1), new(1, 0, 0), new(2, -2, -2), new(0, -2, -2), new(0, 7, 7),
		]);

	[Theory]
	[InlineData(0, 3, 1, "Report!$B$4")]
	[InlineData(1, 0, 0, "'Q1 Orders'!$A$1")]
	[InlineData(2, 9, 25, "'Bob''s'!$Z$10")]
	[InlineData(3, 0, 0, "'2024'!$A$1")]
	[InlineData(4, 0, 0, "'A1'!$A$1")]
	[InlineData(0, 1048575, 16383, "Report!$XFD$1048576")]
	public void RendersACellOfASheet(int ixti, int row, int column, string text)
	{
		foreach (var ptg in new byte[] { 0x3A, 0x5A, 0x7A })
		{
			Assert.Equal(text, Render(BiffBuilder.Ref3d(ixti, row, BiffBuilder.ColumnWord(column), ptg)));
		}
	}

	[Theory]
	[InlineData(false, false, "Report!$B$5")]
	[InlineData(true, false, "Report!B$5")]
	[InlineData(false, true, "Report!$B5")]
	[InlineData(true, true, "Report!B5")]
	public void KeepsWhatIsRelative(bool columnRelative, bool rowRelative, string text) =>
		Assert.Equal(text, Render(BiffBuilder.Ref3d(0, 4, BiffBuilder.ColumnWord(1, columnRelative, rowRelative))));

	[Fact]
	public void RendersABlockOfASheet()
	{
		Assert.Equal("Report!$B$4:$G$15", Render(BiffBuilder.Area3d(0, 3, 14, BiffBuilder.ColumnWord(1), BiffBuilder.ColumnWord(6))));
		Assert.Equal("Report!$A$1:$A$1", Render(BiffBuilder.Area3d(0, 0, 0, 0, 0)));
		Assert.Equal("Report!B4:$G15", Render(BiffBuilder.Area3d(0, 3, 14, BiffBuilder.ColumnWord(1, true, true), BiffBuilder.ColumnWord(6, false, true))));
		Assert.Equal("'Q1 Orders'!$A$1:$B$2", Render(BiffBuilder.Area3d(1, 0, 1, 0, 1, 0x5B)));
		Assert.Equal("Report!$A$1:$A$1", Render(BiffBuilder.Area3d(0, 0, 0, 0, 0, 0x7B)));
	}

	[Fact]
	public void RendersWholeColumnsAndRows()
	{
		// Every row: whole columns, with their $; every column: whole rows; both: whole rows, as Excel writes the grid.
		Assert.Equal("Report!$B:$G", Render(BiffBuilder.Area3d(0, 0, 1048575, BiffBuilder.ColumnWord(1), BiffBuilder.ColumnWord(6))));
		Assert.Equal("Report!B:G", Render(BiffBuilder.Area3d(0, 0, 1048575, BiffBuilder.ColumnWord(1, true, true), BiffBuilder.ColumnWord(6, true, true))));
		Assert.Equal("Report!$4:$15", Render(BiffBuilder.Area3d(0, 3, 14, BiffBuilder.ColumnWord(0), BiffBuilder.ColumnWord(16383))));
		Assert.Equal("Report!4:15", Render(BiffBuilder.Area3d(0, 3, 14, BiffBuilder.ColumnWord(0, true, true), BiffBuilder.ColumnWord(16383, true, true))));
		Assert.Equal("Report!$1:$1048576", Render(BiffBuilder.Area3d(0, 0, 1048575, 0, 16383)));

		// Ends alike in being relative only: otherwise the cells.
		Assert.Equal("Report!$B$1:$G1048576", Render(BiffBuilder.Area3d(0, 0, 1048575, BiffBuilder.ColumnWord(1), BiffBuilder.ColumnWord(6, false, true))));
		Assert.Equal("Report!$A$4:XFD$15", Render(BiffBuilder.Area3d(0, 3, 14, BiffBuilder.ColumnWord(0), BiffBuilder.ColumnWord(16383, true))));

		// Short of the grid's edge: the cells.
		Assert.Equal("Report!$B$1:$G$1048575", Render(BiffBuilder.Area3d(0, 0, 1048574, BiffBuilder.ColumnWord(1), BiffBuilder.ColumnWord(6))));
		Assert.Equal("Report!$B$4:$XFD$4", Render(BiffBuilder.Area3d(0, 3, 3, BiffBuilder.ColumnWord(1), BiffBuilder.ColumnWord(16383))));
	}

	[Fact]
	public void RendersRangesOfSheets()
	{
		Assert.Equal("Tables:Filtered!$A$1", Render(BiffBuilder.Ref3d(8, 0, 0)));

		// Either sheet needing quotes quotes the range whole.
		Assert.Equal("'Report:Q1 Orders'!$A$1:$B$2", Render(BiffBuilder.Area3d(9, 0, 1, 0, 1)));
		var externs = new ExternSheets([new(ExternBookKind.Self)], [new(0, 1, 2)]);
		Assert.Equal("'Q1 Orders:Bob''s'!$A$1", Render(BiffBuilder.Ref3d(0, 0, 0), externs));

		// A range whose last sheet comes before its first, which Xti forbids: no text, since Excel's isn't known.
		var reversed = new ExternSheets([new(ExternBookKind.Self)], [new(0, 2, 0)]);
		Assert.Null(Render(BiffBuilder.Ref3d(0, 0, 0), reversed));
		Assert.Null(Render(BiffBuilder.ErrorReference(0), reversed));
	}

	[Fact]
	public void WrapsARelativeRowAndColumnIntoTheGrid()
	{
		// In a name a relative row is an offset from A1 that wraps at 2^20 rows, and a column at 2^14: one row and one column
		// before A1 is the last of each, as an .xlsx writes the name relative to A1. Excel's encoding of the row (-1, or
		// 0x000FFFFF) isn't known; both read alike.
		Assert.Equal("Report!XFD1048576", Render(BiffBuilder.Ref3d(0, -1, 0xFFFF)));
		Assert.Equal("Report!XFD1048576", Render(BiffBuilder.Ref3d(0, 0xFFFFF, 0xFFFF)));
		Assert.Equal("Report!A1048576", Render(BiffBuilder.Ref3d(0, -1, BiffBuilder.ColumnWord(0, true, true))));
		Assert.Equal("Report!XFD$1", Render(BiffBuilder.Ref3d(0, 0, BiffBuilder.ColumnWord(16383, true))));
		Assert.Equal("Report!$A2", Render(BiffBuilder.Ref3d(0, 0x100001, BiffBuilder.ColumnWord(0, false, true))));

		// An area's ends wrap alone; a relative block over every row is whole columns.
		Assert.Equal("Report!XFD1048575:B2", Render(BiffBuilder.Area3d(0, -2, 1, 0xFFFF, BiffBuilder.ColumnWord(1, true, true))));
		Assert.Equal("Report!$B1048576:$C1", Render(BiffBuilder.Area3d(0, -1, 0, BiffBuilder.ColumnWord(1, false, true), BiffBuilder.ColumnWord(2, false, true))));
		Assert.Equal("Report!B:C", Render(BiffBuilder.Area3d(0, 0, -1, BiffBuilder.ColumnWord(1, true, true), BiffBuilder.ColumnWord(2, true, true))));

		// An absolute row past the grid doesn't wrap: no text.
		Assert.Null(Render(BiffBuilder.Ref3d(0, -1, BiffBuilder.ColumnWord(0, true))));
		Assert.Null(Render(BiffBuilder.Area3d(0, 0, -1, BiffBuilder.ColumnWord(1, true, true), BiffBuilder.ColumnWord(2, true))));
	}

	[Fact]
	public void RendersTheErrorForms()
	{
		Assert.Equal("Report!#REF!", Render(BiffBuilder.ErrorReference(0)));
		Assert.Equal("'Q1 Orders'!#REF!", Render(BiffBuilder.ErrorReference(1, true)));
		Assert.Equal("Tables:Filtered!#REF!", Render(BiffBuilder.ErrorReference(8)));

		// Of a deleted sheet, the error alone, as Excel writes it.
		Assert.Equal("#REF!", Render(BiffBuilder.ErrorReference(7)));
		Assert.Equal("#REF!", Render(BiffBuilder.ErrorReference(7, true)));
		foreach (var ptg in new byte[] { 0x5C, 0x7C })
		{
			Assert.Equal("#REF!", Render([ptg, .. BiffBuilder.ErrorReference(7).Skip(1)]));
		}
	}

	[Fact]
	public void LeavesReferencesItCantRender()
	{
		// Another book's, the add-ins', the book as a whole, a sheet past the workbook's, an extern sheet past the table.
		foreach (var ixti in new[] { 10, 11, 12, 13, 14, 65535 })
		{
			Assert.Null(Render(BiffBuilder.Ref3d(ixti, 0, 0)));
			Assert.Null(Render(BiffBuilder.Area3d(ixti, 0, 0, 0, 0)));
		}

		// A deleted sheet's cell, which decision 23's renderer left without text: #REF! alone, as Excel's .xlsx holds a cell's
		// (session K2's fidelity probe, Errors!D3 and D4; a name's inferred from them), where COM shows #REF!A1 (step 15b).
		Assert.Equal("#REF!", Render(BiffBuilder.Ref3d(7, 0, 0)));
		Assert.Equal("#REF!", Render(BiffBuilder.Area3d(7, 0, 0, 0, 0)));

		foreach (var ixti in new[] { 10, 11, 12, 13, 14 })
		{
			Assert.Null(Render(BiffBuilder.ErrorReference(ixti)));
		}

		// Rows past the grid.
		Assert.Null(Render(BiffBuilder.Ref3d(0, 1048576, 0)));
		Assert.Null(Render(BiffBuilder.Area3d(0, 0, 1048576, 0, 0)));
		Assert.Null(Render(BiffBuilder.Area3d(0, -1, 0, 0, 0)));

		// A book index past the books.
		Assert.Null(Render(BiffBuilder.Ref3d(0, 0, 0), new ExternSheets([], [new(0, 0, 0)])));
		Assert.Null(Render(BiffBuilder.Ref3d(0, 0, 0), new ExternSheets([new(ExternBookKind.Self)], [new(-1, 0, 0)])));
		Assert.Null(Render(BiffBuilder.Ref3d(0, 0, 0), ExternSheets.None));
	}

	[Fact]
	public void RendersConstants()
	{
		Assert.Equal("42", Render(BiffBuilder.Integer(42)));
		Assert.Equal("65535", Render(BiffBuilder.Integer(65535)));
		Assert.Equal("0.5", Render(BiffBuilder.Number(0.5)));
		Assert.Equal("-2.5", Render(BiffBuilder.Number(-2.5)));
		Assert.Equal("\"text\"", Render(BiffBuilder.String("text")));
		Assert.Equal("\"\"", Render(BiffBuilder.String("")));
		Assert.Equal("\"say \"\"hi\"\"\"", Render(BiffBuilder.String("say \"hi\"")));
		var emoji = char.ConvertFromUtf32(0x1F600);
		Assert.Equal("\"" + emoji + "\"", Render(BiffBuilder.String(emoji)));
		Assert.Equal("TRUE", Render([0x1D, 1]));
		Assert.Equal("FALSE", Render([0x1D, 0]));
		var errors = new (byte, string)[] { (0x00, "#NULL!"), (0x07, "#DIV/0!"), (0x0F, "#VALUE!"), (0x17, "#REF!"), (0x1D, "#NAME?"), (0x24, "#NUM!"), (0x2A, "#N/A"), (0x2B, "#GETTING_DATA") };
		foreach (var (code, text) in errors)
		{
			Assert.Equal(text, Render([0x1C, code]));
			Assert.Equal(text, FormulaConstants.Error(code));
		}

		Assert.Null(Render([0x1C, 0x01]));
		Assert.Null(Render([0x1D, 2]));
	}

	[Fact]
	public void LeavesFormulasTheDecompilerRefuses()
	{
		var cases = new byte[][]
		{
			[],
			[0x1E, 1],
			[0x1E, 1, 0, 0],
			[0x1F, 0, 0, 0, 0, 0, 0, 0xE0],
			[0x17, 2, 0, 0x41, 0],
			[0x17],
			[0x1D],
			[.. BiffBuilder.Area3d(0, 0, 0, 0, 0).Take(14)],
			[.. BiffBuilder.ErrorReference(0), 0],
			// A name past the workbook's (it has none), an operator and a parenthesis without operands.
			[0x23, 1, 0, 0, 0],
			[0x12],
			[0x15],
			// A number that is no number.
			[.. BiffBuilder.Number(double.NaN)],
			[.. BiffBuilder.Number(double.PositiveInfinity)],
		};
		foreach (var tokens in cases)
		{
			Assert.Null(Render(tokens));
		}
	}

	[Fact]
	public void RendersTheFormulasDecisionTwentyThreeLeft()
	{
		// Decision 23's renderer left these without text; the decompiler renders them as an .xlsx holds them: a parenthesis, a
		// union of two cells (PtgMemFunc, then the union), and a cell of the sheet the name is on, without a sheet. That last
		// text is inferred: no corpus file holds such a name, and K2's follow-up probes what Excel writes (step 15b's review,
		// risk 5).
		Assert.Equal("(#DIV/0!)", Render([0x1C, 0x07, 0x15]));
		Assert.Equal("(Report!$A$1)", Render([.. BiffBuilder.Ref3d(0, 0, 0), 0x15]));
		Assert.Equal("Report!$B$5,Report!$B$8", Render([0x29, 19, 0, .. BiffBuilder.Ref3d(0, 4, 1), .. BiffBuilder.Ref3d(0, 7, 1), 0x10]));
		Assert.Equal("$B$1", Render([0x24, 0, 0, 0, 0, 1, 0]));
	}

	[Theory]
	[InlineData(1E-20, "1E-20")]
	[InlineData(1.5E-20, "1.5E-20")]
	[InlineData(1.23456789012345E-20, "1.23456789012345E-20")]
	[InlineData(1E-19, "0.0000000000000000001")]
	[InlineData(1.5E-18, "0.0000000000000000015")]
	[InlineData(1.23456789012345E-16, "1.23456789012345E-16")]
	[InlineData(1E-15, "0.000000000000001")]
	[InlineData(0.0000001, "0.0000001")]
	[InlineData(0.30000000000000004, "0.3")]
	[InlineData(123456789012345000.0, "123456789012345000")]
	[InlineData(123456789012345678.0, "123456789012346000")]
	[InlineData(9007199254740990.0, "9007199254740990")]
	[InlineData(1E+20, "100000000000000000000")]
	[InlineData(1.5E+20, "150000000000000000000")]
	[InlineData(1E+21, "1E+21")]
	[InlineData(1.2E+22, "1.2E+22")]
	[InlineData(1E+300, "1E+300")]
	[InlineData(-1.23456789012345E-06, "-1.23456789012345E-06")]
	[InlineData(-0.0, "0")]
	[InlineData(45293.127835648145, "45293.1278356481")]
	public void WritesNumbersAsExcelWritesThemInFormulas(double value, string text)
	{
		// Excel's .xlsx text of a PtgNum, from Phase 10's check of 142 literals (item 7): 15 digits, plain up to 21 characters.
		// Excel cuts a typed literal to 15 digits, so a longer one (123456789012345678) comes only from another producer.
		Assert.Equal(text, Number(value));
		Assert.Equal(text, Render(BiffBuilder.Number(value)));
	}

	[Fact]
	public void WritesFifteenDigitsPlainOrWithAnExponent()
	{
		// Random doubles over the range: the text reads back as the number rounded to 15 digits, has an exponent exactly when
		// the plain form would take more than 21 characters, and has no trailing zero after a point.
		var random = new Random(20261130);
		for (var i = 0; i < 20000; i++)
		{
			var value = (random.NextDouble() + 0.1) * Math.Pow(10, random.Next(-30, 31)) * (random.Next(2) == 0 ? 1 : -1);
			var text = Number(value)!;
			var rounded = double.Parse(value.ToString("E14", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
			Assert.Equal(rounded, double.Parse(text, CultureInfo.InvariantCulture));

			if (text.IndexOf('E') >= 0)
			{
				// d.ddd, then the exponent: its plain form, from the digits and the exponent, would take more than 21.
				Assert.Matches(@"^-?\d(\.\d*[1-9])?E[+-]\d{2,3}$", text);
				var at = text.IndexOf('E');
				var digits = text.Substring(0, at).TrimStart('-').Replace(".", "").Length;
				var exponent = int.Parse(text.Substring(at + 1), CultureInfo.InvariantCulture);
				var plain = exponent >= 0 ? Math.Max(digits, exponent + 1) + (digits > exponent + 1 ? 1 : 0) : 2 + (-exponent - 1) + digits;
				Assert.True(plain > 21, text);
			}
			else
			{
				Assert.True(text.TrimStart('-').Length <= 21, text);
				Assert.DoesNotMatch(@"\.\d*0$", text);
			}
		}
	}

	/// <summary>Renders a name's tokens through the tests' workbook, at a name of the workbook's place.</summary>
	/// <param name="tokens">The tokens.</param>
	/// <param name="externs">The extern sheets, or <see langword="null"/> for the tests'.</param>
	/// <returns>The text, or <see langword="null"/> when the decompiler refuses it.</returns>
	private static string? Render(byte[] tokens, ExternSheets? externs = null) =>
		new FormulaDecompiler(new FormulaContext(FormulaLayout.Biff12, Sheets, [], externs ?? Externs)).Render(tokens, [], FormulaPlace.Name(-1));

	/// <summary>A number as a formula's text, through <see cref="FormulaNumber"/>.</summary>
	/// <param name="value">The number.</param>
	/// <returns>The text, or <see langword="null"/> for a NaN or an infinity.</returns>
	private static string? Number(double value)
	{
		var bytes = new byte[FormulaNumber.MaxLength];

		return FormulaNumber.TryFormat(value, bytes, out var written) ? Encoding.ASCII.GetString(bytes, 0, written) : null;
	}
}
