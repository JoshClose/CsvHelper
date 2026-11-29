using System.Text;
using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Sheet;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// The plan's security cases end to end, through the public API on real zips and deflate streams: inflate bombs, sizes
/// the zip understates, entries that share one entry's data, gap amplification, huge tokens, deep nesting, external
/// entities, and references that aren't characters; and Phase 2's: a million shared formula groups, a long formula, a
/// shared formula that grows past the part limit, a shared string and a shared formula repeated a million times, formulas
/// nested a million deep, and absurd <c>t="d"</c> texts; and Phase 3's: a merged range of the whole grid around a
/// megabyte's value, a million merged ranges, a million <c>col</c> elements, a million defined names, a table of a million
/// columns, and a header search over a million missing rows. The cases that skip rows or <c>sheetData</c> (merged cells
/// filled, hidden rows, areas and header searches) run with the workbook's raw skips on and off (<c>rawSkips</c>, Phase 9's
/// step 2), and trip at the same places; the cases whose cells the sheet scanner's fast path can take (white space in a
/// row, gaps, a huge value, references, a repeated shared string, hidden columns) run with the workbook's fast cells on
/// and off (<c>fastCells</c>, Phase 9's step 3), and trip at the same places, with the same exception, message and records
/// before it; those that skip rows too pair the two switches, on together and off together. The shared-formula and ISO-date
/// cases, whose cells the fast path leaves to the fallback or reads, run with the fast cells on and off too (Phase 9's step
/// 11), and the repeated shared string with strings pooled and not (<see cref="ExcelReaderOptions.PoolStrings"/>, step 4).
/// <see cref="SegmentSecurityTests"/> reads the sheet-level cases in segments. Each parser's own tests check the same rules
/// part by part.
/// </summary>
public class SecurityTests
{
	/// <summary>A mebibyte.</summary>
	private const int MiB = 1 << 20;

	/// <summary>The shared strings part.</summary>
	private const string StringsPart = "xl/sharedStrings.xml";

	/// <summary>A row with one number, for the start of a sheet.</summary>
	private const string FirstRow = "<row r=\"1\"><c r=\"A1\"><v>1</v></c></row>";

	/// <summary>
	/// The most a read in linear time may take here: far more than it takes on any target, and far less than a read in
	/// quadratic time takes, which would otherwise keep the run going for hours.
	/// </summary>
	private static readonly TimeSpan LinearTimeLimit = TimeSpan.FromMinutes(1);

	/// <summary>A chunk of spaces, for white space that compresses to almost nothing.</summary>
	private static readonly byte[] Spaces = Encoding.ASCII.GetBytes(new string(' ', 64 * 1024));

	/// <summary>A worksheet part as <see cref="Sheets.Worksheet"/> writes it, up to its rows.</summary>
	private static readonly string SheetStart = Sheets.Worksheet("").Substring(0, Sheets.Worksheet("").IndexOf("</sheetData>", StringComparison.Ordinal));

	/// <summary>A worksheet part as <see cref="Sheets.Worksheet"/> writes it, from after its rows.</summary>
	private static readonly string SheetEnd = Sheets.Worksheet("").Substring(SheetStart.Length);

	/// <summary>A sheet of a million rows, each of a cell that defines a shared formula group of its own, zipped once.</summary>
	private static readonly Lazy<byte[]> MillionGroups = new(() => Workbooks.Data("").SetStreamed(Sheets.PartName, stream =>
		WriteRows(stream, 1_000_000, n => $"<row r=\"{n}\"><c r=\"A{n}\"><f t=\"shared\" ref=\"A{n}:B{n}\" si=\"{n - 1}\">B1</f><v>1</v></c></row>")).ToArray());

	[Theory]
	[InlineData("between rows", false, true)]
	[InlineData("between rows", true, true)]
	[InlineData("between rows", false, false)]
	[InlineData("between rows", true, false)]
	[InlineData("between cells", false, true)]
	[InlineData("between cells", true, true)]
	[InlineData("between cells", false, false)]
	[InlineData("between cells", true, false)]
	public async Task StopsASheetThatInflatesPastTheLimit(string where, bool async, bool fastCells)
	{
		// 64 MB of white space between two rows, or between two cells of a row (which the fast path passes over, up to the
		// window's end), which deflate makes about 64 KB, read under a 16 MB limit. The part limit is 64 KB, which the white
		// space would pass first if the window held it rather than skipping it.
		var (before, after) = where == "between rows"
			? (FirstRow, "<row r=\"2\"><c r=\"A2\"><v>2</v></c></row>")
			: ("<row r=\"1\"><c r=\"A1\"><v>1</v></c>", "<c r=\"B1\"><v>2</v></c></row><row r=\"2\"><c r=\"A2\"><v>2</v></c></row>");
		var package = Workbooks.Data("").SetStreamed(Sheets.PartName, stream => WriteSheet(stream, before, 64L * MiB, after));
		var zip = package.ToArray();
		var input = new ReadTrackingStream(zip);
		var options = NoHeader(maxPartSize: 64 * 1024, maxUncompressedSize: 16L * MiB);

		using var workbook = async ? await ExcelWorkbook.OpenAsync(input, options) : ExcelWorkbook.Open(input, options);
		workbook.fastCells = fastCells;
		input.Forget();
		using var reader = await workbook.OpenReaderAsync(async);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAllAsync(async));
		Assert.Equal($"Reading {Sheets.PartName} takes the workbook past ExcelReaderOptions.MaxUncompressedSize ({16L * MiB} bytes uncompressed).", e.Message);

		// The limit is a quarter of the sheet, so the inflater stopped about a quarter of the way into its compressed data.
		AssertStoppedEarly(zip, input, Sheets.PartName, 16L * MiB);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RejectsAHeldPartTooLargeBeforeInflatingIt(bool async)
	{
		var package = Workbooks.Data("<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c></row>").SharedStringsPart("")
			.SetStreamed(StringsPart, stream => WriteStrings(stream, 64L * MiB));
		var zip = package.ToArray();
		var input = new ReadTrackingStream(zip);
		var options = NoHeader(maxPartSize: MiB);

		using var workbook = async ? await ExcelWorkbook.OpenAsync(input, options) : ExcelWorkbook.Open(input, options);
		input.Forget();
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => workbook.OpenReaderAsync(async));
		Assert.StartsWith($"{StringsPart} is larger than ExcelReaderOptions.MaxPartSize ({MiB} bytes uncompressed): its size in the zip is", e.Message);

