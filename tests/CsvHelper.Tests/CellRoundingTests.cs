using System.Globalization;
using System.Text;

namespace CsvHelper.Tests;

/// <summary>
/// A number cell rounded to Excel's 15 significant digits (the text of <c>ExcelConvert.ToCsv</c> and the import, and
/// <see cref="decimal"/> and integer targets) rounds once, from the exact value of the double its text holds, as Excel takes
/// a double to 15 digits: a text exactly halfway (16 digits ending in 5, the shortest text an <c>.xlsb</c> or an <c>.xls</c>
/// gives) by the side of the half its double lies on, and a double that is exactly the half down. So a double's shortest
/// text and its 17 digits, an <c>.xlsx</c>'s, round alike, and as <see cref="ExactRounding"/> rounds the double.
/// </summary>
public class CellRoundingTests
{
	/// <summary>The texts that the conversions round: Excel's 15 digits.</summary>
	private const int Digits = 15;

	/// <summary>Room for a rounded text.</summary>
	private const int Room = 64;

	[Theory]
	[InlineData("9.615446724749845", "9.61544672474984")]
	[InlineData("9.6154467247498445", "9.61544672474984")]
	[InlineData("-9.615446724749845", "-9.61544672474984")]
	[InlineData("7.676082903346565", "7.67608290334656")]
	[InlineData("-7.676082903346565", "-7.67608290334656")]
	[InlineData("5.853011219837295", "5.8530112198373")]
	[InlineData("-5.853011219837295", "-5.8530112198373")]
	[InlineData("3.619203554322775E+300", "3.61920355432278E+300")]
	[InlineData("9.895489303661635E+300", "9.89548930366163E+300")]
	[InlineData("7.974082829067775E-300", "7.97408282906778E-300")]
	[InlineData("4.270885870112695E-300", "4.27088587011269E-300")]
	[InlineData("1.498894320764695E-308", "1.4988943207647E-308")]
	[InlineData("1.113315312703915E-308", "1.11331531270391E-308")]
	[InlineData("123928122675506.5", "123928122675506")]
	[InlineData("-123928122675506.5", "-123928122675506")]
	[InlineData("1234567890123455", "1234567890123450")]
	[InlineData("123928122675506.50", "123928122675506")]
	[InlineData("1.234567890123455E+400", "1.23456789012346E+400")]
	[InlineData("1.234567890123455E-400", "1.23456789012346E-400")]
	[InlineData("7.6760829033465650000000000000000000000001", "7.67608290334657")]
	[InlineData("7.6760829033465651", "7.67608290334657")]
	[InlineData("7.6760829033465649", "7.67608290334656")]
	public void RoundsATextHalfwayAsItsDoubleDoes(string text, string expected)
	{
		// The family of 9.6154467247498445 (exactly 9.61544672474984452...), whose shortest text 9.615446724749845 is the
		// halfway point its double lies below: halves below and above, negatives, large and small exponents, subnormals
		// (which read as their stored values), a double exactly halfway and an integer that is, and the text's own rule for
		// a text past a double's range, digits past the 5 (texts not taken from their doubles: 7.6760829033465651's double is
		// 7.6760829033465647, which Excel shows as ...656), and a 17-digit text that isn't halfway.
		Assert.Equal(expected, Round(text, Digits));
	}

	[Theory]
	[InlineData("9.615446724749845", "9.61544672474984")]
	[InlineData("-9.615446724749845", "-9.61544672474984")]
	[InlineData("5.853011219837295", "5.8530112198373")]
	[InlineData("123928122675506.5", "123928122675506")]
	[InlineData("1234567890123455", "1234567890123450")]
	[InlineData("-0", "0")]
	[InlineData("0.30000000000000004", "0.3")]
	public void ReadsADecimalAsItsDoubleRounds(string text, string expected)
	{
		Assert.Equal(decimal.Parse(expected, CultureInfo.InvariantCulture), Decimal(text));
	}

	[Fact]
	public void ReadsAnIntegerAsItsDoubleRounds()
	{
		// An integer exactly halfway, and a whole number from a double exactly halfway, as Excel takes them.
		Assert.Equal(1234567890123450L, Parse<long>("1234567890123455"));
		Assert.Equal(-1234567890123450L, Parse<long>("-1234567890123455"));
		Assert.Equal(123928122675506L, Parse<long>("123928122675506.5"));
		Assert.Equal(1234567890123450L, Parse<long>("1.234567890123455E15"));
		Assert.Equal(0L, Parse<long>("-0"));
	}

