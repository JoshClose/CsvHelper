using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Xlsb;
using Xunit.Abstractions;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// The binary formats' reads through the public API allocate the same whatever their rows (Phase 10's design, "Allocation";
/// step 18x, recommendation 43 of the plan of steps 14 to 21), as the <c>.xlsx</c>'s do (<c>ExcelToCsvTests</c>,
/// <c>ConversionCorpusTests</c>): an <c>.xlsb</c> and an <c>.xls</c> of 2,000 and of 20,000 rows of a number, a real, a
/// shared string, a boolean, an error, a cell's own formula and a shared formula's member, and with text cells a formula of
/// a string and an inline string too, read to the end and converted to CSV by <see cref="ExcelConvert"/>, with formulas as
/// their values and as text; and, with formulas as text, every formula's field asked for as a string, the read allocating
/// those strings and nothing more. The text cells' cases found each inline string cell allocating the name of a field for an
/// error that wasn't thrown (step 18x's finding 1: 56 bytes an <c>.xlsb</c> text cell, 48 an <c>.xls</c> one, in
/// <c>Biff12Body.ReadCharacters</c> and <c>Biff8Body.ReadCharacters</c>), which the readers now name only when they throw,
/// the user's decision of 2026-12-02. Each read starts after its first record, through a reader's buffer of 4 KB, so that
/// both sizes fill it many times past the measure's start; a conversion counts the records it wrote (step 18x's review, N2).
/// Each size's allocation is the least of several reads, a pause before each, until two in a row agree, the large size
/// first, after the small size settled once as a warm-up, and measured again, up to four rounds, while the two differ
/// (<see cref="SettledAllocation.Compared"/>; step 18p's review, B1: on .NET 8 the read path's unoptimized code allocates
/// some 256 bytes a row until the runtime tiers it up; and step 18x's finding 8). Measured on .NET, where a thread's
/// allocations are counted; not on .NET Framework. They run alone (<see cref="TimedCollection"/>).
/// </summary>
/// <param name="output">Shows each kind's allocation.</param>
[Collection(TimedCollection.Name)]
public class BinaryAllocationTests(ITestOutputHelper output)
{
	/// <summary>The bytes the large read may allocate past the small one.</summary>
	private const long Tolerance = 4096;

	/// <summary>Each format's workbooks, by their rows and text cells, made once.</summary>
	private static readonly Dictionary<(bool Biff12, int Rows, bool Text), byte[]> Made = [];

	[Theory]
	[InlineData(true, ExcelFormulas.CachedValue, false, false)]
	[InlineData(true, ExcelFormulas.CachedValue, true, false)]
	[InlineData(true, ExcelFormulas.FormulaText, false, false)]
	[InlineData(true, ExcelFormulas.FormulaText, true, false)]
	[InlineData(false, ExcelFormulas.CachedValue, false, false)]
	[InlineData(false, ExcelFormulas.CachedValue, true, false)]
	[InlineData(false, ExcelFormulas.FormulaText, false, false)]
	[InlineData(false, ExcelFormulas.FormulaText, true, false)]
	[InlineData(true, ExcelFormulas.CachedValue, false, true)]
	[InlineData(true, ExcelFormulas.FormulaText, false, true)]
	[InlineData(false, ExcelFormulas.CachedValue, false, true)]
	[InlineData(false, ExcelFormulas.FormulaText, false, true)]
	public void ReadsAndConvertsAllocatingTheSameWhateverItsRows(bool biff12, ExcelFormulas formulas, bool convert, bool text)
	{
		long AllocatedFor(int rows)
		{
			var options = Options(formulas);
			using var workbook = ExcelWorkbook.Open(new MemoryStream(Workbook(biff12, rows, text), false), options);
			using var reader = workbook.OpenReader(options);
			var lines = new LineCounter();
			using var writer = CsvWriter.Create(lines);

			// The first record warms the reader's and the writer's buffers.
			Assert.True(reader.Read());
			Assert.Equal(text ? 9 : 7, reader.FieldCount);
			var before = Allocated();
			var count = 1;
			if (convert)
			{
				// The record the reader is on has been read: the conversion writes the ones after it, a line each.
				ExcelConvert.ToCsv(reader, writer);
				writer.Flush();
				count += (int)lines.Lines;
			}
			else
			{
				while (reader.Read())
				{
					count++;
				}
			}

			var allocated = Allocated() - before;
			Assert.Equal(rows, count);

			return allocated;
		}

		var kind = $"{(biff12 ? ".xlsb" : ".xls")}{(text ? " with text cells" : "")}, formulas {formulas}, {(convert ? "converted" : "read")}";
		var ((many, manyReads), (few, fewReads), rounds) = SettledAllocation.Compared(() => AllocatedFor(20000), () => AllocatedFor(2000), Tolerance);
#if NET
		output.WriteLine($"{kind}: {few:N0} bytes for 2,000 rows ({fewReads} reads), {many:N0} for 20,000 ({manyReads} reads), round {rounds}");
		Assert.True(many - few < Tolerance, $"{kind}: {few:N0} bytes for 2,000 rows, {many:N0} for 20,000");
#else
		output.WriteLine($"{kind}: read at 2,000 and 20,000 rows; allocation not measured on .NET Framework ({fewReads} and {manyReads} reads)");
#endif
	}

