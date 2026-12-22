using System;
using System.Collections.Generic;
using System.Text;

namespace CsvHelper.Excel;

/// <summary>
/// Excel's table of built-in functions (Ftab: [MS-XLS] 2.5.198.17, [MS-XLSB] 2.5.98.10), which a formula's function tokens
/// (<c>PtgFunc</c>, <c>PtgFuncVar</c>) name by index: each function's name as an <c>.xlsx</c> writes it, and the number of
/// arguments a <c>PtgFunc</c> of it takes, which its token doesn't say. Both layouts number the functions alike, so one
/// table serves BIFF8 and BIFF12: ids 0 to 379 are BIFF8's, and BIFF12 adds 380 to 484 (the cube functions, the Analysis
/// ToolPak's, and Excel 2007's), which an <c>.xls</c> holds otherwise (<see cref="FormulaContext"/>).
/// </summary>
/// <remarks>
/// <para>
/// <b>Where the table comes from</b> (Phase 10's recommendation 27; <c>docs/plans/excel.md</c>, step 15a). It was written
/// from memory and then checked against two independent lists: Apache POI 6.0.0's <c>functionMetadata.txt</c> (ids 0 to
/// 367, 282 functions with their argument counts) and LibreOffice 26.8's import filter (its BIFF8 and BIFF12 ids, read
/// from <c>scfiltlo.dll</c>). An entry marked <c>// memory</c> is one POI doesn't list; <c>LibreOffice</c> after it says
/// LibreOffice's filter lists it with the same id (and, where its argument count is fixed, the same count). The corpus's
/// function catalog, the worksheet functions saved by Excel in all three formats, confirms those entries; macro functions,
/// which no worksheet formula calls, remain as those lists or memory have them.
/// </para>
/// <para>
/// <b>Arguments.</b> A <c>PtgFuncVar</c> carries its own count; a <c>PtgFunc</c> takes the function's fixed count, so a
/// function whose count varies is <see cref="Variable"/>, and a <c>PtgFunc</c> of it can't be rendered. A macro function
/// that neither list confirms is <see cref="Variable"/> too, so that an unconfirmed count never renders a wrong text.
/// </para>
/// </remarks>
internal static class FunctionTable
{
	/// <summary>A function whose number of arguments isn't fixed: only a <c>PtgFuncVar</c>, which counts them, calls it.</summary>
	public const int Variable = -1;

	/// <summary>
	/// The slot of a function the table doesn't name (255): a <c>PtgFuncVar</c> of it calls its first argument, a name
	/// (<c>_xlfn.XLOOKUP</c>, an add-in's function, a user's) or an expression (<c>LAMBDA(...)(2)</c>).
	/// </summary>
	public const int UserDefined = 255;

	/// <summary>The table's last id: <c>AVERAGEIFS</c>.</summary>
	public const int LastId = 484;

	/// <summary>Each id's name, or <see langword="null"/> for an id no function has.</summary>
	private static readonly string?[] NameById = new string?[LastId + 1];

	/// <summary>Each id's fixed number of arguments, or <see cref="Variable"/>.</summary>
	private static readonly int[] ArgumentsById = new int[LastId + 1];

	/// <summary>Each id's name's offset in <see cref="Utf8"/>, and its length in the next slot.</summary>
	private static readonly int[] Offsets = new int[2 * (LastId + 1)];

	/// <summary>Every name as UTF-8, one after another.</summary>
	private static readonly byte[] Utf8;

	/// <summary>Each name's id, for the names of <c>_xlfn.</c> functions an <c>.xls</c> holds.</summary>
	private static readonly Dictionary<string, int> IdByName = new(StringComparer.Ordinal);

	/// <summary>Builds the table from <see cref="Entries"/>.</summary>
	static FunctionTable()
	{
		var bytes = new List<byte>();
		foreach (var (id, name, arguments) in Entries())
		{
			NameById[id] = name;
			ArgumentsById[id] = arguments;
			IdByName[name] = id;
			Offsets[2 * id] = bytes.Count;
			Offsets[(2 * id) + 1] = name.Length;
			bytes.AddRange(Encoding.ASCII.GetBytes(name));
		}

		Utf8 = [.. bytes];
	}

