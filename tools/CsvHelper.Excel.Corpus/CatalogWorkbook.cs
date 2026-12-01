using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security;
using System.Text;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Writes the source workbook of the catalog and of K0's checks (<see cref="FunctionCatalog"/>): an <c>.xlsx</c> whose
/// formulas have no values, so that Excel, which only opens it with calculation manual and saves it, computes none of
/// them. Each sheet holds a row's label in A (its Ftab id, or its prefix) and B (its name) and its call in C, under a row
/// of headers; no part names a user, a folder or a time. The tests link this file, so it reads no file and needs nothing
/// of Windows.
/// </summary>
internal static class CatalogWorkbook
{
	/// <summary>SpreadsheetML's namespace.</summary>
	private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";

	/// <summary>The namespace of relationships' ids in a part.</summary>
	private const string RelationshipIds = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

	/// <summary>The namespace of a relationships part.</summary>
	private const string Relationships = "http://schemas.openxmlformats.org/package/2006/relationships";

	/// <summary>
	/// The calculation engine's id Excel 365 writes (<c>calcPr@calcId</c> in the corpus's Excel saves), so that Excel takes
	/// the workbook for one its own engine saved. It doesn't keep Excel from marking the formulas: with calculation manual
	/// and no values, Excel saved session K2's catalog with every formula to compute (<c>ca="1"</c> in the <c>.xlsx</c>,
	/// <c>fAlwaysCalc</c> in both binaries) and, in the <c>.xlsx</c> and the <c>.xlsb</c>, a calculation id of 0, so that an
	/// Excel with calculation automatic computes all 534 calls when it opens one (K2's review, R5; the corpus's README).
	/// </summary>
	private const string CalcId = "191029";

	/// <summary>The time every entry of the package carries: the earliest a zip can hold, not the run's.</summary>
	private static readonly DateTimeOffset EntryTime = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