	[Fact]
	public void KeepsTheTextsRuleAtOtherDigits()
	{
		// Only Excel's 15 digits round as the double does: at other counts a text halfway rounds away from zero, as decimal
		// arithmetic on the text does, whatever side of it the double lies on.
		Assert.Equal("9.6154467247499", Round("9.61544672474985", 14));
		Assert.Equal("1.2345678901234568E+17", Round("1.23456789012345675E+17", 17));
		Assert.Equal(3m, Decimal("2.5", 1));
		Assert.Equal(-3m, Decimal("-2.5", 1));
		Assert.Equal(123456789012350m, Decimal("123456789012345", 14));
		Assert.Equal(12345678901234570m, Decimal("12345678901234565", 16));

		// So at 14 the same double's shortest text (an .xlsb's) and its 17 digits (an .xlsx's) can round apart: the double
		// 5.00158950445684968855... (the review's R2, documented in ExcelReaderOptions.SignificantDigits).
		Assert.Equal(5.00158950445685, double.Parse("5.0015895044568497", CultureInfo.InvariantCulture));
		Assert.Equal("5.0015895044569", Round("5.00158950445685", 14));
		Assert.Equal("5.0015895044568", Round("5.0015895044568497", 14));
		Assert.Equal(5.0015895044569m, Decimal("5.00158950445685", 14));
		Assert.Equal(5.0015895044568m, Decimal("5.0015895044568497", 14));
	}

	[Fact]
	public void ComparesADoubleWithADecimalAtAnyDistance()
	{
		// ExactDecimal.Compare against BigInteger's: decimals within a few bits of the double (its exact integers), a few
		// decades off, and anywhere from 10^-420 to 10^420 (the early return by size), with significands from 1 to 2^64 - 1,
		// for doubles of every magnitude, subnormals among them. The review's B1: before the early return a decimal some 60
		// decades from the double overran the 40-word integers.
		var random = new Random(16);
		var bytes = new byte[8];
		var near = 0;
		for (var i = 0; i < 60_000; i++)
		{
			random.NextBytes(bytes);
			var value = Math.Abs(BitConverter.ToDouble(bytes, 0));
			if (value == 0 || double.IsNaN(value) || double.IsInfinity(value))
			{
				continue;
			}

			random.NextBytes(bytes);
			var significand = (i % 4) switch
			{
				0 => (ulong)(1E15 + (random.NextDouble() * 9.9E16)),
				1 => (ulong)random.Next(1, 1000),
				2 => ulong.MaxValue - (ulong)random.Next(0, 1000),
				_ => BitConverter.ToUInt64(bytes, 0) | 1,
			};

			// The decimal's power of ten that puts it nearest the double, then moved a little, some decades, or anywhere.
			var digits = significand.ToString(CultureInfo.InvariantCulture).Length;
			var nearest = (int)Math.Floor(Math.Log10(value)) - digits + 1;
			var exponent = (i % 3) switch
			{
				0 => nearest + random.Next(-1, 2),
				1 => nearest + random.Next(-80, 81),
				_ => random.Next(-420, 421),
			};

			near += Math.Abs(exponent - nearest) <= 1 ? 1 : 0;
			var expected = ExactRounding.Compare(value, significand, exponent);
			Assert.True(expected == Math.Sign(ExactDecimal.Compare(value, significand, exponent)), $"{value:R} against {significand}E{exponent}: {expected} expected");
		}

		Assert.True(near > 15_000, $"{near} near");

		// Equal, and a unit either side, where the double is an integer or a short fraction: the exact integers decide.
		foreach (var (value, significand, exponent) in new (double, ulong, int)[] { (1.5, 15, -1), (0.5, 5, -1), (1E22, 10, 21), (1024, 1024, 0), (1024, 10240, -1), (1152921504606846976, 1152921504606846976, 0), (9.615446724749845, 9615446724749845, -15) })
		{
			Assert.Equal(ExactRounding.Compare(value, significand, exponent), Math.Sign(ExactDecimal.Compare(value, significand, exponent)));
			Assert.Equal(-1, Math.Sign(ExactDecimal.Compare(value, significand + 1, exponent)));
			Assert.Equal(1, Math.Sign(ExactDecimal.Compare(value, significand - 1, exponent)));
		}

		Assert.Equal(0, ExactDecimal.Compare(1024, 1024, 0));

		// Powers of ten no integer of 40 words holds, either way, against the largest and smallest doubles and those between.
		foreach (var value in new[] { double.Epsilon, ExactRounding.MinNormal, 9.615446724749845, 1E300, double.MaxValue })
		{
			foreach (var significand in new[] { 1UL, 9615446724749845UL, ulong.MaxValue })
			{
				foreach (var exponent in new[] { 309, 310, 1_000_000, 1_073_741_824, int.MaxValue })
				{
					Assert.Equal(-1, Math.Sign(ExactDecimal.Compare(value, significand, exponent)));
				}

				foreach (var exponent in new[] { -344, -345, -1_000_016, -1_073_741_824, int.MinValue })
				{
					Assert.Equal(1, Math.Sign(ExactDecimal.Compare(value, significand, exponent)));
				}

				// The last powers of ten that compare by their integers or by size, against the reference.
				foreach (var exponent in new[] { -343, -342, -340, -324, 290, 307, 308 })
				{
					Assert.Equal(ExactRounding.Compare(value, significand, exponent), Math.Sign(ExactDecimal.Compare(value, significand, exponent)));
				}
			}
		}
	}

