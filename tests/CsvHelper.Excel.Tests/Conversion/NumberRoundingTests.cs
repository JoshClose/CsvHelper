using System.Globalization;
using System.Text;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Sheet.Assembler;
using CsvHelper.Excel.Tests.Xls;
using CsvHelper.Excel.Tests.Xlsb;
using CsvHelper.Tests;
using Xunit.Abstractions;

namespace CsvHelper.Excel.Tests.Conversion;

/// <summary>A number cell imported as a decimal and another as a whole number, for the import of crafted number texts.</summary>
[CsvRecord]
public partial class RoundedNumbers
{
	/// <summary>A number read as a decimal.</summary>
	public decimal Amount { get; set; }

	/// <summary>A number read as a whole number.</summary>
	public long Whole { get; set; }
}

/// <summary>
/// A number read from every format rounds alike to Excel's 15 significant digits (decision 27: "values, typed reads,
/// <c>Formatted</c> and the conversion's 15 digits agree"): an <c>.xlsb</c>'s and an <c>.xls</c>'s double, whose text is
/// its shortest round trip, and an <c>.xlsx</c>'s 17 digits of it, in
/// <see cref="ExcelConvert.ToCsv(Stream, Stream, ExcelToCsvOptions)"/>, <see cref="decimal"/> and integer reads, and saved
/// formula values; all as the exact value of the double rounds (<see cref="ExactRounding"/>, a double exactly halfway down,
/// as Excel takes it). Every number of the corpus's workbooks rounds so, dates, times and durations read as decimals too,
/// and agrees with its <c>.xlsx</c> twin's where their texts differ; and a crafted text, of a million zeros or an exponent
/// of any length, reads as the number it is.
/// </summary>
/// <param name="output">The test's output, for the corpus check's counts.</param>
public class NumberRoundingTests(ITestOutputHelper output)
{
	/// <summary>Excel's significant digits.</summary>
	private const int Digits = 15;

	/// <summary>The options of every read here: no header.</summary>
	private static readonly ExcelReaderOptions NoHeader = new() { Csv = new CsvReaderOptions { HasHeader = false } };

	/// <summary>The corpus's binary workbooks with an <c>.xlsx</c> twin of the same numbers, and session K2's digits probes.</summary>
	public static TheoryData<string, string> Twins
	{
		get
		{
			var twins = new TheoryData<string, string>();
			foreach (var pair in ((IEnumerable<object[]>)XlsbWorkbookTests.Twins).Concat(XlsWorkbookTests.Twins))
			{
				twins.Add((string)pair[0], (string)pair[1]);
			}

			twins.Add("excel/digits-xlsb.xlsb", "excel/digits-xlsb.xlsx");
			twins.Add("excel/digits-xls.xls", "excel/digits-xls.xlsx");

			return twins;
		}
	}

	/// <summary>Every workbook in the corpus: the <c>.xlsx</c> and <c>.xlsm</c> files, and the binaries that open.</summary>
	public static IEnumerable<object[]> CorpusWorkbooks => CorpusFiles.WorkbookData.Concat(CorpusFiles.BinaryData);

	/// <summary>Doubles whose shortest text is halfway at the 15th digit, and the text each one rounds to.</summary>
	public static TheoryData<string, string> Halfway => new()
	{
		{ "9.615446724749845", "9.61544672474984" },
		{ "-9.615446724749845", "-9.61544672474984" },
		{ "7.676082903346565", "7.67608290334656" },
		{ "5.853011219837295", "5.8530112198373" },
		{ "-5.853011219837295", "-5.8530112198373" },
		{ "3.619203554322775E+300", "3.61920355432278E+300" },
		{ "9.895489303661635E+300", "9.89548930366163E+300" },
		{ "7.974082829067775E-300", "7.97408282906778E-300" },
		{ "4.270885870112695E-300", "4.27088587011269E-300" },
		{ "1.498894320764695E-308", "1.4988943207647E-308" },
		{ "1.113315312703915E-308", "1.11331531270391E-308" },
		{ "123928122675506.5", "123928122675506" },
		{ "1234567890123455", "1234567890123450" },
	};

