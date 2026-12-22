using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// A sheet as the workbook lists it, in tab order, with its locator: a part's name in a package (<see cref="PartName"/>), or
/// a substream's offset in an <c>.xls</c>'s <c>Workbook</c> stream (<see cref="StreamOffset"/>, Phase 10's recommendation
/// 34), or neither when it has nothing to read (<see cref="Problem"/>).
/// </summary>
internal sealed class WorkbookSheet
{
	/// <summary>Creates the sheet.</summary>
	/// <param name="name">The sheet's name.</param>
	/// <param name="index">The sheet's 0-based place in tab order.</param>
	/// <param name="visibility">Whether the sheet shows as a tab.</param>
	/// <param name="kind">What the sheet is.</param>
	/// <param name="partName">The sheet's part, normalized; <see langword="null"/> when it has none to read.</param>
	/// <param name="problem">Why the sheet has no part, as a clause, for the error when it is opened.</param>
	/// <param name="streamOffset">The offset of an <c>.xls</c> sheet's substream (its <c>BOF</c>) in the <c>Workbook</c> stream; -1 for a part's sheet.</param>
	public WorkbookSheet(string name, int index, ExcelSheetVisibility visibility, ExcelSheetKind kind, string? partName, string? problem, long streamOffset = -1)
	{
		Name = name;
		Index = index;
		Visibility = visibility;
		Kind = kind;
		PartName = partName;
		Problem = problem;
		StreamOffset = streamOffset;
	}

	/// <summary>The sheet's name.</summary>
	public string Name { get; }

	/// <summary>The sheet's 0-based place in tab order.</summary>
	public int Index { get; }

	/// <summary>Whether the sheet shows as a tab.</summary>
	public ExcelSheetVisibility Visibility { get; }

	/// <summary>What the sheet is, from its relationship's type.</summary>
	public ExcelSheetKind Kind { get; }

	/// <summary>The sheet's part, normalized; <see langword="null"/> when it has none to read (see <see cref="Problem"/>).</summary>
	public string? PartName { get; }

	/// <summary>Why <see cref="PartName"/> is <see langword="null"/>, as a clause, such as "its part xl/worksheets/sheet2.xml is missing".</summary>
	public string? Problem { get; }

	/// <summary>The offset of an <c>.xls</c> sheet's substream (its <c>BOF</c>) in the <c>Workbook</c> stream; -1 for a part's sheet, or none.</summary>
	public long StreamOffset { get; }

	/// <summary>Whether the sheet has something to read: a part, or a substream (<see cref="StreamOffset"/>).</summary>
	public bool HasLocator => PartName is not null || StreamOffset >= 0;

	/// <summary>The sheet's tables, in the order of its relationships: none for a sheet other than a worksheet.</summary>
	public IReadOnlyList<TablePart> Tables { get; set; } = [];
}

/// <summary>A defined name as the workbook part lists it (<c>definedNames/definedName</c>).</summary>
internal sealed class WorkbookName
{
	/// <summary>Creates the name.</summary>
	/// <param name="name">The name, as stored: Excel's built-in names start with <c>_xlnm.</c>.</param>
	/// <param name="localSheetId">The index in tab order of the sheet whose own name it is, or <see langword="null"/> for the workbook's.</param>
	/// <param name="hidden">Whether the name is hidden.</param>
	/// <param name="text">What the name refers to: the formula, without <c>=</c>, decoded and trimmed.</param>
	public WorkbookName(string name, int? localSheetId, bool hidden, string text)
	{
		Name = name;
		LocalSheetId = localSheetId;
		Hidden = hidden;
		Text = text;
	}

	/// <summary>The name, as stored: Excel's built-in names start with <c>_xlnm.</c>.</summary>
	public string Name { get; }

	/// <summary>The index in tab order of the sheet whose own name it is (chartsheets counted), or <see langword="null"/> for the workbook's.</summary>
	public int? LocalSheetId { get; }

	/// <summary>Whether the name is hidden.</summary>
	public bool Hidden { get; }

	/// <summary>What the name refers to: the formula, without <c>=</c>, its XML and <c>_xHHHH_</c> escapes decoded, and trimmed.</summary>
	public string Text { get; }
}

