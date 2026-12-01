using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The records of an <c>.xls</c> workbook's <c>Workbook</c> stream (BIFF8, [MS-XLS] 2.1.4), read from the stream through a
/// window of the reader's own (Phase 10's recommendation 32: BIFF8 reads over the seekable stream). <see cref="TryRead"/>
/// hands out every record once it is whole in the window; when it needs more bytes, <see cref="Refill"/> or
/// <see cref="RefillAsync(CancellationToken)"/> reads them; <see cref="Seek"/> goes to a record anywhere in the stream, such
/// as a sheet's <c>BOF</c> (<c>BoundSheet8.lbPlyPos</c>), or back to one read before.
/// </summary>
/// <remarks>
/// <para>
/// <b>Records.</b> A record is a 2-byte type, a 2-byte size and its body, so a body is at most 65,535 bytes: bodies past the
/// 8,224 that [MS-XLS] allows are read as any other. Every record is handed out whole, whatever its type, and the window
/// grows as bytes arrive, to at most the window's limit (<c>ExcelReaderOptions.MaxPartSize</c>), which a record past it passes.
/// A record and the <c>Continue</c> records after it are handed out together by <see cref="TryReadContinued"/>, for the
/// records whose fields run on into them (<c>Lbl</c>, <c>ExternSheet</c>, <c>SupBook</c>, <c>ExternName</c>, <c>Format</c>,
/// <c>String</c>); <see cref="ContinuedReader"/> reads them as one. The shared strings (<c>SST</c>), which can be many
/// megabytes of <c>Continue</c>s, are read record by record instead (<see cref="XlsStrings"/>), so they are never held whole.
/// </para>
/// <para>
/// <b>Decryption</b> (Phase 10's recommendation 3). Given an <see cref="IBiff8Decryptor"/>, the reader calls it for every
/// record after the <c>FilePass</c>, in stream order, once, when the record is first whole in the window, before it is handed
/// out or read past: each record's whole body with its absolute offset in the stream (a <c>BoundSheet8</c>'s too, whose
/// clear first 4 bytes count from its body's start), and a <c>Continue</c>'s as a record of its own; never a header. The
/// <c>FilePass</c> it hands out right after the stream's first <c>BOF</c>, or after a <c>WriteProtect</c> there ([MS-XLS]'s
/// globals begin <c>BOF [WriteProtect] [FilePass]</c>, and Excel writes a <c>WriteProtect</c> for a password to modify),
/// sets where decryption starts, or the caller gives that offset, as a sheet's reader does, starting at the sheet's
/// <c>BOF</c>; a <c>FilePass</c> anywhere else is damage. After a <see cref="Seek"/> back inside the window, the records
/// there are decrypted already; a seek forward past the records decrypted so far drops the window, as one outside it does,
/// so that no record is skipped undecrypted; after either, the stream's bytes are read again and decrypted again, at their
/// offsets. Which records and fields stay clear is the
/// decryptor's to know; its readers count nested substreams by their records' types alone, never by a <c>BOF</c>'s body,
/// which an encryptor may have garbled (LibreOffice's encrypted chart), and require no reserved field to be zero, which a
/// writer may leave set, or leave clear in a body it encrypts otherwise.
/// </para>
/// <para>
/// <b>Errors.</b> A stream that ends inside a record, and a record past the window's limit, throw
/// <see cref="InvalidDataException"/> naming the stream and the record's offset (<see cref="RecordError"/>), the limit's
/// without the offset and detail a sheet's scanner names a cell by (<see cref="RecordError.Limit"/>).
/// </para>
/// </remarks>
internal sealed class Biff8Records : IDisposable, IAsyncDisposable
{
	/// <summary>What the records are read from, for errors: the <c>Workbook</c> stream.</summary>
	public const string StreamName = "the Workbook stream";

	/// <summary>The size a window starts at: 64 KB.</summary>
	public const int DefaultSize = 64 * 1024;

