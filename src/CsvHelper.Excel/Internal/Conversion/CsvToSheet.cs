using System;
using System.Buffers.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// Copies a reader's records into a converted sheet's writer
/// (<see cref="ExcelWorkbookWriter.WriteSheet(string, CsvReader, ExcelSheetOptions?, int)"/>): the header, then each field
/// by its column's type, which the first records decide for CSV, or each cell by its own for a sheet's reader.
/// </summary>
/// <remarks>
/// <para>
/// The records after the header, up to the number that infers types, are held (<see cref="HeldRecords"/>), and each
/// column's type is the narrowest that every non-null field of it among them matches (<see cref="ColumnTypes"/>): text when
/// one doesn't, or when none isn't null, and for a column that no record held reaches. The held records are then written,
/// and the rest as they are read. A record with a text longer than a cell can hold ends the holding before it is held: the
/// records before it decide, and writing it then fails, naming its cell, without the records after it held first.
/// </para>
/// <para>
/// A null field, empty or one of the reader's null values, is an empty field, which is no cell. A field of a typed column
/// that matches its type is handed to the sink in that type's form, with the type; any other field, a text column's
/// included, is handed as it is, as text.
/// </para>
/// <para>
/// A sheet's reader (<see cref="CsvReader.HasCellKinds"/>) says what each cell is, so nothing is inferred or held: a number,
/// a date, a time, a duration and a boolean are written as such cells (<see cref="WriteCell"/>), and text stays text, a
/// number in a text cell included. Its fields' bytes are the stored values, a date's its serial number, so they can't be
/// read as CSV's are.
/// </para>
/// </remarks>
internal static class CsvToSheet
{
	/// <summary>Where the time starts in a date and time's <c>"O"</c> text, <c>yyyy-MM-ddTHH:mm:ss.fffffff</c>.</summary>
	private const int TimeStart = 11;

	/// <summary>The serial of the 1900 date system's 1900-02-29, which the calendar doesn't have.</summary>
	private const int LeapDay1900 = 60;

	/// <summary>The duration that Excel shows none from on: the serial after its last date's (<see cref="Serial.PastLast"/>).</summary>
	private static readonly TimeSpan DurationLimit = new(Serial.PastLast * TimeSpan.TicksPerMillisecond);

	/// <summary>
	/// Writes the reader's header, when its options have <see cref="CsvReaderOptions.HasHeader"/>, then the records it reads
	/// from where it stands. Disposes neither.
	/// </summary>
	/// <param name="csv">The reader, of CSV or of a sheet.</param>
	/// <param name="sheet">The converted sheet's writer, whose header is the reader's and whose numbers are invariant.</param>
	/// <param name="inferTypes">The records that decide the columns' types, or 0 for text cells; a sheet's reader's cells have their own.</param>
	/// <param name="options">The workbook's options.</param>
	/// <param name="async">Whether to read and write asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read or write.</param>
	/// <returns>A task that completes when the last record is written.</returns>
	public static async ValueTask CopyAsync(CsvReader csv, CsvWriter sheet, int inferTypes, ExcelWriterOptions options, bool async, CancellationToken cancellationToken)
	{
		if (csv.Options.HasHeader)
		{
			// As SheetToCsv reads it: ReadHeaderAsync, once the header has been read, makes a record the reader is on the header.
			if (async && csv.FieldCount == 0)
			{
				await csv.ReadHeaderAsync(cancellationToken).ConfigureAwait(false);
			}

			var names = csv.Headers;
			if (names.Count > 0)
			{
				foreach (var name in names)
				{
					sheet.WriteField(name);
				}

				await EndRecordAsync(sheet, async, cancellationToken).ConfigureAwait(false);
			}
		}

		if (csv.HasCellKinds)
		{
			while (async ? await csv.ReadAsync(cancellationToken).ConfigureAwait(false) : csv.Read())
			{
				WriteCells(csv, sheet);
				await EndRecordAsync(sheet, async, cancellationToken).ConfigureAwait(false);
			}

			return;
		}

		var types = new ColumnTypes(csv.Options.FormatProvider, options);
		ColumnType[] columns = [];
		if (inferTypes > 0)
		{
			using var held = new HeldRecords();
			var refused = false;
			while (held.Count < inferTypes && (async ? await csv.ReadAsync(cancellationToken).ConfigureAwait(false) : csv.Read()))
			{
				// A record with a text no cell can take fails when it is written, so it ends the holding: the records before it
				// decide the columns, and it is written after them, where the sheet's limit names its cell, before more is held.
				if (HasTooLongText(csv))
				{
					refused = true;

					break;
				}

				held.Add(csv);
			}

			columns = Decide(held, csv, types);
			for (var record = 0; record < held.Count; record++)
			{
				WriteHeld(held, record, csv, sheet, columns, types);
				await EndRecordAsync(sheet, async, cancellationToken).ConfigureAwait(false);
			}

			if (refused)
			{
				WriteRecord(csv, sheet, columns, types);
				await EndRecordAsync(sheet, async, cancellationToken).ConfigureAwait(false);
			}
		}

		while (async ? await csv.ReadAsync(cancellationToken).ConfigureAwait(false) : csv.Read())
		{
			WriteRecord(csv, sheet, columns, types);
			await EndRecordAsync(sheet, async, cancellationToken).ConfigureAwait(false);
		}
	}

