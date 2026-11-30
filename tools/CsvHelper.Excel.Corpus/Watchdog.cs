using System;
using System.Diagnostics;
using System.Threading;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Stops the Excel this tool started when it hasn't answered in time: an invisible Excel that asks for a password, or shows
/// any other dialog, blocks the COM call that opened the workbook, and stopping it is the only way back. It stops that
/// process alone, never another Excel, and then the blocked call fails.
/// </summary>
internal sealed class Watchdog : IDisposable
{
	/// <summary>The timer that stops the process.</summary>
	private readonly Timer timer;

	/// <summary>Whether the watchdog stopped the process.</summary>
	private volatile bool fired;

	/// <summary>Starts a watchdog over a process.</summary>
	/// <param name="process">The Excel this tool started, or <see langword="null"/> when it isn't known, which nothing stops.</param>
	/// <param name="limit">How long it has.</param>
	public Watchdog(Process? process, TimeSpan limit)
	{
		timer = new Timer(_ => Stop(process), null, limit, Timeout.InfiniteTimeSpan);
	}

	/// <summary>Whether the watchdog stopped the process.</summary>
	public bool Fired => fired;

	/// <summary>Ends the watch: the process is left running.</summary>
	public void Dispose() => timer.Dispose();

	/// <summary>Stops the process, if it is still running.</summary>
	/// <param name="process">The process, or <see langword="null"/>.</param>
	private void Stop(Process? process)
	{
		if (process is null || process.HasExited)
		{
			return;
		}

		fired = true;
		process.Kill();
		Console.WriteLine($"  stopped Excel (process {process.Id}), which hadn't answered");
	}
}
