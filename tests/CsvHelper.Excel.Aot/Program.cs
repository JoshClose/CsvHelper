using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel.Aot;

/// <summary>
/// Phase 5's NativeAOT check: writes a sheet of <see cref="Order"/>, whose <see cref="ExcelSheetAttribute"/> and
/// <see cref="ExcelColumnAttribute"/>s CsvHelper.Excel reads through reflection, checks that the workbook has what they
/// say (its title, table, frozen column, widths, formats, hidden column and links), and reads the orders back, by the
/// header's row and by finding it. Published with NativeAOT, a member the trimmer dropped would lose its look or its value.
/// Phase 6's conversions too: the orders as CSV converted to a sheet, its columns' types inferred and through
/// <see cref="Order"/>, and each sheet back to CSV. And Phase 9's segment scanning: a sheet read under
/// <c>ParallelEnumerate</c>, its rows past the first megabyte in segments on threads of their own; and its parallel deflate
/// and parallel writing: the same sheet written with <see cref="ExcelWriterOptions.CompressionThreads"/>, and by
/// <c>ParallelWriteRecords</c> and <c>ParallelWrite</c>. And Phase 9's step 11: the sheet read asynchronously, and written by
/// <c>ParallelWriteRecordsAsync</c> and <c>ParallelWriteAsync</c> to a stream that forbids synchronous writes; written with
/// <see cref="ExcelStrings.Shared"/> and read back through the reader's chunks of shared strings; with hidden rows, which
/// <see cref="ExcelReaderOptions.SkipHiddenRows"/> skips by a raw search; stored (<see cref="CompressionLevel.NoCompression"/>);
/// and read under a <see cref="ExcelReaderOptions.MaxUncompressedSize"/> that trips in a worker of <c>ParallelEnumerate</c>.
/// And Phase 10's step 18: corpus workbooks embedded as resources, the encrypted ones read through their passwords, and a
/// plain <c>.xlsb</c> and <c>.xls</c> read with their formulas as text too (<see cref="Embedded"/>).
/// </summary>
internal static class Program
{
	/// <summary>Excel's export of <c>excel/basic.xlsx</c>'s <c>Data</c>, its first four rows and three columns, as its encrypted copies hold it.</summary>
	private const string BasicRows = "Kind,Value,More\r\ntext,plain text,x\r\ninteger,42,\r\ndecimal,3.25,\r\n";

	/// <summary>
	/// Excel's export of <c>excel/text.xlsb</c>'s and <c>excel/text.xls</c>'s <c>Text!A32:B44</c> (the same in both, and in
	/// <c>text.xlsx</c>'s): each formula's label, and its value.
	/// </summary>
	private const string TextRows =
		"name,1\r\nquoted sheet,7\r\n3-D ref,21\r\n3-D range of sheets,#NAME?\r\nstructured,6\r\nstructured cols,13.5\r\nstructured headers,3\r\n" +
		"structured all,4\r\nintersection,2\r\nunion,4\r\numinus,-1\r\nuplus,1\r\npercent op,0.01\r\n";

	/// <summary>
	/// <see cref="TextRows"/> with formulas as text, as <c>text.xlsx</c>'s twin stores them: a name, a quoted sheet, 3-D
	/// references, a name joined to a reference by the range operator, structured references, the intersection and union
	/// operators, the signs and <c>%</c>.
	/// </summary>
	private const string TextFormulas =
		"name,=Rate*2\r\nquoted sheet,='Other Sheet'!A1\r\n3-D ref,=Data!A1+Data!$B$2\r\n3-D range of sheets,=SUM(Data:'Other Sheet'!A1)\r\n" +
		"structured,=SUM(Orders[Qty])\r\nstructured cols,=SUM(Orders[[Qty]:[Price]])\r\nstructured headers,=COUNTA(Orders[#Headers])\r\nstructured all,=ROWS(Orders[#All])\r\n" +
		"intersection,=K1:K2 K2:L2\r\nunion,\"=SUM((K1,K3))\"\r\numinus,=-K1\r\nuplus,=+K1\r\npercent op,=K1%\r\n";

	/// <summary>
	/// <see cref="TextFormulas"/> as <c>text.xls</c> holds them: its structured references as the ranges Excel saved them as
	/// (the tests' listed differences, <c>FormulaTwinTests.XlsDifferences</c>), an <c>.xls</c> holding none.
	/// </summary>
	private const string TextXlsFormulas =
		"name,=Rate*2\r\nquoted sheet,='Other Sheet'!A1\r\n3-D ref,=Data!A1+Data!$B$2\r\n3-D range of sheets,=SUM(Data:'Other Sheet'!A1)\r\n" +
		"structured,=SUM(Data!$D$2:$D$4)\r\nstructured cols,=SUM(Data!$D$2:$E$4)\r\nstructured headers,=COUNTA(Data!$D$1:$F$1)\r\nstructured all,=ROWS(Data!$D$1:$F$4)\r\n" +
		"intersection,=K1:K2 K2:L2\r\nunion,\"=SUM((K1,K3))\"\r\numinus,=-K1\r\nuplus,=+K1\r\npercent op,=K1%\r\n";

	/// <summary>The start of the message of the exception a read past <see cref="ExcelReaderOptions.MaxUncompressedSize"/> throws in the sheet of lines.</summary>
	private const string PastTheLimit = "Reading xl/worksheets/sheet1.xml takes the workbook past ExcelReaderOptions.MaxUncompressedSize";

	/// <summary>
	/// The bytes a read under <c>ParallelEnumerate</c> may stop short of, or past, the sequential read's records when a limit
	/// trips: a window's (64 KB, the reader's initial size) and a segment's (256 KB, its cut target).
	/// </summary>
	private const int TripTolerance = (64 + 256) * 1024;

	/// <summary>A row's element: its start tag's attributes, and its cells unless it is empty.</summary>
	private static readonly Regex RowElement = new("<row(?<start>(?: [^>]*?)?)(?:/>|>(?<cells>.*?)</row>)", RegexOptions.Singleline | RegexOptions.CultureInvariant);

	/// <summary>A cell's element in a row: its start tag's attributes, and the rest.</summary>
	private static readonly Regex CellElement = new("<c(?<start>(?: [^>]*?)?)(?:/>|>.*?</c>)", RegexOptions.Singleline | RegexOptions.CultureInvariant);

	/// <summary>
	/// The workbooks the app embeds (its csproj's <c>EmbeddedResource</c> items, by their corpus paths), each with its
	/// password, if any, and what it reads as (<see cref="Embedded"/>): Phase 10's step 18p's four encrypted ones, three
	/// copies of <c>excel/basic.xlsx</c>'s <c>Data</c> and Excel's one cell under its default password; and step 18x's plain
	/// <c>excel/text.xlsb</c> and <c>excel/text.xls</c>, of no password, a block of their formulas read as values and as text,
	/// so that the formula decompiler runs under NativeAOT in both layouts.
	/// </summary>
	private static readonly EmbeddedWorkbook[] EmbeddedWorkbooks =
	[
		new("excel/encrypted.xlsx", "secret", ExcelFileFormat.Xlsx, BasicRows),
		new("encrypted/libreoffice.xlsx", "secret", ExcelFileFormat.Xlsx, BasicRows),
		new("encrypted/excel.xlsb", "secret", ExcelFileFormat.Xlsb, BasicRows),
		new("encrypted/excel-velvet.xls", "VelvetSweatshop", ExcelFileFormat.Xls, "protected\r\n") { OpensWithout = true },
		new("excel/text.xlsb", null, ExcelFileFormat.Xlsb, TextRows) { Range = "Text!A32:B44", FormulaCsv = TextFormulas },
		new("excel/text.xls", null, ExcelFileFormat.Xls, TextRows) { Range = "Text!A32:B44", FormulaCsv = TextXlsFormulas },
	];

