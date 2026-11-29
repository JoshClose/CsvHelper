#if NET10_0_OR_GREATER
using System.Globalization;
using System.Text;

namespace CsvHelper.Excel.Tests.Security;

/// <summary>
/// What converting a sheet of Phase 8's random codes allocates (<see cref="DisplayFuzzTests"/>' workbooks, its step 8): nothing
/// per cell, on .NET 10 in Release. It runs alone, in <see cref="TimedCollection"/>, as the import's allocation test does:
/// the sheet's 32,767-character shared string grows core's writer to a buffer of 128 KB inside each measured pass, while the
/// reader holds one of that size, so the pass rents its second from the shared pool's stacks, which tests running in parallel
/// take from (the sheet writers' 69,632-byte buffers, in the same bucket, among them). Beside them, in two whole runs of the
/// suites at Phase 9's step 9, each pass of 1,000 rows allocated 131,872 bytes: a fresh <c>byte[131072]</c>'s 131,096 and
/// the pass's own 776.
/// </summary>
[Collection(TimedCollection.Name)]
public class DisplayAllocationTests
{
	/// <summary>
	/// A reader under <see cref="ExcelText.Formatted"/> of a sheet of 50 random codes, a column each, of numbers, booleans
	/// and shared strings, converts 1,000 rows to CSV allocating within 4 KiB of what it allocates for 100: nothing for each
	/// of the 45,000 more cells, through the reader's formatter and core's text paths.
	/// </summary>
	[OptimizedFact]
	public void ConvertsRandomCodesAllocatingNothingPerCell()
	{
		var codes = Enumerable.Range(1, DisplayFuzzTests.CodesPerWorkbook).Select(FormatCodeFuzzTests.Code).Select(DisplayFuzzTests.XmlSafe).ToList();
		var random = new Random(1);
		var rows = new StringBuilder();
		for (var r = 1; r <= 1000; r++)
		{
			rows.Append($"<row r=\"{r}\">");
			for (var c = 0; c < codes.Count; c++)
			{
				var reference = CellReference.ColumnName(c) + r.ToString(CultureInfo.InvariantCulture);
				var number = DisplayFuzzTests.Number(random);
				rows.Append(((r + c) % 4) switch
				{
					0 => $"<c r=\"{reference}\" s=\"{c}\" t=\"s\"><v>{random.Next(DisplayFuzzTests.Texts.Length)}</v></c>",
					1 => $"<c r=\"{reference}\" s=\"{c}\" t=\"b\"><v>{random.Next(2)}</v></c>",
					_ => $"<c r=\"{reference}\" s=\"{c}\"><v>{(double.IsFinite(number) ? number : r).ToString("R", CultureInfo.InvariantCulture)}</v></c>",
				});
			}

			rows.Append("</row>");
		}

		var workbook = DisplayFuzzTests.Package(codes, rows.ToString()).ToArray();
		var last = CellReference.ColumnName(codes.Count - 1);

		long Allocated(int count)
		{
			var options = new ExcelReaderOptions { Text = ExcelText.Formatted, Range = $"A1:{last}{count}", Csv = new CsvReaderOptions { HasHeader = false } };
			using var reader = ExcelReader.Create(new MemoryStream(workbook), options);
			using var writer = CsvWriter.Create(Stream.Null);

			// The first record warms the reader's and the writer's buffers, and compiles the codes.
			Assert.True(reader.Read());
			var before = GC.GetAllocatedBytesForCurrentThread();
			ExcelConvert.ToCsv(reader, writer);

			return GC.GetAllocatedBytesForCurrentThread() - before;
		}

		// Each size is measured twice, and the smaller kept, as ConversionCorpusTests does: the runtime allocates once on
		// the thread at a moment the JIT's tiering sets.
		Allocated(1000);
		var few = Math.Min(Allocated(100), Allocated(100));
		var many = Math.Min(Allocated(1000), Allocated(1000));
		Assert.True(many - few < 4096, $"100 rows allocated {few:N0} bytes and 1,000 rows {many:N0}.");
	}
}
#endif