	/// <summary>The smallest size a window starts at, for tests of records split between reads: a header's bytes.</summary>
	public const int MinimumSize = HeaderSize;

	/// <summary>The bytes of a record's header: its type and its size, 2 each.</summary>
	public const int HeaderSize = 4;

	/// <summary>The most bytes a body can have: its size's 16 bits.</summary>
	public const int MaxBody = ushort.MaxValue;

	private readonly Stream stream;
	private readonly string name;
	private readonly int maxSize;
	private readonly IBiff8Decryptor? decryptor;
	// The offset of the first record the decryptor decrypts: after the FilePass; long.MaxValue until it is known.
	private long decryptFrom;
	// The offset right after the stream's first record, when it is a BOF read from offset 0: where a FilePass can be; -1 else.
	private long firstBofEnd = -1;
	// The offset right after a WriteProtect right after that BOF: where a FilePass can be too; -1 else.
	private long writeProtectEnd = -1;
	private byte[] buffer;
	// The bytes of the buffer in use: a rented array can be longer.
	private int capacity;
	private int end;
	// The offset in the stream of the buffer's first byte.
	private long start;
	// The place of the next record's header.
	private int position;
	// The place up to which the records are decrypted (or past, before decryption starts): always a record's end.
	private int decrypted;
	private bool eof;
	private bool ended;
	private bool disposed;
	// The last record handed out: its header's place (-1 once a refill drops it) and offset, its type, its bytes with its
	// header's, and with its Continue records'.
	private int recordPlace = -1;
	private long recordOffset;
	private int recordType = -1;
	private int recordSize;
	private int chainSize;

	/// <summary>Creates the reader over a stream, from its current position, taken as offset 0 unless the caller seeks.</summary>
	/// <param name="stream">The <c>Workbook</c> stream, from its start; the reader owns it. It must seek for <see cref="Seek"/> to go outside the window.</param>
	/// <param name="maxSize">The most bytes the window grows to (<c>ExcelReaderOptions.MaxPartSize</c>), which bounds what it holds at once.</param>
	/// <param name="initialSize">The size the window starts at; smaller than <see cref="DefaultSize"/> only for tests.</param>
	/// <param name="decryptor">The decryptor of an encrypted stream's records, or <see langword="null"/> for none.</param>
	/// <param name="decryptFrom">
	/// The offset of the first record to decrypt, after the <c>FilePass</c>; -1 to start after the first <c>FilePass</c> the
	/// reader hands out.
	/// </param>
	/// <param name="name">What the records are read from, for errors: <see cref="StreamName"/> by default.</param>
	/// <exception cref="ArgumentNullException"><paramref name="stream"/> or <paramref name="name"/> is <see langword="null"/>.</exception>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="maxSize"/> is 0 or less, or <paramref name="initialSize"/> is less than <see cref="MinimumSize"/>.</exception>
	public Biff8Records(Stream stream, long maxSize, int initialSize = DefaultSize, IBiff8Decryptor? decryptor = null, long decryptFrom = -1, string name = StreamName)
	{
		ArgumentNullException.ThrowIfNull(stream);
		ArgumentNullException.ThrowIfNull(name);
		if (maxSize <= 0)
		{
			throw new ArgumentOutOfRangeException(nameof(maxSize), maxSize, "The size limit must be more than 0.");
		}

		if (initialSize < MinimumSize)
		{
			throw new ArgumentOutOfRangeException(nameof(initialSize), initialSize, $"The window must start at {MinimumSize} bytes or more.");
		}

		this.stream = stream;
		this.name = name;
		this.maxSize = (int)Math.Min(maxSize, Array.MaxLength);
		this.decryptor = decryptor;
		this.decryptFrom = decryptFrom < 0 ? long.MaxValue : decryptFrom;
		capacity = Math.Max(Math.Min(initialSize, this.maxSize), MinimumSize);
		buffer = ArrayPool<byte>.Shared.Rent(capacity);
	}

