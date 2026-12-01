using System.Buffers.Binary;
using CsvHelper.Excel.Tests.Compound;
using CsvHelper.Excel.Tests.Package;
using static CsvHelper.Excel.Tests.Biff.BiffBuilder;

namespace CsvHelper.Excel.Tests.Biff;

/// <summary>
/// <see cref="BiffBuilder"/>'s BIFF8 half (Phase 10's step 12, recommendation 30): records with their 4-byte headers, the
/// bodies of the globals' records (<c>BOF</c>, <c>BoundSheet8</c>, <c>Format</c>, <c>XF</c>, <c>SupBook</c>,
/// <c>ExternSheet</c>, <c>ExternName</c>, <c>Lbl</c>, the <c>SST</c> split into <c>Continue</c>s), a name's tokens in BIFF8's
/// layout, and a whole <c>Workbook</c> stream of globals and sheets' substreams (<see cref="Stream(XlsGlobals, byte[][])"/>),
/// in a compound file as Excel saves one (<see cref="Compound"/>).
/// </summary>
internal static class XlsBook
{
	/// <summary>The type of a BIFF8 <c>BOF</c>'s substream: the globals.</summary>
	public const int Globals = 0x0005;

	/// <summary>The type of a BIFF8 <c>BOF</c>'s substream: a worksheet or a dialog sheet.</summary>
	public const int Worksheet = 0x0010;

	/// <summary>The type of a BIFF8 <c>BOF</c>'s substream: a chart.</summary>
	public const int Chart = 0x0020;

	/// <summary>The type of a BIFF8 <c>BOF</c>'s substream: a macro sheet.</summary>
	public const int Macro = 0x0040;

	/// <summary>The most bytes Excel writes in a record's body, past which it writes <c>Continue</c>s.</summary>
	public const int MaxExcelBody = 8224;

	/// <summary>The <c>CodePage</c> record (0x0042), of which the reader reads nothing: Excel's 1200, UTF-16.</summary>
	public const int CodePage = 0x0042;

	/// <summary>The <c>ExtSST</c> record (0x00FF), after the <c>SST</c>, which the reader doesn't read.</summary>
	public const int ExtSst = 0x00FF;

	/// <summary>Writes a BIFF8 record: its type and size, 2 bytes each, then its body.</summary>
	/// <param name="builder">The builder.</param>
	/// <param name="type">The type.</param>
	/// <param name="body">The body: at most 65,535 bytes.</param>
	/// <returns>The builder.</returns>
	/// <exception cref="ArgumentException">The body is longer than a record's size can say.</exception>
	public static BiffBuilder Record8(this BiffBuilder builder, int type, params byte[] body)
	{
		if (body.Length > ushort.MaxValue)
		{
			throw new ArgumentException($"A BIFF8 record's body is at most 65,535 bytes; this one has {body.Length}.", nameof(body));
		}

		return builder.Raw(Concat(UInt16(type), UInt16(body.Length), body));
	}

	/// <summary>A BIFF8 record's bytes: its header and body.</summary>
	/// <param name="type">The type.</param>
	/// <param name="body">The body.</param>
	/// <returns>The bytes.</returns>
	public static byte[] Record(int type, params byte[] body) => new BiffBuilder().Record8(type, body).ToArray();

	/// <summary>A BIFF8 <c>BOF</c>'s body: version <c>0x0600</c>, the substream's type, Excel's build and year, and its file history flags.</summary>
	/// <param name="type">The substream's type: <see cref="Globals"/>, <see cref="Worksheet"/>, <see cref="Chart"/> or <see cref="Macro"/>.</param>
	/// <param name="version">The version: <c>0x0600</c>, BIFF8's, by default.</param>
	/// <returns>The body.</returns>
	public static byte[] Bof(int type, int version = 0x0600) => Concat(UInt16(version), UInt16(type), UInt16(20314), UInt16(1997), UInt32(0x000100C1), UInt32(0x00000606));

