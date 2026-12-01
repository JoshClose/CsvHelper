using System;
using System.IO;
using System.Runtime.Versioning;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Writes Excel's encrypted workbooks of <c>encrypted/</c> through COM (Phase 10), as the checks of 2026-11-20 saved them
/// (<c>heavy\p10-excel\scripts\session1.ps1</c>), with calculation manual and without calculating before a save:
/// <list type="bullet">
/// <item><c>excel.xlsb</c> and <c>excel.xls</c>: <c>excel/basic.xlsx</c> opened read-only and saved with the password
/// <c>secret</c>, agile and RC4 CryptoAPI; and <c>excel/basic.xls</c>, the same saved without one, the plain twin whose
/// records <c>excel.xls</c> decrypts to (<c>excel/legacy.xls</c>, built in its own session, differs from it in fonts,
/// formats and formulas' bytes);</item>
/// <item><c>excel-velvet.xls</c>: a workbook of one cell whose structure is protected with the password <c>secret</c>,
/// which Excel encrypts with binary RC4 and its default password, <c>VelvetSweatshop</c>;</item>
/// <item><c>excel-unicode.xlsx</c> and <c>.xls</c>, and <c>excel-long.xlsx</c> and <c>.xls</c>: a workbook of one cell
/// with <see cref="Encrypted.UnicodePassword"/> and with <see cref="Encrypted.LongPassword"/>, 255 characters.</item>
/// </list>
/// No setting of Excel's is changed: its encryption is its default, so standard encryption comes from LibreOffice and POI.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ExcelEncrypted
{
	/// <summary><c>xlCalculationManual</c>.</summary>
	private const int CalculationManual = -4135;

	/// <summary><c>msoAutomationSecurityForceDisable</c>: no macro runs.</summary>
	private const int MacrosDisabled = 3;

	/// <summary>Writes the encrypted workbooks and the plain twin.</summary>
	/// <param name="files">The corpus folder.</param>
	public static void Write(string files)
	{
		var excelFolder = Directory.CreateDirectory(Path.Combine(files, "excel")).FullName;
		var folder = Directory.CreateDirectory(Path.Combine(files, "encrypted")).FullName;
		var basic = Path.Combine(excelFolder, "basic.xlsx");
		ExcelProducer.Run(excel =>
		{
			Console.WriteLine($"  {ExcelBinary.Describe(excel)}");

			// Calculation is the application's, set by the first workbook open: a blank one, kept open throughout.
			var holder = excel.Workbooks.Add();
			try
			{
				excel.Calculation = CalculationManual;
				excel.CalculateBeforeSave = false;
				excel.AutomationSecurity = MacrosDisabled;
				ExcelBinary.SaveCopy(excel, basic, Path.Combine(folder, "excel.xlsb"), ExcelBinary.Xlsb, Encrypted.Password);
				ExcelBinary.SaveCopy(excel, basic, Path.Combine(folder, "excel.xls"), ExcelBinary.Xls, Encrypted.Password);
				ExcelBinary.SaveCopy(excel, basic, Path.Combine(excelFolder, "basic.xls"), ExcelBinary.Xls, null);
				SaveCell(excel, Path.Combine(folder, "excel-velvet.xls"), ExcelBinary.Xls, null, Encrypted.Password);
				SaveCell(excel, Path.Combine(folder, "excel-unicode.xlsx"), ExcelBinary.Xlsx, Encrypted.UnicodePassword, null);
				SaveCell(excel, Path.Combine(folder, "excel-unicode.xls"), ExcelBinary.Xls, Encrypted.UnicodePassword, null);
				SaveCell(excel, Path.Combine(folder, "excel-long.xlsx"), ExcelBinary.Xlsx, Encrypted.LongPassword, null);
				SaveCell(excel, Path.Combine(folder, "excel-long.xls"), ExcelBinary.Xls, Encrypted.LongPassword, null);
			}
			finally
			{
				holder.Close(false);
			}
		});
	}

	/// <summary>Saves a new workbook of one text cell, <c>protected</c> in A1, with a password or its structure protected.</summary>
	/// <param name="excel">Excel.</param>
	/// <param name="path">Where it goes in the corpus, or in a scratch folder (<see cref="ExcelProbes"/>).</param>
	/// <param name="format">The file format.</param>
	/// <param name="password">The password to open it, or <see langword="null"/>.</param>
	/// <param name="structure">The password its structure is protected with, or <see langword="null"/>.</param>
	/// <param name="writePassword">The password to modify it, or <see langword="null"/> (<see cref="ExcelProducer.SaveAs"/>).</param>
	/// <param name="staging">The folder Excel saves in, or <see langword="null"/> for the public one (<see cref="ExcelProducer.SaveAs"/>).</param>
	internal static void SaveCell(dynamic excel, string path, int format, string? password, string? structure, string? writePassword = null, string? staging = null)
	{
		var workbook = excel.Workbooks.Add();
		try
		{
			workbook.Worksheets[1].Range["A1"].Value2 = "protected";
			if (structure is not null)
			{
				workbook.Protect(Password: structure, Structure: true, Windows: false);
			}

			ExcelBinary.SaveAs(workbook, path, format, password, writePassword, staging);
		}
		finally
		{
			workbook.Close(false);
		}

		ExcelProducer.CopyPending();
	}
}