	/// <summary>What the records are read from, for errors.</summary>
	public string Name => name;

	/// <summary>The bytes the window holds before it grows: at most twice what it has had to hold.</summary>
	public int Capacity => capacity;

	/// <summary>Whether the stream has ended at a record's end: <see cref="TryRead"/> found no more bytes there.</summary>
	public bool IsEnd => ended;

	/// <summary>The offset in the stream of the last record handed out: its header's first byte.</summary>
	public long Offset => recordOffset;

	/// <summary>The type of the last record handed out; -1 before the first.</summary>
	public int Type => recordType;

	/// <summary>The bytes of the last record handed out: its header's and its body's.</summary>
	public int RecordSize => recordSize;

	/// <summary>The bytes of the last record handed out with its <c>Continue</c> records (<see cref="TryReadContinued"/>): its <see cref="RecordSize"/> without them.</summary>
	public int ChainSize => chainSize;

	/// <summary>The offset in the stream of the next record's header.</summary>
	public long Position => start + position;

	/// <summary>The stream's length in bytes: the reader's stream is seekable.</summary>
	public long Length => stream.Length;

	/// <summary>Whether the reader has a decryptor, for an encrypted stream's records.</summary>
	public bool HasDecryptor => decryptor is not null;

	/// <summary>The offset of the first record decrypted, after the <c>FilePass</c>; -1 when none is.</summary>
	public long DecryptFrom => decryptor is null || decryptFrom == long.MaxValue ? -1 : decryptFrom;

	/// <summary>
	/// Reads the next record, if it is whole in the window. When it isn't, refill (<see cref="Refill"/>) and call again,
	/// unless <see cref="IsEnd"/>.
	/// </summary>
	/// <param name="type">The record's type.</param>
	/// <param name="body">The record's body, decrypted, valid until the next call, seek or refill.</param>
	/// <returns>Whether a record was read; otherwise the window needs a refill, or the stream has ended (<see cref="IsEnd"/>).</returns>
	/// <exception cref="InvalidDataException">
	/// The stream ends inside a record, a record is past the window's limit, or a <c>FilePass</c> isn't right after the
	/// stream's first <c>BOF</c>.
	/// </exception>
	/// <exception cref="ObjectDisposedException">The reader is disposed.</exception>
	public bool TryRead(out int type, out ReadOnlySpan<byte> body)
	{
		ObjectDisposedException.ThrowIf(disposed, this);
		type = -1;
		body = default;
		if (!TryWhole(position, out var next, out var length))
		{
			return false;
		}

		Decrypt(position, next, length);
		recordPlace = position;
		recordOffset = start + position;
		recordType = next;
		recordSize = HeaderSize + length;
		chainSize = recordSize;
		position += recordSize;
		type = next;
		body = buffer.AsSpan(recordPlace + HeaderSize, length);
		if (next == Biff8Type.BeginOfFile && recordOffset == 0)
		{
			firstBofEnd = start + position;
		}
		else if (next == Biff8Type.WriteProtect && recordOffset == firstBofEnd)
		{
			writeProtectEnd = start + position;
		}
		else if (next == Biff8Type.FilePass)
		{
			// Only right after the globals' BOF, or after a WriteProtect there; the records after it are encrypted.
			if (recordOffset != firstBofEnd && recordOffset != writeProtectEnd)
			{
				throw Error("its FilePass is not right after the globals' BOF (or a WriteProtect after it), where an encrypted workbook's is");
			}

			if (decryptor is not null && decryptFrom == long.MaxValue)
			{
				decryptFrom = start + position;
			}
		}

		return true;
	}

