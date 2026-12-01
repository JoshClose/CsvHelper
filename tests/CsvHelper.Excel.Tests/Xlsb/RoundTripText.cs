using System.Globalization;
using System.Numerics;

namespace CsvHelper.Excel.Tests.Xlsb;

/// <summary>
/// The shortest round-trip text of a double, worked out exactly with <see cref="BigInteger"/>, so that it holds on every
/// target: the fewest significant digits whose decimal reads back as the double (nearer to it than to either neighbour, a
/// tie going to the even significand, as a correctly rounded parse does), and of those the decimal nearest the double,
/// written as .NET's <c>"R"</c> writes it (plain from <c>0.0001</c> to below <c>1E+17</c>, else as <c>1.5E+20</c> or
/// <c>1E-05</c>). It holds a formatter to its digits where .NET Framework can't: its <c>double.Parse</c> and
/// <c>ToString("R")</c> aren't correctly rounded.
/// </summary>
internal static class RoundTripText
{
	/// <summary>The most significant digits a double's shortest text needs.</summary>
	private const int MaxDigits = 17;

	/// <summary>The shortest round-trip text of a finite double.</summary>
	/// <param name="value">The double.</param>
	/// <returns>The text, as <c>"R"</c> writes it on .NET.</returns>
	/// <exception cref="ArgumentOutOfRangeException">The double is a NaN or an infinity.</exception>
	public static string Of(double value)
	{
		if (double.IsNaN(value) || double.IsInfinity(value))
		{
			throw new ArgumentOutOfRangeException(nameof(value), value, "Only a finite double has a decimal text.");
		}

		var bits = BitConverter.DoubleToInt64Bits(value);
		var sign = bits < 0 ? "-" : "";
		if (value == 0)
		{
			return sign + "0";
		}

		// The double is m * 2^e, and the decimals that read back as it lie between the midpoints to its neighbours: half an
		// ulp each side, but a quarter below a power of two above the subnormals, whose neighbour below is nearer.
		var biased = (int)((bits >> 52) & 0x7FF);
		var fraction = bits & 0xFFFFFFFFFFFFFL;
		var m = biased == 0 ? fraction : fraction | (1L << 52);
		var e = biased == 0 ? -1074 : biased - 1075;
		var exact = Binary(m, e);
		var high = Binary((2 * m) + 1, e - 1);
		var low = m == 1L << 52 && biased > 1 ? Binary((4 * m) - 1, e - 2) : Binary((2 * m) - 1, e - 1);
		var even = m % 2 == 0;

		// The decimal exponent of its first digit: 10^first <= |value| < 10^(first + 1).
		var first = (int)Math.Floor(Math.Log10(Math.Abs(value)));
		while (Compare(Decimal(1, first), exact) > 0)
		{
			first--;
		}

		while (Compare(Decimal(1, first + 1), exact) <= 0)
		{
			first++;
		}

		for (var digits = 1; digits <= MaxDigits; digits++)
		{
			// The decimals of this many digits on each side of the double: any shorter one that reads back as it is one of
			// them, or the interval would hold one of them too, as it holds the double.
			var step = first - digits + 1;
			var below = Floor(exact, step);
			var best = default(BigInteger?);
			foreach (var candidate in new[] { below, below + 1 })
			{
				var at = Decimal(candidate, step);
				var lowSide = Compare(at, low);
				var highSide = Compare(at, high);
				if ((lowSide > 0 || (lowSide == 0 && even)) && (highSide < 0 || (highSide == 0 && even)))
				{
					if (best is not { } chosen)
					{
						best = candidate;
					}
					else
					{
						// Both read back as the double: the nearer, and on a tie the even one.
						var order = Compare(Distance(at, exact), Distance(Decimal(chosen, step), exact));
						if (order < 0 || (order == 0 && candidate.IsEven))
						{
							best = candidate;
						}
					}
				}
			}

			if (best is { } significand)
			{
				return sign + Write(significand, step);
			}
		}

		throw new InvalidOperationException($"No decimal of {MaxDigits} digits reads back as {value:R}.");
	}

	/// <summary>Writes a decimal as <c>"R"</c> does: its digits without trailing zeros, plain or with an exponent.</summary>
	/// <param name="significand">The digits, as an integer.</param>
	/// <param name="exponent">The power of 10 the integer is multiplied by.</param>
	/// <returns>The text.</returns>
	private static string Write(BigInteger significand, int exponent)
	{
		while (significand % 10 == 0)
		{
			significand /= 10;
			exponent++;
		}

		var digits = significand.ToString(CultureInfo.InvariantCulture);
		var point = exponent + digits.Length - 1;
		// Plain to 17 digits before the point, as .NET writes at most 17 significant digits.
		if (point < -4 || point >= 17)
		{
			var mantissa = digits.Length == 1 ? digits : digits.Substring(0, 1) + "." + digits.Substring(1);

			return mantissa + "E" + (point < 0 ? "-" : "+") + Math.Abs(point).ToString("00", CultureInfo.InvariantCulture);
		}

		if (exponent >= 0)
		{
			return digits + new string('0', exponent);
		}

		if (point >= 0)
		{
			return digits.Substring(0, point + 1) + "." + digits.Substring(point + 1);
		}

		return "0." + new string('0', -point - 1) + digits;
	}

	/// <summary>A binary number as a fraction: m * 2^e.</summary>
	/// <param name="m">The significand.</param>
	/// <param name="e">The power of 2.</param>
	/// <returns>The fraction.</returns>
	private static (BigInteger Numerator, BigInteger Denominator) Binary(long m, int e) =>
		e >= 0 ? (new BigInteger(m) << e, BigInteger.One) : (new BigInteger(m), BigInteger.One << -e);

	/// <summary>A decimal as a fraction: n * 10^q.</summary>
	/// <param name="n">The integer.</param>
	/// <param name="q">The power of 10.</param>
	/// <returns>The fraction.</returns>
	private static (BigInteger Numerator, BigInteger Denominator) Decimal(BigInteger n, int q) =>
		q >= 0 ? (n * BigInteger.Pow(10, q), BigInteger.One) : (n, BigInteger.Pow(10, -q));

	/// <summary>The largest integer n with n * 10^q at most a positive fraction.</summary>
	/// <param name="x">The fraction.</param>
	/// <param name="q">The power of 10.</param>
	/// <returns>The integer.</returns>
	private static BigInteger Floor((BigInteger Numerator, BigInteger Denominator) x, int q)
	{
		var (scale, divisor) = Decimal(BigInteger.One, q);

		return BigInteger.Divide(x.Numerator * divisor, x.Denominator * scale);
	}

	/// <summary>How far apart two fractions are.</summary>
	/// <param name="a">One.</param>
	/// <param name="b">The other.</param>
	/// <returns>The distance, as a fraction.</returns>
	private static (BigInteger Numerator, BigInteger Denominator) Distance((BigInteger Numerator, BigInteger Denominator) a, (BigInteger Numerator, BigInteger Denominator) b) =>
		(BigInteger.Abs((a.Numerator * b.Denominator) - (b.Numerator * a.Denominator)), a.Denominator * b.Denominator);

	/// <summary>Compares two fractions with positive denominators.</summary>
	/// <param name="a">One.</param>
	/// <param name="b">The other.</param>
	/// <returns>Less than 0, 0, or more than 0 as <paramref name="a"/> is less than, equal to, or more than <paramref name="b"/>.</returns>
	private static int Compare((BigInteger Numerator, BigInteger Denominator) a, (BigInteger Numerator, BigInteger Denominator) b) =>
		(a.Numerator * b.Denominator).CompareTo(b.Numerator * a.Denominator);
}
