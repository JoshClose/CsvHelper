using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Crypto;
using CsvHelper.Excel.Tests.Encryptor;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// Seeded fuzzing of password-protected packages (Phase 10's design, "Fuzzing and security"; step 18p, recommendation 42
/// of the plan of steps 14 to 21). The sources are the corpus's encrypted packages that CsvHelper.Excel decrypts
/// (<c>Files/excel-encrypted.json</c>, by enumeration, recommendation 40), each made again by the test encryptor in its
/// producer's layout and kind (agile with its cipher's key size and hash, or standard) at a spin of 1, from its plain
/// twin, so that an input costs no spin worth the name: the packages are kept small, since a large <c>keyData</c> salt
/// costs a hash of its size a segment. Each is mutated once or twice: <c>EncryptionInfo</c>'s binary header (agile's
/// version and flags; standard's header and verifier), the agile descriptor's attributes at their edges (<c>spinCount</c>
/// held to 1-10), its elements dropped or doubled, its text cut or given stray markup; the package's size, its ciphertext
/// flipped or cut at a segment's boundary, and its HMAC flipped. Each is opened with its password and read through the
/// public API (<see cref="ContainerFuzz.OutcomeAsync"/>), and must end as a read or an exception
/// <see cref="FuzzTests.IsExpected"/> takes, within the time limit, sync or async by its seed
/// (<c>CSVHELPER_EXCEL_FUZZ_ENCRYPTION</c> inputs). And the reader fuzzer's mutated workbooks
/// (<see cref="FuzzTests.MutatedWorkbook"/>), each encrypted agile or standard at a spin of 1, must end as their plain
/// twins end, read for read and error for error, but where the bytes don't start as a zip does: the plain input's sniff
/// says what it is not, and the decrypted package that it isn't a zip archive (<c>CSVHELPER_EXCEL_FUZZ_ENCRYPTED_ZIPS</c>
/// inputs).
/// <c>CSVHELPER_EXCEL_FUZZ_SEED</c> sets the first seed. The tests run alone (<see cref="TimedCollection"/>).
/// </summary>
/// <param name="output">Shows how the inputs ended.</param>
[Collection(TimedCollection.Name)]
public class EncryptionFuzzTests(ITestOutputHelper output)
{
	/// <summary>The number of mutated packages a run reads, unless <c>CSVHELPER_EXCEL_FUZZ_ENCRYPTION</c> says otherwise.</summary>
	private const int DefaultInputs = 1000;

	/// <summary>The number of encrypted fuzzed workbooks a run reads, unless <c>CSVHELPER_EXCEL_FUZZ_ENCRYPTED_ZIPS</c> says otherwise.</summary>
	private const int DefaultZips = 300;

	/// <summary>The password of every source.</summary>
	private const string Password = "secret";

	/// <summary>How a decrypted package that doesn't start as a zip ends (<see cref="ContainerFuzz.OutcomeAsync"/>).</summary>
	private const string NotAZip = "the open threw InvalidDataException: The workbook's encrypted package isn't a zip archive once decrypted, though its password verifies: it is damaged, or isn't a workbook's.";

	/// <summary>A zip's local file header's signature, <c>PK 03 04</c>, with which a decrypted package must start.</summary>
	private static readonly byte[] LocalFileHeader = [0x50, 0x4B, 0x03, 0x04];

	/// <summary>The agile descriptor's attributes the mutations change, by element.</summary>
	private static readonly (string Element, string Attribute)[] Attributes =
	[
		("keyData", "saltSize"), ("keyData", "blockSize"), ("keyData", "keyBits"), ("keyData", "hashSize"), ("keyData", "cipherAlgorithm"),
		("keyData", "cipherChaining"), ("keyData", "hashAlgorithm"), ("keyData", "saltValue"), ("dataIntegrity", "encryptedHmacKey"),
		("dataIntegrity", "encryptedHmacValue"), ("p:encryptedKey", "spinCount"), ("p:encryptedKey", "saltSize"), ("p:encryptedKey", "blockSize"),
		("p:encryptedKey", "keyBits"), ("p:encryptedKey", "hashSize"), ("p:encryptedKey", "cipherAlgorithm"), ("p:encryptedKey", "cipherChaining"),
		("p:encryptedKey", "hashAlgorithm"), ("p:encryptedKey", "saltValue"), ("p:encryptedKey", "encryptedVerifierHashInput"),
		("p:encryptedKey", "encryptedVerifierHashValue"), ("p:encryptedKey", "encryptedKeyValue"),
	];