		var (start, length) = ZipBytes.DataRange(zip, StringsPart);
		Assert.Equal(0, input.ReadInto(start, length));
	}

	[Theory]
	[InlineData(Sheets.PartName, "uncompressed", false)]
	[InlineData(Sheets.PartName, "uncompressed", true)]
	[InlineData(Sheets.PartName, "compressed", false)]
	[InlineData(Sheets.PartName, "compressed", true)]
	[InlineData(StringsPart, "uncompressed", false)]
	[InlineData(StringsPart, "uncompressed", true)]
	[InlineData(StringsPart, "compressed", false)]
	[InlineData(StringsPart, "compressed", true)]
	public async Task EndsInAnErrorWhenTheZipUnderstatesASize(string part, string size, bool async)
	{
		// A sheet of 20 MB under a 16 MB limit, or shared strings of 2 MB under a 1 MB part limit, whose headers (the
		// central directory and the local header) declare far less. Whether the zip reader stops at the declared size or
		// not, the read ends in an error: a limit counted on what really inflates, or the XML of a truncated part.
		var package = Workbooks.Data("<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c></row>").SharedStrings("<t>a</t>");
		package = part == Sheets.PartName
			? package.SetStreamed(Sheets.PartName, stream => WriteSheet(stream, FirstRow, 20L * MiB, ""))
			: package.SetStreamed(StringsPart, stream => WriteStrings(stream, 2L * MiB));
		var zip = package.ToArray();
		if (size == "uncompressed")
		{
			ZipBytes.SetUncompressedSize(zip, part, 100);
		}
		else
		{
			ZipBytes.SetCompressedSize(zip, part, ZipBytes.CompressedSize(zip, part) / 2);
		}

		var options = NoHeader(maxPartSize: MiB, maxUncompressedSize: 16L * MiB);
		var e = await Record.ExceptionAsync(async () =>
		{
			using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(zip), options) : ExcelWorkbook.Open(new MemoryStream(zip), options);
			using var reader = await workbook.OpenReaderAsync(async);
			await reader.ReadAllAsync(async);
		});

		Assert.True(e is InvalidDataException or CsvFormatException, $"{part} with an understated {size} size: {e?.GetType().FullName ?? "no exception"}: {e?.Message}");
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReportsAZipThatRunsPastItsEndAsInvalidData(bool async)
	{
		// The last central directory record declares 30 bytes of extra field, which run through the 22-byte end record and
		// 8 bytes past the end of the archive. .NET 10's zip reader throws InvalidDataException itself; older ones throw an
		// IOException ("Zip file corrupt: unexpected end of stream reached"), which CsvHelper.Excel reports as
		// InvalidDataException with it inside. (A longer field hits their "Central Directory is invalid" check instead.)
		var package = Workbooks.Data(FirstRow);
		var zip = package.ToArray();
		ZipBytes.SetCentralExtraLength(zip, package.Names.Last(), 30);

		var e = await Assert.ThrowsAsync<InvalidDataException>(async () =>
		{
			using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(zip)) : ExcelWorkbook.Open(new MemoryStream(zip));
		});
#if NET10_0_OR_GREATER
		Assert.Null(e.InnerException);
#else
		Assert.IsType<IOException>(e.InnerException);
		Assert.StartsWith("The workbook's zip archive is corrupt: ", e.Message);
#endif
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReportsAnEntryNameNetFrameworkRejectsAsInvalidData(bool async)
	{
		// The styles part's name, in the central directory, gets a '<'. .NET Framework's zip reader rejects the name with
		// ArgumentException ("Illegal characters in path"), which CsvHelper.Excel reports as InvalidDataException with it
		// inside. .NET reads the name, so the workbook has no styles part, and reads as one without.
		var zip = Workbooks.Data(FirstRow).ToArray();
		ZipBytes.SetCentralName(zip, "xl/styles.xml", "xl/style<.xml");

#if NETFRAMEWORK
		var e = await Assert.ThrowsAsync<InvalidDataException>(async () =>
		{
			using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(zip)) : ExcelWorkbook.Open(new MemoryStream(zip));
		});
		Assert.IsType<ArgumentException>(e.InnerException);
		Assert.StartsWith("The workbook's zip archive is corrupt: ", e.Message);
#else
		using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(zip), NoHeader()) : ExcelWorkbook.Open(new MemoryStream(zip), NoHeader());
		using var reader = await workbook.OpenReaderAsync(async);
		Assert.Equal(["1"], await reader.ReadAllAsync(async));
