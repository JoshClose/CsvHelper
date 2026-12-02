using System.Globalization;
using CsvHelper.Excel.Tests.Biff;

namespace CsvHelper.Excel.Tests.Sheet.Assembler;

/// <summary>
/// The tokens the binary emitters write for a <see cref="SpecFormula"/> (Phase 10's step 15b, recommendation 35), from its
/// text: whole numbers (<c>PtgInt</c>) and cells' references joined by <c>+</c> (<c>PtgAdd</c>), as Excel writes them. A
/// cell's own formula holds each reference as a <c>PtgRef</c> at its place, its relative flags set; a shared group's
/// formula, at its anchor's record, holds a reference absolute in both its row and column as a <c>PtgRef</c>, and any other
/// as a <c>PtgRefN</c> whose relative parts are offsets from the anchor (the heavy check's <c>fill</c> dump:
/// <c>$A$1+A2</c> as <c>RefV($A$1) RefNV(...)</c>), so that the decompiler renders it at each cell as the <c>.xlsx</c>'s
/// formula moved there.
/// </summary>
internal static class SpecFormulas
{
	/// <summary>A cell's own formula's tokens.</summary>
	/// <param name="text">The formula, without <c>=</c>.</param>
	/// <param name="layout">The layout.</param>
	/// <returns>The formula.</returns>
	public static FormulaBuilder Own(string text, FormulaLayout layout)
	{
		var formula = new FormulaBuilder(layout);
		var terms = text.Split('+');
		for (var i = 0; i < terms.Length; i++)
		{
			if (IsNumber(terms[i]))
			{
				formula.Int(int.Parse(terms[i], CultureInfo.InvariantCulture));
			}
			else
			{
				formula.Ref(terms[i]);
			}

			if (i > 0)
			{
				formula.Op(0x03);
			}
		}

		return formula;
	}

	/// <summary>A shared group's formula's tokens, as its group record holds them.</summary>
	/// <param name="text">The formula, without <c>=</c>, as the anchor holds it.</param>
	/// <param name="anchor">The anchor's reference, which the offsets are from.</param>
	/// <param name="layout">The layout.</param>
	/// <returns>The formula.</returns>
	public static FormulaBuilder Shared(string text, string anchor, FormulaLayout layout)
	{
		var (anchorRow, anchorColumn, _, _) = Parse(anchor);
		var formula = new FormulaBuilder(layout);
		var terms = text.Split('+');
		for (var i = 0; i < terms.Length; i++)
		{
			if (IsNumber(terms[i]))
			{
				formula.Int(int.Parse(terms[i], CultureInfo.InvariantCulture));
			}
			else
			{
				var (row, column, rowAbsolute, columnAbsolute) = Parse(terms[i]);
				if (rowAbsolute && columnAbsolute)
				{
					formula.Ref(terms[i]);
				}
				else
				{
					formula.RefN(rowAbsolute ? row : row - anchorRow, columnAbsolute ? column : column - anchorColumn, !rowAbsolute, !columnAbsolute);
				}
			}

			if (i > 0)
			{
				formula.Op(0x03);
			}
		}

		return formula;
	}

	/// <summary>A group's member's tokens, or its anchor's own: a <c>PtgExp</c> to the anchor.</summary>
	/// <param name="anchor">The anchor's reference.</param>
	/// <param name="layout">The layout.</param>
	/// <returns>The formula.</returns>
	public static FormulaBuilder Member(string anchor, FormulaLayout layout)
	{
		var (row, column, _, _) = Parse(anchor);

		return new FormulaBuilder(layout).Exp(row, column);
	}

	/// <summary>A reference's 0-based row and column, and which of them are absolute.</summary>
	/// <param name="reference">The reference, such as <c>$A1</c>.</param>
	/// <returns>Its parts.</returns>
	public static (int Row, int Column, bool RowAbsolute, bool ColumnAbsolute) Parse(string reference)
	{
		var i = 0;
		var columnAbsolute = reference[i] == '$';
		if (columnAbsolute)
		{
			i++;
		}

		var column = 0;
		while (char.IsLetter(reference[i]))
		{
			column = (column * 26) + (reference[i] - 'A' + 1);
			i++;
		}

		var rowAbsolute = reference[i] == '$';
		if (rowAbsolute)
		{
			i++;
		}

		return (int.Parse(reference.Substring(i), CultureInfo.InvariantCulture) - 1, column - 1, rowAbsolute, columnAbsolute);
	}

	/// <summary>Whether a term is a whole number.</summary>
	/// <param name="term">The term.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsNumber(string term) => term.Length > 0 && term.All(char.IsDigit);
}
