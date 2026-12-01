using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The records of one BIFF12 part ([MS-XLSB] 2.1.4): an <c>.xlsb</c>'s workbook, styles, shared strings or a sheet, read
/// from the part's stream through a window of the reader's own (Phase 10's recommendation 32: no byte order mark is looked
/// for, as <see cref="XmlWindow"/> looks for one). <see cref="TryRead"/> hands out a record once its body is whole in the
/// window; when it needs more bytes, <see cref="Refill"/> or <see cref="RefillAsync(CancellationToken)"/> reads them.
/// </summary>
/// <remarks>
/// <para>
/// <b>Headers.</b> A record's type is 1 or 2 bytes of 7 bits each: 2 when the first byte's high bit is set, so 0 to
/// 16,383; a second byte with its high bit set would start a third, which no type has (an error). Its size is 1 to 4 bytes
/// of 7 bits each, the low first, each but the fourth going on while its high bit is set; the fourth's high bit is ignored,
/// as the format says, so a body is at most 2^28 - 1 bytes.
/// </para>
/// <para>
/// <b>What is held.</b> Only the records of the types the caller reads (<see cref="Biff12Types"/>) are handed out whole,
/// each within its type's most bytes (<see cref="MaxBody"/>) and the window's limit
/// (<c>ExcelReaderOptions.MaxPartSize</c>). Every other record, and every record in an alternate-content block
/// (<c>BrtACBegin</c> to <c>BrtACEnd</c>) or a future-record block (<c>BrtFRTBegin</c> to <c>BrtFRTEnd</c>), is skipped as its
/// bytes arrive (decision 33), never held: a record of 200 MB costs reading it, not a buffer of its size. The blocks are
/// counted, not stacked: an end with no block open, or a part that ends inside one, is an error.
/// </para>
/// <para>
/// <b>Going back.</b> <see cref="Mark"/> keeps the last record handed out, and the bytes after it, in the window, so that
/// <see cref="Rewind"/> can read it again: a scanner whose target is full at a row reads the row again at the next fill.
/// </para>
/// <para>
/// <b>Errors.</b> Bytes that aren't records, a body past its limit, and a part that ends inside a record throw
/// <see cref="InvalidDataException"/> naming the part and the record's offset (<see cref="RecordError"/>), as a held part's
/// damage does in the package; a sheet's scanner names the cell instead. The budget (<see cref="Budget"/>) is the part's
/// stream when it is one (recommendation 33: <see cref="LimitedReadStream"/>, no interface), for what a scanner counts
/// beyond the bytes it reads.
/// </para>
/// </remarks>
internal sealed class Biff12Records : IDisposable, IAsyncDisposable
{
	/// <summary>The size a window starts at: 64 KB.</summary>
	public const int DefaultSize = 64 * 1024;

	/// <summary>The smallest size a window starts at, for tests of records split between reads: a header's most bytes.</summary>
	public const int MinimumSize = 6;

	/// <summary>The most a type can be: 14 bits.</summary>
	public const int MaxType = (1 << 14) - 1;

	/// <summary>The most bytes a body can have: 28 bits.</summary>
	public const int MaxLength = (1 << 28) - 1;

	private readonly Stream stream;
	private readonly string partName;
	private readonly int maxSize;
	private byte[] buffer;
	// The bytes of the buffer in use: a rented array can be longer.
	private int capacity;
	private int end;
	// The bytes of the part before the start of the buffer.
	private long discarded;
	private bool eof;
	private bool ended;
	private bool disposed;
	// Where the next record's header starts, or a skip goes on from.
	private int position;
	// The bytes of a skipped record still to drop, and its type and offset, for the error when the part ends first.
	private long skipping;
	private int skipType;
	private long skipOffset;
	// The last record handed out: its header's place (a long, since a refill subtracts what it drops, and more than 2 GB can
	// be skipped before the next record), its type, its body's length, and its bytes with its header's.
	private long recordStart;
	private int recordType = -1;
	private int recordLength;
	private int recordSize;
	// The blocks open (alternate content and future records, counted together), and the outermost one's offset.
	private long depth;
	private long blockOffset;
	// The place of the marked record, or -1.
	private int mark = -1;

