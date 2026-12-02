namespace CsvHelper.Excel.Tests.Formula;

/// <summary>
/// <see cref="FormulaGroups"/>' keys and grid (step 15b's review, bug 1): an anchor's key is its cell's index on the grid,
/// so that no two anchors share one and a diagonal of anchors, whose row-and-column keys all hashed to 0, hashes to as many
/// codes as anchors; an anchor past the grid is never held nor found.
/// </summary>
public class FormulaGroupsTests
{
	[Fact]
	public void KeysTheDiagonalWithAHashCodeEach()
	{
		var codes = new HashSet<int>();
		for (var k = 0; k < CellReference.MaxColumns; k++)
		{
			codes.Add(FormulaGroups.Key(k, k).GetHashCode());
		}

		Assert.Equal(CellReference.MaxColumns, codes.Count);
	}

	[Fact]
	public void KeysEveryAnchorApartWithAtMostFourToAHashCode()
	{
		// The grid's corners and edges: distinct keys in order, each below 2^34, so a hash code (the low word XOR the high)
		// is shared by at most 4 anchors.
		var rows = new[] { 0, 1, 2, 65535, 65536, 262143, 262144, 524288, 1048574, 1048575 };
		var columns = new[] { 0, 1, 255, 256, 16382, 16383 };
		var keys = rows.SelectMany(r => columns.Select(c => FormulaGroups.Key(r, c))).ToList();

		Assert.Equal(keys.Count, keys.Distinct().Count());
		Assert.Equal(keys.OrderBy(k => k), keys);
		Assert.All(keys, k => Assert.InRange(k >> 32, 0, 3));
		Assert.Equal((1048576L * 16384) - 1, FormulaGroups.Key(1048575, 16383));
	}

	[Fact]
	public void HoldsAndFindsNoAnchorPastTheGrid()
	{
		var groups = new FormulaGroups("xl/worksheets/sheet1.bin", 1 << 20);
		foreach (var (row, column) in new[] { (-1, 0), (0, -1), (1048576, 0), (0, 16384), (int.MaxValue, int.MaxValue) })
		{
			Assert.Throws<ArgumentOutOfRangeException>(() => groups.Add(row, column, FormulaGroupKind.Shared, [0x1E, 1, 0], [], null, 30));
			Assert.False(groups.TryGet(row, column, out _));
		}

		// The cell a key past the grid would alias, (1, 0) for (0, 16384), holds its own group only.
		Assert.True(groups.Add(1, 0, FormulaGroupKind.Shared, [0x1E, 1, 0], [], null, 30));
		Assert.False(groups.TryGet(0, 16384, out _));
		Assert.True(groups.TryGet(1, 0, out var group));
		Assert.Equal(30, group.RecordLength);
		Assert.Equal(1, groups.Count);
	}

	[Fact]
	public void KeepsTheFirstGroupAtAnAnchor()
	{
		var groups = new FormulaGroups("xl/worksheets/sheet1.bin", 1 << 20);

		Assert.True(groups.Add(2, 3, FormulaGroupKind.Shared, [0x1E, 1, 0], [], null, 30));
		Assert.False(groups.Add(2, 3, FormulaGroupKind.Array, [0x1E, 2, 0], [], null, 40));
		Assert.True(groups.TryGet(2, 3, out var group));
		Assert.Equal(FormulaGroupKind.Shared, group.Kind);
		Assert.Equal(30, group.RecordLength);
		Assert.Equal(1, groups.Count);
	}
}
