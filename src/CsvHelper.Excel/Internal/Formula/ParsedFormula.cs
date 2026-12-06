using System;
using System.Buffers.Binary;

namespace CsvHelper.Excel;

/// <summary>
/// Reads a formula's tokens and their extra data out of a record of either layout, bounded at the token (Phase 10's
/// recommendation 26): BIFF12's parsed formulas (<c>CellParsedFormula</c>, <c>NameParsedFormula</c>, and those of
/// <c>BrtShrFmla</c> and <c>BrtArrFmla</c>: <c>cce</c> in 4 bytes, the tokens, <c>cb</c> in 4 bytes, the extra data), and
/// BIFF8's (<c>cce</c> in 2 bytes, the tokens, then the extra data to the record's end). And it tells a cell whose formula
/// is a group's: a <c>PtgExp</c> (or a data table's <c>PtgTbl</c>) alone, pointing at the group's anchor.
/// </summary>
internal static class ParsedFormula
{
	/// <summary>The most bytes of tokens a formula has ([MS-XLSB]'s <c>cce</c> bound, BIFF8's records being smaller).</summary>
	public const int MaxTokens = 16384;

	/// <summary>Reads a formula's tokens and extra data from where its <c>cce</c> starts.</summary>
	/// <param name="body">The record's bytes from the formula's <c>cce</c> on.</param>
	/// <param name="layout">The layout.</param>
	/// <param name="tokens">The tokens (<c>rgce</c>).</param>
	/// <param name="extra">The extra data (<c>rgcb</c>).</param>
	/// <param name="size">The bytes the formula takes in the record: in BIFF8 the rest of it.</param>
	/// <param name="error">What is wrong, as a clause, when the formula doesn't fit: <c>cce</c> past 16,384, or a count past the record.</param>
	/// <returns>Whether the formula fits its record.</returns>
	public static bool TryRead(ReadOnlySpan<byte> body, FormulaLayout layout, out ReadOnlySpan<byte> tokens, out ReadOnlySpan<byte> extra, out int size, out string? error)
	{
		tokens = default;
		extra = default;
		size = 0;
		var countSize = layout == FormulaLayout.Biff12 ? 4 : 2;
		if (body.Length < countSize)
		{
			error = $"its formula's cce needs {countSize} bytes, and its record has {body.Length} left";

			return false;
		}

		var cce = layout == FormulaLayout.Biff12 ? BinaryPrimitives.ReadUInt32LittleEndian(body) : BinaryPrimitives.ReadUInt16LittleEndian(body);
		if (cce > MaxTokens)
		{
			error = $"its formula's cce, {cce}, passes 16,384";

			return false;
		}

		var rest = body.Slice(countSize);
		if (cce > rest.Length)
		{
			error = $"its formula's cce, {cce}, passes the {rest.Length} bytes its record has left";

			return false;
		}

		tokens = rest.Slice(0, (int)cce);
		rest = rest.Slice((int)cce);
		if (layout == FormulaLayout.Biff8)
		{
			extra = rest;
			size = body.Length;
			error = null;

			return true;
		}

		if (rest.Length < 4)
		{
			error = $"its formula's cb needs 4 bytes, and its record has {rest.Length} left";

			return false;
		}

		var cb = BinaryPrimitives.ReadUInt32LittleEndian(rest);
		if (cb > rest.Length - 4)
		{
			error = $"its formula's cb, {cb}, passes the {rest.Length - 4} bytes its record has left";

			return false;
		}

		extra = rest.Slice(4, (int)cb);
		size = countSize + (int)cce + 4 + (int)cb;
		error = null;

		return true;
	}

	/// <summary>
	/// Whether a cell's formula is a group's member: a <c>PtgExp</c> alone, to a shared or array formula's anchor, or a
	/// <c>PtgTbl</c> alone, to a data table's. In BIFF8 the token holds the anchor's row and column; in BIFF12 its row, and
	/// the column is the extra data's <c>PtgExtraCol</c>.
	/// </summary>
	/// <param name="tokens">The cell's formula's tokens.</param>
	/// <param name="extra">Its extra data.</param>
	/// <param name="layout">The layout.</param>
	/// <param name="table">Whether it is a <c>PtgTbl</c>, a data table's.</param>
	/// <param name="row">The anchor's 0-based row.</param>
	/// <param name="column">The anchor's 0-based column.</param>
	/// <returns>
	/// Whether the formula is one such token, whole, its BIFF12 anchor within the grid and its <c>PtgExtraCol</c> there; a
	/// formula that isn't renders through the decompiler, which refuses the token, alone or not, saying why.
	/// </returns>
	public static bool TryReadAnchor(ReadOnlySpan<byte> tokens, ReadOnlySpan<byte> extra, FormulaLayout layout, out bool table, out int row, out int column)
	{
		table = false;
		row = 0;
		column = 0;
		if (tokens.Length != 5 || tokens[0] is not (0x01 or 0x02))
		{
			return false;
		}

		table = tokens[0] == 0x02;
		if (layout == FormulaLayout.Biff8)
		{
			row = BinaryPrimitives.ReadUInt16LittleEndian(tokens.Slice(1));
			column = BinaryPrimitives.ReadUInt16LittleEndian(tokens.Slice(3));

			return true;
		}

		var stored = BinaryPrimitives.ReadUInt32LittleEndian(tokens.Slice(1));
		if (extra.Length < 4 || stored >= CellReference.MaxRow)
		{
			return false;
		}

		var col = BinaryPrimitives.ReadUInt32LittleEndian(extra);
		if (col >= CellReference.MaxColumns)
		{
			return false;
		}

		row = (int)stored;
		column = (int)col;

		return true;
	}
}
