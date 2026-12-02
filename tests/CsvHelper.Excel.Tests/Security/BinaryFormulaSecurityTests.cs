using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Xlsb;
using Xunit.Abstractions;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// The binary formats' formulas against amplification, through the public API (Phase 10's step 18x, recommendation 43 of
/// the plan of steps 14 to 21), as <see cref="SecurityTests"/> has the <c>.xlsx</c>'s: a million members of a shared
/// formula whose tokens, or whose extra data (a <c>PtgMemArea</c>'s blocks), are all a record holds (16 KB in an
/// <c>.xlsb</c>, 8 KB in an <c>.xls</c>), each rendering <c>=1</c> from its group's formula, stop at
/// <see cref="ExcelReaderOptions.MaxUncompressedSize"/>, since a member is charged its group's tokens and extra data beyond
/// its own record; a million groups, each its own cell's, stop at
/// <see cref="ExcelReaderOptions.MaxPartSize"/> when formulas are read as text and read whole as values; and an
/// <c>.xlsb</c>'s formula or group record larger than <c>MaxPartSize</c> stops the read either way. Sync and async. The
/// workbooks are made once and shared by the cases (their bytes compress to a few MB). They run alone
/// (<see cref="TimedCollection"/>).
/// </summary>
/// <param name="output">Shows where each read stopped.</param>
[Collection(TimedCollection.Name)]
public class BinaryFormulaSecurityTests(ITestOutputHelper output)
{
	/// <summary>A mebibyte.</summary>
	private const int MiB = 1 << 20;

	/// <summary>The members of the large group, and the groups of the many-groups workbooks.</summary>
	private const int Million = 1_000_000;

	/// <summary>The <c>.xls</c>'s cells a row, so that a million fit its 65,536 rows.</summary>
	private const int XlsColumns = 16;

	/// <summary>The part's name of the <c>.xlsb</c> sheets.</summary>
	private const string PartName = "xl/worksheets/sheet1.bin";

	/// <summary>An <c>.xlsb</c> of a shared formula of 16,383 bytes of tokens at <c>A1</c> and a million members down column A.</summary>
	private static readonly Lazy<byte[]> LargeGroupXlsb = new(() => LargeXlsb(Semis(4095), []));

	/// <summary>An <c>.xls</c> of a shared formula of 8,211 bytes of tokens at <c>A1</c>, all Excel's 8,224-byte record holds, and a million members, 16 a row.</summary>
	private static readonly Lazy<byte[]> LargeGroupXls = new(() => LargeXls(Semis(2052), []));

	/// <summary>
	/// An <c>.xlsb</c> of a shared formula of 10 bytes of tokens, a <c>PtgMemArea</c> and a <c>PtgInt</c>, and 16,372 of extra
	/// data, the <c>PtgMemArea</c>'s 1,023 blocks, at <c>A1</c> and a million members down column A.
	/// </summary>
	private static readonly Lazy<byte[]> LargeExtraXlsb = new(() =>
	{
		var formula = Blocks(FormulaLayout.Biff12, 1023);

		return LargeXlsb(formula.Tokens, formula.Extra);
	});

	/// <summary>
	/// An <c>.xls</c> of a shared formula of 10 bytes of tokens and 8,202 of extra data, a <c>PtgMemArea</c>'s 1,025 blocks,
	/// all Excel's 8,224-byte record holds, at <c>A1</c> and a million members, 16 a row.
	/// </summary>
	private static readonly Lazy<byte[]> LargeExtraXls = new(() =>
	{
		var formula = Blocks(FormulaLayout.Biff8, 1025);

		return LargeXls(formula.Tokens, formula.Extra);
	});

	/// <summary>An <c>.xlsb</c> of a million rows, each a cell that is its own shared formula's anchor, of 4 bytes of tokens.</summary>
	private static readonly Lazy<byte[]> ManyGroupsXlsb = new(() => Xlsb(stream =>
	{
		for (var row = 0; row < Million; row++)
		{
			WriteRow(stream, row);
			Write(stream, FormulaCellSecurityTests.Anchor(true, row, 0, header: false));
			Write(stream, FormulaCellSecurityTests.Group(true, true, row, row, 0, 1, [0x1E, (byte)row, (byte)(row >> 8), 0x15], []));
		}
	}));

