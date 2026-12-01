using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Replaces the user's name in an encrypted <c>.xls</c>'s <c>FileSharing</c> records (Phase 10's plan, recommendation 7):
/// Excel writes the saving user's name there (<c>stUNUsername</c>) when the workbook has a password to modify, even with
/// "remove personal information" set, and the record comes after the <c>FilePass</c>, so the file holds it encrypted. RC4
/// encrypts a byte by XOR with a key stream that depends only on the key and the byte's offset in the stream ([MS-XLS]
/// 2.2.10), so XOR with the old and the new plaintext bytes makes the ciphertext of the new ones, with no key: given the
/// stream's plaintext, which msoffcrypto-tool decrypts, the name becomes <see cref="Neutral"/>'s text of the same length,
/// in the same encoding, and nothing else changes. The tests link this file, so it reads no file and needs nothing of
/// Windows.
/// </summary>
internal static class FileSharingScrub
{
	/// <summary>The text a user's name becomes, cut to the name's length or followed by spaces to it.</summary>
	public const string NeutralName = "CsvHelper.Excel.Corpus";

	/// <summary>
	/// The places of the user's names in a decrypted stream's <c>FileSharing</c> records: each <c>stUNUsername</c>'s
	/// characters, after <c>fReadOnlyRec</c>, <c>wResPassNoPass</c>, its count and its flags ([MS-XLS] 2.4.118).
	/// </summary>
	/// <param name="decrypted">The decrypted <c>Workbook</c> stream.</param>
	/// <returns>Each name's offset, count of characters and whether it is UTF-16; a record with an empty name has none.</returns>
	/// <exception cref="InvalidOperationException">A record is too short for its name, or a record passes the stream's end.</exception>
	public static List<(int Offset, int Count, bool HighByte)> UserNames(byte[] decrypted)
	{
		var names = new List<(int, int, bool)>();
		foreach (var record in XlsStream.Records(decrypted).Where(r => r.Type == XlsStream.FileSharing))
		{
			if (record.Length < 6)
			{
				throw new InvalidOperationException($"The FileSharing record at {record.Offset} has {record.Length} bytes, too few for its user's name.");
			}

			var count = BinaryPrimitives.ReadUInt16LittleEndian(decrypted.AsSpan(record.Body + 4));
			if (count == 0)
			{
				// No name: a writer may leave out an empty string's flags.
				continue;
			}

			var highByte = record.Length > 6 && (decrypted[record.Body + 6] & 1) != 0;
			if (7 + (highByte ? 2 : 1) * count > record.Length)
			{
				throw new InvalidOperationException($"The FileSharing record at {record.Offset} has {record.Length} bytes, too few for its user's name of {count} characters.");
			}

			names.Add((record.Body + 7, count, highByte));
		}

		return names;
	}

	/// <summary>The text a name of a length becomes: <see cref="NeutralName"/> cut to it, or followed by spaces to it.</summary>
	/// <param name="count">The name's characters.</param>
	/// <returns>The text.</returns>
	public static string Neutral(int count) => count <= NeutralName.Length ? NeutralName.Substring(0, count) : NeutralName + new string(' ', count - NeutralName.Length);

	/// <summary>
	/// Replaces every <c>FileSharing</c> record's user's name: the ciphertext's bytes XOR the old and the new plaintext's,
	/// which needs no key. The two streams must have the same records, but that a decrypted <c>FilePass</c> may be blanked
	/// to type 0, as msoffcrypto-tool writes it.
	/// </summary>
	/// <param name="encrypted">The encrypted <c>Workbook</c> stream, as the file holds it.</param>
	/// <param name="decrypted">The same stream decrypted.</param>
	/// <returns>
	/// The encrypted stream with each name replaced, the decrypted stream it decrypts to, and the offsets of every byte that
	/// may change (a byte whose old and new plaintext are equal stays as it was).
	/// </returns>
	/// <exception cref="InvalidOperationException">The streams' records differ, or a <c>FileSharing</c> record is too short for its name.</exception>
	public static (byte[] Encrypted, byte[] Decrypted, List<int> Changed) Scrub(byte[] encrypted, byte[] decrypted)
	{
		var records = XlsStream.Records(encrypted);
		var plain = XlsStream.Records(decrypted);
		if (encrypted.Length != decrypted.Length || records.Count != plain.Count)
		{
			throw new InvalidOperationException($"The streams differ: {encrypted.Length} bytes in {records.Count} records encrypted, {decrypted.Length} in {plain.Count} decrypted.");
		}

		foreach (var (cipher, clear) in records.Zip(plain, (c, p) => (c, p)))
		{
			if (cipher.Offset != clear.Offset || cipher.Length != clear.Length || (cipher.Type != clear.Type && !(cipher.Type == XlsStream.FilePass && clear.Type == 0)))
			{
				throw new InvalidOperationException($"The streams' records differ at {cipher.Offset}: 0x{cipher.Type:X4} of {cipher.Length} bytes encrypted, 0x{clear.Type:X4} of {clear.Length} decrypted.");
			}
		}

		var newEncrypted = (byte[])encrypted.Clone();
		var newDecrypted = (byte[])decrypted.Clone();
		var changed = new List<int>();
		foreach (var (offset, count, highByte) in UserNames(decrypted))
		{
			var text = Neutral(count);
			var bytes = highByte ? Encoding.Unicode.GetBytes(text) : Encoding.ASCII.GetBytes(text);
			for (var i = 0; i < bytes.Length; i++)
			{
				var at = offset + i;
				newEncrypted[at] = (byte)(encrypted[at] ^ decrypted[at] ^ bytes[i]);
				newDecrypted[at] = bytes[i];
				changed.Add(at);
			}
		}

		return (newEncrypted, newDecrypted, changed);
	}
}
