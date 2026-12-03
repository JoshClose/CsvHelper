#if NET
using System.Globalization;
using System.IO.Compression;
using CsvHelper.Benchmarks;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Compound;

namespace CsvHelper.Excel.Tests.Bench;

/// <summary>
/// The binary workbook writer of the Excel benchmarks (<c>bench/CsvHelper.Benchmarks/ExcelBinaryWorkbook.cs</c>, Phase 10's
/// step 19), checked against the benchmarks' <c>.xlsx</c> writers, which their own tests check against Excel: its
/// <c>.xlsb</c> and <c>.xls</c> of the package assets and the orders read through CsvHelper.Excel as the <c>.xlsx</c> of the
/// same rows do, a number's digits aside (decision 27); its formulas read as their saved values and as their text; its
/// sheets are listed in order; and its <c>.xls</c> holds no more than the grid. The builders' option it writes the shared
/// strings with keeps a string that fits in a record whole, as Excel does; its <c>.xls</c> formulas' records and its
/// header cells' formats are Excel's; and the open's workbooks of one sheet and of many hold the same shared strings.
/// </summary>
public class ExcelBinaryWorkbookTests
{
	/// <summary>The records of each data set the tests write.</summary>
	private const int Records = 2_000;

	/// <summary>The options of a read of formulas as their text.</summary>
	private static readonly ExcelReaderOptions FormulaText = new() { Formulas = ExcelFormulas.FormulaText };

	/// <summary>The options of a read of the text Excel shows.</summary>
	private static readonly ExcelReaderOptions Formatted = new() { Text = ExcelText.Formatted };

	/// <summary>Gets both binary formats, as theory data.</summary>
	public static TheoryData<ExcelFileFormat> Formats => [ExcelFileFormat.Xlsb, ExcelFileFormat.Xls];

	[Theory]
	[MemberData(nameof(Formats))]
	public void WritesThePackageAssetsAsTheirXlsxReads(ExcelFileFormat format)
	{
		var records = PackageAssets(Records);
		var twin = Write(stream => ExcelTextWorkbook.Write(stream, "PackageAssets", records, ExcelStrings.Shared, CompressionLevel.Fastest));
		var copy = Write(format, [ExcelBinaryWorkbook.TextSheet("PackageAssets", records)], ExcelBinaryWorkbook.TextStyles);

		using (var workbook = ExcelWorkbook.Open(new MemoryStream(copy, false)))
		using (var twinWorkbook = ExcelWorkbook.Open(new MemoryStream(twin, false)))
		{
			Assert.Equal(format, workbook.Format);
			Assert.Equal(["PackageAssets"], workbook.Sheets.Select(s => s.Name));
			Assert.Equal($"A1:Y{Records + 1}", workbook.Sheets[0].Dimension?.ToString());
			Assert.Equal(twinWorkbook.Sheets[0].Dimension?.ToString(), workbook.Sheets[0].Dimension?.ToString());
		}

		var expected = Fields(twin);
		Assert.Equal(Records + 1, expected.Count);
		Assert.Equal(expected, Fields(copy));
		Assert.Equal(expected, Fields(copy, Formatted));
	}

