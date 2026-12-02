using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Encryptor;
using Xunit.Abstractions;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// An encrypted workbook's read allocates the same whatever its rows (Phase 10's design, "Allocation"; step 18p,
/// recommendation 42 of the plan of steps 14 to 21), as a plain one's does: an agile and a standard <c>.xlsx</c>, an agile
/// <c>.xlsb</c>, and an <c>.xls</c> of binary RC4 and of RC4 CryptoAPI, each of 2,000 and of 20,000 rows, opened with its
/// password and read through the public API to the end of its sheet, after its first record, through a reader's buffer of
/// 4 KB, so that both sizes fill it many times past the measure's start. The packages decrypt segment by segment as the
/// sheet's part inflates, and the <c>.xls</c> record by record as it is read: neither may allocate by the segment or the
/// record. Each size's allocation is the least of several reads, a pause before each, until two in a row agree, the large
/// size first, after the small size settled once as a warm-up, and measured again, up to four rounds, while the two differ
/// (<see cref="SettledAllocation.Compared"/>): on .NET 8 the read path's unoptimized code allocates 256 bytes a row of the
/// binary formats until the runtime tiers it up, which takes time, not reads (step 18p's review, B1), and on a loaded
/// machine can allocate the same in three reads in a row (step 18x's finding 8); and another test's collection can trim the
/// array pool a window is rented from (plan:13214). The test runs alone (<see cref="TimedCollection"/>). Measured on .NET,
/// where a thread's allocations are counted; not on .NET Framework.
/// </summary>
/// <param name="output">Shows each kind's allocation.</param>
[Collection(TimedCollection.Name)]
public class EncryptedAllocationTests(ITestOutputHelper output)
{
	/// <summary>The password of every workbook.</summary>
	private const string Password = "secret";

	/// <summary>The bytes the large read may allocate past the small one.</summary>
	private const long Tolerance = 4096;

	[Theory]
	[InlineData("agile .xlsx")]
	[InlineData("standard .xlsx")]
	[InlineData("agile .xlsb")]
	[InlineData("binary RC4 .xls")]
	[InlineData("RC4 CryptoAPI .xls")]
	public void ReadsAnEncryptedWorkbookAllocatingTheSameWhateverItsRows(string kind)
	{
		long AllocatedFor(byte[] bytes, int rows)
		{
			var options = new ExcelReaderOptions { Csv = CsvReaderOptions.Default with { HasHeader = false, BufferSize = 4096 }, Password = Password };
			using var workbook = ExcelWorkbook.Open(new MemoryStream(bytes, false), options);
			using var reader = workbook.OpenReader(options);

			// The first record warms the reader's buffers.
			Assert.True(reader.Read());
			var before = Allocated();
			var count = 1;
			while (reader.Read())
			{
				count++;
			}

			var allocated = Allocated() - before;
			Assert.Equal(rows, count);

			return allocated;
		}

		var small = Workbook(kind, 2000);
		var large = Workbook(kind, 20000);
		Assert.True(large.Length > 5 * small.Length, $"{small.Length} bytes for 2,000 rows, {large.Length} for 20,000");
		var ((many, manyReads), (few, fewReads), rounds) = SettledAllocation.Compared(() => AllocatedFor(large, 20000), () => AllocatedFor(small, 2000), Tolerance);
#if NET
		output.WriteLine($"{kind}: {few:N0} bytes for 2,000 rows ({small.Length:N0} bytes, {fewReads} reads), {many:N0} for 20,000 ({large.Length:N0} bytes, {manyReads} reads), round {rounds}");
		Assert.True(many - few < Tolerance, $"{kind}: {few:N0} bytes for 2,000 rows, {many:N0} for 20,000");
#else
		output.WriteLine($"{kind}: read at 2,000 and 20,000 rows; allocation not measured on .NET Framework ({fewReads} and {manyReads} reads, {rounds} round)");
#endif
	}

	/// <summary>
	/// An encrypted workbook of rows of a number, a text, a shared string, a boolean and an error: an <c>.xlsx</c> (the
	/// rows' number and inline string, <see cref="Workbooks.Numbers(int)"/>), an <c>.xlsb</c> or an <c>.xls</c>,
	/// encrypted by the test encryptor, its packages at a spin of 1.
	/// </summary>
	/// <param name="kind">The format and encryption.</param>
	/// <param name="rows">The rows.</param>
	/// <returns>The file's bytes.</returns>
	private static byte[] Workbook(string kind, int rows)
	{
		switch (kind)
		{
			case "agile .xlsx":
				return (TestEncryptor.Excel with { SpinCount = 1 }).Encrypt(Workbooks.Data(Workbooks.Numbers(rows - 1)).ToArray(), Password);
			case "standard .xlsx":
				return (TestEncryptor.LibreOffice with { SpinCount = 1 }).Encrypt(Workbooks.Data(Workbooks.Numbers(rows - 1)).ToArray(), Password);
			case "agile .xlsb":
				var records = new BiffBuilder().Record(Biff12Type.BeginSheet).Record(Biff12Type.BeginSheetData);
				for (var i = 0; i < rows; i++)
				{
					records.Record(Biff12Type.RowHeader, XlsbSheets.RowHeader(i)).Record(Biff12Type.CellRk, XlsbSheets.RkCell(0, ((uint)i << 2) | 2))
						.Record(Biff12Type.CellReal, XlsbSheets.RealCell(1, i + 0.5)).Record(Biff12Type.CellIsst, XlsbSheets.SharedCell(2, 0))
						.Record(Biff12Type.CellBool, XlsbSheets.ByteCell(3, 1)).Record(Biff12Type.CellError, XlsbSheets.ByteCell(4, 0x2A));
				}

				var package = XlsbPackage.Sheet(records.Record(Biff12Type.EndSheetData).Record(Biff12Type.EndSheet).ToArray(), XlsbPackage.Strings("pear")).ToArray();

				return (TestEncryptor.Excel with { SpinCount = 1 }).Encrypt(package, Password);
			default:
				var cells = new BiffBuilder();
				for (var i = 0; i < rows; i++)
				{
					cells.Raw(XlsBook.Record(Biff8Type.Row, XlsSheets.Row(i))).Raw(XlsBook.Record(Biff8Type.Rk, XlsSheets.RkCell(i, 0, ((uint)i << 2) | 2)))
						.Raw(XlsBook.Record(Biff8Type.Number, XlsSheets.NumberCell(i, 1, i + 0.5))).Raw(XlsBook.Record(Biff8Type.LabelSst, XlsSheets.SharedCell(i, 2, 0)))
						.Raw(XlsBook.Record(Biff8Type.BoolErr, XlsSheets.BoolErrCell(i, 3, 1, false))).Raw(XlsBook.Record(Biff8Type.BoolErr, XlsSheets.BoolErrCell(i, 4, 0x2A, true)));
				}

				var sheet = XlsBook.Substream(XlsBook.Worksheet, cells.ToArray(), XlsBook.Record(Biff8Type.Window2, new byte[18]));
				var stream = XlsBook.Stream(XlsGlobals.Of("Data") with { Strings = XlsBook.SharedStrings(SstString.Of("pear")) }, sheet);
				var encryptor = kind == "binary RC4 .xls" ? TestEncryptor.LibreOfficeXls : TestEncryptor.ExcelXls;

				return encryptor.EncryptXls(stream, Password);
		}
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
}
