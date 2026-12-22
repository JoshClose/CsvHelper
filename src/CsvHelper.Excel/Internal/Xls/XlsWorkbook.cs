using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// A defined name of an <c>.xls</c>'s globals (<c>Lbl</c>, [MS-XLS] 2.4.150), every one of them, the hidden ones a formula's
/// newer functions and parameters make included: a formula's <c>PtgName</c> indexes them all, so the formula decompiler
/// (Phase 10's step 15) reads this table, where <see cref="WorkbookName"/> lists what Excel lists. Its fields are as the
/// record stores them, but the name, which <see cref="BuiltInNames.FromBiff8"/> names.
/// </summary>
internal sealed class Biff8Name
{
	/// <summary>The bit of <see cref="Flags"/> that hides the name.</summary>
	public const int HiddenFlag = 0x0001;

	/// <summary>The bit of <see cref="Flags"/> that makes the name one of Excel's built-in names, stored as a one-character code.</summary>
	public const int BuiltInFlag = 0x0020;

	/// <summary>Creates the name.</summary>
	/// <param name="flags">The name's flags.</param>
	/// <param name="scope">The sheet whose own name it is, 1-based among the workbook's <c>BoundSheet8</c>s (<c>itab</c>), or 0 for the workbook's.</param>
	/// <param name="name">The name, by <see cref="BuiltInNames.FromBiff8"/> (<c>_xlnm.Print_Area</c> for code 6).</param>
	/// <param name="formula">The formula's tokens (<c>rgce</c>), BIFF8's.</param>
	/// <param name="extra">The formula's extra data, such as an array's values: what follows the tokens.</param>
	/// <param name="offset">The record's offset in the <c>Workbook</c> stream, for errors.</param>
	public Biff8Name(int flags, int scope, string name, byte[] formula, byte[] extra, long offset)
	{
		Flags = flags;
		Scope = scope;
		Name = name;
		Formula = formula;
		Extra = extra;
		Offset = offset;
	}

	/// <summary>The name's flags: <see cref="HiddenFlag"/>, <see cref="BuiltInFlag"/> and others.</summary>
	public int Flags { get; }

	/// <summary>The sheet whose own name it is, 1-based among every <c>BoundSheet8</c> (<c>itab</c>), or 0 for the workbook's.</summary>
	public int Scope { get; }

	/// <summary>
	/// The name, by <see cref="BuiltInNames.FromBiff8"/> from what is stored and <see cref="BuiltInFlag"/>: as Excel's
	/// <c>.xlsx</c> names it where a probe shows it (<c>_xlnm.Print_Area</c> for code 6, <c>Print_AreaRest</c> for code 6
	/// and <c>Rest</c>), and by the rule's inference where none does.
	/// </summary>
	public string Name { get; }

	/// <summary>The formula's tokens (<c>rgce</c>), BIFF8's; empty for a name a formula uses but nothing defines.</summary>
	public byte[] Formula { get; }

	/// <summary>The formula's extra data.</summary>
	public byte[] Extra { get; }

	/// <summary>The record's offset in the <c>Workbook</c> stream, for errors.</summary>
	public long Offset { get; }
}

