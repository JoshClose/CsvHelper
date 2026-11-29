namespace CsvHelper.Excel;

/// <summary>
/// The file format of a workbook (<see cref="ExcelWorkbook.Format"/>): what its bytes are, whatever its file's name says,
/// and inside any encryption.
/// </summary>
public enum ExcelFileFormat
{
	/// <summary>
	/// Office Open XML, a zip of XML parts: an <c>.xlsx</c> workbook, an <c>.xlsm</c> macro-enabled workbook, an
	/// <c>.xltx</c> or <c>.xltm</c> template, or an <c>.xlam</c> add-in.
	/// </summary>
	Xlsx = 0,

	/// <summary>An Excel binary workbook (<c>.xlsb</c>, BIFF12): a zip of binary parts.</summary>
	Xlsb = 1,

	/// <summary>An Excel 97-2003 workbook (<c>.xls</c>, BIFF8), or its template (<c>.xlt</c>) or add-in (<c>.xla</c>): a compound file.</summary>
	Xls = 2,
}
