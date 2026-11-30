using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// A stream of a compound file: its bytes, read-only and seekable, over the file's sectors or over the mini stream's, by
/// its <see cref="SectorMap"/>. Each read seeks its base to the run it is in, so the file's streams can be read in turn.
/// </summary>
/// <remarks>
/// A read fills what it is asked for across runs, up to the stream's end, so that a short read means only the end. A
/// base that ends before a run the chain names, a file cut short, is <see cref="InvalidDataException"/> naming the
/// stream, never <see cref="IOException"/> or a short read, so that a zip or BIFF reader above tells it as damage. Reads
/// after the compound file is disposed throw <see cref="ObjectDisposedException"/>. One reader at a time, as the file is
/// read by one thread at a time.
/// </remarks>
internal sealed class CompoundStream : Stream
{
	private readonly CompoundFile file;
	private readonly Stream source;
	private readonly SectorMap map;
	private readonly string name;
	private long position;
	private bool disposed;

	/// <summary>Creates the stream.</summary>
	/// <param name="file">The compound file, whose disposal ends the stream's reads.</param>
	/// <param name="source">The base: the file's stream, or the mini stream.</param>
	/// <param name="map">Where the stream's bytes are in the base.</param>
	/// <param name="name">What the stream is, for errors, such as "stream Workbook".</param>
	public CompoundStream(CompoundFile file, Stream source, SectorMap map, string name)
	{
		this.file = file;
		this.source = source;
		this.map = map;
		this.name = name;
	}

	/// <summary>The runs of consecutive sectors the stream's bytes are in.</summary>
	public int ExtentCount => map.ExtentCount;

	/// <inheritdoc/>
	/// <remarks>False once the stream or its compound file is disposed.</remarks>
	public override bool CanRead => !disposed && !file.IsDisposed;

	/// <inheritdoc/>
	/// <remarks>False once the stream or its compound file is disposed.</remarks>
	public override bool CanSeek => !disposed && !file.IsDisposed;

	/// <inheritdoc/>
	public override bool CanWrite => false;

	/// <inheritdoc/>
	public override long Length => map.Length;

	/// <inheritdoc/>
	public override long Position
	{
		get => position;
		set
		{
			if (value < 0)
			{
				throw new ArgumentOutOfRangeException(nameof(value), value, "The position can't be negative.");
			}

			position = value;
		}
	}

	/// <inheritdoc/>
	public override long Seek(long offset, SeekOrigin origin)
	{
		var target = origin switch
		{
			SeekOrigin.Begin => offset,
			SeekOrigin.Current => position + offset,
			SeekOrigin.End => map.Length + offset,
			_ => throw new ArgumentException("The origin is not a SeekOrigin.", nameof(origin)),
		};
		if (target < 0)
		{
			throw new IOException("A seek can't move before the stream's start.");
		}

		position = target;

		return position;
	}

#if NET || NETSTANDARD2_1
	/// <inheritdoc/>
	public override int Read(byte[] buffer, int offset, int count)
	{
		CheckArguments(buffer, offset, count);

		return Read(buffer.AsSpan(offset, count));
	}

	/// <inheritdoc/>
	public override int Read(Span<byte> buffer)
	{
		CheckOpen();
		var done = 0;
		while (done < buffer.Length && position < map.Length)
		{
			var take = Next(buffer.Length - done, out var at);
			source.Position = at;
			var piece = buffer.Slice(done, take);
			var filled = 0;
			while (filled < take)
			{
				var count = source.Read(piece.Slice(filled));
				if (count == 0)
				{
					throw CutShort();
				}

				filled += count;
			}

			position += take;
			done += take;
		}

		return done;
	}

	/// <inheritdoc/>
	public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ReadCoreAsync(buffer, cancellationToken);
#else
	/// <inheritdoc/>
	public override int Read(byte[] buffer, int offset, int count)
	{
		CheckArguments(buffer, offset, count);
		CheckOpen();
		var done = 0;
		while (done < count && position < map.Length)
		{
			var take = Next(count - done, out var at);
			source.Position = at;
			var filled = 0;
			while (filled < take)
			{
				var read = source.Read(buffer, offset + done + filled, take - filled);
				if (read == 0)
				{
					throw CutShort();
				}

				filled += read;
			}

			position += take;
			done += take;
		}

		return done;
	}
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
	public override void SetLength(long value) => throw new NotSupportedException("A compound file's stream is read-only.");

	/// <inheritdoc/>
	public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException("A compound file's stream is read-only.");

	/// <inheritdoc/>
	protected override void Dispose(bool disposing)
	{
		// The base is the compound file's, which outlives its streams.
		disposed = true;
		base.Dispose(disposing);
	}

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

	/// <summary>Reads into a memory asynchronously, across runs; see <see cref="Read(byte[], int, int)"/>.</summary>
	/// <param name="buffer">Where the bytes go; on .NET Standard 2.0 and .NET Framework, over an array.</param>
	/// <param name="cancellationToken">Cancels the read.</param>
	/// <returns>A task whose result is the bytes read: fewer than asked for only at the stream's end.</returns>
	/// <exception cref="ObjectDisposedException">The stream or its compound file is disposed.</exception>
	/// <exception cref="InvalidDataException">The file ends before the stream does.</exception>
	private async ValueTask<int> ReadCoreAsync(Memory<byte> buffer, CancellationToken cancellationToken)
	{
		CheckOpen();
		var done = 0;
		while (done < buffer.Length && position < map.Length)
		{
			var take = Next(buffer.Length - done, out var at);
			source.Position = at;
			var piece = buffer.Slice(done, take);
			var filled = 0;
			while (filled < take)
			{
				var count = await source.ReadAsync(piece.Slice(filled), cancellationToken).ConfigureAwait(false);
				if (count == 0)
				{
					throw CutShort();
				}

				filled += count;
			}

			position += take;
			done += take;
		}

		return done;
	}

	/// <summary>The next piece of a read: the bytes from the position to its run's end, the stream's end or the read's end.</summary>
	/// <param name="wanted">The bytes the read still wants, more than 0.</param>
	/// <param name="at">Where the piece starts in the base.</param>
	/// <returns>The piece's bytes, more than 0.</returns>
	private int Next(int wanted, out long at)
	{
		at = map.Locate(position, out var available);

		return (int)Math.Min(wanted, available);
	}

	/// <summary>The exception for a file that ends inside one of the stream's runs.</summary>
	/// <returns>The exception.</returns>
	private InvalidDataException CutShort() => new($"The compound file's {name} is cut short: the file ends inside it.");

	/// <summary>Throws when the stream or its compound file is disposed.</summary>
	/// <exception cref="ObjectDisposedException">It is disposed.</exception>
	private void CheckOpen()
	{
		if (disposed || file.IsDisposed)
		{
			throw new ObjectDisposedException("ExcelWorkbook", "The workbook is disposed.");
		}
	}
}
