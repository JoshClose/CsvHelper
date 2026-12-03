namespace CsvHelper.Excel.Tests.Biff;

/// <summary>
/// Builds <c>.xlsb</c> packages of BIFF12 parts for tests: the content types (the workbook's binary type by a
/// <c>Default</c> for <c>bin</c>, as Excel writes them), the package's relationships, the workbook part and its
/// relationships (each sheet's, then the styles' and the shared strings'), and a part per sheet of its kind's folder.
/// </summary>
/// <remarks>
/// This file is its record half, the parts' records (<see cref="Workbook"/>, <see cref="Styles"/> and
/// <see cref="Strings"/>), which the benchmarks link (Phase 10's step 19); <c>XlsbPackage.Suite.cs</c> makes the suite's
/// packages of them and opens them.
/// </remarks>
internal static partial class XlsbPackage
{
	/// <summary>
	/// A workbook part's records: <c>BrtBeginBook</c>, <c>BrtWbProp</c>, the sheets, the externals (the supporting links, then
	/// the extern sheets), the names, <c>BrtEndBook</c>.
	/// </summary>
	/// <param name="sheets">Each sheet's <c>BrtBundleSh</c> body.</param>
	/// <param name="externs">The extern sheets, or <see langword="null"/> for no externals.</param>
	/// <param name="names">Each name's <c>BrtName</c> body.</param>
	/// <param name="date1904">Whether the workbook uses the 1904 date system.</param>
	/// <param name="books">The supporting links' records, in order (<see cref="BiffBuilder.Book"/> and the like); <c>BrtSupSelf</c> alone by default.</param>
	/// <returns>The records.</returns>
	public static byte[] Workbook(
		IEnumerable<byte[]> sheets, (int Book, int First, int Last)[]? externs = null, IEnumerable<byte[]>? names = null, bool date1904 = false, IEnumerable<byte[]>? books = null)
	{
		var builder = new BiffBuilder().Record(Biff12Type.BeginBook).Record(Biff12Type.WorkbookProperties, BiffBuilder.WorkbookProperties(date1904)).Record(Brt.BeginBundleShs);
		foreach (var sheet in sheets)
		{
			builder.Record(Biff12Type.BundleSheet, sheet);
		}

		builder.Record(Brt.EndBundleShs);
		if (externs is not null)
		{
			builder.Record(Brt.BeginExternals);
			foreach (var book in books ?? [BiffBuilder.Book(Biff12Type.SelfBook)])
			{
				builder.Raw(book);
			}

			builder.Record(Biff12Type.ExternSheet, BiffBuilder.ExternSheets(externs)).Record(Brt.EndExternals);
		}

		foreach (var name in names ?? [])
		{
			builder.Record(Biff12Type.Name, name);
		}

		return builder.Record(Biff12Type.EndBook).ToArray();
	}

	/// <summary>A styles part's records: <c>BrtBeginStyleSheet</c>, the formats, a cell style format, the cell formats, the end.</summary>
	/// <param name="formats">The custom number formats, in order.</param>
	/// <param name="cellFormats">Each cell format's number format id, in order.</param>
	/// <returns>The records.</returns>
	public static byte[] Styles(IEnumerable<(int Id, string Code)> formats, params int[] cellFormats)
	{
		var builder = new BiffBuilder().Record(Biff12Type.BeginStyleSheet).Record(Brt.BeginFmts, BiffBuilder.Int32(formats.Count()));
		foreach (var (id, code) in formats)
		{
			builder.Record(Biff12Type.NumberFormat, BiffBuilder.NumberFormat(id, code));
		}

		builder.Record(Brt.EndFmts).Record(Brt.BeginCellStyleXFs, BiffBuilder.Int32(1)).Record(Biff12Type.CellFormat, BiffBuilder.CellFormat(0, 0xFFFF)).Record(Brt.EndCellStyleXFs);
		builder.Record(Biff12Type.BeginCellFormats, BiffBuilder.Int32(cellFormats.Length));
		foreach (var id in cellFormats)
		{
			builder.Record(Biff12Type.CellFormat, BiffBuilder.CellFormat(id));
		}

		return builder.Record(Biff12Type.EndCellFormats).Record(Brt.EndStyleSheet).ToArray();
	}

	/// <summary>A shared strings part's records: <c>BrtBeginSst</c> with its counts, a <c>BrtSSTItem</c> a string, <c>BrtEndSst</c>.</summary>
	/// <param name="strings">The strings.</param>
	/// <returns>The records.</returns>
	public static byte[] Strings(params string[] strings)
	{
		var builder = new BiffBuilder().Record(Biff12Type.BeginStrings, BiffBuilder.BeginStrings(strings.Length, strings.Length));
		foreach (var text in strings)
		{
			builder.Record(Biff12Type.SharedString, BiffBuilder.StringItem(text));
		}

		return builder.Record(Brt.EndSst).ToArray();
	}
}
