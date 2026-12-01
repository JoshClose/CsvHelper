using System.Buffers.Binary;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Crypto;

namespace CsvHelper.Excel.Tests.Encryptor;

/// <summary>
/// The test encryptor's <c>.xls</c> half (<see cref="TestEncryptor.EncryptWorkbook"/>, Phase 10's step 8): the producers'
/// encrypted <c>Workbook</c> streams made again, byte for byte, from their plain twins' streams and the material read back
/// from them, as step 7 made the packages again (the plan's recommendation 26); each corpus stream made again from its own
/// plaintext, which msoffcrypto-tool's hash pins; and the files it makes, which the library decrypts.
/// </summary>
public class XlsEncryptorTests
{
	public static TheoryData<string> DecryptedFiles()
	{
		var data = new TheoryData<string>();
		foreach (var file in EncryptedFiles.DecryptedXls)
		{
			data.Add(file.File);
		}

		return data;
	}

	public static TheoryData<string> Knobs => new()
	{
		"Excel's",
		"POI's",
		"binary RC4",
		"48 bits",
		"56 bits",
		"64 bits",
		"72 bits",
		"80 bits",
		"88 bits",
		"96 bits",
		"104 bits",
		"112 bits",
		"120 bits",
		"version 2.2",
		"version 3.2",
		"fDocProps clear",
		"seed 7",
	};

	[Theory]
	[InlineData("encrypted/poi-cryptoapi.xls", "poi/hssf.xls")]
	[InlineData("encrypted/poi-rc4.xls", "poi/hssf.xls")]
	[InlineData("encrypted/libreoffice.xls", "libreoffice/typed.xls")]
	public async Task MakesTheProducersStreamsAgainFromTheirTwins(string file, string twin)
	{
		// The twin's stream, the file's salt and verifier: every byte of the encrypted stream, its FilePass too.
		var entry = EncryptedFiles.Of(file);
		var stream = await XlsWorkbooks.ReadAsync(file, false);
		var made = Preset(stream).With(TestEncryptor.RecoverXls(stream, entry.Password)).EncryptWorkbook(await XlsWorkbooks.ReadAsync(twin, false), entry.Password);
		Assert.Equal(stream, made);
	}

	[Fact]
	public async Task MakesExcelsStreamAgainFromItsTwinButItsUninitializedBytes()
	{
		// Excel's twin is the workbook saved again: its two chart text records' bytes 28 and 29 differ (lane K's compare), and
		// so do those bytes alone of the encrypted stream, 204 bytes on (the FilePass's record).
		var entry = EncryptedFiles.Of("encrypted/excel.xls");
		var stream = await XlsWorkbooks.ReadAsync(entry.File, false);
		var made = TestEncryptor.ExcelXls.With(TestEncryptor.RecoverXls(stream, entry.Password)).EncryptWorkbook(await XlsWorkbooks.ReadAsync("excel/basic.xls", false), entry.Password);
		Assert.Equal(stream.Length, made.Length);
		Assert.Equal(
			[52790 + 204 + 4 + 28, 52790 + 204 + 4 + 29, 52938 + 204 + 4 + 28, 52938 + 204 + 4 + 29],
			Enumerable.Range(0, stream.Length).Where(i => stream[i] != made[i]));
	}

	[Theory]
	[MemberData(nameof(DecryptedFiles))]
	public async Task MakesEachStreamAgainFromItsOwnPlaintext(string file)
	{
		// The encryptor's own decryption, pinned by msoffcrypto-tool's hash, then its encryption of what that gives. The
		// bodies' encryption here is the decryption's XOR again, so it adds nothing to that hash: what this shows is each
		// FilePass made again byte for byte (Excel's four files without a twin among them, probe B's in its place after a
		// WriteProtect), and the offsets moved out and back. The twins' reproductions above are the encryption's own check.
		var entry = EncryptedFiles.Of(file);
		var stream = await XlsWorkbooks.ReadAsync(file, false);
		var decrypted = TestEncryptor.DecryptWorkbook(stream, entry.Password);
		Assert.Equal(entry.Workbook, EncryptedFiles.Sha256(XlsWorkbooks.Blanked(decrypted)));
		var plain = TestEncryptor.RemoveFilePass(decrypted);
		Assert.Equal(stream.Length - XlsWorkbooks.FilePassBody(stream).Length - 4, plain.Length);
		Assert.Equal(stream, Preset(stream).With(TestEncryptor.RecoverXls(stream, entry.Password)).EncryptWorkbook(plain, entry.Password));
	}

