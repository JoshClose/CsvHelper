using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// The tool's output and error, with the user's profile folder written <c>%USERPROFILE%</c> wherever a path holds it (R6
/// of K1's review), so that a log can be kept as it is: its folder names the Windows user. Each line is written whole once
/// it ends, or at <see cref="Flush"/>, so that a path written in pieces is masked too. The tests link this file.
/// </summary>
internal sealed class ProfileMaskingWriter : TextWriter
{
	/// <summary>What the profile folder is written as.</summary>
	public const string Placeholder = "%USERPROFILE%";

	/// <summary>The writer the masked text goes to.</summary>
	private readonly TextWriter inner;

	/// <summary>The profile folder, with either separator, and not followed by more of a name.</summary>
	private readonly Regex profile;

	/// <summary>The line written so far.</summary>
	private readonly StringBuilder line = new();

	/// <summary>Creates the writer.</summary>
	/// <param name="inner">The writer the masked text goes to.</param>
	/// <param name="profileFolder">The user's profile folder, such as <c>C:\Users\name</c>.</param>
	public ProfileMaskingWriter(TextWriter inner, string profileFolder)
	{
		this.inner = inner;
		var segments = profileFolder.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape);
		profile = new Regex(string.Join(@"[\\/]", segments) + @"(?![\w.-])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
	}

	/// <inheritdoc/>
	public override Encoding Encoding => inner.Encoding;

	/// <summary>A text with the profile folder written <see cref="Placeholder"/>.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The masked text.</returns>
	public string Mask(string text) => profile.Replace(text, Placeholder);

	/// <inheritdoc/>
	public override void Write(char value)
	{
		line.Append(value);
		if (value == '\n')
		{
			WriteBuffered();
		}
	}

	/// <inheritdoc/>
	public override void Write(string? value)
	{
		if (value is null)
		{
			return;
		}

		var start = 0;
		for (var i = 0; i < value.Length; i++)
		{
			if (value[i] == '\n')
			{
				line.Append(value, start, i - start + 1);
				WriteBuffered();
				start = i + 1;
			}
		}

		line.Append(value, start, value.Length - start);
	}

	/// <inheritdoc/>
	public override void Write(char[] buffer, int index, int count) => Write(new string(buffer, index, count));

	/// <inheritdoc/>
	public override void Flush()
	{
		if (line.Length > 0)
		{
			inner.Write(Mask(line.ToString()));
			line.Clear();
		}

		inner.Flush();
	}

	/// <inheritdoc/>
	protected override void Dispose(bool disposing)
	{
		if (disposing)
		{
			Flush();
		}

		base.Dispose(disposing);
	}

	/// <summary>Writes the line written so far, which ends with its line break, masked.</summary>
	private void WriteBuffered()
	{
		inner.Write(Mask(line.ToString()));
		line.Clear();
	}
}
