using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// A defined name as an <c>.xlsb</c>'s workbook part stores it (<c>BrtName</c>, [MS-XLSB] 2.4.718), every one of them, the
/// hidden ones a formula's newer functions and parameters make included: a formula's <c>PtgName</c> indexes them all, so
/// the formula decompiler (Phase 10's step 15) reads this table, where <see cref="WorkbookName"/> lists what Excel lists.
/// </summary>
internal sealed class Biff12Name
{
	/// <summary>The bit of <see cref="Flags"/> that hides the name.</summary>
	public const uint HiddenFlag = 1;

	/// <summary>The bit of <see cref="Flags"/> that makes the name one of Excel's built-in names, such as <c>Print_Area</c>.</summary>
	public const uint BuiltInFlag = 1 << 5;

	/// <summary>The bit of <see cref="Flags"/> that makes the name a newer function's, such as <c>_xlfn.XLOOKUP</c>.</summary>
	public const uint FutureFunctionFlag = 1 << 17;

	/// <summary>The <see cref="Scope"/> of a workbook's own name.</summary>
	public const uint WorkbookScope = uint.MaxValue;

	/// <summary>Creates the name.</summary>
	/// <param name="flags">The name's flags.</param>
	/// <param name="scope">The index of the sheet whose own name it is among the workbook part's sheets, or <see cref="WorkbookScope"/>.</param>
	/// <param name="name">The name, as stored: a built-in name without the <c>_xlnm.</c> prefix an <c>.xlsx</c> gives it.</param>
	/// <param name="formula">The formula's tokens (<c>rgce</c>), BIFF12's.</param>
	/// <param name="extra">The formula's extra data (<c>rgcb</c>), such as an array's values.</param>
	/// <param name="offset">The record's offset in the workbook part, for errors.</param>
	public Biff12Name(uint flags, uint scope, string name, byte[] formula, byte[] extra, long offset)
	{
		Flags = flags;
		Scope = scope;
		Name = name;
		Formula = formula;
		Extra = extra;
		Offset = offset;
	}

	/// <summary>The name's flags: <see cref="HiddenFlag"/>, <see cref="BuiltInFlag"/>, <see cref="FutureFunctionFlag"/> and others.</summary>
	public uint Flags { get; }

	/// <summary>The index of the sheet whose own name it is (<c>itab</c>), among every sheet of the workbook part, or <see cref="WorkbookScope"/>.</summary>
	public uint Scope { get; }

	/// <summary>The name, as stored.</summary>
	public string Name { get; }

	/// <summary>The formula's tokens (<c>rgce</c>), BIFF12's; empty for a name a formula uses but nothing defines.</summary>
	public byte[] Formula { get; }

	/// <summary>The formula's extra data (<c>rgcb</c>).</summary>
	public byte[] Extra { get; }

	/// <summary>The record's offset in the workbook part, for errors.</summary>
	public long Offset { get; }
}