/// <summary>
/// The globals of an <c>.xls</c>'s <c>Workbook</c> stream (Phase 10's step 12), as <see cref="XlsbWorkbook"/> reads an
/// <c>.xlsb</c>'s workbook part: the sheets in tab order with their kinds and substreams, the 1904 date system, the defined
/// names, the cells' formats, and where the shared strings are, read once, at the open. For the formula decompiler (step 15)
/// it also keeps every name, named by <see cref="BuiltInNames.FromBiff8"/>, and the extern sheets, and makes the
/// workbook's formula context (<see cref="Formulas"/>) once, which the names' texts and the sheets' scanners render through.
/// </summary>
/// <remarks>
/// <para>
/// <b>The globals</b> are the records from the stream's first <c>BOF</c> (of BIFF8, version <c>0x0600</c>) to its
/// <c>EOF</c>. A <c>FilePass</c> right after the <c>BOF</c>, or after a <c>WriteProtect</c> there (a password to modify),
/// says the stream is encrypted: its records are then decrypted (<see cref="IBiff8Decryptor"/>), which the open's dispatch
/// always gives for such a stream (Phase 10's step 14), so that records without a decryptor are a caller's mistake,
/// <see cref="InvalidOperationException"/>; a <c>FilePass</c> anywhere else is damage (<see cref="Biff8Records"/>).
/// Nested substreams are counted by their records' types alone, a nested <c>BOF</c>'s body never read; nested deeper than 2
/// is damage, as the design's "Limits" says.
/// </para>
/// <para>
/// <b>Sheets</b> (<c>BoundSheet8</c>): a substream's offset (<c>lbPlyPos</c>), a state (visible, hidden or very hidden), a type
/// (<c>dt</c>: 0 a worksheet, or a dialog sheet when its <c>WsBool</c>'s <c>fDialog</c> is set, 1 a macro sheet, 2 a chart,
/// 6 a VBA module) and a name. A VBA module isn't listed (decision 39), and a name scoped to it is left out with it. Each
/// listed sheet's offset must be past the globals' <c>EOF</c>, another sheet's at no offset, inside the stream, and at a
/// BIFF8 <c>BOF</c> of a worksheet, chart or macro sheet; each worksheet's <c>WsBool</c> is read at the open, from its
/// <c>BOF</c> to the first of its rows, its window or a nested substream, to tell a dialog sheet. The walks go in the
/// substreams' order, each at most <see cref="WalkBytes"/> from its <c>BOF</c>, and all of them together at most the
/// stream's length: a sheet past either is a worksheet, its <c>BOF</c> checked by its reader, so that hostile offsets that
/// overlap can't make the open read the stream again and again.
/// </para>
/// <para>
/// <b>Names</b> (<c>Lbl</c>): those an <c>.xlsx</c> of the same workbook lists (decision 24): a newer function's
/// (<c>_xlfn.</c>), a parameter's (<c>_xlpm.</c>), an <c>_xleta.</c> name and a name with no formula are left out. A
/// built-in name (<c>fBuiltin</c>), stored as a one-character code, is named by one rule with the <c>.xlsb</c>'s
/// (<see cref="BuiltInNames.FromBiff8"/>), as Excel's <c>.xlsx</c> names it (sessions K1 and K2): codes 0 to 13 alone by
/// [MS-XLS] 2.4.150's table (<c>Lbl</c>'s <c>Name</c>) with <c>_xlnm.</c> (<c>_xlnm.Print_Area</c> for 6, <c>_xlnm.Auto_Open</c> for 1); a longer
/// name whose first character is a code 0 to 13, the code's text and the rest (<c>Print_AreaRest</c>); any other code,
/// a longer name's first character taken for its code, <c>_Builtin0</c> and the rest of the name; and a name without
/// the flag whose text is a built-in's, <c>_xlnm.</c> and the text. Its scope, 1-based among the <c>BoundSheet8</c>s
/// (VBA modules counted), is remapped to the listed sheets. Its text is its formula decompiled
/// (<see cref="FormulaDecompiler"/>, BIFF8's layout; step 15b, which retired decision 23's renderer) at the name's
/// place, so that a relative reference is from <c>A1</c> and wraps at the <c>.xls</c> grid; a formula the decompiler
/// refuses gives an empty text, as the old renderer's did. A scope past the sheets throws, and of two names with one name and
/// scope the first counts, but every <c>_Builtin0</c>, as Excel's <c>.xlsx</c> holds them
/// (<see cref="WorkbookPart.FirstOfEach"/>).
/// </para>
/// <para>
/// <b>Formats</b>: each <c>XF</c>'s number format, in order, every <c>XF</c> (style ones included, since a cell's
/// <c>ixfe</c> indexes them all), and the <c>Format</c> codes, each overriding its built-in id; of two with one id the first
/// counts. <c>CodePage</c> is ignored (decision 31).
/// </para>
/// <para>
/// <b>Externals.</b> The supporting books (<c>SupBook</c>: the workbook itself, the add-ins, another workbook by its path and
/// its sheets' names) in order, each add-in's or other workbook's names (its <c>ExternName</c>s), and the extern sheets
/// (<c>ExternSheet</c>), kept for the decompiler.
/// </para>
/// <para>
/// <b>Limits.</b> What the globals hold (the sheets, formats, names and externals, their records' bytes with their
/// <c>Continue</c>s') is bounded by <c>ExcelReaderOptions.MaxPartSize</c>, as a workbook part is (recommendation 38); the
/// shared strings (<c>SST</c>) are only found here, and read at the first reader (<see cref="XlsStrings"/>). Damage throws
/// <see cref="InvalidDataException"/> naming the stream and the record's offset.
/// </para>
/// </remarks>
internal sealed class XlsWorkbook
{
	/// <summary>
	/// The message of the <see cref="InvalidOperationException"/> of an encrypted stream whose records have no decryptor:
	/// the open's dispatch unlocks a <c>FilePass</c> where this reader finds one (Phase 10's step 14), so only a caller that
	/// skips it, or a sniff that disagrees with this reader, gets here.
	/// </summary>
	public const string NoDecryptor =
		"The Workbook stream is encrypted (a FilePass follows its BOF), but its records have no decryptor: the open unlocks the FilePass before it reads the globals.";

