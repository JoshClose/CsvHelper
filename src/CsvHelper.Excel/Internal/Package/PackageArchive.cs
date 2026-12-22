using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The zip archive of a workbook, read with <see cref="ZipArchive"/> from its <see cref="WorkbookInput"/>, and its entries
/// by part name (<see cref="PartName"/>). Every part is read through a <see cref="LimitedReadStream"/>, which counts its
/// bytes toward the workbook's <see cref="InflateGuard"/>.
/// </summary>
/// <remarks>
/// The async open reads the zip's central directory synchronously on every target: on net10.0
/// <c>ZipArchive.CreateAsync</c> leaves it to <see cref="ZipArchive.Entries"/>, which has no async form, and before net10.0
/// <see cref="ZipArchive"/> has no async API. On net10.0 the async open's parts then open asynchronously
/// (<c>ZipArchiveEntry.OpenAsync</c>), and before it synchronously.
/// </remarks>
internal sealed class PackageArchive : IDisposable, IAsyncDisposable
{
	private readonly ZipArchive archive;
	private readonly WorkbookInput input;
	private readonly Dictionary<string, ZipArchiveEntry> entries;
	private readonly InflateGuard guard;
	private bool disposed;

	/// <summary>Creates the archive over its input.</summary>
	/// <param name="archive">The zip archive.</param>
	/// <param name="input">The input the archive reads, which disposing the archive disposes.</param>
	private PackageArchive(ZipArchive archive, WorkbookInput input)
	{
		this.archive = archive;
		this.input = input;
		// The input's, held here as well: every part's stream counts its reads toward it.
		guard = input.Guard;
		entries = new Dictionary<string, ZipArchiveEntry>(PartName.Comparer);
		foreach (var entry in archive.Entries)
		{
			var name = PartName.Normalize(entry.FullName);
			// A folder, not a part. Of two entries with the same part name, the first one counts.
			if (name.Length > 0 && !name.EndsWith("/", StringComparison.Ordinal))
			{
				entries.TryAdd(name, entry);
			}
		}
	}

	/// <summary>The workbook's byte budget.</summary>
	public InflateGuard Guard => guard;

	/// <summary>Whether the archive is disposed: its parts' streams then throw <see cref="ObjectDisposedException"/>.</summary>
	public bool IsDisposed => disposed;

	/// <summary>The names of the package's parts, normalized.</summary>
	public IEnumerable<string> PartNames => entries.Keys;

