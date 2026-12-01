using System.Collections.Generic;

namespace CsvHelper.Excel;

/// <summary>What a supporting book of a workbook's 3-D references is ([MS-XLSB] 2.1.7.61's externals, [MS-XLS] <c>SupBook</c>).</summary>
internal enum ExternBookKind
{
	/// <summary>The workbook itself: its references name its own sheets (<c>BrtSupSelf</c>).</summary>
	Self,

	/// <summary>The same workbook, as a link to itself (<c>BrtSupSame</c>).</summary>
	Same,

	/// <summary>The add-ins, whose functions formulas call (<c>BrtSupAddin</c>), with their names (<c>BrtPlaceholderName</c>).</summary>
	AddIn,

	/// <summary>Another workbook (<c>BrtSupBookSrc</c>), whose sheets an external link part names, through a relationship.</summary>
	External,
}

/// <summary>
/// A supporting book (a supporting link record): what it is, and what the formula decompiler (Phase 10's step 15) needs of
/// it, which the open keeps: an add-in book's names, which a <c>PtgNameX</c> indexes, and another workbook's relationship
/// to its external link part (BIFF12), or its path, sheets' names and names (BIFF8's <c>SupBook</c> and <c>ExternName</c>s).
/// </summary>
internal sealed class ExternBook
{
	/// <summary>Creates the book.</summary>
	/// <param name="kind">What the book is.</param>
	/// <param name="link">
	/// Another workbook's link: the relationship id of its external link part (BIFF12's <c>BrtSupBookSrc.strRelID</c>), or
	/// its path as stored (BIFF8's <c>SupBook.virtPath</c>, encoded, its control characters included); else <see langword="null"/>.
	/// </param>
	/// <param name="names">An add-in book's names, or another workbook's in BIFF8 (its <c>ExternName</c>s), in order; else none.</param>
	/// <param name="sheets">Another workbook's sheets' names in BIFF8 (<c>SupBook.rgst</c>), which its extern sheets index; else none.</param>
	public ExternBook(ExternBookKind kind, string? link = null, IReadOnlyList<string>? names = null, IReadOnlyList<string>? sheets = null)
	{
		Kind = kind;
		Link = link;
		Names = names ?? [];
		Sheets = sheets ?? [];
	}

	/// <summary>What the book is.</summary>
	public ExternBookKind Kind { get; }

	/// <summary>
	/// Another workbook's link: the relationship id of its external link part (BIFF12), or its path as stored, encoded
	/// (BIFF8's <c>virtPath</c>); else <see langword="null"/>.
	/// </summary>
	public string? Link { get; }

	/// <summary>
	/// An add-in book's names (<c>BrtPlaceholderName</c>, BIFF8's <c>ExternName</c>s), or another workbook's in BIFF8, in order:
	/// a <c>PtgNameX</c>'s name index is into them.
	/// </summary>
	public IReadOnlyList<string> Names { get; }

	/// <summary>Another workbook's sheets' names in BIFF8 (<c>SupBook.rgst</c>), in order; empty for the others and in BIFF12, whose external link part has them.</summary>
	public IReadOnlyList<string> Sheets { get; }
}

/// <summary>
/// An extern sheet (an <c>XTI</c>): a supporting book and a range of its sheets, which a 3-D reference's <c>ixti</c>
/// indexes. A first or last sheet below 0 is a reference to a sheet that was deleted (-1) or to the book as a whole (-2).
/// </summary>
internal readonly struct ExternSheet
{
	/// <summary>Creates the extern sheet.</summary>
	/// <param name="book">The supporting book's index in <see cref="ExternSheets.Books"/>.</param>
	/// <param name="first">The first sheet's index in the book's sheets.</param>
	/// <param name="last">The last sheet's index in the book's sheets.</param>
	public ExternSheet(int book, int first, int last)
	{
		Book = book;
		First = first;
		Last = last;
	}

	/// <summary>The supporting book's index in <see cref="ExternSheets.Books"/>.</summary>
	public int Book { get; }

	/// <summary>The first sheet's index in the book's sheets: 0-based, or -1 for a deleted sheet, -2 for the book as a whole.</summary>
	public int First { get; }

	/// <summary>The last sheet's index in the book's sheets, as <see cref="First"/> is.</summary>
	public int Last { get; }
}

/// <summary>
/// A workbook's supporting books and extern sheets, which its 3-D references and external names go through: read at the
/// open from the workbook part's externals, and kept whole for the formula decompiler (Phase 10's step 15), which renders
/// every reference through them; decision 23's renderer of names (<see cref="NameFormula"/>) renders only the workbook's
/// own sheets.
/// </summary>
internal sealed class ExternSheets
{
	/// <summary>Creates the table.</summary>
	/// <param name="books">The supporting books, in the order the workbook lists them: an extern sheet's book indexes them.</param>
	/// <param name="sheets">The extern sheets, in order: a 3-D reference's <c>ixti</c> indexes them.</param>
	public ExternSheets(IReadOnlyList<ExternBook> books, IReadOnlyList<ExternSheet> sheets)
	{
		Books = books;
		Sheets = sheets;
	}

	/// <summary>A workbook without externals: no 3-D reference has a sheet.</summary>
	public static ExternSheets None { get; } = new([], []);

	/// <summary>The supporting books, in the order the workbook lists them.</summary>
	public IReadOnlyList<ExternBook> Books { get; }

	/// <summary>The extern sheets, in order.</summary>
	public IReadOnlyList<ExternSheet> Sheets { get; }
}
