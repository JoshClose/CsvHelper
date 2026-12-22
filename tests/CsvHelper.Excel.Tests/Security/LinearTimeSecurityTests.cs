using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Sheet;
using static CsvHelper.Excel.Tests.Security.SecurityTests;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// Phase 3's security cases whose reads of a million items in one pass are held to a time limit, so that a read in
/// quadratic time fails rather than keep the run going for hours: a million merged ranges in the rows the file lacks,
/// a million <c>col</c> elements, a million defined names, and a table of a million columns, built by the helpers of
/// <see cref="SecurityTests"/>; and a cell of 32 MB, and 200,000 sheets whose files are named. They run alone (<see cref="TimedCollection"/>), so that the limit measures their own
/// reads: beside the other tests, with the three targets' suites at once on CI's four cores, a case that takes five
/// seconds alone on .NET Framework ran past the minute (CI's run 47143830597).
/// </summary>
[Collection(TimedCollection.Name)]
public class LinearTimeSecurityTests
{
	/// <summary>
	/// The most a read in linear time may take here: far more than it takes on any target, and far less than a read in
	/// quadratic time takes, which would otherwise keep the run going for hours.
	/// </summary>
	private static readonly TimeSpan LinearTimeLimit = TimeSpan.FromMinutes(1);

	[Theory]
	[InlineData(false, false, true)]
	[InlineData(false, true, true)]
	[InlineData(true, false, true)]
	[InlineData(true, true, true)]
	[InlineData(false, false, false)]
	[InlineData(true, true, false)]
	public async Task CountsAMillionMergedRangesInRowsTheFileLacksAsMissingRows(bool wide, bool async, bool rawSkips)
	{
		// A million merged ranges down column A, of two columns or of the grid's width, in the rows the file lacks between its
		// first and its last: their top-left cells have no value, so they fill nothing, and their rows are missing rows, read
		// in one pass. Skipping empty rows, the records are the file's two rows; keeping them, the 1,048,574 rows between are
		// empty records too, each counted as a byte, as missing rows are: a limit with room for 100,000 of them stops the
		// reader soon after. The same, whether the read that finds the ranges skips the rows raw or token by token, and the
		// reader reads the cells through the fast path or not, the two switches together (two of the six cases with both
		// off, since each takes seconds).
		var sheet = MergedSheet(FirstRow + "<row r=\"1048576\"><c r=\"A1048576\"><v>2</v></c></row>", 1_000_000, n => wide ? $"A{n + 1}:XFD{n + 1}" : $"A{n + 1}:B{n + 1}");
		var package = Workbooks.Data("").Set(Sheets.PartName, sheet);
		var options = NoHeader(maxPartSize: 64L * MiB) with { FillMergedCells = true };
		var keeping = options with { Csv = options.Csv with { SkipEmptyLines = false } };

		using (var workbook = await Workbooks.OpenAsync(package, async, options))
		{
			workbook.rawSkips = rawSkips;
			workbook.fastCells = rawSkips;
			Assert.Equal(["1", "2"], await InLinearTimeAsync(async () =>
			{
				using var reader = await workbook.OpenReaderAsync(async);

				return await reader.ReadAllAsync(async);
			}));

			var records = await InLinearTimeAsync(async () =>
			{
				using var reader = await workbook.OpenReaderAsync(async, keeping);

				return await reader.ReadAllAsync(async);
			});
			Assert.Equal(CellReference.MaxRow, records.Count);
			Assert.Equal("1", records[0]);
			Assert.Equal("2", records[records.Count - 1]);
			Assert.Equal(CellReference.MaxRow - 2, records.Count(r => r.Length == 0));
		}

		// The other parts, the read of the sheet that finds the ranges, and the reader's read of its start up to
		// </sheetData>, which a refill or two holds.
		var counted = OtherParts(package) + sheet.Length + 128 * 1024;
		using var limited = await Workbooks.OpenAsync(package, async, keeping with { MaxUncompressedSize = counted + 100_000 });
		limited.rawSkips = rawSkips;
		limited.fastCells = rawSkips;
		using var stopped = await limited.OpenReaderAsync(async);
		var rows = 0;
		var e = await Assert.ThrowsAsync<InvalidDataException>(async () =>
		{
			while (async ? await stopped.ReadAsync() : stopped.Read())
			{
				rows++;
			}
		});

		Assert.StartsWith($"Reading {Sheets.PartName} takes the workbook past ExcelReaderOptions.MaxUncompressedSize", e.Message);
		Assert.InRange(rows, 100_000, 300_000);
	}

