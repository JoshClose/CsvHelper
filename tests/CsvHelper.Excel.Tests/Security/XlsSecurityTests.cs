using System.Diagnostics;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Package;
using CsvHelper.Excel.Tests.Xls;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// The <c>.xls</c> globals' and shared strings' readers against hostile streams (Phase 10's "Limits", step 12): nothing
/// allocated from a count or a size a record claims, substreams nested a hundred thousand deep counted without a stack,
/// <c>Continue</c> chains a hundred thousand long, a hundred thousand sheets and names in seconds, and every cut and flipped
/// byte of Excel's streams ending as a read, an <see cref="InvalidDataException"/> or a <see cref="NotSupportedException"/>
/// (a flip that makes a <c>FilePass</c>), sync and async, at the window's default size and at 8 bytes. Each input has a time
/// limit, so that a loop ends the test with the input that made it; the tests run alone (<see cref="TimedCollection"/>).
/// </summary>
[Collection(TimedCollection.Name)]
public class XlsSecurityTests
{
	/// <summary>A window small enough that every stream refills many times, and grows to its records.</summary>
	private const int SmallWindow = 8;

	/// <summary>How long one input may take: an open of a small stream takes milliseconds.</summary>
	private static readonly TimeSpan TimeLimit = TimeSpan.FromSeconds(5);

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task FailsGlobalsOfClaimsWithoutAllocatingFromThem(bool async)
	{
		// Each record put before the globals' EOF, at byte `at`, and refused there, word for word, naming its field (an add-in's
		// name at its ExternName, after the add-in's SupBook of 8 bytes).
		var plain = XlsBook.Stream(XlsGlobals.Of("Data"), XlsBook.EmptySheet());
		var at = XlsBook.Records(plain).First(r => r.Type == Biff8Type.EndOfFile).Offset;
		var claims = new (string Name, byte[] Records, int Offset, string Detail)[]
		{
			("extern sheets", XlsBook.Record(Biff8Type.ExternSheet, UInt16(ushort.MaxValue)), at, "an ExternSheet's 65535 extern sheets need 393210 bytes, and the record and its Continue records have 0 left"),
			(
				"a name's formula", XlsBook.Record(Biff8Type.Name, Concat(UInt16(0), [0, 1], UInt16(ushort.MaxValue), UInt16(0), UInt16(0), new byte[4], [0, (byte)'A'])), at,
				"a Lbl's formula (rgce) needs 65535 bytes, and the record and its Continue records have 0 left"
			),
			(
				"a name's name", XlsBook.Record(Biff8Type.Name, Concat(UInt16(0), [0, 255], UInt16(0), UInt16(0), UInt16(0), new byte[4], [1, (byte)'A'])), at,
				"a Lbl's name has 255 characters, more than the record and its Continue records have bytes left, 1"
			),
			(
				"a book's path", XlsBook.Record(Biff8Type.SupportingBook, Concat(UInt16(1), UInt16(0x3000), [1, 0x41, 0])), at,
				"a SupBook's path (virtPath) has 12288 characters, more than the record and its Continue records have bytes left, 2"
			),
			(
				"a format's code", XlsBook.Record(Biff8Type.NumberFormat, Concat(UInt16(164), UInt16(ushort.MaxValue), [1])), at,
				"a Format's code (stFormat) has 65535 characters, more than the record and its Continue records have bytes left, 0"
			),
			("a sheet's name", XlsBook.Record(Biff8Type.BoundSheet, Concat(UInt32(0), [0, 0, 255, 0], [0x41])), at, "a BoundSheet8's name (stName) needs 255 bytes, and the record has 1 left"),
			(
				"an add-in's name", Concat(XlsBook.Record(Biff8Type.SupportingBook, XlsBook.AddInBook()), XlsBook.Record(Biff8Type.ExternName, Concat(UInt16(0), new byte[4], [255, 1, 0x41]))), at + 8,
				"an ExternName's name has 255 characters, more than the record and its Continue records have bytes left, 1"
			),
			("a record of 65,535 bytes past the stream", Concat(UInt16(Biff8Type.Name), UInt16(ushort.MaxValue), new byte[100]), at, ""),
		};
		foreach (var (name, records, offset, detail) in claims)
		{
			var stream = XlsWorkbookTests.Insert(plain, records);
			var file = XlsBook.Compound(stream);
			var before = Allocated();
			var e = await Record.ExceptionAsync(() => XlsBook.OpenAsync(file, async));
			var allocated = Allocated() - before;

			// The record past the stream holds the rest of it, past its 4-byte header.
			var expected = detail.Length > 0 ? detail : $"the stream ends inside a record of type 0x0018: it has {stream.Length - at - 4} of its 65535 bytes";
			Assert.True(e is InvalidDataException, $"{name}: {e}");
			Assert.Equal($"The records of the Workbook stream can't be read at byte {offset}: {expected}.", e!.Message);
#if NET
			// The compound file, the window, a few lists and the exception, whatever the record claims.
			Assert.True(allocated < 512 * 1024, $"{name}: {allocated} bytes");
#endif
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsClaimedCountsOfStringsAsHints(bool async)
	{
		// cstUnique of 2^31 - 1, a string's runs of 65,535 and phonetic bytes of 2^31 - 1 cut by the records' end: a table of
		// one string, and damage at the record after the SST (ExtSST), naming the string and its part, each without
		// allocating from the claim.
		var counted = Concat(XlsBook.Record(Biff8Type.SharedStrings, Concat(Int32(int.MaxValue), Int32(int.MaxValue), UInt16(1), [0], [0x41])));
		var runs = XlsBook.Record(Biff8Type.SharedStrings, Concat(Int32(1), Int32(1), UInt16(1), [0x08], UInt16(ushort.MaxValue), [0x41], new byte[50]));
		var phonetic = XlsBook.Record(Biff8Type.SharedStrings, Concat(Int32(1), Int32(1), UInt16(1), [0x04], Int32(int.MaxValue), [0x41], new byte[50]));
		foreach (var (records, part) in new[] { (counted, ""), (runs, "rich text runs"), (phonetic, "phonetic data") })
		{
			var globals = XlsGlobals.Of("Data") with { Strings = records };
			var stream = XlsBook.Stream(globals, XlsBook.EmptySheet());
			var extSst = XlsBook.Records(stream).First(r => r.Type == XlsBook.ExtSst).Offset;
			using var source = await XlsBook.OpenAsync(XlsBook.Compound(stream), async);
			var before = Allocated();
			SharedStrings? table = null;
			var e = await Record.ExceptionAsync(async () => table = await Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None)));
			var allocated = Allocated() - before;

			if (part.Length == 0)
			{
				Assert.Null(e);
				Assert.Equal(["A"], XlsStringsTests.Texts(table!));
			}
			else
			{
				Assert.True(e is InvalidDataException, $"{e}");
				Assert.Equal($"The records of the Workbook stream can't be read at byte {extSst}: the shared strings (SST) end inside their string 0: its {part} are cut short by the record after them.", e!.Message);
			}

#if NET
			Assert.True(allocated < 512 * 1024, $"{allocated} bytes");
#endif
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RefusesSubstreamsNestedAHundredThousandDeepAtTheThird(bool async)
	{
		// Nested deeper than 2 is damage (the design's "Limits"; the review's risk 4): at the third BOF, read no further.
		const int Depth = 100_000;
		var nested = new BiffBuilder();
		for (var i = 0; i < Depth; i++)
		{
			nested.Record8(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Chart));
		}

		for (var i = 0; i < Depth; i++)
		{
			nested.Record8(Biff8Type.EndOfFile);
		}

		var plain = XlsBook.Stream(XlsGlobals.Of("Data"), XlsBook.EmptySheet());
		var at = XlsBook.Records(plain).First(r => r.Type == Biff8Type.EndOfFile).Offset;
		var stream = XlsWorkbookTests.Insert(plain, nested.ToArray());
		var e = await Assert.ThrowsAsync<InvalidDataException>(() => TimedAsync("nested", () => XlsBook.OpenAsync(XlsBook.Compound(stream), async), TimeSpan.FromSeconds(60)));
		Assert.Equal($"The records of the Workbook stream can't be read at byte {at + 20}: its BOF opens a substream inside a substream inside the globals, deeper than substreams nest.", e.Message);

		// One nested substream left open: the globals' EOF is its, and the stream ends before the globals'.
		var open = XlsWorkbookTests.Insert(plain, nested.ToArray().AsSpan(0, 20).ToArray());
		e = await Assert.ThrowsAsync<InvalidDataException>(() => TimedAsync("open", () => XlsBook.OpenAsync(XlsBook.Compound(open), async), TimeSpan.FromSeconds(60)));
		Assert.EndsWith("the stream ends before the globals' EOF.", e.Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task WalksAHundredThousandSheetsAtConsecutiveBofsInLinearTime(bool async)
	{
		// The review's bug 1: 100,000 worksheets whose substreams are consecutive BOFs at the stream's end, with no EOF after
		// them. Each walk to a WsBool stops at the next BOF (a nested substream's, to it), so the open reads each once.
		const int Count = 100_000;
		var bof = XlsBook.Record(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Worksheet));
		var globals = new XlsGlobals([.. Enumerable.Range(0, Count).Select(i => ("S" + i, 0, 0))]);
		var stream = XlsBook.Stream(globals, [.. Enumerable.Repeat(bof, Count)]);
		using var source = await TimedAsync("consecutive", () => XlsBook.OpenAsync(XlsBook.Compound(stream), async), TimeSpan.FromSeconds(30));

		Assert.Equal(Count, source.Sheets.Count);
		Assert.All(source.Sheets, s => Assert.Equal(ExcelSheetKind.Worksheet, s.Kind));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StopsEachWalkWalkBytesPastItsBof(bool async)
	{
		// Two worksheets whose walks overlap, each a BOF and a record that passes the other's, then 64 KB of zeros (4-byte
		// records at any place), then a dialog sheet: each walk stops WalkBytes past its BOF, so the walks together stay within
		// the stream's length and the dialog sheet is walked too.
		var first = Concat(XlsBook.Record(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Worksheet)), UInt16(0x0FFF), UInt16(24));
		var second = Concat(XlsBook.Record(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Worksheet)), UInt16(0x0FFF), UInt16(0), new byte[1 << 16]);
		var stream = XlsBook.Stream(XlsGlobals.Of("First", "Second", "Dialog"), first, second, XlsBook.EmptySheet(dialog: true));
		using var source = await TimedAsync("overlapping", () => XlsBook.OpenAsync(XlsBook.Compound(stream), async), TimeSpan.FromSeconds(30));

		Assert.Equal(["First Worksheet", "Second Worksheet", "Dialog DialogSheet"], source.Sheets.Select(s => $"{s.Name} {s.Kind}"));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StopsWalkingAtTheStreamsLength(bool async)
	{
		// The review's bug 1, its filler form: 2,700 worksheets each a BOF and a record of 65,535 bytes whose body holds every
		// later sheet's start, so that each walk passes the others' BOFs and lands in 4 MB of zeros. Each walk reads three
		// records, and the walks together at most the stream's length: past it, the sheets are worksheets, unwalked, a dialog
		// sheet after them too; one before them, walked first, is told.
		const int Count = 2_700;
		var block = Concat(XlsBook.Record(Biff8Type.BeginOfFile, XlsBook.Bof(XlsBook.Worksheet)), UInt16(0x0FFF), UInt16(ushort.MaxValue));
		var globals = new XlsGlobals([("Early", 0, 0), .. Enumerable.Range(0, Count).Select(i => ("S" + i, 0, 0)), ("Late", 0, 0)]);
		var substreams = new List<byte[]> { XlsBook.EmptySheet(dialog: true) };
		substreams.AddRange(Enumerable.Repeat(block, Count - 1));
		substreams.Add(Concat(block, new byte[4 << 20]));
		substreams.Add(XlsBook.EmptySheet(dialog: true));
		var stream = XlsBook.Stream(globals, [.. substreams]);
		using var source = await TimedAsync("overlapping", () => XlsBook.OpenAsync(XlsBook.Compound(stream), async), TimeSpan.FromSeconds(30));

		Assert.Equal(Count + 2, source.Sheets.Count);
		Assert.Equal(ExcelSheetKind.DialogSheet, source.Sheets[0].Kind);
		Assert.All(source.Sheets.Skip(1), s => Assert.Equal(ExcelSheetKind.Worksheet, s.Kind));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsAHundredThousandContinues(bool async)
	{
		// A Lbl whose body is cut into 100,000 Continues, many of them empty, and shared strings of 100,000 Continues.
		const int Pieces = 100_000;
		var name = XlsBook.Name(0, 0, "Long", Integer(7));
		var cuts = Enumerable.Range(0, Pieces).Select(i => 19 + (i / 50_000)).ToArray();
		var strings = XlsBook.SharedStrings([.. Enumerable.Range(0, Pieces).Select(i => new SstString("s" + i))], maxBody: 12);
		var globals = XlsGlobals.Of("Data") with { Strings = strings };
		var stream = XlsWorkbookTests.Insert(XlsBook.Stream(globals, XlsBook.EmptySheet()), XlsBook.Continued(Biff8Type.Name, name, cuts));
		using var source = await TimedAsync("continues", () => XlsBook.OpenAsync(XlsBook.Compound(stream), async), TimeSpan.FromSeconds(60));

		Assert.Equal(["Long workbook shown =7"], source.DefinedNames.Select(XlsWorkbookTests.Describe));
		var table = await TimedAsync("strings", () => Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None)), TimeSpan.FromSeconds(60));
		Assert.Equal(Pieces, table.Count);
		Assert.Equal("s99999", XlsStringsTests.Texts(table).Last());
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task OpensAHundredThousandSheetsAndNamesInSeconds(bool async)
	{
		// A ceiling only: a cheap quadratic passes it, which OpensSheetsAndNamesInTimeThatGrowsAsTheirCount catches.
		const int Count = 100_000;
		using var source = await TimedAsync("many", () => XlsBook.OpenAsync(ScaleWorkbook(Count), async), TimeSpan.FromSeconds(60));

		Assert.Equal(Count, source.Sheets.Count);
		Assert.Equal(Count, source.DefinedNames.Count);
	}

	[Fact]
	public async Task OpensSheetsAndNamesInTimeThatGrowsAsTheirCount()
	{
		// Step 18x's review, R1, as the .xlsb's (XlsbSecurityTests): the scale test's workbook at 12,500 and at 100,000 sheets
		// and names, each open the least of three after a full collection, the small one opened once before to warm up, the
		// collections' pauses during an open taken out of its time on .NET (on .NET Framework, which doesn't count them, the
		// bound is 40): linear time grows about 8 times, a search of the sheets for each name's scope (some 3 x 10^9 steps at
		// 100,000) far more. The bound of 20 is over twice linear's, for a host whose large opens run slow against the small
		// ones, seconds apart, alone in TimedCollection; the machine's speed cancels in the ratio. One mode: the open is the
		// same.
		const int Count = 100_000;
		var small = ScaleWorkbook(Count / 8);
		var large = ScaleWorkbook(Count);
		await OpenTimeAsync(small);
		var few = TimeSpan.MaxValue;
		var many = TimeSpan.MaxValue;
		for (var i = 0; i < 3; i++)
		{
			few = Min(few, await OpenTimeAsync(small));
			many = Min(many, await OpenTimeAsync(large));
		}

		var ratio = many.TotalMilliseconds / Math.Max(few.TotalMilliseconds, 0.001);
#if NET
		const double MostGrowth = 20;
#else
		const double MostGrowth = 40;
#endif
		Assert.True(ratio < MostGrowth, $"The open grows faster than the sheets and names: {few.TotalMilliseconds:N0} ms at {Count / 8:N0}, {many.TotalMilliseconds:N0} ms at {Count:N0}, {ratio:N1} times.");

		static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;
	}

	[Theory]
	[InlineData(false, Biff8Records.DefaultSize)]
	[InlineData(true, SmallWindow)]
	public async Task EndsEveryCutOfAStreamAsAReadOrDamage(bool async, int window)
	{
		// hidden.xls's Workbook stream, three sheets, cut at every length (every 11th at the small window): its globals and
		// every sheet's start. A cut reads, as the whole stream does (its sheets, names and strings), exactly when CutError
		// says, and is otherwise refused with its message, word for word.
		var stream = await XlsBook.WorkbookStreamAsync("excel/hidden.xls");
		var whole = await DescribeAsync(stream, async, window);
		var reads = 0;
		for (var length = 0; length <= stream.Length; length += window == SmallWindow ? 11 : 1)
		{
			var cut = stream.AsSpan(0, length).ToArray();
			var expected = CutError(stream, length);
			var e = await Record.ExceptionAsync(() => TimedAsync($"cut to {length}", () => DescribeAsync(cut, async, window)));
			if (expected is null)
			{
				Assert.True(e is null, $"cut to {length}: {e?.Message}");
				Assert.Equal(whole, await DescribeAsync(cut, async, window));
				reads++;
			}
			else
			{
				Assert.True(e is InvalidDataException && e.Message == expected, $"cut to {length}: {e?.Message ?? "read"}, where {expected}");
			}
		}

		// Whole once the last sheet's start, its BOF and its records to its WsBool, is.
		var last = XlsBook.Records(stream).Last(r => r.Type == Biff8Type.BeginOfFile);
		Assert.True(reads > 0 && reads <= stream.Length - last.Offset, $"{reads} reads");
	}

	[Theory]
	[InlineData(false, Biff8Records.DefaultSize)]
	[InlineData(true, SmallWindow)]
	public async Task EndsEveryFlippedByteOfTheGlobalsAsAReadOrDamage(bool async, int window)
	{
		// messy.xls's globals (sheets, names, externals, formats, the SST), each byte flipped three ways, the strings loaded too.
		var stream = await XlsBook.WorkbookStreamAsync("excel/messy.xls");
		var globalsEnd = XlsBook.Records(stream).First(r => r.Type == Biff8Type.EndOfFile).Offset;
		foreach (var flip in new byte[] { 0xFF, 0x80, 0x01 })
		{
			for (var at = 0; at < globalsEnd; at += window == SmallWindow ? 13 : 1)
			{
				var flipped = stream.ToArray();
				flipped[at] ^= flip;
				await OpensAsync($"byte {at} ^ 0x{flip:X2}", flipped, async, window);
			}
		}
	}

	[Theory]
	[InlineData(false, Biff8Records.DefaultSize)]
	[InlineData(true, SmallWindow)]
	public async Task EndsEveryFlippedByteOfTheSharedStringsAsAReadOrDamage(bool async, int window)
	{
		// legacy.xls's SST and its four Continues, each byte flipped three ways.
		var stream = await XlsBook.WorkbookStreamAsync("excel/legacy.xls");
		var records = XlsBook.Records(stream).ToList();
		var sst = records.FindIndex(r => r.Type == Biff8Type.SharedStrings);
		var end = records[sst + 5].Offset;
		foreach (var flip in new byte[] { 0xFF, 0x80, 0x01 })
		{
			for (var at = records[sst].Offset; at < end; at += at < records[sst].Offset + 2048 ? 1 : 7)
			{
				var flipped = stream.ToArray();
				flipped[at] ^= flip;
				await OpensAsync($"byte {at} ^ 0x{flip:X2}", flipped, async, window);
			}
		}
	}

	/// <summary>
	/// What a <c>Workbook</c> stream cut to a length ends as, as <see cref="XlsWorkbook"/> reads it (its globals to their
	/// <c>EOF</c>; then each listed sheet inside the stream, in tab order; then each sheet's start, in the substreams' order, a
	/// worksheet's to its <c>WsBool</c>, its rows, its window, a nested substream or <see cref="XlsWorkbook.WalkBytes"/>, the
	/// walks together at most the stream's length) and then its shared strings: <see langword="null"/> for a read, else the
	/// message, word for word. A cut at a record's end in the globals ends them early; inside a record's header or body it is
	/// damage at that record, a <c>Continue</c> of a record whose fields run on into it named as one; a sheet whose offset the
	/// cut drops is past the stream's end; a cut inside a sheet's start is damage at that record, and at a record's end there
	/// ends the walk.
	/// </summary>
	/// <param name="stream">The stream, whole, a workbook of BIFF8 without nested substreams in its globals.</param>
	/// <param name="length">The length it is cut to.</param>
	/// <returns>The message, or <see langword="null"/> for a read.</returns>
	private static string? CutError(byte[] stream, int length)
	{
		static string Error(long at, string detail) => $"The records of the Workbook stream can't be read at byte {at}: {detail}.";
		var records = XlsBook.Records(stream).Select(r => (r.Offset, r.Type, r.Body, End: r.Offset + 4 + r.Body.Length)).ToList();
		string Inside(int index, bool chained)
		{
			var (offset, type, _, end) = records[index];

			return length - offset < 4
				? Error(offset, "the stream ends inside a record's header")
				: Error(offset, $"the stream ends inside a record of type 0x{type:X4}{(chained ? " (Continue)" : "")}: it has {length - offset - 4} of its {end - offset - 4} bytes");
		}

		if (length == 0)
		{
			return Error(0, "the stream has no BOF, which starts a workbook's globals");
		}

		// The globals, to their EOF: the records whose fields run on into Continues are read with them.
		var continued = new[] { Biff8Type.NumberFormat, Biff8Type.SupportingBook, Biff8Type.ExternName, Biff8Type.ExternSheet, Biff8Type.Name };
		var globalsEnd = records.FindIndex(r => r.Type == Biff8Type.EndOfFile);
		var chainOf = -1;
		for (var i = 0; i <= globalsEnd; i++)
		{
			chainOf = records[i].Type == Biff8Type.Continue ? chainOf : (continued.Contains(records[i].Type) ? i : -1);
			if (records[i].Offset == length)
			{
				return Error(length, "the stream ends before the globals' EOF");
			}

			if (records[i].End > length)
			{
				return Inside(i, records[i].Type == Biff8Type.Continue && chainOf >= 0);
			}
		}

		// The sheets, in tab order: each inside the stream.
		var sheets = records.Take(globalsEnd).Where(r => r.Type == Biff8Type.BoundSheet).Select(r => (Record: r.Offset, Offset: (long)BitConverter.ToUInt32(r.Body, 0), Type: r.Body[5], Name: SheetName(r.Body))).ToList();
		foreach (var sheet in sheets.Where(s => s.Type != 6))
		{
			if (sheet.Offset > length - 4)
			{
				return Error(sheet.Record, $"the substream of the sheet \"{sheet.Name}\" (its BoundSheet8's lbPlyPos), byte {sheet.Offset}, is past the stream's end");
			}
		}

		// Each sheet's start, in the substreams' order, the walks bounded together by the stream's length.
		var left = (long)length;
		foreach (var sheet in sheets.Where(s => s.Type != 6).OrderBy(s => s.Offset))
		{
			if (left <= 0)
			{
				break;
			}

			var first = records.FindIndex(r => r.Offset == sheet.Offset);
			var position = (long)length;
			for (var i = first; i < records.Count; i++)
			{
				if (records[i].Offset == length)
				{
					break;
				}

				if (records[i].End > length)
				{
					return Inside(i, false);
				}

				position = records[i].End;
				var stops = i == first ? sheet.Type != 0 : records[i].Offset - sheet.Offset > XlsWorkbook.WalkBytes
					|| records[i].Type is Biff8Type.SheetFlags or Biff8Type.BeginOfFile or Biff8Type.EndOfFile or Biff8Type.Dimensions or Biff8Type.Row or Biff8Type.Window2;
				if (stops)
				{
					break;
				}
			}

			left -= Math.Max(position - sheet.Offset, 1);
		}

		return null;
	}

	/// <summary>A <c>BoundSheet8</c>'s name: a <c>ShortXLUnicodeString</c> after its offset, state and type.</summary>
	/// <param name="body">The record's body.</param>
	/// <returns>The name.</returns>
	private static string SheetName(byte[] body)
	{
		var count = body[6];

		return (body[7] & 1) != 0 ? System.Text.Encoding.Unicode.GetString(body, 8, 2 * count) : new string([.. body.Skip(8).Take(count).Select(b => (char)b)]);
	}

	/// <summary>Opens a <c>Workbook</c> stream's globals and shared strings, and describes what they read.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="window">The size the windows start at.</param>
	/// <returns>The sheets (name, kind, visibility), the defined names and the strings.</returns>
	private static async Task<string> DescribeAsync(byte[] stream, bool async, int window)
	{
		using var source = await XlsBook.OpenAsync(XlsBook.Compound(stream), async, windowSize: window);
		var strings = await Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None));

		return string.Join(
			"\n",
			[
				.. source.Sheets.Select(s => $"{s.Name} {s.Kind} {s.Visibility}"), .. source.DefinedNames.Select(XlsWorkbookTests.Describe), .. XlsStringsTests.Texts(strings),
			]);
	}