	[Theory]
	[MemberData(nameof(Formats))]
	public void WritesTheOrdersAsTheirXlsxReads(ExcelFileFormat format)
	{
		var orders = ExcelOrders.Generate(Records);
		var rows = ExcelOrders.Rows(orders);
		var twin = Write(stream => ExcelTypedWorkbook.Write(stream, ExcelOrders.SheetName, rows, ExcelOrders.Formats, CompressionLevel.Fastest));
		var (sheet, styles) = ExcelBinaryWorkbook.TypedSheet(ExcelOrders.SheetName, rows, ExcelOrders.Formats);
		var copy = Write(format, [sheet], styles);

		using (var workbook = ExcelWorkbook.Open(new MemoryStream(copy, false)))
		using (var twinWorkbook = ExcelWorkbook.Open(new MemoryStream(twin, false)))
		{
			Assert.Equal(format, workbook.Format);
			Assert.Equal(twinWorkbook.Sheets[0].Dimension?.ToString(), workbook.Sheets[0].Dimension?.ToString());
		}

		// The orders typed, the text Excel shows (the dates in their format), and every field's text but a number's digits:
		// the .xlsx holds Excel's 15 or 17 digits, a binary number reads as its shortest round trip (decision 27).
		Assert.Equal(Orders(orders), Orders(Read(copy, reader => reader.GetRecords<OrderRecord>().ToList())));
		Assert.Equal(Fields(twin, Formatted), Fields(copy, Formatted));
		Assert.Equal(Fields(twin).Select(ByValue), Fields(copy).Select(ByValue));
		Assert.NotEqual(Fields(twin), Fields(copy));
	}

	[Theory]
	[MemberData(nameof(Formats))]
	public void WritesRunsOfNumbersAsTheirXlsxReads(ExcelFileFormat format)
	{
		// Runs of numbers an RK holds (an .xls's MulRk, each cell its own format), one alone, and numbers no RK holds.
		var rows = new List<object?[]> { new object?[] { "Count", "Price", "Cents", "Name", "Rate", "Big", "Ratio" } };
		for (var i = 0; i < 100; i++)
		{
			rows.Add([(double)i, i + 0.25, i * 100.0, i % 7 == 0 ? null : "x", 1.5 + i, i * 1_000_000_007.0, i / 3.0]);
		}

		string?[] formats = [null, "0.00", null, null, "0.0%", null, null];
		var twin = Write(stream => ExcelTypedWorkbook.Write(stream, "Numbers", rows, formats, CompressionLevel.Fastest));
		var (sheet, styles) = ExcelBinaryWorkbook.TypedSheet("Numbers", rows, formats);
		var copy = Write(format, [sheet], styles);

		Assert.Equal(Fields(twin).Select(ByValue), Fields(copy).Select(ByValue));
		Assert.Equal(Fields(twin, Formatted), Fields(copy, Formatted));
	}

	[Theory]
	[MemberData(nameof(Formats))]
	public void WritesFormulasWithTheirValuesAndTheirText(ExcelFileFormat format)
	{
		var orders = ExcelOrders.Generate(300);
		var (sheet, styles) = ExcelBinaryWorkbook.TypedSheet(ExcelOrders.SheetName, ExcelBinaryWorkbook.FormulaRows(orders), ExcelOrders.Formats);
		var copy = Write(format, [sheet], styles);

		using var values = ExcelReader.Create(new MemoryStream(copy, false));
		using var texts = ExcelReader.Create(new MemoryStream(copy, false), FormulaText);
		Assert.Equal([.. ExcelOrders.Header, "Taxed", "Weighted"], values.Headers);
		for (var i = 0; i < orders.Length; i++)
		{
			Assert.True(values.Read());
			Assert.True(texts.Read());
			var row = (i + 2).ToString(CultureInfo.InvariantCulture);
			Assert.Equal(Math.Round((double)orders[i].Total * 1.2, 2, MidpointRounding.AwayFromZero), values.Parse<double>(12));
			Assert.Equal(orders[i].Weight * orders[i].Quantity, values.Parse<double>(13));
			Assert.Equal($"=ROUND(F{row}*1.2,2)", texts.GetString(12));
			Assert.Equal($"=G{row}*H{row}", texts.GetString(13));
			Assert.Equal(values.GetString(5), texts.GetString(5));
		}

		Assert.False(values.Read());
		Assert.False(texts.Read());
	}