	/// <summary>Creates the reader over a part's stream.</summary>
	/// <param name="stream">The part's bytes, from its start; the reader owns it.</param>
	/// <param name="partName">The part's name, for errors, such as <c>xl/workbook.bin</c>.</param>
	/// <param name="maxSize">The most bytes the window grows to (<c>ExcelReaderOptions.MaxPartSize</c>), which bounds a record held.</param>
	/// <param name="initialSize">The size the window starts at; smaller than <see cref="DefaultSize"/> only for tests.</param>
	/// <exception cref="ArgumentNullException"><paramref name="stream"/> or <paramref name="partName"/> is <see langword="null"/>.</exception>
	/// <exception cref="ArgumentOutOfRangeException">
	/// <paramref name="maxSize"/> is 0 or less, or <paramref name="initialSize"/> is less than <see cref="MinimumSize"/>.
	/// </exception>
	public Biff12Records(Stream stream, string partName, long maxSize, int initialSize = DefaultSize)
	{
		ArgumentNullException.ThrowIfNull(stream);
		ArgumentNullException.ThrowIfNull(partName);
		if (maxSize <= 0)
		{
			throw new ArgumentOutOfRangeException(nameof(maxSize), maxSize, "The size limit must be more than 0.");
		}

		if (initialSize < MinimumSize)
		{
			throw new ArgumentOutOfRangeException(nameof(initialSize), initialSize, $"The window must start at {MinimumSize} bytes or more.");
		}

		this.stream = stream;
		this.partName = partName;
		this.maxSize = (int)Math.Min(maxSize, Array.MaxLength);
		capacity = Math.Max(Math.Min(initialSize, this.maxSize), MinimumSize);
		buffer = ArrayPool<byte>.Shared.Rent(capacity);
		Budget = stream as LimitedReadStream;
	}

	/// <summary>The part's name, for errors.</summary>
	public string PartName => partName;

	/// <summary>The part's stream when it counts toward the workbook's limits: what a scanner charges beyond the bytes it reads.</summary>
	public LimitedReadStream? Budget { get; }

	/// <summary>The bytes the window holds before it grows: at most twice what it has had to hold, whatever a record claims.</summary>
	public int Capacity => capacity;

	/// <summary>Whether every record of the part has been read: <see cref="TryRead"/> found the end of the stream at a record's end.</summary>
	public bool IsEnd => ended;

	/// <summary>The offset in the part of the last record handed out: its header's first byte.</summary>
	public long Offset => discarded + recordStart;

	/// <summary>The type of the last record handed out; -1 before the first.</summary>
	public int Type => recordType;

	/// <summary>The bytes of the last record handed out: its header's and its body's.</summary>
	public int RecordSize => recordSize;

	/// <summary>The offset in the part of the next record's header: at the part's end, once it is read, the part's length.</summary>
	public long Position => discarded + position;

	/// <summary>
	/// The most bytes a body of a type the readers read can have, from [MS-XLSB]'s layouts (Phase 10's "Internal design"):
	/// fixed for the cells, a row's header, a column's, a merged range, the dimension and a cell format; a cell's inline
	/// string at most 32,767 characters. Other types, such as a name or a formula's, are bounded only by the window's limit.
	/// </summary>
	/// <remarks>
	/// The short cell records (12 to 18, <c>BrtShortRk</c> and the like), which [MS-XLSB] revision 23.0 doesn't list, are
	/// bounded by the layout Excel 365 reads (Phase 10's step 11 probe, <c>probe-short</c>, 2026-11-30): the full record's
	/// body without the cell's 4-byte column, so a 3-byte style and the flags byte in place of the 8-byte cell header; and a
	/// short error (14) of exactly 8 bytes, the only size Excel opens. <c>BrtShortRString</c> (61), which Excel removes as
	/// damage, has no bound of its own, as <c>BrtCellRString</c> hasn't.
	/// </remarks>
	/// <param name="type">The record's type.</param>
	/// <returns>The most bytes, or <see cref="MaxLength"/> for a type without a bound of its own.</returns>
	public static int MaxBody(int type) => type switch
	{
		// BrtRowHdr: rw, ixfe, miyRw, three bytes of flags, ccolspan, and at most 16 BrtColSpans of 8 bytes.
		Biff12Type.RowHeader => 17 + 16 * 8,
		Biff12Type.CellBlank => 8,
		Biff12Type.CellRk or Biff12Type.CellIsst => 12,
		Biff12Type.CellError or Biff12Type.CellBool => 9,
		Biff12Type.CellReal => 16,
		Biff12Type.CellString => 12 + 2 * 32767,
		Biff12Type.ShortBlank => 4,
		Biff12Type.ShortRk or Biff12Type.ShortIsst or Biff12Type.ShortError => 8,
		Biff12Type.ShortBool => 5,
		Biff12Type.ShortReal => 12,
		Biff12Type.ShortString => 8 + 2 * 32767,
		Biff12Type.ColumnInfo => 18,
		Biff12Type.SheetDimension or Biff12Type.MergeCell or Biff12Type.CellFormat => 16,
		_ => MaxLength,
	};