	[Theory]
	[MemberData(nameof(Knobs))]
	public async Task MakesStreamsTheLibraryDecrypts(string knob)
	{
		var plain = await XlsWorkbooks.ReadAsync("excel/basic.xls", false);
		var encryptor = Encryptor(knob);
		var encrypted = encryptor.EncryptWorkbook(plain, "secret");
		Assert.NotEqual(plain.Length, encrypted.Length);
		Assert.Equal(encrypted, encryptor.EncryptWorkbook(plain, "secret"));

		var filePass = XlsWorkbooks.FilePassBody(encrypted);
		using (var decryptor = XlsEncryption.Unlock(filePass, "secret"))
		{
			Assert.Equal(plain, XlsWorkbooks.Plain(XlsWorkbooks.Decrypt(encrypted, decryptor)));
		}

		Assert.True(Assert.Throws<ExcelPasswordException>(() => XlsEncryption.Unlock(filePass, "wrong")).PasswordGiven);
		Assert.Equal(encryptor.Kind == TestEncryptor.EncryptionKind.Rc4 ? 128 : encryptor.KeyBits, XlsEncryption.Parse(filePass).KeyBits);
	}

	[Fact]
	public async Task MakesFilesTheLibraryOpensAsCompoundFiles()
	{
		// A whole .xls, its Workbook in a compound file of each producer's layout, the other streams as given.
		var plain = await XlsWorkbooks.ReadAsync("excel/basic.xls", false);
		var summary = Compounds.Pattern(4096, 3);
		foreach (var encryptor in new[] { TestEncryptor.ExcelXls, TestEncryptor.PoiXls, TestEncryptor.LibreOfficeXls })
		{
			var bytes = encryptor.EncryptXls(plain, "secret", (Compounds.SummaryInformation, summary));
			foreach (var async in new[] { false, true })
			{
				using var file = await Compounds.OpenAsync(bytes, async);
				var stream = await Compounds.ReadAsync(file, "Workbook", async);
				Assert.Equal(encryptor.EncryptWorkbook(plain, "secret"), stream);
				Assert.Equal(summary, await Compounds.ReadAsync(file, Compounds.SummaryInformation, async));
				using var decryptor = XlsEncryption.Unlock(XlsWorkbooks.FilePassBody(stream), "secret");
				Assert.Equal(plain, XlsWorkbooks.Plain(XlsWorkbooks.Decrypt(stream, decryptor)));
			}
		}
	}

	[Fact]
	public async Task ReadsAWorkbookInThreeExtents()
	{
		// Decision 45's last quirk, a Workbook in 3 extents (an Excel file in POI's test data): POI's layout, a FAT sector
		// every 128 sectors, splits a stream of more than 128 sectors.
		var plain = XlsWorkbooks.Build(Enumerable.Range(0, 70).Select(i => ((ushort)0x00FC, Compounds.Pattern(2000, i))).ToArray());
		var encryptor = TestEncryptor.PoiXls;
		var built = encryptor.Container().Add("Workbook", encryptor.EncryptWorkbook(plain, "secret")).Build();
		var sectors = built.Sectors["Workbook"];
		Assert.Equal(3, 1 + sectors.Zip(sectors.Skip(1), (a, b) => b - a).Count(step => step != 1));
		foreach (var async in new[] { false, true })
		{
			var stream = await XlsWorkbooks.ReadAsync(built.Bytes, async);
			using var decryptor = XlsEncryption.Unlock(XlsWorkbooks.FilePassBody(stream), "secret");
			Assert.Equal(plain, XlsWorkbooks.Plain(XlsWorkbooks.Decrypt(stream, decryptor)));
		}
	}