	/// <summary>Numbers at the edges of the descriptor's counts and sizes.</summary>
	private static readonly string[] Numbers = ["0", "1", "15", "16", "17", "20", "31", "32", "48", "64", "65", "128", "192", "256", "512", "1024", "65536", "-1", "2147483648", "", "x", " 16"];

	/// <summary>Algorithms, chainings and hashes, known, refused and unknown, in the descriptor's spellings and others.</summary>
	private static readonly string[] Names = ["AES", "aes", "RC2", "DES", "3DES", "DESX", "RC4", "", "ChainingModeCBC", "ChainingModeCFB", "ChainingModeECB", "SHA1", "SHA-1", "SHA256", "SHA384", "SHA512", "MD5", "MD4", "RIPEMD-160", "WHIRLPOOL"];

	/// <summary>Markup the descriptor's text mutations insert.</summary>
	private static readonly string[] Markup = ["<!--x-->", "<x/>", "&amp;", "&#0;", "<![CDATA[", "\"", "<", ">", "<keyData/>", "<dataIntegrity/>", "<keyEncryptor uri=\"x\"/>", "<?pi?>", " xmlns=\"urn:x\""];

	/// <summary>The sources, made once.</summary>
	private static readonly Lazy<List<Source>> Sources = new(LoadSources);

	[Fact]
	public Task EndsEveryMutatedPackageAsAReadOrDamage() => ContainerFuzz.RunAsync(output, "CSVHELPER_EXCEL_FUZZ_ENCRYPTION", DefaultInputs, Input);

	[Fact]
	public Task EndsEachFuzzedWorkbookEncryptedAsItsPlainTwinEnds() => ContainerFuzz.RunAsync(output, "CSVHELPER_EXCEL_FUZZ_ENCRYPTED_ZIPS", DefaultZips, seed =>
	{
		var (description, zip) = FuzzTests.MutatedWorkbook(seed);
		var encryptors = new[] { ("agile", TestEncryptor.Excel), ("POI's agile", TestEncryptor.Poi), ("standard", TestEncryptor.LibreOffice) };
		var (kind, encryptor) = encryptors[seed % encryptors.Length];
		var bytes = (encryptor with { SpinCount = 1 }).Encrypt(zip, Password);
		var asynchronous = seed / encryptors.Length % 2 == 1;

		return new($"{description}, encrypted {kind}, {(asynchronous ? "async" : "sync")}", async () =>
		{
			var plain = await ContainerFuzz.OutcomeAsync(zip, ContainerFuzz.Options(null), asynchronous);
			var encrypted = await ContainerFuzz.OutcomeAsync(bytes, ContainerFuzz.Options(Password), asynchronous);

			// The one place a decrypted package doesn't end as its plain twin: bytes that don't start as a zip's local file
			// header are the encrypted package's own damage, where the plain input's sniff says what they are not.
			var zipped = zip.AsSpan().StartsWith(LocalFileHeader);
			var expected = zipped ? plain.Text : NotAZip;
			if (expected != encrypted.Text)
			{
				throw new XunitException($"the encrypted copy ended otherwise:\nplain:     {plain.Text}\nencrypted: {encrypted.Text}");
			}

			return zipped ? plain.Category : $"no zip's start: {plain.Category}";
		});
	});

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task EndsAPackageThatDecryptsToNoZipAsItsOwnDamage(bool async)
	{
		// The one place a decrypted package doesn't end as its plain twin (above), pinned here, since the fuzzed workbooks
		// rarely start as no zip (1 in 6,000 seeds): an empty package, markup, a compound file's signature, an empty zip's end
		// record alone, and other bytes, each encrypted agile and standard. The plain input's sniff says what each is not,
		// as an InvalidDataException or a NotSupportedException; the decrypted package is its own damage, whatever it holds.
		byte[][] plains =
		[
			[], Encoding.ASCII.GetBytes("<?xml version=\"1.0\"?><x/>"), [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, .. new byte[504]],
			[0x50, 0x4B, 0x05, 0x06, .. new byte[18]], Compounds.Pattern(5000, 1),
		];
		foreach (var plain in plains)
		{
			var twin = await ContainerFuzz.OutcomeAsync(plain, ContainerFuzz.Options(null), async);
			Assert.Matches("^the open threw (InvalidDataException|NotSupportedException): ", twin.Text);
			Assert.NotEqual(NotAZip, twin.Text);
			foreach (var encryptor in new[] { TestEncryptor.Excel, TestEncryptor.LibreOffice })
			{
				var bytes = (encryptor with { SpinCount = 1 }).Encrypt(plain, Password);
				Assert.Equal(NotAZip, (await ContainerFuzz.OutcomeAsync(bytes, ContainerFuzz.Options(Password), async)).Text);
			}
		}
	}

