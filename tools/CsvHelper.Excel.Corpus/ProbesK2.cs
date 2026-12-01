using System;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Phase 10's session K2's files and the lists its copies are made from, apart from the COM that makes Excel's saves
/// (<c>ExcelProbesK2</c>), so that the tests read these lists themselves and check that each committed copy is the tool's
/// output of its base and its list (K2's review, R6).
/// </summary>
internal static class ProbesK2
{
	/// <summary>The catalog, without its extension.</summary>
	public const string Catalog = "excel/catalog";

	/// <summary>The fidelity probe, without its extension.</summary>
	public const string Fidelity = "excel/fidelity";

	/// <summary>The fidelity probe's <c>.xlsb</c> with literals of 17 digits, without its extension.</summary>
	public const string DigitsXlsb = "excel/digits-xlsb";

	/// <summary>The fidelity probe's <c>.xls</c> with literals of 17 digits, without its extension.</summary>
	public const string DigitsXls = "excel/digits-xls";

	/// <summary>Probe A's <c>.xls</c> with the names no file shows, without its extension.</summary>
	public const string CodesMore = "excel/builtin-codes-more";

	/// <summary>Probe A's <c>.xlsb</c> with the names no file shows, without its extension.</summary>
	public const string TextsMore = "excel/builtin-texts-more";

	/// <summary>The guide probes' base: Excel's save of a string, numbers and errors.</summary>
	public const string Guide = "excel/guide.xls";

	/// <summary>The guide's copy with bytes 0x80 to 0x9F in a compressed string, under <c>CodePage</c> 1200.</summary>
	public const string GuideCp1200 = "excel/guide-cp1200.xls";

	/// <summary>The guide's copy with bytes 0x80 to 0x9F in a compressed string, under <c>CodePage</c> 1252.</summary>
	public const string GuideCp1252 = "excel/guide-cp1252.xls";

	/// <summary><c>excel/hidden.xls</c> with bit 15 of rows' <c>miyRw</c> set.</summary>
	public const string GuideRowBit15 = "excel/guide-rowbit15.xls";

	/// <summary><c>excel/hidden.xls</c> with its <c>Rows</c> sheet's <c>Row</c> records after their cells, in order.</summary>
	public const string GuideRowAfter = "excel/guide-rowafter.xls";

	/// <summary>The guide's compressed string, which its code-page copies hold as bytes 0x80 to 0x9F.</summary>
	public const string GuideText = "ABCDEFGHIJKLMNOPQRSTUVWXYZ012345";

	/// <summary>The guide's sheet.</summary>
	public const string GuideSheet = "Guide";

	/// <summary>
	/// The guide's copies of one value Excel never writes each (the user's decision of 2026-12-01, after K0 found Excel
	/// refusing a file of them all): each file, its cell, and the value, a number's bits in B1 or an error byte in C1. The NaN
	/// is the quiet NaN of [IEEE 754]'s first form, 0x7FF8000000000000; the error bytes are none of [MS-XLS]'s table.
	/// </summary>
	public static readonly (string File, string Cell, long Number, byte Error)[] GuideValues =
	[
		("excel/guide-nan.xls", "B1", 0x7FF8000000000000, 0), ("excel/guide-infinity.xls", "B1", 0x7FF0000000000000, 0),
		("excel/guide-minus-infinity.xls", "B1", unchecked((long)0xFFF0000000000000), 0), ("excel/guide-error01.xls", "C1", 0, 0x01),
		("excel/guide-error2c.xls", "C1", 0, 0x2C), ("excel/guide-errorff.xls", "C1", 0, 0xFF),
	];

	/// <summary>
	/// The heights the bit-15 copy gives <c>hidden.xls</c>'s <c>Rows</c>: row 1 0x8000 (bit 15 over a height of 0), row 2
	/// POI's 0x80FF, row 7 bit 15 over its height of 600.
	/// </summary>
	public static readonly (int Row, ushort MiyRw)[] RowHeights = [(0, 0x8000), (1, 0x80FF), (6, 0x8000 | 600)];

	/// <summary>
	/// The literals the fidelity probe types on <c>Digits</c> (A1 down), each with the number of 17 digits its copies hold
	/// instead: 0.1 + 0.2, 1/3, 123456789012345678, the largest double, and the smallest subnormal.
	/// </summary>
	public static readonly (double Literal, double Number)[] Digits =
	[
		(0.123456789, 0.1 + 0.2), (0.223456789, 1.0 / 3), (0.323456789, 123456789012345678), (0.423456789, double.MaxValue), (0.523456789, double.Epsilon),
	];

	/// <summary>
	/// The names probe's <c>.xls</c> names, each <c>C D</c>'s (4) or <c>A B</c>'s (2), each with a range of its own: a
	/// longer flagged name whose first character is a code 0 to 13, lone codes 15 and 69, a spelled-out flagged
	/// <c>Criteria</c> and <c>Auto_Open</c>, lone flagged <c>F</c> and <c>Z</c> in two scopes (each would read
	/// <c>_Builtin0</c>), code 14 followed by more, and <c>Print_Area</c> unflagged. No scope gets two names of one text by
	/// the follow-up's rule (its review's R4); by Excel's reading, <c>C D</c> gets three <c>_Builtin0</c> (session K2).
	/// </summary>
	public static readonly NameCopy[] XlsNames =
	[
		new(string.Concat((char)6, "Rest"), 4, true, 2), new(((char)15).ToString(), 4, true, 3), new("E", 4, true, 4), new("Criteria", 4, true, 5),
		new("Auto_Open", 4, true, 6), new("F", 4, true, 7), new(string.Concat((char)14, "Rest"), 4, true, 8), new("Z", 2, true, 9), new("Print_Area", 2, false, 10),
	];

	/// <summary>
	/// The names probe's <c>.xlsb</c> names, each <c>C D</c>'s (3) or <c>A B</c>'s (1): texts flagged <c>fBuiltin</c> that are
	/// none of the 14, and <c>Print_Area</c> unflagged (K1's R2, its third and fourth cases).
	/// </summary>
	public static readonly NameCopy[] XlsbNames = [new("Flagged_Name", 3, true, 2), new("_Flagged", 3, true, 3), new("Print_Area", 1, false, 4)];
}
