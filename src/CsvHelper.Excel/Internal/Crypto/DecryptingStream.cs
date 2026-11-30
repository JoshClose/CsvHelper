using System;
using System.IO;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// A password-protected workbook's package, decrypted as it is read: seekable and read-only, over the
/// <c>EncryptedPackage</c> stream, with one segment of 4,096 bytes held (Phase 10's decision 14). Segments decrypt alone,
/// so a seek costs at most one segment's decryption, and the zip's reader reads the package in place, as it reads a file.
/// </summary>
/// <remarks>
/// <para>
/// <b>Its bytes.</b> The <c>EncryptedPackage</c> stream is the plaintext's size, 8 bytes, then the ciphertext: the
/// plaintext padded to AES's 16-byte block, in segments of 4,096 bytes, each decrypted with the package's key
/// (<see cref="PackageKey"/>). <see cref="Length"/> is the size; the padding, and any bytes past it, are never read as the
/// package's.
/// </para>
/// <para>
/// <b>Errors.</b> A ciphertext cut short is <see cref="InvalidDataException"/>, as the compound stream's are, and so is a
/// decryption the platform fails, so that the zip's reader above tells damage from a stream's <see cref="IOException"/>.
/// Reads after the workbook is disposed throw <see cref="ObjectDisposedException"/>. One reader at a time, as the
/// workbook's streams are read.
/// </para>
/// <para>
/// <b>Its keys.</b> It owns the package's stream and its key; disposing it disposes both, which clears the key, and clears
/// the segment's plaintext it holds.
/// </para>
/// </remarks>
internal sealed class DecryptingStream : Stream
{
	private readonly Stream package;
	private readonly PackageKey key;
	private readonly long length;
	private readonly long encryptedEnd;
	private readonly byte[] ciphertext = new byte[EncryptedPackage.SegmentSize];
	private readonly byte[] plaintext = new byte[EncryptedPackage.SegmentSize];
	private long segment = -1;
	private int held;
	private long position;
	private bool disposed;

	/// <summary>Creates the stream.</summary>
	/// <param name="package">The <c>EncryptedPackage</c> stream, which the stream owns.</param>
	/// <param name="key">The package's secret key, which the stream owns.</param>
	/// <param name="length">The plaintext's size, checked against the ciphertext (<see cref="CheckSize"/>).</param>
	public DecryptingStream(Stream package, PackageKey key, long length)
	{
		this.package = package;
		this.key = key;
		this.length = length;
		encryptedEnd = RoundUp(length);
	}

	/// <inheritdoc/>
	/// <remarks>False once the stream is disposed.</remarks>
	public override bool CanRead => !disposed;

	/// <inheritdoc/>
	/// <remarks>False once the stream is disposed.</remarks>
	public override bool CanSeek => !disposed;

	/// <inheritdoc/>
	public override bool CanWrite => false;

	/// <inheritdoc/>
	/// <remarks>Throws <see cref="ObjectDisposedException"/> once the stream is disposed, as a disposed stream's members do.</remarks>
	public override long Length
	{
		get
		{
			CheckOpen();

			return length;
		}
	}

	/// <inheritdoc/>
	/// <remarks>Throws <see cref="ObjectDisposedException"/> once the stream is disposed.</remarks>
	public override long Position
	{
		get
		{
			CheckOpen();

			return position;
		}

		set
		{
			CheckOpen();
			if (value < 0)
			{
				throw new ArgumentOutOfRangeException(nameof(value), value, "The position can't be negative.");
			}

			position = value;
		}
	}

