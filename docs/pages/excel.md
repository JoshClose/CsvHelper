---
title: Excel
icon: file-excel
description: Read Excel workbooks (.xlsx, .xlsb and .xls, password-protected ones too) and write .xlsx with CsvHelper.Excel, where a sheet reads as a CsvReader and writes as a CsvWriter, with typed cells, CsvHelper's record mapping and constant memory, without an Excel library; convert workbooks to CSV and CSV to workbooks; and write import templates, whose uploads import with every cell at fault named.
---

# Excel

The CsvHelper.Excel package reads Excel workbooks (`.xlsx`, `.xlsb` and `.xls`, password-protected ones too) and writes
`.xlsx`. A sheet reads as a plain `CsvReader` and writes as a plain `CsvWriter`, so everything that works for CSV works
for a sheet: [`[CsvRecord]`](records.html) types, dynamic records, `CsvDataReader`, [CsvHelper.Linq](linq.html) and
`ParallelEnumerate`.

- **Typed cells.** Numbers, dates, booleans and errors read as what they are, in any culture, and write as Excel's own
  cells: a number is a number Excel can sum, a date is a date, and `00123` stays text.
- **Constant memory.** Rows stream from the file and into the zip package as they are read or written, so a sheet of a
  million rows takes the memory of a few (with a workbook's shared strings, which a reader holds while it reads).
- **No Excel library.** The package reads and writes the file formats itself, with `System.IO.Compression`; Excel
  doesn't need to be installed.
- **Import templates.** A record type's template has a dropdown or a check for each column, and a locked header; the
  import of a filled one names every cell at fault, by its place.

```csharp
using CsvHelper;
using CsvHelper.Excel;

using (var reader = ExcelReader.FromFile("orders.xlsx"))           // the first worksheet
{
    foreach (var order in reader.GetRecords<Order>())
    {
    }
}

using (var workbook = ExcelWorkbookWriter.ToFile("report.xlsx"))
{
    workbook.WriteSheet("Orders", orders);                         // a bold, frozen header, columns as wide as their text
}

ExcelConvert.ToCsv("orders.xlsx", "orders.csv");                  // and back: ExcelConvert.ToExcel("orders.csv", "orders.xlsx")
```

It is not a workbook object model: it reads and writes rows of cells, and doesn't edit an existing workbook, compute
formulas, or write charts, pivot tables or images. A workbook library does those.

The examples on this page use this type:

```csharp
[CsvRecord]
public partial class Order
{
    public int Id { get; set; }
    public string Customer { get; set; } = "";
    public DateTime Date { get; set; }
    public decimal Total { get; set; }
    public bool Paid { get; set; }
}
```

## Install

CsvHelper.Excel is not on NuGet yet: the package of that name there is another author's, for older versions of
CsvHelper. Build CsvHelper from source and reference the project, with the source generator as an analyzer, which writes
the code that reads and writes `[CsvRecord]` types:

```xml
<ItemGroup>
  <ProjectReference Include="..\CsvHelper\src\CsvHelper.Excel\CsvHelper.Excel.csproj" />
  <ProjectReference Include="..\CsvHelper\src\CsvHelper.Generators\CsvHelper.Generators.csproj"
                    OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
</ItemGroup>
```

CsvHelper.Excel uses CsvHelper's internals, so it needs the CsvHelper it was built with: its package will depend on that
exact version.

It has the same targets as CsvHelper: .NET 10, .NET 8, .NET Standard 2.1 and 2.0, and .NET Framework 4.7.

## Reading

### Opening a sheet

`ExcelReader.FromFile` and `ExcelReader.Create` open a workbook and return a reader of one of its sheets, the first
worksheet unless `ExcelReaderOptions` say otherwise. Disposing the reader closes the workbook.

```csharp
using var reader = ExcelReader.FromFile("orders.xlsx");
using var fromStream = ExcelReader.Create(stream, new ExcelReaderOptions { Sheet = "Orders" }, leaveOpen: true);
using var later = await ExcelReader.FromFileAsync("orders.xlsx");
```

The reader is a `CsvReader`: read [records](records.html), or read the fields of each row yourself as for CSV
([Reading](reading.html)).

```csharp
while (reader.Read())
{
    var id = reader.Parse<int>(0);
    var customer = reader.GetString("Customer");
}
```

- **Rows and columns.** Each row with a value is a record, and field `i` is column `i` of its row, from column `A`, or
  from the first column of the [range, table or defined name](#choosing-the-cells) read. Empty cells are empty fields,
  and rows are padded to the first record's width.
- **The header** is the first row read, as for CSV (`HasHeader`), unless [`HeaderRow`](#finding-the-header) finds it
  further down.
- **Empty rows** are skipped, as `SkipEmptyLines` skips empty lines. With it off, an empty row is a record of one empty
  field.
- **Errors** name their cell, such as `Orders!C14`, in `CsvFormatException.Location`.
- **Asynchronous reading:** `FromFileAsync` and `CreateAsync` open a workbook asynchronously, as `ExcelWorkbook`'s
  `OpenAsync` and `OpenReaderAsync` do, and the reader then reads with `ReadAsync` and `GetRecordsAsync`.

The reader's options (`ExcelReaderOptions.Csv`) are those of a CSV reader: the header, empty lines, trimming, null
values, header matching and `OnRecordError` apply as for CSV. `FormatProvider`, `TrueValues` and `FalseValues` apply to
text cells only, since Excel stores numbers and booleans in one form for every culture. CSV's dialect (the separator,
quotes, comments, fixed widths) doesn't apply, and neither does `PoolStrings`: the reader's own option sets it.

**Repeated strings.** `PoolStrings`, on by default, makes a column's equal strings one instance, so records kept in
memory hold one string for each repeated value, not one for each cell. On a million rows of NCsvPerf's package data,
whose text repeats, records read in about two-thirds of the time, allocating a fifth of the memory. Code that relies on
distinct instances turns it off. A column whose values rarely repeat (ids, timestamps) stops pooling by itself, values
over 128 bytes aren't pooled, and typed reads and the conversion to CSV make no string to pool. It costs about 1% to 2%
in reads that use each string and drop it, and a few percent in a sheet of about a thousand rows whose values repeat
only a few times.

The file can be an `.xlsx`, `.xlsm`, `.xltx`, `.xltm`, `.xlam`, `.xlsb` or `.xls`, told by its bytes, not its name
([Workbook formats](#workbook-formats)). One protected by a password opens with it, `ExcelReaderOptions.Password`, when
CsvHelper.Excel decrypts its encryption ([Password-protected workbooks](#password-protected-workbooks)). Excel 5.0/95
workbooks, Excel 2.x-4.0 files, XML Spreadsheet 2003 files and HTML, as some web applications' Excel exports are,
throw `NotSupportedException` saying what they are, and so do the encryptions CsvHelper.Excel doesn't decrypt. Any
other file that isn't a workbook throws `InvalidDataException`. A stream that can seek is read from its start; one that
can't, such as a request body, is copied to a temporary file first. A file is opened so that Excel can still save it
while it is read.

### Cells and types

Excel stores a number in one form for every culture, and a date as a number in a date format. The reader gives each
cell's value to the target it is read as:

| Target | Number cell | Date cell | Boolean cell | Error cell |
| --- | --- | --- | --- | --- |
| `string` and `GetString` | its stored text: `1.5`, `0.30000000000000004` | ISO 8601: `2024-01-15`, `2024-01-15T13:45:00`, `13:45:00` | `TRUE` or `FALSE` | its text: `#N/A` |
| `double`, `float` | the number | its serial number | 1 or 0 | fails |
| `decimal`, integers | the number rounded to 15 significant digits (for an integer, if whole and in range) | the same | 1 or 0 | fails |
| `bool` | 1 is true, 0 false | fails | its value | fails |
| `DateTime`, `DateOnly`, `TimeOnly` | the serial number's date and time | the same | fails | fails |
| `TimeSpan` | the serial number as days | the same | fails | fails |
| `DateTimeOffset` | the serial number's date and time at offset zero | the same | fails | fails |
| enums, `Guid`, other types | its stored text, parsed as for CSV | | | fails |

Text cells read as CSV fields do, in the reader's culture. The table's text is a cell's stored value's, whatever its
format; [`Text = Formatted`](#displayed-text) reads text as Excel shows it, and the other targets read the same.

- **Numbers.** Excel often stores 17 significant digits where it shows 15: `=0.1+0.2` is `0.30000000000000004`.
  `decimal` and integer targets round a number to 15 significant digits as Excel shows it, so that it reads as `0.3`:
  by its double's exact value, which a stored text exactly halfway can't tell, and a double exactly halfway toward zero.
  So an `.xlsx`, an `.xlsb` and an `.xls` holding the same number read it alike. `SignificantDigits` sets the digits (1
  to 28; other counts round the stored text half away from zero), and `null` reads the stored number exactly.
  `double` and `float` targets and text are never rounded.
- **Dates and times.** A number is a date when its format is one: the built-in date formats, and format codes with
  date or time tokens. A duration format (`[h]:mm:ss`) makes it a duration, whose text is `36:00:00`. Excel's 1900 date
  system counts a February 29, 1900 that never was (serial 60), which reads as the text `1900-02-29` and fails for date
  targets; workbooks in the 1904 date system (`ExcelWorkbook.Date1904`) read as Excel shows them. A date's text is ISO
  8601 by what it holds, whatever its format: `2024-01-15`, `2024-01-15T13:45:00`, `2024-01-15T13:45:00.25`.
- **Error cells**, such as `#N/A` and `#DIV/0!`, read as `ErrorCells` says: as their text (`Text`, the default),
  which only text targets take, as empty cells (`Null`), or failing every read (`Error`). A failure inside `GetRecords`
  goes to `OnRecordError` with the cell's location.
- **Formulas** read as the value the file saved with them (`ExcelFormulas.CachedValue`, the default), or as their text,
  `=` and the formula (`FormulaText`). The reader doesn't compute formulas: a formula saved without a value, as some
  libraries write them, is an empty cell. Under `FormulaText`, an `.xlsb`'s and an `.xls`'s formulas read as the text an
  `.xlsx` of the workbook holds ([Workbook formats](#workbook-formats)).

```csharp
var options = new ExcelReaderOptions
{
    ErrorCells = ExcelErrorCells.Null,       // #N/A reads as an empty cell
    SignificantDigits = null,                // decimals read the stored number exactly
    Formulas = ExcelFormulas.FormulaText,    // =SUM(A1:A3) rather than its value
};
```

### Displayed text

A typed cell's text is its stored value's by default (`Text = Raw`), whatever its number format: `1234.5`,
`2024-01-15`. `Text = Formatted` reads the text Excel shows in the cell's format instead, as in a column wide enough.
Only text follows it: typed reads keep the value.

```csharp
using var reader = ExcelReader.FromFile("orders.xlsx", new ExcelReaderOptions { Text = ExcelText.Formatted });
while (reader.Read())
{
    var shown = reader.GetString("Total");         // $1,234.50, as Excel shows it
    var total = reader.Parse<decimal>("Total");    // 1234.5, the value
}
```

| Cell | Format | `Raw` | `Formatted` |
| --- | --- | --- | --- |
| 1234.5 | `$#,##0.00` | `1234.5` | `$1,234.50` |
| 1234567 | `[>=1000]0.0,"K";0` | `1234567` | `1234.6K` |
| -5 | `0;(0)` | `-5` | `(5)` |
| 0.125 | `0.0%` | `0.125` | `12.5%` |
| 3.14159 | `# ?/?` | `3.14159` | `3 1/7` |
| 1/3 | General | `0.3333333333333333` | `0.333333333` |
| 2024-01-15 | `mmm-yy` | `2024-01-15` | `Jan-24` |
| 2024-01-15 13:45 | `m/d/yyyy h:mm AM/PM` | `2024-01-15T13:45:00` | `1/15/2024 1:45 PM` |
| 1.5 days | `[h]:mm` | `36:00:00` | `36:00` |
| `abc` | `"Note: "@` | `abc` | `Note: abc` |

- **What follows it:** `GetString`, string members, `GetChars`, header names and `ExcelHeaderRow.Find`'s search (a
  header cell of 1 in `"Q"0` names its column `Q1`), dynamic records, `CsvDataReader`'s text,
  [the conversion to CSV](#workbooks-to-csv) and an import error's [`Value`](#importing). A `decimal` member of a cell
  shown `$1,234.50` reads 1234.5, and a `DateTime` member of one shown `Jan-24` the date and time stored. A
  [table](#choosing-the-cells)'s header is its columns' names, as before.
- **As Excel shows it:** sections and conditions, Excel's 15 significant digits rounded half away from zero to the
  places shown (2.675 in `0.00` is `2.68`), grouping, scaling, percents, exponents, fractions as Excel finds them, text
  sections, dates and times rounded to what they show, elapsed time, AM and PM, in either date system. Excel's own
  text of over 10,000 cells tests it.
- **As in a column wide enough,** as Excel's own CSV export writes cells: never `########` for want of room, and General
  in at most 11 characters (`0.333333333`, `1.23457E+11`). A `*` fill shows nothing, `_` and the character after it a
  space, and colors (`[Red]`) nothing.
- **What Excel can't show** at any width, such as a negative date in the 1900 date system or a date past 9999-12-31,
  reads as `Raw`'s text, where Excel fills the cell with `#`; so does a format the reader can't read.
- **Errors, empty cells and formulas.** Error cells read as `ErrorCells` says whatever their format, as Excel shows
  them; empty cells and empty text read as empty; and a formula read as its text (`FormulaText`) isn't formatted.

**The culture** is the reader's `FormatProvider`, the one it parses text cells with. The invariant culture, the
default, shows what Excel shows with en-US settings: `$`, `AM` and `PM`, English names, and `m/d/yyyy` for the built-in
short date. Another culture gives:

- the decimal and group separators: `#,##0.00` shows 1234.5 as `1.234,50` in de-DE, as Excel with German settings does;
- month and day names, and AM and PM, where the format names no language of its own;
- the built-in short date (`15.01.2024`), the system long date (`[$-F800]`: `Montag, 15. Januar 2024`) and long time
  (`[$-F400]`), and the built-in currency formats' currency (`1.235 €`);
- and nothing else: a format's `/` and `:` show as written (`dd/mm/yyyy` is `15/01/2024`), and the other built-in
  formats are Excel en-US's, in the culture's separators.

```csharp
var options = new ExcelReaderOptions
{
    Text = ExcelText.Formatted,
    Csv = new CsvReaderOptions { FormatProvider = CultureInfo.GetCultureInfo("de-DE") },
};
```

Excel's text was checked with en-US settings; with others, Excel follows Windows' regional settings, which the
reader's culture stands for.

**A format's locale code** names its own language: `[$-407]mmmm` shows `Januar` in any culture, `[$-411]aaaa` `月曜日`,
and `[$€-407]` shows `€`. The language gives the names and AM and PM, never the separators or the order of a date. Names
come from .NET's culture data (ICU on .NET, NLS on .NET Framework), which is Excel's for most languages; on .NET,
Russian months are in lower case (`январь`, where Excel shows `Январь`), and Japanese and Korean abbreviated months
are `1月` and `1월`, where Excel shows `1`. With invariant globalization (`InvariantGlobalization`), there is no culture
data, and names are English.

**Not shown:** calendars (`[$-1060409]`'s Hijri dates), numeral systems (`[$-2010401]`'s Arabic-Indic digits),
`[DBNum1]` to `[DBNum3]` and Japanese eras. Dates are Gregorian and digits Western; `g` shows nothing and `e` is the
year (`[$-411]ggge"年"` shows `2024年`). Buddhist years (`bbbb`) are shown, 2567 for 2024, as Excel shows them.

**The cost:** each text read of a number renders it, in 30 to 80 ns, allocating nothing but the string. Reading a
sheet of numbers and dates as strings takes about a third longer (the benchmarks' orders, seven of twelve cells
rendered), and a sheet of text is within about 1%. Typed reads render nothing, and `Raw` is the default.

### Choosing the sheet

`Sheet` names the sheet to read, matched ignoring case as Excel matches names, and `SheetIndex` gives its place in
tab order (from 0). A sheet that isn't a worksheet, such as a chartsheet, has no cells, and throws
`NotSupportedException`.

To look at the sheets first, or read several, open the workbook with `ExcelWorkbook.Open`: it lists the sheets (their
names, visibility, kinds, tables and used ranges), the tables and the defined names (each with its scope and what it
refers to), and opens a reader of any worksheet. Its readers leave it open; disposing the workbook closes the file.

```csharp
using var workbook = ExcelWorkbook.Open("sales.xlsx");
foreach (var sheet in workbook.Sheets)
{
    Console.WriteLine($"{sheet.Name} {sheet.Visibility} {sheet.Kind} {sheet.Dimension}");
}

using (var orders = workbook.OpenReader("Orders"))
{
    var list = orders.GetRecords<Order>().ToList();
}

using (var totals = workbook.OpenReader(2, new ExcelReaderOptions { Csv = new CsvReaderOptions { HasHeader = false } }))
{
}
```

`Dimension` is the used range the file states, an `ExcelRange` whose rows and columns count from 1; it is `null` when
the file states none, as in the workbooks CsvHelper.Excel and some other libraries write.

Hidden sheets are read as any other. A workbook is not thread-safe: its readers can be used in turn, not at once.
`ParallelEnumerate` reads one sheet on several threads ([Reading on several threads](#reading-on-several-threads)).

### Choosing the cells

A sheet's data isn't always the whole sheet. These options read a block of cells, whose first column is field 0:

| Option | Reads | Example |
| --- | --- | --- |
| `Range` | a block of cells, of the sheet chosen or of the one it names | `B5:F200`, `B:F`, `5:200`, `Orders!B5:F200`, `'Q1 Orders'!B5:F200` |
| `Table` | an Excel table's data rows, with its columns' names as the header | `Sales` |
| `DefinedName` | the block of cells a defined name refers to | `Data`, `Orders!Local` |

```csharp
using var reader = ExcelReader.FromFile("sales.xlsx", new ExcelReaderOptions { Table = "Sales" });
```

A table and a defined name choose their sheet, and so does a range with a sheet's name; no other sheet can be given
with them. A table's header row is its columns' names even when Excel hides it, and its totals row isn't read.

### Finding the header

Reports often have a title, notes or blank rows above the header. `HeaderRow` finds the header row there, and the
records after it, clipped to its columns:

```csharp
var options = new ExcelReaderOptions
{
    HeaderRow = ExcelHeaderRow.Find<Order>(),                 // the first row with every column Order requires
    // HeaderRow = ExcelHeaderRow.Find(["Id", "Customer"]),  // or with these names
    // HeaderRow = ExcelHeaderRow.At(4),                      // or row 4, as Excel numbers rows
};
```

A search tries the first 20 rows read, or as many as it is given (`Find<Order>(50)`). When none has the columns, opening
the reader throws `KeyNotFoundException`, naming the rows tried and what the closest of them lacks.

### Hidden rows and columns, and merged cells

Hidden rows and columns are read as any other by default, since hidden data is still data and a filter hides rows too.
`SkipHiddenRows` and `SkipHiddenColumns` read only what Excel shows.

A merged range stores its value in its top-left cell, and its other cells are empty. `FillMergedCells` reads each cell
of a merged range as its top-left cell, as Excel shows the range.

An `.xlsb`'s and an `.xls`'s hidden rows and columns are read as Excel reads them. In an `.xls`, a row's record written
after its cells can make a read that skips hidden rows throw ([Workbook formats](#workbook-formats)).

### Dynamic records, data readers and LINQ

A sheet's reader is a `CsvReader`, so the rest of CsvHelper works on it:

```csharp
using var reader = ExcelReader.FromFile("orders.xlsx");

foreach (CsvDynamicRecord row in reader.GetRecords<CsvDynamicRecord>())    // values as GetString gives them
{
}

using var data = new CsvDataReader(ExcelReader.FromFile("orders.xlsx"));   // a DataTable, or SqlBulkCopy
var table = new DataTable();
table.Load(data);

using var query = ExcelReader.FromFile("orders.xlsx");                     // CsvHelper.Linq
var big = query.Query<Order>().Where(o => o.Total > 100).ToList();
```

A dynamic record's values are the cells' text, as `GetString` gives it: under `Raw`, a date is ISO 8601 text, a boolean
`TRUE` or `FALSE`. Writing dynamic records (`WriteRecords(reader.GetRecords<dynamic>())`, or a workbook's `WriteSheet`)
writes each cell's stored form instead, a date as its serial number and a boolean as `1` or `0`. To copy a sheet, use
[`ExcelConvert.ToCsv`](#workbooks-to-csv), which writes the cells' text, or [`WriteSheet` with the
reader](#workbooks-to-workbooks), which writes cells of the same types.

### Reading on several threads

`ParallelEnumerate` maps a sheet's records on several threads and returns them in the sheet's order, as for CSV
([Reading on several threads](reading.html#reading-on-several-threads)). On a large sheet, it also scans the sheet's
XML on as many threads of its own, while one more thread inflates it:

```csharp
using (var reader = ExcelReader.FromFile("orders.xlsx"))
{
    var orders = reader.ParallelEnumerate<Order>().ToList();                         // one thread per processor
}

using (var reader = ExcelReader.FromFile("orders.xlsx"))
{
    var total = reader.ParallelEnumerate(r => r.Parse<decimal>("Total"), maxDegreeOfParallelism: 4).Sum();
}
```

- **Speed.** On eight cores (16 threads) of an AMD Ryzen 9 9950X3D, a million rows of NCsvPerf's package data read as
  records 3.6x to 4.4x as fast with eight and sixteen workers, for 1.1x to 1.7x the CPU of a sequential read. The
  benchmarks' orders read about 2.2x as fast from two workers on, since a sheet is inflated on one thread: a copy stored
  with `NoCompression`, with nothing to inflate, reads its rows with eight workers in about 15% of the time that the
  deflated sheet takes on one thread.
- **What stays sequential:** a sheet's first megabyte, and the whole sheet at a degree under 2, under
  `Formulas = FormulaText`, with merged cells that `FillMergedCells` fills, and in UTF-16. So does a sheet without cell
  references, as CsvHelper.Excel and SpreadCheetah write them, under a `Table`, or a `Range` or defined name that bounds
  its rows (`B5:F200`, not `B:F`). An `.xlsb`'s or `.xls`'s sheet is read on one thread, its records mapped on the
  workers.
- **Errors** are those of a sequential read: the records before an error are returned, and then it is thrown, with its
  cell.

### Workbook formats

A workbook's format is told by its bytes, not its file's name, and `ExcelWorkbook.Format` says which it is:

| `Format` | Files | What it is |
| --- | --- | --- |
| `Xlsx` | `.xlsx`, `.xlsm`, `.xltx`, `.xltm`, `.xlam` | Office Open XML: a zip package of XML parts |
| `Xlsb` | `.xlsb` | Excel's binary workbook: a zip package of binary records |
| `Xls` | `.xls`, and its template and add-in, `.xlt` and `.xla` | Excel 97-2003's workbook (BIFF8): a compound file of binary records |

An `.xlsb` and an `.xls` read through every option and method an `.xlsx` reads through: sheets, ranges, defined names,
an `.xlsb`'s tables, the header search, hidden rows and columns, merged cells, `Text = Formatted`, formulas as text,
the import, the conversion to CSV, `ParallelEnumerate`, `CsvDataReader` and LINQ. Excel's saves of one workbook in the
three formats read alike, but for what follows. CsvHelper.Excel writes `.xlsx` only.

- **A number's text.** An `.xlsx` stores a number as text, often the 17 significant digits Excel writes; an `.xlsb` and
  an `.xls` store the number itself, whose text is the shortest that reads back as it. So under `Text = Raw` a number's
  text can differ between the saves of one workbook: `1.0000000000000001E-5` in the `.xlsx` is `1E-05` in its `.xlsb`.
  Typed reads, `decimal`'s 15 significant digits and `Text = Formatted` agree. `ExcelConvert.ToCsv` writes the same 15
  digits from each, in its stored text's notation: a number below 0.1 can be `5.74471429257873E-2` from an `.xlsx` and
  `0.0574471429257873` from its `.xlsb`.
- **Formulas as text.** An `.xlsb` and an `.xls` store a formula as tokens, which `Formulas = FormulaText` reads as the
  text an `.xlsx` of the workbook holds, numbers to 15 significant digits as Excel writes them there. An `.xls` holds
  what its format can, and its formulas read as it holds them: Excel saves a structured reference there as a range
  (`SUM(Data!$D$2:$D$4)`), `[@Qty]` outside its table as `#REF!`, and a function it can't save there, such as `LET` or
  `LAMBDA`, as `#VALUE!`. The text is the file's where Excel shows a formula otherwise, such as `[#This Row]` as `@`, or
  a deleted sheet's `#REF!` as `#REF!A1`. A formula whose tokens have no known `.xlsx` text throws `CsvFormatException`
  naming the cell and the token: a reference to another workbook's sheet in an `.xlsb`, or to another workbook's name in
  either format; a macro command, which only a macro sheet holds; a form no file of Excel's is known to hold, such as a
  structured reference with a space inside its brackets and no column (`T[ #Data ]`, `T[  ]`); or damage. Its saved
  value reads all the same, with `Formulas = CachedValue`.
- **Order.** A sheet's rows, and a row's cells, have to be in order in the file, in every format, as Excel writes them.
  A few older `.xls` writers don't keep it: such a sheet throws `CsvFormatException` naming the first row or cell out of
  order. Saved again by Excel, it reads.
- **Errors.** An `.xls` keeps `#GETTING_DATA`, which an `.xlsx` and an `.xlsb` save as `#N/A`. The newer errors
  (`#SPILL!`, `#CALC!`, `#FIELD!`, `#CONNECT!`, `#BLOCKED!` and `#UNKNOWN!`) read as `#VALUE!`: an `.xls` stores them
  so, and an `.xlsx` and an `.xlsb` store `#VALUE!` with metadata from which Excel shows the newer error. A number
  stored as NaN or an infinity reads as `#NUM!`, as Excel shows it in an `.xls`. An error code outside the format's list
  throws `CsvFormatException` naming the cell and the code; Excel refuses the file for two such codes tried (0x2C and
  0xFF), and shows a third (0x01) as `#VALUE!`.
- **The `.xls` grid** has 65,536 rows and 256 columns, `A` to `IV`. Whole columns and rows end there, as Excel writes
  them in an `.xls` (`B:F` is `B1:F65536`), and a `Range` past the grid throws `ArgumentException`.
- **Tables.** An `.xls` lists no tables, though Excel saves them there and lists them: its `Tables` are empty, and
  `Table` throws `ArgumentException`, saying that the workbook is an `.xls`; read the table's cells by `Range`. An
  `.xlsx`'s and an `.xlsb`'s tables are listed by their ids, the order Excel listed them in for every workbook checked,
  so an `.xlsx` and its `.xlsb` list them alike.
- **Hidden rows and columns** read as Excel reads them: in both binary formats, a row is hidden by its flag or a height
  of 0, and a column by its flag or a width of 0; the rows a sheet has no record of are hidden when its default row is,
  and the columns no column record covers when its default width is 0.
- **An `.xls` row's record after its cells.** An `.xls` gives each row's height and hidden state in a `Row` record,
  which Excel writes before the row's cells and other writers can write after them, or after a later row's. By then the
  row has been taken as the sheet's default row has it. With `SkipHiddenRows`, a late record that hides the row, or
  shows a row the default hides, throws `CsvFormatException` naming the row, since Excel hides a row by such a record,
  and the read can't go back to skip it; a row above the cells read is passed over. Without `SkipHiddenRows`, a late
  record changes nothing that is read.
- **Short cell records.** An `.xlsb`'s cell record holds its column. The format also has short records without one,
  which Excel doesn't write but reads, each in the column after the cell before it: they read so. Three forms throw
  `CsvFormatException` naming the row: a short cell first in its row, which Excel and LibreOffice place in different
  columns; a short error cell of other than 8 bytes, which Excel refused at each size tried; and a short rich-text cell
  (record 61), which Excel removes by repairing the file.
- **Sheets and names.** Dialog sheets and macro sheets are listed by their kinds, with no cells to read, and VBA
  modules aren't listed. LibreOffice saves a chartsheet in an `.xls` as a worksheet holding a chart, which reads as
  a worksheet, as Excel lists it. Defined names read as Excel's `.xlsx` save of the workbook names them: built-in names,
  such as `Print_Area`, from their codes or texts, and an `.xls`'s code that names no built-in as `_Builtin0`, which one
  sheet can have several of: `DefinedNames` lists each, and `DefinedName = "_Builtin0"` reads the sheet's first. The
  hidden names a binary workbook keeps for newer functions, which no `.xlsx` lists, are left out.
- **An `.xls`'s text.** Its one-byte strings read as Latin-1, as the format says, whatever code page the file names.
  Excel reads them so under the code pages 1200 and 1252; other code pages weren't checked.
- **Smaller differences.** A stored subnormal number, such as `5E-324`, reads as stored, where Excel shows `0` from an
  `.xlsb`. An `.xls`'s empty sheet has no `Dimension` (`null`), where an `.xlsx`'s is `A1`. A damaged `.xls` cell's
  shared-string index is named in its error as the file holds it, unsigned: `4294967295` where an `.xlsx`'s says `-1`.
- **Sizes and limits.** An `.xlsb`'s shared strings are UTF-16, about twice the size of its `.xlsx`'s (66,788 bytes
  against 34,479 in Excel's saves of one workbook), and are held under `MaxPartSize`, so they reach it at about half the
  text. An `.xls` isn't compressed: `MaxPartSize` bounds what is held of it (its lists of sheets, formats and names,
  its shared strings and merged ranges, and any one record), and `MaxUncompressedSize` what its readers make beyond
  its records.
- **On several threads.** `ParallelEnumerate` maps an `.xlsb`'s or `.xls`'s records on its workers, and reads the sheet
  on one thread. With `FillMergedCells`, an `.xls` sheet's records are first read to its end, for its merged ranges,
  which come after its cells.
- **Speed.** A million orders read as records from an `.xlsb` in about 72% of the time of their `.xlsx`, and 65,535
  from an `.xls` in about half the time of theirs.

These aren't read, and throw `NotSupportedException` saying what the file is: Excel 5.0/95 workbooks (BIFF5), Excel
2.x-4.0 files (BIFF2 to BIFF4), XML Spreadsheet 2003 files (SpreadsheetML), and HTML, as some web applications' Excel
exports are. Saved as `.xlsx`, they read. The encryptions that aren't decrypted are under
[Password-protected workbooks](#password-protected-workbooks).

### Password-protected workbooks

A workbook encrypted with a password to open opens with it, in each format:

```csharp
using var reader = ExcelReader.FromFile("orders.xlsx", new ExcelReaderOptions { Password = "secret" });
```

| Encryption | Formats | Written by, of the tools checked |
| --- | --- | --- |
| Agile: AES-128, -192 or -256 (CBC), with SHA-1, SHA-256, SHA-384 or SHA-512 | packages: `.xlsx`, `.xlsm`, `.xltx`, `.xltm`, `.xlam`, `.xlsb` | Excel (AES-256 and SHA-512), Apache POI, msoffcrypto-tool |
| Standard: AES-128, -192 or -256 (ECB), with SHA-1 | packages | Excel 2007, LibreOffice (AES-128), Apache POI |
| RC4 CryptoAPI, with SHA-1 and keys of 40 to 128 bits | `.xls` | Excel (128 bits), Apache POI (40 bits) |
| Binary RC4, with MD5 | `.xls` | LibreOffice, Apache POI, and Excel for its default password |

- **The password** is read once, when the workbook opens: a reader's options, given to `OpenReader`, don't change it.
  Any string is a password, used whole, the empty one included. Excel takes 1 to 255 UTF-16 code units: it saved one of
  255 `a`s and a short one ending in U+1F600, a character of two units, and refused to save 256 `a`s, or 254 `a`s and
  U+1F600. Whether it takes 255 units that hold such a character wasn't tried. A workbook that isn't encrypted ignores
  the password.
- **What is kept.** The workbook doesn't keep the password, and the keys made from it are cleared once they aren't
  needed: a package's at the open, and an `.xls`'s when the workbook is disposed, since its readers decrypt as they
  read. The decrypted bytes pass through the read's buffers as a plain workbook's do, and aren't cleared.
  `ExcelReaderOptions.ToString()` says only whether a password is set.
- **Excel's default password.** When the password doesn't open the workbook, or none is given, Excel's default
  password, `VelvetSweatshop`, is tried, as Excel tries it. Excel encrypts an `.xls` with it when the workbook's
  structure is protected with a password (the same workbook's `.xlsx` and `.xlsb` aren't encrypted), and opens such a
  file without asking, as CsvHelper.Excel does, with no password or a wrong one.
- **A password to modify** encrypts nothing: a workbook with passwords to open and to modify opens with the password to
  open, and the password to modify, given as the password, is a wrong one.
- **The integrity check.** Agile encryption has an HMAC over the whole package, checked once, at the open, over the file
  as it is then, and a workbook that fails it throws `InvalidDataException`. A process that writes the file while the
  workbook is open can change it after the check. Standard encryption and an `.xls`'s have no integrity check: a changed
  byte changes what is read, or reads as damage.
- **The format** (`ExcelWorkbook.Format`) is the one inside the encryption: Excel's encrypted `.xlsb` is `Xlsb`.
- **An encrypted `.xls`'s readers** share one decryptor, so use them one at a time, as any workbook's readers: two at
  once can read wrong values, with no exception.
- **LibreOffice's encrypted `.xls` with a chart,** which Excel refuses ("Office has detected a problem with this file"),
  reads: LibreOffice leaves 16-byte runs of the chart's records unencrypted, and CsvHelper.Excel reads no chart record
  and checks no reserved field. Such a run in a sheet's cell record would read as a wrong value, not an error; none has
  been seen.

A workbook no password opens throws `ExcelPasswordException`, an `IOException`, whose `PasswordGiven` says whether a
password was given ("The password doesn't open the workbook.") or none ("The workbook is encrypted and needs a password
to open: set ExcelReaderOptions.Password."). Its message never holds the password. A user interface asks for the
password and opens the workbook again with it:

```csharp
try
{
    using var workbook = ExcelWorkbook.Open(stream, options, leaveOpen: true);
}
catch (ExcelPasswordException e)                         // e.PasswordGiven: a wrong password, or none
{
    options = options with { Password = AskForPassword() };   // and open the stream again
}
```

A failed open leaves a seekable stream open, so that it opens again; a stream that can't seek was copied to a
temporary file, which the failed open deleted, so it has to be given again. A workbook that its password opens, but
that is damaged or fails its integrity check, throws `InvalidDataException`.

These throw `NotSupportedException` naming what they are:

- **XOR obfuscation** (`.xls`), which Excel opens. Apache POI's XOR files can't be read back, by POI either, and a
  4 KB test file of POI's is the one readable sample found.
- **A package's other ciphers and hashes:** 3DES, DES, RC2, AES in CFB, and MD5, which Apache POI writes when asked and
  Excel opens (3DES, RC2, CFB and MD5 were tried). An `.xls`'s CryptoAPI encryption with another algorithm or hash than
  RC4 and SHA-1, such as AES, or RC4 with MD5.
- **A third-party encryption module, and a certificate** in place of a password.
- **Rights management** (Information Rights Management, or a sensitivity label that encrypts), which needs its user's
  Microsoft 365 credentials: only Office opens it. CsvHelper.Excel tells it by the stream names the specification
  gives, which no real file has been checked against.
- **An algorithm the system's cryptography policy refuses.** Under Windows' FIPS mode, .NET Framework refuses MD5, and
  with it binary RC4 (LibreOffice's encrypted `.xls` and Excel's `VelvetSweatshop` ones), to an app that targets .NET
  Framework 4.7.2 or earlier or sets `Switch.System.Security.Cryptography.UseLegacyFipsThrow`. An app that targets 4.8
  reads them, and so does .NET, which doesn't enforce the policy; every other encryption reads under it.

**Costs.** Each password tried costs its encryption's spin, a hash repeated, in the open, on the caller's thread: an
asynchronous open's token cancels it, and a synchronous open can't be canceled. A wrong password costs two spins, the
second `VelvetSweatshop`'s, and no password one.

- Excel's agile encryption hashes 100,000 times with SHA-512: about 20 ms on .NET 10, 18 ms on .NET 8, and 64 ms on
  .NET Framework.
- LibreOffice's standard encryption hashes 50,000 times with SHA-1: about 5 ms on .NET 10.
- An `.xls`'s encryption has no spin: a try is a few hashes, and isn't canceled.
- The integrity check reads the whole package once more at the open: about 56 ms on .NET 10 for a workbook of 53.4 MB,
  a million rows of NCsvPerf's package data.
- Then the read decrypts as it goes: that workbook's read takes about 1.04 times the time of the plain workbook's, and
  an `.xls`'s read of 65,535 orders about twice the time of its plain twin's, with RC4 CryptoAPI or binary RC4.

**Limits.** A spin count over 10,000,000, the specification's most, is refused before any hashing, so a password tried
costs at most about a hundred of Excel's spins. `EncryptionInfo`, the encryption's description, is held under
`MaxPartSize`. Decrypted bytes aren't counted against `MaxUncompressedSize`; what a package's parts inflate to is. A
crafted agile package can make its decryption slower in proportion to its size: a salt of 64 KB, the largest the format
allows, adds a hash of 64 KB to each 4 KB decrypted.

### Untrusted workbooks

An `.xlsx` or `.xlsb` is a zip package, and a crafted one can inflate a few kilobytes into gigabytes. The reader streams
sheets, and two limits bound everything else, in every format:

- `MaxPartSize` (256 MiB by default): the most a part held in memory may inflate to (the workbook, styles and shared
  strings; an `.xls`'s lists of sheets, formats and names, its shared strings and merged ranges, and any one record),
  the largest single cell of a sheet, and the most text that an `.xlsb`'s or `.xls`'s defined names and references to
  sheets are written out to.
- `MaxUncompressedSize` (4 GiB by default): the most the whole workbook may inflate to, across every reader of it,
  including the copy of a stream that can't seek and the fields that repeated shared strings and empty cells add.

A workbook past a limit, or one whose package, workbook, styles or shared strings can't be read, throws
`InvalidDataException`; a sheet whose content can't be read throws `CsvFormatException`, naming the place. Code that
takes uploads catches both, with `NotSupportedException` for the files that [aren't read](#workbook-formats) and
`ExcelPasswordException` for [a password](#password-protected-workbooks). The reader's fuzz tests feed it mutated
workbooks, which it reads or rejects with these exceptions.

- **A `<` in an attribute value,** which XML doesn't allow, throws where it is read: in a sheet, a
  `CsvFormatException` at its cell, its row or the sheet.
- **Rows skipped whole** (hidden rows under `SkipHiddenRows`, the rows above the cells read, and the rows that the
  merged ranges' pre-read passes) are skipped to their end tag without reading their XML, so malformed XML there reads,
  where Excel and XML parsers refuse the file. A value crafted to hold a fake end of the rows and merged ranges can
  give `FillMergedCells` those ranges.
- **Under `ParallelEnumerate`,** `MaxUncompressedSize` can stop a read up to a segment of the sheet and a 64 KB read
  window away from where a sequential read stops.
- **A compound file** (an `.xls`, or a password-protected workbook) is read through a map of its sectors, a bit for each
  sector its input's length gives, held while the workbook is open; its directory and its table of small streams are
  held under `MaxPartSize`. A seekable stream's `Length` comes from whoever serves it, as an HTTP range stream's content
  length does: one that claims more than the stream holds costs up to 256 MB, for about 1 TB claimed, and a longer
  claim is refused before anything is allocated.
- **A password's spin** and an encryption's description have limits of their own
  ([Password-protected workbooks](#password-protected-workbooks)).

## Writing

### Writing sheets

`ExcelWorkbookWriter.ToFile` creates a workbook file, and `ExcelWorkbookWriter.Create` writes one into a stream, from
its position; the stream doesn't need to seek, so a response body works. Sheets are written one at a time, in tab order,
and disposing the writer completes the workbook, and closes the stream unless it was created with `leaveOpen: true`. A
`MemoryStream` to read or send afterwards needs that, and holds a whole workbook only once the writer is disposed.

```csharp
using (var workbook = ExcelWorkbookWriter.ToFile("report.xlsx"))
{
    workbook.WriteSheet("Orders", orders);            // the header, then a row per record

    using (var sheet = workbook.AddSheet("Notes"))    // a CsvWriter: fields by hand, or records
    {
        sheet.WriteField("Exported");
        sheet.WriteField(DateTime.Now);
        sheet.EndRecord();
    }
}

await using (var workbook = ExcelWorkbookWriter.Create(Response.Body))
{
    await workbook.WriteSheetAsync("Orders", orders);    // or an IAsyncEnumerable<Order>
}
```

- `WriteSheet<T>` writes a sheet whole, as `WriteRecords` writes records. `AddSheet` returns the writer of a sheet,
  which disposing completes: record `n` (from 0) is row `n + 1`, and field `i` is column `i` from `A`.
  `AddSheet<T>` does the same with the formats and Excel attributes of `T`'s members.
- A workbook with no sheet gets one empty sheet, `Sheet1`, since Excel opens no workbook without one.
- **Sheet names** are as Excel takes them: 1 to 31 characters, none of `\ / ? * [ ] :`, no apostrophe first or last, and
  unique ignoring case. Another name throws `ArgumentException`. The writer's `SheetNames` lists the sheets added so
  far, those that [`RowLimit = NewSheet`](#large-workbooks) added too.
- **Errors.** A record that fails (a converter's exception, a cell too long for Excel, a row past the last) is
  discarded, as a CSV writer discards one: the sheet keeps the records before it, and the workbook is still one Excel
  opens.
- **Cell references.** Rows and cells are written without their references (`r="B5"`), as Excel allows and SpreadCheetah
  writes them (the `Lists` sheet keeps them): a gap is an empty cell in its column's style. Excel, LibreOffice,
  ClosedXML and ExcelDataReader read them. Code that takes positions from those references, such as Apache POI's event
  API or Open XML SDK code that reads `CellReference` or `RowIndex`, gets none; Sylvan 0.5.8 drops empty rows.

The writer's options (`ExcelWriterOptions.Csv`) are a CSV writer's, of which `HasHeader`, `ValidateFieldCount`,
`FormatProvider` and `BufferSize` apply. The dialect doesn't, and neither does `Injection`: a text cell is never
evaluated, so `=1+2` is written as the text it is.

### What each value becomes

Each value becomes the cell of its type:

| Value | Cell |
| --- | --- |
| `string`, `char`, `Guid`, enums, other types | text; an empty string is no cell |
| `bool` | a boolean |
| integers, `decimal` | a number; past 15 significant digits, as `LongNumbers` says |
| `double`, `float`, `Half` | a number; `NaN` and the infinities are text |
| `DateTime` | a date, in `yyyy-mm-dd`, `yyyy-mm-dd hh:mm:ss` or `yyyy-mm-dd hh:mm:ss.000` by what it holds |
| `DateOnly`, `TimeOnly` | a date in `yyyy-mm-dd`, a time in `hh:mm:ss` |
| `TimeSpan` | a duration in `[h]:mm:ss` |
| `DateTimeOffset` | as `DateTimeOffsets` says: text by default |
| `Uri` | text, and a link when `Links` says so |
| `ExcelFormula` | a formula |
| `null` | no cell |

- **Text that looks like a number**, such as `00123`, a ZIP code or a phone number, stays text, and Excel doesn't flag
  it with a warning triangle. A cell takes at most 32,767 characters; a longer one throws `InvalidOperationException`
  naming the cell, and so does a field past column `XFD`.
- **Dates** are written to the millisecond, as Excel keeps them, and read back as the same values. A member's
  `[CsvFormat]` gives a date column an Excel format that shows the same text (`dd/MM/yyyy` as `dd/mm/yyyy`); a format
  Excel can't show writes text. A format with a two-digit year (`dd/MM/yy`) gives the year its text reads back as, on
  .NET one of 1950 to 2049: 1925 becomes 2025, so give birth dates four digits. Dates before 1900-01-01, Excel's first,
  and negative durations, which Excel shows as `########`, are text, or throw with `OutOfRangeDates = Throw`.
- **Long numbers.** Excel keeps 15 significant digits, so a 16-digit ID or card number would silently change. An integer
  or `decimal` with more is text by default; `LongNumbers = Number` writes it as a number Excel rounds, and `Throw`
  throws. Doubles are numbers whatever their digits, since the cell stores the same double.
- **Offsets.** A cell has no offset, so a `DateTimeOffset` is its ISO 8601 text by default, which keeps both its time
  and its offset. `DateTimeOffsets = Utc` writes it as a date of its time in UTC, and `ClockTime` as a date of its
  clock time.

```csharp
var options = new ExcelWriterOptions
{
    LongNumbers = ExcelLongNumbers.Number,           // 16-digit numbers as numbers, rounded by Excel
    DateTimeOffsets = ExcelDateTimeOffsets.Utc,      // offsets as dates in UTC
    OutOfRangeDates = ExcelOutOfRangeDates.Throw,    // no text dates before 1900
};
```

### Formulas, links and merged cells

A formula is written as a formula cell, for Excel to compute when it opens the workbook: an `ExcelFormula` member or
value, or `WriteFormula` by hand. The cell has no saved value, so a reader that doesn't compute formulas sees it empty;
CsvHelper.Excel reads an `ExcelFormula` member back with `Formulas = FormulaText`. In CSV, the same field is the
formula's text.

Write a formula as the file stores it, whatever the culture: references as `A1`, `,` between arguments, `.` in numbers,
and a function newer than Excel 2007 with its prefix, `_xlfn.XLOOKUP(...)`, without which Excel shows `#NAME?`. The
constructor refuses many formulas that would make Excel refuse the whole workbook, but not all.

```csharp
using (var sheet = workbook.AddSheet("Totals"))
{
    sheet.WriteField("Total");
    sheet.WriteFormula("SUM(Orders!D2:D1001)");    // or sheet.WriteField(new ExcelFormula("=SUM(...)"))
    sheet.EndRecord();
    sheet.MergeCells("A3:B3");                       // a range shown as one cell, its top-left cell's value
}
```

A `Uri` is a link Excel opens when the cell is clicked. By default (`ExcelLinks.Web`) only `http`, `https` and `mailto`
URIs are links, so that data can't plant a link to a file share or another scheme's handler; `All` makes every URI a
link, and `None` none. A sheet holds at most 65,530 links, and the URIs after them are text.

### How sheets look

By default a sheet has a bold header that stays in view as it scrolls, and columns as wide as the text of the header and
the first 100 records, up to 60 characters. `ExcelSheetOptions` change that for a sheet, `ExcelWriterOptions.Sheets`
for every sheet, and `[ExcelSheet]` for a record type's sheets:

```csharp
workbook.WriteSheet("Orders", orders, new ExcelSheetOptions
{
    Title = "Orders, 2024",             // in row 1 above the header, bold, merged across the columns
    AutoFilter = true,                  // filter buttons on the header
    FreezeColumns = 1,                  // column A stays in view
    AutoFit = 1000,                     // widths from the first 1,000 records; 0 for none
    Columns = new Dictionary<string, ExcelColumnOptions>
    {
        ["Total"] = new() { Format = "#,##0.00", Width = 12 },
        ["Customer"] = new() { Wrap = true, Width = 40 },
        ["Paid"] = new() { Hidden = true },
    },
});

workbook.WriteSheet("Sales", sales, new ExcelSheetOptions { Table = new ExcelTableOptions { Name = "Sales" } });

[CsvRecord]
[ExcelSheet(AutoFilter = true, FreezeColumns = 1)]
public partial class Invoice
{
    public int Id { get; set; }

    [ExcelColumn(Format = "#,##0.00", Width = 12)]
    public decimal Amount { get; set; }
}
```

- **Columns** are matched by their header names, and their options beat a member's `[ExcelColumn]`; a name the header
  doesn't have throws `InvalidOperationException` when the header is written. A column's
  `Format` is an Excel format code, for display only: the cells keep their values, so `#,##0.00` shows `1,234.50` for
  a cell that holds 1234.5. (`[CsvFormat]` doesn't format numbers, in a sheet or in CSV.) A code Excel can't open throws
  when the sheet is added.
- **A table** (`ExcelTableOptions`) makes the header and the rows an Excel table, with a name formulas can use
  (`=SUM(Sales[Total])`), one of Excel's 60 built-in styles (`Style`, `TableStyleMedium2` by default), banded rows
  (`BandedRows`) and filter buttons (`FilterButtons`). On `[ExcelSheet]`, `Table = true` makes one, with `TableName` and
  `TableStyle`.
- **Auto-fit** holds the header and the records it measures until their widths are known, since the widths come before
  the rows in the file; a later record's wider cell isn't measured. Dates, times and formatted numbers always get the
  width they need, since Excel shows a number too wide for its column as `########`.

### Large workbooks

A sheet is written in the same memory whatever its size: rows are deflated into the package as they are written.

- **Strings.** Text is written in each cell by default (`ExcelStrings.Inline`), so nothing is kept between rows.
  `Strings = Shared` keeps each distinct string once, as Excel does, which makes a much smaller file when text repeats
  (22.1 MB against 51.2 MB for a million rows of NCsvPerf's package data), in about 10% to 30% more time, at the cost of
  memory for every distinct string.
- **Compression.** `CompressionLevel.Fastest` by default; `Optimal` writes a file 39% to 46% smaller, in about two to
  three times the time.
- **Threads.** `CompressionThreads` deflates the sheets, the lists sheet and the shared strings in 1 MB chunks on up to
  that many threads beside the writing thread (-1 for one per processor; ignored at `NoCompression`), with up to about
  3 MB of buffers a thread. On eight cores (16 threads) of an AMD Ryzen 9 9950X3D, on .NET 10, a million rows are
  written 1.6x to 1.8x as fast (NCsvPerf's package data) and 2.2x to 2.4x (the benchmarks' orders) from two threads on,
  since a sheet's XML is written on one thread, for 1.1x to 1.4x the CPU. On .NET 10 the file is also 21% to 28%
  smaller, since the chunks deflate at zlib's level 2, and its bytes are the same at any count from 2. On .NET Framework
  and .NET Standard, any count above 1 deflates on one thread beside the writing thread, with the bytes of 1.
- **Stored parts.** `NoCompression` writes each part as it is. To a stream that can't seek, a part past 64 KiB is
  followed by its sizes (a data descriptor), which Apache POI reading a stream refuses past 100 KiB with its default
  settings (`ZipSecureFile.setMinInflateRatio(0)`, or reading a file, takes them) and can't read at all past 2 GiB. To
  a stream that can seek, the sizes of a part under 4 GiB go into its header instead: a buffered stream, such as a
  `FileStream`, then writes its buffer synchronously as the writer seeks, even under asynchronous calls.
- **The last row.** A sheet has at most 1,048,576 rows. Past that, the writer throws by default
  (`ExcelRowLimit.Throw`); `RowLimit = NewSheet` goes on in a new sheet, `Orders (2)`, with the header repeated.
- **Size.** A sheet, or a package, past 4 GiB is written with Zip64, which Excel and, on .NET Framework, WindowsBase
  (the Open XML SDK's and ClosedXML's zip reader) open.

Writing is not thread-safe, as `CsvWriter` isn't; the parallel write methods spread one call over several threads
([Writing from several threads](#writing-from-several-threads)). Every write that an asynchronous call makes to the
stream is asynchronous, `DisposeAsync`'s included, on every target, so a stream that forbids synchronous writes, such as
ASP.NET Core's response body, takes a workbook written with them; the one exception is a `ParallelWriteAsync` item
past a sheet's rows (below).

### Writing from several threads

`ParallelWriteRecords` and `ParallelWrite` work on a sheet's writer as on a CSV writer
([Writing from several threads](writing.html#writing-from-several-threads)): workers write batches of the sheet's rows,
and the sheet appends them in order, so the workbook is the one a serial write makes.

```csharp
using (var workbook = ExcelWorkbookWriter.ToFile("orders.xlsx"))
using (var sheet = workbook.AddSheet<Order>("Orders"))
{
    sheet.ParallelWriteRecords(orders);                   // the header, then a row per order
}
```

On eight cores (16 threads) of an AMD Ryzen 9 9950X3D, a million rows of NCsvPerf's package data or of the benchmarks'
orders are written 6.5x to 7.1x as fast with eight workers, and 7.2x to 7.8x with sixteen, for about twice the CPU. On
.NET Framework, which deflates on one thread beside the writer, they are written about 2.3x as fast with eight.

- **The bytes** are those of a serial write with `CompressionThreads` at the call's degree: the sheet is deflated on
  as many threads.
- **The first rows** are written on your thread, until the columns' widths are known (auto-fit's records, or the first
  record) and, under `Protect`, the sheet's start is written. Under `Strings = Shared` every row is, and only the
  deflate spreads: about 1.1x (NCsvPerf's package data) and 1.9x (the orders) as fast.
- **A batch can be written twice.** A batch that needs what only the sheet can add (a new cell style or the link
  style), that holds one of the sheet's own errors (a cell too long, a value an option's `Throw` refuses, a field past
  `XFD`), or that would pass the sheet's last row or its links is written again serially, so `ParallelWrite`'s
  function runs again for its items.
- **Errors** are those of a serial write, with their cells.
- **`MergeCells`** throws `NotSupportedException` in `ParallelWrite`'s function, and on the sheet's writer while the
  call runs: merge after it.
- **Memory.** Until the first batches are written, a batch is 64 records, and four can wait for each worker: up to 256
  records a worker are in flight, so records of 512 KiB at a degree of 4 take about 512 MiB. After the first, a batch
  is about 128 KB of the sheet's XML.
- **`ParallelWriteAsync`** writes to the stream asynchronously, but for one case: under `RowLimit = NewSheet`, an item
  whose records pass a whole sheet's rows writes the sheet it fills synchronously.

## Converting

`ExcelConvert` converts a sheet to CSV and CSV to a sheet, from files, from streams, or from a reader into a writer.
Each method has an asynchronous twin: `ToCsvAsync`, `ToCsvFilesAsync` and `ToExcelAsync`.

### Workbooks to CSV

```csharp
ExcelConvert.ToCsv("orders.xlsx", "orders.csv");                                    // the first worksheet
ExcelConvert.ToCsv(excelStream, csvStream, new ExcelToCsvOptions
{
    Excel = new ExcelReaderOptions { Sheet = "Orders", HeaderRow = ExcelHeaderRow.Find(["Id"]) },
    Csv = new CsvWriterOptions { WriteByteOrderMark = true },
});
var files = ExcelConvert.ToCsvFiles("sales.xlsx", "sales");                         // every worksheet: sales/Orders.csv, ...

using var reader = workbook.OpenReader("Orders");                                  // or a reader into a writer
using var writer = CsvWriter.ToFile("orders.csv", new CsvWriterOptions { ValidateFieldCount = false });
ExcelConvert.ToCsv(reader, writer);
```

A writer of your own checks that every record has as many fields as the first, unless `ValidateFieldCount` is off, and a
sheet's row can be longer than its first; the other overloads turn the check off.

The CSV is the sheet as the reader reads it (`ExcelToCsvOptions.Excel`: the sheet or block, the header, hidden rows,
merged cells, errors, formulas and text), written as `ExcelToCsvOptions.Csv` says. Each field is the cell's text,
copied as UTF-8 without a string; by default (`Text = Raw`):

- text as it is;
- numbers to 15 significant digits, as Excel shows them, so that `0.30000000000000004` is `0.3`, in the stored text's
  notation, which can differ between an `.xlsx` and an `.xlsb` or `.xls` ([Workbook formats](#workbook-formats));
  `SignificantDigits = null` writes the stored number;
- dates and times in ISO 8601 (`2024-01-15`, `2024-01-15T10:30:00`), durations as `36:00:00`, booleans as `TRUE` and
  `FALSE`, and errors as `ErrorCells` says.

With `Text = Formatted`, each field is the text Excel shows ([Displayed text](#displayed-text)), as Excel's own "Save
As" CSV writes it. Every field is then written as text, so that `Injection` checks it, since a format can show a number
as `=1`, or a negative with its minus sign first:

```csharp
ExcelConvert.ToCsv("orders.xlsx", "orders.csv", new ExcelToCsvOptions
{
    Excel = new ExcelReaderOptions { Text = ExcelText.Formatted },     // $1,234.50, 1/15/2024
    Csv = new CsvWriterOptions { Injection = CsvInjection.Escape },    // -$5.00 is written "'-$5.00"
});
```

`ToCsvFiles` writes every worksheet, hidden ones included, to a file named after its sheet, made a file name on every
system: a sheet named `Sales <2024>` is `Sales _2024_.csv`, and no name writes outside the folder. A conversion that
fails deletes the file it was writing; streams are left open.

Excel's own "Save As" CSV writes what each cell shows, as `Text = Formatted` does:

| | `ToCsv` | `ToCsv`, `Text = Formatted` | Excel's "Save As" |
| --- | --- | --- | --- |
| Numbers | 15 significant digits, unformatted: `1234.5` | as shown: `$1,234.50`, General in 11 characters | as shown |
| Dates | ISO 8601: `2024-01-15` | as shown: `1/15/2024`, Buddhist years too (`2567`) | as shown, but Buddhist years as Gregorian ones |
| Booleans | `TRUE`, `FALSE` | as shown: `TRUE`, `FALSE` | as shown |
| What Excel can't show | the value: `-1` for a negative date | the value: `-1` | 255 `#` |
| Columns | from column `A`, each row at least as wide as the first | the same | the used range, every row as wide as it |
| Byte order mark | none, as CsvHelper writes CSV | none | "CSV UTF-8" writes one |
| Sheets | one, or every worksheet with `ToCsvFiles` | the same | the active sheet |

Excel reads a CSV file without a byte order mark in the system's code page, so set `WriteByteOrderMark` for a CSV that
Excel will open and that has text beyond ASCII.

The largest doubles are written as Excel writes them, to 15 digits: `double.MaxValue` (`1.7976931348623157E+308`) is
`1.79769313486232E+308`, which is past a double's range. .NET reads it as infinity, and .NET Framework's `double.Parse`
refuses it; `SignificantDigits = null` writes the stored number, which reads back exactly.

### CSV to workbooks

```csharp
ExcelConvert.ToExcel("orders.csv", "orders.xlsx");                                      // a sheet named orders
ExcelConvert.ToExcel("orders.csv", "orders.xlsx", new CsvToExcelOptions { InferTypes = 0 });  // every cell text
ExcelConvert.ToExcel<Order>("orders.csv", "orders.xlsx");                               // typed by Order's members

using (var workbook = ExcelWorkbookWriter.ToFile("all.xlsx"))                          // several CSV files
{
    using var orders = CsvReader.FromFile("orders.csv");
    workbook.WriteSheet("Orders", orders);
    using var customers = CsvReader.FromFile("customers.csv");
    workbook.WriteSheet("Customers", customers);
}
```

`ToExcel` infers each column's type from its first 1,000 records (`InferTypes`), which it holds in memory until they
decide: a column is the narrowest type that every field of it there matches, or text.

| Type | Matches |
| --- | --- |
| Number | a minus or none, digits without a leading zero, then a fraction and an exponent if any (`0`, `-12`, `3.5`, `1E+5`), in the CSV's culture (`1,5` in de-DE), with at most 15 significant digits, or a double's own text; from 1E-307 to below 1E+308, the numbers Excel takes |
| Date | `yyyy-MM-dd`, of a day that exists |
| Date and time | a date, `T` or a space, then `HH:mm`, `:ss` and a fraction of up to 7 digits; a column of dates and dates and times is one of dates and times |
| Boolean | `true` or `false`, in any case |
| Text | anything else, a mix of types, or a column of empty fields |

- Each field is then written by its column's type, as `WriteSheet` writes that type; a later field that doesn't match,
  such as `N/A` in a column of numbers, is text. Empty fields, and the CSV reader's `NullValues`, are empty cells.
- Inference keeps leading zeros, signs and symbols: `00123`, `+5`, `1,234`, `$5`, `50%` and `1/15/2024` are text, where
  Excel would read them as numbers and dates and drop them. Times alone and durations are text too. A number's value is
  what is kept, not its form: `1.50` is a number cell, which Excel shows as `1.5`, unless the column has a `Format`.
- **Doubles written by .NET**, Python or JavaScript have up to 17 significant digits (`4.505630514819934`), past the 15
  Excel shows. A number with a fraction or an exponent that is its double's own text, the shortest that reads back as
  that double, is a number cell holding that double, whatever `LongNumbers` says. Other numbers of more than 15
  significant digits, such as a 16-digit ID or `0.30000000000000005`, are text, unless
  `Excel = new ExcelWriterOptions { LongNumbers = ExcelLongNumbers.Number }` makes them numbers that Excel rounds.
- Dates and times with an offset (`2024-01-15T10:30:00+02:00`) follow `DateTimeOffsets`, so they are text by default.

`ToExcel<T>` reads `T`'s records and writes them as `WriteSheet<T>` does, so that every cell is typed by its member.
From a file, the sheet is named after the CSV file as Excel names it (`orders`); from a stream, `Sheet1`, unless
`SheetName` is set. The sheet's look is `Sheet`, else `T`'s `[ExcelSheet]` for `ToExcel<T>`, else the writer's `Sheets`.

### Workbooks to workbooks

`WriteSheet` takes a sheet's reader too, and copies its cells as what they are: numbers, dates, times, durations,
booleans and text. So it saves an `.xls` or `.xlsb` as `.xlsx`, a password-protected workbook without its password, or
the sheets of several workbooks in one:

```csharp
using var source = ExcelWorkbook.Open("orders.xls");
using var target = ExcelWorkbookWriter.ToFile("orders.xlsx");
foreach (var sheet in source.Sheets.Where(s => s.Kind == ExcelSheetKind.Worksheet))
{
    using var reader = source.OpenReader(sheet);
    target.WriteSheet(sheet.Name, reader);
}
```

It copies the data, not the workbook. The cells get the writer's own formats (a date is `yyyy-mm-dd`), and the sheet its
own look; formulas are their saved values, or their text with `Formulas = FormulaText`; error cells are what
`ErrorCells` says, their text by default; and a date or duration that Excel can't show, such as a negative one, is its
number. Column widths, colors, merged ranges, charts and the rest are left out. Nothing is inferred, so `inferTypes` and
`Text` have no effect: text that looks like a number stays text.

## Templates and imports

A template is a workbook for users to fill in: a record type's header without rows, each column checked by Excel as
users type, and the header locked. `ExcelReader.Import` reads the filled workbook back, and gives the records that read
and every cell that doesn't, by its place, so that users can fix them all at once.

```csharp
ExcelTemplate.Create<OrderUpload>("orders-template.xlsx");          // a sheet named OrderUpload

var result = ExcelReader.Import<OrderUpload>("upload.xlsx");
if (result.HasErrors)
{
    foreach (var error in result.Errors)
    {
        Console.WriteLine($"{error.Location}: {error.Message}");
    }
}

// An upload with a bad date and total in row 3, and an unknown status and region in row 4:
// OrderUpload!C3: String '2024-13-01' was not recognized as a valid DateTime.
// OrderUpload!D3: The input string 'abc' was not in a correct format.
// OrderUpload!F4: 'Lost' is not a value of OrderStatus.
// OrderUpload!G4: The region is North, South, East or West.
```

The examples in this section use this type:

```csharp
public enum OrderStatus { Pending, Shipped, Delivered }

[CsvRecord]
public partial class OrderUpload
{
    public int Id { get; set; }
    public string Customer { get; set; } = "";
    public DateTime Date { get; set; }
    public decimal Total { get; set; }
    public bool Paid { get; set; }
    public OrderStatus Status { get; set; }

    [ExcelColumn(List = ["North", "South", "East", "West"], Prompt = "The region that ships the order.")]
    [CsvValidate(nameof(IsRegion), Message = "The region is North, South, East or West.")]
    public string Region { get; set; } = "";

    private static bool IsRegion(string region) => region is "North" or "South" or "East" or "West";
}
```

### Templates

`ExcelTemplate.Create<T>` writes a workbook of one sheet: `T`'s header and no records,
[validated](#validations-lists-and-prompts) and [protected](#protection), whatever look it takes
(`ExcelTemplateOptions.Sheet`, else `T`'s `[ExcelSheet]`, else the writer's `Sheets`). The sheet is named after the
type, unless `SheetName` is set. A path overload creates or overwrites the file, and deletes it when writing fails; a
stream overload leaves the stream open.

```csharp
await ExcelTemplate.CreateAsync<OrderUpload>(stream, new ExcelTemplateOptions
{
    SheetName = "Orders",
    Sheet = new ExcelSheetOptions { Title = "Orders to import", Password = "s3cret" },
});
```

The columns are as wide as their header's names, and at least Excel's default width; dates' columns as wide as a date.
Validation and protection aren't only for templates: any sheet can have them, such as a sheet of records to edit and
import again.

```csharp
workbook.WriteSheet("Orders", orders, new ExcelSheetOptions { Validate = true, Protect = true });
```

### Validations, lists and prompts

`Validate` gives each column below the header a validation from its member's type, which Excel applies to what users
type, refusing a value with its own message; and the type's format as the column's default, which the cells users add
take:

| Member's type | Excel takes | Column's format |
| --- | --- | --- |
| `bool` | a dropdown of `TRUE` and `FALSE`, or of `[CsvBooleanValues]`' first true and false values | General; Text with `[CsvBooleanValues]` |
| an enum | a dropdown of its names as the writer writes them (`[CsvEnumName]`); anything for `[Flags]` | Text |
| integers | whole numbers in the type's range; for `long` and `ulong`, of at most 15 digits, the digits Excel keeps | General |
| `float`, `double`, `decimal` | numbers in the type's range | General |
| `DateTime`, `DateOnly` | dates from 1900-01-01 to 9999-12-31 | `yyyy-mm-dd hh:mm:ss`, `yyyy-mm-dd` |
| `TimeOnly`, `TimeSpan` | times of day; durations from 0 | `hh:mm:ss`, `[h]:mm:ss` |
| `DateTimeOffset` | as `DateTime` under `DateTimeOffsets = Utc` or `ClockTime`; anything under `Text` | as `DateTime`; Text under `Text` |
| `char` | one character | Text |
| `string`, `Guid`, other types | anything | Text, so that `00123` stays as typed |

- A column's `Format`, or a date member's `[CsvFormat]`, takes the place of the type's format. A `[CsvFormat]` Excel
  can't show makes the column text without a validation, so that users type the member's format. A member with a
  converter gets no validation, and General.
- Excel's dates are its own: `2024-01-15`, `2024-01-15 10:30` and `1/15/2024` are dates, but ISO 8601's
  `2024-01-15T10:30:00` is text, which a date's column refuses.
- Types are known for `WriteSheet<T>`, `AddSheet<T>`, `ToExcel<T>` and templates; another sheet gets only its columns'
  lists and prompts.

A column's `List` (or `[ExcelColumn(List = ...)]`) is a dropdown of its values, in place of its type's validation, and
its `Prompt` is help that Excel shows when a cell of the column is selected, titled with the column's name. Both apply
to any sheet, validated or not:

```csharp
workbook.WriteSheet("Orders", orders, new ExcelSheetOptions
{
    Validate = true,
    Columns = new Dictionary<string, ExcelColumnOptions>
    {
        ["Customer"] = new() { List = customers, Prompt = "A customer from the list." },
    },
});
```

- **Lists.** Each value has 1 to 255 characters. A short list (at most 255 characters joined by commas, and no value
  with a comma or white space at either end) is written in the validation, and Excel matches it in its case; a longer
  one goes in a very hidden sheet, `Lists`, after the workbook's other sheets, and Excel matches it ignoring case. In a
  column of General format, Excel enters a value that looks like a number (`00123`) as a number, which a list of text
  doesn't match: give the column `Format = "@"`.
- **Prompts** have 1 to 255 characters, line breaks and tabs kept; another control character is written as an escape of
  7 characters, which count. A longer prompt throws when the sheet is added, since Excel would drop it.

A validation checks what users type, not what they paste, and a workbook saved by LibreOffice keeps it over the rows it
uses and 1,000 more. So reading the sheet back doesn't trust it: the import reads each cell by its member's type.

### Protection

`Protect` locks the title, the header and every column past the header's, so that users change only the cells below
the header in its columns. They can still resize columns and rows, and sort and filter with `AutoFilter`. `Password`,
of 1 to 255 characters, is asked for to unprotect the sheet; it is stored as Excel stores it, as a SHA-512 hash with a
random salt. `[ExcelSheet]` has no password, since an attribute's text is in the assembly for anyone to read.

- **Protection keeps out slips, not people:** tools remove it, password or not. Check what comes back, as the import
  does.
- A protected sheet can't have a `Table`, since Excel doesn't add rows to a table on a protected sheet, and a `Password`
  needs `Protect`: either throws `ArgumentException`.
- **Large sheets.** `Protect` adds about 3% to 9% to the time of writing a large sheet, since every cell below the
  header, and each empty cell between them, names its unlocked style. A password's hash takes about 22 ms on .NET 10,
  18 ms on .NET 8 and 64 ms on .NET Framework, once a sheet.

### Importing

`ExcelReader.Import<T>` reads a sheet's records as `GetRecords<T>` does. A record that doesn't read is left out, and
gives an error for each of its cells at fault, so that users see every cell to fix at once:

```csharp
var options = new ExcelReaderOptions { Sheet = "Orders", HeaderRow = ExcelHeaderRow.Find<OrderUpload>() };
var result = ExcelReader.Import<OrderUpload>(stream, options, maxErrors: 100);
```

A template with a `Title`, as the one above, has its header in row 2, so its import needs a `HeaderRow`: `Find<T>()`,
which looks for it, or `At(2)`. Without a title, the header is the first row, and needs none.

`ExcelImportResult<T>` has the `Records` that read, in the sheet's order; the `Errors`, by row, then column;
`HasErrors`; and `Complete`, which is `false` when reading stopped at `maxErrors` (1,000 by default), since an upload
of the wrong file can have a million cells at fault. Each `ExcelImportError` says where it is and what is wrong:

| Property | For `abc` in the `Total` column of row 3 |
| --- | --- |
| `Location` | `OrderUpload!D3`; a record's row, `OrderUpload!3:3`, when no one cell is at fault, such as when its constructor throws |
| `Row` | 3 |
| `Column`, `Member` | `Total`, `OrderUpload.Total` |
| `Value` | `abc`, the cell's text: under `Text = Formatted`, as users see it |
| `Message`, `Exception` | the cause's message and the cause, here a `FormatException` |

- **What is checked** is what `T`'s mapping reads: types, enum names, converters and
  [`[CsvValidate]`](records.html#checking-values-csvvalidate). A column's list and its validation's bounds aren't
  checked again; `[CsvValidate]` says what a member takes, as `Region`'s does above. The mapping can take more than
  Excel's validation, such as an enum's name in any case.
- **A column the header lacks** is an error at the header's row (`OrderUpload!1:1`), and no record is read. A header row
  that isn't found gives the same errors, at the row `HeaderRow` names or the closest row its search tried.
- **Empty rows** are skipped, and error cells read as `ErrorCells` says, so that a `#N/A` in a number's column is an
  error of its own. `OnRecordError` isn't called, since every error is in the result.
- **A reader.** `Import<T>(reader)` reads from where a reader stands: a sheet of an open `ExcelWorkbook`, or CSV, whose
  errors have no `Location`, and whose `Row` is the record's number. `ImportAsync` reads asynchronously.
- An upload is an [untrusted workbook](#untrusted-workbooks): one that can't be read throws, as `ExcelReader.FromFile`
  throws.

The import takes `GetRecords`' time for records that read, and each cell at fault adds a few microseconds.

## Trimming and native AOT

The `net10.0` and `net8.0` builds are marked `IsAotCompatible` and `IsTrimmable`. Reading and writing work in trimmed
and native AOT applications: `[CsvRecord]` types use their generated code, and `[ExcelSheet]`, `[ExcelColumn]` and
`[CsvFormat]` are read by reflection over the members that the annotations of `WriteSheet<T>` and `AddSheet<T>` keep.
C#'s `dynamic` and CsvHelper.Linq's queries need code generated at run time, as for CSV
([Target frameworks](target-frameworks.html#trimming-and-native-aot)). `ParallelEnumerate`, the parallel write methods
and `CompressionThreads` work there as anywhere, and so do `.xlsb`, `.xls` and password-protected workbooks.
`Text = Formatted` works as anywhere too, but with `InvariantGlobalization`, which native AOT apps often set, its names
are English.

On .NET Standard and .NET Framework, `DateOnly` and `TimeOnly` don't exist, and an `ExcelFormula` member reads through
`[CsvConverter(typeof(ExcelFormulaConverter))]`.

## Options

`ExcelReaderOptions`, for `ExcelReader`, `ExcelWorkbook` and their readers:

| Option | Default | |
| --- | --- | --- |
| `Sheet`, `SheetIndex` | the first worksheet | The sheet to read. |
| `Range`, `Table`, `DefinedName` | the whole sheet | A block of cells to read. |
| `HeaderRow` | the first row read | Where the header row is. |
| `SkipHiddenRows`, `SkipHiddenColumns` | `false` | Whether hidden rows and columns are skipped. |
| `FillMergedCells` | `false` | Whether a merged range's cells read as its top-left cell. |
| `ErrorCells` | `Text` | How error cells read. |
| `Formulas` | `CachedValue` | What a formula's cell reads as. |
| `Text` | `Raw` | What text a cell reads as: its stored value's, or the text Excel shows. |
| `SignificantDigits` | 15 | The digits `decimal` and integer targets round numbers to. |
| `PoolStrings` | `true` | Whether a column's equal strings are one instance. |
| `Csv` | `CsvReaderOptions.Default` | The options of the readers. |
| `Password` | none | The password that opens an encrypted workbook. |
| `MaxPartSize`, `MaxUncompressedSize` | 256 MiB, 4 GiB | The limits of what a workbook inflates to. |

`ExcelWriterOptions`, for `ExcelWorkbookWriter`:

| Option | Default | |
| --- | --- | --- |
| `Strings` | `Inline` | Where text cells keep their strings. |
| `CompressionLevel` | `Fastest` | The package's compression. |
| `CompressionThreads` | 1 | The threads that deflate the sheets and the shared strings. |
| `RowLimit` | `Throw` | What a record past a sheet's last row does. |
| `LongNumbers` | `Text` | What integers and decimals of more than 15 significant digits become. |
| `DateTimeOffsets` | `Text` | What a `DateTimeOffset` becomes. |
| `OutOfRangeDates` | `Text` | What dates before 1900 and negative durations become. |
| `Links` | `Web` | Which URIs are links. |
| `Sheets` | `ExcelSheetOptions.Default` | The look of a sheet added without options of its own. |
| `Csv` | `CsvWriterOptions.Default` | The options of the sheets' writers. |

`ExcelSheetOptions` (and `[ExcelSheet]`), for a sheet's look:

| Option | Default | |
| --- | --- | --- |
| `Title` | none | A title above the header. |
| `BoldHeader`, `FreezeHeader` | `true` | A bold header that stays in view. |
| `FreezeColumns` | 0 | Columns from `A` that stay in view. |
| `AutoFilter` | `false` | Filter buttons on the header. |
| `Table` | none | The header and rows as an Excel table (`ExcelTableOptions`). |
| `AutoFit`, `MaxAutoFitWidth` | 100, 60 | The records auto-fit measures, and the widest it makes a column. |
| `Validate` | `false` | Each column's validation and format from its member's type. |
| `Protect`, `Password` | `false`, none | Whether the sheet is protected, and the password that unprotects it (not on `[ExcelSheet]`). |
| `Columns` | none | Each column's `Width`, `Format`, `Wrap`, `Hidden`, `List` and `Prompt` (`ExcelColumnOptions`, or `[ExcelColumn]`). |

`ExcelToCsvOptions` has the reader's options (`Excel`) and the CSV writer's (`Csv`). `CsvToExcelOptions` has the CSV
reader's options (`Csv`), the workbook writer's (`Excel`), the sheet's name (`SheetName`) and look (`Sheet`), and
`InferTypes`. `ExcelTemplateOptions` has the workbook writer's options (`Excel`), the sheet's name (`SheetName`) and look
(`Sheet`), which a template validates and protects. `Import` takes the reader's options and `maxErrors`, 1,000 by
default.
