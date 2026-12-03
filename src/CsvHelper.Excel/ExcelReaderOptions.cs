using System;
using System.Text;

namespace CsvHelper.Excel;

/// <summary>
/// How a workbook is read: which sheet a reader reads, the options of its <see cref="CsvReader"/>, and the size limits
/// that keep a hostile file (a zip bomb) from inflating without bound. Immutable: use <c>with</c> to change a copy.
/// </summary>
/// <remarks>
/// <para>
/// The options given to <see cref="ExcelWorkbook.Open(string, ExcelReaderOptions?)"/> belong to the workbook, and are
/// what <see cref="ExcelWorkbook.OpenReader(ExcelReaderOptions?)"/> uses when it is given none. Options given to
/// <c>OpenReader</c> replace the workbook's for that reader; they are not merged.
/// </para>
/// <para>
/// Each call checks the parts it reads against its own options' limits: <c>Open</c> reads the content types, the
/// relationships and the workbook part; the first <c>OpenReader</c> reads the styles and the shared strings, which the
/// workbook then keeps; and each reader streams its sheet.
/// </para>
/// </remarks>
public sealed record ExcelReaderOptions
{
	/// <summary>The default options: the first worksheet, <see cref="CsvReaderOptions.Default"/>, and the default limits.</summary>
	public static ExcelReaderOptions Default { get; } = new();

	/// <summary>
	/// The name of the sheet to read, matched ignoring case (as Excel keeps names unique); <see langword="null"/> to read
	/// <see cref="SheetIndex"/>, or else the first worksheet. A sheet that <c>OpenReader</c> is given wins over it.
	/// </summary>
	public string? Sheet { get; init; }

	/// <summary>
	/// The 0-based place in tab order (<see cref="ExcelWorkbook.Sheets"/>, chartsheets included) of the sheet to read;
	/// <see langword="null"/> to read <see cref="Sheet"/>, or else the first worksheet. Setting both is an error.
	/// </summary>
	public int? SheetIndex { get; init; }

	/// <summary>
	/// A block of cells to read, in Excel's A1 form: <c>B5:F200</c>, <c>B5</c>, whole columns <c>B:F</c> or whole rows
	/// <c>5:200</c>, with or without <c>$</c>, in either case. With a sheet's name in front, quoted as Excel quotes it
	/// (<c>Orders!B5:F200</c>, <c>'Q1 Orders'!B5:F200</c>), it chooses the sheet, and no sheet can be given with it;
	/// without one, it is a block of the sheet chosen as usual. <see langword="null"/> to read the whole sheet.
	/// </summary>
	/// <remarks>
	/// Field 0 is the block's first column, and cells outside its columns are no fields. Rows above it are skipped, and
	/// reading stops after its last row, so nothing of the sheet after it is inflated. The block's first record is the
	/// header when <see cref="CsvReaderOptions.HasHeader"/> is set, unless <see cref="HeaderRow"/> says where it is. At most
	/// one of <see cref="Range"/>, <see cref="Table"/> and <see cref="DefinedName"/> can be set.
	/// </remarks>
	public string? Range { get; init; }

	/// <summary>
	/// The name of an Excel table to read (<see cref="ExcelTable.Name"/>), matched ignoring case; it chooses the sheet, and no
	/// sheet can be given with it. <see langword="null"/> for none.
	/// </summary>
	/// <remarks>
	/// The reader reads the table's columns and its data rows: those below its header row and above its totals row. With
	/// <see cref="CsvReaderOptions.HasHeader"/>, its header record is the table's column names (<see cref="ExcelTable.Columns"/>),
	/// whether or not its header row shows; Excel keeps the header cells and the names alike. Without it, the reader reads
	/// the data rows alone.
	/// </remarks>
	public string? Table { get; init; }