	/// <summary>A <c>ShortXLUnicodeString</c>: a 1-byte count, the flags, then Latin-1 characters when every one fits, else UTF-16.</summary>
	/// <param name="text">The text: at most 255 characters.</param>
	/// <param name="utf16">Whether to write UTF-16 whatever the characters; by default only when one is past Latin-1.</param>
	/// <returns>The bytes.</returns>
	public static byte[] ShortString(string text, bool? utf16 = null) => Concat([(byte)text.Length], Characters(text, utf16));

	/// <summary>An <c>XLUnicodeString</c>: a 2-byte count, the flags, then the characters, as <see cref="ShortString"/> writes them.</summary>
	/// <param name="text">The text.</param>
	/// <param name="utf16">Whether to write UTF-16 whatever the characters; by default only when one is past Latin-1.</param>
	/// <returns>The bytes.</returns>
	public static byte[] UnicodeString(string text, bool? utf16 = null) => Concat(UInt16(text.Length), Characters(text, utf16));

	/// <summary>A string's flags byte and characters: Latin-1 (flags 0) when every character fits and UTF-16 isn't asked for, else UTF-16 (flags 1).</summary>
	/// <param name="text">The text.</param>
	/// <param name="utf16">Whether to write UTF-16 whatever the characters; by default only when one is past Latin-1.</param>
	/// <returns>The bytes.</returns>
	public static byte[] Characters(string text, bool? utf16 = null)
	{
		var wide = utf16 ?? text.Any(c => c > 0xFF);

		return wide ? Concat([1], Utf16(text)) : Concat([0], Latin1(text));
	}

	/// <summary>Text as UTF-16 bytes, little-endian, each character as it is: a lone surrogate too, which an encoder would replace.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The bytes.</returns>
	public static byte[] Utf16(string text) => [.. text.SelectMany(c => UInt16(c))];

	/// <summary>Text as Latin-1 bytes: each character's low byte.</summary>
	/// <param name="text">The text, every character at most 0xFF.</param>
	/// <returns>The bytes.</returns>
	/// <exception cref="ArgumentException">A character is past Latin-1.</exception>
	public static byte[] Latin1(string text)
	{
		if (text.Any(c => c > 0xFF))
		{
			throw new ArgumentException("A character past Latin-1 can't be written as Latin-1.", nameof(text));
		}

		return [.. text.Select(c => (byte)c)];
	}

	/// <summary>A <c>BoundSheet8</c>'s body: its substream's offset, its state, its type and its name.</summary>
	/// <param name="offset">The substream's offset (<c>lbPlyPos</c>).</param>
	/// <param name="name">The name.</param>
	/// <param name="state">The state: 0 visible, 1 hidden, 2 very hidden.</param>
	/// <param name="type">The type (<c>dt</c>): 0 a worksheet or dialog sheet, 1 a macro sheet, 2 a chart, 6 a VBA module.</param>
	/// <returns>The body.</returns>
	public static byte[] BoundSheet(uint offset, string name, int state = 0, int type = 0) => Concat(UInt32(offset), [(byte)state, (byte)type], ShortString(name));

	/// <summary>A <c>Format</c>'s body: a number format's id and code.</summary>
	/// <param name="id">The id.</param>
	/// <param name="code">The code.</param>
	/// <returns>The body.</returns>
	public static byte[] Format(int id, string code) => Concat(UInt16(id), UnicodeString(code));

	/// <summary>An <c>XF</c>'s body of 20 bytes: a font, a number format, and the rest as Excel writes a cell's.</summary>
	/// <param name="numberFormat">The number format's id.</param>
	/// <param name="style">Whether it is a style's format (<c>fStyle</c>), not a cell's.</param>
	/// <returns>The body.</returns>
	public static byte[] Xf(int numberFormat, bool style = false) => Concat(UInt16(0), UInt16(numberFormat), UInt16(style ? 0xFFF5 : 0x0001), new byte[14]);

