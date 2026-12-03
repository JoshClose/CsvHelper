using System;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace CsvHelper;

/// <summary>
/// The conversions of typed cells, the fields of a <see cref="CsvRecordSource"/> whose <see cref="CsvCellKind"/> is not
/// text: numbers for <see cref="decimal"/> and integer targets, rounded to significant digits; serial dates and durations
/// for date and time targets, in either of Excel's date systems; booleans; error cells; and the text of dates,
/// durations and booleans, and of numbers rounded to significant digits. The reader and dynamic records call it for typed
/// cells only, so CSV never runs it.
/// </summary>
/// <remarks>
/// The rules are those of "What a cell reads as" in Phase 2 of docs/plans/excel.md. A conversion either gives the value,
/// fails, or leaves the cell to the caller, which parses its stored text with the invariant culture as Phase 1 did:
/// <see cref="double"/>, <see cref="float"/>, enums, <see cref="Guid"/> and other types, numbers that need no rounding,
/// and a number cell whose text is not a number.
/// </remarks>
internal static class CsvCells
{
	/// <summary>
	/// The room <see cref="TryText"/> needs: the longest text of a typed cell is a date's, of 23 bytes
	/// (<c>9999-12-31T23:59:59.999</c>), and a duration's has at most 20 (<c>-256204775:59:59.999</c>).
	/// </summary>
	public const int MaxTextLength = 32;

	private const long MillisecondsPerDay = 86_400_000;
	private const long MillisecondsPerHour = 3_600_000;
	private const long TicksPerMillisecond = 10_000;
	private const long TicksPerDay = MillisecondsPerDay * TicksPerMillisecond;

	// Past 9999-12-31 in both date systems: a cheap bound before the exact check of the date.
	private const double MaxSerial = 3_000_000;

	// TimeSpan's range in whole days, so that the ticks of any serial within it fit in a long.
	private const double MaxDurationDays = 10_675_199;

	// The digits of a number that conversions keep: more than the 28 of decimal's significant digits, and Excel's 17.
	private const int MaxDigits = 40;

	// The significant digits Excel keeps of a number, to which a number cell rounds as its double does (RoundCell).
	private const int ExcelDigits = 15;

	// The power of ten of a number's last digit that Number.Read reads exactly, either way: far past every type's range (a
	// double's 10^308 and 10^-324, decimal's 10^28), so a number past it reads as at it, with room left for the arithmetic
	// on it. The exponent of a rounded text written with more digits than MaxExponentDigits keeps the stored text.
	private const int MaxExponent = 1 << 30;

	// The most digits of an exponent that TryRound writes: 10^9 is below MaxExponent by more than the digits Number holds.
	private const int MaxExponentDigits = 9;

	// The value of an exponent's digits past which Number.Read adds no more of them: no text can offset it back to within
	// MaxExponent, since a span holds fewer than 2^31 digits. The double parser, FastFloat, saturates the same way, at
	// 2^28.
	private const long SaturatedExponent = 1L << 32;

	private const string Hidden = " (IncludeValuesInExceptions is off, so its value is not shown)";

	// Days from 0001-01-01: to the day before serial 1 of the 1900 date system, to the day that serial 61 and later count
	// from (one less, for the 1900-02-29 that Excel counts and that never existed), and to serial 0 of the 1904 system.
	private static readonly long Days1899Dec31 = new DateTime(1899, 12, 31).Ticks / TicksPerDay;
	private static readonly long Days1899Dec30 = new DateTime(1899, 12, 30).Ticks / TicksPerDay;
	private static readonly long Days1904Jan1 = new DateTime(1904, 1, 1).Ticks / TicksPerDay;
	private static readonly long MaxDays = DateTime.MaxValue.Ticks / TicksPerDay;

	/// <summary>Why a conversion did not give a value.</summary>
	private enum Failure : byte
	{
		/// <summary>It gave the value.</summary>
		None,

		/// <summary>The caller parses the stored text with the invariant culture.</summary>
		Text,

		/// <summary>The cell holds an error.</summary>
		ErrorCell,

		/// <summary>An integer target, and the number is not whole.</summary>
		NotWhole,

		/// <summary>The number is outside the range of the target.</summary>
		Overflow,

		/// <summary>A boolean target, and the number is neither 1 nor 0.</summary>
		NotBoolean,

		/// <summary>A date target, and the serial is 60 of the 1900 date system: 1900-02-29, which never existed.</summary>
		NoDay,

		/// <summary>A date target, and the serial is negative, past 9999-12-31, or not a finite number.</summary>
		DateRange,

		/// <summary>A boolean target, and the cell is a date or a duration.</summary>
		DateCell,

		/// <summary>A date or time target, and the cell is a boolean.</summary>
		BoolCell,
	}

	/// <summary>
	/// Converts a typed cell for <typeparamref name="T"/>, as "What a cell reads as" says: the value, an exception, or
	/// <see langword="false"/> for the caller to parse the stored text with the invariant culture.
	/// </summary>
	/// <typeparam name="T">The type to parse the cell as.</typeparam>
	/// <param name="s">The stored text of the cell (UTF-8), such as <c>45306.5</c> for a date.</param>
	/// <param name="kind">The kind of the cell; not text or empty.</param>
	/// <param name="hide">Whether the message of an exception leaves the value out.</param>
	/// <param name="options">The source's options.</param>
	/// <param name="value">The value, when the method returns <see langword="true"/>.</param>
	/// <returns>
	/// <see langword="true"/> with the value; <see langword="false"/> when the caller parses the stored text with the
	/// invariant culture, the built-in boolean values and its own parsers.
	/// </returns>
	/// <exception cref="FormatException">The cell is not a valid <typeparamref name="T"/>, such as an error cell.</exception>
	/// <exception cref="OverflowException">The cell is outside the range of <typeparamref name="T"/>.</exception>
	public static bool Parse<T>(ReadOnlySpan<byte> s, CsvCellKind kind, bool hide, CsvCellOptions options, out T value)
	{
		var failure = Convert(s, kind, options, out value);
		if (failure == Failure.None)
		{
			return true;
		}

		if (failure == Failure.Text)
		{
			return false;
		}

		throw Exception(failure, s, kind, typeof(T), hide, options);
	}

	/// <summary>Tries to convert a typed cell for <typeparamref name="T"/>, as <see cref="Parse{T}"/> converts it.</summary>
	/// <typeparam name="T">The type to parse the cell as.</typeparam>
	/// <param name="s">The stored text of the cell (UTF-8).</param>
	/// <param name="kind">The kind of the cell; not text or empty.</param>
	/// <param name="options">The source's options.</param>
	/// <param name="value">The value, or the default of <typeparamref name="T"/>.</param>
	/// <returns>
	/// <see langword="true"/> with the value, <see langword="false"/> when the conversion fails, and
	/// <see langword="null"/> when the caller parses the stored text with the invariant culture.
	/// </returns>
	public static bool? TryParse<T>(ReadOnlySpan<byte> s, CsvCellKind kind, CsvCellOptions options, out T value)
	{
		var failure = Convert(s, kind, options, out value);
		if (failure == Failure.Text)
		{
			return null;
		}

		return failure == Failure.None;
	}