	/// <summary>
	/// The plaintext's size of a package, from its <c>StreamSize</c> and its ciphertext's bytes. The size is the whole of
	/// its 64 bits, or its low 32 bits when the whole is past the ciphertext (a writer may leave the high ones unset); the
	/// ciphertext must hold the size rounded up to AES's block, and any bytes past that are padding. Agile encryption numbers
	/// its segments in 32 bits, so its package can't pass 2^32 segments.
	/// </summary>
	/// <param name="streamSize">The <c>StreamSize</c> the package's first 8 bytes give.</param>
	/// <param name="ciphertext">The bytes of the package after them.</param>
	/// <param name="agile">Whether the encryption is agile.</param>
	/// <returns>The plaintext's size.</returns>
	/// <exception cref="InvalidDataException">The ciphertext is shorter than the size needs, or agile's segments would pass 2^32.</exception>
	public static long CheckSize(ulong streamSize, long ciphertext, bool agile)
	{
		var size = streamSize;
		if (size > (ulong)ciphertext)
		{
			size &= 0xFFFFFFFF;
		}

		if (size > (ulong)ciphertext || RoundUp((long)size) > ciphertext)
		{
			throw new InvalidDataException(
				$"The workbook's encrypted package is cut short: its size is {streamSize} bytes, and its ciphertext has {ciphertext}, fewer than that size rounded up to AES's 16-byte block.");
		}

		if (agile && size > 0 && (RoundUp((long)size) - 1) / EncryptedPackage.SegmentSize > uint.MaxValue)
		{
			throw new InvalidDataException(
				$"The workbook's encrypted package is damaged: its size of {size} bytes is more than agile encryption's 2^32 segments of {EncryptedPackage.SegmentSize} bytes hold.");
		}

		return (long)size;
	}

	/// <inheritdoc/>
	public override long Seek(long offset, SeekOrigin origin)
	{
		CheckOpen();
		var target = origin switch
		{
			SeekOrigin.Begin => offset,
			SeekOrigin.Current => position + offset,
			SeekOrigin.End => length + offset,
			_ => throw new ArgumentException("The origin is not a SeekOrigin.", nameof(origin)),
		};
		if (target < 0)
		{
			throw new IOException("A seek can't move before the stream's start.");
		}

		position = target;

		return position;
	}

	/// <inheritdoc/>
	public override int Read(byte[] buffer, int offset, int count)
	{
		CheckArguments(buffer, offset, count);
		CheckOpen();
		var done = 0;
		while (done < count && position < length)
		{
			var index = position / EncryptedPackage.SegmentSize;
			if (index != segment)
			{
				var cipherCount = Load(index);
				var filled = 0;
				while (filled < cipherCount)
				{
					var read = package.Read(ciphertext, filled, cipherCount - filled);
					if (read == 0)
					{
						throw CutShort();
					}

					filled += read;
				}

				Decrypt(index, cipherCount);
			}

			done += Copy(buffer.AsSpan(offset + done, count - done));
		}

		return done;
	}

#if NET || NETSTANDARD2_1
	/// <inheritdoc/>
	public override int Read(Span<byte> buffer)
	{
		CheckOpen();
		var done = 0;
		while (done < buffer.Length && position < length)
		{
			var index = position / EncryptedPackage.SegmentSize;
			if (index != segment)
			{
				var cipherCount = Load(index);
				var filled = 0;
				while (filled < cipherCount)
				{
					var read = package.Read(ciphertext.AsSpan(filled, cipherCount - filled));
					if (read == 0)
					{
						throw CutShort();
					}

					filled += read;
				}

				Decrypt(index, cipherCount);
			}

			done += Copy(buffer.Slice(done));
		}

		return done;
	}

	/// <inheritdoc/>
	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ReadCoreAsync(buffer, cancellationToken);
#endif

	/// <inheritdoc/>
	public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
	{
		CheckArguments(buffer, offset, count);

		return ReadCoreAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
	}

	/// <inheritdoc/>
	public override void Flush()
	{
	}

	/// <inheritdoc/>
	public override void SetLength(long value) => throw new NotSupportedException("A workbook's decrypted package is read-only.");

	/// <inheritdoc/>
	public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("A workbook's decrypted package is read-only.");

	/// <inheritdoc/>
	protected override void Dispose(bool disposing)
	{
		if (!disposed)
		{
			disposed = true;
			CryptographicOperations.ZeroMemory(plaintext);
			CryptographicOperations.ZeroMemory(ciphertext);
			key.Dispose();
			package.Dispose();
		}

		base.Dispose(disposing);
	}

	/// <summary>The bytes rounded up to AES's 16-byte block.</summary>
	/// <param name="bytes">The bytes, 0 or more and less than <see cref="long.MaxValue"/> less 15.</param>
	/// <returns>The bytes rounded up.</returns>
	private static long RoundUp(long bytes) => (bytes + BlockCipher.BlockSize - 1) & ~(long)(BlockCipher.BlockSize - 1);