	/// <summary>A seed's input: a source, mutated once or twice, read sync or async.</summary>
	/// <param name="seed">The seed.</param>
	/// <returns>The input.</returns>
	private static FuzzInput Input(int seed)
	{
		var random = new Random(seed);
		var source = Sources.Value[random.Next(Sources.Value.Count)];
		var info = (byte[])source.Info.Clone();
		var package = (byte[])source.Package.Clone();
		var steps = new List<string>();
		for (var i = random.Next(1, 3); i > 0; i--)
		{
			(info, package) = Mutate(random, info, package, source.Agile, steps);
		}

		var bytes = EncryptedFiles.Pack(info, package, source.Layout());
		var asynchronous = random.Next(2) == 0;

		return new($"{source.Name}, {string.Join("; ", steps)}, {(asynchronous ? "async" : "sync")}", async () => (await ContainerFuzz.OutcomeAsync(bytes, ContainerFuzz.Options(Password), asynchronous)).Category);
	}

	/// <summary>Mutates a package's streams once, as the random numbers say, and notes how.</summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="info">The <c>EncryptionInfo</c> stream.</param>
	/// <param name="package">The <c>EncryptedPackage</c> stream.</param>
	/// <param name="agile">Whether the encryption is agile, its descriptor XML; else standard, a binary header.</param>
	/// <param name="steps">Takes the mutation's description.</param>
	/// <returns>The streams, mutated.</returns>
	private static (byte[] Info, byte[] Package) Mutate(Random random, byte[] info, byte[] package, bool agile, List<string> steps)
	{
		var kind = random.Next(100);
		if (agile && kind < 45 && info.Length > 8)
		{
			var xml = EncryptedFiles.Descriptor(info);
			var changed = MutateDescriptor(random, xml, steps);

			return (EncryptedFiles.WithDescriptor(info, changed), package);
		}

		if (kind < 60)
		{
			// The binary header: agile's version and flags; standard's version, flags, header and verifier, each field at its edges.
			var fields = agile ? new[] { 0, 2, 4 } : new[] { 0, 2, 4, 8, 12, 16, 20, 24, 28, 32, 36, 40, info.Length - 72, info.Length - 52, info.Length - 36, info.Length - 32 };
			var at = fields[random.Next(fields.Length)];
			if (random.Next(8) == 0)
			{
				var length = random.Next(info.Length);
				steps.Add($"EncryptionInfo cut to {length} bytes");

				return (info.AsSpan(0, length).ToArray(), package);
			}

			if (at >= 0 && at + 4 <= info.Length)
			{
				var value = new uint[] { 0, 1, 2, 3, 4, 5, 16, 20, 32, 0x24, 0x40, 0x660E, 0x660F, 0x6610, 0x6801, 0x8004, 0x800C, 40, 128, 192, 256, 0xFFFF, 0x7FFFFFFF, 0xFFFFFFFF, (uint)random.Next() }[random.Next(25)];
				if (at < 8 && at != 4)
				{
					BinaryPrimitives.WriteUInt16LittleEndian(info.AsSpan(at), (ushort)value);
				}
				else
				{
					BinaryPrimitives.WriteUInt32LittleEndian(info.AsSpan(at), value);
				}

				steps.Add($"EncryptionInfo's field at {at} {value}");

				return (info, package);
			}
		}

		if (kind < 70 && package.Length >= 8)
		{
			var stored = BinaryPrimitives.ReadUInt64LittleEndian(package);
			var size = new[] { 0UL, 1UL, stored - 1, stored + 1, stored + 15, stored + 16, (ulong)package.Length - 8, (ulong)package.Length, stored + 4096, 1UL << 32, 1UL << 63, ulong.MaxValue }[random.Next(12)];
			BinaryPrimitives.WriteUInt64LittleEndian(package, size);
			steps.Add($"the package's size {size}");

			return (info, package);
		}

		if (kind < 85 && package.Length > 8)
		{
			var count = random.Next(1, 5);
			for (var i = 0; i < count; i++)
			{
				package[8 + random.Next(package.Length - 8)] ^= (byte)random.Next(1, 256);
			}

			steps.Add($"{count} ciphertext bytes flipped");

			return (info, package);
		}

		// At a segment's boundary, a byte and a block either side; or, in a package of one segment, at an AES block's.
		var segments = (package.Length - 8) / TestEncryptor.SegmentSize;
		var unit = segments > 0 ? TestEncryptor.SegmentSize : 16;
		var units = Math.Max(1, (package.Length - 8) / unit);
		var cut = Math.Max(0, Math.Min(package.Length, 8 + (random.Next(units + 1) * unit) + new[] { -16, -1, 0, 1, 16 }[random.Next(5)]));
		steps.Add($"the package cut to {cut} bytes");

		return (info, package.AsSpan(0, cut).ToArray());
	}

