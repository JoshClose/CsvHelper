using System.Buffers.Binary;
using System.Text;
using Spec = CsvHelper.Excel.Tests.Sheet.Assembler.Spec;

namespace CsvHelper.Excel.Tests.Biff;

/// <summary>
/// The BIFF12 record numbers the tests write that the library reads no fields of ([MS-XLSB] 2.3.2): the begin and end
/// records around what it reads. Those it reads are <see cref="Biff12Type"/>'s.
/// </summary>
internal static class Brt
{
	/// <summary><c>BrtBeginBundleShs</c>: the sheets begin.</summary>
	public const int BeginBundleShs = 143;

	/// <summary><c>BrtEndBundleShs</c>: the sheets end.</summary>
	public const int EndBundleShs = 144;

	/// <summary><c>BrtEndSst</c>: the shared strings part's last record.</summary>
	public const int EndSst = 160;

	/// <summary><c>BrtEndStyleSheet</c>: the styles part's last record.</summary>
	public const int EndStyleSheet = 279;

	/// <summary><c>BrtBeginExternals</c>: the supporting links and extern sheets begin.</summary>
	public const int BeginExternals = 353;

	/// <summary><c>BrtEndExternals</c>: they end.</summary>
	public const int EndExternals = 354;

	/// <summary><c>BrtBeginFmts</c>: the number formats begin.</summary>
	public const int BeginFmts = 615;

	/// <summary><c>BrtEndFmts</c>: they end.</summary>
	public const int EndFmts = 616;

	/// <summary><c>BrtBeginCellStyleXFs</c>: the cell style formats begin.</summary>
	public const int BeginCellStyleXFs = 626;

	/// <summary><c>BrtEndCellStyleXFs</c>: they end.</summary>
	public const int EndCellStyleXFs = 627;

	/// <summary><c>BrtCellMeta</c>: a cell's metadata (a dynamic array's anchor), before its cell record.</summary>
	public const int CellMeta = 49;

	/// <summary><c>BrtValueMeta</c>: a value's metadata (a newer error's rich value), before its cell record.</summary>
	public const int ValueMeta = 50;

	/// <summary><c>BrtWsProp</c>: a sheet's properties.</summary>
	public const int WsProp = 147;

	/// <summary><c>BrtEndList</c>: a table part's records end.</summary>
	public const int EndList = 344;

	/// <summary><c>BrtBeginListCols</c>: a table's columns begin.</summary>
	public const int BeginListCols = 345;

	/// <summary><c>BrtEndListCols</c>: they end.</summary>
	public const int EndListCols = 346;

	/// <summary><c>BrtEndListCol</c>: a column ends.</summary>
	public const int EndListCol = 348;

	/// <summary><c>BrtBeginColInfos</c>: a sheet's column records begin.</summary>
	public const int BeginColInfos = 390;

	/// <summary><c>BrtEndColInfos</c>: they end.</summary>
	public const int EndColInfos = 391;

	/// <summary><c>BrtArrFmla</c>: an array formula's tokens, after its anchor.</summary>
	public const int ArrFmla = 426;

	/// <summary><c>BrtShrFmla</c>: a shared formula's tokens, after its anchor.</summary>
	public const int ShrFmla = 427;

	/// <summary><c>BrtRwDescent</c>: a row's descent, in an alternate-content block before each row, as Excel writes it.</summary>
	public const int RwDescent = 1024;
}

/// <summary>
/// Builds the binary formats' records for tests, the fuzzers and the benchmarks (Phase 10's recommendation 30). Its BIFF12
/// half starts with step 10: records with their varint headers (minimal, or of the bytes a test asks for), the bodies of
/// the workbook, styles and shared strings parts' records, the tokens of a name's formula, and an <c>.xlsb</c> package of
/// those parts (<see cref="XlsbPackage"/>). Step 11 adds the sheets' records, and step 12 the BIFF8 half.
/// </summary>
internal sealed class BiffBuilder
{
	private readonly MemoryStream output = new();

