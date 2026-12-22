using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Encryptor;
using CsvHelper.Excel.Tests.Xlsb;
using Microsoft.Win32;

namespace CsvHelper.Excel.Tests.Crypto;

/// <summary>
/// The encrypted workbooks under Windows' FIPS policy, "Use FIPS compliant algorithms for encryption, hashing, and
/// signing": every workbook of the corpus that CsvHelper.Excel reads without the policy, and the test encryptor's of every
/// hash, cipher and key size it decrypts (agile, standard, binary RC4 and RC4 CryptoAPI), each read as it reads without the
/// policy, or refused with <see cref="PasswordHash.Refused"/>'s <see cref="NotSupportedException"/> for an algorithm the
/// policy refuses, never another exception. Which, for each build of the library, <see cref="Refusals"/> says.
/// </summary>
/// <remarks>
/// <para>
/// <b>The stand-in</b>, on .NET Framework, every run: an application domain of its own, made with the test domain's setup
/// so that its binding redirects apply, in which mscorlib's cached policy (<c>CryptoConfig</c>'s
/// <c>s_fipsAlgorithmPolicy</c> and <c>s_haveFipsAlgorithmPolicy</c>) is set, so that
/// <see cref="CryptoConfig.AllowOnlyFipsAlgorithms"/> is true there and nowhere else. Once with
/// <c>Switch.System.Security.Cryptography.UseLegacyFipsThrow</c> set, as an app that targets .NET Framework 4.7.2 or earlier
/// runs, whose managed classes throw under the policy; once with it clear, as an app that targets 4.8 runs, where they
/// don't. Both are set before anything in the domain makes an algorithm, which reads them once.
/// </para>
/// <para>
/// <b>The real policy</b>, only when <c>CSVHELPER_EXCEL_FIPS</c> is <c>1</c> (<see cref="FipsPolicyTheoryAttribute"/>):
/// CI's last step turns the policy on, on its throwaway runner, and runs these tests on .NET Framework and .NET 10. Each
/// checks first that the policy is in effect, then reads in the test's own process. xunit's domain targets 4.8, so the
/// switch is clear there; on .NET Framework the workbooks are read again in a domain with the switch set and the machine's
/// policy, as the stand-in's other domain reads them.
/// </para>
/// <para>
/// <b>The encryptor's workbooks</b> are made, on .NET Framework, in a domain whose policy is cleared, since the encryptor
/// uses the BCL's managed classes, which a real policy may refuse; on .NET, in the test's own process.
/// </para>
/// </remarks>
#if NETFRAMEWORK
public class FipsPolicyTests : IClassFixture<FipsPolicyTests.PolicyDomains>
#else
public class FipsPolicyTests
#endif
{
	/// <summary>The password of every workbook the encryptor makes.</summary>
	private const string Password = "secret";

	/// <summary>The plain package the encryptor encrypts, and its workbooks read as.</summary>
	private const string BasicXlsx = "excel/basic.xlsx";

	/// <summary>The plain <c>.xls</c> whose <c>Workbook</c> stream the encryptor encrypts, and its workbooks read as.</summary>
	private const string BasicXls = "excel/basic.xls";

	/// <summary>
	/// The one cell of Excel's saves that have no twin (a long, a Unicode and the default password, and a password to modify
	/// too), as <c>EncryptedCorpusTests</c> reads them.
	/// </summary>
	private const string Protected = "Sheet1!1: protected";

	/// <summary>The AppContext switch with which .NET Framework 4.8 refuses the managed algorithms under the policy, as 4.7.2 did.</summary>
	private const string LegacyFipsThrow = "Switch.System.Security.Cryptography.UseLegacyFipsThrow";

	/// <summary>The start of <see cref="PasswordHash.Refused"/>'s message, before the algorithm's name.</summary>
	private const string RefusalStart = "CsvHelper.Excel can't use ";

	/// <summary>What follows the algorithm's name in <see cref="PasswordHash.Refused"/>'s message.</summary>
	private const string RefusalPolicy = " here: the system's cryptography policy (such as Windows' FIPS mode, \"Use FIPS compliant algorithms";

	/// <summary>The registry key of Windows' FIPS policy, whose value <c>Enabled</c> is 1 when it is on.</summary>
	private const string PolicyKey = @"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Lsa\FipsAlgorithmPolicy";

	/// <summary>
	/// The build of CsvHelper.Excel the tests run against, by its <see cref="TargetFrameworkAttribute"/>:
	/// <c>.NETFramework,Version=v4.7</c>, <c>.NETCoreApp,Version=v10.0</c>, <c>.NETStandard,Version=v2.0</c> and so on.
	/// </summary>
	private static readonly string LibraryBuild = typeof(ExcelWorkbook).Assembly.GetCustomAttribute<TargetFrameworkAttribute>()!.FrameworkName;

	/// <summary>Whether the tests run on .NET Framework, which applies the policy, rather than .NET, which doesn't.</summary>
	private static readonly bool OnNetFramework = RuntimeInformation.FrameworkDescription.StartsWith(".NET Framework", StringComparison.Ordinal);

	/// <summary>
	/// The algorithms the policy refuses CsvHelper.Excel, by the build of the library (<see cref="LibraryBuild"/>), the
	/// runtime it runs on and, on .NET Framework, whether <c>UseLegacyFipsThrow</c> is set (<see cref="BuildKey"/>). A
	/// workbook that needs one is refused, by <see cref="PasswordHash.Refused"/>'s exception naming the first it needs
	/// (<see cref="Workbook.Algorithms"/>); every other reads as it does without the policy. The rows of .NET Framework are
	/// what the stand-in observes, with the switch set and clear; those of .NET, where the stand-in can't run, what a runtime
	/// that doesn't enforce the policy should give, which only CI's run under the real policy checks.
	/// </summary>
	private static readonly Dictionary<string, string[]> Refusals = new(StringComparer.Ordinal)
	{
		// net47, the switch set (an app that targets 4.7.2 or earlier): .NET Framework refuses every algorithm FIPS 140 doesn't
		// approve, and MD5 isn't approved (FIPS 180-4's hashes are SHA-1 and SHA-2): MD5Cng's constructor throws
		// InvalidOperationException, so binary RC4's keys, MD5's, are refused. SHA-1 and SHA-2 are approved, and the library
		// makes them as the CNG classes, which the policy allows (PasswordHash, and PackageHmac's HMAC by hand over them); AES
		// is approved, as AesCryptoServiceProvider (BlockCipher). RC4 isn't approved either, but it is the library's own loop
		// (Rc4), not a class the policy sees, so RC4 CryptoAPI's SHA-1 keys and its .xls read.
		[".NETFramework,Version=v4.7 on .NET Framework, UseLegacyFipsThrow"] = ["MD5"],

		// net47, the switch clear (an app that targets 4.8): 4.8 throws for no algorithm under the policy, MD5Cng's included,
		// so every workbook reads.
		[".NETFramework,Version=v4.7 on .NET Framework"] = [],

		// .NET doesn't enforce Windows' FIPS policy, so every workbook should read; only CI's run under the real policy checks
		// it.
		[".NETCoreApp,Version=v8.0 on .NET"] = [],
		[".NETCoreApp,Version=v10.0 on .NET"] = [],

		// netstandard2.0 on .NET Framework (CsvHelper.Excel.Standard.Tests' net48, as .NET Framework 4.6.2 apps get it): the
		// build makes its hashes and HMACs with IncrementalHash and AES with Aes.Create(), which .NET Framework makes as the
		// CNG or provider classes the policy allows, and MD5 as a class that refuses it with the switch set: the net47 build's
		// rows.
		[".NETStandard,Version=v2.0 on .NET Framework, UseLegacyFipsThrow"] = ["MD5"],
		[".NETStandard,Version=v2.0 on .NET Framework"] = [],

		// netstandard2.1 on .NET (CsvHelper.Excel.Standard.Tests' net10.0, as .NET 6 and 7 apps get it): as with .NET's builds,
		// every workbook should read; only CI's run under the real policy checks it. No suite runs netstandard2.0 on .NET, so it
		// has no row.
		[".NETStandard,Version=v2.1 on .NET"] = [],
	};

	/// <summary>Every workbook the tests read, by its name.</summary>
	private static readonly Dictionary<string, Workbook> Catalog = BuildCatalog();

	/// <summary>The encryptor's workbooks, by their names, made when a test first needs one.</summary>
	private static readonly Lazy<Dictionary<string, byte[]>> Made = new(MakeEncrypted);

#if NETFRAMEWORK
	/// <summary>The domains of the stand-in, and of the real policy with the switch set.</summary>
	private readonly PolicyDomains domains;

	/// <summary>Creates the tests, with the domains, which the class's tests share.</summary>
	/// <param name="domains">The domains.</param>
	public FipsPolicyTests(PolicyDomains domains)
	{
		this.domains = domains;
	}
#endif

	/// <summary>The workbooks' names.</summary>
	/// <returns>The names, the corpus's first.</returns>
	public static TheoryData<string> WorkbookNames() => new(Catalog.Keys);

	/// <summary>Each workbook's name with each value of <c>UseLegacyFipsThrow</c>.</summary>
	/// <returns>The cases.</returns>
	public static TheoryData<string, bool> StandInCases()
	{
		var data = new TheoryData<string, bool>();
		foreach (var name in Catalog.Keys)
		{
			data.Add(name, false);
			data.Add(name, true);
		}

		return data;
	}

	/// <summary>
	/// Checks that the tests run the builds of CsvHelper, CsvHelper.Linq and CsvHelper.Excel their project means, so that a
	/// reference that brought another build fails here, and that the expectations have a row for that build, under both values
	/// of the switch on .NET Framework, so that a run under the real policy doesn't find one missing.
	/// </summary>
	[Fact]
	public void HasExpectationsForTheBuildItRuns()
	{
		// CsvHelper.Excel.Tests runs the net47 builds on net48 and its own on net8.0 and net10.0; CsvHelper.Excel.Standard.Tests
		// the netstandard2.0 builds on net48 and the netstandard2.1 builds on net10.0.
		var standard = typeof(FipsPolicyTests).Assembly.GetName().Name == "CsvHelper.Excel.Standard.Tests";
		var expected = standard
			? (OnNetFramework ? ".NETStandard,Version=v2.0" : ".NETStandard,Version=v2.1")
			: (OnNetFramework ? ".NETFramework,Version=v4.7" : $".NETCoreApp,Version=v{Environment.Version.Major}.0");
		foreach (var library in new[] { typeof(CsvReader), typeof(CsvHelper.Linq.CsvEnumerable), typeof(ExcelWorkbook) })
		{
			var build = library.Assembly.GetCustomAttribute<TargetFrameworkAttribute>()!.FrameworkName;
			Assert.True(build == expected, $"{library.Assembly.GetName().Name} is its {build} build, where the project means {expected}.");
		}

		var switches = OnNetFramework ? new[] { false, true } : new[] { false };
		foreach (var legacyFipsThrow in switches)
		{
			var key = BuildKey(OnNetFramework, legacyFipsThrow);
			Assert.True(Refusals.ContainsKey(key), $"FipsPolicyTests.Refusals has no row for {key}.");
		}
	}

#if NETFRAMEWORK
	/// <summary>
	/// Reads each workbook in a domain under the stand-in policy, with <c>UseLegacyFipsThrow</c> set or clear, and checks
	/// that it reads as without the policy, or is refused for the algorithm <see cref="Refusals"/> says.
	/// </summary>
	/// <param name="workbook">The workbook's name.</param>
	/// <param name="legacyFipsThrow">Whether the switch is set in the domain.</param>
	[Theory]
	[MemberData(nameof(StandInCases))]
	public void ReadsEachWorkbookUnderTheStandIn(string workbook, bool legacyFipsThrow)
	{
		// The stand-in is in force: the policy is on, the switch has its value, and .NET Framework acts on both.
		Assert.Equal(PolicyReport(legacyFipsThrow), domains.Report(legacyFipsThrow, true));

		var entry = Catalog[workbook];
		Assert.Equal(Expected(entry, BuildKey(true, legacyFipsThrow)), domains.Read(legacyFipsThrow, true, Bytes(entry), entry.Password));
	}

	/// <summary>
	/// Reads each workbook under Windows' real FIPS policy, which CI's last step turns on, in a domain with
	/// <c>UseLegacyFipsThrow</c> set, after it checks that the policy is in effect, and checks that it reads as without the
	/// policy, or is refused for the algorithm <see cref="Refusals"/> says: the stand-in's row of the switch, under the real
	/// policy, which the test's own domain, whose switch is clear, doesn't reach.
	/// </summary>
	/// <param name="workbook">The workbook's name.</param>
	[FipsPolicyTheory]
	[MemberData(nameof(WorkbookNames))]
	public void ReadsEachWorkbookUnderTheRealPolicyWithTheLegacySwitch(string workbook)
	{
		AssertThePolicyIsInEffect();

		// The machine's policy, not the stand-in's, is in force in the domain, and .NET Framework acts on it and the switch.
		Assert.Equal(PolicyReport(true), domains.Report(true, false));

		var entry = Catalog[workbook];
		Assert.Equal(Expected(entry, BuildKey(true, true)), domains.Read(true, false, Bytes(entry), entry.Password));
	}

	/// <summary>
	/// What a domain under the policy reports (<see cref="DomainRunner.ApplyThePolicy"/>): the policy on, the switch's value,
	/// <see cref="SHA256.Create()"/> the CNG class, as .NET Framework maps it under the policy, and the managed
	/// <see cref="SHA256Managed"/> refused under the switch alone.
	/// </summary>
	/// <param name="legacyFipsThrow">Whether the switch is set in the domain.</param>
	/// <returns>The report.</returns>
	private static string PolicyReport(bool legacyFipsThrow) =>
		$"AllowOnlyFipsAlgorithms True, UseLegacyFipsThrow {legacyFipsThrow}, SHA256.Create() SHA256Cng, new SHA256Managed() {(legacyFipsThrow ? "refused" : "made")}";
#endif

	/// <summary>
	/// Reads each workbook in the test's own process under Windows' real FIPS policy, which CI's last step turns on, after it
	/// checks that the policy is in effect, and checks that it reads as without the policy, or is refused for the algorithm
	/// <see cref="Refusals"/> says for the build and, on .NET Framework, the switch's value in this domain.
	/// </summary>
	/// <param name="workbook">The workbook's name.</param>
	[FipsPolicyTheory]
	[MemberData(nameof(WorkbookNames))]
	public void ReadsEachWorkbookUnderTheRealPolicy(string workbook)
	{
		var legacyFipsThrow = AssertThePolicyIsInEffect();

		var entry = Catalog[workbook];
		Assert.Equal(Expected(entry, BuildKey(OnNetFramework, legacyFipsThrow)), Outcome(Bytes(entry), entry.Password));
	}

	/// <summary>The key of <see cref="Refusals"/> for the library's build on a runtime.</summary>
	/// <param name="netFramework">Whether the runtime is .NET Framework.</param>
	/// <param name="legacyFipsThrow">Whether <c>UseLegacyFipsThrow</c> is set, which only .NET Framework reads.</param>
	/// <returns>The key, such as <c>.NETFramework,Version=v4.7 on .NET Framework, UseLegacyFipsThrow</c>.</returns>
	private static string BuildKey(bool netFramework, bool legacyFipsThrow)
	{
		if (!netFramework)
		{
			return LibraryBuild + " on .NET";
		}

		return LibraryBuild + " on .NET Framework" + (legacyFipsThrow ? ", UseLegacyFipsThrow" : "");
	}

	/// <summary>
	/// What reading a workbook should give under the policy: <c>refused</c> and the first algorithm it needs that the build
	/// refuses, or <c>reads:</c> and the records of its plain workbook.
	/// </summary>
	/// <param name="workbook">The workbook.</param>
	/// <param name="build">The key of <see cref="Refusals"/>.</param>
	/// <returns>The outcome, as <see cref="Outcome"/> gives it.</returns>
	private static string Expected(Workbook workbook, string build)
	{
		Assert.True(Refusals.TryGetValue(build, out var refused), $"FipsPolicyTests.Refusals has no row for {build}.");
		var first = workbook.Algorithms.FirstOrDefault(a => refused!.Contains(a, StringComparer.Ordinal));
		if (first is not null)
		{
			return "refused " + first;
		}

		return Reads(workbook.Plain is null ? [Protected] : EncryptedFiles.ReadSheetsAsync(workbook.Plain, null, false).GetAwaiter().GetResult());
	}

	/// <summary>
	/// Opens a workbook with its password, and reads every worksheet: <c>reads:</c> and the records; or, when it throws,
	/// <c>refused</c> and the algorithm for <see cref="PasswordHash.Refused"/>'s exception, exactly a
	/// <see cref="NotSupportedException"/> whose message starts as that one's, or <c>threw</c>, the exception's type and its
	/// message for any other.
	/// </summary>
	/// <param name="bytes">The workbook's bytes.</param>
	/// <param name="password">Its password.</param>
	/// <returns>The outcome.</returns>
	private static string Outcome(byte[] bytes, string password)
	{
		try
		{
			using var workbook = ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = password });

			return Reads(EncryptedFiles.ReadSheetsAsync(workbook, false).GetAwaiter().GetResult());
		}
		catch (Exception e)
		{
			var end = e.Message.IndexOf(RefusalPolicy, StringComparison.Ordinal);
			if (e.GetType() == typeof(NotSupportedException) && e.Message.StartsWith(RefusalStart, StringComparison.Ordinal) && end > RefusalStart.Length)
			{
				return "refused " + e.Message.Substring(RefusalStart.Length, end - RefusalStart.Length);
			}

			return $"threw {e.GetType().FullName}: {e.Message}";
		}
	}

	/// <summary>The outcome of a workbook that reads.</summary>
	/// <param name="records">Its records, as <see cref="EncryptedFiles.ReadSheetsAsync(ExcelWorkbook, bool)"/> gives them.</param>
	/// <returns>The outcome: <c>reads:</c>, then each record on a line of its own.</returns>
	private static string Reads(IEnumerable<string> records) => "reads:\n" + string.Join("\n", records);

	/// <summary>
	/// Checks that Windows' FIPS policy is in effect for the test's process: on .NET Framework, that
	/// <see cref="CryptoConfig.AllowOnlyFipsAlgorithms"/> is true; on .NET, which doesn't read the policy, that its registry
	/// value is 1.
	/// </summary>
	/// <returns>On .NET Framework, whether <c>UseLegacyFipsThrow</c> is set in this domain; on .NET, <see langword="false"/>.</returns>
	private static bool AssertThePolicyIsInEffect()
	{
		if (OnNetFramework)
		{
			Assert.True(CryptoConfig.AllowOnlyFipsAlgorithms, "CSVHELPER_EXCEL_FIPS is 1, but Windows' FIPS policy isn't in effect: CryptoConfig.AllowOnlyFipsAlgorithms is false.");
			AppContext.TryGetSwitch(LegacyFipsThrow, out var legacyFipsThrow);

			return legacyFipsThrow;
		}

		var enabled = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? Registry.GetValue(PolicyKey, "Enabled", null) : "not Windows";
		Assert.True(enabled is 1, $"CSVHELPER_EXCEL_FIPS is 1, but Windows' FIPS policy isn't on: {PolicyKey}'s Enabled is {enabled ?? "missing"}.");

		return false;
	}

	/// <summary>A workbook's bytes: a corpus file's, or the encryptor's.</summary>
	/// <param name="workbook">The workbook.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Bytes(Workbook workbook) =>
		workbook.Make is null ? File.ReadAllBytes(CorpusFiles.PathOf(workbook.Name)) : Made.Value[workbook.Name];

	/// <summary>
	/// The workbooks: the corpus's that CsvHelper.Excel reads without the policy (every encrypted package but POI's 3DES, RC2,
	/// CFB and MD5, and every encrypted <c>.xls</c> but XOR obfuscation's), then the encryptor's of every hash and key size
	/// of agile encryption, of every key size of standard encryption and of RC4 CryptoAPI, and of binary RC4, which has one.
	/// </summary>
	/// <returns>The workbooks, by their names.</returns>
	private static Dictionary<string, Workbook> BuildCatalog()
	{
		var workbooks = new List<Workbook>();
		foreach (var file in EncryptedFiles.Decrypted.Concat(EncryptedFiles.DecryptedXls))
		{
			workbooks.Add(new Workbook(file.File, file.Password, PlainOf(file), AlgorithmsOf(file.Encryption), null));
		}

		// Agile: each hash of keyData and the password's key, each AES key size, at a spin of 1; and Excel for Mac's keys of
		// their own, keyData AES-128 and SHA-1, the password's AES-256 and SHA-512, whose hashes are made in another order.
		foreach (var hash in new[] { "SHA1", "SHA256", "SHA384", "SHA512" })
		{
			foreach (var bits in new[] { 128, 192, 256 })
			{
				var encryptor = new TestEncryptor { KeyBits = bits, HashAlgorithm = hash, SpinCount = 1 };
				workbooks.Add(EncryptorWorkbook($"agile, AES-{bits}, {hash}", BasicXlsx, Agile(hash, hash), () => encryptor.Encrypt(Plain(BasicXlsx), Password)));
			}
		}

		var mac = new TestEncryptor { KeyBits = 128, HashAlgorithm = "SHA1", EncryptorKeyBits = 256, EncryptorHashAlgorithm = "SHA512", SpinCount = 1 };
		workbooks.Add(EncryptorWorkbook("agile, AES-128, SHA1, the password's key AES-256, SHA512", BasicXlsx, Agile("SHA1", "SHA512"), () => mac.Encrypt(Plain(BasicXlsx), Password)));

		// Standard: SHA-1, each AES key size.
		foreach (var bits in new[] { 128, 192, 256 })
		{
			var encryptor = new TestEncryptor { Kind = TestEncryptor.EncryptionKind.Standard, KeyBits = bits };
			workbooks.Add(EncryptorWorkbook($"standard, AES-{bits}, SHA1", BasicXlsx, ["SHA1", "AES"], () => encryptor.Encrypt(Plain(BasicXlsx), Password)));
		}

		// An .xls's binary RC4, MD5's keys of 128 bits from a base of 40; and RC4 CryptoAPI, SHA-1's keys of 40 to 128 bits.
		workbooks.Add(EncryptorWorkbook("binary RC4", BasicXls, ["MD5"], () => TestEncryptor.LibreOfficeXls.EncryptXls(PlainWorkbook(), Password)));
		for (var bits = 40; bits <= 128; bits += 8)
		{
			var encryptor = TestEncryptor.ExcelXls with { KeyBits = bits };
			workbooks.Add(EncryptorWorkbook($"RC4 CryptoAPI, {bits}-bit", BasicXls, ["SHA1"], () => encryptor.EncryptXls(PlainWorkbook(), Password)));
		}

		return workbooks.ToDictionary(w => w.Name, StringComparer.Ordinal);
	}

	/// <summary>A workbook of the encryptor's, with <see cref="Password"/>.</summary>
	/// <param name="encryption">Its encryption, which its name gives after its plain workbook's.</param>
	/// <param name="plain">The plain workbook it is made from, and reads as.</param>
	/// <param name="algorithms">The algorithms the library makes to read it, in order.</param>
	/// <param name="make">Makes it.</param>
	/// <returns>The workbook.</returns>
	private static Workbook EncryptorWorkbook(string encryption, string plain, string[] algorithms, Func<byte[]> make) =>
		new($"{plain} (encryptor: {encryption})", Password, plain, algorithms, make);

	/// <summary>
	/// The algorithms the library makes to read an agile workbook, in order: the password's key's hash, AES, then keyData's
	/// hash, and its HMAC, named as <see cref="PasswordHash.Refused"/> names them.
	/// </summary>
	/// <param name="keyDataHash">keyData's hash, by its <see cref="HashAlgorithmName"/>'s name.</param>
	/// <param name="passwordHash">The password's key's hash.</param>
	/// <returns>The algorithms.</returns>
	private static string[] Agile(string keyDataHash, string passwordHash) => [passwordHash, "AES", keyDataHash, "HMAC" + keyDataHash];

	/// <summary>The algorithms the library makes to read a corpus workbook, by its recorded encryption.</summary>
	/// <param name="encryption">The encryption, as <c>Files/excel-encrypted.json</c> records it.</param>
	/// <returns>The algorithms, in order.</returns>
	/// <exception cref="ArgumentException">The encryption is one these tests don't know.</exception>
	private static string[] AlgorithmsOf(string encryption)
	{
		if (encryption == "binary RC4")
		{
			return ["MD5"];
		}

		if (encryption.StartsWith("RC4 CryptoAPI, ", StringComparison.Ordinal))
		{
			return ["SHA1"];
		}

		var hash = encryption.Substring(encryption.LastIndexOf(", ", StringComparison.Ordinal) + 2).Replace("-", "");
		if (encryption.StartsWith("standard, AES-", StringComparison.Ordinal) && hash == "SHA1")
		{
			return ["SHA1", "AES"];
		}

		if (encryption.StartsWith("agile, AES-", StringComparison.Ordinal) && hash.StartsWith("SHA", StringComparison.Ordinal))
		{
			return Agile(hash, hash);
		}

		throw new ArgumentException($"FipsPolicyTests doesn't know the algorithms of the encryption {encryption}.", nameof(encryption));
	}

	/// <summary>
	/// The plain workbook a corpus workbook reads as, as <c>EncryptedCorpusTests</c> compares them: its plain twin, or for
	/// Excel's <c>.xlsb</c> of <c>basic.xlsx</c>, Excel's own <c>.xlsb</c> save of the twin.
	/// </summary>
	/// <param name="file">The corpus workbook.</param>
	/// <returns>The plain workbook, or <see langword="null"/> for one of Excel's saves of one cell, <see cref="Protected"/>.</returns>
	private static string? PlainOf(EncryptedFile file)
	{
		var twin = EncryptedFiles.PlainTwin(file);
		if (twin is null || Path.GetExtension(twin) == Path.GetExtension(file.File))
		{
			return twin;
		}

		return (string)((IEnumerable<object?[]>)XlsbWorkbookTests.Twins).Single(t => (string)t[1]! == twin)[0]!;
	}

	/// <summary>A corpus file's bytes.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Plain(string file) => File.ReadAllBytes(CorpusFiles.PathOf(file));

	/// <summary><see cref="BasicXls"/>'s <c>Workbook</c> stream, which the encryptor encrypts into a compound file of its own.</summary>
	/// <returns>The stream.</returns>
	private static byte[] PlainWorkbook() => XlsWorkbooks.ReadAsync(BasicXls, false).GetAwaiter().GetResult();

	/// <summary>
	/// Makes the encryptor's workbooks: on .NET Framework in a domain whose policy is cleared, since the encryptor's managed
	/// classes may be refused under a real policy; on .NET, here.
	/// </summary>
	/// <returns>The workbooks' bytes, by their names.</returns>
	private static Dictionary<string, byte[]> MakeEncrypted()
	{
#if NETFRAMEWORK
		using var domain = new PolicyDomain("CsvHelper.Excel's FIPS tests, without the policy");

		return domain.Runner.MakeWithoutThePolicy();
#else
		return MakeHere();
#endif
	}

	/// <summary>Makes the encryptor's workbooks in this domain.</summary>
	/// <returns>The workbooks' bytes, by their names.</returns>
	private static Dictionary<string, byte[]> MakeHere() =>
		Catalog.Values.Where(w => w.Make is not null).ToDictionary(w => w.Name, w => w.Make!(), StringComparer.Ordinal);

	/// <summary>
	/// Skips a theory unless the environment variable <c>CSVHELPER_EXCEL_FIPS</c> is <c>1</c>: CI's last step sets it, after it
	/// turns Windows' FIPS policy on, on its throwaway runner.
	/// </summary>
	public sealed class FipsPolicyTheoryAttribute : TheoryAttribute
	{
		/// <summary>Creates the attribute, skipping the theory unless <c>CSVHELPER_EXCEL_FIPS</c> is <c>1</c>.</summary>
		public FipsPolicyTheoryAttribute()
		{
			if (Environment.GetEnvironmentVariable("CSVHELPER_EXCEL_FIPS") != "1")
			{
				Skip = "It reads under Windows' FIPS policy, which CI's last step turns on, setting CSVHELPER_EXCEL_FIPS to 1.";
			}
		}
	}

	/// <summary>A workbook the tests read.</summary>
	/// <param name="Name">Its name: a corpus file's path, or the encryptor's workbook's plain workbook and encryption.</param>
	/// <param name="Password">Its password.</param>
	/// <param name="Plain">The plain workbook whose records it reads as, or <see langword="null"/> for <see cref="Protected"/>.</param>
	/// <param name="Algorithms">
	/// The algorithms the library makes to read it, in the order it makes them, by the names <see cref="PasswordHash.Refused"/>
	/// gives them: <c>MD5</c>, <c>SHA1</c> to <c>SHA512</c>, <c>AES</c>, and <c>HMACSHA1</c> to <c>HMACSHA512</c>.
	/// </param>
	/// <param name="Make">Makes it with the encryptor, or <see langword="null"/> for a corpus file.</param>
	private sealed record Workbook(string Name, string Password, string? Plain, string[] Algorithms, Func<byte[]>? Make);

