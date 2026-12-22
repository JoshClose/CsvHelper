using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace CsvHelper.Excel;

/// <summary>
/// How a written sheet looks: a title above the header, a bold and frozen header, a filter or an Excel table, columns as
/// wide as their text, and each column's width, number format, wrap and visibility; and what users can type into it:
/// validations from the members' types, dropdowns and prompts, and protection. Immutable: use <c>with</c> to change a copy.
/// </summary>
/// <remarks>
/// <para>
/// A sheet's options are those given when it is added; else, for a sheet of records of a type with an
/// <see cref="ExcelSheetAttribute"/>, the attribute's; else <see cref="ExcelWriterOptions.Sheets"/>. Each is taken whole,
/// not merged with the others. Options that Excel wouldn't open throw <see cref="ArgumentException"/> when the sheet is
/// added.
/// </para>
/// <para>
/// The header is the sheet's first record, with <see cref="CsvWriterOptions.HasHeader"/>. Without it there is none:
/// <see cref="BoldHeader"/> and <see cref="FreezeHeader"/> do nothing, and <see cref="AutoFilter"/>,
/// <see cref="Table"/>, <see cref="Validate"/> and <see cref="Protect"/> throw. A column's
/// <see cref="ExcelColumnOptions.List"/> and <see cref="ExcelColumnOptions.Prompt"/> then cover it from the first record's row.
/// </para>
/// </remarks>
public sealed record ExcelSheetOptions
{
	/// <summary>The longest title: Excel's longest text.</summary>
	internal const int MaxTitleLength = 32767;

	/// <summary>The most records auto-fit measures: a sheet's rows but the header's.</summary>
	internal const int MaxAutoFit = 1048575;

	/// <summary>The most columns that can be frozen: every column but Excel's last.</summary>
	internal const int MaxFreezeColumns = 16383;

	/// <summary>The longest password: Excel's Protect refuses a longer one, and can't unprotect a sheet hashed from one.</summary>
	internal const int MaxPasswordLength = 255;

	/// <summary>
	/// The default options: a bold, frozen header, and columns auto-fitted over the header and the first 100 records, at
	/// most 60 characters wide; no title, filter or table.
	/// </summary>
	public static ExcelSheetOptions Default { get; } = new();

	/// <summary>
	/// A title, in row 1 above the header, in bold 14-point text, merged across the header's columns (or the first record's,
	/// without a header). The header and the records follow from row 2; the sheet's <see cref="CsvWriter"/> doesn't see the
	/// title's row, so its first record is still the header. 1 to 32,767 characters, or <see langword="null"/>, the
	/// default, for none. With <see cref="ExcelRowLimit.NewSheet"/>, each new sheet repeats it.
	/// </summary>
	public string? Title { get; init; }

	/// <summary>
	/// Whether the header's cells are bold. On by default. Not in a table with a style, whose style sets its header.
	/// </summary>
	public bool BoldHeader { get; init; } = true;

	/// <summary>
	/// Whether the rows through the header (the title's too) stay in view as the sheet scrolls. On by default.
	/// </summary>
	public bool FreezeHeader { get; init; } = true;

	/// <summary>
	/// How many columns from <c>A</c> stay in view as the sheet scrolls sideways: 0, the default, for none, to 16,383.
	/// </summary>
	public int FreezeColumns { get; init; }

	/// <summary>
	/// Whether the header has filter buttons, over the header's columns from it down to the last row written, as Excel's
	/// filter is, with Excel's hidden <c>_FilterDatabase</c> name for it. Off by default. With a <see cref="Table"/>, the
	/// table's buttons are the filter, since Excel opens no sheet with both. With <see cref="ExcelRowLimit.NewSheet"/>, each
	/// new sheet has its own.
	/// </summary>
	public bool AutoFilter { get; init; }

	/// <summary>
	/// The header and the rows below it as an Excel table, with a name, a style, banded rows and filter buttons; or
	/// <see langword="null"/>, the default, for none. The table spans the header's columns, down to the last row written,
	/// and one row below the header at least. Its header's cells are text, named as Excel names a table's columns: an
	/// empty field is <c>Column</c> and a number, and a name a column to its left has gets a number (<c>Name2</c>), so
	/// that the table's columns' names are unique ignoring case; a field of more than 255 characters throws. No range may be
	/// merged in its columns at or below its header. With <see cref="ExcelRowLimit.NewSheet"/>, each new sheet has its own
	/// table, with a number after the first's name.
	/// </summary>
	public ExcelTableOptions? Table { get; init; }