	/// <summary>The bytes written so far.</summary>
	public long Length => output.Length;

	/// <summary>A BIFF12 record's header: its type, 1 or 2 bytes of 7 bits, then its size, 1 to 4 bytes of 7 bits, each as few as it takes.</summary>
	/// <param name="type">The type: 0 to 16,383.</param>
	/// <param name="length">The body's length: 0 to 2^28 - 1.</param>
	/// <returns>The header's bytes.</returns>
	public static byte[] Header(int type, int length)
	{
		var header = new List<byte>();
		if (type < 0x80)
		{
			header.Add((byte)type);
		}
		else
		{
			header.Add((byte)((type & 0x7F) | 0x80));
			header.Add((byte)(type >> 7));
		}

		header.AddRange(Size(length, 0));

		return [.. header];
	}

	/// <summary>A record's size as a varint: as few bytes as it takes, or at least <paramref name="minimum"/>, each but the last with its high bit set.</summary>
	/// <param name="length">The size.</param>
	/// <param name="minimum">The fewest bytes to write it in, for the longer encodings of a small size; 0 for the fewest it takes.</param>
	/// <returns>The bytes.</returns>
	public static byte[] Size(int length, int minimum)
	{
		var bytes = new List<byte>();
		var rest = length;
		do
		{
			bytes.Add((byte)(rest & 0x7F));
			rest >>= 7;
		}
		while (rest != 0 || bytes.Count < minimum);

		for (var i = 0; i < bytes.Count - 1; i++)
		{
			bytes[i] |= 0x80;
		}

		return [.. bytes];
	}

	/// <summary>Writes a record: its header, then its body.</summary>
	/// <param name="type">The record's type.</param>
	/// <param name="body">The body.</param>
	/// <returns>The builder.</returns>
	public BiffBuilder Record(int type, params byte[] body)
	{
		Raw(Header(type, body.Length));

		return Raw(body);
	}

	/// <summary>Writes bytes as they are: a header of a test's own, or a record cut short.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <returns>The builder.</returns>
	public BiffBuilder Raw(params byte[] bytes)
	{
		output.Write(bytes, 0, bytes.Length);

		return this;
	}

	/// <summary>The bytes written.</summary>
	/// <returns>The bytes.</returns>
	public byte[] ToArray() => output.ToArray();

	/// <summary>Joins byte arrays.</summary>
	/// <param name="parts">The arrays.</param>
	/// <returns>Their bytes, in order.</returns>
	public static byte[] Concat(params byte[][] parts) => [.. parts.SelectMany(p => p)];

	/// <summary>A 4-byte little-endian integer.</summary>
	/// <param name="value">The value.</param>
	/// <returns>The bytes.</returns>
	public static byte[] Int32(int value)
	{
		var bytes = new byte[4];
		BinaryPrimitives.WriteInt32LittleEndian(bytes, value);

		return bytes;
	}

	/// <summary>A 4-byte little-endian unsigned integer.</summary>
	/// <param name="value">The value.</param>
	/// <returns>The bytes.</returns>
	public static byte[] UInt32(uint value)
	{
		var bytes = new byte[4];
		BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);

