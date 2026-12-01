using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using CsvHelper.Benchmarks;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Writes the corpus's Excel files by driving Excel through COM (late bound, with <c>dynamic</c>): the basic workbook in
/// each format, the formats CsvHelper.Excel doesn't read, and NCsvPerf's data saved from Excel.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class ExcelProducer
{
	/// <summary><c>xlOpenXMLWorkbook</c>: <c>.xlsx</c>.</summary>
	private const int Xlsx = 51;

	/// <summary><c>xlOpenXMLStrictWorkbook</c>: Strict Open XML <c>.xlsx</c>.</summary>
	private const int StrictXlsx = 61;

	/// <summary><c>xlOpenXMLWorkbookMacroEnabled</c>: <c>.xlsm</c>.</summary>
	private const int Xlsm = 52;

	/// <summary><c>xlOpenXMLTemplate</c>: <c>.xltx</c>.</summary>
	private const int Xltx = 54;

	/// <summary><c>xlExcel12</c>: the binary <c>.xlsb</c>.</summary>
	private const int Xlsb = 50;

	/// <summary><c>xlExcel8</c>: the Excel 97-2003 <c>.xls</c>.</summary>
	private const int Xls = 56;

	/// <summary><c>xlColumnClustered</c>.</summary>
	private const int ColumnChart = 51;

	/// <summary><c>xlSheetHidden</c>.</summary>
	private const int SheetHidden = 0;

	/// <summary><c>xlSheetVeryHidden</c>.</summary>
	private const int SheetVeryHidden = 2;

	/// <summary><c>xlDelimited</c>.</summary>
	private const int Delimited = 1;

	/// <summary><c>xlTextFormat</c>, for a column that <c>OpenText</c> reads as text.</summary>
	private const int TextColumn = 2;

	/// <summary>The code page of UTF-8, for <c>OpenText</c>'s origin.</summary>
	private const int Utf8 = 65001;

	/// <summary>The password of the encrypted workbook.</summary>
	public const string Password = "secret";

	/// <summary>The files saved in the public folder, and where each goes in the corpus.</summary>
	private static readonly List<(string Staged, string Path)> Pending = [];

	/// <summary><c>xlSrcRange</c>, for a table over a range.</summary>
	private const int SourceRange = 1;

	/// <summary><c>xlYes</c>, for a table whose first row is its headers.</summary>
	private const int Yes = 1;

	/// <summary><c>xlTotalsCalculationNone</c>: a table column with nothing in its totals row.</summary>
	private const int TotalsNone = 0;

	/// <summary><c>xlTotalsCalculationSum</c>: a table column summed in its totals row (<c>SUBTOTAL(109,...)</c>).</summary>
	private const int TotalsSum = 1;

	/// <summary>The grid's last row.</summary>
	private const int LastRow = 1048576;

	/// <summary><c>RPC_E_DISCONNECTED</c>: the COM server, Excel, has gone.</summary>
	private const int Disconnected = unchecked((int)0x80010108);

	/// <summary>The SCODE of an error value as COM passes it: <c>0x800A0000</c> and Excel's code (2042 for <c>#N/A</c>).</summary>
	private const uint ErrorScode = 0x800A0000;

	/// <summary>Excel's codes of its error values, as <c>CVErr</c> takes them.</summary>
	private static readonly Dictionary<string, int> ErrorCodes = new()
	{
		["#NULL!"] = 2000,
		["#DIV/0!"] = 2007,
		["#VALUE!"] = 2015,
		["#REF!"] = 2023,
		["#NAME?"] = 2029,
		["#NUM!"] = 2036,
		["#N/A"] = 2042,
	};

	/// <summary>Writes <c>excel/</c>: the basic workbook as each format, the formats that aren't read, and the typed workbook.</summary>
	/// <param name="files">The corpus folder.</param>
	public static void Write(string files)
	{
		var folder = Directory.CreateDirectory(Path.Combine(files, "excel")).FullName;
		Run(excel =>
		{
			Save(excel, Path.Combine(folder, "basic.xlsx"), Xlsx);
			Save(excel, Path.Combine(folder, "date1904.xlsx"), Xlsx, date1904: true);
			Save(excel, Path.Combine(folder, "strict.xlsx"), StrictXlsx);
			Save(excel, Path.Combine(folder, "macro.xlsm"), Xlsm);
			Save(excel, Path.Combine(folder, "template.xltx"), Xltx);
			Save(excel, Path.Combine(folder, "binary.xlsb"), Xlsb);
			Save(excel, Path.Combine(folder, "legacy.xls"), Xls);
			Save(excel, Path.Combine(folder, "encrypted.xlsx"), Xlsx, password: Password);
			SaveTyped(excel, Path.Combine(folder, "typed.xlsx"), Xlsx);
			SaveTyped(excel, Path.Combine(folder, "typed-1904.xlsx"), Xlsx, date1904: true);
			SaveTyped(excel, Path.Combine(folder, "typed-strict.xlsx"), StrictXlsx);
			SaveMessy(excel, Path.Combine(folder, "messy.xlsx"));
		});
	}

	/// <summary>
	/// Writes <c>excel/packageassets-1695.xlsx</c>: NCsvPerf's PackageAssets CSV opened in Excel with every column as text,
	/// as the benchmark's data is, and saved as a workbook.
	/// </summary>
	/// <param name="files">The corpus folder.</param>
	/// <param name="csv">The path of <c>PackageAssets.csv</c>.</param>
	public static void WritePackageAssets(string files, string csv)
	{
		var folder = Directory.CreateDirectory(Path.Combine(files, "excel")).FullName;
		var columns = File.ReadLines(csv).Max(line => line.Count(c => c == ',') + 1);

		// OpenText ignores its column formats for a .csv file, so Excel reads a .txt copy.
		var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "CsvHelper.Excel.Corpus." + Guid.NewGuid().ToString("N"))).FullName;
		try
		{
			var text = Path.Combine(temp, "PackageAssets.txt");
			File.Copy(csv, text);
			Run(excel =>
			{
				var fieldInfo = Enumerable.Range(1, columns).Select(i => (object)new object[] { i, TextColumn }).ToArray();
				excel.Workbooks.OpenText(Filename: text, Origin: Utf8, StartRow: 1, DataType: Delimited, Comma: true, FieldInfo: fieldInfo);
				var workbook = excel.ActiveWorkbook;
				try
				{
					SaveAs(workbook, Path.Combine(folder, "packageassets-1695.xlsx"), Xlsx, null);
				}
				finally
				{
					workbook.Close(false);
				}

				CopyPending();
			});
		}
		finally
		{
			Directory.Delete(temp, true);
		}
	}

	/// <summary>
	/// Writes <c>excel/orders-1000.xlsx</c>: the first 1,000 of the typed benchmark's orders (<see cref="ExcelOrders"/>)
	/// entered in Excel with their types, in one assignment of the range's values, the date columns formatted below the
	/// header, and saved, to cross-check the benchmark's <c>ExcelTypedWorkbook</c>.
	/// </summary>
	/// <param name="files">The corpus folder.</param>
	public static void WriteOrders(string files)
	{
		var folder = Directory.CreateDirectory(Path.Combine(files, "excel")).FullName;
		var rows = ExcelOrders.Rows(ExcelOrders.Generate(1000));
		var columns = ExcelOrders.Header.Length;
		var values = new object?[rows.Count, columns];
		for (var r = 0; r < rows.Count; r++)
		{
			for (var c = 0; c < columns; c++)
			{
				// An empty string would make a cell of empty text; ExcelOrders means no cell.
				var value = rows[r][c];
				values[r, c] = value is string { Length: 0 } ? null : value;
			}
		}

		Run(excel =>
		{
			var workbook = excel.Workbooks.Add();
			try
			{
				var sheet = workbook.Worksheets[1];
				sheet.Name = ExcelOrders.SheetName;
				for (var c = 0; c < columns; c++)
				{
					if (ExcelOrders.Formats[c] is { } format)
					{
						sheet.Range[sheet.Cells[2, c + 1], sheet.Cells[rows.Count, c + 1]].NumberFormat = format;
					}
				}

				sheet.Range[sheet.Cells[1, 1], sheet.Cells[rows.Count, columns]].Value2 = values;

				// Entering text as typing does, Excel gives the scientific format to a text that starts like a number with an
				// exponent, such as the Guid 54e5160b-...; the text columns go back to the default format, as a writer
				// leaves them.
				for (var c = 0; c < columns; c++)
				{
					if (ExcelOrders.Formats[c] is null && rows.Skip(1).Any(r => r[c] is string))
					{
						sheet.Range[sheet.Cells[2, c + 1], sheet.Cells[rows.Count, c + 1]].ClearFormats();
					}
				}

				SaveAs(workbook, Path.Combine(folder, "orders-1000.xlsx"), Xlsx, null);
			}
			finally
			{
				workbook.Close(false);
			}

			CopyPending();
		});
	}

	/// <summary>
	/// Writes <c>excel/packageassets-report-250.xlsx</c>: NCsvPerf's first 250 lines laid out as the report benchmark's
	/// report (<see cref="ExcelReport"/>), built in Excel as a user would: the text format on the header, the regions and the
	/// fields; the titles and the cells in one assignment of the range's values each; the title's and each region's merge;
	/// the table; then the keys' column and every 50th data row hidden. It cross-checks the benchmark's
	/// <c>ExcelReportWorkbook</c>.
	/// </summary>
	/// <param name="files">The corpus folder.</param>
	/// <param name="csv">The path of <c>PackageAssets.csv</c>.</param>
	public static void WriteReport(string files, string csv)
	{
		const int Rows = 250;

		var folder = Directory.CreateDirectory(Path.Combine(files, "excel")).FullName;
		var lines = File.ReadLines(csv).Take(Rows).Select(line => line.Split(',')).ToList();
		var records = new List<string[]> { ExcelReport.Fields.Select(f => f.Name).ToArray() };
		records.AddRange(lines);
		ExcelReport.Check(records);

		// The header and the data rows, from column B: an empty field, and a region's cells below its first, are no value.
		var values = new object?[Rows + 1, ExcelReport.Columns];
		values[0, 0] = ExcelReport.RegionHeader;
		values[0, 1] = ExcelReport.KeyHeader;
		for (var f = 0; f < ExcelReport.Fields.Length; f++)
		{
			values[0, f + 2] = ExcelReport.Fields[f].Name;
		}

		for (var i = 0; i < Rows; i++)
		{
			values[i + 1, 0] = ExcelReport.RegionOf(i);
			values[i + 1, 1] = (double)(i + 1);
			for (var f = 0; f < ExcelReport.Fields.Length; f++)
			{
				var field = lines[i][f];
				values[i + 1, f + 2] = field.Length == 0 ? null : field;
			}
		}

		var header = ExcelReport.HeaderRow;
		var lastRow = ExcelReport.RowOf(Rows - 1);
		var first = ExcelReport.FirstColumn;
		var key = ExcelReport.KeyColumn;
		var last = ExcelReport.LastColumn;
		Run(excel =>
		{
			var workbook = excel.Workbooks.Add();
			try
			{
				var sheet = workbook.Worksheets[1];
				sheet.Name = ExcelReport.SheetName;
				sheet.Range[ExcelReport.Block(first, header, last, header)].NumberFormat = "@";
				sheet.Range[ExcelReport.Block(first, header + 1, first, lastRow)].NumberFormat = "@";
				sheet.Range[ExcelReport.Block(key + 1, header + 1, last, lastRow)].NumberFormat = "@";
				sheet.Cells[1, first].Value2 = ExcelReport.Title;
				sheet.Cells[2, first].Value2 = ExcelReport.Subtitle;
				sheet.Range[ExcelReport.Area(Rows)].Value2 = values;

				sheet.Range[ExcelReport.TitleArea()].Merge();
				foreach (var (firstRow, lastRegionRow) in ExcelReport.RegionRanges(Rows))
				{
					sheet.Range[ExcelReport.Block(first, firstRow, first, lastRegionRow)].Merge();
				}

				var list = sheet.ListObjects.Add(SourceType: SourceRange, Source: sheet.Range[ExcelReport.TableArea(Rows)], XlListObjectHasHeaders: Yes);
				list.Name = ExcelReport.TableName;

				sheet.Columns[key].Hidden = true;
				for (var i = 0; i < Rows; i++)
				{
					if (ExcelReport.IsHidden(i))
					{
						sheet.Rows[ExcelReport.RowOf(i)].Hidden = true;
					}
				}

				sheet.Activate();
				sheet.Range["A1"].Select();
				SaveAs(workbook, Path.Combine(folder, $"packageassets-report-{Rows}.xlsx"), Xlsx, null);
			}
			finally
			{
				workbook.Close(false);
			}

			CopyPending();
		});
	}

	/// <summary>
	/// Starts Excel, runs <paramref name="work"/>, and quits Excel whatever happens. Excel stays running while any of its
	/// objects is referenced, so every object the work used is released (collected) before Excel quits; and since Excel
	/// still stays running after some runs (the <c>written</c> command's, at every commit tried), the process this run
	/// started, found by its window, is stopped when it hasn't exited a few seconds after. No other Excel is touched. An
	/// Excel a <see cref="Watchdog"/> stopped can't quit, and the work's failure is what the caller sees; so is it when Excel
	/// has gone by the time it is asked to quit (<c>RPC_E_DISCONNECTED</c>, which session K1 met on 2026-12-01), which is
	/// said, not thrown over the work's own failure or success. Excel's user name and company join the privacy check's, and
	/// the work fails before it starts when no Office user name is known (<see cref="Privacy.RequireOfficeName"/>). The
	/// public staging folder is emptied before Excel starts and after it has gone, whatever happens, and then checked
	/// (<see cref="StagingFolder"/>, K2's review's R4).
	/// </summary>
	/// <param name="work">What to do with Excel.</param>
	/// <exception cref="InvalidOperationException">
	/// Excel isn't installed or didn't start, or no Office user name is known; or, after work that succeeded, a file is left
	/// in the public staging folder, or the folder fails the privacy check.
	/// </exception>
	internal static void Run(Action<dynamic> work)
	{
		Cleared(StagingFolder.Clear(StagingFolder.Public()), "before Excel started");
		var type = Type.GetTypeFromProgID("Excel.Application") ?? throw new InvalidOperationException("Excel is not installed.");
		dynamic excel = Activator.CreateInstance(type) ?? throw new InvalidOperationException("Excel didn't start.");
		Process? process = ProcessOf(excel);
		var failed = true;
		try
		{
			// The names Excel writes in what it saves, which the privacy check looks for from here on, held in memory; with
			// no user name known, nothing Excel saves could be checked for it, so no command runs Excel (R4 of K1's review).
			Privacy.AddOfficeName((string?)excel.UserName);
			Privacy.AddOfficeCompany((string?)excel.OrganizationName);
			Privacy.RequireOfficeName();
			RunWork(excel, work);
			failed = false;
		}
		finally
		{
			Collect();
			if (process is not { HasExited: true })
			{
				try
				{
					excel.Quit();
				}
				catch (COMException e) when (e.HResult == Disconnected)
				{
					Console.WriteLine($"  Excel{(process is null ? "" : $" (process {process.Id})")} had gone when it was asked to quit (RPC_E_DISCONNECTED)");
				}
			}

			Marshal.FinalReleaseComObject(excel);
			Collect();
			Stop(process);
			CheckStaging(failed);
		}
	}

	/// <summary>
	/// After Excel has gone: deletes the saves still waiting for <see cref="CopyPending"/> and empties the public staging
	/// folder (<see cref="StagingFolder.Clear"/>), then runs the privacy check over it and requires it empty. When the work
	/// failed, a problem is written rather than thrown over the work's own failure.
	/// </summary>
	/// <param name="failed">Whether the work failed.</param>
	/// <exception cref="InvalidOperationException">After work that succeeded, a file is left in the folder, or the folder fails the privacy check.</exception>
	private static void CheckStaging(bool failed)
	{
		if (Pending.Count > 0)
		{
			Console.WriteLine($"  {Pending.Count} save(s) never copied, deleted from the staging folders");
			DiscardPending();
		}

		var folder = StagingFolder.Public();
		Cleared(StagingFolder.Clear(folder), "after Excel had gone");
		if (!Directory.Exists(folder))
		{
			return;
		}

		string? problem = null;
		try
		{
			Privacy.Check(folder);
			var left = StagingFolder.Count(folder);
			if (left > 0)
			{
				problem = $"{left} file(s) left in {folder}, which couldn't be deleted: delete them before the next run.";
			}
		}
		catch (InvalidOperationException e)
		{
			problem = e.Message;
		}

		if (problem is null)
		{
			return;
		}

		if (!failed)
		{
			throw new InvalidOperationException(problem);
		}

		Console.Error.WriteLine("  " + problem);
	}

	/// <summary>Says how many files <see cref="StagingFolder.Clear"/> deleted, when it deleted any: the files' names aren't written.</summary>
	/// <param name="count">The number of files.</param>
	/// <param name="when">When, such as "before Excel started".</param>
	private static void Cleared(int count, string when)
	{
		if (count > 0)
		{
			Console.WriteLine($"  deleted {count} file(s) left in the public staging folder {when}");
		}
	}

	/// <summary>The process of the Excel this tool started, by its main window, or <see langword="null"/> when it can't be found.</summary>
	/// <param name="excel">Excel.</param>
	/// <returns>The process.</returns>
	internal static Process? ProcessOf(dynamic excel)
	{
		int window = excel.Hwnd;
		GetWindowThreadProcessId(new IntPtr(window), out var id);

		return id == 0 ? null : Process.GetProcessById((int)id);
	}

	/// <summary>Waits a few seconds for the Excel this tool started to exit, and stops it when it hasn't.</summary>
	/// <param name="process">Its process, or <see langword="null"/>.</param>
	private static void Stop(Process? process)
	{
		if (process is null)
		{
			return;
		}

		using (process)
		{
			if (!process.WaitForExit(10_000))
			{
				process.Kill();
				process.WaitForExit();
				Console.WriteLine($"  stopped Excel (process {process.Id}), which hadn't exited after quitting");
			}
		}
	}

	/// <summary>The thread and process that made a window.</summary>
	/// <param name="window">The window.</param>
	/// <param name="processId">The process's id; 0 when the window isn't found.</param>
	/// <returns>The thread's id.</returns>
	[DllImport("user32.dll")]
	private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

	/// <summary>Runs the work in a frame of its own, so that its objects are unreferenced once it returns.</summary>
	/// <param name="excel">Excel.</param>
	/// <param name="work">What to do with Excel.</param>
	[MethodImpl(MethodImplOptions.NoInlining)]
	private static void RunWork(dynamic excel, Action<dynamic> work)
	{
		excel.Visible = false;
		excel.DisplayAlerts = false;
		excel.SheetsInNewWorkbook = 1;
		work(excel);
	}

	/// <summary>Collects twice, running the finalizers between, so that every unreferenced COM object is released.</summary>
	private static void Collect()
	{
		for (var i = 0; i < 2; i++)
		{
			GC.Collect();
			GC.WaitForPendingFinalizers();
		}
	}

	/// <summary>Builds the basic workbook in a new workbook and saves it.</summary>
	/// <param name="excel">Excel.</param>
	/// <param name="path">Where to save it.</param>
	/// <param name="format">The file format.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	/// <param name="password">The password to open it, or <see langword="null"/>.</param>
	private static void Save(dynamic excel, string path, int format, bool date1904 = false, string? password = null)
	{
		var workbook = excel.Workbooks.Add();
		try
		{
			if (date1904)
			{
				workbook.Date1904 = true;
			}

			Build(workbook);
			SaveAs(workbook, path, format, password);
		}
		finally
		{
			workbook.Close(false);
		}

		CopyPending();
	}

	/// <summary>Builds the typed workbook in a new workbook and saves it.</summary>
	/// <param name="excel">Excel.</param>
	/// <param name="path">Where to save it.</param>
	/// <param name="format">The file format.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	private static void SaveTyped(dynamic excel, string path, int format, bool date1904 = false)
	{
		var workbook = excel.Workbooks.Add();
		try
		{
			if (date1904)
			{
				workbook.Date1904 = true;
			}

			BuildTyped(workbook, date1904);
			SaveAs(workbook, path, format, null);
		}
		finally
		{
			workbook.Close(false);
		}

		CopyPending();
	}

	/// <summary>Builds the messy workbook in a new workbook and saves it.</summary>
	/// <param name="excel">Excel.</param>
	/// <param name="path">Where to save it.</param>
	private static void SaveMessy(dynamic excel, string path)
	{
		var workbook = excel.Workbooks.Add();
		try
		{
			BuildMessy(workbook);
			SaveAs(workbook, path, Xlsx, null);
		}
		finally
		{
			workbook.Close(false);
		}

		CopyPending();
	}

	/// <summary>
	/// Builds the messy workbook as a user would: each worksheet's values, its merged ranges, its tables (the totals row
	/// and a hidden header row made by Excel), its hidden columns and rows, its collapsed groups, its filter and the rows
	/// and columns hidden to the sheet's end; then the chartsheet, and the defined names, with a sheet made and deleted
	/// for the name to a deleted sheet, and Report's A1 active, which a relative name is relative to.
	/// </summary>
	/// <param name="workbook">The workbook, with one sheet.</param>
	private static void BuildMessy(dynamic workbook)
	{
		var worksheets = Messy.Sheets.Where(s => s.Kind == "worksheet").ToList();
		var previous = workbook.Worksheets[1];
		previous.Name = worksheets[0].Name;
		foreach (var name in worksheets.Skip(1).Select(s => s.Name).Concat(Messy.Names.Select(n => n.DeletedSheet).OfType<string>().Distinct()))
		{
			var added = workbook.Worksheets.Add(After: previous);
			added.Name = name;
			previous = added;
		}

		foreach (var spec in worksheets)
		{
			var sheet = workbook.Worksheets[spec.Name];

			// Each table's cells, then the table, then the rest: a totals row inserts cells in its table's columns, which
			// would move the cells below it. The totals row is Excel's to make, and a hidden header row's names go in the
			// row above the data until it is hidden.
			var cells = spec.Rows.SelectMany(r => r.Cells.Select(c => (Row: r.Row, Cell: c))).ToList();
			foreach (var table in spec.Tables)
			{
				var corners = Messy.Corners(table.Range);
				var data = corners.LastRow - (table.TotalsLabel is not null ? 1 : 0);
				foreach (var (row, cell) in cells.Where(c => c.Row >= corners.FirstRow && c.Row <= data && Messy.InColumns(table.Range, c.Cell.Column)))
				{
					WriteCell(sheet, row, cell);
				}

				for (var i = 0; table.HideHeader == true && i < table.Columns!.Length; i++)
				{
					sheet.Cells[corners.FirstRow - 1, corners.FirstColumn + i].Value2 = table.Columns[i];
				}

				var first = table.HideHeader == true ? corners.FirstRow - 1 : corners.FirstRow;
				var source = sheet.Range[sheet.Cells[first, corners.FirstColumn], sheet.Cells[data, corners.LastColumn]];
				var list = sheet.ListObjects.Add(SourceType: SourceRange, Source: source, XlListObjectHasHeaders: Yes);
				list.Name = table.Name;
				if (table.TotalsLabel is not null)
				{
					// Excel labels the first column "Total" and sums the last; the sum moves to the column the spec names.
					list.ShowTotals = true;
					var columns = (int)list.ListColumns.Count;
					for (var i = 2; i <= columns; i++)
					{
						var column = list.ListColumns[i];
						column.TotalsCalculation = (string)column.Name == table.TotalsSum ? TotalsSum : TotalsNone;
					}

					if ((string)list.TotalsRowRange.Cells[1, 1].Value2 != table.TotalsLabel)
					{
						list.TotalsRowRange.Cells[1, 1].Value2 = table.TotalsLabel;
					}
				}

				if (table.HideHeader == true)
				{
					list.ShowHeaders = false;
				}
			}

			foreach (var (row, cell) in cells.Where(c => !spec.Tables.Any(t => Messy.InTable(t, c.Row, c.Cell.Column))))
			{
				WriteCell(sheet, row, cell);
			}

			foreach (var merge in spec.Merges ?? [])
			{
				sheet.Range[merge].Merge();
			}

			foreach (var column in spec.HiddenColumns ?? [])
			{
				sheet.Columns[column].Hidden = true;
			}

			foreach (var row in spec.HiddenRows ?? [])
			{
				sheet.Rows[row].Hidden = true;
			}

			if (spec.Groups is { Length: > 0 } groups)
			{
				foreach (var group in groups)
				{
					sheet.Rows[$"{group.First}:{group.Last}"].Group();
				}

				sheet.Outline.ShowLevels(RowLevels: 1);
			}

			if (spec.Filter is { } filter)
			{
				sheet.Range[filter.Range].AutoFilter(Field: filter.Column, Criteria1: "<>" + filter.Hides);
			}

			if (spec.HideRowsFrom is { } fromRow)
			{
				sheet.Rows[$"{fromRow}:{LastRow}"].Hidden = true;
			}

			if (spec.HideColumnsFrom is { } fromColumn)
			{
				sheet.Columns[$"{fromColumn}:XFD"].Hidden = true;
			}
		}

		// The chartsheet, in its place in tab order.
		var chartIndex = Messy.Sheets.ToList().FindIndex(s => s.Kind == "chartsheet");
		var chartSpec = Messy.Sheets[chartIndex];
		var chart = workbook.Charts.Add(After: workbook.Sheets[chartIndex]);
		chart.ChartType = ColumnChart;
		var chartData = chartSpec.Chart!.Split('!');
		chart.SetSourceData(workbook.Worksheets[chartData[0]].Range[chartData[1]]);
		chart.Name = chartSpec.Name;

		// The names, with the first sheet's A1 active: a relative name is stored relative to it.
		var report = workbook.Worksheets[worksheets[0].Name];
		report.Activate();
		report.Range["A1"].Select();
		foreach (var name in Messy.Names)
		{
			var refersTo = "=" + (name.DeletedSheet is { } gone ? gone + "!$A$1" : name.RefersTo);
			var added = name.Sheet is null
				? workbook.Names.Add(Name: name.Name, RefersTo: refersTo)
				: workbook.Worksheets[name.Sheet].Names.Add(Name: name.Name, RefersTo: refersTo);
			if (name.Hidden == true)
			{
				added.Visible = false;
			}
		}

		foreach (var gone in Messy.Names.Select(n => n.DeletedSheet).OfType<string>().Distinct())
		{
			workbook.Worksheets[gone].Delete();
		}

		report.Activate();
		report.Range["A1"].Select();
	}

	/// <summary>Writes a cell of the messy workbook: its formula, or its value.</summary>
	/// <param name="sheet">The worksheet.</param>
	/// <param name="row">The cell's row.</param>
	/// <param name="cell">The cell.</param>
	private static void WriteCell(dynamic sheet, int row, CellSpec cell)
	{
		var range = sheet.Range[cell.Reference(row)];
		if (cell.Type == CellType.Formula)
		{
			range.Formula = "=" + cell.Formula;
		}
		else
		{
			WriteValue(range, cell);
		}
	}

	/// <summary>
	/// Builds the typed workbook's sheets, in tab order: each sheet's values and formats first, then its tables and the
	/// defined names, which formulas refer to, then its formulas, its fills (which make shared formulas) and its copies.
	/// Every feature but <c>formatId</c> is written: Excel sets format codes, not ids.
	/// </summary>
	/// <param name="workbook">The workbook, with one sheet.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system, which has no dates before 1904.</param>
	private static void BuildTyped(dynamic workbook, bool date1904)
	{
		var previous = workbook.Worksheets[1];
		previous.Name = Typed.Sheets[0].Name;
		foreach (var spec in Typed.Sheets.Skip(1))
		{
			var added = workbook.Worksheets.Add(After: previous);
			added.Name = spec.Name;
			previous = added;
		}

		foreach (var (name, value) in Typed.Names)
		{
			workbook.Names.Add(Name: name, RefersTo: "=" + value);
		}

		var features = new[] { "date", "error", "formula", "array", "spill", "name", "table", "newer" };
		foreach (var spec in Typed.Sheets)
		{
			var sheet = workbook.Worksheets[spec.Name];
			var cells = Basic.Rows(spec, features).SelectMany(r => r.Cells.Select(c => (Row: r.Row, Cell: c))).ToList();
			foreach (var (row, cell) in cells.Where(c => c.Cell.Type != CellType.Formula))
			{
				if (!(date1904 && cell.Date < new DateTime(1904, 1, 1)))
				{
					WriteValue(sheet.Range[cell.Reference(row)], cell);
				}
			}

			foreach (var table in spec.Tables)
			{
				var list = sheet.ListObjects.Add(SourceType: SourceRange, Source: sheet.Range[table.Range], XlListObjectHasHeaders: Yes);
				list.Name = table.Name;
			}

			foreach (var (row, cell) in cells.Where(c => c.Cell.Type == CellType.Formula))
			{
				var range = sheet.Range[cell.Array ?? cell.Reference(row)];
				if (cell.Array is not null)
				{
					range.FormulaArray = "=" + cell.Formula;
				}
				else if (cell.Spill == true || cell.Feature == "newer")
				{
					// As typed in Excel 365, without the implicit intersection Range.Formula would add.
					range.Formula2 = "=" + cell.Formula;
				}
				else
				{
					range.Formula = "=" + cell.Formula;
				}
			}

			foreach (var fill in spec.Fills)
			{
				var range = sheet.Range[fill.Range];
				if (fill.Direction == "down")
				{
					range.FillDown();
				}
				else
				{
					range.FillRight();
				}
			}

			foreach (var copy in spec.Copies)
			{
				sheet.Range[copy.From].Copy(sheet.Range[copy.To]);
			}
		}

		workbook.Worksheets[Typed.Sheets[0].Name].Activate();
	}

	/// <summary>
	/// Writes a value of the typed workbook: a text (as text, with the text format when Excel would read it as a number, a
	/// boolean, an error or a date), a number, a boolean, an error value, or a number or date with its format.
	/// </summary>
	/// <param name="range">The cell.</param>
	/// <param name="cell">Its content.</param>
	private static void WriteValue(dynamic range, CellSpec cell)
	{
		switch (cell.Type)
		{
			case CellType.Text:
				range.Value2 = cell.Text;
				if (range.Value2 is not string text || text != cell.Text)
				{
					range.NumberFormat = "@";
					range.Value2 = cell.Text;
				}

				break;
			case CellType.Number:
				range.Value2 = cell.Number!.Value;

				break;
			case CellType.Bool:
				range.Value2 = cell.Bool!.Value;

				break;
			case CellType.Error:
				range.Value2 = new ErrorWrapper(unchecked((int)(ErrorScode | (uint)ErrorCodes[cell.Text!])));

				break;
			case CellType.Date:
				if (cell.Date is { } date)
				{
					range.Value = date;
				}
				else
				{
					range.Value2 = cell.Number!.Value;
				}

				range.NumberFormat = cell.Format;

				break;
		}
	}

	/// <summary>
	/// Saves a workbook without personal information. Excel removes the author and the last author from its properties,
	/// and the workbook is saved in a public folder, since Excel records the folder it saves in (<c>x15ac:absPath</c>), or
	/// in a staging folder the caller gives; <see cref="CopyPending"/> copies it to the corpus once the workbook is closed,
	/// which keeps Excel's bytes. Nothing is saved while no Office user name is known (<see cref="Privacy.RequireOfficeName"/>).
	/// </summary>
	/// <param name="workbook">The workbook.</param>
	/// <param name="path">Where it goes in the corpus.</param>
	/// <param name="format">The file format.</param>
	/// <param name="password">The password to open it, or <see langword="null"/>.</param>
	/// <param name="writePassword">
	/// The password to modify it (<c>WriteResPassword</c>), or <see langword="null"/>. Excel writes the saving user's name
	/// beside it, even without personal information (an <c>.xls</c>'s <c>FileSharing</c> record), so a file saved with one
	/// is scrubbed before it leaves the tool's scratch folder (<see cref="FileSharingScrub"/>), and staged there.
	/// </param>
	/// <param name="staging">
	/// The folder Excel saves in, or <see langword="null"/> for <c>%PUBLIC%\CsvHelper.Excel.Corpus</c>. An <c>.xls</c>
	/// records no folder, so a file that must stay in a scratch folder is staged in it (<see cref="ScratchFolder.Staging"/>).
	/// </param>
	/// <exception cref="InvalidOperationException">
	/// No Office user name is known, or <c>%PUBLIC%</c> isn't set; or a smoke run fails after the save (<see cref="Privacy.SmokeVariable"/>).
	/// </exception>
	internal static void SaveAs(dynamic workbook, string path, int format, string? password, string? writePassword = null, string? staging = null)
	{
		Privacy.RequireOfficeName(saving: true);
		var folder = staging ?? Directory.CreateDirectory(StagingFolder.Public()).FullName;
		var staged = Path.Combine(folder, Path.GetFileName(path));
		File.Delete(staged);
		workbook.RemovePersonalInformation = true;
		if (writePassword is not null)
		{
			// Missing.Value is an argument left out, as COM takes it.
			workbook.SaveAs(Filename: staged, FileFormat: format, Password: (object?)password ?? Missing.Value, WriteResPassword: writePassword);
		}
		else if (password is null)
		{
			workbook.SaveAs(Filename: staged, FileFormat: format);
		}
		else
		{
			workbook.SaveAs(Filename: staged, FileFormat: format, Password: password);
		}

		Pending.Add((staged, path));

		// The smoke runs before session K2: a failure between a save and its copy, which must leave nothing staged.
		if (Environment.GetEnvironmentVariable(Privacy.SmokeVariable) == "fail-after-save")
		{
			throw new InvalidOperationException($"The smoke run fails here, after Excel saved {Path.GetFileName(path)} and before its copy ({Privacy.SmokeVariable}=fail-after-save).");
		}
	}

	/// <summary>Copies the files saved in the staging folders to the corpus, once Excel has closed them.</summary>
	internal static void CopyPending()
	{
		foreach (var (staged, path) in Pending)
		{
			File.Copy(staged, path, true);
			File.Delete(staged);
			Console.WriteLine($"  {path}");
		}

		Pending.Clear();
	}

	/// <summary>
	/// Deletes the saves still waiting for <see cref="CopyPending"/>, after a failure between a save and its copy, so that
	/// none is left in a staging folder.
	/// </summary>
	internal static void DiscardPending()
	{
		foreach (var (staged, _) in Pending)
		{
			File.Delete(staged);
		}

		Pending.Clear();
	}

	/// <summary>Builds the basic workbook's sheets, in tab order, in a new workbook.</summary>
	/// <param name="workbook">The workbook, with one sheet.</param>
	private static void Build(dynamic workbook)
	{
		var worksheets = Basic.Sheets.Where(s => s.Kind == "worksheet").ToList();
		var previous = workbook.Worksheets[1];
		previous.Name = worksheets[0].Name;
		foreach (var spec in worksheets.Skip(1))
		{
			var added = workbook.Worksheets.Add(After: previous);
			added.Name = spec.Name;
			previous = added;
		}

		foreach (var spec in worksheets)
		{
			Fill(workbook.Worksheets[spec.Name], spec);
		}

		// The chartsheet, in its place in tab order.
		var chartIndex = Basic.Sheets.ToList().FindIndex(s => s.Kind == "chartsheet");
		var chart = workbook.Charts.Add(After: workbook.Sheets[chartIndex]);
		chart.ChartType = ColumnChart;
		chart.SetSourceData(workbook.Worksheets["Q1 Orders"].Range["A1:B4"]);
		chart.Name = Basic.Sheets[chartIndex].Name;

		foreach (var spec in worksheets.Where(s => s.State != "visible"))
		{
			workbook.Worksheets[spec.Name].Visible = spec.State == "hidden" ? SheetHidden : SheetVeryHidden;
		}

		workbook.Worksheets[worksheets[0].Name].Activate();
	}

	/// <summary>Writes a sheet's cells.</summary>
	/// <param name="sheet">The worksheet.</param>
	/// <param name="spec">The sheet's content.</param>
	private static void Fill(dynamic sheet, SheetSpec spec)
	{
		foreach (var row in spec.Rows)
		{
			foreach (var cell in row.Cells)
			{
				var range = sheet.Range[cell.Reference(row.Row)];
				switch (cell.Type)
				{
					case CellType.Text:
						range.Value2 = cell.Text;

						break;
					case CellType.Number:
						range.Value2 = cell.Number!.Value;

						break;
					case CellType.Bool:
						range.Value2 = cell.Bool!.Value;

						break;
					case CellType.Formula:
						range.Formula = "=" + cell.Formula;

						break;
					case CellType.Date:
						// A time alone as its fraction of a day, which is the same in both date systems; a date as a date, so
						// that Excel gives it the serial of the workbook's date system.
						if (cell.Date is { } date)
						{
							range.Value = date;
						}
						else
						{
							range.Value2 = cell.Number!.Value;
						}

						range.NumberFormat = cell.Format;

						break;
					case CellType.Rich:
						range.Value2 = string.Concat(cell.Runs!.Select(r => r.Text));
						var start = 1;
						foreach (var run in cell.Runs!)
						{
							range.Characters[start, run.Text.Length].Font.Bold = run.Bold;
							start += run.Text.Length;
						}

						break;
					case CellType.Phonetic:
						// Excel without the Japanese editing language ignores this, as it does SetPhonetic and Phonetics.Add.
						range.Value2 = cell.Text;
						range.Characters[1, cell.Text!.Length].PhoneticCharacters = cell.Phonetic;

						break;
				}
			}
		}

		// A formula in consecutive rows of a column is written once over them, as filling it down does: a shared formula.
		var formulas = spec.Rows.SelectMany(r => r.Cells.Where(c => c.Type == CellType.Formula).Select(c => (Row: r.Row, Cell: c))).ToList();
		foreach (var run in formulas.GroupBy(f => (f.Cell.Column, f.Cell.Formula)).Where(g => g.Count() > 1))
		{
			var rows = run.Select(f => f.Row).ToList();
			if (rows.Max() - rows.Min() == rows.Count - 1)
			{
				sheet.Range[$"{run.Key.Column}{rows.Min()}:{run.Key.Column}{rows.Max()}"].Formula = "=" + run.Key.Formula;
			}
		}
	}
}
