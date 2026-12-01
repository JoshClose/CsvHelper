using System;
using System.Buffers.Binary;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The shared strings of an <c>.xls</c> (the <c>SST</c> record and its <c>Continue</c>s, [MS-XLS] 2.4.265), read at the first
/// reader from the offset the globals found (<see cref="XlsWorkbook.SharedStringsOffset"/>), as <see cref="SharedStrings"/>
/// reads an <c>.xlsx</c>'s: each string's text, in order, built into the same table through
/// <see cref="SharedStrings.Builder"/> (Phase 10's step 12).
/// </summary>
/// <remarks>
/// <para>
/// <b>Streaming.</b> The records are read one at a time, never joined: a string's fields, its characters and its rich text
/// runs and phonetic data run on from one record into the next, and its state is carried across. Its characters start again
/// after a flags byte at each <c>Continue</c>'s start (Latin-1 or UTF-16 by its bit 0, decision 31), a surrogate pair split
/// between two records kept whole; its runs (<c>cRun</c>) and phonetic data (<c>cbExtRst</c>) are skipped by their counts,
/// with no flags byte, as far as the <c>Continue</c>s go (decision 30).
/// </para>
/// <para>
/// <b>Counts.</b> <c>cstUnique</c> is only a capacity hint, capped by what the stream could hold (3 bytes a string at the
/// least), as <c>uniqueCount</c> is: an <c>SST</c> with fewer strings than it says fails only the cells that index past
/// them, and one with more keeps them all. The records' bytes are bounded by <c>ExcelReaderOptions.MaxPartSize</c>, as a held
/// part is, and so is the table's text, which Latin-1 can double as UTF-8 (recommendation 38). A string cut short by the
/// records' end, a skip past them, a character split between two records, or a count that can't be, throw
/// <see cref="InvalidDataException"/> naming the stream and the record.
/// </para>
/// </remarks>
internal static class XlsStrings
{
	/// <summary>What the table is called in the messages of the cells that index past it.</summary>
	public const string TableName = "the workbook's shared strings (SST)";

	/// <summary>The fewest bytes a string takes: its 2-byte count and its flags byte.</summary>
	private const int MinString = 3;

	/// <summary>Reads a workbook's shared strings, from the <c>SST</c> at an offset.</summary>
	/// <param name="records">The <c>Workbook</c> stream's records; the caller disposes them.</param>
	/// <param name="offset">The <c>SST</c>'s offset, or -1 for a workbook without one, which gives <see cref="SharedStrings.Empty"/>.</param>
	/// <param name="available">The stream's bytes from the offset on, which cap <c>cstUnique</c>.</param>
	/// <param name="limits">The limits of the call: <see cref="PartLimits.MaxPartSize"/> bounds the records and the text.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the shared strings.</returns>
	/// <exception cref="InvalidDataException">The records can't be read, pass a limit, or are damaged.</exception>
	public static async ValueTask<SharedStrings> LoadAsync(Biff8Records records, long offset, long available, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		if (offset < 0)
		{
			return SharedStrings.Empty;
		}

		records.Seek(offset);
		var reader = new Reader(available, limits.MaxPartSize);
		if (!await records.ReadAsync(reader.Read, async, cancellationToken).ConfigureAwait(false))
		{
			reader.End(records);
		}

		return reader.ToTable();
	}

	/// <summary>Reads the <c>SST</c>'s records, as the window holds them, into the table's builder, a string's state carried between them.</summary>
	/// <param name="available">The stream's bytes from the <c>SST</c> on, which cap <c>cstUnique</c>.</param>
	/// <param name="maxSize">The most bytes the records and the table's text may take: <c>ExcelReaderOptions.MaxPartSize</c>.</param>
	private sealed class Reader(long available, long maxSize)
	{
		// Made at the SST, with its errors at the record being read.
		private SharedStrings.Builder? builder;
		private Biff8Records? records;
		// The records' bytes, toward the limit.
		private long bytes;
		// Whether the records have ended: a record of another type than Continue came after them.
		private bool done;
		// The string being read: what of it is left.
		private Phase phase;
		private readonly byte[] header = new byte[9];
		private int headerHave;
		private int headerNeed = MinString;
		private int charsLeft;
		private bool highByte;
		private bool flagsDue;
		private long skipLeft;
		private long extLeft;
		private char held;

		/// <summary>What of a string is being read.</summary>
		private enum Phase : byte
		{
			/// <summary>Its header: the count of characters, the flags, and the counts of runs and phonetic bytes they say it has.</summary>
			Header,

			/// <summary>Its characters.</summary>
			Characters,