	/// <summary>
	/// A defined name to read, whose block of cells (<see cref="ExcelDefinedName.Range"/>) it reads as <see cref="Range"/>
	/// does; it chooses the sheet, and no sheet can be given with it. <see langword="null"/> for none.
	/// </summary>
	/// <remarks>
	/// <c>Data</c> is the workbook's name <c>Data</c>, or else the one sheet's name <c>Data</c>; <c>Orders!Data</c> (quoted
	/// as Excel quotes the sheet's name) is that sheet's own. Excel's built-in names go without their <c>_xlnm.</c> prefix,
	/// such as <c>Orders!Print_Area</c>. Names are matched ignoring case, as Excel matches them. Where a name repeats in one
	/// scope (<c>_Builtin0</c>, as Excel's own <c>.xlsx</c> holds several; see <see cref="ExcelWorkbook.DefinedNames"/>), the
	/// first is read, and several of one sheet are that one sheet's.
	/// </remarks>
	public string? DefinedName { get; init; }

	/// <summary>
	/// Where the header row is, when it isn't the first row read: a row by its number (<see cref="ExcelHeaderRow.At"/>), or
	/// the first row, of the first rows read, that has every column a record type requires
	/// (<see cref="ExcelHeaderRow.Find{T}(int)"/>) or every one of some names
	/// (<see cref="ExcelHeaderRow.Find(System.Collections.Generic.IEnumerable{string}, int)"/>). <see langword="null"/> by
	/// default: the first record read is the header, and no column is clipped.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Rows above the header row are skipped, and the columns are clipped to the header's: from its first cell with a value
	/// to its last. So a report's title, logo and notes above its header, and notes beside its data, are not read, and
	/// field 0 is the header's first column. It works on the whole sheet, a <see cref="Range"/> or a
	/// <see cref="DefinedName"/>, after hidden rows and columns are skipped and merged cells filled when those options are
	/// set; a typed cell names its column as its text, as any header's does.
	/// </para>
	/// <para>
	/// Opening the reader reads the sheet's rows up to the header row with a scanner of its own, before the reader reads
	/// them again, so that a sheet without one fails there, with <see cref="System.Collections.Generic.KeyNotFoundException"/>
	/// naming the rows tried and the row that came closest. That read counts toward <see cref="MaxUncompressedSize"/>.
	/// It can't be set with <see cref="Table"/>, whose header is its column names, nor without
	/// <see cref="CsvReaderOptions.HasHeader"/>.
	/// </para>
	/// </remarks>
	public ExcelHeaderRow? HeaderRow { get; init; }

	/// <summary>
	/// Whether the rows Excel hides are skipped, so that the reader reads the rows Excel shows. <see langword="false"/> by
	/// default: hidden rows are read as any other, since hidden data is still data, and a filter hides rows too.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A row is hidden as Excel hides it: hidden by hand, by a filter or by a collapsed outline, or given a height of 0;
	/// and, in a sheet that hides the rows it doesn't list (as Excel writes a sheet whose rows are hidden from one row to
	/// the last), each row the file lacks. Excel also hides a row whose height is too small to show a pixel, which depends
	/// on the screen; only a height of 0 is hidden here.
	/// </para>
	/// <para>
	/// A hidden row is no record, and neither is a missing row that is hidden when
	/// <see cref="CsvReaderOptions.SkipEmptyLines"/> is off. A record's line is still its row, so record <c>n</c> is no
	/// longer row <c>n</c>.
	/// </para>
	/// </remarks>
	public bool SkipHiddenRows { get; init; }

	/// <summary>
	/// Whether the columns Excel hides are skipped, so that a record's fields are the columns Excel shows.
	/// <see langword="false"/> by default: hidden columns are read as any other.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A column is hidden as Excel hides it: hidden by hand or by a collapsed outline, or given a width of 0 (or none, which
	/// Excel reads as 0); and, in a sheet whose default width is 0 (as Excel writes a sheet whose columns are hidden from
	/// one column to the last), each column the file says nothing of. Excel also hides a column too narrow to show a pixel,
	/// which depends on the workbook's font; only a width of 0 is hidden here.
	/// </para>
	/// <para>
	/// A hidden column is no field: the fields are the shown columns of the sheet, or of the range, table or defined name
	/// read, in order, so field 2 is column <c>E</c> when <c>D</c> is hidden. Errors still name the cell. A table's header
	/// leaves out the names of its hidden columns.
	/// </para>
	/// </remarks>
	public bool SkipHiddenColumns { get; init; }

