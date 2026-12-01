using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using CsvHelper.Excel.Corpus;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Crypto;
using CsvHelper.Excel.Tests.Encryptor;
using CsvHelper.Excel.Tests.Xls;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// The corpus tool's code for Phase 10's session K1 that needs neither Excel nor Windows, which this project links
/// (<c>XlsStream.cs</c>, <c>FileSharingScrub.cs</c>, <c>CompoundExtents.cs</c> and <c>BuiltInNameCopies.cs</c>): the privacy
/// check's rule for an encrypted <c>.xls</c>, past a <c>WriteProtect</c>; the scrub of a <c>FileSharing</c> record's user
/// name through the RC4 difference, on files the test encryptor makes with a dummy name, which must give the bytes the
/// encryptor makes with the neutral name; a stream written over in its own sectors; and probe A's patched copies, which
/// the library reads as their bases.
/// </summary>
public class CorpusToolTests
{
	/// <summary>The dummy user's name the scrub's tests write: no one's.</summary>
	private const string DummyName = "Dummy Person";

	/// <summary>The scrub's file for msoffcrypto-tool's check by hand: when set, the folder its tests write their files to.</summary>
	private const string SaveVariable = "CSVHELPER_CORPUS_TOOL_SAVE";

	/// <summary><c>CodePage</c>, a record the tests' streams use as filler: it is encrypted, as every record but a few is.</summary>
	private const ushort Filler = 0x0042;

	/// <summary>Every <c>.xls</c> of the corpus, the display set's too: the producers' compound files and streams.</summary>
	public static TheoryData<string> XlsFiles => new(CorpusFiles.Files.Where(f => f.EndsWith(".xls", StringComparison.Ordinal)));

	/// <summary>Excel's own <c>.xls</c> files that aren't encrypted, which the tool's patch is for.</summary>
	public static TheoryData<string> ExcelXlsFiles => new(XlsWorkbookTests.Twins.Select(t => (string)t[0]!).Where(f => f.StartsWith("excel/", StringComparison.Ordinal) && f != "excel/hidden-norow.xls"));

	/// <summary>
	/// The scrub's cases: whether the name is stored as UTF-16, the encryption, whether a <c>WriteProtect</c> comes first,
	/// and whether the name lies across the 1,024-byte block where RC4 is keyed again.
	/// </summary>
	public static TheoryData<bool, string, bool, bool> ScrubCases => new()
	{
		{ false, "RC4 CryptoAPI", true, false },
		{ true, "RC4 CryptoAPI", true, false },
		{ false, "RC4 CryptoAPI", false, false },
		{ false, "binary RC4", true, false },
		{ true, "binary RC4", false, false },
		{ false, "RC4 CryptoAPI", true, true },
		{ true, "binary RC4", true, true },
	};

	[Theory]
	[InlineData(new ushort[] { XlsStream.FilePass }, true)]
	[InlineData(new ushort[] { XlsStream.WriteProtect, XlsStream.FilePass }, true)]
	[InlineData(new ushort[] { XlsStream.WriteProtect, Filler, XlsStream.FilePass }, true)]
	[InlineData(new ushort[] { Filler, XlsStream.WriteProtect, Filler, XlsStream.FilePass }, true)]
	[InlineData(new ushort[] { XlsStream.WriteProtect }, false)]
	[InlineData(new ushort[] { Filler, XlsStream.Eof, XlsStream.Bof, XlsStream.FilePass }, false)]
	[InlineData(new ushort[0], false)]
	public void TakesAStreamWithAFilePassInItsGlobalsAsEncrypted(ushort[] types, bool encrypted)
	{
		// The BOF first, then the records: a FilePass among the globals' records, before their EOF, after a WriteProtect too.
		var stream = XlsWorkbooks.Build([.. types.Select(t => (t, t == XlsStream.FilePass ? new byte[54] : t == XlsStream.Bof ? new byte[16] : t == Filler ? new byte[] { 0xB0, 0x04 } : []))]);

		Assert.Equal(encrypted, XlsStream.IsEncrypted(stream));
	}

	[Fact]
	public void TakesNoStreamWithoutItsBofForEncrypted()
	{
		var stream = XlsWorkbooks.Build((XlsStream.FilePass, new byte[54]));

		Assert.False(XlsStream.IsEncrypted(stream.Skip(20).ToArray()));
		Assert.False(XlsStream.IsEncrypted([]));
		Assert.False(XlsStream.IsEncrypted(stream.Take(3).ToArray()));
	}

