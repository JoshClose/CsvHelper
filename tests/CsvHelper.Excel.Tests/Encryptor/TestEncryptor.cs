using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using CsvHelper.Excel.Tests.Compound;

namespace CsvHelper.Excel.Tests.Encryptor;

/// <summary>
/// The tests' encryptor of password-protected workbooks (Phase 10's steps 7 and 8, decision 21, the plan's
/// recommendation 26): a package, its bytes given, encrypted with agile or standard encryption ([MS-OFFCRYPTO] 2.3.4) into
/// a compound file of version 3 or 4, with the producers' layouts and descriptors as knobs and decision 45's quirks; and an
/// <c>.xls</c>'s <c>Workbook</c> stream encrypted with binary RC4 or RC4 CryptoAPI (2.3.5, 2.3.6). The tests make with it
/// what no committed file has (Excel for Mac's parameters, Excel 2007's standard files, sizes at every boundary, every key
/// size of RC4 CryptoAPI), and the benchmarks link it for their encrypted workbooks.
/// </summary>
/// <remarks>
/// <para>
/// <b>Only the BCL's cryptography</b> (<see cref="Aes"/>, <see cref="SHA1"/> to <see cref="SHA512"/>, <see cref="MD5"/>,
/// <see cref="HMAC"/>), never the library's <c>PasswordHash</c>, <c>BlockCipher</c> or <c>Rc4</c>, so that a mistake they
/// share can't hide: RC4, which the BCL hasn't, is a loop of its own here. The compound file is
/// <see cref="TestCompoundFile"/>'s. It is checked by making POI's, Excel's, LibreOffice's and msoffcrypto-tool's streams
/// again, byte for byte, from the material <see cref="Recover"/> and <see cref="RecoverXls"/> read back from their files.
/// </para>
/// <para>
/// <b>Randomness</b> is seeded (<see cref="Seed"/>): salts, keys, verifiers and random padding come from
/// <see cref="Random"/>, whose seeded sequence is the same on .NET and .NET Framework, unless the material is given.
/// </para>
/// <para>
/// <b>The <c>.xls</c> half</b> (<see cref="EncryptWorkbook"/>, step 8's): a <c>FilePass</c> inserted after the globals'
/// <c>BOF</c>, or after a <c>WriteProtect</c> there (<see cref="FilePassAfterWriteProtect"/>, step 14's), the stream's
/// offsets moved past it, and every record body after it encrypted by its offset in the stream, RC4 keyed again for each
/// 1,024-byte block, the clear records and the sheets' offsets left as they are ([MS-XLS] 2.2.10). It walks the stream's
/// record headers itself, as the library's reader isn't there to use.
/// </para>
/// </remarks>
internal sealed record TestEncryptor
{
	/// <summary>The password key encryptor's <c>uri</c>.</summary>
	public const string PasswordUri = "http://schemas.microsoft.com/office/2006/keyEncryptor/password";

	/// <summary>The bytes of a segment, each encrypted alone.</summary>
	public const int SegmentSize = 4096;

	/// <summary>The bytes of AES's block.</summary>
	private const int Block = 16;

	/// <summary>The descriptor's namespace.</summary>
	private const string EncryptionNamespace = "http://schemas.microsoft.com/office/2006/encryption";

	/// <summary>The certificate key encryptor's namespace, which Excel declares.</summary>
	private const string CertificateNamespace = "http://schemas.microsoft.com/office/2006/keyEncryptor/certificate";

	/// <summary>The XML declaration every producer writes.</summary>
	private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>";

	/// <summary>The bytes of a block of an <c>.xls</c>'s <c>Workbook</c> stream, each encrypted with its own RC4 key.</summary>
	private const int XlsBlock = 1024;

	/// <summary>The type of the BIFF8 record <c>BOF</c>.</summary>
	private const ushort BofType = 0x0809;

	/// <summary>The type of <c>FilePass</c>.</summary>
	private const ushort FilePassType = 0x002F;

	/// <summary>The type of <c>WriteProtect</c>, a password to modify, which has no body.</summary>
	private const ushort WriteProtectType = 0x0086;

	/// <summary>The type of <c>BoundSheet8</c>, whose first 4 bytes are its sheet's offset in the stream.</summary>
	private const ushort BoundSheetType = 0x0085;

	/// <summary>The type of <c>Index</c>, whose <c>ibXF</c> and <c>rgibRw</c> are offsets in the stream.</summary>
	private const ushort IndexType = 0x020B;

	/// <summary>The type of <c>ExtSST</c>, whose strings' <c>ib</c> are offsets in the stream.</summary>
	private const ushort ExtSstType = 0x00FF;

	/// <summary>The block key of the verifier's input ([MS-OFFCRYPTO] 2.3.4.13).</summary>
	private static readonly byte[] VerifierInputBlock = [0xFE, 0xA7, 0xD2, 0x76, 0x3B, 0x4B, 0x9E, 0x79];

	/// <summary>The block key of the verifier's hash.</summary>
	private static readonly byte[] VerifierValueBlock = [0xD7, 0xAA, 0x0F, 0x6D, 0x30, 0x61, 0x34, 0x4E];

	/// <summary>The block key of the secret key.</summary>
	private static readonly byte[] KeyValueBlock = [0x14, 0x6E, 0x0B, 0xE7, 0xAB, 0xAC, 0xD0, 0xD6];

	/// <summary>The block key of the HMAC's key ([MS-OFFCRYPTO] 2.3.4.14).</summary>
	private static readonly byte[] HmacKeyBlock = [0x5F, 0xB2, 0xAD, 0x01, 0x0C, 0xB9, 0xE1, 0xF6];

	/// <summary>The block key of the HMAC's value.</summary>
	private static readonly byte[] HmacValueBlock = [0xA0, 0x67, 0x7F, 0x02, 0xB2, 0x2C, 0x84, 0x33];

	/// <summary>
	/// The records an <c>.xls</c>'s encryption leaves clear ([MS-XLS] 2.2.10): <c>BOF</c>, <c>FilePass</c>, <c>UsrExcl</c>,
	/// <c>FileLock</c>, <c>InterfaceHdr</c>, <c>RRDInfo</c> and <c>RRDHead</c>.
	/// </summary>
	private static readonly HashSet<ushort> ClearRecords = [0x0809, 0x002F, 0x0194, 0x0195, 0x00E1, 0x0196, 0x0138];

	/// <summary>The encryptions it writes.</summary>
	public enum EncryptionKind
	{
		/// <summary>Agile encryption, version 4.4: an XML descriptor, AES in CBC, an HMAC.</summary>
		Agile,

		/// <summary>Standard encryption, version 2.2, 3.2 or 4.2: a binary header, AES in ECB, no integrity.</summary>
		Standard,

		/// <summary>An <c>.xls</c>'s binary RC4, version 1.1: MD5's keys, 128 bits from a base of 40.</summary>
		Rc4,

		/// <summary>An <c>.xls</c>'s RC4 CryptoAPI, version 2.2, 3.2 or 4.2: SHA-1's keys of 40 to 128 bits.</summary>
		Rc4CryptoApi,
	}

	/// <summary>The shape of an agile descriptor's XML, as each producer writes it.</summary>
	public enum DescriptorShape
	{
		/// <summary>Excel's: the declaration, CR LF, three namespaces, attributes in the schema's order, no other break.</summary>
		Excel,

		/// <summary>POI's: no line break, <c>xmlns:p</c> first, attributes in alphabetical order.</summary>
		Poi,

		/// <summary>msoffcrypto-tool's: LF breaks, indented, attributes over lines, and a trailing newline.</summary>
		Msoffcrypto,
	}

	/// <summary>What fills the ciphertext's last block past the package's size.</summary>
	public enum PaddingKind
	{
		/// <summary>Random bytes, as Excel writes.</summary>
		Random,

		/// <summary>Each byte the padding's length, as POI writes (no block added when the size is a block's multiple).</summary>
		Pkcs7,

		/// <summary>Zeros, as msoffcrypto-tool and Excel 2007 write.</summary>
		Zeros,

		/// <summary>The bytes of <see cref="PaddingBytes"/>, read back from a file.</summary>
		Given,
	}