	/// <summary>
	/// Takes the <c>Continue</c> records after the last record handed out with it, when they are whole in the window: the
	/// record and its <c>Continue</c>s, from its header, for a <see cref="ContinuedReader"/>. When they aren't, the reader goes
	/// back to the record, which the next <see cref="TryRead"/> hands out again after a refill.
	/// </summary>
	/// <param name="chain">The record's header and body and its <c>Continue</c> records', in the window: valid until the next call, seek or refill.</param>
	/// <returns>Whether they are whole; otherwise the window needs a refill.</returns>
	/// <exception cref="InvalidDataException">The stream ends inside a <c>Continue</c> record, or the records pass the window's limit.</exception>
	/// <exception cref="InvalidOperationException">No record has been handed out since the last refill.</exception>
	public bool TryReadContinued(out ReadOnlySpan<byte> chain)
	{
		ObjectDisposedException.ThrowIf(disposed, this);
		if (recordPlace < 0 || position != recordPlace + recordSize)
		{
			throw new InvalidOperationException("A record's Continue records are read right after it, before a refill.");
		}

		chain = default;
		var at = position;
		while (true)
		{
			if (end - at < HeaderSize)
			{
				if (!eof)
				{
					return Back(at);
				}

				if (at < end)
				{
					throw RecordError.Create(name, start + at, "the stream ends inside a record's header");
				}

				break;
			}

			var type = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(at));
			if (type != Biff8Type.Continue)
			{
				break;
			}

			var length = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(at + 2));
			if (end - at - HeaderSize < length)
			{
				if (eof)
				{
					throw RecordError.Create(name, start + at, $"the stream ends inside a record of type 0x{type:X4} (Continue): it has {end - at - HeaderSize} of its {length} bytes", type);
				}

				return Back(at + HeaderSize + length);
			}

