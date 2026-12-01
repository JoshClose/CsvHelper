using System;
using System.Globalization;

namespace CsvHelper.Excel;

/// <summary>
/// A formula's number as Excel writes it in an <c>.xlsx</c>, as UTF-8: <see cref="FormulaConstants.Number"/>'s rule (Phase
/// 10's "Checked on 2026-11-20", item 7), written into a span. The value is rounded to 15 significant digits, written
/// plainly when that takes at most 21 characters, its sign not counted, else as <c>d.ddd</c>, <c>E</c>, the exponent's sign
/// and at least two digits.
/// </summary>
/// <remarks>
/// The digits come from .NET's <c>E14</c> format, as <see cref="FormulaConstants.Number"/>'s do, so that the two give the
/// same text on every target; the tests compare them. On .NET and netstandard2.1 the format writes into a span; on the .NET
/// Framework and netstandard2.0 builds, whose <see cref="double"/> has no span formatting, each number makes one string.
/// </remarks>
internal static class FormulaNumber
{
	/// <summary>The most bytes a number's text takes: a sign and 21 characters, or a sign and <c>d.ddddddddddddddE-ddd</c>.</summary>
	public const int MaxLength = 24;

	/// <summary>The most characters a number takes written plainly, its sign not counted, before Excel writes it with an exponent.</summary>
	private const int MaxPlain = 21;

	/// <summary>The significant digits a formula's number keeps.</summary>
	private const int Digits = 15;

	/// <summary>Writes a number as a formula's text.</summary>
	/// <param name="value">The number.</param>
	/// <param name="destination">Where the text goes: at least <see cref="MaxLength"/> bytes.</param>
	/// <param name="written">The bytes written.</param>
	/// <returns>Whether the number has a text: a NaN or an infinity, which no formula holds, has none.</returns>
	public static bool TryFormat(double value, Span<byte> destination, out int written)
	{
		written = 0;
		if (double.IsNaN(value) || double.IsInfinity(value))
		{
			return false;
		}

		if (value == 0)
		{
			destination[written++] = (byte)'0';

			return true;
		}

		// d.ddddddddddddddE+ddd: the 15 digits, rounded, and the exponent.
		Span<char> scientific = stackalloc char[32];
#if NET || NETSTANDARD2_1
		Math.Abs(value).TryFormat(scientific, out var length, "E14", CultureInfo.InvariantCulture);
#else
		var formatted = Math.Abs(value).ToString("E14", CultureInfo.InvariantCulture);
		formatted.AsSpan().CopyTo(scientific);
		var length = formatted.Length;
#endif
		var exponentAt = scientific.Slice(0, length).IndexOf('E');
		Span<byte> digits = stackalloc byte[Digits];
		var count = 0;
		digits[count++] = (byte)scientific[0];
		for (var i = 2; i < exponentAt; i++)
		{
			digits[count++] = (byte)scientific[i];
		}

		while (count > 1 && digits[count - 1] == '0')
		{
			count--;
		}

		var exponent = 0;
		for (var i = exponentAt + 2; i < length; i++)
		{
			exponent = (exponent * 10) + (scientific[i] - '0');
		}

		if (scientific[exponentAt + 1] == '-')
		{
			exponent = -exponent;
		}

		if (value < 0)
		{
			destination[written++] = (byte)'-';
		}

		var plain = exponent >= 0 ? Math.Max(count, exponent + 1) + (count > exponent + 1 ? 1 : 0) : 2 + (-exponent - 1) + count;
		if (plain <= MaxPlain)
		{
			WritePlain(digits.Slice(0, count), exponent, destination, ref written);

			return true;
		}

		destination[written++] = digits[0];
		if (count > 1)
		{
			destination[written++] = (byte)'.';
			digits.Slice(1, count - 1).CopyTo(destination.Slice(written));
			written += count - 1;
		}

		destination[written++] = (byte)'E';
		destination[written++] = exponent < 0 ? (byte)'-' : (byte)'+';
		var magnitude = Math.Abs(exponent);
		if (magnitude >= 100)
		{
			destination[written++] = (byte)('0' + (magnitude / 100));
		}

		destination[written++] = (byte)('0' + (magnitude / 10 % 10));
		destination[written++] = (byte)('0' + (magnitude % 10));

		return true;
	}

	/// <summary>Writes a number's digits plainly: the integer part, then a point and the fraction when there is one.</summary>
	/// <param name="digits">The significant digits, without trailing zeros.</param>
	/// <param name="exponent">The power of ten of the first digit.</param>
	/// <param name="destination">Where the text goes.</param>
	/// <param name="written">The bytes written so far, and on return after the number.</param>
	private static void WritePlain(ReadOnlySpan<byte> digits, int exponent, Span<byte> destination, ref int written)
	{
		if (exponent < 0)
		{
			destination[written++] = (byte)'0';
			destination[written++] = (byte)'.';
			for (var i = 0; i < -exponent - 1; i++)
			{
				destination[written++] = (byte)'0';
			}

			digits.CopyTo(destination.Slice(written));
			written += digits.Length;

			return;
		}

		if (digits.Length <= exponent + 1)
		{
			digits.CopyTo(destination.Slice(written));
			written += digits.Length;
			for (var i = digits.Length; i < exponent + 1; i++)
			{
				destination[written++] = (byte)'0';
			}

			return;
		}

		digits.Slice(0, exponent + 1).CopyTo(destination.Slice(written));
		written += exponent + 1;
		destination[written++] = (byte)'.';
		digits.Slice(exponent + 1).CopyTo(destination.Slice(written));
		written += digits.Length - exponent - 1;
	}
}