	/// <summary>
	/// Date, time and duration cells of the corpus whose stored text is halfway at the 15th digit, and the decimal each reads
	/// as: its double's exact 15 digits (Python's <c>decimal</c> of the double gives each), most now down.
	/// </summary>
	public static TheoryData<string, string, string, string, string> HalfwaySerials => new()
	{
		{ "excel/orders-1000.xlsx", "Orders", "D33", "45426.69761314815", "45426.6976131481" },
		{ "excel/orders-1000.xlsx", "Orders", "E105", "44270.64378997685", "44270.6437899768" },
		{ "excel/orders-1000.xlsx", "Orders", "E25", "45384.72894064815", "45384.7289406482" },
		{ "display/halves9.xlsx", "halves9", "C9", "5.787037038194445E-06", "0.00000578703703819444" },
		{ "display/halves9.xlsx", "halves9", "C23", "1.736111122685185E-05", "0.0000173611112268519" },
		{ "display/halves9.xlsx", "halves9", "C155", "1.000688658564815", "1.00068865856481" },
		{ "display/halves9.xlsx", "halves9", "C607", "0.0006938657407408565", "0.000693865740740856" },
		{ "display/halves9.xlsx", "halves9", "C1335", "5.787037038194445E-08", "0.0000000578703703819444" },
		{ "display/truncation10.xlsx", "truncation10", "C40", "0.03355596064814815", "0.0335559606481481" },
		{ "epplus/basic.xlsx", "Data", "B32", "45293.12783564815", "45293.1278356481" },
		{ "poi/xssf.xlsx", "Data", "B32", "45293.12783564815", "45293.1278356481" },
	};

	[Theory]
	[MemberData(nameof(Halfway))]
	public void ConvertsAHalfwayNumberAlikeInEveryFormat(string shortest, string expected)
	{
		Assert.True(CoreFloats.TryParseDouble(Encoding.ASCII.GetBytes(shortest), out var value));
		Assert.Equal(shortest, CoreFloats.Text(value));
		var reference = Reference(value);
		Assert.True(ExactRounding.SameNumber(expected, reference), reference);

		foreach (var (name, workbook) in Workbooks([[value]]))
		{
			var converted = ToCsv(workbook)[0][0];
			if (name == "xlsx")
			{
				Assert.True(ExactRounding.SameNumber(expected, converted), $"{name}: {converted}");
			}
			else
			{
				Assert.Equal(expected, converted);
			}

			var magnitude = Math.Abs(value);
			if (magnitude >= 1E-12 && magnitude < 1E27)
			{
				var number = decimal.Parse(expected, NumberStyles.Float, CultureInfo.InvariantCulture);
				Assert.Equal(number, Read(workbook, r => r.Parse<decimal>(0))[0]);
				if (number == decimal.Truncate(number))
				{
					Assert.Equal((long)number, Read(workbook, r => r.Parse<long>(0))[0]);
				}
			}
		}
	}

	[Fact]
	public void ConvertsRandomNumbersAlikeInEveryFormat()
	{
		// 3,000 rows of 5 numbers: doubles of every magnitude, and as many whose shortest text is halfway at the 15th digit.
		// Each field of each format's CSV is the same number, the exact value's 15 digits; and so is each decimal read.
		var random = new Random(27);
		var rows = new List<double[]>();
		for (var r = 0; r < 3_000; r++)
		{
			rows.Add([.. Enumerable.Range(0, 5).Select(c => (r + c) % 2 == 0 ? ExactRounding.RandomDouble(random) : ExactRounding.RandomHalfway(random, CoreFloats.Text))]);
		}

		var halfway = rows.SelectMany(r => r).Count(v => ExactRounding.IsHalfway(CoreFloats.Text(v)));
		Assert.True(halfway > 7_000, $"{halfway} halfway");
		var references = rows.Select(r => r.Select(Reference).ToArray()).ToList();
		var workbooks = Workbooks(rows);
		foreach (var (name, workbook) in workbooks)
		{
			var csv = ToCsv(workbook);
			var decimals = Read(workbook, reader => Enumerable.Range(0, reader.FieldCount).Select(i => reader.TryParse<decimal>(i, out var d) ? d : (decimal?)null).ToArray());
			Assert.Equal(rows.Count, csv.Count);
			for (var r = 0; r < rows.Count; r++)
			{
				for (var c = 0; c < rows[r].Length; c++)
				{
					var value = rows[r][c];
					var expected = references[r][c];
					Assert.True(ExactRounding.SameNumber(expected, csv[r][c]), $"{name} row {r + 1} column {c}: {value:R} converts to {csv[r][c]}, its double rounds to {expected}");
					var magnitude = Math.Abs(value);
					if (magnitude >= 1E-12 && magnitude < 1E27)
					{
						Assert.True(decimals[r][c] == decimal.Parse(expected, NumberStyles.Float, CultureInfo.InvariantCulture), $"{name} row {r + 1} column {c}: {value:R} reads as {decimals[r][c]}, its double rounds to {expected}");
					}
				}
			}
		}
	}