	/// <summary>Opens a <c>Workbook</c> stream's globals and shared strings, within the time limit.</summary>
	/// <param name="name">What the input is, for failures.</param>
	/// <param name="stream">The stream.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="window">The size the windows start at.</param>
	/// <returns>Whether it read; otherwise it threw what a damaged workbook throws.</returns>
	private static async Task<bool> OpensAsync(string name, byte[] stream, bool async, int window)
	{
		var file = XlsBook.Compound(stream);
		try
		{
			await TimedAsync(name, async () =>
			{
				using var source = await XlsBook.OpenAsync(file, async, windowSize: window);
				await Packages.Run(async, a => source.LoadSharedStringsAsync(Packages.Limits, a, CancellationToken.None));

				return 0;
			});

			return true;
		}
		catch (Exception e) when (e is InvalidDataException or NotSupportedException)
		{
			return false;
		}
	}

	/// <summary>Runs a read, failing with the input's name when it takes longer than its time limit.</summary>
	/// <typeparam name="T">The read's result.</typeparam>
	/// <param name="name">What the input is.</param>
	/// <param name="read">The read.</param>
	/// <param name="limit">The time limit: <see cref="TimeLimit"/> by default.</param>
	/// <returns>The read's result.</returns>
	private static async Task<T> TimedAsync<T>(string name, Func<Task<T>> read, TimeSpan? limit = null)
	{
		var most = limit ?? TimeLimit;
		var task = Task.Run(read);
		if (await Task.WhenAny(task, Task.Delay(most)) != task)
		{
			throw new Xunit.Sdk.XunitException($"{name} took more than {most}.");
		}

		return await task;
	}

