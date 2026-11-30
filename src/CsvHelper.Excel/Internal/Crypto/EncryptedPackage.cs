using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// Opens a password-protected workbook's package ([MS-OFFCRYPTO] 2.3.4): reads its compound file's <c>EncryptionInfo</c>
/// stream by its version (agile or standard encryption), tries the passwords, checks agile encryption's integrity, and
/// gives the plaintext package as an input of its own (<see cref="WorkbookInput.OpenDecryptedAsync"/>), which the zip's
/// reader then reads as any package, and so tells an <c>.xlsx</c> from an <c>.xlsb</c> inside.
/// </summary>
/// <remarks>
/// <para>
/// <b>The order.</b> Everything a file says is read and checked before any hashing: the <c>EncryptionInfo</c> stream under
/// <see cref="PartLimits.MaxPartSize"/>, its parameters, and the package's size against its ciphertext. Then the
/// passwords, each a spin: the one given, if any (the empty string is one), then Excel's default password,
/// <c>VelvetSweatshop</c>, as Excel tries it (Phase 10's decision 13); when neither verifies,
/// <see cref="ExcelPasswordException"/>. Then agile encryption's integrity, one pass over the package (decision 11, and the
/// plan's recommendation 6: required). The spin runs on the caller's thread; the token cancels it.
/// </para>
/// <para>
/// <b>What it refuses.</b> A version no Office encryption has, or parameters that break its schema, are
/// <see cref="InvalidDataException"/>; a cipher, chaining or hash it doesn't decrypt, extensible encryption (a third-party
/// module) and a key encryptor for a certificate alone are <see cref="NotSupportedException"/> naming them; a system policy
/// that refuses an algorithm is <see cref="NotSupportedException"/> saying so (recommendation 7).
/// </para>
/// <para>
/// <b>Checked once, then read.</b> The integrity pass reads the whole package at the open, and the decrypting stream reads
/// it again, segment by segment, for as long as the workbook is open (decision 14): the check covers the file as it was at
/// the open. A path is opened so that others can write it (as Excel saves), and a caller's seekable stream is read in place,
/// so a process that writes the file while the workbook is open could change its ciphertext after the check, and in CBC a
/// changed block garbles its plaintext block and flips the same bits of the next. The design accepts this rather than check
/// each read: such a writer could as well have replaced the file before the open.
/// </para>
/// <para>
/// <b>What it keeps.</b> The password is never kept, and never in a message. The keys made from it are cleared once the
/// secret key is decrypted; the decrypting stream holds that key until it is disposed (recommendation 8).
/// </para>
/// </remarks>
internal static class EncryptedPackage
{
	/// <summary>Excel's default password, which Excel tries when a workbook is encrypted and none is given (decision 13).</summary>
	public const string DefaultPassword = "VelvetSweatshop";

	/// <summary>The message of an encrypted workbook when no password is given, and Excel's default doesn't open it.</summary>
	public const string NeedsPassword = "The workbook is encrypted and needs a password to open: set ExcelReaderOptions.Password.";

	/// <summary>The message of an encrypted workbook when the password given, and Excel's default, don't open it.</summary>
	public const string WrongPassword = "The password doesn't open the workbook.";

	/// <summary>The bytes of a segment: each is decrypted alone.</summary>
	public const int SegmentSize = 4096;

	/// <summary>The stream of the encryption's version and parameters.</summary>
	public const string InfoName = "EncryptionInfo";

	/// <summary>The stream of the package's size and ciphertext.</summary>
	public const string PackageName = "EncryptedPackage";

	/// <summary>The most characters of a name from the file that a message shows, such as a cipher's or a module's.</summary>
	private const int ShownLength = 64;