	/// <summary>
	/// The text of a date, duration or boolean cell, when it is not the cell's stored text: ISO 8601 for a date
	/// (<c>2024-01-15</c>, <c>13:45:00</c>, <c>2024-01-15T13:45:00.25</c>), <c>[h]:mm:ss</c> for a duration
	/// (<c>36:00:00</c>), and <c>TRUE</c> or <c>FALSE</c>.
	/// </summary>
	/// <remarks>
	/// A date that is not a valid date (negative, past 9999-12-31, not a number) has its stored text, except Excel's
	/// 1900-02-29 (serial 60 of the 1900 date system), whose text is that day. Error cells have their stored text
	/// (<c>#N/A</c>); with <see cref="CsvCellOptions.ThrowOnErrorCells"/>, the caller throws <see cref="ErrorRead"/> instead.
	/// </remarks>
	/// <param name="s">The stored text of the cell (UTF-8).</param>
	/// <param name="kind">The kind of the cell.</param>
	/// <param name="options">The source's options.</param>
	/// <returns>The text, or <see langword="null"/> when the text is the stored text.</returns>
	public static string? Text(ReadOnlySpan<byte> s, CsvCellKind kind, CsvCellOptions options)
	{
		// A boolean's text is one of two strings, which needn't be made again.
		if (kind == CsvCellKind.Bool)
		{
			return BooleanValue(s) is { } value ? (value ? "TRUE" : "FALSE") : null;
		}

		Span<byte> text = stackalloc byte[MaxTextLength];

		return TryText(s, kind, options, text, out var length) ? Utf8String.Create(text.Slice(0, length)) : null;
	}

	/// <summary>
	/// Writes the text of a date, duration or boolean cell as UTF-8, when it is not the cell's stored text: the text that
	/// <see cref="Text"/> gives, without a string.
	/// </summary>
	/// <param name="s">The stored text of the cell (UTF-8).</param>
	/// <param name="kind">The kind of the cell.</param>
	/// <param name="options">The source's options.</param>
	/// <param name="destination">Receives the text (ASCII), of at least <see cref="MaxTextLength"/> bytes.</param>
	/// <param name="length">The length of the text.</param>
	/// <returns>Whether the cell has text of its own; <see langword="false"/> when its text is its stored text.</returns>
	public static bool TryText(ReadOnlySpan<byte> s, CsvCellKind kind, CsvCellOptions options, Span<byte> destination, out int length)
	{
		length = kind switch
		{
			CsvCellKind.DateNumber => DateText(s, options.Date1904, destination),
			CsvCellKind.Duration => DurationText(s, destination),
			CsvCellKind.Bool => BooleanText(s, destination),
			_ => -1,
		};

		return length >= 0;
	}

	/// <summary>
	/// Writes a number cell's text rounded to <paramref name="keep"/> significant digits, half away from zero, as UTF-8:
	/// in the stored text's notation (with an exponent when it has one, its letter, an explicit <c>+</c> and its number of
	/// digits kept), and without zeros at the end of a fraction. So to 15 digits <c>0.30000000000000004</c> is <c>0.3</c>,
	/// <c>1234567.8910000001</c> is <c>1234567.891</c> and <c>1.2345678901234568E+17</c> is <c>1.23456789012346E+17</c>.
	/// At Excel's 15 digits, a text exactly halfway rounds as its double does (<see cref="RoundCell"/>): the shortest text
	/// <c>9.615446724749845</c> is <c>9.61544672474984</c>, as Excel's <c>9.6154467247498445</c> of the same double is.
	/// </summary>
	/// <param name="s">The stored text of the cell (UTF-8).</param>
	/// <param name="keep">The significant digits to keep, at least 1.</param>
	/// <param name="destination">Receives the text (ASCII).</param>
	/// <param name="length">The length of the text.</param>
	/// <returns>
	/// Whether the number was rounded; <see langword="false"/>, and the stored text stands, for a number of
	/// <paramref name="keep"/> significant digits or fewer, for text that is not a number, for rounded text longer
	/// than <paramref name="destination"/> (which can be one byte longer than the stored text, for a carry), and for a
	/// number whose exponent would have more than 9 digits, far past every type's range.
	/// </returns>
	public static bool TryRound(ReadOnlySpan<byte> s, int keep, Span<byte> destination, out int length)
	{
		length = 0;

		// Fewer bytes than the digits to keep can't hold more digits.
		if (s.Length <= keep)
		{
			return false;
		}

		Span<byte> digits = stackalloc byte[MaxDigits];
		var number = new Number(digits);
		if (!number.Read(s) || number.Count <= keep)
		{
			return false;
		}

		RoundCell(ref number, s, keep);
		number.TrimZeros();
		var e = s.IndexOfAny((byte)'e', (byte)'E');

		return e < 0
			? TryWritePlain(ref number, destination, out length)
			: TryWriteExponent(ref number, s[e], s.Slice(e + 1), destination, out length);
	}

	/// <summary>
	/// The exception for reading an error cell as text with <see cref="CsvCellOptions.ThrowOnErrorCells"/>, such as
	/// <c>Data!B3 holds the error #N/A.</c>
	/// </summary>
	/// <param name="s">The stored text of the cell: the error.</param>
	/// <param name="hide">Whether the message leaves the error out.</param>
	/// <param name="location">Where the cell is, such as <c>Data!B3</c>, or <see langword="null"/> when that is not known.</param>
	/// <returns>The exception to throw.</returns>
	[MethodImpl(MethodImplOptions.NoInlining)]
	public static FormatException ErrorRead(ReadOnlySpan<byte> s, bool hide, string? location)
	{
		var cell = location ?? "The cell";

		return new FormatException(hide ? $"{cell} holds an error{Hidden}." : $"{cell} holds the error {Utf8String.Create(s)}.");
	}