	[Theory]
	[MemberData(nameof(Twins))]
	public void ReadsEveryNumberAsItsTwinRounds(string file, string twin)
	{
		// Every number cell of the binary workbook and its twin whose texts differ (Excel's 17 digits against the shortest
		// round trip): the same decimal, and the same text converted to CSV.
		var ours = CorpusFiles.Read(file, out _);
		var theirs = CorpusFiles.Read(twin, out _);
		using var binary = ExcelWorkbook.Open(CorpusFiles.PathOf(file));
		using var plain = ExcelWorkbook.Open(CorpusFiles.PathOf(twin));
		var differing = 0;
		foreach (var sheet in ours.Keys.Where(theirs.ContainsKey))
		{
			// The same double in other text; a cell whose double differs is a listed difference of its own (a stored subnormal).
			var cells = ours[sheet].Where(c => c.Value.Kind == SheetCellKind.Number && theirs[sheet].TryGetValue(c.Key, out var other) && other.Kind == SheetCellKind.Number
				&& other.Text != c.Value.Text && Double(other.Text) == Double(c.Value.Text)).Select(c => c.Key).ToList();
			if (cells.Count == 0)
			{
				continue;
			}

			var ourValues = Cells(binary, sheet);
			var theirValues = Cells(plain, sheet);
			foreach (var cell in cells)
			{
				var where = $"{file} {new SheetLocation(sheet).Cell(cell.Column, cell.Row)}: {ours[sheet][cell].Text} against {theirs[sheet][cell].Text}";
				Assert.Equal(ours[sheet][cell].Text, ourValues[cell].Text);
				Assert.Equal(theirs[sheet][cell].Text, theirValues[cell].Text);
				Assert.True(ourValues[cell].Decimal == theirValues[cell].Decimal, $"{where}: decimals {ourValues[cell].Decimal} and {theirValues[cell].Decimal}");
				var range = new ExcelReaderOptions { Range = $"{SheetLocation.Quote(sheet)}!{CellReference.ColumnName(cell.Column)}{cell.Row.ToString(CultureInfo.InvariantCulture)}", Csv = NoHeader.Csv };
				var ourText = ToCsv(File.ReadAllBytes(CorpusFiles.PathOf(file)), range)[0][0];
				var theirText = ToCsv(File.ReadAllBytes(CorpusFiles.PathOf(twin)), range)[0][0];
				Assert.True(ExactRounding.SameNumber(ourText, theirText), $"{where}: converted {ourText} and {theirText}");
				differing++;
			}
		}

		output.WriteLine($"{file} against {twin}: {differing} number cells whose texts differ, each read and converted alike");
	}

