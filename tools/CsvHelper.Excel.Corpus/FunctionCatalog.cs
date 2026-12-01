using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// The function catalog of Phase 10's session K2 (the plan of steps 14 to 21, recommendations 27 and 30): every Ftab
/// function of Apache POI's list and of Excel 2007's additions, and the future functions, each in a valid call, which the
/// corpus tool writes as <c>excel/catalog.xlsx</c>'s source with formulas and no values, for Excel only to open and save
/// as <c>.xlsx</c>, <c>.xlsb</c> and <c>.xls</c>, so that the binary saves give Excel's own id of each function. The tests
/// link this file, so it reads no file and needs nothing of Windows.
/// </summary>
/// <remarks>
/// <para>
/// Three lists, by where each comes from (the lanes' rule 12, a table from memory checked by an independent source):
/// </para>
/// <list type="bullet">
/// <item>Ftab ids 0 to 367: POI 6.0.0's <c>functionMetadata.txt</c>, read from the pinned jar (<see cref="ReadPoi"/>),
/// each id's last definition, as POI reads it, less <see cref="MacroOnly"/>.</item>
/// <item>Ftab ids 368 to 484, Excel 2007's (<see cref="Excel2007"/>): lane K's transcription from memory, checked against
/// LibreOffice's import filter's BIFF12 table, read as data offline, and by Excel's <c>.xlsb</c> save in session K2.</item>
/// <item>The future functions (<see cref="Future"/>), which an <c>.xlsx</c> writes with <c>_xlfn.</c>: lane K's
/// transcription from memory, checked against LibreOffice's list of those it writes so, and by Excel's saves and answers in
/// session K2, where a name Excel doesn't know keeps its prefix in COM's <c>Formula</c>.</item>
/// </list>
/// <para>
/// Every argument is <see cref="Argument"/>, an empty cell, which a parameter of any class takes; a call has two arguments
/// where the function takes two, else its fewest or its most. The few that need names or a <c>LAMBDA</c> have a call of
/// their own. Nothing is computed, so a function's arguments need only parse.
/// </para>
/// </remarks>
internal static class FunctionCatalog
{
	/// <summary>The entry of POI's jar that lists Ftab.</summary>
	public const string PoiEntry = "org/apache/poi/ss/formula/function/functionMetadata.txt";

	/// <summary>The jar, as <c>java/jars.txt</c> pins it.</summary>
	public const string PoiJar = "poi-6.0.0.jar";

	/// <summary>The argument of every call: an empty cell, which is no formula's.</summary>
	public const string Argument = "$E$1";

	/// <summary>The sheet of POI's Ftab.</summary>
	public const string FtabSheet = "Ftab";

	/// <summary>The sheet of Excel 2007's Ftab ids, 368 to 484.</summary>
	public const string Excel2007Sheet = "Excel2007";

	/// <summary>The sheet of the future functions.</summary>
	public const string FutureSheet = "Future";

	/// <summary>The prefix an <c>.xlsx</c> writes before a future function.</summary>
	public const string FuturePrefix = "_xlfn.";

	/// <summary>The prefix an <c>.xlsx</c> writes before a future function that a worksheet's dynamic arrays brought.</summary>
	public const string WorksheetPrefix = "_xlfn._xlws.";

	/// <summary>
	/// POI's Ftab entries that only a macro sheet takes, which a worksheet's call would make Excel repair the catalog: left
	/// out. The first 21 are from memory; Excel's check of 2026-12-01 (K0, build 20625: a workbook of each on a sheet of its
	/// own, <see cref="MacroCheck"/>) refused them all on a worksheet, and <c>CALL</c> and <c>REGISTER.ID</c> too, which memory
	/// had kept.
	/// </summary>
	public static readonly string[] MacroOnly =
	[
		"GOTO", "RETURN", "ABSREF", "RELREF", "ARGUMENT", "ERROR", "STEP", "EXEC", "GET.CELL", "GET.WORKSPACE", "GET.WINDOW", "GET.DOCUMENT", "END.IF",
		"LAST.ERROR", "EVALUATE", "APP.TITLE", "WINDOW.TITLE", "SAVE.TOOLBAR", "ENABLE.TOOL", "PRESS.TOOL", "GET.WORKBOOK", "CALL", "REGISTER.ID",
	];