/// <summary>
/// A package's main part as <see cref="WorkbookPart.FindMainAsync"/> finds it, before it is read: its name, the workbook's
/// format it tells, and the content types and package relationships read to find it, which the load is handed, so that
/// no part is read twice.
/// </summary>
internal readonly struct MainPart
{
	/// <summary>Creates the main part.</summary>
	/// <param name="partName">The main part's name, normalized.</param>
	/// <param name="format">The workbook's format, from the part's content type or, without one, its name.</param>
	/// <param name="contentTypes">The package's content types, or <see langword="null"/> when it has none.</param>
	/// <param name="packageRelationships">The package's relationships, or <see langword="null"/> when it has none.</param>
	public MainPart(string partName, ExcelFileFormat format, ContentTypes? contentTypes, Relationships? packageRelationships)
	{
		PartName = partName;
		Format = format;
		ContentTypes = contentTypes;
		PackageRelationships = packageRelationships;
	}

	/// <summary>The main part's name, normalized, such as <c>xl/workbook.xml</c>.</summary>
	public string PartName { get; }

	/// <summary>The workbook's format: <see cref="ExcelFileFormat.Xlsx"/> or <see cref="ExcelFileFormat.Xlsb"/>.</summary>
	public ExcelFileFormat Format { get; }

	/// <summary>The package's content types (<c>[Content_Types].xml</c>), or <see langword="null"/> when it has none.</summary>
	public ContentTypes? ContentTypes { get; }

	/// <summary>The package's relationships (<c>_rels/.rels</c>), or <see langword="null"/> when it has none.</summary>
	public Relationships? PackageRelationships { get; }
}

/// <summary>
/// The workbook part of a package and what it names: the sheets in tab order, the 1904 date system, the defined names, the
/// styles and shared strings parts, and each worksheet's tables. Loading it reads the content types, the package's
/// relationships, the workbook part and its relationships, and each worksheet's relationships and table parts.
/// </summary>
/// <remarks>
/// <para>
/// The workbook part is the package's main part (<see cref="FindMainAsync"/>): the target of its officeDocument
/// relationship, or <c>xl/workbook.xml</c> when the package has no relationships part. The main part's content type
/// tells the workbook's format (<see cref="ContentTypes.FormatOf"/>): a workbook's (<see cref="ContentTypes.IsWorkbook"/>)
/// is an <c>.xlsx</c>, whose workbook part this reads, and an <c>.xlsb</c>'s is read by <see cref="XlsbWorkbook"/>;
/// another package's, such as a <c>.docx</c>'s, throws <see cref="InvalidDataException"/>. Without a content type, a main
/// part whose extension is <c>.bin</c> (ignoring case), as an <c>.xlsb</c>'s is, is an <c>.xlsb</c>'s, and any other an
/// <c>.xlsx</c>'s.
/// </para>
/// <para>
/// Relationship types are matched by their last segment (<see cref="Relationship.TypeName"/>), so the transitional and the
/// strict URIs both match. A sheet whose part can't be found is still listed, in its place; opening it throws.
/// </para>
/// <para>
/// A defined name without a <c>name</c>, or whose <c>localSheetId</c> is not a sheet's index, throws
/// <see cref="InvalidDataException"/>; of two names with one name (ignoring case) and one scope, the first counts, but
/// every <c>_Builtin0</c> (<see cref="FirstOfEach"/>). A worksheet's tables come from its <c>table</c> relationships whose
/// parts exist, in their parts' <c>id</c>s' order, Excel's (<see cref="InIdOrder"/>), not from its <c>tableParts</c>,
/// which comes after its rows: finding that would inflate every sheet.
/// </para>
/// </remarks>
internal sealed class WorkbookPart
{
	private readonly List<WorkbookSheet> sheets = [];
	private readonly List<WorkbookName> names = [];

	/// <summary>Creates the workbook part.</summary>
	/// <param name="partName">The workbook part's name.</param>
	private WorkbookPart(string partName) => PartName = partName;

