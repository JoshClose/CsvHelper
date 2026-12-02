namespace CsvHelper.Excel;

/// <summary>
/// The text of a formula's error constants as an <c>.xlsx</c> holds them, by their byte: the decompiler's (<c>PtgErr</c>,
/// an array constant's errors). Numbers are <see cref="FormulaNumber"/>'s. Kept from decision 23's renderer of names, which
/// step 15b retired when names came to render through the decompiler.
/// </summary>
internal static class FormulaConstants
{
	/// <summary>An error's text, by its byte (<c>BErr</c>, [MS-XLSB] 2.5.98.2; the same in BIFF8): <c>#GETTING_DATA</c> is written only in an <c>.xls</c>.</summary>
	/// <param name="value">The byte.</param>
	/// <returns>The text, or <see langword="null"/> for a byte that is no error's.</returns>
	public static string? Error(byte value) => value switch
	{
		0x00 => "#NULL!",
		0x07 => "#DIV/0!",
		0x0F => "#VALUE!",
		0x17 => "#REF!",
		0x1D => "#NAME?",
		0x24 => "#NUM!",
		0x2A => "#N/A",
		0x2B => "#GETTING_DATA",
		_ => null,
	};
}
