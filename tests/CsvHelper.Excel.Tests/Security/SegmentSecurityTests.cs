using System.Globalization;
using System.Text;
using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Sheet;
#if NET
using Xunit.Abstractions;
#endif

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// The guard's limits with segments (Phase 9's step 8, the plan's "The guard's limits"). The security suite's sheet bombs
/// (<see cref="SecurityTests"/>: gaps to <c>XFD</c>, missing rows, a repeated shared string, merged fills, which read
/// serially, and white space that inflates past the limit), read under
/// <see cref="CsvReader.ParallelEnumerate{T}(Func{CsvReader, T}, int)"/> with segments forced, end in the sequential read's
/// exception and message. The records before a trip are a prefix of the sequential ones, as many within a window's and a
/// segment's bytes of the sequential read's: the pipeline inflates ahead uncounted, and the stitcher charges a segment
/// before it appends one, falling back to the serial read where the limit would trip, whose window then reads the same
/// bytes from another place. Where nothing but the order of reading decides, the records are the same. Rows longer than
/// the part limit read as they read sequentially; a corrupt deflate stream ends the read as it ends the sequential one;
/// and every inflated byte counts once, whoever inflated it, so a workbook's limit stops the same read of a sheet whether
/// its reads were sequential or in segments. Each read is in a workbook of its own, whose total starts at 0, unless it
/// counts reads. Every bomb is read with the workbook's fast paths (its raw skips and fast cells, Phase 9's steps 2 and 3)
/// on and off, the two together, and each read in segments is compared with the sequential read under the same switches.
/// <para>
/// Phase 9's step 11 adds the rest of <see cref="SecurityTests"/>' sheet-level bombs, each after
/// <see cref="RowsBefore"/> rows, so that the segments begin before it and it falls in one, or in the serial read the
/// segments fall back to where no segment can hold it: a token at the part limit, nested elements, an external entity,
/// references that aren't characters, a zip that understates the sheet's size, entries that share one entry's data, the
/// shared-formula bombs under <see cref="ExcelFormulas.CachedValue"/>, and absurd ISO dates, synchronously and not; a
/// megabyte in a hidden row, which a raw skip passes over inside a segment or after the segments stop, and a hidden row
/// that only a raw skip passes over; and a cell past the part limit in a later segment, through the public API with the
/// default switches and with segments forced. The bombs
/// that end in another error than the workbook's limit read the same records as the sequential read, with its error, type,
/// message and place.
/// </para>
/// </summary>
public class SegmentSecurityTests
{
	/// <summary>A mebibyte.</summary>
	private const int MiB = 1 << 20;

	/// <summary>The degree the bombs are read at: more workers than the least, and than one block of the ring.</summary>
	private const int Degree = 4;

	/// <summary>
	/// The rows of a number each before a bomb that comes after rows (<see cref="AroundRows"/>): about 180 KB, past the
	/// serial window that the segments take their first bytes from, so that the bomb is a segment's, or the serial read's
	/// after the segments stop.
	/// </summary>
	private const int RowsBefore = 4000;

	/// <summary>The number of the row of a bomb that comes after <see cref="RowsBefore"/> rows.</summary>
	private const int BombRow = RowsBefore + 1;

	/// <summary>The rows of a number each after a bomb that comes after rows.</summary>
	private const int RowsAfter = 10;

	/// <summary>
	/// How deep the nested elements of a bomb in segments are: half a million, 3.5 MB of tags, so that a segment holds them
	/// with their row within its cap (4 MB), and a skip that recursed would still run out of stack.
	/// </summary>
	private const int Depth = 500_000;

	/// <summary>The message of a read that takes the workbook past its limit, up to the limit's size.</summary>
	private const string PastTheLimit = "Reading xl/worksheets/sheet1.xml takes the workbook past ExcelReaderOptions.MaxUncompressedSize";

	/// <summary>How long a bomb's read may take: the sequential read of some takes seconds.</summary>
	private static readonly TimeSpan BombLimit = TimeSpan.FromMinutes(5);

	/// <summary>A worksheet part as <see cref="Sheets.Worksheet(string)"/> writes it, up to its rows.</summary>
	private static readonly string SheetStart = Sheets.Worksheet("").Substring(0, Sheets.Worksheet("").IndexOf("</sheetData>", StringComparison.Ordinal));

	/// <summary>A worksheet part as <see cref="Sheets.Worksheet(string)"/> writes it, from after its rows.</summary>
	private static readonly string SheetEnd = Sheets.Worksheet("").Substring(SheetStart.Length);

	/// <summary>The fast paths' switches each bomb is read with: on together, and off together.</summary>
	public static TheoryData<bool> FastPaths => new() { true, false };

	/// <summary>Whether a bomb is opened and read asynchronously, and the fast paths' switches: each of the four.</summary>
	public static TheoryData<bool, bool> AsyncAndFastPaths => new() { { false, true }, { true, true }, { false, false }, { true, false } };

	[Theory]
	[MemberData(nameof(FastPaths))]
	public async Task StopsAGapBombAsTheSequentialReadDoes(bool fast)
	{
		// A million rows of one cell in XFD (SecurityTests' gap amplification), under a 16 MB limit: each row's 16,383 empty
		// fields count a byte each. A segment's block passes its cap within a few dozen rows, so the stitcher falls back,
		// and the serial read trips within a few rows of where the sequential read trips.
		var zip = Workbooks.Data("").SetStreamed(Sheets.PartName, stream => WriteRows(stream, 1_000_000, n => $"<row r=\"{n}\"><c r=\"XFD{n}\"><v>1</v></c></row>")).ToArray();

		var reads = await AssertTripsAsSequentiallyAsync(zip, NoHeader(maxUncompressedSize: 16L * MiB), 36 + CellReference.MaxColumns - 1, "gaps to XFD", fast);

		Assert.All(reads, counts => Assert.Equal(1L, counts.Starts));
		Assert.All(reads, counts => Assert.True(counts.Fallbacks >= 1, counts.ToString()));
	}

	[Theory]
	[InlineData("rows", true)]
	[InlineData("cells", true)]
	[InlineData("rows", false)]
	[InlineData("cells", false)]
	public async Task StopsARepeatedSharedStringAsTheSequentialReadDoes(string where, bool fast)
	{
		// One shared string of a megabyte, read by a million rows or by a row of 16,384 cells, under a 16 MB limit: each cell
		// counts the string's bytes beyond its own XML. In rows, a block takes a megabyte a row and passes its cap at its
		// fourth; in one row, the first fill never ends, and no segment begins.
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

		var reads = await AssertTripsAsSequentiallyAsync(zip, NoHeader(maxPartSize: 4L * MiB, maxUncompressedSize: 16L * MiB), MiB, $"a repeated shared string in {where}", fast);

		Assert.All(reads, counts => Assert.Equal(where == "rows" ? 1L : 0L, counts.Starts));
	}

	[Theory]
	[InlineData(false, true)]
	[InlineData(true, true)]
	[InlineData(false, false)]
	[InlineData(true, false)]
	public async Task CountsMissingRowsAsTheSequentialReadDoes(bool skipEmptyRows, bool fast)
	{
		// 500 rows, then the grid's last: kept, the missing rows between count a byte each, written by the stitcher between
		// two segments, or by the serial read once it falls back, and a limit of 300,000 bytes stops them; skipped, they
		// count nothing, and every row reads.
		var rows = string.Concat(Enumerable.Range(1, 500).Select(n => $"<row r=\"{n}\"><c r=\"A{n}\"><v>{n}</v></c></row>")) +
			$"<row r=\"{CellReference.MaxRow}\"><c r=\"A{CellReference.MaxRow}\"><v>2</v></c></row>";
		var zip = Workbooks.Data(rows).ToArray();
		var options = NoHeader(maxUncompressedSize: 300_000);
		options = options with { Csv = options.Csv with { SkipEmptyLines = skipEmptyRows } };
		if (!skipEmptyRows)
		{
			await AssertTripsAsSequentiallyAsync(zip, options, 1, "missing rows kept", fast);

			return;
		}

		var expected = await ReadAloneAsync(zip, options, false, 0, fast);
		Assert.Null(expected.Error);
		Assert.Equal(501, expected.Records.Count);
		foreach (var size in ParallelReads.Sizes)
		{
			var actual = await ParallelReads.WithinAsync(() => ReadAloneAsync(zip, options, true, size, fast), $"missing rows skipped, segments of {size}");

			Assert.Null(ParallelReads.Difference(expected, actual));
			Assert.Equal(1L, actual.Counts.Starts);
		}
	}