	/// <summary>Agile or standard encryption, for a package; binary RC4 or RC4 CryptoAPI, for an <c>.xls</c>.</summary>
	public EncryptionKind Kind { get; init; } = EncryptionKind.Agile;

	/// <summary>The secret key's bits (agile's <c>keyData</c>, or standard's key): 128, 192 or 256; RC4 CryptoAPI's: 40 to 128.</summary>
	public int KeyBits { get; init; } = 256;

	/// <summary>Agile's <c>keyData</c> hash, by the descriptor's name: <c>SHA1</c>, <c>SHA-1</c>, <c>SHA256</c>, <c>SHA384</c>, <c>SHA512</c> or <c>MD5</c>.</summary>
	public string HashAlgorithm { get; init; } = "SHA512";

	/// <summary>The password key encryptor's key bits, where it differs from <c>keyData</c>'s, as Excel for Mac 15.03's does; <see langword="null"/> for the same.</summary>
	public int? EncryptorKeyBits { get; init; }

	/// <summary>The password key encryptor's hash, where it differs from <c>keyData</c>'s; <see langword="null"/> for the same.</summary>
	public string? EncryptorHashAlgorithm { get; init; }

	/// <summary>Agile's salts' bytes, each element's.</summary>
	public int SaltSize { get; init; } = 16;

	/// <summary>Agile's spin: Excel's 100,000; 1 keeps the tests fast.</summary>
	public int SpinCount { get; init; } = 100_000;

	/// <summary>Whether agile's descriptor has <c>dataIntegrity</c>, as every producer's has.</summary>
	public bool DataIntegrity { get; init; } = true;

	/// <summary>The shape of agile's descriptor.</summary>
	public DescriptorShape Shape { get; init; } = DescriptorShape.Excel;

	/// <summary>What fills the ciphertext's last block.</summary>
	public PaddingKind Padding { get; init; } = PaddingKind.Random;

	/// <summary>The padding's bytes, under <see cref="PaddingKind.Given"/>: as many as the last block needs, or more.</summary>
	public byte[]? PaddingBytes { get; init; }

	/// <summary>Standard encryption's and RC4 CryptoAPI's major version: 2, 3 (Excel 2007's and LibreOffice's standard) or 4 (POI's, and Excel's RC4 CryptoAPI).</summary>
	public int StandardMajor { get; init; } = 4;

	/// <summary>Standard encryption's <c>Reserved1</c>, which Excel 2007 left set once (<c>0x036A4F60</c>).</summary>
	public uint Reserved1 { get; init; }

	/// <summary>Standard encryption's provider: the Enhanced provider, or Excel 2007's "(Prototype)" one, whose header is 164 bytes; or RC4 CryptoAPI's.</summary>
	public string Provider { get; init; } = "Microsoft Enhanced RSA and AES Cryptographic Provider";

	/// <summary>RC4 CryptoAPI's <c>fDocProps</c>: set, as Excel sets it, its property sets in the clear; POI clears it.</summary>
	public bool DocProps { get; init; } = true;

	/// <summary>
	/// Where an <c>.xls</c>'s <c>FilePass</c> goes: after the <c>WriteProtect</c> right after the globals' <c>BOF</c>, which
	/// the stream must have (<see cref="AddWriteProtect"/>), as a workbook with a password to open and one to modify has them
	/// ([MS-XLS]'s globals begin <c>BOF [WriteProtect] [FilePass]</c>); or, by default, right after the <c>BOF</c>, so that a
	/// <c>WriteProtect</c> there follows it.
	/// </summary>
	public bool FilePassAfterWriteProtect { get; init; }

	/// <summary>Whether the file has the data spaces of a password's encryption (<c>\x06DataSpaces</c>), as Excel's and POI's have; LibreOffice's haven't.</summary>
	public bool DataSpaces { get; init; } = true;

	/// <summary>The compound file's layout, a new one each time: <see cref="TestCompoundFile"/>'s knobs.</summary>
	public Func<TestCompoundFile> Container { get; init; } = () => new TestCompoundFile();

	/// <summary>The seed of the salts, keys, verifiers and random padding not given.</summary>
	public int Seed { get; init; } = 1;

	/// <summary>The secret key, or <see langword="null"/> for a seeded one.</summary>
	public byte[]? SecretKey { get; init; }

	/// <summary>Agile's <c>keyData</c> salt, or <see langword="null"/> for a seeded one.</summary>
	public byte[]? KeySalt { get; init; }

	/// <summary>The password's salt (agile's key encryptor's, standard's verifier's, or an <c>.xls</c>'s), or <see langword="null"/> for a seeded one.</summary>
	public byte[]? PasswordSalt { get; init; }

	/// <summary>The verifier's random input, or <see langword="null"/> for a seeded one.</summary>
	public byte[]? VerifierInput { get; init; }

	/// <summary>Agile's HMAC key, or <see langword="null"/> for a seeded one.</summary>
	public byte[]? HmacKey { get; init; }

	/// <summary>Excel 365's encryption of <c>.xlsx</c>: agile, AES-256, SHA-512, a spin of 100,000, random padding, its descriptor and layout (a red root, 3 FAT sectors where 1 does).</summary>
	public static TestEncryptor Excel => new()
	{
		Container = () => new TestCompoundFile { Colours = TestCompoundFile.TreeColours.RedRoot, ExtraFatSectors = 2 },
	};

	/// <summary>Apache POI's default: agile, AES-128, SHA-1, PKCS#7-like padding, its descriptor and layout (minor version <c>0x3B</c>, the directory first, a FAT sector every 128).</summary>
	public static TestEncryptor Poi => new()
	{
		KeyBits = 128,
		HashAlgorithm = "SHA1",
		Shape = DescriptorShape.Poi,
		Padding = PaddingKind.Pkcs7,
		Container = () => new TestCompoundFile { MinorVersion = 0x3B, DirectoryFirst = true, Fat = TestCompoundFile.FatPlacement.Every128 },
	};

	/// <summary>msoffcrypto-tool's: agile, AES-256, SHA-512, zeros for padding, its descriptor.</summary>
	public static TestEncryptor Msoffcrypto => new()
	{
		Shape = DescriptorShape.Msoffcrypto,
		Padding = PaddingKind.Zeros,
		Container = () => new TestCompoundFile { Colours = TestCompoundFile.TreeColours.RedRoot },
	};

	/// <summary>
	/// LibreOffice's: standard 3.2, AES-128, no data spaces, every entry red, minor version <c>0x3B</c>. Its padding is
	/// what its buffer held (<c>00 00 00 1A 01 00 00 23 ...</c> in its <c>basic.xlsx</c>), neither zeros nor PKCS#7, so it is
	/// drawn at random here.
	/// </summary>
	public static TestEncryptor LibreOffice => new()
	{
		Kind = EncryptionKind.Standard,
		KeyBits = 128,
		StandardMajor = 3,
		Padding = PaddingKind.Random,
		DataSpaces = false,
		Container = () => new TestCompoundFile { Colours = TestCompoundFile.TreeColours.AllRed, MinorVersion = 0x3B },
	};

	/// <summary>
	/// Excel 365's encryption of <c>.xls</c>: RC4 CryptoAPI 4.2, 128-bit keys, <c>fDocProps</c> set, the Enhanced provider,
	/// in Excel's <c>.xls</c> layout (every entry black).
	/// </summary>
	public static TestEncryptor ExcelXls => new()
	{
		Kind = EncryptionKind.Rc4CryptoApi,
		KeyBits = 128,
		Provider = "Microsoft Enhanced Cryptographic Provider v1.0",
	};

	/// <summary>
	/// Apache POI's RC4 CryptoAPI: 40-bit keys, <c>fDocProps</c> clear, the Base provider, in POI's layout. POI also moves
	/// the property sets into an <c>encryption</c> stream, which this doesn't: only the <c>Workbook</c> stream is read.
	/// </summary>
	public static TestEncryptor PoiXls => new()
	{
		Kind = EncryptionKind.Rc4CryptoApi,
		KeyBits = 40,
		DocProps = false,
		Provider = "Microsoft Base Cryptographic Provider v1.0",
		Container = () => new TestCompoundFile { MinorVersion = 0x3B, DirectoryFirst = true, Fat = TestCompoundFile.FatPlacement.Every128 },
	};

