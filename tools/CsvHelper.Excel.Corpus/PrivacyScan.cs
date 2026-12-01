using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// The privacy check's search, apart from where its texts come from (<see cref="Privacy"/> reads the user's, the machine's
/// and Office's names): a file's parts (a zip's entries, or a compound file's bytes and each of its streams, read whole so
/// that a text across sectors that aren't adjacent is seen), each decoded as UTF-8, Latin-1, Windows-1252 and UTF-16 at
/// both alignments, and each decoding searched as it is and with its XML character references and JSON <c>\u</c> escapes
/// undone. The tests link this file, so it reads no file and needs nothing of Windows.
/// </summary>
internal static class PrivacyScan
{
	/// <summary>What a hit of a text is said to be: never the text itself.</summary>
	public const string NameFound = "a user's, the machine's or Office's name or company, or the profile folder";

	/// <summary>A compound file's first 8 bytes.</summary>
	private static readonly byte[] CompoundSignature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

	/// <summary>Latin-1, each byte its character.</summary>
	private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);

	/// <summary>Windows-1252, whose bytes 0x80 to 0x9F are letters and marks (<c>Š</c>, <c>Œ</c>, <c>ž</c>) where Latin-1 has controls.</summary>
	private static readonly Encoding Windows1252 = CodePage(1252);

	/// <summary>An email address.</summary>
	private static readonly Regex Email = new(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}", RegexOptions.CultureInvariant);

	/// <summary>An XML character reference (decimal or hexadecimal), an XML predefined entity, or a JSON <c>\u</c> escape.</summary>
	private static readonly Regex Escape = new(@"&#[xX](?<hex>[0-9A-Fa-f]{1,6});|&#(?<dec>[0-9]{1,7});|&(?<entity>amp|lt|gt|quot|apos);|\\u(?<json>[0-9A-Fa-f]{4})", RegexOptions.CultureInvariant);

	/// <summary>The texts the check looks for: each of 3 characters or more, once whatever its case.</summary>
	/// <param name="texts">The user's and the machine's names, the profile folder, and Office's names and companies.</param>
	/// <returns>The needles.</returns>
	public static List<string> Needles(IEnumerable<string?> texts) =>
		[.. texts.OfType<string>().Select(t => t.Trim()).Where(t => t.Length >= 3).Distinct(StringComparer.OrdinalIgnoreCase)];

	/// <summary>
	/// What a file's part holds that the check looks for, without the text found: <see cref="NameFound"/>, or an email address
	/// and its length, or <see langword="null"/>.
	/// </summary>
	/// <param name="bytes">The bytes: a whole file, a zip's entry, or a compound file's stream.</param>
	/// <param name="needles">The texts to look for (<see cref="Needles"/>).</param>
	/// <returns>The finding, or <see langword="null"/> when there is none.</returns>
	public static string? Find(byte[] bytes, IReadOnlyList<string> needles)
	{
		foreach (var decoded in Decodings(bytes))
		{
			var unescaped = Unescape(decoded);
			foreach (var text in ReferenceEquals(unescaped, decoded) ? new[] { decoded } : [decoded, unescaped])
			{
				if (needles.Any(n => text.IndexOf(n, StringComparison.OrdinalIgnoreCase) >= 0))
				{
					return NameFound;
				}

				if (Email.Matches(text).Cast<Match>().FirstOrDefault(m => !IsReserved(m.Value)) is { } match)
				{
					return "an email address (" + match.Value.Length + " characters)";
				}
			}
		}

		return null;
	}

	/// <summary>
	/// The parts of a file the check reads: a zip's entries; or the whole of another file, and when it is a compound file each
	/// of its streams too, read from its sectors in order (<see cref="CompoundExtents.Streams"/>).
	/// </summary>
	/// <param name="bytes">The file's bytes.</param>
	/// <returns>Each part's name (empty for the whole file) and bytes.</returns>
	/// <exception cref="InvalidOperationException">A compound file's streams can't be read.</exception>
	public static IEnumerable<(string Part, byte[] Bytes)> Contents(byte[] bytes)
	{
		if (bytes.Length >= 4 && bytes[0] == 'P' && bytes[1] == 'K')
		{
			using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
			foreach (var entry in zip.Entries)
			{
				using var stream = entry.Open();
				var part = new MemoryStream();
				stream.CopyTo(part);

				yield return (entry.FullName, part.ToArray());
			}

			yield break;
		}

		yield return ("", bytes);
		if (bytes.Length >= CompoundSignature.Length && bytes.AsSpan(0, CompoundSignature.Length).SequenceEqual(CompoundSignature))
		{
			foreach (var (name, stream) in CompoundExtents.Streams(bytes))
			{
				yield return ("stream " + name, stream);
			}
		}
	}

	/// <summary>Checks that the check has an Office user name to look for (R4 of K1's review): Excel writes it in what it saves.</summary>
	/// <param name="names">Office's user names known: the registry's and Excel's.</param>
	/// <exception cref="InvalidOperationException">None is known.</exception>
	public static void RequireOfficeName(IReadOnlyCollection<string> names)
	{
		if (!names.Any(n => n.Trim().Length > 0))
		{
			throw new InvalidOperationException(
				"No Office user name is known, from the registry or from Excel, so the privacy check couldn't find it in what Excel saves: set one in Office, or don't save with Excel.");
		}
	}

	/// <summary>A text with its XML character references, XML predefined entities and JSON <c>\u</c> escapes undone.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The text unescaped, or the same string when it has none.</returns>
	public static string Unescape(string text) => text.IndexOf('&') < 0 && text.IndexOf("\\u", StringComparison.Ordinal) < 0 ? text : Escape.Replace(text, Unescaped);

	/// <summary>The ways a part's strings can be stored.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The bytes decoded each way.</returns>
	private static IEnumerable<string> Decodings(byte[] bytes)
	{
		yield return Encoding.UTF8.GetString(bytes);
		yield return Latin1.GetString(bytes);
		yield return Windows1252.GetString(bytes);
		yield return Encoding.Unicode.GetString(bytes);

		if (bytes.Length > 1)
		{
			yield return Encoding.Unicode.GetString(bytes, 1, bytes.Length - 1);
		}
	}

	/// <summary>One escape's text: its character, or itself when it names none.</summary>
	/// <param name="match">The escape.</param>
	/// <returns>The text.</returns>
	private static string Unescaped(Match match)
	{
		if (match.Groups["entity"].Success)
		{
			return match.Groups["entity"].Value switch
			{
				"amp" => "&",
				"lt" => "<",
				"gt" => ">",
				"quot" => "\"",
				_ => "'",
			};
		}

		if (match.Groups["json"].Success)
		{
			return ((char)int.Parse(match.Groups["json"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToString();
		}

		var code = match.Groups["hex"].Success
			? int.Parse(match.Groups["hex"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture)
			: int.Parse(match.Groups["dec"].Value, CultureInfo.InvariantCulture);

		return code is >= 0 and <= 0x10FFFF and not (>= 0xD800 and <= 0xDFFF) ? char.ConvertFromUtf32(code) : match.Value;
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

	/// <summary>A code page, its provider registered first on .NET, where the framework has only Latin-1, ASCII and Unicode.</summary>
	/// <param name="codePage">The code page.</param>
	/// <returns>The encoding.</returns>
	private static Encoding CodePage(int codePage)
	{
#if NET
		Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
#endif

		return Encoding.GetEncoding(codePage);
	}
}