	[Theory]
	[MemberData(nameof(CorpusWorkbooks))]
	public void ReadsEveryNumberAsItsDoubleRounds(string file)
	{
		// Every number cell of every workbook in the corpus, saved formula values among them: its decimal, where decimal
		// holds it, and its text converted to CSV, where it has more than 15 digits, are its double's exact 15 digits; a
		// binary's shortest text as an .xlsx's 17 digits or 16. A subnormal is left out: a binary's reads as its stored
		// value's shortest text (the user's choice of 2026-12-01), which has fewer digits than its exact value needs. So is a
		// text past the largest double, which some producers write (ExcelAnswersTests.Overflow): it has no double to round.
		// A date's, a time's or a duration's serial read as a decimal rounds as a number does (the review's R1); its text is
		// its ISO date, converted unrounded. The counts name the texts halfway at the 15th digit, and those now down, whose
		// stored text's own rule took them up.
		var cells = CorpusFiles.Read(file, out _);
		using var workbook = CorpusFiles.OpenWorkbook(file);
		var numbers = 0;
		var serials = 0;
		var converted = 0;
		var halfway = 0;
		var down = 0;
		var serialHalfway = 0;
		var serialDown = 0;
		foreach (var sheet in cells.Keys)
		{
			var valueCells = cells[sheet].Where(c => c.Value.Kind is SheetCellKind.Number or SheetCellKind.DateNumber or SheetCellKind.Duration && IsNormal(Double(c.Value.Text))).ToList();
			if (valueCells.Count == 0)
			{
				continue;
			}

			var values = Cells(workbook, sheet);
			foreach (var pair in valueCells)
			{
				var cell = pair.Key;
				var stored = pair.Value;
				var number = stored.Kind == SheetCellKind.Number;
				var value = Double(stored.Text);
				var expected = Reference(value);
				var where = $"{file} {new SheetLocation(sheet).Cell(cell.Column, cell.Row)} ({stored.Kind}): {stored.Text}";
				if (number)
				{
					Assert.Equal(stored.Text, values[cell].Text);
				}

				var magnitude = Math.Abs(value);
				if (magnitude >= 1E-12 && magnitude < 1E27)
				{
					var rounded = decimal.Parse(expected, NumberStyles.Float, CultureInfo.InvariantCulture);
					Assert.True(values[cell].Decimal == rounded, $"{where} reads as {values[cell].Decimal}, its double rounds to {expected}");
					if (ExactRounding.IsHalfway(stored.Text))
					{
						var below = Math.Abs(rounded) < Math.Abs(decimal.Parse(stored.Text, NumberStyles.Float, CultureInfo.InvariantCulture));
						halfway++;
						down += below ? 1 : 0;
						serialHalfway += number ? 0 : 1;
						serialDown += !number && below ? 1 : 0;
					}
				}

				if (number && SignificantDigits(stored.Text) > Digits)
				{
					var text = ToCsv(workbook, $"{SheetLocation.Quote(sheet)}!{CellReference.ColumnName(cell.Column)}{cell.Row.ToString(CultureInfo.InvariantCulture)}");
					Assert.True(ExactRounding.SameNumber(expected, text), $"{where} converts to {text}, its double rounds to {expected}");
					converted++;
				}

				numbers += number ? 1 : 0;
				serials += number ? 0 : 1;
			}
		}

		output.WriteLine($"{file}: {numbers} numbers and {serials} dates and durations read as their doubles round, {converted} numbers of more than 15 digits converted so; {halfway} halfway, {down} of them down, of which dates and durations {serialHalfway}, {serialDown} down");
	}

	[Theory]
	[MemberData(nameof(HalfwaySerials))]
	public void ReadsADateOrDurationAsItsDoubleRounds(string file, string sheet, string reference, string stored, string expected)
	{
		// The review's R1: a date's, time's or duration's serial read as a decimal rounds as a number does, from its double's
		// exact value, so 45426.69761314815 (exactly 45426.6976131481496850...) is 45426.6976131481, which the stored text's
		// own rule took up to ...482. Its text, converted to CSV, is its ISO date, as before.
		var row = long.Parse(reference.Substring(1), CultureInfo.InvariantCulture);
		var cell = CorpusFiles.Read(file, out _)[sheet][(row, Spec.ColumnOf(reference))];
		Assert.Equal(stored, cell.Text);
		Assert.True(cell.Kind is SheetCellKind.DateNumber or SheetCellKind.Duration, $"{cell.Kind}");
		Assert.True(ExactRounding.IsHalfway(stored));
		var value = decimal.Parse(expected, NumberStyles.Float, CultureInfo.InvariantCulture);
		Assert.Equal(value, decimal.Parse(Reference(Double(stored)), NumberStyles.Float, CultureInfo.InvariantCulture));

		using var workbook = CorpusFiles.OpenWorkbook(file);
		using var reader = workbook.OpenReader(new ExcelReaderOptions { Range = $"{sheet}!{reference}", Csv = NoHeader.Csv });
		Assert.True(reader.Read());
		Assert.Equal(value, reader.Parse<decimal>(0));
		Assert.NotEqual(stored, reader.GetString(0));
	}