	/// <summary>
	/// Each column's type: the narrowest that every non-null field of it among the held records matches, and text for a
	/// column whose fields are all null.
	/// </summary>
	/// <param name="held">The held records.</param>
	/// <param name="csv">The reader, whose null values say which fields are null.</param>
	/// <param name="types">The fields' types.</param>
	/// <returns>The types, as many as the widest record held has fields.</returns>
	private static ColumnType[] Decide(HeldRecords held, CsvReader csv, ColumnTypes types)
	{
		// The types every non-null field of a column matches so far, or -1 before its first.
		var sets = new int[held.Width];
		sets.AsSpan().Fill(-1);
		for (var record = 0; record < held.Count; record++)
		{
			var count = held.FieldCount(record);
			for (var i = 0; i < count; i++)
			{
				var field = held.Field(record, i);
				if (sets[i] != 0 && !csv.IsNullSpan(field))
				{
					var matches = types.Matches(field);
					sets[i] = sets[i] < 0 ? matches : sets[i] & matches;
				}
			}
		}

		var columns = new ColumnType[sets.Length];
		for (var i = 0; i < columns.Length; i++)
		{
			columns[i] = sets[i] < 0 ? ColumnType.Text : ColumnTypes.Narrowest(sets[i]);
		}

		return columns;
	}

	/// <summary>
	/// Whether the reader's record has a field that isn't null and is longer than a cell's text can be
	/// (<see cref="XmlOutput.MaxCellLength"/> UTF-16 code units, as the sink counts them), which no type matches, so that
	/// writing it fails.
	/// </summary>
	/// <param name="csv">The reader, on a record.</param>
	/// <returns>Whether it has one.</returns>
	private static bool HasTooLongText(CsvReader csv)
	{
		var count = csv.FieldCount;
		for (var i = 0; i < count; i++)
		{
			// A field has no more code units than bytes, as UTF-8 or with its invalid bytes replaced, so most are shorter.
			var field = csv.GetSpan(i);
			if (field.Length > XmlOutput.MaxCellLength && !csv.IsNullSpan(field))
			{
				var text = XmlOutput.IsValidUtf8(field) ? field : XmlOutput.ReplaceInvalidUtf8(field);
				if (XmlOutput.Utf16Length(text) > XmlOutput.MaxCellLength)
				{
					return true;
				}
			}
		}

		return false;
	}

	/// <summary>Writes a held record's fields, each by its column's type.</summary>
	/// <param name="held">The held records.</param>
	/// <param name="record">The record.</param>
	/// <param name="csv">The reader, whose null values say which fields are null.</param>
	/// <param name="sheet">The sheet's writer.</param>
	/// <param name="columns">The columns' types.</param>
	/// <param name="types">The fields' types.</param>
	private static void WriteHeld(HeldRecords held, int record, CsvReader csv, CsvWriter sheet, ColumnType[] columns, ColumnTypes types)
	{
		Span<byte> room = stackalloc byte[ColumnTypes.MaxFormLength];
		var count = held.FieldCount(record);
		for (var i = 0; i < count; i++)
		{
			WriteField(held.Field(record, i), i < columns.Length ? columns[i] : ColumnType.Text, csv, sheet, types, room);
		}
	}

	/// <summary>Writes the reader's record's fields, each by its column's type.</summary>
	/// <param name="csv">The reader, on a record.</param>
	/// <param name="sheet">The sheet's writer.</param>
	/// <param name="columns">The columns' types; a column past them is text.</param>
	/// <param name="types">The fields' types.</param>
	private static void WriteRecord(CsvReader csv, CsvWriter sheet, ColumnType[] columns, ColumnTypes types)
	{
		Span<byte> room = stackalloc byte[ColumnTypes.MaxFormLength];
		var count = csv.FieldCount;
		for (var i = 0; i < count; i++)
		{
			WriteField(csv.GetSpan(i), i < columns.Length ? columns[i] : ColumnType.Text, csv, sheet, types, room);
		}
	}