	/// <summary>The workbook part's name, such as <c>xl/workbook.xml</c>.</summary>
	public string PartName { get; }

	/// <summary>Whether the workbook uses the 1904 date system (<c>workbookPr/@date1904</c>), whose serial 0 is January 1, 1904.</summary>
	public bool Date1904 { get; private set; }

	/// <summary>The sheets, in tab order: worksheets, chartsheets and the legacy kinds.</summary>
	public IReadOnlyList<WorkbookSheet> Sheets => sheets;

	/// <summary>The defined names, in the order the part lists them.</summary>
	public IReadOnlyList<WorkbookName> DefinedNames => names;

	/// <summary>The styles part, or <see langword="null"/> when the workbook names none.</summary>
	public string? StylesPart { get; private set; }

	/// <summary>The shared strings part, or <see langword="null"/> when the workbook names none.</summary>
	public string? SharedStringsPart { get; private set; }

	/// <summary>
	/// Loads the workbook part of an <c>.xlsx</c>'s package, finding its main part first (<see cref="FindMainAsync"/>): for
	/// tests and benchmarks, which read the part alone. A workbook is opened through <see cref="WorkbookSource"/>, which
	/// reads an <c>.xlsb</c> too.
	/// </summary>
	/// <param name="archive">The package.</param>
	/// <param name="limits">The limits of the call.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the workbook part.</returns>
	/// <exception cref="InvalidDataException">
	/// The package has no workbook part or is not a spreadsheet, or a part can't be read or passes a limit.
	/// </exception>
	/// <exception cref="NotSupportedException">The workbook is an <c>.xlsb</c>, whose workbook part isn't XML.</exception>
	public static async ValueTask<WorkbookPart> LoadAsync(PackageArchive archive, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var main = await FindMainAsync(archive, limits, async, cancellationToken).ConfigureAwait(false);
		if (main.Format != ExcelFileFormat.Xlsx)
		{
			throw new NotSupportedException("The workbook is an Excel binary workbook (.xlsb), whose workbook part isn't XML.");
		}

		return await LoadAsync(archive, main, limits, async, cancellationToken).ConfigureAwait(false);
	}

	/// <summary>
	/// Finds a package's main part and the workbook's format, reading the content types and the package's relationships,
	/// before anything else: the target of the officeDocument relationship, or <c>xl/workbook.xml</c> without
	/// relationships; its content type tells the format, and without one, its extension (<c>.bin</c> is an <c>.xlsb</c>'s).
	/// Nothing is read of the main part, nor is it checked to be there.
	/// </summary>
	/// <param name="archive">The package.</param>
	/// <param name="limits">The limits of the call.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the main part, with the content types and relationships read to find it.</returns>
	/// <exception cref="InvalidDataException">
	/// The package's relationships name no main part, its main part's content type is not a workbook's, or a part can't be
	/// read or passes a limit.
	/// </exception>
	public static async ValueTask<MainPart> FindMainAsync(PackageArchive archive, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var contentTypes = await ContentTypes.LoadAsync(archive, limits, async, cancellationToken).ConfigureAwait(false);
		var packageRelationships = await Relationships.LoadAsync(archive, "", limits, async, cancellationToken).ConfigureAwait(false);
		var partName = Excel.PartName.DefaultWorkbook;
		if (packageRelationships is not null)
		{
			partName = packageRelationships.FindType("officeDocument")?.Target ??
				throw new InvalidDataException($"The package has no workbook: {packageRelationships.Name} has no officeDocument relationship.");
		}

		// The content type decides; without one, the name does, as Excel names an .xlsb's main part xl/workbook.bin.
		var contentType = contentTypes?.Of(partName);
		var format = contentType is not null
			? ContentTypes.FormatOf(contentType) ??
				throw new InvalidDataException($"The package is not a spreadsheet: its main part, {partName}, has the content type {contentType}.")
			: Excel.PartName.HasExtension(partName, "bin") ? ExcelFileFormat.Xlsb : ExcelFileFormat.Xlsx;

		return new MainPart(partName, format, contentTypes, packageRelationships);
	}