	[Fact]
	public void ReadsATextsPowerOfTenExactlyAtEveryCount()
	{
		// The review's R3 and B1: a text's power of ten is its exponent and its digits' offset, each exact however long, as the
		// double parser reads it. The digit reader stopped adding an exponent's digits at 100,000, so a 7-digit exponent was
		// cut: '1.2345678901234567E-1000001' rounded to ...E-100000, and a million zeros before the digits, offset by the
		// exponent, read as a number near 10^-900000 (decimal 0) while the double parser read 9.615446724749845, which sent
		// a tie's exact comparison past its integers. Each text here reads, at every count, as the same number written plainly.
		var zeros = new string('0', 1_000_000);
		var pairs = new (string Crafted, string Plain)[]
		{
			("0." + zeros + "9615446724749845E+1000001", "9.615446724749845"),
			("-0." + zeros + "9615446724749845E+1000001", "-9.615446724749845"),
			("9615446724749845" + zeros + "E-1000015", "9.615446724749845"),
			("0." + zeros + "1234567890123455E+1000016", "1234567890123455"),
			("1.2345678901234567E-1000001", "1.2345678901234567E-1000001"),
			("1.2345678901234567E+999999999", "1.2345678901234567E+999999999"),
		};

		foreach (var (crafted, plain) in pairs)
		{
			var shown = crafted.Length > 40 ? $"{crafted.Substring(0, 4)}... ({crafted.Length:N0} characters)" : crafted;
			Assert.True(CsvParse.TryDouble(Encoding.ASCII.GetBytes(crafted), CultureInfo.InvariantCulture, out var value), shown);
			Assert.True(CsvParse.TryDouble(Encoding.ASCII.GetBytes(plain), CultureInfo.InvariantCulture, out var plainValue), plain);
			Assert.Equal(plainValue, value);
			for (var keep = 1; keep <= 28; keep++)
			{
				var rounded = Round(crafted, keep);
				Assert.True(ExactRounding.SameNumber(Round(plain, keep), rounded), $"{shown} at {keep}: {(rounded.Length > 40 ? "not rounded" : rounded)}");
				var options = new CsvCellOptions { SignificantDigits = keep };
				var (read, number) = TryDecimal(crafted, options);
				var (plainRead, plainNumber) = TryDecimal(plain, options);
				Assert.True(plainRead == read && plainNumber == number, $"{shown} at {keep}: {read} {number}, {plainRead} {plainNumber} expected");
				var whole = CsvCells.TryParse<long>(Encoding.ASCII.GetBytes(crafted), CsvCellKind.Number, options, out var integer);
				Assert.Equal(CsvCells.TryParse<long>(Encoding.ASCII.GetBytes(plain), CsvCellKind.Number, options, out var plainInteger), whole);
				Assert.Equal(plainInteger, integer);
			}
		}

		// And the values at Excel's 15: the double below its half, and an integer exactly halfway, both down.
		Assert.Equal("9.61544672474984E+0", Round(pairs[0].Crafted, Digits));
		Assert.Equal("-9.61544672474984E+0", Round(pairs[1].Crafted, Digits));
		Assert.Equal("9.61544672474984E0", Round(pairs[2].Crafted, Digits));
		Assert.Equal("1.23456789012345E+15", Round(pairs[3].Crafted, Digits));
		Assert.Equal(9.61544672474984m, Decimal(pairs[0].Crafted));
		Assert.Equal(9.61544672474984m, Decimal(pairs[2].Crafted));
		Assert.Equal(1234567890123450L, Parse<long>(pairs[3].Crafted));
		Assert.Equal("1.23456789012346E-1000001", Round(pairs[4].Crafted, Digits));
		Assert.Equal("1.23456789012346E+999999999", Round(pairs[5].Crafted, Digits));
	}