	/// <summary>A <c>SupBook</c>'s body of the workbook itself: its sheets' count and the code 0x0401.</summary>
	/// <param name="sheets">The workbook's sheets.</param>
	/// <returns>The body.</returns>
	public static byte[] SelfBook(int sheets) => Concat(UInt16(sheets), UInt16(0x0401));

	/// <summary>A <c>SupBook</c>'s body of the add-ins: a sheet count of 1 and the code 0x3A01.</summary>
	/// <returns>The body.</returns>
	public static byte[] AddInBook() => Concat(UInt16(1), UInt16(0x3A01));

	/// <summary>A <c>SupBook</c>'s body of another workbook: its sheets' count, its path, and its sheets' names.</summary>
	/// <param name="path">The path (<c>virtPath</c>).</param>
	/// <param name="sheets">The sheets' names.</param>
	/// <returns>The body.</returns>
	public static byte[] ExternalBook(string path, params string[] sheets) => Concat([UInt16(sheets.Length), UInt16(path.Length), Characters(path), .. sheets.Select(s => UnicodeString(s))]);

	/// <summary>An <c>ExternName</c>'s body of an add-in's function: its flags, 4 reserved bytes, its name, and an empty formula.</summary>
	/// <param name="name">The function's name.</param>
	/// <returns>The body.</returns>
	public static byte[] ExternName(string name) => Concat(UInt16(0), new byte[4], ShortString(name), UInt16(2), [0x1C, 0x17]);

	/// <summary>An <c>ExternSheet</c>'s body: a count of extern sheets, and each one's book, first and last sheet (2 bytes each).</summary>
	/// <param name="sheets">The extern sheets.</param>
	/// <returns>The body.</returns>
	public static byte[] ExternSheets(params (int Book, int First, int Last)[] sheets) =>
		Concat([UInt16(sheets.Length), .. sheets.Select(s => Concat(UInt16(s.Book), UInt16(s.First), UInt16(s.Last)))]);

	/// <summary>A <c>Lbl</c>'s body: flags, a shortcut key, the name's length, the formula's, a scope, the name, the formula and its extra data.</summary>
	/// <param name="flags">The flags: hidden is bit 0, built-in bit 5.</param>
	/// <param name="scope">The scope (<c>itab</c>): a sheet's index from 1 among the <c>BoundSheet8</c>s, or 0 for the workbook's.</param>
	/// <param name="name">The name: a built-in's one-character code.</param>
	/// <param name="tokens">The formula's tokens.</param>
	/// <param name="extra">The formula's extra data, or <see langword="null"/> for none.</param>
	/// <returns>The body.</returns>
	public static byte[] Name(int flags, int scope, string name, byte[] tokens, byte[]? extra = null) =>
		Concat(UInt16(flags), [0, (byte)name.Length], UInt16(tokens.Length), UInt16(0), UInt16(scope), new byte[4], Characters(name), tokens, extra ?? []);

	/// <summary>A built-in name's code as its name, such as 6 for <c>Print_Area</c>.</summary>
	/// <param name="code">The code.</param>
	/// <returns>The one-character name.</returns>
	public static string BuiltIn(int code) => ((char)code).ToString();

	/// <summary>A <c>PtgRef3d</c> in BIFF8's layout, of the reference class (0x3A): <c>ixti</c>, the row, the column word.</summary>
	/// <param name="ixti">The extern sheet.</param>
	/// <param name="row">The row's index.</param>
	/// <param name="columnWord">The column word (<see cref="BiffBuilder.ColumnWord"/>).</param>
	/// <returns>The token.</returns>
	public static byte[] Ref3d(int ixti, int row, int columnWord) => Concat([0x3A], UInt16(ixti), UInt16(row), UInt16(columnWord));