	[Theory]
	[InlineData("sheet", true)]
	[InlineData("column", true)]
	[InlineData("sheet", false)]
	[InlineData("column", false)]
	public async Task StopsAMergedRangeOfTheGridAsTheSequentialReadDoes(string read, bool fast)
	{
		// SecurityTests' merged range of the whole grid around a megabyte's value, under a 16 MB limit: with merged cells
		// filled, the read is serial, so it trips where the sequential read trips, after the same records.
		var value = new string('x', MiB);
		var package = Workbooks.Data("").Set(Sheets.PartName, MergedScannerTests.Worksheet($"<row r=\"1\"><c r=\"A1\" t=\"inlineStr\"><is><t>{value}</t></is></c></row>", "A1:XFD1048576"));
		var options = NoHeader(maxPartSize: 4L * MiB, maxUncompressedSize: 16L * MiB) with { FillMergedCells = true, Range = read == "sheet" ? null : "B:B" };
		var zip = package.ToArray();

		var expected = await ReadAloneAsync(zip, options, false, 0, fast, describe: Light);

		Assert.StartsWith(PastTheLimit, Assert.IsType<InvalidDataException>(expected.Error).Message);
		foreach (var size in ParallelReads.Sizes)
		{
			var actual = await ParallelReads.WithinAsync(() => ReadAloneAsync(zip, options, true, size, fast, describe: Light), $"a merged range, {read}, segments of {size}", BombLimit);

			Assert.Null(ParallelReads.Difference(expected, actual));
			Assert.Equal(0L, actual.Counts.Starts);
		}
	}

	[Theory]
	[MemberData(nameof(FastPaths))]
	public async Task StopsWhiteSpaceThatInflatesPastTheLimitAfterTheRowsBeforeIt(bool fast)
	{
		// 500 rows, then 64 MB of white space, which deflate makes about 64 KB, under a 16 MB limit and a 64 KB part limit. The
		// segments begin in the rows; in the white space, no row starts within a segment's cap (32 KB), so the cutting stops
		// there and the serial read trips in it, after every row. The inflater stopped about a quarter of the way into the
		// sheet's compressed data, though the pipeline read ahead of the serial read.
		var rows = string.Concat(Enumerable.Range(1, 500).Select(n => $"<row r=\"{n}\"><c r=\"A{n}\"><v>{n}</v></c></row>"));
		var zip = Workbooks.Data("").SetStreamed(Sheets.PartName, stream =>
		{
			Write(stream, SheetStart + rows);
			Fill(stream, 64L * MiB);
			Write(stream, "<row r=\"501\"><c r=\"A501\"><v>501</v></c></row>" + SheetEnd);
		}).ToArray();
		var options = NoHeader(maxPartSize: 64 * 1024, maxUncompressedSize: 16L * MiB);

		var expected = await ReadAloneAsync(zip, options, false, 0, fast);

		Assert.Equal(500, expected.Records.Count);
		Assert.Equal($"{PastTheLimit} ({16L * MiB} bytes uncompressed).", Assert.IsType<InvalidDataException>(expected.Error).Message);
		foreach (var size in ParallelReads.Sizes)
		{
			var input = new ReadTrackingStream(zip);
			using var workbook = ExcelWorkbook.Open(input, options);
			input.Forget();
			ParallelReads.FastPaths(workbook, fast);
			ParallelReads.Force(workbook, size);

			var actual = await ParallelReads.WithinAsync(() => ParallelReads.ReadInParallel(workbook, null, options, Degree), $"white space, segments of {size}", BombLimit);

			Assert.Null(ParallelReads.Difference(expected, actual));
			Assert.Equal(1L, actual.Counts.Starts);
			Assert.True(actual.Counts.Fallbacks >= 1, actual.Counts.ToString());
			AssertStoppedEarly(zip, input, 16L * MiB);
		}
	}

	[Theory]
	[MemberData(nameof(FastPaths))]
	public async Task ReadsRowsLongerThanThePartLimit(bool fast)
	{
		// Rows of 80 KB (4,000 cells) under a 64 KB part limit: a sequential read reads them, since only a cell must fit its
		// window, and so does a read in segments, which can't cut them (a segment is at most half the limit) and falls back.
		var rows = new StringBuilder();
		for (var n = 1; n <= 230; n++)
		{
			var cells = n is > 100 and <= 130 ? 4000 : 2;
			rows.Append($"<row r=\"{n}\">");
			for (var c = 0; c < cells; c++)
			{
				rows.Append($"<c><v>{n * 10_000 + c}</v></c>");
			}

			rows.Append("</row>");
		}

		var zip = Workbooks.Data(rows.ToString()).ToArray();
		var options = NoHeader(maxPartSize: 64 * 1024);

		var expected = await ReadAloneAsync(zip, options, false, 0, fast);

		Assert.Null(expected.Error);
		Assert.Equal(230, expected.Records.Count);
		foreach (var size in ParallelReads.Sizes)
		{
			var actual = await ParallelReads.WithinAsync(() => ReadAloneAsync(zip, options, true, size, fast), $"rows past the part limit, segments of {size}");

			Assert.Null(ParallelReads.Difference(expected, actual));
			Assert.Equal(1L, actual.Counts.Starts);
			Assert.True(actual.Counts.Fallbacks >= 1, actual.Counts.ToString());
		}
	}

	[Theory]
	[MemberData(nameof(FastPaths))]
	public async Task EndsAtACorruptDeflateStreamAsTheSequentialReadDoes(bool fast)
	{
		// 64 bytes in the middle of the sheet's deflate stream flipped: the inflater fails there, on the pipeline's thread or
		// on the serial read's, and the read ends in the sequential read's exception, after a prefix of its records, as many
		// within a read of the inflater's (whose bytes are lost with its error) and a segment.
		var zip = SegmentSheets.Numbers(20_000).ToArray();
		var (start, length) = ZipBytes.DataRange(zip, Sheets.PartName);
		for (var i = 0; i < 64; i++)
		{
			zip[start + (length / 2) + i] ^= 0xFF;
		}

		var options = ParallelReads.Small;
		var expected = await ReadAloneAsync(zip, options, false, 0, fast, describe: Line);

		Assert.True(expected.Error is not null && FuzzTests.IsExpected(expected.Error), ParallelReads.Show(expected.Error));
		foreach (var size in ParallelReads.Sizes)
		{
			var actual = await ParallelReads.WithinAsync(() => ReadAloneAsync(zip, options, true, size, fast, describe: Line), $"a corrupt deflate stream, segments of {size}");

			Assert.Null(ParallelReads.ErrorDifference(expected.Error, actual.Error));
			AssertPrefix(expected.Records, actual.Records, (256 * 1024 + size) / 90 + 2, $"a corrupt deflate stream, segments of {size}");
		}
	}

	[Theory]
	[MemberData(nameof(FastPaths))]
	public async Task CountsEveryReadOfASheetOnce(bool fast)
	{
		// A sheet of 2 MB read whole again and again, under a limit of the other parts and four and a half sheets: the fifth
		// read passes it, read sequentially or in segments. Every inflated byte counts once, whether the serial read, the
		// pipeline's thread or the stop inflated it: none twice, and none not at all.
		var package = SegmentSheets.Numbers(20_000);
		var sheet = Encoding.UTF8.GetByteCount(package.Text(Sheets.PartName));
		Assert.True(sheet > 3 * MiB / 2);
		var options = ParallelReads.Small with { MaxUncompressedSize = OtherParts(package) + (long)(4.5 * sheet) };
		foreach (var parallel in new[] { false, true })
		{
			using var workbook = ExcelWorkbook.Open(package.ToStream(), options);
			ParallelReads.FastPaths(workbook, fast);
			ParallelReads.Force(workbook, 4096);
			for (var read = 1; read <= 5; read++)
			{
				var reading = parallel
					? await ParallelReads.WithinAsync(() => ParallelReads.ReadInParallel(workbook, null, options, Degree, Line), $"read {read}")
					: ParallelReads.ReadSequentially(workbook, null, options, Line);
				var what = $"{(parallel ? "in segments" : "sequentially")}, read {read}";
				if (read < 5)
				{
					Assert.True(reading.Error is null, $"{what}: {ParallelReads.Show(reading.Error)}");
					Assert.Equal(20_000, reading.Records.Count);
				}
				else
				{
					Assert.True(reading.Error is InvalidDataException e && e.Message.StartsWith(PastTheLimit, StringComparison.Ordinal), $"{what}: {ParallelReads.Show(reading.Error)}");
				}
			}
		}
	}