			/// <summary>Its rich text runs, 4 bytes each.</summary>
			Runs,

			/// <summary>Its phonetic data.</summary>
			Phonetic,
		}

		/// <summary>Reads the records the window holds: the <c>SST</c>, then its <c>Continue</c>s, until a record of another type.</summary>
		/// <param name="records">The stream's records.</param>
		/// <returns>Whether the records have ended; otherwise the window needs a refill, or the stream has ended.</returns>
		/// <exception cref="InvalidDataException">The first record is not the <c>SST</c>, a string can't be read, or a limit is passed.</exception>
		public bool Read(Biff8Records records)
		{
			this.records = records;
			while (!done && records.TryRead(out var type, out var body))
			{
				if (builder is null)
				{
					if (type != Biff8Type.SharedStrings)
					{
						throw records.Error($"the shared strings' offset holds a record of type 0x{type:X4}, not an SST (0x{Biff8Type.SharedStrings:X4})");
					}

					Count(records);
					Begin(body);

					continue;
				}

				if (type != Biff8Type.Continue)
				{
					End(records);

					return true;
				}

				Count(records);
				Feed(body);
			}

			return done;
		}

		/// <summary>Ends the records: the last string must be whole.</summary>
		/// <param name="records">The stream's records, for errors.</param>
		/// <exception cref="InvalidDataException">The records end inside a string, or the stream has no <c>SST</c> at the offset.</exception>
		public void End(Biff8Records records)
		{
			done = true;
			if (builder is null)
			{
				throw RecordError.Create(records.Name, records.Position, "the stream ends before the shared strings' SST");
			}

			if (phase != Phase.Header || headerHave > 0)
			{
				// At the record after them, which ends them, or at the stream's end.
				var (at, by) = records.IsEnd ? (records.Position, "the stream's end") : (records.Offset, "the record after them");

				throw RecordError.Create(records.Name, at, $"the shared strings (SST) end inside their string {builder.Count}: its {Describe(phase)} are cut short by {by}");
			}
		}

		/// <summary>Makes the table, of the strings read.</summary>
		/// <returns>The table.</returns>
		public SharedStrings ToTable() => builder!.ToTable(TableName);

		/// <summary>Names what of a string a phase reads, for errors.</summary>
		/// <param name="phase">The phase.</param>
		/// <returns>Its name, such as "characters".</returns>
		private static string Describe(Phase phase) => phase switch
		{
			Phase.Header => "count and flags",
			Phase.Characters => "characters",
			Phase.Runs => "rich text runs",
			_ => "phonetic data",
		};

		/// <summary>Counts a record's bytes toward the limit.</summary>
		/// <param name="records">The stream's records.</param>
		/// <exception cref="InvalidDataException">The records pass <c>ExcelReaderOptions.MaxPartSize</c>.</exception>
		private void Count(Biff8Records records)
		{
			bytes += records.RecordSize;
			if (bytes > maxSize)
			{
				throw RecordError.Limit(records.Name, records.Offset, $"the shared strings (SST) and their Continue records take more than ExcelReaderOptions.MaxPartSize ({maxSize} bytes)");
			}
		}

		/// <summary>Starts the table at the <c>SST</c>: room for the strings its <c>cstUnique</c> declares, capped, then its strings.</summary>
		/// <param name="body">The record's body: <c>cstTotal</c>, <c>cstUnique</c>, then strings.</param>
		/// <exception cref="InvalidDataException">The record is cut short, or a string can't be read.</exception>
		private void Begin(ReadOnlySpan<byte> body)
		{
			var counts = new Biff8Body(body, records!, "the SST");
			counts.ReadUInt32("count of cells (cstTotal)");
			var declared = counts.ReadUInt32("count of strings (cstUnique)");
			var unique = (int)Math.Min(declared, Math.Min(available / MinString, int.MaxValue));
			builder = new SharedStrings.Builder(records!.Error, maxText: maxSize);

			// The estimate only sizes the chunks: the SST's own record, and they grow by doubling as the Continues come.
			builder.Reserve(unique, body.Length);
			Feed(body.Slice(8));
		}

