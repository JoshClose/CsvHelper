# CsvHelper.Excel's test corpus

Workbooks written by real producers, for the corpus and oracle tests in `tests/CsvHelper.Excel.Tests/Corpus`. The tests only read these files. `tools/CsvHelper.Excel.Corpus` writes them again on demand, on Windows; it never runs in CI. The basic workbooks were written on 2026-11-02, the typed workbooks and Excel's answers on 2026-11-03, the orders on 2026-11-04, and the messy workbooks, with Excel's answers about every workbook's tables, names, hidden rows and columns and merged ranges, on 2026-11-05; the four from Apache POI's test data are under "Downloads". Excel's answers about the workbooks CsvHelper.Excel writes, which aren't kept here, were written on 2026-11-07, again with their looks on 2026-11-11, again with workbooks converted from CSV on 2026-11-14, and again on 2026-11-22 for sheets without cell references. The display set, Excel's text of its cases, and Excel's own CSV export of every corpus and written sheet were written on 2026-11-17, and the written set's export again on 2026-11-22. Phase 10's other formats, the binary, encrypted and probe workbooks, were written on 2026-11-30 (see "Phase 10's other formats").

```
dotnet run --project tools/CsvHelper.Excel.Corpus -c Release -- all
```

`excel`, `packageassets`, `orders`, `report`, `libreoffice`, `python`, `poi` and `dotnet` write one producer's files each, and so do Phase 10's `excel-binary`, `excel-encrypted`, `libreoffice-xls`, `msoffcrypto`, `poi-xls` and `windows`, each leaving the others' files alone; `downloads` fetches the files `downloads.txt` pins, `compound` lists every compound file with olefile, `decrypted` decrypts every encrypted workbook and checks its plaintext, `formats` asks Excel about number formats, `oracle` about every workbook's cells and `written` about the workbooks CsvHelper.Excel writes (below), `display` writes the display set and asks Excel what it shows, `exports` saves Excel's own CSV export of every sheet of the corpus and the written set (`--set written`, `--set corpus` or `--set formats` makes one set's again and keeps the others'), and `check` only checks them. `all` runs each after the files it reads.

## Excel's answers

`excel-formats.json` (written 2026-11-03 by `formats`, Excel 365 with an en-US interface) records what Excel says through COM about which number formats make a number a date. `Package/NumberFormatsTests.cs` checks CsvHelper.Excel's rules against it.

- **`codes`:** for each of 180 format codes in `tools/CsvHelper.Excel.Corpus/ExcelFormats.cs` (172 of which Excel takes), set on 45306.5 (2024-01-15 12:00) and on 1.5:
  - whether Excel takes the code, and the code as Excel keeps it;
  - whether `Range.Value` is a date, which it is when the format's first section shows a day, a month or a year, and not for a time alone;
  - `CELL("format")`, which is `D6` to `D9` for Excel's four time formats;
  - the text Excel shows for each value. An elapsed-time format shows 1.5 as 36 hours, 2,160 minutes or 129,600 seconds.
- **`cells`:** a workbook the tool writes, with a cell for each built-in number format id from 0 to 163, which Excel opens and answers for the same way. Also a custom date, cell formats with `applyNumberFormat="0"`, and `numFmts` entries that redefine built-in ids.
- **What it showed:**
  - Ids 79 and 81 are times (`mm:ss`, `mm:ss.0`), and 80 is elapsed time (`[h]:mm:ss`).
  - A `numFmts` entry wins over a built-in id.
  - Excel applies a cell format's number format even with `applyNumberFormat="0"`.
  - Only a format's first section decides (`0;yyyy` is a number).
  - A date part wins over elapsed time (`yyyy-mm-dd [h]:mm` shows the hour of the day).
  - Excel refuses lowercase `e+` in a number (`0.00e+00`).

## Excel's reading of the corpus

`excel-oracle/<file>.json` (written 2026-11-03 by `oracle`, and again on 2026-11-05 with the structures below, every cell's answer unchanged) records how Excel 365 reads each corpus workbook, every one but the benchmarks' cross-checks, `excel/packageassets-1695.xlsx`, `excel/orders-1000.xlsx` and `excel/packageassets-report-250.xlsx`, and Phase 10's other formats (`tools/CsvHelper.Excel.Corpus/CorpusSets.cs` says which files are which set's). `--set corpus` answers these again and `--set formats` the other formats, each keeping the other set's answers, and `--out` answers into another folder. `Corpus/ExcelAnswersTests.cs` compares CsvHelper.Excel's reading with it, cell by cell, and `Corpus/StructureAnswersTests.cs` its tables, names, hidden rows and columns, merged ranges and the reads that skip and fill them.

- **How:** Excel opens each workbook read-only, with calculation manual, so that it shows the values the file stores rather than computing its own, and with macros disabled. Columns are widened in memory, so that a number's text isn't `####` for want of room.
- **What:** for each cell of each worksheet's used range that has a value or a formula:
  - `value2`: a text, a number, a boolean, or an error's text;
  - `type`, the type of `Range.Value`: `text`, `number`, `date` (for a format that shows a day, a month or a year), `currency`, `boolean`, `error`, or `empty` for a formula without a value;
  - `text`, the text Excel shows, when it isn't `value2`;
  - `numberFormat`;
  - for numbers, `category` (`CELL("format")`) and `elapsed` (the format's text of a day and a half), which tell a time and an elapsed time from a number, as in `excel-formats.json`;
  - `formula` as Excel shows it, `formula2` when that differs, `hasArray` and `hasSpill`.
- **Structures** (added 2026-11-05), for each worksheet, read before the columns are widened, which would show hidden ones:
  - `hiddenRows` and `hiddenColumns`: the runs Excel hides over the whole grid (`8:8`, `D:XFD`), from `SpecialCells(xlCellTypeVisible)` over every cell, so whatever hides them (a filter, a collapsed group, a height or width of 0, `zeroHeight`, `defaultColWidth`) counts as Excel reads it;
  - `merged`: each cell's `MergeArea`, once per range, in the order of their top-left cells.
- **Names and tables** (added 2026-11-05), for the workbook:
  - `names`: each of COM's `Names`, with `Name` (`Report!Local` for a sheet's own), `RefersTo`, the sheet and address of `RefersToRange` when Excel has a range for it, and `Visible`. A1 of the first visible worksheet is made active first, since a relative name is relative to the active cell. Excel lists a hidden `_xlfn.X` name of `#NAME?` for each newer function a formula stores with its prefix, which no file stores.
  - `tables`: each worksheet's `ListObjects`, with `Name`, `DisplayName`, the address of `Range`, `ShowHeaders`, `ShowTotals` and the column names.
- **Repairs:** a workbook Excel opens only by repairing it is answered as repaired, with the records of Excel's repair log under `repaired` (the log's summary, which names the file's full path, is left out). Only `closedxml/typed.xlsx` needs it.
- **Refused:** a workbook Excel can't open even by repairing it is answered with `refused` alone. Only `openpyxl/messy.xlsx` (see "What the producers write").
- **A busy Excel:** just after opening `google/64450.xlsx`, Excel answers `SpecialCells` with "the application is busy" (`RPC_E_SERVERCALL_RETRYLATER`) while it builds the pivot table's cells; the command asks again until it answers. Only Excel's own failure of a call (`0x800A03EC`) counts as "no visible cell" or "no range", and a sheet without a visible cell must hide its first row or column.

## Excel's reading of written workbooks

`excel-written/<name>.json` (written 2026-11-07 by `written`, Excel 365 16.0 build 20527 at 144 DPI, again on 2026-11-11 with the presentation workbooks and every sheet's look, every Phase 4 cell's answer unchanged, again on 2026-11-14 with the converted workbooks, again on 2026-11-15 with Phase 7's templates, and again on 2026-11-22 for Phase 9's sheets without cell references, every other answer byte for byte as it was each time, and in 2026-11-22's every answer but the workbooks' `sha256`) records what Excel reads in each workbook of the `written` content set: workbooks CsvHelper.Excel writes. `Corpus/WrittenAnswersTests.cs` writes each again and compares.