	/// <summary>
	/// Binary RC4, as LibreOffice writes it (and POI, and Excel for its default password), in LibreOffice's layout: every
	/// entry red, minor version <c>0x3B</c>.
	/// </summary>
	public static TestEncryptor LibreOfficeXls => new()
	{
		Kind = EncryptionKind.Rc4,
		Container = () => new TestCompoundFile { Colours = TestCompoundFile.TreeColours.AllRed, MinorVersion = 0x3B },
	};

	/// <summary>Encrypts a package into a compound file: its data spaces, if any, then <c>EncryptionInfo</c> and <c>EncryptedPackage</c>.</summary>
	/// <param name="plaintext">The package's bytes.</param>
	/// <param name="password">The password.</param>
	/// <returns>The file's bytes.</returns>
	public byte[] Encrypt(byte[] plaintext, string password)
	{
		var (info, package) = EncryptStreams(plaintext, password);
		var file = Container();
		if (DataSpaces)
		{
			foreach (var (path, data) in DataSpaceStreams())
			{
				file.Add(path, data);
			}
		}

		return file.Add("EncryptionInfo", info).Add("EncryptedPackage", package).ToArray();
	}

	/// <summary>Encrypts a package into its two streams, <c>EncryptionInfo</c> and <c>EncryptedPackage</c>.</summary>
	/// <param name="plaintext">The package's bytes.</param>
	/// <param name="password">The password.</param>
	/// <returns>The two streams.</returns>
	/// <exception cref="InvalidOperationException">The kind is an <c>.xls</c>'s: <see cref="EncryptWorkbook"/> encrypts those.</exception>
	public (byte[] Info, byte[] Package) EncryptStreams(byte[] plaintext, string password)
	{
		var random = new Random(Seed);

		return Kind switch
		{
			EncryptionKind.Agile => Agile(plaintext, password, random),
			EncryptionKind.Standard => Standard(plaintext, password, random),
			_ => throw new InvalidOperationException($"{Kind} is an .xls's encryption: EncryptWorkbook and EncryptXls make those."),
		};
	}

	/// <summary>Encrypts an <c>.xls</c> into a compound file: its <c>Workbook</c> stream (<see cref="EncryptWorkbook"/>), then other streams as they are.</summary>
	/// <param name="workbook">The plain <c>Workbook</c> stream.</param>
	/// <param name="password">The password.</param>
	/// <param name="others">The other streams, each by its path: the property sets, say.</param>
	/// <returns>The file's bytes.</returns>
	/// <exception cref="InvalidOperationException">The kind isn't an <c>.xls</c>'s, or RC4 CryptoAPI's key bits aren't 40 to 128 in steps of 8.</exception>
	/// <exception cref="ArgumentException">The stream doesn't start with a <c>BOF</c>, or a record passes its end.</exception>
	public byte[] EncryptXls(byte[] workbook, string password, params (string Path, byte[] Data)[] others)
	{
		var file = Container().Add("Workbook", EncryptWorkbook(workbook, password));
		foreach (var (path, data) in others)
		{
			file.Add(path, data);
		}

		return file.ToArray();
	}

	/// <summary>
	/// Encrypts an <c>.xls</c>'s <c>Workbook</c> stream with binary RC4 or RC4 CryptoAPI ([MS-OFFCRYPTO] 2.3.5, 2.3.6;
	/// [MS-XLS] 2.2.10): a <c>FilePass</c> inserted after its first <c>BOF</c>, or after the <c>WriteProtect</c> right after
	/// it (<see cref="FilePassAfterWriteProtect"/>), which stays clear; the stream's offsets moved past it (each
	/// <c>BoundSheet8</c>'s <c>lbPlyPos</c>, <c>Index</c>'s <c>ibXF</c> when it is set and its <c>DBCell</c>s', and
	/// <c>ExtSST</c>'s strings'), as the producers' encrypted streams have them; then every record body after it XORed with
	/// RC4 keyed for the 1,024-byte block of each byte's offset, the clear records and <c>lbPlyPos</c> left as they are.
	/// </summary>
	/// <param name="workbook">The plain <c>Workbook</c> stream, its globals' <c>BOF</c> first.</param>
	/// <param name="password">The password.</param>
	/// <returns>The encrypted stream.</returns>
	/// <exception cref="InvalidOperationException">The kind isn't an <c>.xls</c>'s, or RC4 CryptoAPI's key bits aren't 40 to 128 in steps of 8.</exception>
	/// <exception cref="ArgumentException">
	/// The stream doesn't start with a <c>BOF</c>, or a record passes its end; or the <c>FilePass</c> goes after a
	/// <c>WriteProtect</c>, and none follows the <c>BOF</c>.
	/// </exception>
	public byte[] EncryptWorkbook(byte[] workbook, string password)
	{
		if (Kind is not (EncryptionKind.Rc4 or EncryptionKind.Rc4CryptoApi))
		{
			throw new InvalidOperationException($"{Kind} is a package's encryption: Encrypt and EncryptStreams make those.");
		}

		if (Kind == EncryptionKind.Rc4CryptoApi && (KeyBits is < 40 or > 128 || KeyBits % 8 != 0))
		{
			throw new InvalidOperationException($"RC4 CryptoAPI's keys are 40 to 128 bits in steps of 8, not {KeyBits}: set KeyBits, whose default is agile's.");
		}

		var records = BiffRecords(workbook);
		if (records.Count == 0 || records[0].Type != BofType)
		{
			throw new ArgumentException("A Workbook stream starts with its BOF.", nameof(workbook));
		}

		var random = new Random(Seed);
		var salt = Bytes(random, 16, PasswordSalt);
		var verifier = Bytes(random, 16, VerifierInput);
		var keys = XlsKeys(Kind == EncryptionKind.Rc4CryptoApi, KeyBits, salt, password);
		var filePass = FilePass(salt, verifier, keys);
		var at = 4 + records[0].Length;
		if (FilePassAfterWriteProtect)
		{
			if (records.Count < 2 || records[1].Type != WriteProtectType)
			{
				throw new ArgumentException("The FilePass goes after a WriteProtect right after the BOF, and the stream has none there.", nameof(workbook));
			}

			at += 4 + records[1].Length;
		}

		byte[] stream = [.. workbook.Take(at), .. UInt16(FilePassType), .. UInt16((ushort)filePass.Length), .. filePass, .. workbook.Skip(at)];
		MoveOffsets(stream, 4 + filePass.Length);
		Crypt(stream, keys);

		return stream;
	}

	/// <summary>
	/// Reads back the random material of an encrypted <c>.xls</c>'s <c>Workbook</c> stream with its password: its salt,
	/// and its verifier, decrypted. So that an encryptor given it makes the same stream again.
	/// </summary>
	/// <param name="workbook">The encrypted <c>Workbook</c> stream, its <c>FilePass</c> right after its <c>BOF</c> or after a <c>WriteProtect</c> there.</param>
	/// <param name="password">The password.</param>
	/// <returns>The material: the salt and the verifier.</returns>
	/// <exception cref="ArgumentException">The stream has no <c>FilePass</c> in either place, or a record passes its end.</exception>
	public static Material RecoverXls(byte[] workbook, string password)
	{
		var (salt, encryptedVerifier, keys) = XlsParameters(workbook, password);
		var verifier = Xor(encryptedVerifier, Rc4(keys(0), encryptedVerifier.Length));

		return new Material(null, null, salt, verifier, null, []);
	}

	/// <summary>
	/// Decrypts an encrypted <c>.xls</c>'s <c>Workbook</c> stream with its password, through the BCL's hashes and the RC4
	/// here: every record body after its <c>FilePass</c>, but the clear records and <c>lbPlyPos</c>. The <c>FilePass</c>
	/// stays, and the offsets after it.
	/// </summary>
	/// <param name="workbook">The encrypted stream, its <c>FilePass</c> right after its <c>BOF</c> or after a <c>WriteProtect</c> there.</param>
	/// <param name="password">The password.</param>
	/// <returns>The decrypted stream.</returns>
	/// <exception cref="ArgumentException">The stream has no <c>FilePass</c> in either place, or a record passes its end.</exception>
	public static byte[] DecryptWorkbook(byte[] workbook, string password)
	{
		var (_, _, keys) = XlsParameters(workbook, password);
		var stream = (byte[])workbook.Clone();
		Crypt(stream, keys);

		return stream;
	}