	/// <summary>
	/// POI's Ftab entries the catalog keeps on a worksheet though they might have been a locale's or the macro sheet's [from
	/// memory]: K0's check opens each on a sheet of its own beside <see cref="MacroOnly"/>, and found each kept (2026-12-01).
	/// </summary>
	public static readonly string[] KeptDoubtful = ["DATESTRING", "NUMBERSTRING"];

	/// <summary>
	/// The functions that would give a path, the time or a result from the network if Excel computed them (plan,
	/// recommendation 30): left out of the catalog when the smoke run shows Excel computing <c>NOW()</c>.
	/// </summary>
	public static readonly string[] PathTimeNetwork = ["NOW", "TODAY", "INFO", "CELL", "WEBSERVICE", "IMAGE", "STOCKHISTORY", "TRANSLATE", "DETECTLANGUAGE"];

	/// <summary>
	/// Future functions never catalogued [from memory]: Python in Excel and Copilot send the workbook's data to Microsoft's
	/// service when computed, and their stored forms aren't known here.
	/// </summary>
	public static readonly string[] NeverCatalogued = ["PY", "COPILOT"];

	/// <summary>
	/// Ftab ids 368 to 484, Excel 2007's additions, each with its fewest and most arguments [from memory; checked against
	/// LibreOffice's BIFF12 table, and by Excel's <c>.xlsb</c> save in session K2]. The counts serve the calls alone:
	/// <c>ODDLYIELD</c>'s 7 to 8 from memory are 8 to 9 in LibreOffice's table, so it is given 8, which both take.
	/// </summary>
	public static readonly IReadOnlyList<CatalogFunction> Excel2007 =
	[
		new(368, "BAHTTEXT", 1, 1), new(369, "THAIDAYOFWEEK", 1, 1), new(370, "THAIDIGIT", 1, 1), new(371, "THAIMONTHOFYEAR", 1, 1),
		new(372, "THAINUMSOUND", 1, 1), new(373, "THAINUMSTRING", 1, 1), new(374, "THAISTRINGLENGTH", 1, 1), new(375, "ISTHAIDIGIT", 1, 1),
		new(376, "ROUNDBAHTDOWN", 1, 1), new(377, "ROUNDBAHTUP", 1, 1), new(378, "THAIYEAR", 1, 1), new(379, "RTD", 3, 255),
		new(380, "CUBEVALUE", 1, 255), new(381, "CUBEMEMBER", 2, 3), new(382, "CUBEMEMBERPROPERTY", 3, 3), new(383, "CUBERANKEDMEMBER", 3, 4),
		new(384, "HEX2BIN", 1, 2), new(385, "HEX2DEC", 1, 1), new(386, "HEX2OCT", 1, 2), new(387, "DEC2BIN", 1, 2), new(388, "DEC2HEX", 1, 2),
		new(389, "DEC2OCT", 1, 2), new(390, "OCT2BIN", 1, 2), new(391, "OCT2HEX", 1, 2), new(392, "OCT2DEC", 1, 1), new(393, "BIN2DEC", 1, 1),
		new(394, "BIN2OCT", 1, 2), new(395, "BIN2HEX", 1, 2), new(396, "IMSUB", 2, 2), new(397, "IMDIV", 2, 2), new(398, "IMPOWER", 2, 2),
		new(399, "IMABS", 1, 1), new(400, "IMSQRT", 1, 1), new(401, "IMLN", 1, 1), new(402, "IMLOG2", 1, 1), new(403, "IMLOG10", 1, 1),
		new(404, "IMSIN", 1, 1), new(405, "IMCOS", 1, 1), new(406, "IMEXP", 1, 1), new(407, "IMARGUMENT", 1, 1), new(408, "IMCONJUGATE", 1, 1),
		new(409, "IMAGINARY", 1, 1), new(410, "IMREAL", 1, 1), new(411, "COMPLEX", 2, 3), new(412, "IMSUM", 1, 255), new(413, "IMPRODUCT", 1, 255),
		new(414, "SERIESSUM", 4, 4), new(415, "FACTDOUBLE", 1, 1), new(416, "SQRTPI", 1, 1), new(417, "QUOTIENT", 2, 2), new(418, "DELTA", 1, 2),
		new(419, "GESTEP", 1, 2), new(420, "ISEVEN", 1, 1), new(421, "ISODD", 1, 1), new(422, "MROUND", 2, 2), new(423, "ERF", 1, 2),
		new(424, "ERFC", 1, 1), new(425, "BESSELJ", 2, 2), new(426, "BESSELK", 2, 2), new(427, "BESSELY", 2, 2), new(428, "BESSELI", 2, 2),
		new(429, "XIRR", 2, 3), new(430, "XNPV", 3, 3), new(431, "PRICEMAT", 5, 6), new(432, "YIELDMAT", 5, 6), new(433, "INTRATE", 4, 5),
		new(434, "RECEIVED", 4, 5), new(435, "DISC", 4, 5), new(436, "PRICEDISC", 4, 5), new(437, "YIELDDISC", 4, 5), new(438, "TBILLEQ", 3, 3),
		new(439, "TBILLPRICE", 3, 3), new(440, "TBILLYIELD", 3, 3), new(441, "PRICE", 6, 7), new(442, "YIELD", 6, 7), new(443, "DOLLARDE", 2, 2),
		new(444, "DOLLARFR", 2, 2), new(445, "NOMINAL", 2, 2), new(446, "EFFECT", 2, 2), new(447, "CUMPRINC", 6, 6), new(448, "CUMIPMT", 6, 6),
		new(449, "EDATE", 2, 2), new(450, "EOMONTH", 2, 2), new(451, "YEARFRAC", 2, 3), new(452, "COUPDAYBS", 3, 4), new(453, "COUPDAYS", 3, 4),
		new(454, "COUPDAYSNC", 3, 4), new(455, "COUPNCD", 3, 4), new(456, "COUPNUM", 3, 4), new(457, "COUPPCD", 3, 4), new(458, "DURATION", 5, 6),
		new(459, "MDURATION", 5, 6), new(460, "ODDLPRICE", 7, 8), new(461, "ODDLYIELD", 8, 8), new(462, "ODDFPRICE", 8, 9), new(463, "ODDFYIELD", 8, 9),
		new(464, "RANDBETWEEN", 2, 2), new(465, "WEEKNUM", 1, 2), new(466, "AMORDEGRC", 6, 7), new(467, "AMORLINC", 6, 7), new(468, "CONVERT", 3, 3),
		new(469, "ACCRINT", 6, 8), new(470, "ACCRINTM", 4, 5), new(471, "WORKDAY", 2, 3), new(472, "NETWORKDAYS", 2, 3), new(473, "GCD", 1, 255),
		new(474, "MULTINOMIAL", 1, 255), new(475, "LCM", 1, 255), new(476, "FVSCHEDULE", 2, 2), new(477, "CUBEKPIMEMBER", 3, 4), new(478, "CUBESET", 2, 5),
		new(479, "CUBESETCOUNT", 1, 1), new(480, "IFERROR", 2, 2), new(481, "COUNTIFS", 2, 254), new(482, "SUMIFS", 3, 255), new(483, "AVERAGEIF", 2, 3),
		new(484, "AVERAGEIFS", 3, 255),
	];