	/// <summary>Converts a typed cell for <typeparamref name="T"/>. See <see cref="Parse{T}"/>.</summary>
	/// <typeparam name="T">The type to parse the cell as.</typeparam>
	/// <param name="s">The stored text of the cell (UTF-8).</param>
	/// <param name="kind">The kind of the cell; not text or empty.</param>
	/// <param name="options">The source's options.</param>
	/// <param name="value">The value, or the default of <typeparamref name="T"/>.</param>
	/// <returns><see cref="Failure.None"/> with the value, or why there is none.</returns>
	private static Failure Convert<T>(ReadOnlySpan<byte> s, CsvCellKind kind, CsvCellOptions options, out T value)
	{
		value = default!;
		if (typeof(T) == typeof(string))
		{
			if (kind == CsvCellKind.Error)
			{
				return options.ThrowOnErrorCells ? Failure.ErrorCell : Failure.Text;
			}

			if (Text(s, kind, options) is not { } text)
			{
				return Failure.Text;
			}

			value = Unsafe.As<string, T>(ref text);

			return Failure.None;
		}

		if (kind == CsvCellKind.Error)
		{
			return Failure.ErrorCell;
		}

		if (typeof(T) == typeof(decimal))
		{
			return ToDecimal(s, options.SignificantDigits, out Unsafe.As<T, decimal>(ref value));
		}

		if (IsInteger<T>())
		{
			var failure = ToWhole(s, options.SignificantDigits, out var negative, out var magnitude);
			if (failure != Failure.None)
			{
				return failure;
			}

			return ToInteger(negative, magnitude, out value) ? Failure.None : Failure.Overflow;
		}

		if (typeof(T) == typeof(bool))
		{
			return ToBoolean(s, kind, out Unsafe.As<T, bool>(ref value));
		}

		if (IsDateOrTime<T>())
		{
			if (kind == CsvCellKind.Bool)
			{
				return Failure.BoolCell;
			}

			if (!CsvParse.TryDouble(s, CultureInfo.InvariantCulture, out var serial))
			{
				return Failure.Text;
			}

			return ToDateOrTime(serial, options.Date1904, out value);
		}

		return Failure.Text;
	}

	/// <summary>Whether <typeparamref name="T"/> is one of the integer types that <see cref="ToInteger{T}"/> converts to.</summary>
	/// <typeparam name="T">The type.</typeparam>
	/// <returns>Whether <typeparamref name="T"/> is an integer type.</returns>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsInteger<T>() =>
		typeof(T) == typeof(int) || typeof(T) == typeof(long) || typeof(T) == typeof(short) || typeof(T) == typeof(byte) ||
		typeof(T) == typeof(sbyte) || typeof(T) == typeof(ushort) || typeof(T) == typeof(uint) || typeof(T) == typeof(ulong);

	/// <summary>Whether <typeparamref name="T"/> is one of the date and time types that <see cref="ToDateOrTime{T}"/> converts to.</summary>
	/// <typeparam name="T">The type.</typeparam>
	/// <returns>Whether <typeparamref name="T"/> is a date or time type.</returns>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static bool IsDateOrTime<T>() =>
		typeof(T) == typeof(DateTime) || typeof(T) == typeof(DateTimeOffset) || typeof(T) == typeof(TimeSpan)
#if NET
		|| typeof(T) == typeof(DateOnly) || typeof(T) == typeof(TimeOnly)
#endif
		;

	/// <summary>
	/// Converts a number cell for a <see cref="decimal"/> target, rounded to <paramref name="significantDigits"/>. Text of
	/// no more bytes than that has no more digits, and is left to the caller's exact parse, as is text that is not a number.
	/// </summary>
	/// <param name="s">The stored text of the cell.</param>
	/// <param name="significantDigits">The digits to round to, or <see langword="null"/> for none.</param>
	/// <param name="value">The value.</param>
	/// <returns><see cref="Failure.None"/>, <see cref="Failure.Text"/> or <see cref="Failure.Overflow"/>.</returns>
	private static Failure ToDecimal(ReadOnlySpan<byte> s, int? significantDigits, out decimal value)
	{
		value = 0;
		if (significantDigits is not { } keep || s.Length <= keep)
		{
			return Failure.Text;
		}

		Span<byte> digits = stackalloc byte[MaxDigits];
		var number = new Number(digits);
		if (!number.Read(s))
		{
			return Failure.Text;
		}

		RoundCell(ref number, s, keep);
		number.TrimZeros();
		if (number.Count == 0)
		{
			return Failure.None;
		}

		// decimal keeps 28 digits after the point.
		if (number.Exponent < -28)
		{
			number.Round(number.Count + number.Exponent + 28);
			number.TrimZeros();
			if (number.Count == 0)
			{
				return Failure.None;
			}
		}

		var zeros = Math.Max(number.Exponent, 0);
		if (number.Count + zeros > 29)
		{
			return Failure.Overflow;
		}

		// The digits and the zeros of a positive exponent, as a 96-bit integer, which decimal scales by its negative exponent.
		ulong low = 0;
		uint high = 0;
		for (var i = 0; i < number.Count + zeros; i++)
		{
			if (!MultiplyAdd(ref low, ref high, i < number.Count ? number.Digits[i] : 0u))
			{
				return Failure.Overflow;
			}
		}

		var scale = (byte)Math.Max(-number.Exponent, 0);
		value = new decimal((int)(uint)low, (int)(uint)(low >> 32), (int)high, number.Negative, scale);

		return Failure.None;
	}

	/// <summary>Multiplies a 96-bit integer by 10 and adds <paramref name="digit"/>.</summary>
	/// <param name="low">The low 64 bits.</param>
	/// <param name="high">The high 32 bits.</param>
	/// <param name="digit">The digit to add.</param>
	/// <returns>Whether the result fits in 96 bits.</returns>
	private static bool MultiplyAdd(ref ulong low, ref uint high, uint digit)
	{
		var lo = ((low & 0xFFFF_FFFF) * 10) + digit;
		var mid = ((low >> 32) * 10) + (lo >> 32);
		var hi = ((ulong)high * 10) + (mid >> 32);
		if (hi > uint.MaxValue)
		{
			return false;
		}

		low = (mid << 32) | (lo & 0xFFFF_FFFF);
		high = (uint)hi;

		return true;
	}

	/// <summary>
	/// Reads a number cell as a whole number for an integer target, after rounding it to
	/// <paramref name="significantDigits"/>: <c>42</c>, <c>42.0</c>, <c>1E3</c>, and <c>3.0000000000000004</c> at 15 digits.
	/// </summary>
	/// <param name="s">The stored text of the cell.</param>
	/// <param name="significantDigits">The digits to round to, or <see langword="null"/> for none.</param>
	/// <param name="negative">Whether the number is negative.</param>
	/// <param name="magnitude">The absolute value.</param>
	/// <returns>
	/// <see cref="Failure.None"/>, <see cref="Failure.NotWhole"/>, <see cref="Failure.Overflow"/> (more than
	/// <see cref="ulong"/> holds), or <see cref="Failure.Text"/> for text that is not a number.
	/// </returns>
	private static Failure ToWhole(ReadOnlySpan<byte> s, int? significantDigits, out bool negative, out ulong magnitude)
	{
		if (TryPlainInteger(s, significantDigits ?? 19, out negative, out magnitude))
		{
			return Failure.None;
		}

		Span<byte> digits = stackalloc byte[MaxDigits];
		var number = new Number(digits);
		if (!number.Read(s))
		{
			return Failure.Text;
		}

		if (significantDigits is { } keep)
		{
			RoundCell(ref number, s, keep);
		}

		number.TrimZeros();
		negative = number.Negative;
		if (number.Count == 0)
		{
			return Failure.None;
		}

		if (number.Exponent < 0 || number.Inexact)
		{
			return Failure.NotWhole;
		}

		if (number.Count + number.Exponent > 20)
		{
			return Failure.Overflow;
		}

		for (var i = 0; i < number.Count + number.Exponent; i++)
		{
			var digit = i < number.Count ? number.Digits[i] : 0u;
			if (magnitude > (ulong.MaxValue - digit) / 10)
			{
				return Failure.Overflow;
			}

			magnitude = (magnitude * 10) + digit;
		}

		return Failure.None;
	}

