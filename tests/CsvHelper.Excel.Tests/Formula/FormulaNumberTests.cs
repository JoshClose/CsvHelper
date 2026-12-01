using System.Globalization;
using System.Text;

namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// A formula's number as UTF-8 (<see cref="FormulaNumber"/>): the same text as <see cref="FormulaConstants.Number"/>, whose
/// rule decision 23's renderer pins against the heavy check's 142 literals (<c>NameFormulaTests</c>), on every target.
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
	public void WritesWhatFormulaConstantsWrites(double value) => Assert.Equal(FormulaConstants.Number(value), Format(value));

	[Fact]
	public void WritesWhatFormulaConstantsWritesForRandomNumbers()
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
				Assert.Equal(FormulaConstants.Number(value), Format(value));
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
		Assert.Equal("-1.23456789012346E-308", Format(-1.23456789012346E-308));
		Assert.Equal("-123456789012346000000", Format(-1.23456789012346E+20));
		Assert.True("-1.23456789012346E-308".Length <= FormulaNumber.MaxLength);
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
