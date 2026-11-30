using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The input of a workbook, checked by its first bytes: a stream that can seek (a path's <see cref="FileStream"/>, the
/// caller's stream, or a temporary copy of a stream that can't), what it is and whether disposing the input disposes it,
/// and the workbook's <see cref="InflateGuard"/>, which counts the copy. A zip archive opens, for
/// <see cref="PackageArchive"/>, and a compound file, for <see cref="CompoundFile"/> (<see cref="IsCompound"/>); every other
/// input throws, naming what it is when Excel opens it.
/// </summary>
/// <remarks>
/// <para>
/// A path opens a <see cref="FileStream"/> that lets other processes read, write and delete the file, so that a workbook
/// open in Excel can be read, and Excel can still save it: Excel saves to a new file and swaps it in, and the input goes
/// on reading the copy it opened. A seekable stream is read as it is, from its start whatever its position (as
/// <see cref="ZipArchive"/> reads it). A non-seekable one is copied to a temporary file first, because
/// <see cref="ZipArchive"/> would copy it into memory; the copy counts toward <see cref="PartLimits.MaxUncompressedSize"/>,
/// and the file is deleted when the input is disposed (on Windows, by the operating system even if the process ends
/// first; elsewhere, as soon as it is open).
/// </para>
/// <para>
/// The first 8 bytes tell what the input is before a non-seekable one is copied, so that an input they reject is never
/// copied. A zip's local file header (<c>PK 03 04</c>) opens. So does a compound file's signature (a password-protected
/// workbook, an <c>.xls</c>, or another program's document), whose streams then tell what it is
/// (<see cref="WorkbookSource.OpenAsync"/>): a non-seekable one is copied first, since the compound file's reader
/// seeks, so a compound file that is no workbook is rejected only after its copy. An Excel 2.x-4.0 file (BIFF2-4, whose
/// first record is a BOF of its version's length) and markup throw <see cref="NotSupportedException"/>; an empty zip
/// and anything else <see cref="InvalidDataException"/>. Markup is <c>&lt;</c> after an optional byte-order mark
/// (UTF-8, or UTF-16 in either byte order) and white space, within the first kilobyte, which is read only when the
/// first byte may start it: an XML Spreadsheet 2003 file when that kilobyte has SpreadsheetML's namespace or Excel's
/// progid, and HTML or other markup otherwise, as web applications' Excel exports often are.
/// </para>
/// <para>
/// The input owns what it opened, a path's file or a temporary copy, and the caller's stream unless it is left open. An
/// open that fails disposes only what it made, since the caller's stream is the caller's to dispose then;
/// <see cref="LeaveOpen"/> keeps that rule for an open that fails after the input's.
/// </para>
/// <para>
/// A password-protected workbook's package is an input of its own (<see cref="OpenDecryptedAsync"/>): its stream the
/// decrypting one, its budget the compound file's input's, so that the copy of a non-seekable input and what the package
/// inflates to count together. It owns the compound file, which owns the outer input: disposing it disposes all three,
/// and <see cref="LeaveOpen"/> reaches the caller's stream through them.
/// </para>
/// <para>
/// The open is written once for both modes, with an <c>async</c> flag: the async open reads the first bytes and copies a
/// non-seekable input asynchronously, and the sync one never awaits. The zip's central directory is then read
/// synchronously on every target, as <see cref="PackageArchive"/> says.
/// </para>
/// </remarks>
internal sealed class WorkbookInput : IDisposable, IAsyncDisposable
{
	/// <summary>The bytes the input's first read checks: enough for a compound file's signature.</summary>
	private const int SignatureLength = 8;

	/// <summary>The bytes markup is looked for in: read only when the first byte may start it.</summary>
	private const int MarkupLength = 1024;

	/// <summary>The size of the buffer that copies a non-seekable input.</summary>
	private const int CopyBufferSize = 81920;

	/// <summary>SpreadsheetML's namespace, which an XML Spreadsheet 2003 file's root declares.</summary>
	private const string SpreadsheetNamespace = "urn:schemas-microsoft-com:office:spreadsheet";

	/// <summary>
	/// The program an XML Spreadsheet 2003 file names in the processing instruction Excel writes before its root,
	/// <c>&lt;?mso-application progid="Excel.Sheet"?&gt;</c>. Excel's HTML names it differently
	/// (<c>&lt;meta name=ProgId content=Excel.Sheet&gt;</c>).
	/// </summary>
	private const string SpreadsheetProgId = "progid=\"Excel.Sheet\"";

	/// <summary>The signature of a zip's local file header, <c>50 4B 03 04</c> (<c>PK</c> and two bytes): the first entry of an archive.</summary>
	private static ReadOnlySpan<byte> LocalFileHeader => [0x50, 0x4B, 0x03, 0x04];

	/// <summary>The signature of a zip's end of central directory, <c>50 4B 05 06</c>: first, it is an archive with no entries.</summary>
	private static ReadOnlySpan<byte> EndOfCentralDirectory => [0x50, 0x4B, 0x05, 0x06];

	/// <summary>
	/// The signature of a compound file (OLE2), which password-protected workbooks, <c>.xls</c> workbooks and other
	/// programs' documents, such as Word's <c>.doc</c>, are.
	/// </summary>
	private static ReadOnlySpan<byte> CompoundSignature => [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

	/// <summary>The first record of an Excel 2.x file (BIFF2): a BOF, record <c>0x0009</c>, of 4 bytes.</summary>
	private static ReadOnlySpan<byte> Biff2 => [0x09, 0x00, 0x04, 0x00];

	/// <summary>The first record of an Excel 3.0 file (BIFF3): a BOF, record <c>0x0209</c>, of 6 bytes.</summary>
	private static ReadOnlySpan<byte> Biff3 => [0x09, 0x02, 0x06, 0x00];

	/// <summary>The first record of an Excel 4.0 file (BIFF4): a BOF, record <c>0x0409</c>, of 6 bytes.</summary>
	private static ReadOnlySpan<byte> Biff4 => [0x09, 0x04, 0x06, 0x00];

	/// <summary>UTF-8's byte-order mark.</summary>
	private static ReadOnlySpan<byte> Utf8Bom => [0xEF, 0xBB, 0xBF];

	/// <summary>UTF-16's byte-order mark, little-endian.</summary>
	private static ReadOnlySpan<byte> Utf16LittleEndianBom => [0xFF, 0xFE];

	/// <summary>UTF-16's byte-order mark, big-endian.</summary>
	private static ReadOnlySpan<byte> Utf16BigEndianBom => [0xFE, 0xFF];

	private readonly Stream stream;
	private readonly Kind kind;
	private readonly InflateGuard guard;
	private readonly bool compound;
	private readonly CompoundFile? container;
	private bool ownsStream;

	/// <summary>Creates the input over a stream it can seek.</summary>
	/// <param name="stream">The stream the workbook is read from, at its start.</param>
	/// <param name="kind">What <paramref name="stream"/> is.</param>
	/// <param name="ownsStream">Whether disposing the input disposes <paramref name="stream"/>.</param>
	/// <param name="guard">The workbook's byte budget, which counts the copy of a non-seekable input already.</param>
	/// <param name="compound">Whether the input is a compound file, rather than a zip archive.</param>
	/// <param name="container">The compound file a decrypted package's input owns, or <see langword="null"/>.</param>
	private WorkbookInput(Stream stream, Kind kind, bool ownsStream, InflateGuard guard, bool compound, CompoundFile? container = null)
	{
		this.stream = stream;
		this.kind = kind;
		this.ownsStream = ownsStream;
		this.guard = guard;
		this.compound = compound;
		this.container = container;
	}

	/// <summary>The stream the workbook is read from, which can seek: at its start when the open returns.</summary>
	public Stream Stream => stream;

	/// <summary>The workbook's byte budget, which counts the copy of a non-seekable input.</summary>
	public InflateGuard Guard => guard;

	/// <summary>
	/// Whether the input is a compound file (its first bytes <c>D0 CF 11 E0 A1 B1 1A E1</c>), for <see cref="CompoundFile"/>,
	/// rather than a zip archive, for <see cref="PackageArchive"/>.
	/// </summary>
	public bool IsCompound => compound;

	/// <summary>Opens the input at a path.</summary>
	/// <param name="path">The path of the workbook.</param>
	/// <param name="limits">The limits, for the copy of a non-seekable input: a file is read in place.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous open.</param>
	/// <returns>A task whose result is the input, which owns the file.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="path"/> is <see langword="null"/>.</exception>
	/// <exception cref="InvalidDataException">The file is not a workbook, or is an empty zip archive.</exception>
	/// <exception cref="NotSupportedException">The file is an Excel 2.x-4.0 file, or markup.</exception>
	/// <exception cref="IOException">The file can't be opened.</exception>
	public static async ValueTask<WorkbookInput> OpenAsync(string path, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		ArgumentNullException.ThrowIfNull(path);
		var options = async ? FileOptions.Asynchronous : FileOptions.None;
		var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, options);
		try
		{
			return await OpenCoreAsync(file, true, false, limits, async, cancellationToken, null).ConfigureAwait(false);
		}
		catch
		{
			await DisposeAsync(file, async).ConfigureAwait(false);

			throw;
		}
	}

	/// <summary>Opens the input in a stream.</summary>
	/// <param name="input">The stream of the workbook: seekable, or copied to a temporary file.</param>
	/// <param name="leaveOpen">
	/// Whether disposing the input leaves <paramref name="input"/> open. A stream that is copied is disposed once the copy
	/// is made, unless this is <see langword="true"/>.
	/// </param>
	/// <param name="limits">The limits, for the copy of a non-seekable input.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous open.</param>
	/// <param name="tempDirectory">The folder of the temporary copy; <see cref="Path.GetTempPath"/> unless a test says otherwise.</param>
	/// <returns>A task whose result is the input.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
	/// <exception cref="ArgumentException"><paramref name="input"/> can't be read.</exception>
	/// <exception cref="InvalidDataException">
	/// The stream is not a workbook, or is an empty zip archive, or a non-seekable stream is longer than the limit.
	/// </exception>
	/// <exception cref="NotSupportedException">The stream is an Excel 2.x-4.0 file, or markup.</exception>
	public static ValueTask<WorkbookInput> OpenAsync(
		Stream input, bool leaveOpen, PartLimits limits, bool async, CancellationToken cancellationToken, string? tempDirectory = null) =>
		OpenCoreAsync(input, false, leaveOpen, limits, async, cancellationToken, tempDirectory);

	/// <summary>
	/// Opens the input of a password-protected workbook's package: its decrypted bytes, which must start as a zip archive's
	/// do (<c>PK 03 04</c>), as an <c>.xlsx</c>'s and an <c>.xlsb</c>'s package does. The input owns the decrypting stream and
	/// the compound file, and shares the compound file's budget. When the bytes aren't a zip's, nothing is disposed: the
	/// caller disposes what it made.
	/// </summary>
	/// <param name="decrypted">The decrypting stream, which can seek, at its start.</param>
	/// <param name="file">The compound file the package is in.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the input, at the package's start.</returns>
	/// <exception cref="InvalidDataException">The package isn't a zip archive once decrypted.</exception>
	public static async ValueTask<WorkbookInput> OpenDecryptedAsync(Stream decrypted, CompoundFile file, bool async, CancellationToken cancellationToken)
	{
		var first = new byte[LocalFileHeader.Length];
		var length = 0;
		while (length < first.Length)
		{
			var count = async
				? await decrypted.ReadAsync(first, length, first.Length - length, cancellationToken).ConfigureAwait(false)
				: decrypted.Read(first, length, first.Length - length);
			if (count == 0)
			{
				break;
			}

			length += count;
		}

		if (!first.AsSpan(0, length).StartsWith(LocalFileHeader))
		{
			throw new InvalidDataException(
				"The workbook's encrypted package isn't a zip archive once decrypted, though its password verifies: it is damaged, or isn't a workbook's.");
		}

		decrypted.Position = 0;

		return new WorkbookInput(decrypted, Kind.Decrypted, true, file.Guard, false, file);
	}

	/// <summary>
	/// Makes disposing the input leave the caller's stream open, for an open that fails after the input's: the caller's
	/// stream is the caller's to dispose then, as when the input itself fails to open. A path's file is still closed, and
	/// a temporary copy still deleted. A decrypted package's input passes it on to the compound file's.
	/// </summary>
	public void LeaveOpen()
	{
		if (kind == Kind.Caller)
		{
			ownsStream = false;
		}

		container?.LeaveInputOpen();
	}

	/// <summary>
	/// Disposes the stream when the input owns it: a path's file is closed, a temporary copy deleted, and the caller's
	/// stream disposed unless it is left open. A decrypted package's input disposes the decrypting stream, which clears its
	/// key, and then the compound file and its input.
	/// </summary>
	public void Dispose()
	{
		if (ownsStream)
		{
			stream.Dispose();
		}

		container?.Dispose();
	}

	/// <summary>Asynchronously disposes the stream when the input owns it. See <see cref="Dispose"/>.</summary>
	/// <returns>A task that completes when it is disposed.</returns>
	public ValueTask DisposeAsync()
	{
		if (container is not null)
		{
			return DisposeDecryptedAsync();
		}

		return ownsStream ? stream.DisposeAsync() : default;
	}

	/// <summary>Opens the input in a stream: the caller's, or the file a path opened.</summary>
	/// <param name="input">The stream.</param>
	/// <param name="file">Whether <paramref name="input"/> is the file of a path, rather than the caller's stream.</param>
	/// <param name="leaveOpen">Whether disposing the input leaves <paramref name="input"/> open.</param>
	/// <param name="limits">The limits, for the copy of a non-seekable input.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous open.</param>
	/// <param name="tempDirectory">The folder of the temporary copy, or <see langword="null"/> for <see cref="Path.GetTempPath"/>.</param>
	/// <returns>A task whose result is the input.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="input"/> is <see langword="null"/>.</exception>
	/// <exception cref="ArgumentException"><paramref name="input"/> can't be read.</exception>
	/// <exception cref="InvalidDataException">
	/// The stream is not a workbook, or is an empty zip archive, or a non-seekable stream is longer than the limit.
	/// </exception>
	/// <exception cref="NotSupportedException">The stream is an Excel 2.x-4.0 file, or markup.</exception>
	private static async ValueTask<WorkbookInput> OpenCoreAsync(
		Stream input, bool file, bool leaveOpen, PartLimits limits, bool async, CancellationToken cancellationToken, string? tempDirectory)
	{
		ArgumentNullException.ThrowIfNull(input);
		if (!input.CanRead)
		{
			throw new ArgumentException("The stream can't be read.", nameof(input));
		}

		var seekable = input.CanSeek;
		if (seekable)
		{
			// From the start, wherever the stream is: ZipArchive reads a seekable stream as a whole, from its end and at
			// the offsets the zip gives from its start.
			input.Position = 0;
		}

		// The first bytes: 8, or up to a kilobyte when the first may start markup, so that a zip is read no further. The
		// loop is the open's own rather than a method's, which would add a state machine to every open.
		var first = new byte[SignatureLength];
		var length = 0;
		while (length < first.Length)
		{
			var count = async
				? await input.ReadAsync(first.AsMemory(length), cancellationToken).ConfigureAwait(false)
				: input.Read(first, length, first.Length - length);
			if (count == 0)
			{
				break;
			}

			length += count;
			if (length == SignatureLength && MayStartMarkup(first[0]))
			{
				Array.Resize(ref first, MarkupLength);
			}
		}

		if (seekable)
		{
			input.Position = 0;
			var isCompound = Check(first.AsSpan(0, length));

			return new WorkbookInput(input, file ? Kind.File : Kind.Caller, !leaveOpen, new InflateGuard(), isCompound);
		}

		// Checked before the copy, so that an input that is rejected is never copied.
		var compound = Check(first.AsSpan(0, length));
		var guard = new InflateGuard();
		var copy = await CopyToTempFileAsync(input, first.AsMemory(0, length), guard, limits, async, cancellationToken, tempDirectory).ConfigureAwait(false);
		try
		{
			if (!leaveOpen)
			{
				await DisposeAsync(input, async).ConfigureAwait(false);
			}
		}
		catch
		{
			await DisposeAsync(copy, async).ConfigureAwait(false);

			throw;
		}

		return new WorkbookInput(copy, Kind.Copy, true, guard, compound);
	}

	/// <summary>Asynchronously disposes a decrypted package's input: the decrypting stream, then the compound file and its input.</summary>
	/// <returns>A task that completes when they are disposed.</returns>
	private async ValueTask DisposeDecryptedAsync()
	{
		if (ownsStream)
		{
			await stream.DisposeAsync().ConfigureAwait(false);
		}

		await container!.DisposeAsync().ConfigureAwait(false);
	}

	/// <summary>Whether an input's first byte may start markup: a byte-order mark's first byte, white space or <c>&lt;</c>.</summary>
	/// <param name="first">The input's first byte.</param>
	/// <returns>Whether to read the input's first kilobyte, which markup is looked for in.</returns>
	private static bool MayStartMarkup(byte first) =>
		first is 0xEF or 0xFF or 0xFE or (byte)' ' or (byte)'\t' or (byte)'\r' or (byte)'\n' or (byte)'<';

	/// <summary>
	/// Checks that the input starts as a zip archive with entries or a compound file does, and throws, naming what it is,
	/// when it doesn't.
	/// </summary>
	/// <param name="first">The input's first bytes: 8, or up to a kilobyte when the first may start markup, or fewer when the input is shorter.</param>
	/// <returns>Whether the input is a compound file; <see langword="false"/> for a zip archive.</returns>
	/// <exception cref="InvalidDataException">The input is not a workbook, or is an empty zip archive.</exception>
	/// <exception cref="NotSupportedException">The input is an Excel 2.x-4.0 file, or markup.</exception>
	private static bool Check(ReadOnlySpan<byte> first)
	{
		// A local file header: the first entry of an archive.
		if (first.StartsWith(LocalFileHeader))
		{
			return false;
		}

		// The end of the central directory, first: an archive with no entries.
		if (first.StartsWith(EndOfCentralDirectory))
		{
			throw new InvalidDataException("The input is an empty zip archive, which has no workbook.");
		}

		// A password-protected workbook, an .xls, or another program's document: its streams tell which.
		if (first.StartsWith(CompoundSignature))
		{
			return true;
		}

		// A BOF with its version's length, not its two bytes alone, so that any other binary starting 09 00 is not a workbook.
		if (first.StartsWith(Biff2))
		{
			throw OldExcel("2.x", 2);
		}

		if (first.StartsWith(Biff3))
		{
			throw OldExcel("3.0", 3);
		}

		if (first.StartsWith(Biff4))
		{
			throw OldExcel("4.0", 4);
		}

		if (IsMarkup(first, out var spreadsheet))
		{
			throw new NotSupportedException(spreadsheet
				? "The input is an XML Spreadsheet 2003 file (SpreadsheetML), which Excel opens but CsvHelper.Excel doesn't read: save it as an .xlsx workbook."
				: "The input is HTML or other markup, not a workbook, as web applications' Excel exports often are; Excel opens it, but " +
					"CsvHelper.Excel doesn't read it: save it as an .xlsx workbook.");
		}

		throw new InvalidDataException("The input is not a workbook: an .xlsx workbook is a zip archive, which starts with 'PK'.");
	}

	/// <summary>The exception for an Excel 2.x-4.0 file.</summary>
	/// <param name="version">Excel's version, such as <c>2.x</c>.</param>
	/// <param name="biff">The file's BIFF version, 2 to 4.</param>
	/// <returns>The exception, which names the file's version and suggests saving it as an <c>.xlsx</c>.</returns>
	private static NotSupportedException OldExcel(string version, int biff) =>
		new($"The input is an Excel {version} file (BIFF{biff}), which CsvHelper.Excel doesn't read: save it as an .xlsx workbook.");

	/// <summary>
	/// Whether the input is markup: <c>&lt;</c> after an optional byte-order mark and white space (space, tab, carriage
	/// return and line feed), in its first bytes; and if so, whether it is SpreadsheetML, whose namespace or progid is in
	/// them.
	/// </summary>
	/// <param name="first">The input's first bytes, up to a kilobyte.</param>
	/// <param name="spreadsheet">Whether the markup is an XML Spreadsheet 2003 file.</param>
	/// <returns>Whether the input is markup.</returns>
	private static bool IsMarkup(ReadOnlySpan<byte> first, out bool spreadsheet)
	{
		var encoding = Encoding.UTF8;
		var start = 0;
		if (first.StartsWith(Utf8Bom))
		{
			start = Utf8Bom.Length;
		}
		else if (first.StartsWith(Utf16LittleEndianBom))
		{
			encoding = Encoding.Unicode;
			start = Utf16LittleEndianBom.Length;
		}
		else if (first.StartsWith(Utf16BigEndianBom))
		{
			encoding = Encoding.BigEndianUnicode;
			start = Utf16BigEndianBom.Length;
		}

		// Decoded as a whole: the bytes are few, and only an input that is rejected gets here. A character the kilobyte
		// cuts in two decodes to U+FFFD.
		var text = encoding.GetString(first.Slice(start).ToArray());
		var i = 0;
		while (i < text.Length && text[i] is ' ' or '\t' or '\r' or '\n')
		{
			i++;
		}

		var markup = i < text.Length && text[i] == '<';
		spreadsheet = markup && (text.Contains(SpreadsheetNamespace) || text.Contains(SpreadsheetProgId));

		return markup;
	}

	/// <summary>Copies a non-seekable input to a temporary file, which is deleted when it is disposed.</summary>
	/// <param name="input">The input, after its first bytes.</param>
	/// <param name="first">The input's first bytes, already read.</param>
	/// <param name="guard">The workbook's byte budget, which the copy counts toward.</param>
	/// <param name="limits">The limits.</param>
	/// <param name="async">Whether to copy asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous copy.</param>
	/// <param name="tempDirectory">The folder of the file, or <see langword="null"/> for <see cref="Path.GetTempPath"/>.</param>
	/// <returns>A task whose result is the file, at its start.</returns>
	/// <exception cref="InvalidDataException">The input is longer than <see cref="PartLimits.MaxUncompressedSize"/>.</exception>
	private static async ValueTask<FileStream> CopyToTempFileAsync(
		Stream input, ReadOnlyMemory<byte> first, InflateGuard guard, PartLimits limits, bool async, CancellationToken cancellationToken, string? tempDirectory)
	{
		var windows = IsWindows();
		var path = Path.Combine(tempDirectory ?? Path.GetTempPath(), "CsvHelper.Excel." + Path.GetRandomFileName());
		var options = (windows ? FileOptions.DeleteOnClose : FileOptions.None) | (async ? FileOptions.Asynchronous : FileOptions.None);
		var file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, options);
		try
		{
			if (!windows)
			{
				// The open handle keeps the file readable, and nothing is left behind if the process ends.
				File.Delete(path);
			}

			Count(first.Length);
			await WriteAsync(file, first, async, cancellationToken).ConfigureAwait(false);
			var buffer = new byte[CopyBufferSize];
			while (true)
			{
				var count = async
					? await input.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)
					: input.Read(buffer, 0, buffer.Length);
				if (count == 0)
				{
					break;
				}

				Count(count);
				await WriteAsync(file, buffer.AsMemory(0, count), async, cancellationToken).ConfigureAwait(false);
			}

			if (async)
			{
				await file.FlushAsync(cancellationToken).ConfigureAwait(false);
			}
			else
			{
				file.Flush();
			}

			file.Position = 0;

			return file;
		}
		catch
		{
			await DisposeAsync(file, async).ConfigureAwait(false);

			throw;
		}

		void Count(int bytes)
		{
			if (!guard.TryCharge(bytes, limits.MaxUncompressedSize))
			{
				throw new InvalidDataException(
					$"The input stream is longer than ExcelReaderOptions.MaxUncompressedSize ({limits.MaxUncompressedSize} bytes), which bounds its copy to a temporary file too.");
			}
		}
	}

	/// <summary>Writes bytes to a file.</summary>
	/// <param name="file">The file.</param>
	/// <param name="bytes">The bytes.</param>
	/// <param name="async">Whether to write asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous write.</param>
	/// <returns>A task that completes when the bytes are written.</returns>
	private static ValueTask WriteAsync(FileStream file, ReadOnlyMemory<byte> bytes, bool async, CancellationToken cancellationToken)
	{
		if (async)
		{
			return file.WriteAsync(bytes, cancellationToken);
		}

#if NET || NETSTANDARD2_1
		file.Write(bytes.Span);
#else
		var array = bytes.ToArray();
		file.Write(array, 0, array.Length);
#endif

		return default;
	}

	/// <summary>Disposes a stream, synchronously or not.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="async">Whether to dispose it asynchronously.</param>
	/// <returns>A task that completes when it is disposed.</returns>
	private static ValueTask DisposeAsync(Stream stream, bool async)
	{
		if (async)
		{
			return stream.DisposeAsync();
		}

		stream.Dispose();

		return default;
	}

	/// <summary>Whether the process runs on Windows, which can delete a file when its last handle closes.</summary>
	/// <returns>Whether it is Windows.</returns>
	private static bool IsWindows()
	{
#if NET
		return OperatingSystem.IsWindows();
#else
		return Environment.OSVersion.Platform == PlatformID.Win32NT;
#endif
	}

	/// <summary>What the input's stream is.</summary>
	private enum Kind : byte
	{
		/// <summary>The file at the caller's path, which the input opened.</summary>
		File,

		/// <summary>The caller's stream, which can seek.</summary>
		Caller,

		/// <summary>A temporary copy of the caller's stream, which can't seek.</summary>
		Copy,

		/// <summary>A password-protected workbook's package, decrypted as it is read, over the compound file it owns.</summary>
		Decrypted,
	}
}