	/// <summary>A <c>PtgArea3d</c> in BIFF8's layout, of the reference class (0x3B): <c>ixti</c>, the rows, the column words.</summary>
	/// <param name="ixti">The extern sheet.</param>
	/// <param name="firstRow">The first row's index.</param>
	/// <param name="lastRow">The last row's index.</param>
	/// <param name="firstColumnWord">The first column word.</param>
	/// <param name="lastColumnWord">The last column word.</param>
	/// <returns>The token.</returns>
	public static byte[] Area3d(int ixti, int firstRow, int lastRow, int firstColumnWord, int lastColumnWord) =>
		Concat([0x3B], UInt16(ixti), UInt16(firstRow), UInt16(lastRow), UInt16(firstColumnWord), UInt16(lastColumnWord));

	/// <summary>A <c>PtgStr</c> in BIFF8's layout: a 1-byte count, the flags, the characters.</summary>
	/// <param name="text">The text: at most 255 characters.</param>
	/// <param name="utf16">Whether to write UTF-16 whatever the characters.</param>
	/// <returns>The token.</returns>
	public static byte[] String(string text, bool? utf16 = null) => Concat([0x17], ShortString(text, utf16));

	/// <summary>
	/// A record whose body runs on into <c>Continue</c>s, as Excel splits a record past its most bytes: the body cut at
	/// the places given, each piece after the first its own <c>Continue</c>.
	/// </summary>
	/// <param name="type">The first record's type.</param>
	/// <param name="body">The whole body.</param>
	/// <param name="cuts">The places in the body where a <c>Continue</c> starts, in order.</param>
	/// <returns>The records' bytes.</returns>
	public static byte[] Continued(int type, byte[] body, params int[] cuts)
	{
		var builder = new BiffBuilder();
		var from = 0;
		var first = true;
		foreach (var cut in cuts.Append(body.Length))
		{
			builder.Record8(first ? type : Biff8Type.Continue, body.AsSpan(from, cut - from).ToArray());
			first = false;
			from = cut;
		}

		return builder.ToArray();
	}

	/// <summary>
	/// The shared strings as Excel writes them: an <c>SST</c> with its counts, then each string (<c>XLUnicodeRichExtendedString</c>:
	/// its count, its flags, its runs' and phonetic bytes' counts when it has them, its characters, its runs, its phonetic
	/// data), cut into <c>Continue</c>s of at most <paramref name="maxBody"/> bytes; a string's characters cut between two
	/// records go on after a flags byte, the other fields with none.
	/// </summary>
	/// <param name="strings">The strings, each with its rich text runs and phonetic bytes, and whether it is written as UTF-16.</param>
	/// <param name="maxBody">The most bytes of a record's body.</param>
	/// <param name="unique">The strings the SST says it has (<c>cstUnique</c>); by default as many as are given.</param>
	/// <param name="total">The cells the SST says use them (<c>cstTotal</c>); by default as many as are given.</param>
	/// <returns>The records' bytes.</returns>
	public static byte[] SharedStrings(IReadOnlyList<SstString> strings, int maxBody = MaxExcelBody, int? unique = null, int? total = null)
	{
		var records = new List<List<byte>> { new(Concat(Int32(total ?? strings.Count), Int32(unique ?? strings.Count))) };
		void Put(byte[] bytes)
		{
			foreach (var b in bytes)
			{
				if (records[records.Count - 1].Count == maxBody)
				{
					records.Add([]);
				}

				records[records.Count - 1].Add(b);
			}
		}

		foreach (var text in strings)
		{
			var wide = text.Utf16 ?? text.Text.Any(c => c > 0xFF);
			var flags = (byte)((wide ? 1 : 0) | (text.Runs > 0 ? 0x08 : 0) | (text.Phonetic > 0 ? 0x04 : 0));
			Put(UInt16(text.Text.Length));
			Put([flags]);
			if (text.Runs > 0)
			{
				Put(UInt16(text.Runs));
			}

			if (text.Phonetic > 0)
			{
				Put(Int32(text.Phonetic));
			}

			// The characters, a flags byte again at each record's start while some are left.
			foreach (var c in text.Text)
			{
				var size = wide ? 2 : 1;
				if (records[records.Count - 1].Count + size > maxBody)
				{
					records.Add([(byte)(wide ? 1 : 0)]);
				}

				records[records.Count - 1].AddRange(wide ? UInt16(c) : [(byte)c]);
			}

			Put(text.RunBytes ?? new byte[4 * text.Runs]);
			Put(Enumerable.Range(0, text.Phonetic).Select(i => (byte)(i * 7)).ToArray());
		}

		var builder = new BiffBuilder();
		for (var i = 0; i < records.Count; i++)
		{
			builder.Record8(i == 0 ? Biff8Type.SharedStrings : Biff8Type.Continue, [.. records[i]]);
		}

		return builder.ToArray();
	}

