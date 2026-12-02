using System.Globalization;
using System.IO.Compression;
using System.Text;
using CsvHelper.Excel.Tests.Biff;
using CsvHelper.Excel.Tests.Corpus;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Api;

/// <summary>
/// The workbook's source (<see cref="WorkbookSource"/>) through the public API: the format of every workbook that opens
/// (<see cref="ExcelWorkbook.Format"/>), an <c>.xlsb</c> read however its package gives its type (Phase 10's step 11), and a
/// sheet's scanner of another format than <c>.xlsx</c>'s (a test double) under <c>ParallelEnumerate</c>, which reads serially.
/// </summary>
public class WorkbookSourceTests
{
	[Theory]
	[MemberData(nameof(CorpusFiles.WorkbookData), MemberType = typeof(CorpusFiles))]
	public async Task TellsTheFormatOfEveryCorpusWorkbook(string file)
	{
		using (var workbook = ExcelWorkbook.Open(CorpusFiles.PathOf(file)))
		{
			Assert.Equal(ExcelFileFormat.Xlsx, workbook.Format);
		}

		await using var opened = await ExcelWorkbook.OpenAsync(CorpusFiles.PathOf(file));
		Assert.Equal(ExcelFileFormat.Xlsx, opened.Format);
	}

	[Theory]
	[MemberData(nameof(CorpusFiles.BinaryData), MemberType = typeof(CorpusFiles))]
	public async Task TellsTheFormatOfEveryBinaryWorkbook(string file)
	{
		// Phase 10's step 17b (recommendation 39): each readable .xlsb and .xls, an encrypted .xls with its password, by its path
		// and from a stream that can't seek, whose copy is read.
		var format = file.EndsWith(".xlsb", StringComparison.Ordinal) ? ExcelFileFormat.Xlsb : ExcelFileFormat.Xls;
		using (var workbook = CorpusFiles.OpenWorkbook(file))
		{
			Assert.Equal(format, workbook.Format);
		}

		await using (var opened = await CorpusFiles.OpenWorkbookAsync(file, true))
		{
			Assert.Equal(format, opened.Format);
		}

		await using var copied = await ExcelWorkbook.OpenAsync(new TrickleStream(File.ReadAllBytes(CorpusFiles.PathOf(file)), 4096), CorpusFiles.Options(file));
		Assert.Equal(format, copied.Format);
	}

	[Theory]
	[InlineData(ContentTypes.Workbook)]
	[InlineData(ContentTypes.Template)]
	[InlineData(ContentTypes.MacroEnabledWorkbook)]
	[InlineData(ContentTypes.MacroEnabledTemplate)]
	[InlineData(ContentTypes.AddIn)]
	public async Task TellsTheFormatOfEachKindOfXlsx(string contentType)
	{
		// The corpus has .xlsx, .xlsm and .xltx files; .xltm and .xlam are told by their content types alike.
		var package = Workbooks.Orders().Replace("[Content_Types].xml", ContentTypes.Workbook, contentType);

		foreach (var async in new[] { false, true })
		{
			using var workbook = await Workbooks.OpenAsync(package, async);
			Assert.Equal(ExcelFileFormat.Xlsx, workbook.Format);

			using var reader = await workbook.OpenReaderAsync(async, "Orders");
			Assert.Equal(Workbooks.OrderRows, await reader.ReadAllAsync(async));
		}
	}