	/// <summary>Loads the workbook part of an <c>.xlsx</c> package, once its main part is found (<see cref="FindMainAsync"/>).</summary>
	/// <param name="archive">The package.</param>
	/// <param name="main">The package's main part, an <c>.xlsx</c>'s workbook part.</param>
	/// <param name="limits">The limits of the call.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task whose result is the workbook part.</returns>
	/// <exception cref="InvalidDataException">The workbook part is missing, or a part can't be read or passes a limit.</exception>
	public static async ValueTask<WorkbookPart> LoadAsync(PackageArchive archive, MainPart main, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var partName = main.PartName;
		if (!archive.Contains(partName))
		{
			throw new InvalidDataException($"The package has no workbook: its workbook part, {partName}, is missing.");
		}

		var relationships = await Relationships.LoadAsync(archive, partName, limits, async, cancellationToken).ConfigureAwait(false);
		var workbook = new WorkbookPart(partName)
		{
			StylesPart = relationships?.FindType("styles")?.Target,
			SharedStringsPart = relationships?.FindType("sharedStrings")?.Target,
		};
		await workbook.ReadAsync(archive, relationships, limits, async, cancellationToken).ConfigureAwait(false);
		workbook.CheckNames();
		await workbook.ReadTablesAsync(archive, limits, async, cancellationToken).ConfigureAwait(false);

		return workbook;
	}

	/// <summary>
	/// Finds a sheet's part from its relationship id, as a workbook part lists it in either format (an <c>.xlsx</c>'s
	/// <c>sheet</c>, an <c>.xlsb</c>'s <c>BrtBundleSh</c>): its kind from the relationship's type, and its part when the
	/// package has it. A sheet whose part can't be found is still listed, in its place, with why; opening it throws.
	/// </summary>
	/// <param name="name">The sheet's name.</param>
	/// <param name="index">The sheet's 0-based place in tab order.</param>
	/// <param name="visibility">Whether the sheet shows as a tab.</param>
	/// <param name="id">The sheet's relationship id, or <see langword="null"/> when it has none.</param>
	/// <param name="relationships">The workbook part's relationships, or <see langword="null"/> when it has none.</param>
	/// <param name="archive">The package, to see whether the sheet's part is there.</param>
	/// <param name="workbookPartName">The workbook part's name, for the problem of a missing relationships part.</param>
	/// <param name="missingId">The problem of a sheet without a relationship id, as a clause.</param>
	/// <returns>The sheet.</returns>
	internal static WorkbookSheet Locate(
		string name, int index, ExcelSheetVisibility visibility, string? id, Relationships? relationships, PackageArchive archive, string workbookPartName, string missingId)
	{
		if (id is null)
		{
			return new WorkbookSheet(name, index, visibility, ExcelSheetKind.Worksheet, null, missingId);
		}

		var relationship = relationships?.Find(id);
		if (relationship is null)
		{
			var where = relationships?.Name ?? Excel.PartName.RelationshipsOf(workbookPartName);

			return new WorkbookSheet(name, index, visibility, ExcelSheetKind.Worksheet, null, $"its relationship {id} is missing from {where}");
		}

		var kind = KindOf(relationship.TypeName);
		if (kind is null)
		{
			return new WorkbookSheet(name, index, visibility, ExcelSheetKind.Worksheet, null, $"its relationship {id} has the type {relationship.Type}, which is not a sheet's");
		}

		if (relationship.Target is null)
		{
			return new WorkbookSheet(name, index, visibility, kind.Value, null, $"its relationship {id} is to a file outside the workbook");
		}

		if (!archive.Contains(relationship.Target))
		{
			return new WorkbookSheet(name, index, visibility, kind.Value, null, $"its part {relationship.Target} is missing");
		}

		return new WorkbookSheet(name, index, visibility, kind.Value, relationship.Target, null);
	}

