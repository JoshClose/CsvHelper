using System.Globalization;
using CsvHelper.Excel.Tests.Encryptor;

namespace CsvHelper.Excel.PasswordRunner;

/// <summary>
/// The open of a password-protected workbook at a spin of 100,000, Excel's, against a spin of 1, for each hash agile
/// encryption takes: SHA-1, SHA-256, SHA-384 and SHA-512 (Phase 10's step 19). Each method opens, through
/// <see cref="ExcelWorkbook.Open(Stream, ExcelReaderOptions, bool)"/> with the password, a small workbook the writer wrote
/// at start, encrypted by the tests' encryptor (agile, AES-256, the method's hash for the key and for <c>keyData</c>), and
/// disposes it. The two of a hash differ only in the spin, so their difference is 99,999 iterations of the hash.
/// </summary>
/// <remarks>Not in a build with <c>-p:SheetOnly=true</c>: a tree before step 6 has no password to open with.</remarks>
internal static class OpenMethods
{
	/// <summary>The spin of Excel's encryption.</summary>
	public const int SpinCount = 100_000;

	/// <summary>The password of every workbook here.</summary>
	private const string Password = "secret";

	/// <summary>The rows of the workbook encrypted, below its header.</summary>
	private const int Rows = 10;

	/// <summary>The hashes, by agile encryption's names of them.</summary>
	private static readonly string[] Hashes = ["SHA1", "SHA256", "SHA384", "SHA512"];

	/// <summary>The options of an open with the password.</summary>
	private static readonly ExcelReaderOptions WithPassword = new() { Password = Password };

	/// <summary>Gets the methods, in their default order: each hash at a spin of 1, then at <see cref="SpinCount"/>.</summary>
	public static string[] Names { get; } = [.. Hashes.SelectMany(hash => new[] { Name(hash, 1), Name(hash, SpinCount) })];

	/// <summary>Returns the methods named, encrypting the workbook for each.</summary>
	/// <param name="names">The methods' names, from <see cref="Names"/>.</param>
	/// <returns>The methods, in the order named.</returns>
	/// <exception cref="ArgumentException">A name isn't one of <see cref="Names"/>.</exception>
	public static IReadOnlyList<Method> Create(IReadOnlyList<string> names)
	{
		var plaintext = Plaintext();
		Console.WriteLine(FormattableString.Invariant($"# plaintext: a workbook of {plaintext.Length:N0} bytes ({Rows} rows); each method's copy agile, AES-256, its hash and spin"));

		return names.Select(name =>
		{
			var (hash, spin) = Parse(name);
			var workbook = new TestEncryptor { HashAlgorithm = hash, SpinCount = spin }.Encrypt(plaintext, Password);

			return new Method(name, "sheets", () => Open(workbook));
		}).ToList();
	}

	/// <summary>Returns the pairs of a hash at a spin of 1 and at <see cref="SpinCount"/>, for the hashes whose two methods are both named.</summary>
	/// <param name="names">The methods' names.</param>
	/// <returns>The pairs.</returns>
	public static IReadOnlyList<Pair> Pairs(IReadOnlyList<string> names) =>
		[.. Hashes
			.Select(hash => new Pair(Name(hash, 1), Name(hash, SpinCount), FormattableString.Invariant($"{hash}: {SpinCount - 1:N0} more spins")))
			.Where(pair => names.Contains(pair.BaseName) && names.Contains(pair.Name))];

	/// <summary>Returns a method's name: its hash, in lower case, and its spin.</summary>
	/// <param name="hash">The hash.</param>
	/// <param name="spin">The spin.</param>
	/// <returns>The name, such as <c>sha512-100000</c>.</returns>
	private static string Name(string hash, int spin) => hash.ToLowerInvariant() + "-" + spin.ToString(CultureInfo.InvariantCulture);

	/// <summary>Reads a method's hash and spin from its name.</summary>
	/// <param name="name">The name, one of <see cref="Names"/>.</param>
	/// <returns>The hash, by agile encryption's name of it, and the spin.</returns>
	/// <exception cref="ArgumentException">The name isn't one of <see cref="Names"/>.</exception>
	private static (string Hash, int Spin) Parse(string name)
	{
		foreach (var hash in Hashes)
		{
			foreach (var spin in new[] { 1, SpinCount })
			{
				if (name == Name(hash, spin))
				{
					return (hash, spin);
				}
			}
		}

		throw new ArgumentException($"Unknown open method '{name}'.");
	}

	/// <summary>Opens a workbook with the password, and disposes it.</summary>
	/// <param name="workbook">The encrypted workbook's bytes.</param>
	/// <returns>The number of its sheets.</returns>
	private static long Open(byte[] workbook)
	{
		using var opened = ExcelWorkbook.Open(new MemoryStream(workbook, false), WithPassword);

		return opened.Sheets.Count;
	}

	/// <summary>Writes the workbook every method's copy encrypts: one sheet, a header and <see cref="Rows"/> rows.</summary>
	/// <returns>The workbook's bytes.</returns>
	private static byte[] Plaintext()
	{
		var output = new MemoryStream();
		using (var workbook = ExcelWorkbookWriter.Create(output, null, leaveOpen: true))
		{
			using var writer = workbook.AddSheet("Orders");
			writer.WriteHeader("Id", "Customer");
			for (var i = 0; i < Rows; i++)
			{
				writer.WriteField(i.ToString(CultureInfo.InvariantCulture));
				writer.WriteField("Customer " + i.ToString(CultureInfo.InvariantCulture));
				writer.EndRecord();
			}
		}

		return output.ToArray();
	}
}