	/// <summary>
	/// The future functions, which the binary formats call through a hidden name of <c>_xlfn.</c> and their name, each with its
	/// fewest and most arguments, its prefix in an <c>.xlsx</c> (<c>_xlfn.</c>, <c>_xlfn._xlws.</c>, or none), and the call of
	/// those that need names or a <c>LAMBDA</c> [from memory; checked against LibreOffice's list, Excel's corpus saves
	/// (<c>text.xlsx</c>, <c>errors.xlsx</c>, <c>typed.xlsx</c>) and Excel's saves and answers in K2]. <c>ISO.CEILING</c>,
	/// <c>NETWORKDAYS.INTL</c> and <c>WORKDAY.INTL</c>, future functions from memory, are bare in an <c>.xlsx</c> by
	/// LibreOffice's table, which the catalog follows, and <c>ECMA.CEILING</c> by Excel's save of the catalog (K0,
	/// 2026-12-01, build 20625), which wrote it bare though the source had <c>_xlfn.</c>; the binaries call all four through
	/// <c>_xlfn.</c> names.
	/// </summary>
	public static readonly IReadOnlyList<FutureFunction> Future =
	[
		// Excel 2010.
		new("AGGREGATE", 3, 255), new("BETA.DIST", 4, 6), new("BETA.INV", 3, 5), new("BINOM.DIST", 4, 4), new("BINOM.INV", 3, 3), new("CEILING.PRECISE", 1, 2),
		new("CHISQ.DIST", 3, 3), new("CHISQ.DIST.RT", 2, 2), new("CHISQ.INV", 2, 2), new("CHISQ.INV.RT", 2, 2), new("CHISQ.TEST", 2, 2), new("CONFIDENCE.NORM", 3, 3),
		new("CONFIDENCE.T", 3, 3), new("COVARIANCE.P", 2, 2), new("COVARIANCE.S", 2, 2), new("ECMA.CEILING", 2, 2) { Prefix = "" }, new("ERF.PRECISE", 1, 1), new("ERFC.PRECISE", 1, 1),
		new("EXPON.DIST", 3, 3), new("F.DIST", 4, 4), new("F.DIST.RT", 3, 3), new("F.INV", 3, 3), new("F.INV.RT", 3, 3), new("F.TEST", 2, 2),
		new("FLOOR.PRECISE", 1, 2), new("GAMMA.DIST", 4, 4), new("GAMMA.INV", 3, 3), new("GAMMALN.PRECISE", 1, 1), new("HYPGEOM.DIST", 5, 5), new("ISO.CEILING", 1, 2) { Prefix = "" },
		new("LOGNORM.DIST", 4, 4), new("LOGNORM.INV", 3, 3), new("MODE.MULT", 1, 254), new("MODE.SNGL", 1, 254), new("NEGBINOM.DIST", 4, 4), new("NETWORKDAYS.INTL", 2, 4) { Prefix = "" },
		new("NORM.DIST", 4, 4), new("NORM.INV", 3, 3), new("NORM.S.DIST", 2, 2), new("NORM.S.INV", 1, 1), new("PERCENTILE.EXC", 2, 2), new("PERCENTILE.INC", 2, 2),
		new("PERCENTRANK.EXC", 2, 3), new("PERCENTRANK.INC", 2, 3), new("POISSON.DIST", 3, 3), new("QUARTILE.EXC", 2, 2), new("QUARTILE.INC", 2, 2), new("RANK.AVG", 2, 3),
		new("RANK.EQ", 2, 3), new("STDEV.P", 1, 254), new("STDEV.S", 1, 254), new("T.DIST", 3, 3), new("T.DIST.2T", 2, 2), new("T.DIST.RT", 2, 2), new("T.INV", 2, 2),
		new("T.INV.2T", 2, 2), new("T.TEST", 4, 4), new("VAR.P", 1, 254), new("VAR.S", 1, 254), new("WEIBULL.DIST", 4, 4), new("WORKDAY.INTL", 2, 4) { Prefix = "" }, new("Z.TEST", 2, 3),

		// Excel 2013.
		new("ACOT", 1, 1), new("ACOTH", 1, 1), new("ARABIC", 1, 1), new("BASE", 2, 3), new("BINOM.DIST.RANGE", 3, 4), new("BITAND", 2, 2), new("BITLSHIFT", 2, 2),
		new("BITOR", 2, 2), new("BITRSHIFT", 2, 2), new("BITXOR", 2, 2), new("CEILING.MATH", 1, 3), new("COMBINA", 2, 2), new("COT", 1, 1), new("COTH", 1, 1),
		new("CSC", 1, 1), new("CSCH", 1, 1), new("DAYS", 2, 2), new("DECIMAL", 2, 2), new("ENCODEURL", 1, 1), new("FILTERXML", 2, 2), new("FLOOR.MATH", 1, 3),
		new("FORMULATEXT", 1, 1), new("GAMMA", 1, 1), new("GAUSS", 1, 1), new("IFNA", 2, 2), new("IMCOSH", 1, 1), new("IMCOT", 1, 1), new("IMCSC", 1, 1),
		new("IMCSCH", 1, 1), new("IMSEC", 1, 1), new("IMSECH", 1, 1), new("IMSINH", 1, 1), new("IMTAN", 1, 1), new("ISFORMULA", 1, 1), new("ISOWEEKNUM", 1, 1),
		new("MUNIT", 1, 1), new("NUMBERVALUE", 1, 3), new("PDURATION", 3, 3), new("PERMUTATIONA", 2, 2), new("PHI", 1, 1), new("RRI", 3, 3), new("SEC", 1, 1),
		new("SECH", 1, 1), new("SHEET", 0, 1), new("SHEETS", 0, 1), new("SKEW.P", 1, 254), new("UNICHAR", 1, 1), new("UNICODE", 1, 1), new("WEBSERVICE", 1, 1),
		new("XOR", 1, 254),

		// Excel 2016 and 2019.
		new("CONCAT", 1, 254), new("FORECAST.ETS", 3, 6), new("FORECAST.ETS.CONFINT", 4, 7), new("FORECAST.ETS.SEASONALITY", 2, 4), new("FORECAST.ETS.STAT", 3, 6),
		new("FORECAST.LINEAR", 3, 3), new("IFS", 2, 254), new("MAXIFS", 3, 254), new("MINIFS", 3, 254), new("SWITCH", 3, 254), new("TEXTJOIN", 3, 254),

		// Excel 365: dynamic arrays, LAMBDA and after.
		new("ANCHORARRAY", 1, 1), new("ARRAYTOTEXT", 1, 2),
		new("BYCOL", 2, 2) { Call = "_xlfn.BYCOL($E$1,_xlfn.LAMBDA(_xlpm.x,_xlpm.x))" },
		new("BYROW", 2, 2) { Call = "_xlfn.BYROW($E$1,_xlfn.LAMBDA(_xlpm.x,_xlpm.x))" },
		new("CHOOSECOLS", 2, 254), new("CHOOSEROWS", 2, 254), new("DETECTLANGUAGE", 1, 1), new("DROP", 2, 3), new("EXPAND", 2, 4), new("FIELDVALUE", 2, 2),
		new("FILTER", 2, 3) { Prefix = WorksheetPrefix },
		new("GROUPBY", 3, 8) { Call = "_xlfn.GROUPBY($E$1,$E$1,_xlfn.LAMBDA(_xlpm.x,SUM(_xlpm.x)))" },
		new("HSTACK", 1, 254), new("IMAGE", 1, 5),
		new("ISOMITTED", 1, 1) { Call = "_xlfn.LAMBDA(_xlpm.x,_xlfn.ISOMITTED(_xlpm.x))" },
		new("LAMBDA", 1, 253) { Call = "_xlfn.LAMBDA(_xlpm.x,_xlpm.x)" },
		new("LET", 3, 253) { Call = "_xlfn.LET(_xlpm.x,$E$1,_xlpm.x)" },
		new("MAKEARRAY", 3, 3) { Call = "_xlfn.MAKEARRAY($E$1,$E$1,_xlfn.LAMBDA(_xlpm.r,_xlpm.c,_xlpm.r))" },
		new("MAP", 2, 254) { Call = "_xlfn.MAP($E$1,_xlfn.LAMBDA(_xlpm.x,_xlpm.x))" },
		new("PERCENTOF", 1, 2),
		new("PIVOTBY", 4, 11) { Call = "_xlfn.PIVOTBY($E$1,$E$1,$E$1,_xlfn.LAMBDA(_xlpm.x,SUM(_xlpm.x)))" },
		new("RANDARRAY", 0, 5),
		new("REDUCE", 3, 3) { Call = "_xlfn.REDUCE($E$1,$E$1,_xlfn.LAMBDA(_xlpm.a,_xlpm.b,_xlpm.a))" },
		new("REGEXEXTRACT", 2, 4), new("REGEXREPLACE", 3, 6), new("REGEXTEST", 2, 3),
		new("SCAN", 3, 3) { Call = "_xlfn.SCAN($E$1,$E$1,_xlfn.LAMBDA(_xlpm.a,_xlpm.b,_xlpm.a))" },
		new("SEQUENCE", 1, 4), new("SINGLE", 1, 1),
		new("SORT", 1, 4) { Prefix = WorksheetPrefix },
		new("SORTBY", 2, 254), new("STOCKHISTORY", 2, 11), new("TAKE", 2, 3), new("TEXTAFTER", 2, 6), new("TEXTBEFORE", 2, 6), new("TEXTSPLIT", 2, 6),
		new("TOCOL", 1, 3), new("TOROW", 1, 3), new("TRANSLATE", 1, 3), new("TRIMRANGE", 1, 3), new("UNIQUE", 1, 3), new("VALUETOTEXT", 1, 2), new("VSTACK", 1, 254),
		new("WRAPCOLS", 2, 3), new("WRAPROWS", 2, 3), new("XLOOKUP", 3, 6), new("XMATCH", 2, 4),
	];