			Decrypt(at, type, length);
			at += HeaderSize + length;
		}

		chain = buffer.AsSpan(recordPlace, at - recordPlace);
		chainSize = at - recordPlace;
		position = at;

		return true;
	}

	/// <summary>
	/// Goes to a record's offset in the stream: the next <see cref="TryRead"/> reads from there. Inside the window, up to the
	/// end of the records decrypted so far, it moves there; outside it, or past those records when the reader has a
	/// decryptor (which would skip records undecrypted), the window is dropped and the stream sought.
	/// </summary>
	/// <param name="offset">The record's offset.</param>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="offset"/> is less than 0.</exception>
	/// <exception cref="NotSupportedException">The offset is outside the window and the stream can't seek.</exception>
	/// <exception cref="ObjectDisposedException">The reader is disposed.</exception>
	public void Seek(long offset)
	{
		ObjectDisposedException.ThrowIf(disposed, this);
		if (offset < 0)
		{
			throw new ArgumentOutOfRangeException(nameof(offset), offset, "An offset can't be negative.");
		}

		ended = false;
		if (offset >= start && offset <= start + end && (decryptor is null || offset - start <= decrypted))
		{
			position = (int)(offset - start);

			return;
		}

		stream.Position = offset;
		start = offset;
		end = 0;
		position = 0;
		decrypted = 0;
		recordPlace = -1;
		eof = false;
	}

	/// <summary>Reads more of the stream, with one read, after dropping what the window no longer needs.</summary>
	/// <exception cref="InvalidOperationException">The stream has ended.</exception>
	/// <exception cref="InvalidDataException">The record being read would pass the window's limit.</exception>
	/// <exception cref="ObjectDisposedException">The reader is disposed.</exception>
	public void Refill()
	{
		var count = Compact();
		Received(stream.Read(buffer, end, count));
	}

	/// <summary>Asynchronously reads more of the stream. See <see cref="Refill"/>.</summary>
	/// <param name="cancellationToken">Cancels the read.</param>
	/// <returns>A task that completes when the bytes are read.</returns>
	/// <exception cref="InvalidOperationException">The stream has ended.</exception>
	/// <exception cref="InvalidDataException">The record being read would pass the window's limit.</exception>
	/// <exception cref="ObjectDisposedException">The reader is disposed.</exception>
	public async ValueTask RefillAsync(CancellationToken cancellationToken)
	{
		var count = Compact();
		Received(await stream.ReadAsync(buffer.AsMemory(end, count), cancellationToken).ConfigureAwait(false));
	}

	/// <summary>Reads more of the stream, synchronously or not. See <see cref="Refill"/>.</summary>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task that completes when the bytes are read: completed already when <paramref name="async"/> is false.</returns>
	/// <exception cref="InvalidOperationException">The stream has ended.</exception>
	/// <exception cref="InvalidDataException">The record being read would pass the window's limit.</exception>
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
	/// Reads records until <paramref name="read"/> says it is done or the stream ends: each time the window has new bytes,
	/// <paramref name="read"/> reads what it holds (<see cref="TryRead"/>). The parsing is synchronous over the window; only the
	/// refills read the stream, synchronously or not as <paramref name="async"/> says.
	/// </summary>
	/// <param name="read">Reads the records the window holds; returns whether it needs no more of the stream.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is <see langword="true"/> when <paramref name="read"/> said it was done, <see langword="false"/> at the stream's end.</returns>
	/// <exception cref="InvalidDataException">The stream passes a limit, or <paramref name="read"/> finds it damaged.</exception>
	public async ValueTask<bool> ReadAsync(Func<Biff8Records, bool> read, bool async, CancellationToken cancellationToken)
	{
		while (!read(this))
		{
			if (IsEnd)
			{
				return false;
			}

			await RefillAsync(async, cancellationToken).ConfigureAwait(false);
		}

		return true;
	}

	/// <summary>Creates the exception for the last record handed out, which isn't as its type's layout says.</summary>
	/// <param name="detail">What is wrong, as a clause, such as "a BoundSheet8's name needs 12 bytes, and the record has 4 left".</param>
	/// <returns>The exception, to throw.</returns>
	public InvalidDataException Error(string detail) => RecordError.Create(name, recordOffset, detail, recordType);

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

	/// <summary>Whether a whole record is in the window at a place: its header and its body.</summary>
	/// <param name="at">The record's place.</param>
	/// <param name="type">Its type.</param>
	/// <param name="length">Its body's length.</param>
	/// <returns>Whether it is whole; otherwise the window needs a refill, or the stream has ended at the place (<see cref="IsEnd"/>).</returns>
	/// <exception cref="InvalidDataException">The stream ends inside the record, or the record is past the window's limit.</exception>
	private bool TryWhole(int at, out int type, out int length)
	{
		type = -1;
		length = 0;
		if (end - at < HeaderSize)
		{
			if (!eof)
			{
				return false;
			}

			if (at < end)
			{
				throw RecordError.Create(name, start + at, "the stream ends inside a record's header");
			}

			ended = true;

			return false;
		}

		type = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(at));
		length = BinaryPrimitives.ReadUInt16LittleEndian(buffer.AsSpan(at + 2));
		if (end - at - HeaderSize >= length)
		{
			return true;
		}

		if (eof)
		{
			throw RecordError.Create(name, start + at, $"the stream ends inside a record of type 0x{type:X4}: it has {end - at - HeaderSize} of its {length} bytes", type);
		}

		if (HeaderSize + length > maxSize)
		{
			// A limit, not damage: no record's offset and detail for a scanner to name a cell by.
			throw RecordError.Limit(name, start + at, $"its record of type 0x{type:X4} has {length} bytes, more than ExcelReaderOptions.MaxPartSize ({maxSize} bytes)");
		}

		return false;
	}

	/// <summary>Goes back to the last record handed out, for a refill: its <c>Continue</c> records aren't whole yet.</summary>
	/// <param name="needed">The place the records must reach, for the limit's check.</param>
	/// <returns><see langword="false"/>.</returns>
	/// <exception cref="InvalidDataException">The record and its <c>Continue</c>s pass the window's limit.</exception>
	private bool Back(int needed)
	{
		if ((long)needed - recordPlace > maxSize)
		{
			throw RecordError.Limit(name, recordOffset, $"its record of type 0x{recordType:X4} and its Continue records take more than ExcelReaderOptions.MaxPartSize ({maxSize} bytes)");
		}

		position = recordPlace;

		return false;
	}

	/// <summary>Decrypts a record whole in the window, once, if it is after the <c>FilePass</c> and the stream has a decryptor.</summary>
	/// <param name="at">The record's place.</param>
	/// <param name="type">Its type.</param>
	/// <param name="length">Its body's length.</param>
	private void Decrypt(int at, int type, int length)
	{
		var recordEnd = at + HeaderSize + length;
		if (at < decrypted)
		{
			// Read before, from the window: decrypted already.
			return;
		}

		if (decryptor is not null && start + at >= decryptFrom)
		{
			decryptor.Decrypt((ushort)type, start + at + HeaderSize, buffer.AsSpan(at + HeaderSize, length));
		}

		decrypted = recordEnd;
	}

	/// <summary>
	/// Drops what the window no longer needs (everything before the next record) and makes room for more: a window the kept
	/// bytes fill doubles, up to its limit, so that it grows only as bytes arrive.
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
			throw new InvalidOperationException("The stream has no more bytes to read.");
		}

		var keep = position;
		if (keep > 0)
		{
			System.Buffer.BlockCopy(buffer, keep, buffer, 0, end - keep);
			end -= keep;
			position = 0;
			decrypted = Math.Max(decrypted - keep, 0);
			recordPlace = recordPlace >= keep ? recordPlace - keep : -1;
			start += keep;
		}

		if (end == capacity)
		{
			// A record read whole fits the limit (TryWhole checks it).
			if (capacity >= maxSize)
			{
				throw RecordError.Limit(name, start, $"the records from there take more than ExcelReaderOptions.MaxPartSize ({maxSize} bytes)");
			}

			var size = (int)Math.Min(2L * capacity, maxSize);
			if (size > buffer.Length)
			{
				var bigger = ArrayPool<byte>.Shared.Rent(size);
				System.Buffer.BlockCopy(buffer, 0, bigger, 0, end);
				ArrayPool<byte>.Shared.Return(buffer);
				buffer = bigger;
			}

			capacity = size;
		}

		return capacity - end;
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

