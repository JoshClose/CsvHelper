using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Checks that the corpus's files identify no one: producers record the author (Excel records the Office account's
/// email address), the folder a file was saved in, the name of the user who saved a workbook with a password to modify
/// (an <c>.xls</c>'s <c>FileSharing</c> record), the company, and the like, and the files are committed to a public
/// repository. The search itself is <see cref="PrivacyScan"/>'s.
/// </summary>
/// <remarks>
/// Office's user name, which Excel writes in a <c>FileSharing</c> record, and Office's company are read from the registry,
/// read-only, and every Excel the tool starts adds its <c>Application.UserName</c> and <c>OrganizationName</c>
/// (<see cref="ExcelProducer.Run"/>), all held in memory only: the tool never prints, logs or writes them. The check finds
/// each in a few encodings of its own first (<see cref="CheckFindsOfficeNames"/>), so that a check that couldn't see them
/// fails rather than passes; and no Excel runs, so nothing is saved with one, when no Office user name is known
/// (<see cref="RequireOfficeName"/>), while the check alone passes without one, saying so.
/// </remarks>
[SupportedOSPlatform("windows")]
internal static class Privacy
{
	/// <summary>The registry key of Office's user information, under the current user's.</summary>
	private const string UserInfoKey = @"Software\Microsoft\Office\Common\UserInfo";

	/// <summary>The value of the key that holds Office's user name.</summary>
	private const string UserNameValue = "UserName";

	/// <summary>The value of the key that holds Office's company.</summary>
	private const string CompanyValue = "Company";

	/// <summary>The name of an encrypted package's stream, as a compound file's directory holds it, in UTF-16.</summary>
	private static readonly byte[] EncryptedPackage = Encoding.Unicode.GetBytes("EncryptedPackage");

	/// <summary>Office's user names the check looks for: the registry's, and Excel's when the tool started one.</summary>
	private static readonly List<string> OfficeNames = [];

	/// <summary>Office's companies the check looks for: the registry's, and Excel's when the tool started one.</summary>
	private static readonly List<string> OfficeCompanies = [];

	/// <summary>Whether the registry gave Office's user name (and, read with it, its company).</summary>
	private static readonly bool FromRegistry = ReadRegistry();

	/// <summary>Whether an Excel gave its user name, and whether it was one the check had.</summary>
	private static (bool Added, bool Known) fromExcel;

	/// <summary>
	/// Fails when a file in a folder holds the user's name, the machine's name, Office's user name or company, the user's
	/// profile folder, or an email address, in any part of a zip, anywhere in another file, or in any stream of a compound
	/// file (<see cref="PrivacyScan.Contents"/>, <see cref="PrivacyScan.Find"/>). The check can't see inside an encrypted
	/// file, so it also fails on one whose plaintext the folder's <c>excel-encrypted.json</c> doesn't record as checked for
	/// its bytes (the <c>decrypted</c> command checks them).
	/// </summary>
	/// <param name="folder">The folder of files to check.</param>
	/// <exception cref="InvalidOperationException">A file holds one of them, or an encrypted file's plaintext isn't checked.</exception>
	public static void Check(string folder) => Check(folder, []);