	/// <summary>
	/// A <c>Workbook</c> stream: the globals (<c>BOF</c>, <c>FilePass</c> when asked, <c>CodePage</c>, <c>Date1904</c>, the
	/// formats, the <c>XF</c>s, the sheets' <c>BoundSheet8</c>s, the externals, the names, the shared strings, <c>EOF</c>), then
	/// each sheet's substream, at the offset its <c>BoundSheet8</c> gives.
	/// </summary>
	/// <param name="globals">What the globals hold.</param>
	/// <param name="substreams">Each sheet's substream, from its <c>BOF</c> to its <c>EOF</c>; a VBA module's may be empty.</param>
	/// <returns>The stream's bytes.</returns>
	/// <exception cref="ArgumentException">The substreams aren't one a sheet.</exception>
	public static byte[] Stream(XlsGlobals globals, params byte[][] substreams)
	{
		if (globals.Sheets.Count != substreams.Length)
		{
			throw new ArgumentException($"The globals have {globals.Sheets.Count} sheets, and {substreams.Length} substreams are given.", nameof(substreams));
		}

		byte[] Build(uint[] offsets)
		{
			var builder = new BiffBuilder().Record8(Biff8Type.BeginOfFile, Bof(Globals));
			if (globals.WriteProtectFirst == true)
			{
				builder.Record8(Biff8Type.WriteProtect);
			}

			if (globals.FilePass is { } filePass)
			{
				builder.Record8(Biff8Type.FilePass, filePass);
			}

			if (globals.WriteProtectFirst == false)
			{
				builder.Record8(Biff8Type.WriteProtect);
			}

			builder.Record8(CodePage, UInt16(1200)).Record8(Biff8Type.Date1904, UInt16(globals.Date1904 ? 1 : 0));
			foreach (var (id, code) in globals.Formats)
			{
				builder.Record8(Biff8Type.NumberFormat, Format(id, code));
			}

			foreach (var xf in globals.CellFormats)
			{
				builder.Record8(Biff8Type.CellFormat, Xf(xf));
			}

			for (var i = 0; i < globals.Sheets.Count; i++)
			{
				var (name, state, type) = globals.Sheets[i];
				builder.Record8(Biff8Type.BoundSheet, BoundSheet(offsets[i], name, state, type));
			}

			builder.Raw(globals.Externals ?? []);
			foreach (var name in globals.Names)
			{
				builder.Record8(Biff8Type.Name, name);
			}

			if (globals.Strings is { } strings)
			{
				builder.Raw(strings).Record8(ExtSst, UInt16(8));
			}

			return builder.Record8(Biff8Type.EndOfFile).ToArray();
		}

		var head = Build(new uint[globals.Sheets.Count]);
		var offsets = new uint[substreams.Length];
		var at = (uint)head.Length;
		for (var i = 0; i < substreams.Length; i++)
		{
			offsets[i] = at;
			at += (uint)substreams[i].Length;
		}

		return Concat([Build(offsets), .. substreams]);
	}

	/// <summary>A sheet's substream of records between its <c>BOF</c> and its <c>EOF</c>.</summary>
	/// <param name="type">The substream's type: <see cref="Worksheet"/>, <see cref="Chart"/> or <see cref="Macro"/>.</param>
	/// <param name="records">The records between, each with its header.</param>
	/// <returns>The substream's bytes.</returns>
	public static byte[] Substream(int type, params byte[][] records) =>
		Concat([Record(Biff8Type.BeginOfFile, Bof(type)), .. records, Record(Biff8Type.EndOfFile)]);