	/// <summary>The most bytes a worksheet's walk to its <c>WsBool</c> reads from its <c>BOF</c>: Excel writes it among a substream's first dozen records, after an <c>Index</c> of at most 8 KB.</summary>
	public const int WalkBytes = 16 * 1024;

	private readonly long maxHeld;
	private readonly List<BoundSheet> bound = [];
	private readonly List<string> sheetNames = [];
	private readonly List<WorkbookSheet> sheets = [];
	// For each sheet listed, its index among the BoundSheet8s.
	private List<int> boundIndexes = [];
	private readonly List<Biff8Name> names = [];
	private readonly List<ExternBook> books = [];
	private readonly List<ExternSheet> externSheets = [];
	private readonly List<int> formatIds = [];
	private readonly Dictionary<int, string> formatCodes = [];
	// The names of the add-in or other workbook being read: the ExternNames after its SupBook.
	private List<string>? externNames;
	// The bytes of the records held, toward the limit.
	private long held;
	// Where the read is: before the BOF, right after it, or in the globals, and how deep in nested substreams.
	private int depth;
	private bool begun;
	private bool afterBof;
	private bool afterWriteProtect;
	private bool hasDecryptor;
	// The sheet whose substream's start is being read, and whether its BOF has been.
	private BoundSheet current;
	private bool currentBegun;
	private bool dialog;

	/// <summary>Creates the globals.</summary>
	/// <param name="maxHeld">The most bytes the globals' records may hold.</param>
	private XlsWorkbook(long maxHeld) => this.maxHeld = maxHeld;

	/// <summary>Whether the workbook uses the 1904 date system (<c>Date1904</c>).</summary>
	public bool Date1904 { get; private set; }

	/// <summary>The sheets, in tab order, VBA modules left out: worksheets, chartsheets and the legacy kinds, each at its substream.</summary>
	public IReadOnlyList<WorkbookSheet> Sheets => sheets;

	/// <summary>The names of every <c>BoundSheet8</c>, VBA modules included, by the 0-based index extern sheets use.</summary>
	public IReadOnlyList<string> SheetNames => sheetNames;

	/// <summary>The defined names an <c>.xlsx</c> of the workbook lists, in the globals' order.</summary>
	public IReadOnlyList<WorkbookName> DefinedNames { get; private set; } = [];

	/// <summary>Every name the globals store, in order, for the formula decompiler.</summary>
	public IReadOnlyList<Biff8Name> Names => names;

	/// <summary>The supporting books and extern sheets that 3-D references go through.</summary>
	public ExternSheets Externs { get; private set; } = ExternSheets.None;

	/// <summary>
	/// The workbook's formula context (Phase 10's step 15b): every sheet's name, every name (a built-in's as
	/// <see cref="BuiltInNames.FromBiff8"/> names it) and the extern sheets, made once at the open; an <c>.xls</c> has no
	/// tables (decision 37).
	/// </summary>
	public FormulaContext Formulas { get; private set; } = null!;

	/// <summary>The cells' formats: each <c>XF</c>'s number format, and the <c>Format</c> codes.</summary>
	public StyleTable Styles { get; private set; } = StyleTable.Empty;

	/// <summary>The offset of the shared strings' <c>SST</c> record in the stream, or -1 when the workbook has none.</summary>
	public long SharedStringsOffset { get; private set; } = -1;

	/// <summary>The offset of the first record after the <c>FilePass</c>, from which the records are decrypted; -1 when the stream isn't encrypted.</summary>
	public long DecryptFrom { get; private set; } = -1;