	/// <summary>
	/// Keeps the first of each defined name, as Excel reads them: of two names with one name, ignoring case, and one scope,
	/// the first counts; but every <c>_Builtin0</c> (ignoring case, as the rest) is kept, the name Excel gives an
	/// <c>.xls</c>'s unknown built-in code, which Excel's <c>.xlsx</c> holds and its answers list three of in one scope
	/// (session K2's <c>builtin-codes-more.xls</c>, the user's decision of 2026-12-01). Any other repeated name,
	/// <c>_Builtin0</c> and more among them, keeps the first [inferred: untried].
	/// </summary>
	/// <param name="names">The names, in the order the workbook part lists them.</param>
	/// <returns>The names kept, in order.</returns>
	internal static List<WorkbookName> FirstOfEach(IReadOnlyCollection<WorkbookName> names)
	{
		var seen = new HashSet<(string Name, int Scope)>(new NameComparer());
		var kept = new List<WorkbookName>(names.Count);
		foreach (var name in names)
		{
			if (seen.Add((name.Name, name.LocalSheetId ?? -1)) || string.Equals(name.Name, BuiltInNames.Unknown, StringComparison.OrdinalIgnoreCase))
			{
				kept.Add(name);
			}
		}

		return kept;
	}

	/// <summary>The kind of sheet a relationship's type names.</summary>
	/// <param name="typeName">The last segment of the relationship's type.</param>
	/// <returns>The kind, or <see langword="null"/> when the type is not a sheet's.</returns>
	private static ExcelSheetKind? KindOf(string typeName) => typeName switch
	{
		"worksheet" => ExcelSheetKind.Worksheet,
		"chartsheet" => ExcelSheetKind.Chartsheet,
		"dialogsheet" => ExcelSheetKind.DialogSheet,
		"xlMacrosheet" or "xlIntlMacrosheet" => ExcelSheetKind.MacroSheet,
		_ => null,
	};

	/// <summary>Reads the workbook part: <c>workbookPr</c> and <c>sheets</c>.</summary>
	/// <param name="archive">The package.</param>
	/// <param name="relationships">The workbook part's relationships, or <see langword="null"/> when it has none.</param>
	/// <param name="limits">The limits of the call.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task that completes when the part is read.</returns>
	/// <exception cref="InvalidDataException">The part can't be read, or passes a limit.</exception>
	private async ValueTask ReadAsync(PackageArchive archive, Relationships? relationships, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		var scanner = await archive.OpenXmlAsync(PartName, true, limits, async, cancellationToken).ConfigureAwait(false);
		try
		{
			await scanner.ReadRootAsync(async, cancellationToken).ConfigureAwait(false);
			if (!scanner.IsStartTag("workbook"u8))
			{
				throw scanner.Error("its root element is not workbook");
			}

			var depth = scanner.ElementDepth;
			while (await scanner.ReadChildAsync(depth, async, cancellationToken).ConfigureAwait(false))
			{
				if (scanner.IsStartTag("workbookPr"u8))
				{
					var attributes = scanner.Attributes;
					while (attributes.MoveNext())
					{
						if (attributes.IsName("date1904"u8))
						{
							Date1904 = attributes.GetBoolean();
						}
					}
				}
				else if (scanner.IsStartTag("sheets"u8))
				{
					var sheetsDepth = scanner.ElementDepth;
					while (await scanner.ReadChildAsync(sheetsDepth, async, cancellationToken).ConfigureAwait(false))
					{
						if (scanner.IsStartTag("sheet"u8))
						{
							sheets.Add(ReadSheet(scanner, relationships, archive));
						}

						await scanner.SkipElementAsync(async, cancellationToken).ConfigureAwait(false);
					}

					continue;
				}
				else if (scanner.IsStartTag("definedNames"u8))
				{
					var namesDepth = scanner.ElementDepth;
					while (await scanner.ReadChildAsync(namesDepth, async, cancellationToken).ConfigureAwait(false))
					{
						if (scanner.IsStartTag("definedName"u8))
						{
							// Reads through the name's end tag.
							await ReadNameAsync(scanner, async, cancellationToken).ConfigureAwait(false);
						}
						else
						{
							await scanner.SkipElementAsync(async, cancellationToken).ConfigureAwait(false);
						}
					}

					continue;
				}

				await scanner.SkipElementAsync(async, cancellationToken).ConfigureAwait(false);
			}
		}
		finally
		{
			await scanner.DisposeAsync(async).ConfigureAwait(false);
		}
	}