	/// <summary>Finds a function by its id.</summary>
	/// <param name="id">The id: an Ftab index.</param>
	/// <param name="name">The function's name as an <c>.xlsx</c> writes it, ASCII.</param>
	/// <param name="arguments">The arguments a <c>PtgFunc</c> of it takes, or <see cref="Variable"/>.</param>
	/// <returns>Whether the table has a function of that id.</returns>
	public static bool TryGet(int id, out ReadOnlySpan<byte> name, out int arguments)
	{
		if ((uint)id > LastId || NameById[id] is null)
		{
			name = default;
			arguments = Variable;

			return false;
		}

		name = Utf8.AsSpan(Offsets[2 * id], Offsets[(2 * id) + 1]);
		arguments = ArgumentsById[id];

		return true;
	}

	/// <summary>A function's name by its id.</summary>
	/// <param name="id">The id.</param>
	/// <returns>The name, or <see langword="null"/> when no function has the id.</returns>
	public static string? Name(int id) => (uint)id > LastId ? null : NameById[id];

	/// <summary>Whether the table names a function: what an <c>.xlsx</c> writes without the <c>_xlfn.</c> prefix.</summary>
	/// <param name="name">The name, in capitals.</param>
	/// <returns>Whether a function of the table has it.</returns>
	public static bool Contains(string name) => IdByName.ContainsKey(name);

