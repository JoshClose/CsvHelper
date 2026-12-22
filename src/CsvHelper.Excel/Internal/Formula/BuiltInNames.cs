using System;

namespace CsvHelper.Excel;

/// <summary>
/// Excel's built-in names (<c>Print_Area</c>, <c>_FilterDatabase</c> and the other twelve) as an <c>.xlsx</c> names them:
/// one rule for the binary formats' readers (Phase 10's <c>_xlnm.</c> follow-up) and, from step 15, for a formula's
/// <c>PtgName</c>. An <c>.xls</c> stores a built-in in a <c>Lbl</c> flagged <c>fBuiltin</c> as a one-character code
/// (<see cref="FromBiff8"/>); an <c>.xlsb</c> in a <c>BrtName</c> as its text (<see cref="FromBiff12"/>). An <c>.xlsb</c>'s
/// name with one of the 14 texts, flagged or not, and an unflagged <c>.xls</c> name with one, are the built-in, as Excel
/// reads them (session K2); a flagged <c>.xls</c> name spelled out is read by its first character's code
/// (<c>_Builtin0rint_Area</c>).
/// </summary>
/// <remarks>
/// <para>
/// <b>What Excel names</b> (session K1's probe A: Excel 365's saves of one workbook as <c>.xlsx</c>, <c>.xlsb</c> and
/// <c>.xls</c>, and its <c>.xlsx</c> saves of two patched copies, an <c>.xls</c> with a <c>Lbl</c> of each code 0 to 14 and
/// two flagged longer names, and an <c>.xlsb</c> with each of the 14 texts flagged):
/// <list type="bullet">
/// <item>each of the 14 built-ins gets <c>_xlnm.</c>, <c>_xlnm.Auto_Open</c> as much as <c>_xlnm.Print_Area</c>, whether
/// stored as a code or as text;</item>
/// <item>an <c>.xls</c>'s codes 0 to 13 are those of [MS-XLS] 2.4.150, <c>Lbl</c>'s <c>Name</c>: 0 <c>Consolidate_Area</c>, 1 <c>Auto_Open</c>, 2
/// <c>Auto_Close</c>, 3 <c>Extract</c>, 4 <c>Database</c>, 5 <c>Criteria</c>, 6 <c>Print_Area</c>, 7 <c>Print_Titles</c>, 8
/// <c>Recorder</c>, 9 <c>Data_Form</c>, 10 <c>Auto_Activate</c>, 11 <c>Auto_Deactivate</c>, 12 <c>Sheet_Title</c> and 13
/// <c>_FilterDatabase</c>;</item>
/// <item>Excel takes a flagged <c>.xls</c> name's first character for its code and names a code past 13 <c>_Builtin0</c>,
/// followed by the rest of the name: code 14 alone is <c>_Builtin0</c>, a flagged <c>Flagged_Name</c> (its code 70)
/// <c>_Builtin0lagged_Name</c>, and a flagged <c>Print_Area</c> spelled out (80) <c>_Builtin0rint_Area</c>, with no
/// <c>_xlnm.</c>.</item>
/// </list>
/// </para>
/// <para>
/// <b>K1's four R2 cases, as Excel reads them</b> (session K2's names probe: Excel 365's <c>.xlsx</c> saves of
/// <c>builtin-codes-more.xls</c> and <c>builtin-texts-more.xlsb</c>; aligned after step 15b, the user's decision of
/// 2026-12-01):
/// <list type="bullet">
/// <item>a flagged <c>.xls</c> name longer than one character whose first character is a code 0 to 13 is that code's text
/// and the rest, without <c>_xlnm.</c>: code 6 and <c>Rest</c> read <c>Print_AreaRest</c> (code 6 shown, the other 13
/// inferred);</item>
/// <item>every lone code past 13 is <c>_Builtin0</c>: 14 shown by K1's probe A, and 15, 69, 70 and 90 by K2's (the
/// others inferred; 80 was shown only followed by more, <c>_Builtin0rint_Area</c>);</item>
/// <item>an <c>.xlsb</c> name flagged <c>fBuiltin</c> whose text isn't one of the 14 is plain, without <c>_xlnm.</c>:
/// <c>Flagged_Name</c> and <c>_Flagged</c> shown;</item>
/// <item>a name with a built-in's text and no flag is the built-in, <c>_xlnm.</c>, in both formats: <c>Print_Area</c>
/// shown, the other 13 texts inferred. Only the text exactly as the table spells it counts [inferred: another case
/// untried].</item>
/// </list>
/// Excel's <c>.xlsx</c> holds every <c>_Builtin0</c> of one scope, three in the probe's <c>C D</c> (codes 15, 69 and 70),
/// which its answers list too; the names' lists keep them all (<c>WorkbookPart.FirstOfEach</c>).
/// </para>
/// <para>
/// <b>The rule's own readings,</b> which K1's probe didn't show, chosen by the user (2026-12-01) and confirmed by session
/// K2, each read as the tried codes past 13 are, <c>_Builtin0</c> and the rest of the name: a longer name whose first
/// character is 15 to 69 (a flagged <c>Criteria</c> spelled out reads <c>_Builtin0riteria</c>); a one-character code of 70
/// and up (a lone <c>F</c> reads <c>_Builtin0</c>); and a code 14 followed by more (<c>_Builtin0Rest</c>). A first
/// character that is a surrogate pair is taken whole, so that no half of it is left in the name, which an <c>.xlsx</c>
/// couldn't hold either.
/// </para>
/// </remarks>
internal static class BuiltInNames
{
	/// <summary>The prefix an <c>.xlsx</c> stores before a built-in name, and a formula writes: <c>_xlnm.Print_Area</c>.</summary>
	public const string Prefix = "_xlnm.";

