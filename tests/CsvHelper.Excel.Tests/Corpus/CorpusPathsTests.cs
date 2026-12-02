using System.Data;
using CsvHelper.Excel.Tests.Api;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>A row of any sheet, every field from the first, for the import's sweep of the corpus (<see cref="CorpusPathsTests"/>).</summary>
[CsvRecord]
public partial class CorpusRow
{
	/// <summary>The row's fields, from the first to the record's last.</summary>
	[CsvColumn(Index = 0)]
	public string[] Fields { get; set; } = [];
}

/// <summary>
/// The import and <see cref="CsvDataReader"/> over every worksheet of the corpus workbooks and of the readable binary
/// workbooks (<see cref="CorpusFiles.Binaries"/>, an encrypted <c>.xls</c> opened with its password), sync and async: each
/// gives the records a reader of the same options gives (Phase 10's step 17b, recommendation 39 of the plan of steps 14 to
/// 21, so that the binary formats go through these paths as the <c>.xlsx</c> do).
/// </summary>
public class CorpusPathsTests
{
	/// <summary>Every record a row, the first too.</summary>
	private static readonly ExcelReaderOptions EveryRow = new() { Csv = new CsvReaderOptions { HasHeader = false } };

	/// <summary>The corpus workbooks and the readable binary workbooks, sync and async, as theory data.</summary>
	public static IEnumerable<object[]> WorkbookModes => CorpusTests.WorkbookModes.Concat(CorpusFiles.BinaryModes);

	[Fact]
	public void TakesTheBinaryWorkbooksAndTheEncryptedXls()
	{
		// Step 17a's 36 plain binaries (13 .xlsb, 23 .xls), and the 9 encrypted .xls but XOR's; no encrypted package, whose
		// agile opens spin (recommendation 39).
		Assert.Equal(BinaryOracleTests.PlainBinaries, CorpusFiles.Binaries.Where(f => !f.StartsWith("encrypted/", StringComparison.Ordinal)));
		Assert.Equal(13, CorpusFiles.Binaries.Count(f => f.EndsWith(".xlsb", StringComparison.Ordinal)));
		Assert.Equal(
			[
				"encrypted/excel-long.xls", "encrypted/excel-modify.xls", "encrypted/excel-unicode.xls", "encrypted/excel-velvet.xls", "encrypted/excel.xls",
				"encrypted/libreoffice-chart.xls", "encrypted/libreoffice.xls", "encrypted/poi-cryptoapi.xls", "encrypted/poi-rc4.xls",
			],
			CorpusFiles.Binaries.Where(f => f.StartsWith("encrypted/", StringComparison.Ordinal)));
		Assert.Equal(Crypto.EncryptedFiles.DecryptedXls.Select(f => f.File).OrderBy(f => f, StringComparer.Ordinal), CorpusFiles.Binaries.Where(f => f.StartsWith("encrypted/", StringComparison.Ordinal)));
		Assert.Empty(CorpusFiles.Binaries.Intersect(CorpusFiles.Workbooks));
	}

	[Theory]
	[MemberData(nameof(WorkbookModes))]
	public async Task ImportsEveryWorksheetAsTheReaderReadsIt(string file, bool async)
	{
		// ExcelReader.Import of each worksheet, chosen by its name, every field of a record into one array.
		using var workbook = await CorpusFiles.OpenWorkbookAsync(file, async);
		foreach (var sheet in workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
		{
			using var reader = await workbook.OpenReaderAsync(async, sheet, EveryRow);
			var expected = await reader.ReadAllAsync(async);
			var options = CorpusFiles.Options(file, EveryRow with { Sheet = sheet.Name });
			var result = async ? await ExcelReader.ImportAsync<CorpusRow>(CorpusFiles.PathOf(file), options) : ExcelReader.Import<CorpusRow>(CorpusFiles.PathOf(file), options);

			Assert.True(result.Complete, $"{file}, {sheet.Name}: the import stopped");
			Assert.True(result.Errors.Count == 0, $"{file}, {sheet.Name}: {string.Join("; ", result.Errors)}");
			Assert.Equal(expected, result.Records.Select(r => string.Join("|", r.Fields)));
		}
	}

	[Theory]
	[MemberData(nameof(WorkbookModes))]
	public async Task ReadsEveryWorksheetThroughACsvDataReader(string file, bool async)
	{
		// A CsvDataReader over a reader of each worksheet, loaded into a DataTable (or read asynchronously): a column for each
		// field of the first record, named Column1 on, and each row the fields another reader reads, an empty one empty and a
		// missing one too (MissingField's ReturnEmpty), none DBNull.
		using var workbook = await CorpusFiles.OpenWorkbookAsync(file, async);
		foreach (var sheet in workbook.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
		{
			List<string> expected;
			int columns;
			using (var reader = await workbook.OpenReaderAsync(async, sheet, EveryRow))
			{
				var records = new List<string[]>();
				while (async ? await reader.ReadAsync() : reader.Read())
				{
					records.Add([.. Enumerable.Range(0, reader.FieldCount).Select(reader.GetString)]);
				}

				columns = records.Count == 0 ? 0 : records[0].Length;
				expected = [.. records.Select(r => string.Join("|", Enumerable.Range(0, columns).Select(i => i < r.Length ? r[i] : "")))];
			}

			var rows = new List<string>();
			using var data = new CsvDataReader(await workbook.OpenReaderAsync(async, sheet, EveryRow));
			Assert.Equal(Enumerable.Range(1, columns).Select(i => "Column" + i), Enumerable.Range(0, data.FieldCount).Select(data.GetName));
			if (async)
			{
				var values = new object[data.FieldCount];
				while (await data.ReadAsync())
				{
					Assert.Equal(data.FieldCount, data.GetValues(values));
					rows.Add(string.Join("|", values.Select(Text)));
				}
			}
			else
			{
				var table = new DataTable();
				table.Load(data);
				Assert.Equal(columns, table.Columns.Count);
				rows.AddRange(table.Rows.Cast<DataRow>().Select(r => string.Join("|", r.ItemArray.Select(Text))));
			}

			Assert.True(expected.SequenceEqual(rows), $"{file}, {sheet.Name}: {expected.Count} records, {rows.Count} rows; first difference at {expected.Zip(rows, (e, r) => e == r).TakeWhile(same => same).Count()}");
		}
	}

	/// <summary>
	/// A data reader's value as text: a string as it is, and anything else, <see cref="DBNull"/> among them, as <c>(null)</c>,
	/// which no field reads as.
	/// </summary>
	/// <param name="value">The value.</param>
	/// <returns>The text.</returns>
	private static string Text(object? value) => value is string text ? text : "(null)";
}