	[Theory]
	[InlineData("Override", false)]
	[InlineData("Override", true)]
	[InlineData("Default", false)]
	[InlineData("Default", true)]
	[InlineData("Untyped", false)]
	[InlineData("Untyped", true)]
	[InlineData("NoContentTypes", false)]
	[InlineData("NoContentTypes", true)]
	[InlineData("UpperCase", false)]
	[InlineData("UpperCase", true)]
	public async Task ReadsAnXlsbHoweverItsTypeIsGiven(string shape, bool async)
	{
		// A workbook of BIFF12 parts, its main part typed in each of the ways BinaryPackages shapes it.
		var stream = XlsbPackage.Shaped(shape).ToStream();

		using var workbook = async ? await ExcelWorkbook.OpenAsync(stream) : ExcelWorkbook.Open(stream);
		Assert.Equal(ExcelFileFormat.Xlsb, workbook.Format);
		using var reader = await workbook.OpenReaderAsync(async, new ExcelReaderOptions { Csv = new() { HasHeader = false } });
		Assert.Equal(["A1|B1", "A2|B2"], await reader.ReadAllAsync(async));

		// The XML workbook of the same shapes is told an .xlsb too, and read as one: its part isn't BIFF12's.
		var xml = BinaryPackages.Of(shape).ToStream();
		var e = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(xml) : ExcelWorkbook.Open(xml));
		Assert.StartsWith($"The records of {(shape == "UpperCase" ? "xl/Workbook.BIN" : "xl/workbook.bin")} can't be read at byte ", e.Message);

		// The open failed, so the caller's stream is left open, the caller's to dispose.
		Assert.True(xml.CanRead);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsExcelsXlsbWithOrWithoutItsContentTypes(bool async)
	{
		// Excel gives binary.xlsb's main part its type by a Default for bin; without content types, its name, xl/workbook.bin, tells.
		var path = CorpusFiles.PathOf("excel/binary.xlsb");
		var untyped = Without(File.ReadAllBytes(path), "[Content_Types].xml");
		var records = new List<List<string>>();
		foreach (var open in new Func<Task<ExcelWorkbook>>[] { async () => async ? await ExcelWorkbook.OpenAsync(path) : ExcelWorkbook.Open(path), async () => async ? await ExcelWorkbook.OpenAsync(untyped) : ExcelWorkbook.Open(untyped) })
		{
			using var workbook = await open();
			Assert.Equal(ExcelFileFormat.Xlsb, workbook.Format);
			using var reader = await workbook.OpenReaderAsync(async);
			records.Add(await reader.ReadAllAsync(async));
		}

		Assert.Equal(records[0], records[1]);
		Assert.NotEmpty(records[0]);
	}

	[Theory]
	[InlineData(2, 150, false)]
	[InlineData(2, 150, true)]
	[InlineData(4, 1, false)]
	[InlineData(4, 37, true)]
	[InlineData(8, 150, false)]
	public async Task ReadsAnotherFormatsScannerSeriallyUnderParallelEnumerate(int degree, int failAfter, bool async)
	{
		// 200 rows, the scanner failing after row failAfter, in the fill that wrote it; segments as soon as they could begin.
		var source = new ScriptedSource(200, failAfter);
		using var workbook = new ExcelWorkbook(source, ExcelReaderOptions.Default, false);
		Assert.Equal(ExcelFileFormat.Xlsb, workbook.Format);
		ParallelReads.Force(workbook, 1);

		// Every record before the error, then the error.
		var sequential = await ParallelReads.ReadSequentiallyAsync(workbook, null, ParallelReads.NoHeader, async);
		Assert.Equal(Enumerable.Range(1, failAfter).Select(r => $"{r}"), sequential.Records.Select(Line));
		var error = Assert.IsType<CsvFormatException>(sequential.Error);
		Assert.Equal($"Data!A{failAfter}", error.Location);

		// The same under ParallelEnumerate, which began no segments.
		var parallel = await ParallelReads.ReadInParallelAsync(workbook, null, ParallelReads.NoHeader, degree, async);
		Assert.Null(ParallelReads.Difference(sequential, parallel));
		Assert.Equal((0L, 0L, 0L), (parallel.Counts.Starts, parallel.Counts.Stitched, parallel.Counts.Fallbacks));

		// The sequential read's fills are the reader's batch's; the enumeration's ParallelSheet's own, serial, fills.
		Assert.Equal(2, source.Scanners.Count);
		Assert.All(source.Scanners[0].Targets, t => Assert.Equal(nameof(RecordBatchTarget), t));
		Assert.All(source.Scanners[1].Targets, t => Assert.Equal("CountingTarget", t));
		Assert.All(source.Scanners, s => Assert.True(s.Disposed));
	}

