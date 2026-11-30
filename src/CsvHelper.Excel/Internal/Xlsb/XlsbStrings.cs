using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The shared strings of an <c>.xlsb</c>, from its shared strings part (<c>xl/sharedStrings.bin</c>), as
/// <see cref="SharedStrings"/> reads an <c>.xlsx</c>'s: the text of each <c>BrtSSTItem</c>, in order, built into the same
/// table through <see cref="SharedStrings.Builder"/> (Phase 10's recommendation 31).
/// </summary>
/// <remarks>
/// <para>
/// <b>Text.</b> A string's text (<c>RichStr</c>, [MS-XLSB] 2.5.122) is UTF-16, at most 32,767 characters, transcoded to
/// UTF-8 straight into the table, a lone surrogate made U+FFFD. It is read as stored: no <c>_xHHHH_</c> escapes and no white
/// space to trim (<c>_x0041_</c> is that text). Rich text runs are skipped by their count, checked against the record, and
/// phonetic data after them (decision 30) by the record's end.
/// </para>
/// <para>
/// <b>Limits.</b> The part is held, within <c>ExcelReaderOptions.MaxPartSize</c>, and so is the table's text: UTF-16 can
/// grow by half as UTF-8, so the builder's limit is the same <c>MaxPartSize</c>. <c>BrtBeginSst</c>'s <c>cstUnique</c> is only
/// a hint, capped, as <c>uniqueCount</c> is; the chunks are sized from the part's declared size, half of it less the records'
/// headers. The first of the records the reader reads must be <c>BrtBeginSst</c> (records of other types before it are
/// skipped, as everywhere); a string longer than its record, or than 32,767 characters,
/// throws <see cref="InvalidDataException"/>.
/// </para>
/// </remarks>
internal static class XlsbStrings
{
	/// <summary>The most characters a string can have.</summary>
	public const int MaxCharacters = 32767;

	/// <summary>The bytes of a <c>BrtSSTItem</c> besides its characters, at the least: its header's two, its flags and its count.</summary>
	private const int RecordPerString = 7;

	/// <summary>The most rich text runs a string can have (<c>dwSizeStrRun</c>).</summary>
	private const int MaxRuns = 0x7FFF;

	/// <summary>The records the shared strings part's reader reads.</summary>
	private static readonly Biff12Types Wanted = new(Biff12Type.BeginStrings, Biff12Type.SharedString);

	/// <summary>Reads a workbook's shared strings part.</summary>
	/// <param name="archive">The package.</param>
	/// <param name="partName">The shared strings part; <see langword="null"/>, or a part that is missing, gives <see cref="SharedStrings.Empty"/>.</param>
	/// <param name="limits">The limits of the call: <see cref="PartLimits.MaxPartSize"/> bounds the part and the table's text.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <param name="windowSize">The size the records' window starts at; smaller than <see cref="Biff12Records.DefaultSize"/> only for tests.</param>
	/// <returns>A task whose result is the shared strings.</returns>
	/// <exception cref="InvalidDataException">The part can't be read, passes a limit, or is damaged.</exception>
	public static async ValueTask<SharedStrings> LoadAsync(
		PackageArchive archive, string? partName, PartLimits limits, bool async, CancellationToken cancellationToken, int windowSize = Biff12Records.DefaultSize)
	{
		// As with an .xlsx: a cell that indexes a shared string then fails at that cell, and a sheet without one still reads.
		if (partName is null || !archive.Contains(partName))
		{
			return SharedStrings.Empty;
		}

		var reader = new Reader(archive.DeclaredSize(partName), limits.MaxPartSize);
		await Biff12Records.ReadPartAsync(archive, partName, limits, reader.Read, async, cancellationToken, windowSize).ConfigureAwait(false);

		return reader.ToTable(partName);
	}

	/// <summary>Reads the shared strings part's records, as the window holds them, into the table's builder.</summary>
	/// <param name="declaredSize">The part's size as its zip declares it: a hint for the chunks' sizes.</param>
	/// <param name="maxText">The most bytes the table's text may take: <c>ExcelReaderOptions.MaxPartSize</c>.</param>
	private sealed class Reader(long declaredSize, long maxText)
	{
		// Made at BrtBeginSst, with its errors at the part's records.
		private SharedStrings.Builder? builder;