	[Theory]
	[InlineData("xlsx")]
	[InlineData("xlsb")]
	[InlineData("xls")]
	public void ReadsACraftedNumberTextAsItsValue(string format)
	{
		// The review's B1 and R3 in a workbook: an .xlsx's number text whose exponent and digits offset each other, a million
		// zeros apart (a few KB zipped), is the number the double parser reads. The digit reader stopped adding an exponent's
		// digits at 100,000, so at 15 digits the tie's exact comparison overran its integers (ToCsv, decimal and integer reads
		// threw IndexOutOfRangeException), and at other counts the text read as about 10^-900000. An .xlsb and an .xls hold
		// the same doubles, 9.615446724749845 (below its half) and 1234567890123455 (exactly halfway), and read alike.
		var zeros = new string('0', 1_000_000);
		var big = format == "xlsx" ? "0." + zeros + "9615446724749845E+1000001" : "9.615446724749845";
		var bigInteger = format == "xlsx" ? "9615446724749845" + zeros + "E-1000015" : "9.615446724749845";
		var tie = format == "xlsx" ? "0." + zeros + "1234567890123455E+1000016" : "1234567890123455";
		var workbook = Workbook(format, Spec.Rows(
			Spec.Row(1, Spec.T("A1", "Amount"), Spec.T("B1", "Whole")),
			Spec.Row(2, Spec.N("A2", big), Spec.N("B2", tie)),
			Spec.Row(3, Spec.N("A3", bigInteger), Spec.N("B3", big))));

		foreach (var (digits, fraction, whole) in new[] { (15, "9.61544672474984", "1234567890123450"), (14, "9.6154467247498", "1234567890123500") })
		{
			var options = NoHeader with { SignificantDigits = digits };
			var csv = ToCsv(workbook, options);
			Assert.Equal(["Amount", "Whole"], csv[0]);
			Assert.True(ExactRounding.SameNumber(fraction, csv[1][0]) && ExactRounding.SameNumber(whole, csv[1][1]), $"{format} at {digits}: {csv[1][0]}, {csv[1][1]}");
			Assert.True(ExactRounding.SameNumber(fraction, csv[2][0]) && ExactRounding.SameNumber(fraction, csv[2][1]), $"{format} at {digits}: {csv[2][0]}, {csv[2][1]}");

			using var reader = ExcelReader.Create(new MemoryStream(workbook, false), options);
			Assert.True(reader.Read());
			Assert.True(reader.Read());
			Assert.Equal(decimal.Parse(fraction, CultureInfo.InvariantCulture), reader.Parse<decimal>(0));
			Assert.Equal(long.Parse(whole, CultureInfo.InvariantCulture), reader.Parse<long>(1));
			Assert.Equal(decimal.Parse(whole, CultureInfo.InvariantCulture), reader.Parse<decimal>(1));
			Assert.False(reader.TryParse<long>(0, out _));
			Assert.IsType<FormatException>(Record.Exception(() => reader.Parse<long>(0)));
			Assert.True(reader.Read());
			Assert.True(reader.TryParse<decimal>(0, out var first) & reader.TryParse<decimal>(1, out var second));
			var expected = decimal.Parse(fraction, CultureInfo.InvariantCulture);
			Assert.Equal((expected, expected), (first, second));
		}

		// The import: a record of both, and a cell that isn't whole, named with its text as converted.
		var result = ExcelReader.Import<RoundedNumbers>(new MemoryStream(workbook, false));
		var record = Assert.Single(result.Records);
		Assert.Equal((9.61544672474984m, 1234567890123450L), (record.Amount, record.Whole));
		var error = Assert.Single(result.Errors);
		Assert.Equal(("Data!B3", "Whole"), (error.Location, error.Column));
		Assert.True(ExactRounding.SameNumber("9.61544672474984", error.Value!), error.Value);
		Assert.IsType<FormatException>(error.Exception);
	}