	/// <summary>Reads a <c>definedName</c> element: its name, scope and visibility, and its text, through its end tag.</summary>
	/// <param name="scanner">The scanner, at the element's start tag.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task that completes after the element.</returns>
	/// <exception cref="InvalidDataException">The name has no name, or an attribute's value is not one.</exception>
	private async ValueTask ReadNameAsync(XmlScanner scanner, bool async, CancellationToken cancellationToken)
	{
		string? name = null;
		int? localSheetId = null;
		var hidden = false;
		var attributes = scanner.Attributes;
		while (attributes.MoveNext())
		{
			if (attributes.IsName("name"u8))
			{
				name = attributes.DecodeValue();
			}
			else if (attributes.IsName("localSheetId"u8))
			{
				localSheetId = attributes.GetInt32();
				if (localSheetId < 0)
				{
					throw attributes.InvalidValue("a sheet's index (0 or more)");
				}
			}
			else if (attributes.IsName("hidden"u8))
			{
				hidden = attributes.GetBoolean();
			}
		}

		if (string.IsNullOrEmpty(name))
		{
			throw scanner.Error("a defined name has no name");
		}

		// The formula: its XML decoded, then trimmed, then its escapes, as a cell's formula is read.
		var text = await scanner.ReadTextAsync(async, cancellationToken).ConfigureAwait(false);
		var length = XmlText.DecodeEscapes(text.AsSpan(0, XmlText.TrimWhitespace(text)));
		names.Add(new WorkbookName(name!, localSheetId, hidden, Encoding.UTF8.GetString(text, 0, length)));
	}

	/// <summary>
	/// Checks the defined names once the sheets are known (they come first in the part): each <c>localSheetId</c> must be a
	/// sheet's index. Of two names with one name, ignoring case, and one scope, the first counts.
	/// </summary>
	/// <exception cref="InvalidDataException">A name's <c>localSheetId</c> is not a sheet's index.</exception>
	private void CheckNames()
	{
		foreach (var name in names)
		{
			if (name.LocalSheetId >= sheets.Count)
			{
				var range = sheets.Count == 0 ? "the workbook has no sheets" : $"its sheets are 0 to {sheets.Count - 1}";

				throw new InvalidDataException($"The defined name \"{name.Name}\" of {PartName} has the localSheetId {name.LocalSheetId}, which is not a sheet's index: {range}.");
			}
		}

		var kept = FirstOfEach(names);
		names.Clear();
		names.AddRange(kept);
	}

	/// <summary>Reads each worksheet's tables: the parts of its <c>table</c> relationships that exist.</summary>
	/// <param name="archive">The package.</param>
	/// <param name="limits">The limits of the call.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task that completes when the tables are read.</returns>
	/// <exception cref="InvalidDataException">A relationships part or a table part can't be read, passes a limit, or describes no table.</exception>
	private async ValueTask ReadTablesAsync(PackageArchive archive, PartLimits limits, bool async, CancellationToken cancellationToken)
	{
		foreach (var sheet in sheets)
		{
			if (sheet.Kind != ExcelSheetKind.Worksheet || sheet.PartName is null)
			{
				continue;
			}

			var relationships = await Relationships.LoadAsync(archive, sheet.PartName, limits, async, cancellationToken).ConfigureAwait(false);
			if (relationships is null)
			{
				continue;
			}

			List<TablePart>? tables = null;
			foreach (var relationship in relationships.All)
			{
				if (relationship.TypeName == "table" && relationship.Target is not null && archive.Contains(relationship.Target))
				{
					(tables ??= []).Add(await TablePart.LoadAsync(archive, relationship.Target, limits, async, cancellationToken).ConfigureAwait(false));
				}
			}

			if (tables is not null)
			{
				sheet.Tables = InIdOrder(tables);
			}
		}
	}