	/// <summary>
	/// Fails as <see cref="Check(string)"/> does, an encrypted file's plaintext checked when the folder's
	/// <c>excel-encrypted.json</c> or the caller says so.
	/// </summary>
	/// <param name="folder">The folder of files to check.</param>
	/// <param name="alsoChecked">Encrypted files whose plaintexts the caller checked: each file, relative to the folder, and its SHA-256.</param>
	/// <exception cref="InvalidOperationException">
	/// A file holds one of them, an encrypted file's plaintext isn't checked, a compound file's streams can't be read, or
	/// the check can't find Office's user name or company.
	/// </exception>
	public static void Check(string folder, IEnumerable<(string File, string Sha256)> alsoChecked)
	{
		CheckFindsOfficeNames();
		var needles = Needles();
		var problems = new List<string>();
		var decrypted = Decrypted.Checked(folder);
		decrypted.UnionWith(alsoChecked);
		foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
		{
			if (IsEncrypted(file) && !decrypted.Contains((Path.GetRelativePath(folder, file).Replace(Path.DirectorySeparatorChar, '/'), Downloads.Sha256(File.ReadAllBytes(file)))))
			{
				problems.Add($"{file}: encrypted, and {Decrypted.Record} doesn't record its plaintext as checked (run the decrypted command)");
			}

			try
			{
				foreach (var (part, bytes) in PrivacyScan.Contents(File.ReadAllBytes(file)))
				{
					if (PrivacyScan.Find(bytes, needles) is { } found)
					{
						problems.Add($"{file}{(part.Length > 0 ? "!" + part : "")}: {found}");
					}
				}
			}
			catch (InvalidOperationException e)
			{
				problems.Add($"{file}: its streams can't be read for the check ({e.Message})");
			}
		}

		if (problems.Count > 0)
		{
			throw new InvalidOperationException("Files hold personal information, or hide what they hold; don't commit them:\n  " + string.Join("\n  ", problems.Distinct()));
		}
	}

	/// <summary>What bytes hold that the check looks for, without the text found, or <see langword="null"/> (<see cref="PrivacyScan.Find"/>).</summary>
	/// <param name="bytes">The bytes: a file, or a part of one.</param>
	/// <returns><see cref="PrivacyScan.NameFound"/>, or an email address and its length; or <see langword="null"/> when they hold none.</returns>
	public static string? Find(byte[] bytes) => PrivacyScan.Find(bytes, Needles());

	/// <summary>
	/// Adds the user name an Excel gives (<c>Application.UserName</c>), which it writes in a <c>FileSharing</c> record, to
	/// what the check looks for, held in memory only.
	/// </summary>
	/// <param name="name">The name, or <see langword="null"/> or empty when Excel has none.</param>
	public static void AddOfficeName(string? name)
	{
		var trimmed = name?.Trim() ?? "";
		var known = OfficeNames.Contains(trimmed, StringComparer.OrdinalIgnoreCase);
		if (trimmed.Length > 0 && !known)
		{
			OfficeNames.Add(trimmed);
		}

		fromExcel = (trimmed.Length > 0, known);
	}

	/// <summary>Adds the company an Excel gives (<c>Application.OrganizationName</c>) to what the check looks for, held in memory only.</summary>
	/// <param name="company">The company, or <see langword="null"/> or empty when Excel has none.</param>
	public static void AddOfficeCompany(string? company)
	{
		var trimmed = company?.Trim() ?? "";
		if (trimmed.Length > 0 && !OfficeCompanies.Contains(trimmed, StringComparer.OrdinalIgnoreCase))
		{
			OfficeCompanies.Add(trimmed);
		}
	}

	/// <summary>
	/// The environment variable of the smoke runs before session K2 (K1's record, "Left for later steps"), which make the code
	/// only Excel runs fail where it must: <c>no-office-name</c> takes no Office user name for known, as each Excel starts and
	/// at each save; <c>no-office-name-at-save</c> at each save alone; <c>fail-after-save</c> fails each save after Excel saved
	/// it and before its copy (<see cref="ExcelProducer.SaveAs"/>). Each only makes a run fail sooner; none is set otherwise.
	/// </summary>
	public const string SmokeVariable = "CSVHELPER_CORPUS_SMOKE";

	/// <summary>
	/// Fails when no Office user name is known, from the registry or from an Excel the tool started: as each Excel starts
	/// and before anything is saved with it, since Excel writes the name (R4 of K1's review). A smoke run can make it fail
	/// as if none were known (<see cref="SmokeVariable"/>).
	/// </summary>
	/// <param name="saving">Whether a save asks, rather than an Excel starting.</param>
	/// <exception cref="InvalidOperationException">None is known.</exception>
	public static void RequireOfficeName(bool saving = false)
	{
		var smoke = Environment.GetEnvironmentVariable(SmokeVariable);
		if (smoke == "no-office-name" || (saving && smoke == "no-office-name-at-save"))
		{
			PrivacyScan.RequireOfficeName([]);
		}

		PrivacyScan.RequireOfficeName(OfficeNames);
	}