	[Theory]
	[MemberData(nameof(Formats))]
	public void WritesSheetsInOrder(ExcelFileFormat format)
	{
		var records = PackageAssets(40);
		var shorter = records.Take(11).ToList();
		var copy = Write(format, [.. new[] { records, shorter, records }.Select((r, i) => ExcelBinaryWorkbook.TextSheet($"Sheet{i + 1}", r))], ExcelBinaryWorkbook.TextStyles);
		var twin = Write(stream => ExcelTextWorkbook.Write(stream, "Sheet", shorter, ExcelStrings.Shared, CompressionLevel.Fastest));

		using var workbook = ExcelWorkbook.Open(new MemoryStream(copy, false));
		Assert.Equal(["Sheet1", "Sheet2", "Sheet3"], workbook.Sheets.Select(s => s.Name));
		using var reader = workbook.OpenReader("Sheet2");
		var fields = new List<string> { string.Join("|", reader.Headers) };
		while (reader.Read())
		{
			fields.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(reader.GetString)));
		}

		Assert.Equal(Fields(twin), fields);
	}

	[Fact]
	public void RefusesAnXlsPastTheGrid()
	{
		List<object?[]> wide = [[.. Enumerable.Range(0, ExcelBinaryWorkbook.XlsGridColumns + 1).Select(i => (object?)(double)i)]];
		var tall = PackageAssets(ExcelBinaryWorkbook.XlsGridRows);

		Assert.Throws<NotSupportedException>(() => Write(ExcelFileFormat.Xls, [new BinarySheet("Wide", wide, (_, _) => 0)], ExcelBinaryWorkbook.TextStyles));
		Assert.Throws<NotSupportedException>(() => Write(ExcelFileFormat.Xls, [ExcelBinaryWorkbook.TextSheet("Tall", tall)], ExcelBinaryWorkbook.TextStyles));
		Assert.Equal(ExcelFileFormat.Xlsb, ExcelWorkbook.Open(new MemoryStream(Write(ExcelFileFormat.Xlsb, [new BinarySheet("Wide", wide, (_, _) => 0)], ExcelBinaryWorkbook.TextStyles), false)).Format);
	}

	[Fact]
	public void KeepsEachStringThatFitsInARecordWholeWhenAsked()
	{
		// Strings of 0 to 6 characters and of 30 to 39, Latin-1 and UTF-16, some with a rich text run or 5 bytes of phonetic
		// data, cut into Continues of 12 to 40 bytes. With the option a string that fits in a record is never cut and a longer
		// one is cut in its characters alone, as Excel's files show (XlsWorkbookTests.WritesTheSharedStringsAsExcelDoes);
		// without it, both are.
		var strings = Enumerable.Range(0, 80)
			.Select(i => new SstString(new string((char)((i % 3 == 0 ? 0x3B1 : 'a') + (i % 20)), i % 11 == 10 ? 30 + (i % 10) : i % 7), Runs: i % 5 == 1 ? 1 : 0, Phonetic: i % 5 == 2 ? 5 : 0))
			.ToList();
		var (cut, crossed, longCut) = (0, 0, 0);
		for (var maxBody = 12; maxBody <= 40; maxBody++)
		{
			Assert.Equal(strings.Select(s => s.Text), Walk(XlsBook.SharedStrings(strings, maxBody, wholeStrings: true), out var kept, out var spans));
			Assert.Equal(0, kept);
			Assert.All(strings.Zip(spans), p => Assert.True(!p.Second || Size(p.First) > maxBody, $"\"{p.First.Text}\" cut in records of {maxBody} bytes"));
			longCut += strings.Zip(spans).Count(p => p.Second);
			Assert.Equal(strings.Select(s => s.Text), Walk(XlsBook.SharedStrings(strings, maxBody), out var split, out var splitSpans));
			cut += split;
			crossed += strings.Zip(splitSpans).Count(p => p.Second && Size(p.First) <= maxBody);

			// The library reads them, a Continue starting with a string's header; a row of an empty string is an empty record,
			// which the reader skips.
			var shared = XlsBook.SharedStrings(strings, maxBody, wholeStrings: true);
			Assert.Equal(strings.Select(s => s.Text).Where(t => t.Length > 0), ReadCells(shared, strings.Count));
		}

		Assert.True(longCut > 0, "With the option, some string longer than a record is cut.");
		Assert.True(cut > 0 && crossed > 0, "Without the option, some header and some string that fits in a record are cut.");
	}

	[Fact]
	public async Task WritesTheXlsSharedStringsAsExcelDoes()
	{
		// The writer's SST (step 19x's review, R1): the orders' strings (GUIDs, names, notes) over several Continues, none of them
		// cut between records, as Excel keeps a string that fits in a record whole, and as Sylvan needs a header whole.
		var orders = ExcelOrders.Generate(Records);
		var (sheet, styles) = ExcelBinaryWorkbook.TypedSheet(ExcelOrders.SheetName, ExcelOrders.Rows(orders), ExcelOrders.Formats);
		var shared = SharedStringRecords(await WorkbookStream(Write(ExcelFileFormat.Xls, [sheet], styles)));

		var strings = Walk(shared, out var cut, out var spans);
		Assert.True(XlsBook.Records(shared).Count() > 3, "The strings fill more than three records.");
		Assert.True(strings.Count > Records, $"{strings.Count} strings");
		Assert.Equal(0, cut);
		Assert.DoesNotContain(true, spans);
	}

	[Fact]
	public async Task WritesTheXlsFormulasAndHeaderFormatsAsExcelDoes()
	{
		// The records no read shows (step 19x's review, N1): each of Weighted's cells a shared group's (fShrFmla, 0x0008, in
		// its Formula's grbit) and Taxed's not, the group's ShrFmla over N2:N{n + 1} after its anchor, and every header cell
		// in XF 15, Excel's default cell format, where the rows below have their column's.
		var orders = ExcelOrders.Generate(300);
		var (sheet, styles) = ExcelBinaryWorkbook.TypedSheet(ExcelOrders.SheetName, ExcelBinaryWorkbook.FormulaRows(orders), ExcelOrders.Formats);
		var records = XlsBook.Records(await WorkbookStream(Write(ExcelFileFormat.Xls, [sheet], styles))).ToList();

		var formulas = records.Where(r => r.Type == Biff8Type.Formula).Select(r => (Row: BitConverter.ToUInt16(r.Body, 0), Column: BitConverter.ToUInt16(r.Body, 2), Flags: BitConverter.ToUInt16(r.Body, 14))).ToList();
		Assert.Equal(2 * orders.Length, formulas.Count);
		Assert.All(formulas, f => Assert.Equal(f.Column == 13 ? 0x0008 : 0, f.Flags & 0x0008));
		Assert.Equal(Enumerable.Range(1, orders.Length), formulas.Where(f => f.Column == 13).Select(f => (int)f.Row));

		var group = Assert.Single(records, r => r.Type == Biff8Type.SharedFormula);
		Assert.Equal(new byte[] { 1, 0, (byte)(orders.Length & 0xFF), (byte)(orders.Length >> 8), 13, 13 }, group.Body.Take(6));
		var anchor = records.FindIndex(r => r.Type == Biff8Type.Formula && BitConverter.ToUInt16(r.Body, 0) == 1 && BitConverter.ToUInt16(r.Body, 2) == 13);
		Assert.Equal(Biff8Type.SharedFormula, records[anchor + 1].Type);

		var cells = records.Where(r => r.Type is Biff8Type.LabelSst or Biff8Type.Number or Biff8Type.Rk or Biff8Type.BoolErr or Biff8Type.Formula)
			.Select(r => (Row: BitConverter.ToUInt16(r.Body, 0), Format: BitConverter.ToUInt16(r.Body, 4))).ToList();
		Assert.Equal(14, cells.Count(c => c.Row == 0));
		Assert.All(cells.Where(c => c.Row == 0), c => Assert.Equal(15, c.Format));
		Assert.Contains(cells, c => c.Row > 0 && c.Format != 15);
	}

	[Fact]
	public async Task WritesTheOpenBenchmarksWorkbooksWithTheSameSharedStrings()
	{
		// ExcelBinaryOpen's workbooks (step 19x's review, B1): the same copies of the rows on one sheet or on a sheet a copy
		// hold the same SST, byte for byte, and so differ in their sheets alone; each reads as its copies.
		var records = PackageAssets(50);
		var one = ExcelBinaryWorkbook.CopiesSheets(records, 4, 1);
		var four = ExcelBinaryWorkbook.CopiesSheets(records, 4, 4);
		Assert.Equal(["Sheet1"], one.Select(s => s.Name));
		Assert.Equal(["Sheet1", "Sheet2", "Sheet3", "Sheet4"], four.Select(s => s.Name));
		Assert.Throws<ArgumentOutOfRangeException>(() => ExcelBinaryWorkbook.CopiesSheets(records, 4, 3));

		var streams = new List<byte[]>();
		foreach (var sheets in new[] { one, four })
		{
			var copy = Write(ExcelFileFormat.Xls, sheets, ExcelBinaryWorkbook.TextStyles);
			streams.Add(await WorkbookStream(copy));
			using var workbook = ExcelWorkbook.Open(new MemoryStream(copy, false));
			Assert.Equal(sheets.Select(s => s.Name), workbook.Sheets.Select(s => s.Name));
			var fields = new List<string>();
			foreach (var listed in workbook.Sheets)
			{
				using var reader = workbook.OpenReader(listed.Name, new ExcelReaderOptions { Csv = new CsvReaderOptions { HasHeader = false } });
				while (reader.Read())
				{
					fields.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(reader.GetString)).TrimEnd('|'));
				}
			}

			Assert.Equal(Enumerable.Range(0, 4).SelectMany(_ => records).Select(r => string.Join("|", r).TrimEnd('|')), fields);
		}

		Assert.Equal(SharedStringRecords(streams[0]), SharedStringRecords(streams[1]));
		Assert.Equal(4, XlsBook.Records(streams[1]).Count(r => r.Type == Biff8Type.BoundSheet));
	}

	/// <summary>NCsvPerf's header and its first rows, repeated, as the generator gives them to the writers.</summary>
	/// <param name="rows">The data rows.</param>
	/// <returns>The header, then the rows; an empty field has no cell.</returns>
	private static List<string[]> PackageAssets(int rows)
	{
		var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Bench", "PackageAssets.csv"));
		var records = new List<string[]>(rows + 1);
		records.Add([.. ExcelReport.Fields.Select(f => f.Name)]);
		for (var i = 0; i < rows; i++)
		{
			records.Add(lines[i % lines.Length].Split(','));
		}

		return records;
	}

	/// <summary>Writes a workbook to bytes.</summary>
	/// <param name="write">Writes the workbook to a stream.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Write(Action<Stream> write)
	{
		using var stream = new MemoryStream();
		write(stream);

		return stream.ToArray();
	}

	/// <summary>Writes a binary workbook to bytes.</summary>
	/// <param name="format">The format.</param>
	/// <param name="sheets">The sheets.</param>
	/// <param name="styles">The styles.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Write(ExcelFileFormat format, List<BinarySheet> sheets, BinaryStyles styles) => Write(stream =>
	{
		if (format == ExcelFileFormat.Xlsb)
		{
			ExcelBinaryWorkbook.WriteXlsb(stream, sheets, styles, CompressionLevel.Fastest);
		}
		else
		{
			ExcelBinaryWorkbook.WriteXls(stream, sheets, styles);
		}
	});

	/// <summary>Reads a workbook's first sheet.</summary>
	/// <typeparam name="T">The result's type.</typeparam>
	/// <param name="workbook">The workbook's bytes.</param>
	/// <param name="read">Reads the sheet.</param>
	/// <returns>What it read.</returns>
	private static T Read<T>(byte[] workbook, Func<CsvReader, T> read)
	{
		using var reader = ExcelReader.Create(new MemoryStream(workbook, false));

		return read(reader);
	}

	/// <summary>A workbook's first sheet: its header, then each record, the fields joined with <c>|</c>.</summary>
	/// <param name="workbook">The workbook's bytes.</param>
	/// <param name="options">The read's options, or <see langword="null"/> for the defaults.</param>
	/// <returns>The lines.</returns>
	private static List<string> Fields(byte[] workbook, ExcelReaderOptions? options = null)
	{
		using var reader = ExcelReader.Create(new MemoryStream(workbook, false), options);
		var lines = new List<string> { string.Join("|", reader.Headers) };
		while (reader.Read())
		{
			lines.Add(string.Join("|", Enumerable.Range(0, reader.FieldCount).Select(reader.GetString)));
		}

		return lines;
	}

	/// <summary>A line of fields with each number as its value's shortest round trip.</summary>
	/// <param name="line">The fields joined with <c>|</c>.</param>
	/// <returns>The line.</returns>
	private static string ByValue(string line) =>
		string.Join("|", line.Split('|').Select(f => double.TryParse(f, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value.ToString("R", CultureInfo.InvariantCulture) : f));

	/// <summary>Orders as tuples of their members, for equality.</summary>
	/// <param name="orders">The orders.</param>
	/// <returns>The tuples.</returns>
	private static List<string> Orders(IEnumerable<OrderRecord> orders) =>
		[.. orders.Select(o => FormattableString.Invariant($"{o.Id}|{o.CustomerId}|{o.Customer}|{o.OrderDate:O}|{o.ShippedAt:O}|{o.Total}|{o.Weight:R}|{o.Quantity}|{o.Paid}|{o.Status}|{o.Sku}|{o.Notes}"))];

	/// <summary>
	/// Walks an <c>SST</c>'s records as [MS-XLS] lays its strings out: each string's header (its count, its flags, and its
	/// runs' and phonetic bytes' counts when it has them), then its characters, which go on after a flags byte in a
	/// <c>Continue</c>, then its runs and phonetic bytes.
	/// </summary>
	/// <param name="records">The <c>SST</c> and its <c>Continue</c>s, with their headers.</param>
	/// <param name="cut">The strings whose header is cut between two records, or whose first character isn't in its header's record.</param>
	/// <param name="spans">Whether each string runs on into a record after the one it starts in.</param>
	/// <returns>The strings.</returns>
	private static List<string> Walk(byte[] records, out int cut, out List<bool> spans)
	{
		var bodies = XlsBook.Records(records).Select(r => r.Body).ToList();
		var (part, at) = (0, 8);
		var unique = BitConverter.ToInt32(bodies[0], 4);
		var strings = new List<string>();
		cut = 0;
		spans = [];
		for (var s = 0; s < unique; s++)
		{
			if (at == bodies[part].Length)
			{
				part++;
				at = 0;
			}

			var start = part;

			// A record's end inside the header comes after its first byte, since one at the string's start was passed above.
			var header = new List<byte>();
			var split = false;
			var length = 3;
			while (header.Count < length)
			{
				if (at == bodies[part].Length)
				{
					part++;
					at = 0;
					split = true;
				}

				header.Add(bodies[part][at++]);
				if (header.Count == 3)
				{
					length += ((header[2] & 0x08) != 0 ? 2 : 0) + ((header[2] & 0x04) != 0 ? 4 : 0);
				}
			}

			var count = header[0] | (header[1] << 8);
			var wide = (header[2] & 1) != 0;
			var runs = (header[2] & 0x08) != 0 ? header[3] | (header[4] << 8) : 0;
			var phonetic = (header[2] & 0x04) != 0 ? BitConverter.ToInt32([.. header.Skip(length - 4)], 0) : 0;
			if (split || (count > 0 && bodies[part].Length - at < (wide ? 2 : 1)))
			{
				cut++;
			}

			var text = new System.Text.StringBuilder();
			while (text.Length < count)
			{
				if (at == bodies[part].Length)
				{
					part++;
					wide = (bodies[part][0] & 1) != 0;
					at = 1;
				}

				text.Append(wide ? (char)(bodies[part][at] | (bodies[part][at + 1] << 8)) : (char)bodies[part][at]);
				at += wide ? 2 : 1;
			}

			// The runs and the phonetic data, which go on in a Continue without a flags byte.
			for (var rest = (4 * runs) + phonetic; rest > 0; rest--)
			{
				if (at == bodies[part].Length)
				{
					part++;
					at = 0;
				}

				at++;
			}

			strings.Add(text.ToString());
			spans.Add(part != start);
		}

		return strings;
	}

	/// <summary>A shared string's whole size: its header, its characters, its runs and its phonetic bytes.</summary>
	/// <param name="text">The string.</param>
	/// <returns>The bytes.</returns>
	private static int Size(SstString text)
	{
		var wide = text.Utf16 ?? text.Text.Any(c => c > 0xFF);

		return 3 + (text.Runs > 0 ? 2 : 0) + (text.Phonetic > 0 ? 4 : 0) + (text.Text.Length * (wide ? 2 : 1)) + (4 * text.Runs) + text.Phonetic;
	}

	/// <summary>Reads an <c>.xls</c>'s <c>Workbook</c> stream.</summary>
	/// <param name="xls">The compound file's bytes.</param>
	/// <returns>The stream's bytes.</returns>
	private static async Task<byte[]> WorkbookStream(byte[] xls)
	{
		using var compound = await Compounds.OpenAsync(xls, false);

		return await Compounds.ReadAsync(compound, "Workbook", false);
	}

	/// <summary>The bytes of a <c>Workbook</c> stream's <c>SST</c> and its <c>Continue</c>s, with their headers.</summary>
	/// <param name="stream">The stream.</param>
	/// <returns>The records' bytes.</returns>
	private static byte[] SharedStringRecords(byte[] stream)
	{
		var records = XlsBook.Records(stream).ToList();
		var first = records.FindIndex(r => r.Type == Biff8Type.SharedStrings);
		var chain = records.Skip(first).TakeWhile((r, i) => i == 0 || r.Type == Biff8Type.Continue).ToList();
		var last = chain[chain.Count - 1];

		return stream.AsSpan(chain[0].Offset, last.Offset + 4 + last.Body.Length - chain[0].Offset).ToArray();
	}

	/// <summary>Reads the texts of a workbook whose sheet has a cell of each shared string, one a row, through CsvHelper.Excel.</summary>
	/// <param name="shared">The <c>SST</c> and its <c>Continue</c>s.</param>
	/// <param name="count">The strings.</param>
	/// <returns>The cells' texts.</returns>
	private static List<string> ReadCells(byte[] shared, int count)
	{
		var cells = Enumerable.Range(0, count).Select(i => XlsBook.Record(Biff8Type.LabelSst, XlsSheets.SharedCell(i, 0, i))).ToArray();
		var sheet = XlsBook.Substream(XlsBook.Worksheet, [XlsBook.Record(Biff8Type.Dimensions, XlsSheets.Dimensions(0, count, 0, 1)), .. cells]);
		var stream = XlsBook.Stream(XlsGlobals.Of("Data") with { Strings = shared }, sheet);
		var file = new TestCompoundFile().Add("Workbook", stream).ToArray();
		var options = new ExcelReaderOptions { Csv = new CsvReaderOptions { HasHeader = false } };
		using var reader = ExcelReader.Create(new MemoryStream(file, false), options);
		var texts = new List<string>();
		while (reader.Read())
		{
			texts.Add(reader.GetString(0));
		}

		return texts;
	}
}
#endif