	/// <summary>
	/// Whether each cell of a merged range reads as the range's top-left cell, value and kind, as Excel shows the range.
	/// <see langword="false"/> by default: each cell reads what it stores, which for Excel's own files is nothing but in the
	/// top-left cell.
	/// </summary>
	/// <remarks>
	/// <para>
	/// A range's other cells read as its top-left cell whatever they store, as Excel shows them. The top-left cell fills
	/// the range's cells that are read wherever it is: above or left of the <see cref="Range"/>, <see cref="Table"/> or
	/// <see cref="DefinedName"/> read, or in a hidden row or column. A range whose top-left cell has no value fills with
	/// nothing. Rows the file leaves out of a range are records once they are filled, so a range merged down rows that only
	/// its first row stores fills each of them; a row hidden while <see cref="SkipHiddenRows"/> is set is still no record.
	/// </para>
	/// <para>
	/// The ranges (<c>mergeCells</c>) come after a sheet's rows, so opening a reader reads the sheet's part through once to
	/// find them, before the reader reads it again: the second inflate counts toward <see cref="MaxUncompressedSize"/>, the
	/// ranges toward <see cref="MaxPartSize"/>, and each filled cell its bytes toward <see cref="MaxUncompressedSize"/>.
	/// A sheet whose merged cells Excel couldn't open (ranges that overlap, or a reference that is no block of cells)
	/// throws <see cref="CsvFormatException"/> from opening the reader, as does XML that can't be read anywhere in the
	/// sheet.
	/// </para>
	/// </remarks>
	public bool FillMergedCells { get; init; }

	/// <summary>
	/// The options of the readers: <see cref="CsvReaderOptions.HasHeader"/>, <see cref="CsvReaderOptions.SkipEmptyLines"/>,
	/// trimming, null values, header matching, <see cref="CsvReaderOptions.OnRecordError"/> and the rest apply as for CSV.
	/// <see cref="CsvReaderOptions.FormatProvider"/>, <see cref="CsvReaderOptions.TrueValues"/> and
	/// <see cref="CsvReaderOptions.FalseValues"/> apply to text cells only: numbers and booleans are stored in invariant
	/// form. CSV's dialect (the separator, quotes, comments, fixed widths) is ignored, and so is
	/// <see cref="CsvReaderOptions.PoolStrings"/>, which <see cref="PoolStrings"/> sets.
	/// </summary>
	public CsvReaderOptions Csv { get; init; } = CsvReaderOptions.Default;

	/// <summary>
	/// Whether a column's repeated strings are one instance, so that records kept in memory hold one string for each
	/// repeated value of a column, not one for each cell. <see langword="true"/> by default, where a CSV reader's
	/// <see cref="CsvReaderOptions.PoolStrings"/> is <see langword="false"/>: measured on sheets, records read faster pooled,
	/// since their strings are made once and collected less often, and strings used and dropped about 1% to 2% slower. It
	/// sets the readers' <see cref="CsvReaderOptions.PoolStrings"/>, in place of <see cref="Csv"/>'s.
	/// </summary>
	/// <remarks>
	/// A read of text (<see cref="CsvReader.GetString(int)"/>, the string members of records, <see cref="CsvDataReader"/>)
	/// may return the same instance for equal values of a column, as <see cref="CsvReaderOptions.PoolStrings"/> documents,
	/// so code that relies on distinct instances must turn it off. A column whose values rarely repeat (ids, timestamps)
	/// switches pooling off by itself, and values over 128 bytes are not pooled. Reads that make no string never pool:
	/// typed reads, and the conversion to CSV (<see cref="ExcelConvert"/>), which writes each field's text as UTF-8.
	/// </remarks>
	public bool PoolStrings { get; init; } = true;

