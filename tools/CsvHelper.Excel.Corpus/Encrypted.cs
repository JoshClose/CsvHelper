using System;
using System.Collections.Generic;
using System.Linq;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// The corpus's encrypted workbooks, defined once: who made each, how it is encrypted, its password, and the plain
/// workbook it reads as. The <c>decrypted</c> command writes this, with each plaintext's hashes, into
/// <c>excel-encrypted.json</c>, which the tests read; <c>oracle</c> and <c>exports</c> open each with its password.
/// </summary>
internal static class Encrypted
{
	/// <summary>The password of every encrypted workbook but those named otherwise.</summary>
	public const string Password = "secret";

	/// <summary>
	/// Excel's default password: Excel encrypts an <c>.xls</c> whose structure is protected with a password with it, and
	/// opens such a file without asking.
	/// </summary>
	public const string DefaultPassword = "VelvetSweatshop";

	/// <summary>The password of POI's XOR sample, <c>encrypted/xor-encryption-abc.xls</c>.</summary>
	public const string XorPassword = "abc";

	/// <summary>The password to modify of <c>encrypted/excel-modify.xls</c>, which has <see cref="Password"/> to open too.</summary>
	public const string ModifyPassword = "modify";

	/// <summary>A password with letters past ASCII and a supplementary character: <c>pässörd</c> and U+1F600.</summary>
	public static readonly string UnicodePassword = string.Concat("p", (char)0xE4, "ss", (char)0xF6, "rd", char.ConvertFromUtf32(0x1F600));

	/// <summary>The longest password Excel takes, 255 characters.</summary>
	public static readonly string LongPassword = new('a', 255);

	/// <summary>Excel 365, as the <c>excel</c>, <c>excel-binary</c> and <c>excel-encrypted</c> commands drive it.</summary>
	private const string Excel = "Excel 365";

	/// <summary>LibreOffice, as the <c>libreoffice-xls</c> command runs it.</summary>
	private const string LibreOffice = "LibreOffice 26.8.2.2";

	/// <summary>Apache POI, as the <c>poi-xls</c> command runs it.</summary>
	private const string Poi = "Apache POI 6.0.0";

	/// <summary>msoffcrypto-tool, as the <c>msoffcrypto</c> command runs it.</summary>
	private const string Msoffcrypto = "msoffcrypto-tool 6.1.0";

	/// <summary>Windows' structured storage, as the <c>windows</c> command calls it.</summary>
	private const string Windows = "Windows' StgCreateStorageEx";

	/// <summary>Excel's agile encryption: <c>EncryptionInfo</c> 4.4, AES-256 in CBC, SHA-512, 100,000 spins.</summary>
	private const string ExcelAgile = "agile, AES-256, SHA-512";

	/// <summary>Excel's encryption of an <c>.xls</c>: RC4 CryptoAPI 4.2, 128-bit keys, SHA-1.</summary>
	private const string ExcelRc4CryptoApi = "RC4 CryptoAPI, 128-bit";

	/// <summary>Every encrypted workbook of the corpus, in the order of their paths.</summary>
	public static IReadOnlyList<EncryptedFile> Files { get; } =
	[
		new("encrypted/excel-long.xls", Excel, ExcelRc4CryptoApi, LongPassword, null, null),
		new("encrypted/excel-long.xlsx", Excel, ExcelAgile, LongPassword, null, null),
		new("encrypted/excel-modify.xls", Excel, ExcelRc4CryptoApi, Password, null, null) { MayPrompt = true, WritePassword = ModifyPassword },
		new("encrypted/excel-unicode.xls", Excel, ExcelRc4CryptoApi, UnicodePassword, null, null),
		new("encrypted/excel-unicode.xlsx", Excel, ExcelAgile, UnicodePassword, null, null),
		new("encrypted/excel-velvet.xls", Excel, "binary RC4", DefaultPassword, null, null) { OpensWithout = true },
		new("encrypted/excel.xls", Excel, ExcelRc4CryptoApi, Password, "excel/basic.xls", TwinRelation.Records),
		new("encrypted/excel.xlsb", Excel, ExcelAgile, Password, "excel/basic.xlsx", TwinRelation.Cells),
		new("encrypted/libreoffice-chart.xls", LibreOffice, "binary RC4", Password, "libreoffice/basic.xls", TwinRelation.Cells),
		new("encrypted/libreoffice.xls", LibreOffice, "binary RC4", Password, "libreoffice/typed.xls", TwinRelation.Records),
		new("encrypted/libreoffice.xlsx", LibreOffice, "standard, AES-128, SHA-1", Password, "libreoffice/basic.xlsx", TwinRelation.Cells),
		new("encrypted/msoffcrypto.xlsx", Msoffcrypto, ExcelAgile, Password, "excel/basic.xlsx", TwinRelation.Bytes),
		new("encrypted/poi-agile-3des.xlsx", Poi, "agile, 3DES, SHA-1", Password, "excel/basic.xlsx", TwinRelation.Bytes) { MayPrompt = true },
		new("encrypted/poi-agile-aes128-sha1.xlsx", Poi, "agile, AES-128, SHA-1", Password, "excel/basic.xlsx", TwinRelation.Bytes),
		new("encrypted/poi-agile-aes192-sha256.xlsx", Poi, "agile, AES-192, SHA-256", Password, "excel/basic.xlsx", TwinRelation.Bytes),
		new("encrypted/poi-agile-aes256-sha384.xlsx", Poi, "agile, AES-256, SHA-384", Password, "excel/basic.xlsx", TwinRelation.Bytes),
		new("encrypted/poi-agile-cfb.xlsx", Poi, "agile, AES-128 in CFB, SHA-1", Password, "excel/basic.xlsx", TwinRelation.Bytes) { MayPrompt = true },
		new("encrypted/poi-agile-md5.xlsx", Poi, "agile, AES-128, MD5", Password, "excel/basic.xlsx", TwinRelation.Bytes) { MayPrompt = true },
		new("encrypted/poi-agile-rc2.xlsx", Poi, "agile, RC2, SHA-1", Password, "excel/basic.xlsx", TwinRelation.Bytes) { MayPrompt = true },
		new("encrypted/poi-cryptoapi.xls", Poi, "RC4 CryptoAPI, 40-bit", Password, "poi/hssf.xls", TwinRelation.Records),
		new("encrypted/poi-rc4.xls", Poi, "binary RC4", Password, "poi/hssf.xls", TwinRelation.Records),
		new("encrypted/poi-standard-aes128.xlsx", Poi, "standard, AES-128, SHA-1", Password, "excel/basic.xlsx", TwinRelation.Bytes),
		new("encrypted/poi-standard-aes256.xlsx", Poi, "standard, AES-256, SHA-1", Password, "excel/basic.xlsx", TwinRelation.Bytes),
		new("encrypted/poi-tiny-agile.xlsx", Poi, "agile, AES-256, SHA-512", Password, "poi/tiny.xlsx", TwinRelation.Bytes),
		new("encrypted/velvetsweatshop.xlsx", Msoffcrypto, ExcelAgile, DefaultPassword, "excel/basic.xlsx", TwinRelation.Bytes) { OpensWithout = true },
		new("encrypted/windows-v3.xlsx", Windows, ExcelAgile, Password, "excel/encrypted.xlsx", TwinRelation.Streams),
		new("encrypted/windows-v4.xlsx", Windows, ExcelAgile, Password, "excel/encrypted.xlsx", TwinRelation.Streams),
		new("encrypted/xor-encryption-abc.xls", "Apache POI's test data", "XOR obfuscation", XorPassword, null, null) { MayPrompt = true },
		new("excel/encrypted.xlsx", Excel, ExcelAgile, Password, "excel/basic.xlsx", TwinRelation.Cells),
	];