	/// <summary>Checks the arguments of a read into an array.</summary>
	/// <param name="buffer">The array.</param>
	/// <param name="offset">Where in it the bytes go.</param>
	/// <param name="count">The most bytes to read.</param>
	/// <exception cref="ArgumentNullException"><paramref name="buffer"/> is <see langword="null"/>.</exception>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> or <paramref name="count"/> is outside the array.</exception>
	private static void CheckArguments(byte[] buffer, int offset, int count)
	{
		ArgumentNullException.ThrowIfNull(buffer);
		if (offset < 0 || offset > buffer.Length)
		{
			throw new ArgumentOutOfRangeException(nameof(offset), offset, "The offset is outside the buffer.");
		}

		if (count < 0 || count > buffer.Length - offset)
		{
			throw new ArgumentOutOfRangeException(nameof(count), count, "The count is outside the buffer.");
		}
	}

	/// <summary>Reads into a memory asynchronously, a segment's ciphertext at a time; see <see cref="Read(byte[], int, int)"/>.</summary>
	/// <param name="buffer">Where the bytes go; on .NET Standard 2.0 and .NET Framework, over an array.</param>
	/// <param name="cancellationToken">Cancels the read.</param>
	/// <returns>A task whose result is the bytes read: fewer than asked for only at the package's end.</returns>
	/// <exception cref="ObjectDisposedException">The stream or the workbook is disposed.</exception>
	/// <exception cref="InvalidDataException">The ciphertext is cut short, or can't be decrypted.</exception>
	private async ValueTask<int> ReadCoreAsync(Memory<byte> buffer, CancellationToken cancellationToken)
	{
		CheckOpen();
		var done = 0;
		while (done < buffer.Length && position < length)
		{
			var index = position / EncryptedPackage.SegmentSize;
			if (index != segment)
			{
				var cipherCount = Load(index);
				var filled = 0;
				while (filled < cipherCount)
				{
					var read = await package.ReadAsync(ciphertext.AsMemory(filled, cipherCount - filled), cancellationToken).ConfigureAwait(false);
					if (read == 0)
					{
						throw CutShort();
					}

					filled += read;
				}

				Decrypt(index, cipherCount);
			}

			done += Copy(buffer.Span.Slice(done));
		}

		return done;
	}

	/// <summary>Starts loading a segment: forgets the one held and puts the package's stream at the segment's ciphertext.</summary>
	/// <param name="index">The segment's number.</param>
	/// <returns>The ciphertext's bytes to read: whole blocks, up to the size rounded up.</returns>
	private int Load(long index)
	{
		segment = -1;
		var start = index * EncryptedPackage.SegmentSize;
		package.Position = 8 + start;

		return (int)Math.Min(EncryptedPackage.SegmentSize, encryptedEnd - start);
	}

	/// <summary>Decrypts the segment's ciphertext read, and holds its plaintext.</summary>
	/// <param name="index">The segment's number.</param>
	/// <param name="cipherCount">The ciphertext's bytes.</param>
	/// <exception cref="InvalidDataException">The platform's AES transform failed.</exception>
	private void Decrypt(long index, int cipherCount)
	{
		try
		{
			key.DecryptSegment(index, ciphertext, cipherCount, plaintext);
		}
		catch (CryptographicException e)
		{
			throw new InvalidDataException($"The workbook's encrypted package can't be decrypted at segment {index}: {e.Message}", e);
		}

		var start = index * EncryptedPackage.SegmentSize;
		held = (int)Math.Min(EncryptedPackage.SegmentSize, length - start);
		segment = index;
	}

	/// <summary>Copies the held segment's plaintext from the position, and moves the position past it.</summary>
	/// <param name="destination">Where it goes.</param>
	/// <returns>The bytes copied, more than 0.</returns>
	private int Copy(Span<byte> destination)
	{
		var at = (int)(position - (segment * EncryptedPackage.SegmentSize));
		var take = Math.Min(destination.Length, held - at);
		plaintext.AsSpan(at, take).CopyTo(destination);
		position += take;

		return take;
	}

	/// <summary>The exception for a ciphertext the package's stream ends inside.</summary>
	/// <returns>The exception.</returns>
	private static InvalidDataException CutShort() => new("The workbook's encrypted package is cut short: its stream ends inside its ciphertext.");

	/// <summary>Throws when the stream is disposed.</summary>
	/// <exception cref="ObjectDisposedException">It is disposed.</exception>
	private void CheckOpen()
	{
		if (disposed)
		{
			throw new ObjectDisposedException("ExcelWorkbook", "The workbook is disposed.");
		}
	}
}
