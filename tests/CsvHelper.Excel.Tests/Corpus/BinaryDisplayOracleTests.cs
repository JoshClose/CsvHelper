using System.Globalization;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// The display set's 88 binary copies (<c>display/*.xlsb</c> and <c>*.xls</c>, Excel's saves of its <c>.xlsx</c>) read by
/// CsvHelper.Excel and by ExcelDataReader 3.9.0 by value (Phase 10's step 17a, recommendation 38 of the plan of steps 14 to
/// 21: in every CI run while they add less than a minute to it): each cell's value, a date or a duration as the serial it
/// stands for, whichever kind each reader takes its number format for, since the set is made of number formats whose kinds
/// <see cref="BinaryOracleTests"/> and Excel's answers already compare. The sheets are compared both ways, as there.
/// ExcelDataReader must agree but in the lines listed here, each a cell with what both read there and why, and fail as
/// listed on the copies it can't read whole, whose rows before the failure are compared. The class stands alone, so that
/// the copies leave CI by deleting this file.
/// </summary>
public class BinaryDisplayOracleTests
{
	/// <summary>
	/// How far apart, in days, a serial and ExcelDataReader's date or duration of it may be: a <see cref="DateTime"/> is
	/// rounded to the millisecond, about 6E-09 days, as <see cref="CorpusFiles.Same"/> allows.
	/// </summary>
	private const double Tolerance = 1e-7;

	/// <summary>The format of a date as <see cref="CorpusFiles.DateText"/> writes it.</summary>
	private const string DateFormat = "yyyy-MM-dd'T'HH:mm:ss.fff";

	/// <summary>The days ExcelDataReader adds to a serial of the 1904 date system to make an OLE Automation date.</summary>
	private const double Days1904 = 1462;

	/// <summary>What ExcelDataReader gives for a serial between -1 and 0: the date of 0.5.</summary>
	private const string OleNegativeDate = "DateNumber:1899-12-30T12:00:00.000";

	/// <summary>Why ExcelDataReader's dates of serials between -1 and 0 stand for other serials.</summary>
	private const string OleNegatives =
		"ExcelDataReader makes a date of a serial between -1 and 0 (-1463 and -1462 in the 1904 date system) by OLE Automation's rule, whose fraction counts forward from 1899-12-30: -0.5 gives 1899-12-30 12:00, the date of 0.5; CsvHelper.Excel's serial, of a number or a date, is -0.5 (-1462.5)";

	/// <summary>Why ExcelDataReader fails on a date's serial within a millisecond of 10000-01-01.</summary>
	private const string PastTheLastDate =
		"ExcelDataReader 3.9.0 throws ArgumentException on a serial in a date format within a millisecond of 2958466 (10000-01-01), 2958465.999999999 (in the 1904 date system 2957003.999999999): it checks the serial against the last date before it rounds it to the millisecond";

	/// <summary>Why ExcelDataReader fails on a duration past <see cref="TimeSpan"/>'s range.</summary>
	private const string PastTimeSpans =
		"ExcelDataReader 3.9.0 throws OverflowException on a serial past TimeSpan's range, about 10.7 million days, in a format it takes for a duration: the set's elapsed time and times of day show 1E+10 and more";

	/// <summary>
	/// The display copies' cells whose serials ExcelDataReader makes the dates of other serials (<see cref="OleNegatives"/>):
	/// by workbook, each in both formats, what CsvHelper.Excel reads there and the rows.
	/// </summary>
	private static readonly (string Workbook, string Ours, int[] Rows)[] Negatives =
	[
		("dates1904", "DateNumber:-1462.5", [7, 20, 33, 46, 59, 111, 150, 163, 176, 189, 215]),
		("sections6", "Number:-0.5", [2, 83, 191]),
		("sections6", "DateNumber:-0.5", [11, 20, 29, 92, 101, 110, 119, 128, 137, 164, 173, 182, 200, 209]),
		("system7", "Number:-0.5", [2, 17]),
		("system7", "DateNumber:-0.5", [7, 12]),
	];