	/// <summary>
	/// Reads <c>[-]digits</c> of at most <paramref name="maxDigits"/> digits (and 19), which needs no rounding: the common
	/// case of an integer cell.
	/// </summary>
	/// <param name="s">The stored text of the cell.</param>
	/// <param name="maxDigits">The most digits to read.</param>
	/// <param name="negative">Whether the text starts with <c>-</c>; <see langword="false"/> when the text doesn't have the form.</param>
	/// <param name="magnitude">The absolute value; 0 when the text doesn't have the form.</param>
	/// <returns>Whether the text has that form.</returns>
	private static bool TryPlainInteger(ReadOnlySpan<byte> s, int maxDigits, out bool negative, out ulong magnitude)
	{
		negative = false;
		magnitude = 0;
		var minus = s.Length > 0 && s[0] == (byte)'-';
		var start = minus ? 1 : 0;
		var count = s.Length - start;
		if (count == 0 || count > maxDigits || count > 19)
		{
			return false;
		}

		ulong value = 0;
		for (var i = start; i < s.Length; i++)
		{
			var digit = (uint)(s[i] - '0');
			if (digit > 9)
			{
				return false;
			}

			value = (value * 10) + digit;
		}

		negative = minus;
		magnitude = value;

		return true;
	}

	/// <summary>Converts a whole number to the integer type <typeparamref name="T"/>, if it is in its range.</summary>
	/// <typeparam name="T">The integer type, one of <see cref="IsInteger{T}"/>.</typeparam>
	/// <param name="negative">Whether the number is negative.</param>
	/// <param name="magnitude">The absolute value.</param>
	/// <param name="value">The value.</param>
	/// <returns>Whether the number is in the range of <typeparamref name="T"/>.</returns>
	private static bool ToInteger<T>(bool negative, ulong magnitude, out T value)
	{
		value = default!;
		if (typeof(T) == typeof(int))
		{
			var fits = TrySigned(negative, magnitude, int.MaxValue, out var signed);
			Unsafe.As<T, int>(ref value) = (int)signed;

			return fits;
		}

		if (typeof(T) == typeof(long))
		{
			return TrySigned(negative, magnitude, long.MaxValue, out Unsafe.As<T, long>(ref value));
		}

		if (typeof(T) == typeof(short))
		{
			var fits = TrySigned(negative, magnitude, short.MaxValue, out var signed);
			Unsafe.As<T, short>(ref value) = (short)signed;

			return fits;
		}

		if (typeof(T) == typeof(sbyte))
		{
			var fits = TrySigned(negative, magnitude, sbyte.MaxValue, out var signed);
			Unsafe.As<T, sbyte>(ref value) = (sbyte)signed;

			return fits;
		}

		if (typeof(T) == typeof(byte))
		{
			var fits = TryUnsigned(negative, magnitude, byte.MaxValue);
			Unsafe.As<T, byte>(ref value) = (byte)magnitude;

			return fits;
		}

		if (typeof(T) == typeof(ushort))
		{
			var fits = TryUnsigned(negative, magnitude, ushort.MaxValue);
			Unsafe.As<T, ushort>(ref value) = (ushort)magnitude;

			return fits;
		}

		if (typeof(T) == typeof(uint))
		{
			var fits = TryUnsigned(negative, magnitude, uint.MaxValue);
			Unsafe.As<T, uint>(ref value) = (uint)magnitude;

			return fits;
		}

		var inRange = TryUnsigned(negative, magnitude, ulong.MaxValue);
		Unsafe.As<T, ulong>(ref value) = magnitude;

		return inRange;
	}

	/// <summary>A signed whole number from its sign and magnitude, if it is from <c>-max - 1</c> to <paramref name="max"/>.</summary>
	/// <param name="negative">Whether the number is negative.</param>
	/// <param name="magnitude">The absolute value.</param>
	/// <param name="max">The largest value of the type.</param>
	/// <param name="value">The number, or 0 when it is out of range.</param>
	/// <returns>Whether it is in range.</returns>
	private static bool TrySigned(bool negative, ulong magnitude, long max, out long value)
	{
		value = 0;
		if (magnitude > (ulong)max + (negative ? 1UL : 0UL))
		{
			return false;
		}

		// The magnitude of the smallest value is one more than the largest, so negate one less, then take one more away.
		value = negative ? (magnitude == 0 ? 0 : -(long)(magnitude - 1) - 1) : (long)magnitude;

		return true;
	}

	/// <summary>Whether an unsigned type up to <paramref name="max"/> holds the number: -0 is 0.</summary>
	/// <param name="negative">Whether the number is negative.</param>
	/// <param name="magnitude">The absolute value.</param>
	/// <param name="max">The largest value of the type.</param>
	/// <returns>Whether it is in range.</returns>
	private static bool TryUnsigned(bool negative, ulong magnitude, ulong max) => (!negative || magnitude == 0) && magnitude <= max;

	/// <summary>
	/// Converts a cell for a boolean target: a boolean cell is left to the caller's parse of its <c>1</c> or <c>0</c>, a
	/// number cell is true when it is 1 and false when it is 0, and dates and durations fail.
	/// </summary>
	/// <param name="s">The stored text of the cell.</param>
	/// <param name="kind">The kind of the cell.</param>
	/// <param name="value">The value.</param>
	/// <returns>Why there is no value, if there is none.</returns>
	private static Failure ToBoolean(ReadOnlySpan<byte> s, CsvCellKind kind, out bool value)
	{
		value = false;
		if (kind is CsvCellKind.DateNumber or CsvCellKind.Duration)
		{
			return Failure.DateCell;
		}

		if (kind != CsvCellKind.Number || !CsvParse.TryDouble(s, CultureInfo.InvariantCulture, out var number))
		{
			return Failure.Text;
		}

		if (number == 1)
		{
			value = true;

			return Failure.None;
		}

		return number == 0 ? Failure.None : Failure.NotBoolean;
	}