		/// <summary>Reads the records the window holds.</summary>
		/// <param name="records">The part's records.</param>
		/// <returns><see langword="false"/>: the part is read to its end.</returns>
		/// <exception cref="InvalidDataException">The first record is not <c>BrtBeginSst</c>, a string doesn't fit its record, or the table passes a limit.</exception>
		public bool Read(Biff12Records records)
		{
			while (records.TryRead(Wanted, out var type, out var body))
			{
				if (builder is null)
				{
					if (type != Biff12Type.BeginStrings)
					{
						throw records.Error($"the part's first record is of type {type}, not BrtBeginSst ({Biff12Type.BeginStrings})");
					}

					Begin(new Biff12Body(body, records, "a BrtBeginSst"), records);

					continue;
				}

				// A second BrtBeginSst says nothing more.
				if (type == Biff12Type.SharedString)
				{
					Add(new Biff12Body(body, records, "a BrtSSTItem"), records);
				}
			}

			return false;
		}

		/// <summary>Makes the table, of the strings read.</summary>
		/// <param name="partName">The part, for the messages of cells that index the strings.</param>
		/// <returns>The table.</returns>
		/// <exception cref="InvalidDataException">The part has no <c>BrtBeginSst</c>.</exception>
		public SharedStrings ToTable(string partName)
		{
			if (builder is null)
			{
				throw RecordError.Create(partName, 0, $"the part has no BrtBeginSst ({Biff12Type.BeginStrings}), which starts a shared strings part's records");
			}

			return builder.ToTable(partName);
		}

		/// <summary>
		/// Starts the table at <c>BrtBeginSst</c>: room for the strings its <c>cstUnique</c> declares, no more than the part's
		/// declared size has records for (a string's takes at least 7 bytes), and the estimate of their text, half the part's
		/// declared size less a string's record each.
		/// </summary>
		/// <param name="body">The record's body: <c>cstTotal</c>, then <c>cstUnique</c>.</param>
		/// <param name="records">The part's records, whose errors the table's are.</param>
		/// <exception cref="InvalidDataException">The record is cut short.</exception>
		private void Begin(Biff12Body body, Biff12Records records)
		{
			body.ReadUInt32("count of cells (cstTotal)");
			var declared = body.ReadUInt32("count of strings (cstUnique)");
			var uniqueCount = (int)Math.Min(declared, Math.Min(declaredSize / RecordPerString, int.MaxValue));
			builder = new SharedStrings.Builder(records.Error, maxText: maxText);
			builder.Reserve(uniqueCount, Math.Max(declaredSize - (long)RecordPerString * uniqueCount, 0) / 2);
		}

		/// <summary>Adds a <c>BrtSSTItem</c>'s text as a string; its rich text runs are checked against the record, its phonetic data left.</summary>
		/// <param name="body">The record's body: flags, the text, then the runs and the phonetic data its flags say it has.</param>
		/// <param name="records">The part's records, for errors.</param>
		/// <exception cref="InvalidDataException">A field doesn't fit the record, or the table passes a limit.</exception>
		private void Add(Biff12Body body, Biff12Records records)
		{
			var flags = body.ReadByte("flags");
			var text = body.ReadCharacters("text", MaxCharacters);
			if ((flags & 1) != 0)
			{
				// fRichStr: dwSizeStrRun StrRuns of 4 bytes.
				var runs = body.ReadUInt32("count of rich text runs (dwSizeStrRun)");
				if (runs > MaxRuns)
				{
					throw records.Error($"a BrtSSTItem's count of rich text runs (dwSizeStrRun), {runs}, is more than the {MaxRuns} a string can have");
				}

				body.ReadBytes(4L * runs, "rich text runs (rgsStrRun)");
			}

			Biff12Text.Append(text, builder!);
			builder!.EndString();
		}
	}
}