	/// <summary>An <c>.xls</c> of a million cells, 16 a row, each its own shared formula's anchor, of 4 bytes of tokens.</summary>
	private static readonly Lazy<byte[]> ManyGroupsXls = new(() => Xls(stream =>
	{
		for (var cell = 0; cell < Million; cell++)
		{
			var (row, column) = (cell / XlsColumns, cell % XlsColumns);
			Write(stream, FormulaCellSecurityTests.Anchor(false, row, column));
			Write(stream, FormulaCellSecurityTests.Group(false, true, row, row, column, column, [0x1E, (byte)cell, (byte)(cell >> 8), 0x15], []));
		}
	}));

	[Theory]
	[InlineData(false, false, false)]
	[InlineData(false, true, false)]
	[InlineData(true, false, false)]
	[InlineData(true, true, false)]
	[InlineData(false, false, true)]
	[InlineData(false, true, true)]
	[InlineData(true, false, true)]
	[InlineData(true, true, true)]
	public async Task StopsAMillionMembersOfALargeGroupAtTheUncompressedLimit(bool biff12, bool async, bool inExtra)
	{
		// Each member renders "=1" from its group's formula, 16,383 bytes of tokens in an .xlsb and 8,211 in an .xls, or 10 of
		// tokens and 16,372 and 8,202 of a PtgMemArea's blocks in the extra data, and is charged them beyond its own record
		// (step 15b's review, risk 1, and step 18x's review, R3: a charge of the tokens alone reads a million of the second
		// kind): a 128 MB limit stops the reader within 128 MB of them, after about 8,000 members of the .xlsb or 16,000 of
		// the .xls, rather than after a million renders and 16 GB of tokens or extra data walked. Read as values, the
		// members' records alone count, and every row reads.
		var bytes = inExtra ? (biff12 ? LargeExtraXlsb.Value : LargeExtraXls.Value) : biff12 ? LargeGroupXlsb.Value : LargeGroupXls.Value;
		var charged = inExtra ? (biff12 ? 16382 : 8212) : biff12 ? 16383 : 8211;
		var options = Options(ExcelFormulas.FormulaText) with { MaxUncompressedSize = 128L * MiB };
		var (cells, error) = await ReadAsync(bytes, options, async);
		var e = Assert.IsType<InvalidDataException>(error);
		Assert.StartsWith($"Reading {(biff12 ? PartName : "the Workbook stream")} takes the workbook past ExcelReaderOptions.MaxUncompressedSize", e.Message);
		Assert.InRange(cells, 128L * MiB / charged / 2, 128L * MiB / (charged - 64));
		output.WriteLine($"As text: {cells:N0} cells, then {e.Message}");

		(cells, error) = await ReadAsync(bytes, options with { Formulas = ExcelFormulas.CachedValue }, async);
		Assert.Null(error);
		Assert.Equal(Million, cells);
	}

	[Theory]
	[InlineData(false, ExcelFormulas.FormulaText, false)]
	[InlineData(false, ExcelFormulas.FormulaText, true)]
	[InlineData(false, ExcelFormulas.CachedValue, false)]
	[InlineData(true, ExcelFormulas.FormulaText, false)]
	[InlineData(true, ExcelFormulas.FormulaText, true)]
	[InlineData(true, ExcelFormulas.CachedValue, true)]
	public async Task StopsAMillionGroupsAtThePartLimit(bool biff12, ExcelFormulas formulas, bool async)
	{
		// A million cells that each anchor a shared formula of their own. Read as text, the store counts each group's tokens
		// and 64 bytes, 68 MB in all, toward a 4 MB part limit, which stops the reader at about the 61,700th group, as an
		// .xlsx's shared formulas stop. Read as their values, no group is held, and every cell reads.
		var bytes = biff12 ? ManyGroupsXlsb.Value : ManyGroupsXls.Value;
		var (cells, error) = await ReadAsync(bytes, Options(formulas) with { MaxPartSize = 4L * MiB }, async);
		if (formulas == ExcelFormulas.CachedValue)
		{
			Assert.Null(error);
			Assert.Equal(Million, cells);

			return;
		}

		var e = Assert.IsType<InvalidDataException>(error);
		Assert.Equal($"The shared and array formulas of {(biff12 ? PartName : "the Workbook stream")} take more than ExcelReaderOptions.MaxPartSize ({4L * MiB} bytes).", e.Message);
		Assert.InRange(cells, (4L * MiB / 68) - 2048, 4L * MiB / 68);
		output.WriteLine($"{cells:N0} cells, then {e.Message}");
	}