	[Fact]
	public void ReadsFilesOfRandomPasswordsAndKinds()
	{
		var random = new Random(12);
		var plain = XlsWorkbooks.Build(Enumerable.Range(0, 20).Select(i => ((ushort)(0x0100 + i), Compounds.Pattern(random.Next(0, 3000), i))).ToArray());
		for (var i = 0; i < 40; i++)
		{
			// 1 to 255 characters of the Basic Multilingual Plane, none a surrogate, or a pair now and then.
			var password = new string(Enumerable.Range(0, random.Next(1, 256)).Select(_ => (char)random.Next(0x20, 0xD800)).ToArray());
			if (i % 5 == 0)
			{
				password += (char)0xD83D + "" + (char)0xDE00;
			}

			var encryptor = random.Next(3) switch
			{
				0 => TestEncryptor.LibreOfficeXls,
				1 => TestEncryptor.PoiXls,
				_ => TestEncryptor.ExcelXls with { KeyBits = 40 + (8 * random.Next(0, 11)) },
			};
			var encrypted = (encryptor with { Seed = i }).EncryptWorkbook(plain, password);
			using var decryptor = XlsEncryption.Unlock(XlsWorkbooks.FilePassBody(encrypted), password);
			Assert.Equal(plain, XlsWorkbooks.Plain(XlsWorkbooks.Decrypt(encrypted, decryptor)));
		}
	}

	[Fact]
	public void LeavesTheClearRecordsClear()
	{
		// Each record [MS-XLS] 2.2.10 leaves clear, a sheet's BOF and its BoundSheet8, among records that are encrypted,
		// some of them long enough to cross a block's end. msoffcrypto-tool's decryption of this stream is a known answer
		// too (XlsKnownAnswerTests).
		var clear = XlsWorkbooks.ClearTypes;
		var plain = XlsWorkbooks.ClearRecordsStream();
		var encrypted = TestEncryptor.ExcelXls.EncryptWorkbook(plain, "secret");
		var mine = XlsWorkbooks.Records(encrypted);
		var theirs = XlsWorkbooks.Records(plain);
		Assert.Equal(theirs.Count + 1, mine.Count);
		foreach (var (a, b) in mine.Skip(2).Zip(theirs.Skip(1), (a, b) => (a, b)))
		{
			var body = encrypted.AsSpan(a.BodyOffset, a.Length).ToArray();
			var original = plain.AsSpan(b.BodyOffset, b.Length).ToArray();
			if (clear.Contains(a.Type) || (a.Type == 0x000A && a.Length == 0))
			{
				Assert.Equal(original, body);
			}
			else if (a.Type == XlsWorkbooks.BoundSheet)
			{
				// Its offset is moved past the FilePass, and stays clear; its other bytes are encrypted.
				Assert.Equal(BinaryPrimitives.ReadInt32LittleEndian(original) + 4 + XlsWorkbooks.FilePassBody(encrypted).Length, BinaryPrimitives.ReadInt32LittleEndian(body));
				Assert.NotEqual(original.Skip(4), body.Skip(4));
			}
			else
			{
				Assert.NotEqual(original, body);
			}
		}

		using var decryptor = XlsEncryption.Unlock(XlsWorkbooks.FilePassBody(encrypted), "secret");
		Assert.Equal(plain, XlsWorkbooks.Plain(XlsWorkbooks.Decrypt(encrypted, decryptor)));
	}

