using System;
using System.IO;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// A folder of its own under the temporary folder, deleted with everything in it when it is disposed, whatever happened
/// before: where <c>excel-probes</c> has Excel save probe B, whose <c>FileSharing</c> record holds the user's name, and
/// keeps its plaintexts, until the scrub's edit leaves (B1 of K1's review). Excel saves into <see cref="Staging"/>, inside
/// it, and the save is copied beside it from there, so the unedited file is never anywhere else. The tests link this file.
/// </summary>
internal sealed class ScratchFolder : IDisposable
{
	/// <summary>Creates the folder and its staging folder.</summary>
	/// <param name="parent">The folder to create it in, or <see langword="null"/> for the temporary folder.</param>
	public ScratchFolder(string? parent = null)
	{
		Root = Directory.CreateDirectory(Path.Combine(parent ?? Path.GetTempPath(), "CsvHelper.Excel.Corpus." + Guid.NewGuid().ToString("N"))).FullName;
		Staging = Directory.CreateDirectory(Path.Combine(Root, "staging")).FullName;
	}

	/// <summary>The folder.</summary>
	public string Root { get; }

	/// <summary>The folder inside it where Excel saves a file before it is copied beside it (<c>ExcelProducer.SaveAs</c>'s staging).</summary>
	public string Staging { get; }

	/// <summary>A file's path in the folder.</summary>
	/// <param name="name">The file's name, or a path relative to the folder.</param>
	/// <returns>The path.</returns>
	public string PathOf(string name) => Path.Combine(Root, name);

	/// <summary>Deletes the folder and everything in it, if it is still there.</summary>
	public void Dispose()
	{
		if (Directory.Exists(Root))
		{
			Directory.Delete(Root, true);
		}
	}
}
