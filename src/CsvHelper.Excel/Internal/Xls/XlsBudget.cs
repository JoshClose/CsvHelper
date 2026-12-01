using System;
using System.IO;

namespace CsvHelper.Excel;

/// <summary>
/// What an <c>.xls</c> sheet's reads charge toward the workbook's uncompressed size (<c>ExcelReaderOptions.MaxUncompressedSize</c>):
/// the bytes the records don't hold, which <see cref="RowAssembler"/> charges (a shared string's beyond its 14-byte
/// <c>LabelSst</c>, the empty fields of gaps and padding, missing rows, merged fills), counted toward the workbook's
/// <see cref="InflateGuard"/>, as a part's <see cref="LimitedReadStream"/> counts an <c>.xlsx</c>'s (recommendation 33). A
/// compound file's stream has no part to count by, and isn't inflated, so its own bytes aren't counted: only what a reader
/// makes of them is.
/// </summary>
internal sealed class XlsBudget
{
	private readonly InflateGuard guard;
	private readonly long maxUncompressedSize;
	private readonly string name;

	/// <summary>Creates the budget.</summary>
	/// <param name="guard">The workbook's byte budget: its input's.</param>
	/// <param name="maxUncompressedSize">The limit of the call: the reader's <c>ExcelReaderOptions.MaxUncompressedSize</c>.</param>
	/// <param name="name">What is read, for the error: "the Workbook stream".</param>
	/// <exception cref="ArgumentNullException"><paramref name="guard"/> or <paramref name="name"/> is <see langword="null"/>.</exception>
	public XlsBudget(InflateGuard guard, long maxUncompressedSize, string name)
	{
		ArgumentNullException.ThrowIfNull(guard);
		ArgumentNullException.ThrowIfNull(name);
		this.guard = guard;
		this.maxUncompressedSize = maxUncompressedSize;
		this.name = name;
	}

	/// <summary>Counts bytes the records don't hold toward the workbook's total.</summary>
	/// <param name="bytes">The bytes.</param>
	/// <exception cref="InvalidDataException">The total passes the limit.</exception>
	public void Charge(long bytes) => guard.Charge(bytes, maxUncompressedSize, name);
}