	[Fact]
	public void ReadsAnotherFormatsScannerToItsEndUnderParallelEnumerate()
	{
		var source = new ScriptedSource(500, 0);
		using var workbook = new ExcelWorkbook(source, ExcelReaderOptions.Default, false);
		ParallelReads.Force(workbook, 1);

		var parallel = ParallelReads.ReadInParallel(workbook, null, ParallelReads.NoHeader, 4);
		Assert.Null(parallel.Error);
		Assert.Equal(Enumerable.Range(1, 500).Select(r => $"{r}"), parallel.Records.Select(Line));
		Assert.Null(ParallelReads.Difference(ParallelReads.ReadSequentially(workbook, null, ParallelReads.NoHeader), parallel));
		Assert.Equal(0, parallel.Counts.Starts);
	}

	/// <summary>The line of a record as <see cref="ParallelReads.Describe"/> describes it.</summary>
	/// <param name="record">The description.</param>
	/// <returns>The line, as text.</returns>
	private static string Line(string record) => record.Substring(0, record.IndexOf(':'));

	/// <summary>A zip's bytes without one of its entries, as a seekable stream.</summary>
	/// <param name="zip">The zip.</param>
	/// <param name="entry">The entry's name.</param>
	/// <returns>The stream, at its start.</returns>
	private static MemoryStream Without(byte[] zip, string entry)
	{
		var output = new MemoryStream();
		using (var source = new ZipArchive(new MemoryStream(zip), ZipArchiveMode.Read))
		using (var target = new ZipArchive(output, ZipArchiveMode.Create, true))
		{
			Assert.Contains(source.Entries, e => e.FullName == entry);
			foreach (var from in source.Entries.Where(e => e.FullName != entry))
			{
				var to = target.CreateEntry(from.FullName);
				using var read = from.Open();
				using var write = to.Open();
				read.CopyTo(write);
			}
		}

		output.Position = 0;

		return output;
	}

	/// <summary>
	/// A workbook source of a format of its own, for tests: one worksheet, <c>Data</c>, with no styles, shared strings,
	/// merged ranges or dimension, whose scanners are <see cref="ScriptedScanner"/>s. Its format says <c>.xlsb</c>.
	/// </summary>
	/// <param name="rows">The rows each scanner writes.</param>
	/// <param name="failAfter">The row after which each scanner fails, or 0 for none.</param>
	private sealed class ScriptedSource(int rows, int failAfter) : WorkbookSource(
		ExcelFileFormat.Xlsb, [new WorkbookSheet("Data", 0, ExcelSheetVisibility.Visible, ExcelSheetKind.Worksheet, "xl/worksheets/sheet1.bin", null)], [], false)
	{
		private bool disposed;

		/// <summary>The scanners opened, in order.</summary>
		public List<ScriptedScanner> Scanners { get; } = [];

		/// <inheritdoc/>
		public override bool IsDisposed => disposed;

		/// <inheritdoc/>
		public override void LeaveInputOpen()
		{
		}

		/// <inheritdoc/>
		public override ValueTask<StyleTable> LoadStylesAsync(PartLimits limits, bool async, CancellationToken cancellationToken) => new(StyleTable.Empty);

		/// <inheritdoc/>
		public override ValueTask<SharedStrings> LoadSharedStringsAsync(PartLimits limits, bool async, CancellationToken cancellationToken) => new(SharedStrings.Empty);

		/// <inheritdoc/>
		public override ValueTask<MergedCells?> LoadMergedCellsAsync(WorkbookSheet sheet, PartLimits limits, bool rawSkips, bool async, CancellationToken cancellationToken) =>
			new((MergedCells?)null);

		/// <inheritdoc/>
		public override ValueTask<ExcelRange?> ReadDimensionAsync(WorkbookSheet sheet, PartLimits limits, bool async, CancellationToken cancellationToken) =>
			new((ExcelRange?)null);

		/// <inheritdoc/>
		public override ValueTask<ISheetScanner> OpenScannerAsync(WorkbookSheet sheet, SheetScanOptions options, bool async, CancellationToken cancellationToken)
		{
			var scanner = new ScriptedScanner(sheet.Name, rows, failAfter);
			Scanners.Add(scanner);

			return new(scanner);
		}

		/// <inheritdoc/>
		public override void Dispose() => disposed = true;

		/// <inheritdoc/>
		public override ValueTask DisposeAsync()
		{
			disposed = true;

			return default;
		}
	}

