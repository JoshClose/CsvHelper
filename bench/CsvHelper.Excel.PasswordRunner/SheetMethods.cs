using System.Globalization;
using CsvHelper.Excel.TargetRunner;

namespace CsvHelper.Excel.PasswordRunner;

/// <summary>
/// A sheet's password, as the writer hashes it (Phase 7's protection; <c>SheetProtection</c>, on <c>PasswordHash</c> since
/// Phase 10's step 5): SHA-512 of a random salt and the password, then 100,000 spins, the iteration's number after the
/// hash. Two methods write the same small protected sheet to a stream that counts and drops its bytes: <c>protect</c>
/// without a password, and <c>password</c> with one, so that their difference is the hash. On .NET Framework the hash is
/// <c>SHA512Cng</c> since step 5, <c>SHA512.Create()</c> (the managed class) before it; on .NET, <c>IncrementalHash</c>.
/// </summary>
/// <remarks>Only API the writer had before step 5, so that a tree before it builds this file as it is.</remarks>
internal static class SheetMethods
{
	/// <summary>The methods, in their default order.</summary>
	public static readonly string[] Names = ["protect", "password"];

	/// <summary>The sheet's password.</summary>
	private const string Password = "secret";

	/// <summary>The rows written below the header.</summary>
	private const int Rows = 10;

	/// <summary>The options of a protected sheet without a password.</summary>
	private static readonly ExcelSheetOptions Protected = new() { Protect = true };

	/// <summary>The options of a protected sheet with a password.</summary>
	private static readonly ExcelSheetOptions WithPassword = new() { Protect = true, Password = Password };

	/// <summary>Returns the methods named.</summary>
	/// <param name="names">The methods' names, from <see cref="Names"/>.</param>
	/// <returns>The methods, in the order named.</returns>
	/// <exception cref="ArgumentException">A name isn't one of <see cref="Names"/>.</exception>
	public static IReadOnlyList<Method> Create(IReadOnlyList<string> names) => names.Select(name => name switch
	{
		"protect" => new Method(name, "bytes", () => Write(Protected)),
		"password" => new Method(name, "bytes", () => Write(WithPassword)),
		_ => throw new ArgumentException($"Unknown sheet method '{name}'."),
	}).ToList();

	/// <summary>Returns the pair whose difference is the password's hash, when both its methods are named.</summary>
	/// <param name="names">The methods' names.</param>
	/// <returns>The pair, or none.</returns>
	public static IReadOnlyList<Pair> Pairs(IReadOnlyList<string> names) =>
		names.Contains("protect") && names.Contains("password") ? [new Pair("protect", "password", "the sheet password's hash: SHA-512, 100,000 spins")] : [];

	/// <summary>Writes a workbook of one protected sheet: a header and <see cref="Rows"/> rows of three text fields.</summary>
	/// <param name="options">The sheet's options.</param>
	/// <returns>The bytes written.</returns>
	private static long Write(ExcelSheetOptions options)
	{
		var output = new DiscardStream();
		using (var workbook = ExcelWorkbookWriter.Create(output, null, leaveOpen: true))
		{
			using var writer = workbook.AddSheet("Orders", options);
			writer.WriteHeader("Id", "Customer", "Amount");
			for (var i = 0; i < Rows; i++)
			{
				writer.WriteField(i.ToString(CultureInfo.InvariantCulture));
				writer.WriteField("Customer " + i.ToString(CultureInfo.InvariantCulture));
				writer.WriteField((i * 2.5).ToString(CultureInfo.InvariantCulture));
				writer.EndRecord();
			}
		}

		return output.Count;
	}
}