	/// <summary>Writes, checks and reads back the orders.</summary>
	/// <returns>A task whose result is 0 when everything is as written, else 1.</returns>
	private static async Task<int> Main()
	{
		Order[] orders =
		[
			new() { Id = 1, Customer = "Ada", Placed = new DateTime(2024, 1, 15), Total = 1234.5m, Paid = true, Site = new Uri("https://example.com/ada"), Note = "first" },
			new() { Id = 2, Customer = "Grace", Placed = new DateTime(2024, 2, 29), Total = 0.25m, Paid = false, Site = null, Note = null },
		];

		using var stream = new MemoryStream();
		using (var workbook = ExcelWorkbookWriter.Create(stream, leaveOpen: true))
		{
			workbook.WriteSheet("Orders", orders);
		}

		var bytes = stream.ToArray();
		var problems = new List<string>();
		var sheet = Entry(bytes, "xl/worksheets/sheet1.xml");
		var styles = Entry(bytes, "xl/styles.xml");
		var table = Entry(bytes, "xl/tables/table1.xml");
		var title = CellXml(sheet, "A1");
		if (title is null || !title.StartsWith("<c s=\"", StringComparison.Ordinal))
		{
			problems.Add($"The workbook's title's cell, A1, has no style of its own: {title ?? "no cell"}.");
		}

		Expect(problems, sheet, "<mergeCell ref=\"A1:G1\"/>", "the title's merge");
		Expect(problems, sheet, "<pane xSplit=\"1\" ySplit=\"2\"", "the frozen header and first column");
		Expect(problems, sheet, "<col min=\"2\" max=\"2\" width=\"20.7109375\"", "the customer's width");
		Expect(problems, sheet, "hidden=\"1\"", "the hidden note");
		Expect(problems, sheet, "<hyperlink ref=\"F3\"", "the site's link");
		Expect(problems, styles, "formatCode=\"yyyy-mm-dd\"", "the date's format");
		Expect(problems, styles, "<xf numFmtId=\"4\"", "the total's format, Excel's built-in #,##0.00");
		Expect(problems, table, "name=\"Orders\"", "the table's name");
		Expect(problems, table, "<tableStyleInfo name=\"TableStyleLight9\"", "the table's style");

		foreach (var header in new[] { ExcelHeaderRow.At(2), ExcelHeaderRow.Find<Order>() })
		{
			using var book = ExcelWorkbook.Open(new MemoryStream(bytes));
			using var reader = book.OpenReader(new ExcelReaderOptions { HeaderRow = header });
			var read = reader.GetRecords<Order>().ToList();
			if (!read.Select(Text).SequenceEqual(orders.Select(Text)))
			{
				problems.Add($"Read with {header}: {string.Join(" / ", read.Select(Text))}, not {string.Join(" / ", orders.Select(Text))}.");
			}
		}

		Convert(problems, orders);
		Template(problems);
		Shown(problems);
		var lines = Lines();
		var serial = WriteLines(lines, new ExcelWriterOptions(), 0, false);
		var chunked = WriteLines(lines, new ExcelWriterOptions { CompressionThreads = 4 }, 0, false);
		var sequential = ReadSequentially(serial, null);
		if (sequential.Error is not null)
		{
			problems.Add($"The sheet of lines read sequentially threw {sequential.Error}");
		}

		ReadInParallel(problems, lines, serial, sequential.Records);
		WriteInParallel(problems, lines, serial, chunked);
		await ReadAsynchronously(problems, lines, serial, sequential.Records);
		await WriteInParallelAsynchronously(problems, lines, serial, chunked);
		WriteShared(problems, lines);
		SkipHidden(problems, serial, sequential.Records);
		WriteStored(problems, lines, serial, sequential.Records);
		TripInParallel(problems, lines, serial);
		Embedded(problems);
		foreach (var problem in problems)
		{
			Console.Error.WriteLine(problem);
		}

		Console.WriteLine(problems.Count == 0 ? $"Wrote and read back {orders.Length} orders, with their look, in {bytes.Length:N0} bytes, converted them from CSV and back, wrote a template and imported a sheet of it, read and converted a sheet's shown text, read a sheet of {lines.Length:N0} rows in parallel and asynchronously, wrote it in chunks, in parallel, in parallel asynchronously, stored and with shared strings, skipped its hidden rows, and tripped a limit in a worker; and read {EmbeddedWorkbooks.Length} embedded workbooks, {EmbeddedWorkbooks.Count(w => w.Password is not null)} through their passwords." : $"{problems.Count} problems.");

		return problems.Count == 0 ? 0 : 1;
	}

	/// <summary>
	/// Phase 6's conversions: the orders as CSV converted to a sheet, its columns' types inferred, and through
	/// <see cref="Order"/>, whose attributes give it their look; then each sheet back to CSV.
	/// </summary>
	/// <param name="problems">Takes what isn't as converted.</param>
	/// <param name="orders">The orders, which the second sheet must read back as.</param>
	private static void Convert(List<string> problems, Order[] orders)
	{
		const string csv =
			"Id,Customer,Placed,Total,Paid,Site,Note\r\n" +
			"1,Ada,2024-01-15,1234.5,true,https://example.com/ada,first\r\n" +
			"2,Grace,2024-02-29,0.25,FALSE,,\r\n";

		// Inferred: numbers, dates, booleans and text, each column by its fields; an empty field at a record's end is no
		// cell. Each cell is found at its place, whether or not the sheet writes its reference.
		var inferred = ToExcel(csv, null);
		var sheet = Entry(inferred, "xl/worksheets/sheet1.xml");
		ExpectCell(problems, sheet, "A2", "<c><v>1</v></c>", "the first id, a number");
		ExpectCell(problems, sheet, "D3", "<c><v>0.25</v></c>", "the second total, a number");
		ExpectCell(problems, sheet, "E2", "<c t=\"b\"><v>1</v></c>", "the first order's paid, a boolean");
		ExpectCell(problems, sheet, "B2", "<c t=\"inlineStr\"><is><t>Ada</t></is></c>", "the first customer, text");
		ExpectCell(problems, sheet, "C3", "<c s=\"2\"><v>45351</v></c>", "the second order's date, 2024-02-29");
		ExpectCell(problems, sheet, "E3", "<c t=\"b\"><v>0</v></c>", "the second order's paid, the last with a value");
		foreach (var empty in new[] { "F3", "G3" })
		{
			if (CellXml(sheet, empty) is { } cell)
			{
				problems.Add($"The inferred sheet has a cell for an empty field at a record's end: {empty}, {cell}.");
			}
		}

		// Back to CSV: a boolean in capitals, as the reader gives typed cells.
		var back = ToCsv(inferred, null);
		var expected = csv.Replace(",true,", ",TRUE,", StringComparison.Ordinal);
		if (back != expected)
		{
			problems.Add($"The inferred sheet came back as {back}, not {expected}");
		}

		// Through Order: its title, table and look, and the orders, read by the header's row.
		var typed = ToExcel(csv, true);
		Expect(problems, Entry(typed, "xl/tables/table1.xml"), "name=\"Orders\"", "the converted sheet's table");
		using (var book = ExcelWorkbook.Open(new MemoryStream(typed)))
		{
			using var reader = book.OpenReader(new ExcelReaderOptions { HeaderRow = ExcelHeaderRow.At(2) });
			var read = reader.GetRecords<Order>().ToList();
			if (!read.Select(Text).SequenceEqual(orders.Select(Text)))
			{
				problems.Add($"Converted through Order: {string.Join(" / ", read.Select(Text))}, not {string.Join(" / ", orders.Select(Text))}.");
			}
		}

		var typedBack = ToCsv(typed, new ExcelReaderOptions { HeaderRow = ExcelHeaderRow.At(2) });
		if (typedBack != expected)
		{
			problems.Add($"The sheet of Order came back as {typedBack}, not {expected}");
		}
	}