		return bytes;
	}

	/// <summary>A 2-byte little-endian unsigned integer.</summary>
	/// <param name="value">The value.</param>
	/// <returns>The bytes.</returns>
	public static byte[] UInt16(int value)
	{
		var bytes = new byte[2];
		BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)value);

		return bytes;
	}

	/// <summary>An <c>XLWideString</c>: a 4-byte count of characters, then the UTF-16; <see langword="null"/> is the nullable form's 0xFFFFFFFF.</summary>
	/// <param name="text">The text, or <see langword="null"/>.</param>
	/// <returns>The bytes.</returns>
	public static byte[] WideString(string? text) => text is null ? UInt32(uint.MaxValue) : Concat(Int32(text.Length), Encoding.Unicode.GetBytes(text));

	/// <summary>A <c>BrtBundleSh</c>'s body: a sheet's state, tab id, relationship id and name.</summary>
	/// <param name="state">The state: 0 visible, 1 hidden, 2 very hidden.</param>
	/// <param name="relationshipId">The relationship id, or <see langword="null"/> for a VBA module's.</param>
	/// <param name="name">The sheet's name.</param>
	/// <param name="tabId">The tab id.</param>
	/// <returns>The body.</returns>
	public static byte[] BundleSheet(uint state, string? relationshipId, string name, int tabId = 1) =>
		Concat(UInt32(state), Int32(tabId), WideString(relationshipId), WideString(name));

	/// <summary>A <c>BrtWbProp</c>'s body: flags, whose bit 0 is the 1904 date system, a theme version and a code name, as Excel writes them.</summary>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	/// <returns>The body.</returns>
	public static byte[] WorkbookProperties(bool date1904) => Concat(UInt32(0x00010028u | (date1904 ? 1u : 0u)), Int32(202300), WideString(""));

	/// <summary>A <c>BrtName</c>'s body: flags, a shortcut key, a scope, a name, and a formula (its tokens and their extra data, each counted), then an empty comment.</summary>
	/// <param name="flags">The flags: hidden is bit 0, built-in bit 5, a newer function's bit 17.</param>
	/// <param name="scope">The scope: a sheet's index, or 0xFFFFFFFF for the workbook's.</param>
	/// <param name="name">The name.</param>
	/// <param name="tokens">The formula's tokens.</param>
	/// <param name="extra">The formula's extra data, or <see langword="null"/> for none.</param>
	/// <returns>The body.</returns>
	public static byte[] Name(uint flags, uint scope, string name, byte[] tokens, byte[]? extra = null) =>
		Concat(UInt32(flags), [0], UInt32(scope), WideString(name), Int32(tokens.Length), tokens, Int32(extra?.Length ?? 0), extra ?? [], WideString(null));

	/// <summary>A <c>BrtExternSheet</c>'s body: a count of extern sheets, and each one's book, first and last sheet.</summary>
	/// <param name="sheets">The extern sheets.</param>
	/// <returns>The body.</returns>
	public static byte[] ExternSheets(params (int Book, int First, int Last)[] sheets) =>
		Concat([Int32(sheets.Length), .. sheets.Select(s => Concat(Int32(s.Book), Int32(s.First), Int32(s.Last)))]);

	/// <summary>A supporting link record: <c>BrtSupSelf</c>, <c>BrtSupSame</c> or <c>BrtSupAddin</c>, of no body.</summary>
	/// <param name="type">The record's type: <see cref="Biff12Type.SelfBook"/>, <see cref="Biff12Type.SameBook"/> or <see cref="Biff12Type.AddInBook"/>.</param>
	/// <returns>The record.</returns>
	public static byte[] Book(int type) => new BiffBuilder().Record(type).ToArray();

	/// <summary>A <c>BrtSupBookSrc</c> record: another workbook, by its external link part's relationship id.</summary>
	/// <param name="relationshipId">The relationship id (<c>strRelID</c>), or <see langword="null"/>.</param>
	/// <returns>The record.</returns>
	public static byte[] ExternalBook(string? relationshipId) => new BiffBuilder().Record(Biff12Type.ExternalBook, WideString(relationshipId)).ToArray();

	/// <summary>A <c>BrtPlaceholderName</c> record: a name of the add-in book before it.</summary>
	/// <param name="name">The name.</param>
	/// <returns>The record.</returns>
	public static byte[] PlaceholderName(string name) => new BiffBuilder().Record(Biff12Type.PlaceholderName, WideString(name)).ToArray();

	/// <summary>A <c>BrtFmt</c>'s body: a number format's id and code.</summary>
	/// <param name="id">The id.</param>
	/// <param name="code">The code.</param>
	/// <returns>The body.</returns>
	public static byte[] NumberFormat(int id, string code) => Concat(UInt16(id), WideString(code));

	/// <summary>A <c>BrtXF</c>'s body of 16 bytes: a parent, a number format, and the rest 0.</summary>
	/// <param name="numberFormat">The number format's id.</param>
	/// <param name="parent">The parent cell style format, or 0xFFFF for a cell style format's own.</param>
	/// <returns>The body.</returns>
	public static byte[] CellFormat(int numberFormat, int parent = 0) => Concat(UInt16(parent), UInt16(numberFormat), new byte[12]);

	/// <summary>A <c>BrtBeginSst</c>'s body: the cells and the strings counted.</summary>
	/// <param name="total">The cells that use a string (<c>cstTotal</c>).</param>
	/// <param name="unique">The strings (<c>cstUnique</c>).</param>
	/// <returns>The body.</returns>
	public static byte[] BeginStrings(int total, int unique) => Concat(Int32(total), Int32(unique));

	/// <summary>A <c>BrtSSTItem</c>'s body: flags, the text, then rich text runs and phonetic data when asked.</summary>
	/// <param name="text">The text.</param>
	/// <param name="runs">The rich text runs (4 bytes each), or 0 for none: <c>fRichStr</c> when more.</param>
	/// <param name="phonetic">The phonetic text, or <see langword="null"/> for none: <c>fExtStr</c> with it, and one phonetic run.</param>
	/// <returns>The body.</returns>
	public static byte[] StringItem(string text, int runs = 0, string? phonetic = null)
	{
		var flags = (byte)((runs > 0 ? 1 : 0) | (phonetic is null ? 0 : 2));
		var body = Concat([flags], WideString(text));
		if (runs > 0)
		{
			body = Concat(body, Int32(runs), new byte[4 * runs]);
		}

		if (phonetic is not null)
		{
			body = Concat(body, WideString(phonetic), Int32(1), new byte[12]);
		}

		return body;
	}

	/// <summary>A <c>BrtSSTItem</c>'s body of raw UTF-16 code units, for lone surrogates.</summary>
	/// <param name="units">The code units.</param>
	/// <returns>The body.</returns>
	public static byte[] StringItemUnits(params ushort[] units) => Concat([0], Int32(units.Length), [.. units.SelectMany(u => UInt16(u))]);

	/// <summary>A cell's or a row's place in a token (<c>RgceLoc</c>'s column word): the column's 14 bits, then whether it and the row are relative.</summary>
	/// <param name="column">The column's index.</param>
	/// <param name="columnRelative">Whether the column is relative.</param>
	/// <param name="rowRelative">Whether the row is relative.</param>
	/// <returns>The word.</returns>
	public static int ColumnWord(int column, bool columnRelative = false, bool rowRelative = false) =>
		column | (columnRelative ? 0x4000 : 0) | (rowRelative ? 0x8000 : 0);

	/// <summary>A <c>PtgRef3d</c> of the reference class (0x3A): <c>ixti</c>, the row, the column word.</summary>
	/// <param name="ixti">The extern sheet.</param>
	/// <param name="row">The row's index.</param>
	/// <param name="columnWord">The column word (<see cref="ColumnWord"/>).</param>
	/// <param name="ptg">The token's byte, for its other classes (0x5A, 0x7A).</param>
	/// <returns>The token.</returns>
	public static byte[] Ref3d(int ixti, int row, int columnWord, byte ptg = 0x3A) => Concat([ptg], UInt16(ixti), Int32(row), UInt16(columnWord));

	/// <summary>A <c>PtgArea3d</c> of the reference class (0x3B): <c>ixti</c>, the rows, the column words.</summary>
	/// <param name="ixti">The extern sheet.</param>
	/// <param name="firstRow">The first row's index.</param>
	/// <param name="lastRow">The last row's index.</param>
	/// <param name="firstColumnWord">The first column word.</param>
	/// <param name="lastColumnWord">The last column word.</param>
	/// <param name="ptg">The token's byte, for its other classes (0x5B, 0x7B).</param>
	/// <returns>The token.</returns>
	public static byte[] Area3d(int ixti, int firstRow, int lastRow, int firstColumnWord, int lastColumnWord, byte ptg = 0x3B) =>
		Concat([ptg], UInt16(ixti), Int32(firstRow), Int32(lastRow), UInt16(firstColumnWord), UInt16(lastColumnWord));

	/// <summary>A <c>PtgRefErr3d</c> (0x3C) or, with <paramref name="area"/>, a <c>PtgAreaErr3d</c> (0x3D): <c>ixti</c>, then unused bytes.</summary>
	/// <param name="ixti">The extern sheet.</param>
	/// <param name="area">Whether it is the block's form.</param>
	/// <returns>The token.</returns>
	public static byte[] ErrorReference(int ixti, bool area = false) => Concat([(byte)(area ? 0x3D : 0x3C)], UInt16(ixti), new byte[area ? 12 : 6]);

	/// <summary>A <c>PtgInt</c>.</summary>
	/// <param name="value">The value: 0 to 65,535.</param>
	/// <returns>The token.</returns>
	public static byte[] Integer(int value) => Concat([0x1E], UInt16(value));

	/// <summary>A <c>PtgNum</c>.</summary>
	/// <param name="value">The value.</param>
	/// <returns>The token.</returns>
	public static byte[] Number(double value)
	{
		var bytes = new byte[8];
		BinaryPrimitives.WriteInt64LittleEndian(bytes, BitConverter.DoubleToInt64Bits(value));

		return Concat([0x1F], bytes);
	}

	/// <summary>A <c>PtgStr</c> in BIFF12's layout: a 2-byte count of characters, then UTF-16.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The token.</returns>
	public static byte[] String(string text) => Concat([0x17], UInt16(text.Length), Encoding.Unicode.GetBytes(text));
}