	/// <summary>A decrypted <c>Workbook</c> stream as it was before it was encrypted: its <c>FilePass</c> taken out, and the offsets after it moved back.</summary>
	/// <param name="decrypted">The decrypted stream, its <c>FilePass</c> right after its <c>BOF</c> or after a <c>WriteProtect</c> there.</param>
	/// <returns>The plain stream.</returns>
	/// <exception cref="ArgumentException">The stream has no <c>FilePass</c> in either place.</exception>
	public static byte[] RemoveFilePass(byte[] decrypted)
	{
		var records = BiffRecords(decrypted);
		var (offset, _, length) = records[FilePassIndex(records, nameof(decrypted))];
		byte[] stream = [.. decrypted.Take(offset), .. decrypted.Skip(offset + 4 + length)];
		MoveOffsets(stream, -(4 + length));

		return stream;
	}

	/// <summary>
	/// A plain <c>Workbook</c> stream given a password to modify, as Excel saves one: a <c>WriteProtect</c> (no body) inserted
	/// right after its globals' <c>BOF</c>, and the offsets after it moved past it; or as many as asked, one after another,
	/// as no producer writes them (step 18p's security case).
	/// </summary>
	/// <param name="workbook">The plain stream, its globals' <c>BOF</c> first.</param>
	/// <param name="count">The <c>WriteProtect</c>s: 1, Excel's, by default.</param>
	/// <returns>The stream with its <c>WriteProtect</c>s.</returns>
	/// <exception cref="ArgumentException">The stream doesn't start with a <c>BOF</c>, or a record passes its end.</exception>
	public static byte[] AddWriteProtect(byte[] workbook, int count = 1)
	{
		var records = BiffRecords(workbook);
		if (records.Count == 0 || records[0].Type != BofType)
		{
			throw new ArgumentException("A Workbook stream starts with its BOF.", nameof(workbook));
		}

		var at = 4 + records[0].Length;
		byte[] writeProtect = [.. UInt16(WriteProtectType), .. UInt16(0)];
		byte[] stream = [.. workbook.Take(at), .. Enumerable.Repeat(writeProtect, count).SelectMany(r => r), .. workbook.Skip(at)];
		MoveOffsets(stream, 4 * count);

		return stream;
	}

	/// <summary>
	/// The data spaces of a password's encryption ([MS-OFFCRYPTO] 2.1.5 to 2.1.8, 2.2.6): the version, the map of
	/// <c>EncryptedPackage</c> to <c>StrongEncryptionDataSpace</c>, its definition, and the transform's info, as Excel and
	/// POI write them.
	/// </summary>
	/// <returns>Each stream's path and bytes.</returns>
	public static IEnumerable<(string Path, byte[] Data)> DataSpaceStreams()
	{
		var root = (char)6 + "DataSpaces/";
		var version = new List<byte>();
		version.AddRange(LengthPrefixed("Microsoft.Container.DataSpaces"));
		version.AddRange(Versions(3));

		yield return (root + "Version", [.. version]);

		var entry = new List<byte>();
		entry.AddRange(UInt32(1));
		entry.AddRange(UInt32(0));
		entry.AddRange(LengthPrefixed("EncryptedPackage"));
		entry.AddRange(LengthPrefixed("StrongEncryptionDataSpace"));
		var map = new List<byte>();
		map.AddRange(UInt32(8));
		map.AddRange(UInt32(1));
		map.AddRange(UInt32((uint)entry.Count + 4));
		map.AddRange(entry);

		yield return (root + "DataSpaceMap", [.. map]);

		var definition = new List<byte>();
		definition.AddRange(UInt32(8));
		definition.AddRange(UInt32(1));
		definition.AddRange(LengthPrefixed("StrongEncryptionTransform"));

		yield return (root + "DataSpaceInfo/StrongEncryptionDataSpace", [.. definition]);

		var id = LengthPrefixed("{FF9A3F03-56EF-4613-BDD5-5A41C1D07246}");
		var transform = new List<byte>();
		transform.AddRange(UInt32((uint)(8 + id.Length)));
		transform.AddRange(UInt32(1));
		transform.AddRange(id);
		transform.AddRange(LengthPrefixed("Microsoft.Container.EncryptionTransform"));
		transform.AddRange(Versions(3));
		transform.AddRange(UInt32(0));
		transform.AddRange(UInt32(0));
		transform.AddRange(UInt32(0));
		transform.AddRange(UInt32(4));

		yield return (root + "TransformInfo/StrongEncryptionTransform/" + (char)6 + "Primary", [.. transform]);
	}

	/// <summary>
	/// Reads back the random material of an agile or standard file's two streams with its password, by decrypting them
	/// with the BCL: so that an encryptor given it makes the same streams again.
	/// </summary>
	/// <param name="info">The <c>EncryptionInfo</c> stream.</param>
	/// <param name="package">The <c>EncryptedPackage</c> stream.</param>
	/// <param name="password">The password.</param>
	/// <returns>The material.</returns>
	public static Material Recover(byte[] info, byte[] package, string password)
	{
		var size = (int)BinaryPrimitives.ReadInt64LittleEndian(package);
		if (BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(2)) == 2)
		{
			var headerSize = BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(8));
			var bits = BinaryPrimitives.ReadInt32LittleEndian(info.AsSpan(12 + 16));
			var at = 12 + headerSize;
			var salt = info.AsSpan(at + 4, 16).ToArray();
			var key = StandardKey(password, salt, bits / 8);
			var verifier = Ecb(key, info.AsSpan(at + 20, 16).ToArray(), false);
			var tail = Ecb(key, package.AsSpan(8 + (size / Block * Block), Round(size) - (size / Block * Block)).ToArray(), false);