	/// <summary>Where the check's Office user names and companies came from, without them, for the output.</summary>
	/// <returns>The text, such as <c>Office's user name: read from the registry; Excel's is the same; Office's company: none</c>.</returns>
	public static string DescribeOfficeNames()
	{
		var registry = FromRegistry ? "read from the registry" : "not in the registry";
		var excel = !fromExcel.Added ? "" : fromExcel.Known ? "; Excel's is the same" : "; Excel's is another, added";
		var company = OfficeCompanies.Count == 0 ? "none" : "known";

		return $"Office's user name: {registry}{excel}; Office's company: {company}";
	}

	/// <summary>
	/// Checks that <see cref="Find"/> finds each of Office's user names and companies the check holds, in UTF-8, in Latin-1
	/// when its characters are, and in UTF-16 at either byte alignment, each between other bytes, as a record would hold it.
	/// </summary>
	/// <exception cref="InvalidOperationException">It misses one.</exception>
	public static void CheckFindsOfficeNames()
	{
		foreach (var name in OfficeNames.Concat(OfficeCompanies).Where(n => n.Length >= 3))
		{
			var encodings = new List<(string Encoding, byte[] Bytes)>
			{
				("UTF-8", Encoding.UTF8.GetBytes("x" + name + "x")),
				("UTF-16", Encoding.Unicode.GetBytes("x" + name + "x")),
				("UTF-16 at an odd byte", [7, .. Encoding.Unicode.GetBytes("x" + name + "x")]),
			};
			if (name.All(c => c <= 0xFF))
			{
				encodings.Add(("Latin-1", Encoding.Latin1.GetBytes("x" + name + "x")));
			}

			foreach (var (encoding, bytes) in encodings)
			{
				if (Find(bytes) is null)
				{
					throw new InvalidOperationException($"The privacy check doesn't find Office's user name or company in {encoding}: it would pass a file that holds it.");
				}
			}
		}
	}

	/// <summary>Reads Office's user name and company from the registry, read-only, into <see cref="OfficeNames"/> and <see cref="OfficeCompanies"/>.</summary>
	/// <returns>Whether the registry has a user name.</returns>
	private static bool ReadRegistry()
	{
		using var key = Registry.CurrentUser.OpenSubKey(UserInfoKey, false);
		if (key?.GetValue(CompanyValue) is string { } company && company.Trim().Length > 0)
		{
			OfficeCompanies.Add(company.Trim());
		}

		if (key?.GetValue(UserNameValue) is string { } name && name.Trim().Length > 0)
		{
			OfficeNames.Add(name.Trim());

			return true;
		}

		return false;
	}

	/// <summary>What the check looks for: the user's and the machine's names, the profile folder, and Office's user names and companies.</summary>
	/// <returns>The texts (<see cref="PrivacyScan.Needles"/>).</returns>
	private static List<string> Needles()
	{
		var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

		return PrivacyScan.Needles(new[] { Environment.UserName, Environment.MachineName, profile, profile.Replace('\\', '/') }.Concat(OfficeNames).Concat(OfficeCompanies));
	}

	/// <summary>
	/// Whether a file is encrypted: a compound file with an encrypted package's stream, or an <c>.xls</c> whose
	/// <c>Workbook</c> stream has a <c>FilePass</c> in its globals (<see cref="XlsStream.IsEncrypted"/>), after a
	/// <c>WriteProtect</c> too, as Excel writes a workbook with a password to modify.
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

		return Storage.ReadStream(file, "Workbook") is { } workbook && XlsStream.IsEncrypted(workbook);
	}
}