	/// <summary>A worksheet's substream without cells: its <c>BOF</c>, a <c>WsBool</c> (a dialog sheet's when asked), its window and its <c>EOF</c>.</summary>
	/// <param name="dialog">Whether its <c>WsBool</c> says it is a dialog sheet (<c>fDialog</c>).</param>
	/// <returns>The substream's bytes.</returns>
	public static byte[] EmptySheet(bool dialog = false) =>
		Substream(Worksheet, Record(Biff8Type.SheetFlags, UInt16(dialog ? 0x04D1 : 0x04C1)), Record(Biff8Type.Window2, new byte[18]));

	/// <summary>A compound file of a <c>Workbook</c> stream, and the property sets Excel writes beside it.</summary>
	/// <param name="workbook">The stream.</param>
	/// <returns>The file's bytes.</returns>
	public static byte[] Compound(byte[] workbook) =>
		new TestCompoundFile().Add("Workbook", workbook).Add(Compounds.SummaryInformation, new byte[4096]).Add(Compounds.DocumentSummaryInformation, new byte[4096]).ToArray();

	/// <summary>Opens a compound file's workbook as an <c>.xls</c>'s source, unwired from the open's dispatch until step 13.</summary>
	/// <param name="file">The compound file's bytes.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="options">The open's options, or <see langword="null"/> for the defaults.</param>
	/// <param name="windowSize">The size the records' windows start at: their default, or small, so that small streams refill.</param>
	/// <param name="decryptors">Makes a decryptor for each stream's records, or <see langword="null"/>.</param>
	/// <param name="keys">What the decryptors share, which the source owns from its load (<see cref="XlsSource.LoadAsync"/>), or <see langword="null"/>.</param>
	/// <returns>The source, which owns the compound file.</returns>
	public static async Task<XlsSource> OpenAsync(
		byte[] file, bool async, ExcelReaderOptions? options = null, int windowSize = Biff8Records.DefaultSize, Func<IBiff8Decryptor>? decryptors = null,
		IDisposable? keys = null)
	{
		var settings = options ?? ExcelReaderOptions.Default;
		var compound = await Compounds.OpenAsync(file, async, settings.Limits);
		try
		{
			Assert.True(compound.TryFindStream(CompoundFile.RootId, "Workbook", out var stream));

			return await Packages.Run(async, a => XlsSource.LoadAsync(compound, stream, settings, a, CancellationToken.None, windowSize, decryptors, keys));
		}
		catch
		{
			compound.Dispose();

			throw;
		}
	}

	/// <summary>Opens a corpus file as an <c>.xls</c>'s source.</summary>
	/// <param name="file">The file, relative to the corpus folder, such as <c>excel/legacy.xls</c>.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="options">The open's options, or <see langword="null"/> for the defaults.</param>
	/// <param name="windowSize">The size the records' windows start at.</param>
	/// <returns>The source.</returns>
	public static Task<XlsSource> OpenFileAsync(string file, bool async, ExcelReaderOptions? options = null, int windowSize = Biff8Records.DefaultSize) =>
		OpenAsync(File.ReadAllBytes(Corpus.CorpusFiles.PathOf(file)), async, options, windowSize);

	/// <summary>Reads a corpus file's <c>Workbook</c> stream whole.</summary>
	/// <param name="file">The file, relative to the corpus folder.</param>
	/// <returns>The stream's bytes.</returns>
	public static async Task<byte[]> WorkbookStreamAsync(string file)
	{
		using var compound = await Compounds.OpenAsync(File.ReadAllBytes(Corpus.CorpusFiles.PathOf(file)), false);

		return await Compounds.ReadAsync(compound, "Workbook", false);
	}

