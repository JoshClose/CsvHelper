using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace CsvHelper.Excel.PasswordRunner;

/// <summary>
/// Phase 10's per-target timing of what a password costs (step 19, the plan's recommendation 47), on the runtime it runs
/// on (.NET 10, .NET 8 or .NET Framework 4.8), through CsvHelper.Excel's public API alone, in interleaved rounds in one
/// process: the open of an agile-encrypted workbook at a spin of 100,000 against a spin of 1, for each hash
/// (<c>OpenMethods</c>); a workbook read plain and encrypted, so that the decryption is timed on each runtime
/// (<c>ReadMethods</c>); and a sheet's password as the writer hashes it (<see cref="SheetMethods"/>). The benchmark project
/// runs on .NET 10 alone, and the design records the spin and the sheet password on .NET 8 and .NET Framework too.
/// </summary>
public static class Program
{
	/// <summary>The affinity mask when <c>BENCH_AFFINITY</c> isn't set: core 4, the CPU <c>BenchConfig</c> pins benchmarks to.</summary>
	private const long DefaultAffinity = 1L << 4;

	/// <summary>The environment variable of the affinity mask.</summary>
	private const string AffinityVariable = "BENCH_AFFINITY";

	/// <summary>Runs a command.</summary>
	/// <param name="args">The command and its arguments; none prints the usage.</param>
	/// <returns>
	/// 0; 1 for a command line that isn't valid, or a command this build hasn't; 2 when the affinity can't be set; 3 when
	/// <c>check</c> finds a method's result wrong.
	/// </returns>
	public static int Main(string[] args)
	{
		if (args.Length == 0 || args[0] is "help" or "-h" or "--help" or "/?")
		{
			Console.WriteLine(Usage());

			return 0;
		}

		Arguments arguments;
		try
		{
			arguments = Arguments.Parse(args);
		}
		catch (ArgumentException e)
		{
			Console.Error.WriteLine(e.Message);
			Console.Error.WriteLine();
			Console.Error.WriteLine(Usage());

			return 1;
		}

		if (!Pin(out var mask, out var error))
		{
			Console.Error.WriteLine(error);

			return 2;
		}

		Console.WriteLine($"# CsvHelper.Excel.PasswordRunner {string.Join(" ", args)}");
		PrintEnvironment(mask);

		IReadOnlyList<Method> methods;
		IReadOnlyList<Pair> pairs;
		try
		{
			(methods, pairs) = Create(arguments);
		}
		catch (ArgumentException e)
		{
			Console.Error.WriteLine(e.Message);

			return 1;
		}

		if (arguments.Command == "check")
		{
			var problems = Problems(Rounds.Check(methods));
			foreach (var problem in problems)
			{
				Console.Error.WriteLine($"check failed: {problem}");
			}

			return problems.Count == 0 ? 0 : 3;
		}

		Rounds.Run(methods, pairs, arguments.Rounds, arguments.Warmup);

		return 0;
	}

	/// <summary>Makes a command's methods and pairs.</summary>
	/// <param name="arguments">The command line.</param>
	/// <returns>The methods, in the order named, and the pairs among them.</returns>
	/// <exception cref="ArgumentException">The command is <c>open</c> or <c>read</c> in a build that has the sheet's timing alone.</exception>
	private static (IReadOnlyList<Method> Methods, IReadOnlyList<Pair> Pairs) Create(Arguments arguments)
	{
		switch (arguments.Command)
		{
			case "sheet":
				return (SheetMethods.Create(arguments.Methods), SheetMethods.Pairs(arguments.Methods));
#if SHEET_ONLY
			case "open":
			case "read":
				throw new ArgumentException($"This build has the sheet's timing alone (-p:SheetOnly=true): it has no {arguments.Command} command.");
			default:
				return (SheetMethods.Create(SheetMethods.Names), []);
#else
			case "open":
				return (OpenMethods.Create(arguments.Methods), OpenMethods.Pairs(arguments.Methods));
			case "read":
				return (ReadMethods.Create(arguments.Methods), ReadMethods.Pairs(arguments.Methods));
			default:
				return ([.. OpenMethods.Create(OpenMethods.Names), .. ReadMethods.Create(ReadMethods.Names), .. SheetMethods.Create(SheetMethods.Names)], []);
#endif
		}
	}

