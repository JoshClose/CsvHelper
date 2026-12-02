namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// A read's allocation once the runtime has tiered its code up, for the allocation tests that compare two sizes of a read
/// (step 18p's review, B1): on .NET 8 the unoptimized code of the binary formats' read path allocates 256 bytes a row until
/// the runtime tiers it up, so a test run alone, before other tests have warmed that code, saw the large size allocate
/// megabytes. The tiering waits for a quiet spell after the code first runs and compiles in the background: a pause, not
/// a further read, lets the optimized code in. <see cref="Compared"/> measures two sizes so, after a warm-up and in rounds
/// (step 18x's finding 8: on a loaded machine the unoptimized code can allocate the same in three reads in a row, which
/// <see cref="Settled"/> alone takes for the optimized code's).
/// </summary>
internal static class SettledAllocation
{
	/// <summary>The most reads <see cref="Settled"/> makes.</summary>
	public const int MostReads = 8;

	/// <summary>The most rounds <see cref="Compared"/> measures.</summary>
	public const int MostRounds = 4;

	/// <summary>The pause before each read.</summary>
	public static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(200);

	/// <summary>The pause before a round of <see cref="Compared"/> after the first.</summary>
	public static readonly TimeSpan RoundPause = TimeSpan.FromSeconds(1);

	/// <summary>
	/// The allocations of a large read and a small one, each <see cref="Settled"/>, the large first, after the small one
	/// settled once and dropped, so that the runtime has seen the read path; and, while they differ by the tolerance or
	/// more, measured again after <see cref="RoundPause"/>, up to <see cref="MostRounds"/> rounds. An allocation the
	/// optimized code makes for each row is in every round; the runtime's tiering isn't. On .NET 8, run alone after CI's
	/// chunked step on a loaded machine, an <c>.xlsb</c> read of formulas as strings allocated 5,277,008 bytes in each of
	/// three reads of 20,000 rows, warm-up or not, and then 184,656 for 2,000, as at both sizes on .NET 10 and when run with
	/// its neighbours (step 18x's finding 8). On .NET Framework, which counts no allocation a thread makes, each read once.
	/// </summary>
	/// <param name="large">The large read, whose result is its allocation.</param>
	/// <param name="small">The small read.</param>
	/// <param name="tolerance">The difference under which the two agree.</param>
	/// <returns>The last round's large read's settled allocation and reads, the small read's, and the rounds measured.</returns>
	public static ((long Allocated, int Reads) Large, (long Allocated, int Reads) Small, int Rounds) Compared(Func<long> large, Func<long> small, long tolerance)
	{
#if NET
		Settled(small);
		for (var round = 1; ; round++)
		{
			var many = Settled(large);
			var few = Settled(small);
			if (Math.Abs(many.Allocated - few.Allocated) < tolerance || round == MostRounds)
			{
				return (many, few, round);
			}

			Thread.Sleep(RoundPause);
		}
#else
		_ = tolerance;

		return (Settled(large), Settled(small), 1);
#endif
	}

	/// <summary>
	/// The least allocation of up to <see cref="MostReads"/> reads, each after <see cref="Pause"/>, stopping at the third or
	/// later when two in a row agree. An allocation the optimized code makes is in every read, so the least keeps it; one
	/// the runtime makes once, or the unoptimized code makes, isn't. On .NET Framework, which counts no allocation a thread
	/// makes, one read.
	/// </summary>
	/// <param name="read">A read, whose result is its allocation.</param>
	/// <returns>The least allocation, and the reads made.</returns>
	public static (long Allocated, int Reads) Settled(Func<long> read)
	{
#if NET
		var least = long.MaxValue;
		var previous = -1L;
		for (var reads = 1; reads <= MostReads; reads++)
		{
			Thread.Sleep(Pause);
			var allocated = read();
			least = Math.Min(least, allocated);
			if (reads >= 3 && allocated == previous)
			{
				return (least, reads);
			}

			previous = allocated;
		}

		return (least, MostReads);
#else
		read();

		return (0, 1);
#endif
	}
}
