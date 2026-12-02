using System.Diagnostics;

namespace CsvHelper.Excel.PasswordRunner;

/// <summary>A timed method: its name, what its result counts, and the work.</summary>
internal sealed class Method
{
	/// <summary>Creates a method.</summary>
	/// <param name="name">The method's name, as the command line names it.</param>
	/// <param name="unit">What the result counts, such as "bytes".</param>
	/// <param name="run">The work, which returns its result.</param>
	public Method(string name, string unit, Func<long> run)
	{
		Name = name;
		Unit = unit;
		Run = run;
	}

	/// <summary>Gets the method's name.</summary>
	public string Name { get; }

	/// <summary>Gets what the result counts.</summary>
	public string Unit { get; }

	/// <summary>Gets the work, which returns its result: a count that also keeps the work from being optimized away.</summary>
	public Func<long> Run { get; }
}

/// <summary>Two methods whose difference is a cost: the same work, but for what the second adds.</summary>
internal sealed class Pair
{
	/// <summary>Creates a pair.</summary>
	/// <param name="baseName">The method without the cost.</param>
	/// <param name="name">The method with it.</param>
	/// <param name="label">What the difference is.</param>
	public Pair(string baseName, string name, string label)
	{
		BaseName = baseName;
		Name = name;
		Label = label;
	}

	/// <summary>Gets the method without the cost.</summary>
	public string BaseName { get; }

	/// <summary>Gets the method with the cost.</summary>
	public string Name { get; }

	/// <summary>Gets what the difference is.</summary>
	public string Label { get; }
}

/// <summary>
/// Interleaved rounds, as the per-target runner's: every method once a round, in an order rotated by one each round, with a
/// full GC before each call; the times of the timed rounds, per method, and each pair's difference, round by round.
/// </summary>
internal static class Rounds
{
	/// <summary>Runs the rounds and prints each round's times, then each method's median and min, then each pair's difference.</summary>
	/// <param name="methods">The methods.</param>
	/// <param name="pairs">The pairs, whose methods are among <paramref name="methods"/>.</param>
	/// <param name="rounds">The timed rounds.</param>
	/// <param name="warmup">The untimed rounds before them.</param>
	public static void Run(IReadOnlyList<Method> methods, IReadOnlyList<Pair> pairs, int rounds, int warmup)
	{
		var count = methods.Count;
		var width = Math.Max(16, methods.Max(m => m.Name.Length) + 1);
		var times = new double[count][];
		for (var i = 0; i < count; i++)
		{
			times[i] = new double[rounds];
		}

		var results = new long[count];
		for (var round = 0; round < warmup + rounds; round++)
		{
			var elapsed = new double[count];
			var order = new string[count];
			for (var k = 0; k < count; k++)
			{
				var i = (round + k) % count;
				order[k] = methods[i].Name;

				// As BenchmarkDotNet does before each iteration.
				GC.Collect();
				GC.WaitForPendingFinalizers();
				GC.Collect();

				var watch = Stopwatch.StartNew();
				results[i] = methods[i].Run();
				elapsed[i] = watch.Elapsed.TotalMilliseconds;
			}

			var label = round < warmup ? $"warm-up {round + 1}/{warmup}" : $"round {round - warmup + 1}/{rounds}";
			var cells = string.Join("  ", Enumerable.Range(0, count).Select(i => FormattableString.Invariant($"{methods[i].Name} {elapsed[i]:F2}")));
			Console.WriteLine($"{label,-14} {cells}   (ran {string.Join(", ", order)}) {DateTime.Now:HH:mm:ss}");
			if (round >= warmup)
			{
				for (var i = 0; i < count; i++)
				{
					times[i][round - warmup] = elapsed[i];
				}
			}
		}

		Console.WriteLine();
		Console.WriteLine($"{"method".PadRight(width)} {"median ms",10} {"min ms",10}   result");
		for (var i = 0; i < count; i++)
		{
			Console.WriteLine(FormattableString.Invariant($"{methods[i].Name.PadRight(width)} {Median(times[i]),10:F2} {times[i].Min(),10:F2}   {results[i]:N0} {methods[i].Unit}"));
		}

		if (pairs.Count == 0)
		{
			return;
		}

		Console.WriteLine();
		Console.WriteLine("difference, round by round (the second method's time less the first's in the same round):");
		Console.WriteLine($"{"pair".PadRight(2 * width)} {"median ms",10} {"min ms",10} {"max ms",10}   what");
		foreach (var pair in pairs)
		{
			var other = Index(methods, pair.Name);
			var baseline = Index(methods, pair.BaseName);
			var differences = Enumerable.Range(0, rounds).Select(r => times[other][r] - times[baseline][r]).ToArray();
			var name = $"{pair.Name} - {pair.BaseName}";
			Console.WriteLine(FormattableString.Invariant(
				$"{name.PadRight(2 * width)} {Median(differences),10:F2} {differences.Min(),10:F2} {differences.Max(),10:F2}   {pair.Label}"));
		}
	}

	/// <summary>Runs each method once, untimed, and prints its result: a check that every method works before a window.</summary>
	/// <param name="methods">The methods.</param>
	/// <returns>Each method's result, by its name.</returns>
	public static IReadOnlyDictionary<string, long> Check(IReadOnlyList<Method> methods)
	{
		var width = Math.Max(16, methods.Max(m => m.Name.Length) + 1);
		var results = new Dictionary<string, long>();
		foreach (var method in methods)
		{
			var result = method.Run();
			results[method.Name] = result;
			Console.WriteLine(FormattableString.Invariant($"{method.Name.PadRight(width)} {result:N0} {method.Unit}"));
		}

		return results;
	}

	/// <summary>Returns the index of a method by its name.</summary>
	/// <param name="methods">The methods.</param>
	/// <param name="name">The name.</param>
	/// <returns>The index.</returns>
	/// <exception cref="ArgumentException">No method has the name.</exception>
	private static int Index(IReadOnlyList<Method> methods, string name)
	{
		for (var i = 0; i < methods.Count; i++)
		{
			if (methods[i].Name == name)
			{
				return i;
			}
		}

		throw new ArgumentException($"No method is named {name}.", nameof(name));
	}

	/// <summary>Returns the median of values: the middle one, or the mean of the middle two.</summary>
	/// <param name="values">The values, at least one.</param>
	/// <returns>The median.</returns>
	private static double Median(double[] values)
	{
		var sorted = values.OrderBy(v => v).ToArray();
		var middle = sorted.Length / 2;

		return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
	}
}