	/// <summary>
	/// What is wrong with <c>check</c>'s results, by the methods' names: an open that reads no sheet, a <c>password</c> write
	/// no longer than <c>protect</c>'s (a hash and a salt more), and reads that don't all give the same characters.
	/// </summary>
	/// <param name="results">Each method's result, by its name.</param>
	/// <returns>The problems; none when every result is right.</returns>
	private static List<string> Problems(IReadOnlyDictionary<string, long> results)
	{
		var problems = new List<string>();
		foreach (var open in results.Where(r => r.Key.StartsWith("sha", StringComparison.Ordinal)))
		{
			if (open.Value != 1)
			{
				problems.Add($"{open.Key} opened {open.Value} sheets, not the workbook's 1.");
			}
		}

		if (results.TryGetValue("protect", out var protect) && results.TryGetValue("password", out var password) && password <= protect)
		{
			problems.Add($"password wrote {password:N0} bytes, no more than protect's {protect:N0}: its hash is missing.");
		}

		var reads = new[] { "plain", "agile", "standard" }.Where(results.ContainsKey).Select(name => (Name: name, Result: results[name])).ToList();
		if (reads.Any(read => read.Result <= 0 || read.Result != reads[0].Result))
		{
			problems.Add($"the reads differ or read nothing: {string.Join(", ", reads.Select(read => FormattableString.Invariant($"{read.Name} {read.Result:N0}")))}.");
		}

		return problems;
	}

	/// <summary>Returns the usage text.</summary>
	/// <returns>The text.</returns>
	private static string Usage()
	{
		return $"""
			CsvHelper.Excel.PasswordRunner: times what a password costs CsvHelper.Excel on the runtime it runs on (net10.0,
			net8.0 or net48), through its public API, in interleaved rounds in one process.

			Usage:
			  CsvHelper.Excel.PasswordRunner open [methods] [--rounds N] [--warmup N]
			  CsvHelper.Excel.PasswordRunner read [methods] [--rounds N] [--warmup N]
			  CsvHelper.Excel.PasswordRunner sheet [methods] [--rounds N] [--warmup N]
			  CsvHelper.Excel.PasswordRunner check

			open methods, each the open of a small workbook (written at start, encrypted by the tests' encryptor: agile,
			AES-256, the method's hash, the method's spin) with its password, disposed at once:
			  {OpenNames()} (the default, in that order)
			  The pairs printed at the end are each hash's two spins: their difference is {OpenSpinCount() - 1:N0} spins.

			read methods, each a read of one workbook of 100,000 rows (written at start), every field as a string:
			  {ReadNames()} (the default, in that order)
			  plain     as written
			  agile     Excel's agile encryption at a spin of 1: the integrity pass and the decryption more
			  standard  LibreOffice's standard encryption (AES-128 in ECB): its 50,000 SHA-1 spins and the decryption more
			  The pairs printed at the end are plain against each encrypted read.

			sheet methods, each a workbook of one small protected sheet written to a stream that counts and drops its bytes:
			  {string.Join(",", SheetMethods.Names)} (the default, in that order)
			  protect   without a password
			  password  with one: SHA-512, 100,000 spins (SHA512Cng on .NET Framework since Phase 10's step 5)
			  The pair printed at the end is their difference: the password's hash.

			check runs each method of every command once, untimed, prints its result, and exits with 3 if one is wrong: an
			open that reads no sheet, reads that differ, or a password's write no longer than protect's.

			Methods are separated by commas. Each round runs them in an order rotated by one from the round before, with a full
			GC before each call, and prints its times; at the end, per method: the median and the min, and per pair: the median,
			min and max of the rounds' differences.
			  --rounds N   timed rounds (default {Arguments.DefaultRounds})
			  --warmup N   untimed rounds first (default {Arguments.DefaultWarmup})

			Environment: {AffinityVariable}, the process's affinity mask, in decimal or in hexadecimal after 0x (default 16, core 4),
			set after start; start the process with a parent affinity that includes it.

			Built with -p:SheetOnly=true (for a tree before Phase 10's step 5), it has the sheet command alone.
			""";
	}

