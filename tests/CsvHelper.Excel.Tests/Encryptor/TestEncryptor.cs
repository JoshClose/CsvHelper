using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using CsvHelper.Excel.Tests.Compound;

namespace CsvHelper.Excel.Tests.Encryptor;

/// <summary>
/// The tests' encryptor of password-protected workbooks (Phase 10's step 7, decision 21, the plan's recommendation 26):
/// a package, its bytes given, encrypted with agile or standard encryption ([MS-OFFCRYPTO] 2.3.4) into a compound file of
/// version 3 or 4, with the producers' layouts and descriptors as knobs and decision 45's quirks. The tests make with it
/// what no committed file has (Excel for Mac's parameters, Excel 2007's standard files, sizes at every boundary), and the
/// benchmarks link it for their encrypted workbooks.
/// </summary>
/// <remarks>
/// <para>
/// <b>Only the BCL's cryptography</b> (<see cref="Aes"/>, <see cref="SHA1"/> to <see cref="SHA512"/>, <see cref="MD5"/>,
/// <see cref="HMAC"/>), never the library's <c>PasswordHash</c> or <c>BlockCipher</c>, so that a mistake they share
/// can't hide; the compound file is <see cref="TestCompoundFile"/>'s. It is checked by making POI's, Excel's and
/// msoffcrypto-tool's streams again, byte for byte, from the material <see cref="Recover"/> reads back from their files.
/// </para>
/// <para>
/// <b>Randomness</b> is seeded (<see cref="Seed"/>): salts, keys, verifiers and random padding come from
/// <see cref="Random"/>, whose seeded sequence is the same on .NET and .NET Framework, unless the material is given.
/// </para>
/// <para>
/// <b>The <c>.xls</c> half</b> (binary RC4 and RC4 CryptoAPI, a <c>FilePass</c> after the globals' <c>BOF</c> and the sheets'
/// offsets moved) is step 8's, beside its decryptor: <see cref="EncryptionKind"/> takes its kinds then.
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

	/// <summary>The encryptions it writes.</summary>
	public enum EncryptionKind
	{
		/// <summary>Agile encryption, version 4.4: an XML descriptor, AES in CBC, an HMAC.</summary>
		Agile,

		/// <summary>Standard encryption, version 2.2, 3.2 or 4.2: a binary header, AES in ECB, no integrity.</summary>
		Standard,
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

	/// <summary>Agile or standard encryption.</summary>
	public EncryptionKind Kind { get; init; } = EncryptionKind.Agile;

	/// <summary>The secret key's bits (agile's <c>keyData</c>, or standard's key): 128, 192 or 256.</summary>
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

	/// <summary>Standard encryption's major version: 2, 3 (Excel 2007's and LibreOffice's) or 4 (POI's).</summary>
	public int StandardMajor { get; init; } = 4;

	/// <summary>Standard encryption's <c>Reserved1</c>, which Excel 2007 left set once (<c>0x036A4F60</c>).</summary>
	public uint Reserved1 { get; init; }

	/// <summary>Standard encryption's provider: the Enhanced provider, or Excel 2007's "(Prototype)" one, whose header is 164 bytes.</summary>
	public string Provider { get; init; } = "Microsoft Enhanced RSA and AES Cryptographic Provider";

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

	/// <summary>The password's salt (agile's key encryptor's, or standard's verifier's), or <see langword="null"/> for a seeded one.</summary>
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
	public (byte[] Info, byte[] Package) EncryptStreams(byte[] plaintext, string password)
	{
		var random = new Random(Seed);

		return Kind == EncryptionKind.Agile ? Agile(plaintext, password, random) : Standard(plaintext, password, random);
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

	/// <summary>The material of an encrypted file that is random: what <see cref="Recover"/> reads back, and <see cref="With"/> gives.</summary>
	/// <param name="SecretKey">The secret key (standard's derived key).</param>
	/// <param name="KeySalt">Agile's <c>keyData</c> salt, or <see langword="null"/>.</param>
	/// <param name="PasswordSalt">The password's salt.</param>
	/// <param name="VerifierInput">The verifier's random input.</param>
	/// <param name="HmacKey">Agile's HMAC key, or <see langword="null"/>.</param>
	/// <param name="Padding">The bytes after the package's size in its last block.</param>
	public sealed record Material(byte[] SecretKey, byte[]? KeySalt, byte[] PasswordSalt, byte[] VerifierInput, byte[]? HmacKey, byte[] Padding);

	/// <summary>Agile's encrypted values.</summary>
	/// <param name="VerifierInput"><c>encryptedVerifierHashInput</c>.</param>
	/// <param name="VerifierValue"><c>encryptedVerifierHashValue</c>.</param>
	/// <param name="KeyValue"><c>encryptedKeyValue</c>.</param>
	/// <param name="HmacKey"><c>encryptedHmacKey</c>.</param>
	/// <param name="HmacValue"><c>encryptedHmacValue</c>.</param>
	private sealed record Values(byte[] VerifierInput, byte[] VerifierValue, byte[] KeyValue, byte[] HmacKey, byte[] HmacValue);
}
