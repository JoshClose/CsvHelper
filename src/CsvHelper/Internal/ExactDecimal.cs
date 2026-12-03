using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace CsvHelper;

/// <summary>
/// A double compared with a decimal exactly, in integers on the stack: for the one case where a number's 15 significant
/// digits can't be taken from its shortest digits or its text, a text exactly halfway between two 15-digit numbers, where
/// the double's exact binary value decides. CsvHelper.Excel's displayed text (<c>Digits</c>) and the rounding of a number
/// cell to Excel's 15 digits (<see cref="CsvCells"/>) both take it, so that the two round alike.
/// </summary>
internal static class ExactDecimal
{
	/// <summary>
	/// The 32-bit words of the integers the exact comparison multiplies: 1,280 bits, past the 853 it needs once the two
	/// numbers are within a few bits of each other and the decimal's power of ten is from -343 to 308.
	/// </summary>
	private const int Words = 40;

	/// <summary>5^13, the largest power of five in 32 bits.</summary>
	private const uint FivePower13 = 1_220_703_125;

	/// <summary>The decimal's smallest power of ten above every double: <c>10^309</c> is past <see cref="double.MaxValue"/>.</summary>
	private const int AboveDoubles = 309;

	/// <summary>
	/// The decimal's largest power of ten below every positive double: a significand below 2^64 times <c>10^-344</c> is
	/// below 1.9E-325, and the smallest double is 4.9E-324.
	/// </summary>
	private const int BelowDoubles = -344;

	/// <summary>
	/// <c>log2(10)</c> in units of 2^-19, which gives <c>floor(k × log2(10))</c> as <c>(k × 1,741,647) &gt;&gt; 19</c> for
	/// every <c>k</c> from -1,233 to 1,233.
	/// </summary>
	private const int Log2Of10 = 1_741_647;

	/// <summary>
	/// Compares a double with a decimal, exactly: <c>c × 2^e</c> against <c>m × 10^k</c>. Two numbers more than a bit or so
	/// apart compare by their sizes; nearer ones in integers on the stack.
	/// </summary>
	/// <param name="value">The double, positive and finite.</param>
	/// <param name="decimalSignificand">The decimal's significand, more than 0.</param>
	/// <param name="decimalExponent">The decimal's power of ten, of its last digit: any, however far from the double's.</param>
	/// <returns>Less than 0, 0 or more than 0, as the double is less than the decimal, equal to it or greater.</returns>
	/// <remarks>
	/// Its words aren't cleared first: each is written before it is read, as when it was CsvHelper.Excel's, whose module
	/// skips clearing locals.
	/// </remarks>
	[SkipLocalsInit]
	public static int Compare(double value, ulong decimalSignificand, int decimalExponent)
	{
		var bits = (ulong)BitConverter.DoubleToInt64Bits(value);
		var biased = (int)(bits >> 52) & 0x7FF;
		var fraction = bits & 0x000F_FFFF_FFFF_FFFFUL;
		var binarySignificand = biased == 0 ? fraction : fraction | (1UL << 52);
		var binaryExponent = (biased == 0 ? 1 : biased) - 1075;

		// A decimal past every double either way, then one more than a bit or so from this double, compares by its size;
		// this keeps the integers below within their words whatever the decimal's power of ten. The double is from
		// 2^(b - 1) and below 2^b; the decimal from 2^(d - 1) and below 2^(d + 1), as 10^k is from 2^floor(k × log2(10)).
		if (decimalExponent >= AboveDoubles)
		{
			return -1;
		}

		if (decimalExponent <= BelowDoubles)
		{
			return 1;
		}

		var binaryLength = binaryExponent + 64 - BitOperations.LeadingZeroCount(binarySignificand);
		var decimalLength = 64 - BitOperations.LeadingZeroCount(decimalSignificand) + ((decimalExponent * Log2Of10) >> 19);
		if (binaryLength < decimalLength)
		{
			return -1;
		}

		if (binaryLength > decimalLength + 1)
		{
			return 1;
		}

		// c × 2^e against m × 5^k × 2^k: the power of five goes to the side whose exponent is positive, then the smaller
		// power of two is taken from both.
		Span<uint> left = stackalloc uint[Words];
		Span<uint> right = stackalloc uint[Words];
		var leftLength = Set(left, binarySignificand);
		var rightLength = Set(right, decimalSignificand);
		if (decimalExponent >= 0)
		{
			rightLength = MultiplyByPowerOfFive(right, rightLength, decimalExponent);
		}
		else
		{
			leftLength = MultiplyByPowerOfFive(left, leftLength, -decimalExponent);
		}

		if (binaryExponent > decimalExponent)
		{
			leftLength = ShiftLeft(left, leftLength, binaryExponent - decimalExponent);
		}
		else if (decimalExponent > binaryExponent)
		{
			rightLength = ShiftLeft(right, rightLength, decimalExponent - binaryExponent);
		}

		return Compare(left, leftLength, right, rightLength);
	}