	/// <summary>
	/// Opens the package of a compound file that has <c>EncryptionInfo</c> and <c>EncryptedPackage</c> streams, as the open's
	/// dispatch found them. The input it returns owns the file; when the open fails, the file is the caller's to dispose.
	/// </summary>
	/// <param name="file">The compound file.</param>
	/// <param name="password">The password given, or <see langword="null"/> for none.</param>
	/// <param name="limits">The workbook's limits: <c>EncryptionInfo</c> is held under <see cref="PartLimits.MaxPartSize"/>.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read, and the spin.</param>
	/// <returns>A task whose result is the input of the plaintext package, a zip archive.</returns>
	/// <exception cref="ExcelPasswordException">Neither the password given nor Excel's default opens the workbook.</exception>
	/// <exception cref="InvalidDataException">
	/// The encryption's parameters or the package are damaged, the package fails its integrity check, or it isn't a zip
	/// archive once decrypted.
	/// </exception>
	/// <exception cref="NotSupportedException">
	/// The workbook is encrypted with a cipher, chaining or hash CsvHelper.Excel doesn't decrypt, by a third-party module,
	/// or for a certificate; or the system's cryptography policy refuses an algorithm.
	/// </exception>
	public static async ValueTask<WorkbookInput> OpenAsync(CompoundFile file, string? password, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var info = await ReadInfoAsync(file, limits, async, cancellationToken).ConfigureAwait(false);
		var encryption = Parse(info, limits);
		if (!file.TryFindStream(CompoundFile.RootId, PackageName, out var id))
		{
			throw new InvalidDataException($"The compound file has an {InfoName} stream but no {PackageName}: it is a damaged password-protected workbook.");
		}

		var package = file.OpenStream(id);
		PackageKey? key = null;
		DecryptingStream? decrypting = null;
		try
		{
			var size = await ReadSizeAsync(package, encryption.IsAgile, async, cancellationToken).ConfigureAwait(false);
			key = Unlock(encryption, password, cancellationToken);
			await encryption.CheckIntegrityAsync(key, package, async, cancellationToken).ConfigureAwait(false);
			decrypting = new DecryptingStream(package, key, size);

			return await WorkbookInput.OpenDecryptedAsync(decrypting, file, async, cancellationToken).ConfigureAwait(false);
		}
		catch
		{
			// The decrypting stream owns the package's stream and the key, once it is made.
			if (decrypting is not null)
			{
				decrypting.Dispose();
			}
			else
			{
				key?.Dispose();
				package.Dispose();
			}

			throw;
		}
	}

	/// <summary>
	/// Reads the encryption from an <c>EncryptionInfo</c> stream's bytes, by its version: 4.4 is agile; 2.2, 3.2 and 4.2
	/// standard; 3.3 and 4.3 extensible, which a third-party module made.
	/// </summary>
	/// <param name="info">The stream's bytes.</param>
	/// <param name="limits">The workbook's limits, for the descriptor's XML.</param>
	/// <returns>The encryption.</returns>
	/// <exception cref="InvalidDataException">The version is none of Office's, or the parameters are damaged.</exception>
	/// <exception cref="NotSupportedException">The workbook is encrypted in a way CsvHelper.Excel doesn't decrypt.</exception>
	public static PackageEncryption Parse(byte[] info, PartLimits limits)
	{
		if (info.Length < 8)
		{
			throw new InvalidDataException($"The workbook's {InfoName} is cut short: it has {info.Length} bytes, fewer than its version's and flags' 8.");
		}

		var major = BinaryPrimitives.ReadUInt16LittleEndian(info);
		var minor = BinaryPrimitives.ReadUInt16LittleEndian(info.AsSpan(2));
		if (major == 4 && minor == 4)
		{
			var reserved = BinaryPrimitives.ReadUInt32LittleEndian(info.AsSpan(4));
			if (reserved != 0x40)
			{
				throw new InvalidDataException($"The workbook's {InfoName} is damaged: its agile encryption's reserved field is 0x{reserved:X8}, where it is always 0x00000040.");
			}

			return AgileEncryption.Parse(info, limits);
		}

		if (minor == 2 && major is 2 or 3 or 4)
		{
			return StandardEncryption.Parse(info);
		}

		if (minor == 3 && major is 3 or 4)
		{
			throw Extensible(StandardEncryption.TryReadProvider(info));
		}

		throw new InvalidDataException(
			$"The workbook's {InfoName} is version {major}.{minor}, which is none of Office's encryptions: standard 2.2, 3.2 or 4.2, extensible 3.3 or 4.3, or agile 4.4.");
	}

	/// <summary>The exception for an encryption by a third-party module (extensible encryption, [MS-OFFCRYPTO] 2.3.4.4).</summary>
	/// <param name="provider">The module's provider name, as the file gives it, or <see langword="null"/>.</param>
	/// <returns>The exception.</returns>
	public static NotSupportedException Extensible(string? provider) =>
		new($"The workbook is encrypted by a third-party encryption module{(string.IsNullOrEmpty(provider) ? "" : $" ({Shown(provider!)})")}, which CsvHelper.Excel " +
			"doesn't decrypt: only the module's own software opens it.");

