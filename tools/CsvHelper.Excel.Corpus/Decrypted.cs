using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Versioning;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Writes <c>excel-encrypted.json</c> (Phase 10's decision 43), the record of every encrypted workbook of
/// <see cref="Encrypted.Files"/>: its SHA-256, producer, encryption, password and twin, and its plaintext's SHA-256 as the
/// oracles give it. POI decrypts each package (<c>PoiXls.java decrypt</c>), the oracle of Office-made files, and
/// msoffcrypto-tool (<c>python/encrypted.py decrypt</c>) each file, a second opinion for a package (it fails on AES-192,
/// MD5, CFB and ciphers other than AES, which the record keeps) and the oracle of an <c>.xls</c>, whose decrypted
/// <c>Workbook</c> stream's SHA-256 is kept too. A plaintext that must be its twin's bytes, or another file's plaintext,
/// is checked to be. Then every plaintext gets the privacy check, which can't see inside an encrypted file: each record
/// says it was checked, and <see cref="Privacy.Check"/> fails on an encrypted file without such a record for its bytes.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class Decrypted
{
	/// <summary>The record's name in the corpus folder.</summary>
	public const string Record = "excel-encrypted.json";

	/// <summary>Decrypts every encrypted workbook, checks the plaintexts, and writes the record.</summary>
	/// <param name="files">The corpus folder.</param>
	/// <param name="python">The folder of <c>encrypted.py</c> and <c>requirements.txt</c>.</param>
	/// <param name="java">The folder of <c>PoiXls.java</c>.</param>
	/// <param name="jdk">A <c>java.exe</c> or a JDK's folder, from <c>--java</c>; <see langword="null"/> for the default.</param>
	/// <exception cref="InvalidOperationException">A file is missing, a plaintext isn't what it must be, or an oracle fails where it can't.</exception>
	public static void Write(string files, string python, string java, string? jdk)
	{
		var venv = Program.Venv(python);
		var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "CsvHelper.Excel.Corpus." + Guid.NewGuid().ToString("N"))).FullName;
		try
		{
			var plaintexts = Directory.CreateDirectory(Path.Combine(temp, "plaintexts")).FullName;
			var poiPlaintexts = new Dictionary<string, string>(StringComparer.Ordinal);
			var records = new List<(EncryptedFile File, string Sha256, string? Poi, string Msoffcrypto, string? Workbook)>();
			foreach (var file in Encrypted.Files)
			{
				var path = Path.Combine(files, file.File);
				if (!File.Exists(path))
				{
					throw new InvalidOperationException($"{path} is missing: run the command that makes it first.");
				}

				var name = file.File.Replace('/', '_');
				string? poi = null;
				if (!file.IsXls)
				{
					var poiPlaintext = Path.Combine(plaintexts, name + ".poi");
					poi = Ok(PoiProducer.Decrypt(java, jdk, path, file.Password, poiPlaintext), "POI", file.File)[1];
					poiPlaintexts[file.File] = poi;
				}

				var msoffcryptoPlaintext = Path.Combine(plaintexts, name + ".msoffcrypto");
				var msoffcrypto = Program.Output(venv, "-I", Path.Combine(python, "encrypted.py"), "decrypt", path, file.Password, msoffcryptoPlaintext).Trim();
				string? workbook = null;
				if (file.IsXls)
				{
					// msoffcrypto-tool is an .xls's only oracle: it must decrypt it.
					var parts = Ok(msoffcrypto, "msoffcrypto-tool", file.File);
					msoffcrypto = parts[1];
					workbook = parts[2];
				}
				else if (msoffcrypto.StartsWith("ok ", StringComparison.Ordinal))
				{
					msoffcrypto = msoffcrypto.Split(' ')[2];
				}

				records.Add((file, Downloads.Sha256(File.ReadAllBytes(path)), poi, msoffcrypto, workbook));
				Console.WriteLine($"  {file.File}: {poi ?? workbook}");
			}

			foreach (var (file, _, poi, _, _) in records)
			{
				var expected = file.Relation switch
				{
					TwinRelation.Bytes => Downloads.Sha256(File.ReadAllBytes(Path.Combine(files, file.Twin!))),
					TwinRelation.Streams => poiPlaintexts[file.Twin!],
					_ => poi,
				};
				if (poi != expected)
				{
					throw new InvalidOperationException($"{file.File} decrypts to {poi}, not to {file.Twin}'s {(file.Relation == TwinRelation.Bytes ? "bytes" : "plaintext")}, {expected}.");
				}
			}

			Privacy.Check(plaintexts);
			var target = Path.Combine(files, Record);
			File.WriteAllBytes(target, Json(files, records));
			Console.WriteLine($"  {target}");
		}
		finally
		{
			Directory.Delete(temp, true);
		}
	}

	/// <summary>
	/// The files and SHA-256s the record says were checked, for <see cref="Privacy.Check"/>; none when there is no record.
	/// </summary>
	/// <param name="files">The corpus folder.</param>
	/// <returns>Each file, relative to the corpus folder, and its SHA-256.</returns>
	public static HashSet<(string File, string Sha256)> Checked(string files)
	{
		var path = Path.Combine(files, Record);
		var result = new HashSet<(string, string)>();
		if (!File.Exists(path))
		{
			return result;
		}

		using var document = JsonDocument.Parse(File.ReadAllBytes(path));
		foreach (var file in document.RootElement.GetProperty("files").EnumerateArray())
		{
			if (file.GetProperty("privacy").GetString() == "checked")
			{
				result.Add((file.GetProperty("file").GetString()!, file.GetProperty("sha256").GetString()!));
			}
		}

		return result;
	}

	/// <summary>An oracle's line, which must be <c>ok</c>, as its fields.</summary>
	/// <param name="line">The line.</param>
	/// <param name="oracle">The oracle, for the message.</param>
	/// <param name="file">The file, for the message.</param>
	/// <returns><c>ok</c>, the length, the SHA-256 and anything after.</returns>
	/// <exception cref="InvalidOperationException">The oracle didn't decrypt the file.</exception>
	private static string[] Ok(string line, string oracle, string file)
	{
		var parts = line.Split(' ');

		return parts[0] == "ok" ? [.. parts.Skip(1)] : throw new InvalidOperationException($"{oracle} doesn't decrypt {file}: {line}");
	}

	/// <summary>The record as indented JSON.</summary>
	/// <param name="files">The corpus folder.</param>
	/// <param name="records">Each file's hashes.</param>
	/// <returns>The JSON's UTF-8.</returns>
	private static byte[] Json(string files, List<(EncryptedFile File, string Sha256, string? Poi, string Msoffcrypto, string? Workbook)> records)
	{
		using var stream = new MemoryStream();
		using (var json = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
		{
			json.WriteStartObject();
			json.WriteString("poi", "Apache POI 6.0.0");
			json.WriteString("msoffcrypto", "msoffcrypto-tool 6.1.0");
			json.WriteStartArray("files");
			foreach (var (file, sha256, poi, msoffcrypto, workbook) in records)
			{
				json.WriteStartObject();
				json.WriteString("file", file.File);
				json.WriteString("sha256", sha256);
				json.WriteString("producer", file.Producer);
				json.WriteString("encryption", file.Encryption);
				json.WriteString("password", file.Password);
				if (file.WritePassword is not null)
				{
					json.WriteString("writePassword", file.WritePassword);
				}

				if (file.OpensWithout)
				{
					json.WriteBoolean("opensWithout", true);
				}

				if (file.Twin is not null)
				{
					json.WriteString("twin", file.Twin);
					json.WriteString("twinSha256", Downloads.Sha256(File.ReadAllBytes(Path.Combine(files, file.Twin))));
					json.WriteString("relation", file.Relation!.Value.ToString().ToLowerInvariant());
				}

				if (poi is not null)
				{
					json.WriteString("plaintext", poi);
				}

				json.WriteString("msoffcrypto", msoffcrypto);
				if (workbook is not null)
				{
					json.WriteString("workbook", workbook);
				}

				json.WriteString("privacy", "checked");
				json.WriteEndObject();
			}

			json.WriteEndArray();
			json.WriteEndObject();
		}

		return stream.ToArray();
	}
}
