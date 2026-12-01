namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// A read's allocation once the runtime has tiered its code up, for the allocation tests that compare two sizes of a read
/// (step 18p's review, B1): on .NET 8 the unoptimized code of the binary formats' read path allocates 256 bytes a row until
/// the runtime tiers it up, so a test run alone, before other tests have warmed that code, saw the large size allocate
/// megabytes. The tiering waits for a quiet spell after the code first runs and compiles in the background: a pause, not
/// a further read, lets the optimized code in.
/// </summary>
internal static class SettledAllocation
{
	/// <summary>The most reads <see cref="Settled"/> makes.</summary>
	public const int MostReads = 8;

	/// <summary>The pause before each read.</summary>
	public static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(200);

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