	/// <summary>
	/// A 300 MB value, or a cell with a million attributes, in the row after <see cref="RowsBefore"/> rows, under a 4 MB part
	/// limit (<see cref="SecurityTests"/>' token at the part limit): no segment holds the row, since a segment is at most half
	/// the limit, so the cutting stops before it and the serial read trips in it, after every row before it, with the
	/// sequential read's exception and message.
	/// </summary>
	/// <param name="token">The token: a value, or a cell's attributes.</param>
	/// <param name="async">Whether the workbook and its reader are opened asynchronously, and the sequential read reads so.</param>
	/// <param name="fast">Whether the workbook's fast paths are on.</param>
	/// <returns>A task that completes when the reads are checked.</returns>
	[Theory]
	[InlineData("value", false, true)]
	[InlineData("value", true, true)]
	[InlineData("attributes", false, true)]
	[InlineData("attributes", true, true)]
	[InlineData("value", false, false)]
	[InlineData("value", true, false)]
	[InlineData("attributes", false, false)]
	[InlineData("attributes", true, false)]
	public async Task StopsASingleTokenAtThePartLimitAsTheSequentialReadDoes(string token, bool async, bool fast)
	{
		var zip = AroundRows(stream =>
		{
			Write(stream, $"<row r=\"{BombRow}\"><c r=\"A{BombRow}\"");
			if (token == "value")
			{
				Write(stream, "><v>");
				Fill(stream, 300L * MiB, (byte)'1');
				Write(stream, "</v></c></row>");
			}
			else
			{
				WriteRows(stream, 1_000_000, n => $" a{n}=\"\"", false);
				Write(stream, "><v>1</v></c></row>");
			}
		});

		var (expected, reads) = await AssertReadsAsSequentiallyAsync(zip, NoHeader(maxPartSize: 4L * MiB), 1, $"a token of {token} past the part limit", fast, async, Line);

		Assert.Equal(RowsBefore, expected.Records.Count);
		Assert.EndsWith($"the token or cell there is larger than ExcelReaderOptions.MaxPartSize ({4L * MiB} bytes).", Assert.IsType<InvalidDataException>(expected.Error).Message);
		Assert.All(reads, counts => Assert.Equal(1L, counts.Starts));
		Assert.All(reads, counts => Assert.True(counts.Fallbacks >= 1, counts.ToString()));
	}

	/// <summary>
	/// Half a million unknown elements nested in a cell, between rows in <c>sheetData</c>, or in a hidden row after its
	/// value (<see cref="SecurityTests"/>' nested elements), after <see cref="RowsBefore"/> rows: within a segment's cap, so
	/// that a worker meets them, and skips them by depth, without recursion, on its thread's stack, and the hidden row raw or
	/// token by token, with no fallback to the serial read. Every other row reads, as it reads sequentially.
	/// </summary>
	/// <param name="where">Where the elements are.</param>
	/// <param name="async">Whether the workbook and its reader are opened asynchronously, and the sequential read reads so.</param>
	/// <param name="fast">Whether the workbook's fast paths are on.</param>
	/// <returns>A task that completes when the reads are checked.</returns>
	[Theory]
	[InlineData("cell", false, true)]
	[InlineData("cell", true, true)]
	[InlineData("between rows", false, true)]
	[InlineData("between rows", true, true)]
	[InlineData("hidden row", false, true)]
	[InlineData("hidden row", true, true)]
	[InlineData("cell", false, false)]
	[InlineData("cell", true, false)]
	[InlineData("between rows", false, false)]
	[InlineData("between rows", true, false)]
	[InlineData("hidden row", false, false)]
	[InlineData("hidden row", true, false)]
	public async Task SkipsNestedElementsAsTheSequentialReadDoes(string where, bool async, bool fast)
	{
		var zip = AroundRows(stream =>
		{
			if (where == "between rows")
			{
				Nest(stream);
			}

			Write(stream, where == "hidden row" ? $"<row r=\"{BombRow}\" hidden=\"1\">" : $"<row r=\"{BombRow}\">");
			Write(stream, $"<c r=\"A{BombRow}\">");
			if (where == "cell")
			{
				Nest(stream);
			}

			Write(stream, "<v>7</v></c>");
			if (where == "hidden row")
			{
				Nest(stream);
			}

			Write(stream, "</row>");
		});
		var options = NoHeader() with { SkipHiddenRows = where == "hidden row" };

		var (expected, reads) = await AssertReadsAsSequentiallyAsync(zip, options, 1, $"nested elements, {where}", fast, async);

		Assert.Null(expected.Error);
		Assert.Equal(RowsBefore + (where == "hidden row" ? 0 : 1) + RowsAfter, expected.Records.Count);
		Assert.All(reads, counts => Assert.Equal(1L, counts.Starts));
		Assert.All(reads, counts => Assert.Equal(0L, counts.Fallbacks));
	}

	/// <summary>
	/// A DOCTYPE with an external entity to a file that no one else may open, and the billion laughs, and a cell that names
	/// both, in the row after <see cref="RowsBefore"/> rows (<see cref="SecurityTests"/>' external entity): the DOCTYPE after
	/// the sheet's XML declaration, where the first fill rejects it, before any segment; or between rows, in a segment, which
	/// a worker leaves to the serial read at its <c>&lt;!</c>, which rejects it there. The file is never opened (opening it
	/// would throw a sharing violation, which no read expects), and no entity is expanded: the sequential read's records and
	/// error.
	/// </summary>
	/// <param name="where">Where the DOCTYPE is.</param>
	/// <param name="async">Whether the workbook and its reader are opened asynchronously, and the sequential read reads so.</param>
	/// <param name="fast">Whether the workbook's fast paths are on.</param>
	/// <returns>A task that completes when the reads are checked.</returns>
	[Theory]
	[InlineData("declaration", false, true)]
	[InlineData("declaration", true, true)]
	[InlineData("between rows", false, true)]
	[InlineData("between rows", true, true)]
	[InlineData("declaration", false, false)]
	[InlineData("declaration", true, false)]
	[InlineData("between rows", false, false)]
	[InlineData("between rows", true, false)]
	public async Task NeverReadsAnExternalEntityInSegments(string where, bool async, bool fast)
	{
		var canary = Path.Combine(Path.GetTempPath(), $"CsvHelper.Excel.Tests.canary.{Guid.NewGuid():N}.txt");
		using var locked = new FileStream(canary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 4096, FileOptions.DeleteOnClose);
		var laughs = string.Concat(Enumerable.Range(1, 9).Select(n => $"<!ENTITY lol{n} \"{string.Concat(Enumerable.Repeat($"&lol{n - 1};", 10))}\">"));
		var doctype = $"<!DOCTYPE lolz [<!ENTITY lol0 \"lol\">{laughs}<!ENTITY xxe SYSTEM \"{new Uri(canary).AbsoluteUri}\">]>";
		var start = where == "declaration" ? SheetStart.Replace(TestPackage.Declaration, TestPackage.Declaration + doctype) : SheetStart;
		var zip = AroundRows(
			stream =>
			{
				if (where == "between rows")
				{
					Write(stream, doctype);
				}

				Write(stream, $"<row r=\"{BombRow}\"><c r=\"A{BombRow}\" t=\"str\"><v>&xxe;&lol9;</v></c></row>");
			},
			start);

		var (expected, reads) = await AssertReadsAsSequentiallyAsync(zip, NoHeader(), 1, $"a DOCTYPE, {where}", fast, async);

		Assert.True(expected.Error is InvalidDataException or CsvFormatException, ParallelReads.Show(expected.Error));
		Assert.Contains("it has a DOCTYPE, which Office Open XML parts must not have", expected.Error!.Message);
		Assert.Contains(Sheets.PartName, expected.Error.Message);
		Assert.Equal(where == "declaration" ? 0 : RowsBefore, expected.Records.Count);
		Assert.All(reads, counts => Assert.Equal(where == "declaration" ? 0L : 1L, counts.Starts));
		Assert.All(reads, counts => Assert.Equal(where == "declaration" ? 0L : 1L, counts.Fallbacks));
	}