	[Theory]
	[InlineData(ExcelFormulas.FormulaText, false)]
	[InlineData(ExcelFormulas.FormulaText, true)]
	[InlineData(ExcelFormulas.CachedValue, false)]
	[InlineData(ExcelFormulas.CachedValue, true)]
	public async Task StopsAFormulasRecordPastThePartLimit(ExcelFormulas formulas, bool async)
	{
		// An .xlsb formula record of 64 MB, its formula's extra data, under a 4 MB part limit: the records' window stops
		// growing at the limit, whether the formula is read or not, as an .xlsx's formula of 64 MB stops. A group record of
		// 64 MB is a record the read takes only when formulas are read as text; as values it is passed over unread.
		var large = 64 * MiB;
		var cell = Xlsb(stream =>
		{
			WriteRow(stream, 0);
			Write(stream, Header(Biff12Type.FormulaNumber, 8 + 8 + 2 + 4 + 3 + 4 + large));
			Write(stream, Concat(XlsbSheets.Cell(0, 0), XlsbSheets.Double(1), UInt16(0), Int32(3), [0x1E, 1, 0], Int32(large)));
			WriteZeros(stream, large);
		});
		var options = Options(formulas) with { MaxPartSize = 4L * MiB };
		var (cells, error) = await ReadAsync(cell, options, async);
		Assert.Equal(0, cells);
		Assert.EndsWith($"more than ExcelReaderOptions.MaxPartSize ({4L * MiB} bytes).", Assert.IsType<InvalidDataException>(error).Message);

		var group = Xlsb(stream =>
		{
			WriteRow(stream, 0);
			Write(stream, FormulaCellSecurityTests.Anchor(true, 0, 0, header: false));
			Write(stream, Header(Biff12Type.SharedFormula, 16 + 4 + 3 + 4 + large));
			Write(stream, Concat(XlsbSheets.Area(0, 1, 0, 0), Int32(3), [0x1E, 1, 0], Int32(large)));
			WriteZeros(stream, large);
			Write(stream, FormulaCellSecurityTests.Anchor(true, 0, 0, 1, 0));
		});
		(cells, error) = await ReadAsync(group, options, async);
		if (formulas == ExcelFormulas.FormulaText)
		{
			Assert.Equal(0, cells);
			Assert.EndsWith($"more than ExcelReaderOptions.MaxPartSize ({4L * MiB} bytes).", Assert.IsType<InvalidDataException>(error).Message);
		}
		else
		{
			Assert.Null(error);
			Assert.Equal(2, cells);
		}
	}

	/// <summary>
	/// The options of every read: no header, so that every row is a record; a reader's buffer of 4 KB, so that a limit that
	/// trips inside a fill loses only the few records of that fill; and the formulas as asked.
	/// </summary>
	/// <param name="formulas">How formulas are read.</param>
	/// <returns>The options.</returns>
	private static ExcelReaderOptions Options(ExcelFormulas formulas) => new() { Csv = CsvReaderOptions.Default with { HasHeader = false, BufferSize = 4096 }, Formulas = formulas };

	/// <summary>Opens a workbook through the public API and reads its first sheet to its end, counting its cells with a value.</summary>
	/// <param name="bytes">The workbook's bytes.</param>
	/// <param name="options">The options.</param>
	/// <param name="async">Whether to open and read asynchronously.</param>
	/// <returns>The cells read, and the error that ended the read, if one.</returns>
	private static async Task<(long Cells, Exception? Error)> ReadAsync(byte[] bytes, ExcelReaderOptions options, bool async)
	{
		var cells = 0L;
		try
		{
			using var workbook = async ? await ExcelWorkbook.OpenAsync(new MemoryStream(bytes, false), options) : ExcelWorkbook.Open(new MemoryStream(bytes, false), options);
			using var reader = workbook.OpenReader(options);
			while (async ? await reader.ReadAsync() : reader.Read())
			{
				for (var i = 0; i < reader.FieldCount; i++)
				{
					if (reader.GetSpan(i).Length > 0)
					{
						cells++;
					}
				}
			}

			return (cells, null);
		}
		catch (Exception e) when (e is InvalidDataException or CsvFormatException)
		{
			return (cells, e);
		}
	}

	/// <summary>An <c>.xlsb</c> of one worksheet, <c>Data</c>, whose part's records between its sheet data's begin and end a writer streams.</summary>
	/// <param name="rows">Writes the rows' and cells' records.</param>
	/// <returns>The package's bytes.</returns>
	private static byte[] Xlsb(Action<Stream> rows) => XlsbPackage.Sheet([]).SetStreamed(PartName, stream =>
	{
		Write(stream, Concat(XlsbSheetScannerTests.Raw(Biff12Type.BeginSheet), XlsbSheetScannerTests.Raw(Biff12Type.BeginSheetData)));
		rows(stream);
		Write(stream, Concat(XlsbSheetScannerTests.Raw(Biff12Type.EndSheetData), XlsbSheetScannerTests.Raw(Biff12Type.EndSheet)));
	}).ToArray();