/// <summary>
/// Builds <c>.xlsb</c> packages of BIFF12 parts for tests: the content types (the workbook's binary type by a
/// <c>Default</c> for <c>bin</c>, as Excel writes them), the package's relationships, the workbook part and its
/// relationships (each sheet's, then the styles' and the shared strings'), and a part per sheet of its kind's folder.
/// </summary>
internal static class XlsbPackage
{
	/// <summary>The relationship types of the sheets' kinds Excel writes in an <c>.xlsb</c>.</summary>
	private static readonly Dictionary<string, (string Type, string Folder)> Kinds = new()
	{
		["worksheet"] = (TestPackage.RelationshipType("worksheet"), "worksheets"),
		["chartsheet"] = (TestPackage.RelationshipType("chartsheet"), "chartsheets"),
		["dialogsheet"] = (TestPackage.RelationshipType("dialogsheet"), "dialogsheets"),
		["xlMacrosheet"] = ("http://schemas.microsoft.com/office/2006/relationships/xlMacrosheet", "macrosheets"),
		["xlIntlMacrosheet"] = ("http://schemas.microsoft.com/office/2006/relationships/xlIntlMacrosheet", "macrosheets"),
	};

	/// <summary>
	/// A package of a workbook part and its sheets: each kind's relationship <c>rId1</c>, <c>rId2</c>, ... and an empty part
	/// in its folder; then the styles and shared strings parts, when given, after them.
	/// </summary>
	/// <param name="workbook">The workbook part's records.</param>
	/// <param name="styles">The styles part's records, or <see langword="null"/> for none.</param>
	/// <param name="strings">The shared strings part's records, or <see langword="null"/> for none.</param>
	/// <param name="kinds">Each sheet's kind: worksheet, chartsheet, dialogsheet, xlMacrosheet or xlIntlMacrosheet.</param>
	/// <returns>The package.</returns>
	public static TestPackage Create(byte[] workbook, byte[]? styles, byte[]? strings, params string[] kinds)
	{
		var package = new TestPackage();
		var relationships = new StringBuilder();
		for (var i = 0; i < kinds.Length; i++)
		{
			var (type, folder) = Kinds[kinds[i]];
			relationships.Append($"<Relationship Id=\"rId{i + 1}\" Type=\"{type}\" Target=\"{folder}/sheet{i + 1}.bin\"/>");
			package.Set($"xl/{folder}/sheet{i + 1}.bin", Array.Empty<byte>());
		}

		var next = kinds.Length + 1;
		if (styles is not null)
		{
			relationships.Append($"<Relationship Id=\"rId{next++}\" Type=\"{TestPackage.RelationshipType("styles")}\" Target=\"styles.bin\"/>");
			package.Set("xl/styles.bin", styles);
		}

		if (strings is not null)
		{
			relationships.Append($"<Relationship Id=\"rId{next}\" Type=\"{TestPackage.RelationshipType("sharedStrings")}\" Target=\"sharedStrings.bin\"/>");
			package.Set("xl/sharedStrings.bin", strings);
		}

		package.Set(
			"[Content_Types].xml",
			TestPackage.Declaration + $"<Types xmlns=\"{TestPackage.ContentTypesNamespace}\">" +
			$"<Default Extension=\"bin\" ContentType=\"{ContentTypes.BinaryWorkbook}\"/>" +
			"<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>" +
			"<Default Extension=\"xml\" ContentType=\"application/xml\"/></Types>");
		package.Set(
			"_rels/.rels",
			TestPackage.Declaration + $"<Relationships xmlns=\"{TestPackage.PackageRelationshipsNamespace}\">" +
			$"<Relationship Id=\"rId1\" Type=\"{TestPackage.RelationshipType("officeDocument")}\" Target=\"xl/workbook.bin\"/></Relationships>");
		package.Set("xl/workbook.bin", workbook);
		package.Set("xl/_rels/workbook.bin.rels", TestPackage.Declaration + $"<Relationships xmlns=\"{TestPackage.PackageRelationshipsNamespace}\">{relationships}</Relationships>");

		return package;
	}