	/// <summary>
	/// Reads the next record of a type the caller reads, skipping the others and every record in a block, if its body is
	/// whole in the window. When it isn't, refill (<see cref="Refill"/>) and call again, unless <see cref="IsEnd"/>.
	/// </summary>
	/// <param name="wanted">The types handed out whole.</param>
	/// <param name="type">The record's type.</param>
	/// <param name="body">The record's body, valid until the next call or refill.</param>
	/// <returns>Whether a record was read; otherwise the window needs a refill, or the part has ended (<see cref="IsEnd"/>).</returns>
	/// <exception cref="InvalidDataException">
	/// The bytes aren't records, a body is past its type's most bytes or the window's limit, a block ends that isn't open or
	/// is still open at the part's end, or the part ends inside a record.
	/// </exception>
	/// <exception cref="ObjectDisposedException">The reader is disposed.</exception>
	public bool TryRead(Biff12Types wanted, out int type, out ReadOnlySpan<byte> body)
	{
		ObjectDisposedException.ThrowIf(disposed, this);
		type = -1;
		body = default;
		while (true)
		{
			if (skipping > 0)
			{
				var drop = (int)Math.Min(skipping, end - position);
				position += drop;
				skipping -= drop;
				if (skipping > 0)
				{
					if (eof)
					{
						throw RecordError.Create(partName, skipOffset, $"the part ends inside a record of type {skipType}: it has {skipping} bytes fewer than its size says", skipType);
					}

					return false;
				}
			}

			var start = position;
			if (!TryHeader(start, out var next, out var length, out var bodyStart))
			{
				if (!eof)
				{
					return false;
				}

				if (start < end)
				{
					throw Error(start, "the part ends inside a record's header");
				}

				if (depth > 0)
				{
					throw RecordError.Create(partName, blockOffset, "the part ends inside the block of records that begins there");
				}

				ended = true;

				return false;
			}

			if (next is Biff12Type.AlternateBegin or Biff12Type.FutureBegin)
			{
				if (depth++ == 0)
				{
					blockOffset = discarded + start;
				}

				Skip(start, next, bodyStart, length);

				continue;
			}

			if (next is Biff12Type.AlternateEnd or Biff12Type.FutureEnd)
			{
				if (depth == 0)
				{
					throw Error(start, $"its record of type {next} ends a block of records, and none is open", next);
				}

				depth--;
				Skip(start, next, bodyStart, length);

				continue;
			}

			if (depth > 0 || !wanted.Contains(next))
			{
				Skip(start, next, bodyStart, length);

				continue;
			}

			var most = MaxBody(next);
			if (length > most)
			{
				throw Error(start, $"its record of type {next} has {length} bytes, more than the {most} that type can have", next);
			}

			if (end - bodyStart < length)
			{
				// The body isn't whole: the refills keep the record from its header, the window doubling as its bytes come,
				// never to the size it claims before they are there. A part known to end first is damage, whatever the size.
				if (eof)
				{
					throw Error(start, $"the part ends inside a record of type {next}: it has {end - bodyStart} of its {length} bytes", next);
				}

				if ((long)bodyStart - start + length > maxSize)
				{
					// A limit, not damage: no record's offset and detail for a scanner to name a cell by.
					throw RecordError.Limit(partName, discarded + start, $"its record of type {next} has {length} bytes, more than ExcelReaderOptions.MaxPartSize ({maxSize} bytes)");
				}

				return false;
			}

			recordStart = start;
			recordType = next;
			recordLength = length;
			recordSize = bodyStart - start + length;
			position = bodyStart + length;
			type = next;
			body = buffer.AsSpan(bodyStart, length);

			return true;
		}
	}