	/// <summary>Converts a serial number for a date or time target: <see cref="DateTime"/> and the others of <see cref="IsDateOrTime{T}"/>.</summary>
	/// <typeparam name="T">The target type.</typeparam>
	/// <param name="serial">The serial number: days, with the time of day as the fraction.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	/// <param name="value">The value.</param>
	/// <returns>Why there is no value, if there is none.</returns>
	private static Failure ToDateOrTime<T>(double serial, bool date1904, out T value)
	{
		value = default!;
		if (typeof(T) == typeof(TimeSpan))
		{
			if (!TryMilliseconds(serial, out var milliseconds))
			{
				return Failure.Overflow;
			}

			Unsafe.As<T, TimeSpan>(ref value) = new TimeSpan(milliseconds * TicksPerMillisecond);

			return Failure.None;
		}

#if NET
		var timeOfDay = typeof(T) == typeof(TimeOnly);
#else
		var timeOfDay = false;
#endif
		var failure = ToDateTime(serial, date1904, timeOfDay, out var date);
		if (failure != Failure.None)
		{
			return failure;
		}

		if (typeof(T) == typeof(DateTime))
		{
			Unsafe.As<T, DateTime>(ref value) = date;
		}
		else if (typeof(T) == typeof(DateTimeOffset))
		{
			Unsafe.As<T, DateTimeOffset>(ref value) = new DateTimeOffset(date, TimeSpan.Zero);
		}
#if NET
		else if (typeof(T) == typeof(DateOnly))
		{
			Unsafe.As<T, DateOnly>(ref value) = DateOnly.FromDateTime(date);
		}
		else if (typeof(T) == typeof(TimeOnly))
		{
			Unsafe.As<T, TimeOnly>(ref value) = TimeOnly.FromDateTime(date);
		}
#endif

		return Failure.None;
	}

	/// <summary>
	/// Converts a serial number to a date and time, rounded to the millisecond. In the 1900 date system, serial 1 is
	/// 1900-01-01, serials below 1 are times on 1899-12-31 (Excel's day 0), and serial 60 is a 1900-02-29 that never
	/// existed, so serial 61 is 1900-03-01. In the 1904 system, serial 0 is 1904-01-01.
	/// </summary>
	/// <param name="serial">The serial number.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	/// <param name="timeOfDay">Whether only the time of day is wanted, which serial 60 has too.</param>
	/// <param name="date">The date and time, of <see cref="DateTimeKind.Unspecified"/>.</param>
	/// <returns><see cref="Failure.None"/>, <see cref="Failure.NoDay"/> or <see cref="Failure.DateRange"/>.</returns>
	private static Failure ToDateTime(double serial, bool date1904, bool timeOfDay, out DateTime date)
	{
		date = default;
		if (!(serial >= 0 && serial < MaxSerial))
		{
			return Failure.DateRange;
		}

		var milliseconds = Milliseconds(serial);
		var day = milliseconds / MillisecondsPerDay;
		var time = milliseconds - (day * MillisecondsPerDay);
		long epoch;
		if (date1904)
		{
			epoch = Days1904Jan1;
		}
		else if (day < 60)
		{
			epoch = Days1899Dec31;
		}
		else if (day > 60)
		{
			epoch = Days1899Dec30;
		}
		else if (timeOfDay)
		{
			// Any day will do for its time.
			epoch = Days1899Dec31;
		}
		else
		{
			return Failure.NoDay;
		}

		if (epoch + day > MaxDays)
		{
			return Failure.DateRange;
		}

		date = new DateTime(((epoch + day) * TicksPerDay) + (time * TicksPerMillisecond), DateTimeKind.Unspecified);

		return Failure.None;
	}

	/// <summary>A serial number in milliseconds, rounded half away from zero, as Excel shows times and <c>DateTime.FromOADate</c> rounds them.</summary>
	/// <param name="serial">The serial number, of at most <see cref="MaxDurationDays"/> days either way.</param>
	/// <returns>The milliseconds.</returns>
	private static long Milliseconds(double serial) => (long)Math.Round(serial * MillisecondsPerDay, MidpointRounding.AwayFromZero);

	/// <summary>A number of days in milliseconds, if <see cref="TimeSpan"/> holds it.</summary>
	/// <param name="serial">The number of days.</param>
	/// <param name="milliseconds">The milliseconds.</param>
	/// <returns>Whether the days are finite and within <see cref="TimeSpan"/>'s range.</returns>
	private static bool TryMilliseconds(double serial, out long milliseconds)
	{
		milliseconds = 0;
		if (!(serial >= -MaxDurationDays && serial <= MaxDurationDays))
		{
			return false;
		}

		milliseconds = Milliseconds(serial);

		return true;
	}

	/// <summary>
	/// Writes the text of a date cell, from its value: <c>yyyy-MM-dd</c> for a whole day, <c>HH:mm:ss</c> for a serial
	/// below 1 (a time alone), else <c>yyyy-MM-ddTHH:mm:ss</c>, each with <c>.fff</c> when there are milliseconds, without
	/// trailing zeros.
	/// </summary>
	/// <param name="s">The stored text of the cell.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	/// <param name="text">Receives the text, of at least <see cref="MaxTextLength"/> bytes.</param>
	/// <returns>The length of the text, or -1 for a cell that is not a valid date: its text is the stored text.</returns>
	private static int DateText(ReadOnlySpan<byte> s, bool date1904, Span<byte> text)
	{
		if (!CsvParse.TryDouble(s, CultureInfo.InvariantCulture, out var serial) || !(serial >= 0 && serial < MaxSerial))
		{
			return -1;
		}

		var milliseconds = Milliseconds(serial);
		var day = milliseconds / MillisecondsPerDay;
		var time = milliseconds - (day * MillisecondsPerDay);
		var length = 0;
		if (day > 0)
		{
			if (!date1904 && day == 60)
			{
				// Excel's 1900-02-29, which a date target can't hold.
				Append(text, ref length, 1900, 4);
				"-02-29"u8.CopyTo(text.Slice(length));
				length += 6;
			}
			else
			{
				var epoch = date1904 ? Days1904Jan1 : day < 60 ? Days1899Dec31 : Days1899Dec30;
				if (epoch + day > MaxDays)
				{
					return -1;
				}

				var date = new DateTime((epoch + day) * TicksPerDay);
				Append(text, ref length, date.Year, 4);
				text[length++] = (byte)'-';
				Append(text, ref length, date.Month, 2);
				text[length++] = (byte)'-';
				Append(text, ref length, date.Day, 2);
			}

			if (time == 0)
			{
				return length;
			}

			text[length++] = (byte)'T';
		}

		AppendTime(text, ref length, time / MillisecondsPerHour, time % MillisecondsPerHour);

		return length;
	}

