using System;

namespace CsvHelper.Excel;

/// <summary>
/// Decrypts the record bodies of an encrypted BIFF8 <c>Workbook</c> stream in place, as its <c>FilePass</c> record says
/// ([MS-XLS] 2.2.10): each BIFF8 record reader calls it for every record after the <c>FilePass</c>, in its stream's order;
/// one decryptor may serve several readers in turn, so it decrypts a body by its offset alone.
/// </summary>
internal interface IBiff8Decryptor
{
	/// <summary>
	/// Decrypts one record's body in place. A record or field the encryption leaves clear ([MS-XLS] 2.2.10) is left as it
	/// is.
	/// </summary>
	/// <param name="type">The record's type.</param>
	/// <param name="bodyOffset">The offset of the body's first byte in the <c>Workbook</c> stream.</param>
	/// <param name="body">The record's body, decrypted in place.</param>
	void Decrypt(ushort type, long bodyOffset, Span<byte> body);
}