/// <summary>
/// The workbook part of an <c>.xlsb</c> (<c>xl/workbook.bin</c>) and what it names, as <see cref="WorkbookPart"/> reads an
/// <c>.xlsx</c>'s: the sheets in tab order with their kinds and parts, the 1904 date system, the defined names, the styles
/// and shared strings parts, and each worksheet's tables (<see cref="XlsbTables"/>). For the formula decompiler (Phase 10's
/// step 15) it also keeps every name as stored and the extern sheets, and makes the workbook's formula context
/// (<see cref="Formulas"/>) once, from them and the tables, which the names' texts and the sheets' scanners render through.
/// </summary>
/// <remarks>
/// <para>
/// <b>Sheets</b> (<c>BrtBundleSh</c>): a name, a state (visible, hidden or very hidden) and a relationship id, through which
/// <see cref="WorkbookPart.Locate"/> finds the kind and the part, as an <c>.xlsx</c>'s; the record doesn't tell a dialog or
/// macro sheet, which only its relationship's type does. A very hidden sheet without a relationship is a VBA module's
/// (decision 39): it isn't listed, and a name scoped to it is left out with it.
/// </para>
/// <para>
/// <b>Names</b> (<c>BrtName</c>): those an <c>.xlsx</c> of the same workbook lists (decision 24). Left out: a newer
/// function's (<c>fFutureFunction</c>, or a name starting <c>_xlfn.</c>), a <c>LET</c> or <c>LAMBDA</c> parameter's
/// (<c>_xlpm.</c>), an <c>_xleta.</c> name, and a name with an empty formula, which a formula's undefined name makes. A
/// name whose text is one of the 14 built-ins' gets the <c>_xlnm.</c> prefix an <c>.xlsx</c> stores, flagged
/// <c>fBuiltin</c> or not, and any other keeps its text, flagged or not (<see cref="BuiltInNames.FromBiff12"/>:
/// <c>Print_Area</c> is <c>_xlnm.Print_Area</c>, a flagged <c>Flagged_Name</c> is <c>Flagged_Name</c>, as Excel's
/// <c>.xlsx</c> has them, sessions K1 and K2). Its text is its formula decompiled (<see cref="FormulaDecompiler"/>,
/// step 15b, which retired decision 23's renderer), at the name's place, so that a relative reference is from
/// <c>A1</c>; a formula the decompiler refuses gives an empty text, as the old renderer's did. The tables load before
/// the names, so that a name's <c>PtgList</c> reaches them by id (recommendation 34). A scope (<c>itab</c>) past the
/// sheets throws, and of two names with one name and scope the first counts, but every <c>_Builtin0</c>, as in an
/// <c>.xlsx</c>.
/// </para>
/// <para>
/// <b>Externals.</b> The supporting links (<c>BrtSupSelf</c>, <c>BrtSupSame</c>, <c>BrtSupAddin</c> and <c>BrtSupBookSrc</c>),
/// in order, are the books an extern sheet indexes (<see cref="ExternSheets"/>). Kept for the decompiler: each add-in book's names
/// (the <c>BrtPlaceholderName</c>s after its <c>BrtSupAddin</c>), and another workbook's relationship id
/// (<c>BrtSupBookSrc.strRelID</c>).
/// </para>
/// <para>
/// <b>Strictness.</b> The first of the records the reader reads must be <c>BrtBeginBook</c> (records of other types before
/// it are skipped, as everywhere); a sheet's state must be one of the three; a name must have a name; and every field must
/// fit its record. Each throws <see cref="InvalidDataException"/> naming the part and the record's offset. The records after
/// <c>BrtEndBook</c> are not read.
/// </para>
/// </remarks>
internal sealed class XlsbWorkbook
{
	/// <summary>The records the workbook part's reader reads.</summary>
	private static readonly Biff12Types Wanted = new(
		Biff12Type.BeginBook, Biff12Type.EndBook, Biff12Type.WorkbookProperties, Biff12Type.BundleSheet, Biff12Type.Name, Biff12Type.SelfBook,
		Biff12Type.SameBook, Biff12Type.AddInBook, Biff12Type.PlaceholderName, Biff12Type.ExternalBook, Biff12Type.ExternSheet);

	private readonly List<WorkbookSheet> sheets = [];
	private readonly List<string> sheetNames = [];
	// For each sheet of the workbook part, its index in the sheets listed, or -1 for a VBA module's.
	private readonly List<int> listed = [];
	// For each sheet listed, its index among the workbook part's sheets.
	private readonly List<int> partIndexes = [];
	private readonly List<Biff12Name> names = [];
	private readonly List<ExternBook> books = [];
	// The names of the add-in book being read: the BrtPlaceholderNames after its BrtSupAddin.
	private List<string>? addInNames;
	private readonly List<ExternSheet> externSheets = [];
	// Whether the first record, BrtBeginBook, has been read.
	private bool begun;

	/// <summary>Creates the workbook part.</summary>
	/// <param name="partName">The workbook part's name.</param>
	private XlsbWorkbook(string partName) => PartName = partName;

	/// <summary>The workbook part's name, such as <c>xl/workbook.bin</c>.</summary>
	public string PartName { get; }

	/// <summary>Whether the workbook uses the 1904 date system (<c>BrtWbProp.f1904</c>), whose serial 0 is January 1, 1904.</summary>
	public bool Date1904 { get; private set; }

	/// <summary>The sheets, in tab order, VBA modules left out: worksheets, chartsheets and the legacy kinds.</summary>
	public IReadOnlyList<WorkbookSheet> Sheets => sheets;

	/// <summary>The names of every sheet of the workbook part, VBA modules included, by the index names and extern sheets use.</summary>
	public IReadOnlyList<string> SheetNames => sheetNames;

	/// <summary>The defined names an <c>.xlsx</c> of the workbook lists, in the part's order.</summary>
	public IReadOnlyList<WorkbookName> DefinedNames { get; private set; } = [];

	/// <summary>Every name the part stores, in order, for the formula decompiler.</summary>
	public IReadOnlyList<Biff12Name> Names => names;

	/// <summary>The supporting books and extern sheets that 3-D references go through.</summary>
	public ExternSheets Externs { get; private set; } = ExternSheets.None;