			return new Material(key, null, salt, verifier, null, tail.AsSpan(size % Block).ToArray());
		}

		var descriptor = XDocument.Parse(Encoding.UTF8.GetString(info, 8, info.Length - 8)).Root!;
		XElement Element(string name) => descriptor.Descendants().First(e => e.Name.LocalName == name);
		byte[] Base64(XElement element, string name) => Convert.FromBase64String((string)element.Attribute(name)!);
		int Number(XElement element, string name) => int.Parse((string)element.Attribute(name)!, CultureInfo.InvariantCulture);
		var keyData = Element("keyData");
		var encryptor = Element("encryptedKey");
		var passwordSalt = Base64(encryptor, "saltValue");
		var spun = Spin((string)encryptor.Attribute("hashAlgorithm")!, passwordSalt, password, Number(encryptor, "spinCount"));
		var iv = Fit(passwordSalt, Block, 0x36);
		var encryptorHash = (string)encryptor.Attribute("hashAlgorithm")!;
		var encryptorKey = Number(encryptor, "keyBits") / 8;
		var input = Cbc(Fit(Hash(encryptorHash, [.. spun, .. VerifierInputBlock]), encryptorKey, 0x36), iv, Base64(encryptor, "encryptedVerifierHashInput"), false);
		var secret = Cbc(Fit(Hash(encryptorHash, [.. spun, .. KeyValueBlock]), encryptorKey, 0x36), iv, Base64(encryptor, "encryptedKeyValue"), false)
			.Take(Number(keyData, "keyBits") / 8).ToArray();
		var keySalt = Base64(keyData, "saltValue");
		var keyHash = (string)keyData.Attribute("hashAlgorithm")!;
		var integrity = descriptor.Descendants().FirstOrDefault(e => e.Name.LocalName == "dataIntegrity");
		var hmacKey = integrity is null
			? null
			: Cbc(secret, Fit(Hash(keyHash, [.. keySalt, .. HmacKeyBlock]), Block, 0x36), Base64(integrity, "encryptedHmacKey"), false).Take(HashSize(keyHash)).ToArray();
		var last = size / SegmentSize;
		var segment = Cbc(secret, Fit(Hash(keyHash, [.. keySalt, .. UInt32((uint)last)]), Block, 0x36),
			package.AsSpan(8 + (last * SegmentSize), Round(size) - (last * SegmentSize)).ToArray(), false);

		return new Material(secret, keySalt, passwordSalt, input.Take(passwordSalt.Length).ToArray(), hmacKey, segment.AsSpan(size % SegmentSize).ToArray());
	}

	/// <summary>An encryptor that makes a file's streams again from its material: the material given, the padding as it was.</summary>
	/// <param name="material">The material, from <see cref="Recover"/>.</param>
	/// <returns>The encryptor, with this one's other knobs.</returns>
	public TestEncryptor With(Material material) => this with
	{
		Padding = PaddingKind.Given,
		PaddingBytes = material.Padding,
		SecretKey = material.SecretKey,
		KeySalt = material.KeySalt,
		PasswordSalt = material.PasswordSalt,
		VerifierInput = material.VerifierInput,
		HmacKey = material.HmacKey,
	};

	/// <summary>
	/// An <c>.xls</c>'s block keys ([MS-OFFCRYPTO] 2.3.5.2, 2.3.6.2), through the BCL's hashes: RC4 CryptoAPI's
	/// <c>SHA1(SHA1(salt + password) + block)</c> cut to the key's bits, a 40-bit key padded with zeros to 128; binary
	/// RC4's <c>MD5(base + block)</c>, its base 5 bytes of <c>MD5(16 x (MD5(password)[0..5] + salt))</c>.
	/// </summary>
	/// <param name="cryptoApi">Whether the encryption is RC4 CryptoAPI, rather than binary RC4.</param>
	/// <param name="keyBits">RC4 CryptoAPI's key bits.</param>
	/// <param name="salt">The salt.</param>
	/// <param name="password">The password.</param>
	/// <returns>Each block's key, by its number.</returns>
	private static Func<uint, byte[]> XlsKeys(bool cryptoApi, int keyBits, byte[] salt, string password)
	{
		var utf16 = Encoding.Unicode.GetBytes(password);
		if (cryptoApi)
		{
			var h0 = Hash("SHA1", [.. salt, .. utf16]);

			return block =>
			{
				var key = Hash("SHA1", [.. h0, .. UInt32(block)]).Take(keyBits / 8).ToArray();

				return keyBits == 40 ? [.. key, .. new byte[11]] : key;
			};
		}

		var first = Hash("MD5", utf16).Take(5).ToArray();
		var keyBase = Hash("MD5", [.. Enumerable.Repeat(first.Concat(salt), 16).SelectMany(b => b)]).Take(5).ToArray();

		return block => Hash("MD5", [.. keyBase, .. UInt32(block)]);
	}

	/// <summary>An encrypted <c>Workbook</c> stream's salt, encrypted verifier and block keys, from its <c>FilePass</c> and a password.</summary>
	/// <param name="workbook">The encrypted stream.</param>
	/// <param name="password">The password.</param>
	/// <returns>The salt, the encrypted verifier, and the block keys.</returns>
	/// <exception cref="ArgumentException">The stream has no <c>FilePass</c> right after its <c>BOF</c> or after a <c>WriteProtect</c> there.</exception>
	private static (byte[] Salt, byte[] EncryptedVerifier, Func<uint, byte[]> Keys) XlsParameters(byte[] workbook, string password)
	{
		var records = BiffRecords(workbook);
		var filePass = records[FilePassIndex(records, nameof(workbook))];
		var body = workbook.AsSpan(filePass.Offset + 4, filePass.Length);
		if (BinaryPrimitives.ReadUInt16LittleEndian(body.Slice(2)) == 1)
		{
			var salt = body.Slice(6, 16).ToArray();

			return (salt, body.Slice(22, 16).ToArray(), XlsKeys(false, 128, salt, password));
		}

		var headerSize = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(10));
		var keyBits = BinaryPrimitives.ReadInt32LittleEndian(body.Slice(14 + 16));
		var at = 14 + headerSize;
		var cryptoSalt = body.Slice(at + 4, 16).ToArray();

		return (cryptoSalt, body.Slice(at + 20, 16).ToArray(), XlsKeys(true, keyBits == 0 ? 40 : keyBits, cryptoSalt, password));
	}

	/// <summary>
	/// Where a stream's <c>FilePass</c> is among its records: second, right after the <c>BOF</c>, or third, after a
	/// <c>WriteProtect</c> there (<see cref="FilePassAfterWriteProtect"/>).
	/// </summary>
	/// <param name="records">The stream's records.</param>
	/// <param name="parameter">The name of the stream's parameter, for the exception.</param>
	/// <returns>The <c>FilePass</c>'s index: 1 or 2.</returns>
	/// <exception cref="ArgumentException">The stream has no <c>FilePass</c> in either place.</exception>
	private static int FilePassIndex(List<(int Offset, ushort Type, int Length)> records, string parameter)
	{
		if (records.Count > 1 && records[1].Type == FilePassType)
		{
			return 1;
		}

		if (records.Count > 2 && records[1].Type == WriteProtectType && records[2].Type == FilePassType)
		{
			return 2;
		}

		throw new ArgumentException("The stream has no FilePass right after its BOF, nor after a WriteProtect there.", parameter);
	}

	/// <summary>
	/// RC4's key stream, a loop of its own (the BCL has no RC4, and the library's isn't used here): the key schedule, then
	/// the stream's bytes.
	/// </summary>
	/// <param name="key">The key.</param>
	/// <param name="count">The bytes of the stream.</param>
	/// <returns>The stream's bytes.</returns>
	private static byte[] Rc4(byte[] key, int count)
	{
		var state = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
		for (int i = 0, j = 0; i < 256; i++)
		{
			j = (j + state[i] + key[i % key.Length]) & 0xFF;
			(state[i], state[j]) = (state[j], state[i]);
		}

		var output = new byte[count];
		for (int n = 0, i = 0, j = 0; n < count; n++)
		{
			i = (i + 1) & 0xFF;
			j = (j + state[i]) & 0xFF;
			(state[i], state[j]) = (state[j], state[i]);
			output[n] = state[(state[i] + state[j]) & 0xFF];
		}

		return output;
	}

	/// <summary>Bytes XORed with a key stream, as many as the bytes.</summary>
	/// <param name="data">The bytes.</param>
	/// <param name="stream">A key stream at least as long.</param>
	/// <returns>The XORed bytes.</returns>
	private static byte[] Xor(byte[] data, byte[] stream) => [.. data.Select((b, i) => (byte)(b ^ stream[i]))];

	/// <summary>A number's 2 bytes, little endian.</summary>
	/// <param name="value">The number.</param>
	/// <returns>The bytes.</returns>
	private static byte[] UInt16(ushort value) => [(byte)value, (byte)(value >> 8)];

	/// <summary>A BIFF8 stream's records, by their 4-byte headers (a type and a size, little endian), from its start to its end.</summary>
	/// <param name="stream">The stream.</param>
	/// <returns>Each record's offset, type and body's length.</returns>
	/// <exception cref="ArgumentException">A record passes the stream's end.</exception>
	private static List<(int Offset, ushort Type, int Length)> BiffRecords(byte[] stream)
	{
		var records = new List<(int Offset, ushort Type, int Length)>();
		var at = 0;
		while (at + 4 <= stream.Length)
		{
			var type = BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(at));
			var length = BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(at + 2));
			if (at + 4 + length > stream.Length)
			{
				throw new ArgumentException($"The record at {at} passes the stream's end.", nameof(stream));
			}

			records.Add((at, type, length));
			at += 4 + length;
		}

		return records;
	}

	/// <summary>
	/// Moves a plain BIFF8 stream's offsets by a count of bytes, as a record inserted or taken out before them moves them:
	/// each <c>BoundSheet8</c>'s <c>lbPlyPos</c>, <c>Index</c>'s <c>ibXF</c> (unless 0, as POI leaves it) and its
	/// <c>DBCell</c>s' offsets, and <c>ExtSST</c>'s strings' offsets.
	/// </summary>
	/// <param name="stream">The stream, changed in place.</param>
	/// <param name="delta">The bytes to move them by.</param>
	private static void MoveOffsets(byte[] stream, int delta)
	{
		void Move(int at) => BinaryPrimitives.WriteInt32LittleEndian(stream.AsSpan(at), BinaryPrimitives.ReadInt32LittleEndian(stream.AsSpan(at)) + delta);

		foreach (var (offset, type, length) in BiffRecords(stream))
		{
			var body = offset + 4;
			switch (type)
			{
				case BoundSheetType:
					Move(body);

					break;
				case IndexType:
					if (BinaryPrimitives.ReadInt32LittleEndian(stream.AsSpan(body + 12)) != 0)
					{
						Move(body + 12);
					}

					for (var at = 16; at + 4 <= length; at += 4)
					{
						Move(body + at);
					}

					break;
				case ExtSstType:
					for (var at = 2; at + 8 <= length; at += 8)
					{
						Move(body + at);
					}

					break;
			}
		}
	}

	/// <summary>
	/// XORs RC4's key stream into a <c>Workbook</c> stream's record bodies after its <c>FilePass</c>, each byte by its
	/// offset: byte <c>n % 1024</c> of block <c>n / 1024</c>'s stream. The clear records' bodies and <c>BoundSheet8</c>'s
	/// first 4 bytes are left, though the stream runs over them. It encrypts and decrypts alike.
	/// </summary>
	/// <param name="stream">The stream, changed in place.</param>
	/// <param name="keys">Each block's key, by its number.</param>
	private static void Crypt(byte[] stream, Func<uint, byte[]> keys)
	{
		var blocks = new Dictionary<int, byte[]>();
		var started = false;
		foreach (var (offset, type, length) in BiffRecords(stream))
		{
			if (!started || ClearRecords.Contains(type))
			{
				started |= type == FilePassType;

				continue;
			}

			for (var at = offset + 4 + (type == BoundSheetType ? Math.Min(4, length) : 0); at < offset + 4 + length; at++)
			{
				if (!blocks.TryGetValue(at / XlsBlock, out var block))
				{
					block = blocks[at / XlsBlock] = Rc4(keys((uint)(at / XlsBlock)), XlsBlock);
				}

				stream[at] ^= block[at % XlsBlock];
			}
		}
	}

	/// <summary>
	/// A <c>FilePass</c> record's body: binary RC4's version 1.1, salt, and encrypted verifier and MD5 hash; or RC4
	/// CryptoAPI's version, flags, header (RC4, SHA-1, the key's bits, the provider) and verifier (the salt, and the
	/// encrypted verifier and SHA-1 hash). The verifier and its hash are one RC4 stream of block 0's key.
	/// </summary>
	/// <param name="salt">The salt.</param>
	/// <param name="verifier">The verifier.</param>
	/// <param name="keys">The block keys.</param>
	/// <returns>The body.</returns>
	private byte[] FilePass(byte[] salt, byte[] verifier, Func<uint, byte[]> keys)
	{
		var cryptoApi = Kind == EncryptionKind.Rc4CryptoApi;
		var hash = Hash(cryptoApi ? "SHA1" : "MD5", verifier);
		var encrypted = Xor([.. verifier, .. hash], Rc4(keys(0), verifier.Length + hash.Length));
		if (!cryptoApi)
		{
			return [1, 0, 1, 0, 1, 0, .. salt, .. encrypted];
		}

		var flags = DocProps ? 0x0Cu : 0x04u;
		var header = new List<byte>();
		header.AddRange(UInt32(flags));
		header.AddRange(UInt32(0));
		header.AddRange(UInt32(0x6801));
		header.AddRange(UInt32(0x8004));
		header.AddRange(UInt32((uint)KeyBits));
		header.AddRange(UInt32(1));
		header.AddRange(UInt32(0));
		header.AddRange(UInt32(0));
		header.AddRange(Encoding.Unicode.GetBytes(Provider + "\0"));
		var body = new List<byte> { 1, 0, (byte)StandardMajor, 0, 2, 0 };
		body.AddRange(UInt32(flags));
		body.AddRange(UInt32((uint)header.Count));
		body.AddRange(header);
		body.AddRange(UInt32(16));
		body.AddRange(salt);
		body.AddRange(encrypted.Take(16));
		body.AddRange(UInt32((uint)hash.Length));
		body.AddRange(encrypted.Skip(16));

		return [.. body];
	}

	/// <summary>The bytes rounded up to AES's block.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The bytes rounded up.</returns>
	private static int Round(int bytes) => (bytes + Block - 1) / Block * Block;

	/// <summary>A number's 4 bytes, little endian.</summary>
	/// <param name="value">The number.</param>
	/// <returns>The bytes.</returns>
	private static byte[] UInt32(uint value)
	{
		var bytes = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);

		return bytes;
	}

	/// <summary>A string as [MS-OFFCRYPTO]'s UNICODE-LP-P4: its bytes' count, its UTF-16, and zeros to 4 bytes.</summary>
	/// <param name="text">The string.</param>
	/// <returns>The bytes.</returns>
	private static byte[] LengthPrefixed(string text)
	{
		var utf16 = Encoding.Unicode.GetBytes(text);

		return [.. UInt32((uint)utf16.Length), .. utf16, .. new byte[(4 - (utf16.Length % 4)) % 4]];
	}

	/// <summary>Versions of 1.0: the reader's, the updater's and the writer's.</summary>
	/// <param name="count">How many.</param>
	/// <returns>The bytes: 2 for the major version and 2 for the minor, each.</returns>
	private static byte[] Versions(int count) => [.. Enumerable.Repeat<byte[]>([1, 0, 0, 0], count).SelectMany(v => v)];

	/// <summary>The bytes of a hash.</summary>
	/// <param name="name">The descriptor's name of the hash.</param>
	/// <returns>The bytes.</returns>
	private static int HashSize(string name) => Hash(name, []).Length;

	/// <summary>A hash by the descriptor's name, through the BCL.</summary>
	/// <param name="name">The name.</param>
	/// <param name="data">The bytes hashed.</param>
	/// <returns>The hash.</returns>
	private static byte[] Hash(string name, byte[] data)
	{
		using var hash = CreateHash(name);

		return hash.ComputeHash(data);
	}

	/// <summary>A hash algorithm by the descriptor's name, through the BCL's factories.</summary>
	/// <param name="name">The name.</param>
	/// <returns>The algorithm.</returns>
	private static HashAlgorithm CreateHash(string name) => name switch
	{
		"SHA1" or "SHA-1" => SHA1.Create(),
		"SHA256" => SHA256.Create(),
		"SHA384" => SHA384.Create(),
		"SHA512" => SHA512.Create(),
		"MD5" => MD5.Create(),
		_ => throw new ArgumentException($"No hash {name}.", nameof(name)),
	};

	/// <summary>An HMAC by the descriptor's name of its hash, through the BCL.</summary>
	/// <param name="name">The name.</param>
	/// <param name="key">The key.</param>
	/// <param name="data">The bytes.</param>
	/// <returns>The HMAC.</returns>
	private static byte[] Hmac(string name, byte[] key, byte[] data)
	{
		using HMAC hmac = name switch
		{
			"SHA1" or "SHA-1" => new HMACSHA1(key),
			"SHA256" => new HMACSHA256(key),
			"SHA384" => new HMACSHA384(key),
			"SHA512" => new HMACSHA512(key),
			_ => new HMACMD5(key),
		};

		return hmac.ComputeHash(data);
	}

	/// <summary>A password's hash after its spin, as encryption hashes it: <c>H(salt + password)</c>, then <c>H(i + Hn-1)</c>.</summary>
	/// <param name="name">The hash's name.</param>
	/// <param name="salt">The salt.</param>
	/// <param name="password">The password, as UTF-16 code units, little endian.</param>
	/// <param name="spinCount">The iterations.</param>
	/// <returns>The hash.</returns>
	private static byte[] Spin(string name, byte[] salt, string password, int spinCount)
	{
		using var hash = CreateHash(name);
		var last = hash.ComputeHash([.. salt, .. Encoding.Unicode.GetBytes(password)]);
		var block = new byte[4 + last.Length];
		for (var i = 0; i < spinCount; i++)
		{
			BinaryPrimitives.WriteInt32LittleEndian(block, i);
			last.CopyTo(block, 4);
			last = hash.ComputeHash(block);
		}

		return last;
	}

	/// <summary>Bytes cut to a size, or padded to it with a byte.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <param name="size">The size.</param>
	/// <param name="pad">The byte padded with.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Fit(byte[] bytes, int size, byte pad) =>
		bytes.Length >= size ? bytes.Take(size).ToArray() : [.. bytes, .. Enumerable.Repeat(pad, size - bytes.Length)];

	/// <summary>AES in CBC without padding, through the BCL's transform.</summary>
	/// <param name="key">The key.</param>
	/// <param name="iv">The IV.</param>
	/// <param name="data">Whole blocks.</param>
	/// <param name="encrypt">Whether to encrypt, rather than decrypt.</param>
	/// <returns>The blocks.</returns>
	private static byte[] Cbc(byte[] key, byte[] iv, byte[] data, bool encrypt) => Transform(key, iv, CipherMode.CBC, data, encrypt);

	/// <summary>AES in ECB without padding, through the BCL's transform.</summary>
	/// <param name="key">The key.</param>
	/// <param name="data">Whole blocks.</param>
	/// <param name="encrypt">Whether to encrypt, rather than decrypt.</param>
	/// <returns>The blocks.</returns>
	private static byte[] Ecb(byte[] key, byte[] data, bool encrypt) => Transform(key, null, CipherMode.ECB, data, encrypt);

	/// <summary>AES over whole blocks, without padding.</summary>
	/// <param name="key">The key.</param>
	/// <param name="iv">The IV, or <see langword="null"/> for ECB.</param>
	/// <param name="mode">CBC or ECB.</param>
	/// <param name="data">Whole blocks.</param>
	/// <param name="encrypt">Whether to encrypt, rather than decrypt.</param>
	/// <returns>The blocks.</returns>
	private static byte[] Transform(byte[] key, byte[]? iv, CipherMode mode, byte[] data, bool encrypt)
	{
		using var aes = Aes.Create();
		aes.Mode = mode;
		aes.Padding = PaddingMode.None;
		aes.Key = key;
		if (iv is not null)
		{
			aes.IV = iv;
		}

		using var transform = encrypt ? aes.CreateEncryptor() : aes.CreateDecryptor();

		return transform.TransformFinalBlock(data, 0, data.Length);
	}

	/// <summary>Bytes padded with zeros to whole blocks, as producers pad a value before they encrypt it.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The blocks.</returns>
	private static byte[] Blocks(byte[] bytes) => [.. bytes, .. new byte[Round(bytes.Length) - bytes.Length]];

	/// <summary>Standard encryption's key ([MS-OFFCRYPTO] 2.3.4.7): SHA-1's spin of 50,000, <c>Hfinal</c>, then <c>X1</c> and <c>X2</c>.</summary>
	/// <param name="password">The password.</param>
	/// <param name="salt">The salt.</param>
	/// <param name="keyBytes">The key's bytes.</param>
	/// <returns>The key.</returns>
	private static byte[] StandardKey(string password, byte[] salt, int keyBytes)
	{
		var final = Hash("SHA1", [.. Spin("SHA1", salt, password, 50_000), .. UInt32(0)]);
		var x1 = Hash("SHA1", [.. Enumerable.Range(0, 64).Select(i => (byte)(0x36 ^ (i < final.Length ? final[i] : 0)))]);
		var x2 = Hash("SHA1", [.. Enumerable.Range(0, 64).Select(i => (byte)(0x5C ^ (i < final.Length ? final[i] : 0)))]);

		return [.. x1.Concat(x2).Take(keyBytes)];
	}

	/// <summary>Random bytes of the seeded sequence, unless they are given.</summary>
	/// <param name="random">The sequence.</param>
	/// <param name="count">The bytes.</param>
	/// <param name="given">The bytes given, or <see langword="null"/>.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Bytes(Random random, int count, byte[]? given)
	{
		if (given is not null)
		{
			return given;
		}

		var bytes = new byte[count];
		random.NextBytes(bytes);

		return bytes;
	}

	/// <summary>The padding of a package's last block.</summary>
	/// <param name="random">The seeded sequence, for random padding.</param>
	/// <param name="count">The padding's bytes: 0 to 15.</param>
	/// <returns>The bytes.</returns>
	private byte[] PadWith(Random random, int count) => Padding switch
	{
		PaddingKind.Pkcs7 => [.. Enumerable.Repeat((byte)count, count)],
		PaddingKind.Zeros => new byte[count],
		PaddingKind.Given => [.. PaddingBytes!.Take(count)],
		_ => Bytes(random, count, null),
	};

	/// <summary>
	/// A package's stream: its size in 8 bytes, then its plaintext padded to a block and encrypted a segment at a time, each
	/// by a function of its number.
	/// </summary>
	/// <param name="plaintext">The package.</param>
	/// <param name="random">The seeded sequence, for random padding.</param>
	/// <param name="segment">Encrypts a segment's blocks, given its number.</param>
	/// <returns>The stream.</returns>
	private byte[] Package(byte[] plaintext, Random random, Func<int, byte[], byte[]> segment)
	{
		var padded = plaintext.Concat(PadWith(random, Round(plaintext.Length) - plaintext.Length)).ToArray();
		var package = new List<byte>(8 + padded.Length);
		var size = new byte[8];
		BinaryPrimitives.WriteInt64LittleEndian(size, plaintext.Length);
		package.AddRange(size);
		for (var start = 0; start < padded.Length; start += SegmentSize)
		{
			package.AddRange(segment(start / SegmentSize, padded.AsSpan(start, Math.Min(SegmentSize, padded.Length - start)).ToArray()));
		}

		return [.. package];
	}

	/// <summary>Agile encryption's streams.</summary>
	/// <param name="plaintext">The package.</param>
	/// <param name="password">The password.</param>
	/// <param name="random">The seeded sequence.</param>
	/// <returns>The two streams.</returns>
	private (byte[] Info, byte[] Package) Agile(byte[] plaintext, string password, Random random)
	{
		var keyHash = HashAlgorithm;
		var encryptorHash = EncryptorHashAlgorithm ?? HashAlgorithm;
		var encryptorBits = EncryptorKeyBits ?? KeyBits;
		var keySalt = Bytes(random, SaltSize, KeySalt);
		var passwordSalt = Bytes(random, SaltSize, PasswordSalt);
		var secret = Bytes(random, KeyBits / 8, SecretKey);
		var verifierInput = Bytes(random, SaltSize, VerifierInput);
		var hmacKey = Bytes(random, HashSize(keyHash), HmacKey);

		// The package, each segment's IV the hash of keyData's salt and the segment's number.
		var package = Package(plaintext, random, (i, blocks) => Cbc(secret, Fit(Hash(keyHash, [.. keySalt, .. UInt32((uint)i)]), Block, 0x36), blocks, true));

		// The password's keys: H(Hn + blockKey), cut or padded to the key encryptor's size; its values' IV its salt.
		var spun = Spin(encryptorHash, passwordSalt, password, SpinCount);
		byte[] Key(byte[] blockKey) => Fit(Hash(encryptorHash, [.. spun, .. blockKey]), encryptorBits / 8, 0x36);
		var iv = Fit(passwordSalt, Block, 0x36);
		var values = new Values(
			Cbc(Key(VerifierInputBlock), iv, Blocks(verifierInput), true),
			Cbc(Key(VerifierValueBlock), iv, Blocks(Hash(encryptorHash, verifierInput)), true),
			Cbc(Key(KeyValueBlock), iv, Blocks(secret), true),
			Cbc(secret, Fit(Hash(keyHash, [.. keySalt, .. HmacKeyBlock]), Block, 0x36), Blocks(hmacKey), true),
			Cbc(secret, Fit(Hash(keyHash, [.. keySalt, .. HmacValueBlock]), Block, 0x36), Blocks(Hmac(keyHash, hmacKey, package)), true));
		var xml = Descriptor(keyHash, encryptorHash, encryptorBits, keySalt, passwordSalt, values);

		return ([4, 0, 4, 0, 0x40, 0, 0, 0, .. Encoding.UTF8.GetBytes(xml)], package);
	}

	/// <summary>Standard encryption's streams: the header and verifier, and the package in ECB.</summary>
	/// <param name="plaintext">The package.</param>
	/// <param name="password">The password.</param>
	/// <param name="random">The seeded sequence.</param>
	/// <returns>The two streams.</returns>
	private (byte[] Info, byte[] Package) Standard(byte[] plaintext, string password, Random random)
	{
		var salt = Bytes(random, 16, PasswordSalt);
		var verifier = Bytes(random, 16, VerifierInput);
		var key = SecretKey ?? StandardKey(password, salt, KeyBits / 8);
		var package = Package(plaintext, random, (_, blocks) => Ecb(key, blocks, true));

		var header = new List<byte>();
		header.AddRange(UInt32(0x24));
		header.AddRange(UInt32(0));
		header.AddRange(UInt32(KeyBits switch { 128 => 0x660Eu, 192 => 0x660Fu, _ => 0x6610u }));
		header.AddRange(UInt32(0x8004));
		header.AddRange(UInt32((uint)KeyBits));
		header.AddRange(UInt32(0x18));
		header.AddRange(UInt32(Reserved1));
		header.AddRange(UInt32(0));
		header.AddRange(Encoding.Unicode.GetBytes(Provider + "\0"));
		var info = new List<byte> { (byte)StandardMajor, 0, 2, 0 };
		info.AddRange(UInt32(0x24));
		info.AddRange(UInt32((uint)header.Count));
		info.AddRange(header);
		info.AddRange(UInt32(16));
		info.AddRange(salt);
		info.AddRange(Ecb(key, verifier, true));
		info.AddRange(UInt32(20));
		info.AddRange(Ecb(key, Blocks(Hash("SHA1", verifier)), true));

		return ([.. info], package);
	}

	/// <summary>The agile descriptor's XML, in the shape of its producer.</summary>
	/// <param name="keyHash"><c>keyData</c>'s hash.</param>
	/// <param name="encryptorHash">The key encryptor's hash.</param>
	/// <param name="encryptorBits">The key encryptor's key bits.</param>
	/// <param name="keySalt"><c>keyData</c>'s salt.</param>
	/// <param name="passwordSalt">The key encryptor's salt.</param>
	/// <param name="values">The encrypted values.</param>
	/// <returns>The XML.</returns>
	private string Descriptor(string keyHash, string encryptorHash, int encryptorBits, byte[] keySalt, byte[] passwordSalt, Values values)
	{
		string Of(string name, object value) => FormattableString.Invariant($"{name}=\"{value}\"");
		var keyData = new[]
		{
			Of("saltSize", keySalt.Length), Of("blockSize", Block), Of("keyBits", KeyBits), Of("hashSize", HashSize(keyHash)), Of("cipherAlgorithm", "AES"),
			Of("cipherChaining", "ChainingModeCBC"), Of("hashAlgorithm", keyHash), Of("saltValue", Convert.ToBase64String(keySalt)),
		};
		var integrity = new[] { Of("encryptedHmacKey", Convert.ToBase64String(values.HmacKey)), Of("encryptedHmacValue", Convert.ToBase64String(values.HmacValue)) };
		var encryptor = new[]
		{
			Of("spinCount", SpinCount), Of("saltSize", passwordSalt.Length), Of("blockSize", Block), Of("keyBits", encryptorBits), Of("hashSize", HashSize(encryptorHash)),
			Of("cipherAlgorithm", "AES"), Of("cipherChaining", "ChainingModeCBC"), Of("hashAlgorithm", encryptorHash), Of("saltValue", Convert.ToBase64String(passwordSalt)),
			Of("encryptedVerifierHashInput", Convert.ToBase64String(values.VerifierInput)), Of("encryptedVerifierHashValue", Convert.ToBase64String(values.VerifierValue)),
			Of("encryptedKeyValue", Convert.ToBase64String(values.KeyValue)),
		};
		var dataIntegrity = DataIntegrity;
		switch (Shape)
		{
			case DescriptorShape.Poi:
			{
				string Sorted(string[] attributes) => string.Join(" ", attributes.OrderBy(a => a, StringComparer.Ordinal));

				return Declaration + $"<encryption xmlns:p=\"{PasswordUri}\" xmlns=\"{EncryptionNamespace}\"><keyData {Sorted(keyData)}/>" +
					(dataIntegrity ? $"<dataIntegrity {Sorted(integrity)}/>" : "") +
					$"<keyEncryptors><keyEncryptor uri=\"{PasswordUri}\"><p:encryptedKey {Sorted(encryptor)}/></keyEncryptor></keyEncryptors></encryption>";
			}

			case DescriptorShape.Msoffcrypto:
			{
				var encryptorIndent = new string(' ', 28);

				return Declaration + "\n" +
					$"<encryption xmlns=\"{EncryptionNamespace}\" xmlns:p=\"{PasswordUri}\" xmlns:c=\"{CertificateNamespace}\">\n" +
					$"    <keyData {string.Join(" ", keyData.Take(4))}\n             {string.Join(" ", keyData.Skip(4))} />\n" +
					(dataIntegrity ? $"    <dataIntegrity {string.Join(" ", integrity)} />\n" : "") +
					"    <keyEncryptors>\n" +
					$"        <keyEncryptor uri=\"{PasswordUri}\">\n" +
					$"            <p:encryptedKey {string.Join(" ", encryptor.Take(4))}\n" +
					$"{encryptorIndent}{string.Join(" ", encryptor.Skip(4).Take(4))}\n" +
					$"{encryptorIndent}{string.Join(" ", encryptor.Skip(8).Take(2))}\n" +
					$"{encryptorIndent}{string.Join(" ", encryptor.Skip(10))} />\n" +
					"        </keyEncryptor>\n" +
					"    </keyEncryptors>\n" +
					"</encryption>\n";
			}

			default:
				return Declaration + "\r\n" +
					$"<encryption xmlns=\"{EncryptionNamespace}\" xmlns:p=\"{PasswordUri}\" xmlns:c=\"{CertificateNamespace}\"><keyData {string.Join(" ", keyData)}/>" +
					(dataIntegrity ? $"<dataIntegrity {string.Join(" ", integrity)}/>" : "") +
					$"<keyEncryptors><keyEncryptor uri=\"{PasswordUri}\"><p:encryptedKey {string.Join(" ", encryptor)}/></keyEncryptor></keyEncryptors></encryption>";
		}
	}

	/// <summary>The material of an encrypted file that is random: what <see cref="Recover"/> and <see cref="RecoverXls"/> read back, and <see cref="With"/> gives.</summary>
	/// <param name="SecretKey">The secret key (standard's derived key), or <see langword="null"/> for an <c>.xls</c>, whose keys come from the password alone.</param>
	/// <param name="KeySalt">Agile's <c>keyData</c> salt, or <see langword="null"/>.</param>
	/// <param name="PasswordSalt">The password's salt.</param>
	/// <param name="VerifierInput">The verifier's random input.</param>
	/// <param name="HmacKey">Agile's HMAC key, or <see langword="null"/>.</param>
	/// <param name="Padding">The bytes after the package's size in its last block; none for an <c>.xls</c>.</param>
	public sealed record Material(byte[]? SecretKey, byte[]? KeySalt, byte[] PasswordSalt, byte[] VerifierInput, byte[]? HmacKey, byte[] Padding);

	/// <summary>Agile's encrypted values.</summary>
	/// <param name="VerifierInput"><c>encryptedVerifierHashInput</c>.</param>
	/// <param name="VerifierValue"><c>encryptedVerifierHashValue</c>.</param>
	/// <param name="KeyValue"><c>encryptedKeyValue</c>.</param>
	/// <param name="HmacKey"><c>encryptedHmacKey</c>.</param>
	/// <param name="HmacValue"><c>encryptedHmacValue</c>.</param>
	private sealed record Values(byte[] VerifierInput, byte[] VerifierValue, byte[] KeyValue, byte[] HmacKey, byte[] HmacValue);
}