	/// <summary>
	/// Writes the workbook: a sheet for each sheet the rows name, in the order they first name it, its first row the
	/// headers <c>id</c>, <c>function</c> and <c>call</c>, and each row's id (or prefix), name and formula, without a value;
	/// the workbook's calculation manual and not before a save.
	/// </summary>
	/// <param name="rows">The rows, each on its sheet at its row, above row 1.</param>
	/// <returns>The package's bytes.</returns>
	/// <exception cref="ArgumentException">Two rows share a sheet's row, or a row is row 1 or less.</exception>
	public static byte[] Write(IReadOnlyList<CatalogRow> rows)
	{
		var sheets = rows.Select(r => r.Sheet).Distinct(StringComparer.Ordinal).ToList();
		if (rows.Any(r => r.Row < 2) || rows.GroupBy(r => (r.Sheet, r.Row)).Any(g => g.Count() > 1))
		{
			throw new ArgumentException("Each row must have a row of its own, below the headers.", nameof(rows));
		}

		var output = new MemoryStream();
		using (var zip = new ZipArchive(output, ZipArchiveMode.Create, true))
		{
			var overrides = new StringBuilder();
			overrides.Append("<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>");
			overrides.Append("<Override PartName=\"/xl/styles.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml\"/>");
			for (var i = 1; i <= sheets.Count; i++)
			{
				overrides.Append($"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
			}

			Add(zip, "[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/><Default Extension=\"xml\" ContentType=\"application/xml\"/>" + overrides + "</Types>");
			Add(zip, "_rels/.rels", $"<Relationships xmlns=\"{Relationships}\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");

			var workbook = new StringBuilder($"<workbook xmlns=\"{Main}\" xmlns:r=\"{RelationshipIds}\"><sheets>");
			var relationships = new StringBuilder($"<Relationships xmlns=\"{Relationships}\">");
			for (var i = 1; i <= sheets.Count; i++)
			{
				workbook.Append($"<sheet name=\"{Escape(sheets[i - 1])}\" sheetId=\"{i}\" r:id=\"rId{i}\"/>");
				relationships.Append($"<Relationship Id=\"rId{i}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>");
			}

			workbook.Append($"</sheets><calcPr calcId=\"{CalcId}\" calcMode=\"manual\" calcOnSave=\"0\"/></workbook>");
			relationships.Append($"<Relationship Id=\"rId{sheets.Count + 1}\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/></Relationships>");
			Add(zip, "xl/workbook.xml", workbook.ToString());
			Add(zip, "xl/_rels/workbook.xml.rels", relationships.ToString());
			Add(zip, "xl/styles.xml", $"<styleSheet xmlns=\"{Main}\"><fonts count=\"1\"><font><sz val=\"11\"/><name val=\"Calibri\"/></font></fonts><fills count=\"2\"><fill><patternFill patternType=\"none\"/></fill><fill><patternFill patternType=\"gray125\"/></fill></fills><borders count=\"1\"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\"/></cellStyleXfs><cellXfs count=\"1\"><xf numFmtId=\"0\" fontId=\"0\" fillId=\"0\" borderId=\"0\" xfId=\"0\"/></cellXfs><cellStyles count=\"1\"><cellStyle name=\"Normal\" xfId=\"0\" builtinId=\"0\"/></cellStyles></styleSheet>");
			for (var i = 1; i <= sheets.Count; i++)
			{
				Add(zip, $"xl/worksheets/sheet{i}.xml", Sheet(rows.Where(r => r.Sheet == sheets[i - 1]).OrderBy(r => r.Row)));
			}
		}

		return output.ToArray();
	}

	/// <summary>A worksheet's XML: the headers in row 1, then each row's label, name and formula.</summary>
	/// <param name="rows">The sheet's rows, in order.</param>
	/// <returns>The XML.</returns>
	private static string Sheet(IEnumerable<CatalogRow> rows)
	{
		var xml = new StringBuilder($"<worksheet xmlns=\"{Main}\"><sheetData>");
		xml.Append("<row r=\"1\">").Append(Text("A1", "id")).Append(Text("B1", "function")).Append(Text("C1", "call")).Append("</row>");
		foreach (var row in rows)
		{
			var number = row.Row.ToString(CultureInfo.InvariantCulture);
			xml.Append($"<row r=\"{number}\">");
			xml.Append(row.Id is { } id ? $"<c r=\"A{number}\"><v>{id.ToString(CultureInfo.InvariantCulture)}</v></c>" : Text("A" + number, row.Prefix));
			xml.Append(Text("B" + number, row.Name));
			xml.Append($"<c r=\"C{number}\"><f>{Escape(row.Formula)}</f></c>");
			xml.Append("</row>");
		}

		xml.Append("</sheetData></worksheet>");

		return xml.ToString();
	}

	/// <summary>A cell of inline text, or nothing for an empty text.</summary>
	/// <param name="cell">The cell's reference.</param>
	/// <param name="text">Its text.</param>
	/// <returns>The XML.</returns>
	private static string Text(string cell, string text) => text.Length == 0 ? "" : $"<c r=\"{cell}\" t=\"inlineStr\"><is><t>{Escape(text)}</t></is></c>";

	/// <summary>A text escaped for XML's content and attributes.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The escaped text.</returns>
	private static string Escape(string text) => SecurityElement.Escape(text) ?? "";

	/// <summary>Adds a part to the package, as UTF-8 with an XML declaration, at <see cref="EntryTime"/>.</summary>
	/// <param name="zip">The package.</param>
	/// <param name="name">The part's name.</param>
	/// <param name="xml">Its XML, without a declaration.</param>
	private static void Add(ZipArchive zip, string name, string xml)
	{
		var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
		entry.LastWriteTime = EntryTime;
		using var stream = entry.Open();
		var bytes = new UTF8Encoding(false).GetBytes("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>\r\n" + xml);
		stream.Write(bytes, 0, bytes.Length);
	}
}
