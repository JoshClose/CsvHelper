using System.Buffers.Binary;
using System.Text;
using CsvHelper.Excel.Tests.Corpus;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// Standard encryption's header and verifier (<see cref="StandardEncryption"/>), over POI's AES-128 file (4.2) and
/// LibreOffice's (3.2) made again with their <c>EncryptionInfo</c> changed: Excel 2007's quirks read (a non-zero
/// <c>Reserved1</c>, a 164-byte header of a "(Prototype)" provider, a key size of 0), every field checked against the
/// stream's bytes before it is used, and the algorithms it doesn't decrypt named.
/// </summary>
public class StandardEncryptionTests
{
	/// <summary>POI's standard encryption of <c>excel/basic.xlsx</c>'s bytes: 4.2, AES-128, the password <c>secret</c>.</summary>
	private const string Poi = "encrypted/poi-standard-aes128.xlsx";

	/// <summary>Where <c>EncryptionHeader</c> starts in the stream: after the version, the flags and the header's size.</summary>
	private const int Header = 12;

	/// <summary>The start of every message of a damaged stream.</summary>
	private const string Damaged = "The workbook's EncryptionInfo is damaged: ";

	/// <summary>The end of every message of an algorithm standard encryption here doesn't decrypt.</summary>
	private const string NotDecrypted = " (standard encryption), which CsvHelper.Excel doesn't decrypt: it decrypts standard encryption's AES with SHA-1, as Excel 2007 and LibreOffice encrypt.";

	[Fact]
	public async Task ReadsThePoiAndLibreOfficeHeaders()
	{
		var (poi, _) = await EncryptedFiles.StreamsAsync(Poi);
		var (libreOffice, _) = await EncryptedFiles.StreamsAsync("encrypted/libreoffice.xlsx");

		// 4.2 and 3.2, fCryptoAPI and fAES, a header of 140 bytes naming the Enhanced provider.
		Assert.Equal(new byte[] { 4, 0, 2, 0, 0x24, 0, 0, 0, 140, 0, 0, 0 }, poi.Take(12).ToArray());
		Assert.Equal(new byte[] { 3, 0, 2, 0, 0x24, 0, 0, 0, 140, 0, 0, 0 }, libreOffice.Take(12).ToArray());
		Assert.Equal("Microsoft Enhanced RSA and AES Cryptographic Provider", StandardEncryption.TryReadProvider(poi));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsExcel2007sHeaders(bool async)
	{
		var (info, package) = await EncryptedFiles.StreamsAsync(Poi);
		var basic = File.ReadAllBytes(CorpusFiles.PathOf("excel/basic.xlsx"));

		// A Reserved1 Excel 2007 left set, and a key size of 0, the algorithm's: neither is read.
		var reserved = (byte[])info.Clone();
		BinaryPrimitives.WriteUInt32LittleEndian(reserved.AsSpan(Header + 24), 0x036A4F60);
		BinaryPrimitives.WriteUInt32LittleEndian(reserved.AsSpan(Header + 16), 0);
		Assert.Equal(basic, await EncryptedFiles.DecryptAsync(EncryptedFiles.Pack(reserved, package), "secret", async));

		// A 164-byte header: the provider's name with " (Prototype)" after it, as an Excel 2007 file has it.
		var prototype = WithProvider(info, "Microsoft Enhanced RSA and AES Cryptographic Provider (Prototype)");
		Assert.Equal(164, BinaryPrimitives.ReadInt32LittleEndian(prototype.AsSpan(8)));
		Assert.Equal(basic, await EncryptedFiles.DecryptAsync(EncryptedFiles.Pack(prototype, package), "secret", async));

		// An algorithm of 0 with fAES set: AES-128, as [MS-OFFCRYPTO] 2.3.2 allows.
		var zero = (byte[])info.Clone();
		BinaryPrimitives.WriteUInt32LittleEndian(zero.AsSpan(Header + 8), 0);
		Assert.Equal(basic, await EncryptedFiles.DecryptAsync(EncryptedFiles.Pack(zero, package), "secret", async));

		// No name at all: the header's fixed fields alone.
		Assert.Equal(basic, await EncryptedFiles.DecryptAsync(EncryptedFiles.Pack(WithProvider(info, null), package), "secret", async));
	}

	[Theory]
	[InlineData("a header shorter than its fields", Header - 4, 31u, "its header's size is 31 bytes, where the header has at least 32 and the stream 212 after the size.")]
	[InlineData("a header past the stream", Header - 4, 213u, "its header's size is 213 bytes, where the header has at least 32 and the stream 212 after the size.")]
	[InlineData("a header of 4 GB", Header - 4, 0xFFFFFFF0u, "its header's size is 4294967280 bytes, where the header has at least 32 and the stream 212 after the size.")]
	[InlineData("a salt of 17 bytes", Header + 140, 17u, "its verifier's salt size is 17, where it is always 16.")]
	[InlineData("a verifier hash of 16 bytes", Header + 140 + 36, 16u, "its verifier's hash size is 16, where SHA-1's is 20.")]
	[InlineData("a key size not the algorithm's", Header + 16, 192u, "its key size is 192 bits, where AES-128's is 128.")]
	public void RefusesADamagedHeader(string name, int offset, uint value, string message)
	{
		var (info, package) = EncryptedFiles.StreamsAsync(Poi).GetAwaiter().GetResult();
		BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(offset), value);

		var e = Assert.Throws<InvalidDataException>(() => ExcelWorkbook.Open(new MemoryStream(EncryptedFiles.Pack(info, package)), new ExcelReaderOptions { Password = "secret" }));

		Assert.True(Damaged + message == e.Message, $"{name}: {e.Message}");
	}