	/// <summary>
	/// Loads the globals of a <c>Workbook</c> stream, from its start, and checks each listed sheet's substream's start, reading
	/// a worksheet's <c>WsBool</c>.
	/// </summary>
	/// <param name="records">The stream's records, at its start; the caller disposes them.</param>
	/// <param name="limits">The open's limits: <see cref="PartLimits.MaxPartSize"/> bounds what the globals hold.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the globals.</returns>
	/// <exception cref="InvalidDataException">The globals are damaged or pass the limit, or a sheet's substream isn't where its <c>BoundSheet8</c> says.</exception>
	/// <exception cref="InvalidOperationException">The stream is encrypted, and the records have no decryptor (<see cref="NoDecryptor"/>).</exception>
	public static async ValueTask<XlsWorkbook> LoadAsync(Biff8Records records, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var workbook = new XlsWorkbook(limits.MaxPartSize) { hasDecryptor = records.HasDecryptor };
		if (!await records.ReadAsync(workbook.ReadGlobals, async, cancellationToken).ConfigureAwait(false))
		{
			throw RecordError.Create(
				records.Name, records.Position, workbook.begun ? "the stream ends before the globals' EOF" : "the stream has no BOF, which starts a workbook's globals");
		}

		workbook.DecryptFrom = records.DecryptFrom;
		var globalsEnd = records.Position;
		var length = records.Length;
		var offsets = new HashSet<long>();
		var listed = new List<int>();
		for (var i = 0; i < workbook.bound.Count; i++)
		{
			var sheet = workbook.bound[i];
			if (sheet.Type == 6)
			{
				// A VBA module: no substream read.
				continue;
			}

			if (sheet.Offset < globalsEnd || !offsets.Add(sheet.Offset) || sheet.Offset > length - Biff8Records.HeaderSize)
			{
				var why = sheet.Offset < globalsEnd ? $"before the globals' end, at byte {globalsEnd}" : sheet.Offset > length - Biff8Records.HeaderSize ? "past the stream's end" : "another sheet's too";

				throw RecordError.Create(records.Name, sheet.RecordOffset, $"the substream of the sheet \"{sheet.Name}\" (its BoundSheet8's lbPlyPos), byte {sheet.Offset}, is {why}");
			}

			listed.Add(i);
		}

		// Each sheet's start, in the substreams' order, so that the walks go forward through the stream: a walk is bounded,
		// and all of them together read at most the stream's length, past which a sheet is taken as a worksheet unwalked.
		var dialogs = new bool[workbook.bound.Count];
		var left = length;
		foreach (var i in listed.OrderBy(i => workbook.bound[i].Offset))
		{
			if (left <= 0)
			{
				break;
			}

			var sheet = workbook.bound[i];
			workbook.current = sheet;
			workbook.currentBegun = false;
			workbook.dialog = false;
			records.Seek(sheet.Offset);
			await records.ReadAsync(workbook.ReadSheetStart, async, cancellationToken).ConfigureAwait(false);
			left -= Math.Max(records.Position - sheet.Offset, 1);
			dialogs[i] = workbook.dialog;
		}

		foreach (var i in listed)
		{
			workbook.AddSheet(workbook.bound[i], dialogs[i]);
		}

		workbook.boundIndexes = listed;
		workbook.Externs = new ExternSheets(workbook.books, workbook.externSheets);
		workbook.Formulas = new FormulaContext(FormulaLayout.Biff8, workbook.sheetNames, [.. workbook.names.Select(n => new FormulaName(n.Name, n.Scope - 1))], workbook.Externs, null, records.Name, limits.MaxPartSize);
		workbook.DefinedNames = workbook.ListNames(records.Name);
		workbook.Styles = StyleTable.Create([.. workbook.formatIds], workbook.formatCodes);

		return workbook;
	}

	/// <summary>A listed sheet's index among every <c>BoundSheet8</c> (VBA modules included), as formulas place it.</summary>
	/// <param name="sheet">A sheet of <see cref="Sheets"/>.</param>
	/// <returns>The index.</returns>
	public int BoundIndexOf(WorkbookSheet sheet) => boundIndexes[sheet.Index];

	/// <summary>Whether a name is one a formula's newer function or parameter makes, which no <c>.xlsx</c> lists.</summary>
	/// <param name="name">The name.</param>
	/// <returns>Whether it starts <c>_xlfn.</c>, <c>_xlpm.</c> or <c>_xleta.</c>, ignoring case.</returns>
	private static bool IsHelperName(string name) =>
		name.StartsWith("_xlfn.", StringComparison.OrdinalIgnoreCase) ||
		name.StartsWith("_xlpm.", StringComparison.OrdinalIgnoreCase) ||
		name.StartsWith("_xleta.", StringComparison.OrdinalIgnoreCase);

