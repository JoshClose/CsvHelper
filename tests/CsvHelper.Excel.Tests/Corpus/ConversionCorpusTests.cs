using System.Globalization;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// <c>.xlsx</c> → CSV over the corpus (Phase 6): every worksheet of every workbook of every producer, and of every readable
/// binary workbook, an encrypted <c>.xls</c> with its password (Phase 10's step 17b), converted by
/// <see cref="ExcelConvert.ToCsvFiles"/>, reads back as the sheet reader reads it; and converting Excel's own orders
/// allocates the same for a hundred rows as for a thousand.
/// </summary>
public class ConversionCorpusTests
{
	/// <summary>Every record a row, the header's too, so that the CSV and the reader are compared record for record.</summary>
	private static readonly ExcelReaderOptions EveryRow = new() { Csv = new CsvReaderOptions { HasHeader = false } };

	/// <summary>Every workbook, sync and async, as theory data.</summary>
	public static IEnumerable<object[]> WorkbookModes => CorpusTests.WorkbookModes;

	[Theory]
	[MemberData(nameof(WorkbookModes))]
	[MemberData(nameof(CorpusFiles.BinaryModes), MemberType = typeof(CorpusFiles))]
	public async Task ConvertsEveryWorksheetAsTheReaderReadsIt(string file, bool async)
	{
		var folder = Path.Combine(Path.GetTempPath(), $"CsvHelper.Excel.Tests.{Guid.NewGuid():N}");
		try
		{
			var options = new ExcelToCsvOptions { Excel = CorpusFiles.Options(file, EveryRow) };
			var paths = async
				? await ExcelConvert.ToCsvFilesAsync(CorpusFiles.PathOf(file), folder, options)
				: ExcelConvert.ToCsvFiles(CorpusFiles.PathOf(file), folder, options);
			using var workbook = CorpusFiles.OpenWorkbook(file);
			var sheets = workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet).ToList();
			var kinds = CorpusFiles.Read(file, out _);
			Assert.Equal(sheets.Count, paths.Count);
			foreach (var (sheet, path) in sheets.Zip(paths, (s, p) => (s, p)))
			{
				using var expected = workbook.OpenReader(sheet, EveryRow);
				using var csv = CsvReader.FromFile(path, new CsvReaderOptions { HasHeader = false });
				var cells = kinds[sheet.Name];
				var records = 0;
				while (expected.Read())
				{
					records++;
					Assert.True(csv.Read(), $"{sheet.Name}: the CSV ends before record {records}");
					Assert.True(expected.FieldCount == csv.FieldCount, $"{sheet.Name}: record {records} has {expected.FieldCount} fields, and the CSV's {csv.FieldCount}");
					for (var i = 0; i < csv.FieldCount; i++)
					{
						// A number cell is rounded to 15 significant digits; every other field is the reader's text, and so is a
						// number cell whose text isn't a number (a producer's #N/A). The record's row is its line, empty rows being
						// skipped, and field i is column i.
						var text = csv.GetString(i);
						var number = cells.TryGetValue((expected.LineNumber, i), out var cell) && cell.Kind == SheetCellKind.Number && TryDouble(expected.GetString(i), out _);
						Assert.True(
							number ? SameNumber(expected, i, text) : expected.GetString(i) == text,
							$"{new SheetLocation(sheet.Name).Cell(i, expected.LineNumber)}: {(number ? "the number " : "")}{CellValue.Show(expected.GetString(i))} written as {CellValue.Show(text)}");
					}
				}

				Assert.False(csv.Read(), $"{sheet.Name}: the CSV has more than the reader's {records} records");
			}
		}
		finally
		{
			if (Directory.Exists(folder))
			{
				Directory.Delete(folder, true);
			}
		}
	}

	[Fact]
	public void RefusesALongerFieldOfTheSameDouble()
	{
		// Phase 10's step 17b's review, R2: fidelity.xls's Numbers!B18, 1.2345678901234500731E-15 stored, is below 1E-14,
		// where the double is compared. Its 15 digits pass; 17 that parse to the same double don't, nor does another number.
		Assert.Equal(15, SignificantDigits("1.23456789012345E-15"));
		Assert.Equal(17, SignificantDigits("1.2345678901234501E-15"));
		Assert.Equal(3, SignificantDigits("-1.23E-15"));
		Assert.Equal(3, SignificantDigits("123000"));
		Assert.Equal(2, SignificantDigits("0.00012"));
		Assert.Equal(15, SignificantDigits("1.79769313486232E+308"));
		Assert.Equal(0, SignificantDigits("0"));

		using var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf("excel/fidelity.xls"));
		using var reader = workbook.OpenReader("Numbers", EveryRow);
		while (reader.Read())
		{
			if (reader.LineNumber == 18)
			{
				break;
			}
		}

		Assert.Equal(18, reader.LineNumber);
		Assert.Equal("1.23456789012345E-15", reader.GetString(1));
		Assert.True(SameNumber(reader, 1, "1.23456789012345E-15"));
		Assert.False(SameNumber(reader, 1, "1.2345678901234501E-15"));
		Assert.False(SameNumber(reader, 1, "1.23456789012346E-15"));
	}

	// .NET 10 and Release builds only, as ExcelToCsvTests.AllocatesTheSameForAnyNumberOfRows.