	/// <summary>
	/// The workbook's formula context (Phase 10's step 15b): every sheet's name, every name (a built-in's as
	/// <see cref="BuiltInNames.FromBiff12"/> names it), the extern sheets and the tables by id, made once at the open.
	/// </summary>
	public FormulaContext Formulas { get; private set; } = null!;

	/// <summary>The styles part, or <see langword="null"/> when the workbook names none.</summary>
	public string? StylesPart { get; private set; }

	/// <summary>The shared strings part, or <see langword="null"/> when the workbook names none.</summary>
	public string? SharedStringsPart { get; private set; }

	/// <summary>
	/// Loads the workbook part of an <c>.xlsb</c> package, once its main part is found (<see cref="WorkbookPart.FindMainAsync"/>),
	/// and its worksheets' tables.
	/// </summary>
	/// <param name="archive">The package.</param>
	/// <param name="main">The package's main part, an <c>.xlsb</c>'s workbook part.</param>
	/// <param name="limits">The limits of the call.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <param name="windowSize">The size the records' window starts at; smaller than <see cref="Biff12Records.DefaultSize"/> only for tests.</param>
	/// <returns>A task whose result is the workbook part.</returns>
	/// <exception cref="InvalidDataException">The workbook part is missing or damaged, or a part can't be read or passes a limit.</exception>
	public static async ValueTask<XlsbWorkbook> LoadAsync(
		PackageArchive archive, MainPart main, PartLimits limits, bool async, CancellationToken cancellationToken, int windowSize = Biff12Records.DefaultSize)
	{
		var partName = main.PartName;
		if (!archive.Contains(partName))
		{
			throw new InvalidDataException($"The package has no workbook: its workbook part, {partName}, is missing.");
		}

		var relationships = await Relationships.LoadAsync(archive, partName, limits, async, cancellationToken).ConfigureAwait(false);
		var workbook = new XlsbWorkbook(partName)
		{
			StylesPart = relationships?.FindType("styles")?.Target,
			SharedStringsPart = relationships?.FindType("sharedStrings")?.Target,
		};
		var stream = await archive.OpenPartAsync(partName, true, limits, async, cancellationToken).ConfigureAwait(false);
		var records = new Biff12Records(stream, partName, limits.MaxPartSize, windowSize);
		try
		{
			while (!workbook.Read(records, relationships, archive))
			{
				if (records.IsEnd)
				{
					throw records.Error(workbook.begun ? "the part ends without a BrtEndBook, which ends a workbook part's records" : "the part has no BrtBeginBook, which starts a workbook part's records");
				}

				await records.RefillAsync(async, cancellationToken).ConfigureAwait(false);
			}
		}
		finally
		{
			if (async)
			{
				await records.DisposeAsync().ConfigureAwait(false);
			}
			else
			{
				records.Dispose();
			}
		}

		workbook.Externs = new ExternSheets(workbook.books, workbook.externSheets);

		// The tables first, so that a name's PtgList reaches them (recommendation 34).
		var tables = await XlsbTables.LoadAsync(archive, workbook.sheets, limits, async, cancellationToken, windowSize).ConfigureAwait(false);
		var names = workbook.names.Select(n => new FormulaName(BuiltInNames.FromBiff12(n.Name), ScopeIndex(n.Scope))).ToList();
		workbook.Formulas = new FormulaContext(FormulaLayout.Biff12, workbook.sheetNames, names, workbook.Externs, tables, partName, limits.MaxPartSize);
		workbook.DefinedNames = workbook.ListNames();

		return workbook;
	}

	/// <summary>A listed sheet's index among every sheet of the workbook part (VBA modules included), as formulas place it.</summary>
	/// <param name="sheet">A sheet of <see cref="Sheets"/>.</param>
	/// <returns>The index.</returns>
	public int PartIndexOf(WorkbookSheet sheet) => partIndexes[sheet.Index];

	/// <summary>A name's scope as the formula context takes it: the sheet's index, or -1 for the workbook's.</summary>
	/// <param name="scope">The stored scope (<c>itab</c>).</param>
	/// <returns>The index; past <see cref="int.MaxValue"/> taken as it, so that it stays past the sheets.</returns>
	private static int ScopeIndex(uint scope) => scope == Biff12Name.WorkbookScope ? -1 : (int)Math.Min(scope, int.MaxValue);