#if NETFRAMEWORK
	/// <summary>
	/// The domains the tests read in: the stand-in's, one for each value of <c>UseLegacyFipsThrow</c>, and the real policy's
	/// with the switch set. Each is made when a test first needs it, with its switch, and its policy if it is the stand-in's,
	/// set; and unloaded after the class's tests.
	/// </summary>
	public sealed class PolicyDomains : IDisposable
	{
		/// <summary>
		/// The domains made, by their switch and whether their policy is the stand-in's, each with what it reported.
		/// </summary>
		private readonly Dictionary<(bool LegacyFipsThrow, bool StandIn), (PolicyDomain Domain, string Report)> domains = [];

		/// <summary>What a domain reported when its switch and policy were set.</summary>
		/// <param name="legacyFipsThrow">Whether the switch is set in the domain.</param>
		/// <param name="standIn">Whether the policy is the stand-in's, rather than the machine's.</param>
		/// <returns>The report, as <see cref="DomainRunner.ApplyThePolicy"/> gives it.</returns>
		public string Report(bool legacyFipsThrow, bool standIn) => For(legacyFipsThrow, standIn).Report;

		/// <summary>Reads a workbook in a domain.</summary>
		/// <param name="legacyFipsThrow">Whether the switch is set in the domain.</param>
		/// <param name="standIn">Whether the policy is the stand-in's, rather than the machine's.</param>
		/// <param name="bytes">The workbook's bytes.</param>
		/// <param name="password">Its password.</param>
		/// <returns>The outcome, as <see cref="Outcome"/> gives it.</returns>
		public string Read(bool legacyFipsThrow, bool standIn, byte[] bytes, string password) => For(legacyFipsThrow, standIn).Domain.Runner.Read(bytes, password);

		/// <summary>Unloads the domains.</summary>
		public void Dispose()
		{
			foreach (var (domain, _) in domains.Values)
			{
				domain.Dispose();
			}

			domains.Clear();
		}

		/// <summary>A domain, made with its switch and policy set the first time.</summary>
		/// <param name="legacyFipsThrow">Whether the switch is set in the domain.</param>
		/// <param name="standIn">Whether the policy is the stand-in's, rather than the machine's.</param>
		/// <returns>The domain, and its report.</returns>
		private (PolicyDomain Domain, string Report) For(bool legacyFipsThrow, bool standIn)
		{
			if (!domains.TryGetValue((legacyFipsThrow, standIn), out var made))
			{
				var domain = new PolicyDomain($"CsvHelper.Excel's FIPS tests, UseLegacyFipsThrow {legacyFipsThrow}, {(standIn ? "the stand-in" : "the machine's policy")}");
				try
				{
					made = (domain, domain.Runner.ApplyThePolicy(legacyFipsThrow, standIn));
				}
				catch
				{
					domain.Dispose();

					throw;
				}

				domains.Add((legacyFipsThrow, standIn), made);
			}

			return made;
		}
	}

	/// <summary>
	/// An application domain of its own, made with the test domain's setup, so that the configuration's binding redirects
	/// apply, and the runner in it.
	/// </summary>
	private sealed class PolicyDomain : IDisposable
	{
		/// <summary>The domain.</summary>
		private readonly AppDomain domain;

		/// <summary>Makes the domain, and the runner in it.</summary>
		/// <param name="name">The domain's friendly name.</param>
		public PolicyDomain(string name)
		{
			domain = AppDomain.CreateDomain(name, null, AppDomain.CurrentDomain.SetupInformation);
			try
			{
				Runner = (DomainRunner)domain.CreateInstanceAndUnwrap(typeof(DomainRunner).Assembly.FullName, typeof(DomainRunner).FullName);
			}
			catch
			{
				AppDomain.Unload(domain);

				throw;
			}
		}

		/// <summary>The runner in the domain.</summary>
		public DomainRunner Runner { get; }

		/// <summary>Unloads the domain.</summary>
		public void Dispose()
		{
			AppDomain.Unload(domain);
		}
	}

	/// <summary>
	/// What runs in a domain of its own, called from the test's domain: sets <c>UseLegacyFipsThrow</c> and mscorlib's cached
	/// FIPS policy there, and reads or makes workbooks, its results plain strings and bytes.
	/// </summary>
	private sealed class DomainRunner : MarshalByRefObject
	{
		/// <summary>
		/// Sets <c>UseLegacyFipsThrow</c>, and then the stand-in policy if asked, in this domain, before anything here makes an
		/// algorithm, and reports what .NET Framework makes of them.
		/// </summary>
		/// <param name="legacyFipsThrow">Whether to set the switch.</param>
		/// <param name="standIn">Whether to set the stand-in policy, rather than keep the machine's.</param>
		/// <returns>
		/// The report: <see cref="CryptoConfig.AllowOnlyFipsAlgorithms"/>, the switch, the class <see cref="SHA256.Create()"/>
		/// makes, and whether <see cref="SHA256Managed"/>'s constructor is refused.
		/// </returns>
		/// <exception cref="InvalidOperationException">mscorlib has no cached policy to set, or setting it changes nothing.</exception>
		public string ApplyThePolicy(bool legacyFipsThrow, bool standIn)
		{
			AppContext.SetSwitch(LegacyFipsThrow, legacyFipsThrow);
			if (standIn)
			{
				SetPolicy(true);
			}

			AppContext.TryGetSwitch(LegacyFipsThrow, out var switched);
			string managed;
			try
			{
				using (new SHA256Managed())
				{
					managed = "made";
				}
			}
			catch (InvalidOperationException)
			{
				managed = "refused";
			}

			using var created = SHA256.Create();

			return $"AllowOnlyFipsAlgorithms {CryptoConfig.AllowOnlyFipsAlgorithms}, UseLegacyFipsThrow {switched}, SHA256.Create() {created.GetType().Name}, new SHA256Managed() {managed}";
		}

		/// <summary>Clears the policy in this domain, whatever the machine's, and makes the encryptor's workbooks.</summary>
		/// <returns>The workbooks' bytes, by their names.</returns>
		/// <exception cref="InvalidOperationException">mscorlib has no cached policy to set, or setting it changes nothing.</exception>
		public Dictionary<string, byte[]> MakeWithoutThePolicy()
		{
			SetPolicy(false);

			return MakeHere();
		}

		/// <summary>Reads a workbook in this domain.</summary>
		/// <param name="bytes">The workbook's bytes.</param>
		/// <param name="password">Its password.</param>
		/// <returns>The outcome, as <see cref="Outcome"/> gives it.</returns>
		public string Read(byte[] bytes, string password) => Outcome(bytes, password);

		/// <summary>Keeps the runner for as long as its domain, rather than remoting's lease of minutes.</summary>
		/// <returns><see langword="null"/>: no lease.</returns>
		public override object? InitializeLifetimeService() => null;

		/// <summary>
		/// Sets mscorlib's cached FIPS policy in this domain: <c>CryptoConfig</c>'s <c>s_fipsAlgorithmPolicy</c>, and
		/// <c>s_haveFipsAlgorithmPolicy</c>, so that <see cref="CryptoConfig.AllowOnlyFipsAlgorithms"/> doesn't read the
		/// machine's. Both are in .NET Framework 4.8's reference source; their absence fails the tests, never skips them.
		/// </summary>
		/// <param name="on">Whether the policy is on.</param>
		/// <exception cref="InvalidOperationException">mscorlib has no such fields, or setting them changes nothing.</exception>
		private static void SetPolicy(bool on)
		{
			var policy = typeof(CryptoConfig).GetField("s_fipsAlgorithmPolicy", BindingFlags.NonPublic | BindingFlags.Static);
			var known = typeof(CryptoConfig).GetField("s_haveFipsAlgorithmPolicy", BindingFlags.NonPublic | BindingFlags.Static);
			if (policy is null || known is null || policy.FieldType != typeof(bool) || known.FieldType != typeof(bool))
			{
				throw new InvalidOperationException(
					"mscorlib's CryptoConfig has no static bool fields s_fipsAlgorithmPolicy and s_haveFipsAlgorithmPolicy, which the FIPS stand-in sets: " +
					$"{RuntimeInformation.FrameworkDescription} isn't .NET Framework 4.8's reference source.");
			}

			policy.SetValue(null, on);
			known.SetValue(null, true);
			if (CryptoConfig.AllowOnlyFipsAlgorithms != on)
			{
				throw new InvalidOperationException($"Setting CryptoConfig's cached FIPS policy to {on} left CryptoConfig.AllowOnlyFipsAlgorithms {!on}.");
			}
		}
	}
#endif
}