	/// <summary>
	/// Keeps the last record handed out, and every byte after it, in the window until <see cref="Unmark"/> or the next mark,
	/// so that <see cref="Rewind"/> can read it again.
	/// </summary>
	/// <exception cref="InvalidOperationException">No record has been read, or a refill has dropped the last one since.</exception>
	public void Mark()
	{
		if (recordType < 0 || recordStart < 0)
		{
			throw new InvalidOperationException("A record is marked when it is read, before the next refill.");
		}

		mark = (int)recordStart;
	}

	/// <summary>Lets the window drop the marked record again.</summary>
	public void Unmark() => mark = -1;

	/// <summary>
	/// Goes back to the marked record: the next <see cref="TryRead"/> reads it again, and what followed it, as the first time.
	/// It is still marked.
	/// </summary>
	/// <exception cref="InvalidOperationException">No record is marked.</exception>
	public void Rewind()
	{
		if (mark < 0)
		{
			throw new InvalidOperationException("Only a marked record is read again.");
		}

		// A record handed out is outside every block.
		position = mark;
		skipping = 0;
		depth = 0;
		ended = false;
	}

	/// <summary>Reads more of the part, with one read of the stream, after dropping what the window no longer needs.</summary>
	/// <exception cref="InvalidOperationException">The stream has ended.</exception>
	/// <exception cref="InvalidDataException">The marked records and the one being read would pass the window's limit.</exception>
	/// <exception cref="ObjectDisposedException">The reader is disposed.</exception>
	public void Refill()
	{
		var count = Compact();
		Received(stream.Read(buffer, end, count));
	}

	/// <summary>Asynchronously reads more of the part. See <see cref="Refill"/>.</summary>
	/// <param name="cancellationToken">Cancels the read.</param>
	/// <returns>A task that completes when the bytes are read.</returns>
	/// <exception cref="InvalidOperationException">The stream has ended.</exception>
	/// <exception cref="InvalidDataException">The marked records and the one being read would pass the window's limit.</exception>
	/// <exception cref="ObjectDisposedException">The reader is disposed.</exception>
	public async ValueTask RefillAsync(CancellationToken cancellationToken)
	{
		var count = Compact();
		Received(await stream.ReadAsync(buffer.AsMemory(end, count), cancellationToken).ConfigureAwait(false));
	}

	/// <summary>Reads more of the part, synchronously or not. See <see cref="Refill"/>.</summary>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task that completes when the bytes are read: completed already when <paramref name="async"/> is false.</returns>
	/// <exception cref="InvalidOperationException">The stream has ended.</exception>
	/// <exception cref="InvalidDataException">The marked records and the one being read would pass the window's limit.</exception>
	/// <exception cref="ObjectDisposedException">The reader is disposed.</exception>
	public ValueTask RefillAsync(bool async, CancellationToken cancellationToken)
	{
		if (async)
		{
			return RefillAsync(cancellationToken);
		}

		Refill();

		return default;
	}