	[Theory]
	[MemberData(nameof(XlsFiles))]
	public async Task ReadsEachStreamThroughItsSectorsAsTheLibraryDoes(string file)
	{
		// Every producer's layout: Excel's, LibreOffice's, POI's, Windows' 4,096-byte sectors, and the XOR file's mini stream.
		var bytes = File.ReadAllBytes(CorpusFiles.PathOf(file));
		var stream = CompoundExtents.Read(bytes, "Workbook");

		Assert.Equal(await XlsWorkbooks.ReadAsync(bytes, false), stream);
		Assert.Equal(Encrypted.Find(file) is not null, XlsStream.IsEncrypted(stream));
		Assert.Equal(bytes, CompoundExtents.Overwrite(bytes, "Workbook", stream));
	}

	[Theory]
	[InlineData(3, 9000, false, false)]
	[InlineData(3, 3000, false, false)]
	[InlineData(4, 9000, false, false)]
	[InlineData(4, 100, false, false)]
	[InlineData(3, 9000, true, false)]
	[InlineData(3, 200, true, false)]
	[InlineData(3, 9000, false, true)]
	[InlineData(3, 200, false, true)]
	public async Task WritesAStreamOverInItsOwnSectors(int version, int size, bool poiLayout, bool sizeHighBits)
	{
		// Regular sectors, or mini sectors in the root's stream; the other streams and every other byte stay. Version 3's
		// sizes are their low 32 bits.
		var layout = poiLayout ? new TestCompoundFile { DirectoryFirst = true, MinorVersion = 0x3B, Fat = TestCompoundFile.FatPlacement.Every128 } : new TestCompoundFile { Version = version, SizeHighBits = sizeHighBits };
		var file = layout.Add("Before", Compounds.Pattern(700, 1)).Add("Workbook", Compounds.Pattern(size, 2)).Add("After", Compounds.Pattern(5000, 3)).ToArray();
		var replacement = Compounds.Pattern(size, 4);
		var written = CompoundExtents.Overwrite(file, "workbook", replacement);

		Assert.Equal(file.Length, written.Length);
		using var compound = await Compounds.OpenAsync(written, false);
		Assert.Equal(replacement, await Compounds.ReadAsync(compound, "Workbook", false));
		Assert.Equal(Compounds.Pattern(700, 1), await Compounds.ReadAsync(compound, "Before", false));
		Assert.Equal(Compounds.Pattern(5000, 3), await Compounds.ReadAsync(compound, "After", false));
		var places = new HashSet<int>(CompoundExtents.Of(file, "Workbook").SelectMany(r => Enumerable.Range(r.Offset, r.Length)));
		Assert.All(Enumerable.Range(0, file.Length).Where(i => file[i] != written[i]), i => Assert.Contains(i, places));
		Assert.Equal(size, places.Count);
	}

	[Fact]
	public void RefusesToWriteAStreamOverWithAnotherSize()
	{
		var file = new TestCompoundFile().Add("Workbook", Compounds.Pattern(5000, 1)).ToArray();

		Assert.Throws<ArgumentException>(() => CompoundExtents.Overwrite(file, "Workbook", new byte[4999]));
		Assert.Throws<InvalidOperationException>(() => CompoundExtents.Of(file, "Book"));
		Assert.Throws<InvalidOperationException>(() => CompoundExtents.Of(new byte[1024], "Workbook"));
	}