	/// <summary>Reads the globals' records the window holds, until their <c>EOF</c>.</summary>
	/// <param name="records">The stream's records.</param>
	/// <returns>Whether the globals' <c>EOF</c> was read; otherwise the window needs a refill, or the stream has ended.</returns>
	/// <exception cref="InvalidDataException">A record can't be read, or the globals pass the limit.</exception>
	/// <exception cref="InvalidOperationException">The stream is encrypted, and the records have no decryptor.</exception>
	private bool ReadGlobals(Biff8Records records)
	{
		while (records.TryRead(out var type, out var body))
		{
			if (!begun)
			{
				if (type != Biff8Type.BeginOfFile)
				{
					throw records.Error($"the stream's first record is of type 0x{type:X4}, not a BIFF8 BOF (0x{Biff8Type.BeginOfFile:X4}, version 0x{Biff8Type.Biff8Version:X4})");
				}

				var version = new Biff8Body(body, records, "the globals' BOF").ReadUInt16("version (vers)");
				if (version != Biff8Type.Biff8Version)
				{
					throw records.Error($"the stream's BOF is of version 0x{version:X4}, not BIFF8's (0x{Biff8Type.Biff8Version:X4})");
				}

				begun = true;
				afterBof = true;
				depth = 1;

				continue;
			}

			if (afterBof)
			{
				if (type == Biff8Type.WriteProtect && !afterWriteProtect)
				{
					// A password to modify: a FilePass may follow it ([MS-XLS]'s globals begin BOF [WriteProtect] [FilePass]).
					afterWriteProtect = true;

					continue;
				}

				afterBof = false;
				if (type == Biff8Type.FilePass)
				{
					if (!hasDecryptor)
					{
						throw new InvalidOperationException(NoDecryptor);
					}

					continue;
				}
			}

			// A FilePass anywhere else is the records' damage (Biff8Records); nested substreams are counted by their types alone.
			switch (type)
			{
				case Biff8Type.BeginOfFile:
					if (++depth > 2)
					{
						throw records.Error("its BOF opens a substream inside a substream inside the globals, deeper than substreams nest");
					}

					continue;
				case Biff8Type.EndOfFile:
					if (--depth == 0)
					{
						return true;
					}

					continue;
			}

			if (depth > 1)
			{
				continue;
			}

			if (!ReadGlobal(records, type, body))
			{
				return false;
			}
		}

		return false;
	}

	/// <summary>Reads one of the globals' records, with its <c>Continue</c>s when it is one whose fields run on into them.</summary>
	/// <param name="records">The stream's records, the record handed out last.</param>
	/// <param name="type">The record's type.</param>
	/// <param name="body">The record's body.</param>
	/// <returns>Whether it was read; <see langword="false"/> when its <c>Continue</c>s aren't whole, and the window needs a refill.</returns>
	/// <exception cref="InvalidDataException">The record can't be read, or the globals pass the limit.</exception>
	private bool ReadGlobal(Biff8Records records, int type, ReadOnlySpan<byte> body)
	{
		switch (type)
		{
			case Biff8Type.BoundSheet:
				Hold(records, records.RecordSize);
				ReadSheet(new Biff8Body(body, records, "a BoundSheet8"), records);

				break;
			case Biff8Type.Date1904:
				Date1904 = new Biff8Body(body, records, "a Date1904").ReadUInt16("f1904") != 0;

				break;
			case Biff8Type.CellFormat:
			{
				Hold(records, records.RecordSize);
				var format = new Biff8Body(body, records, "an XF");
				format.ReadUInt16("font (ifnt)");
				formatIds.Add(format.ReadUInt16("number format (ifmt)"));

				break;
			}

			case Biff8Type.SharedStrings:
				if (SharedStringsOffset < 0)
				{
					SharedStringsOffset = records.Offset;
				}

				break;
			case Biff8Type.NumberFormat:
			case Biff8Type.SupportingBook:
			case Biff8Type.ExternName:
			case Biff8Type.ExternSheet:
			case Biff8Type.Name:
			{
				if (!records.TryReadContinued(out var chain))
				{
					return false;
				}

				Hold(records, records.ChainSize);
				ReadContinued(records, type, chain);

				break;
			}
		}

		return true;
	}

	/// <summary>Reads one of the globals' records whose fields run on into its <c>Continue</c>s.</summary>
	/// <param name="records">The stream's records.</param>
	/// <param name="type">The record's type.</param>
	/// <param name="chain">The record and its <c>Continue</c>s.</param>
	/// <exception cref="InvalidDataException">The record can't be read.</exception>
	private void ReadContinued(Biff8Records records, int type, ReadOnlySpan<byte> chain)
	{
		switch (type)
		{
			case Biff8Type.NumberFormat:
			{
				var format = new ContinuedReader(chain, records, "a Format");
				var id = format.ReadUInt16("id (ifmt)");
				formatCodes.TryAdd(id, format.ReadUnicodeString("code (stFormat)"));

				break;
			}

			case Biff8Type.SupportingBook:
				ReadBook(new ContinuedReader(chain, records, "a SupBook"));

				break;
			case Biff8Type.ExternName:
				if (externNames is not null)
				{
					// An add-in's or another workbook's name: its flags, 4 bytes ([MS-XLS] AddinUdf's reserved, ExternDocName's
					// ixals and unused, or ExternOleDdeLink's lStgName), then a ShortXLUnicodeString.
					var name = new ContinuedReader(chain, records, "an ExternName");
					name.ReadUInt16("flags");
					name.Skip(4, "reserved bytes");
					var count = name.ReadByte("name's length");
					var high = (name.ReadByte("name's flags") & 1) != 0;
					externNames.Add(name.ReadString(count, high, "name"));
				}

				break;
			case Biff8Type.ExternSheet:
				ReadExternSheets(new ContinuedReader(chain, records, "an ExternSheet"), records);

				break;
			default:
				ReadName(new ContinuedReader(chain, records, "a Lbl"), records);

				break;
		}
	}

