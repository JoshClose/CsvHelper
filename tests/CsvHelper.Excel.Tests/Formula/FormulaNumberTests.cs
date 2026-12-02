using System.Globalization;
using System.Text;

namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// A formula's number as UTF-8 (<see cref="FormulaNumber"/>): the same text as decision 23's renderer wrote as a string
/// (<see cref="StringRule"/>, its rule copied here when step 15b retired that renderer), whose cases
/// <c>NameFormulaTests</c> pin against the heavy check's 142 literals, on every target.
/// </summary>
public class FormulaNumberTests
{
	[Theory]
	[InlineData(1E-20)]
	[InlineData(1.5E-20)]
	[InlineData(1.23456789012345E-20)]
	[InlineData(1E-19)]
	[InlineData(1.5E-18)]
	[InlineData(1E-15)]
	[InlineData(0.0000001)]
	[InlineData(0.30000000000000004)]
	[InlineData(123456789012345000.0)]
	[InlineData(123456789012345678.0)]
	[InlineData(9007199254740990.0)]
	[InlineData(1E+20)]
	[InlineData(1E+21)]
	[InlineData(1.2E+22)]
	[InlineData(1E+300)]
	[InlineData(1E-300)]
	[InlineData(double.MaxValue)]
	[InlineData(double.Epsilon)]
	[InlineData(-1.23456789012345E-06)]
	[InlineData(-0.0)]
	[InlineData(45293.127835648145)]
	[InlineData(9.99999999999999999E+22)]
	[InlineData(0.000999999999999999)]
	public void WritesWhatTheStringRuleWrites(double value) => Assert.Equal(Expected(value), Format(value));

	[Fact]
	public void WritesWhatTheStringRuleWritesForRandomNumbers()
	{
		// Over the range, and integers, and numbers of few digits, whose plain form is near its limit of 21 characters.
		var random = new Random(20261201);
		for (var i = 0; i < 30000; i++)
		{
			var value = (i % 3) switch
			{
				0 => (random.NextDouble() + 0.1) * Math.Pow(10, random.Next(-310, 309)),
				1 => Math.Round(random.NextDouble() * Math.Pow(10, random.Next(0, 23))),
				_ => random.Next(1, 1000) * Math.Pow(10, random.Next(-25, 25)),
			};

			value *= random.Next(2) == 0 ? 1 : -1;
			if (!double.IsInfinity(value))
			{
				Assert.Equal(Expected(value), Format(value));
			}
		}
	}

	[Fact]
	public void HasNoTextForANaNOrAnInfinity()
	{
		var bytes = new byte[FormulaNumber.MaxLength];
		Assert.False(FormulaNumber.TryFormat(double.NaN, bytes, out var written));
		Assert.Equal(0, written);
		Assert.False(FormulaNumber.TryFormat(double.PositiveInfinity, bytes, out _));
		Assert.False(FormulaNumber.TryFormat(double.NegativeInfinity, bytes, out _));
	}

	[Fact]
	public void FitsTheLongestTextsInItsMaximum()
	{
		Assert.Equal("-1.23456789012346E-307", Format(-1.23456789012346E-307));
		Assert.Equal("-123456789012346000000", Format(-1.23456789012346E+20));
		Assert.True("-1.23456789012346E-307".Length <= FormulaNumber.MaxLength);
	}

	[Fact]
	public void WritesTheSmallestSubnormalAsZero()
	{
		// As Excel's .xlsx saves of session K2's 17-digit copies write the smallest positive subnormal's PtgNum, and COM shows it (=0).
		Assert.Equal("0", Format(4.94065645841247E-324));
	}

	[Theory]
	[InlineData(-4.94065645841247E-324)]
	[InlineData(1.23456789012346E-308)]
	[InlineData(2.2250738585072009E-308)]
	[InlineData(-2.2250738585072009E-308)]
	public void WritesEveryOtherSubnormalAsZero(double value)
	{
		// Inferred from the smallest one and from Excel's documented smallest number, 2.2251E-308 [from memory] (the user's decision).
		Assert.Equal("0", Format(value));
	}

	[Fact]
	public void KeepsTheSmallestNormalNumbersDigits()
	{
		// The threshold, inferred: the smallest normal number keeps its 15 digits, a text that parses back to a subnormal.
		Assert.Equal("2.2250738585072E-308", Format(2.2250738585072014E-308));
		Assert.Equal("-2.2250738585072E-308", Format(-2.2250738585072014E-308));
	}

	/// <summary>
	/// A number's text by the string rule, but a subnormal's, which <see cref="FormulaNumber"/> writes <c>0</c> as Excel's
	/// <c>.xlsx</c> does (step 15b), where decision 23's renderer wrote its digits.
	/// </summary>
	/// <param name="value">The number.</param>
	/// <returns>The text, or <see langword="null"/> for a NaN or an infinity.</returns>
	private static string? Expected(double value) => value != 0 && Math.Abs(value) < 2.2250738585072014E-308 ? "0" : StringRule(value);

	/// <summary>
	/// A number in a formula as decision 23's renderer wrote it (<c>FormulaConstants.Number</c> until step 15b), with strings:
	/// rounded to 15 significant digits, written plainly when that takes at most 21 characters, its sign not counted, else as
	/// <c>d.ddd</c>, <c>E</c>, the exponent's sign and at least two digits. The heavy check's rule.
	/// </summary>
	/// <param name="value">The number.</param>
	/// <returns>The text, or <see langword="null"/> for a NaN or an infinity.</returns>
	private static string? StringRule(double value)
	{
		if (double.IsNaN(value) || double.IsInfinity(value))
		{
			return null;
		}

		if (value == 0)
		{
			return "0";
		}

		var scientific = Math.Abs(value).ToString("E14", CultureInfo.InvariantCulture);
		var exponentAt = scientific.IndexOf('E');
		var digits = (scientific.Substring(0, 1) + scientific.Substring(2, exponentAt - 2)).TrimEnd('0');
		var exponent = int.Parse(scientific.Substring(exponentAt + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
		var sign = value < 0 ? "-" : "";
		string plain;
		if (exponent >= 0)
		{
			plain = digits.Length <= exponent + 1 ? digits + new string('0', exponent + 1 - digits.Length) : digits.Substring(0, exponent + 1) + "." + digits.Substring(exponent + 1);
		}
		else
		{
			plain = "0." + new string('0', -exponent - 1) + digits;
		}

		if (plain.Length <= 21)
		{
			return sign + plain;
		}

		var mantissa = digits.Length > 1 ? digits.Substring(0, 1) + "." + digits.Substring(1) : digits;

		return sign + mantissa + "E" + (exponent < 0 ? "-" : "+") + Math.Abs(exponent).ToString("00", CultureInfo.InvariantCulture);
	}

	/// <summary>Formats a number through <see cref="FormulaNumber"/>.</summary>
	/// <param name="value">The number.</param>
	/// <returns>The text, or <see langword="null"/>.</returns>
	private static string? Format(double value)
	{
		var bytes = new byte[FormulaNumber.MaxLength];

		return FormulaNumber.TryFormat(value, bytes, out var written) ? Encoding.ASCII.GetString(bytes, 0, written) : null;
	}
}