	/// <summary>
	/// The most bytes a part held in memory may inflate to (the content types, relationships, workbook, styles and shared
	/// strings; an <c>.xls</c>'s sheets, formats and names, and its shared strings), the largest single token or cell of a
	/// sheet, which is streamed (of an <c>.xlsb</c>'s or an <c>.xls</c>'s sheet, the largest record held, an <c>.xls</c>
	/// formula's string with its <c>Continue</c> records), and the most a sheet's shared formulas may take when formulas read as text
	/// (<see cref="ExcelFormulas.FormulaText"/>; an <c>.xlsb</c>'s or an <c>.xls</c>'s shared and array formulas, as their tokens).
	/// 256 MiB by default.
	/// </summary>
	public long MaxPartSize { get; init; } = 256L * 1024 * 1024;

	/// <summary>
	/// The most bytes the workbook may inflate to in all, across every call that reads it, including the copy of a stream
	/// that can't seek. It also counts what a sheet's cells give beyond their XML (an <c>.xlsb</c>'s or an <c>.xls</c>'s,
	/// beyond their records): each empty field that a gap adds as one byte, and the bytes a shared string or a moved shared
	/// formula has beyond the cell that reads it (in a binary workbook, any value's text longer than its record), so that a short cell repeated can't
	/// make gigabytes of fields. An <c>.xls</c>'s stream isn't inflated, so its own bytes aren't counted: only what a reader
	/// makes beyond its records, and the copy of a stream that can't seek. 4 GiB by default.
	/// </summary>
	public long MaxUncompressedSize { get; init; } = 4L * 1024 * 1024 * 1024;

	/// <summary>
	/// How a cell holding an error value (<c>#N/A</c>, <c>#DIV/0!</c> and the rest) reads: as its text (the default),
	/// as an empty cell, or failing every read. See <see cref="ExcelErrorCells"/>.
	/// </summary>
	public ExcelErrorCells ErrorCells { get; init; } = ExcelErrorCells.Text;

	/// <summary>
	/// The significant digits that <see cref="decimal"/> and integer targets round a number cell to, as Excel displays
	/// numbers: 15 by default, so that <c>0.30000000000000004</c> reads as 0.3 and
	/// <c>3.0000000000000004</c> as 3. From 1 to 28, or <see langword="null"/> to read the stored number exactly.
	/// </summary>
	/// <remarks>
	/// <para>
	/// <see cref="double"/> and <see cref="float"/> targets, and text cells, are never rounded. An integer target takes a
	/// number that is whole after rounding; a 17-digit ID stored as a number reads rounded, as Excel shows it.
	/// </para>
	/// <para>
	/// At 15, a number whose text was taken from its double, as Excel's 17 digits in an <c>.xlsx</c> and an <c>.xlsb</c>'s
	/// or an <c>.xls</c>'s shortest round trip are, rounds as Excel takes the double to 15 digits: by its exact binary
	/// value, and a double exactly halfway toward zero, as <see cref="ExcelText.Formatted"/> takes it. So the formats
	/// round alike at 15: 9.6154467247498445, stored by an <c>.xlsx</c> and read as 9.615446724749845 from an <c>.xlsb</c>,
	/// is 9.61544672474984 in both. A text whose digits past the 16th aren't all 0 rounds by its own digits, which for a
	/// text not taken from its double can differ from Excel: 7.6760829033465651 is 7.67608290334657, where Excel, reading
	/// its double (7.6760829033465647), shows 7.67608290334656.
	/// </para>
	/// <para>
	/// At other counts a number rounds by its text's digits, half away from zero, so the same double can round apart in an
	/// <c>.xlsx</c> and in a binary workbook: at 14, 5.0015895044568497 (an <c>.xlsx</c>'s 17 digits) is 5.0015895044568,
	/// and 5.00158950445685 (the shortest text of the same double, as an <c>.xlsb</c> or an <c>.xls</c> reads it) is
	/// 5.0015895044569.
	/// </para>
	/// </remarks>
	public int? SignificantDigits { get; init; } = 15;