	/// <summary>
	/// Phase 7's templates and import, as NativeAOT runs them: a template of an enum, a <see cref="bool"/> and a date,
	/// protected with a password, whose hash runs SHA-512; and the import of a sheet of tickets with three cells at fault.
	/// </summary>
	/// <param name="problems">Takes what is wrong.</param>
	private static void Template(List<string> problems)
	{
		using (var stream = new MemoryStream())
		{
			ExcelTemplate.Create<Ticket>(stream, new ExcelTemplateOptions { Sheet = new ExcelSheetOptions { Password = "secret" } });
			var sheet = Entry(stream.ToArray(), "xl/worksheets/sheet1.xml");
			Expect(problems, sheet, "<sheetProtection algorithmName=\"SHA-512\" hashValue=\"", "the template's password's hash");
			Expect(problems, sheet, "<formula1>\"Open,On hold,Closed\"</formula1>", "the status's dropdown, by its names as written");
			Expect(problems, sheet, "<formula1>\"TRUE,FALSE\"</formula1>", "the urgency's dropdown");
			Expect(problems, sheet, "<dataValidation type=\"date\"", "the due date's validation");
		}

		// A sheet users filled in: a row that reads, a row of three cells at fault, and a row that reads.
		using var filled = new MemoryStream();
		using (var workbook = ExcelWorkbookWriter.Create(filled, leaveOpen: true))
		{
			using var sheet = workbook.AddSheet("Ticket");
			foreach (var row in new[] { new[] { "Status", "Urgent", "Due" }, ["On hold", "TRUE", "2024-01-15"], ["Pending", "maybe", "soon"], ["Closed", "FALSE", "2024-02-01"] })
			{
				foreach (var field in row)
				{
					sheet.WriteField(field);
				}

				sheet.EndRecord();
			}
		}

		filled.Position = 0;
		var result = ExcelReader.Import<Ticket>(filled);
		var records = string.Join(" / ", result.Records.Select(t => $"{t.Status} {t.Urgent} {t.Due:yyyy-MM-dd}"));
		var errors = string.Join(" / ", result.Errors.Select(e => $"{e.Location} {e.Member} {e.Value}"));
		if (records != "OnHold True 2024-01-15 / Closed False 2024-02-01" || errors != "Ticket!A3 Ticket.Status Pending / Ticket!B3 Ticket.Urgent maybe / Ticket!C3 Ticket.Due soon" || !result.Complete)
		{
			problems.Add($"The import read {records}, with the errors {errors}, complete {result.Complete}.");
		}
	}

	/// <summary>
	/// Phase 8's displayed text, as NativeAOT runs it under invariant globalization: a sheet of <see cref="Reading"/>s, read
	/// with <see cref="ExcelText.Formatted"/>, gives each cell's text as Excel shows it, a locale code's month in English (the
	/// runtime has no German there), while typed members keep the values and a string member takes the shown text; and
	/// converts to CSV as shown.
	/// </summary>
	/// <param name="problems">Takes what isn't as shown.</param>
	private static void Shown(List<string> problems)
	{
		Reading[] readings = [new() { Taken = new DateTime(2024, 1, 15, 13, 30, 0), Total = 1234.5m, Part = 3.5, Note = "abc" }];
		using var stream = new MemoryStream();
		using (var workbook = ExcelWorkbookWriter.Create(stream, leaveOpen: true))
		{
			workbook.WriteSheet("Readings", readings);
		}

		var bytes = stream.ToArray();
		const string Expected = "Taken|Total|Part|Note / January 15, 2024 1:30 PM|1,234.50|3 1/2|Note: abc";
		var formatted = new ExcelReaderOptions { Text = ExcelText.Formatted, Csv = new CsvReaderOptions { HasHeader = false } };
		using (var book = ExcelWorkbook.Open(new MemoryStream(bytes)))
		{
			using var reader = book.OpenReader(formatted);
			var rows = new List<string>();
			while (reader.Read())
			{
				var fields = new string[reader.FieldCount];
				for (var i = 0; i < fields.Length; i++)
				{
					fields[i] = reader.GetString(i);
				}

				rows.Add(string.Join("|", fields));
			}

			if (string.Join(" / ", rows) != Expected)
			{
				problems.Add($"The shown text read {string.Join(" / ", rows)}, not {Expected}.");
			}
		}

		using (var book = ExcelWorkbook.Open(new MemoryStream(bytes)))
		{
			using var reader = book.OpenReader(new ExcelReaderOptions { Text = ExcelText.Formatted });
			var read = reader.GetRecords<Reading>().Single();
			// Typed members keep the values; a string member takes the shown text.
			if (read.Taken != readings[0].Taken || read.Total != readings[0].Total || read.Part != readings[0].Part || read.Note != "Note: abc")
			{
				problems.Add($"Read as shown text, the values were {read.Taken:O} {read.Total} {read.Part} {read.Note}.");
			}
		}

		using var input = new MemoryStream(bytes);
		using var output = new MemoryStream();
		ExcelConvert.ToCsv(input, output, new ExcelToCsvOptions { Excel = formatted });
		var csv = Encoding.UTF8.GetString(output.ToArray());
		const string ExpectedCsv = "Taken,Total,Part,Note\r\n\"January 15, 2024 1:30 PM\",\"1,234.50\",3 1/2,Note: abc\r\n";
		if (csv != ExpectedCsv)
		{
			problems.Add($"The shown text converted as {csv}, not {ExpectedCsv}");
		}
	}

	/// <summary>
	/// Phase 10's step 18 (recommendation 44 of the plan of steps 14 to 21): each embedded workbook
	/// (<see cref="EmbeddedWorkbooks"/>) opened from its resource, with its password if it has one, its format checked, its
	/// first rows (or the block its entry gives) read and converted to CSV as Excel exports them, and again with its formulas
	/// as text where the entry gives them; and, for an encrypted one, a wrong password and none told apart by
	/// <see cref="ExcelPasswordException.PasswordGiven"/>, or opening, where Excel's default password encrypts the workbook.
	/// So agile encryption's SHA-512, AES-256 and HMAC, standard encryption's SHA-1 and AES in ECB, an encrypted
	/// <c>.xlsb</c>, binary RC4's MD5 and RC4, and the formula decompiler of both binary layouts run under NativeAOT.
	/// </summary>
	/// <param name="problems">Takes what doesn't read as it should.</param>
	private static void Embedded(List<string> problems)
	{
		foreach (var embedded in EmbeddedWorkbooks)
		{
			using var resource = typeof(Program).Assembly.GetManifestResourceStream(embedded.Name);
			if (resource is null)
			{
				problems.Add($"{embedded.Name} isn't embedded.");

				continue;
			}

			using var copy = new MemoryStream();
			resource.CopyTo(copy);
			var bytes = copy.ToArray();
			var expected = embedded.Csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
			var columns = expected[0].Split(',').Length;
			var area = new ExcelReaderOptions { Password = embedded.Password, Range = embedded.Range ?? $"A1:{(char)('A' + columns - 1)}{expected.Length}", Csv = new CsvReaderOptions { HasHeader = false } };
			try
			{
				using (var workbook = ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = embedded.Password }))
				{
					if (workbook.Format != embedded.Format)
					{
						problems.Add($"{embedded.Name} opened as {workbook.Format}, not {embedded.Format}.");
					}

					using var reader = workbook.OpenReader(area);
					var read = new List<string>();
					while (reader.Read())
					{
						read.Add(string.Join(",", Enumerable.Range(0, reader.FieldCount).Select(reader.GetString)));
					}

					if (!read.SequenceEqual(expected))
					{
						problems.Add($"{embedded.Name}'s cells read {string.Join(" / ", read)}, not {string.Join(" / ", expected)}.");
					}
				}

				var csv = ToCsv(bytes, area with { Csv = new CsvReaderOptions() });
				if (csv != embedded.Csv)
				{
					problems.Add($"{embedded.Name} converted as {csv}, not {embedded.Csv}");
				}

				if (embedded.FormulaCsv is { } formulas)
				{
					var text = ToCsv(bytes, area with { Csv = new CsvReaderOptions(), Formulas = ExcelFormulas.FormulaText });
					if (text != formulas)
					{
						problems.Add($"{embedded.Name}'s formulas converted as {text}, not {formulas}");
					}
				}
			}
			catch (Exception e)
			{
				problems.Add($"{embedded.Name} {(embedded.Password is null ? "" : "with its password ")}threw {e.GetType().Name}: {e.Message}");
			}

			if (embedded.Password is null)
			{
				continue;
			}