	[Fact]
	public void ReadsANumberPastEveryTypesRangeAsSo()
	{
		// An .xlsx's number text whose power of ten is past 2^30, of a saturated exponent's digits (however many), its digits'
		// offset or both, is far past every type's range, as the double parser reads it too: a decimal overflows or is 0, an
		// integer overflows or isn't whole, and the conversion writes the stored text, whose exponent of 10 digits or more
		// a rounded text doesn't write.
		var zeros = new string('0', 1_000_000);
		var above = new[] { "1.2345678901234567E+1000000000", "-1.2345678901234567E+99999999999999999999", "0." + zeros + "12345678901234567E+4294967296123" };
		var below = new[] { "1.2345678901234567E-1000000000", "1.2345678901234567E-99999999999999999999", "12345678901234567" + zeros + "E-4294967296123" };
		var cells = above.Concat(below).ToArray();
		var workbook = Workbook("xlsx", Spec.Rows(
			Spec.Row(1, Spec.T("A1", "Amount"), Spec.T("B1", "Whole")),
			Spec.Row(2, [.. cells.Select((text, i) => Spec.N($"{CellReference.ColumnName(i)}2", text))])));

		var csv = ToCsv(workbook);
		Assert.Equal(cells, csv[1]);
		using var reader = ExcelReader.Create(new MemoryStream(workbook, false), NoHeader);
		Assert.True(reader.Read());
		Assert.True(reader.Read());
		for (var i = 0; i < cells.Length; i++)
		{
			var large = i < above.Length;
			Assert.True(CoreFloats.TryParseDouble(Encoding.ASCII.GetBytes(cells[i]), out var value));
			Assert.Equal(large ? double.PositiveInfinity : 0, Math.Abs(value));
			Assert.Equal(value, reader.Parse<double>(i));
			Assert.Equal(!large, reader.TryParse<decimal>(i, out var number));
			Assert.Equal(0m, number);
			Assert.False(reader.TryParse<long>(i, out _));
			Assert.IsType(large ? typeof(OverflowException) : typeof(FormatException), Record.Exception(() => reader.Parse<long>(i)));
			if (large)
			{
				Assert.IsType<OverflowException>(Record.Exception(() => reader.Parse<decimal>(i)));
			}
		}

		// The import names each cell, with its stored text.
		var result = ExcelReader.Import<RoundedNumbers>(new MemoryStream(workbook, false));
		Assert.Empty(result.Records);
		Assert.Equal([("Data!A2", "Amount", above[0], typeof(OverflowException)), ("Data!B2", "Whole", above[1], typeof(OverflowException))], result.Errors.Select(e => (e.Location, e.Column, e.Value, e.Exception.GetType())));
	}

	// .NET 10 only, in Release builds, as ExcelToCsvTests.AllocatesTheSameForAnyNumberOfRows: on .NET 8, the unoptimized
	// (tier 0) code of core's double parser, which a halfway text's rounding starts with, allocates until the JIT optimizes it.
#if NET10_0_OR_GREATER
	[OptimizedFact]
	public void RoundsHalfwayNumbersWithoutAllocating()
	{
		// An .xlsb of numbers halfway at the 15th digit, converted to CSV and read as decimals: each takes its double's exact
		// value (CsvCells.RoundsHalfUp and ExactDecimal.Compare), on the stack, so 10,000 rows allocate as 100 do.
		var random = new Random(28);
		var rows = new List<double[]>();
		for (var r = 0; r < 10_000; r++)
		{
			var row = new double[5];
			for (var c = 0; c < row.Length; c++)
			{
				do
				{
					row[c] = ExactRounding.RandomScaled(random, -5, 5);
				}
				while (!ExactRounding.IsHalfway(CoreFloats.Text(row[c])));
			}

			rows.Add(row);
		}

		var binary = Spec.Rows([.. rows.Select((row, r) => Spec.Row(
			r + 1,
			[.. row.Select((value, c) => Spec.N($"{CellReference.ColumnName(c)}{(r + 1).ToString(CultureInfo.InvariantCulture)}", value.ToString("R", CultureInfo.InvariantCulture)))]))]);
		var workbook = XlsbPackage.Sheet(XlsbSheets.Of(binary)).ToArray();
		long Allocated(int count)
		{
			var options = NoHeader with { Range = $"A1:E{count.ToString(CultureInfo.InvariantCulture)}" };
			long allocated;
			using (var reader = ExcelReader.Create(new MemoryStream(workbook, false), options))
			using (var writer = CsvWriter.Create(Stream.Null))
			{
				// The first record warms the reader's and the writer's buffers.
				Assert.True(reader.Read());
				var before = GC.GetAllocatedBytesForCurrentThread();
				ExcelConvert.ToCsv(reader, writer);
				allocated = GC.GetAllocatedBytesForCurrentThread() - before;
			}

			using (var reader = ExcelReader.Create(new MemoryStream(workbook, false), options))
			{
				Assert.True(reader.Read());
				var sum = 0m;
				var before = GC.GetAllocatedBytesForCurrentThread();
				while (reader.Read())
				{
					for (var i = 0; i < reader.FieldCount; i++)
					{
						sum += reader.Parse<decimal>(i) / 1_000_000m;
					}
				}

				allocated += GC.GetAllocatedBytesForCurrentThread() - before;
				Assert.NotEqual(0m, sum);
			}

			return allocated;
		}

		// Each size is measured twice, and the smaller kept, as ExcelToCsvTests.AllocatesTheSameForAnyNumberOfRows does.
		Allocated(10_000);
		var few = Math.Min(Allocated(100), Allocated(100));
		var many = Math.Min(Allocated(10_000), Allocated(10_000));
		Assert.True(many - few < 4096, $"100 rows allocated {few:N0} bytes and 10,000 rows {many:N0}.");
	}
#endif