	/// <summary>
	/// How many records after the header auto-fit measures: the header and these records are held until their widths are
	/// known, and each column is as wide as its widest cell's text among them, as Excel shows it in Calibri 11: the header
	/// in bold, with its filter button when it has one; text on one line, or by its widest line when its column wraps;
	/// numbers in General or in their column's format, dates and times in their formats. A formula's column is at least
	/// Excel's default, since its value isn't known; the title counts nothing. A column can come out narrower than Excel's
	/// default, as with Excel's own AutoFit, and a later record's wider cell isn't measured. 100 by default; 0 for none,
	/// when only the first data record's dates, times and cells in a column's format, and the columns' own widths, set
	/// widths. The sheets that <see cref="ExcelRowLimit.NewSheet"/> starts take the first sheet's widths.
	/// </summary>
	public int AutoFit { get; init; } = 100;

	/// <summary>
	/// The widest auto-fit makes a column for its text, in characters: 1 to 255; 60 by default. Longer text is cut at the
	/// column's edge, or spills into the next cell. Numbers, booleans, dates and times get the width they need, up to the
	/// widest the file format takes (about 254.29), since Excel shows one too narrow as <c>########</c>.
	/// </summary>
	public double MaxAutoFitWidth { get; init; } = 60;

	/// <summary>
	/// The columns' options, by their header names, matched ordinally; or <see langword="null"/>, the default, for none. A
	/// column's options here beat its member's <see cref="ExcelColumnAttribute"/>, whole. Every column of a name gets its
	/// options. A name the header doesn't have throws when the header record ends, which discards it, as any record that
	/// fails. Without <see cref="CsvWriterOptions.HasHeader"/>, the names are those that the record type's record writer
	/// writes in its header.
	/// </summary>
	public IReadOnlyDictionary<string, ExcelColumnOptions>? Columns { get; init; }

	/// <summary>
	/// Whether each column below the header gets a validation from its member's type, which Excel applies to what users
	/// type there: a dropdown of <c>TRUE</c> and <c>FALSE</c> for a <see cref="bool"/>, and of an enum's members as the
	/// record writer writes them; whole numbers in an integer type's range, of at most 15 digits for <see cref="long"/> and
	/// <see cref="ulong"/>, the digits Excel keeps; numbers in a floating-point or <see cref="decimal"/> type's range; and
	/// dates and times in Excel's. Each typed column's default style is also its type's format, which the cells users add
	/// take: Text for text, so that <c>00123</c> stays as typed, and a date's format for dates. Off by default.
	/// </summary>
	/// <remarks>
	/// Types are known for the sheets of <see cref="ExcelWorkbookWriter.AddSheet{T}(string, ExcelSheetOptions)"/>,
	/// <see cref="ExcelWorkbookWriter.WriteSheet{T}(string, IEnumerable{T}, ExcelSheetOptions)"/> and
	/// <see cref="ExcelConvert.ToExcel{T}(string, string, CsvToExcelOptions)"/>; a sheet without them gets only its columns'
	/// <see cref="ExcelColumnOptions.List"/> and <see cref="ExcelColumnOptions.Prompt"/>, which apply whether it validates or
	/// not. Excel doesn't check values pasted in, so a sheet read back is read by each member's type, whatever it holds.
	/// </remarks>
	public bool Validate { get; init; }

	/// <summary>
	/// Whether the sheet is protected, so that users change only the cells of the header's columns below the header: the
	/// title and the header are locked, and so is every column past the header's. Users can still resize columns and rows,
	/// and sort and filter with an <see cref="AutoFilter"/>. Off by default. A protected sheet can't have a
	/// <see cref="Table"/>, since Excel doesn't add rows to a table on a protected sheet. Protection keeps out slips, not
	/// people: tools remove it.
	/// </summary>
	public bool Protect { get; init; }

	/// <summary>
	/// The password that unprotecting the sheet asks for, 1 to 255 characters, the most Excel takes; stored as Excel stores
	/// it, as a SHA-512 hash with a random salt. Only with <see cref="Protect"/>. <see langword="null"/>, the default, for
	/// none, when Excel unprotects the sheet without asking. The options' <c>ToString()</c> doesn't show it.
	/// </summary>
	public string? Password { get; init; }