	[Fact]
	public void ReadsATextPastEveryTypesRangeAsSo()
	{
		// A power of ten past 2^30 either way, of the exponent's digits (saturated, however many), its digits' offset or both,
		// is far past every type's range: a decimal overflows or is 0, an integer overflows or isn't whole, and the converted
		// text is the stored text, whose exponent the rounded one couldn't write (an exponent of 10 digits or more). The
		// double parser agrees: an infinity or 0.
		var zeros = new string('0', 1_000_000);
		var above = new[]
		{
			"1.2345678901234567E+1000000000",
			"-1.2345678901234567E+99999999999999999999",
			"0." + zeros + "12345678901234567E+4294967296123",
			"1E+3000000000",
		};
		var below = new[]
		{
			"1.2345678901234567E-1000000000",
			"1.2345678901234567E-99999999999999999999",
			"12345678901234567" + zeros + "E-4294967296123",
			"1E-3000000000",
		};

		foreach (var text in above.Concat(below))
		{
			var bytes = Encoding.ASCII.GetBytes(text);
			var large = above.Contains(text);
			Assert.True(CsvParse.TryDouble(bytes, CultureInfo.InvariantCulture, out var value));
			Assert.Equal(large ? double.PositiveInfinity : 0, Math.Abs(value));
			for (var keep = 1; keep <= 28; keep++)
			{
				Assert.False(CsvCells.TryRound(bytes, keep, new byte[Room], out _), $"{text.Length} characters at {keep}");
				var options = new CsvCellOptions { SignificantDigits = keep };
				if (CsvCells.TryParse<decimal>(bytes, CsvCellKind.Number, options, out var number) is { } converted)
				{
					Assert.Equal(!large, converted);
					Assert.Equal(0m, number);
				}
				else
				{
					// Short enough to need no rounding: the caller's own parse, which overflows or gives 0 alike.
					Assert.True(text.Length <= keep);
				}

				Assert.False(CsvCells.TryParse<long>(bytes, CsvCellKind.Number, options, out _));
				var failure = Record.Exception(() => CsvCells.Parse<long>(bytes, CsvCellKind.Number, false, options, out _));
				Assert.IsType(large ? typeof(OverflowException) : typeof(FormatException), failure);
			}

			if (text.Length > Digits)
			{
				var failure = Record.Exception(() => CsvCells.Parse<decimal>(bytes, CsvCellKind.Number, true, CsvCellOptions.Default, out _));
				Assert.True(large ? failure is OverflowException : failure is null, failure?.ToString());
			}
		}

		// An exponent of 9 digits is written; one of 10 isn't, and its text stands.
		Assert.Equal("1.23456789012346E-999999999", Round("1.2345678901234567E-999999999", Digits));
		Assert.Equal("1.2345678901234567E-1000000000", Round("1.2345678901234567E-1000000000", Digits));
	}