	/// <summary>The cells where ExcelDataReader reads a display copy otherwise: each cell, what both read, and why.</summary>
	private static readonly (string File, string Cell, string Found, string Reason)[] Differences =
	[
		.. Negatives.SelectMany(n => new[] { ".xls", ".xlsb" }.SelectMany(e => n.Rows.Select(r => ($"display/{n.Workbook}{e}", $"{n.Workbook}!C{r}", $"ours {n.Ours}, theirs {OleNegativeDate}", OleNegatives)))),

		// In the rows ExcelDataReader reads of dates.xlsb before it fails (its .xls copy gives none).
		("display/dates.xlsb", "dates!C8", "ours DateNumber:60, theirs DateNumber:1900-02-28T00:00:00.000", OracleTests.SerialSixty),
		("display/dates.xlsb", "dates!C9", "ours DateNumber:60.5, theirs DateNumber:1900-02-28T12:00:00.000", OracleTests.SerialSixty),
	];

	/// <summary>
	/// The display copies ExcelDataReader 3.9.0 fails on: the exception's type and message, the rows it read whole before, whose
	/// cells are compared (an <c>.xls</c>'s reader reads a block of rows ahead, so it fails up to a block early, most often
	/// before giving any), and why.
	/// </summary>
	private static readonly (string File, string Exception, string Message, long Rows, string Reason)[] Failures =
	[
		("display/dates.xls", "System.ArgumentException", "OA Date out of range", 0, PastTheLastDate),
		("display/dates.xlsb", "System.ArgumentException", "OA Date out of range", 19, PastTheLastDate),
		("display/limits1904.xls", "System.ArgumentException", "OA Date out of range", 0, PastTheLastDate),
		("display/limits1904.xlsb", "System.ArgumentException", "OA Date out of range", 3, PastTheLastDate),
		("display/elapsed.xls", "System.OverflowException", "TimeSpan overflowed because the duration is too long.", 0, PastTimeSpans),
		("display/elapsed.xlsb", "System.OverflowException", "TimeSpan overflowed because the duration is too long.", 24, PastTimeSpans),
		("display/elapsed6.xls", "System.OverflowException", "TimeSpan overflowed because the duration is too long.", 0, PastTimeSpans),
		("display/elapsed6.xlsb", "System.OverflowException", "TimeSpan overflowed because the duration is too long.", 0, PastTimeSpans),
		("display/length7e.xls", "System.OverflowException", "TimeSpan overflowed because the duration is too long.", 32, PastTimeSpans),
		("display/length7e.xlsb", "System.OverflowException", "TimeSpan overflowed because the duration is too long.", 46, PastTimeSpans),
		("display/length7f.xls", "System.OverflowException", "TimeSpan overflowed because the duration is too long.", 0, PastTimeSpans),
		("display/length7f.xlsb", "System.OverflowException", "TimeSpan overflowed because the duration is too long.", 0, PastTimeSpans),
		("display/length7g.xls", "System.OverflowException", "TimeSpan overflowed because the duration is too long.", 0, PastTimeSpans),
		("display/length7g.xlsb", "System.OverflowException", "TimeSpan overflowed because the duration is too long.", 0, PastTimeSpans),
		("display/ofday6.xls", "System.OverflowException", "TimeSpan overflowed because the duration is too long.", 0, PastTimeSpans),
		("display/ofday6.xlsb", "System.OverflowException", "TimeSpan overflowed because the duration is too long.", 8, PastTimeSpans),
	];

	/// <summary>The display set's binary copies, by path relative to the corpus folder.</summary>
	private static readonly IReadOnlyList<string> Copies =
	[
		.. CorpusFiles.Files.Where(f => f.StartsWith("display/", StringComparison.Ordinal) && (f.EndsWith(".xlsb", StringComparison.Ordinal) || f.EndsWith(".xls", StringComparison.Ordinal))),
	];

	/// <summary>The display set's binary copies, as theory data.</summary>
	public static TheoryData<string> Files => new(Copies);