/// <summary>The BIFF8 record types the <c>.xls</c> reader reads or skips by name ([MS-XLS] 2.3).</summary>
internal static class Biff8Type
{
	/// <summary><c>Formula</c>: a formula cell, its saved value and its tokens.</summary>
	public const int Formula = 0x0006;

	/// <summary><c>EOF</c>: a substream's end.</summary>
	public const int EndOfFile = 0x000A;

	/// <summary><c>ExternSheet</c>: the sheets 3-D references name, by supporting book.</summary>
	public const int ExternSheet = 0x0017;

	/// <summary><c>Lbl</c>: a defined name.</summary>
	public const int Name = 0x0018;

	/// <summary><c>Date1904</c>: whether the workbook uses the 1904 date system.</summary>
	public const int Date1904 = 0x0022;

	/// <summary><c>ExternName</c>: a name of the supporting book before it, such as an add-in's function.</summary>
	public const int ExternName = 0x0023;

	/// <summary><c>FilePass</c>: the workbook's encryption, right after the globals' <c>BOF</c>, or a <c>WriteProtect</c> after it.</summary>
	public const int FilePass = 0x002F;

	/// <summary><c>Continue</c>: the rest of the record before it.</summary>
	public const int Continue = 0x003C;

	/// <summary><c>DefColWidth</c>: a sheet's default width in characters, which hides nothing at 0.</summary>
	public const int DefaultColumnWidth = 0x0055;

	/// <summary><c>ColInfo</c>: a range of columns' width and state.</summary>
	public const int ColumnInfo = 0x007D;

	/// <summary><c>WsBool</c>: a sheet's flags, <c>fDialog</c> among them.</summary>
	public const int SheetFlags = 0x0081;

	/// <summary><c>BoundSheet8</c>: a sheet: its substream's offset, state, type and name.</summary>
	public const int BoundSheet = 0x0085;