	/// <summary>Reads the records the window holds, until <c>BrtEndBook</c>.</summary>
	/// <param name="records">The part's records.</param>
	/// <param name="relationships">The workbook part's relationships, or <see langword="null"/> when it has none.</param>
	/// <param name="archive">The package, to see whether a sheet's part is there.</param>
	/// <returns>Whether <c>BrtEndBook</c> was read; otherwise the window needs a refill, or the part has ended.</returns>
	/// <exception cref="InvalidDataException">A record can't be read.</exception>
	private bool Read(Biff12Records records, Relationships? relationships, PackageArchive archive)
	{
		while (records.TryRead(Wanted, out var type, out var body))
		{
			if (!begun)
			{
				if (type != Biff12Type.BeginBook)
				{
					throw records.Error($"the part's first record is of type {type}, not BrtBeginBook ({Biff12Type.BeginBook})");
				}

				begun = true;

				continue;
			}

			switch (type)
			{
				case Biff12Type.EndBook:
					return true;
				case Biff12Type.WorkbookProperties:
					Date1904 = (new Biff12Body(body, records, "a BrtWbProp").ReadUInt32("flags") & 1) != 0;

					break;
				case Biff12Type.BundleSheet:
					ReadSheet(new Biff12Body(body, records, "a BrtBundleSh"), records, relationships, archive);

					break;
				case Biff12Type.Name:
					ReadName(new Biff12Body(body, records, "a BrtName"), records);

					break;
				case Biff12Type.SelfBook:
					AddBook(new ExternBook(ExternBookKind.Self));

					break;
				case Biff12Type.SameBook:
					AddBook(new ExternBook(ExternBookKind.Same));

					break;
				case Biff12Type.AddInBook:
				{
					var placeholders = new List<string>();
					AddBook(new ExternBook(ExternBookKind.AddIn, names: placeholders));
					addInNames = placeholders;

					break;
				}

				case Biff12Type.PlaceholderName:
					// An add-in's name, of the BrtSupAddin before it; one after another book names nothing a formula reaches.
					addInNames?.Add(new Biff12Body(body, records, "a BrtPlaceholderName").ReadString("name"));

					break;
				case Biff12Type.ExternalBook:
					AddBook(new ExternBook(ExternBookKind.External, new Biff12Body(body, records, "a BrtSupBookSrc").ReadNullableString("relationship id (strRelID)")));

					break;
				case Biff12Type.ExternSheet:
					ReadExternSheets(new Biff12Body(body, records, "a BrtExternSheet"));

					break;
			}
		}

		return false;
	}

	/// <summary>Adds a supporting book; the add-in names that follow go to an add-in book only, until another book comes.</summary>
	/// <param name="book">The book.</param>
	private void AddBook(ExternBook book)
	{
		addInNames = null;
		books.Add(book);
	}

	/// <summary>Reads a <c>BrtBundleSh</c>: its state, relationship id and name; a VBA module's is kept only by name.</summary>
	/// <param name="body">The record's body.</param>
	/// <param name="records">The part's records, for errors.</param>
	/// <param name="relationships">The workbook part's relationships, or <see langword="null"/>.</param>
	/// <param name="archive">The package, to see whether the sheet's part is there.</param>
	/// <exception cref="InvalidDataException">The state is not one of Excel's, or a field doesn't fit the record.</exception>
	private void ReadSheet(Biff12Body body, Biff12Records records, Relationships? relationships, PackageArchive archive)
	{
		var state = body.ReadUInt32("state (hsState)");
		var visibility = state switch
		{
			0 => ExcelSheetVisibility.Visible,
			1 => ExcelSheetVisibility.Hidden,
			2 => ExcelSheetVisibility.VeryHidden,
			_ => throw records.Error($"a BrtBundleSh's state (hsState), {state}, is not a sheet state (0 visible, 1 hidden or 2 very hidden)"),
		};
		body.ReadUInt32("tab id (iTabID)");
		var id = body.ReadNullableString("relationship id (strRelID)");
		var name = body.ReadString("name (strName)");
		sheetNames.Add(name);
		if (id is null && visibility == ExcelSheetVisibility.VeryHidden)
		{
			// A VBA module: no part to read, and no tab Excel shows.
			listed.Add(-1);

			return;
		}

		listed.Add(sheets.Count);
		partIndexes.Add(sheetNames.Count - 1);
		sheets.Add(WorkbookPart.Locate(name, sheets.Count, visibility, id, relationships, archive, PartName, "it has no relationship id (strRelID)"));
	}

