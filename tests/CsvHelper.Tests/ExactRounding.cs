using System.Globalization;
using System.Numerics;

namespace CsvHelper.Tests;

/// <summary>
/// A double rounded to significant digits from its exact binary value, with <see cref="BigInteger"/>: the reference the
/// conversions' rounding is checked against, which shares no code with them. And the random doubles and the halfway
/// texts that core's and the Excel suite's rounding tests share.
/// </summary>
internal static class ExactRounding
{
	/// <summary>The smallest normal double.</summary>
	public const double MinNormal = 2.2250738585072014E-308;

	/// <summary>Whether a number's text has 16 significant digits, the last a 5: halfway at the 15th digit.</summary>
	/// <param name="text">The text.</param>
	/// <returns>Whether it is.</returns>
	public static bool IsHalfway(string text)
	{
		var mantissa = text.Split('E', 'e')[0].TrimStart('-', '+').Replace(".", "").TrimStart('0').TrimEnd('0');

		return mantissa.Length == 16 && mantissa[15] == '5';
	}

	/// <summary>
	/// A double of any finite magnitude from random bits: NaN, the infinities and the subnormals left out. A subnormal reads
	/// as its stored value (the user's choice of 2026-12-01), whose shortest text, of fewer digits than its exact value
	/// needs, needn't be its 15 nearest digits; only one halfway at the 15th digit rounds as its double does.
	/// </summary>
	/// <param name="random">The random numbers.</param>
	/// <returns>The double.</returns>
	public static double RandomDouble(Random random)
	{
		var bytes = new byte[8];
		while (true)
		{
			random.NextBytes(bytes);
			var value = BitConverter.ToDouble(bytes, 0);
			if (!double.IsNaN(value) && !double.IsInfinity(value) && (value == 0 || Math.Abs(value) >= MinNormal))
			{
				return value;
			}
		}
	}

	/// <summary>A double from 1 to 10, of any first digit, times a power of ten from <paramref name="low"/> to <paramref name="high"/>.</summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="low">The least power of ten.</param>
	/// <param name="high">The greatest.</param>
	/// <returns>The double, positive.</returns>
	public static double RandomScaled(Random random, int low, int high) => ((random.NextDouble() * 9) + 1) * Math.Pow(10, random.Next(low, high + 1));

	/// <summary>
	/// A double whose shortest text has 16 digits, the last a 5: one in three from <see cref="RandomDouble"/>'s, the others
	/// from <see cref="RandomScaled"/>'s from 1E-20 to 1E+21, of either sign.
	/// </summary>
	/// <param name="random">The random numbers.</param>
	/// <param name="shortest">Core's shortest round-trip text of a double, as the binary formats' readers write it.</param>
	/// <returns>The double.</returns>
	public static double RandomHalfway(Random random, Func<double, string> shortest)
	{
		while (true)
		{
			var value = random.Next(3) == 0 ? RandomDouble(random) : RandomScaled(random, -20, 20) * (random.Next(2) == 0 ? 1 : -1);
			if (IsHalfway(shortest(value)))
			{
				return value;
			}
		}
	}

	/// <summary>Compares a double with a decimal exactly: the reference for core's <c>ExactDecimal.Compare</c>.</summary>
	/// <param name="value">The double, positive and finite.</param>
	/// <param name="significand">The decimal's significand.</param>
	/// <param name="exponent">The decimal's power of ten, of its last digit, from about -1,000 to 1,000.</param>
	/// <returns>-1, 0 or 1, as the double is less than the decimal, equal to it or greater.</returns>
	public static int Compare(double value, ulong significand, int exponent)
	{
		var bits = BitConverter.DoubleToInt64Bits(value);
		var biased = (int)((bits >> 52) & 0x7FF);
		var mantissa = bits & 0xF_FFFF_FFFF_FFFFL;
		if (biased == 0)
		{
			biased = 1;
		}
		else
		{
			mantissa |= 1L << 52;
		}

		// c * 2^e against m * 10^k, both times 2^a * 10^b so that no power is negative.
		var power2 = biased - 1075;
		var a = Math.Max(-power2, 0);
		var b = Math.Max(-exponent, 0);
		var left = (new BigInteger(mantissa) << (power2 + a)) * BigInteger.Pow(10, b);
		var right = (new BigInteger(significand) * BigInteger.Pow(10, exponent + b)) << a;

		return left.CompareTo(right);
	}

	/// <summary>
	/// A double rounded to significant digits by its exact value, to the nearest, a value exactly halfway to the smaller
	/// magnitude, as Excel takes a double to 15 digits.
	/// </summary>
	/// <param name="value">The double, finite.</param>
	/// <param name="digits">The significant digits.</param>
	/// <returns>The digits as an integer, and the power of ten of the last; 0 and 0 for zero.</returns>
	public static (BigInteger Significand, int Exponent) Round(double value, int digits) => Round(value, digits, halfUp: false);