	/// <summary>What a cell with a formula reads as: its saved value (the default), or the formula's text. See <see cref="ExcelFormulas"/>.</summary>
	public ExcelFormulas Formulas { get; init; } = ExcelFormulas.CachedValue;

	/// <summary>
	/// What text a cell reads as: its stored value's (the default), or the text Excel shows in its number format
	/// (<c>$1,234.50</c>), in <see cref="CsvReaderOptions.FormatProvider"/>. Only text follows it: typed reads keep the
	/// value. See <see cref="ExcelText"/>.
	/// </summary>
	public ExcelText Text { get; init; } = ExcelText.Raw;

	/// <summary>
	/// The password that opens an encrypted workbook, used whole: any string, the empty one included. <see langword="null"/>
	/// by default, for none. A workbook that isn't encrypted ignores it, as Excel does.
	/// </summary>
	/// <remarks>
	/// <para>
	/// It is read once, when the workbook opens (<see cref="ExcelWorkbook.Open(string, ExcelReaderOptions?)"/> and the other
	/// entry points); a reader's options, given to <see cref="ExcelWorkbook.OpenReader(ExcelReaderOptions?)"/>, don't change
	/// it, since the workbook is open already. The workbook doesn't keep it: the options it keeps for its readers have none,
	/// and the keys made from it are cleared once they aren't needed: a package's at the open, and an <c>.xls</c>'s when the
	/// workbook is disposed, since its readers decrypt as they read. It is never in a message or in <see cref="ToString"/>,
	/// which says only whether one is set.
	/// </para>
	/// <para>
	/// When it doesn't open the workbook, or none is given, Excel's default password, <c>VelvetSweatshop</c>, is tried, as
	/// Excel tries it; then the open throws <see cref="ExcelPasswordException"/>, whose
	/// <see cref="ExcelPasswordException.PasswordGiven"/> says which case it is. Each password tried costs the encryption's
	/// spin, on the caller's thread: Excel's is 100,000 hashes of SHA-512, tens of milliseconds on .NET and more on .NET
	/// Framework. An asynchronous open's token cancels it. An <c>.xls</c>'s encryption has no spin: a try is a few hashes.
	/// </para>
	/// <para>
	/// Encrypted <c>.xlsx</c>, <c>.xlsm</c>, <c>.xltx</c>, <c>.xltm</c>, <c>.xlam</c> and <c>.xlsb</c> workbooks are read: agile
	/// encryption (AES with SHA-1 or SHA-2, as Excel 2010 and later, LibreOffice and other tools write it), whose integrity is
	/// checked once, at the open, over the file as it is then; and standard encryption (AES, as Excel 2007 and LibreOffice
	/// write it), which has no integrity check. So are encrypted <c>.xls</c> workbooks: binary RC4 (MD5's keys, as LibreOffice
	/// and Apache POI write it, and Excel for its default password), and RC4 CryptoAPI with SHA-1 and keys of 40 to 128 bits
	/// (as Excel writes it, at 128 bits, and Apache POI, at 40); neither has an integrity check. Other ciphers throw
	/// <see cref="NotSupportedException"/> naming them, and so does an <c>.xls</c> protected with XOR obfuscation, which
	/// Excel reads but CsvHelper.Excel doesn't decrypt.
	/// </para>
	/// </remarks>
	public string? Password { get; init; }

	/// <summary>The limits as the package layer takes them; the options must be valid (<see cref="Validate"/>).</summary>
	internal PartLimits Limits => new(MaxPartSize, MaxUncompressedSize);

	/// <summary>
	/// The options of a sheet's reader: <see cref="Csv"/>, with <see cref="PoolStrings"/> in place of its own
	/// <see cref="CsvReaderOptions.PoolStrings"/>. The options must be valid (<see cref="Validate"/>).
	/// </summary>
	/// <returns><see cref="Csv"/> itself when its <see cref="CsvReaderOptions.PoolStrings"/> agrees, else a copy that does.</returns>
	internal CsvReaderOptions ReaderCsv() => Csv.PoolStrings == PoolStrings ? Csv : Csv with { PoolStrings = PoolStrings };