			foreach (var wrong in new[] { embedded.Password + "x", null })
			{
				try
				{
					using var workbook = ExcelWorkbook.Open(new MemoryStream(bytes), new ExcelReaderOptions { Password = wrong });
					if (!embedded.OpensWithout)
					{
						problems.Add($"{embedded.Name} opened with {(wrong is null ? "no password" : "a wrong one")}.");
					}
				}
				catch (ExcelPasswordException e) when (!embedded.OpensWithout && e.PasswordGiven == (wrong is not null))
				{
				}
				catch (Exception e)
				{
					problems.Add($"{embedded.Name} with {(wrong is null ? "no password" : "a wrong one")} threw {e.GetType().Name}: {e.Message}");
				}
			}
		}
	}

	/// <summary>
	/// The lines of the sheet that Phase 9's parallel read reads and its parallel writes write: 60,000 of them, about 5 MB
	/// of XML, large enough for the defaults, since the internal switches that force small segments and chunks aren't
	/// visible to the app.
	/// </summary>
	/// <returns>The lines, numbered from 1.</returns>
	private static Line[] Lines()
	{
		var lines = new Line[60_000];
		for (var i = 0; i < lines.Length; i++)
		{
			lines[i] = new Line { Id = i + 1, Name = "line " + (i + 1).ToString(CultureInfo.InvariantCulture), Amount = (i + 1) * 0.25m };
		}

		return lines;
	}

	/// <summary>
	/// Phase 9's segment scanning, as NativeAOT runs it: the sheet of <see cref="Line"/>s, written without references as
	/// CsvHelper.Excel writes every sheet, whose rows past the first megabyte are cut into segments of 256 KB and scanned on
	/// threads of their own. Read under <c>ParallelEnumerate</c> at degree 4, as text and as records, the sheet gives the
	/// rows the sequential read gives, in order.
	/// </summary>
	/// <param name="problems">Takes what isn't as read sequentially.</param>
	/// <param name="lines">The lines.</param>
	/// <param name="bytes">The workbook of the lines, written serially.</param>
	/// <param name="sequential">Its records read sequentially, each its line and fields (<see cref="Fields"/>).</param>
	private static void ReadInParallel(List<string> problems, Line[] lines, byte[] bytes, List<string> sequential)
	{
		var size = Encoding.UTF8.GetByteCount(Entry(bytes, "xl/worksheets/sheet1.xml"));
		if (size < 3 * 1024 * 1024)
		{
			problems.Add($"The sheet of lines is {size:N0} bytes, too few for segments past its first megabyte.");
		}

		using (var book = ExcelWorkbook.Open(new MemoryStream(bytes)))
		{
			using var reader = book.OpenReader();
			var parallel = reader.ParallelEnumerate(r => Fields(r), 4).ToList();
			if (FirstDifference(sequential, parallel) is { } difference)
			{
				problems.Add($"Read in parallel, the sheet of lines differs from the sequential read: {difference}.");
			}
		}

		using (var book = ExcelWorkbook.Open(new MemoryStream(bytes)))
		{
			using var reader = book.OpenReader();
			var read = reader.ParallelEnumerate<Line>(4).ToList();
			if (WrongLines(read, lines) is var wrong && wrong > 0)
			{
				problems.Add($"Read in parallel as records, {read.Count:N0} lines of {lines.Length:N0}, {wrong:N0} of them not as written.");
			}
		}
	}

	/// <summary>
	/// Phase 9's step 11: the sheet of lines read asynchronously, as NativeAOT compiles the asynchronous paths, from a stream
	/// whose reads complete asynchronously (<see cref="YieldingStream"/>): opened by <see cref="ExcelWorkbook.OpenAsync(Stream, ExcelReaderOptions?, bool, CancellationToken)"/>
	/// and <see cref="ExcelWorkbook.OpenReaderAsync(ExcelReaderOptions?, CancellationToken)"/>, and read by
	/// <see cref="CsvReader.ReadAsync(CancellationToken)"/> as text and by <see cref="CsvReader.GetRecordsAsync{T}(CancellationToken)"/>
	/// as records, it gives the sequential read's records. Past the open, it reaches the stream by asynchronous reads only:
	/// the open reads the zip's central directory synchronously, through <see cref="ZipArchive.Entries"/> (3 reads, found on
	/// 2026-11-28), which <see cref="ZipArchive"/> on .NET 10 doesn't read in its asynchronous open.
	/// </summary>
	/// <param name="problems">Takes what isn't as read sequentially.</param>
	/// <param name="lines">The lines.</param>
	/// <param name="bytes">The workbook of the lines, written serially.</param>
	/// <param name="sequential">Its records read sequentially, each its line and fields (<see cref="Fields"/>).</param>
	/// <returns>A task.</returns>
	private static async Task ReadAsynchronously(List<string> problems, Line[] lines, byte[] bytes, List<string> sequential)
	{
		var text = new YieldingStream(bytes);
		var textOpened = 0;
		await using (var book = await ExcelWorkbook.OpenAsync(text))
		{
			textOpened = text.SyncReads;
			await using var reader = await book.OpenReaderAsync();
			var read = new List<string>();
			while (await reader.ReadAsync())
			{
				read.Add(Fields(reader));
			}

			if (FirstDifference(sequential, read) is { } difference)
			{
				problems.Add($"Read asynchronously, the sheet of lines differs from the sequential read: {difference}.");
			}
		}

		var records = new YieldingStream(bytes);
		var recordsOpened = 0;
		await using (var book = await ExcelWorkbook.OpenAsync(records))
		{
			recordsOpened = records.SyncReads;
			await using var reader = await book.OpenReaderAsync();
			var read = new List<Line>();
			await foreach (var line in reader.GetRecordsAsync<Line>())
			{
				read.Add(line);
			}

			if (WrongLines(read, lines) is var wrong && wrong > 0)
			{
				problems.Add($"Read asynchronously as records, {read.Count:N0} lines of {lines.Length:N0}, {wrong:N0} of them not as written.");
			}
		}

		foreach (var (how, stream, open) in new[] { ("as text", text, textOpened), ("as records", records, recordsOpened) })
		{
			if (stream.AsyncCalls == 0 || stream.SyncReads > open)
			{
				problems.Add($"Read asynchronously {how}, the sheet of lines took {stream.AsyncCalls:N0} asynchronous reads, and {stream.SyncReads - open:N0} synchronous ones past the open's {open:N0}.");
			}
		}
	}

	/// <summary>
	/// Phase 9's parallel deflate and parallel writing, as NativeAOT runs them: the sheet of <see cref="Line"/>s written
	/// serially; with <see cref="ExcelWriterOptions.CompressionThreads"/> 4, which deflates it in chunks of 1 MB on threads
	/// beside the writing thread; and by <c>ParallelWriteRecords</c> and <c>ParallelWrite</c> at degree 4 with the same
	/// option, whose workers write its XML. Every package has the serial write's parts; the chunked ones have each other's
	/// bytes, since a chunk's bytes depend on its XML alone, and not the serial write's.
	/// </summary>
	/// <param name="problems">Takes what isn't as written serially.</param>
	/// <param name="lines">The lines.</param>
	/// <param name="serial">The workbook of the lines, written serially.</param>
	/// <param name="chunked">The workbook of the lines, written serially with <see cref="ExcelWriterOptions.CompressionThreads"/> 4.</param>
	private static void WriteInParallel(List<string> problems, Line[] lines, byte[] serial, byte[] chunked)
	{
		var parts = Parts(serial);
		foreach (var (how, callback) in new[] { ("by ParallelWriteRecords", false), ("by ParallelWrite", true) })
		{
			var parallel = WriteLines(lines, new ExcelWriterOptions { CompressionThreads = 4 }, 4, callback);
			if (Parts(parallel) != parts)
			{
				problems.Add($"The sheet of lines written {how} has other parts than the serial write's.");
			}

			if (!parallel.AsSpan().SequenceEqual(chunked))
			{
				problems.Add($"The sheet of lines written {how} has other bytes than the one written serially in chunks.");
			}
		}

		if (Parts(chunked) != parts)
		{
			problems.Add("The sheet of lines written with CompressionThreads 4 has other parts than the serial write's.");
		}

		if (chunked.AsSpan().SequenceEqual(serial))
		{
			problems.Add("The sheet of lines written with CompressionThreads 4 has the serial write's bytes: it wasn't deflated in chunks.");
		}
	}

	/// <summary>
	/// Phase 9's step 11: the parallel writes' asynchronous forms, as NativeAOT compiles them, at degree 4 with
	/// <see cref="ExcelWriterOptions.CompressionThreads"/> 4, to a stream whose writes complete asynchronously and which throws
	/// on a synchronous write or flush (<see cref="YieldingStream"/>), as the writer promises of its asynchronous calls:
	/// <c>ParallelWriteRecordsAsync</c> over the array, and <c>ParallelWriteAsync</c>'s callbacks, after the header, over an
	/// asynchronous sequence. Each package has the serial write's parts and the bytes of the one written serially in chunks.
	/// </summary>
	/// <param name="problems">Takes what isn't as written serially.</param>
	/// <param name="lines">The lines.</param>
	/// <param name="serial">The workbook of the lines, written serially.</param>
	/// <param name="chunked">The workbook of the lines, written serially with <see cref="ExcelWriterOptions.CompressionThreads"/> 4.</param>
	/// <returns>A task.</returns>
	private static async Task WriteInParallelAsynchronously(List<string> problems, Line[] lines, byte[] serial, byte[] chunked)
	{
		var parts = Parts(serial);
		foreach (var (how, callback) in new[] { ("by ParallelWriteRecordsAsync", false), ("by ParallelWriteAsync", true) })
		{
			using var stream = new YieldingStream { ForbidSync = true };
			try
			{
				var workbook = ExcelWorkbookWriter.Create(stream, new ExcelWriterOptions { CompressionThreads = 4 }, leaveOpen: true);
				await using (workbook)
				{
					var sheet = workbook.AddSheet<Line>("Lines");
					await using (sheet)
					{
						if (callback)
						{
							sheet.WriteHeader<Line>();
							await sheet.ParallelWriteAsync(Yield(lines), (writer, line) => writer.WriteRecord(line), 4);
						}
						else
						{
							await sheet.ParallelWriteRecordsAsync(lines, 4);
						}
					}
				}
			}
			catch (Exception e)
			{
				problems.Add($"The sheet of lines written {how} threw {e}");

				continue;
			}

			var parallel = stream.ToArray();
			if (stream.AsyncCalls == 0)
			{
				problems.Add($"The sheet of lines written {how} took no asynchronous write.");
			}

			if (Parts(parallel) != parts)
			{
				problems.Add($"The sheet of lines written {how} has other parts than the serial write's.");
			}

			if (!parallel.AsSpan().SequenceEqual(chunked))
			{
				problems.Add($"The sheet of lines written {how} has other bytes than the one written serially in chunks.");
			}
		}
	}

	/// <summary>
	/// Phase 9's step 11: shared strings, as NativeAOT writes and reads them. Lines whose names are each about 100 bytes and
	/// distinct are written with <see cref="ExcelStrings.Shared"/>, serially and with
	/// <see cref="ExcelWriterOptions.CompressionThreads"/> 4, which deflates the shared strings in chunks of 1 MB: both have
	/// the same parts, and cells of type <c>s</c>. Their 6 MB of text is more than the 4 MiB a chunk of the reader's table of
	/// strings holds, so the table takes several; read back sequentially and under <c>ParallelEnumerate</c> at degree 4, whose
	/// segments read the one table from threads of their own, the lines are as written.
	/// </summary>
	/// <param name="problems">Takes what isn't as written.</param>
	/// <param name="lines">The lines.</param>
	private static void WriteShared(List<string> problems, Line[] lines)
	{
		var named = lines.Select(l => new Line { Id = l.Id, Name = l.Name + " " + new string((char)('a' + (l.Id % 26)), 90), Amount = l.Amount }).ToArray();
		var serial = WriteLines(named, new ExcelWriterOptions { Strings = ExcelStrings.Shared }, 0, false);
		var chunked = WriteLines(named, new ExcelWriterOptions { Strings = ExcelStrings.Shared, CompressionThreads = 4 }, 0, false);
		var strings = Encoding.UTF8.GetByteCount(Entry(chunked, "xl/sharedStrings.xml"));
		if (strings < 5 * 1024 * 1024)
		{
			problems.Add($"The shared strings of the named lines are {strings:N0} bytes, too few for more than one chunk of the reader's table.");
		}

		Expect(problems, Entry(chunked, "xl/worksheets/sheet1.xml"), "<c t=\"s\">", "the named lines' cells of shared strings");
		if (Parts(chunked) != Parts(serial))
		{
			problems.Add("The named lines written with shared strings and CompressionThreads 4 have other parts than the serial write's.");
		}

		using (var book = ExcelWorkbook.Open(new MemoryStream(chunked)))
		{
			using var reader = book.OpenReader();
			var read = reader.GetRecords<Line>().ToList();
			if (WrongLines(read, named) is var wrong && wrong > 0)
			{
				problems.Add($"Read with shared strings, {read.Count:N0} named lines of {named.Length:N0}, {wrong:N0} of them not as written.");
			}
		}

		using (var book = ExcelWorkbook.Open(new MemoryStream(chunked)))
		{
			using var reader = book.OpenReader();
			var read = reader.ParallelEnumerate<Line>(4).ToList();
			if (WrongLines(read, named) is var wrong && wrong > 0)
			{
				problems.Add($"Read in parallel with shared strings, {read.Count:N0} named lines of {named.Length:N0}, {wrong:N0} of them not as written.");
			}
		}
	}

	/// <summary>
	/// Phase 9's raw skips, as NativeAOT runs them: the sheet of lines with every third row hidden, two of which, row 3 in the
	/// first megabyte and row 45,000 past it, also hold a cell of 200 KB and a comment of 100 KB with a row's end tag in it,
	/// which the raw search for the row's end passes over as XML does. Read with
	/// <see cref="ExcelReaderOptions.SkipHiddenRows"/>, sequentially and under <c>ParallelEnumerate</c> at degree 4, whose
	/// segments skip their hidden rows on threads of their own, the sheet gives the sequential read's records of the rows it
	/// shows, each at its row.
	/// </summary>
	/// <param name="problems">Takes what isn't as shown.</param>
	/// <param name="bytes">The workbook of the lines, written serially.</param>
	/// <param name="sequential">Its records read sequentially, each its line and fields (<see cref="Fields"/>).</param>
	private static void SkipHidden(List<string> problems, byte[] bytes, List<string> sequential)
	{
		var large = $"<c t=\"inlineStr\"><is><t>{new string('x', 200 * 1024)}</t></is></c><!-- {new string('y', 50 * 1024)}</row>{new string('y', 50 * 1024)} -->";
		var row = 0;
		var sheet = RowElement.Replace(Entry(bytes, "xl/worksheets/sheet1.xml"), match =>
		{
			row++;
			if (row % 3 != 0)
			{
				return match.Value;
			}

			return $"<row{match.Groups["start"].Value} hidden=\"1\">{match.Groups["cells"].Value}{(row is 3 or 45_000 ? large : "")}</row>";
		});

		var hidden = WithEntry(bytes, "xl/worksheets/sheet1.xml", sheet);

		// Record i of the sequential read is row i + 2, below the header.
		var shown = sequential.Where((_, i) => (i + 2) % 3 != 0).ToList();
		var options = new ExcelReaderOptions { SkipHiddenRows = true };
		var read = ReadSequentially(hidden, options);
		if (read.Error is not null)
		{
			problems.Add($"Read skipping its hidden rows, the sheet of lines threw {read.Error}");
		}
		else if (FirstDifference(shown, read.Records) is { } difference)
		{
			problems.Add($"Read skipping its hidden rows, the sheet of lines differs from its shown rows: {difference}.");
		}

		using var book = ExcelWorkbook.Open(new MemoryStream(hidden), options);
		using var reader = book.OpenReader();
		var parallel = reader.ParallelEnumerate(r => Fields(r), 4).ToList();
		if (FirstDifference(shown, parallel) is { } other)
		{
			problems.Add($"Read in parallel skipping its hidden rows, the sheet of lines differs from its shown rows: {other}.");
		}
	}

	/// <summary>
	/// Phase 9's stored writes, as NativeAOT runs them: the sheet of lines at <see cref="CompressionLevel.NoCompression"/>,
	/// serially and by <c>ParallelWriteRecords</c> at degree 4, whose sheet goes through to the stream as its chunks end. Every
	/// entry is stored, the parts are the serial deflated write's, and the sheet reads back as the sequential read.
	/// </summary>
	/// <param name="problems">Takes what isn't as written.</param>
	/// <param name="lines">The lines.</param>
	/// <param name="serial">The workbook of the lines, written serially and deflated.</param>
	/// <param name="sequential">Its records read sequentially, each its line and fields (<see cref="Fields"/>).</param>
	private static void WriteStored(List<string> problems, Line[] lines, byte[] serial, List<string> sequential)
	{
		var parts = Parts(serial);
		foreach (var (how, degree) in new[] { ("serially", 0), ("by ParallelWriteRecords", 4) })
		{
			var stored = WriteLines(lines, new ExcelWriterOptions { CompressionLevel = CompressionLevel.NoCompression }, degree, false);
			using (var archive = new ZipArchive(new MemoryStream(stored), ZipArchiveMode.Read))
			{
				var deflated = archive.Entries.Where(e => e.CompressedLength != e.Length).Select(e => e.FullName).ToList();
				if (deflated.Count > 0)
				{
					problems.Add($"The sheet of lines written stored {how} has entries that aren't stored: {string.Join(", ", deflated)}.");
				}
			}

			if (Parts(stored) != parts)
			{
				problems.Add($"The sheet of lines written stored {how} has other parts than the serial write's.");
			}

			var read = ReadSequentially(stored, null);
			if (read.Error is not null)
			{
				problems.Add($"The sheet of lines written stored {how} threw {read.Error}");
			}
			else if (FirstDifference(sequential, read.Records) is { } difference)
			{
				problems.Add($"The sheet of lines written stored {how} reads other records: {difference}.");
			}
		}
	}

	/// <summary>
	/// A limit tripping in a worker, as NativeAOT carries its exception across threads: the sheet of lines read under a
	/// <see cref="ExcelReaderOptions.MaxUncompressedSize"/> that the workbook passes two thirds into its sheet, past its first
	/// megabyte, where under <c>ParallelEnumerate</c> at degree 4 the rows are read in segments and each batch by one of the
	/// enumeration's workers, on the pool's threads. The parallel read ends in the sequential read's exception, of its type
	/// and message, after a prefix of its records within <see cref="TripTolerance"/>'s rows of it; and no record was mapped on
	/// the enumerating thread, so that the exception came from a worker.
	/// </summary>
	/// <param name="problems">Takes what isn't as read sequentially.</param>
	/// <param name="lines">The lines.</param>
	/// <param name="bytes">The workbook of the lines, written serially.</param>
	private static void TripInParallel(List<string> problems, Line[] lines, byte[] bytes)
	{
		long total;
		long size;
		using (var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read))
		{
			total = archive.Entries.Sum(e => e.Length);
			size = archive.GetEntry("xl/worksheets/sheet1.xml")!.Length;
		}

		var options = new ExcelReaderOptions { MaxUncompressedSize = total - (size / 3) };
		var expected = ReadSequentially(bytes, options);
		var rowSize = size / lines.Length;
		var firstMegabyte = 1024 * 1024 / rowSize;
		if (expected.Error is not InvalidDataException || !expected.Error.Message.StartsWith(PastTheLimit, StringComparison.Ordinal) || expected.Records.Count < firstMegabyte + (TripTolerance / rowSize))
		{
			problems.Add($"Read sequentially under a limit of {options.MaxUncompressedSize:N0} bytes, the sheet of lines gave {expected.Records.Count:N0} records, past its first megabyte's {firstMegabyte:N0}, and threw {expected.Error?.ToString() ?? "nothing"}");

			return;
		}

		var caller = Environment.CurrentManagedThreadId;
		var records = new List<string>();
		var onCaller = 0;
		Exception? error = null;
		try
		{
			using var book = ExcelWorkbook.Open(new MemoryStream(bytes), options);
			using var reader = book.OpenReader();
			foreach (var (record, thread) in reader.ParallelEnumerate(r => (Fields(r), Environment.CurrentManagedThreadId), 4))
			{
				records.Add(record);
				if (thread == caller)
				{
					onCaller++;
				}
			}
		}
		catch (Exception e)
		{
			error = e;
		}

		if (error is null || error.GetType() != expected.Error.GetType() || error.Message != expected.Error.Message)
		{
			problems.Add($"Read in parallel under a limit, the sheet of lines threw {error?.ToString() ?? "nothing"}, not the sequential read's {expected.Error.GetType()}: {expected.Error.Message}");
		}

		var common = Math.Min(records.Count, expected.Records.Count);
		if (!records.Take(common).SequenceEqual(expected.Records.Take(common)) || Math.Abs(records.Count - expected.Records.Count) > (TripTolerance / rowSize) + 2)
		{
			problems.Add($"Read in parallel under a limit, the sheet of lines gave {records.Count:N0} records before the error, and sequentially {expected.Records.Count:N0}: not a prefix within {(TripTolerance / rowSize) + 2:N0} records of it.");
		}

		if (onCaller > 0)
		{
			problems.Add($"Read in parallel under a limit, {onCaller:N0} records of the sheet of lines were mapped on the enumerating thread.");
		}
	}

	/// <summary>Reads a workbook's first sheet sequentially, each record as its line and fields, until it ends or throws.</summary>
	/// <param name="bytes">The workbook's bytes.</param>
	/// <param name="options">The workbook's options, or <see langword="null"/>.</param>
	/// <returns>The records, and the exception the read ended with, or <see langword="null"/>.</returns>
	private static (List<string> Records, Exception? Error) ReadSequentially(byte[] bytes, ExcelReaderOptions? options)
	{
		var records = new List<string>();
		try
		{
			using var book = ExcelWorkbook.Open(new MemoryStream(bytes), options);
			using var reader = book.OpenReader();
			while (reader.Read())
			{
				records.Add(Fields(reader));
			}
		}
		catch (Exception e)
		{
			return (records, e);
		}

		return (records, null);
	}

	/// <summary>How many lines a read gives other than written: all of them when it gives another number of lines.</summary>
	/// <param name="read">The lines read.</param>
	/// <param name="lines">The lines written.</param>
	/// <returns>The lines whose number, name or amount differs.</returns>
	private static int WrongLines(List<Line> read, Line[] lines) =>
		read.Count != lines.Length ? lines.Length : Enumerable.Range(0, lines.Length).Count(i => read[i].Id != lines[i].Id || read[i].Name != lines[i].Name || read[i].Amount != lines[i].Amount);

	/// <summary>The items of a sequence as an asynchronous sequence, each after a yield, so that each completes asynchronously.</summary>
	/// <typeparam name="T">The items' type.</typeparam>
	/// <param name="items">The items.</param>
	/// <returns>The asynchronous sequence.</returns>
	private static async IAsyncEnumerable<T> Yield<T>(IEnumerable<T> items)
	{
		foreach (var item in items)
		{
			await Task.Yield();

			yield return item;
		}
	}

	/// <summary>A package with one entry's text replaced, every entry deflated again.</summary>
	/// <param name="package">The package's bytes.</param>
	/// <param name="name">The entry's name.</param>
	/// <param name="text">Its new text.</param>
	/// <returns>The new package's bytes.</returns>
	private static byte[] WithEntry(byte[] package, string name, string text)
	{
		using var output = new MemoryStream();
		using (var source = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read))
		using (var target = new ZipArchive(output, ZipArchiveMode.Create, true))
		{
			foreach (var entry in source.Entries)
			{
				using var to = target.CreateEntry(entry.FullName, CompressionLevel.Fastest).Open();
				if (entry.FullName == name)
				{
					to.Write(Encoding.UTF8.GetBytes(text));
				}
				else
				{
					using var from = entry.Open();
					from.CopyTo(to);
				}
			}
		}

		return output.ToArray();
	}

	/// <summary>Writes the sheet of lines.</summary>
	/// <param name="lines">The lines.</param>
	/// <param name="options">The workbook's options.</param>
	/// <param name="degree">The degree of a parallel write, or 0 for <see cref="ExcelWorkbookWriter.WriteSheet{T}(string, IEnumerable{T}, ExcelSheetOptions)"/>.</param>
	/// <param name="callback">Whether the parallel write is <c>ParallelWrite</c>'s callbacks, after the header, rather than <c>ParallelWriteRecords</c>.</param>
	/// <returns>The workbook's bytes.</returns>
	private static byte[] WriteLines(Line[] lines, ExcelWriterOptions options, int degree, bool callback)
	{
		using var stream = new MemoryStream();
		using (var workbook = ExcelWorkbookWriter.Create(stream, options, leaveOpen: true))
		{
			if (degree == 0)
			{
				workbook.WriteSheet("Lines", lines);
			}
			else
			{
				using var sheet = workbook.AddSheet<Line>("Lines");
				if (callback)
				{
					sheet.WriteHeader<Line>();
					sheet.ParallelWrite(lines, (writer, line) => writer.WriteRecord(line), degree);
				}
				else
				{
					sheet.ParallelWriteRecords(lines, degree);
				}
			}
		}

		return stream.ToArray();
	}

	/// <summary>A package's parts as text: each entry's name and text, in the zip's order.</summary>
	/// <param name="package">The package's bytes.</param>
	/// <returns>The parts, each its name, a line break and its text.</returns>
	private static string Parts(byte[] package)
	{
		using var archive = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
		var parts = new StringBuilder();
		foreach (var entry in archive.Entries)
		{
			using var reader = new StreamReader(entry.Open());
			parts.Append(entry.FullName).Append('\n').Append(reader.ReadToEnd()).Append('\n');
		}

		return parts.ToString();
	}

	/// <summary>A record's line and fields as text, to compare reads.</summary>
	/// <param name="reader">The reader, on a record.</param>
	/// <returns>The line, then the fields joined.</returns>
	private static string Fields(CsvReader reader)
	{
		var fields = new string[reader.FieldCount];
		for (var i = 0; i < fields.Length; i++)
		{
			fields[i] = reader.GetString(i);
		}

		return reader.LineNumber.ToString(CultureInfo.InvariantCulture) + ": " + string.Join("|", fields);
	}

	/// <summary>The first difference between two reads' records, described, each record within 200 characters.</summary>
	/// <param name="expected">The sequential read's.</param>
	/// <param name="actual">The other read's.</param>
	/// <returns>The difference, or <see langword="null"/> when they are the same.</returns>
	private static string? FirstDifference(List<string> expected, List<string> actual)
	{
		for (var i = 0; i < Math.Max(expected.Count, actual.Count); i++)
		{
			var sequential = i < expected.Count ? expected[i] : "no record";
			var other = i < actual.Count ? actual[i] : "no record";
			if (sequential != other)
			{
				return $"record {i + 1} of {expected.Count:N0} and {actual.Count:N0} is {Shorten(other)}, not {Shorten(sequential)}";
			}
		}

		return null;
	}

	/// <summary>A record's text within 200 characters, for a problem: a hidden row's cell of 200 KB, read, would fill the log.</summary>
	/// <param name="record">The record's text.</param>
	/// <returns>The text, or its first 200 characters and its length.</returns>
	private static string Shorten(string record) =>
		record.Length <= 200 ? record : $"{record.Substring(0, 200)}... ({record.Length:N0} characters)";

	/// <summary>Converts CSV to a workbook, its columns' types inferred, or through <see cref="Order"/>.</summary>
	/// <param name="csv">The CSV.</param>
	/// <param name="typed">Whether to convert through <see cref="Order"/>; <see langword="null"/> to infer.</param>
	/// <returns>The workbook's bytes.</returns>
	private static byte[] ToExcel(string csv, bool? typed)
	{
		using var input = new MemoryStream(Encoding.UTF8.GetBytes(csv));
		using var output = new MemoryStream();
		if (typed == true)
		{
			ExcelConvert.ToExcel<Order>(input, output);
		}
		else
		{
			ExcelConvert.ToExcel(input, output);
		}

		return output.ToArray();
	}

	/// <summary>Converts a workbook's first worksheet to CSV.</summary>
	/// <param name="workbook">The workbook's bytes.</param>
	/// <param name="options">How to read the sheet, or <see langword="null"/>.</param>
	/// <returns>The CSV.</returns>
	private static string ToCsv(byte[] workbook, ExcelReaderOptions? options)
	{
		using var input = new MemoryStream(workbook);
		using var output = new MemoryStream();
		ExcelConvert.ToCsv(input, output, options is null ? null : new ExcelToCsvOptions { Excel = options });

		return Encoding.UTF8.GetString(output.ToArray());
	}

	/// <summary>Adds a problem when a part lacks some text.</summary>
	/// <param name="problems">The problems.</param>
	/// <param name="part">The part's text.</param>
	/// <param name="text">The text it should have.</param>
	/// <param name="what">What the text is, for the problem.</param>
	private static void Expect(List<string> problems, string part, string text, string what)
	{
		if (!part.Contains(text, StringComparison.Ordinal))
		{
			problems.Add($"The workbook lacks {what}: {text}");
		}
	}

	/// <summary>Adds a problem when a sheet's cell at a reference isn't as expected.</summary>
	/// <param name="problems">The problems.</param>
	/// <param name="sheet">The sheet's XML.</param>
	/// <param name="reference">The cell's reference, such as <c>A2</c>.</param>
	/// <param name="xml">The cell's XML without its reference.</param>
	/// <param name="what">What the cell is, for the problem.</param>
	private static void ExpectCell(List<string> problems, string sheet, string reference, string xml, string what)
	{
		if (CellXml(sheet, reference) is var cell && cell != xml)
		{
			problems.Add($"The workbook's {what} at {reference} is {cell ?? "no cell"}, not {xml}.");
		}
	}

	/// <summary>
	/// The cell at a reference, found at its place as SpreadsheetML places it: a row at its <c>r</c> when it has one, else
	/// the row after the previous one (row 1 first); a cell at its <c>r</c>'s column when it has one, else the column after
	/// the previous cell of its row (A first). So it reads a sheet written with references and one written without them.
	/// </summary>
	/// <param name="sheet">The sheet's XML.</param>
	/// <param name="reference">The reference, such as <c>A2</c>.</param>
	/// <returns>The cell's XML without its reference, or <see langword="null"/> when the sheet has no cell there.</returns>
	private static string? CellXml(string sheet, string reference)
	{
		var letters = new string(reference.TakeWhile(char.IsLetter).ToArray());
		var wantedColumn = letters.Aggregate(0, (n, c) => n * 26 + c - 'A' + 1) - 1;
		var wantedRow = long.Parse(reference.Substring(letters.Length), CultureInfo.InvariantCulture);
		long row = 0;
		foreach (Match rowElement in RowElement.Matches(sheet))
		{
			var rowReference = Regex.Match(rowElement.Groups["start"].Value, " r=\"([0-9]+)\"");
			row = rowReference.Success ? long.Parse(rowReference.Groups[1].Value, CultureInfo.InvariantCulture) : row + 1;
			if (row != wantedRow)
			{
				continue;
			}

			var column = -1;
			foreach (Match cell in CellElement.Matches(rowElement.Groups["cells"].Value))
			{
				var cellReference = Regex.Match(cell.Groups["start"].Value, " r=\"([A-Z]+)[0-9]+\"");
				column = cellReference.Success ? cellReference.Groups[1].Value.Aggregate(0, (n, c) => n * 26 + c - 'A' + 1) - 1 : column + 1;
				if (column == wantedColumn)
				{
					return Regex.Replace(cell.Value, "^<c r=\"[^\"]*\"", "<c");
				}
			}

			return null;
		}

		return null;
	}

	/// <summary>A package's entry, as text.</summary>
	/// <param name="package">The package's bytes.</param>
	/// <param name="name">The entry's name.</param>
	/// <returns>Its text, or nothing when the package has no such entry.</returns>
	private static string Entry(byte[] package, string name)
	{
		using var archive = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
		if (archive.GetEntry(name) is not { } entry)
		{
			return "";
		}

		using var reader = new StreamReader(entry.Open());

		return reader.ReadToEnd();
	}

	/// <summary>A workbook the app embeds, and what it reads as.</summary>
	/// <param name="Name">Its resource's name: its path in the corpus, such as <c>excel/encrypted.xlsx</c>.</param>
	/// <param name="Password">Its password, or <see langword="null"/> for a workbook that isn't encrypted.</param>
	/// <param name="Format">Its format.</param>
	/// <param name="Csv">Its first sheet's first rows and columns, or the block its <see cref="Range"/> gives, as Excel exports them to CSV.</param>
	private sealed record EmbeddedWorkbook(string Name, string? Password, ExcelFileFormat Format, string Csv)
	{
		/// <summary>The same rows converted with <see cref="ExcelFormulas.FormulaText"/>, or <see langword="null"/> when not checked.</summary>
		public string? FormulaCsv { get; init; }

		/// <summary>
		/// The block read, with its sheet (<c>Text!A32:B44</c>), as <see cref="ExcelReaderOptions.Range"/> takes it; or
		/// <see langword="null"/> for the first worksheet's from <c>A1</c>, as many rows and columns as <see cref="Csv"/> has.
		/// </summary>
		public string? Range { get; init; }

		/// <summary>Whether it opens with no password and with a wrong one: Excel's default password encrypts it.</summary>
		public bool OpensWithout { get; init; }
	}

	/// <summary>An order's values as text, to compare orders.</summary>
	/// <param name="order">The order.</param>
	/// <returns>Its values, joined.</returns>
	private static string Text(Order order) =>
		string.Join("|", order.Id, order.Customer, order.Placed.ToString("O", CultureInfo.InvariantCulture), order.Total.ToString(CultureInfo.InvariantCulture), order.Paid, order.Site, order.Note);
}