	[Theory]
	[MemberData(nameof(ScrubCases))]
	public void ScrubsTheUserNameToTheBytesTheNeutralNameEncryptsTo(bool utf16, string encryption, bool writeProtect, bool acrossBlocks)
	{
		var encryptor = encryption == "binary RC4" ? TestEncryptor.LibreOfficeXls : TestEncryptor.ExcelXls;
		var name = utf16 ? DummyName + (char)0x263A : DummyName;
		var filler = acrossBlocks ? FillerAcross(encryptor, name, utf16, writeProtect) : 100;
		var dummy = Encrypt(encryptor, Plaintext(name, utf16, filler), writeProtect);
		var neutral = Encrypt(encryptor, Plaintext(FileSharingScrub.Neutral(name.Length), utf16, filler), writeProtect);
		var decrypted = Decrypt(dummy, writeProtect);
		Assert.Equal(writeProtect ? "BOF, WriteProtect, FilePass, InterfaceHdr, WriteAccess, CodePage, FileSharing, EOF" : "BOF, FilePass, InterfaceHdr, WriteAccess, CodePage, FileSharing, EOF", XlsStream.Describe(dummy, 10));
		Assert.Contains(name, Text(decrypted));
		var (offset, count, _) = FileSharingScrub.UserNames(decrypted).Single();
		Assert.Equal(acrossBlocks, offset / 1024 != (offset + count * (utf16 ? 2 : 1) - 1) / 1024);

		// The edit, with no key, makes what the encryptor makes with the neutral name, byte for byte.
		var (encrypted, plain, changed) = FileSharingScrub.Scrub(dummy, decrypted);
		Assert.Equal(neutral, encrypted);
		Assert.Equal(Decrypt(neutral, writeProtect), plain);
		Assert.Equal(Decrypt(encrypted, writeProtect), plain);
		Assert.Equal(name.Length * (utf16 ? 2 : 1), changed.Count);
		Assert.DoesNotContain(name, Text(plain));
		Assert.DoesNotContain(DummyName, Text(Decrypt(encrypted, writeProtect)));
		Assert.Equal(Enumerable.Range(0, dummy.Length).Where(i => dummy[i] != encrypted[i]), changed.Where(i => dummy[i] != encrypted[i]));

		// As msoffcrypto-tool decrypts it, its FilePass blanked to type 0.
		var blanked = XlsWorkbooks.Blanked(decrypted);
		Assert.Equal(neutral, FileSharingScrub.Scrub(dummy, blanked).Encrypted);

		// For msoffcrypto-tool's check by hand (lane K's light check): the file before and after, and the plaintexts expected.
		if (Environment.GetEnvironmentVariable(SaveVariable) is { Length: > 0 } folder && !utf16 && encryption == "RC4 CryptoAPI" && writeProtect && !acrossBlocks)
		{
			// A stream past the mini stream's 4,096 bytes, in regular sectors, which msoffcrypto-tool's writer needs.
			var large = Encrypt(encryptor, Plaintext(name, false, 6000), true);
			var largeDecrypted = Decrypt(large, true);
			var scrubbed = FileSharingScrub.Scrub(large, largeDecrypted);
			Directory.CreateDirectory(folder);
			File.WriteAllBytes(Path.Combine(folder, "scrub-dummy.xls"), Container(large));
			File.WriteAllBytes(Path.Combine(folder, "scrub-dummy.workbook"), XlsWorkbooks.Blanked(largeDecrypted));
			File.WriteAllBytes(Path.Combine(folder, "scrub-neutral.xls"), CompoundExtents.Overwrite(Container(large), "Workbook", scrubbed.Encrypted));
			File.WriteAllBytes(Path.Combine(folder, "scrub-neutral.workbook"), XlsWorkbooks.Blanked(scrubbed.Decrypted));
		}
	}

	[Fact]
	public void LeavesAStreamWithoutAUserNameAsItIs()
	{
		var plain = XlsWorkbooks.Build((XlsStream.FileSharing, [0, 0, 0x34, 0x12, 0, 0, 0]), (Filler, [0xB0, 0x04]));
		var encrypted = TestEncryptor.ExcelXls.EncryptWorkbook(plain, "secret");
		var (edited, decrypted, changed) = FileSharingScrub.Scrub(encrypted, TestEncryptor.DecryptWorkbook(encrypted, "secret"));

		Assert.Equal(encrypted, edited);
		Assert.Equal(TestEncryptor.DecryptWorkbook(encrypted, "secret"), decrypted);
		Assert.Empty(changed);
		Assert.Empty(FileSharingScrub.UserNames(decrypted));
	}

	[Fact]
	public void RefusesStreamsThatAreNotOneAnother()
	{
		var encrypted = Encrypt(TestEncryptor.ExcelXls, Plaintext(DummyName, false, 100), true);
		var decrypted = Decrypt(encrypted, true);
		var other = Decrypt(Encrypt(TestEncryptor.ExcelXls, Plaintext(DummyName, false, 101), true), true);
		var retyped = (byte[])decrypted.Clone();
		BinaryPrimitives.WriteUInt16LittleEndian(retyped.AsSpan(XlsStream.Records(retyped)[3].Offset), 0x00E2);

		Assert.Throws<InvalidOperationException>(() => FileSharingScrub.Scrub(encrypted, other));
		Assert.Throws<InvalidOperationException>(() => FileSharingScrub.Scrub(encrypted, retyped));
		Assert.Throws<InvalidOperationException>(() => FileSharingScrub.UserNames(XlsWorkbooks.Build((XlsStream.FileSharing, [0, 0, 0, 0, 9, 0, 0, (byte)'a']))));
	}