	/// <summary>
	/// Orders a worksheet's tables by their parts' <c>id</c>s, as an <c>.xlsb</c>'s are (the user's decision of 2026-12-01,
	/// after step 15b): Excel's order, where the relationships part's may differ (<c>excel/messy.xlsx</c>'s relationships
	/// list Wrapped, NoHeader, Sales and Away, its ids and Excel's answer Sales, NoHeader, Wrapped and Away), and nothing more
	/// to read, the table parts being read already.
	/// </summary>
	/// <remarks>
	/// The sheet's <c>tableParts</c> lists its tables in the order of their ids in every corpus file; where the two would
	/// differ (a table moved from another sheet keeps its id, say), the ids decide [inferred: no file shows them differ]. Two
	/// tables of one id keep the relationships' order, and a table without an id, or with one that isn't a number, comes
	/// after those with one [inferred: no file holds either].
	/// </remarks>
	/// <param name="tables">The tables, in the relationships' order.</param>
	/// <returns>The tables in order.</returns>
	private static List<TablePart> InIdOrder(List<TablePart> tables)
	{
		if (tables.Count < 2)
		{
			return tables;
		}

		var order = new int[tables.Count];
		for (var i = 0; i < order.Length; i++)
		{
			order[i] = i;
		}

		// By id, the tables without one last, and by place where ids tie: a total order, so the unstable sort keeps ties.
		Array.Sort(order, (a, b) =>
		{
			var x = tables[a].Id;
			var y = tables[b].Id;
			if (x != y)
			{
				return x is null ? 1 : y is null ? -1 : x.Value.CompareTo(y.Value);
			}

			return a.CompareTo(b);
		});

		var ordered = new List<TablePart>(tables.Count);
		foreach (var index in order)
		{
			ordered.Add(tables[index]);
		}

		return ordered;
	}

	/// <summary>Reads a <c>sheet</c> element: its name, state and relationship, and from that its kind and part.</summary>
	/// <param name="scanner">The scanner, at the element's start tag.</param>
	/// <param name="relationships">The workbook part's relationships, or <see langword="null"/>.</param>
	/// <param name="archive">The package, to see whether the sheet's part is there.</param>
	/// <returns>The sheet.</returns>
	/// <exception cref="InvalidDataException">The sheet has no name, or a state that is not one of Excel's.</exception>
	private WorkbookSheet ReadSheet(XmlScanner scanner, Relationships? relationships, PackageArchive archive)
	{
		string? name = null;
		string? id = null;
		var visibility = ExcelSheetVisibility.Visible;
		var attributes = scanner.Attributes;
		while (attributes.MoveNext())
		{
			if (attributes.IsName("name"u8))
			{
				// Excel decodes the _xHHHH_ escapes of a sheet's name, as of a cell's text (checked on 2026-11-06), and
				// writes a name such as a_x0041_b as a_x005F_x0041_b.
				var decoded = new byte[attributes.Value.Length];
				var length = XmlText.DecodeEscapes(decoded.AsSpan(0, attributes.DecodeValue(decoded)));
				name = Encoding.UTF8.GetString(decoded, 0, length);
			}
			else if (attributes.IsName("id"u8))
			{
				// r:id, matched by its local name with any prefix.
				id = attributes.DecodeValue();
			}
			else if (attributes.IsName("state"u8))
			{
				visibility = attributes.DecodeValue() switch
				{
					"visible" => ExcelSheetVisibility.Visible,
					"hidden" => ExcelSheetVisibility.Hidden,
					"veryHidden" => ExcelSheetVisibility.VeryHidden,
					_ => throw attributes.InvalidValue("a sheet state (visible, hidden or veryHidden)"),
				};
			}
		}

		if (name is null)
		{
			throw scanner.Error("a sheet has no name");
		}

		return Locate(name, sheets.Count, visibility, id, relationships, archive, PartName, "it has no relationship id (r:id)");
	}

	/// <summary>Compares a defined name's name, ignoring case as Excel does, and its scope.</summary>
	private sealed class NameComparer : IEqualityComparer<(string Name, int Scope)>
	{
		/// <inheritdoc/>
		public bool Equals((string Name, int Scope) x, (string Name, int Scope) y) =>
			x.Scope == y.Scope && string.Equals(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);

		/// <inheritdoc/>
		public int GetHashCode((string Name, int Scope) obj) => StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Name) ^ obj.Scope;
	}
}