	/// <summary>Mutates an agile descriptor once: an attribute at its edges, an element dropped or doubled, its text cut, or stray markup.</summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="xml">The descriptor.</param>
	/// <param name="steps">Takes the mutation's description.</param>
	/// <returns>The descriptor, mutated.</returns>
	private static string MutateDescriptor(Random random, string xml, List<string> steps)
	{
		var kind = random.Next(10);
		var (element, attribute) = Attributes[random.Next(Attributes.Length)];
		var tag = xml.IndexOf("<" + element + " ", StringComparison.Ordinal);
		if (kind < 6 && tag >= 0 && xml.IndexOf('>', tag) > 0)
		{
			var value = attribute switch
			{
				// Held to 1-10, so that no input spins for seconds.
				"spinCount" => random.Next(1, 11).ToString(CultureInfo.InvariantCulture),
				"cipherAlgorithm" or "cipherChaining" or "hashAlgorithm" => Names[random.Next(Names.Length)],
				"saltValue" or "encryptedHmacKey" or "encryptedHmacValue" or "encryptedVerifierHashInput" or "encryptedVerifierHashValue" or "encryptedKeyValue" => Base64(random, Value(xml, element, attribute)),
				_ => Numbers[random.Next(Numbers.Length)],
			};
			steps.Add($"{element}'s {attribute} \"{value}\"");

			return AgileEncryptionTests.Set(xml, element, attribute, value);
		}

		if (kind < 8)
		{
			var name = new[] { "keyData", "dataIntegrity", "keyEncryptors", "keyEncryptor", "p:encryptedKey" }[random.Next(5)];
			var match = Regex.Match(xml, "<" + Regex.Escape(name) + @"[\s/>]");
			if (match.Success)
			{
				var start = match.Index;
				var end = ElementEnd(xml, start, name);
				var doubled = random.Next(2) == 0;
				steps.Add($"{name} {(doubled ? "doubled" : "dropped")}");

				return doubled ? xml.Insert(end, xml.Substring(start, end - start)) : xml.Remove(start, end - start);
			}
		}

		if (kind < 9)
		{
			var length = random.Next(xml.Length);
			steps.Add($"the descriptor cut to {length} characters");

			return xml.Substring(0, length);
		}

		var token = Markup[random.Next(Markup.Length)];
		var at = random.Next(xml.Length + 1);
		steps.Add($"\"{token}\" at {at} of the descriptor");

		return xml.Insert(at, token);
	}

	/// <summary>A base64 value for a binary attribute: the old one's bytes with one flipped, or bytes of an edge length, or text that isn't base64.</summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="old">The attribute's old value.</param>
	/// <returns>The value.</returns>
	private static string Base64(Random random, string old)
	{
		switch (random.Next(4))
		{
			case 0:
				byte[] bytes;
				try
				{
					bytes = Convert.FromBase64String(old);
				}
				catch (FormatException)
				{
					// An earlier mutation's text that isn't base64.
					bytes = [];
				}

				if (bytes.Length > 0)
				{
					bytes[random.Next(bytes.Length)] ^= (byte)random.Next(1, 256);
				}

				return Convert.ToBase64String(bytes);
			case 1:
				return new[] { "", "@@@@", "AA=", "A", "AAAA AAAA", "====" }[random.Next(6)];
			default:
				var length = new[] { 0, 1, 15, 16, 17, 20, 32, 48, 64, 65, 1000 }[random.Next(11)];
				var made = new byte[length];
				random.NextBytes(made);

				return Convert.ToBase64String(made);
		}
	}

	/// <summary>An attribute's value in the first element of a name.</summary>
	/// <param name="xml">The descriptor.</param>
	/// <param name="element">The element's qualified name.</param>
	/// <param name="attribute">The attribute.</param>
	/// <returns>The value, or empty when the element has none.</returns>
	private static string Value(string xml, string element, string attribute)
	{
		var start = xml.IndexOf("<" + element + " ", StringComparison.Ordinal);
		var end = xml.IndexOf('>', start);
		var at = xml.IndexOf(" " + attribute + "=\"", start, StringComparison.Ordinal);
		if (at < 0 || at > end)
		{
			return "";
		}

		var from = at + attribute.Length + 3;

		return xml.Substring(from, xml.IndexOf('"', from) - from);
	}