	/// <summary>What is wrong with the options, if anything: each setting on its own, and the columns' options.</summary>
	/// <param name="columns">The columns' options to check, which are <see cref="Columns"/> or a copy of them; or <see langword="null"/>.</param>
	/// <returns>What is wrong, or <see langword="null"/>.</returns>
	internal string? Problem(IReadOnlyDictionary<string, ExcelColumnOptions>? columns)
	{
		if (Title is { } title && title.Length is 0 or > MaxTitleLength)
		{
			return $"The title has {title.Length.ToString(CultureInfo.InvariantCulture)} characters, and a title has 1 to {MaxTitleLength.ToString("N0", CultureInfo.InvariantCulture)}: use null for none.";
		}

		if (FreezeColumns is < 0 or > MaxFreezeColumns)
		{
			return $"FreezeColumns is {FreezeColumns.ToString(CultureInfo.InvariantCulture)}, and is 0 to {MaxFreezeColumns.ToString("N0", CultureInfo.InvariantCulture)}.";
		}

		if (AutoFit is < 0 or > MaxAutoFit)
		{
			return $"AutoFit is {AutoFit.ToString(CultureInfo.InvariantCulture)}, and is 0 (none) to {MaxAutoFit.ToString("N0", CultureInfo.InvariantCulture)} records.";
		}

		if (!(MaxAutoFitWidth is >= 1 and <= ExcelColumnOptions.MaxWidth))
		{
			return $"MaxAutoFitWidth is {MaxAutoFitWidth.ToString(CultureInfo.InvariantCulture)}, and is 1 to 255 characters.";
		}

		if (Table?.Problem() is { } table)
		{
			return "The table " + table;
		}

		if (Password is { } password)
		{
			if (!Protect)
			{
				return "A password protects a sheet, and Protect is off: set Protect = true.";
			}

			if (password.Length is 0 or > MaxPasswordLength)
			{
				return $"The password has {password.Length.ToString(CultureInfo.InvariantCulture)} characters, and Excel takes 1 to {MaxPasswordLength.ToString(CultureInfo.InvariantCulture)}: use null for none.";
			}
		}

		if (Protect && Table is not null)
		{
			return "A protected sheet can't have a table, since Excel doesn't add rows to a table on a protected sheet: set Protect or Table, not both.";
		}

		if (columns is not null)
		{
			foreach (var column in columns)
			{
				if (column.Key is null)
				{
					return "Columns has a null name.";
				}

				if (column.Value is null)
				{
					return $"Columns has no options for the column \"{column.Key}\": leave it out for none.";
				}

				if (column.Value.Problem() is { } problem)
				{
					return $"The column \"{column.Key}\" {problem}";
				}
			}
		}

		return null;
	}

	/// <summary>
	/// Writes the options' settings for <c>ToString()</c>, as a record writes them, but a password's text: whether
	/// there is one, so that logs of the options don't hold it.
	/// </summary>
	/// <param name="builder">The text so far.</param>
	/// <returns><see langword="true"/>, since there are settings.</returns>
	private bool PrintMembers(StringBuilder builder)
	{
		builder.Append("Title = ").Append(Title)
			.Append(", BoldHeader = ").Append(BoldHeader)
			.Append(", FreezeHeader = ").Append(FreezeHeader)
			.Append(", FreezeColumns = ").Append(FreezeColumns)
			.Append(", AutoFilter = ").Append(AutoFilter)
			.Append(", Table = ").Append(Table)
			.Append(", AutoFit = ").Append(AutoFit)
			.Append(", MaxAutoFitWidth = ").Append(MaxAutoFitWidth)
			.Append(", Columns = ").Append(Columns)
			.Append(", Validate = ").Append(Validate)
			.Append(", Protect = ").Append(Protect)
			.Append(", Password = ").Append(Password is null ? null : "(set)");

		return true;
	}

	/// <summary>What is wrong with the options for a sheet with or without a header, if anything.</summary>
	/// <param name="hasHeader">Whether the sheet's first record is its header.</param>
	/// <param name="converted">
	/// Whether the sheet is converted from CSV, whose <see cref="CsvReaderOptions.HasHeader"/> then says whether it is, and
	/// whose header alone names the columns of <see cref="Columns"/>; otherwise <see cref="CsvWriterOptions.HasHeader"/>
	/// says, and a record type can name them too.
	/// </param>
	/// <returns>What is wrong, or <see langword="null"/>.</returns>
	internal string? HeaderProblem(bool hasHeader, bool converted = false)
	{
		var setting = converted ? "CsvReaderOptions.HasHeader" : "CsvWriterOptions.HasHeader";

		return hasHeader ? null :
			AutoFilter ? $"AutoFilter needs a header, and {setting} is off." :
			Table is not null ? $"A table needs a header, and {setting} is off." :
			Validate ? $"Validate needs a header, to validate the cells below it, and {setting} is off." :
			Protect ? $"Protect needs a header, to lock it, and {setting} is off." :
			converted && Columns is { Count: > 0 } ? $"Columns needs a header, to find the columns by their names, and {setting} is off." :
			null;
	}
}