/// <summary>
/// A stream in memory whose asynchronous reads, writes and flushes yield before they run, so that they complete
/// asynchronously, as a file's or a socket's do, and which can forbid synchronous writes and flushes, as a stream that only
/// writes asynchronously does: <see cref="ExcelWorkbookWriter"/> promises that every write its asynchronous calls make is
/// asynchronous. It counts the asynchronous calls and the synchronous reads.
/// </summary>
internal sealed class YieldingStream : Stream
{
	/// <summary>The bytes.</summary>
	private readonly MemoryStream inner;

	/// <summary>The asynchronous reads, writes and flushes that have run, counted with <see cref="Interlocked"/>.</summary>
	private int asyncCalls;

	/// <summary>The synchronous reads that have run, counted with <see cref="Interlocked"/>.</summary>
	private int syncReads;

	/// <summary>Creates a stream over a workbook's bytes, to read.</summary>
	/// <param name="bytes">The bytes, which the stream doesn't change.</param>
	public YieldingStream(byte[] bytes) => inner = new MemoryStream(bytes, false);

	/// <summary>Creates an empty stream, to write.</summary>
	public YieldingStream() => inner = new MemoryStream();

	/// <summary>Whether a synchronous write or flush throws <see cref="InvalidOperationException"/>.</summary>
	public bool ForbidSync { get; init; }

