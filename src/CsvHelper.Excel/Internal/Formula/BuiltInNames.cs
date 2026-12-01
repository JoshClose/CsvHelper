namespace CsvHelper.Excel;

/// <summary>
/// Excel's built-in names (<c>Print_Area</c>, <c>_FilterDatabase</c> and the other twelve) as an <c>.xlsx</c> names them:
/// one rule for the binary formats' readers (Phase 10's <c>_xlnm.</c> follow-up) and, from step 15, for a formula's
/// <c>PtgName</c>. An <c>.xls</c> stores a built-in in a <c>Lbl</c> flagged <c>fBuiltin</c> as a one-character code
/// (<see cref="FromBiff8"/>); an <c>.xlsb</c> in a <c>BrtName</c> flagged <c>fBuiltin</c> as its text
/// (<see cref="FromBiff12"/>). A name without the flag is no built-in, whatever its text, and keeps its name.
/// </summary>
/// <remarks>
/// <para>
/// <b>What Excel names</b> (session K1's probe A: Excel 365's saves of one workbook as <c>.xlsx</c>, <c>.xlsb</c> and
/// <c>.xls</c>, and its <c>.xlsx</c> saves of two patched copies, an <c>.xls</c> with a <c>Lbl</c> of each code 0 to 14 and
/// two flagged longer names, and an <c>.xlsb</c> with each of the 14 texts flagged):
/// <list type="bullet">
/// <item>each of the 14 built-ins gets <c>_xlnm.</c>, <c>_xlnm.Auto_Open</c> as much as <c>_xlnm.Print_Area</c>, whether
/// stored as a code or as text;</item>
/// <item>an <c>.xls</c>'s codes 0 to 13 are [MS-XLS] 2.5.124's: 0 <c>Consolidate_Area</c>, 1 <c>Auto_Open</c>, 2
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
/// <b>R2's four cases,</b> which no probe shows (session K1's record, from its review's R2), stay as the readers had them
/// before this rule:
/// <list type="bullet">
/// <item>"a flagged <c>.xls</c> name longer than one character whose first character is a code 0 to 13": kept as
/// stored;</item>
/// <item>"codes 15 to 69 (14, 70 and 80 all read <c>_Builtin0</c>, so the <c>0</c> isn't the code, but none between was
/// tried)": a one-character name of such a code kept as stored;</item>
/// <item>"an <c>.xlsb</c> <c>BrtName</c> flagged <c>fBuiltin</c> whose text isn't one of the 14": <c>_xlnm.</c> and its
/// text, as the 14 get;</item>
/// <item>"a name with a built-in's text but no <c>fBuiltin</c>, as another producer may write in either binary format": no
/// built-in, its name kept.</item>
/// </list>
/// </para>
/// <para>
/// <b>The rule's own readings,</b> which no probe shows either, chosen by the user (2026-12-01) and for session K2 to check,
/// each read as the tried codes past 13 are, <c>_Builtin0</c> and the rest of the name: a longer name whose first
/// character is 15 to 69 (a flagged <c>Criteria</c> spelled out reads <c>_Builtin0riteria</c>); a one-character code of 70
/// and up (a lone <c>F</c> reads <c>_Builtin0</c>); and a code 14 followed by more, as a longer name whose first character
/// is past 69 but the tried 70 and 80. A first character that is a surrogate pair is taken whole, so that no half of it is
/// left in the name, which an <c>.xlsx</c> couldn't hold either.
/// </para>
/// </remarks>
internal static class BuiltInNames
{
	/// <summary>The prefix an <c>.xlsx</c> stores before a built-in name, and a formula writes: <c>_xlnm.Print_Area</c>.</summary>
	public const string Prefix = "_xlnm.";

	/// <summary>What Excel names an <c>.xls</c>'s code past 13, followed by the rest of the name: <c>_Builtin0</c>.</summary>
	public const string Unknown = "_Builtin0";

	/// <summary>The first of R2's codes 15 to 69, which a one-character name keeps as stored: 15.</summary>
	private const int FirstUntried = 15;

	/// <summary>The first code past R2's 15 to 69: 70, <c>F</c>, as a longer name's first character in probe A.</summary>
	private const int FirstTried = 70;

	/// <summary>The built-in names of an <c>.xls</c>'s codes 0 to 13, by code ([MS-XLS] 2.5.124).</summary>
	private static readonly string[] Codes =
	[
		"Consolidate_Area", "Auto_Open", "Auto_Close", "Extract", "Database", "Criteria", "Print_Area", "Print_Titles", "Recorder", "Data_Form", "Auto_Activate",
		"Auto_Deactivate", "Sheet_Title", "_FilterDatabase",
	];

	/// <summary>The name an <c>.xlsx</c> gives an <c>.xls</c>'s built-in name: a <c>Lbl</c>'s name flagged <c>fBuiltin</c>.</summary>
	/// <param name="stored">The name as the <c>Lbl</c> stores it, at least one character: a code, or a longer name.</param>
	/// <returns>
	/// <c>_xlnm.</c> and the code's name for a code 0 to 13 alone; the name as stored for R2's two cases, a longer name whose
	/// first character is a code 0 to 13 and a code 15 to 69 alone; and otherwise <c>_Builtin0</c> and the name past its
	/// first character, a surrogate pair taken whole.
	/// </returns>
	public static string FromBiff8(string stored)
	{
		var code = stored[0];
		if (code < Codes.Length)
		{
			return stored.Length == 1 ? Prefix + Codes[code] : stored;
		}

		if (stored.Length == 1 && code >= FirstUntried && code < FirstTried)
		{
			return stored;
		}

		var first = stored.Length > 1 && char.IsSurrogatePair(code, stored[1]) ? 2 : 1;

		return Unknown + stored.Substring(first);
	}

	/// <summary>The name an <c>.xlsx</c> gives an <c>.xlsb</c>'s built-in name: a <c>BrtName</c>'s name flagged <c>fBuiltin</c>.</summary>
	/// <param name="stored">The name as the <c>BrtName</c> stores it: its text, such as <c>Print_Area</c>.</param>
	/// <returns><c>_xlnm.</c> and the text, whether or not the text is one of the 14.</returns>
	public static string FromBiff12(string stored) => Prefix + stored;
}