	/// <summary>
	/// References that aren't characters, in an inline string's <c>t</c> or in a <c>v</c>, in the row after
	/// <see cref="RowsBefore"/> rows (<see cref="SecurityTests"/>' references): a worker that meets one marks its segment,
	/// and the serial read throws there, after every row before it, the sequential read's error at the same cell and line.
	/// </summary>
	/// <param name="reference">The reference.</param>
	/// <param name="async">Whether the workbook and its reader are opened asynchronously, and the sequential read reads so.</param>
	/// <param name="fast">Whether the workbook's fast paths are on.</param>
	/// <returns>A task that completes when the reads are checked.</returns>
	[Theory]
	[InlineData("&#0;", false, true)]
	[InlineData("&#0;", true, false)]
	[InlineData("&#xD800;", false, true)]
	[InlineData("&#xD800;", true, false)]
	[InlineData("&#x110000;", true, true)]
	[InlineData("&#x110000;", false, false)]
	[InlineData("&undefined;", true, true)]
	[InlineData("&undefined;", false, false)]
	public async Task RejectsReferencesThatArentCharactersAsTheSequentialReadDoes(string reference, bool async, bool fast)
	{
		foreach (var cell in new[] { $"<c r=\"A{BombRow}\" t=\"inlineStr\"><is><t>a{reference}b</t></is></c>", $"<c r=\"A{BombRow}\" t=\"str\"><v>a{reference}b</v></c>" })
		{
			var zip = AroundRows(stream => Write(stream, $"<row r=\"{BombRow}\">{cell}</row>"));

			var (expected, reads) = await AssertReadsAsSequentiallyAsync(zip, NoHeader(), 1, $"{reference} in {cell}", fast, async);

			var e = Assert.IsType<CsvFormatException>(expected.Error);
			Assert.Equal($"Data!A{BombRow}", e.Location);
			Assert.Equal(BombRow, e.LineNumber);
			Assert.Contains($"'{reference}'", e.Message);
			Assert.Equal(RowsBefore, expected.Records.Count);
			Assert.All(reads, counts => Assert.Equal(1L, counts.Starts));
		}
	}

	/// <summary>
	/// A sheet of <see cref="RowsBefore"/> rows, 20 MB of white space and ten rows more, under a 16 MB limit and a 1 MB part
	/// limit, whose zip headers (the central directory and the local header) declare an uncompressed size of 100,000 bytes,
	/// inside the rows, or half its compressed size (<see cref="SecurityTests"/>' understated size): the pipeline's thread
	/// inflates the part's stream that the serial read began, so whether the zip reader stops at the declared size or not,
	/// the read in segments ends as the sequential read ends, in an error.
	/// </summary>
	/// <param name="size">The size the zip understates: uncompressed or compressed.</param>
	/// <param name="async">Whether the workbook and its reader are opened asynchronously, and the sequential read reads so.</param>
	/// <param name="fast">Whether the workbook's fast paths are on.</param>
	/// <returns>A task that completes when the reads are checked.</returns>
	[Theory]
	[InlineData("uncompressed", false, true)]
	[InlineData("uncompressed", true, true)]
	[InlineData("compressed", false, true)]
	[InlineData("compressed", true, true)]
	[InlineData("uncompressed", false, false)]
	[InlineData("uncompressed", true, false)]
	[InlineData("compressed", false, false)]
	[InlineData("compressed", true, false)]
	public async Task EndsAsTheSequentialReadDoesWhenTheZipUnderstatesTheSheetsSize(string size, bool async, bool fast)
	{
		var zip = AroundRows(stream => Fill(stream, 20L * MiB));
		if (size == "uncompressed")
		{
			ZipBytes.SetUncompressedSize(zip, Sheets.PartName, 100_000);
		}
		else
		{
			ZipBytes.SetCompressedSize(zip, Sheets.PartName, ZipBytes.CompressedSize(zip, Sheets.PartName) / 2);
		}

		var (expected, reads) = await AssertReadsAsSequentiallyAsync(zip, NoHeader(maxPartSize: MiB, maxUncompressedSize: 16L * MiB), 1, $"an understated {size} size", fast, async, Line);

		Assert.True(expected.Error is InvalidDataException or CsvFormatException, ParallelReads.Show(expected.Error));
		Assert.All(reads, counts => Assert.Equal(1L, counts.Starts));
	}

	/// <summary>
	/// Twelve sheets whose central directory records all point at the first sheet's data, a sheet of 20,000 rows, read in
	/// turn in one workbook, under a limit of the other parts and six and a half sheets (<see cref="SecurityTests"/>' shared
	/// entry data): each reads as the first, and each read counts toward the workbook's total, whoever inflated its bytes, so
	/// that the seventh stops, in segments as sequentially. The first six read the sequential records; the seventh ends in
	/// its error, after a prefix of its records, as many within a window's and a segment's.
	/// </summary>
	/// <param name="async">Whether the workbook and its readers are opened asynchronously, and the sequential reads read so.</param>
	/// <param name="fast">Whether the workbook's fast paths are on.</param>
	/// <returns>A task that completes when the reads are checked.</returns>
	[Theory]
	[MemberData(nameof(AsyncAndFastPaths))]
	public async Task CountsEntriesThatShareOneEntrysDataEachTimeAsTheSequentialReadDoes(bool async, bool fast)
	{
		var names = Enumerable.Range(1, 12).Select(n => $"S{n}").ToArray();
		var package = TestPackage.Workbook(names).SetStreamed(Sheets.PartName, stream => WriteRows(stream, 20_000, Numbered));
		var zip = package.ToArray();
		for (var n = 2; n <= names.Length; n++)
		{
			ZipBytes.PointAt(zip, $"xl/worksheets/sheet{n}.xml", Sheets.PartName);
		}

		var options = NoHeader(maxUncompressedSize: OtherParts(package) + (long)(6.5 * ZipBytes.UncompressedSize(zip, Sheets.PartName)));

		var expected = await ParallelReads.WithinAsync(() => ReadSheetsAsync(zip, options, false, 0, fast, async, 7), "seven sheets sequentially");

		for (var n = 0; n < 6; n++)
		{
			Assert.True(expected[n].Error is null, $"sheet {n + 1}: {ParallelReads.Show(expected[n].Error)}");
			Assert.Equal(20_000, expected[n].Records.Count);
		}

		Assert.StartsWith("Reading xl/worksheets/sheet7.xml takes the workbook past ExcelReaderOptions.MaxUncompressedSize", Assert.IsType<InvalidDataException>(expected[6].Error).Message);
		foreach (var size in ParallelReads.Sizes)
		{
			var actual = await ParallelReads.WithinAsync(() => ReadSheetsAsync(zip, options, true, size, fast, async, 7), $"seven sheets, segments of {size}");

			for (var n = 0; n < 7; n++)
			{
				var difference = ParallelReads.DifferenceWithinLimit(expected[n], actual[n], (XmlWindow.DefaultSize + size) / 30 + 2);
				Assert.True(difference is null, $"sheet {n + 1}, segments of {size}: {difference}");
				Assert.Equal(1L, actual[n].Counts.Starts);
			}
		}
	}