	/// <summary>The asynchronous reads, writes and flushes that have run.</summary>
	public int AsyncCalls => Volatile.Read(ref asyncCalls);

	/// <summary>The synchronous reads that have run.</summary>
	public int SyncReads => Volatile.Read(ref syncReads);

	/// <inheritdoc/>
	public override bool CanRead => inner.CanRead;

	/// <inheritdoc/>
	public override bool CanSeek => inner.CanSeek;

	/// <inheritdoc/>
	public override bool CanWrite => inner.CanWrite;

	/// <inheritdoc/>
	public override long Length => inner.Length;

	/// <inheritdoc/>
	public override long Position
	{
		get => inner.Position;
		set => inner.Position = value;
	}

	/// <summary>The bytes written, which can be read after the stream is disposed.</summary>
	/// <returns>A copy of them.</returns>
	public byte[] ToArray() => inner.ToArray();

	/// <inheritdoc/>
	public override void Flush()
	{
		ThrowIfForbidden("flushed");
		inner.Flush();
	}

	/// <inheritdoc/>
	public override async Task FlushAsync(CancellationToken cancellationToken)
	{
		await Task.Yield();
		Interlocked.Increment(ref asyncCalls);
		inner.Flush();
	}

	/// <inheritdoc/>
	public override int Read(byte[] buffer, int offset, int count)
	{
		Interlocked.Increment(ref syncReads);

		return inner.Read(buffer, offset, count);
	}