	[Fact]
	public async Task MovesTheStreamsOffsetsPastTheFilePass()
	{
		// After the FilePass, every offset still points where it did: each sheet's to its BOF, Index's to its DBCells, and
		// ExtSST's into the shared strings.
		var plain = await XlsWorkbooks.ReadAsync("excel/basic.xls", false);
		var decrypted = TestEncryptor.DecryptWorkbook(TestEncryptor.ExcelXls.EncryptWorkbook(plain, "secret"), "secret");
		var records = XlsWorkbooks.Records(decrypted);
		var types = records.ToDictionary(r => r.Offset, r => r.Type);
		int At(BiffRecord record, int offset) => BinaryPrimitives.ReadInt32LittleEndian(decrypted.AsSpan(record.BodyOffset + offset));
		var checkedOffsets = 0;
		foreach (var record in records)
		{
			switch (record.Type)
			{
				case XlsWorkbooks.BoundSheet:
					Assert.Equal(XlsWorkbooks.Bof, types[At(record, 0)]);
					checkedOffsets++;

					break;
				case XlsWorkbooks.Index:
					Assert.Equal(0x0055, types[At(record, 12)]);
					for (var at = 16; at + 4 <= record.Length; at += 4)
					{
						Assert.Equal(0x00D7, types[At(record, at)]);
						checkedOffsets++;
					}

					break;
				case XlsWorkbooks.ExtSst:
					for (var at = 2; at + 8 <= record.Length; at += 8)
					{
						var target = At(record, at);
						var holder = records.Last(r => r.Offset <= target);
						Assert.Contains(holder.Type, new ushort[] { 0x00FC, 0x003C });
						checkedOffsets++;
					}

					break;
			}
		}

		Assert.True(checkedOffsets > 20, $"{checkedOffsets} offsets");
		Assert.Equal(plain, TestEncryptor.RemoveFilePass(decrypted));
	}

	[Fact]
	public void MakesOnlyAnXlssStreamFromAnXlssKind()
	{
		Assert.Throws<InvalidOperationException>(() => TestEncryptor.Excel.EncryptWorkbook(XlsWorkbooks.Build(), "secret"));

		// RC4 CryptoAPI's keys are 40 to 128 bits in steps of 8: agile's default of 256, 0 and 44 are a misuse.
		foreach (var bits in new[] { 256, 0, 32, 44, 136 })
		{
			Assert.Throws<InvalidOperationException>(() => new TestEncryptor { Kind = TestEncryptor.EncryptionKind.Rc4CryptoApi, KeyBits = bits }.EncryptWorkbook(XlsWorkbooks.Build(), "secret"));
		}

		Assert.NotEmpty((TestEncryptor.LibreOfficeXls with { KeyBits = 256 }).EncryptWorkbook(XlsWorkbooks.Build(), "secret"));
		Assert.Throws<InvalidOperationException>(() => TestEncryptor.ExcelXls.EncryptStreams([1, 2, 3], "secret"));
		Assert.Throws<ArgumentException>(() => TestEncryptor.ExcelXls.EncryptWorkbook([0x0A, 0, 0, 0], "secret"));
	}

	/// <summary>
	/// The preset whose encryption is an encrypted stream's: its <c>FilePass</c>'s kind and key size, and its place, after a
	/// <c>WriteProtect</c> in Excel's save with a password to modify (session K1's probe B).
	/// </summary>
	/// <param name="stream">The encrypted stream.</param>
	/// <returns>The preset.</returns>
	private static TestEncryptor Preset(byte[] stream)
	{
		var encryption = XlsEncryption.Parse(XlsWorkbooks.FilePassBody(stream));
		var preset = !encryption.IsCryptoApi ? TestEncryptor.LibreOfficeXls : encryption.KeyBits == 40 ? TestEncryptor.PoiXls : TestEncryptor.ExcelXls;

		return preset with { FilePassAfterWriteProtect = XlsWorkbooks.FollowsWriteProtect(stream) };
	}

	/// <summary>The encryptor of a knob's name.</summary>
	/// <param name="knob">The knob.</param>
	/// <returns>The encryptor.</returns>
	private static TestEncryptor Encryptor(string knob) => knob switch
	{
		"Excel's" => TestEncryptor.ExcelXls,
		"POI's" => TestEncryptor.PoiXls,
		"binary RC4" => TestEncryptor.LibreOfficeXls,
		"version 2.2" => TestEncryptor.ExcelXls with { StandardMajor = 2 },
		"version 3.2" => TestEncryptor.ExcelXls with { StandardMajor = 3 },
		"fDocProps clear" => TestEncryptor.ExcelXls with { DocProps = false },
		"seed 7" => TestEncryptor.ExcelXls with { Seed = 7 },
		_ => TestEncryptor.ExcelXls with { KeyBits = int.Parse(knob.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture) },
	};
}