	[Theory]
	[InlineData(1, "C")]
	[InlineData(12, "CsvHelper.Ex")]
	[InlineData(22, FileSharingScrub.NeutralName)]
	[InlineData(25, FileSharingScrub.NeutralName + "   ")]
	public void MakesANeutralNameOfTheLength(int count, string neutral) => Assert.Equal(neutral, FileSharingScrub.Neutral(count));

	[Theory]
	[MemberData(nameof(ExcelXlsFiles))]
	public async Task MovesNoOffsetForNothingInserted(string file)
	{
		// Every offset of Excel's streams points where the tool's patch expects, and an empty insertion changes no byte.
		var stream = await XlsWorkbooks.ReadAsync(file, false);
		XlsStream.CheckOffsets(stream);

		foreach (var record in XlsStream.Records(stream).Where(r => r.Type is XlsStream.Lbl or XlsStream.Eof).Take(3))
		{
			Assert.Equal(stream, XlsStream.Insert(stream, record.Offset, []));
		}
	}

	[Fact]
	public async Task AddsEveryBuiltInCodeToAnXlsThatReadsAsItsBase()
	{
		// messy.xls: its names, a shared strings table, two sheets after the globals; the codes as Tables' own (itab 3).
		var stream = await XlsWorkbooks.ReadAsync("excel/messy.xls", false);
		var added = Enumerable.Range(0, 15).Select(c => (Name: ((char)c).ToString(), Scope: 3)).Concat([(Name: "Flagged_Name", Scope: 3), (Name: "Print_Area", Scope: 4)]).ToList();
		var patched = BuiltInNameCopies.PatchXls(stream, "Data", added);

		var before = BuiltInNameCopies.XlsNames(stream);
		var after = BuiltInNameCopies.XlsNames(patched);
		var source = before.Single(n => n.Name == "Data");
		Assert.Equal(before.Select(n => (n.Name, n.Flags, n.Scope)), after.Take(before.Count).Select(n => (n.Name, n.Flags, n.Scope)));
		Assert.Equal(added.Select(a => (a.Name, BuiltInNameCopies.XlsBuiltIn, a.Scope)), after.Skip(before.Count).Select(n => (n.Name, n.Flags, n.Scope)));
		Assert.All(after.Skip(before.Count), n => Assert.Equal(source.Formula, n.Formula));
		Assert.Equal(stream.Length + added.Sum(a => 4 + 15 + a.Name.Length + source.Formula.Length), patched.Length);
		XlsStream.CheckOffsets(patched);
		AssertOffsetsLand(patched);

		// The library opens it, and reads every sheet as the base's.
		using var plain = ExcelWorkbook.Open(CorpusFiles.PathOf("excel/messy.xls"));
		using var copy = ExcelWorkbook.Open(new MemoryStream(Container(patched)));
		Assert.Equal(await EncryptedFiles.ReadSheetsAsync(plain, false), await EncryptedFiles.ReadSheetsAsync(copy, false));
	}

	[Fact]
	public void RefusesAPatchWithoutItsSourceName()
	{
		var stream = XlsWorkbooks.Build((Filler, [0xB0, 0x04]));

		Assert.Throws<InvalidOperationException>(() => BuiltInNameCopies.PatchXls(stream, "Simple", [("A", 1)]));
	}

	[Fact]
	public async Task AddsEveryBuiltInTextToAnXlsbThatReadsAsItsBase()
	{
		// messy.xlsb: the 14 texts as Tables' own (its 0-based index 2), each with Data's formula and comment.
		var package = File.ReadAllBytes(CorpusFiles.PathOf("excel/messy.xlsb"));
		var texts = BuiltInNameCopies.Texts.Select(t => (Name: t, Scope: 2u)).ToList();
		var patched = BuiltInNameCopies.PatchPackage(package, part => BuiltInNameCopies.PatchXlsb(part, "Data", texts));

		var before = BuiltInNameCopies.XlsbNames(BuiltInNameCopies.ReadPart(package, BuiltInNameCopies.XlsbWorkbookPart));
		var after = BuiltInNameCopies.XlsbNames(BuiltInNameCopies.ReadPart(patched, BuiltInNameCopies.XlsbWorkbookPart));
		var source = before.Single(n => n.Name == "Data");
		Assert.Equal(before.Select(n => (n.Name, n.Flags, n.Scope)), after.Take(before.Count).Select(n => (n.Name, n.Flags, n.Scope)));
		Assert.Equal(texts.Select(t => (t.Name, BuiltInNameCopies.XlsbBuiltIn, t.Scope)), after.Skip(before.Count).Select(n => (n.Name, n.Flags, n.Scope)));
		Assert.All(after.Skip(before.Count), n => Assert.Equal(source.After, n.After));

		// Every other entry's bytes, in order.
		using (var original = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read))
		using (var copy = new ZipArchive(new MemoryStream(patched), ZipArchiveMode.Read))
		{
			Assert.Equal(original.Entries.Select(e => e.FullName), copy.Entries.Select(e => e.FullName));
			foreach (var entry in original.Entries.Where(e => e.FullName != BuiltInNameCopies.XlsbWorkbookPart))
			{
				Assert.Equal(BuiltInNameCopies.ReadPart(package, entry.FullName), BuiltInNameCopies.ReadPart(patched, entry.FullName));
			}
		}