	/// <summary>A double's text of some significant digits, the nearest to its exact value (a half to even), as <c>d.dddE+n</c>.</summary>
	/// <param name="value">The double, finite.</param>
	/// <param name="digits">The significant digits.</param>
	/// <returns>The text.</returns>
	public static string Nearest(double value, int digits)
	{
		var (significand, exponent) = Round(value, digits, halfUp: null);

		return Text(value < 0, significand, exponent);
	}

	/// <summary>A number's text from its digits: <c>d.dddE+n</c>, or <c>0</c>.</summary>
	/// <param name="negative">Whether it is negative.</param>
	/// <param name="significand">The digits as an integer.</param>
	/// <param name="exponent">The power of ten of the last digit.</param>
	/// <returns>The text.</returns>
	public static string Text(bool negative, BigInteger significand, int exponent)
	{
		if (significand.IsZero)
		{
			return "0";
		}

		var digits = significand.ToString(CultureInfo.InvariantCulture);
		var power = exponent + digits.Length - 1;
		var mantissa = digits.Length == 1 ? digits : $"{digits[0]}.{digits.Substring(1)}";

		return $"{(negative ? "-" : "")}{mantissa}E{(power < 0 ? "-" : "+")}{Math.Abs(power).ToString(CultureInfo.InvariantCulture)}";
	}

	/// <summary>Whether two texts are the same number: the same sign, significant digits and magnitude, whatever their notation.</summary>
	/// <param name="left">A text.</param>
	/// <param name="right">Another.</param>
	/// <returns>Whether they are.</returns>
	public static bool SameNumber(string left, string right) => Normal(left) == Normal(right);

	/// <summary>A number's text as its sign, significant digits and the power of ten of the first.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The normal form.</returns>
	private static string Normal(string text)
	{
		var negative = text.StartsWith("-", StringComparison.Ordinal);
		var parts = text.TrimStart('-', '+').Split('E', 'e');
		var power = parts.Length > 1 ? int.Parse(parts[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture) : 0;
		var mantissa = parts[0];
		var point = mantissa.IndexOf('.');
		var integerDigits = point < 0 ? mantissa.Length : point;
		var all = mantissa.Replace(".", "");
		var leading = all.Length - all.TrimStart('0').Length;
		var digits = all.Trim('0');
		if (digits.Length == 0)
		{
			return "0";
		}

		return $"{(negative ? "-" : "")}{digits}E{integerDigits - leading - 1 + power}";
	}

	/// <summary>A double rounded to significant digits by its exact value.</summary>
	/// <param name="value">The double, finite.</param>
	/// <param name="digits">The significant digits.</param>
	/// <param name="halfUp">How a value exactly halfway rounds: up, down, or to even (<see langword="null"/>).</param>
	/// <returns>The digits as an integer, without trailing zeros, and the power of ten of the last.</returns>
	private static (BigInteger Significand, int Exponent) Round(double value, int digits, bool? halfUp)
	{
		if (value == 0)
		{
			return (BigInteger.Zero, 0);
		}

		var bits = BitConverter.DoubleToInt64Bits(value);
		var biased = (int)((bits >> 52) & 0x7FF);
		var mantissa = bits & 0xF_FFFF_FFFF_FFFFL;
		if (biased == 0)
		{
			biased = 1;
		}
		else
		{
			mantissa |= 1L << 52;
		}

		// |value| = numerator / denominator, exactly.
		var power2 = biased - 1075;
		var numerator = power2 > 0 ? new BigInteger(mantissa) << power2 : new BigInteger(mantissa);
		var denominator = power2 < 0 ? BigInteger.One << -power2 : BigInteger.One;

		// The power of ten that puts the first digit at 10^(digits - 1): from the decimal logarithm, then corrected.
		var low = BigInteger.Pow(10, digits - 1);
		var high = low * 10;
		var scale = digits - 1 - (int)Math.Floor(Math.Log10(Math.Abs(value)));
		BigInteger quotient;
		BigInteger remainder;
		BigInteger divisor;
		while (true)
		{
			var scaledNumerator = scale >= 0 ? numerator * BigInteger.Pow(10, scale) : numerator;
			divisor = scale >= 0 ? denominator : denominator * BigInteger.Pow(10, -scale);
			quotient = BigInteger.DivRem(scaledNumerator, divisor, out remainder);
			if (quotient >= high)
			{
				scale--;
			}
			else if (quotient < low)
			{
				scale++;
			}
			else
			{
				break;
			}
		}

		var twice = remainder * 2;
		var up = twice > divisor || (twice == divisor && (halfUp ?? !quotient.IsEven));
		if (up)
		{
			quotient++;
		}

		var exponent = -scale;
		while (!quotient.IsZero && (quotient % 10).IsZero)
		{
			quotient /= 10;
			exponent++;
		}

		return (quotient, exponent);
	}
}