	/// <summary>Sets an integer of words to a <see cref="ulong"/>.</summary>
	/// <param name="words">The words, least significant first.</param>
	/// <param name="value">The value.</param>
	/// <returns>How many words it takes: 0 for zero.</returns>
	private static int Set(Span<uint> words, ulong value)
	{
		words[0] = (uint)value;
		words[1] = (uint)(value >> 32);

		return words[1] != 0 ? 2 : words[0] != 0 ? 1 : 0;
	}

	/// <summary>Multiplies an integer of words by a power of five.</summary>
	/// <param name="words">The words, least significant first.</param>
	/// <param name="length">How many words it takes.</param>
	/// <param name="power">The power, 0 or more.</param>
	/// <returns>How many words the product takes.</returns>
	private static int MultiplyByPowerOfFive(Span<uint> words, int length, int power)
	{
		for (; power >= 13; power -= 13)
		{
			length = Multiply(words, length, FivePower13);
		}

		var factor = 1u;
		for (; power > 0; power--)
		{
			factor *= 5;
		}

		return Multiply(words, length, factor);
	}

	/// <summary>Multiplies an integer of words by a word.</summary>
	/// <param name="words">The words, least significant first.</param>
	/// <param name="length">How many words it takes.</param>
	/// <param name="factor">The factor.</param>
	/// <returns>How many words the product takes.</returns>
	private static int Multiply(Span<uint> words, int length, uint factor)
	{
		var carry = 0UL;
		for (var i = 0; i < length; i++)
		{
			var product = ((ulong)words[i] * factor) + carry;
			words[i] = (uint)product;
			carry = product >> 32;
		}

		if (carry != 0)
		{
			words[length++] = (uint)carry;
		}

		return length;
	}

	/// <summary>Shifts an integer of words left by some bits.</summary>
	/// <param name="words">The words, least significant first.</param>
	/// <param name="length">How many words it takes.</param>
	/// <param name="bits">The bits, 1 or more.</param>
	/// <returns>How many words the result takes.</returns>
	private static int ShiftLeft(Span<uint> words, int length, int bits)
	{
		if (length == 0)
		{
			return 0;
		}

		var whole = bits / 32;
		var part = bits % 32;
		if (part == 0)
		{
			for (var i = length - 1; i >= 0; i--)
			{
				words[i + whole] = words[i];
			}
		}
		else
		{
			words[length + whole] = words[length - 1] >> (32 - part);
			for (var i = length - 1; i > 0; i--)
			{
				words[i + whole] = (words[i] << part) | (words[i - 1] >> (32 - part));
			}

			words[whole] = words[0] << part;
			length++;
		}

		words.Slice(0, whole).Clear();
		length += whole;
		while (length > 0 && words[length - 1] == 0)
		{
			length--;
		}

		return length;
	}

	/// <summary>Compares two integers of words.</summary>
	/// <param name="left">The first, least significant word first.</param>
	/// <param name="leftLength">How many words it takes, without leading zeros.</param>
	/// <param name="right">The second.</param>
	/// <param name="rightLength">How many words it takes, without leading zeros.</param>
	/// <returns>Less than 0, 0 or more than 0, as the first is less, equal or greater.</returns>
	private static int Compare(ReadOnlySpan<uint> left, int leftLength, ReadOnlySpan<uint> right, int rightLength)
	{
		if (leftLength != rightLength)
		{
			return leftLength - rightLength;
		}

		for (var i = leftLength - 1; i >= 0; i--)
		{
			if (left[i] != right[i])
			{
				return left[i] < right[i] ? -1 : 1;
			}
		}

		return 0;
	}
}
