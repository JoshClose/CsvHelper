using System.Globalization;
using CsvHelper.Excel.Tests.Encryptor;

namespace CsvHelper.Excel.PasswordRunner;

/// <summary>
/// A workbook read whole, plain and encrypted, every field as a string (Phase 10's step 19): what the encrypted package
/// adds to a read on the runtime it runs on, through the public API, so that .NET Framework's and .NET 8's decryption are
/// timed too (the benchmark project's segment decryption and its candidates run on .NET 10 alone). The methods read the
/// same workbook, written at start:
/// <list type="bullet">
/// <item><c>plain</c>, the workbook as written;</item>
/// <item>
/// <c>agile</c>, under Excel's agile encryption (AES-256, SHA-512) at a spin of 1, so that its difference from
/// <c>plain</c> is the integrity pass (an HMAC-SHA512 over the package) and the read's decryption (AES-CBC: on .NET
/// Framework <c>AesCryptoServiceProvider</c>'s <c>TransformBlock</c>, on .NET <c>Aes.Create()</c>'s), with the compound
/// file's open and the parse of <c>EncryptionInfo</c>;
/// </item>
/// <item>
/// <c>standard</c>, under LibreOffice's standard encryption (AES-128 in ECB), whose spin of 50,000 SHA-1s standard
/// encryption fixes, and no integrity pass.
/// </item>
/// </list>
/// </summary>
/// <remarks>Not in a build with <c>-p:SheetOnly=true</c>: a tree before step 6 has no password to open with.</remarks>
internal static class ReadMethods
{
	/// <summary>The methods, in their default order.</summary>
	public static readonly string[] Names = ["plain", "agile", "standard"];

	/// <summary>The password of the encrypted copies.</summary>
	private const string Password = "secret";

	/// <summary>The rows of the workbook, below its header.</summary>
	private const int Rows = 100_000;

	/// <summary>The options of a read with the password.</summary>
	private static readonly ExcelReaderOptions WithPassword = new() { Password = Password };

	/// <summary>Returns the methods named, writing the workbook and encrypting it.</summary>
	/// <param name="names">The methods' names, from <see cref="Names"/>.</param>
	/// <returns>The methods, in the order named.</returns>
	/// <exception cref="ArgumentException">A name isn't one of <see cref="Names"/>.</exception>
	public static IReadOnlyList<Method> Create(IReadOnlyList<string> names)
	{
		var plaintext = Plaintext();
		Console.WriteLine(FormattableString.Invariant($"# read: a workbook of {plaintext.Length:N0} bytes ({Rows:N0} rows of 4 fields); agile at a spin of 1, standard at its 50,000"));

		return names.Select(name =>
		{
			var (workbook, options) = name switch
			{
				"plain" => (plaintext, null),
				"agile" => ((TestEncryptor.Excel with { SpinCount = 1 }).Encrypt(plaintext, Password), WithPassword),
				"standard" => (TestEncryptor.LibreOffice.Encrypt(plaintext, Password), WithPassword),
				_ => throw new ArgumentException($"Unknown read method '{name}'."),
			};

			return new Method(name, "characters", () => Read(workbook, options));
		}).ToList();
	}

	/// <summary>Returns the pairs of <c>plain</c> and each encrypted read, for the encrypted methods named with it.</summary>
	/// <param name="names">The methods' names.</param>
	/// <returns>The pairs.</returns>
	public static IReadOnlyList<Pair> Pairs(IReadOnlyList<string> names) =>
		[.. new[]
		{
			new Pair("plain", "agile", "agile at a spin of 1: the integrity pass and the decryption"),
			new Pair("plain", "standard", "standard: 50,000 SHA-1 spins and the ECB decryption"),
		}.Where(pair => names.Contains(pair.BaseName) && names.Contains(pair.Name))];

	/// <summary>Reads a workbook's first sheet whole, every field as a string.</summary>
	/// <param name="workbook">The workbook's bytes.</param>
	/// <param name="options">The options: the password, or <see langword="null"/> for none.</param>
	/// <returns>The total length of the strings.</returns>
	private static long Read(byte[] workbook, ExcelReaderOptions? options)
	{
		using var reader = ExcelReader.Create(new MemoryStream(workbook, false), options);
		var total = 0L;
		while (reader.Read())
		{
			for (var i = 0; i < reader.FieldCount; i++)
			{
				total += reader.GetString(i).Length;
			}
		}

		return total;
	}

	/// <summary>Writes the workbook every method reads: a header and <see cref="Rows"/> rows of four fields from a fixed seed.</summary>
	/// <returns>The workbook's bytes.</returns>
	private static byte[] Plaintext()
	{
		var random = new Random(19);
		var start = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Unspecified);
		var output = new MemoryStream();
		using (var workbook = ExcelWorkbookWriter.Create(output, null, leaveOpen: true))
		{
			using var writer = workbook.AddSheet("Orders");
			writer.WriteHeader("Id", "Token", "Amount", "Placed");
			for (var i = 0; i < Rows; i++)
			{
				writer.WriteField(i.ToString(CultureInfo.InvariantCulture));
				writer.WriteField(random.Next().ToString("X8", CultureInfo.InvariantCulture));
				writer.WriteField((random.NextDouble() * 1000).ToString("F2", CultureInfo.InvariantCulture));
				writer.WriteField(start.AddMinutes(random.Next(1_000_000)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
				writer.EndRecord();
			}
		}

		return output.ToArray();
	}
}