	/// <summary>
	/// A workbook part's records: <c>BrtBeginBook</c>, <c>BrtWbProp</c>, the sheets, the externals (the supporting links, then
	/// the extern sheets), the names, <c>BrtEndBook</c>.
	/// </summary>
	/// <param name="sheets">Each sheet's <c>BrtBundleSh</c> body.</param>
	/// <param name="externs">The extern sheets, or <see langword="null"/> for no externals.</param>
	/// <param name="names">Each name's <c>BrtName</c> body.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	/// <param name="books">The supporting links' records, in order (<see cref="BiffBuilder.Book"/> and the like); <c>BrtSupSelf</c> alone by default.</param>
	/// <returns>The records.</returns>
	public static byte[] Workbook(
		IEnumerable<byte[]> sheets, (int Book, int First, int Last)[]? externs = null, IEnumerable<byte[]>? names = null, bool date1904 = false, IEnumerable<byte[]>? books = null)
	{
		var builder = new BiffBuilder().Record(Biff12Type.BeginBook).Record(Biff12Type.WorkbookProperties, BiffBuilder.WorkbookProperties(date1904)).Record(Brt.BeginBundleShs);
		foreach (var sheet in sheets)
		{
			builder.Record(Biff12Type.BundleSheet, sheet);
		}

		builder.Record(Brt.EndBundleShs);
		if (externs is not null)
		{
			builder.Record(Brt.BeginExternals);
			foreach (var book in books ?? [BiffBuilder.Book(Biff12Type.SelfBook)])
			{
				builder.Raw(book);
			}

			builder.Record(Biff12Type.ExternSheet, BiffBuilder.ExternSheets(externs)).Record(Brt.EndExternals);
		}

		foreach (var name in names ?? [])
		{
			builder.Record(Biff12Type.Name, name);
		}

		return builder.Record(Biff12Type.EndBook).ToArray();
	}