	/// <summary>Returns the read command's methods for the usage text.</summary>
	/// <returns>Their names, separated by commas; or why this build has none.</returns>
	private static string ReadNames()
	{
#if SHEET_ONLY
		return "(none in this build: -p:SheetOnly=true)";
#else
		return string.Join(",", ReadMethods.Names);
#endif
	}

	/// <summary>Returns the open command's methods for the usage text.</summary>
	/// <returns>Their names, separated by commas; or why this build has none.</returns>
	private static string OpenNames()
	{
#if SHEET_ONLY
		return "(none in this build: -p:SheetOnly=true)";
#else
		return string.Join(",", OpenMethods.Names);
#endif
	}

	/// <summary>Returns the open command's spin, for the usage text.</summary>
	/// <returns>Excel's spin, 100,000.</returns>
	private static int OpenSpinCount()
	{
#if SHEET_ONLY
		return 100_000;
#else
		return OpenMethods.SpinCount;
#endif
	}

	/// <summary>Sets the process's affinity from <c>BENCH_AFFINITY</c>, or to core 4.</summary>
	/// <param name="mask">The mask set, read back.</param>
	/// <param name="error">Why it couldn't be set, when it couldn't.</param>
	/// <returns>Whether it was set.</returns>
	private static bool Pin(out long mask, out string error)
	{
		var text = Environment.GetEnvironmentVariable(AffinityVariable);
		mask = DefaultAffinity;
		error = "";
		if (!string.IsNullOrWhiteSpace(text))
		{
			var value = text!.Trim();
			var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
			var parsed = hex
				? long.TryParse(value.Substring(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out mask)
				: long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out mask);
			if (!parsed || mask == 0)
			{
				error = $"{AffinityVariable}={text} isn't a mask: a nonzero number in decimal, or in hexadecimal after 0x.";

				return false;
			}
		}

#if NET
		if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
		{
			error = "A process's affinity can be set only on Windows and Linux.";

			return false;
		}
#endif

		using var process = Process.GetCurrentProcess();
		try
		{
			process.ProcessorAffinity = new IntPtr(mask);
		}
		catch (Win32Exception e)
		{
			error = $"The affinity 0x{mask:X} can't be set ({e.Message}): it must name CPUs of the parent's affinity.";

			return false;
		}

		process.Refresh();
		mask = process.ProcessorAffinity.ToInt64();

		return true;
	}

	/// <summary>Prints the runtime, the process's affinity and CPUs, its GC, and the library build it runs.</summary>
	/// <param name="mask">The affinity mask set.</param>
	private static void PrintEnvironment(long mask)
	{
		var variable = Environment.GetEnvironmentVariable(AffinityVariable);
		var source = string.IsNullOrWhiteSpace(variable) ? $"{AffinityVariable} unset: core 4" : $"{AffinityVariable}={variable}";
		var bits = RuntimeInformation.ProcessArchitecture + (Environment.Is64BitProcess ? ", 64-bit process" : ", 32-bit process");
		Console.WriteLine($"# {RuntimeInformation.FrameworkDescription} (CLR {Environment.Version}, {bits}); ProcessorCount {Environment.ProcessorCount}; affinity 0x{mask:X} ({source})");

		var gc = GCSettings.IsServerGC ? "server" : "workstation";
		var library = typeof(ExcelWorkbookWriter).Assembly;
		var built = library.GetCustomAttribute<TargetFrameworkAttribute>()?.FrameworkName ?? "unknown";
		var version = library.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

		// A tree before Phase 10's step 6 has no password to open with: what tells the builds apart without their paths.
		var opens = typeof(ExcelReaderOptions).GetProperty("Password") is null ? "no (before Phase 10's step 6)" : "yes";
		Console.WriteLine($"# GC {gc}, latency {GCSettings.LatencyMode}; CsvHelper.Excel {version}, built for {built}; opens encrypted workbooks: {opens}");
	}
}