	/// <summary>
	/// The scale tests' workbook: empty worksheets and as many names, each a 3-D reference to the first sheet, scoped to the
	/// first 65,535 sheets in turn (a name's scope is 2 bytes).
	/// </summary>
	/// <param name="count">The sheets and names.</param>
	/// <returns>The compound file's bytes.</returns>
	private static byte[] ScaleWorkbook(int count)
	{
		var sheets = Enumerable.Range(0, count).Select(i => ("S" + i, 0, 0)).ToList();
		var globals = new XlsGlobals(sheets)
		{
			Externals = Concat(XlsBook.Record(Biff8Type.SupportingBook, XlsBook.SelfBook(count)), XlsBook.Record(Biff8Type.ExternSheet, XlsBook.ExternSheets((0, 0, 0)))),
			Names = [.. Enumerable.Range(0, count).Select(i => XlsBook.Name(0, (i % ushort.MaxValue) + 1, "N" + i, XlsBook.Ref3d(0, 0, 0)))],
		};
		var sheet = XlsBook.EmptySheet();

		return XlsBook.Compound(XlsBook.Stream(globals, [.. Enumerable.Repeat(sheet, count)]));
	}

	/// <summary>Opens a workbook synchronously after a full collection, and checks its sheets.</summary>
	/// <param name="workbook">The compound file's bytes.</param>
	/// <returns>The time the open took, its disposal left out, and on .NET the collections' pauses during it.</returns>
	private static async Task<TimeSpan> OpenTimeAsync(byte[] workbook)
	{
		GC.Collect();
		GC.WaitForPendingFinalizers();
		GC.Collect();
#if NET
		var paused = GC.GetTotalPauseDuration();
#endif
		var timer = Stopwatch.StartNew();
		using var source = await XlsBook.OpenAsync(workbook, false);
		var elapsed = timer.Elapsed;
#if NET
		elapsed -= GC.GetTotalPauseDuration() - paused;
#endif
		Assert.Equal(source.DefinedNames.Count, source.Sheets.Count);

		return elapsed;
	}

	/// <summary>The bytes the current thread has allocated, on .NET; 0 on .NET Framework, which doesn't count them.</summary>
	/// <returns>The bytes.</returns>
	private static long Allocated()
	{
#if NET
		return GC.GetAllocatedBytesForCurrentThread();
#else
		return 0;
#endif
	}
}
