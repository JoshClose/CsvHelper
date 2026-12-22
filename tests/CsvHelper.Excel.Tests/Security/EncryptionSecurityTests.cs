using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Crypto;
using CsvHelper.Excel.Tests.Encryptor;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// Encrypted workbooks against hostile files (Phase 10's "Limits"): the spin's bound refused before any hashing, a spin
/// at the bound canceled, a DOCTYPE and entities in the descriptor refused (the bound and the DOCTYPE by the
/// synchronous and the asynchronous open alike), <c>EncryptionInfo</c> held under
/// <see cref="ExcelReaderOptions.MaxPartSize"/>, nothing allocated from a size the package or an <c>.xls</c>'s
/// <c>FilePass</c> claims, a descriptor of many key encryptors read in linear time, 100,000 <c>WriteProtect</c>s read
/// as the records they are (step 18p), and the password in no message, whatever fails, through the packages' opens and
/// the binary formats' opens, reads and conversions alike. The tests run alone (<see cref="TimedCollection"/>), so that
/// the spins' times are their own.
/// </summary>
[Collection(TimedCollection.Name)]
public class EncryptionSecurityTests
{
	/// <summary>Excel's encrypted workbook.</summary>
	private const string Excel = "excel/encrypted.xlsx";

	[Fact]
	public async Task RefusesASpinPastTheBoundBeforeHashing()
	{
		// 10,000,001 iterations of SHA-512 would take seconds; the descriptor's check takes none of them.
		var bytes = await EncryptedFiles.WithDescriptorAsync(Excel, x => AgileEncryptionTests.Set(x, "p:encryptedKey", "spinCount", "10000001"));
		var options = new ExcelReaderOptions { Password = "secret" };
		Assert.Throws<InvalidDataException>(() => ExcelWorkbook.Open(new MemoryStream(bytes), options));

		var watch = Stopwatch.StartNew();
		var e = Assert.Throws<InvalidDataException>(() => ExcelWorkbook.Open(new MemoryStream(bytes), options));
		watch.Stop();

		Assert.Contains("spinCount is 10000001", e.Message);
		// The design's 50 ms, with room for a loaded machine: the spin alone is about 2 s on .NET 10 and longer on net48.
		Assert.True(watch.ElapsedMilliseconds < 500, $"{watch.ElapsedMilliseconds} ms");

		// The asynchronous open refuses it alike, before any hashing too: the same type and the same message, in the same
		// time once its code is compiled (Phase 10's summary: the bound was tested on the synchronous open alone).
		await Assert.ThrowsAsync<InvalidDataException>(async () => _ = await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), options));
		watch.Restart();
		var asynchronous = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), options));
		watch.Stop();

		Assert.Equal(e.Message, asynchronous.Message);
		Assert.True(watch.ElapsedMilliseconds < 500, $"asynchronously: {watch.ElapsedMilliseconds} ms");
	}

	[Fact]
	public async Task CancelsASpinAtTheBound()
	{
		// A spin of 10,000,000 is allowed, and an async open's token cancels it within the 1,024 iterations between checks.
		// The time counts from the cancel itself, stamped as the timer fires: on CI's four cores, with the three targets'
		// suites at once, a timer's callback waited seconds for a thread of the pool (CI's run 46509539383: 7.9 s).
		var bytes = await EncryptedFiles.WithDescriptorAsync(Excel, x => AgileEncryptionTests.Set(x, "p:encryptedKey", "spinCount", "10000000"));
		using var cancellation = new CancellationTokenSource();
		var watch = Stopwatch.StartNew();
		var canceled = -1L;
		using var timer = new Timer(_ =>
		{
			Volatile.Write(ref canceled, watch.Elapsed.Ticks);
			cancellation.Cancel();
		}, null, 100, Timeout.Infinite);

		await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => _ = await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), new ExcelReaderOptions { Password = "secret" }, cancellationToken: cancellation.Token));
		watch.Stop();

		// The design's 100 ms after the cancel, with room for a loaded machine.
		var at = Volatile.Read(ref canceled);
		Assert.True(at >= 0, "canceled before the timer fired");
		var after = watch.Elapsed - TimeSpan.FromTicks(at);
		Assert.True(after < TimeSpan.FromSeconds(1), $"{after.TotalMilliseconds:F0} ms after the cancel, which came at {TimeSpan.FromTicks(at).TotalMilliseconds:F0} ms");
	}

	[Theory]
	[InlineData("<!DOCTYPE e [<!ENTITY a \"aaaaaaaaaa\"><!ENTITY b \"&a;&a;&a;&a;&a;&a;&a;&a;&a;&a;\"><!ENTITY c \"&b;&b;&b;&b;&b;&b;&b;&b;&b;&b;\">]>")]
	[InlineData("<!DOCTYPE encryption SYSTEM \"file:///c:/windows/win.ini\">")]
	public async Task RefusesADoctypeInTheDescriptor(string doctype)
	{
		var bytes = await EncryptedFiles.WithDescriptorAsync(Excel, x => x.Replace("<encryption ", doctype + "<encryption "));

		var e = Assert.Throws<InvalidDataException>(() => ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = "secret" }));

		Assert.EndsWith("it has a DOCTYPE, which Office Open XML parts must not have.", e.Message);

		// The asynchronous open refuses it alike: the same type and the same message (Phase 10's summary: a DOCTYPE was
		// refused on the synchronous open alone).
		var asynchronous = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), new ExcelReaderOptions { Password = "secret" }));
		Assert.Equal(e.Message, asynchronous.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task HoldsEncryptionInfoUnderTheLimit(bool async)
	{
		// Excel's descriptor padded with white space to an EncryptionInfo of 6,000 bytes, in a compound file whose directory
		// is 512: past a limit of 5,999, it isn't read.
		var (info, package) = await EncryptedFiles.StreamsAsync(Excel);
		var descriptor = EncryptedFiles.Descriptor(info);
		var padded = descriptor.Replace("<keyData ", new string(' ', 6000 - info.Length) + "<keyData ");
		var bytes = EncryptedFiles.Pack(EncryptedFiles.WithDescriptor(info, padded), package);
		var options = new ExcelReaderOptions { Password = "secret", MaxPartSize = 5999 };

		var e = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), options) : ExcelWorkbook.Open(new MemoryStream(bytes), options));

		Assert.Equal("The compound file's EncryptionInfo stream is larger than ExcelReaderOptions.MaxPartSize (5999 bytes): it has 6000 bytes.", e.Message);
		using var workbook = ExcelWorkbook.Open(new MemoryStream(bytes), options with { MaxPartSize = 6000 });
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FailsAClaimedSizeWithoutAllocatingFromIt(bool async)
	{
		// A package that claims 2^62 bytes, and 2^64 - 1: its ciphertext is 17,440, so its size is refused before any spin.
		var (info, package) = await EncryptedFiles.StreamsAsync(Excel);
		foreach (var claim in new[] { (1UL << 62) + 0x7FFFFFFF, ulong.MaxValue })
		{
			BinaryPrimitives.WriteUInt64LittleEndian(package, claim);
			var bytes = EncryptedFiles.Pack(info, package);
			var before = Allocated();
			var e = await Assert.ThrowsAsync<InvalidDataException>(() => EncryptedFiles.DecryptAsync(bytes, "secret", async));
			var allocated = Allocated() - before;

			Assert.StartsWith($"The workbook's encrypted package is cut short: its size is {claim} bytes", e.Message);
#if NET
			// The compound file's structures, the descriptor and its parse: not the claim.
			Assert.True(allocated < 512 * 1024, $"{claim}: {allocated} bytes");
#endif
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FailsAnEncryptionInfoThatClaimsMoreThanTheFileWithoutAllocatingFromIt(bool async)
	{
		// Its directory entry claims 200,000,000 bytes, under MaxPartSize: its chain is walked for that size, and found
		// short, before the bytes are allocated.
		var (info, package) = await EncryptedFiles.StreamsAsync(Excel);
		var built = new Compound.TestCompoundFile().Add("EncryptionInfo", info).Add("EncryptedPackage", package).Build();
		BinaryPrimitives.WriteUInt64LittleEndian(built.Bytes.AsSpan(built.EntryOffset(built.Ids["EncryptionInfo"]) + 0x78), 200_000_000);
		var before = Allocated();

		var e = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async
			? await ExcelWorkbook.OpenAsync(new MemoryStream(built.Bytes), new ExcelReaderOptions { Password = "secret" })
			: ExcelWorkbook.Open(new MemoryStream(built.Bytes), new ExcelReaderOptions { Password = "secret" }));
		var allocated = Allocated() - before;

		Assert.StartsWith("The compound file's stream EncryptionInfo is damaged: its size of 200000000 bytes needs ", e.Message);
#if NET
		Assert.True(allocated < 512 * 1024, $"{allocated} bytes");
#endif
	}

	[Fact]
	public async Task ReadsADescriptorOfManyKeyEncryptorsInLinearTime()
	{
		// 100,000 certificates' key encryptors before the password's: each is skipped as it is read.
		var certificates = new StringBuilder();
		for (var i = 0; i < 100_000; i++)
		{
			certificates.Append("<keyEncryptor uri=\"http://schemas.microsoft.com/office/2006/keyEncryptor/certificate\"><c:encryptedKey encryptedKeyValue=\"AA==\"/></keyEncryptor>");
		}

		var bytes = await EncryptedFiles.WithDescriptorAsync(Excel, x => x.Replace("<keyEncryptors>", "<keyEncryptors>" + certificates));
		var watch = Stopwatch.StartNew();

		using var workbook = ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = "secret" });

		Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAFilePassThatClaimsMoreThanTheStreamWithoutAllocatingFromIt(bool async)
	{
		// An .xls's FilePass claiming 65,535 bytes where its stream holds 30 after its header (Phase 10's step 14, the plan's
		// recommendation 13): the open reads the 30, as it does when the claim is 30, and both name the same cut; neither
		// allocates the claim, and the open stays under 512 KB, sync and async (step 18p, recommendation 42). Each open's
		// allocation is the smaller of two, as the other allocation tests take it.
		async Task<long> Open(int claim)
		{
			byte[] stream = [.. Biff.XlsBook.Record(0x0809, Biff.XlsBook.Bof(5)), 0x2F, 0, (byte)claim, (byte)(claim >> 8), 1, 0, 1, 0, 1, 0, .. new byte[24]];
			var bytes = new TestCompoundFile().Add("Workbook", stream).ToArray();
			var least = long.MaxValue;
			for (var i = 0; i < 2; i++)
			{
				var before = Allocated();
				var e = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes)) : ExcelWorkbook.Open(new MemoryStream(bytes)));
				least = Math.Min(least, Allocated() - before);
				Assert.Equal("The workbook's FilePass is damaged: it is cut short: it has 30 bytes, fewer than the 54 of binary RC4's version, salt, verifier and verifier's hash.", e.Message);
			}

			return least;
		}

		var claimed = await Open(65_535);
		var held = await Open(30);