- **The set:** defined once in `tools/CsvHelper.Excel.Corpus/Written.cs`, which the tests link. Nothing in it depends on the machine: no time zone, no current culture, no clock.
  - `types.xlsx`: every type of Phase 4's "What a field becomes" that .NET Framework has, at its edges (integers to their limits, 15 and 16 significant digits, 17-digit doubles, subnormals, `NaN` and the infinities; dates around 1900-02-29, Excel's last millisecond, before 1900, each `Kind`, half a millisecond; durations, negative ones, offsets as text; booleans, characters, Guids, enums, URIs), and a column whose first value is narrower than a later one.
  - `types-net.xlsx` (.NET only): `DateOnly`, `TimeOnly`, `Half`, `Int128` and `UInt128`, and dates' and times' formats in the invariant culture.
  - `options.xlsx`: `LongNumbers = Number` and `DateTimeOffsets = Utc`.
  - `text.xlsx` and `text-shared.xlsx`: texts that need escaping (CR, CR LF, every C0 control, `_x0041_` and its near misses, U+FFFE, U+FFFF, a lone surrogate, invalid UTF-8), spaces at the ends, numbers stored as text, and a cell of 32,767 code units, with inline and with shared strings.
  - `formulas.xlsx`: formulas written by hand and by a record writer, each with the text Excel should show beside it in a `Shows` column.
  - `names.xlsx`: 18 sheet names Excel opens, among them `Q&A <1>`, `"Quoted"`, `a_x0041_b`, `History`, `TRUE`, `A1`, `=a`, a zero-width space, a full-width letter and 31 code units with an emoji.
  - `newsheet.xlsx`: `RowLimit = NewSheet` with three rows a sheet (the writer's internal limit, set by reflection), and shared strings.
  - `formats.xlsx`: `[CsvFormat]` dates, times, offsets (with `DateTimeOffsets = ClockTime`) and durations in the invariant culture: 13 standard formats and 36 custom ones, translated or not, and a formatted date before 1900.
  - `cultures.xlsx` (.NET only): `[CsvFormat]` and `[CsvCulture]` in en-US, de-DE, fr-FR, ja-JP, pl-PL, en-GB, sv-SE, ru-RU: standard and custom formats, `DateOnly`, `TimeOnly`, offsets, and numbers in ar-SA, fa-IR and others.
  - Those ten are written in Phase 4's look (no bold or frozen header, no auto-fit, no links), so that Phase 5's defaults leave their parts as Excel read them. The other ten are Phase 5's presentation:
    - `look.xlsx`: the default options (a bold, frozen header, auto-fit over 100 rows, links for http, https and mailto), a title over a frozen column, a title over one column, and columns frozen without the header.
    - `columns.xlsx`: columns' Excel formats (thousands, a percent, an exponent, a currency in red, a fraction, leading zeros, a date's, a boolean's text section, text), widths, wrap and hidden columns, from `[ExcelColumn]` and from `ExcelSheetOptions.Columns`, and a column of mixed values in one format.
    - `autofit.xlsx`: auto-fit's widths: later values wider than the first, General numbers, text capped and on one line, two records measured, a bold header wider than its cells, formulas, and dates at midnight.
    - `filters.xlsx`: filters and their hidden `_FilterDatabase` names, under a title in a sheet whose name needs quotes, over a header alone, beside a frozen column.
    - `tables.xlsx`: tables named after their sheets or given, in a style, one given in lower case, or none, without stripes or buttons, header cells renamed as Excel names them, over a header alone, under a title, with `AutoFilter`, and from `[ExcelSheet]`.
    - `merges.xlsx`: ranges merged down a column before the header and while rows are written, down and across after them, past the rows, under a title, and beside a table.
    - `links.xlsx` (`Web`) and `links-all.xlsx` (`All`): links in the `Hyperlink` style and URIs left as text; a shared target, an escaped letter past ASCII, a share, a Windows path, a relative path, a jump within the workbook; in a table and in a column's format and wrap; a header's URI as text.
    - `newsheet-look.xlsx`: `RowLimit = NewSheet` at four rows a sheet, each sheet repeating its title, table or filter, frozen panes and widths.
    - `presentation.xlsx`: every setting together.
  - And four of CSV converted to sheets (Phase 6), with the default look, each sheet written by `ExcelWorkbookWriter.WriteSheet` from a reader of its CSV, and its rows the cells inference should make (a decimal for a number, a date, a boolean, text):
    - `converted.xlsx`: the forms of the design's `infer.csv` (`Csv\_bench\results\phase6\design`), a column each, so that each form alone decides its column's type; `infer.csv` as it is, whose values share a column, which is text; columns of several records (dates alone among dates and times); and columns two records decide, with later fields that don't match.
    - `converted-text.xlsx`: the same forms with `InferTypes = 0`, every field a text cell.
    - `converted-de.xlsx`: a de-DE CSV separated by `;`: decimal commas, an exponent, and numbers in the invariant form and with grouping, which are text.
    - `converted-options.xlsx`: `LongNumbers = Number` and `DateTimeOffsets = Utc`, and a date before 1900, a text cell of its own text, in a column of dates.
  - Phase 7's templates (`tools/CsvHelper.Excel.Corpus/WrittenTemplates.cs`), each with the texts the command types into a copy of it:
    - `template.xlsx`: `ExcelTemplate`'s workbook of an order, a column of each common kind of validation, a list and a prompt by attribute, and a `[CsvValidate]` Excel doesn't know; 44 texts, Phase 7's step 6 probe's.
    - `template-types.xlsx`: every type of the design's table that .NET Framework has, a `bool`'s own values, flags, an offset as text, a translated `[CsvFormat]` and a column's own format, under a title, protected with a password whose salt is fixed (`WrittenWorkbook.Salt`), so that its bytes repeat; 48 texts, one each column takes and one it refuses.
    - `template-types-net.xlsx` (.NET only): `DateOnly` and `TimeOnly`; 7 texts.
    - `template-lists.xlsx`: lists inline and in the very hidden lists sheet (commas, spaces at either end, more than 255 characters), a quote, repeats, a title cut to 32 characters, a prompt of two lines, and a prompt alone, its sheet named `Lists`, so that the lists sheet is `Lists2`; 18 texts.
    - `template-prefilled.xlsx`: orders to edit, `WriteSheet<T>` validated and protected under a title with a password; 4 edits.
- **How:** the command writes each workbook into a temporary folder and Excel opens it read-only, with calculation automatic, since the writer's formulas have no cached values, and with macros disabled. The columns keep the widths written, so that a value its column is too narrow for shows as `########`. Each workbook's window is given a size before its panes are read, since an invisible Excel lays out a workbook opened after the first in a window with no room, and then reports a frozen split clipped to it. Excel's own AutoFit runs last, on each column. No workbook is kept: the tests write them again.
- **What:** for each workbook:
  - `sha256`: the SHA-256 of its parts, each entry's name and inflated bytes with their lengths, in the package's order. The file's own bytes differ between runtimes, since deflate does (zlib-ng on .NET 9 and later, zlib on .NET 8, .NET Framework's own).
  - `cultures` and `cultureData`, for `cultures.xlsx` alone: the cultures it reads, and a fingerprint of their data as the runtime had it (patterns, separators, designators, names, numbers' signs).
  - `dpi`: the screen's, which Excel's column widths depend on.
  - `os`: the system the workbooks were written on, whose ICU .NET reads culture data from on Windows. There a fingerprint that differs from `cultureData` fails rather than skips, so that a change to the fingerprint can't leave `cultures.xlsx` uncompared everywhere.
  - `refused` or `repaired`, as for `excel-oracle` (no workbook needed either).
  - `names`: the workbook's defined names, as in `excel-oracle`.
  - for each worksheet:
    - its `name`, its `used` range, the `widths` (`ColumnWidth`) of the columns to the used range's last, and its `cells` as in `excel-oracle`;
    - its look: `freeze` (the rows and columns frozen), `filter`, `tables` (name, range, style, stripes, buttons and columns), `merged`, `links` (each one's cell, `Address` and `SubAddress`), `hiddenColumns`, `standardHeight` and the rows of other `heights`, and `looks`: each cell's bold, size, font, underline, colour, cell style, wrap, and for a cell without a value its number format, where they aren't Normal's, from row 1 to the row below the used range;
    - `autoFit`: each column's width at Excel's own AutoFit.
- **The templates** (added 2026-11-15): for each sheet of a template's workbook, its visibility (the lists sheet's very hidden, `2`), its protection and what it allows, whether a wrong password unprotects it and then the set's, each cell's validation (type, operator, formulas, alert, prompt and title) and the cells not locked, from row 1 to the row below the used range and in row 1,048,576. A sheet with a password is never asked to unprotect without one, which opens Excel's dialog. Then the command opens a copy of the workbook, types each text of the set's matrix as typing enters it (`Range.Formula`, which no validation stops, as pasting isn't stopped), records under `filled` what each probe became and whether its cell's validation takes it (and under `goodRefused` any good text refused), and saves the copy as Excel saves it, into `excel-written/filled/`, without the Office account's name and from a public folder, as the producers save theirs. The filled copies aren't corpus workbooks: `Corpus/TemplateAnswersTests.cs` reads them, and the corpus's own tests leave them out.
- **The tests:**
  - Each workbook written again, synchronously and asynchronously, must have the parts Excel read; otherwise the writer or the set changed, and the message says to run `written` again. On .NET Framework the eight workbooks it has are the same parts as on .NET. On a runtime whose culture data isn't the fingerprint's (another ICU), `cultures.xlsx` isn't compared, and the tests say so in their output.
  - Every cell Excel read is compared with what the set wrote, by rules of the test's own from each value and its column's format and culture: values and types exactly; the text Excel shows of every value in a member's format, against .NET's text of it (the translation's oracle), and of the writer's own date, time and duration formats; booleans' and formulas' text. A formatted value is a typed cell when its format is one Excel shows the same (the test lists those it can't, by Phase 4's rules) and its text reads back, from 1900-01-01, to the same text; otherwise it is text.
  - Each cell's number format against the code written, and each column's width against the width written, as Excel converts it at the answers' DPI (0 for a hidden column). A value in a column's Excel format shows the text the set gives for it, and no typed cell shows `########` but those listed.
  - Each sheet's look against what its settings say, by Phase 5's "What a sheet gets": panes, filter, tables, merged ranges, links and their addresses, hidden columns, the title's and wrapped rows taller than standard, and every cell's look, the filters' hidden names too.
  - Each auto-fitted column at least as wide as Excel's own AutoFit makes it, and at most a tenth and half a character wider, but those listed.
  - ClosedXML reads the same look in the workbook as Excel, but for what it doesn't decode.
  - LibreOffice, where installed (CI installs it), shows each cell as Excel does: text by its whole text, numbers in General by value, the rest by the text shown. `names.xlsx`, whose sheet names can't all be file names, is converted to `.xlsx` and read back instead. Every workbook converted to `.xlsx` keeps the look Excel shows, but where LibreOffice does its own way (a merged range's cells, fonts for East Asian text, wrap for text with a line break, its spelling of codes, targets against its own folder).
- **What Excel showed:** all ten opened as they are. Of 210 formatted cells in `cultures.xlsx`, 198 are typed, and of 161 in `formats.xlsx`, 125; the others are formats that aren't translated, two weekdays (`ddd MMMM yyyy`) that aren't the 1st's, so their text reads back as no date, and the date before 1900. Excel shows the text .NET writes but in these cells:
  - ja-JP's abbreviated month (`[$-411]mmm`) as its number alone (`1`, where .NET writes `1月`);
  - ICU's de-DE March, `Mär`, as `Mrz`;
  - a subnormal double as 0;
  - a later value wider than its column's first, as `########` (decision 14), which `types.xlsx` holds on purpose, as does `formats.xlsx`, whose first value of a column is text (before 1900), so that the column gets no width;
  - in `newsheet-look.xlsx`, two values the widths of the first sheet's two records are too narrow for, since that sheet fills before auto-fit's held rows end.
- **A duration of Excel's last serial (2,958,466 days) or more** shows `########` at any width in Excel, so the writer writes it as text, as `OutOfRangeDates` says (step 7): `TimeSpan.MaxValue` in `types.xlsx` and `autofit.xlsx` is text, and Excel shows it.
- **What Excel showed of the look:** every presentation workbook opened as it is, and every sheet looks as its settings say: no difference is listed. Auto-fit's widths are as wide as Excel's AutoFit or a little wider, but where auto-fit counts otherwise by design (the text cap, held rows, formulas, dates at midnight, a title over one column, `NewSheet`'s widths).
- **LibreOffice 26.8.2.2** shows Excel's text but: serials before 61 a day earlier (its 1900 system has no 1900-02-29); a CR in text with an LF as LF; `_xHHHH_` in formulas undecoded; a missing sheet as `#NAME?`; a percent's result as `2.00%`; `A/P` in lower case; `AM/PM` under `[$-407]` as `vorm.` and `nachm.`; a value its column is too narrow for; ja-JP's and de-DE's months as .NET writes them; and a boolean in a number format as 1 or 0. It keeps the look but for its own ways above, and writes a file's or a relative target against the folder it saves in, and a jump within the workbook as a link to its own file.

## GridCraft's reading

ArtCraft's GridCraft, a spreadsheet application that reads workbooks as Excel does, is another product the tests compare with Excel's answers, as LibreOffice is (added 2026-11-14, with GridCraft 0.18.0). Nothing of it is kept here: `Corpus/GridCraftTests.cs` asks it during the run, where it's installed (`CSVHELPER_GRIDCRAFT`, else `C:\Program Files\GridCraft\gridcraft-cli.exe`), and is skipped elsewhere; CI doesn't install it.

- **How:** `gridcraft-cli run --in <file> --script <file>` opens a workbook headless and runs its MCP's commands, a line of JSON out for each: `sheet.read` for each worksheet's cells with a value, then `cell.get` for each of them and each cell Excel answered about (type, value, text as shown, formula, number format, link). `info --json` gives each worksheet's panes, filter, tables and merged ranges, and the names, and `convert` to JSON the hidden rows and columns. A run of every test takes about 8 seconds.
- **What:**
  - every corpus workbook with Excel's answers: each cell, against `excel-oracle`, and the merged ranges, hidden rows and columns, tables and names;
  - every workbook of the written set as the run writes it, the converted ones among them: each cell, against `excel-written`, and its panes, filter, tables, merged ranges, hidden columns, links and names;
  - `Conversion/RoundTripTests.cs`' workbooks converted from CSV: each cell's value and type by the test's own rules, beside ClosedXML's and ExcelDataReader's.
- **The comparison** allows for how each reports a cell: a type by its family (Excel's `date` and `currency` are numbers); a format's code without `\`, quotes and case, which Excel's `NumberFormat` drops or changes, and an xf without a code as General; `#` signs of any length; Excel's `Text`, which stops at 8,221 characters; a table without a style; and a link's address and fragment as one target. GridCraft recalculates every formula when it opens a workbook and can't show a cached value, which Excel's answers about the corpus are, so a corpus formula's value isn't compared.
- **What GridCraft 0.18.0 showed:** it reads every cell as Excel does but where the tests list, each with its reason:
  - General's `0.00001` and `0.0000001` as `1E-05` and `1E-07`, and a minus sign counted in its 11 characters;
  - General for the built-in format ids Excel maps by its locale (27–36, 50–58 and 59–81), and the specification's codes for 37 and 47 (`mmss.0`);
  - day and month names in English under `[$-407]`, `[$-40C]`, `[$-411]` and `[$-415]`;
  - a boolean without its format's text section; `[h]` after a date as the hours since 1900; the 1904 system's negative serials as `########`;
  - a Strict workbook's `dateCompatibility="0"` ignored; a pivot table's cells, which Excel builds, empty;
  - a legacy array formula's other cells without a formula, a structured reference within its own table with the table's name, and a formula's line breaks dropped;
  - the largest double written past its range (Excel's `#NULL!`) as no value, and a subnormal (Excel's 0) kept; white space kept around a text without `xml:space="preserve"`;
  - `_xHHHH_` undecoded in a formula's strings and its `str` value, and `_x005F_` in a sheet's name;
  - no hidden row past the file's last that a default height of 0 hides, nor one of height 0 without `hidden`; no built-in or `_xlfn.` name, and a deleted sheet's range as `=#REF!`; a link to a file as its `file:` URI;
  - and the written set's text at any width, where Excel's answers show `########` or General narrowed to the column.
  - The round trips' workbooks read as the tests expect, every cell.
- **What GridCraft 0.19.1 changed** (installed 2026-11-16, listed 2026-11-17): the same, and it puts Excel's implicit intersection operator in three legacy formulas that could give an array, `=@(B2:B3 C2:C3)`, `=@FILTER(…)` and `=@NOSUCHFUNC(1)` (14 cells). Excel's `Formula2` has one there too (`=@B2:B3 C2:C3`, without the parentheses), and in `=@NOSUCHNAME` and an `XLOOKUP` without `_xlfn.`, which GridCraft leaves alone; its `Formula`, which its answers give, has none. The lists follow the version installed, so 0.18.0 now fails those 14.

## Excel's display of number formats

Phase 8's step 7 (written 2026-11-17, Excel 365 16.0 build 20527 in en-US, with `.` and `,`) records the text Excel shows, for the reader's `ExcelText.Formatted`. Three sets of answers, which `Corpus/DisplayAnswersTests.cs`, `ShownCorpusTests.cs`, `ExportAnswersTests.cs`, `GridCraftDisplayTests.cs` and `LibreOfficeCultureTests.cs` compare with it.

- **`display/`, the display set** (`display`): the workbooks of Phase 8's probes of number formats (`Csv\_bench\results\phase8`: the design's, steps 3's and 4's, and step 7's halves of seconds and their truncation), written again by `tools/CsvHelper.Excel.Corpus/python/display.py` with the probes' own cases, part for part, a sheet a workbook, since Excel holds 200 to 250 custom formats in one. 44 workbooks, 10,639 cases, each a cell C*n*: column A names the case, column B holds its code as text (or `id 14` for a built-in id, which the styles don't define), and C the value, a number, a text, a boolean or an error. A workbook named `…1904` is in the 1904 date system. The codes Excel refuses are left out, and with them two sheets that had no other (`exponents5`, `length7`). Every entry has the same time, so the files' bytes repeat.
- **`excel-display.json`** (`display`): Excel's version and separators, and for each case, a line each, its row, its code or built-in id, its value's kind and text, `text` (`Range.Text` with column C 255 characters wide), `numberFormat` where Excel's isn't the code written, and `export`, the case's field in Excel's own "CSV UTF-8" export of the workbook, where it isn't `text`. The tool checked the answers against the probes' own: every export is the same, and `Range.Text` differs only where the probes' column was narrower (fills repeated to it, General shortened, `#` where a text didn't fit).
- **`excel-csv/<file>.json`** (`exports`): Excel's own "CSV UTF-8" export of every worksheet of the 39 corpus workbooks with Excel's answers (it refuses `openpyxl/messy.xlsx` here too) and of the 29 workbooks of the written set (281 sheets), Excel showing a hidden sheet first, since it exports the active one. Each sheet's name, used range (the export starts at its top-left cell), whether the file began with a byte-order mark (all did), and the CSV's text. The corpus opens with calculation manual and without `CalculateBeforeSave`, which would otherwise recalculate the formulas when saving and export Excel's values rather than the file's; the written set with calculation automatic. A written workbook's export holds its parts' SHA-256, as `excel-written/` does, and `cultures.xlsx`'s the fingerprint of its culture data. The written set's exports were made again on 2026-11-22 (`--set written`), for Phase 9's sheets without cell references: every CSV as it was, and only the hashes changed.
- **Which text counts** (Phase 8's decision 17): `Range.Text`, but the export where the column's width changes `Range.Text` (a `*` fill repeated to the width, General shortened, `#` where the text doesn't fit, a text cut at 8,221 characters). Where Excel shows `#` at any width, it can't show the value, and the reader shows `Raw`'s text (decision 5).
- **The tests:**
  - `DisplayAnswersTests`: every case read through `Formatted`, sync and async, shows Excel's text but for 231 listed by cause on .NET (201 on .NET Framework): `[DBNum]`, calendars and numeral systems, Japanese eras (decision 8); ICU's names (decision 9, .NET only); empty text through a text section (decision 13); fixed denominators past 32,768, elapsed time after a date part, General in a date and `[s] m`, which the renderer can't read; and four doubles that show a unit more or less in Excel than its arithmetic, as step 7 fitted it, gives.
  - `ShownCorpusTests`: `excel-formats.json`'s codes (166, over a date and a duration) and built-in ids (168), each cell of the 38 corpus workbooks Excel opens, and each cell of the written set, read through `Formatted`, show Excel's text, but where listed: the cells `ExcelAnswersTests` and `WrittenAnswersTests` list for their values, `yyyy-mm-dd [h]:mm`, which the renderer can't read, the written set's formulas without cached values, and the text of 32,767 characters, which `Range.Text` cuts and the export leaves out.
  - `ExportAnswersTests`: every worksheet of the three sets converted by `ExcelConvert.ToCsv` from a `Formatted` reader writes Excel's export's fields, compared as records, cell by cell from the used range's top-left cell, so the byte-order mark, quoting and used range don't count (Phase 6). It differs where `ShownCorpusTests` lists, and in the display set for decision 18's Buddhist years, which the export writes as Gregorian ones, and Thai names, which it writes in English.
  - `GridCraftDisplayTests` (where GridCraft is installed): GridCraft 0.19.1 differs from Excel in 2,384 of the display set's cases, each listed under one of 22 causes (as its fractions are the closest, its conditions drop minus signs, ids 27 to 36 and 50 to 81 are General, a fill is a space, locale codes name in English, halves round by the double's own value).
  - `LibreOfficeCultureTests` (LibreOffice is installed in CI): the display set's `builtins` sheet exported by LibreOffice in de-DE, fr-FR and ja-JP, through a profile whose locale is set, against the reader in that culture, for what follows the culture (decision 7): the number ids' separators, the short date of ids 14 and 22, and the currency ids. They agree but for fr-FR's group separator (U+202F in .NET's data, U+00A0 in LibreOffice's), ICU's full-width yen, and LibreOffice's figure spaces for `?`.

## The typed workbook

Defined once in `tools/CsvHelper.Excel.Corpus/Typed.cs`, which `spec` doesn't print; the tool hands it to the Python and Java scripts as JSON. Each producer writes as much of it as its library can.

- **"Dates":** a number in each built-in date, time and duration format id, set by id, which Excel can't do; 29 format codes of dates, times and numbers with literals; four elapsed-time codes; durations around zero and past a day; serials around the date systems' limits (0, 0.5, 1, 59, 60, 61, the last day and millisecond, past it, -1, a day's last nanosecond, a millisecond and less), shown to the millisecond; and dates written as dates, from 1900-01-01 to 9999-12-31.
- **"Numbers":** integers to 2^63, 17-digit doubles, the largest and the least normal double, exponents, booleans, the seven classic errors as constants and as formulas' results (and `#CALC!`), and texts that look like values (`00123`, `1E5`, `TRUE`, `#N/A`, a date, spaces around a number).
- **"Formulas":** data in A1:E5, K and L, and formulas over it:
  - filled down rows 8 to 12, and right rows 14 to 16, so that Excel writes shared formulas: relative, absolute and mixed references, ranges, whole rows and columns, another sheet's quoted references, the defined name `Rate`, `LOG10`, and strings with references in them;
  - a legacy array (`{=A1:A3*2}`), a spill (`SEQUENCE(3)`), a reference to it (`H14#`) and a newer function (`XLOOKUP`);
  - a reference copied off the grid (`#REF!*2`), a formula with a line break, and one with a line break in its result;
  - the table `Orders` with a calculated column (`[@Qty]*[@Price]`) and a total over it.
- **"Other Sheet":** the cells the formulas refer to by a quoted sheet name.

## The messy workbook

Defined once in `tools/CsvHelper.Excel.Corpus/Messy.cs`, handed to the Python and Java scripts as JSON. A report laid out for people, and every structure Phase 3 reads: merged cells, hidden rows and columns, tables and defined names. Each producer writes what it can.

- **Sheets, in tab order:** "Report", "Chart" (a chartsheet, before "Tables" so that sheets' indexes count it), "Tables" and "Filtered".
- **"Report":** a title merged across B1:G1, a note, an empty row, the header at B4 with column D (Code) hidden, regions merged down column B (B5:B7, B8:B10, B11:B12, B13:B14), a block merged over C11:D12 into the hidden column, row 8 hidden (the top-left cell of South's region), rows 13 and 14 in a collapsed group, and a totals line of `SUM` formulas.
- **"Tables":** Sales (A1:C5) with a totals row that labels its first column and sums Qty; NoHeader (E3:F4) with its header row hidden, its names only in the table part; Wrapped (H1:I3) with a line break in a column name; and Away (C8:D10).
- **"Filtered":** A1:C10 under a filter that hides kind `b`, with row 6 empty; every row from 11 hidden (`zeroHeight`) and every column from D. Excel writes the empty row 6, which it shows; a producer that leaves the row out hides it, since `zeroHeight` hides the rows a sheet lacks.
- **Defined names:** the workbook's `Data`; `Local` as the own name of Report and of Tables; a relative name (`Report!B5`), a union, a constant, a formula, an `OFFSET` range, a 3-D reference, whole columns and whole rows, a name to a deleted sheet (Excel makes a sheet, names its cell and deletes it), a hidden name, a table reference (`Sales[Qty]`), and Report's print area and print titles. The filter adds Filtered's `_FilterDatabase` where the producer writes one.

## The basic workbook

Every producer writes the same content, defined once in `tools/CsvHelper.Excel.Corpus/Basic.cs`. `spec` prints it as JSON, which the Python script reads. Each producer writes as much of it as its library can.

- **Sheets, in tab order:**
  - "Data";
  - "Chart", a chartsheet;
  - "Hidden" (hidden);
  - "VeryHidden" (very hidden);
  - "Q1 Orders", a typed table;
  - "Bob's";
  - "日本語".
- **"Data":** a row per kind of value, labelled in column A:
  - text, integers, decimals, negatives, `1E-05` and a 17-digit double;
  - booleans;
  - `#N/A` and `#DIV/0!` from formulas;
  - a gap mid-row, a short row, an empty row (14), and a block from column C;
  - emoji, spaces around a text, a line break, U+0001, a literal `_x0041_`, `&<>"'`, and 32,767 characters;
  - rich text, and a phonetic run;
  - formulas with number, text and error results, and a shared formula down B28:B30;
  - dates, a date and time, a time alone, and a custom date format.

## Phase 10's other formats

Phase 10's `.xlsb`, `.xls` and encrypted workbooks (written 2026-11-30): Excel's binary saves of the content sets, Excel's probes of what the binary formats store their own way, and encrypted workbooks from five producers, each made again by the corpus tool from the checks of 2026-11-20 (`Csv\_bench\results\phase9-10\heavy`: `p10-excel` and `p10-poi-crypto`), whose files the remade ones were compared with, record by record (below). Excel was 365 16.0 build 20625, where the files before them were build 20527. The table under "Files" says how each is made.

- **The probes** (`excel-binary`), each built in the session and saved as `.xlsx` (or `.xlsm`), `.xlsb` and `.xls`:
  - `hidden`: `Rows` hides row 3 by `Hidden`, row 5 by a height of 0, rows 9 and 10 by a collapsed group, and the empty rows 20 and 22 each way, with row 7 taller; columns B and H by `Hidden` and D by a width of 0. `Tail` hides every row from 11 and every column from D, and `Standard` sets the standard width to 0.
  - `errors`: every error value `CVErr` takes (2000 to 2043 and 2045 to 2050; Excel refuses the rest), and formulas that give `#SPILL!`, `#CALC!`, `#FIELD!` and the classic errors.
  - `fill`: formulas filled down and right, assigned to a range at once, copied, a legacy array, a spill and a data table, which Excel writes as shared formulas with `PtgExp`, arrays and tables.
  - `text`: 62 formulas and 5 spills, the decompiler's oracle: numbers, spaces and line breaks, newer functions, `LET` and `LAMBDA`, names, structured and 3-D references, with the table `Orders` and the name `Rate`. Excel refuses `=SUM (K1:K3)`, whose cell is empty.
  - `dialog`: a worksheet, a dialog sheet, an Excel 4.0 macro sheet and an international macro sheet.
  - `hidden-norow.xls`: `hidden.xls` with the `Row` records of `Rows`' row 2 and `Tail`'s row 5 taken out, their cells kept, and what points past them fixed as Excel writes it (`BoundSheet8`, `Index`, the two `DBCell`s), in Windows' compound file: whether Excel hides a row with cells but no `Row` record where the default row height hides missing rows (`Tail`), and shows one where it doesn't (`Rows`).
- **The twins:** `excel/hidden.xlsx`, `errors.xlsx`, `fill.xlsx`, `text.xlsx` and `dialog.xlsm`, the probes' Open XML saves, and `poi/tiny.xlsx`, which `encrypted/poi-tiny-agile.xlsx` encrypts, are the plain twins of the binary and encrypted files. The corpus tests leave them out of the corpus workbooks, with `excel/encrypted.xlsx` and `encrypted/`, until the steps that read their copies. `excel/basic.xls` is `encrypted/excel.xls`'s twin.
- **The passwords:** `secret`, but `encrypted/excel-velvet.xls` and `velvetsweatshop.xlsx` (`VelvetSweatshop`, Excel's default password; `excel-velvet.xls`'s structure is protected with `secret`), `excel-unicode.*` (`pässörd😀`: `ä`, `ö` and U+1F600, a supplementary character), `excel-long.*` (255 `a`s) and `xor-encryption-abc.xls` (`abc`). `tools/CsvHelper.Excel.Corpus/Encrypted.cs` lists each encrypted workbook's producer, encryption, password and twin.
- **`compound.json`** (`compound`): olefile 0.47's listing of every compound file, opened with `raise_defects=DEFECT_INCORRECT`, so that a defect such as a stream shorter than its size fails rather than reading short: each file's SHA-256, version, sector size and root class, and each storage and stream, with its size and SHA-256.
- **`excel-encrypted.json`** (`decrypted`): each encrypted workbook's SHA-256, producer, encryption, password, twin and the twin's SHA-256, and its plaintext's SHA-256: POI's for a package, the oracle of the Office-made ones (a producer's encryption of known bytes must give back its twin's, and Windows' copies `excel/encrypted.xlsx`'s), and msoffcrypto-tool's (verification off) as a second opinion, which fails on AES-192, MD5, CFB and ciphers other than AES; for an `.xls`, msoffcrypto-tool's, with its decrypted `Workbook` stream's.
- **Against the files of 2026-11-20:** LibreOffice's `.xls` are byte for byte as before, and its encrypted `typed` decrypts byte for byte as before; POI's, msoffcrypto-tool's and Windows' files decrypt to the same bytes, with the same parameters and layouts. The rest differ only in what changes between saves: times, revision and document ids, the window, a chart's axis ids, the chart records LibreOffice encrypts against the rule, Excel's build (in `BrtFileVersion` and the tables' `Feature11` and `List12`), bytes Excel leaves uninitialized (`Formula.chn`, a text result's unused bytes, `PtgMemArea`'s, an `AutoFilter`'s unused value, reserved bits of chart records and of `BrtCsProp`, a dialog's text box ids, a `TxO`'s unused run fields), Excel's calculation state at the save (`Uncalced`, `BrtCalcProp`, `calcCompleted`), the structure password (`secret` against `secret3`), HSSF's `WriteAccess` and POI's author (below), and the random key material of every encryption.

## Privacy

The files are public, and producers record personal data: Excel recorded the Office account's email address as the author, and the folder the file was saved in.

- Excel saves with "remove personal information" set, into `%PUBLIC%\CsvHelper.Excel.Corpus`, and the tool then copies the file, which keeps Excel's bytes.
- The other producers get the author `CsvHelper.Excel.Corpus`. POI's HSSF writes the system's user name into an `.xls`'s `WriteAccess` record, which `PoiXls.java` sets to `CsvHelper.Excel.Corpus` too.
- The downloaded files were chosen from POI's test data because none of them names a person or holds an email address. One Excel for Mac file was passed over for the email address its threaded comment records, and POI's six other encrypted test files for the person each names in its `creator`, `lastModifiedBy` or `author`; their quirks are made in the tests instead.
- Every command ends with a check of every part of every file here: as UTF-8, Latin-1 and UTF-16. It fails on the user's or machine's name, the profile folder, or any email address.
- The check can't see inside an encrypted workbook. `decrypted` decrypts each one and checks its plaintext, and the check then fails on an encrypted file (a compound file with an encrypted package, or an `.xls` with `FilePass`) whose SHA-256 `excel-encrypted.json` doesn't record as checked.

## Files

| Files | Producer | How |
| --- | --- | --- |
| `excel/basic.xlsx`, `date1904.xlsx`, `strict.xlsx` (Strict Open XML), `macro.xlsm`, `template.xltx` | Excel 365, 16.0 build 20527 | COM automation (late bound) builds the workbook, then `SaveAs` with file formats 51, 51 (after setting `Date1904`), 61, 52 and 54 |
| `excel/binary.xlsb`, `encrypted.xlsx` (password `secret`), `legacy.xls` | Excel, the same way | file formats 50, 51 with a password, and 56 |
| `excel/packageassets-1695.xlsx` | Excel | NCsvPerf's `PackageAssets.csv` opened with `Workbooks.OpenText`, every column as text, and saved. See "Downloads" for the CSV's source. |
| `excel/orders-1000.xlsx` | Excel | The typed benchmark's first 1,000 orders (`bench/CsvHelper.Benchmarks/ExcelOrders.cs`, which the tool links), entered in one assignment of `Range.Value2`: numbers, booleans, text, and dates as serials in `yyyy-mm-dd hh:mm:ss`. The text columns' formats are cleared after, since Excel gives text such as the Guid `54e5160b-...` the scientific format as it would when typed. `Bench/ExcelTypedWorkbookTests.cs` checks the benchmark's writer against it. |
| `excel/packageassets-report-250.xlsx` | Excel | NCsvPerf's first 250 lines laid out as the report benchmark's report (`bench/CsvHelper.Benchmarks/ExcelReport.cs`, which the tool links), built as a user would: the text format on the header, the regions and the fields, the cells in one assignment of `Range.Value2`, a title merged across, the regions merged down each 100 rows, a table over the keys and the fields (Excel merges no cells in a table), and the keys' column and every 50th data row hidden. Making the table widened the columns whose header doesn't fit beside its filter button. `Bench/ExcelReportWorkbookTests.cs` checks the benchmark's writer against it. |
| `libreoffice/basic.xlsx`, `basic-ooxml.xlsx` | LibreOffice 26.8.2.2 | `soffice --headless --convert-to` from `excel/basic.xlsx`, with the "Calc MS Excel 2007 XML" and "Calc Office Open XML" filters, in a throwaway profile |
| `openpyxl/basic.xlsx` | openpyxl 3.1.5, Python 3.14.10 | `python/corpus.py`, in a venv outside the repository with the versions of `python/requirements.txt`, run with `-I` |
| `xlsxwriter/basic.xlsx`, `constant_memory.xlsx` | XlsxWriter 3.3.1 | the same script; the second with `constant_memory` |
| `pandas/openpyxl.xlsx`, `pandas/xlsxwriter.xlsx` | pandas 3.1.0 | the same script: a data frame per sheet, with each engine named |
| `poi/xssf.xlsx`, `poi/sxssf.xlsx` | Apache POI 6.0.0, on Java 25 (Eclipse Temurin 25.0.5+8) | `java/Corpus.java`, run by a JDK unpacked from its zip into `%LOCALAPPDATA%\CsvHelper.Excel.Corpus`, with the jars of `java/jars.txt` from Maven Central, each checked against its pinned SHA-256. XSSF writes the first, and SXSSF, POI's streaming writer, the second. POI's evaluator computes the formulas' results. |
| `google/64450.xlsx`, `google/66365.xlsx` | Google Sheets | downloaded from Apache POI's test data (see "Downloads"). Google Sheets writes no `docProps`, a theme named "Sheets" and Arial as the default font. The first has a pivot table and a chart; the second an array formula. |
| `excel-mac/github-321.xlsx`, `excel-mac/test_conditional_formatting.xlsx` | Excel for Mac ("Microsoft Macintosh Excel", app versions 16.0300 and 15.0300) | downloaded from Apache POI's test data: 17-digit numbers with and without a format, and text and numbers with formulas and conditional formats |
| `closedxml/basic.xlsx` | ClosedXML 0.105.1 | the tool, with formulas evaluated before saving |
| `openxmlsdk/basic.xlsx` | DocumentFormat.OpenXml 3.5.1 | the tool, building each part from the SDK's elements, with Excel's formula results |
| `epplus/basic.xlsx` | EPPlus 4.5.3.3, the last LGPL version | the tool, with its calculation engine for the formulas |
| `miniexcel/basic.xlsx` | MiniExcel 1.46.0 | the tool, from rows of values by column letter |
| `spreadcheetah/basic.xlsx` | SpreadCheetah 1.28.0 | the tool, a streaming writer, with Excel's formula results |
| `largexlsx/basic.xlsx` | LargeXlsx 2.0.2 | the tool, a streaming writer, with Excel's formula results |
| `excel/typed.xlsx`, `typed-1904.xlsx`, `typed-strict.xlsx` | Excel 365 | COM automation builds the typed workbook: values and formats, then the table and the name, then the formulas, `FillDown` and `FillRight` over the fills, and `Range.Copy` for the reference off the grid; `SaveAs` with file formats 51, 51 (after setting `Date1904`) and 61 |
| `libreoffice/typed.xlsx` | LibreOffice 26.8.2.2 | converted from `excel/typed.xlsx` with "Calc MS Excel 2007 XML" |
| `openpyxl/typed.xlsx`, `typed-isodates.xlsx` | openpyxl 3.1.5 | `python/corpus.py`; the second with `iso_dates`, which writes dates as `t="d"` |
| `xlsxwriter/typed.xlsx` | XlsxWriter 3.3.1 | `python/corpus.py`, with `use_future_functions`, the formulas' results given, and the table by `add_table` |
| `poi/typed.xlsx` | Apache POI 6.0.0 | `java/Corpus.java` with XSSF, each formula evaluated on its own |
| `closedxml/typed.xlsx` | ClosedXML 0.105.1 | the tool, with formulas evaluated before saving |
| `excel/messy.xlsx` | Excel 365 | COM automation builds the messy workbook as a user would: each table's cells and then the table (`ListObjects.Add`, then `ShowTotals` and `ShowHeaders`), the other cells, `Merge`, hidden columns and rows, `Group` and `Outline.ShowLevels`, `AutoFilter`, rows and columns hidden to the grid's end, the chartsheet, and the names (`Names.Add`, a worksheet's own for its names) with Report's A1 active; file format 51 |
| `libreoffice/messy.xlsx` | LibreOffice 26.8.2.2 | converted from `excel/messy.xlsx` with "Calc MS Excel 2007 XML" |
| `openpyxl/messy.xlsx`, `xlsxwriter/messy.xlsx` | openpyxl 3.1.5, XlsxWriter 3.3.1 | `python/corpus.py` |
| `poi/messy.xlsx` | Apache POI 6.0.0 | `java/Corpus.java` with XSSF |
| `closedxml/messy.xlsx` | ClosedXML 0.105.1 | the tool, with formulas evaluated before saving |
| `excel/typed.xlsb`, `typed.xls`, `typed-1904.xlsb`, `typed-1904.xls`, `messy.xlsb`, `messy.xls` | Excel 365, 16.0 build 20625 | `excel-binary`: the committed `.xlsx` opened read-only, with calculation manual and without calculating before the save, and saved with file formats 50 and 56 (the compatibility check off), so that its formulas are written as a re-saved workbook's are: in full in `.xlsb`, and in `.xls` flagged shared without `PtgExp` |
| `excel/hidden.xlsx`, `hidden.xlsb`, `hidden.xls`, `errors.xlsx`, `errors.xlsb`, `errors.xls`, `fill.xlsx`, `fill.xlsb`, `fill.xls`, `text.xlsx`, `text.xlsb`, `text.xls`, `dialog.xlsm`, `dialog.xlsb`, `dialog.xls` | Excel 365 | `excel-binary`: the probes (see "Phase 10's other formats"), built in the session and saved with file formats 51 (52 for `dialog`), 50 and 56 in turn |
| `excel/hidden-norow.xls` | the tool, from Excel's `hidden.xls` | `excel-binary`: the `Row` records of two rows taken out of the `Workbook` stream, and the stream written into a copy of the compound file that Windows' `StgCreateStorageEx` makes |
| `excel/basic.xls` | Excel 365 | `excel-encrypted`: `excel/basic.xlsx` opened read-only, as above, and saved with file format 56: the twin whose records `encrypted/excel.xls`'s decrypted `Workbook` stream has but for `FilePass`, the offsets it moves and bytes Excel leaves uninitialized (`excel/legacy.xls`, built in its own session, differs from it in fonts, formats and more) |
| `encrypted/excel.xlsb`, `excel.xls` | Excel 365 | `excel-encrypted`: `excel/basic.xlsx` opened as above and saved with file formats 50 and 56 and the password `secret`: agile (AES-256, SHA-512, 100,000 spins) and RC4 CryptoAPI (128-bit) |
| `encrypted/excel-velvet.xls` | Excel 365 | `excel-encrypted`: a workbook of one cell whose structure is protected with the password `secret`, saved with file format 56, which Excel encrypts with binary RC4 and its default password, `VelvetSweatshop` |
| `encrypted/excel-unicode.xlsx`, `excel-unicode.xls`, `excel-long.xlsx`, `excel-long.xls` | Excel 365 | `excel-encrypted`: a workbook of one cell saved with file formats 51 and 56, with a password of letters past ASCII and a supplementary character, and with one of 255 characters, the longest Excel takes |
| `libreoffice/basic.xls`, `typed.xls`, `messy.xls` | LibreOffice 26.8.2.2 | `libreoffice-xls`: `soffice --headless --convert-to` from `excel/basic.xlsx`, `typed.xlsx` and `messy.xlsx` with the "MS Excel 97" filter, in a throwaway profile |
| `encrypted/libreoffice.xlsx`, `libreoffice-chart.xls`, `libreoffice.xls` | LibreOffice 26.8.2.2 | `libreoffice-xls`: `python/libreoffice.py`, run by LibreOffice's own Python in isolated mode, loads `excel/basic.xlsx` and stores it with the password `secret` in `storeToURL`'s descriptor with the "Calc MS Excel 2007 XML" filter (standard encryption, AES-128 and SHA-1, in a compound file whose every entry is red) and with "MS Excel 97" (binary RC4; LibreOffice encrypts the chart's `BOF`, which must stay clear, and Excel refuses the file), and `excel/typed.xlsx` with "MS Excel 97" |
| `poi/hssf.xls`, `poi/typed.xls`, `poi/messy.xls` | Apache POI 6.0.0 | `poi-xls`: `java/PoiXls.java` (which uses `Corpus.java`'s reader of the specs, so it needs Java 22 or later) writes the basic, typed and messy workbooks with HSSF as `Corpus.java` writes them with XSSF, but for what an `.xls` can't hold or POI's parser refuses: the phonetic run, the chartsheets, the spills, the tables, `NOSUCHNAME` and the structured references |
| `poi/tiny.xlsx` | Apache POI 6.0.0 | `poi-xls`: XSSF's smallest workbook, the text `tiny` in the sheet `Data`, whose encrypted package fits a compound file's mini stream |
| `encrypted/poi-agile-aes128-sha1.xlsx`, `poi-agile-aes192-sha256.xlsx`, `poi-agile-aes256-sha384.xlsx`, `poi-standard-aes128.xlsx`, `poi-standard-aes256.xlsx`, `poi-agile-3des.xlsx`, `poi-agile-rc2.xlsx`, `poi-agile-cfb.xlsx`, `poi-agile-md5.xlsx` | Apache POI 6.0.0 | `poi-xls`: POI encrypts `excel/basic.xlsx`'s bytes with the password `secret`: agile with the cipher and hash each names (AES-128 with SHA-1 is POI's default and Excel 2010's), standard (4.2) AES-128 and AES-256, and the variants CsvHelper.Excel won't decrypt: 3DES, RC2, AES-128 in CFB, and AES-128 with MD5 |
| `encrypted/poi-tiny-agile.xlsx` | Apache POI 6.0.0 | `poi-xls`: `poi/tiny.xlsx`'s bytes, agile AES-256 and SHA-512 |
| `encrypted/poi-cryptoapi.xls`, `poi-rc4.xls` | Apache POI 6.0.0 | `poi-xls`: HSSF reads `poi/hssf.xls` and writes it again with the password `secret`: RC4 CryptoAPI with a 40-bit key, which moves the property sets into an `encryption` stream, and binary RC4 |
| `encrypted/msoffcrypto.xlsx`, `velvetsweatshop.xlsx` | msoffcrypto-tool 6.1.0 | `msoffcrypto`: `python/encrypted.py`, in the venv with the versions of `python/requirements.txt`, encrypts `excel/basic.xlsx`'s bytes (agile, AES-256, SHA-512) with `secret` and with `VelvetSweatshop` |
| `encrypted/windows-v3.xlsx`, `windows-v4.xlsx`, `windows/legacy-v4.xls` | Windows 11's structured storage | `windows`: `StgOpenStorageEx` opens `excel/encrypted.xlsx` and `excel/legacy.xls`, and `IStorage::CopyTo` copies them into compound files `StgCreateStorageEx` makes, of version 3 (512-byte sectors) and 4 (4,096): Excel's streams in a third layout |
| `encrypted/xor-encryption-abc.xls` | Apache POI's test data | downloaded (see "Downloads"): XOR obfuscation, password `abc` |

## What the producers write

These are the shapes the corpus covers; the oracle tests check every cell.

- **Prefixes:** the Open XML SDK, and ClosedXML and MiniExcel through it, write every element with the `x:` prefix. EPPlus writes its rich text runs with a `d:` prefix declared on each run.
- **References:** SpreadCheetah writes rows with `r` but cells without it. Everyone else writes both. LargeXlsx writes them even with `requireCellReferences: false`.
- **Strings:**
  - Shared strings: Excel, LibreOffice, XlsxWriter, pandas with XlsxWriter, POI's XSSF, ClosedXML, the Open XML SDK and EPPlus.
  - Inline strings: openpyxl, pandas with openpyxl, XlsxWriter's `constant_memory`, POI's SXSSF, SpreadCheetah and LargeXlsx. SXSSF also writes an empty shared strings part, and writes rich text as plain text.
  - MiniExcel writes text as `t="str"`, as a formula's result is.
- **Numbers:** POI writes them in Java's form: `42.0`, `1.0E-5`.
- **Formulas:** openpyxl writes them without cached results, so those cells are valueless. LibreOffice writes the shared formula as three, and POI writes it as three too. MiniExcel writes none.
- **Stray text:** POI's SXSSF writes a `>` between an error formula's `</f>` and its `<v>` (`<f>NA()</f>><v>#N/A</v>`). Excel opens the file and ignores it, as every reader here does.
- **Sheets:**
  - Chartsheets: Excel, openpyxl, XlsxWriter and EPPlus. POI can't create one.
  - LibreOffice turns the chartsheet into a worksheet with a chart, and the very hidden sheet into a hidden one.
  - pandas and MiniExcel write every sheet visible.
- **Escapes:**
  - Excel, LibreOffice, XlsxWriter, ClosedXML, EPPlus, MiniExcel and LargeXlsx write a literal `_x0041_` as `_x005F_x0041_`. The Open XML SDK, openpyxl, POI and SpreadCheetah write it as it is, so Excel and every reader read it as "A".
  - MiniExcel writes non-BMP characters as `_xD83D__xDE00_` escapes.
  - SpreadCheetah drops U+0001, POI writes it as `?`, and openpyxl can't write it.
- **Zip:** POI's SXSSF writes a Zip64 data descriptor (8-byte sizes) after each entry, and its central directory says version 20 where its local headers say 45. Excel, .NET's `ZipArchive` and its `System.IO.Packaging` read it; .NET Framework's `System.IO.Packaging` (WindowsBase), which the Open XML SDK and ClosedXML use there, rejects it as corrupt. What WindowsBase refuses is the central version 20 beside an 8-byte descriptor: it wants each local header's version to equal its central header's, and an 8-byte descriptor only under version 45, with or without a local Zip64 field (Phase 9's zip checks, 2026-11-20).
- **White space:** SpreadCheetah writes a text with spaces around it without `xml:space="preserve"`, so Excel, and CsvHelper.Excel, read it trimmed.
- **Strict:** Excel's Strict workbook writes its dates as `t="d"` ISO 8601 cells.
- **Google Sheets:**
  - It writes numbers in Java's form (`1.0`), `state="visible"` on every sheet, and declares Excel for Mac 2008's `mx` namespace.
  - It writes a relationship with no `Id` or `Target` in a pivot cache's relationships (POI's bug 64450). `System.IO.Packaging`, which the Open XML SDK and ClosedXML use, rejects the package for it; Excel opens it.
  - It writes a pivot table's sheet as empty rows, without the table's cells. Excel builds them from the pivot table when it opens the file, but they aren't in the sheet, so CsvHelper.Excel and every other reader here read the sheet as empty.
- **Typed workbooks:**
  - **Shared formulas:** Excel shares a filled formula from the fill's second cell on, the first keeping its own. It writes in full each cell's formula with another sheet's reference, and `SUM($A$1:A1)`.
  - **Newer functions and errors:** Excel stores `_xlfn.SEQUENCE`, `_xlfn.XLOOKUP` and `_xlfn.ANCHORARRAY(H14)` for `H14#`, and `#CALC!` and `#SPILL!` as `#VALUE!` with rich value metadata. XlsxWriter writes `XLOOKUP` as a dynamic array formula, and its users write `ANCHORARRAY()` for `#` (XlsxWriter writes a `#` as it is, which makes Excel repair the file).
  - **Strict:** Excel's Strict workbook has `dateCompatibility="0"`, a 1900 date system without 1900-02-29 that counts days as OLE Automation dates do: it writes serial 0 as `1899-12-30` and 60 as `1900-02-28`. It writes a cell in an elapsed-time format as an ISO 8601 duration (`PT36H0M0.000S`), even one whose date part wins (`yyyy-mm-dd [h]:mm`), and a serial outside the date range as a number.
  - **Precision:** openpyxl and XlsxWriter write numbers with 16 significant digits, and LibreOffice and ClosedXML with 15, so `0.1+0.2` becomes `0.3`, the largest double runs past it (Excel reads `#NULL!`), and the least normal one becomes subnormal (Excel reads 0). Excel writes 17 digits, and POI the shortest form that round-trips.
  - **ClosedXML** wrote `NA()`'s result `#N/A` as a number, without `t="e"`, which Excel repairs to `#VALUE!` (in the basic workbook it writes `t="e"`), and writes the format id 0 it was given as a format with an empty code. ClosedXML can't open any typed workbook: it rejects serial 60 in a date format (in the 1904 system too), a number past the largest double, and the `t="d"` texts of openpyxl and Excel's Strict files.
  - **COM:** a date handed to Excel through COM before March 1900 lands a day off (1900-01-01 as serial 2), and with its milliseconds rounded to the second: the cells hold what Excel was handed.
  - **openpyxl** writes no value in an array formula's other cells, and can't set a built-in format id outside its table, a dynamic array or a table's formulas. **LibreOffice** writes error literals and `ANCHORARRAY` in lowercase (`#ref!`). **POI** can't parse an undefined name (`NOSUCHNAME`), so that cell is left out.
- **Messy workbooks:**
  - **Excel:**
    - Turning on a table's totals row inserts cells in the table's columns, moving the cells below it down (Away's column C moved a row), so the producer makes each table before writing the cells below it. ClosedXML does the same.
    - It writes a name to a deleted sheet as `#REF!`, which COM shows as `=#REF!#REF!`; a hidden header row as `headerRowCount="0"`, a `ref` without it and no header cells; a line break in a column name as `_x000a_`; and a merged range's other cells as empty cells with the top-left cell's style.
    - "Filtered" gets `zeroHeight`, `defaultColWidth="0"`, `<col>` widths for A:C and a hidden `<col>` for D:XFD, and its empty row 6 as an empty `<row>`.
    - Excel opens no workbook with a name whose `localSheetId` is a chartsheet's, even by repairing it: a constant, another name and another target were all refused (checked through COM with variants of openpyxl's file).
  - **openpyxl** numbers a sheet's own names by worksheet, without the chartsheet before them: it writes Tables' `Local` as `localSheetId="1"`, the chartsheet's, and Filtered's `_FilterDatabase` as Tables'. Excel refuses the file, and ClosedXML throws ("There isn't a worksheet associated with that position"); CsvHelper.Excel reads the names as the chartsheet's and Tables', as the file says. It writes no cells under a merged range but the first, quotes the sheet in the print area and titles (`'Report'!$4:$4`), and leaves out the empty row 6, which `zeroHeight` hides.
  - **XlsxWriter** writes no cells under a merged range but the first (`merge_range` without a format), the totals formula as `SUBTOTAL(109,[Qty])`, as Excel shows it, a line break in a column name as `&#xA;`, and `hide_unused_rows` as `zeroHeight`, leaving out row 6. `define_name` can't hide a name, so `Secret` is left out.
  - **POI:** its schemas (`poi-ooxml-lite`) have no filter criteria, so it writes the filter's range and the rows it hides. Its names can't be hidden, so `Secret` is left out. On saving, it names the columns of a table without a header row after the table's first row (`ann`, `7`), whatever names it was given. It writes booleans as `true` (`hidden="true"`), and leaves out row 6, which `zeroHeight` hides.
  - **ClosedXML** has no way to write `zeroHeight`, so Filtered shows its rows from 11 and the row 6 it leaves out. It writes `collapsed` on a collapsed group's rows rather than the row after, the print titles without `$` (`Report!4:4`), the totals formula as `SUBTOTAL(109,[Qty])`, and every column to XFD in Filtered's rows (`spans="1:16384"`).
  - **LibreOffice** keeps the chartsheet as a worksheet with a chart, writes `#ref!` in lowercase, lists the tables in another order, puts the totals row inside the Sales filter's range, and writes booleans as `true`.
- **Phonetic runs:** the Open XML SDK and ClosedXML write `<rPh>`. Excel can't here: without the Japanese editing language it ignores phonetic readings set through COM. POI has no way to write one.

## Downloads

- **`google/`, `excel-mac/` and `encrypted/xor-encryption-abc.xls`:** from [apache/poi](https://github.com/apache/poi)'s `test-data/spreadsheet`, commit `81ab52621cb3ecaf9cb96a5a92edcb2e5fd60408` (2026-11-02), unchanged; `tools/CsvHelper.Excel.Corpus/downloads.txt` has each URL and SHA-256. Apache License 2.0, whose text is in the repository's `LICENSE.txt`, and POI's NOTICE: "Apache POI. Copyright 2003-2026 The Apache Software Foundation. This product includes software developed at The Apache Software Foundation (https://www.apache.org/)."
- **`encrypted/xor-encryption-abc.xls`** (4,096 bytes, password `abc`, SHA-256 `c61c8714ae9cb77251235606cbfc84e5d289c7ce6bef940da57dd2518f3c90fa`): the only readable sample of XOR obfuscation, Excel 95's method (POI's own XOR files are unreadable); its `Workbook` stream is in the mini stream, and it names no one. It was copied into place from the checks of 2026-11-20, which had downloaded it, so that `downloads` only checks its hash.
- **`excel/packageassets-1695.xlsx`** and **`excel/packageassets-report-250.xlsx`:** made from `NCsvPerf/TestData/PackageAssets.csv` in [joelverhagen/NCsvPerf](https://github.com/joelverhagen/NCsvPerf), commit `c7bff62e601eb1e2ce97c95a5b54ef94eff4b6ab`: 1,695 records of 25 fields, no header. The repository keeps a copy, which the tool reads, in `bench/CsvHelper.Benchmarks/Data`. MIT License, copyright 2020 Joel Verhagen; its text is in `LICENSE-NCsvPerf.txt` here, as the license asks of copies.

## Not here yet

- **NPOI:** left out. Its releases from 2.8.0 on carry an "Open Source Maintenance Fee" EULA, and the corpus has POI itself, which NPOI ports.
- **Apple Numbers:** no export of `excel/basic.xlsx` can be made, and Apache POI's test data has no Numbers file. SheetJS's test files, the other source the plan named, are blocked on GitHub ("private_information", since 2024-07-19), so none are taken from there or from a copy.