	/// <summary>Counts a held record's bytes toward the limit.</summary>
	/// <param name="records">The stream's records, for the error.</param>
	/// <param name="bytes">The record's bytes, with its <c>Continue</c>s'.</param>
	/// <exception cref="InvalidDataException">The globals pass the limit.</exception>
	private void Hold(Biff8Records records, int bytes)
	{
		held += bytes;
		if (held > maxHeld)
		{
			throw RecordError.Limit(records.Name, records.Offset, $"the workbook's sheets, formats, names and extern sheets take more than ExcelReaderOptions.MaxPartSize ({maxHeld} bytes)");
		}
	}

	/// <summary>Reads a <c>BoundSheet8</c>: its substream's offset, its state and type, and its name.</summary>
	/// <param name="body">The record's body.</param>
	/// <param name="records">The stream's records, for errors.</param>
	/// <exception cref="InvalidDataException">The state or the type is not one of Excel's, or a field doesn't fit the record.</exception>
	private void ReadSheet(Biff8Body body, Biff8Records records)
	{
		var offset = body.ReadUInt32("substream's offset (lbPlyPos)");
		var state = body.ReadByte("state (hsState)") & 0x03;
		var type = body.ReadByte("type (dt)");
		var name = body.ReadShortString("name (stName)");
		if (state == 3)
		{
			throw records.Error("a BoundSheet8's state (hsState), 3, is not a sheet state (0 visible, 1 hidden or 2 very hidden)");
		}

		if (type is not (0 or 1 or 2 or 6))
		{
			throw records.Error($"a BoundSheet8's type (dt), {type}, is not one of Excel's (0 a worksheet or dialog sheet, 1 a macro sheet, 2 a chart, 6 a VBA module)");
		}

		sheetNames.Add(name);
		bound.Add(new BoundSheet(name, offset, (ExcelSheetVisibility)state, type, records.Offset));
	}

	/// <summary>
	/// Reads the start of a sheet's substream: its <c>BOF</c> (BIFF8's, of a worksheet, chart or macro sheet), and a
	/// worksheet's <c>WsBool</c>, which tells a dialog sheet. A worksheet's walk stops at its <c>WsBool</c>, its rows, its
	/// window, its <c>EOF</c>, a nested substream's <c>BOF</c> (a worksheet's grammar puts <c>WsBool</c> before any), or
	/// <see cref="WalkBytes"/> from its <c>BOF</c>: then it is no dialog sheet.
	/// </summary>
	/// <param name="records">The stream's records, at the substream.</param>
	/// <returns>Whether the start has been read; otherwise the window needs a refill, or the stream has ended.</returns>
	/// <exception cref="InvalidDataException">The substream doesn't start with such a <c>BOF</c>, or a record can't be read.</exception>
	private bool ReadSheetStart(Biff8Records records)
	{
		while (records.TryRead(out var type, out var body))
		{
			if (!currentBegun)
			{
				CheckSheetBof(records, type, body);
				currentBegun = true;
				if (current.Type != 0)
				{
					return true;
				}

				continue;
			}

			if (records.Offset - current.Offset > WalkBytes)
			{
				return true;
			}

			switch (type)
			{
				case Biff8Type.SheetFlags:
					dialog = (new Biff8Body(body, records, "a WsBool").ReadByte("flags") & 0x10) != 0;

					return true;
				case Biff8Type.BeginOfFile or Biff8Type.EndOfFile or Biff8Type.Dimensions or Biff8Type.Row or Biff8Type.Window2:
					// A nested substream, the substream's end, its rows or its window: no WsBool before them, so not a dialog sheet.
					return true;
			}
		}

		return false;
	}