#if NET
		Assert.True(claimed < 512 * 1024, $"claiming 65,535 bytes allocates {claimed} bytes");
		Assert.True(Math.Abs(claimed - held) < 4096, $"claiming 65,535 bytes allocates {claimed} bytes, and claiming the 30 there {held}");
#endif
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAHundredThousandWriteProtectsAsTheRecordsTheyAre(bool async)
	{
		// 100,000 WriteProtects after the globals' BOF (step 18p, recommendation 42), as no producer writes them: the sniff
		// and the reader look past one for a FilePass, so a plain stream reads as it does without them, and an encrypted one,
		// its FilePass after them, is the records' damage at the FilePass; each within the time limit and under 512 KB more
		// than the stream's own bytes.
		const int Count = 100_000;
		var plain = await XlsWorkbooks.ReadAsync("excel/basic.xls", false);
		var expected = await ContainerFuzz.OutcomeAsync(new TestCompoundFile().Add("Workbook", plain).ToArray(), ContainerFuzz.Options(null), async);
		var many = TestEncryptor.AddWriteProtect(plain, Count);
		var bytes = new TestCompoundFile().Add("Workbook", many).ToArray();
		var watch = Stopwatch.StartNew();
		var before = Allocated();
		using (var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes)) : ExcelWorkbook.Open(new MemoryStream(bytes)))
		{
			Assert.Equal(ExcelFileFormat.Xls, workbook.Format);
		}

		var allocated = Allocated() - before;
		Assert.Equal(expected.Text, (await ContainerFuzz.OutcomeAsync(bytes, ContainerFuzz.Options(null), async)).Text);
		Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