	/// <summary>
	/// <see cref="SecurityTests"/>' shared-formula bombs under <see cref="ExcelFormulas.CachedValue"/>, which segments read,
	/// as no formula is held (under <see cref="ExcelFormulas.FormulaText"/> the read stays serial): 100,000 cells that each
	/// define a shared formula group of their own, and a shared formula of a megabyte with 100,000 cells of its group, each
	/// read whole by the workers, every formula skipped; and a formula of 64 MB in the row after <see cref="RowsBefore"/> rows,
	/// under a 4 MB part limit, which no segment holds, and the serial read trips at, after every row before it.
	/// </summary>
	/// <param name="bomb">The bomb: groups, a repeated formula, or a long formula.</param>
	/// <param name="async">Whether the workbook and its reader are opened asynchronously, and the sequential read reads so.</param>
	/// <param name="fast">Whether the workbook's fast paths are on.</param>
	/// <returns>A task that completes when the reads are checked.</returns>
	[Theory]
	[InlineData("groups", false, true)]
	[InlineData("groups", true, false)]
	[InlineData("repeated", true, true)]
	[InlineData("repeated", false, false)]
	[InlineData("long", false, true)]
	[InlineData("long", true, true)]
	[InlineData("long", false, false)]
	[InlineData("long", true, false)]
	public async Task ReadsSharedFormulaBombsUnderCachedValueAsTheSequentialReadDoes(string bomb, bool async, bool fast)
	{
		const int Cells = 100_000;
		var options = NoHeader(maxPartSize: 4L * MiB) with { Formulas = ExcelFormulas.CachedValue };
		var zip = bomb switch
		{
			"groups" => Workbooks.Data("").SetStreamed(Sheets.PartName, stream =>
				WriteRows(stream, Cells, n => $"<row r=\"{n}\"><c r=\"A{n}\"><f t=\"shared\" ref=\"A{n}:B{n}\" si=\"{n - 1}\">B1</f><v>1</v></c></row>")).ToArray(),
			"repeated" => Workbooks.Data("").SetStreamed(Sheets.PartName, stream =>
			{
				var formula = string.Join("+", Enumerable.Repeat("A1", MiB / 3));
				Write(stream, SheetStart + $"<row r=\"1\"><c r=\"B1\"><f t=\"shared\" ref=\"B1:B{Cells}\" si=\"0\">{formula}</f><v>1</v></c></row>");
				WriteRows(stream, Cells - 1, n => $"<row r=\"{n + 1}\"><c r=\"B{n + 1}\"><f t=\"shared\" si=\"0\"/><v>{n + 1}</v></c></row>", false);
				Write(stream, SheetEnd);
			}).ToArray(),
			_ => AroundRows(stream =>
			{
				Write(stream, $"<row r=\"{BombRow}\"><c r=\"A{BombRow}\"><f>");
				Fill(stream, 64L * MiB, (byte)'1');
				Write(stream, "</f><v>1</v></c></row>");
			}),
		};

		var (expected, reads) = await AssertReadsAsSequentiallyAsync(zip, options, 1, $"shared formulas: {bomb}", fast, async, Line);

		Assert.All(reads, counts => Assert.Equal(1L, counts.Starts));
		if (bomb == "long")
		{
			Assert.Equal(RowsBefore, expected.Records.Count);
			Assert.EndsWith($"the token or cell there is larger than ExcelReaderOptions.MaxPartSize ({4L * MiB} bytes).", Assert.IsType<InvalidDataException>(expected.Error).Message);
			Assert.All(reads, counts => Assert.True(counts.Fallbacks >= 1, counts.ToString()));

			return;
		}

		Assert.True(expected.Error is null, ParallelReads.Show(expected.Error));
		Assert.Equal(Cells, expected.Records.Count);
		Assert.All(reads, counts => Assert.Equal(0L, counts.Fallbacks));
	}

	/// <summary>
	/// <c>t="d"</c> texts of half a million characters (<see cref="SecurityTests"/>' absurd ISO dates: a year of that many
	/// digits, as many digits of a second's fraction, a duration of that many hours' digits, and one of zeros, and a date in
	/// spaces), in the row after <see cref="RowsBefore"/> rows, which a segment holds within its cap: each read in one pass,
	/// the dates as dates and the others as text, by a worker as by the sequential read.
	/// </summary>
	/// <param name="async">Whether the workbook and its reader are opened asynchronously, and the sequential read reads so.</param>
	/// <param name="fast">Whether the workbook's fast paths are on.</param>
	/// <returns>A task that completes when the reads are checked.</returns>
	[Theory]
	[MemberData(nameof(AsyncAndFastPaths))]
	public async Task ReadsAbsurdIsoDatesInOnePassAsTheSequentialReadDoes(bool async, bool fast)
	{
		const int Length = 500_000;
		var texts = new[]
		{
			new string('2', Length) + "-01-02",
			"2024-01-02T03:04:05.5" + new string('0', Length),
			"PT" + new string('1', Length) + "H",
			"PT" + new string('0', Length) + "S",
			new string(' ', Length / 2) + "2024-01-02" + new string(' ', Length / 2),
		};
		var cells = texts.Select((text, i) => $"<c r=\"{(char)('A' + i)}{BombRow}\" t=\"d\" s=\"1\"><v>{text}</v></c>");
		var zip = AroundRows(stream => Write(stream, $"<row r=\"{BombRow}\">{string.Concat(cells)}</row>"));

		var (expected, reads) = await AssertReadsAsSequentiallyAsync(zip, NoHeader(), 1, "absurd ISO dates", fast, async, Dates, TimeSpan.FromMinutes(1));

		Assert.True(expected.Error is null, ParallelReads.Show(expected.Error));
		Assert.Equal(RowsBefore + 1 + RowsAfter, expected.Records.Count);
		var dates = expected.Records[RowsBefore];
		Assert.Contains($" chars, {new DateTime(2024, 1, 2, 3, 4, 5, 500).ToString("O", CultureInfo.InvariantCulture)}, ", dates);
		Assert.Contains($" chars, {new DateTime(2024, 1, 2).ToString("O", CultureInfo.InvariantCulture)}, ", dates);
		Assert.All(reads, counts => Assert.Equal(1L, counts.Starts));
	}

	/// <summary>
	/// A megabyte's comment or attribute value in a hidden row after <see cref="RowsBefore"/> rows, hidden rows skipped
	/// (<see cref="RawSkipSecurityTests"/>' raw skips), under a 64 KB part limit or a 4 MB one. Under 64 KB, no segment holds
	/// the row (a segment is at most 32 KB), so the cutting stops before it and the serial read, restarted there, skips it:
	/// raw, keeping only the last bytes of what it passes over, so that its window never grows past the limit and every
	/// shown row reads; token by token, holding the comment or the value whole, which trips the limit. Under 4 MB a segment
	/// holds the row: a worker skips a value's row, raw or token by token, and leaves a comment's to the serial read at its
	/// <c>&lt;!</c>. Each the sequential read's records and error.
	/// </summary>
	/// <param name="content">The hidden row's content: a comment after its cell, or an attribute value of its cell.</param>
	/// <param name="maxPartSize">The part limit.</param>
	/// <param name="async">Whether the workbook and its reader are opened asynchronously, and the sequential read reads so.</param>
	/// <param name="fast">Whether the workbook's fast paths are on: the raw skips with the fast cells.</param>
	/// <returns>A task that completes when the reads are checked.</returns>
	[Theory]
	[InlineData("comment", 64 * 1024, false, true)]
	[InlineData("comment", 64 * 1024, true, true)]
	[InlineData("value", 64 * 1024, false, true)]
	[InlineData("value", 64 * 1024, true, true)]
	[InlineData("comment", 64 * 1024, false, false)]
	[InlineData("comment", 64 * 1024, true, false)]
	[InlineData("value", 64 * 1024, false, false)]
	[InlineData("value", 64 * 1024, true, false)]
	[InlineData("comment", 4 * MiB, false, true)]
	[InlineData("value", 4 * MiB, true, true)]
	[InlineData("comment", 4 * MiB, true, false)]
	[InlineData("value", 4 * MiB, false, false)]
	public async Task SkipsAMegabyteInAHiddenRowAsTheSequentialReadDoes(string content, int maxPartSize, bool async, bool fast)
	{
		var filler = new string('x', MiB);
		var zip = AroundRows(stream => Write(stream, content == "comment"
			? $"<row r=\"{BombRow}\" hidden=\"1\"><c r=\"A{BombRow}\"><v>2</v></c><!--{filler}--></row>"
			: $"<row r=\"{BombRow}\" hidden=\"1\"><c r=\"A{BombRow}\" t=\"str\" note=\"{filler}\"><v>2</v></c></row>"));
		var options = NoHeader(maxPartSize: maxPartSize) with { SkipHiddenRows = true };

		var (expected, reads) = await AssertReadsAsSequentiallyAsync(zip, options, 1, $"a megabyte's {content} in a hidden row, part limit {maxPartSize}", fast, async, Line);

		Assert.All(reads, counts => Assert.Equal(1L, counts.Starts));
		if (maxPartSize == 64 * 1024 && !fast)
		{
			Assert.Equal(RowsBefore, expected.Records.Count);
			Assert.True(expected.Error is CsvFormatException or InvalidDataException, ParallelReads.Show(expected.Error));
			Assert.EndsWith($"the token or cell there is larger than ExcelReaderOptions.MaxPartSize ({maxPartSize} bytes).", expected.Error!.Message);

			return;
		}

		Assert.True(expected.Error is null, ParallelReads.Show(expected.Error));
		Assert.Equal(RowsBefore + RowsAfter, expected.Records.Count);
		Assert.All(reads, counts => Assert.True(content == "value" && maxPartSize > 64 * 1024 ? counts.Fallbacks == 0 : counts.Fallbacks >= 1, counts.ToString()));
	}