	/// <summary>
	/// Reads a part held in memory (its stream within <c>ExcelReaderOptions.MaxPartSize</c>) record by record: each time the
	/// window has new bytes, <paramref name="read"/> reads what it holds (<see cref="TryRead"/>), until it says it is done or
	/// the part ends. The parsing is synchronous over the window; only the refills read the part's stream, synchronously or
	/// not as <paramref name="async"/> says.
	/// </summary>
	/// <param name="archive">The package.</param>
	/// <param name="partName">The part, which must exist.</param>
	/// <param name="limits">The limits of the call.</param>
	/// <param name="read">Reads the records the window holds; returns whether it needs no more of the part.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <param name="initialSize">The size the window starts at; smaller than <see cref="DefaultSize"/> only for tests, so that small parts refill.</param>
	/// <returns>A task that completes when the part is read: <see langword="true"/> when <paramref name="read"/> said it was done, <see langword="false"/> at the part's end.</returns>
	/// <exception cref="InvalidDataException">The part can't be read, passes a limit, or <paramref name="read"/> finds it damaged.</exception>
	public static async ValueTask<bool> ReadPartAsync(
		PackageArchive archive, string partName, PartLimits limits, Func<Biff12Records, bool> read, bool async, CancellationToken cancellationToken, int initialSize = DefaultSize)
	{
		var stream = await archive.OpenPartAsync(partName, true, limits, async, cancellationToken).ConfigureAwait(false);
		var records = new Biff12Records(stream, partName, limits.MaxPartSize, initialSize);
		try
		{
			while (!read(records))
			{
				if (records.IsEnd)
				{
					return false;
				}

				await records.RefillAsync(async, cancellationToken).ConfigureAwait(false);
			}

			return true;
		}
		finally
		{
			if (async)
			{
				await records.DisposeAsync().ConfigureAwait(false);
			}
			else
			{
				records.Dispose();
			}
		}
	}

	/// <summary>Creates the exception for the last record handed out, which isn't as its type's layout says.</summary>
	/// <param name="detail">What is wrong, as a clause, such as "a BrtBundleSh's name needs 62 bytes, and the record has 10 left".</param>
	/// <returns>The exception, to throw.</returns>
	public InvalidDataException Error(string detail) => RecordError.Create(partName, Offset, detail, recordType);

	/// <summary>Returns the window's buffer and disposes the stream.</summary>
	public void Dispose()
	{
		if (Release())
		{
			stream.Dispose();
		}
	}

	/// <summary>Returns the window's buffer and asynchronously disposes the stream.</summary>
	/// <returns>A task that completes when the stream is disposed.</returns>
	public ValueTask DisposeAsync() => Release() ? stream.DisposeAsync() : default;

	/// <summary>
	/// Reads a record's header at a place in the window: its type and its body's length, if the header is whole there.
	/// </summary>
	/// <param name="start">The header's place.</param>
	/// <param name="type">The type.</param>
	/// <param name="length">The body's length.</param>
	/// <param name="bodyStart">The body's place.</param>
	/// <returns>Whether the header is whole in the window.</returns>
	/// <exception cref="InvalidDataException">The type runs into a third byte.</exception>
	private bool TryHeader(int start, out int type, out int length, out int bodyStart)
	{
		type = 0;
		length = 0;
		bodyStart = 0;
		var i = start;
		if (i >= end)
		{
			return false;
		}

		var low = (int)buffer[i++];
		type = low;
		if ((low & 0x80) != 0)
		{
			if (i >= end)
			{
				return false;
			}

			var high = (int)buffer[i++];
			if ((high & 0x80) != 0)
			{
				throw Error(start, $"its type's bytes, 0x{low:X2} 0x{high:X2}, go on into a third, which no record type has");
			}

			type = (low & 0x7F) | (high << 7);
		}

		// The fourth byte ends the size whatever its high bit says.
		for (var k = 0; k < 4; k++)
		{
			if (i >= end)
			{
				return false;
			}

			var b = (int)buffer[i++];
			length |= (b & 0x7F) << (7 * k);
			if ((b & 0x80) == 0)
			{
				break;
			}
		}

		bodyStart = i;

		return true;
	}

	/// <summary>Skips a record: the bytes of its body in the window now, and the rest as refills bring them.</summary>
	/// <param name="start">The record's header's place.</param>
	/// <param name="type">The record's type, for the error when the part ends first.</param>
	/// <param name="bodyStart">The body's place.</param>
	/// <param name="length">The body's length.</param>
	private void Skip(int start, int type, int bodyStart, int length)
	{
		var here = Math.Min(length, end - bodyStart);
		position = bodyStart + here;
		skipping = length - here;
		skipType = type;
		skipOffset = discarded + start;
	}