	[Theory]
	[InlineData(true, false)]
	[InlineData(false, false)]
	[InlineData(true, true)]
	[InlineData(false, true)]
	public void ReadsFormulasAsTextAllocatingOnlyTheStringsAskedFor(bool biff12, bool text)
	{
		// Every formula's field asked for as a string: each allocates its string, which is counted beside the read by its
		// length (a string's size as this runtime allocates it, measured once a length), and the read allocates nothing more
		// for any number of rows: what the read allocates past its strings is the same at 2,000 and 20,000 rows.
		var sizes = new long[256];
		for (var length = 0; length < sizes.Length; length++)
		{
			var before = Allocated();
			GC.KeepAlive(new string('x', length));
			sizes[length] = Allocated() - before;
		}

		long BeyondTheStrings(int rows)
		{
			var options = Options(ExcelFormulas.FormulaText);
			using var workbook = ExcelWorkbook.Open(new MemoryStream(Workbook(biff12, rows, text), false), options);
			using var reader = workbook.OpenReader(options);
			Assert.True(reader.Read());
			Assert.Equal("=A1*2+1.5", reader.GetString(5));
			Assert.Equal("=A1+1", reader.GetString(6));
			var last = text ? 7 : 6;
			if (text)
			{
				Assert.Equal("=\"x\"&C1", reader.GetString(7));
			}

			var strings = 0L;
			var before = Allocated();
			while (reader.Read())
			{
				for (var i = 5; i <= last; i++)
				{
					strings += sizes[reader.GetSpan(i).Length];
					GC.KeepAlive(reader.GetString(i));
				}
			}

			return Allocated() - before - strings;
		}

		var ((many, manyReads), (few, fewReads), rounds) = SettledAllocation.Compared(() => BeyondTheStrings(20000), () => BeyondTheStrings(2000), Tolerance);
#if NET
		output.WriteLine($"{(biff12 ? ".xlsb" : ".xls")}{(text ? " with text cells" : "")}: {few:N0} bytes beyond the strings for 2,000 rows ({fewReads} reads), {many:N0} for 20,000 ({manyReads} reads), round {rounds}");
		Assert.True(sizes[1] > 0, "A string allocates.");
		Assert.True(Math.Abs(many - few) < Tolerance, $"{few:N0} bytes beyond the strings for 2,000 rows, {many:N0} for 20,000");
#else
		output.WriteLine($"{(biff12 ? ".xlsb" : ".xls")}{(text ? " with text cells" : "")}: read at 2,000 and 20,000 rows; allocation not measured on .NET Framework ({fewReads} and {manyReads} reads)");
#endif
	}

	/// <summary>The options of every read: no header, a reader's buffer of 4 KB, and the formulas as asked.</summary>
	/// <param name="formulas">How formulas are read.</param>
	/// <returns>The options.</returns>
	private static ExcelReaderOptions Options(ExcelFormulas formulas) => new() { Csv = CsvReaderOptions.Default with { HasHeader = false, BufferSize = 4096 }, Formulas = formulas };