	/// <summary>Where an element that starts at an offset ends: after its <c>/&gt;</c>, or after its end tag.</summary>
	/// <param name="xml">The descriptor.</param>
	/// <param name="start">Where its start tag starts.</param>
	/// <param name="name">Its qualified name.</param>
	/// <returns>The offset after it.</returns>
	private static int ElementEnd(string xml, int start, string name)
	{
		var close = xml.IndexOf('>', start);
		if (close < 0)
		{
			// A descriptor cut by an earlier mutation.
			return xml.Length;
		}

		if (xml[close - 1] == '/')
		{
			return close + 1;
		}

		var end = xml.IndexOf("</" + name + ">", close, StringComparison.Ordinal);

		return end < 0 ? close + 1 : end + name.Length + 3;
	}

	/// <summary>
	/// The sources: each encrypted package of the corpus that CsvHelper.Excel decrypts, made again by the test encryptor in
	/// its producer's layout and kind at a spin of 1, from its plain twin (Excel's <c>.xlsb</c> from Excel's own
	/// <c>.xlsb</c> save of the twin; Excel's saves of one cell, which have none, from POI's <c>tiny.xlsx</c>), its two
	/// streams kept apart for the mutations.
	/// </summary>
	/// <returns>The sources.</returns>
	private static List<Source> LoadSources()
	{
		var sources = new List<Source>();
		foreach (var entry in EncryptedFiles.Decrypted)
		{
			var encryptor = EncryptorOf(entry);
			var twin = entry.File.EndsWith(".xlsb", StringComparison.Ordinal) ? "excel/binary.xlsb" : EncryptedFiles.PlainTwin(entry) ?? "poi/tiny.xlsx";
			var (info, package) = encryptor.EncryptStreams(File.ReadAllBytes(CorpusFiles.PathOf(twin)), Password);
			sources.Add(new($"{entry.File}'s kind ({entry.Encryption}, spin 1) over {twin}", info, package, encryptor.Kind == TestEncryptor.EncryptionKind.Agile, encryptor.Container));
		}

		// 15 when step 18p was built; a decryptable package lane K adds joins them.
		Assert.True(sources.Count >= 15, $"{sources.Count} sources");

		return sources;
	}

	/// <summary>The test encryptor of a corpus package's producer and kind, at a spin of 1.</summary>
	/// <param name="entry">The package's entry.</param>
	/// <returns>The encryptor.</returns>
	private static TestEncryptor EncryptorOf(Crypto.EncryptedFile entry)
	{
		var producer = CsvHelper.Excel.Corpus.Encrypted.Find(entry.File)!.Producer;
		var preset = producer.StartsWith("Apache POI", StringComparison.Ordinal) ? TestEncryptor.Poi
			: producer.StartsWith("msoffcrypto", StringComparison.Ordinal) ? TestEncryptor.Msoffcrypto
			: producer.StartsWith("LibreOffice", StringComparison.Ordinal) ? TestEncryptor.LibreOffice
			: TestEncryptor.Excel;
		if (entry.File.Contains("windows-v4"))
		{
			preset = preset with { Container = () => new TestCompoundFile { Version = 4 } };
		}

		// "agile, AES-256, SHA-512" or "standard, AES-128, SHA-1".
		var parts = entry.Encryption.Split([", "], StringSplitOptions.None);

		return preset with
		{
			Kind = parts[0] == "standard" ? TestEncryptor.EncryptionKind.Standard : TestEncryptor.EncryptionKind.Agile,
			KeyBits = int.Parse(parts[1].Substring("AES-".Length), CultureInfo.InvariantCulture),
			HashAlgorithm = parts[2].Replace("-", ""),
			SpinCount = 1,
		};
	}

	/// <summary>A package the inputs start from.</summary>
	/// <param name="Name">Where it comes from.</param>
	/// <param name="Info">Its <c>EncryptionInfo</c> stream.</param>
	/// <param name="Package">Its <c>EncryptedPackage</c> stream.</param>
	/// <param name="Agile">Whether its encryption is agile.</param>
	/// <param name="Layout">Makes its producer's compound file.</param>
	private sealed record Source(string Name, byte[] Info, byte[] Package, bool Agile, Func<TestCompoundFile> Layout);
}