#endif
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CountsEntriesThatShareOneEntrysDataEachTime(bool async)
	{
		// Twelve sheets whose central directory records all point at the first sheet's data, a sheet of a megabyte: each
		// reads as the first, and each read counts toward the workbook's total, which stops the seventh.
		var names = Enumerable.Range(1, 12).Select(n => $"S{n}").ToArray();
		var package = TestPackage.Workbook(names).SetStreamed(Sheets.PartName, stream => WriteSheet(stream, FirstRow, MiB, ""));
		var zip = package.ToArray();
		for (var n = 2; n <= names.Length; n++)
		{
			ZipBytes.PointAt(zip, $"xl/worksheets/sheet{n}.xml", Sheets.PartName);
		}

		var sheetSize = Encoding.UTF8.GetByteCount(Sheets.Worksheet(FirstRow)) + MiB;
		var options = NoHeader(maxUncompressedSize: OtherParts(package) + (long)(6.5 * sheetSize));

		using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(zip), options) : ExcelWorkbook.Open(new MemoryStream(zip), options);
		for (var n = 0; n < 6; n++)
		{
			using var reader = await workbook.OpenReaderAsync(async, n);
			Assert.Equal(["1"], await reader.ReadAllAsync(async));
		}

		using var seventh = await workbook.OpenReaderAsync(async, 6);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => seventh.ReadAllAsync(async));
		Assert.StartsWith("Reading xl/worksheets/sheet7.xml takes the workbook past ExcelReaderOptions.MaxUncompressedSize", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CountsGapFieldsSoThatAMillionCellsInTheLastColumnStop(bool async)
	{
		// A million rows of one cell in XFD: about 40 MB of XML that would make 16 billion empty fields. Each counts as a
		// byte (decision 5), so a 16 MB limit stops the reader at about the thousandth row: the same row with the fast path,
		// which takes the cells, and without, each in a workbook of its own, whose total starts at 0.
		var zip = Workbooks.Data("").SetStreamed(Sheets.PartName, stream => WriteRows(stream, 1_000_000, n => $"<row r=\"{n}\"><c r=\"XFD{n}\"><v>1</v></c></row>")).ToArray();
		var options = NoHeader(maxUncompressedSize: 16L * MiB);

		var stops = new List<(int Rows, string Message)>();
		foreach (var fastCells in new[] { true, false })
		{
			using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(zip), options) : ExcelWorkbook.Open(new MemoryStream(zip), options);
			workbook.fastCells = fastCells;
			using var reader = await workbook.OpenReaderAsync(async);
			var rows = 0;
			var e = await Assert.ThrowsAsync<InvalidDataException>(async () =>
			{
				while (async ? await reader.ReadAsync() : reader.Read())
				{
					rows++;
				}
			});

			Assert.StartsWith($"Reading {Sheets.PartName} takes the workbook past ExcelReaderOptions.MaxUncompressedSize", e.Message);
			Assert.InRange(rows, 1, (int)(16L * MiB / (CellReference.MaxColumns - 1)));
			stops.Add((rows, e.Message));
		}

		Assert.Equal(stops[0], stops[1]);
	}

	[Theory]
	[InlineData("value", false, true)]
	[InlineData("value", true, true)]
	[InlineData("attributes", false, true)]
	[InlineData("attributes", true, true)]
	[InlineData("value", false, false)]
	[InlineData("value", true, false)]
	[InlineData("attributes", false, false)]
	[InlineData("attributes", true, false)]
	public async Task StopsASingleTokenAtThePartLimit(string token, bool async, bool fastCells)
	{
		// A 300 MB value, or a cell with a million attributes, under a 4 MB part limit: the window stops growing there. The
		// value's cell is canonical, but never whole in the window, so the fast path leaves it to the fallback, which grows
		// the window as it does without the fast path.
		var package = Workbooks.Data("").SetStreamed(Sheets.PartName, stream =>
		{
			if (token == "value")
			{
				WriteSheet(stream, "<row r=\"1\"><c r=\"A1\"><v>", 300L * MiB, "</v></c></row>", (byte)'1');
			}
			else
			{
				Write(stream, SheetStart + "<row r=\"1\"><c r=\"A1\"");
				WriteRows(stream, 1_000_000, n => $" a{n}=\"\"", false);
				Write(stream, "><v>1</v></c></row>" + SheetEnd);
			}
		});
		var zip = package.ToArray();
		var input = new ReadTrackingStream(zip);
		var options = NoHeader(maxPartSize: 4L * MiB);

		using var workbook = async ? await ExcelWorkbook.OpenAsync(input, options) : ExcelWorkbook.Open(input, options);
		workbook.fastCells = fastCells;
		input.Forget();
		using var reader = await workbook.OpenReaderAsync(async);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAllAsync(async));
		Assert.EndsWith($"the token or cell there is larger than ExcelReaderOptions.MaxPartSize ({4L * MiB} bytes).", e.Message);

		AssertStoppedEarly(zip, input, Sheets.PartName, 4L * MiB);
	}

	[Theory]
	[InlineData("cell", false, true, true)]
	[InlineData("cell", true, true, true)]
	[InlineData("cell", false, true, false)]
	[InlineData("cell", true, true, false)]
	[InlineData("sheetData", false, true, true)]
	[InlineData("sheetData", true, true, true)]
	[InlineData("sheetData", false, false, true)]
	[InlineData("sheetData", true, false, true)]
	[InlineData("hidden row", false, true, true)]
	[InlineData("hidden row", true, true, true)]
	[InlineData("hidden row", false, false, true)]
	[InlineData("hidden row", true, false, true)]
	[InlineData("string", false, true, true)]
	[InlineData("string", true, true, true)]
	public async Task SkipsAMillionNestedElements(string where, bool async, bool rawSkips, bool fastCells)
	{
		// A million unknown elements nested in a cell, in sheetData, in a hidden row after the value, or in a shared string:
		// skipped by depth, without recursion, and the value read. In sheetData, merged cells are filled, so that the read
		// that finds their ranges skips sheetData; a hidden row is skipped whole; each raw, or token by token. The cell that
		// holds them is one the fast path declines, at its first unknown element, so the fallback reads it with the fast path
		// on, as with it off.
		var package = Workbooks.Data("").SetStreamed(Sheets.PartName, stream =>
		{
			Write(stream, SheetStart);
			if (where == "sheetData")
			{
				Nest(stream);
			}

			Write(stream, where == "string" ? "<row r=\"1\"><c r=\"A1\" t=\"s\">" : "<row r=\"1\"><c r=\"A1\">");
			if (where == "cell")
			{
				Nest(stream);
			}

			Write(stream, (where == "string" ? "<v>0</v>" : "<v>7</v>") + "</c></row>");
			if (where == "hidden row")
			{
				Write(stream, "<row r=\"2\" hidden=\"1\"><c r=\"A2\"><v>2</v></c>");
				Nest(stream);
				Write(stream, "</row>");
			}

			Write(stream, SheetEnd);
		}).SharedStringsPart("").SetStreamed(StringsPart, stream =>
		{
			Write(stream, $"<sst xmlns=\"{TestPackage.MainNamespace}\"><si>");
			if (where == "string")
			{
				Nest(stream);
			}

			Write(stream, "<t>seven</t></si></sst>");
		});
		var options = NoHeader() with { FillMergedCells = where is "sheetData" or "hidden row", SkipHiddenRows = where == "hidden row" };

		using var workbook = await Workbooks.OpenAsync(package, async, options);
		workbook.rawSkips = rawSkips;
		workbook.fastCells = fastCells;
		using var reader = await workbook.OpenReaderAsync(async);
		Assert.Equal([where == "string" ? "seven" : "7"], await reader.ReadAllAsync(async));
	}

	[Theory]
	[InlineData("xl/workbook.xml", false)]
	[InlineData("xl/workbook.xml", true)]
	[InlineData("xl/styles.xml", false)]
	[InlineData("xl/styles.xml", true)]
	[InlineData(StringsPart, false)]
	[InlineData(StringsPart, true)]
	[InlineData(Sheets.PartName, false)]
	[InlineData(Sheets.PartName, true)]
	public async Task NeverReadsAnExternalEntityOrExpandsOne(string part, bool async)
	{
		// A DOCTYPE with an external entity to a file that no one else may open, and the billion laughs: the part is
		// rejected at its DOCTYPE, the file is never opened (opening it would throw a sharing violation instead), and no
		// entity is expanded.
		var canary = Path.Combine(Path.GetTempPath(), $"CsvHelper.Excel.Tests.canary.{Guid.NewGuid():N}.txt");
		using var locked = new FileStream(canary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
		var laughs = string.Concat(Enumerable.Range(1, 9).Select(n => $"<!ENTITY lol{n} \"{string.Concat(Enumerable.Repeat($"&lol{n - 1};", 10))}\">"));
		var doctype = $"<!DOCTYPE lolz [<!ENTITY lol0 \"lol\">{laughs}<!ENTITY xxe SYSTEM \"{new Uri(canary).AbsoluteUri}\">]>";
		var package = Workbooks.Data(FirstRow).SharedStrings("<t>a</t>")
			.Replace(part, TestPackage.Declaration, TestPackage.Declaration + doctype)
			.Replace(Sheets.PartName, "<v>1</v>", "<v>&xxe;&lol9;</v>");

		var e = await Record.ExceptionAsync(async () =>
		{
			using var workbook = await Workbooks.OpenAsync(package, async, NoHeader());
			using var reader = await workbook.OpenReaderAsync(async);
			await reader.ReadAllAsync(async);
		});

		Assert.True(e is InvalidDataException or CsvFormatException, $"{e?.GetType().FullName ?? "no exception"}: {e?.Message}");
		Assert.Contains("it has a DOCTYPE, which Office Open XML parts must not have", e!.Message);
		Assert.Contains(part, e.Message);
	}

	[Theory]
	[InlineData("&#0;", false)]
	[InlineData("&#0;", true)]
	[InlineData("&#xD800;", false)]
	[InlineData("&#xD800;", true)]
	[InlineData("&#x110000;", false)]
	[InlineData("&#x110000;", true)]
	[InlineData("&undefined;", false)]
	[InlineData("&undefined;", true)]
	public async Task RejectsReferencesThatArentCharacters(string reference, bool async)
	{
		// In an inline string's t, which the fast path takes, and in a v, which it takes for every type: the same error,
		// at the same byte, with the fast path and without.
		foreach (var cell in new[] { $"<c r=\"A1\" t=\"inlineStr\"><is><t>a{reference}b</t></is></c>", $"<c r=\"A1\" t=\"str\"><v>a{reference}b</v></c>" })
		{
			var package = Workbooks.Data($"<row r=\"1\">{cell}</row>");
			var messages = new List<string>();
			foreach (var fastCells in new[] { true, false })
			{
				using var workbook = await Workbooks.OpenAsync(package, async, NoHeader());
				workbook.fastCells = fastCells;
				using var reader = await workbook.OpenReaderAsync(async);
				var e = await Assert.ThrowsAsync<CsvFormatException>(() => reader.ReadAllAsync(async));
				Assert.Equal("Data!A1", e.Location);
				Assert.Equal(1, e.LineNumber);
				Assert.Contains($"'{reference}'", e.Message);
				messages.Add(e.Message);
			}

			Assert.Equal(messages[0], messages[1]);
		}
	}

	[Theory]
	[InlineData(ExcelFormulas.FormulaText, false)]
	[InlineData(ExcelFormulas.FormulaText, true)]
	[InlineData(ExcelFormulas.CachedValue, false)]
	[InlineData(ExcelFormulas.CachedValue, true)]
	public async Task StopsAMillionSharedFormulaGroupsAtThePartLimit(ExcelFormulas formulas, bool async)
	{
		// A million cells that each define a shared formula group of their own. Read as text, the store counts each group's
		// formula and 64 bytes, 66 MB in all, toward a 4 MB part limit, which stops the reader at about the 63,000th group.
		// Read as their values, the formulas aren't held, and every row reads. The same with the fast path, which leaves a
		// cell with a formula to the fallback, and without, each in a workbook of its own.
		var zip = MillionGroups.Value;
		var options = NoHeader(maxPartSize: 4L * MiB, formulas: formulas);

		var stops = new List<(int Rows, string? Message)>();
		foreach (var fastCells in new[] { true, false })
		{
			using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(zip), options) : ExcelWorkbook.Open(new MemoryStream(zip), options);
			workbook.fastCells = fastCells;
			using var reader = await workbook.OpenReaderAsync(async);
			var rows = 0;
			var e = await Record.ExceptionAsync(async () =>
			{
				while (async ? await reader.ReadAsync() : reader.Read())
				{
					rows++;
				}
			});

			if (formulas == ExcelFormulas.CachedValue)
			{
				Assert.Null(e);
				Assert.Equal(1_000_000, rows);
			}
			else
			{
				Assert.Equal($"The shared formulas of {Sheets.PartName} take more than ExcelReaderOptions.MaxPartSize ({4L * MiB} bytes).", Assert.IsType<InvalidDataException>(e).Message);
				Assert.InRange(rows, 1, (int)(4L * MiB / 66));
			}

			stops.Add((rows, e?.Message));
		}

		Assert.Equal(stops[0], stops[1]);
	}

	[Theory]
	[InlineData(ExcelFormulas.FormulaText, false, true)]
	[InlineData(ExcelFormulas.FormulaText, true, true)]
	[InlineData(ExcelFormulas.CachedValue, false, true)]
	[InlineData(ExcelFormulas.CachedValue, true, true)]
	[InlineData(ExcelFormulas.FormulaText, false, false)]
	[InlineData(ExcelFormulas.FormulaText, true, false)]
	[InlineData(ExcelFormulas.CachedValue, false, false)]
	[InlineData(ExcelFormulas.CachedValue, true, false)]
	public async Task StopsALongFormulaAtThePartLimit(ExcelFormulas formulas, bool async, bool fastCells)
	{
		// A formula of 64 MB under a 4 MB part limit. A cell is read whole, its f with it, whether the formula is read or
		// skipped, so the window stops growing at the limit either way: with the fast path, which leaves a cell with a
		// formula to the fallback, as without.
		var package = Workbooks.Data("").SetStreamed(Sheets.PartName, stream => WriteSheet(stream, "<row r=\"1\"><c r=\"A1\"><f>", 64L * MiB, "</f><v>1</v></c></row>", (byte)'1'));
		var zip = package.ToArray();
		var input = new ReadTrackingStream(zip);
		var options = NoHeader(maxPartSize: 4L * MiB, formulas: formulas);

		using var workbook = async ? await ExcelWorkbook.OpenAsync(input, options) : ExcelWorkbook.Open(input, options);
		workbook.fastCells = fastCells;
		input.Forget();
		using var reader = await workbook.OpenReaderAsync(async);
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => reader.ReadAllAsync(async));
		Assert.EndsWith($"the token or cell there is larger than ExcelReaderOptions.MaxPartSize ({4L * MiB} bytes).", e.Message);

		AssertStoppedEarly(zip, input, Sheets.PartName, 4L * MiB);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StopsASharedFormulaThatGrowsPastThePartLimit(bool async)
	{
		// A shared formula of 1 MB, 1:1 repeated, under a 4 MB part limit. Moved a row down, it stays 1 MB and reads. Moved
		// to the last row it would be 4 MB (1048576:1048576), and the room for it, with the formula the store holds, passes
		// the limit.
		var formula = string.Join(",", Enumerable.Repeat("1:1", MiB / 4));
		var package = Workbooks.Data(
			$"<row r=\"1\"><c r=\"A1\"><f t=\"shared\" ref=\"A1:A1048576\" si=\"0\">{formula}</f></c></row>" +
			"<row r=\"2\"><c r=\"A2\"><f t=\"shared\" si=\"0\"/></c></row>" +
			"<row r=\"1048576\"><c r=\"A1048576\"><f t=\"shared\" si=\"0\"/></c></row>");
		var options = NoHeader(maxPartSize: 4L * MiB, formulas: ExcelFormulas.FormulaText);

		// The same with the fast path and without, each in a workbook of its own.
		foreach (var fastCells in new[] { true, false })
		{
			using var workbook = await Workbooks.OpenAsync(package, async, options);
			workbook.fastCells = fastCells;
			using var reader = await workbook.OpenReaderAsync(async);
			var records = new List<string>();
			var e = await Assert.ThrowsAsync<InvalidDataException>(async () =>
			{
				while (async ? await reader.ReadAsync() : reader.Read())
				{
					records.Add(reader.GetString(0));
				}
			});

			Assert.Equal($"The shared formulas of {Sheets.PartName} take more than ExcelReaderOptions.MaxPartSize ({4L * MiB} bytes).", e.Message);
			Assert.Equal(["=" + formula, "=" + formula.Replace("1:1", "2:2")], records);
		}
	}

	[Theory]
	[InlineData("rows", false)]
	[InlineData("rows", true)]
	[InlineData("cells", false)]
	[InlineData("cells", true)]
	public async Task CountsARepeatedSharedStringTowardTheLimit(string where, bool async)
	{
		// One shared string of a megabyte, read by a million rows (40 MB of XML), or by a row of 16,384 cells: each cell
		// counts the string's bytes beyond its own XML, so a 16 MB limit stops the reader within 16 of them, rather than after
		// a terabyte of fields, or a record of 16 GB. The cells, with r and without, are ones the fast path takes, and it
		// counts them as the fallback does: the reader stops at the same row, each read in a workbook of its own, whose total
		// starts at 0. So does a reader whose strings aren't pooled (PoolStrings off), each field's text a string of its own,
		// read with GetString in every record.
		var zip = Workbooks.Data("").SharedStrings($"<t>{new string('x', MiB)}</t>").SetStreamed(Sheets.PartName, stream =>
		{
			if (where == "rows")
			{
				WriteRows(stream, 1_000_000, n => $"<row r=\"{n}\"><c r=\"A{n}\" t=\"s\"><v>0</v></c></row>");
			}
			else
			{
				Write(stream, SheetStart + "<row r=\"1\">");
				WriteRows(stream, CellReference.MaxColumns, _ => "<c t=\"s\"><v>0</v></c>", false);
				Write(stream, "</row>" + SheetEnd);
			}
		}).ToArray();
		var options = NoHeader(maxPartSize: 4L * MiB, maxUncompressedSize: 16L * MiB);

		var stops = new List<(int Rows, string Message)>();
		foreach (var (fastCells, pooled) in new[] { (true, true), (false, true), (true, false), (false, false) })
		{
			using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(zip), options) : ExcelWorkbook.Open(new MemoryStream(zip), options);
			workbook.fastCells = fastCells;
			using var reader = await workbook.OpenReaderAsync(async, options with { PoolStrings = pooled });
			Assert.Equal(pooled, reader.Options.PoolStrings);
			var rows = 0;
			var e = await Assert.ThrowsAsync<InvalidDataException>(async () =>
			{
				while (async ? await reader.ReadAsync() : reader.Read())
				{
					Assert.Equal(MiB, reader.GetString(0).Length);
					rows++;
				}
			});

			Assert.StartsWith($"Reading {Sheets.PartName} takes the workbook past ExcelReaderOptions.MaxUncompressedSize", e.Message);
			Assert.InRange(rows, where == "rows" ? 1 : 0, where == "rows" ? 16 : 0);
			stops.Add((rows, e.Message));
		}

		Assert.All(stops, stop => Assert.Equal(stops[0], stop));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CountsARepeatedSharedFormulaTowardTheLimit(bool async)
	{
		// A shared formula of a megabyte and a million cells of its group: each moved formula counts its bytes beyond its
		// cell's XML, so a 16 MB limit stops the reader within 16 of them, rather than after a terabyte of fields and hours
		// of moving references.
		var formula = string.Join("+", Enumerable.Repeat("A1", MiB / 3));
		var package = Workbooks.Data("").SetStreamed(Sheets.PartName, stream =>
		{
			Write(stream, SheetStart + $"<row r=\"1\"><c r=\"B1\"><f t=\"shared\" ref=\"B1:B1000000\" si=\"0\">{formula}</f></c></row>");
			WriteRows(stream, 999_999, n => $"<row r=\"{n + 1}\"><c r=\"B{n + 1}\"><f t=\"shared\" si=\"0\"/></c></row>", false);
			Write(stream, SheetEnd);
		});
		var options = NoHeader(maxPartSize: 4L * MiB, maxUncompressedSize: 16L * MiB, formulas: ExcelFormulas.FormulaText);

		// The same row and message with the fast path and without, each in a workbook of its own, whose total starts at 0.
		var stops = new List<(int Rows, string Message)>();
		foreach (var fastCells in new[] { true, false })
		{
			using var workbook = await Workbooks.OpenAsync(package, async, options);
			workbook.fastCells = fastCells;
			using var reader = await workbook.OpenReaderAsync(async);
			var rows = 0;
			var e = await Assert.ThrowsAsync<InvalidDataException>(async () =>
			{
				while (async ? await reader.ReadAsync() : reader.Read())
				{
					rows++;
				}
			});

			Assert.StartsWith($"Reading {Sheets.PartName} takes the workbook past ExcelReaderOptions.MaxUncompressedSize", e.Message);
			Assert.InRange(rows, 1, 16);
			stops.Add((rows, e.Message));
		}

		Assert.Equal(stops[0], stops[1]);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task MovesFormulasNestedAMillionDeep(bool async)
	{
		// Shared formulas of a million parentheses around a reference, and a million brackets nested around one, and a million
		// brackets that never close: moved a row down in one pass each, without recursion. A reference in brackets is a
		// structured reference's text, which doesn't move.
		const int Depth = 1_000_000;
		var nested = new string('(', Depth) + "A1" + new string(')', Depth) + "+T[" + new string('[', Depth) + "A1" + new string(']', Depth) + "]+B1";
		var unclosed = "B1+T" + new string('[', Depth) + "A1";
		var package = Workbooks.Data(
			$"<row r=\"1\"><c r=\"C1\"><f t=\"shared\" ref=\"C1:C2\" si=\"0\">{nested}</f></c><c r=\"D1\"><f t=\"shared\" ref=\"D1:D2\" si=\"1\">{unclosed}</f></c></row>" +
			"<row r=\"2\"><c r=\"C2\"><f t=\"shared\" si=\"0\"/></c><c r=\"D2\"><f t=\"shared\" si=\"1\"/></c></row>");
		var options = NoHeader(formulas: ExcelFormulas.FormulaText);
		var movedNested = new string('(', Depth) + "A2" + new string(')', Depth) + "+T[" + new string('[', Depth) + "A1" + new string(']', Depth) + "]+B2";

		// The same with the fast path and without.
		foreach (var fastCells in new[] { true, false })
		{
			using var workbook = await Workbooks.OpenAsync(package, async, options);
			workbook.fastCells = fastCells;
			using var reader = await workbook.OpenReaderAsync(async);
			Assert.True(async ? await reader.ReadAsync() : reader.Read());
			Assert.True(async ? await reader.ReadAsync() : reader.Read());
			Assert.True(reader.GetString(2) == "=" + movedNested, "The nested formula didn't move as expected.");
			Assert.True(reader.GetString(3) == "=B2+T" + new string('[', Depth) + "A1", "The unclosed formula didn't move as expected.");
			Assert.False(async ? await reader.ReadAsync() : reader.Read());
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAbsurdIsoDatesInOnePass(bool async)
	{
		// t="d" texts of a million characters: a year of a million digits, a million digits of a second's fraction (of which
		// the first 20 count), a duration of a million-digit number of hours and one of a million zeros, and a date in a
		// million spaces. Each is read in one pass, the dates as dates and the others as text.
		const int Length = 1_000_000;
		var year = new string('2', Length) + "-01-02";
		var fraction = "2024-01-02T03:04:05.5" + new string('0', Length);
		var hours = "PT" + new string('1', Length) + "H";
		var zeros = "PT" + new string('0', Length) + "S";
		var spaced = new string(' ', Length) + "2024-01-02" + new string(' ', Length);
		var cells = new[] { year, fraction, hours, zeros, spaced }.Select((text, i) => $"<c r=\"{(char)('A' + i)}1\" t=\"d\" s=\"1\"><v>{text}</v></c>");
		var package = Workbooks.Data($"<row r=\"1\">{string.Concat(cells)}</row>");

		// The same with the fast path and without.
		foreach (var fastCells in new[] { true, false })
		{
			using var workbook = await Workbooks.OpenAsync(package, async, NoHeader());
			workbook.fastCells = fastCells;
			using var reader = await workbook.OpenReaderAsync(async);
			Assert.True(async ? await reader.ReadAsync() : reader.Read());
			Assert.True(reader.GetString(0) == year, "The year of a million digits isn't its text.");
			Assert.Equal(new DateTime(2024, 1, 2, 3, 4, 5, 500), reader.Parse<DateTime>(1));
			Assert.True(reader.GetString(2) == hours, "The duration of a million-digit number of hours isn't its text.");
			Assert.True(reader.GetString(3) == zeros, "The duration of a million zeros isn't its text.");
			Assert.Equal(new DateTime(2024, 1, 2), reader.Parse<DateTime>(4));
			Assert.False(reader.TryParse<DateTime>(0, out _));
			Assert.False(reader.TryParse<TimeSpan>(2, out _));
		}
	}

	[Theory]
	[InlineData("sheet", false, true)]
	[InlineData("sheet", true, true)]
	[InlineData("column", false, true)]
	[InlineData("column", true, true)]
	[InlineData("column before a row", false, true)]
	[InlineData("column before a row", true, true)]
	[InlineData("sheet", false, false)]
	[InlineData("sheet", true, false)]
	[InlineData("column", false, false)]
	[InlineData("column", true, false)]
	[InlineData("column before a row", false, false)]
	[InlineData("column before a row", true, false)]
	public async Task StopsAMergedRangeOfTheGridAtTheLimit(string read, bool async, bool rawSkips)
	{
		// A merged range of the whole grid around a top-left cell of a megabyte, under a 16 MB limit: each fill counts its
		// bytes before it is written. The whole sheet stops in its first row, before the 16,383 fills it would add, rather
		// than after 16 GB. The range's column B, which the top-left cell is left of, stops within 16 rows, which are rows the
		// file lacks, filled: after its last row, or before a row at the grid's end. The same, whether the read that finds the
		// ranges skips the rows raw or token by token, and the reader reads the cells through the fast path or not (the two
		// switches on together, or off together).
		var value = new string('x', MiB);
		var last = read == "column before a row" ? "<row r=\"1048576\"><c r=\"C1048576\"><v>2</v></c></row>" : "";
		var sheet = MergedSheet($"<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>{value}</t></is></c></row>{last}", 1, _ => "A1:XFD1048576");
		var package = Workbooks.Data("").Set(Sheets.PartName, sheet);
		var options = NoHeader(maxPartSize: 4L * MiB, maxUncompressedSize: 16L * MiB) with { FillMergedCells = true, Range = read == "sheet" ? null : "B:B" };

		using var workbook = await Workbooks.OpenAsync(package, async, options);
		workbook.rawSkips = rawSkips;
		workbook.fastCells = rawSkips;
		using var reader = await workbook.OpenReaderAsync(async);
		var rows = 0;
		var e = await Assert.ThrowsAsync<InvalidDataException>(async () =>
		{
			while (async ? await reader.ReadAsync() : reader.Read())
			{
				Assert.True(reader.GetString(0) == value, "A filled cell isn't the top-left cell's value.");
				rows++;
			}
		});

		Assert.StartsWith($"Reading {Sheets.PartName} takes the workbook past ExcelReaderOptions.MaxUncompressedSize", e.Message);
		Assert.InRange(rows, read == "sheet" ? 0 : 1, read == "sheet" ? 0 : 16);
	}

	[Theory]
	[InlineData(false, true)]
	[InlineData(true, true)]
	[InlineData(false, false)]
	[InlineData(true, false)]
	public async Task StopsAMillionMergedRangesAtThePartLimit(bool async, bool rawSkips)
	{
		// A million merged ranges take 20 MB as the reader holds them, which a 16 MB part limit stops at its 838,861st range,
		// when the reader opens, whether the read that finds them skips the rows raw or token by token.
		var package = Workbooks.Data("").Set(Sheets.PartName, MergedSheet(FirstRow, 1_000_000, n => $"A{n + 1}:B{n + 1}"));
		var options = NoHeader(maxPartSize: 16L * MiB) with { FillMergedCells = true };

		using var workbook = await Workbooks.OpenAsync(package, async, options);
		workbook.rawSkips = rawSkips;
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => workbook.OpenReaderAsync(async));
		Assert.Equal($"The merged cells of {Sheets.PartName} take more than ExcelReaderOptions.MaxPartSize ({16L * MiB} bytes).", e.Message);
	}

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

	[Theory]
	[InlineData(20, false, true)]
	[InlineData(20, true, true)]
	[InlineData(CellReference.MaxRow, false, true)]
	[InlineData(CellReference.MaxRow, true, true)]
	[InlineData(20, false, false)]
	[InlineData(CellReference.MaxRow, true, false)]
	public async Task StopsAHeaderSearchAfterItsRows(int maxRows, bool async, bool rawSkips)
	{
		// A sheet whose one row, the grid's last, holds the header after 64 MB of white space, which deflate makes about
		// 64 KB. A search of the first 20 rows stops at that row's tag, past the million rows the file lacks, and fails,
		// having read little of the sheet's compressed data. A search of every row finds it, trying no missing row, past the
		// white space before the cell, which the fast path passes over up to each window's end. The same with the search's
		// and the reader's scanners skipping raw or token by token, and reading cells through the fast path or not, the two
		// switches together.
		var package = Workbooks.Data("").SetStreamed(Sheets.PartName, stream =>
			WriteSheet(stream, "<row r=\"1048576\">", 64L * MiB, "<c r=\"A1048576\" t=\"inlineStr\"><is><t>Name</t></is></c></row>"));
		var zip = package.ToArray();
		var input = new ReadTrackingStream(zip);
		var options = new ExcelReaderOptions { HeaderRow = ExcelHeaderRow.Find(["Name"], maxRows) };

		using var workbook = async ? await ExcelWorkbook.OpenAsync(input, options) : ExcelWorkbook.Open(input, options);
		workbook.rawSkips = rawSkips;
		workbook.fastCells = rawSkips;
		input.Forget();
		if (maxRows == CellReference.MaxRow)
		{
			using var reader = await workbook.OpenReaderAsync(async);
			Assert.Empty(await reader.ReadAllAsync(async));
			Assert.Equal(new[] { "Name" }, reader.Headers);

			return;
		}

		var e = await Assert.ThrowsAsync<KeyNotFoundException>(() => workbook.OpenReaderAsync(async));
		Assert.Equal("No row of Data!1:20 has the columns 'Name': none of them has a value.", e.Message);

		var (start, length) = ZipBytes.DataRange(zip, Sheets.PartName);
		Assert.InRange(length, 48 * 1024, long.MaxValue);
		Assert.InRange(input.ReadInto(start, length), 1, 32 * 1024);
	}

	/// <summary>The options of a reader with no header, so that every row is a record, and these limits.</summary>
	/// <param name="maxPartSize">The part limit.</param>
	/// <param name="maxUncompressedSize">The workbook's limit.</param>
	/// <param name="formulas">What cells with a formula read as.</param>
	/// <returns>The options.</returns>
	private static ExcelReaderOptions NoHeader(long maxPartSize = 256L * MiB, long maxUncompressedSize = 4L << 30, ExcelFormulas formulas = ExcelFormulas.CachedValue) => new()
	{
		MaxPartSize = maxPartSize,
		MaxUncompressedSize = maxUncompressedSize,
		Formulas = formulas,
		Csv = new() { HasHeader = false },
	};

	/// <summary>
	/// Checks that the reader stopped early in an entry's compressed data: it read into it, but no further than twice the
	/// limit's share of it, plus 16 KB for the inflater's input buffer.
	/// </summary>
	/// <param name="zip">The archive's bytes.</param>
	/// <param name="input">The stream the workbook read.</param>
	/// <param name="part">The entry.</param>
	/// <param name="limit">The limit that stopped it, in inflated bytes.</param>
	private static void AssertStoppedEarly(byte[] zip, ReadTrackingStream input, string part, long limit)
	{
		var (start, length) = ZipBytes.DataRange(zip, part);
		var bound = (long)(2.0 * length * limit / ZipBytes.UncompressedSize(zip, part)) + 16 * 1024;
		Assert.InRange(bound, 1, length - 1);
		Assert.InRange(input.ReadInto(start, length), 1, bound);
	}

	/// <summary>
	/// Waits for work that takes linear time, failing when it takes longer than <see cref="LinearTimeLimit"/>; it then goes
	/// on on its thread, as the fuzzer leaves an input that runs too long.
	/// </summary>
	/// <typeparam name="T">The work's result.</typeparam>
	/// <param name="work">The work.</param>
	/// <returns>A task whose result is the work's.</returns>
	private static async Task<T> InLinearTimeAsync<T>(Func<Task<T>> work)
	{
		var run = Task.Run(work);
		using (var stop = new CancellationTokenSource())
		{
			var finished = await Task.WhenAny(run, Task.Delay(LinearTimeLimit, stop.Token));
			stop.Cancel();
			Assert.True(finished == run, $"Still running after {LinearTimeLimit.TotalSeconds} s.");
		}

		return await run;
	}

	/// <summary>The bytes of the parts a workbook reads besides its sheets: as <see cref="Workbooks.Data"/> makes them, without shared strings.</summary>
	/// <param name="package">The package.</param>
	/// <returns>The bytes.</returns>
	private static long OtherParts(TestPackage package) =>
		new[] { "[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "xl/styles.xml" }.Sum(p => (long)Encoding.UTF8.GetByteCount(package.Text(p)));

	/// <summary>A worksheet part, its rows followed by its merged ranges, as Excel writes them after <c>sheetData</c>.</summary>
	/// <param name="rows">The content of <c>sheetData</c>.</param>
	/// <param name="count">The number of ranges.</param>
	/// <param name="range">Makes a range's <c>ref</c> from its number, counting from 1.</param>
	/// <returns>The part's bytes.</returns>
	private static byte[] MergedSheet(string rows, int count, Func<int, string> range) => Build(stream =>
	{
		Write(stream, SheetStart + rows + $"</sheetData><mergeCells count=\"{count}\">");
		WriteRows(stream, count, n => $"<mergeCell ref=\"{range(n)}\"/>", false);
		Write(stream, "</mergeCells>" + SheetEnd.Substring("</sheetData>".Length));
	});

	/// <summary>The bytes that a callback writes.</summary>
	/// <param name="write">Writes them.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Build(Action<Stream> write)
	{
		var stream = new MemoryStream();
		write(stream);

		return stream.ToArray();
	}

	/// <summary>Writes a million unknown elements, each nested in the one before.</summary>
	/// <param name="stream">The entry's stream.</param>
	private static void Nest(Stream stream)
	{
		WriteRows(stream, 1_000_000, _ => "<x>", false);
		WriteRows(stream, 1_000_000, _ => "</x>", false);
	}

	/// <summary>Writes a worksheet part: its start, some rows, a filler of one byte repeated, more rows, and its end.</summary>
	/// <param name="stream">The entry's stream.</param>
	/// <param name="before">The XML before the filler.</param>
	/// <param name="filler">The filler's length.</param>
	/// <param name="after">The XML after the filler.</param>
	/// <param name="fill">The filler's byte: a space by default.</param>
	private static void WriteSheet(Stream stream, string before, long filler, string after, byte fill = (byte)' ')
	{
		Write(stream, SheetStart + before);
		Fill(stream, filler, fill);
		Write(stream, after + SheetEnd);
	}

	/// <summary>Writes a shared strings part of one string, padded with white space to a length.</summary>
	/// <param name="stream">The entry's stream.</param>
	/// <param name="filler">The white space's length.</param>
	private static void WriteStrings(Stream stream, long filler)
	{
		Write(stream, $"<sst xmlns=\"{TestPackage.MainNamespace}\"><si><t>a</t></si>");
		Fill(stream, filler, (byte)' ');
		Write(stream, "</sst>");
	}

	/// <summary>Writes rows of XML, each from its number, inside a worksheet part's sheetData, or alone.</summary>
	/// <param name="stream">The entry's stream.</param>
	/// <param name="count">The number of rows.</param>
	/// <param name="row">Makes a row's XML from its number, counting from 1.</param>
	/// <param name="wrap">Whether to write the worksheet's start and end around the rows, rather than the rows alone.</param>
	private static void WriteRows(Stream stream, int count, Func<int, string> row, bool wrap = true)
	{
		if (wrap)
		{
			Write(stream, SheetStart);
		}

		var text = new StringBuilder();
		for (var n = 1; n <= count; n++)
		{
			text.Append(row(n));
			if (text.Length > 60_000)
			{
				Write(stream, text.ToString());
				text.Clear();
			}
		}

		Write(stream, text.ToString());
		if (wrap)
		{
			Write(stream, SheetEnd);
		}
	}

	/// <summary>Writes a byte repeated.</summary>
	/// <param name="stream">The entry's stream.</param>
	/// <param name="count">How many times.</param>
	/// <param name="fill">The byte.</param>
	private static void Fill(Stream stream, long count, byte fill)
	{
		var chunk = fill == (byte)' ' ? Spaces : Enumerable.Repeat(fill, Spaces.Length).ToArray();
		for (var left = count; left > 0; left -= chunk.Length)
		{
			stream.Write(chunk, 0, (int)Math.Min(chunk.Length, left));
		}
	}

	/// <summary>Writes text as UTF-8.</summary>
	/// <param name="stream">The entry's stream.</param>
	/// <param name="text">The text.</param>
	private static void Write(Stream stream, string text)
	{
		var bytes = Encoding.UTF8.GetBytes(text);
		stream.Write(bytes, 0, bytes.Length);
	}
}