	/// <summary>
	/// A sheet's scanner that is no <see cref="SheetScanner"/>: rows 1 to <c>rows</c>, each the text <c>r</c> and its number,
	/// then the number; after row <c>failAfter</c>, in the fill that wrote it, it throws a <see cref="CsvFormatException"/> at
	/// that row's first cell, and every later fill throws it again, as a scanner keeps its fault. It notes the type of each
	/// fill's target.
	/// </summary>
	/// <param name="sheetName">The sheet's name, for locations.</param>
	/// <param name="rows">The rows it writes.</param>
	/// <param name="failAfter">The row after which it fails, or 0 for none.</param>
	private sealed class ScriptedScanner(string sheetName, int rows, int failAfter) : ISheetScanner
	{
		private long next = 1;
		private CsvFormatException? fault;

		/// <inheritdoc/>
		public SheetLocation Location { get; } = new(sheetName);

		/// <inheritdoc/>
		public SheetLayout? Layout => null;

		/// <inheritdoc/>
		public long FallbackCells => 0;

		/// <summary>The type of each fill's target, by name, in order.</summary>
		public List<string> Targets { get; } = [];

		/// <summary>Whether the scanner is disposed.</summary>
		public bool Disposed { get; private set; }

		/// <inheritdoc/>
		/// <remarks>Not called: the tests read no table and search for no header.</remarks>
		public void HoldFirstRecord(HeldRecord record) => throw new NotSupportedException();

		/// <inheritdoc/>
		public bool Fill<TTarget>(TTarget target)
			where TTarget : struct, IRecordTarget
		{
			Targets.Add(typeof(TTarget).Name);
			if (fault is not null)
			{
				throw fault;
			}

			do
			{
				if (next > rows)
				{
					return false;
				}

				var number = next.ToString(CultureInfo.InvariantCulture);
				target.AddField(Encoding.UTF8.GetBytes("r" + number), SheetCellKind.Text);
				target.AddField(Encoding.UTF8.GetBytes(number), SheetCellKind.Number);
				target.EndRecord(next);
				if (next == failAfter)
				{
					var where = Location.Cell(0, next);
					fault = new CsvFormatException($"The cell {where} can't be read.", 0, 0) { LineNumber = next, Location = where };

					throw fault;
				}

				next++;
			}
			while (!target.IsFull);

			return true;
		}

		/// <inheritdoc/>
		public ValueTask<bool> FillAsync<TTarget>(TTarget target, CancellationToken cancellationToken)
			where TTarget : struct, IRecordTarget
		{
			try
			{
				return new(Fill(target));
			}
			catch (CsvFormatException e)
			{
				// In the task, as an asynchronous scanner's fill fails.
				return new(Task.FromException<bool>(e));
			}
		}

		/// <inheritdoc/>
		public void Dispose() => Disposed = true;

		/// <inheritdoc/>
		public ValueTask DisposeAsync()
		{
			Disposed = true;

			return default;
		}
	}
}