	/// <summary>Checks a sheet's substream's first record: a BIFF8 <c>BOF</c> of a worksheet (0x0010), a chart (0x0020) or a macro sheet (0x0040).</summary>
	/// <param name="records">The stream's records, for the error.</param>
	/// <param name="type">The record's type.</param>
	/// <param name="body">The record's body.</param>
	/// <exception cref="InvalidDataException">The record isn't such a <c>BOF</c>.</exception>
	private void CheckSheetBof(Biff8Records records, int type, ReadOnlySpan<byte> body)
	{
		if (type != Biff8Type.BeginOfFile)
		{
			throw RecordError.Create(records.Name, current.RecordOffset, $"{Substream()} doesn't start with a BIFF8 BOF: its first record is of type 0x{type:X4}");
		}

		var bof = new Biff8Body(body, records, "a sheet's BOF");
		var version = bof.ReadUInt16("version (vers)");
		if (version != Biff8Type.Biff8Version)
		{
			throw RecordError.Create(records.Name, current.RecordOffset, $"{Substream()} doesn't start with a BIFF8 BOF: its BOF is of version 0x{version:X4}");
		}

		var kind = bof.ReadUInt16("substream's type (dt)");
		if (kind is not (0x0010 or 0x0020 or 0x0040))
		{
			throw RecordError.Create(records.Name, current.RecordOffset, $"{Substream()} starts with the BOF of a substream of type 0x{kind:X4}, not a worksheet's, chart's or macro sheet's");
		}
	}

	/// <summary>
	/// The sheet being walked's substream, for its errors: made only when one is thrown, so that an open of many sheets
	/// allocates no message for each (step 18x's finding 1).
	/// </summary>
	/// <returns>The description, such as <c>the substream of the sheet "Data" (its BoundSheet8's lbPlyPos), byte 1234,</c>.</returns>
	private string Substream() => $"the substream of the sheet \"{current.Name}\" (its BoundSheet8's lbPlyPos), byte {current.Offset},";

	/// <summary>Lists a sheet, unless it is a VBA module: its kind by its type, and a worksheet's by its <c>WsBool</c>.</summary>
	/// <param name="sheet">The sheet.</param>
	/// <param name="isDialog">Whether a worksheet's <c>WsBool</c> says it is a dialog sheet.</param>
	private void AddSheet(BoundSheet sheet, bool isDialog)
	{
		var kind = sheet.Type switch
		{
			1 => ExcelSheetKind.MacroSheet,
			2 => ExcelSheetKind.Chartsheet,
			_ => isDialog ? ExcelSheetKind.DialogSheet : ExcelSheetKind.Worksheet,
		};
		sheets.Add(new WorkbookSheet(sheet.Name, sheets.Count, sheet.Visibility, kind, null, null, sheet.Offset));
	}

	/// <summary>
	/// Reads a <c>SupBook</c>: the workbook itself (its <c>cch</c> 0x0401), the add-ins (0x3A01), whose names follow it, or
	/// another workbook, by its path (<c>virtPath</c>, as stored) and its sheets' names (<c>rgst</c>), whose names follow it.
	/// </summary>
	/// <param name="book">The record and its <c>Continue</c>s.</param>
	/// <exception cref="InvalidDataException">A field doesn't fit the records.</exception>
	private void ReadBook(ContinuedReader book)
	{
		var count = book.ReadUInt16("sheets (ctab)");
		var kind = book.ReadUInt16("kind (cch)");
		externNames = null;
		switch (kind)
		{
			case 0x0401:
				books.Add(new ExternBook(ExternBookKind.Self));

				break;
			case 0x3A01:
			{
				var placeholders = new List<string>();
				books.Add(new ExternBook(ExternBookKind.AddIn, names: placeholders));
				externNames = placeholders;

				break;
			}

			default:
			{
				// Another workbook: cch is its path's length (virtPath); then its sheets' names, each an XLUnicodeString,
				// read one at a time against the record's bytes, so that nothing is allocated from ctab.
				var high = (book.ReadByte("path's flags") & 1) != 0;
				var path = book.ReadString(kind, high, "path (virtPath)");
				var bookSheets = new List<string>();
				for (var i = 0; i < count; i++)
				{
					bookSheets.Add(book.ReadUnicodeString("sheet's name (rgst)"));
				}

				var names = new List<string>();
				books.Add(new ExternBook(ExternBookKind.External, path, names, bookSheets));
				externNames = names;

				break;
			}
		}
	}