	/// <inheritdoc/>
	public override int Read(Span<byte> buffer)
	{
		Interlocked.Increment(ref syncReads);

		return inner.Read(buffer);
	}

	/// <inheritdoc/>
	public override int ReadByte()
	{
		Interlocked.Increment(ref syncReads);

		return inner.ReadByte();
	}

	/// <inheritdoc/>
	public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
	{
		await Task.Yield();
		Interlocked.Increment(ref asyncCalls);

		return inner.Read(buffer, offset, count);
	}

	/// <inheritdoc/>
	public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
	{
		await Task.Yield();
		Interlocked.Increment(ref asyncCalls);

		return inner.Read(buffer.Span);
	}

	/// <inheritdoc/>
	public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);

	/// <inheritdoc/>
	public override void SetLength(long value) => inner.SetLength(value);

	/// <inheritdoc/>
	public override void Write(byte[] buffer, int offset, int count)
	{
		ThrowIfForbidden("written");
		inner.Write(buffer, offset, count);
	}

	/// <inheritdoc/>
	public override void Write(ReadOnlySpan<byte> buffer)
	{
		ThrowIfForbidden("written");
		inner.Write(buffer);
	}

	/// <inheritdoc/>
	public override void WriteByte(byte value)
	{
		ThrowIfForbidden("written");
		inner.WriteByte(value);
	}

	/// <inheritdoc/>
	public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
	{
		await Task.Yield();
		Interlocked.Increment(ref asyncCalls);
		inner.Write(buffer, offset, count);
	}

	/// <inheritdoc/>
	public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
	{
		await Task.Yield();
		Interlocked.Increment(ref asyncCalls);
		inner.Write(buffer.Span);
	}

	/// <inheritdoc/>
	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			inner.Dispose();
		}

		base.Dispose(disposing);
	}

	/// <summary>Throws when synchronous writes and flushes are forbidden.</summary>
	/// <param name="what">What was done synchronously: <c>written</c> or <c>flushed</c>.</param>
	/// <exception cref="InvalidOperationException"><see cref="ForbidSync"/> is set.</exception>
	private void ThrowIfForbidden(string what)
	{
		if (ForbidSync)
		{
			throw new InvalidOperationException($"The stream can only be {what} asynchronously.");
		}
	}
}