	/// <summary>
	/// Drops what the window no longer needs (everything before the marked record, or else before the next record) and makes
	/// room for more: a window the kept bytes fill doubles, up to its limit, so that it grows only as bytes arrive, to at most
	/// twice what it holds, whatever size a record claims.
	/// </summary>
	/// <returns>The bytes the next read may take.</returns>
	/// <exception cref="InvalidOperationException">The stream has ended.</exception>
	/// <exception cref="InvalidDataException">What the window must hold would pass its limit.</exception>
	/// <exception cref="ObjectDisposedException">The reader is disposed.</exception>
	private int Compact()
	{
		ObjectDisposedException.ThrowIf(disposed, this);
		if (eof)
		{
			throw new InvalidOperationException("The part has no more bytes to read.");
		}

		var keep = mark >= 0 ? Math.Min(mark, position) : position;
		if (keep > 0)
		{
			System.Buffer.BlockCopy(buffer, keep, buffer, 0, end - keep);
			end -= keep;
			position -= keep;
			recordStart -= keep;
			if (mark >= 0)
			{
				mark -= keep;
			}

			discarded += keep;
		}

		if (end == capacity)
		{
			// A record read whole fits the limit (TryRead checks it), unless a mark keeps more before it.
			if (capacity >= maxSize)
			{
				throw RecordError.Limit(partName, discarded, $"the records from there take more than ExcelReaderOptions.MaxPartSize ({maxSize} bytes)");
			}

			Grow((int)Math.Min(2L * capacity, maxSize));
		}

		return capacity - end;
	}

	/// <summary>Grows the window to a size, keeping its bytes.</summary>
	/// <param name="size">The new size.</param>
	private void Grow(int size)
	{
		if (size > buffer.Length)
		{
			var bigger = ArrayPool<byte>.Shared.Rent(size);
			System.Buffer.BlockCopy(buffer, 0, bigger, 0, end);
			ArrayPool<byte>.Shared.Return(buffer);
			buffer = bigger;
		}

		capacity = size;
	}

	/// <summary>Takes the bytes of a read; at the end of the stream, notes it.</summary>
	/// <param name="count">The number of bytes read: 0 at the end of the stream.</param>
	private void Received(int count)
	{
		if (count == 0)
		{
			eof = true;
		}
		else
		{
			end += count;
		}
	}

	/// <summary>Creates the exception for bytes at a place in the window that can't be read.</summary>
	/// <param name="place">The place in the window of what can't be read.</param>
	/// <param name="detail">What is wrong, as a clause.</param>
	/// <param name="type">The record's type, or -1 when its header can't be read.</param>
	/// <returns>The exception, to throw.</returns>
	private InvalidDataException Error(int place, string detail, int type = -1) => RecordError.Create(partName, discarded + place, detail, type);

	/// <summary>Marks the reader disposed and returns its buffer to the pool.</summary>
	/// <returns>Whether the reader was not disposed already.</returns>
	private bool Release()
	{
		if (disposed)
		{
			return false;
		}

		disposed = true;
		var rented = buffer;
		buffer = [];
		end = capacity = 0;
		ArrayPool<byte>.Shared.Return(rented);

		return true;
	}
}

/// <summary>A set of BIFF12 record types: those a <see cref="Biff12Records"/> hands out whole, every other one skipped.</summary>
internal sealed class Biff12Types
{
	// A bit for each of the 16,384 types.
	private readonly ulong[] bits = new ulong[(Biff12Records.MaxType + 1) / 64];

	/// <summary>Creates the set.</summary>
	/// <param name="types">The types: each 0 to <see cref="Biff12Records.MaxType"/>.</param>
	/// <exception cref="ArgumentOutOfRangeException">A type is not one a record can have.</exception>
	public Biff12Types(params int[] types)
	{
		foreach (var type in types)
		{
			if ((uint)type > Biff12Records.MaxType)
			{
				throw new ArgumentOutOfRangeException(nameof(types), type, "The type is not one a record can have.");
			}

			bits[type >> 6] |= 1UL << (type & 63);
		}
	}