	/// <summary>Reads an <c>ExternSheet</c>: its count of extern sheets, each one's book, first and last sheet (-1 a deleted sheet's, -2 the book's).</summary>
	/// <param name="externs">The record and its <c>Continue</c>s.</param>
	/// <param name="records">The stream's records, for errors.</param>
	/// <exception cref="InvalidDataException">The count is past the records' bytes.</exception>
	private void ReadExternSheets(ContinuedReader externs, Biff8Records records)
	{
		var count = externs.ReadUInt16("count (cXTI)");
		if (6L * count > externs.Remaining)
		{
			throw records.Error($"an ExternSheet's {count} extern sheets need {6L * count} bytes, and the record and its Continue records have {externs.Remaining} left");
		}

		for (var i = 0; i < count; i++)
		{
			externSheets.Add(new ExternSheet(externs.ReadUInt16("book (iSupBook)"), externs.ReadInt16("first sheet (itabFirst)"), externs.ReadInt16("last sheet (itabLast)")));
		}
	}

	/// <summary>Reads a <c>Lbl</c>: its flags, scope, name (a built-in's as an <c>.xlsx</c> names it) and formula, which it keeps whole.</summary>
	/// <param name="name">The record and its <c>Continue</c>s.</param>
	/// <param name="records">The stream's records, for errors.</param>
	/// <exception cref="InvalidDataException">The name has no name, or a field doesn't fit the records.</exception>
	private void ReadName(ContinuedReader name, Biff8Records records)
	{
		var flags = name.ReadUInt16("flags");
		name.ReadByte("shortcut key (chKey)");
		var count = name.ReadByte("name's length (cch)");
		var tokens = name.ReadUInt16("formula's length (cce)");
		name.ReadUInt16("reserved bytes");
		var scope = name.ReadUInt16("scope (itab)");
		name.Skip(4, "reserved bytes");
		if (count == 0)
		{
			throw records.Error("a Lbl has no name");
		}

		var high = (name.ReadByte("name's flags") & 1) != 0;
		var text = BuiltInNames.FromBiff8(name.ReadString(count, high, "name"), (flags & Biff8Name.BuiltInFlag) != 0);

		var formula = name.ReadBytes(tokens, "formula (rgce)");
		names.Add(new Biff8Name(flags, scope, text, formula, name.ReadRest(), records.Offset));
	}

	/// <summary>
	/// Lists the names an <c>.xlsx</c> lists (decision 24), each scoped to its sheet among those listed, with its formula
	/// decompiled at the name's place, or an empty text when the decompiler refuses it; of two with one name and scope, the
	/// first, but every <c>_Builtin0</c> (<see cref="WorkbookPart.FirstOfEach"/>).
	/// </summary>
	/// <param name="streamName">The stream's name, for errors.</param>
	/// <returns>The names.</returns>
	/// <exception cref="InvalidDataException">A name's scope is not a sheet's: at its record; or the names' texts pass the limit.</exception>
	private List<WorkbookName> ListNames(string streamName)
	{
		var decompiler = new FormulaDecompiler(Formulas);
		var listed = new int[bound.Count];
		var next = 0;
		for (var i = 0; i < bound.Count; i++)
		{
			listed[i] = bound[i].Type == 6 ? -1 : next++;
		}

		var defined = new List<WorkbookName>();
		foreach (var name in names)
		{
			if (name.Formula.Length == 0 || IsHelperName(name.Name))
			{
				continue;
			}

			int? scope = null;
			if (name.Scope != 0)
			{
				if (name.Scope > bound.Count)
				{
					var range = bound.Count == 0 ? "the workbook has no sheets" : $"its sheets are 1 to {bound.Count}";

					throw RecordError.Create(streamName, name.Offset, $"the defined name \"{name.Name}\" has the scope (itab) {name.Scope}, which is not a sheet's: {range}");
				}

				scope = listed[name.Scope - 1];
				if (scope < 0)
				{
					// A VBA module's own name: the module isn't listed.
					continue;
				}
			}

			var text = decompiler.Render(name.Formula, name.Extra, FormulaPlace.Name(name.Scope - 1)) ?? "";
			Formulas.Charge(2L * text.Length);
			defined.Add(new WorkbookName(name.Name, scope, (name.Flags & Biff8Name.HiddenFlag) != 0, text));
		}

		return WorkbookPart.FirstOfEach(defined);
	}

	/// <summary>A <c>BoundSheet8</c> as read, before its substream is checked.</summary>
	/// <param name="Name">The sheet's name.</param>
	/// <param name="Offset">Its substream's offset (<c>lbPlyPos</c>).</param>
	/// <param name="Visibility">Its state.</param>
	/// <param name="Type">Its type (<c>dt</c>).</param>
	/// <param name="RecordOffset">The record's offset, for errors.</param>
	private readonly record struct BoundSheet(string Name, long Offset, ExcelSheetVisibility Visibility, int Type, long RecordOffset);
}
