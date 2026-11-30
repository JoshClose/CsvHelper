using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// The corpus's Apache POI files: <c>java/Corpus.java</c>'s and <c>java/PoiXls.java</c>'s, run by a JDK outside the
/// repository with the jars that <c>java/jars.txt</c> pins, each downloaded once from Maven Central and checked against
/// its SHA-256. <c>PoiXls.java</c> uses <c>Corpus.java</c>'s JSON reader, which the source launcher compiles with it
/// (JEP 458), so it needs Java 22 or later.
/// </summary>
internal static class PoiProducer
{
	/// <summary>Maven Central, where POI and its dependencies are published.</summary>
	private const string MavenCentral = "https://repo1.maven.org/maven2/";

	/// <summary>
	/// Writes <c>poi/xssf.xlsx</c>, <c>poi/sxssf.xlsx</c> and <c>poi/typed.xlsx</c> with the JDK given, or the newest <c>jdk-*</c> folder in
	/// the tool's folder outside the repository.
	/// </summary>
	/// <param name="files">The corpus folder.</param>
	/// <param name="scripts">The folder of <c>Corpus.java</c> and <c>jars.txt</c>.</param>
	/// <param name="java">A <c>java.exe</c> or a JDK's folder, from <c>--java</c>; <see langword="null"/> for the default.</param>
	public static void Write(string files, string scripts, string? java)
	{
		var (program, classPath) = Java(scripts, java);

		// The source launcher compiles Corpus.java in memory, so nothing is written beside it.
		Program.WithSpecs((basic, typed, messy) => Program.Run(program, "-cp", classPath, Path.Combine(scripts, "Corpus.java"), basic, typed, messy, files));
	}

	/// <summary>
	/// Writes POI's files of Phase 10 with <c>java/PoiXls.java</c>: HSSF's <c>poi/hssf.xls</c>, <c>poi/typed.xls</c> and
	/// <c>poi/messy.xls</c>, XSSF's <c>poi/tiny.xlsx</c>, and the encrypted <c>encrypted/poi-*</c>, POI's encryption of
	/// <c>excel/basic.xlsx</c>'s and <c>poi/tiny.xlsx</c>'s bytes and HSSF's of <c>poi/hssf.xls</c>.
	/// </summary>
	/// <param name="files">The corpus folder.</param>
	/// <param name="scripts">The folder of <c>PoiXls.java</c>, <c>Corpus.java</c> (whose JSON reader it uses) and <c>jars.txt</c>.</param>
	/// <param name="java">A <c>java.exe</c> or a JDK's folder, from <c>--java</c>; <see langword="null"/> for the default.</param>
	public static void WriteXls(string files, string scripts, string? java)
	{
		var (program, classPath) = Java(scripts, java);
		Program.WithSpecs((basic, typed, messy) => Program.Run(program, "-cp", classPath, Path.Combine(scripts, "PoiXls.java"), "write", basic, typed, messy, files));
	}

	/// <summary>Decrypts an encrypted package with POI (<c>PoiXls.java decrypt</c>), the oracle of Office-made files' plaintexts.</summary>
	/// <param name="scripts">The folder of <c>PoiXls.java</c>.</param>
	/// <param name="java">A <c>java.exe</c> or a JDK's folder; <see langword="null"/> for the default.</param>
	/// <param name="file">The encrypted file.</param>
	/// <param name="password">Its password.</param>
	/// <param name="plaintext">Where the plaintext goes.</param>
	/// <returns>POI's line: <c>ok</c>, the plaintext's length and SHA-256; or <c>refused</c> and why.</returns>
	public static string Decrypt(string scripts, string? java, string file, string password, string plaintext)
	{
		var (program, classPath) = Java(scripts, java);

		// The Java launcher decodes the command line in the ANSI code page, which a password past it doesn't survive.
		var encoded = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(password));

		return Program.Output(program, "-cp", classPath, Path.Combine(scripts, "PoiXls.java"), "decrypt", file, encoded, plaintext).Trim();
	}

	/// <summary>The <c>java.exe</c> to run and the class path of the jars <c>jars.txt</c> pins, downloading those missing.</summary>
	/// <param name="scripts">The folder of <c>jars.txt</c>.</param>
	/// <param name="java">A <c>java.exe</c> or a JDK's folder; <see langword="null"/> for the default.</param>
	/// <returns>The program and the class path.</returns>
	private static (string Program, string ClassPath) Java(string scripts, string? java)
	{
		var home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CsvHelper.Excel.Corpus");

		return (FindJava(home, java), string.Join(Path.PathSeparator, Jars(Path.Combine(scripts, "jars.txt"), Path.Combine(home, "jars"))));
	}

	/// <summary>Finds the <c>java.exe</c> to run: the one given, or the newest JDK unpacked into the tool's folder.</summary>
	/// <param name="home">The tool's folder outside the repository.</param>
	/// <param name="java">A <c>java.exe</c> or a JDK's folder; <see langword="null"/> for the default.</param>
	/// <returns>The path of <c>java.exe</c>.</returns>
	/// <exception cref="InvalidOperationException">There is no JDK there.</exception>
	private static string FindJava(string home, string? java)
	{
		if (java is not null)
		{
			var path = Directory.Exists(java) ? Path.Combine(java, "bin", "java.exe") : java;

			return File.Exists(path) ? path : throw new InvalidOperationException($"--java names no java.exe: {path}.");
		}

		var found = Directory.Exists(home)
			? Directory.EnumerateDirectories(home, "jdk-*")
				.Select(folder => Path.Combine(folder, "bin", "java.exe"))
				.Where(File.Exists)
				.OrderByDescending(path => path, StringComparer.OrdinalIgnoreCase)
				.FirstOrDefault()
			: null;

		return found ?? throw new InvalidOperationException(
			$"There is no JDK in {home}. Unpack the zip of a JDK 22 or later there (Eclipse Temurin's, for one), or pass --java with its java.exe or folder.");
	}

	/// <summary>
	/// The jars <c>jars.txt</c> pins, in the folder given: each one there already is checked, and each one missing, or
	/// that doesn't match, is downloaded from Maven Central and checked.
	/// </summary>
	/// <param name="list">The <c>jars.txt</c> file: a <c>group:artifact:version sha256</c> line per jar.</param>
	/// <param name="folder">The folder that holds the jars.</param>
	/// <returns>The jars' paths, in the list's order.</returns>
	/// <exception cref="InvalidOperationException">A download doesn't match its pinned SHA-256 (from <see cref="Downloads.Fetch"/>).</exception>
	private static List<string> Jars(string list, string folder)
	{
		Directory.CreateDirectory(folder);
		using var client = new HttpClient();
		var jars = new List<string>();
		foreach (var line in File.ReadLines(list).Select(l => l.Split('#')[0].Trim()).Where(l => l.Length > 0))
		{
			var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
			var coordinate = parts[0].Split(':');
			var (group, artifact, version) = (coordinate[0], coordinate[1], coordinate[2]);
			var expected = parts[1];
			var path = Path.Combine(folder, $"{artifact}-{version}.jar");
			if (!File.Exists(path) || Downloads.Sha256(File.ReadAllBytes(path)) != expected)
			{
				var url = $"{MavenCentral}{group.Replace('.', '/')}/{artifact}/{version}/{artifact}-{version}.jar";
				File.WriteAllBytes(path, Downloads.Fetch(client, url, expected));
				Console.WriteLine($"  downloaded {artifact}-{version}.jar");
			}

			jars.Add(path);
		}

		return jars;
	}
}