	/// <summary>Reads a <c>BrtName</c>: its flags, scope, name and formula, which it keeps whole.</summary>
	/// <param name="body">The record's body.</param>
	/// <param name="records">The part's records, for errors.</param>
	/// <exception cref="InvalidDataException">The name has no name, or a field doesn't fit the record.</exception>
	private void ReadName(Biff12Body body, Biff12Records records)
	{
		var flags = body.ReadUInt32("flags");
		body.ReadByte("shortcut key (chKey)");
		var scope = body.ReadUInt32("scope (itab)");
		var name = body.ReadString("name");
		if (name.Length == 0)
		{
			throw records.Error("a BrtName has no name");
		}

		// NameParsedFormula: the tokens, then their extra data, each after its count. A comment and more may follow.
		var formula = body.ReadBytes(body.ReadUInt32("formula's length (cce)"), "formula (rgce)").ToArray();
		var extra = body.ReadBytes(body.ReadUInt32("formula's extra length (cb)"), "formula's extra data (rgcb)").ToArray();
		names.Add(new Biff12Name(flags, scope, name, formula, extra, records.Offset));
	}

	/// <summary>Reads a <c>BrtExternSheet</c>: its count of extern sheets, and each one's book, first and last sheet.</summary>
	/// <param name="body">The record's body.</param>
	/// <exception cref="InvalidDataException">The count is past the record's bytes.</exception>
	private void ReadExternSheets(Biff12Body body)
	{
		var count = body.ReadUInt32("count (cXti)");

		// Checked against the record's bytes before any is read: 12 bytes each, the book, then the first and last sheets.
		var xtis = body.ReadBytes(12L * count, "extern sheets (rgXti)");
		for (var i = 0; i < xtis.Length; i += 12)
		{
			externSheets.Add(new ExternSheet(
				BinaryPrimitives.ReadInt32LittleEndian(xtis.Slice(i)), BinaryPrimitives.ReadInt32LittleEndian(xtis.Slice(i + 4)), BinaryPrimitives.ReadInt32LittleEndian(xtis.Slice(i + 8))));
		}
	}

	/// <summary>
	/// Lists the names an <c>.xlsx</c> lists (decision 24), each scoped to its sheet among those listed, with its formula
	/// decompiled at the name's place, or an empty text when the decompiler refuses it; of two with one name and scope, the
	/// first, but every <c>_Builtin0</c> (<see cref="WorkbookPart.FirstOfEach"/>).
	/// </summary>
	/// <returns>The names.</returns>
	/// <exception cref="InvalidDataException">A name's scope is not a sheet's index: at its record; or the names' texts pass the limit.</exception>
	private List<WorkbookName> ListNames()
	{
		var decompiler = new FormulaDecompiler(Formulas);
		var defined = new List<WorkbookName>();
		foreach (var name in names)
		{
			if ((name.Flags & Biff12Name.FutureFunctionFlag) != 0 || name.Formula.Length == 0 || IsHelperName(name.Name))
			{
				continue;
			}

			int? scope = null;
			if (name.Scope != Biff12Name.WorkbookScope)
			{
				if (name.Scope >= (uint)listed.Count)
				{
					var range = listed.Count == 0 ? "the workbook has no sheets" : $"its sheets are 0 to {listed.Count - 1}";

					throw RecordError.Create(PartName, name.Offset, $"the defined name \"{name.Name}\" has the scope (itab) {name.Scope}, which is not a sheet's index: {range}");
				}

				scope = listed[(int)name.Scope];
				if (scope < 0)
				{
					// A VBA module's own name: the module isn't listed.
					continue;
				}
			}

			var text = decompiler.Render(name.Formula, name.Extra, FormulaPlace.Name(ScopeIndex(name.Scope))) ?? "";
			Formulas.Charge(2L * text.Length);
			var stored = BuiltInNames.FromBiff12(name.Name);
			defined.Add(new WorkbookName(stored, scope, (name.Flags & Biff12Name.HiddenFlag) != 0, text));
		}

		return WorkbookPart.FirstOfEach(defined);
	}

	/// <summary>Whether a name is one a formula's newer function or parameter makes, which no <c>.xlsx</c> lists.</summary>
	/// <param name="name">The name.</param>
	/// <returns>Whether it starts <c>_xlfn.</c>, <c>_xlpm.</c> or <c>_xleta.</c>, ignoring case.</returns>
	private static bool IsHelperName(string name) =>
		name.StartsWith("_xlfn.", StringComparison.OrdinalIgnoreCase) ||
		name.StartsWith("_xlpm.", StringComparison.OrdinalIgnoreCase) ||
		name.StartsWith("_xleta.", StringComparison.OrdinalIgnoreCase);
}
