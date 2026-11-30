using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using System.Text.RegularExpressions;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Checks that the corpus's files identify no one: producers record the author (Excel records the Office account's
/// email address), the folder a file was saved in, and the like, and the files are committed to a public repository.
/// </summary>
[SupportedOSPlatform("windows")]
internal static partial class Privacy
{
	/// <summary>The name of an encrypted package's stream, as a compound file's directory holds it, in UTF-16.</summary>
	private static readonly byte[] EncryptedPackage = Encoding.Unicode.GetBytes("EncryptedPackage");

	/// <summary>
	/// Fails when a file in a folder holds the user's name, the machine's name, the user's profile folder, or an email
	/// address, in any part of a zip, or anywhere in another file: as UTF-8, Latin-1, or UTF-16 at either byte alignment.
	/// The check can't see inside an encrypted file, so it also fails on one whose plaintext the folder's
	/// <c>excel-encrypted.json</c> doesn't record as checked for its bytes (the <c>decrypted</c> command checks them).
	/// </summary>
	/// <param name="folder">The folder of files to check.</param>
	/// <exception cref="InvalidOperationException">A file holds one of them, or an encrypted file's plaintext isn't checked.</exception>
	public static void Check(string folder)
	{
		var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
		var needles = new[] { Environment.UserName, Environment.MachineName, profile, profile.Replace('\\', '/') }
			.Where(n => n.Length >= 3)
			.Distinct(StringComparer.OrdinalIgnoreCase)
			.ToList();
		var problems = new List<string>();
		var decrypted = Decrypted.Checked(folder);
		foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
		{
			if (IsEncrypted(file) && !decrypted.Contains((Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/'), Downloads.Sha256(File.ReadAllBytes(file)))))
			{
				problems.Add($"{file}: encrypted, and {Decrypted.Record} doesn't record its plaintext as checked (run the decrypted command)");
			}

			foreach (var (part, bytes) in Contents(file))
			{
				foreach (var text in Decodings(bytes))
				{
					var found = needles.FirstOrDefault(n => text.Contains(n, StringComparison.OrdinalIgnoreCase)) ?? Email().Matches(text).FirstOrDefault(m => !IsReserved(m.Value)) switch
					{
						{ } match => "an email address (" + match.Value.Length + " characters)",
						_ => null,
					};
					if (found is not null)
					{
						problems.Add($"{file}{(part.Length > 0 ? "!" + part : "")}: {(needles.Contains(found) ? "the user's or machine's name or folder" : found)}");

						break;
					}
				}
			}
		}

		if (problems.Count > 0)
		{
			throw new InvalidOperationException("Files hold personal information, or hide what they hold; don't commit them:\n  " + string.Join("\n  ", problems.Distinct()));
		}
	}

	/// <summary>
	/// Whether a file is encrypted: a compound file with an encrypted package's stream, or an <c>.xls</c> whose
	/// <c>Workbook</c> stream's <c>BOF</c> is followed by a <c>FilePass</c>.
	/// </summary>
	/// <param name="file">The file.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsEncrypted(string file)
	{
		if (!Program.IsCompoundFile(file))
		{
			return false;
		}

		if (File.ReadAllBytes(file).AsSpan().IndexOf(EncryptedPackage) >= 0)
		{
			return true;
		}

		var workbook = Storage.ReadStream(file, "Workbook");
		if (workbook is not { Length: >= 8 })
		{
			return false;
		}

		var bof = 4 + BitConverter.ToUInt16(workbook, 2);

		return workbook.Length >= bof + 2 && BitConverter.ToUInt16(workbook, bof) == 0x002F;
	}

	/// <summary>The parts of a zip, or the whole of another file.</summary>
	/// <param name="file">The file.</param>
	/// <returns>Each part's name (empty for a whole file) and bytes.</returns>
	private static IEnumerable<(string Part, byte[] Bytes)> Contents(string file)
	{
		var bytes = File.ReadAllBytes(file);
		if (bytes.Length < 4 || bytes[0] != 'P' || bytes[1] != 'K')
		{
			yield return ("", bytes);

			yield break;
		}

		using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
		foreach (var entry in zip.Entries)
		{
			using var stream = entry.Open();
			var part = new MemoryStream();
			stream.CopyTo(part);

			yield return (entry.FullName, part.ToArray());
		}
	}

	/// <summary>The ways a file's strings can be stored.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The bytes decoded each way.</returns>
	private static IEnumerable<string> Decodings(byte[] bytes)
	{
		yield return Encoding.UTF8.GetString(bytes);
		yield return Encoding.Latin1.GetString(bytes);
		yield return Encoding.Unicode.GetString(bytes);

		if (bytes.Length > 1)
		{
			yield return Encoding.Unicode.GetString(bytes, 1, bytes.Length - 1);
		}
	}

	/// <summary>
	/// Whether an email address is at a domain reserved for examples (RFC 2606): <c>example.com</c>, <c>example.net</c>,
	/// <c>example.org</c>, or one under <c>.example</c>, <c>.test</c> or <c>.invalid</c>. No one has such an address, so
	/// the written set's <c>mailto:</c> links may use them.
	/// </summary>
	/// <param name="address">The address.</param>
	/// <returns>Whether its domain is reserved.</returns>
	private static bool IsReserved(string address)
	{
		var domain = address.Substring(address.IndexOf('@') + 1).ToLowerInvariant();

		return domain is "example.com" or "example.net" or "example.org"
			|| domain.EndsWith(".example", StringComparison.OrdinalIgnoreCase)
			|| domain.EndsWith(".test", StringComparison.OrdinalIgnoreCase)
			|| domain.EndsWith(".invalid", StringComparison.OrdinalIgnoreCase);
	}

	/// <summary>An email address.</summary>
	/// <returns>The expression.</returns>
	[GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}")]
	private static partial Regex Email();
}