	/// <summary>An <c>.xls</c> of one worksheet, <c>Data</c>, whose substream's records between its <c>BOF</c> and its window a writer writes.</summary>
	/// <param name="cells">Writes the cells' and groups' records.</param>
	/// <returns>The compound file's bytes.</returns>
	private static byte[] Xls(Action<Stream> cells)
	{
		using var records = new MemoryStream();
		cells(records);
		var sheet = XlsBook.Substream(XlsBook.Worksheet, records.ToArray(), XlsBook.Record(Biff8Type.Window2, new byte[18]));

		return XlsBook.Compound(XlsBook.Stream(XlsGlobals.Of("Data"), sheet));
	}

	/// <summary>An <c>.xlsb</c> of a shared formula at <c>A1</c> and a million members down column A.</summary>
	/// <param name="tokens">The formula's tokens.</param>
	/// <param name="extra">Its extra data.</param>
	/// <returns>The package's bytes.</returns>
	private static byte[] LargeXlsb(byte[] tokens, byte[] extra) => Xlsb(stream =>
	{
		WriteRow(stream, 0);
		Write(stream, FormulaCellSecurityTests.Anchor(true, 0, 0, header: false));
		Write(stream, FormulaCellSecurityTests.Group(true, true, 0, Million - 1, 0, 0, tokens, extra));
		var member = FormulaCellSecurityTests.Anchor(true, 0, 0, header: false);
		for (var row = 1; row < Million; row++)
		{
			WriteRow(stream, row);
			stream.Write(member, 0, member.Length);
		}
	});

	/// <summary>An <c>.xls</c> of a shared formula at <c>A1</c>, its record within Excel's 8,224 bytes, and a million members, 16 a row.</summary>
	/// <param name="tokens">The formula's tokens.</param>
	/// <param name="extra">Its extra data.</param>
	/// <returns>The compound file's bytes.</returns>
	private static byte[] LargeXls(byte[] tokens, byte[] extra) => Xls(stream =>
	{
		var group = FormulaCellSecurityTests.Group(false, true, 0, (Million / XlsColumns) - 1, 0, XlsColumns - 1, tokens, extra);
		Assert.True(group.Length - 4 <= 8224, group.Length.ToString());
		for (var cell = 0; cell < Million; cell++)
		{
			Write(stream, FormulaCellSecurityTests.Anchor(false, 0, 0, cell / XlsColumns, cell % XlsColumns));
			if (cell == 0)
			{
				Write(stream, group);
			}
		}
	});

	/// <summary>A shared formula that renders <c>1</c> from a <c>PtgMemArea</c> of many blocks in its extra data, then a <c>PtgInt</c>, its subexpression.</summary>
	/// <param name="layout">The layout.</param>
	/// <param name="count">The blocks: 16 bytes each in BIFF12, 8 in BIFF8, after a count of 4 or 2.</param>
	/// <returns>The formula: 10 bytes of tokens.</returns>
	private static FormulaBuilder Blocks(FormulaLayout layout, int count) =>
		new FormulaBuilder(layout).MemArea(3, [.. Enumerable.Range(0, count).Select(i => (i, i, 0, 1))]).Int(1);

	/// <summary>A shared formula's tokens that render <c>1</c>: <c>PtgAttrSemi</c>s, then a <c>PtgInt</c>.</summary>
	/// <param name="count">The <c>PtgAttrSemi</c>s.</param>
	/// <returns>The tokens: 4 bytes each, and 3.</returns>
	private static byte[] Semis(int count)
	{
		var formula = new FormulaBuilder();
		for (var i = 0; i < count; i++)
		{
			formula.Semi();
		}

		return formula.Int(1).Tokens;
	}

	/// <summary>Writes a BIFF12 row's header.</summary>
	/// <param name="stream">The part.</param>
	/// <param name="row">The row.</param>
	private static void WriteRow(Stream stream, int row) => Write(stream, XlsbSheetScannerTests.Row(row));

	/// <summary>Writes bytes.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="bytes">The bytes.</param>
	private static void Write(Stream stream, byte[] bytes) => stream.Write(bytes, 0, bytes.Length);

	/// <summary>Writes zeros, a megabyte at a time.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="count">The zeros.</param>
	private static void WriteZeros(Stream stream, int count)
	{
		var zeros = new byte[MiB];
		for (var left = count; left > 0; left -= zeros.Length)
		{
			stream.Write(zeros, 0, Math.Min(left, zeros.Length));
		}
	}
}
