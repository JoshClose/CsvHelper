using System;
using System.IO;
using System.Linq;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// The folder Excel saves in before the tool copies a save to the corpus (<c>ExcelProducer.SaveAs</c>), emptied around
/// every Excel run (K2's review, R4): what a failure left there, and the owner files Excel writes beside a workbook it
/// saved (<c>~$</c> and the workbook's name), which hold Office's user name while the workbook is open and stay there when
/// Excel or the tool is stopped before it closes. The tests link this file, so it needs nothing of Excel.
/// </summary>
internal static class StagingFolder
{
	/// <summary>The public folder Excel saves in unless the caller gives another: <c>%PUBLIC%\CsvHelper.Excel.Corpus</c>.</summary>
	/// <returns>The folder, which may not exist.</returns>
	/// <exception cref="InvalidOperationException"><c>%PUBLIC%</c> isn't set.</exception>
	public static string Public() =>
		Path.Combine(Environment.GetEnvironmentVariable("PUBLIC") ?? throw new InvalidOperationException("%PUBLIC% is not set."), "CsvHelper.Excel.Corpus");

	/// <summary>
	/// Deletes every file in a staging folder and its folders, hidden and read-only ones too. A file that can't be deleted,
	/// still open, stays for <see cref="Count"/> to find.
	/// </summary>
	/// <param name="folder">The folder, which may not exist.</param>
	/// <returns>The number of files deleted.</returns>
	public static int Clear(string folder)
	{
		if (!Directory.Exists(folder))
		{
			return 0;
		}

		var deleted = 0;
		foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToList())
		{
			try
			{
				File.SetAttributes(file, FileAttributes.Normal);
				File.Delete(file);
				deleted++;
			}
			catch (Exception e) when (e is IOException or UnauthorizedAccessException)
			{
				// Still open: the caller's count finds it.
			}
		}

		return deleted;
	}

	/// <summary>The number of files in a staging folder and its folders.</summary>
	/// <param name="folder">The folder, which may not exist.</param>
	/// <returns>The number, 0 when it doesn't exist.</returns>
	public static int Count(string folder) => Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Count() : 0;
}
