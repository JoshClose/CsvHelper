using System;
using System.Globalization;
using System.IO;

namespace CsvHelper;

// Binary-compatible entry points for libraries compiled against CsvHelper 33. Optional parameters are
// filled in at the call site, so a v33 `new CsvReader(reader, culture)` is stored as the three-argument
// constructor. These members keep that IL loadable; new code should use CsvReader.Create.
public sealed partial class CsvReader
{
	/// <summary>
	/// Creates a reader over <paramref name="reader"/> using <paramref name="culture"/> as the format provider
	/// and the culture's list separator. This constructor exists so assemblies compiled against CsvHelper 33
	/// can run; new code should call <see cref="Create(TextReader, CsvReaderOptions?, bool)"/>.
	/// </summary>
	/// <param name="reader">The input. <see cref="CsvReaderOptions.Encoding"/> does not apply to it.</param>
	/// <param name="culture">The culture used to parse numbers and dates, and to choose the separator.</param>
	/// <param name="leaveOpen"><see langword="true"/> to leave <paramref name="reader"/> open after the <see cref="CsvReader"/> is disposed.</param>
	/// <exception cref="ArgumentNullException"><paramref name="reader"/> or <paramref name="culture"/> is <see langword="null"/>.</exception>
	public CsvReader(TextReader reader, CultureInfo culture, bool leaveOpen = false)
		: this(OptionsFromCulture(culture))
	{
		ArgumentNullException.ThrowIfNull(reader);
		UseTextReader(reader, dispose: !leaveOpen);
	}

	/// <summary>
	/// The header names as an array, matching CsvHelper 33's <c>HeaderRecord</c>. Empty when the reader has no header.
	/// </summary>
	public string[] HeaderRecord
	{
		get
		{
			if (!headerDone) EnsureHeader();

			return headers;
		}
	}

	/// <summary>Gets field <paramref name="index"/> of the current record. See <see cref="GetString(int)"/>.</summary>
	/// <param name="index">The 0-based index of the field.</param>
	/// <returns>The value of the field; <see cref="string.Empty"/> for an empty field.</returns>
	public string? GetField(int index) => GetString(index);

	/// <summary>
	/// Gets the field with the given header name. Returns <see langword="null"/> when the header has no such column,
	/// as CsvHelper 33 did.
	/// </summary>
	/// <param name="name">The header name of the column.</param>
	/// <returns>The value of the field, or <see langword="null"/> when the column is missing.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
	public string? GetField(string name)
	{
		ArgumentNullException.ThrowIfNull(name);

		return TryGetFieldIndex(name, out var index) ? GetString(index) : null;
	}

	/// <summary>
	/// Gets the field at <paramref name="index"/> among the columns with the given name. Returns
	/// <see langword="null"/> when that column is missing, as CsvHelper 33 did.
	/// </summary>
	/// <param name="name">The header name of the column.</param>
	/// <param name="index">0 for the first column with that name, 1 for the second, and so on.</param>
	/// <returns>The value of the field, or <see langword="null"/> when the column is missing.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
	public string? GetField(string name, int index)
	{
		ArgumentNullException.ThrowIfNull(name);

		return TryGetFieldIndex(name, index, out var fieldIndex) ? GetString(fieldIndex) : null;
	}

	/// <summary>Parses field <paramref name="index"/> as <typeparamref name="T"/>. See <see cref="Parse{T}(int)"/>.</summary>
	/// <typeparam name="T">The type to parse the field as.</typeparam>
	/// <param name="index">The 0-based index of the field.</param>
	/// <returns>The parsed value.</returns>
	public T GetField<T>(int index)
#if NET
		where T : ISpanParsable<T>
#endif
		=> Parse<T>(index);

	/// <summary>
	/// Parses the field with the given header name as <typeparamref name="T"/>. Returns the default of
	/// <typeparamref name="T"/> when the column is missing, as CsvHelper 33 did.
	/// </summary>
	/// <typeparam name="T">The type to parse the field as.</typeparam>
	/// <param name="name">The header name of the column.</param>
	/// <returns>The parsed value, or the default of <typeparamref name="T"/> when the column is missing.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
	public T? GetField<T>(string name)
#if NET
		where T : ISpanParsable<T>
#endif
	{
		ArgumentNullException.ThrowIfNull(name);

		return TryGetFieldIndex(name, out var index) ? Parse<T>(index) : default;
	}