	/// <summary>The table: each function's id, name, and fixed number of arguments (or <see cref="Variable"/>).</summary>
	/// <returns>The entries, by id.</returns>
	private static IEnumerable<(int Id, string Name, int Arguments)> Entries()
	{
		const int V = Variable;

		return
		[
			(0, "COUNT", V),
			(1, "IF", V),
			(2, "ISNA", 1),
			(3, "ISERROR", 1),
			(4, "SUM", V),
			(5, "AVERAGE", V),
			(6, "MIN", V),
			(7, "MAX", V),
			(8, "ROW", V),
			(9, "COLUMN", V),
			(10, "NA", 0),
			(11, "NPV", V),
			(12, "STDEV", V),
			(13, "DOLLAR", V),
			(14, "FIXED", V),
			(15, "SIN", 1),
			(16, "COS", 1),
			(17, "TAN", 1),
			(18, "ATAN", 1),
			(19, "PI", 0),
			(20, "SQRT", 1),
			(21, "EXP", 1),
			(22, "LN", 1),
			(23, "LOG10", 1),
			(24, "ABS", 1),
			(25, "INT", 1),
			(26, "SIGN", 1),
			(27, "ROUND", 2),
			(28, "LOOKUP", V),
			(29, "INDEX", V),
			(30, "REPT", 2),
			(31, "MID", 3),
			(32, "LEN", 1),
			(33, "VALUE", 1),
			(34, "TRUE", 0),
			(35, "FALSE", 0),
			(36, "AND", V),
			(37, "OR", V),
			(38, "NOT", 1),
			(39, "MOD", 2),
			(40, "DCOUNT", 3),
			(41, "DSUM", 3),
			(42, "DAVERAGE", 3),
			(43, "DMIN", 3),
			(44, "DMAX", 3),
			(45, "DSTDEV", 3),
			(46, "VAR", V),
			(47, "DVAR", 3),
			(48, "TEXT", 2),
			(49, "LINEST", V),
			(50, "TREND", V),
			(51, "LOGEST", V),
			(52, "GROWTH", V),
			(53, "GOTO", 1),
			(54, "HALT", V), // memory
			(55, "RETURN", V), // POI: 1 argument; LibreOffice: variable
			(56, "PV", V),
			(57, "FV", V),
			(58, "NPER", V),
			(59, "PMT", V),
			(60, "RATE", V),
			(61, "MIRR", 3),
			(62, "IRR", V),
			(63, "RAND", 0),
			(64, "MATCH", V),
			(65, "DATE", 3),
			(66, "TIME", 3),
			(67, "DAY", 1),
			(68, "MONTH", 1),
			(69, "YEAR", 1),
			(70, "WEEKDAY", V),
			(71, "HOUR", 1),
			(72, "MINUTE", 1),
			(73, "SECOND", 1),
			(74, "NOW", 0),
			(75, "AREAS", 1),
			(76, "ROWS", 1),
			(77, "COLUMNS", 1),
			(78, "OFFSET", V),
			(79, "ABSREF", 2),
			(80, "RELREF", 2),
			(81, "ARGUMENT", V),
			(82, "SEARCH", V),
			(83, "TRANSPOSE", 1),
			(84, "ERROR", V),
			(85, "STEP", 0),
			(86, "TYPE", 1),
			(87, "ECHO", V), // memory
			(88, "SET.NAME", V), // memory
			(89, "CALLER", V), // memory
			(90, "DEREF", V), // memory
			(91, "WINDOWS", V), // memory
			(92, "SERIES", V), // memory
			(93, "DOCUMENTS", V), // memory
			(94, "ACTIVE.CELL", 0), // memory; LibreOffice
			(95, "SELECTION", V), // memory
			(96, "RESULT", V), // memory
			(97, "ATAN2", 2),
			(98, "ASIN", 1),
			(99, "ACOS", 1),
			(100, "CHOOSE", V),
			(101, "HLOOKUP", V),
			(102, "VLOOKUP", V),
			(103, "LINKS", V), // memory
			(104, "INPUT", V), // memory
			(105, "ISREF", 1),
			(106, "GET.FORMULA", V), // memory
			(107, "GET.NAME", V), // memory
			(108, "SET.VALUE", V), // memory
			(109, "LOG", V),
			(110, "EXEC", V),
			(111, "CHAR", 1),
			(112, "LOWER", 1),
			(113, "UPPER", 1),
			(114, "PROPER", 1),
			(115, "LEFT", V),
			(116, "RIGHT", V),
			(117, "EXACT", 2),
			(118, "TRIM", 1),
			(119, "REPLACE", 4),
			(120, "SUBSTITUTE", V),
			(121, "CODE", 1),
			(122, "NAMES", V), // memory
			(123, "DIRECTORY", V), // memory
			(124, "FIND", V),
			(125, "CELL", V),
			(126, "ISERR", 1),
			(127, "ISTEXT", 1),
			(128, "ISNUMBER", 1),
			(129, "ISBLANK", 1),
			(130, "T", 1),
			(131, "N", 1),
			(132, "FOPEN", V), // memory
			(133, "FCLOSE", V), // memory
			(134, "FSIZE", V), // memory
			(135, "FREADLN", V), // memory
			(136, "FREAD", V), // memory
			(137, "FWRITELN", V), // memory
			(138, "FWRITE", V), // memory
			(139, "FPOS", V), // memory
			(140, "DATEVALUE", 1),
			(141, "TIMEVALUE", 1),
			(142, "SLN", 3),
			(143, "SYD", 4),
			(144, "DDB", V),
			(145, "GET.DEF", V), // memory
			(146, "REFTEXT", V), // memory
			(147, "TEXTREF", V), // memory
			(148, "INDIRECT", V),
			(149, "REGISTER", V), // memory
			(150, "CALL", V),
			(151, "ADD.BAR", V), // memory; LibreOffice
			(152, "ADD.MENU", V), // memory; LibreOffice
			(153, "ADD.COMMAND", V), // memory; LibreOffice
			(154, "ENABLE.COMMAND", V), // memory
			(155, "CHECK.COMMAND", V), // memory
			(156, "RENAME.COMMAND", V), // memory
			(157, "SHOW.BAR", V), // memory
			(158, "DELETE.MENU", V), // memory
			(159, "DELETE.COMMAND", V), // memory
			(160, "GET.CHART.ITEM", V), // memory
			(161, "DIALOG.BOX", V), // memory
			(162, "CLEAN", 1),
			(163, "MDETERM", 1),
			(164, "MINVERSE", 1),
			(165, "MMULT", 2),
			(166, "FILES", V), // memory
			(167, "IPMT", V),
			(168, "PPMT", V),
			(169, "COUNTA", V),
			(170, "CANCEL.KEY", V), // memory
			(171, "FOR", V), // memory
			(172, "WHILE", V), // memory
			(173, "BREAK", V), // memory
			(174, "NEXT", V), // memory
			(175, "INITIATE", V), // memory
			(176, "REQUEST", V), // memory
			(177, "POKE", V), // memory
			(178, "EXECUTE", V), // memory
			(179, "TERMINATE", V), // memory
			(180, "RESTART", V), // memory
			(181, "HELP", V), // memory
			(182, "GET.BAR", V), // memory
			(183, "PRODUCT", V),
			(184, "FACT", 1),
			(185, "GET.CELL", V),
			(186, "GET.WORKSPACE", 1),
			(187, "GET.WINDOW", V),
			(188, "GET.DOCUMENT", V),
			(189, "DPRODUCT", 3),
			(190, "ISNONTEXT", 1),
			(191, "GET.NOTE", V), // memory
			(192, "NOTE", V), // memory
			(193, "STDEVP", V),
			(194, "VARP", V),
			(195, "DSTDEVP", 3),
			(196, "DVARP", 3),
			(197, "TRUNC", V),
			(198, "ISLOGICAL", 1),
			(199, "DCOUNTA", 3),
			(200, "DELETE.BAR", V), // memory
			(201, "UNREGISTER", V), // memory
			(204, "USDOLLAR", V),
			(205, "FINDB", V),
			(206, "SEARCHB", V),
			(207, "REPLACEB", 4),
			(208, "LEFTB", V),
			(209, "RIGHTB", V),
			(210, "MIDB", 3),
			(211, "LENB", 1),
			(212, "ROUNDUP", 2),
			(213, "ROUNDDOWN", 2),
			(214, "ASC", 1),
			(215, "DBCS", 1),
			(216, "RANK", V),
			(219, "ADDRESS", V),
			(220, "DAYS360", V),
			(221, "TODAY", 0),
			(222, "VDB", V),
			(223, "ELSE", V), // memory
			(224, "ELSE.IF", V), // memory
			(225, "END.IF", 0),
			(226, "FOR.CELL", V), // memory
			(227, "MEDIAN", V),
			(228, "SUMPRODUCT", V),
			(229, "SINH", 1),
			(230, "COSH", 1),
			(231, "TANH", 1),
			(232, "ASINH", 1),
			(233, "ACOSH", 1),
			(234, "ATANH", 1),
			(235, "DGET", 3),
			(236, "CREATE.OBJECT", V), // memory
			(237, "VOLATILE", V), // memory
			(238, "LAST.ERROR", 0),
			(239, "CUSTOM.UNDO", V), // memory
			(240, "CUSTOM.REPEAT", V), // memory
			(241, "FORMULA.CONVERT", V), // memory
			(242, "GET.LINK.INFO", V), // memory
			(243, "TEXT.BOX", V), // memory
			(244, "INFO", 1),
			(245, "GROUP", V), // memory
			(246, "GET.OBJECT", V), // memory
			(247, "DB", V),
			(248, "PAUSE", V), // memory
			(251, "RESUME", V), // memory
			(252, "FREQUENCY", 2),
			(253, "ADD.TOOLBAR", V), // memory
			(254, "DELETE.TOOLBAR", V), // memory
			(256, "RESET.TOOLBAR", V), // memory
			(257, "EVALUATE", 1),
			(258, "GET.TOOLBAR", V), // memory
			(259, "GET.TOOL", V), // memory
			(260, "SPELLING.CHECK", V), // memory
			(261, "ERROR.TYPE", 1),
			(262, "APP.TITLE", V),
			(263, "WINDOW.TITLE", V),
			(264, "SAVE.TOOLBAR", V),
			(265, "ENABLE.TOOL", 3),
			(266, "PRESS.TOOL", 3),
			(267, "REGISTER.ID", V),
			(268, "GET.WORKBOOK", V),
			(269, "AVEDEV", V),
			(270, "BETADIST", V),
			(271, "GAMMALN", 1),
			(272, "BETAINV", V),
			(273, "BINOMDIST", 4),
			(274, "CHIDIST", 2),
			(275, "CHIINV", 2),
			(276, "COMBIN", 2),
			(277, "CONFIDENCE", 3),
			(278, "CRITBINOM", 3),
			(279, "EVEN", 1),
			(280, "EXPONDIST", 3),
			(281, "FDIST", 3),
			(282, "FINV", 3),
			(283, "FISHER", 1),
			(284, "FISHERINV", 1),
			(285, "FLOOR", 2),
			(286, "GAMMADIST", 4),
			(287, "GAMMAINV", 3),
			(288, "CEILING", 2),
			(289, "HYPGEOMDIST", 4),
			(290, "LOGNORMDIST", 3),
			(291, "LOGINV", 3),
			(292, "NEGBINOMDIST", 3),
			(293, "NORMDIST", 4),
			(294, "NORMSDIST", 1),
			(295, "NORMINV", 3),
			(296, "NORMSINV", 1),
			(297, "STANDARDIZE", 3),
			(298, "ODD", 1),
			(299, "PERMUT", 2),
			(300, "POISSON", 3),
			(301, "TDIST", 3),
			(302, "WEIBULL", 4),
			(303, "SUMXMY2", 2),
			(304, "SUMX2MY2", 2),
			(305, "SUMX2PY2", 2),
			(306, "CHITEST", 2),
			(307, "CORREL", 2),
			(308, "COVAR", 2),
			(309, "FORECAST", 3),
			(310, "FTEST", 2),
			(311, "INTERCEPT", 2),
			(312, "PEARSON", 2),
			(313, "RSQ", 2),
			(314, "STEYX", 2),
			(315, "SLOPE", 2),
			(316, "TTEST", 4),
			(317, "PROB", V),
			(318, "DEVSQ", V),
			(319, "GEOMEAN", V),
			(320, "HARMEAN", V),
			(321, "SUMSQ", V),
			(322, "KURT", V),
			(323, "SKEW", V),
			(324, "ZTEST", V),
			(325, "LARGE", 2),
			(326, "SMALL", 2),
			(327, "QUARTILE", 2),
			(328, "PERCENTILE", 2),
			(329, "PERCENTRANK", V),
			(330, "MODE", V),
			(331, "TRIMMEAN", 2),
			(332, "TINV", 2),
			(334, "MOVIE.COMMAND", V), // memory
			(335, "GET.MOVIE", V), // memory
			(336, "CONCATENATE", V),
			(337, "POWER", 2),
			(338, "PIVOT.ADD.DATA", V), // memory
			(339, "GET.PIVOT.TABLE", V), // memory
			(340, "GET.PIVOT.FIELD", V), // memory
			(341, "GET.PIVOT.ITEM", V), // memory
			(342, "RADIANS", 1),
			(343, "DEGREES", 1),
			(344, "SUBTOTAL", V),
			(345, "SUMIF", V),
			(346, "COUNTIF", 2),
			(347, "COUNTBLANK", 1),
			(348, "SCENARIO.GET", V), // memory
			(349, "OPTIONS.LISTS.GET", V), // memory
			(350, "ISPMT", 4),
			(351, "DATEDIF", 3),
			(352, "DATESTRING", 1),
			(353, "NUMBERSTRING", 2),
			(354, "ROMAN", V),
			(355, "OPEN.DIALOG", V), // memory
			(356, "SAVE.DIALOG", V), // memory
			(357, "VIEW.GET", V), // memory
			(358, "GETPIVOTDATA", V),
			(359, "HYPERLINK", V),
			(360, "PHONETIC", 1),
			(361, "AVERAGEA", V),
			(362, "MAXA", V),
			(363, "MINA", V),
			(364, "STDEVPA", V),
			(365, "VARPA", V),
			(366, "STDEVA", V),
			(367, "VARA", V),
			(368, "BAHTTEXT", 1), // memory; LibreOffice
			(369, "THAIDAYOFWEEK", 1), // memory; LibreOffice
			(370, "THAIDIGIT", 1), // memory; LibreOffice
			(371, "THAIMONTHOFYEAR", 1), // memory; LibreOffice
			(372, "THAINUMSOUND", 1), // memory; LibreOffice
			(373, "THAINUMSTRING", 1), // memory; LibreOffice
			(374, "THAISTRINGLENGTH", 1), // memory; LibreOffice
			(375, "ISTHAIDIGIT", 1), // memory; LibreOffice
			(376, "ROUNDBAHTDOWN", 1), // memory; LibreOffice
			(377, "ROUNDBAHTUP", 1), // memory; LibreOffice
			(378, "THAIYEAR", 1), // memory; LibreOffice
			(379, "RTD", V), // memory; LibreOffice
			(380, "CUBEVALUE", V), // memory; LibreOffice
			(381, "CUBEMEMBER", V), // memory; LibreOffice
			(382, "CUBEMEMBERPROPERTY", 3), // memory; LibreOffice
			(383, "CUBERANKEDMEMBER", V), // memory; LibreOffice
			(384, "HEX2BIN", V), // memory; LibreOffice
			(385, "HEX2DEC", 1), // memory; LibreOffice
			(386, "HEX2OCT", V), // memory; LibreOffice
			(387, "DEC2BIN", V), // memory; LibreOffice
			(388, "DEC2HEX", V), // memory; LibreOffice
			(389, "DEC2OCT", V), // memory; LibreOffice
			(390, "OCT2BIN", V), // memory; LibreOffice
			(391, "OCT2HEX", V), // memory; LibreOffice
			(392, "OCT2DEC", 1), // memory; LibreOffice
			(393, "BIN2DEC", 1), // memory; LibreOffice
			(394, "BIN2OCT", V), // memory; LibreOffice
			(395, "BIN2HEX", V), // memory; LibreOffice
			(396, "IMSUB", 2), // memory; LibreOffice
			(397, "IMDIV", 2), // memory; LibreOffice
			(398, "IMPOWER", 2), // memory; LibreOffice
			(399, "IMABS", 1), // memory; LibreOffice
			(400, "IMSQRT", 1), // memory; LibreOffice
			(401, "IMLN", 1), // memory; LibreOffice
			(402, "IMLOG2", 1), // memory; LibreOffice
			(403, "IMLOG10", 1), // memory; LibreOffice
			(404, "IMSIN", 1), // memory; LibreOffice
			(405, "IMCOS", 1), // memory; LibreOffice
			(406, "IMEXP", 1), // memory; LibreOffice
			(407, "IMARGUMENT", 1), // memory; LibreOffice
			(408, "IMCONJUGATE", 1), // memory; LibreOffice
			(409, "IMAGINARY", 1), // memory; LibreOffice
			(410, "IMREAL", 1), // memory; LibreOffice
			(411, "COMPLEX", V), // memory; LibreOffice
			(412, "IMSUM", V), // memory; LibreOffice
			(413, "IMPRODUCT", V), // memory; LibreOffice
			(414, "SERIESSUM", 4), // memory; LibreOffice
			(415, "FACTDOUBLE", 1), // memory; LibreOffice
			(416, "SQRTPI", 1), // memory; LibreOffice
			(417, "QUOTIENT", 2), // memory; LibreOffice
			(418, "DELTA", V), // memory; LibreOffice
			(419, "GESTEP", V), // memory; LibreOffice
			(420, "ISEVEN", 1), // memory; LibreOffice
			(421, "ISODD", 1), // memory; LibreOffice
			(422, "MROUND", 2), // memory; LibreOffice
			(423, "ERF", V), // memory; LibreOffice
			(424, "ERFC", 1), // memory; LibreOffice
			(425, "BESSELJ", 2), // memory; LibreOffice
			(426, "BESSELK", 2), // memory; LibreOffice
			(427, "BESSELY", 2), // memory; LibreOffice
			(428, "BESSELI", 2), // memory; LibreOffice
			(429, "XIRR", V), // memory; LibreOffice
			(430, "XNPV", 3), // memory; LibreOffice
			(431, "PRICEMAT", V), // memory; LibreOffice
			(432, "YIELDMAT", V), // memory; LibreOffice
			(433, "INTRATE", V), // memory; LibreOffice
			(434, "RECEIVED", V), // memory; LibreOffice
			(435, "DISC", V), // memory; LibreOffice
			(436, "PRICEDISC", V), // memory; LibreOffice
			(437, "YIELDDISC", V), // memory; LibreOffice
			(438, "TBILLEQ", 3), // memory; LibreOffice
			(439, "TBILLPRICE", 3), // memory; LibreOffice
			(440, "TBILLYIELD", 3), // memory; LibreOffice
			(441, "PRICE", V), // memory; LibreOffice
			(442, "YIELD", V), // memory; LibreOffice
			(443, "DOLLARDE", 2), // memory; LibreOffice
			(444, "DOLLARFR", 2), // memory; LibreOffice
			(445, "NOMINAL", 2), // memory; LibreOffice
			(446, "EFFECT", 2), // memory; LibreOffice
			(447, "CUMPRINC", 6), // memory; LibreOffice
			(448, "CUMIPMT", 6), // memory; LibreOffice
			(449, "EDATE", 2), // memory; LibreOffice
			(450, "EOMONTH", 2), // memory; LibreOffice
			(451, "YEARFRAC", V), // memory; LibreOffice
			(452, "COUPDAYBS", V), // memory; LibreOffice
			(453, "COUPDAYS", V), // memory; LibreOffice
			(454, "COUPDAYSNC", V), // memory; LibreOffice
			(455, "COUPNCD", V), // memory; LibreOffice
			(456, "COUPNUM", V), // memory; LibreOffice
			(457, "COUPPCD", V), // memory; LibreOffice
			(458, "DURATION", V), // memory; LibreOffice
			(459, "MDURATION", V), // memory; LibreOffice
			(460, "ODDLPRICE", V), // memory; LibreOffice
			(461, "ODDLYIELD", V), // memory; LibreOffice
			(462, "ODDFPRICE", V), // memory; LibreOffice
			(463, "ODDFYIELD", V), // memory; LibreOffice
			(464, "RANDBETWEEN", 2), // memory; LibreOffice
			(465, "WEEKNUM", V), // memory; LibreOffice
			(466, "AMORDEGRC", V), // memory; LibreOffice
			(467, "AMORLINC", V), // memory; LibreOffice
			(468, "CONVERT", 3), // memory; LibreOffice
			(469, "ACCRINT", V), // memory; LibreOffice
			(470, "ACCRINTM", V), // memory; LibreOffice
			(471, "WORKDAY", V), // memory; LibreOffice
			(472, "NETWORKDAYS", V), // memory; LibreOffice
			(473, "GCD", V), // memory; LibreOffice
			(474, "MULTINOMIAL", V), // memory; LibreOffice
			(475, "LCM", V), // memory; LibreOffice
			(476, "FVSCHEDULE", 2), // memory; LibreOffice
			(477, "CUBEKPIMEMBER", V), // memory; LibreOffice
			(478, "CUBESET", V), // memory; LibreOffice
			(479, "CUBESETCOUNT", 1), // memory; LibreOffice
			(480, "IFERROR", 2), // memory; LibreOffice
			(481, "COUNTIFS", V), // memory; LibreOffice
			(482, "SUMIFS", V), // memory; LibreOffice
			(483, "AVERAGEIF", V), // memory; LibreOffice
			(484, "AVERAGEIFS", V), // memory; LibreOffice
		];
	}
}
