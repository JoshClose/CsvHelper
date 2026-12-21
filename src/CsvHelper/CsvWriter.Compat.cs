using System;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;

namespace CsvHelper;

// Binary-compatible entry points for libraries compiled against CsvHelper 33. Optional parameters are
// filled in at the call site, so a v33 `new CsvWriter(writer, culture)` is stored as the three-argument
// constructor. These members keep that IL loadable; new code should use CsvWriter.Create.
public sealed partial class CsvWriter
{
	/// <summary>
	/// Creates a writer over <paramref name="writer"/> using <paramref name="culture"/> as the format provider
	/// and the culture's list separator. This constructor exists so assemblies compiled against CsvHelper 33
	/// can run; new code should call <see cref="Create(TextWriter, CsvWriterOptions?, bool)"/>.
	/// </summary>
	/// <param name="writer">The destination. It gets UTF-16 text, which it encodes itself.</param>
	/// <param name="culture">The culture used to format numbers and dates, and to choose the separator.</param>
	/// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="writer"/> open after the <see cref="CsvWriter"/> is disposed.</param>
	/// <exception cref="ArgumentNullException"><paramref name="writer"/> or <paramref name="culture"/> is <see langword="null"/>.</exception>
	public CsvWriter(TextWriter writer, CultureInfo culture, bool leaveOpen = false)
		: this(OptionsFromCulture(culture), leaveOpen)
	{
		ArgumentNullException.ThrowIfNull(writer);
		textWriter = writer;
	}

	/// <summary>
	/// Writes a field, quoting it when <paramref name="shouldQuote"/> is <see langword="true"/>. This is the
	/// CsvHelper 33 overload of <see cref="WriteField(string?, CsvQuoting)"/>.
	/// </summary>
	/// <param name="field">The value; <see langword="null"/> is written as <see cref="CsvWriterOptions.NullValue"/>.</param>
	/// <param name="shouldQuote"><see langword="true"/> to quote the field in RFC 4180 mode.</param>
	public void WriteField(string? field, bool shouldQuote) =>
		WriteField(field, shouldQuote ? CsvQuoting.Always : CsvQuoting.WhenNeeded);

	/// <summary>Ends the current record. See <see cref="EndRecord"/>.</summary>
	public void NextRecord() => EndRecord();

	/// <summary>Ends the current record. See <see cref="EndRecordAsync"/>.</summary>
	/// <returns>A task that completes when the record is in the buffer and, if the buffer was mostly full, written out.</returns>
	public Task NextRecordAsync() => EndRecordAsync().AsTask();

	private static CsvWriterOptions OptionsFromCulture(CultureInfo culture)
	{
		ArgumentNullException.ThrowIfNull(culture);
		var separator = culture.TextInfo.ListSeparator;

		return new CsvWriterOptions
		{
			FormatProvider = culture,
			Separator = separator.Length > 0 ? separator[0] : ',',
		};
	}
}
