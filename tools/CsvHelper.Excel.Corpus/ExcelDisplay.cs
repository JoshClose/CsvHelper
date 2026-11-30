using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Writes the display set (Phase 8's step 7): <c>display/</c>, the workbooks of Phase 8's probes of how Excel shows values
/// in number formats, which <c>python/display.py</c> writes, a sheet each; and <c>excel-display.json</c>, Excel's answers
/// about them through COM. Excel opens each workbook read-only and widens column C, where the cases are, to 255
/// characters, so that a text is <c>#</c> only where Excel can't show the value. For each case it gives the cell's
/// <c>Range.Text</c> and <c>NumberFormat</c>. Then it saves the workbook as "CSV UTF-8", as its own export writes it, and
/// the export's text of a case is kept where it isn't <c>Range.Text</c>: a <c>*</c> fill, which <c>Range.Text</c> repeats to
/// the column's width and the export drops; Buddhist years, Hijri and Thai dates, which the export writes as Gregorian
/// ones; and a text of 255 characters that a column of 255 shows as <c>#</c> by its pixels.
/// </summary>
/// <remarks>
/// Then (Phase 10) Excel saves each workbook as <c>.xlsb</c> and <c>.xls</c> beside it, whose formats it numbers its own
/// way, and answers about every case of each copy the same way, in <c>excel-display-binary.json</c>, with each copy's
/// SHA-256: a case is there only where its text, its <c>NumberFormat</c> or its export differs from the <c>.xlsx</c>'s
/// answer in <c>excel-display.json</c>. A copy Excel opens only by repairing it (Excel writes some codes into an
/// <c>.xlsb</c> in a form it can't read back) is answered as repaired, with the records of its repair log under
/// <c>repaired</c>, as the oracle answers a repaired workbook. A run of the binary copies alone keeps <c>display/</c>'s
/// workbooks and <c>excel-display.json</c>, after checking that <c>display.py</c> writes the same workbooks again.
/// </remarks>
[SupportedOSPlatform("windows")]
internal static class ExcelDisplay
{
	/// <summary><c>xlCSVUTF8</c>: Excel's "CSV UTF-8".</summary>
	private const int CsvUtf8 = 62;

	/// <summary>The widest a column can be.</summary>
	private const double WidestColumn = 255;

	/// <summary>The cases' column: C.</summary>
	private const int CaseColumn = 3;

	/// <summary><c>xlCalculationManual</c>.</summary>
	private const int CalculationManual = -4135;

	/// <summary><c>msoAutomationSecurityForceDisable</c>: no macro runs.</summary>
	private const int MacrosDisabled = 3;

	/// <summary><c>xlRepairFile</c>, for a binary copy Excel opens only by repairing it.</summary>
	private const int RepairFile = 1;

	/// <summary>The JSON's options: compact, with text past ASCII as it is.</summary>
	private static readonly JsonWriterOptions Compact = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

	/// <summary>The serializer's options for a list of texts: compact, with text past ASCII as it is.</summary>
	private static readonly JsonSerializerOptions Relaxed = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

	/// <summary>Writes the display set's workbooks and Excel's answers about them, then their binary copies and Excel's answers about those.</summary>
	/// <param name="files">The corpus folder.</param>
	/// <param name="scripts">The folder of <c>display.py</c>.</param>
	/// <param name="binaryOnly">Whether to write only the binary copies and their answers, keeping the workbooks and <c>excel-display.json</c>.</param>
	public static void Write(string files, string scripts, bool binaryOnly = false)
	{
		var folder = Path.Combine(files, "display");
		var temp = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "CsvHelper.Excel.Corpus." + Guid.NewGuid().ToString("N"))).FullName;
		try
		{
			var casesPath = Path.Combine(temp, "cases.json");
			List<(string File, bool Date1904, List<JsonElement> Cases)> workbooks;
			if (binaryOnly)
			{
				// The cases are display.py's, so the workbooks must be the ones it writes.
				var again = Path.Combine(temp, "display");
				Program.Run(Program.FindPython(), "-I", Path.Combine(scripts, "display.py"), again, casesPath);
				workbooks = Cases(casesPath);
				foreach (var (file, _, _) in workbooks)
				{
					if (!File.ReadAllBytes(Path.Combine(again, file)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(folder, file))))
					{
						throw new InvalidOperationException($"display/{file} isn't the workbook display.py writes: run display without --set binary.");
					}
				}
			}
			else
			{
				if (Directory.Exists(folder))
				{
					Directory.Delete(folder, true);
				}

				Program.Run(Program.FindPython(), "-I", Path.Combine(scripts, "display.py"), folder, casesPath);
				workbooks = Cases(casesPath);
				var answers = new List<string>();
				string? head = null;
				ExcelProducer.Run(excel =>
				{
					head = Head(excel);
					foreach (var (file, date1904, cases) in workbooks)
					{
						answers.Add(Answer(excel, Path.Combine(folder, file), temp, file, date1904, cases));
						Console.WriteLine($"  {Path.Combine(folder, file)}");
					}
				});

				var json = new StringBuilder();
				json.Append(head).Append(",\n\t\"workbooks\": [\n").Append(string.Join(",\n", answers)).Append("\n\t]\n}\n");
				var target = Path.Combine(files, "excel-display.json");
				File.WriteAllText(target, json.ToString(), new UTF8Encoding(false));
				Console.WriteLine($"  {target}");
			}

			WriteBinary(files, folder, temp, workbooks);
		}
		finally
		{
			Directory.Delete(temp, true);
		}
	}

	/// <summary>
	/// Saves each workbook of the set as <c>.xlsb</c> and <c>.xls</c>, as Excel saves a workbook it opened, and writes
	/// <c>excel-display-binary.json</c>: each copy's SHA-256, and Excel's answers about its cases where they differ from the
	/// <c>.xlsx</c>'s in <c>excel-display.json</c>. Each <c>.xlsx</c> is read again first, in the same Excel, and the cases
	/// whose answers under this build differ from <c>excel-display.json</c>'s are written to the output, so that a copy's
	/// difference can be told from the build's.
	/// </summary>
	/// <param name="files">The corpus folder.</param>
	/// <param name="folder">The display set's folder.</param>
	/// <param name="temp">A folder for the CSV exports.</param>
	/// <param name="workbooks">Each workbook's file, date system and cases.</param>
	private static void WriteBinary(string files, string folder, string temp, List<(string File, bool Date1904, List<JsonElement> Cases)> workbooks)
	{
		var xlsx = XlsxAnswers(Path.Combine(files, "excel-display.json"));
		foreach (var copy in Directory.EnumerateFiles(folder).Where(f => Path.GetExtension(f) is ".xlsb" or ".xls").ToList())
		{
			File.Delete(copy);
		}

		var answers = new List<string>();
		string? head = null;
		var changed = 0;
		ExcelProducer.Run(excel =>
		{
			head = Head(excel);

			// Calculation is the application's, set by the first workbook open: a blank one, kept open throughout.
			var holder = excel.Workbooks.Add();
			try
			{
				excel.Calculation = CalculationManual;
				excel.CalculateBeforeSave = false;
				excel.AutomationSecurity = MacrosDisabled;
				foreach (var (file, date1904, cases) in workbooks)
				{
					List<(string Text, string NumberFormat, string Export)> again = Read(excel, Path.Combine(folder, file), temp, file, cases, null);
					for (var i = 0; i < cases.Count; i++)
					{
						var row = cases[i].GetProperty("row").GetInt32();
						if (again[i] != xlsx[(file, row)])
						{
							changed++;
							Console.WriteLine($"  display/{file} row {row}: under this build {BinaryCellJson(row, again[i])}, in excel-display.json {BinaryCellJson(row, xlsx[(file, row)])}");
						}
					}

					foreach (var (format, extension) in new[] { (ExcelBinary.Xlsb, ".xlsb"), (ExcelBinary.Xls, ".xls") })
					{
						var name = Path.ChangeExtension(file, extension);
						var path = Path.Combine(folder, name);
						ExcelBinary.SaveCopy(excel, Path.Combine(folder, file), path, format, null);
						var repairs = new List<string>();
						List<(string Text, string NumberFormat, string Export)> texts = Read(excel, path, temp, name, cases, repairs);
						var lines = new List<string>();
						for (var i = 0; i < cases.Count; i++)
						{
							var row = cases[i].GetProperty("row").GetInt32();
							if (texts[i] != xlsx[(file, row)])
							{
								lines.Add("\t\t\t" + BinaryCellJson(row, texts[i]));
							}
						}

						var sha256 = Downloads.Sha256(File.ReadAllBytes(path));
						var repaired = repairs.Count > 0 ? $", \"repaired\": {JsonSerializer.Serialize(repairs, Relaxed)}" : "";
						answers.Add($"\t\t{{\"file\": {JsonSerializer.Serialize(name)}, \"sha256\": \"{sha256}\", \"date1904\": {(date1904 ? "true" : "false")}{repaired}, \"cells\": [{(lines.Count > 0 ? "\n" + string.Join(",\n", lines) + "\n\t\t" : "")}]}}");
						Console.WriteLine($"  {name}: {lines.Count} of {cases.Count} cases differ from the .xlsx's");
					}
				}
			}
			finally
			{
				holder.Close(false);
			}
		});

		Console.WriteLine($"  the .xlsx under this build: {changed} cases differ from excel-display.json");

		var json = new StringBuilder();
		json.Append(head).Append(",\n\t\"workbooks\": [\n").Append(string.Join(",\n", answers)).Append("\n\t]\n}\n");
		var target = Path.Combine(files, "excel-display-binary.json");
		File.WriteAllText(target, json.ToString(), new UTF8Encoding(false));
		Console.WriteLine($"  {target}");
	}

	/// <summary>The answers of <c>excel-display.json</c> about each case: its text, Excel's <c>NumberFormat</c>, and its export's text.</summary>
	/// <param name="path">The answers.</param>
	/// <returns>Each case's, by its workbook and row.</returns>
	private static Dictionary<(string File, int Row), (string Text, string NumberFormat, string Export)> XlsxAnswers(string path)
	{
		using var document = JsonDocument.Parse(File.ReadAllBytes(path));
		var answers = new Dictionary<(string, int), (string, string, string)>();
		foreach (var workbook in document.RootElement.GetProperty("workbooks").EnumerateArray())
		{
			var file = workbook.GetProperty("file").GetString()!;
			foreach (var cell in workbook.GetProperty("cells").EnumerateArray())
			{
				var text = cell.GetProperty("text").GetString()!;
				var numberFormat = cell.TryGetProperty("numberFormat", out var format) ? format.GetString()! : cell.GetProperty("code").GetString()!;
				var export = cell.TryGetProperty("export", out var exported) ? exported.GetString()! : text;
				answers[(file, cell.GetProperty("row").GetInt32())] = (text, numberFormat, export);
			}
		}

		return answers;
	}

	/// <summary>The cases <c>display.py</c> wrote, by workbook in its order.</summary>
	/// <param name="path">The cases' JSON.</param>
	/// <returns>Each workbook's file, date system and cases.</returns>
	private static List<(string File, bool Date1904, List<JsonElement> Cases)> Cases(string path)
	{
		using var document = JsonDocument.Parse(File.ReadAllBytes(path));
		var workbooks = new List<(string File, bool Date1904, List<JsonElement> Cases)>();
		foreach (var item in document.RootElement.EnumerateArray())
		{
			var file = item.GetProperty("file").GetString()!;
			if (workbooks.Count == 0 || workbooks[^1].File != file)
			{
				workbooks.Add((file, item.GetProperty("date1904").GetBoolean(), []));
			}

			workbooks[^1].Cases.Add(item.Clone());
		}

		return workbooks;
	}

	/// <summary>The answers' head: Excel's version and the settings its text depends on.</summary>
	/// <param name="excel">Excel.</param>
	/// <returns>The JSON's first lines, without the closing brace.</returns>
	private static string Head(dynamic excel)
	{
		var head = new StringBuilder();
		head.Append("{\n");
		head.Append("\t\"excel\": ").Append(JsonSerializer.Serialize((string)excel.Version)).Append(",\n");
		head.Append("\t\"build\": ").Append(JsonSerializer.Serialize(Convert.ToString(excel.Build, CultureInfo.InvariantCulture))).Append(",\n");
		head.Append("\t\"culture\": ").Append(JsonSerializer.Serialize(CultureInfo.CurrentCulture.Name)).Append(",\n");
		head.Append("\t\"decimalSeparator\": ").Append(JsonSerializer.Serialize((string)excel.DecimalSeparator)).Append(",\n");
		head.Append("\t\"thousandsSeparator\": ").Append(JsonSerializer.Serialize((string)excel.ThousandsSeparator)).Append(",\n");
		head.Append("\t\"useSystemSeparators\": ").Append((bool)excel.UseSystemSeparators ? "true" : "false");

		return head.ToString();
	}

	/// <summary>Excel's answers about one workbook of the set, as a JSON object of a line per case.</summary>
	/// <param name="excel">Excel.</param>
	/// <param name="path">The workbook's file.</param>
	/// <param name="temp">A folder for its CSV export.</param>
	/// <param name="file">Its name.</param>
	/// <param name="date1904">Whether it uses the 1904 date system.</param>
	/// <param name="cases">Its cases.</param>
	/// <returns>The JSON.</returns>
	private static string Answer(dynamic excel, string path, string temp, string file, bool date1904, List<JsonElement> cases)
	{
		List<(string Text, string NumberFormat, string Export)> texts = Read(excel, path, temp, file, cases, null);
		var lines = new List<string>();
		for (var i = 0; i < cases.Count; i++)
		{
			var (text, numberFormat, export) = texts[i];
			lines.Add("\t\t\t" + CellJson(cases[i], text, numberFormat, export));
		}

		return $"\t\t{{\"file\": {JsonSerializer.Serialize(file)}, \"date1904\": {(date1904 ? "true" : "false")}, \"cells\": [\n{string.Join(",\n", lines)}\n\t\t]}}";
	}

	/// <summary>
	/// What Excel shows of each case of one workbook of the set (or of a binary copy of one): its <c>Range.Text</c> with
	/// column C 255 characters wide, its <c>NumberFormat</c>, and its field in Excel's CSV UTF-8 export of the workbook.
	/// </summary>
	/// <param name="excel">Excel.</param>
	/// <param name="path">The workbook's file.</param>
	/// <param name="temp">A folder for its CSV export.</param>
	/// <param name="file">Its name.</param>
	/// <param name="cases">Its cases.</param>
	/// <param name="repairs">
	/// For a binary copy, where the records of Excel's repair log go when Excel opens it only by repairing it (it writes some
	/// codes into an <c>.xlsb</c> in a form it can't read back), as the oracle answers a repaired workbook; the answers are
	/// then the repaired copy's. <see langword="null"/> for a workbook that must open as it is.
	/// </param>
	/// <returns>Each case's, in order.</returns>
	private static List<(string Text, string NumberFormat, string Export)> Read(dynamic excel, string path, string temp, string file, List<JsonElement> cases, List<string>? repairs)
	{
		var texts = new List<(string Text, string NumberFormat)>();
		var csv = Path.Combine(temp, file + ".csv");
		var started = DateTime.Now.AddSeconds(-1);
		dynamic workbook;
		try
		{
			workbook = excel.Workbooks.Open(Filename: path, UpdateLinks: 0, ReadOnly: true, Editable: true, AddToMru: false);
		}
		catch (COMException) when (repairs is not null)
		{
			workbook = excel.Workbooks.Open(Filename: path, UpdateLinks: 0, ReadOnly: true, Editable: true, AddToMru: false, CorruptLoad: RepairFile);
			var records = ExcelOracle.RepairRecords(started);
			repairs.AddRange(records.Count > 0 ? records : ["repaired, with no repair log found"]);
			Console.WriteLine($"  {file}: opened only by repairing it: {string.Join("; ", repairs)}");
		}

		try
		{
			var sheet = workbook.Worksheets[1];
			sheet.Columns[CaseColumn].ColumnWidth = WidestColumn;
			foreach (var item in cases)
			{
				var cell = sheet.Cells[item.GetProperty("row").GetInt32(), CaseColumn];
				texts.Add(((string)cell.Text, (string)cell.NumberFormat));
			}

			workbook.SaveAs(Filename: csv, FileFormat: CsvUtf8);
		}
		finally
		{
			workbook.Close(false);
		}

		var exports = Exports(csv);
		var result = new List<(string, string, string)>();
		for (var i = 0; i < cases.Count; i++)
		{
			var id = cases[i].GetProperty("id").GetString()!;
			var export = exports.TryGetValue(id, out var exported) ? exported : throw new InvalidOperationException($"Excel's export of {file} has no {id}.");
			result.Add((texts[i].Text, texts[i].NumberFormat, export));
		}

		return result;
	}

	/// <summary>A binary copy's case where Excel's answers about it differ from the <c>.xlsx</c>'s, as compact JSON: its row, and all three.</summary>
	/// <param name="row">The case's row.</param>
	/// <param name="answer">Its <c>Range.Text</c>, its <c>NumberFormat</c> and its export's text in the copy.</param>
	/// <returns>The JSON.</returns>
	private static string BinaryCellJson(int row, (string Text, string NumberFormat, string Export) answer)
	{
		using var stream = new MemoryStream();
		using (var json = new Utf8JsonWriter(stream, Compact))
		{
			json.WriteStartObject();
			json.WriteNumber("row", row);
			json.WriteString("text", answer.Text);
			json.WriteString("numberFormat", answer.NumberFormat);
			json.WriteString("export", answer.Export);
			json.WriteEndObject();
		}

		return Encoding.UTF8.GetString(stream.ToArray());
	}

	/// <summary>The text Excel's CSV export wrote for each case, by its id in column A.</summary>
	/// <param name="csv">The export.</param>
	/// <returns>Each case's column C, by id.</returns>
	private static Dictionary<string, string> Exports(string csv)
	{
		var exports = new Dictionary<string, string>(StringComparer.Ordinal);
		using var reader = CsvReader.FromFile(csv, new CsvReaderOptions { HasHeader = false });
		while (reader.Read())
		{
			if (reader.FieldCount > 0)
			{
				exports[reader.GetString(0)] = reader.FieldCount > 2 ? reader.GetString(2) : "";
			}
		}

		return exports;
	}

	/// <summary>
	/// A case's answers as compact JSON: its row, its code or built-in id, the kind and stored text of its value, the text
	/// Excel shows, Excel's <c>NumberFormat</c> where it isn't the code written, and the export's text where it isn't the
	/// shown text.
	/// </summary>
	/// <param name="item">The case.</param>
	/// <param name="text">Its <c>Range.Text</c>.</param>
	/// <param name="numberFormat">Its <c>NumberFormat</c>.</param>
	/// <param name="export">Its text in Excel's CSV export.</param>
	/// <returns>The JSON.</returns>
	private static string CellJson(JsonElement item, string text, string numberFormat, string export)
	{
		using var stream = new MemoryStream();
		using (var json = new Utf8JsonWriter(stream, Compact))
		{
			json.WriteStartObject();
			json.WriteNumber("row", item.GetProperty("row").GetInt32());
			var code = item.GetProperty("code");
			if (code.ValueKind == JsonValueKind.String)
			{
				json.WriteString("code", code.GetString());
			}
			else
			{
				json.WriteNumber("builtin", item.GetProperty("builtin").GetInt32());
			}

			json.WriteString("kind", item.GetProperty("kind").GetString());
			json.WriteString("value", item.GetProperty("value").GetString());
			json.WriteString("text", text);
			if (code.ValueKind != JsonValueKind.String || numberFormat != code.GetString())
			{
				json.WriteString("numberFormat", numberFormat);
			}

			if (export != text)
			{
				json.WriteString("export", export);
			}

			json.WriteEndObject();
		}

		return Encoding.UTF8.GetString(stream.ToArray());
	}
}
