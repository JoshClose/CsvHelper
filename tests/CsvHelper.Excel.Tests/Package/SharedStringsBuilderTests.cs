using System.Text;

namespace CsvHelper.Excel.Tests.Package;

/// <summary>
/// The shared strings' builder (Phase 10's recommendation 31), which the <c>.xlsx</c> loader and the binary loaders share:
/// its span API, rewrites in place, the table's and the text's limits through the loader's error factory, and its misuse.
/// The chunks' sizes and moves are <see cref="SharedStringsTests"/>' through the <c>.xlsx</c> loader.
/// </summary>
public class SharedStringsBuilderTests
{
	[Fact]
	public void BuildsStringsFromPieces()
	{
		var builder = new SharedStrings.Builder(Error, maxChunk: 16);
		builder.Reserve(3, 32);
		Append(builder, "abc");
		Append(builder, "defghijklmnopqrstuvwxyz");
		builder.EndString();
		Assert.Equal(1, builder.Count);
		builder.EndString();
		Append(builder, "x");
		Assert.Equal(1, builder.StringLength);
		builder.EndString();

		var table = builder.ToTable("part.bin");
		Assert.Equal(["abcdefghijklmnopqrstuvwxyz", "", "x"], Packages.Strings(table));
		Assert.Equal("part.bin", table.PartName);
		Assert.Equal(3, table.Count);
	}

	[Fact]
	public void RewritesTheCurrentStringInPlace()
	{
		var builder = new SharedStrings.Builder(Error, maxChunk: 8);
		Append(builder, "keep");
		var from = builder.StringLength;
		Append(builder, "  trim me  ");

		// The text from a place, after a move to a chunk of its own: rewritten, then cut.
		var text = builder.StringText(from);
		Assert.Equal("  trim me  ", Encoding.UTF8.GetString(text.ToArray()));
		var length = XmlText.TrimWhitespace(text);
		builder.Truncate(from + length);
		builder.EndString();

		Assert.Equal(["keeptrim me"], Packages.Strings(builder.ToTable(null)));
	}

	[Fact]
	public void GivesNothingForNoBytes()
	{
		var builder = new SharedStrings.Builder(Error);
		Assert.True(builder.GetSpan(0).IsEmpty);
		builder.EndString();
		var table = builder.ToTable("p");

		Assert.Equal([""], Packages.Strings(table));
		Assert.Equal(4 * 2, table.MemorySize);
	}

	[Fact]
	public void LeavesOutAStringNotEnded()
	{
		var builder = new SharedStrings.Builder(Error);
		Append(builder, "a");
		builder.EndString();
		Append(builder, "begun");

		Assert.Equal(["a"], Packages.Strings(builder.ToTable("p")));
	}

	[Fact]
	public void StopsAtTheTablesMost()
	{
		// 8 bytes, and 7 strings.
		var bytes = new SharedStrings.Builder(Error, maxLength: 8);
		Append(bytes, "12345678");
		Assert.Equal(0, bytes.Room);
		var e = Assert.Throws<InvalidDataException>(() => bytes.GetSpan(1));
		Assert.Equal("at the test: its strings come to more than 8 bytes, the most the table can hold", e.Message);

		var strings = new SharedStrings.Builder(Error, maxLength: 8);
		for (var i = 0; i < 7; i++)
		{
			strings.EndString();
		}

		e = Assert.Throws<InvalidDataException>(strings.EndString);
		Assert.Equal("at the test: it has more than 7 strings, the most the table can hold", e.Message);
	}

	[Fact]
	public void StopsAtTheTextsLimit()
	{
		// The text's limit, below the table's most: its own message; a string moved counts once.
		var builder = new SharedStrings.Builder(Error, maxChunk: 4, maxText: 10);
		Append(builder, "abc");
		builder.EndString();
		Append(builder, "defg");
		Append(builder, "hij");
		Assert.Equal(0, builder.Room);
		var e = Assert.Throws<InvalidDataException>(() => builder.GetSpan(1));
		Assert.Equal("at the test: its strings come to more than ExcelReaderOptions.MaxPartSize (10 bytes) as UTF-8", e.Message);
		builder.EndString();
		Assert.Equal(["abc", "defghij"], Packages.Strings(builder.ToTable("p")));

		// At or past the table's most, the limit is the table's.
		var past = new SharedStrings.Builder(Error, maxLength: 8, maxText: 100);
		Append(past, "12345678");
		e = Assert.Throws<InvalidDataException>(() => past.GetSpan(1));
		Assert.Equal("at the test: its strings come to more than 8 bytes, the most the table can hold", e.Message);
	}

	[Fact]
	public void MakesItsRoomBeforeTheFirstString()
	{
		var builder = new SharedStrings.Builder(Error);
		builder.Reserve(int.MaxValue, long.MaxValue);
		builder.Reserve(0, 0);
		builder.EndString();

		var e = Assert.Throws<InvalidOperationException>(() => builder.Reserve(1, 1));
		Assert.Equal("The table's room is made before its first string.", e.Message);

		var begun = new SharedStrings.Builder(Error);
		Append(begun, "a");
		Assert.Throws<InvalidOperationException>(() => begun.Reserve(1, 1));
	}

	[Fact]
	public void SaysWhichStringATableDoesntHave()
	{
		// The one message every format's scanner gives, as SheetScanner gives it.
		Assert.Equal("it is shared string 3, and the workbook has no shared strings", SharedStrings.Empty.MissingDetail(3));
		Assert.Equal("it is shared string 0, and xl/sharedStrings.bin has no strings", new SharedStrings.Builder(Error).ToTable("xl/sharedStrings.bin").MissingDetail(0));
		var builder = new SharedStrings.Builder(Error);
		builder.EndString();
		builder.EndString();
		Assert.Equal("it is shared string 7, past the last of the Workbook stream, 1", builder.ToTable("the Workbook stream").MissingDetail(7));
	}

	[Fact]
	public void ChecksItsArguments()
	{
		Assert.Throws<ArgumentNullException>(() => new SharedStrings.Builder(null!));
		Assert.Throws<ArgumentOutOfRangeException>(() => new SharedStrings.Builder(Error, maxChunk: 0));
		Assert.Throws<ArgumentOutOfRangeException>(() => new SharedStrings.Builder(Error, maxChunk: (4 << 20) + 1));
	}

	/// <summary>The tests' error factory: the detail, after "at the test: ".</summary>
	/// <param name="detail">What is wrong.</param>
	/// <returns>The exception.</returns>
	private static InvalidDataException Error(string detail) => new("at the test: " + detail);

	/// <summary>Appends ASCII text to the current string, through the span API.</summary>
	/// <param name="builder">The builder.</param>
	/// <param name="text">The text.</param>
	private static void Append(SharedStrings.Builder builder, string text)
	{
		var span = builder.GetSpan(text.Length);
		Assert.Equal(text.Length, span.Length);
		for (var i = 0; i < text.Length; i++)
		{
			span[i] = (byte)text[i];
		}

		builder.Advance(text.Length);
	}
}
