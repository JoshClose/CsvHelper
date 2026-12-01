namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// Excel's function table (Ftab), as lane X transcribed it (Phase 10's recommendation 27). The ids pinned here are those an
/// independent list confirms: Apache POI 6.0.0's <c>functionMetadata.txt</c> for ids 0 to 367, LibreOffice's import filter
/// for the rest (lane X's step 15a notes record the comparison); Excel's own ids, from session K2's catalog, are the arbiter.
/// </summary>
public class FunctionTableTests
{
	[Theory]
	[InlineData(0, "COUNT", -1)]
	[InlineData(1, "IF", -1)]
	[InlineData(4, "SUM", -1)]
	[InlineData(10, "NA", 0)]
	[InlineData(20, "SQRT", 1)]
	[InlineData(23, "LOG10", 1)]
	[InlineData(27, "ROUND", 2)]
	[InlineData(31, "MID", 3)]
	[InlineData(34, "TRUE", 0)]
	[InlineData(74, "NOW", 0)]
	[InlineData(76, "ROWS", 1)]
	[InlineData(100, "CHOOSE", -1)]
	[InlineData(119, "REPLACE", 4)]
	[InlineData(148, "INDIRECT", -1)]
	[InlineData(169, "COUNTA", -1)]
	[InlineData(185, "GET.CELL", -1)]
	[InlineData(197, "TRUNC", -1)]
	[InlineData(257, "EVALUATE", 1)]
	[InlineData(344, "SUBTOTAL", -1)]
	[InlineData(346, "COUNTIF", 2)]
	[InlineData(359, "HYPERLINK", -1)]
	[InlineData(367, "VARA", -1)]
	public void NamesPoisFunctionsAsPoiDoes(int id, string name, int arguments)
	{
		Assert.True(FunctionTable.TryGet(id, out var utf8, out var count));
		Assert.Equal(name, System.Text.Encoding.ASCII.GetString(utf8.ToArray()));
		Assert.Equal(name, FunctionTable.Name(id));
		Assert.Equal(arguments, count);
	}

	[Theory]
	[InlineData(368, "BAHTTEXT", 1)]
	[InlineData(379, "RTD", -1)]
	[InlineData(380, "CUBEVALUE", -1)]
	[InlineData(449, "EDATE", 2)]
	[InlineData(476, "FVSCHEDULE", 2)]
	[InlineData(480, "IFERROR", 2)]
	[InlineData(481, "COUNTIFS", -1)]
	[InlineData(484, "AVERAGEIFS", -1)]
	public void NamesBiff12sLaterFunctionsAsLibreOfficeDoes(int id, string name, int arguments)
	{
		Assert.True(FunctionTable.TryGet(id, out _, out var count));
		Assert.Equal(name, FunctionTable.Name(id));
		Assert.Equal(arguments, count);
	}

	[Fact]
	public void HasNoFunctionWhereFtabHasNone()
	{
		// The user-defined slot, Ftab's gaps, and past its end.
		foreach (var id in new[] { -1, 202, 203, 217, 218, 249, 250, 255, 333, 485, 0x7FFF })
		{
			Assert.False(FunctionTable.TryGet(id, out _, out _), id.ToString());
			Assert.Null(FunctionTable.Name(id));
		}

		Assert.Equal(484, FunctionTable.LastId);
	}

	[Fact]
	public void NamesEachFunctionOnceInCapitals()
	{
		var names = Enumerable.Range(0, FunctionTable.LastId + 1).Select(FunctionTable.Name).Where(n => n is not null).ToList();
		Assert.Equal(477, names.Count);
		Assert.Equal(names.Count, names.Distinct().Count());
		Assert.All(names, n => Assert.Matches("^[A-Z]([A-Z0-9.]*[A-Z0-9])?$", n));
		Assert.True(FunctionTable.Contains("IFERROR"));
		Assert.False(FunctionTable.Contains("STDEV.S"));
		Assert.False(FunctionTable.Contains("iferror"));
	}
}
