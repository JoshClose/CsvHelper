using System;
using System.IO;

namespace CsvHelper.Excel;

/// <summary>
/// Thrown when a workbook is encrypted and no password opens it: <see cref="ExcelReaderOptions.Password"/> gives none
/// (<see cref="PasswordGiven"/> is <see langword="false"/>), or the one it gives doesn't open it (<see langword="true"/>).
/// Excel's default password, <c>VelvetSweatshop</c>, was tried too.
/// </summary>
/// <remarks>
/// <para>
/// It is an <see cref="IOException"/>, as "this file can't be opened" is, and apart from <see cref="InvalidDataException"/>,
/// which a damaged workbook throws: an encrypted workbook whose password is right but whose package or <c>Workbook</c>
/// stream is damaged, or whose package fails its integrity check, throws that instead. The message never holds the
/// password.
/// </para>
/// <para>
/// A user interface asks for the password and opens the workbook again with it, as <c>options with { Password = p }</c>.
/// A failed open leaves a seekable stream open, so the same stream can be opened again; a stream that can't seek was
/// copied to a temporary file, which the failed open deleted, so it has to be given again.
/// </para>
/// </remarks>
public sealed class ExcelPasswordException : IOException
{
	/// <summary>Creates the exception for a workbook that needs a password, when none was given.</summary>
	public ExcelPasswordException()
		: base(EncryptedPackage.NeedsPassword)
	{
	}

	/// <summary>Creates the exception with a message, for a workbook that needs a password, when none was given.</summary>
	/// <param name="message">The message, which says what is wrong; never the password.</param>
	public ExcelPasswordException(string? message)
		: base(message)
	{
	}

	/// <summary>Creates the exception with a message and the exception that caused it, when no password was given.</summary>
	/// <param name="message">The message, which says what is wrong; never the password.</param>
	/// <param name="innerException">The exception that caused this one, or <see langword="null"/>.</param>
	public ExcelPasswordException(string? message, Exception? innerException)
		: base(message, innerException)
	{
	}

	/// <summary>Creates the exception with a message, and whether a password was given.</summary>
	/// <param name="message">The message, which says what is wrong; never the password.</param>
	/// <param name="passwordGiven">Whether a password was given, which doesn't open the workbook; <see langword="false"/> when none was.</param>
	public ExcelPasswordException(string? message, bool passwordGiven)
		: base(message)
	{
		PasswordGiven = passwordGiven;
	}

	/// <summary>
	/// Whether a password was given: <see langword="true"/> when <see cref="ExcelReaderOptions.Password"/> was set (the empty
	/// string too) and doesn't open the workbook, <see langword="false"/> when it was <see langword="null"/> and the workbook
	/// needs one.
	/// </summary>
	public bool PasswordGiven { get; }
}