	/// <summary>
	/// Opens the workbook at a path: its <see cref="WorkbookInput"/>, then the archive. For tests and benchmarks, which
	/// open a package alone; a workbook opens its input itself.
	/// </summary>
	/// <param name="path">The path of the workbook.</param>
	/// <param name="limits">The limits, for the copy of a non-seekable input.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous open.</param>
	/// <returns>A task whose result is the archive.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
	/// <exception cref="InvalidDataException">
	/// The file is not a workbook, or is an empty zip archive, or its zip is corrupt, or it is a compound file, which isn't
	/// a zip (<see cref="WorkbookSource.OpenAsync"/> reads those).
	/// </exception>
	/// <exception cref="NotSupportedException">The file is an Excel 2.x-4.0 file, or markup.</exception>
	/// <exception cref="IOException">The file can't be opened.</exception>
	public static async ValueTask<PackageArchive> OpenAsync(string path, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var input = await WorkbookInput.OpenAsync(path, limits, async, cancellationToken).ConfigureAwait(false);

		return await OpenAsync(input, async, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Opens the workbook in a stream: its <see cref="WorkbookInput"/>, then the archive. For tests and benchmarks, which
	/// open a package alone; a workbook opens its input itself.
	/// </summary>
	/// <param name="input">The stream of the workbook: seekable, or copied to a temporary file.</param>
	/// <param name="leaveOpen">Whether to leave <paramref name="input"/> open when the archive is disposed.</param>
	/// <param name="limits">The limits, for the copy of a non-seekable input.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous open.</param>
	/// <param name="tempDirectory">The folder of the temporary copy; <see cref="Path.GetTempPath"/> unless a test says otherwise.</param>
	/// <returns>A task whose result is the archive.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
	/// <exception cref="ArgumentException"><paramref name="input"/> can't be read.</exception>
	/// <exception cref="InvalidDataException">
	/// The stream is not a workbook, or is an empty zip archive, or its zip is corrupt, or it is a compound file, which isn't
	/// a zip, or a non-seekable stream is longer than the limit.
	/// </exception>
	/// <exception cref="NotSupportedException">The stream is an Excel 2.x-4.0 file, or markup.</exception>
	public static async ValueTask<PackageArchive> OpenAsync(
		Stream input, bool leaveOpen, PartLimits limits, bool async, CancellationToken cancellationToken, string? tempDirectory = null)
	{
		var opened = await WorkbookInput.OpenAsync(input, leaveOpen, limits, async, cancellationToken, tempDirectory).ConfigureAwait(false);

		return await OpenAsync(opened, async, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Opens the zip archive of an input whose first bytes are a zip's, as <see cref="WorkbookInput"/> checked them. The
	/// archive owns the input: disposing it disposes the input, and when the open fails, the input is disposed but for
	/// the caller's stream, which is the caller's to dispose then (<see cref="WorkbookInput.LeaveOpen"/>).
	/// </summary>
	/// <param name="input">The input.</param>
	/// <param name="async">Whether to open asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous open.</param>
	/// <returns>
	/// A task whose result is the archive. The sync open returns it completed, without a state machine of its own; only the
	/// async open has one.
	/// </returns>
	/// <exception cref="InvalidDataException">The zip is corrupt.</exception>
	public static ValueTask<PackageArchive> OpenAsync(WorkbookInput input, bool async, CancellationToken cancellationToken)
	{
		if (async)
		{
			return OpenZipAsync(input, cancellationToken);
		}

		ZipArchive? archive = null;
		try
		{
			archive = new ZipArchive(input.Stream, ZipArchiveMode.Read, true, Encoding.UTF8);

			return new ValueTask<PackageArchive>(new PackageArchive(archive, input));
		}
		catch (Exception e)
		{
			archive?.Dispose();
			// Only what the open made: the caller's stream is the caller's to dispose when the open fails.
			input.LeaveOpen();
			input.Dispose();
			if (IsCorruptZip(e))
			{
				throw Corrupt(e);
			}

			throw;
		}
	}

	/// <summary>Opens the zip archive of an input asynchronously. See <see cref="OpenAsync(WorkbookInput, bool, CancellationToken)"/>.</summary>
	/// <param name="input">The input.</param>
	/// <param name="cancellationToken">Cancels the open.</param>
	/// <returns>A task whose result is the archive.</returns>
	/// <exception cref="InvalidDataException">The zip is corrupt.</exception>
	private static async ValueTask<PackageArchive> OpenZipAsync(WorkbookInput input, CancellationToken cancellationToken)
	{
		ZipArchive? archive = null;
		try
		{
#if NET10_0_OR_GREATER
			archive = await ZipArchive.CreateAsync(input.Stream, ZipArchiveMode.Read, true, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
#else
			archive = new ZipArchive(input.Stream, ZipArchiveMode.Read, true, Encoding.UTF8);
#endif

			return new PackageArchive(archive, input);
		}
		catch (Exception e)
		{
			archive?.Dispose();
			// Only what the open made: the caller's stream is the caller's to dispose when the open fails.
			input.LeaveOpen();
			await input.DisposeAsync().ConfigureAwait(false);
			if (IsCorruptZip(e))
			{
				throw Corrupt(e);
			}

			throw;
		}
	}

	/// <summary>
	/// Whether an exception from reading the zip's central directory means the zip is corrupt, though it isn't an
	/// <see cref="InvalidDataException"/>, which is what <see cref="ZipArchive"/> throws for most corruption:
	/// <list type="bullet">
	/// <item>an <see cref="IOException"/> that <c>System.IO.Compression</c> throws itself ("Zip file corrupt: unexpected end of
	/// stream reached", before .NET 10), as opposed to one from the stream;</item>
	/// <item>an <see cref="ArgumentException"/> from inside it, such as .NET Framework's "Illegal characters in path" for an
	/// entry's name.</item>
	/// </list>
	/// The stack trace's text tells where it came from, without the reflection that trimming would warn about. The word before
	/// a frame's method is in the language of .NET Framework's language pack (<c>at</c>, <c>bei</c>), so it isn't looked at.
	/// </summary>
	/// <param name="e">The exception.</param>
	/// <returns>Whether the zip is corrupt.</returns>
	private static bool IsCorruptZip(Exception e)
	{
		const string Compression = "System.IO.Compression.";
		var trace = e.StackTrace ?? "";
		if (e.GetType() == typeof(IOException))
		{
			return trace.Split('\n')[0].Contains(" " + Compression);
		}

		return e is ArgumentException && e is not ArgumentNullException && trace.Contains(Compression);
	}

	/// <summary>The exception for a zip whose central directory can't be read (<see cref="IsCorruptZip"/>).</summary>
	/// <param name="e">What reading it threw.</param>
	/// <returns>The exception, with <paramref name="e"/> as its inner exception.</returns>
	private static InvalidDataException Corrupt(Exception e) => new($"The workbook's zip archive is corrupt: {e.Message}", e);

	/// <summary>
	/// Makes disposing the archive leave the caller's stream open, for an open that fails after the archive: the caller's
	/// stream is the caller's to dispose then, as when the archive itself fails to open. A temporary copy is still deleted.
	/// </summary>
	public void LeaveInputOpen() => input.LeaveOpen();

	/// <summary>Whether the package has a part.</summary>
	/// <param name="partName">The part's name, normalized.</param>
	/// <returns>Whether the part is there.</returns>
	public bool Contains(string partName) => entries.ContainsKey(partName);

	/// <summary>
	/// The uncompressed size of a part as the zip declares it, before it is inflated: a hint for sizing, since a zip can
	/// state it wrongly. What a part really inflates to is counted as it is read.
	/// </summary>
	/// <param name="partName">The part's name, normalized.</param>
	/// <returns>The declared size, or 0 when the package has no such part.</returns>
	public long DeclaredSize(string partName) => entries.TryGetValue(partName, out var entry) ? entry.Length : 0;

	/// <summary>
	/// Opens a part for reading. A part held in memory (<paramref name="held"/>) must declare a size within
	/// <see cref="PartLimits.MaxPartSize"/> before it is inflated, and must stay within it as it is read.
	/// </summary>
	/// <param name="partName">The part's name, normalized.</param>
	/// <param name="held">Whether the part is held in memory, rather than streamed as a sheet is.</param>
	/// <param name="limits">The limits of the call that reads the part.</param>
	/// <param name="async">Whether to open the entry asynchronously (on net10.0).</param>
	/// <param name="cancellationToken">Cancels an asynchronous open.</param>
	/// <returns>A task whose result is the part's stream.</returns>
	/// <exception cref="InvalidDataException">The part is missing, or declares a size past the limit, or can't be inflated.</exception>
	/// <exception cref="ObjectDisposedException">The archive is disposed.</exception>
	public ValueTask<LimitedReadStream> OpenPartAsync(string partName, bool held, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		ObjectDisposedException.ThrowIf(disposed, this);
		if (!entries.TryGetValue(partName, out var entry))
		{
			throw new InvalidDataException($"The workbook has no part {partName}.");
		}

		if (held && entry.Length > limits.MaxPartSize)
		{
			throw new InvalidDataException(
				$"{partName} is larger than ExcelReaderOptions.MaxPartSize ({limits.MaxPartSize} bytes uncompressed): its size in the zip is {entry.Length} bytes.");
		}

		var maxPartSize = held ? limits.MaxPartSize : long.MaxValue;
#if NET10_0_OR_GREATER
		if (async)
		{
			return OpenEntryAsync(entry, partName, maxPartSize, limits, cancellationToken);
		}
#endif

		return new ValueTask<LimitedReadStream>(new LimitedReadStream(entry.Open(), this, partName, maxPartSize, limits.MaxUncompressedSize));
	}

	/// <summary>Opens a part to read its XML, with a window bounded by <see cref="PartLimits.MaxPartSize"/>. See <see cref="OpenPartAsync"/>.</summary>
	/// <param name="partName">The part's name, normalized.</param>
	/// <param name="held">Whether the part is held in memory, rather than streamed as a sheet is.</param>
	/// <param name="limits">The limits of the call that reads the part.</param>
	/// <param name="async">Whether to open the entry asynchronously (on net10.0).</param>
	/// <param name="cancellationToken">Cancels an asynchronous open.</param>
	/// <returns>A task whose result is the scanner, which owns the part's stream.</returns>
	/// <exception cref="InvalidDataException">The part is missing, or declares a size past the limit, or can't be inflated.</exception>
	/// <exception cref="ObjectDisposedException">The archive is disposed.</exception>
	public async ValueTask<XmlScanner> OpenXmlAsync(string partName, bool held, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var stream = await OpenPartAsync(partName, held, limits, async, cancellationToken).ConfigureAwait(false);

		return new XmlScanner(new XmlWindow(stream, partName, limits.MaxPartSize));
	}

#if NET10_0_OR_GREATER
	/// <summary>Opens an entry asynchronously, with <see cref="ZipArchiveEntry.OpenAsync"/>.</summary>
	/// <param name="entry">The entry.</param>
	/// <param name="partName">The part's name.</param>
	/// <param name="maxPartSize">The most bytes the part may inflate to.</param>
	/// <param name="limits">The limits of the call that reads the part.</param>
	/// <param name="cancellationToken">Cancels the open.</param>
	/// <returns>A task whose result is the part's stream.</returns>
	private async ValueTask<LimitedReadStream> OpenEntryAsync(
		ZipArchiveEntry entry, string partName, long maxPartSize, PartLimits limits, CancellationToken cancellationToken)
	{
		var inner = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);

		return new LimitedReadStream(inner, this, partName, maxPartSize, limits.MaxUncompressedSize);
	}

#endif
	/// <summary>Disposes the archive, and its input (a temporary copy is deleted, and the caller's stream disposed unless it is left open).</summary>
	public void Dispose()
	{
		if (disposed)
		{
			return;
		}

		disposed = true;
		archive.Dispose();
		input.Dispose();
	}

	/// <summary>Asynchronously disposes the archive, and its input.</summary>
	/// <returns>A task that completes when they are disposed.</returns>
	public async ValueTask DisposeAsync()
	{
		if (disposed)
		{
			return;
		}

		disposed = true;
#if NET10_0_OR_GREATER
		await archive.DisposeAsync().ConfigureAwait(false);
#else
		archive.Dispose();
#endif
		await input.DisposeAsync().ConfigureAwait(false);
	}
}