/// <summary>A command line: the command, the methods and the rounds.</summary>
internal sealed class Arguments
{
	/// <summary>The timed rounds when <c>--rounds</c> isn't given.</summary>
	public const int DefaultRounds = 15;

	/// <summary>The untimed rounds when <c>--warmup</c> isn't given.</summary>
	public const int DefaultWarmup = 3;

	/// <summary>Creates a command line.</summary>
	/// <param name="command">The command: <c>open</c>, <c>sheet</c> or <c>check</c>.</param>
	/// <param name="methods">The methods, in the order given.</param>
	/// <param name="rounds">The timed rounds.</param>
	/// <param name="warmup">The untimed rounds.</param>
	private Arguments(string command, IReadOnlyList<string> methods, int rounds, int warmup)
	{
		Command = command;
		Methods = methods;
		Rounds = rounds;
		Warmup = warmup;
	}

	/// <summary>Gets the command: <c>open</c>, <c>sheet</c> or <c>check</c>.</summary>
	public string Command { get; }

	/// <summary>Gets the methods, in the order given; none for <c>check</c>, which runs them all.</summary>
	public IReadOnlyList<string> Methods { get; }

	/// <summary>Gets the number of timed rounds.</summary>
	public int Rounds { get; }

	/// <summary>Gets the number of untimed rounds before them.</summary>
	public int Warmup { get; }

	/// <summary>Parses a command line.</summary>
	/// <param name="args">The arguments.</param>
	/// <returns>The command line.</returns>
	/// <exception cref="ArgumentException">The command, a method or an option isn't valid, or the command is <c>open</c> in a build that has the sheet's timing alone.</exception>
	public static Arguments Parse(string[] args)
	{
		var command = args[0];
		var names = command switch
		{
#if SHEET_ONLY
			"open" or "read" => throw new ArgumentException($"This build has the sheet's timing alone (-p:SheetOnly=true): it has no {command} command."),
#else
			"open" => OpenMethods.Names,
			"read" => ReadMethods.Names,
#endif
			"sheet" => SheetMethods.Names,
			"check" => [],
			_ => throw new ArgumentException($"Unknown command '{command}'."),
		};

		var positional = new List<string>();
		var rounds = DefaultRounds;
		var warmup = DefaultWarmup;
		for (var i = 1; i < args.Length; i++)
		{
			switch (args[i])
			{
				case "--rounds":
					rounds = Count(args, ++i, "--rounds", 1);

					break;
				case "--warmup":
					warmup = Count(args, ++i, "--warmup", 0);

					break;
				default:
					positional.Add(args[i]);

					break;
			}
		}

		if (positional.Count > (command == "check" ? 0 : 1))
		{
			throw new ArgumentException(command == "check" ? "'check' takes no methods: it runs them all." : $"'{command}' takes the methods, separated by commas.");
		}

		var methods = positional.Count == 1 ? positional[0].Split(',').Select(m => m.Trim()).ToArray() : names;
		var unknown = methods.Where(m => !names.Contains(m)).ToList();
		if (unknown.Count > 0)
		{
			throw new ArgumentException($"Unknown {command} method '{string.Join("', '", unknown)}': the methods are {string.Join(", ", names)}.");
		}

		if (methods.Distinct().Count() != methods.Length)
		{
			throw new ArgumentException("A method is named twice.");
		}

		return new Arguments(command, methods, rounds, warmup);
	}

	/// <summary>Parses an option's count.</summary>
	/// <param name="args">The arguments.</param>
	/// <param name="index">The count's index.</param>
	/// <param name="option">The option, for the message.</param>
	/// <param name="minimum">The least count.</param>
	/// <returns>The count.</returns>
	/// <exception cref="ArgumentException">The count is missing, isn't a number, or is less than <paramref name="minimum"/>.</exception>
	private static int Count(string[] args, int index, string option, int minimum)
	{
		if (index >= args.Length || !int.TryParse(args[index], NumberStyles.None, CultureInfo.InvariantCulture, out var count) || count < minimum)
		{
			throw new ArgumentException($"{option} takes a number from {minimum}.");
		}

		return count;
	}
}
