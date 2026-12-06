using static CsvHelper.Excel.Tests.Sheet.Assembler.Spec;

namespace CsvHelper.Excel.Tests.Sheet.Assembler;

/// <summary>
/// Formulas as text placed alike in every format (Phase 10's step 15b, recommendation 35): sheets with formulas of the
/// suite's kind (<see cref="SpecFormula"/>: cells' own formulas, and shared groups down and across) read by
/// <see cref="SheetScanner"/> as <c>.xlsx</c> and by <see cref="XlsbSheetScanner"/> and <see cref="XlsSheetScanner"/>
/// through <see cref="RowAssembler"/>, in every <see cref="AssemblyMode"/>, which <see cref="Assembled"/> holds to one
/// outcome: an area below a group's anchor or beside it, the anchor's row hidden, a merged range's top-left cell an anchor,
/// and a fill that ends before an anchor's row (<see cref="RowFate.Full"/>), which reads the anchor and its group again.
/// The two copies of the placement rules (<see cref="SheetScanner"/>'s and <see cref="RowAssembler"/>'s) stay, step 16 not
/// kept, so the suite holds them together here too. The fake format, which reads no formula, holds only the saved values.
/// </summary>
public class AssemblerFormulaTests
{
	/// <summary>
	/// A sheet of formulas: <c>B1</c> and <c>B2</c> their own, <c>C1:C3</c> a group down from <c>C1</c>, <c>D1</c> with
	/// absolute and mixed references, and <c>A5:D5</c> a group across from <c>A5</c>.
	/// </summary>
	private static readonly SheetSpec Sheet = Rows(
		Row(1, N("A1", "1"), F("B1", "A1+1", "2"), Anchor("C1", "A1+B1+10", 0, "C1:C3", "13"), F("D1", "$A$1+A$1+$A1", "3")),
		Row(2, N("A2", "2"), F("B2", "A2+1", "3"), Member("C2", 0, "C1", "15")),
		Row(3, N("A3", "3"), Member("C3", 0, "C1", "17")),
		Row(5, Anchor("A5", "A1+5", 1, "A5:D5", "6"), Member("B5", 1, "A5", "7"), Member("C5", 1, "A5", "8"), Member("D5", 1, "A5", "9")));

	[Fact]
	public async Task ReadsFormulasAsTextOrTheirValues()
	{
		Assert.Equal(
			[
				"1: number:1 | =A1+1 | =A1+B1+10 | =$A$1+A$1+$A1",
				"2: number:2 | =A2+1 | =A2+B2+10 | ()",
				"3: number:3 | () | =A3+B3+10 | ()",
				"5: =A1+5 | =B1+5 | =C1+5 | =D1+5",
			],
			await Assembled.ReadAsync(Sheet, CellReading.FormulaText));
		Assert.Equal(
			["1: number:1 | number:2 | number:13 | number:3", "2: number:2 | number:3 | number:15 | ()", "3: number:3 | () | number:17 | ()", "5: number:6 | number:7 | number:8 | number:9"],
			await Assembled.ReadAsync(Sheet));
	}

	[Fact]
	public async Task ReadsAGroupWhoseAnchorIsAboveOrBesideTheArea()
	{
		// The anchors C1 and A5 outside the areas: their groups are read in every row whatever its fate.
		Assert.Equal(["2: =A2+B2+10", "3: =A3+B3+10", "5: =C1+5"], await Assembled.ReadAsync(Sheet, CellReading.Area("C2:C9", ExcelFormulas.FormulaText)));
		Assert.Equal(["5: =B1+5 | =C1+5 | =D1+5"], await Assembled.ReadAsync(Sheet, CellReading.Area("B5:D9", ExcelFormulas.FormulaText)));
	}

	[Fact]
	public async Task ReadsAGroupWhoseAnchorsRowIsHidden()
	{
		var spec = Rows(Sheet.Rows[0].Hide(), Sheet.Rows[1], Sheet.Rows[2], Sheet.Rows[3]);

		Assert.Equal(
			["2: number:2 | =A2+1 | =A2+B2+10", "3: number:3 | () | =A3+B3+10", "5: =A1+5 | =B1+5 | =C1+5 | =D1+5"],
			await Assembled.ReadAsync(spec, CellReading.Hidden(true, false, formulas: ExcelFormulas.FormulaText)));
	}

	[Fact]
	public async Task FillsAMergedRangeWhoseTopLeftCellIsAnAnchor()
	{
		// The anchor A1, the top-left cell of A1:B1, is read into the range's store, its group's record after it.
		var spec = Rows(
			Row(1, Anchor("A1", "C1+1", 0, "A1:A3", "10"), N("C1", "9")),
			Row(2, Member("A2", 0, "A1", "11"), N("C2", "8")),
			Row(3, Member("A3", 0, "A1", "12"))).WithMerged("A1:B1");

		Assert.Equal(["1: =C1+1 | =C1+1 | number:9", "2: =C2+1 | () | number:8", "3: =C3+1 | () | ()"], await Assembled.ReadAsync(spec, CellReading.Merged(formulas: ExcelFormulas.FormulaText)));
		Assert.Equal(["1: number:10 | number:10 | number:9", "2: number:11 | () | number:8", "3: number:12 | () | ()"], await Assembled.ReadAsync(spec, CellReading.Merged()));
	}

	[Fact]
	public async Task ReadsAnAnchorAgainAfterAFillEndsBeforeItsRow()
	{
		// With empty rows kept, rows 2 and 3 are missing before the anchor's row 4: a fill of one record ends before it, and the
		// next reads row 4 again, its anchor and group with it (RowFate.Full), which counts the group once.
		var spec = Rows(Row(1, N("A1", "1")), Row(4, Anchor("A4", "A1+1", 0, "A4:A5", "2")), Row(5, Member("A5", 0, "A4", "3")));

		Assert.Equal(["1: number:1", "2: ()", "3: ()", "4: =A1+1", "5: =A2+1"], await Assembled.ReadAsync(spec, CellReading.FormulaText, skipEmptyRows: false));
	}
}