	[Theory]
	[InlineData(11)]
	[InlineData(12 + 140 + 71)]
	public async Task RefusesAStreamCutShort(int length)
	{
		var (info, package) = await EncryptedFiles.StreamsAsync(Poi);

		var e = Assert.Throws<InvalidDataException>(() => ExcelWorkbook.Open(new MemoryStream(EncryptedFiles.Pack(info.Take(length).ToArray(), package))));

		Assert.Equal(
			length == 11
				? Damaged + "it is cut short: it has 11 bytes, fewer than the 12 of its version, flags and header's size."
				: Damaged + "its verifier is cut short: it has 71 bytes, fewer than the 72 of AES's.",
			e.Message);
	}

	[Theory]
	[InlineData(0x6801u, 0x24u, 0x8004u, "RC4 (CryptoAPI)")]
	[InlineData(0u, 0x04u, 0x8004u, "RC4 (CryptoAPI)")]
	[InlineData(0x6602u, 0x24u, 0x8004u, "the algorithm 0x6602 (CryptoAPI)")]
	[InlineData(0x660Eu, 0x24u, 0x8003u, "AES-128 and the hash 0x8003")]
	[InlineData(0x6610u, 0x24u, 0x800Cu, "AES-256 and the hash 0x800C")]
	public async Task NamesWhatItDoesntDecrypt(uint algorithm, uint flags, uint hash, string named)
	{
		var (info, package) = await EncryptedFiles.StreamsAsync(Poi);
		BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(4), flags);
		BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(Header), flags);
		BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(Header + 8), algorithm);
		BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(Header + 12), hash);
		BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(Header + 16), 0);

		var e = Assert.Throws<NotSupportedException>(() => ExcelWorkbook.Open(new MemoryStream(EncryptedFiles.Pack(info, package)), new ExcelReaderOptions { Password = "secret" }));

		Assert.Equal("The workbook is encrypted with " + named + NotDecrypted, e.Message);
	}

	[Theory]
	[InlineData(4, 2, 0x34u)]
	[InlineData(3, 3, 0x24u)]
	[InlineData(4, 3, 0x34u)]
	public async Task NamesTheModuleOfExtensibleEncryption(ushort major, ushort minor, uint flags)
	{
		// fExternal, or version 3.3 or 4.3: a third-party module's encryption, named by its provider.
		var (info, package) = await EncryptedFiles.StreamsAsync(Poi);
		info = WithProvider(info, "Contoso\tCrypto " + new string('x', 300));
		BinaryPrimitives.WriteUInt16LittleEndian(info, major);
		BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(2), minor);
		BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(Header), flags);

		var e = Assert.Throws<NotSupportedException>(() => ExcelWorkbook.Open(new MemoryStream(EncryptedFiles.Pack(info, package))));

		Assert.Equal(
			"The workbook is encrypted by a third-party encryption module (Contoso\\x09Crypto " + new string('x', 49) + "...), which " +
			"CsvHelper.Excel doesn't decrypt: only the module's own software opens it.",
			e.Message);
	}

	/// <summary>An <c>EncryptionInfo</c> stream of standard encryption with another provider's name, its header's size changed to fit.</summary>
	/// <param name="info">The stream.</param>
	/// <param name="provider">The name, or <see langword="null"/> for none: the header's fixed fields alone.</param>
	/// <returns>The stream.</returns>
	private static byte[] WithProvider(byte[] info, string? provider)
	{
		var size = BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(8));
		var name = provider is null ? [] : Encoding.Unicode.GetBytes(provider + "\0");
		var result = new List<byte>(info.Take(Header + 32));
		result.AddRange(name);
		result.AddRange(info.Skip(Header + size));
		var bytes = result.ToArray();
		BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), 32 + name.Length);

		return bytes;
	}
}