	/// <summary>
	/// Reads POI's Ftab: each line an id, a name, the fewest and the most arguments, and more; comments and blank lines
	/// skipped; an id defined again (a later BIFF's, such as 14 <c>FIXED</c>'s three arguments) taking its last definition,
	/// as POI does. In id order.
	/// </summary>
	/// <param name="text">The text of <c>functionMetadata.txt</c>.</param>
	/// <returns>The entries.</returns>
	/// <exception cref="FormatException">A line isn't an entry.</exception>
	public static List<CatalogFunction> ReadPoi(string text)
	{
		var entries = new SortedDictionary<int, CatalogFunction>();
		foreach (var line in text.Split('\n').Select(l => l.TrimEnd('\r')))
		{
			if (line.Trim().Length == 0 || line.StartsWith("#", StringComparison.Ordinal))
			{
				continue;
			}

			var fields = line.Split('\t');
			if (fields.Length < 4)
			{
				throw new FormatException($"POI's Ftab has a line that isn't an entry: {line}");
			}

			var id = int.Parse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture);
			entries[id] = new CatalogFunction(id, fields[1], int.Parse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture), int.Parse(fields[3], NumberStyles.None, CultureInfo.InvariantCulture));
		}

		return [.. entries.Values];
	}

	/// <summary>The text of POI's Ftab in its jar.</summary>
	/// <param name="jar">The jar's bytes.</param>
	/// <returns>The text, as UTF-8.</returns>
	/// <exception cref="InvalidOperationException">The jar has no such entry.</exception>
	public static string ReadPoiText(byte[] jar)
	{
		using var zip = new ZipArchive(new MemoryStream(jar, false), ZipArchiveMode.Read);
		var entry = zip.GetEntry(PoiEntry) ?? throw new InvalidOperationException($"POI's jar has no {PoiEntry}.");
		using var reader = new StreamReader(entry.Open(), Encoding.UTF8);

		return reader.ReadToEnd();
	}

	/// <summary>
	/// What a row's function is in the binary saves: its Ftab id as text, or for a future function the hidden name it is
	/// called through, <c>_xlfn.</c> (and <c>_xlws.</c>) and its name, whatever its prefix in an <c>.xlsx</c>.
	/// </summary>
	/// <param name="row">The row.</param>
	/// <returns>The id or the name.</returns>
	public static string BinaryName(CatalogRow row) =>
		row.Id is { } id ? id.ToString(CultureInfo.InvariantCulture) : (row.Prefix.Length == 0 ? FuturePrefix : row.Prefix) + row.Name;

	/// <summary>How many arguments a call passes: two where the function takes two, else its fewest or its most.</summary>
	/// <param name="min">Its fewest.</param>
	/// <param name="max">Its most.</param>
	/// <returns>The count.</returns>
	public static int Count(int min, int max) => Math.Max(min, Math.Min(2, max));

	/// <summary>A call of a function, as an <c>.xlsx</c> stores it: its prefix, its name and <see cref="Count"/> arguments.</summary>
	/// <param name="prefix">Its prefix: none, <see cref="FuturePrefix"/> or <see cref="WorksheetPrefix"/>.</param>
	/// <param name="name">Its name.</param>
	/// <param name="min">Its fewest arguments.</param>
	/// <param name="max">Its most.</param>
	/// <returns>The formula, without <c>=</c>.</returns>
	public static string Call(string prefix, string name, int min, int max) => prefix + name + "(" + string.Join(",", Enumerable.Repeat(Argument, Count(min, max))) + ")";

	/// <summary>
	/// The catalog's rows: POI's Ftab less <see cref="MacroOnly"/> on <see cref="FtabSheet"/>, <see cref="Excel2007"/> on
	/// <see cref="Excel2007Sheet"/> and <see cref="Future"/> on <see cref="FutureSheet"/>, each from row 2, less
	/// <see cref="PathTimeNetwork"/> when it is left out.
	/// </summary>
	/// <param name="poi">POI's Ftab (<see cref="ReadPoi"/>).</param>
	/// <param name="leaveOutPathTimeNetwork">Whether the path, time and network functions are left out.</param>
	/// <returns>The rows, sheet by sheet.</returns>
	/// <exception cref="InvalidOperationException">POI's list reaches past id 367, or names a function twice.</exception>
	public static List<CatalogRow> Rows(IReadOnlyList<CatalogFunction> poi, bool leaveOutPathTimeNetwork)
	{
		if (poi.Any(f => f.Id >= Excel2007[0].Id))
		{
			throw new InvalidOperationException($"POI's Ftab reaches id {poi.Max(f => f.Id)}, past the {Excel2007[0].Id - 1} the catalog takes from it.");
		}

		bool Kept(string name) => !(leaveOutPathTimeNetwork && PathTimeNetwork.Contains(name, StringComparer.Ordinal));

		var rows = new List<CatalogRow>();
		var row = 2;
		foreach (var function in poi.Where(f => !MacroOnly.Contains(f.Name, StringComparer.Ordinal) && Kept(f.Name)))
		{
			rows.Add(new CatalogRow(FtabSheet, row++, function.Id, function.Name, "", Call("", function.Name, function.Min, function.Max)));
		}

		row = 2;
		foreach (var function in Excel2007.Where(f => Kept(f.Name)))
		{
			rows.Add(new CatalogRow(Excel2007Sheet, row++, function.Id, function.Name, "", Call("", function.Name, function.Min, function.Max)));
		}

		row = 2;
		foreach (var function in Future.Where(f => Kept(f.Name)))
		{
			rows.Add(new CatalogRow(FutureSheet, row++, null, function.Name, function.Prefix, function.Call ?? Call(function.Prefix, function.Name, function.Min, function.Max)));
		}

		var twice = rows.GroupBy(r => r.Name, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
		if (twice.Count > 0)
		{
			throw new InvalidOperationException($"The catalog names {string.Join(", ", twice)} more than once.");
		}

		return rows;
	}

	/// <summary>
	/// K0's check of the macro sheet's functions: <see cref="MacroOnly"/> and <see cref="KeptDoubtful"/>, each called on a
	/// worksheet of its own, and <c>SUM</c> on the first as a control, so that Excel's repair, which works by part, shows which
	/// it refuses on a worksheet. Each POI function the check names must be in POI's list.
	/// </summary>
	/// <param name="poi">POI's Ftab (<see cref="ReadPoi"/>).</param>
	/// <returns>The rows: one a sheet, named <c>M1</c>, <c>M2</c> and on, in C2.</returns>
	/// <exception cref="InvalidOperationException">A function the check names isn't in POI's list.</exception>
	public static List<CatalogRow> MacroCheck(IReadOnlyList<CatalogFunction> poi)
	{
		var rows = new List<CatalogRow>();
		var sheet = 1;
		foreach (var name in new[] { "SUM" }.Concat(MacroOnly).Concat(KeptDoubtful))
		{
			var function = poi.FirstOrDefault(f => f.Name == name) ?? throw new InvalidOperationException($"POI's Ftab has no {name}.");
			rows.Add(new CatalogRow("M" + sheet++.ToString(CultureInfo.InvariantCulture), 2, function.Id, function.Name, "", Call("", function.Name, function.Min, function.Max)));
		}

		return rows;
	}

	/// <summary>
	/// The smoke run's rows (plan, recommendation 30): <c>NOW()</c>, <c>TODAY()</c> and <c>RAND()</c>, whose saved values
	/// must stay empty when Excel only opens and saves a workbook, else Excel computed them.
	/// </summary>
	/// <returns>The rows, on a sheet <c>Now</c>.</returns>
	public static List<CatalogRow> NowCheck() =>
	[
		new("Now", 2, 74, "NOW", "", "NOW()"),
		new("Now", 3, 221, "TODAY", "", "TODAY()"),
		new("Now", 4, 63, "RAND", "", "RAND()"),
	];
}

