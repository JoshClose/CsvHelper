using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper;

/// <summary>
/// The array overloads of <see cref="TextReader.ReadAsync(char[], int, int)"/> and
/// <see cref="TextWriter.WriteAsync(char[], int, int)"/> with a <see cref="CancellationToken"/>, which neither type has.
/// Their synchronous twins are the readers' and writers' own array overloads, on every target.
/// </summary>
internal static class TextIoExtensions
{
	/// <summary>Reads chars into part of an array.</summary>
	/// <param name="reader">The reader to read.</param>
	/// <param name="buffer">The array to read into.</param>
	/// <param name="index">The position in <paramref name="buffer"/> to start writing at.</param>
	/// <param name="count">The most chars to read.</param>
	/// <param name="cancellationToken">Cancels the read; on .NET Standard 2.0, only before it starts.</param>
	/// <returns>The number of chars read, 0 at the end of the text.</returns>
	public static ValueTask<int> ReadAsync(this TextReader reader, char[] buffer, int index, int count, CancellationToken cancellationToken)
	{
#if NETSTANDARD2_1_OR_GREATER || NET
		return reader.ReadAsync(buffer.AsMemory(index, count), cancellationToken);
#else
		cancellationToken.ThrowIfCancellationRequested();

		return new ValueTask<int>(reader.ReadAsync(buffer, index, count));
#endif
	}

	/// <summary>Writes chars from part of an array.</summary>
	/// <param name="writer">The writer to write to.</param>
	/// <param name="buffer">The array to write from.</param>
	/// <param name="index">The position in <paramref name="buffer"/> to start reading at.</param>
	/// <param name="count">The number of chars to write.</param>
	/// <param name="cancellationToken">Cancels the write; on .NET Standard 2.0, only before it starts.</param>
	/// <returns>A task that completes when the chars are written.</returns>
	public static Task WriteAsync(this TextWriter writer, char[] buffer, int index, int count, CancellationToken cancellationToken)
	{
#if NETSTANDARD2_1_OR_GREATER || NET
		return writer.WriteAsync(buffer.AsMemory(index, count), cancellationToken);
#else
		cancellationToken.ThrowIfCancellationRequested();

		return writer.WriteAsync(buffer, index, count);
#endif
	}
}