		using var plain = ExcelWorkbook.Open(CorpusFiles.PathOf("excel/messy.xlsb"));
		using var workbook = ExcelWorkbook.Open(new MemoryStream(patched));
		Assert.Equal(await EncryptedFiles.ReadSheetsAsync(plain, false), await EncryptedFiles.ReadSheetsAsync(workbook, false));
	}

	/// <summary>
	/// Checks, by the tests' own walk of the records, that a stream's offsets land where Excel's do: each
	/// <c>BoundSheet8</c>'s <c>lbPlyPos</c> at a <c>BOF</c>, each <c>Index</c>'s <c>rgibRw</c> at a <c>DBCell</c>, and each
	/// <c>ExtSST</c> string's <c>ib</c>, less its <c>cbOffset</c>, at the <c>SST</c> or a <c>Continue</c>; each kind at least once.
	/// </summary>
	/// <param name="stream">The stream.</param>
	private static void AssertOffsetsLand(byte[] stream)
	{
		var records = XlsWorkbooks.Records(stream);
		var starts = records.ToDictionary(r => r.Offset, r => r.Type);
		var landed = new HashSet<ushort>();
		foreach (var record in records)
		{
			var body = stream.AsSpan(record.BodyOffset, record.Length);
			switch (record.Type)
			{
				case XlsWorkbooks.BoundSheet:
					Assert.Equal(XlsWorkbooks.Bof, starts[(int)BinaryPrimitives.ReadUInt32LittleEndian(body)]);

					break;
				case XlsWorkbooks.Index:
					for (var at = 16; at + 4 <= record.Length; at += 4)
					{
						Assert.Equal((ushort)0x00D7, starts[(int)BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(at))]);
					}

					break;
				case XlsWorkbooks.ExtSst:
					for (var at = 2; at + 8 <= record.Length; at += 8)
					{
						var target = (int)BinaryPrimitives.ReadUInt32LittleEndian(body.Slice(at)) - BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(at + 4));
						Assert.Contains(starts[target], new ushort[] { 0x00FC, 0x003C });
					}

					break;
				default:
					continue;
			}

			landed.Add(record.Type);
		}

		Assert.True(landed.SetEquals([XlsWorkbooks.BoundSheet, XlsWorkbooks.Index, XlsWorkbooks.ExtSst]), $"Only {landed.Count} kinds of offsets were met.");
	}

	/// <summary>
	/// A plain <c>Workbook</c> stream as a workbook with a password to modify begins: <c>WriteProtect</c>, the interface's
	/// header, <c>WriteAccess</c> (as Excel writes it without personal information, spaces), a filler, and a
	/// <c>FileSharing</c> record with a user's name; <c>BOF</c> first and <c>EOF</c> last.
	/// </summary>
	/// <param name="name">The user's name.</param>
	/// <param name="utf16">Whether the name is stored as UTF-16.</param>
	/// <param name="filler">The filler's bytes, which place the name in the stream.</param>
	/// <returns>The stream.</returns>
	private static byte[] Plaintext(string name, bool utf16, int filler)
	{
		var characters = utf16 ? Encoding.Unicode.GetBytes(name) : name.Select(c => (byte)c).ToArray();
		byte[] fileSharing = [1, 0, 0x34, 0x12, .. BitConverter.GetBytes((ushort)name.Length), (byte)(utf16 ? 1 : 0), .. characters];
		byte[] writeAccess = [2, 0, 0, .. Enumerable.Repeat((byte)' ', 109)];

		return XlsWorkbooks.Build((XlsStream.WriteProtect, []), (0x00E1, [0xB0, 0x04]), (0x005C, writeAccess), (Filler, Compounds.Pattern(filler, 5)), (XlsStream.FileSharing, fileSharing));
	}

	/// <summary>The filler that puts a name across the stream's offset 1,024: half its bytes before, half after.</summary>
	/// <param name="encryptor">The encryptor.</param>
	/// <param name="name">The name.</param>
	/// <param name="utf16">Whether it is stored as UTF-16.</param>
	/// <param name="writeProtect">Whether a <c>WriteProtect</c> comes first.</param>
	/// <returns>The filler's bytes.</returns>
	private static int FillerAcross(TestEncryptor encryptor, string name, bool utf16, bool writeProtect)
	{
		var (offset, count, _) = FileSharingScrub.UserNames(Decrypt(Encrypt(encryptor, Plaintext(name, utf16, 100), writeProtect), writeProtect)).Single();

		return 100 + 1024 - count * (utf16 ? 2 : 1) / 2 - offset;
	}

	/// <summary>
	/// A plain stream encrypted by the test encryptor, which puts its <c>FilePass</c> right after the <c>BOF</c>: then, when
	/// the stream has a password to modify, the <c>FilePass</c> moved after the <c>WriteProtect</c>, as Excel writes it.
	/// A <c>WriteProtect</c> has no body, so every encrypted byte keeps its offset, and its key stream.
	/// </summary>
	/// <param name="encryptor">The encryptor.</param>
	/// <param name="plain">The plain stream: <c>BOF</c>, <c>WriteProtect</c>, and the rest.</param>
	/// <param name="writeProtect">Whether the <c>WriteProtect</c> stays, before the <c>FilePass</c>; else it is taken out first.</param>
	/// <returns>The encrypted stream.</returns>
	private static byte[] Encrypt(TestEncryptor encryptor, byte[] plain, bool writeProtect)
	{
		var bof = XlsStream.Records(plain)[0];
		var rest = plain.Skip(bof.Body + bof.Length + 4).ToArray();
		var stream = encryptor.EncryptWorkbook([.. plain.Take(bof.Body + bof.Length), .. writeProtect ? plain.Skip(bof.Body + bof.Length).Take(4) : [], .. rest], "secret");

		return writeProtect ? Swap(stream) : stream;
	}

	/// <summary>An encrypted stream decrypted by the test encryptor, its <c>FilePass</c> moved back to where it reads it first.</summary>
	/// <param name="encrypted">The stream.</param>
	/// <param name="writeProtect">Whether a <c>WriteProtect</c> comes before the <c>FilePass</c>.</param>
	/// <returns>The decrypted stream, its records where the encrypted stream has them.</returns>
	private static byte[] Decrypt(byte[] encrypted, bool writeProtect) =>
		writeProtect ? Swap(TestEncryptor.DecryptWorkbook(Swap(encrypted), "secret")) : TestEncryptor.DecryptWorkbook(encrypted, "secret");

	/// <summary>A stream with its second and third records swapped: the <c>FilePass</c> and the <c>WriteProtect</c>.</summary>
	/// <param name="stream">The stream.</param>
	/// <returns>The new stream.</returns>
	private static byte[] Swap(byte[] stream)
	{
		var records = XlsStream.Records(stream);
		var (second, third) = (records[1], records[2]);
		var output = (byte[])stream.Clone();
		stream.AsSpan(third.Offset, 4 + third.Length).CopyTo(output.AsSpan(second.Offset));
		stream.AsSpan(second.Offset, 4 + second.Length).CopyTo(output.AsSpan(second.Offset + 4 + third.Length));

		return output;
	}

	/// <summary>A stream's bytes as Latin-1 and as UTF-16 at either byte alignment, for a search of a name each way.</summary>
	/// <param name="stream">The stream.</param>
	/// <returns>The text.</returns>
	private static string Text(byte[] stream) =>
		new string(stream.Select(b => (char)b).ToArray()) + "|" + Encoding.Unicode.GetString(stream) + "|" + Encoding.Unicode.GetString(stream, 1, stream.Length - 1);

	/// <summary>A compound file of a <c>Workbook</c> stream, in the test layout.</summary>
	/// <param name="stream">The stream.</param>
	/// <returns>The file's bytes.</returns>
	private static byte[] Container(byte[] stream) => new TestCompoundFile().Add("Workbook", stream).ToArray();
}