	/// <summary>Whether a type is in the set.</summary>
	/// <param name="type">The type: 0 to <see cref="Biff12Records.MaxType"/>.</param>
	/// <returns>Whether it is.</returns>
	public bool Contains(int type) => (bits[type >> 6] & (1UL << (type & 63))) != 0;
}

/// <summary>
/// The exceptions for the records of a binary part that can't be read: an <see cref="InvalidDataException"/> whose message
/// names the part and the record's byte offset, and whose <see cref="Exception.Data"/> keeps the offset and what is wrong,
/// so that a sheet's error can name its cell instead, as <see cref="XmlError"/> does for XML.
/// </summary>
internal static class RecordError
{
	/// <summary>The key of the offset in <see cref="Exception.Data"/>.</summary>
	private const string OffsetKey = "CsvHelper.Excel.RecordOffset";

	/// <summary>The key of what is wrong in <see cref="Exception.Data"/>.</summary>
	private const string DetailKey = "CsvHelper.Excel.RecordDetail";

	/// <summary>The key of the record's type in <see cref="Exception.Data"/>.</summary>
	private const string TypeKey = "CsvHelper.Excel.RecordType";

	/// <summary>Creates the exception.</summary>
	/// <param name="partName">The name of the part, such as <c>xl/workbook.bin</c>.</param>
	/// <param name="offset">The offset in the part of the record that can't be read.</param>
	/// <param name="detail">What is wrong, as a clause.</param>
	/// <param name="type">
	/// The type of the record that can't be read, so that a sheet's scanner names the row only for a cell's record
	/// (<see cref="TypeOf"/>); -1 when its header can't be read.
	/// </param>
	/// <returns>The exception, to throw.</returns>
	public static InvalidDataException Create(string partName, long offset, string detail, int type = -1)
	{
		var exception = new InvalidDataException($"The records of {partName} can't be read at byte {offset}: {detail}.");
		exception.Data[OffsetKey] = offset;
		exception.Data[DetailKey] = detail;
		exception.Data[TypeKey] = type;

		return exception;
	}

	/// <summary>Gets the type of the record that can't be read from an exception that <see cref="Create"/> made.</summary>
	/// <param name="exception">The exception.</param>
	/// <returns>The type, or -1 when the record's header can't be read or the exception isn't one of the records'.</returns>
	public static int TypeOf(Exception exception) => exception.Data[TypeKey] is int type ? type : -1;

	/// <summary>
	/// Creates the exception for records that pass a limit (<c>ExcelReaderOptions.MaxPartSize</c>): its message is
	/// <see cref="Create"/>'s, but it keeps no offset or detail, so that <see cref="TryGet"/> tells it from damage and a
	/// sheet's scanner leaves it an <see cref="InvalidDataException"/>, as a limit is everywhere.
	/// </summary>
	/// <param name="partName">The name of the part.</param>
	/// <param name="offset">The offset in the part of the record or records that pass the limit.</param>
	/// <param name="detail">What passes it, as a clause.</param>
	/// <returns>The exception, to throw.</returns>
	public static InvalidDataException Limit(string partName, long offset, string detail) =>
		new($"The records of {partName} can't be read at byte {offset}: {detail}.");

	/// <summary>Gets the offset and what is wrong from an exception that <see cref="Create"/> made.</summary>
	/// <param name="exception">The exception.</param>
	/// <param name="offset">The offset in the part of the record that can't be read.</param>
	/// <param name="detail">What is wrong, as a clause.</param>
	/// <returns>Whether the exception is one of the records'; <see langword="false"/> for any other, such as a limit's.</returns>
	public static bool TryGet(Exception exception, out long offset, out string detail)
	{
		if (exception.Data[OffsetKey] is long value && exception.Data[DetailKey] is string text)
		{
			offset = value;
			detail = text;

			return true;
		}

		offset = 0;
		detail = "";

		return false;
	}
}