	/// <summary>A styles part's records: <c>BrtBeginStyleSheet</c>, the formats, a cell style format, the cell formats, the end.</summary>
	/// <param name="formats">The custom number formats, in order.</param>
	/// <param name="cellFormats">Each cell format's number format id, in order.</param>
	/// <returns>The records.</returns>
	public static byte[] Styles(IEnumerable<(int Id, string Code)> formats, params int[] cellFormats)
	{
		var builder = new BiffBuilder().Record(Biff12Type.BeginStyleSheet).Record(Brt.BeginFmts, BiffBuilder.Int32(formats.Count()));
		foreach (var (id, code) in formats)
		{
			builder.Record(Biff12Type.NumberFormat, BiffBuilder.NumberFormat(id, code));
		}

		builder.Record(Brt.EndFmts).Record(Brt.BeginCellStyleXFs, BiffBuilder.Int32(1)).Record(Biff12Type.CellFormat, BiffBuilder.CellFormat(0, 0xFFFF)).Record(Brt.EndCellStyleXFs);
		builder.Record(Biff12Type.BeginCellFormats, BiffBuilder.Int32(cellFormats.Length));
		foreach (var id in cellFormats)
		{
			builder.Record(Biff12Type.CellFormat, BiffBuilder.CellFormat(id));
		}

		return builder.Record(Biff12Type.EndCellFormats).Record(Brt.EndStyleSheet).ToArray();
	}

