namespace CsvHelper.Excel.Tests.Package;

/// <summary>A new, empty folder for temporary files, deleted with whatever is in it when disposed.</summary>
internal sealed class TempDirectory : IDisposable
{
	/// <summary>Creates the folder.</summary>
	public TempDirectory() => Directory.CreateDirectory(Path);

	/// <summary>The folder's path.</summary>
	public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "CsvHelper.Excel.Tests." + Guid.NewGuid().ToString("N"));

	/// <summary>The files in the folder.</summary>
	public string[] Files => Directory.GetFiles(Path);

	/// <inheritdoc/>
	public void Dispose() => Directory.Delete(Path, true);
}