	/// <summary>
	/// Writes a field: no cell when it is null; its type's form, with the type, when its column is typed and it matches; and
	/// otherwise its text.
	/// </summary>
	/// <param name="field">The field.</param>
	/// <param name="type">Its column's type.</param>
	/// <param name="csv">The reader, whose null values say whether the field is null.</param>
	/// <param name="sheet">The sheet's writer.</param>
	/// <param name="types">The fields' types.</param>
	/// <param name="room">Room for a form, of <see cref="ColumnTypes.MaxFormLength"/> bytes.</param>
	private static void WriteField(ReadOnlySpan<byte> field, ColumnType type, CsvReader csv, CsvWriter sheet, ColumnTypes types, Span<byte> room)
	{
		if (csv.IsNullSpan(field))
		{
			sheet.WriteField(ReadOnlySpan<byte>.Empty);

			return;
		}

		if (type != ColumnType.Text)
		{
			var length = types.Format(field, type, room, out var cellType);
			if (length >= 0)
			{
				sheet.WriteField(room.Slice(0, length), cellType);

				return;
			}
		}

		sheet.WriteField(field);
	}

	/// <summary>Writes the cells of a sheet's reader's record, each as what it is.</summary>
	/// <param name="reader">The sheet's reader, on a record.</param>
	/// <param name="sheet">The sheet's writer.</param>
	/// <exception cref="FormatException">A field is an error cell, and the reader's error cells fail every read.</exception>
	private static void WriteCells(CsvReader reader, CsvWriter sheet)
	{
		var count = reader.FieldCount;
		for (var i = 0; i < count; i++)
		{
			WriteCell(reader, i, sheet);
		}
	}

	/// <summary>
	/// Writes a cell of a sheet's reader as what it is: no cell when it is null; a number, a boolean, a date or a duration
	/// (<see cref="WriteSerial"/>), whatever text the reader's <see cref="ExcelReaderOptions.Text"/> gives it; and otherwise
	/// its text, a text or an error cell's.
	/// </summary>
	/// <param name="reader">The sheet's reader, on a record.</param>
	/// <param name="index">The field.</param>
	/// <param name="sheet">The sheet's writer.</param>
	/// <exception cref="FormatException">The field is an error cell, and the reader's error cells fail every read.</exception>
	private static void WriteCell(CsvReader reader, int index, CsvWriter sheet)
	{
		var field = reader.GetSpan(index);
		if (reader.IsNullSpan(field))
		{
			sheet.WriteField(ReadOnlySpan<byte>.Empty);

			return;
		}

		switch (reader.GetCellKind(index))
		{
			case CsvCellKind.Text:
				sheet.WriteField(field);

				return;
			case CsvCellKind.Number when reader.TryParse<double>(index, out var number):
				sheet.WriteField(number);

				return;
			case CsvCellKind.Bool when reader.TryParse<bool>(index, out var value):
				sheet.WriteField(value);

				return;
			case CsvCellKind.DateNumber or CsvCellKind.Duration when reader.TryParse<double>(index, out var serial):
				WriteSerial(reader, index, serial, sheet);

				return;
			default:
				sheet.WriteField(reader.GetString(index));

				return;
		}
	}

	/// <summary>
	/// Writes a date or duration cell of a sheet's reader: a duration; a time of day, for a date cell of the first day, whose
	/// text is a time alone; a date and time; the number itself where it is none of them, a negative one or one past Excel's
	/// last date, which Excel shows as <c>########</c>; and the text of Excel's 1900-02-29, which never was.
	/// </summary>
	/// <param name="reader">The sheet's reader, on a record.</param>
	/// <param name="index">The field, a date or duration cell.</param>
	/// <param name="serial">The cell's number.</param>
	/// <param name="sheet">The sheet's writer.</param>
	private static void WriteSerial(CsvReader reader, int index, double serial, CsvWriter sheet)
	{
		var duration = reader.GetCellKind(index) == CsvCellKind.Duration;
		if (serial >= 0 && reader.TryParse<TimeSpan>(index, out var time) && time < DurationLimit)
		{
			if (duration)
			{
				sheet.WriteField(time);

				return;
			}

			if (time < TimeSpan.FromDays(1))
			{
				// A date and time's "O" text, of which a time's is the end.
				Span<byte> text = stackalloc byte[ColumnTypes.MaxFormLength];
				Utf8Formatter.TryFormat(new DateTime(time.Ticks), text, out var length, 'O');
				sheet.WriteField(text.Slice(TimeStart, length - TimeStart), CellKinds.Time);

				return;
			}

			if (reader.TryParse<DateTime>(index, out var date))
			{
				sheet.WriteField(date);

				return;
			}

			if (time.Days == LeapDay1900)
			{
				sheet.WriteField(reader.GetString(index));

				return;
			}
		}

		sheet.WriteField(serial);
	}

	/// <summary>Ends the writer's record, synchronously or not.</summary>
	/// <param name="sheet">The writer.</param>
	/// <param name="async">Whether to write asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous write.</param>
	/// <returns>A task that completes when the record is ended.</returns>
	private static ValueTask EndRecordAsync(CsvWriter sheet, bool async, CancellationToken cancellationToken)
	{
		if (async)
		{
			return sheet.EndRecordAsync(cancellationToken);
		}

		sheet.EndRecord();

		return default;
	}
}