	[Fact]
	public void RoundsEveryTextOfADoubleAsTheDoubleRounds()
	{
		// Random doubles of every magnitude, and as many again whose shortest text is 16 digits ending in 5: each one's
		// shortest text (core's, as an .xlsb or an .xls reads it), its 17 digits and, when they read back, its 15 digits (as
		// Excel writes an .xlsx) round to the exact value's 15 digits; and as decimals, where decimal holds them.
		var random = new Random(15);
		var halfway = 0;
		var checkedDecimals = 0;
		for (var i = 0; i < 40_000; i++)
		{
			var value = i % 2 == 0 ? ExactRounding.RandomDouble(random) : ExactRounding.RandomHalfway(random, Shortest);
			var (significand, exponent) = ExactRounding.Round(value, Digits);
			var expected = ExactRounding.Text(value < 0, significand, exponent);
			var shortest = Shortest(value);
			var texts = new List<string> { shortest, ExactRounding.Nearest(value, 17) };
			var fifteen = ExactRounding.Nearest(value, 15);
			if (CsvParse.TryDouble(Encoding.ASCII.GetBytes(fifteen), CultureInfo.InvariantCulture, out var back) && back == value)
			{
				texts.Add(fifteen);
			}

			if (ExactRounding.IsHalfway(shortest))
			{
				halfway++;
			}

			foreach (var text in texts)
			{
				var rounded = Round(text, Digits);
				Assert.True(ExactRounding.SameNumber(expected, rounded), $"{text} ({value:R}) rounds to {rounded}, its double to {expected}");
				var magnitude = Math.Abs(value);
				if (magnitude >= 1E-12 && magnitude < 1E27)
				{
					var number = Decimal(text);
					Assert.True(decimal.Parse(expected, NumberStyles.Float, CultureInfo.InvariantCulture) == number, $"{text} reads as {number}, its double rounds to {expected}");
					checkedDecimals++;
				}
			}
		}

		Assert.True(halfway > 18_000, $"{halfway} shortest texts halfway");
		Assert.True(checkedDecimals > 10_000, $"{checkedDecimals} decimals");
	}

	/// <summary>A number cell's text rounded by <see cref="CsvCells.TryRound"/>, or the text when it isn't rounded.</summary>
	/// <param name="text">The text.</param>
	/// <param name="keep">The significant digits.</param>
	/// <returns>The rounded text.</returns>
	private static string Round(string text, int keep)
	{
		var destination = new byte[Room];

		return CsvCells.TryRound(Encoding.ASCII.GetBytes(text), keep, destination, out var length) ? Encoding.ASCII.GetString(destination, 0, length) : text;
	}

	/// <summary>
	/// A number cell's text read as a <see cref="decimal"/> at 15 significant digits, or another count, as a reader reads it:
	/// a text too short to round parsed exactly.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <param name="keep">The significant digits.</param>
	/// <returns>The value.</returns>
	private static decimal Decimal(string text, int keep = Digits)
	{
		var options = new CsvCellOptions { SignificantDigits = keep };
		var bytes = Encoding.ASCII.GetBytes(text);

		return CsvCells.TryParse<decimal>(bytes, CsvCellKind.Number, options, out var value) == true ? value : decimal.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
	}

	/// <summary>
	/// A number cell's text read as a <see cref="decimal"/>, as a reader tries to read it: by <see cref="CsvCells"/>, or, for
	/// a text it leaves to the caller, by <see cref="decimal.TryParse(string, NumberStyles, IFormatProvider, out decimal)"/>.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <param name="options">The options, with the significant digits.</param>
	/// <returns>Whether it was read, and the value.</returns>
	private static (bool Read, decimal Value) TryDecimal(string text, CsvCellOptions options)
	{
		if (CsvCells.TryParse<decimal>(Encoding.ASCII.GetBytes(text), CsvCellKind.Number, options, out var value) is { } read)
		{
			return (read, value);
		}

		return (decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value), value);
	}

	/// <summary>A number cell's text read as a <typeparamref name="T"/> at 15 significant digits.</summary>
	/// <typeparam name="T">The integer type.</typeparam>
	/// <param name="text">The text.</param>
	/// <returns>The value.</returns>
	private static T Parse<T>(string text)
	{
		Assert.True(CsvCells.TryParse<T>(Encoding.ASCII.GetBytes(text), CsvCellKind.Number, CsvCellOptions.Default, out var value) == true, text);

		return value;
	}

	/// <summary>Core's shortest round-trip text of a double, as the binary formats' readers write a number's text.</summary>
	/// <param name="value">The double.</param>
	/// <returns>The text.</returns>
	private static string Shortest(double value)
	{
		var buffer = new byte[FloatFormatter.MaxDoubleLength];
		Assert.True(FloatFormatter.TryFormat(value, buffer, out var written));

		return Encoding.ASCII.GetString(buffer, 0, written);
	}
}