	/// <summary>
	/// A hidden row after <see cref="RowsBefore"/> rows whose cell has a <c>&lt;</c> in an attribute value, which XML doesn't
	/// allow, hidden rows skipped: with the raw skips on, a worker passes over the row's content unchecked, as the serial
	/// read does, and every shown row reads, with no fallback; with them off, the worker's skip reads the row token by token
	/// and can't, so its segment falls back, and the serial read throws there, after every row before it. The workers take
	/// the switch from the sheet's scanner, and the read in segments gives the sequential read's records and error.
	/// </summary>
	/// <param name="async">Whether the workbook and its reader are opened asynchronously, and the sequential read reads so.</param>
	/// <param name="fast">Whether the workbook's fast paths are on: the raw skips with the fast cells.</param>
	/// <returns>A task that completes when the reads are checked.</returns>
	[Theory]
	[MemberData(nameof(AsyncAndFastPaths))]
	public async Task SkipsAHiddenRowUncheckedOnlyRawAsTheSequentialReadDoes(bool async, bool fast)
	{
		var zip = AroundRows(stream => Write(stream, $"<row r=\"{BombRow}\" hidden=\"1\"><c r=\"A{BombRow}\" t=\"str\" note=\"a<b\"><v>2</v></c></row>"));
		var options = NoHeader() with { SkipHiddenRows = true };

		var (expected, reads) = await AssertReadsAsSequentiallyAsync(zip, options, 1, "a '<' in a hidden row's attribute value", fast, async, Line);

		Assert.All(reads, counts => Assert.Equal(1L, counts.Starts));
		if (fast)
		{
			Assert.True(expected.Error is null, ParallelReads.Show(expected.Error));
			Assert.Equal(RowsBefore + RowsAfter, expected.Records.Count);
			Assert.All(reads, counts => Assert.Equal(0L, counts.Fallbacks));

			return;
		}

		Assert.Contains("an attribute value has '<', which XML doesn't allow", Assert.IsType<CsvFormatException>(expected.Error).Message);
		Assert.Equal(RowsBefore, expected.Records.Count);
		Assert.All(reads, counts => Assert.True(counts.Fallbacks >= 1, counts.ToString()));
	}

	/// <summary>
	/// <see cref="ExcelReaderOptions.MaxPartSize"/> tripping after segments, through the public API: 40,000 rows (about 1.9
	/// MB, past the serial read's first megabyte), then a cell of 100 KB, under a 64 KB part limit, read with
	/// <see cref="CsvReader.ParallelEnumerate{T}(Func{CsvReader, T}, int)"/> at <see cref="Degree"/>, with the workbook's
	/// switches as readers have them, or with segments forced. The segments begin in the rows and stop before the cell's,
	/// which none can hold (a segment is at most half the limit), and the serial read trips in it: the enumeration yields
	/// every row before it, in order, and then throws the sequential read's exception, with its message.
	/// </summary>
	/// <param name="size">The segments' cut target, forced; 0 for the workbook's switches as they are.</param>
	/// <param name="async">Whether the workbook and its readers are opened asynchronously, and the sequential read reads so.</param>
	/// <returns>A task that completes when the reads are checked.</returns>
	[Theory]
	[InlineData(0, false)]
	[InlineData(0, true)]
	[InlineData(1, false)]
	[InlineData(4096, true)]
	public async Task YieldsTheRowsBeforeACellPastThePartLimitInALaterSegment(int size, bool async)
	{
		const int Rows = 40_000;
		var zip = Workbooks.Data("").SetStreamed(Sheets.PartName, stream =>
		{
			Write(stream, SheetStart);
			WriteRows(stream, Rows, Numbered, false);
			Write(stream, $"<row r=\"{Rows + 1}\"><c r=\"A{Rows + 1}\" t=\"inlineStr\"><is><t>");
			Fill(stream, 100 * 1024, (byte)'x');
			Write(stream, "</t></is></c></row>");
			WriteRows(stream, RowsAfter, n => Numbered(Rows + 1 + n), false);
			Write(stream, SheetEnd);
		}).ToArray();
		var options = new ExcelReaderOptions { MaxPartSize = 64 * 1024, Csv = new() { HasHeader = false } };
		var message = $"the token or cell there is larger than ExcelReaderOptions.MaxPartSize ({64 * 1024} bytes).";

		// Sequentially, reading on after the first throw through the records its fill wrote, as the oracle reads.
		SheetReading expected;
		using (var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(zip, false), options) : ExcelWorkbook.Open(new MemoryStream(zip, false), options))
		{
			expected = await ParallelReads.ReadSequentiallyAsync(workbook, null, options, async, Line);
		}

		Assert.EndsWith(message, Assert.IsType<InvalidDataException>(expected.Error).Message);
		var sequential = expected.Records.Select(r => long.Parse(r, CultureInfo.InvariantCulture)).ToList();
		Assert.Equal(Enumerable.Range(1, Rows).Select(n => (long)n), sequential);