	/// <summary>The encrypted workbook at a path, or <see langword="null"/> when the corpus has none there.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>The workbook.</returns>
	public static EncryptedFile? Find(string file) => Files.FirstOrDefault(f => f.File == file);
}

/// <summary>An encrypted workbook of the corpus.</summary>
/// <param name="File">Its path, relative to the corpus folder.</param>
/// <param name="Producer">What wrote it.</param>
/// <param name="Encryption">How it is encrypted, as the checks of 2026-11-20 found it.</param>
/// <param name="Password">The password that opens it.</param>
/// <param name="Twin">The plain workbook it reads as, or <see langword="null"/> for one of its own content.</param>
/// <param name="Relation">How it relates to its twin, or <see langword="null"/> when it has none.</param>
internal sealed record EncryptedFile(string File, string Producer, string Encryption, string Password, string? Twin, TwinRelation? Relation)
{
	/// <summary>
	/// Whether Excel is asked to open it without a password too: the files of Excel's default password, which Excel opens
	/// so. The open could prompt, so it comes last, under a watchdog.
	/// </summary>
	public bool OpensWithout { get; init; }

	/// <summary>
	/// Whether Excel might prompt when it opens it with its password: kinds Excel 365 doesn't write and Excel had never
	/// opened before their first answers (2026-11-30), POI's algorithms that Excel may not decrypt and XOR obfuscation; and
	/// Excel's own save with a password to modify too (<c>encrypted/excel-modify.xls</c>, Phase 10's plan, recommendation
	/// 10). Its opens come last, each in an Excel of its own under a watchdog, and Excel isn't asked to export it. POI's
	/// 40-bit RC4 CryptoAPI file was one until Excel opened it without a prompt; CsvHelper.Excel reads it from step 14, so
	/// Excel exports it (recommendation 11).
	/// </summary>
	public bool MayPrompt { get; init; }

	/// <summary>Its password to modify, whose hash Excel writes in a <c>FileSharing</c> record; <see langword="null"/> when it has none.</summary>
	public string? WritePassword { get; init; }

	/// <summary>Whether it is an <c>.xls</c>, whose plaintext msoffcrypto-tool decrypts rather than POI.</summary>
	public bool IsXls => File.EndsWith(".xls", StringComparison.Ordinal);
}

/// <summary>How an encrypted workbook relates to its plain twin.</summary>
internal enum TwinRelation
{
	/// <summary>Its plaintext is the twin's bytes: the producer encrypted them.</summary>
	Bytes,

	/// <summary>It holds the twin's streams in another compound file's layout, so its plaintext is the twin's.</summary>
	Streams,

	/// <summary>
	/// Its decrypted <c>Workbook</c> stream has the twin's records, body for body, but <c>FilePass</c>, the offsets it
	/// shifts, and bytes the producer leaves uninitialized (<c>Formula.chn</c>, reserved bits of chart records): the
	/// producer saved the same workbook both ways.
	/// </summary>
	Records,

	/// <summary>
	/// It reads cell for cell as the twin: the producer saved the same content both ways, but its records or parts differ
	/// (another save's ids, or LibreOffice's chart records in <c>encrypted/libreoffice-chart.xls</c>, which it encrypts
	/// against the rule).
	/// </summary>
	Cells,
}