	/// <summary>A shared strings part's records: <c>BrtBeginSst</c> with its counts, a <c>BrtSSTItem</c> a string, <c>BrtEndSst</c>.</summary>
	/// <param name="strings">The strings.</param>
	/// <returns>The records.</returns>
	public static byte[] Strings(params string[] strings)
	{
		var builder = new BiffBuilder().Record(Biff12Type.BeginStrings, BiffBuilder.BeginStrings(strings.Length, strings.Length));
		foreach (var text in strings)
		{
			builder.Record(Biff12Type.SharedString, BiffBuilder.StringItem(text));
		}

		return builder.Record(Brt.EndSst).ToArray();
	}

	/// <summary>
	/// A workbook of one worksheet, <c>Data</c>, whose part holds a sheet's records (<see cref="XlsbSheets"/>), with a styles
	/// and a shared strings part when given, and names and extern sheets when given.
	/// </summary>
	/// <param name="sheet">The worksheet's records.</param>
	/// <param name="strings">The shared strings part's records, or <see langword="null"/> for none.</param>
	/// <param name="styles">The styles part's records, or <see langword="null"/> for none.</param>
	/// <param name="names">Each name's <c>BrtName</c> body, or <see langword="null"/> for none.</param>
	/// <param name="externs">The extern sheets, through a <c>BrtSupSelf</c>, or <see langword="null"/> for no externals.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	/// <returns>The package.</returns>
	public static TestPackage Sheet(
		byte[] sheet, byte[]? strings = null, byte[]? styles = null, IEnumerable<byte[]>? names = null, (int Book, int First, int Last)[]? externs = null, bool date1904 = false) =>
		Create(Workbook([BiffBuilder.BundleSheet(0, "rId1", "Data")], externs, names, date1904), styles, strings, "worksheet").Set("xl/worksheets/sheet1.bin", sheet);

	/// <summary>Adds a table part to a worksheet, as Excel does: <c>xl/tables/tableN.bin</c>, numbered across the package, and a <c>table</c> relationship from the sheet.</summary>
	/// <param name="package">The package.</param>
	/// <param name="sheetPart">The worksheet's part, such as <c>xl/worksheets/sheet1.bin</c>.</param>
	/// <param name="table">The table part's records (<see cref="XlsbSheets.Table"/>).</param>
	/// <returns>The package.</returns>
	public static TestPackage WithTable(this TestPackage package, string sheetPart, byte[] table)
	{
		var number = package.Names.Count(n => n.StartsWith("xl/tables/", StringComparison.Ordinal)) + 1;

		return package.Set($"xl/tables/table{number}.bin", table).Relate(sheetPart, TestPackage.RelationshipType("table"), $"../tables/table{number}.bin");
	}