		using var parallel = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(zip, false), options) : ExcelWorkbook.Open(new MemoryStream(zip, false), options);
		if (size > 0)
		{
			ParallelReads.Force(parallel, size);
		}

		var before = SegmentCounts.Of(parallel);
		var (yielded, error) = await ParallelReads.WithinAsync(
			async () =>
			{
				var ids = new List<long>();
				using var reader = await parallel.OpenReaderAsync(async, options);
				try
				{
					foreach (var id in reader.ParallelEnumerate(r => r.Parse<long>(0), Degree))
					{
						ids.Add(id);
					}
				}
				catch (InvalidDataException e)
				{
					return (ids, (Exception?)e);
				}

				return (ids, (Exception?)null);
			},
			$"a cell past the part limit, segments of {(size == 0 ? "the default size" : size.ToString(CultureInfo.InvariantCulture))}");
		var counts = SegmentCounts.Of(parallel) - before;

		Assert.True(yielded.SequenceEqual(sequential), $"{yielded.Count} records yielded, not the {sequential.Count} the sequential read read.");
		Assert.Null(ParallelReads.ErrorDifference(expected.Error, error));
		Assert.Equal(1L, counts.Starts);
		Assert.True(counts.Stitched > 0 && counts.Fallbacks >= 1, counts.ToString());
	}

	/// <summary>
	/// Reads a sheet bomb sequentially and then in segments at <see cref="Degree"/>, cut at each of
	/// <see cref="ParallelReads.Sizes"/>, each in a workbook of its own; checks that the read in segments ends in the
	/// sequential read's exception and message, after a prefix of its records, as many within a window's and a segment's
	/// bytes of the sequential read's.
	/// </summary>
	/// <param name="zip">The workbook's bytes.</param>
	/// <param name="options">The workbook's and the readers' options.</param>
	/// <param name="chargedPerRecord">The fewest bytes a record counts toward the limit, its XML's and the extras': how many records a window's and a segment's bytes can be.</param>
	/// <param name="what">The bomb, for failures.</param>
	/// <param name="fast">Whether the workbooks' fast paths are on (<see cref="ParallelReads.FastPaths"/>).</param>
	/// <param name="async">Whether the workbooks and their readers are opened asynchronously, and the sequential read reads so.</param>
	/// <returns>What each read in segments added to the workbook's counters.</returns>
	private static async Task<List<SegmentCounts>> AssertTripsAsSequentiallyAsync(byte[] zip, ExcelReaderOptions options, long chargedPerRecord, string what, bool fast, bool async = false)
	{
		var (expected, reads) = await AssertReadsAsSequentiallyAsync(zip, options, chargedPerRecord, what, fast, async, Light);

		Assert.StartsWith(PastTheLimit, Assert.IsType<InvalidDataException>(expected.Error).Message);

		return reads;
	}

	/// <summary>
	/// Reads a sheet sequentially and then in segments at <see cref="Degree"/>, cut at each of
	/// <see cref="ParallelReads.Sizes"/>, each in a workbook of its own, under the same switches; checks that the read in
	/// segments gives the sequential read's records and error (its type, message and place), or, when both take the
	/// workbook past its limit, its error after a prefix of its records, as many within a window's and a segment's bytes of
	/// the sequential read's.
	/// </summary>
	/// <param name="zip">The workbook's bytes.</param>
	/// <param name="options">The workbook's and the readers' options.</param>
	/// <param name="chargedPerRecord">The fewest bytes a record counts toward the limit, its XML's and the extras': how many records a window's and a segment's bytes can be.</param>
	/// <param name="what">The sheet, for failures.</param>
	/// <param name="fast">Whether the workbooks' fast paths are on (<see cref="ParallelReads.FastPaths"/>).</param>
	/// <param name="async">Whether the workbooks and their readers are opened asynchronously, and the sequential read reads so.</param>
	/// <param name="describe">Describes a record; <see langword="null"/> for <see cref="ParallelReads.Describe"/>.</param>
	/// <param name="limit">How long each read may take; <see langword="null"/> for <see cref="BombLimit"/>.</param>
	/// <returns>The sequential read, and what each read in segments added to the workbook's counters.</returns>
	private static async Task<(SheetReading Expected, List<SegmentCounts> Reads)> AssertReadsAsSequentiallyAsync(
		byte[] zip, ExcelReaderOptions options, long chargedPerRecord, string what, bool fast, bool async, Func<CsvReader, string>? describe = null, TimeSpan? limit = null)
	{
		var mode = $"{what}, fast paths {(fast ? "on" : "off")}{(async ? ", async" : "")}";
		var expected = await ParallelReads.WithinAsync(() => ReadAloneAsync(zip, options, false, 0, fast, async, describe), mode, limit ?? BombLimit);
		var reads = new List<SegmentCounts>();
		foreach (var size in ParallelReads.Sizes)
		{
			var actual = await ParallelReads.WithinAsync(() => ReadAloneAsync(zip, options, true, size, fast, async, describe), $"{mode}, segments of {size}", limit ?? BombLimit);

			var difference = ParallelReads.DifferenceWithinLimit(expected, actual, (((long)XmlWindow.DefaultSize + size) / chargedPerRecord) + 2);
			Assert.True(difference is null, $"{mode}, segments of {size}: {difference}");
			reads.Add(actual.Counts);
		}

		return (expected, reads);
	}

	/// <summary>Reads a workbook's first sheet in a workbook of its own: sequentially, or in segments cut at a size.</summary>
	/// <param name="zip">The workbook's bytes.</param>
	/// <param name="options">The workbook's and the reader's options.</param>
	/// <param name="parallel">Whether to read under <c>ParallelEnumerate</c> at <see cref="Degree"/>, segments forced.</param>
	/// <param name="size">The segments' cut target, for a read in segments.</param>
	/// <param name="fast">Whether the workbook's fast paths are on (<see cref="ParallelReads.FastPaths"/>).</param>
	/// <param name="async">Whether the workbook and its reader are opened asynchronously, and a sequential read reads so.</param>
	/// <param name="describe">Describes a record; <see langword="null"/> for <see cref="ParallelReads.Describe"/>.</param>
	/// <returns>A task whose result is the reading.</returns>
	private static async Task<SheetReading> ReadAloneAsync(byte[] zip, ExcelReaderOptions options, bool parallel, int size, bool fast, bool async = false, Func<CsvReader, string>? describe = null)
	{
		using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(zip, false), options) : ExcelWorkbook.Open(new MemoryStream(zip, false), options);
		ParallelReads.FastPaths(workbook, fast);
		if (!parallel)
		{
			return await ParallelReads.ReadSequentiallyAsync(workbook, null, options, async, describe);
		}

		ParallelReads.Force(workbook, size);

		return await ParallelReads.ReadInParallelAsync(workbook, null, options, Degree, async, describe);
	}

	/// <summary>
	/// Reads a workbook's first sheets in turn, in one workbook, whose total counts them all: sequentially, or in segments
	/// cut at a size, each described by its line.
	/// </summary>
	/// <param name="zip">The workbook's bytes.</param>
	/// <param name="options">The workbook's and the readers' options.</param>
	/// <param name="parallel">Whether to read under <c>ParallelEnumerate</c> at <see cref="Degree"/>, segments forced.</param>
	/// <param name="size">The segments' cut target, for reads in segments.</param>
	/// <param name="fast">Whether the workbook's fast paths are on (<see cref="ParallelReads.FastPaths"/>).</param>
	/// <param name="async">Whether the workbook and its readers are opened asynchronously, and sequential reads read so.</param>
	/// <param name="count">How many sheets, from the first.</param>
	/// <returns>A task whose result is the readings, in order.</returns>
	private static async Task<List<SheetReading>> ReadSheetsAsync(byte[] zip, ExcelReaderOptions options, bool parallel, int size, bool fast, bool async, int count)
	{
		using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(zip, false), options) : ExcelWorkbook.Open(new MemoryStream(zip, false), options);
		ParallelReads.FastPaths(workbook, fast);
		if (parallel)
		{
			ParallelReads.Force(workbook, size);
		}

		var readings = new List<SheetReading>();
		for (var n = 0; n < count; n++)
		{
			readings.Add(parallel
				? await ParallelReads.ReadInParallelAsync(workbook, workbook.Sheets[n], options, Degree, async, Line)
				: await ParallelReads.ReadSequentiallyAsync(workbook, workbook.Sheets[n], options, async, Line));
		}

		return readings;
	}

	/// <summary>
	/// Checks that two reads that tripped a limit agree on the records both read, and differ in how many by no more than a
	/// bound.
	/// </summary>
	/// <param name="expected">The sequential read's records.</param>
	/// <param name="actual">The read in segments' records.</param>
	/// <param name="tolerance">The most their counts may differ by.</param>
	/// <param name="what">The read, for failures.</param>
	private static void AssertPrefix(List<string> expected, List<string> actual, long tolerance, string what)
	{
		var common = Math.Min(expected.Count, actual.Count);
		Assert.True(expected.Take(common).SequenceEqual(actual.Take(common)), $"{what}: the first {common} records differ.");
		Assert.True(Math.Abs(expected.Count - actual.Count) <= tolerance, $"{what}: {actual.Count} records before the error, and {expected.Count} sequentially, more than {tolerance} apart.");
	}

	/// <summary>
	/// Checks that the reads stopped early in the sheet's compressed data: into it, but no further than twice the limit's
	/// share of it, plus 16 KB for the inflater's input buffer, as <see cref="SecurityTests"/> checks a sequential read.
	/// </summary>
	/// <param name="zip">The archive's bytes.</param>
	/// <param name="input">The stream the workbook read.</param>
	/// <param name="limit">The limit that stopped the read, in inflated bytes.</param>
	private static void AssertStoppedEarly(byte[] zip, ReadTrackingStream input, long limit)
	{
		var (start, length) = ZipBytes.DataRange(zip, Sheets.PartName);
		var bound = (long)(2.0 * length * limit / ZipBytes.UncompressedSize(zip, Sheets.PartName)) + 16 * 1024;
		Assert.InRange(bound, 1, length - 1);
		Assert.InRange(input.ReadInto(start, length), 1, bound);
	}

	/// <summary>A record of a bomb, described in a few bytes: its line, its fields, and its last field's length.</summary>
	/// <param name="reader">The reader, on a record.</param>
	/// <returns>The description.</returns>
	private static string Light(CsvReader reader) => $"{reader.LineNumber}: {reader.FieldCount} fields, the last of {reader.GetSpan(reader.FieldCount - 1).Length} bytes";

	/// <summary>A record described by its line alone.</summary>
	/// <param name="reader">The reader, on a record.</param>
	/// <returns>The line.</returns>
	private static string Line(CsvReader reader) => reader.LineNumber.ToString(CultureInfo.InvariantCulture);

	/// <summary>
	/// A record of long dates, described in a few bytes: its line, and for each field the length of its text and what it
	/// parses to as a date and as a duration.
	/// </summary>
	/// <param name="reader">The reader, on a record.</param>
	/// <returns>The description.</returns>
	private static string Dates(CsvReader reader)
	{
		var text = new StringBuilder(reader.LineNumber.ToString(CultureInfo.InvariantCulture));
		for (var i = 0; i < reader.FieldCount; i++)
		{
			text.Append(" | ").Append(reader.GetString(i).Length.ToString(CultureInfo.InvariantCulture)).Append(" chars, ");
			text.Append(reader.TryParse<DateTime>(i, out var date) ? date.ToString("O", CultureInfo.InvariantCulture) : "no date").Append(", ");
			text.Append(reader.TryParse<TimeSpan>(i, out var duration) ? duration.ToString("c", CultureInfo.InvariantCulture) : "no duration");
		}

		return text.ToString();
	}

	/// <summary>The options of a reader with no header and a 256-byte buffer, and these limits.</summary>
	/// <param name="maxPartSize">The part limit.</param>
	/// <param name="maxUncompressedSize">The workbook's limit.</param>
	/// <returns>The options.</returns>
	private static ExcelReaderOptions NoHeader(long maxPartSize = 256L * MiB, long maxUncompressedSize = 4L << 30) => new()
	{
		MaxPartSize = maxPartSize,
		MaxUncompressedSize = maxUncompressedSize,
		Csv = new() { HasHeader = false, BufferSize = 256 },
	};

	/// <summary>The bytes of the parts a workbook reads besides its sheets: as <see cref="Workbooks.Data"/> makes them, without shared strings.</summary>
	/// <param name="package">The package.</param>
	/// <returns>The bytes.</returns>
	private static long OtherParts(TestPackage package) =>
		new[] { "[Content_Types].xml", "_rels/.rels", "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "xl/styles.xml" }.Sum(p => (long)Encoding.UTF8.GetByteCount(package.Text(p)));

	/// <summary>
	/// A workbook of one sheet, "Data", of <see cref="RowsBefore"/> rows of a number each, then what a callback writes (a
	/// bomb, in row <see cref="BombRow"/> or between rows), then <see cref="RowsAfter"/> rows more.
	/// </summary>
	/// <param name="bomb">Writes the bomb.</param>
	/// <param name="start">The worksheet part up to its rows; <see langword="null"/> for <see cref="SheetStart"/>.</param>
	/// <returns>The workbook's bytes.</returns>
	private static byte[] AroundRows(Action<Stream> bomb, string? start = null) => Workbooks.Data("").SetStreamed(Sheets.PartName, stream =>
	{
		Write(stream, start ?? SheetStart);
		WriteRows(stream, RowsBefore, Numbered, false);
		bomb(stream);
		WriteRows(stream, RowsAfter, n => Numbered(BombRow + n), false);
		Write(stream, SheetEnd);
	}).ToArray();

	/// <summary>A row of one number, its own, in column A.</summary>
	/// <param name="row">The row's number.</param>
	/// <returns>The row's XML.</returns>
	private static string Numbered(int row) => $"<row r=\"{row}\"><c r=\"A{row}\"><v>{row}</v></c></row>";

	/// <summary>Writes <see cref="Depth"/> unknown elements, each nested in the one before.</summary>
	/// <param name="stream">The entry's stream.</param>
	private static void Nest(Stream stream)
	{
		WriteRows(stream, Depth, _ => "<x>", false);
		WriteRows(stream, Depth, _ => "</x>", false);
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

	/// <summary>Writes a byte repeated: white space by default.</summary>
	/// <param name="stream">The entry's stream.</param>
	/// <param name="count">How many bytes.</param>
	/// <param name="fill">The byte.</param>
	private static void Fill(Stream stream, long count, byte fill = (byte)' ')
	{
		var chunk = Enumerable.Repeat(fill, 64 * 1024).ToArray();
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

#if NET
/// <summary>
/// The memory a sheet bomb takes in segments (the plan's "Memory"): a million rows of one cell in <c>XFD</c>, under a 64 MB
/// limit, read in segments of 256 KB at degree 4, allocates far less than one segment's block would take without its cap
/// (about 330 MB, for the 4,000 rows the limit's extras let a worker write), since each block stops at 4 MB and marks its
/// segment, and the stitcher falls back. It measures the process's allocations, which the pipeline's threads make, so it
/// runs alone (<see cref="TimedCollection"/>).
/// </summary>
/// <param name="output">Shows what the read allocated.</param>
[Collection(TimedCollection.Name)]
public class SegmentMemoryTests(ITestOutputHelper output)
{
	/// <summary>
	/// The most the read may allocate: the ring's eight slots' blocks, each at most 4 MB of bytes and fields and the
	/// arrays it grew through, their segments' buffers, and the serial read's batches of 16,384 fields a record.
	/// </summary>
	private const long Budget = 320L * 1024 * 1024;

	/// <summary>The bomb, zipped once.</summary>
	private static readonly Lazy<byte[]> Bomb = new(() => Workbooks.Data("").SetStreamed(Sheets.PartName, stream =>
	{
		var start = Sheets.Worksheet("");
		var end = start.IndexOf("</sheetData>", StringComparison.Ordinal);
		var text = new StringBuilder(start.Substring(0, end));
		for (var n = 1; n <= 1_000_000; n++)
		{
			text.Append($"<row r=\"{n}\"><c r=\"XFD{n}\"><v>1</v></c></row>");
			if (text.Length > 60_000 || n == 1_000_000)
			{
				if (n == 1_000_000)
				{
					text.Append(start.Substring(end));
				}

				var bytes = Encoding.UTF8.GetBytes(text.ToString());
				stream.Write(bytes, 0, bytes.Length);
				text.Clear();
			}
		}
	}).ToArray());

	[Fact]
	public async Task HoldsNoBlockPastItsCap()
	{
		var options = new ExcelReaderOptions { MaxUncompressedSize = 64L * 1024 * 1024, Csv = new() { HasHeader = false, BufferSize = 256 } };
		using var workbook = ExcelWorkbook.Open(new MemoryStream(Bomb.Value, false), options);
		ParallelReads.Force(workbook, SegmentSizes.DefaultSize);
		var before = GC.GetTotalAllocatedBytes(true);

		var reading = await ParallelReads.WithinAsync(
			() => ParallelReads.ReadInParallel(workbook, null, options, 4, r => r.LineNumber.ToString(System.Globalization.CultureInfo.InvariantCulture)),
			"gaps to XFD in segments of 256 KB",
			TimeSpan.FromMinutes(5));

		var allocated = GC.GetTotalAllocatedBytes(true) - before;
		output.WriteLine($"{reading.Records.Count:N0} records before the limit, {allocated:N0} bytes allocated; {reading.Counts}.");
		Assert.IsType<InvalidDataException>(reading.Error);
		Assert.True(reading.Counts.Fallbacks >= 1, reading.Counts.ToString());
		Assert.True(allocated < Budget, $"{allocated:N0} bytes allocated");
	}
}
#endif