	/// <summary>
	/// Writes the text of a duration cell, as Excel's <c>[h]:mm:ss</c> shows it: hours of at least two digits, with no day
	/// part (<c>36:00:00</c>, <c>-01:30:00</c>), and <c>.fff</c> when there are milliseconds, without trailing zeros.
	/// </summary>
	/// <param name="s">The stored text of the cell.</param>
	/// <param name="text">Receives the text, of at least <see cref="MaxTextLength"/> bytes.</param>
	/// <returns>The length of the text, or -1 for a cell beyond <see cref="TimeSpan"/>'s range: its text is the stored text.</returns>
	private static int DurationText(ReadOnlySpan<byte> s, Span<byte> text)
	{
		if (!CsvParse.TryDouble(s, CultureInfo.InvariantCulture, out var serial) || !TryMilliseconds(serial, out var milliseconds))
		{
			return -1;
		}

		var length = 0;
		if (milliseconds < 0)
		{
			text[length++] = (byte)'-';
			milliseconds = -milliseconds;
		}

		AppendTime(text, ref length, milliseconds / MillisecondsPerHour, milliseconds % MillisecondsPerHour);

		return length;
	}

	/// <summary>Appends <c>HH:mm:ss</c> and the milliseconds, if any, as <c>.fff</c> without trailing zeros.</summary>
	/// <param name="text">The text.</param>
	/// <param name="length">The length of the text so far.</param>
	/// <param name="hours">The hours: at least two digits.</param>
	/// <param name="rest">The milliseconds within the hour.</param>
	private static void AppendTime(Span<byte> text, ref int length, long hours, long rest)
	{
		Append(text, ref length, hours, 2);
		text[length++] = (byte)':';
		Append(text, ref length, rest / 60_000, 2);
		text[length++] = (byte)':';
		Append(text, ref length, rest / 1000 % 60, 2);
		var fraction = (int)(rest % 1000);
		if (fraction == 0)
		{
			return;
		}

		text[length++] = (byte)'.';
		text[length++] = (byte)('0' + (fraction / 100));
		if (fraction % 100 != 0)
		{
			text[length++] = (byte)('0' + (fraction / 10 % 10));
			if (fraction % 10 != 0)
			{
				text[length++] = (byte)('0' + (fraction % 10));
			}
		}
	}

	/// <summary>Appends a non-negative number in at least <paramref name="width"/> digits, with leading zeros.</summary>
	/// <param name="text">The text.</param>
	/// <param name="length">The length of the text so far.</param>
	/// <param name="number">The number.</param>
	/// <param name="width">The fewest digits.</param>
	private static void Append(Span<byte> text, ref int length, long number, int width)
	{
		var digits = Math.Max(Digits(number), width);
		for (var i = length + digits - 1; i >= length; i--)
		{
			text[i] = (byte)('0' + (number % 10));
			number /= 10;
		}

		length += digits;
	}

	/// <summary>The number of decimal digits of a non-negative number.</summary>
	/// <param name="number">The number.</param>
	/// <returns>The digits it takes, 1 for 0.</returns>
	private static int Digits(long number)
	{
		var digits = 1;
		for (var rest = number / 10; rest > 0; rest /= 10)
		{
			digits++;
		}

		return digits;
	}

	/// <summary>Writes the text of a boolean cell: <c>TRUE</c> or <c>FALSE</c>.</summary>
	/// <param name="s">The stored text of the cell, <c>1</c> or <c>0</c>.</param>
	/// <param name="text">Receives the text, of at least <see cref="MaxTextLength"/> bytes.</param>
	/// <returns>The length of the text, or -1 when the stored text is not a boolean: its text is the stored text.</returns>
	private static int BooleanText(ReadOnlySpan<byte> s, Span<byte> text)
	{
		if (BooleanValue(s) is not { } value)
		{
			return -1;
		}

		var word = value ? "TRUE"u8 : "FALSE"u8;
		word.CopyTo(text);

		return word.Length;
	}

	/// <summary>The value of a boolean cell's stored text.</summary>
	/// <param name="s">The stored text of the cell, <c>1</c> or <c>0</c>.</param>
	/// <returns>The value, or <see langword="null"/> when the stored text is not a boolean.</returns>
	private static bool? BooleanValue(ReadOnlySpan<byte> s)
	{
		if (s.Length == 1 && s[0] is (byte)'0' or (byte)'1')
		{
			return s[0] == (byte)'1';
		}

		return CsvParse.TryBoolean(s, out var value) ? value : null;
	}

	/// <summary>
	/// Writes a rounded number without an exponent: its digits, with the point where its exponent puts it, or zeros after
	/// them for a whole number.
	/// </summary>
	/// <param name="number">The number, rounded, without trailing zeros, and not zero.</param>
	/// <param name="destination">Receives the text.</param>
	/// <param name="length">The length of the text.</param>
	/// <returns>Whether the text fits <paramref name="destination"/>.</returns>
	private static bool TryWritePlain(ref Number number, Span<byte> destination, out int length)
	{
		length = 0;
		var count = number.Count;
		var exponent = number.Exponent;

		// The places before the point: all the digits and some zeros, some of the digits, or none (0.000ddd).
		var point = count + exponent;
		var needed = (number.Negative ? 1 : 0) + (exponent >= 0 ? point : point > 0 ? count + 1 : 2 - point + count);
		if (needed > destination.Length)
		{
			return false;
		}

		if (number.Negative)
		{
			destination[length++] = (byte)'-';
		}

		if (point <= 0)
		{
			destination[length++] = (byte)'0';
			destination[length++] = (byte)'.';
			for (var i = point; i < 0; i++)
			{
				destination[length++] = (byte)'0';
			}
		}

		for (var i = 0; i < count; i++)
		{
			if (i == point && point > 0)
			{
				destination[length++] = (byte)'.';
			}

			destination[length++] = (byte)('0' + number.Digits[i]);
		}

		for (var i = count; i < point; i++)
		{
			destination[length++] = (byte)'0';
		}

		return true;
	}

	/// <summary>
	/// Writes a rounded number with an exponent, in the stored text's form: one digit before the point, then the stored
	/// exponent's letter, a <c>+</c> for an exponent of 0 or more when the stored one had it, and, when the stored one was
	/// padded with zeros (<c>E-05</c>, <c>E+020</c>), at least as many digits as it.
	/// </summary>
	/// <param name="number">The number, rounded, without trailing zeros, and not zero.</param>
	/// <param name="letter">The stored exponent's letter, <c>E</c> or <c>e</c>.</param>
	/// <param name="stored">The stored exponent after its letter, such as <c>+17</c> or <c>-05</c>.</param>
	/// <param name="destination">Receives the text.</param>
	/// <param name="length">The length of the text.</param>
	/// <returns>
	/// Whether the text fits <paramref name="destination"/> and its exponent has at most <see cref="MaxExponentDigits"/>
	/// digits.
	/// </returns>
	private static bool TryWriteExponent(ref Number number, byte letter, ReadOnlySpan<byte> stored, Span<byte> destination, out int length)
	{
		length = 0;
		var count = number.Count;
		var exponent = number.Exponent + count - 1;
		var digits = Digits(Math.Abs((long)exponent));

		// Past every type's range, where Number reads a number as at MaxExponent: the stored text stands.
		if (digits > MaxExponentDigits)
		{
			return false;
		}

		var signed = stored.Length > 0 && stored[0] is (byte)'+' or (byte)'-';
		var plus = signed && stored[0] == (byte)'+';
		var storedDigits = stored.Slice(signed ? 1 : 0);
		var padded = storedDigits.Length > 1 && storedDigits[0] == (byte)'0';
		var width = Math.Max(digits, padded ? storedDigits.Length : 1);
		var needed = (number.Negative ? 1 : 0) + count + (count > 1 ? 1 : 0) + 1 + (exponent < 0 || plus ? 1 : 0) + width;
		if (needed > destination.Length)
		{
			return false;
		}

		if (number.Negative)
		{
			destination[length++] = (byte)'-';
		}

		destination[length++] = (byte)('0' + number.Digits[0]);
		if (count > 1)
		{
			destination[length++] = (byte)'.';
			for (var i = 1; i < count; i++)
			{
				destination[length++] = (byte)('0' + number.Digits[i]);
			}
		}

		destination[length++] = letter;
		if (exponent < 0)
		{
			destination[length++] = (byte)'-';
		}
		else if (plus)
		{
			destination[length++] = (byte)'+';
		}

		Append(destination, ref length, Math.Abs((long)exponent), width);

		return true;
	}