#if NET
		Assert.True(allocated < plain.Length + (512 * 1024), $"{allocated} bytes");
#endif

		var encrypted = (TestEncryptor.ExcelXls with { FilePassAfterWriteProtect = true }).EncryptWorkbook(TestEncryptor.AddWriteProtect(plain), "secret");
		var filePass = XlsWorkbooks.Records(encrypted)[2];
		var at = filePass.Offset + ((Count - 1) * 4);
		var stream = new TestCompoundFile().Add("Workbook", [.. encrypted.Take(filePass.Offset), .. new byte[(Count - 1) * 4].Select((_, i) => i % 4 == 0 ? (byte)0x86 : (byte)0), .. encrypted.Skip(filePass.Offset)]).ToArray();
		watch.Restart();
		before = Allocated();
		var e = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async
			? await ExcelWorkbook.OpenAsync(new MemoryStream(stream), new ExcelReaderOptions { Password = "secret" })
			: ExcelWorkbook.Open(new MemoryStream(stream), new ExcelReaderOptions { Password = "secret" }));
		allocated = Allocated() - before;
		Assert.Equal($"The records of the Workbook stream can't be read at byte {at}: its FilePass is not right after the globals' BOF (or a WriteProtect after it), where an encrypted workbook's is.", e.Message);
		Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"{watch.Elapsed}");