	/// <summary>
	/// A workbook of BIFF12 parts whose worksheet, <c>Data</c>, has <c>A1:B2</c> with their references as text, its main
	/// part's type given as <c>BinaryPackages</c> gives an XML part's: <c>Default</c> for <c>bin</c>, as Excel writes it; an
	/// <c>Override</c>; <c>Untyped</c>; <c>NoContentTypes</c>; or <c>UpperCase</c>, without them and the main part named
	/// <c>xl/Workbook.BIN</c>.
	/// </summary>
	/// <param name="shape">The shape.</param>
	/// <returns>The package.</returns>
	public static TestPackage Shaped(string shape)
	{
		var package = Sheet(XlsbSheets.Of(Spec.Rows(Spec.Row(1, "AB"), Spec.Row(2, "AB"))));
		var typed = $"<Default Extension=\"bin\" ContentType=\"{ContentTypes.BinaryWorkbook}\"/>";

		return shape switch
		{
			"Default" => package,
			"Override" => package.Replace("[Content_Types].xml", typed, $"<Override PartName=\"/xl/workbook.bin\" ContentType=\"{ContentTypes.BinaryWorkbook}\"/>"),
			"Untyped" => package.Replace("[Content_Types].xml", typed, ""),
			"NoContentTypes" => package.Remove("[Content_Types].xml"),
			"UpperCase" => package.Remove("[Content_Types].xml").Rename("xl/workbook.bin", "xl/Workbook.BIN").Rename("xl/_rels/workbook.bin.rels", "xl/_rels/Workbook.BIN.rels")
				.Replace("_rels/.rels", "Target=\"xl/workbook.bin\"", "Target=\"xl/Workbook.BIN\""),
			_ => throw new ArgumentOutOfRangeException(nameof(shape), shape, "Not a shape."),
		};
	}

	/// <summary>Opens a package's workbook as an <c>.xlsb</c>'s source, as the open's dispatch does since step 11.</summary>
	/// <param name="package">The package.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="options">The open's options, or <see langword="null"/> for the defaults.</param>
	/// <param name="windowSize">The size the parts' records' windows start at: their default, or small, so that small parts refill.</param>
	/// <returns>The source, which owns the package's archive.</returns>
	public static Task<XlsbSource> OpenAsync(TestPackage package, bool async, ExcelReaderOptions? options = null, int windowSize = Biff12Records.DefaultSize) =>
		OpenAsync(package.ToStream(), async, options, windowSize);

	/// <summary>Opens a workbook's stream as an <c>.xlsb</c>'s source.</summary>
	/// <param name="stream">The package's bytes.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="options">The open's options, or <see langword="null"/> for the defaults.</param>
	/// <param name="windowSize">The size the parts' records' windows start at: their default, or small, so that small parts refill.</param>
	/// <returns>The source, which owns the package's archive.</returns>
	public static async Task<XlsbSource> OpenAsync(Stream stream, bool async, ExcelReaderOptions? options = null, int windowSize = Biff12Records.DefaultSize)
	{
		var settings = options ?? ExcelReaderOptions.Default;
		var archive = await Package.Packages.Run(async, a => PackageArchive.OpenAsync(stream, false, settings.Limits, a, CancellationToken.None));
		try
		{
			var main = await Package.Packages.Run(async, a => WorkbookPart.FindMainAsync(archive, settings.Limits, a, CancellationToken.None));
			Assert.Equal(ExcelFileFormat.Xlsb, main.Format);

			return await Package.Packages.Run(async, a => XlsbSource.LoadAsync(archive, main, settings, a, CancellationToken.None, windowSize));
		}
		catch
		{
			archive.Dispose();

			throw;
		}
	}

	/// <summary>Opens a corpus file as an <c>.xlsb</c>'s source.</summary>
	/// <param name="file">The file, relative to the corpus folder, such as <c>excel/binary.xlsb</c>.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="options">The open's options, or <see langword="null"/> for the defaults.</param>
	/// <returns>The source.</returns>
	public static Task<XlsbSource> OpenFileAsync(string file, bool async, ExcelReaderOptions? options = null) =>
		OpenAsync(new MemoryStream(File.ReadAllBytes(Corpus.CorpusFiles.PathOf(file))), async, options);
}
