using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// A worksheet's scanner, whatever its workbook's format: what <see cref="SheetRecordSource"/>,
/// <see cref="ParallelSheet"/> and <see cref="HeaderSearch"/> read a sheet's records through. <see cref="SheetScanner"/>
/// reads an <c>.xlsx</c> sheet's XML; each binary format has a scanner of its own.
/// </summary>
/// <remarks>
/// <para>
/// A fill is dispatched through the interface once, and writes up to a batch of records (up to 64 KB of them): nothing per
/// record or per cell crosses it. <see cref="Fill"/> and <see cref="FillAsync"/> are generic over the target, a struct,
/// so that each scanner's loop is specialized for each target, and NativeAOT sees every instantiation.
/// </para>
/// <para>
/// A fill that fails throws <see cref="CsvFormatException"/> (the sheet's content) or <see cref="InvalidDataException"/>
/// (a limit, or a part that can't be read), and every later fill throws the same exception again; the records it ended
/// before the error are in the target, for the caller to deliver first, as <see cref="ParallelSheet"/> does. Only
/// <see cref="SheetScanner"/> reads in segments under <c>CsvReader.ParallelEnumerate</c>; another scanner reads serially
/// there (Phase 10's decision 42).
/// </para>
/// </remarks>
internal interface ISheetScanner : IDisposable, IAsyncDisposable
{
	/// <summary>Where things are in the sheet, for the record source's <c>Locate</c>.</summary>
	SheetLocation Location { get; }

	/// <summary>The area read, or <see langword="null"/> for the whole sheet, where field <c>i</c> is column <c>i</c>.</summary>
	SheetLayout? Layout { get; }

	/// <summary>
	/// The number of times the scanner read a cell by a slower path than its fast one, for tests: for
	/// <see cref="SheetScanner"/>, the cells its tokenizer's path read; 0 for a scanner without a fast path.
	/// </summary>
	long FallbackCells { get; }

	/// <summary>Holds a record to write before the rows, when they begin, such as a table's column names.</summary>
	/// <param name="record">The record.</param>
	void HoldFirstRecord(HeldRecord record);

	/// <summary>Writes the next records into <paramref name="target"/>, reading the sheet synchronously.</summary>
	/// <typeparam name="TTarget">The target's type: a struct, so that the scanner is specialized for it.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <returns><see langword="false"/> when the sheet has no more records (the last ones can be in this fill); otherwise <see langword="true"/>.</returns>
	/// <exception cref="CsvFormatException">The sheet's content can't be read.</exception>
	/// <exception cref="InvalidDataException">The sheet passes a limit, or can't be read.</exception>
	bool Fill<TTarget>(TTarget target)
		where TTarget : struct, IRecordTarget;

	/// <summary>Writes the next records into <paramref name="target"/>, reading the sheet asynchronously. See <see cref="Fill"/>.</summary>
	/// <typeparam name="TTarget">The target's type: a struct, so that the scanner is specialized for it.</typeparam>
	/// <param name="target">Takes the records.</param>
	/// <param name="cancellationToken">Cancels reading the sheet; the scanner can be filled again after.</param>
	/// <returns>A task whose result is <see langword="false"/> when the sheet has no more records; otherwise <see langword="true"/>.</returns>
	/// <exception cref="CsvFormatException">The sheet's content can't be read.</exception>
	/// <exception cref="InvalidDataException">The sheet passes a limit, or can't be read.</exception>
	ValueTask<bool> FillAsync<TTarget>(TTarget target, CancellationToken cancellationToken)
		where TTarget : struct, IRecordTarget;
}