	[Fact]
	public void TakesEveryCopy()
	{
		Assert.Equal(88, Copies.Count);
		Assert.Equal(44, Copies.Count(f => f.EndsWith(".xlsb", StringComparison.Ordinal)));
		Assert.Equal(44, Copies.Count(f => f.EndsWith(".xls", StringComparison.Ordinal)));
		Assert.All(Differences.Select(d => d.File).Concat(Failures.Select(f => f.File)), f => Assert.Contains(f, Copies));
	}

	[Fact]
	public void ComparesTheSheetBothWays()
	{
		// ampm.xls's one sheet dropped by CsvHelper.Excel, or by ExcelDataReader: each a difference.
		var file = "display/ampm.xls";
		var ours = CorpusFiles.Read(file, out var date1904);
		var theirs = Oracles.ExcelDataReader(file);
		bool Same(CellValue x, CellValue y) => SameValue(x, y, date1904);

		Assert.Empty(BinaryOracleTests.ValueDifferences(ours, theirs, Same));
		Assert.Equal(["ampm!: ours none, theirs a sheet with values"], BinaryOracleTests.ValueDifferences(BinaryOracleTests.Without(ours, "ampm"), theirs, Same));
		Assert.Equal(["ampm!: ours a worksheet, theirs none"], BinaryOracleTests.ValueDifferences(ours, BinaryOracleTests.Without(theirs, "ampm"), Same));
	}

	[Theory]
	[MemberData(nameof(Files))]
	public void MatchesExcelDataReadersValues(string file)
	{
		var ours = CorpusFiles.Read(file, out var date1904);
		var theirs = BinaryOracleTests.ReadAsListed(file, Failures, out var cut);

		BinaryOracleTests.AssertListed(file, Differences, BinaryOracleTests.ValueDifferences(ours, theirs, (x, y) => SameValue(x, y, date1904), cut));
	}

	/// <summary>
	/// Whether ExcelDataReader's value of a cell is CsvHelper.Excel's: the same text and kind; or the same number, ours a
	/// number, a date or a duration as its serial, and theirs a number, exactly, since both are then the file's double, or a
	/// date or duration as the serial it stands for (<see cref="TheirSerial"/>), within <see cref="Tolerance"/>.
	/// </summary>
	/// <param name="ours">CsvHelper.Excel's value, a date or a duration as its serial.</param>
	/// <param name="theirs">ExcelDataReader's value, as <see cref="Oracles.ExcelDataReader"/> gives it.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	/// <returns>Whether they are the same value.</returns>
	private static bool SameValue(CellValue ours, CellValue theirs, bool date1904)
	{
		if (ours == theirs)
		{
			return true;
		}

		if (ours.Kind is not (SheetCellKind.Number or SheetCellKind.DateNumber or SheetCellKind.Duration)
			|| !double.TryParse(ours.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var own)
			|| TheirSerial(theirs, date1904) is not { } serial)
		{
			return false;
		}

		return theirs.Kind == SheetCellKind.Number ? own == serial : Math.Abs(own - serial) < Tolerance;
	}

	/// <summary>
	/// The serial an ExcelDataReader value stands for: a number's own; a date's OLE Automation date less the days
	/// ExcelDataReader adds (1,462 in the 1904 date system; in the 1900 system, 1 to a serial under 60, for 1900-02-29, so
	/// that 60 and 59 both give 1900-02-28, taken as 59); a duration's days.
	/// </summary>
	/// <param name="theirs">ExcelDataReader's value.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	/// <returns>The serial, or <see langword="null"/> for a text, a boolean or an error.</returns>
	private static double? TheirSerial(CellValue theirs, bool date1904)
	{
		switch (theirs.Kind)
		{
			case SheetCellKind.Number:
				return double.Parse(theirs.Text, NumberStyles.Float, CultureInfo.InvariantCulture);
			case SheetCellKind.DateNumber:
				var date = DateTime.ParseExact(theirs.Text, DateFormat, CultureInfo.InvariantCulture).ToOADate();

				return date1904 ? date - Days1904 : date >= 1 && date < 61 ? date - 1 : date;
			case SheetCellKind.Duration:
				return TimeSpan.ParseExact(theirs.Text, "c", CultureInfo.InvariantCulture).TotalDays;
			default:
				return null;
		}
	}
}