	/// <summary>A double's 15 significant digits by its exact value, as <c>d.dddE+n</c>.</summary>
	/// <param name="value">The double.</param>
	/// <returns>The text.</returns>
	private static string Reference(double value)
	{
		var (significand, exponent) = ExactRounding.Round(value, Digits);

		return ExactRounding.Text(value < 0, significand, exponent);
	}

	/// <summary>
	/// A sheet of numbers as an <c>.xlsx</c> holding Excel's text of each (<see cref="ExcelText"/>), and as an <c>.xlsb</c>
	/// and an <c>.xls</c> holding the doubles, written by the tests' builders: some of the <c>.xls</c>'s cells are formulas
	/// with the numbers as their saved values (<see cref="XlsSheets.IsFormula"/>).
	/// </summary>
	/// <param name="rows">The rows' numbers.</param>
	/// <returns>Each format's name and workbook.</returns>
	private static List<(string Name, byte[] Workbook)> Workbooks(IReadOnlyList<double[]> rows)
	{
		SheetSpec Sheet(Func<double, string> text) => Spec.Rows([.. rows.Select((row, r) => Spec.Row(
			r + 1,
			[.. row.Select((value, c) => Spec.N($"{CellReference.ColumnName(c)}{(r + 1).ToString(CultureInfo.InvariantCulture)}", text(value)))]))]);

		var binary = Sheet(value => value.ToString("R", CultureInfo.InvariantCulture));

		return [("xlsx", Workbook("xlsx", Sheet(ExcelText))), ("xlsb", Workbook("xlsb", binary)), ("xls", Workbook("xls", binary))];
	}

	/// <summary>A sheet, <c>Data</c>, as a workbook of a format, written by the tests' builders.</summary>
	/// <param name="format"><c>xlsx</c>, <c>xlsb</c> or <c>xls</c>.</param>
	/// <param name="sheet">The sheet's cells: an <c>.xlsx</c> holds each number's text, a binary the double it reads as.</param>
	/// <returns>The workbook.</returns>
	private static byte[] Workbook(string format, SheetSpec sheet) => format switch
	{
		"xlsx" => TestPackage.Workbook(new TestSheet("Data", xml: sheet.Xml())).ToArray(),
		"xlsb" => XlsbPackage.Sheet(XlsbSheets.Of(sheet)).ToArray(),
		_ => XlsBook.Compound(XlsBook.Stream(XlsGlobals.Of("Data"), XlsSheets.Of(sheet))),
	};