		/// <summary>Reads a record's body into the strings: the string begun before it goes on, its characters after a flags byte.</summary>
		/// <param name="body">The body.</param>
		/// <exception cref="InvalidDataException">A string can't be read, or the table passes a limit.</exception>
		private void Feed(ReadOnlySpan<byte> body)
		{
			var at = 0;
			if (flagsDue && body.Length > 0)
			{
				highByte = (body[0] & 1) != 0;
				flagsDue = false;
				at = 1;
			}

			while (at < body.Length)
			{
				var left = body.Slice(at);
				switch (phase)
				{
					case Phase.Header:
						at += ReadHeader(left);

						break;
					case Phase.Characters:
						at += ReadCharacters(left);

						break;
					default:
					{
						var skip = (int)Math.Min(phase == Phase.Runs ? skipLeft : extLeft, left.Length);
						at += skip;
						if (phase == Phase.Runs)
						{
							skipLeft -= skip;
						}
						else
						{
							extLeft -= skip;
						}

						NextPhase();

						break;
					}
				}
			}

			if (phase == Phase.Characters && charsLeft > 0)
			{
				// The next record's characters start after a flags byte.
				flagsDue = true;
			}
		}

		/// <summary>Reads what a string's header has in a body: its count, flags, and the counts of runs and phonetic bytes.</summary>
		/// <param name="left">The body from where the reading is.</param>
		/// <returns>The bytes read.</returns>
		/// <exception cref="InvalidDataException">The phonetic data's count is negative.</exception>
		private int ReadHeader(ReadOnlySpan<byte> left)
		{
			var take = Math.Min(headerNeed - headerHave, left.Length);
			left.Slice(0, take).CopyTo(header.AsSpan(headerHave));
			headerHave += take;
			if (headerHave == MinString && headerNeed == MinString)
			{
				// fRichSt adds cRun, fExtSt cbExtRst.
				var flags = header[2];
				headerNeed += ((flags & 0x08) != 0 ? 2 : 0) + ((flags & 0x04) != 0 ? 4 : 0);
			}

			if (headerHave < headerNeed)
			{
				return take;
			}

			var flagsByte = header[2];
			charsLeft = BinaryPrimitives.ReadUInt16LittleEndian(header);
			highByte = (flagsByte & 0x01) != 0;
			var at = MinString;
			skipLeft = 0;
			extLeft = 0;
			if ((flagsByte & 0x08) != 0)
			{
				skipLeft = 4L * BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(at));
				at += 2;
			}

			if ((flagsByte & 0x04) != 0)
			{
				extLeft = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(at));
				if (extLeft < 0)
				{
					throw records!.Error($"the shared strings' string {builder!.Count} has a negative count of phonetic bytes (cbExtRst), {extLeft}");
				}
			}

			headerHave = 0;
			headerNeed = MinString;
			phase = Phase.Characters;
			if (charsLeft == 0)
			{
				NextPhase();
			}

			return take;
		}

		/// <summary>Reads what a body has of a string's characters into the table, as UTF-8.</summary>
		/// <param name="left">The body from where the reading is.</param>
		/// <returns>The bytes read.</returns>
		/// <exception cref="InvalidDataException">A UTF-16 character is split between two records, or the table passes a limit.</exception>
		private int ReadCharacters(ReadOnlySpan<byte> left)
		{
			var take = Math.Min(charsLeft, highByte ? left.Length / 2 : left.Length);
			if (take == 0)
			{
				throw records!.Error($"the shared strings' string {builder!.Count} has a character split between two records");
			}

			var piece = left.Slice(0, highByte ? 2 * take : take);
			var last = take == charsLeft;
			var table = builder!;

			// Three bytes a UTF-16 character, two a Latin-1 one, and three for a surrogate held from the record before; for a
			// long piece, or one near the table's limit, the UTF-8's own bytes, so that a table at its limit takes what fits.
			var heldRoom = held == '\0' ? 0 : 3;
			var room = ((highByte ? 3L : 2L) * take) + heldRoom;
			if (take > 256 || room > table.Room)
			{
				room = (highByte ? Biff12Text.Utf8Length(piece) : Biff8Text.Latin1Length(piece)) + heldRoom;
			}

			var span = table.GetSpan((int)room);
			table.Advance(highByte ? Biff8Text.FromUtf16(piece, ref held, last, span) : Biff8Text.FromLatin1(piece, ref held, span));
			charsLeft -= take;
			if (charsLeft == 0)
			{
				if (held != '\0')
				{
					table.Advance(Biff8Text.Flush(ref held, table.GetSpan(3)));
				}

				NextPhase();
			}

			return piece.Length;
		}

		/// <summary>Goes on to what is left of the string: its runs, its phonetic data, or the next string once it is whole.</summary>
		private void NextPhase()
		{
			if (phase == Phase.Characters && charsLeft == 0)
			{
				phase = Phase.Runs;
			}

			if (phase == Phase.Runs && skipLeft == 0)
			{
				phase = Phase.Phonetic;
			}

			if (phase == Phase.Phonetic && extLeft == 0)
			{
				builder!.EndString();
				phase = Phase.Header;
			}
		}
	}
}