	/// <summary>The options of a reader's typed cells; the options must be valid (<see cref="Validate"/>).</summary>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	/// <param name="formatter">The formatter of the reader's styled cells under <see cref="ExcelText.Formatted"/>; <see langword="null"/> under <see cref="ExcelText.Raw"/>.</param>
	/// <returns>The cell options.</returns>
	internal CsvCellOptions CellOptions(bool date1904, CellFormatter? formatter) => new()
	{
		Date1904 = date1904,
		SignificantDigits = SignificantDigits,
		ThrowOnErrorCells = ErrorCells == ExcelErrorCells.Error,
		Formatter = formatter,
	};

	/// <summary>
	/// Which option chooses the sheet, for messages: <see cref="Table"/>, <see cref="DefinedName"/>, or a <see cref="Range"/>
	/// with a sheet's name. The options must be valid (<see cref="Validate"/>).
	/// </summary>
	/// <returns>Such as "ExcelReaderOptions.Table chooses its own sheet"; <see langword="null"/> when the sheet is chosen as usual.</returns>
	internal string? ChoosesSheet()
	{
		string? rangeSheet = null;
		if (Range is not null)
		{
			AreaReference.TryParse(Range.AsSpan(), out rangeSheet, out _);
		}

		return ChoosesSheet(rangeSheet);
	}

	/// <summary>Checks the options before a call uses them.</summary>
	/// <param name="paramName">The name of the parameter the options came from.</param>
	/// <exception cref="ArgumentException">
	/// <see cref="Csv"/> is <see langword="null"/>; both <see cref="Sheet"/> and <see cref="SheetIndex"/> are set; more than
	/// one of <see cref="Range"/>, <see cref="Table"/> and <see cref="DefinedName"/> is set; <see cref="Range"/> is not a
	/// block of cells; one that chooses its sheet is set with <see cref="Sheet"/> or <see cref="SheetIndex"/>; or
	/// <see cref="HeaderRow"/> is set with <see cref="Table"/>, or without <see cref="CsvReaderOptions.HasHeader"/>.
	/// </exception>
	/// <exception cref="ArgumentOutOfRangeException">
	/// A limit is 0 or less, <see cref="ErrorCells"/> or <see cref="Formulas"/> is not a value of its enum, or
	/// <see cref="SignificantDigits"/> is not from 1 to 28.
	/// </exception>
	internal void Validate(string paramName)
	{
		if (Csv is null)
		{
			throw new ArgumentException("ExcelReaderOptions.Csv can't be null.", paramName);
		}

		if (Sheet is not null && SheetIndex is not null)
		{
			throw new ArgumentException("ExcelReaderOptions.Sheet and ExcelReaderOptions.SheetIndex can't both be set.", paramName);
		}

		if ((Range is null ? 0 : 1) + (Table is null ? 0 : 1) + (DefinedName is null ? 0 : 1) > 1)
		{
			throw new ArgumentException("ExcelReaderOptions.Range, ExcelReaderOptions.Table and ExcelReaderOptions.DefinedName can't be set together.", paramName);
		}

		string? rangeSheet = null;
		if (Range is not null && !AreaReference.TryParse(Range.AsSpan(), out rangeSheet, out _))
		{
			throw new ArgumentException($"ExcelReaderOptions.Range, \"{Range}\", is not a range of cells, such as B5:F200, B:F or 5:200.", paramName);
		}

		if ((Sheet is not null || SheetIndex is not null) && ChoosesSheet(rangeSheet) is { } chooser)
		{
			throw new ArgumentException($"{chooser}, so ExcelReaderOptions.Sheet and ExcelReaderOptions.SheetIndex can't be set with it.", paramName);
		}

		if (HeaderRow is not null && Table is not null)
		{
			throw new ArgumentException("ExcelReaderOptions.HeaderRow can't be set with ExcelReaderOptions.Table: a table's header is its column names.", paramName);
		}

		if (HeaderRow is not null && !Csv.HasHeader)
		{
			throw new ArgumentException("ExcelReaderOptions.HeaderRow needs ExcelReaderOptions.Csv.HasHeader.", paramName);
		}

		if (MaxPartSize <= 0)
		{
			throw new ArgumentOutOfRangeException(paramName, MaxPartSize, "ExcelReaderOptions.MaxPartSize must be more than 0.");
		}

		if (MaxUncompressedSize <= 0)
		{
			throw new ArgumentOutOfRangeException(paramName, MaxUncompressedSize, "ExcelReaderOptions.MaxUncompressedSize must be more than 0.");
		}

		if (ErrorCells is not (ExcelErrorCells.Text or ExcelErrorCells.Null or ExcelErrorCells.Error))
		{
			throw new ArgumentOutOfRangeException(paramName, ErrorCells, "ExcelReaderOptions.ErrorCells is not an ExcelErrorCells value.");
		}

		if (Formulas is not (ExcelFormulas.CachedValue or ExcelFormulas.FormulaText))
		{
			throw new ArgumentOutOfRangeException(paramName, Formulas, "ExcelReaderOptions.Formulas is not an ExcelFormulas value.");
		}

		if (Text is not (ExcelText.Raw or ExcelText.Formatted))
		{
			throw new ArgumentOutOfRangeException(paramName, Text, "ExcelReaderOptions.Text is not an ExcelText value.");
		}

		if (SignificantDigits is < 1 or > 28)
		{
			throw new ArgumentOutOfRangeException(paramName, SignificantDigits, "ExcelReaderOptions.SignificantDigits must be from 1 to 28, or null.");
		}
	}