	/// <summary>
	/// A workbook of rows of a number (an RK), a real, the shared string <c>pear</c>, <c>TRUE</c>, <c>#N/A</c>, a cell's own
	/// formula (<c>=A1*2+1.5</c> in row 1) and a member of a shared formula down column G (<c>=A1+1</c>), and with text cells a
	/// formula of a string (<c>="x"&amp;C1</c>) and an inline string: an <c>.xlsb</c> or an <c>.xls</c>, made once a size.
	/// </summary>
	/// <param name="biff12">Whether it is an <c>.xlsb</c>, or else an <c>.xls</c>.</param>
	/// <param name="rows">The rows.</param>
	/// <param name="text">Whether the rows have the text cells.</param>
	/// <returns>The file's bytes.</returns>
	private static byte[] Workbook(bool biff12, int rows, bool text)
	{
		lock (Made)
		{
			if (!Made.TryGetValue((biff12, rows, text), out var bytes))
			{
				bytes = biff12 ? Xlsb(rows, text) : Xls(rows, text);
				Made[(biff12, rows, text)] = bytes;
			}

			return bytes;
		}
	}

	/// <summary>The <c>.xlsb</c> of <see cref="Workbook"/>.</summary>
	/// <param name="rows">The rows.</param>
	/// <param name="text">Whether the rows have the text cells: a <c>BrtFmlaString</c> and a <c>BrtCellSt</c>.</param>
	/// <returns>The package's bytes.</returns>
	private static byte[] Xlsb(int rows, bool text)
	{
		var layout = FormulaLayout.Biff12;
		var records = new BiffBuilder().Record(Biff12Type.BeginSheet).Record(Biff12Type.BeginSheetData);
		for (var i = 0; i < rows; i++)
		{
			var own = new FormulaBuilder(layout).Ref($"A{i + 1}").Int(2).Op(0x05).Num(1.5).Op(0x03);
			records.Record(Biff12Type.RowHeader, XlsbSheets.RowHeader(i)).Record(Biff12Type.CellRk, XlsbSheets.RkCell(0, ((uint)i << 2) | 2))
				.Record(Biff12Type.CellReal, XlsbSheets.RealCell(1, i + 0.5)).Record(Biff12Type.CellIsst, XlsbSheets.SharedCell(2, 0))
				.Record(Biff12Type.CellBool, XlsbSheets.ByteCell(3, 1)).Record(Biff12Type.CellError, XlsbSheets.ByteCell(4, 0x2A))
				.Raw(FormulaCellSecurityTests.Cell(true, i, 5, own.Tokens, own.Extra, header: false))
				.Raw(FormulaCellSecurityTests.Anchor(true, 0, 6, i, 6, header: false));
			if (i == 0)
			{
				var member = new FormulaBuilder(layout).RefN(0, -6).Int(1).Op(0x03);
				records.Raw(FormulaCellSecurityTests.Group(true, true, 0, rows - 1, 6, 6, member.Tokens, member.Extra));
			}

			if (text)
			{
				var joined = new FormulaBuilder(layout).Str("x").Ref($"C{i + 1}").Op(0x08);
				records.Record(Biff12Type.FormulaString, Concat(XlsbSheets.Cell(7, 0), WideString("xpear"), UInt16(0), Int32(joined.Tokens.Length), joined.Tokens, Int32(0)))
					.Record(Biff12Type.CellString, XlsbSheets.StringCell(8, "inline"));
			}
		}

		var part = records.Record(Biff12Type.EndSheetData).Record(Biff12Type.EndSheet).ToArray();

		return XlsbPackage.Sheet(part, XlsbPackage.Strings("pear")).ToArray();
	}

