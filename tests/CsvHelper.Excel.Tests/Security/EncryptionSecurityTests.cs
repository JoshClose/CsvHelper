using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Crypto;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// Encrypted workbooks against hostile files (Phase 10's "Limits"): the spin's bound refused before any hashing, a spin
/// at the bound canceled, a DOCTYPE and entities in the descriptor refused, <c>EncryptionInfo</c> held under
/// <see cref="ExcelReaderOptions.MaxPartSize"/>, nothing allocated from a size the package or an <c>.xls</c>'s
/// <c>FilePass</c> claims, a descriptor of many key encryptors read in linear time, and the password in no message,
/// whatever fails. The tests run alone (<see cref="TimedCollection"/>), so that the spins' times are their own.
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

	[Fact]
	public void ReadsAFilePassThatClaimsMoreThanTheStreamWithoutAllocatingFromIt()
	{
		// An .xls's FilePass claiming 65,535 bytes where its stream holds 30 after its header (Phase 10's step 14, the plan's
		// recommendation 13): the open reads the 30, as it does when the claim is 30, and both name the same cut; neither
		// allocates the claim. Each open's allocation is the smaller of two, as the other allocation tests take it.
		long Open(int claim)
		{
			byte[] stream = [.. Biff.XlsBook.Record(0x0809, Biff.XlsBook.Bof(5)), 0x2F, 0, (byte)claim, (byte)(claim >> 8), 1, 0, 1, 0, 1, 0, .. new byte[24]];
			var bytes = new TestCompoundFile().Add("Workbook", stream).ToArray();
			var least = long.MaxValue;
			for (var i = 0; i < 2; i++)
			{
				var before = Allocated();
				var e = Assert.Throws<InvalidDataException>(() => ExcelWorkbook.Open(new MemoryStream(bytes)));
				least = Math.Min(least, Allocated() - before);
				Assert.Equal("The workbook's FilePass is damaged: it is cut short: it has 30 bytes, fewer than the 54 of binary RC4's version, salt, verifier and verifier's hash.", e.Message);
			}

			return least;
		}

		var claimed = Open(65_535);
		var held = Open(30);
#if NET
		Assert.True(Math.Abs(claimed - held) < 4096, $"claiming 65,535 bytes allocates {claimed} bytes, and claiming the 30 there {held}");
#endif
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