	/// <summary>Each record of a <c>Workbook</c> stream, read as a BIFF8 dumper reads it: its offset, its type and its body.</summary>
	/// <param name="stream">The stream's bytes.</param>
	/// <returns>The records, in order, up to the last whole one.</returns>
	public static IEnumerable<(int Offset, int Type, byte[] Body)> Records(byte[] stream)
	{
		for (var at = 0; at + 4 <= stream.Length;)
		{
			var type = BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(at));
			var length = BinaryPrimitives.ReadUInt16LittleEndian(stream.AsSpan(at + 2));
			if (at + 4 + length > stream.Length)
			{
				yield break;
			}

			yield return (at, type, stream.AsSpan(at + 4, length).ToArray());
			at += 4 + length;
		}
	}
}

/// <summary>A string of the shared strings as <see cref="XlsBook.SharedStrings"/> writes it.</summary>
/// <param name="Text">Its text.</param>
/// <param name="Runs">Its rich text runs, 4 bytes each.</param>
/// <param name="Phonetic">Its phonetic data's bytes.</param>
/// <param name="Utf16">Whether its characters are UTF-16 whatever they are; by default only when one is past Latin-1.</param>
/// <param name="RunBytes">Its runs' bytes (<c>FormatRun</c>s: a character's index and a font's, 2 bytes each), or <see langword="null"/> for zeros.</param>
internal sealed record SstString(string Text, int Runs = 0, int Phonetic = 0, bool? Utf16 = null, byte[]? RunBytes = null)
{
	/// <summary>Plain strings, each as Excel writes it.</summary>
	/// <param name="texts">The texts.</param>
	/// <returns>The strings.</returns>
	public static List<SstString> Of(params string[] texts) => [.. texts.Select(t => new SstString(t))];
}

/// <summary>What a <c>Workbook</c> stream's globals hold, for <see cref="XlsBook.Stream(XlsGlobals, byte[][])"/>.</summary>
/// <param name="Sheets">Each sheet's name, state and type (<c>dt</c>), in tab order.</param>
internal sealed record XlsGlobals(IReadOnlyList<(string Name, int State, int Type)> Sheets)
{
	/// <summary>Whether the workbook uses the 1904 date system.</summary>
	public bool Date1904 { get; init; }

	/// <summary>The number formats' codes, in order.</summary>
	public IReadOnlyList<(int Id, string Code)> Formats { get; init; } = [];

	/// <summary>Each <c>XF</c>'s number format, in order: by default the 16 of Excel's styles and one cell format, all General.</summary>
	public IReadOnlyList<int> CellFormats { get; init; } = [.. Enumerable.Repeat(0, 17)];

	/// <summary>The externals' records (<c>SupBook</c>s, <c>ExternName</c>s, <c>ExternSheet</c>), each with its header, or <see langword="null"/> for none.</summary>
	public byte[]? Externals { get; init; }

	/// <summary>Each name's <c>Lbl</c> body, in order.</summary>
	public IReadOnlyList<byte[]> Names { get; init; } = [];

	/// <summary>The shared strings' records (<see cref="XlsBook.SharedStrings"/>), or <see langword="null"/> for none.</summary>
	public byte[]? Strings { get; init; }

	/// <summary>A <c>FilePass</c>'s body to write right after the <c>BOF</c>, or <see langword="null"/> for none.</summary>
	public byte[]? FilePass { get; init; }

	/// <summary>
	/// Where a <c>WriteProtect</c> (a password to modify) goes: right after the <c>BOF</c>, before any <c>FilePass</c>
	/// (<see langword="true"/>, as [MS-XLS]'s grammar has it), right after the <c>FilePass</c> (<see langword="false"/>), or nowhere.
	/// </summary>
	public bool? WriteProtectFirst { get; init; }

	/// <summary>Globals of worksheets with these names, each visible.</summary>
	/// <param name="names">The names.</param>
	/// <returns>The globals.</returns>
	public static XlsGlobals Of(params string[] names) => new([.. names.Select(n => (n, 0, 0))]);
}
