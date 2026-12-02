using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Reports;
using BenchmarkDotNet.Running;

namespace CsvHelper.Benchmarks;

/// <summary>A benchmark class whose every benchmark decrypts a number of bytes, for <see cref="DecryptedThroughputColumn"/>.</summary>
public interface IDecryptedBytes
{
	/// <summary>Gets the bytes each benchmark of the class decrypts, once the class is set up.</summary>
	public long DecryptedBytes { get; }
}

/// <summary>Adds <see cref="DecryptedThroughputColumn"/> to a class of decryption benchmarks.</summary>
public sealed class DecryptedThroughputConfig : ManualConfig
{
	/// <summary>Initializes a new instance of the <see cref="DecryptedThroughputConfig"/> class, with the column.</summary>
	public DecryptedThroughputConfig()
	{
		AddColumn(new DecryptedThroughputColumn());
	}
}

/// <summary>
/// Shows the megabytes a decryption benchmark decrypts per second, from the mean time and the bytes its class says
/// (<see cref="IDecryptedBytes"/>): of ciphertext, where <see cref="ThroughputColumn"/> counts the CSV a read or a write
/// processes. The bytes are read from an instance of the class set up in the host process, once for each set of
/// parameters (<see cref="BenchCases.SetUp"/>).
/// </summary>
public sealed class DecryptedThroughputColumn : IColumn
{
	/// <summary>Each class's bytes, by class and parameter values.</summary>
	private static readonly Dictionary<(Type Type, string Parameters), long> Bytes = [];

	/// <inheritdoc/>
	public string Id => nameof(DecryptedThroughputColumn);

	/// <inheritdoc/>
	public string ColumnName => "Decrypted MB/s";

	/// <inheritdoc/>
	public bool AlwaysShow => true;

	/// <inheritdoc/>
	public ColumnCategory Category => ColumnCategory.Custom;

	/// <inheritdoc/>
	public int PriorityInCategory => 1;

	/// <inheritdoc/>
	public bool IsNumeric => true;

	/// <inheritdoc/>
	public UnitType UnitType => UnitType.Dimensionless;

	/// <inheritdoc/>
	public string Legend => "Megabytes decrypted per second (mean): of ciphertext, or of an .xls stream with its clear record headers";

	/// <inheritdoc/>
	public bool IsAvailable(Summary summary) => true;

	/// <inheritdoc/>
	public bool IsDefault(Summary summary, BenchmarkCase benchmarkCase) => false;

	/// <inheritdoc/>
	public string GetValue(Summary summary, BenchmarkCase benchmarkCase) => GetValue(summary, benchmarkCase, SummaryStyle.Default);

	/// <inheritdoc/>
	public string GetValue(Summary summary, BenchmarkCase benchmarkCase, SummaryStyle style)
	{
		var report = summary[benchmarkCase];
		if (report?.ResultStatistics is null)
		{
			return "-";
		}

		var bytes = Of(benchmarkCase);
		if (bytes == 0)
		{
			return "-";
		}

		var seconds = report.ResultStatistics.Mean / 1e9;

		return (bytes / 1e6 / seconds).ToString("N0");
	}

	/// <summary>Returns the bytes a benchmark decrypts, from an instance of its class set up the first time, with its parameter values.</summary>
	/// <param name="benchmarkCase">The benchmark.</param>
	/// <returns>The bytes, or 0 for a class that doesn't say them.</returns>
	private static long Of(BenchmarkCase benchmarkCase)
	{
		var type = benchmarkCase.Descriptor.Type;
		if (!typeof(IDecryptedBytes).IsAssignableFrom(type))
		{
			return 0;
		}

		var key = (type, benchmarkCase.Parameters.ValueInfo);
		lock (Bytes)
		{
			if (Bytes.TryGetValue(key, out var bytes))
			{
				return bytes;
			}

			bytes = ((IDecryptedBytes)BenchCases.SetUp(benchmarkCase, null)).DecryptedBytes;
			Bytes[key] = bytes;

			return bytes;
		}
	}
}