	/// <summary><c>WriteProtect</c>: the workbook has a password to modify; it may come between the globals' <c>BOF</c> and the <c>FilePass</c>.</summary>
	public const int WriteProtect = 0x0086;

	/// <summary><c>DxGCol</c>: a sheet's default column width, which hides the columns no <c>ColInfo</c> covers at 0.</summary>
	public const int DefaultWidth = 0x0099;

	/// <summary><c>MulRk</c>: a row's numbers in consecutive columns, as RKs.</summary>
	public const int MultipleRk = 0x00BD;

	/// <summary><c>MulBlank</c>: a row's cells without values in consecutive columns.</summary>
	public const int MultipleBlank = 0x00BE;

	/// <summary><c>RString</c>: a string in the cell, with rich text runs.</summary>
	public const int RichString = 0x00D6;

	/// <summary><c>DBCell</c>: the offsets of a block of rows' cells, which the reader doesn't need.</summary>
	public const int RowBlock = 0x00D7;

	/// <summary><c>XF</c>: a format, cells' and styles'.</summary>
	public const int CellFormat = 0x00E0;

	/// <summary><c>MergeCells</c>: merged ranges.</summary>
	public const int MergeCells = 0x00E5;

	/// <summary><c>SST</c>: the shared strings, then its <c>Continue</c>s.</summary>
	public const int SharedStrings = 0x00FC;

	/// <summary><c>LabelSst</c>: a shared string's cell.</summary>
	public const int LabelSst = 0x00FD;

	/// <summary><c>SupBook</c>: a supporting book of 3-D references: the workbook itself, the add-ins, or another workbook.</summary>
	public const int SupportingBook = 0x01AE;

	/// <summary><c>Dimensions</c>: a sheet's used range, before its cells.</summary>
	public const int Dimensions = 0x0200;

	/// <summary><c>Blank</c>: a cell with a format and no value.</summary>
	public const int Blank = 0x0201;

	/// <summary><c>Number</c>: a number as a double.</summary>
	public const int Number = 0x0203;

	/// <summary><c>Label</c>: a string in the cell.</summary>
	public const int Label = 0x0204;

	/// <summary><c>BoolErr</c>: a boolean or an error.</summary>
	public const int BoolErr = 0x0205;

	/// <summary><c>String</c>: the string value of the formula before it.</summary>
	public const int String = 0x0207;

	/// <summary><c>Row</c>: a row's height, format and state.</summary>
	public const int Row = 0x0208;

	/// <summary><c>Index</c>: the offsets of a sheet's blocks of rows, which the reader doesn't need.</summary>
	public const int Index = 0x020B;

	/// <summary><c>Array</c>: an array formula's tokens, after its anchor's <c>Formula</c>.</summary>
	public const int Array = 0x0221;

	/// <summary><c>DefaultRowHeight</c>: a sheet's default row height and state, <c>fDyZero</c> among it.</summary>
	public const int DefaultRowHeight = 0x0225;

	/// <summary><c>Table</c>: a data table, after its anchor's <c>Formula</c>.</summary>
	public const int Table = 0x0236;

	/// <summary><c>Window2</c>: a sheet's window, after its cells.</summary>
	public const int Window2 = 0x023E;

	/// <summary><c>RK</c>: a number as an RK.</summary>
	public const int Rk = 0x027E;

	/// <summary><c>ShrFmla</c>: a shared formula's tokens, after its first cell's <c>Formula</c>.</summary>
	public const int SharedFormula = 0x04BC;

	/// <summary><c>Format</c>: a number format's code.</summary>
	public const int NumberFormat = 0x041E;

	/// <summary><c>BOF</c>: a substream's start.</summary>
	public const int BeginOfFile = 0x0809;

	/// <summary>The version a BIFF8 <c>BOF</c> has: <c>0x0600</c>.</summary>
	public const int Biff8Version = 0x0600;
}