#if NET10_0_OR_GREATER
	[OptimizedFact]
	public void AllocatesTheSameForAHundredOrdersAsForAThousand() => AssertAllocatesTheSame(EveryRow);

	/// <summary>
	/// Under <see cref="ExcelText.Formatted"/> too: each cell's shown text is rendered into the conversion's room, or the
	/// reader's own buffer, and each format is compiled once, so that no row allocates (Phase 8's step 5).
	/// </summary>
	[OptimizedFact]
	public void AllocatesTheSameForAHundredFormattedOrdersAsForAThousand() => AssertAllocatesTheSame(EveryRow with { Text = ExcelText.Formatted });

	/// <summary>Checks that converting 100 of Excel's orders allocates within 4 KiB of converting 1,000.</summary>
	/// <param name="options">The reader's options.</param>
	private static void AssertAllocatesTheSame(ExcelReaderOptions options)
	{
		// Excel's own orders: dates, numbers, booleans and shared strings. Opening the workbook allocates the same either way.
		var path = CorpusFiles.PathOf("excel/orders-1000.xlsx");
		string last;
		using (var workbook = ExcelWorkbook.Open(path))
		using (var reader = workbook.OpenReader(options))
		{
			Assert.True(reader.Read());
			last = CellReference.ColumnName(reader.FieldCount - 1);
		}

		long Allocated(int rows)
		{
			using var reader = ExcelReader.FromFile(path, options with { Range = $"A1:{last}{rows + 1}" });
			using var writer = CsvWriter.Create(Stream.Null);

			// The first record warms the reader's and the writer's buffers.
			Assert.True(reader.Read());
			var before = GC.GetAllocatedBytesForCurrentThread();
			ExcelConvert.ToCsv(reader, writer);

			return GC.GetAllocatedBytesForCurrentThread() - before;
		}

		// Each size is measured twice, and the smaller kept: the runtime allocates once on the thread at a moment the JIT's
		// tiering sets (OSR with dynamic PGO), which can fall in one pass but not in both, where an allocation per row would
		// be in both. See ExcelToCsvTests.AllocatesTheSameForAnyNumberOfRows.
		Allocated(1000);
		var few = Math.Min(Allocated(100), Allocated(100));
		var many = Math.Min(Allocated(1000), Allocated(1000));
		Assert.True(many - few < 4096, $"100 orders allocated {few:N0} bytes and 1,000 orders {many:N0}.");
	}
#endif

	/// <summary>
	/// Whether a number cell's CSV field is its value rounded to 15 significant digits: the same as the reader's
	/// <see cref="decimal"/>, which it rounds so, within 1E-14 to 1E+20; and beyond, a field of at most 15 significant digits
	/// that is the double rounded to 15 digits. Below 1E-14, 15 significant digits pass a decimal's 28 decimal places: the
	/// reader's decimal is the one nearest the stored double (the fidelity probe's 1.2345678901234500731E-15 is
	/// 0.0000000000000012345678901235, its tail past the 28th place 0.507 of a unit), while the field's 15 digits, which
	/// drop that tail, parse to an exact tie that <see cref="decimal.TryParse(string, NumberStyles, IFormatProvider, out decimal)"/>
	/// rounds to even (...1234). So the double is compared there, and the digits counted, since a longer field could parse
	/// to the same double (Phase 10's step 17b and its review's R2).
	/// </summary>
	/// <param name="reader">The sheet's reader, on the record.</param>
	/// <param name="index">The field.</param>
	/// <param name="text">The CSV's field.</param>
	/// <returns>Whether it is.</returns>
	private static bool SameNumber(CsvReader reader, int index, string text)
	{
		if (!TryDouble(reader.GetString(index), out var number) || !TryDouble(text, out var written))
		{
			return false;
		}

		if (number == 0 || Math.Abs(number) is >= 1E-14 and < 1E+20)
		{
			return decimal.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var exact) && exact == reader.Parse<decimal>(index);
		}

		return SignificantDigits(text) <= 15 && TryDouble(number.ToString("E14", CultureInfo.InvariantCulture), out var rounded) && written == rounded;
	}

	/// <summary>The significant digits of a number's text: its mantissa's digits, without the zeros that lead or end them.</summary>
	/// <param name="text">The text, such as <c>-1.23E-15</c> or <c>123000</c>.</param>
	/// <returns>The count: 3 for both of those.</returns>
	private static int SignificantDigits(string text)
	{
		var exponent = text.IndexOfAny(['E', 'e']);
		var mantissa = exponent < 0 ? text : text.Substring(0, exponent);

		return string.Concat(mantissa.Where(char.IsDigit)).Trim('0').Length;
	}

	/// <summary>
	/// Reads a number as a double, a number past a double's range as an infinity, as .NET reads it: the largest doubles
	/// round to 15 digits past it (<c>1.79769313486232E+308</c>, as Excel shows <see cref="double.MaxValue"/>), which
	/// .NET Framework's parsing refuses.
	/// </summary>
	/// <param name="text">The text.</param>
	/// <param name="value">The number.</param>
	/// <returns>Whether the text is a number.</returns>
	private static bool TryDouble(string text, out double value)
	{
		if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
		{
			return true;
		}

		var digits = text.TrimStart('-');
		var exponent = digits.IndexOfAny(['E', 'e']);
		if (exponent > 0 && decimal.TryParse(digits.Substring(0, exponent), NumberStyles.Float, CultureInfo.InvariantCulture, out _)
			&& int.TryParse(digits.Substring(exponent + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var power) && power > 300)
		{
			value = text[0] == '-' ? double.NegativeInfinity : double.PositiveInfinity;

			return true;
		}

		return false;
	}
}