	/// <summary>What Excel names an <c>.xls</c>'s code past 13, followed by the rest of the name: <c>_Builtin0</c>.</summary>
	public const string Unknown = "_Builtin0";

	/// <summary>The built-in names of an <c>.xls</c>'s codes 0 to 13, by code ([MS-XLS] 2.4.150, <c>Lbl</c>'s <c>Name</c>).</summary>
	private static readonly string[] Codes =
	[
		"Consolidate_Area", "Auto_Open", "Auto_Close", "Extract", "Database", "Criteria", "Print_Area", "Print_Titles", "Recorder", "Data_Form", "Auto_Activate",
		"Auto_Deactivate", "Sheet_Title", "_FilterDatabase",
	];

	/// <summary>The name an <c>.xlsx</c> gives an <c>.xls</c>'s name: a <c>Lbl</c>'s, flagged <c>fBuiltin</c> or not.</summary>
	/// <param name="stored">The name as the <c>Lbl</c> stores it, at least one character: a code, or a longer name.</param>
	/// <param name="flagged">Whether the <c>Lbl</c> is flagged <c>fBuiltin</c>.</param>
	/// <returns>
	/// Flagged: <c>_xlnm.</c> and the code's text for a code 0 to 13 alone; the code's text and the rest for a longer name
	/// whose first character is a code 0 to 13; and otherwise <c>_Builtin0</c> and the name past its first character, a
	/// surrogate pair taken whole. Not flagged: <c>_xlnm.</c> and the name when it is one of the 14 texts, else the name.
	/// </returns>
	public static string FromBiff8(string stored, bool flagged)
	{
		if (!flagged)
		{
			return IsBuiltIn(stored) ? Prefix + stored : stored;
		}

		var code = stored[0];
		if (code < Codes.Length)
		{
			return stored.Length == 1 ? Prefix + Codes[code] : Codes[code] + stored.Substring(1);
		}

		var first = stored.Length > 1 && char.IsSurrogatePair(code, stored[1]) ? 2 : 1;

		return Unknown + stored.Substring(first);
	}

	/// <summary>The name an <c>.xlsx</c> gives an <c>.xlsb</c>'s name: a <c>BrtName</c>'s, flagged <c>fBuiltin</c> or not.</summary>
	/// <param name="stored">The name as the <c>BrtName</c> stores it: its text, such as <c>Print_Area</c>.</param>
	/// <returns><c>_xlnm.</c> and the text when it is one of the 14, flagged or not; else the text, flagged or not.</returns>
	public static string FromBiff12(string stored) => IsBuiltIn(stored) ? Prefix + stored : stored;

	/// <summary>Whether a name is one of the 14 built-ins' texts, exactly as the table spells it.</summary>
	/// <param name="name">The name.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsBuiltIn(string name) => Array.IndexOf(Codes, name) >= 0;
}