	/// <summary>
	/// A name from the file for a message, such as a cipher's: control characters written as <c>\x05</c>, and at most 64
	/// characters, since the file can make it as long as it likes.
	/// </summary>
	/// <param name="name">The name.</param>
	/// <returns>Its text.</returns>
	public static string Shown(string name)
	{
		var cut = name.Length > ShownLength ? name.Substring(0, ShownLength) : name;
		var text = CompoundFile.Show(cut);

		return name.Length > ShownLength ? text + "..." : text;
	}

	/// <summary>Reads the <c>EncryptionInfo</c> stream whole, a held part under <see cref="PartLimits.MaxPartSize"/>.</summary>
	/// <param name="file">The compound file.</param>
	/// <param name="limits">The workbook's limits.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the stream's bytes.</returns>
	/// <exception cref="InvalidDataException">The stream is larger than the limit, or the compound file is damaged.</exception>
	private static async ValueTask<byte[]> ReadInfoAsync(CompoundFile file, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		if (!file.TryFindStream(CompoundFile.RootId, InfoName, out var id))
		{
			throw new InvalidDataException($"The compound file has an {PackageName} stream but no {InfoName}: it is a damaged password-protected workbook.");
		}

		var (most, limit) = CompoundFile.HeldLimit(limits.MaxPartSize);
		var size = file.SizeOf(id);
		if (size > most)
		{
			throw new InvalidDataException($"The compound file's {InfoName} stream is larger than {limit}: it has {size} bytes.");
		}

		// Its chain is walked for its size before anything is allocated, so the bytes are the file's.
		using var stream = file.OpenStream(id);
		var info = new byte[size];
		var read = await ReadAsync(stream, info, async, cancellationToken).ConfigureAwait(false);
		if (read < info.Length)
		{
			throw new InvalidDataException($"The compound file's {InfoName} stream is cut short.");
		}

		return info;
	}

	/// <summary>
	/// Reads a package's size, its first 8 bytes, and checks it against the ciphertext after them
	/// (<see cref="DecryptingStream.CheckSize"/>), before any hashing.
	/// </summary>
	/// <param name="package">The <c>EncryptedPackage</c> stream, at its start.</param>
	/// <param name="agile">Whether the encryption is agile, whose segments are numbered in 32 bits.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the plaintext's size.</returns>
	/// <exception cref="InvalidDataException">The stream is shorter than its size says, or than 8 bytes.</exception>
	private static async ValueTask<long> ReadSizeAsync(Stream package, bool agile, bool async, CancellationToken cancellationToken)
	{
		var header = new byte[8];
		var read = await ReadAsync(package, header, async, cancellationToken).ConfigureAwait(false);
		if (read < header.Length)
		{
			throw new InvalidDataException($"The workbook's {PackageName} is cut short: it has {read} bytes, fewer than the 8 of its size.");
		}

		return DecryptingStream.CheckSize(BinaryPrimitives.ReadUInt64LittleEndian(header), package.Length - header.Length, agile);
	}

	/// <summary>
	/// Tries the passwords, in turn: the one given, if any, then Excel's default, unless it is the one given.
	/// </summary>
	/// <param name="encryption">The encryption.</param>
	/// <param name="password">The password given, or <see langword="null"/>.</param>
	/// <param name="cancellationToken">Cancels the spins.</param>
	/// <returns>The package's secret key.</returns>
	/// <exception cref="ExcelPasswordException">Neither opens the workbook.</exception>
	private static PackageKey Unlock(PackageEncryption encryption, string? password, CancellationToken cancellationToken)
	{
		if (password is not null && encryption.TryUnlock(password, cancellationToken) is { } given)
		{
			return given;
		}

		if (!string.Equals(password, DefaultPassword, StringComparison.Ordinal) && encryption.TryUnlock(DefaultPassword, cancellationToken) is { } fallback)
		{
			return fallback;
		}

		throw new ExcelPasswordException(password is null ? NeedsPassword : WrongPassword, password is not null);
	}

	/// <summary>Reads into a buffer until it is full or the stream ends.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="buffer">The buffer.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the bytes read.</returns>
	private static async ValueTask<int> ReadAsync(Stream stream, byte[] buffer, bool async, CancellationToken cancellationToken)
	{
		var done = 0;
		while (done < buffer.Length)
		{
			var count = async
				? await stream.ReadAsync(buffer, done, buffer.Length - done, cancellationToken).ConfigureAwait(false)
				: stream.Read(buffer, done, buffer.Length - done);
			if (count == 0)
			{
				break;
			}

			done += count;
		}

		return done;
	}
}