	/// <summary>The exception for a failed conversion.</summary>
	/// <param name="failure">Why the conversion failed.</param>
	/// <param name="s">The stored text of the cell.</param>
	/// <param name="kind">The kind of the cell.</param>
	/// <param name="type">The target type.</param>
	/// <param name="hide">Whether the message leaves the value out.</param>
	/// <param name="options">The source's options, for the date system.</param>
	/// <returns>The exception to throw.</returns>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static Exception Exception(Failure failure, ReadOnlySpan<byte> s, CsvCellKind kind, Type type, bool hide, CsvCellOptions options)
	{
		var name = type.Name;
		var text = hide ? "" : Utf8String.Create(s);
		switch (failure)
		{
			case Failure.ErrorCell when type == typeof(string):
				return ErrorRead(s, hide, null);
			case Failure.ErrorCell:
				return new FormatException(hide
					? $"The cell holds an error, so it is not a valid {name}{Hidden}."
					: $"The cell holds the error {text}, so it is not a valid {name}.");
			case Failure.NotWhole:
				return new FormatException(hide
					? $"The cell is not a whole number, so it is not a valid {name}{Hidden}."
					: $"'{text}' is not a whole number, so it is not a valid {name}.");
			case Failure.Overflow:
				return hide ? CsvParse.Hidden(new OverflowException(), name) : new OverflowException($"'{text}' is outside the range of {name}.");
			case Failure.NotBoolean:
				return new FormatException(hide
					? $"The cell is not a valid boolean: a number cell is true when it is 1 and false when it is 0{Hidden}."
					: $"'{text}' is not a valid boolean: a number cell is true when it is 1 and false when it is 0.");
			case Failure.NoDay:
				return new FormatException(hide
					? $"The cell is not a valid {name}: its serial is a day that doesn't exist in Excel's 1900 date system{Hidden}."
					: $"'{text}' is 1900-02-29 in Excel's 1900 date system, a day that doesn't exist, so it is not a valid {name}.");
			case Failure.DateRange:
				var range = options.Date1904
					? "from 0 to 2957003.99999999 (9999-12-31) in the 1904 date system"
					: "from 0 to 2958465.99999999 (9999-12-31)";

				return new FormatException(hide
					? $"The cell is not a valid {name}: Excel's dates are serials {range}{Hidden}."
					: $"'{text}' is not a valid {name}: Excel's dates are serials {range}.");
			case Failure.DateCell:
				return new FormatException($"The cell is a {(kind == CsvCellKind.Duration ? "duration" : "date")}, so it is not a valid {name}.");
			default:
				return new FormatException($"The cell is a boolean, so it is not a valid {name}.");
		}
	}

	/// <summary>
	/// Rounds a number cell's digits to <paramref name="keep"/> significant digits, half away from zero by its text, as
	/// <see cref="Number.Round"/> does; but at Excel's 15 digits a text exactly halfway (the digits past the 15th a 5 and
	/// zeros) rounds as the double it holds does (<see cref="RoundsHalfUp"/>). So a number rounds once, from its double's
	/// exact value, whatever text holds it: an <c>.xlsb</c>'s and an <c>.xls</c>'s shortest text, which can be the halfway
	/// point that its double lies above or below, and an <c>.xlsx</c>'s 17 digits.
	/// </summary>
	/// <param name="number">The digits read from the text, more than <paramref name="keep"/> of them or not.</param>
	/// <param name="s">The text they were read from.</param>
	/// <param name="keep">The significant digits to keep, at least 1.</param>
	/// <remarks>
	/// The text's other digits round as the double does: a double's shortest text, and a correctly rounded text of 17
	/// digits, rounded at the 16th digit or before, lie on the same side of each halfway point as the double, but for a text
	/// that is the point itself. So only that text asks the double: a shortest text of 16 digits ending in 5, about one
	/// double of full precision in twenty, and a 17-digit text ending in 50, about one in a hundred. Any other number costs
	/// this method one test of its digit at <paramref name="keep"/>, and one in ten, whose digit there is a 5, one call to
	/// see the digits after it. At other counts than 15, which Excel doesn't round to, the text's rule stands; so it does
	/// for a text whose digits past the 16th aren't all 0, whose side of the half they tell (for a double's 17 digits, the
	/// double's side). For a text not taken from its double that can differ from Excel: <c>7.6760829033465651</c> rounds up
	/// by its digits, where Excel, reading the double whose 17 digits are <c>7.6760829033465647</c>, shows
	/// <c>7.67608290334656</c>.
	/// </remarks>
	[MethodImpl(MethodImplOptions.AggressiveInlining)]
	private static void RoundCell(ref Number number, ReadOnlySpan<byte> s, int keep)
	{
		if (keep == ExcelDigits && keep < number.Count && number.Digits[keep] == 5 && !RoundsHalfUp(ref number, s))
		{
			number.Truncate(keep);

			return;
		}

		number.Round(keep);
	}