/// <summary>A function of Ftab.</summary>
/// <param name="Id">Its id, which <c>PtgFunc</c> and <c>PtgFuncVar</c> store.</param>
/// <param name="Name">Its name, as an <c>.xlsx</c> writes it.</param>
/// <param name="Min">Its fewest arguments.</param>
/// <param name="Max">Its most.</param>
internal sealed record CatalogFunction(int Id, string Name, int Min, int Max);

/// <summary>A future function: one the binary formats call through a hidden name of <c>_xlfn.</c> and its name, which an <c>.xlsx</c> mostly writes with that prefix.</summary>
/// <param name="Name">Its name, without its prefix.</param>
/// <param name="Min">Its fewest arguments.</param>
/// <param name="Max">Its most.</param>
internal sealed record FutureFunction(string Name, int Min, int Max)
{
	/// <summary>Its prefix in an <c>.xlsx</c>: <c>_xlfn.</c>, <c>_xlfn._xlws.</c>, or none for one an <c>.xlsx</c> writes bare.</summary>
	public string Prefix { get; init; } = FunctionCatalog.FuturePrefix;

	/// <summary>Its call, as an <c>.xlsx</c> stores it, when it needs names or a <c>LAMBDA</c>; <see langword="null"/> for <see cref="FunctionCatalog.Call"/>'s.</summary>
	public string? Call { get; init; }
}

/// <summary>A row of the catalog: a function's call in column C, labelled in A and B.</summary>
/// <param name="Sheet">Its sheet.</param>
/// <param name="Row">Its 1-based row.</param>
/// <param name="Id">Its Ftab id, in A; <see langword="null"/> for a future function, whose prefix is in A.</param>
/// <param name="Name">Its name, in B.</param>
/// <param name="Prefix">Its prefix in an <c>.xlsx</c>.</param>
/// <param name="Formula">The call in C, as an <c>.xlsx</c> stores it, without <c>=</c>.</param>
internal sealed record CatalogRow(string Sheet, int Row, int? Id, string Name, string Prefix, string Formula);