	/// <summary>
	/// Parses the field at <paramref name="index"/> among the columns with the given name as <typeparamref name="T"/>.
	/// Returns the default of <typeparamref name="T"/> when the column is missing, as CsvHelper 33 did.
	/// </summary>
	/// <typeparam name="T">The type to parse the field as.</typeparam>
	/// <param name="name">The header name of the column.</param>
	/// <param name="index">0 for the first column with that name, 1 for the second, and so on.</param>
	/// <returns>The parsed value, or the default of <typeparamref name="T"/> when the column is missing.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
	public T? GetField<T>(string name, int index)
#if NET
		where T : ISpanParsable<T>
#endif
	{
		ArgumentNullException.ThrowIfNull(name);

		return TryGetFieldIndex(name, index, out var fieldIndex) ? Parse<T>(fieldIndex) : default;
	}

	/// <summary>Tries to parse field <paramref name="index"/> as <typeparamref name="T"/>. See <see cref="TryParse{T}(int, out T)"/>.</summary>
	/// <typeparam name="T">The type to parse the field as.</typeparam>
	/// <param name="index">The 0-based index of the field.</param>
	/// <param name="field">The parsed value, or the default of <typeparamref name="T"/> when parsing fails.</param>
	/// <returns>Whether the field could be parsed.</returns>
	public bool TryGetField<T>(int index, out T field)
#if NET
		where T : ISpanParsable<T>
#endif
		=> TryParse(index, out field);

	/// <summary>
	/// Tries to parse the field with the given header name as <typeparamref name="T"/>. Returns
	/// <see langword="false"/> when the column is missing or the value does not parse.
	/// </summary>
	/// <typeparam name="T">The type to parse the field as.</typeparam>
	/// <param name="name">The header name of the column.</param>
	/// <param name="field">The parsed value, or the default of <typeparamref name="T"/> when parsing fails.</param>
	/// <returns>Whether the field could be parsed.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
	public bool TryGetField<T>(string name, out T field)
#if NET
		where T : ISpanParsable<T>
#endif
	{
		ArgumentNullException.ThrowIfNull(name);
		if (!TryGetFieldIndex(name, out var index))
		{
			field = default!;

			return false;
		}

		return TryParse(index, out field);
	}

	/// <summary>
	/// Tries to parse the field at <paramref name="index"/> among the columns with the given name as
	/// <typeparamref name="T"/>. Returns <see langword="false"/> when the column is missing or the value does not parse.
	/// </summary>
	/// <typeparam name="T">The type to parse the field as.</typeparam>
	/// <param name="name">The header name of the column.</param>
	/// <param name="index">0 for the first column with that name, 1 for the second, and so on.</param>
	/// <param name="field">The parsed value, or the default of <typeparamref name="T"/> when parsing fails.</param>
	/// <returns>Whether the field could be parsed.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
	public bool TryGetField<T>(string name, int index, out T field)
#if NET
		where T : ISpanParsable<T>
#endif
	{
		ArgumentNullException.ThrowIfNull(name);
		if (!TryGetFieldIndex(name, index, out var fieldIndex))
		{
			field = default!;

			return false;
		}

		return TryParse(fieldIndex, out field);
	}

	/// <summary>
	/// Gets the index of the column with the given header name. This three-argument overload is the signature
	/// CsvHelper 33 compiled every <c>GetFieldIndex</c> call to, because <c>index</c> and <c>isTryGet</c> were optional.
	/// Returns <c>-1</c> when the column is missing, as CsvHelper 33 did.
	/// </summary>
	/// <param name="name">The header name of the column.</param>
	/// <param name="index">0 for the first column with that name, 1 for the second, and so on.</param>
	/// <param name="isTryGet">Ignored. Present so the CsvHelper 33 signature still resolves.</param>
	/// <returns>The 0-based index of the column, or <c>-1</c> when it is missing.</returns>
	/// <exception cref="ArgumentNullException"><paramref name="name"/> is <see langword="null"/>.</exception>
	public int GetFieldIndex(string name, int index, bool isTryGet)
	{
		_ = isTryGet;

		return TryGetFieldIndex(name, index, out var fieldIndex) ? fieldIndex : -1;
	}

	private static CsvReaderOptions OptionsFromCulture(CultureInfo culture)
	{
		ArgumentNullException.ThrowIfNull(culture);
		var separator = culture.TextInfo.ListSeparator;

		return new CsvReaderOptions
		{
			FormatProvider = culture,
			Separator = separator.Length > 0 ? separator[0] : ',',
		};
	}
}