	/// <summary>
	/// The text Excel stores a double with in an <c>.xlsx</c>: its 17 significant digits, nearest, the zeros after the last
	/// other digit left out; so a 17th digit of 0 after a 5 makes a text halfway at the 15th, as <c>excel/orders-1000.xlsx</c>
	/// holds <c>3.811271164478395</c> (exactly 3.8112711644783949793...).
	/// </summary>
	/// <param name="value">The double.</param>
	/// <returns>The text.</returns>
	private static string ExcelText(double value) => ExactRounding.Nearest(value, 17);

	/// <summary>A workbook converted to CSV, its records' fields.</summary>
	/// <param name="workbook">The workbook.</param>
	/// <param name="options">The read's options, or <see cref="NoHeader"/>.</param>
	/// <returns>Each record's fields.</returns>
	private static List<string[]> ToCsv(byte[] workbook, ExcelReaderOptions? options = null)
	{
		using var csv = new MemoryStream();
		ExcelConvert.ToCsv(new MemoryStream(workbook, false), csv, new ExcelToCsvOptions { Excel = options ?? NoHeader });

		return [.. Encoding.UTF8.GetString(csv.ToArray()).Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0).Select(line => line.Split(','))];
	}

	/// <summary>One cell of an open workbook converted to CSV, as <see cref="ExcelConvert.ToCsv(CsvReader, CsvWriter)"/> converts a sheet.</summary>
	/// <param name="workbook">The workbook.</param>
	/// <param name="range">The cell, with its sheet's name.</param>
	/// <returns>The cell's text.</returns>
	private static string ToCsv(ExcelWorkbook workbook, string range)
	{
		using var text = new StringWriter(CultureInfo.InvariantCulture);
		using (var reader = workbook.OpenReader(new ExcelReaderOptions { Range = range, Csv = NoHeader.Csv }))
		{
			using var writer = CsvWriter.Create(text, leaveOpen: true);
			ExcelConvert.ToCsv(reader, writer);
		}

		return text.ToString().TrimEnd('\r', '\n');
	}

	/// <summary>Reads each record of a workbook's first sheet.</summary>
	/// <typeparam name="T">What each record gives.</typeparam>
	/// <param name="workbook">The workbook.</param>
	/// <param name="read">Reads a record.</param>
	/// <returns>Each record's result.</returns>
	private static List<T> Read<T>(byte[] workbook, Func<CsvReader, T> read)
	{
		using var reader = ExcelReader.Create(new MemoryStream(workbook, false), NoHeader);
		var results = new List<T>();
		while (reader.Read())
		{
			results.Add(read(reader));
		}

		return results;
	}

	/// <summary>Each cell of a sheet read through the public reader: its text and its decimal, by row and 0-based column.</summary>
	/// <param name="workbook">The workbook.</param>
	/// <param name="sheet">The sheet's name.</param>
	/// <returns>The cells.</returns>
	private static Dictionary<(long Row, int Column), (string Text, decimal? Decimal)> Cells(ExcelWorkbook workbook, string sheet)
	{
		var options = new ExcelReaderOptions { Csv = new CsvReaderOptions { HasHeader = false, SkipEmptyLines = false, TrackLineNumbers = true } };
		using var reader = workbook.OpenReader(sheet, options);
		var cells = new Dictionary<(long, int), (string, decimal?)>();
		while (reader.Read())
		{
			for (var i = 0; i < reader.FieldCount; i++)
			{
				cells[(reader.LineNumber, i)] = (reader.GetString(i), reader.TryParse<decimal>(i, out var value) ? value : null);
			}
		}

		return cells;
	}

	/// <summary>A number's text read as a double by core's parser.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The double, or NaN for text that isn't a number.</returns>
	private static double Double(string text) => CoreFloats.TryParseDouble(Encoding.ASCII.GetBytes(text), out var value) ? value : double.NaN;

	/// <summary>Whether a double is 0 or normal: finite, and not smaller than the smallest normal double.</summary>
	/// <param name="value">The double.</param>
	/// <returns>Whether it is.</returns>
	private static bool IsNormal(double value) => value == 0 || (Math.Abs(value) >= ExactRounding.MinNormal && !double.IsInfinity(value) && !double.IsNaN(value));

	/// <summary>The significant digits of a number's text: those from its first digit not 0 to its last not 0.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The count.</returns>
	private static int SignificantDigits(string text) => text.Split('E', 'e')[0].TrimStart('-').Replace(".", "").Trim('0').Length;
}