	/// <summary>
	/// Whether a number whose 16th significant digit is a 5 rounds up to Excel's 15 digits as the double its text holds
	/// does: up when a digit past the 5 isn't 0, as the text says; when the digits are exactly halfway, up only when the
	/// double's exact value is above the half (<see cref="ExactDecimal.Compare(double, ulong, int)"/>), and a double that
	/// is exactly the half down, toward zero, as Excel takes a double to 15 digits (CsvHelper.Excel's displayed text,
	/// <c>Digits.Of</c>). A text past a double's range, which no double holds, keeps the text's rule: up. For 15 digits
	/// only: the half, 16 digits, is a <see cref="ulong"/>.
	/// </summary>
	/// <param name="number">The digits read from the text, more than 15 of them, the 16th a 5.</param>
	/// <param name="s">The text they were read from.</param>
	/// <returns>Whether the digits round up.</returns>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static bool RoundsHalfUp(ref Number number, ReadOnlySpan<byte> s)
	{
		if (number.Inexact)
		{
			return true;
		}

		for (var i = ExcelDigits + 1; i < number.Count; i++)
		{
			if (number.Digits[i] != 0)
			{
				return true;
			}
		}

		if (!CsvParse.TryDouble(s, CultureInfo.InvariantCulture, out var value))
		{
			return true;
		}

		var magnitude = Math.Abs(value);
		if (!(magnitude > 0) || double.IsInfinity(magnitude))
		{
			return true;
		}

		// The half: the kept digits and the 5, as an integer of 16 digits, and the power of ten of the 5, which the digit
		// reader and the double parser read alike; a decimal far from its double compares by its size.
		var half = 0UL;
		for (var i = 0; i <= ExcelDigits; i++)
		{
			half = (half * 10) + number.Digits[i];
		}

		return ExactDecimal.Compare(magnitude, half, number.Exponent + number.Count - 1 - ExcelDigits) > 0;
	}

	/// <summary>
	/// The significant digits of a number in invariant form (<c>-1.5E-05</c>): the number is
	/// <c>Digits[0..Count)</c> times <c>10^Exponent</c>, with no leading zeros, and is negative when <see cref="Negative"/> is set.
	/// </summary>
	private ref struct Number
	{
		/// <summary>Creates a number of no digits that keeps up to <c>digits.Length</c> of them.</summary>
		/// <param name="digits">Room for the digits.</param>
		public Number(Span<byte> digits)
		{
			Digits = digits;
			Count = 0;
			Exponent = 0;
			Negative = false;
			Inexact = false;
		}

		/// <summary>The digits, 0 to 9, most significant first.</summary>
		public Span<byte> Digits { get; }

		/// <summary>The number of digits.</summary>
		public int Count { get; private set; }

		/// <summary>The power of ten of the last digit.</summary>
		public int Exponent { get; private set; }

		/// <summary>Whether the number is negative.</summary>
		public bool Negative { get; private set; }

		/// <summary>Whether digits past the room for them that were not zero were dropped, so the digits are less than the number.</summary>
		public bool Inexact { get; private set; }

		/// <summary>
		/// Reads <c>[+-]digits[.digits][(e|E)[+-]digits]</c>, with at least one digit before the exponent: the grammar of
		/// the double parser, <see cref="FastFloat"/>. The power of ten is exact, its digits' offset and its exponent's
		/// digits however many there are (<c>0.</c>, a million zeros and <c>1E+1000004</c> is 1000), up to <see cref="MaxExponent"/> either
		/// way; a number past it, far beyond every type's range, reads as at it.
		/// </summary>
		/// <param name="s">The text.</param>
		/// <returns>Whether all of <paramref name="s"/> has that form.</returns>
		public bool Read(ReadOnlySpan<byte> s)
		{
			var i = 0;
			if (s.Length > 0 && s[0] is (byte)'-' or (byte)'+')
			{
				Negative = s[0] == (byte)'-';
				i++;
			}

			var any = false;
			for (; i < s.Length && IsDigit(s[i]); i++)
			{
				any = true;
				Add(s[i] - '0', fraction: false);
			}

			if (i < s.Length && s[i] == (byte)'.')
			{
				for (i++; i < s.Length && IsDigit(s[i]); i++)
				{
					any = true;
					Add(s[i] - '0', fraction: true);
				}
			}

			if (!any)
			{
				return false;
			}

			if (i < s.Length && (s[i] | 0x20) == 'e')
			{
				i++;
				var negative = false;
				if (i < s.Length && s[i] is (byte)'-' or (byte)'+')
				{
					negative = s[i] == (byte)'-';
					i++;
				}

				var start = i;
				var exponent = 0L;
				for (; i < s.Length && IsDigit(s[i]); i++)
				{
					// Saturates where no digits' offset can bring it back: more digits change nothing.
					if (exponent < SaturatedExponent)
					{
						exponent = (exponent * 10) + (s[i] - '0');
					}
				}

				if (i == start)
				{
					return false;
				}

				// The digits' offset is exact (a span's length bounds it), and so is their sum up to MaxExponent.
				var total = Exponent + (negative ? -exponent : exponent);
				Exponent = total > MaxExponent ? MaxExponent : total < -MaxExponent ? -MaxExponent : (int)total;
			}

			return i == s.Length;
		}

		/// <summary>
		/// Rounds to <paramref name="keep"/> significant digits, half away from zero; to 0 when <paramref name="keep"/> is
		/// negative (the number is below half of the place it would round at).
		/// </summary>
		/// <param name="keep">The digits to keep.</param>
		public void Round(int keep)
		{
			if (Count <= keep)
			{
				return;
			}

			Inexact = false;
			if (keep < 0)
			{
				Count = 0;
				Exponent = 0;

				return;
			}

			var up = Digits[keep] >= 5;
			Exponent += Count - keep;
			Count = keep;
			if (!up)
			{
				return;
			}

			var i = Count - 1;
			while (i >= 0 && Digits[i] == 9)
			{
				Digits[i] = 0;
				i--;
			}

			if (i >= 0)
			{
				Digits[i]++;

				return;
			}

			// All nines (or no digits): one more place.
			Digits[0] = 1;
			Exponent += Count;
			Count = 1;
		}

		/// <summary>Keeps <paramref name="keep"/> significant digits and drops the rest: rounds them down, toward zero.</summary>
		/// <param name="keep">The digits to keep, from 0 to <see cref="Count"/>.</param>
		public void Truncate(int keep)
		{
			Inexact = false;
			Exponent += Count - keep;
			Count = keep;
		}

		/// <summary>Moves trailing zeros into the exponent.</summary>
		public void TrimZeros()
		{
			while (Count > 0 && Digits[Count - 1] == 0)
			{
				Count--;
				Exponent++;
			}

			if (Count == 0)
			{
				Exponent = 0;
			}
		}

		private static bool IsDigit(byte c) => (uint)(c - '0') <= 9;

		/// <summary>Adds a digit: leading zeros only move the point, and digits past the room for them only the exponent.</summary>
		/// <param name="digit">The digit.</param>
		/// <param name="fraction">Whether the digit is after the point.</param>
		private void Add(int digit, bool fraction)
		{
			if (Count == 0 && digit == 0)
			{
				if (fraction)
				{
					Exponent--;
				}

				return;
			}

			if (Count < Digits.Length)
			{
				Digits[Count++] = (byte)digit;
				if (fraction)
				{
					Exponent--;
				}

				return;
			}

			if (!fraction)
			{
				Exponent++;
			}

			if (digit != 0)
			{
				Inexact = true;
			}
		}
	}
}