#if NET
		Assert.True(allocated < 512 * 1024, $"{allocated} bytes");
#endif

		// Without a password too: the open takes no encryption it doesn't find where the rule puts it, so it asks for none.
		var none = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(stream)) : ExcelWorkbook.Open(new MemoryStream(stream)));
		Assert.Equal(e.Message, none.Message);
	}

	[Fact]
	public async Task NeverPutsThePasswordInAMessage()
	{
		// Every way an encrypted open fails, with a password that would show: none of the exceptions, nor their inner
		// exceptions and data, holds it. The binary formats' too (Phase 10's step 14): an encrypted .xlsb, an encrypted
		// .xls of each kind, one with a password to modify too (its FilePass after a WriteProtect), its FilePass damaged, and
		// XOR obfuscation.
		const string Password = "Pw-4f9c2-SHOWS";
		var (info, package) = await EncryptedFiles.StreamsAsync(Excel);
		var flipped = (byte[])package.Clone();
		flipped[100] ^= 1;
		var xls = await XlsWorkbooks.ReadAsync("encrypted/excel.xls", false);
		var filePass = XlsWorkbooks.Records(xls)[1];
		var damaged = (byte[])xls.Clone();
		damaged[filePass.BodyOffset + 13] = 0x7F;
		var files = new List<byte[]>
		{
			File.ReadAllBytes(Corpus.CorpusFiles.PathOf(Excel)),
			File.ReadAllBytes(Corpus.CorpusFiles.PathOf("encrypted/poi-standard-aes128.xlsx")),
			File.ReadAllBytes(Corpus.CorpusFiles.PathOf("encrypted/poi-agile-3des.xlsx")),
			EncryptedFiles.Pack(info, flipped),
			EncryptedFiles.Pack(info, package.Take(100).ToArray()),
			await EncryptedFiles.WithDescriptorAsync(Excel, x => AgileEncryptionTests.Set(x, "keyData", "keyBits", "7")),
			await EncryptedFiles.WithDescriptorAsync(Excel, x => x.Replace("<encryption ", "<!DOCTYPE x><encryption ")),
			File.ReadAllBytes(Corpus.CorpusFiles.PathOf("encrypted/excel.xlsb")),
			File.ReadAllBytes(Corpus.CorpusFiles.PathOf("encrypted/excel.xls")),
			File.ReadAllBytes(Corpus.CorpusFiles.PathOf("encrypted/libreoffice.xls")),
			File.ReadAllBytes(Corpus.CorpusFiles.PathOf("encrypted/excel-modify.xls")),
			File.ReadAllBytes(Corpus.CorpusFiles.PathOf("encrypted/xor-encryption-abc.xls")),
			new TestCompoundFile().Add("Workbook", damaged).ToArray(),
		};

		var messages = 0;
		foreach (var bytes in files)
		{
			foreach (var password in new[] { Password, Password + Password })
			{
				var e = Record.Exception(() => ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = password }));
				Assert.NotNull(e);
				for (var inner = e; inner is not null; inner = inner.InnerException)
				{
					Assert.DoesNotContain(Password, inner.ToString());
					Assert.DoesNotContain(Password, string.Concat(inner.Data.Values.Cast<object>()));
					messages++;
				}
			}
		}

		Assert.True(messages >= 26);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task NeverPutsThePasswordInABinaryWorkbooksMessage(bool async)
	{
		// The binary formats' opens and reads past the password (step 18p, recommendation 42): an .xls of each kind and an
		// .xlsb encrypted with a password that would show, each opened with it and read, or converted, where it fails after
		// the keys are made: the first sheet's records garbled, the stream cut inside an encrypted record of it, the
		// package's ciphertext flipped (failing its integrity check, or, without one, its zip at its first bytes), a sheet's
		// part damaged under the encryption; and with a wrong password that holds it, and none. Each damaged file opened with
		// its password fails somewhere, so that those paths' messages are seen (the review's R3); the last substream, a
		// chart's, which no read reads, wouldn't. No exception of the open, the reads or the conversion, nor their inner
		// exceptions and data, holds it.
		const string Password = "Pw-4f9c2-SHOWS";
		var xls = await XlsWorkbooks.ReadAsync("excel/basic.xls", false);
		var xlsb = File.ReadAllBytes(Corpus.CorpusFiles.PathOf("excel/binary.xlsb"));
		var files = new List<(string Name, byte[] Bytes, bool Damaged)>();
		foreach (var kind in EncryptedDifferentialTests.XlsKinds)
		{
			var encrypted = EncryptedDifferentialTests.Encryptor(kind).EncryptWorkbook(xls, Password);
			var globals = XlsWorkbooks.Records(encrypted)[1].BodyOffset + XlsWorkbooks.Records(encrypted)[1].Length + 40;
			// The first sheet, a worksheet (Data), which every read reads.
			var sheet = XlsWorkbooks.Records(encrypted).Where(r => r.Type == XlsWorkbooks.Bof).ElementAt(1).BodyOffset;
			var garbled = (byte[])encrypted.Clone();
			for (var at = sheet + 100; at < garbled.Length; at += 97)
			{
				garbled[at] ^= 0x5A;
			}

			files.Add(($"{kind}, its first sheet garbled", new TestCompoundFile().Add("Workbook", garbled).ToArray(), true));
			files.Add(($"{kind}, cut in a record", new TestCompoundFile().Add("Workbook", encrypted.AsSpan(0, sheet + 50).ToArray()).ToArray(), true));
			files.Add(($"{kind}, its globals garbled", new TestCompoundFile().Add("Workbook", [.. encrypted.Take(globals), .. encrypted.Skip(globals).Take(100).Select(b => (byte)(b ^ 0xA5)), .. encrypted.Skip(globals + 100)]).ToArray(), true));
		}

		var agile = TestEncryptor.Excel with { SpinCount = 1 };
		var (info, package) = agile.EncryptStreams(xlsb, Password);
		var flipped = (byte[])package.Clone();
		flipped[flipped.Length / 2] ^= 1;
		files.Add(("an .xlsb, its ciphertext flipped", EncryptedFiles.Pack(info, flipped), true));
		var (plainInfo, plainPackage) = (agile with { DataIntegrity = false }).EncryptStreams(xlsb, Password);
		plainPackage[8] ^= 1;
		files.Add(("an .xlsb without an integrity check, its first ciphertext byte flipped", EncryptedFiles.Pack(plainInfo, plainPackage), true));
		var damaged = (byte[])xlsb.Clone();
		var entry = Encoding.ASCII.GetBytes("xl/worksheets/sheet1.bin");
		var name = damaged.AsSpan().IndexOf(entry);
		for (var at = name + entry.Length + 20; at < name + entry.Length + 120; at++)
		{
			damaged[at] ^= 0x33;
		}

		files.Add(("an .xlsb, its sheet's part damaged", (agile with { DataIntegrity = false }).Encrypt(damaged, Password), true));
		files.Add(("an .xlsb", agile.Encrypt(xlsb, Password), false));
		files.Add(("an .xls", TestEncryptor.ExcelXls.EncryptXls(xls, Password), false));

		var messages = 0;
		var withPassword = 0;
		foreach (var (fileName, bytes, isDamaged) in files)
		{
			foreach (var password in new[] { Password, Password + "x", null })
			{
				var errors = new List<Exception>();
				try
				{
					var outcome = await ContainerFuzz.OutcomeAsync(bytes, ContainerFuzz.Options(password), async);
					Assert.DoesNotContain(Password, outcome.Text);
					using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes), ContainerFuzz.Options(password)) : ExcelWorkbook.Open(new MemoryStream(bytes), ContainerFuzz.Options(password));
					foreach (var sheet in workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
					{
						try
						{
							using var reader = await workbook.OpenReaderAsync(async, sheet, ContainerFuzz.Options(null));
							while (async ? await reader.ReadAsync() : reader.Read())
							{
							}
						}
						catch (Exception e)
						{
							errors.Add(e);
						}
					}
				}
				catch (Exception e)
				{
					errors.Add(e);
				}

				var csv = new ExcelToCsvOptions { Excel = ContainerFuzz.Options(password) };
				var conversion = await Record.ExceptionAsync(async () =>
				{
					if (async)
					{
						await ExcelConvert.ToCsvAsync(new MemoryStream(bytes), Stream.Null, csv);
					}
					else
					{
						ExcelConvert.ToCsv(new MemoryStream(bytes), Stream.Null, csv);
					}
				});
				if (conversion is not null)
				{
					errors.Add(conversion);
				}

				if (password == Password)
				{
					Assert.True(isDamaged == (errors.Count > 0), $"{fileName}, with its password: {(errors.Count > 0 ? errors[0].Message : "read")}");
					withPassword += errors.Count;
				}

				foreach (var error in errors)
				{
					for (var inner = error; inner is not null; inner = inner.InnerException)
					{
						Assert.True(!inner.ToString().Contains(Password), $"{fileName}, password {(password is null ? "none" : "given")}: {inner}");
						Assert.DoesNotContain(Password, string.Concat(inner.Data.Values.Cast<object>()));
						messages++;
					}
				}
			}
		}

		Assert.True(messages >= 60, $"{messages} messages");
		Assert.True(withPassword >= 15, $"{withPassword} exceptions with the password");
	}

	[Fact]
	public async Task FuzzersExpectAWorkbookThatNeedsItsPassword()
	{
		// The fuzzers' and the corpus sweeps' contract: an input ends in success or an expected exception. An encrypted
		// workbook without its password is one, though ExcelPasswordException is no InvalidDataException.
		var bytes = await EncryptedFiles.WithDescriptorAsync(Excel, x => x);

		var e = Record.Exception(() => ExcelWorkbook.Open(new MemoryStream(bytes)));

		Assert.IsType<ExcelPasswordException>(e);
		Assert.True(FuzzTests.IsExpected(e!));
	}

	/// <summary>The bytes this thread has allocated.</summary>
	/// <returns>The bytes.</returns>
	private static long Allocated()
	{
#if NET
		return GC.GetAllocatedBytesForCurrentThread();
#else
		return 0;
#endif
	}
}