	[Theory]
	[InlineData("wide", false)]
	[InlineData("wide", true)]
	[InlineData("narrow", false)]
	[InlineData("narrow", true)]
	public async Task ReadsAMillionColsInOnePass(string cols, bool async)
	{
		// A million col elements (35 or 37 MB) under a 64 KB part limit: read a tag at a time, so the window never holds them, each
		// setting its columns in a few words. Wide: each over every column, hiding them and showing them in turn, and then one
		// hiding B. Narrow: each one column, cycling over the grid, hiding the even ones. The row's cells in hidden columns are
		// passed over by the fast path, and by the fallback: the same record with the workbook's fast cells on and off.
		var package = Workbooks.Data("").SetStreamed(Sheets.PartName, stream =>
		{
			var start = Sheets.Worksheet("", "<col/>", "");
			Write(stream, start.Substring(0, start.IndexOf("<col/>", StringComparison.Ordinal)));
			WriteRows(stream, 1_000_000, n => cols == "wide"
				? $"<col min=\"1\" max=\"16384\" {(n % 2 == 1 ? "hidden=\"1\"" : "width=\"9\"")}/>"
				: $"<col min=\"{(n - 1) % CellReference.MaxColumns + 1}\" max=\"{(n - 1) % CellReference.MaxColumns + 1}\" {(n % 2 == 0 ? "hidden=\"1\"" : "width=\"9\"")}/>", false);
			Write(stream, (cols == "wide" ? "<col min=\"2\" max=\"2\" hidden=\"1\"/>" : "") + "</cols><sheetData>");
			Write(stream, "<row r=\"1\"><c r=\"A1\"><v>1</v></c><c r=\"B1\"><v>2</v></c><c r=\"C1\"><v>3</v></c><c r=\"D1\"><v>4</v></c></row>" + SheetEnd);
		});
		var options = NoHeader(maxPartSize: 64 * 1024) with { SkipHiddenColumns = true };

		using var workbook = await Workbooks.OpenAsync(package, async, options);
		foreach (var fastCells in new[] { true, false })
		{
			workbook.fastCells = fastCells;
			Assert.Equal([cols == "wide" ? "1|3|4" : "1|3"], await InLinearTimeAsync(async () =>
			{
				using var reader = await workbook.OpenReaderAsync(async);

				return await reader.ReadAllAsync(async);
			}));
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAMillionDefinedNamesInOnePass(bool async)
	{
		// A million defined names of Data's cells, every other one Data's own, after 100,000 sheets without parts, in a
		// workbook part of 70 MB. A 16 MB part limit refuses the part before inflating it. Under a 128 MB one, the names are read
		// in one pass, each finding its sheet in one lookup rather than a search of 100,000 sheets, and a reader reads one.
		const int Names = 1_000_000;
		const int Others = 100_000;
		var package = TestPackage.Workbook(new TestSheet("Data", xml: Sheets.Worksheet(FirstRow)));
		var part = package.Text("xl/workbook.xml");
		var sheets = part.IndexOf("<sheets>", StringComparison.Ordinal) + "<sheets>".Length;
		var names = part.IndexOf("<calcPr", StringComparison.Ordinal);
		package.Set("xl/workbook.xml", Build(stream =>
		{
			Write(stream, part.Substring(0, sheets));
			WriteRows(stream, Others, n => $"<sheet name=\"S{n}\" sheetId=\"{n + 1}\"/>", false);
			Write(stream, part.Substring(sheets, names - sheets) + "<definedNames>");
			WriteRows(stream, Names, n => $"<definedName name=\"N{n}\"{(n % 2 == 0 ? $" localSheetId=\"{Others}\"" : "")}>Data!$A${n}</definedName>", false);
			Write(stream, "</definedNames>" + part.Substring(names));
		}));

		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Workbooks.OpenAsync(package, async, NoHeader(maxPartSize: 16L * MiB)));
		Assert.StartsWith($"xl/workbook.xml is larger than ExcelReaderOptions.MaxPartSize ({16L * MiB} bytes uncompressed): its size in the zip is", e.Message);

		using var workbook = await InLinearTimeAsync(() => Workbooks.OpenAsync(package, async, NoHeader(maxPartSize: 128L * MiB)));
		Assert.Equal(Others + 1, workbook.Sheets.Count);
		Assert.Equal(Names, workbook.DefinedNames.Count);
		var lastName = workbook.DefinedNames[Names - 1];
		Assert.Equal("Data!N1000000", lastName.ToString());
		Assert.Same(workbook.Sheets[Others], lastName.Sheet);
		Assert.Equal(new ExcelRange(Names, 1, Names, 1), lastName.Range);

		using var reader = await workbook.OpenReaderAsync(async, NoHeader() with { DefinedName = "N1" });
		Assert.Equal(["1"], await reader.ReadAllAsync(async));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsATableOfAMillionColumnsInOnePass(bool async)
	{
		// A table part of a million columns (39 MB) over A1:XFD3. A 16 MB part limit refuses it before inflating it. Under a
		// 64 MB one, it is read in one pass, and the table's header is its first 16,384 names, the columns of its ref.
		const int Columns = 1_000_000;
		var package = Workbooks.Data("<row r=\"2\"><c r=\"A2\"><v>1</v></c></row><row r=\"3\"><c r=\"B3\"><v>2</v></c></row>")
			.Table(Sheets.PartName, "<table/>")
			.Set("xl/tables/table1.xml", Build(stream =>
			{
				Write(stream, TestPackage.Declaration + $"<table xmlns=\"{TestPackage.MainNamespace}\" id=\"1\" name=\"Wide\" displayName=\"Wide\" ref=\"A1:XFD3\">");
				Write(stream, $"<tableColumns count=\"{Columns}\">");
				WriteRows(stream, Columns, n => $"<tableColumn id=\"{n}\" name=\"C{n}\"/>", false);
				Write(stream, "</tableColumns></table>");
			}));

		var e = await Assert.ThrowsAsync<InvalidDataException>(() => Workbooks.OpenAsync(package, async, new ExcelReaderOptions { MaxPartSize = 16L * MiB }));
		Assert.StartsWith($"xl/tables/table1.xml is larger than ExcelReaderOptions.MaxPartSize ({16L * MiB} bytes uncompressed): its size in the zip is", e.Message);

		using var workbook = await InLinearTimeAsync(() => Workbooks.OpenAsync(package, async, new ExcelReaderOptions { MaxPartSize = 64L * MiB }));
		var table = Assert.Single(workbook.Tables);
		Assert.Equal(Columns, table.Columns.Count);

		using var reader = await workbook.OpenReaderAsync(async, new ExcelReaderOptions { Table = "Wide" });
		var records = new List<string>();
		while (async ? await reader.ReadAsync() : reader.Read())
		{
			Assert.Equal(CellReference.MaxColumns, reader.FieldCount);
			records.Add(reader.GetString(0) + "|" + reader.GetString(1));
		}

		Assert.Equal(CellReference.MaxColumns, reader.Headers.Count);
		Assert.Equal("C1", reader.Headers[0]);
		Assert.Equal("C16384", reader.Headers[CellReference.MaxColumns - 1]);
		Assert.Equal(["1|", "|2"], records);
	}

	/// <summary>
	/// One cell of 32 MB, which a deflated part gives a few KB a read: the cell is read again from its start after each refill,
	/// so a refill has to read until the window has doubled. At one read a refill it took 40 seconds on .NET 10, where it
	/// takes a quarter of one.
	/// </summary>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="parallel">Whether to read under <c>ParallelEnumerate</c>.</param>
	/// <returns>A task that completes when the test is done.</returns>
	[Theory]
	[InlineData(false, false)]
	[InlineData(true, false)]
	[InlineData(false, true)]
	public async Task ReadsACellFarPastTheWindow(bool async, bool parallel)
	{
		var random = new Random(1);
		var rows = new System.Text.StringBuilder("<row r=\"1\"><c r=\"A1\">");
		while (rows.Length < 32 * MiB)
		{
			rows.Append("<x a=\"").Append(random.Next().ToString("x8")).Append(random.Next().ToString("x8")).Append("\"/>");
		}

		var package = Workbooks.Data(rows.Append("<v>7</v></c></row><row r=\"2\"><c r=\"A2\"><v>8</v></c></row>").ToString());
		using var workbook = await Workbooks.OpenAsync(package, async, NoHeader(maxPartSize: 64L * MiB));

		var records = await InLinearTimeAsync(
			async () =>
			{
				using var reader = await workbook.OpenReaderAsync(async);

				return parallel ? [.. reader.ParallelEnumerate(r => r.GetString(0), 4)] : await reader.ReadAllAsync(async);
			},
			TimeSpan.FromSeconds(20));
		Assert.Equal(["7", "8"], records);
	}

	/// <summary>
	/// The files of 200,000 sheets, half of one name, which a workbook lists in a few KB deflated, and half of the names a
	/// numbered copy would have, are named in one pass.
	/// </summary>
	/// <returns>A task that completes when the test is done.</returns>
	[Fact]
	public async Task NumbersManySheetsOfOneName()
	{
		const int Count = 200_000;
		var sheets = Enumerable.Range(1, Count).Select(n => (n % 2 == 0 ? "a" : $"a ({n})", n)).ToList();
		var names = await InLinearTimeAsync(() => Task.FromResult(ConversionNames.FileNames(sheets)), TimeSpan.FromSeconds(20));

		// The odd numbers are the sheets' own names, so the copies take the even ones.
		Assert.Equal(["a (1).csv", "a.csv", "a (3).csv", "a (2).csv", "a (5).csv", "a (4).csv"], names.Take(6));
		Assert.Equal($"a ({Count - 2}).csv", names[Count - 1]);
		Assert.Equal(Count, new HashSet<string>(names, StringComparer.OrdinalIgnoreCase).Count);
	}

	/// <summary>
	/// Waits for work that takes linear time, failing when it takes longer than <see cref="LinearTimeLimit"/>; it then goes
	/// on on its thread, as the fuzzer leaves an input that runs too long.
	/// </summary>
	/// <typeparam name="T">The work's result.</typeparam>
	/// <param name="work">The work.</param>
	/// <param name="limit">A shorter limit than <see cref="LinearTimeLimit"/>, for work that quadratic time takes less than it, or <see langword="null"/>.</param>
	/// <returns>A task whose result is the work's.</returns>
	private static async Task<T> InLinearTimeAsync<T>(Func<Task<T>> work, TimeSpan? limit = null)
	{
		var run = Task.Run(work);
		using (var stop = new CancellationTokenSource())
		{
			var finished = await Task.WhenAny(run, Task.Delay(limit ?? LinearTimeLimit, stop.Token));
			stop.Cancel();
			Assert.True(finished == run, $"Still running after {(limit ?? LinearTimeLimit).TotalSeconds} s.");
		}

		return await run;
	}
}