	/// <summary>The <c>.xls</c> of <see cref="Workbook"/>.</summary>
	/// <param name="rows">The rows.</param>
	/// <param name="text">Whether the rows have the text cells: a <c>Formula</c> with its <c>String</c>, and a <c>Label</c>.</param>
	/// <returns>The compound file's bytes.</returns>
	private static byte[] Xls(int rows, bool text)
	{
		var layout = FormulaLayout.Biff8;
		var cells = new BiffBuilder();
		for (var i = 0; i < rows; i++)
		{
			var own = new FormulaBuilder(layout).Ref($"A{i + 1}").Int(2).Op(0x05).Num(1.5).Op(0x03);
			cells.Raw(XlsBook.Record(Biff8Type.Row, XlsSheets.Row(i))).Raw(XlsBook.Record(Biff8Type.Rk, XlsSheets.RkCell(i, 0, ((uint)i << 2) | 2)))
				.Raw(XlsBook.Record(Biff8Type.Number, XlsSheets.NumberCell(i, 1, i + 0.5))).Raw(XlsBook.Record(Biff8Type.LabelSst, XlsSheets.SharedCell(i, 2, 0)))
				.Raw(XlsBook.Record(Biff8Type.BoolErr, XlsSheets.BoolErrCell(i, 3, 1, false))).Raw(XlsBook.Record(Biff8Type.BoolErr, XlsSheets.BoolErrCell(i, 4, 0x2A, true)))
				.Raw(FormulaCellSecurityTests.Cell(false, i, 5, own.Tokens, own.Extra))
				.Raw(FormulaCellSecurityTests.Anchor(false, 0, 6, i, 6));
			if (i == 0)
			{
				var member = new FormulaBuilder(layout).RefN(0, -6).Int(1).Op(0x03);
				cells.Raw(FormulaCellSecurityTests.Group(false, true, 0, rows - 1, 6, 6, member.Tokens, member.Extra));
			}

			if (text)
			{
				var joined = new FormulaBuilder(layout).Str("x").Ref($"C{i + 1}").Op(0x08);
				cells.Raw(XlsBook.Record(Biff8Type.Formula, Concat(XlsSheets.Cell(i, 7, 0), XlsSheets.FormulaValue(0), UInt16(0), UInt32(0), UInt16(joined.Tokens.Length), joined.Tokens)))
					.Raw(XlsBook.Record(Biff8Type.String, XlsBook.UnicodeString("xpear"))).Raw(XlsBook.Record(Biff8Type.Label, XlsSheets.LabelCell(i, 8, "inline")));
			}
		}

		var sheet = XlsBook.Substream(XlsBook.Worksheet, cells.ToArray(), XlsBook.Record(Biff8Type.Window2, new byte[18]));

		return XlsBook.Compound(XlsBook.Stream(XlsGlobals.Of("Data") with { Strings = XlsBook.SharedStrings(SstString.Of("pear")) }, sheet));
	}

	/// <summary>The bytes this thread has allocated, on .NET; 0 elsewhere.</summary>
	/// <returns>The bytes.</returns>
	private static long Allocated()
	{
#if NET
		return GC.GetAllocatedBytesForCurrentThread();
#else
		return 0;
#endif
	}

	/// <summary>A stream that keeps nothing and counts the line feeds written to it, allocating nothing a write.</summary>
	private sealed class LineCounter : Stream
	{
		/// <summary>The line feeds written.</summary>
		public long Lines { get; private set; }

		/// <inheritdoc/>
		public override bool CanRead => false;

		/// <inheritdoc/>
		public override bool CanSeek => false;

		/// <inheritdoc/>
		public override bool CanWrite => true;

		/// <inheritdoc/>
		public override long Length => throw new NotSupportedException();

		/// <inheritdoc/>
		public override long Position
		{
			get => throw new NotSupportedException();
			set => throw new NotSupportedException();
		}

		/// <inheritdoc/>
		public override void Flush()
		{
		}

		/// <inheritdoc/>
		public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override void SetLength(long value) => throw new NotSupportedException();

		/// <inheritdoc/>
		public override void Write(byte[] buffer, int offset, int count) => Count(buffer.AsSpan(offset, count));

#if NET
		/// <inheritdoc/>
		public override void Write(ReadOnlySpan<byte> buffer) => Count(buffer);
#endif

		/// <summary>Counts the line feeds of bytes written.</summary>
		/// <param name="bytes">The bytes.</param>
		private void Count(ReadOnlySpan<byte> bytes)
		{
			foreach (var b in bytes)
			{
				if (b == (byte)'\n')
				{
					Lines++;
				}
			}
		}
	}
}