/// <summary>An order, with its sheet's look and its columns' in attributes.</summary>
[CsvRecord]
[ExcelSheet(Title = "Orders", Table = true, TableName = "Orders", TableStyle = "TableStyleLight9", FreezeColumns = 1)]
public sealed partial class Order
{
	/// <summary>The order's number.</summary>
	public int Id { get; set; }

	/// <summary>Who placed it, in a column 20 characters wide.</summary>
	[ExcelColumn(Width = 20)]
	public string Customer { get; set; } = "";

	/// <summary>When, as a date.</summary>
	[ExcelColumn(Format = "yyyy-mm-dd")]
	public DateTime Placed { get; set; }

	/// <summary>How much, with two decimals.</summary>
	[ExcelColumn(Format = "#,##0.00")]
	public decimal Total { get; set; }

	/// <summary>Whether it is paid.</summary>
	public bool Paid { get; set; }

	/// <summary>The customer's site, a link.</summary>
	public Uri? Site { get; set; }

	/// <summary>A note, in a hidden column.</summary>
	[ExcelColumn(Hidden = true)]
	public string? Note { get; set; }
}

/// <summary>A reading, its columns in formats whose shown text differs from the values': a German locale code's date, grouping, a fraction and a text section.</summary>
[CsvRecord]
public sealed partial class Reading
{
	/// <summary>When it was taken, its month named in German where the runtime has German.</summary>
	[ExcelColumn(Format = "[$-407]mmmm d, yyyy h:mm AM/PM")]
	public DateTime Taken { get; set; }

	/// <summary>Its total, grouped, with two decimals.</summary>
	[ExcelColumn(Format = "#,##0.00")]
	public decimal Total { get; set; }

	/// <summary>A part, as a fraction.</summary>
	[ExcelColumn(Format = "# ?/?")]
	public double Part { get; set; }

	/// <summary>A note, after a label.</summary>
	[ExcelColumn(Format = "\"Note: \"@")]
	public string Note { get; set; } = "";
}

/// <summary>A line of the sheet the parallel read reads: a number, a text and an amount.</summary>
[CsvRecord]
public sealed partial class Line
{
	/// <summary>The line's number, from 1.</summary>
	public int Id { get; set; }

	/// <summary>Its text.</summary>
	public string Name { get; set; } = "";

	/// <summary>Its amount, in quarters.</summary>
	public decimal Amount { get; set; }
}

/// <summary>A ticket's state, written by its other name when it has one.</summary>
public enum TicketState
{
	/// <summary>Open.</summary>
	Open,

	/// <summary>On hold.</summary>
	[CsvEnumName("On hold")]
	OnHold,

	/// <summary>Closed.</summary>
	Closed,
}

/// <summary>A ticket of a template: an enum's dropdown, a <see cref="bool"/>'s, and a date's validation.</summary>
[CsvRecord]
public sealed partial class Ticket
{
	/// <summary>Its state.</summary>
	public TicketState Status { get; set; }

	/// <summary>Whether it is urgent.</summary>
	public bool Urgent { get; set; }

	/// <summary>When it is due.</summary>
	public DateTime Due { get; set; }
}