	/// <summary>
	/// Writes the options' settings for <c>ToString()</c>, as a record writes them, but the password's text: whether there
	/// is one, so that logs of the options don't hold it.
	/// </summary>
	/// <param name="builder">The text so far.</param>
	/// <returns><see langword="true"/>, since there are settings.</returns>
	private bool PrintMembers(StringBuilder builder)
	{
		builder.Append("Sheet = ").Append(Sheet)
			.Append(", SheetIndex = ").Append(SheetIndex)
			.Append(", Range = ").Append(Range)
			.Append(", Table = ").Append(Table)
			.Append(", DefinedName = ").Append(DefinedName)
			.Append(", HeaderRow = ").Append(HeaderRow)
			.Append(", SkipHiddenRows = ").Append(SkipHiddenRows)
			.Append(", SkipHiddenColumns = ").Append(SkipHiddenColumns)
			.Append(", FillMergedCells = ").Append(FillMergedCells)
			.Append(", Csv = ").Append(Csv)
			.Append(", PoolStrings = ").Append(PoolStrings)
			.Append(", MaxPartSize = ").Append(MaxPartSize)
			.Append(", MaxUncompressedSize = ").Append(MaxUncompressedSize)
			.Append(", ErrorCells = ").Append(ErrorCells)
			.Append(", SignificantDigits = ").Append(SignificantDigits)
			.Append(", Formulas = ").Append(Formulas)
			.Append(", Text = ").Append(Text)
			.Append(", Password = ").Append(Password is null ? null : "(set)");

		return true;
	}

	/// <summary>Which option chooses the sheet, for messages.</summary>
	/// <param name="rangeSheet">The sheet <see cref="Range"/> names, or <see langword="null"/>.</param>
	/// <returns>Such as "ExcelReaderOptions.Table chooses its own sheet"; <see langword="null"/> when the sheet is chosen as usual.</returns>
	private string? ChoosesSheet(string? rangeSheet) =>
		Table is not null ? "ExcelReaderOptions.Table chooses its own sheet"
		: DefinedName is not null ? "ExcelReaderOptions.DefinedName chooses its own sheet"
		: rangeSheet is not null ? "ExcelReaderOptions.Range names its sheet"
		: null;
}
