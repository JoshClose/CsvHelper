using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using CsvHelper.Excel.Tests.Api;

namespace CsvHelper.Excel.Tests.Package;

/// <summary>
/// The input of a workbook: a path's file, a seekable stream in place and a non-seekable one's temporary copy, what each
/// owns through an open that fails, and the dispatch by the first bytes, each rejection with its message and before a
/// non-seekable input is copied. A compound file opens as a zip does, told by <see cref="WorkbookInput.IsCompound"/>;
/// what it is, its streams tell (<see cref="Compound.CompoundDispatchTests"/>).
/// </summary>
public class WorkbookInputTests
{
	/// <summary>The message of an XML Spreadsheet 2003 file.</summary>
	private const string Spreadsheet =
		"The input is an XML Spreadsheet 2003 file (SpreadsheetML), which Excel opens but CsvHelper.Excel doesn't read: save it as an .xlsx workbook.";

	/// <summary>The message of HTML or other markup.</summary>
	private const string Markup =
		"The input is HTML or other markup, not a workbook, as web applications' Excel exports often are; Excel opens it, but " +
		"CsvHelper.Excel doesn't read it: save it as an .xlsx workbook.";

	/// <summary>The message of an input that is none of the forms the dispatch names.</summary>
	private const string NotAWorkbook = "The input is not a workbook: an .xlsx workbook is a zip archive, which starts with 'PK'.";

	/// <summary>The start of an XML Spreadsheet 2003 file in the form Excel saves it: the progid, then SpreadsheetML's namespace.</summary>
	private const string ExcelSpreadsheet =
		"<?xml version=\"1.0\"?>\r\n<?mso-application progid=\"Excel.Sheet\"?>\r\n" +
		"<Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\"\r\n xmlns:o=\"urn:schemas-microsoft-com:office:office\"\r\n" +
		" xmlns:x=\"urn:schemas-microsoft-com:office:excel\"\r\n xmlns:ss=\"urn:schemas-microsoft-com:office:spreadsheet\"\r\n" +
		" xmlns:html=\"http://www.w3.org/TR/REC-html40\">\r\n";

	/// <summary>
	/// The start of a web page in the form Excel saves it, which has Excel's namespace and a <c>meta</c> element naming
	/// <c>Excel.Sheet</c>, but neither SpreadsheetML's namespace nor its progid.
	/// </summary>
	private const string ExcelHtml =
		"<html xmlns:v=\"urn:schemas-microsoft-com:vml\"\r\nxmlns:o=\"urn:schemas-microsoft-com:office:office\"\r\n" +
		"xmlns:x=\"urn:schemas-microsoft-com:office:excel\"\r\nxmlns=\"http://www.w3.org/TR/REC-html40\">\r\n\r\n<head>\r\n" +
		"<meta http-equiv=Content-Type content=\"text/html; charset=windows-1252\">\r\n<meta name=ProgId content=Excel.Sheet>\r\n";

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task OpensAZipArchiveAtItsStart(bool async, bool seekable)
	{
		var bytes = TestPackage.Workbook("Data").ToArray();
		using var temp = new TempDirectory();
		Stream stream = seekable ? new MemoryStream(bytes) { Position = 10 } : new TrickleStream(bytes, 1000);

		var input = await Packages.Run(async, a => WorkbookInput.OpenAsync(stream, false, Packages.Limits, a, CancellationToken.None, temp.Path));

		Assert.Equal(seekable, input.Stream == stream);
		Assert.True(input.Stream.CanSeek);
		Assert.Equal(0, input.Stream.Position);
		Assert.Equal(bytes, await ReadAllAsync(input.Stream, async));
		await DisposeAsync(input, async);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task OpensACompoundFileAtItsStartAndCopiesItWhenItCantSeek(bool async, bool seekable)
	{
		// A compound file opens for its reader, which seeks: a non-seekable one is copied whole, and counted, as a zip is.
		var bytes = new byte[5000];
		CompoundHeader().CopyTo(bytes, 0);
		using var temp = new TempDirectory();
		var trickle = new TrickleStream(bytes, 1000);
		Stream stream = seekable ? new MemoryStream(bytes) { Position = 10 } : trickle;

		var input = await Packages.Run(async, a => WorkbookInput.OpenAsync(stream, false, Packages.Limits, a, CancellationToken.None, temp.Path));

		Assert.True(input.IsCompound);
		Assert.Equal(seekable, input.Stream == stream);
		Assert.Equal(0, input.Stream.Position);
		Assert.Equal(seekable ? 0 : bytes.Length, input.Guard.Total);
		Assert.Equal(seekable ? 0 : bytes.Length, trickle.Delivered);
		Assert.Equal(bytes, await ReadAllAsync(input.Stream, async));
		await DisposeAsync(input, async);
		Assert.Empty(temp.Files);

		// A zip is not a compound file.
		var zip = await Packages.Run(async, a => WorkbookInput.OpenAsync(TestPackage.Workbook("Data").ToStream(), false, Packages.Limits, a, CancellationToken.None));
		Assert.False(zip.IsCompound);
		await DisposeAsync(zip, async);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ReadsASeekableStreamFromItsStartAndLeavesItOpenIfAsked(bool async)
	{
		var stream = TestPackage.Workbook("Data").ToStream();
		stream.Position = stream.Length;

		var input = await Packages.Run(async, a => WorkbookInput.OpenAsync(stream, true, Packages.Limits, a, CancellationToken.None));
		Assert.Same(stream, input.Stream);
		Assert.Equal(0, stream.Position);
		input.Dispose();
		Assert.True(stream.CanRead);

		input = await Packages.Run(async, a => WorkbookInput.OpenAsync(stream, false, Packages.Limits, a, CancellationToken.None));
		await input.DisposeAsync();
		Assert.False(stream.CanRead);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task CopiesANonSeekableStreamToATemporaryFile(bool async, bool leaveOpen)
	{
		var bytes = TestPackage.Workbook("Data").ToArray();
		using var temp = new TempDirectory();
		var stream = new TrickleStream(bytes, 1000);

		var input = await Packages.Run(async, a => WorkbookInput.OpenAsync(stream, leaveOpen, Packages.Limits, a, CancellationToken.None, temp.Path));

		Assert.Equal(bytes.Length, stream.Delivered);
		Assert.Equal(!leaveOpen, stream.Disposed);
		Assert.Equal(bytes.Length, input.Guard.Total);
		// Windows deletes the file when it closes; elsewhere it is deleted at once.
		Assert.Equal(Path.DirectorySeparatorChar == '\\' ? 1 : 0, temp.Files.Length);
		Assert.Equal(bytes, await ReadAllAsync(input.Stream, async));
		await DisposeAsync(input, async);

		Assert.Empty(temp.Files);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task StopsCopyingAtTheLimitAndDeletesTheCopy(bool async)
	{
		var bytes = TestPackage.Workbook("Data").ToArray();
		using var temp = new TempDirectory();
		var stream = new TrickleStream(bytes, 100);

		var e = await Assert.ThrowsAsync<InvalidDataException>(() =>
			Packages.Run(async, a => WorkbookInput.OpenAsync(stream, false, new PartLimits(1000, 500), a, CancellationToken.None, temp.Path)));

		Assert.Equal("The input stream is longer than ExcelReaderOptions.MaxUncompressedSize (500 bytes), which bounds its copy to a temporary file too.", e.Message);
		// The copy stops at the read that passes the limit: the 8 bytes of the signature, then five reads of 100.
		Assert.Equal(508, stream.Delivered);
		Assert.Empty(temp.Files);
		// The caller's stream is the caller's to dispose when the open fails.
		Assert.False(stream.Disposed);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task OpensAPathThatOthersCanReadWriteAndReplace(bool async)
	{
		using var temp = new TempDirectory();
		var path = Path.Combine(temp.Path, "book.xlsx");
		var bytes = TestPackage.Workbook("Data").ToArray();
		File.WriteAllBytes(path, bytes);

		using var input = await Packages.Run(async, a => WorkbookInput.OpenAsync(path, Packages.Limits, a, CancellationToken.None));

		// What Excel does: open the file for writing, and save by replacing it with a new file.
		using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
		{
		}

		var saved = Path.Combine(temp.Path, "saved.xlsx");
		var backup = Path.Combine(temp.Path, "backup.xlsx");
		File.WriteAllBytes(saved, TestPackage.Workbook("Other").ToArray());
		File.Move(path, backup);
		File.Move(saved, path);
		File.Delete(backup);

		// The input goes on reading the file it opened.
		Assert.Equal(bytes, await ReadAllAsync(input.Stream, async));
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task AMissingPathThrows(bool async)
	{
		using var temp = new TempDirectory();

		await Assert.ThrowsAsync<FileNotFoundException>(() =>
			Packages.Run(async, a => WorkbookInput.OpenAsync(Path.Combine(temp.Path, "none.xlsx"), Packages.Limits, a, CancellationToken.None)));
	}

	[Fact]
	public async Task ChecksItsArguments()
	{
		await Assert.ThrowsAsync<ArgumentNullException>(() => WorkbookInput.OpenAsync((Stream)null!, false, Packages.Limits, false, CancellationToken.None).AsTask());
		await Assert.ThrowsAsync<ArgumentNullException>(() => WorkbookInput.OpenAsync((string)null!, Packages.Limits, false, CancellationToken.None).AsTask());
		var writeOnly = new FileStream(Path.GetTempFileName(), FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose);
		using (writeOnly)
		{
			var e = await Assert.ThrowsAsync<ArgumentException>(() => WorkbookInput.OpenAsync(writeOnly, false, Packages.Limits, false, CancellationToken.None).AsTask());
			Assert.Equal("input", e.ParamName);
		}

		Assert.Throws<ArgumentOutOfRangeException>(() => new PartLimits(0, 1));
		Assert.Throws<ArgumentOutOfRangeException>(() => new PartLimits(1, -1));
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task NamesWhatABinaryInputIs(bool async, bool seekable)
	{
		var empty = new MemoryStream();
		using (new ZipArchive(empty, ZipArchiveMode.Create, true))
		{
		}

		var cases = new (byte[] Bytes, Type Exception, string Message)[]
		{
			(empty.ToArray(), typeof(InvalidDataException), "The input is an empty zip archive, which has no workbook."),
			// BIFF2-4: a BOF, its length, then its version and the type of the file (a worksheet, 0x10).
			([0x09, 0x00, 0x04, 0x00, 0x00, 0x00, 0x10, 0x00], typeof(NotSupportedException), OldExcel("2.x", 2)),
			([0x09, 0x02, 0x06, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00, 0x00], typeof(NotSupportedException), OldExcel("3.0", 3)),
			([0x09, 0x04, 0x06, 0x00, 0x00, 0x00, 0x10, 0x00, 0x00, 0x00], typeof(NotSupportedException), OldExcel("4.0", 4)),
			// A BOF's two bytes with another length, as any binary can start; and BIFF5-8's BOF, which is inside a compound file.
			([0x09, 0x00, 0x06, 0x00, 0x00, 0x00, 0x10, 0x00], typeof(InvalidDataException), NotAWorkbook),
			([0x09, 0x02, 0x04, 0x00, 0x00, 0x00, 0x10, 0x00], typeof(InvalidDataException), NotAWorkbook),
			([0x09, 0x04, 0x04, 0x00, 0x00, 0x00, 0x10, 0x00], typeof(InvalidDataException), NotAWorkbook),
			([0x09, 0x08, 0x10, 0x00, 0x00, 0x06, 0x10, 0x00], typeof(InvalidDataException), NotAWorkbook),
			// A compound file's signature cut short, and a zip's.
			([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A], typeof(InvalidDataException), NotAWorkbook),
			([], typeof(InvalidDataException), NotAWorkbook),
			([0x50, 0x4B], typeof(InvalidDataException), NotAWorkbook),
			([0x50, 0x4B, 0x07, 0x08, 1, 2, 3, 4], typeof(InvalidDataException), NotAWorkbook),
			// What else Excel opens: CSV, and a web page saved as one file (MHTML).
			(Encoding.ASCII.GetBytes("Id,Name\r\n1,Ann\r\n"), typeof(InvalidDataException), NotAWorkbook),
			(Encoding.ASCII.GetBytes("MIME-Version: 1.0\r\nX-Document-Type: Workbook\r\n"), typeof(InvalidDataException), NotAWorkbook),
		};

		foreach (var (bytes, type, message) in cases)
		{
			var e = await RejectAsync(bytes, seekable, async);
			Assert.IsType(type, e);
			Assert.Equal(message, e.Message);
		}
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task TellsSpreadsheetMLFromOtherMarkup(bool async, bool seekable)
	{
		var cases = new (byte[] Bytes, string Message)[]
		{
			// SpreadsheetML by its namespace alone, by its progid alone, and by both, as Excel saves it.
			(Ascii("<?xml version=\"1.0\"?>\r\n<Workbook xmlns=\"urn:schemas-microsoft-com:office:spreadsheet\">"), Spreadsheet),
			(Ascii("<?xml version=\"1.0\"?>\r\n<?mso-application progid=\"Excel.Sheet\"?>\r\n<Workbook>"), Spreadsheet),
			(Ascii(ExcelSpreadsheet), Spreadsheet),
			// Excel's own web page, plain XML, and HTML as web applications export it.
			(Ascii(ExcelHtml), Markup),
			(Ascii("<?xml version=\"1.0\"?><workbook/>"), Markup),
			(Ascii("<!DOCTYPE html>\r\n<html><body><table><tr><td>Id</td></tr></table></body></html>"), Markup),
			(Ascii("<table><tr><td>Id</td></tr></table>"), Markup),
			// White space first: space, tab, carriage return and line feed.
			(Ascii(" \t\r\n<html>"), Markup),
			(Ascii("\r\n\r\n" + ExcelSpreadsheet), Spreadsheet),
			// Each byte-order mark, its white space and its namespace in its own encoding.
			(Marked(Encoding.UTF8, "\t" + ExcelSpreadsheet), Spreadsheet),
			(Marked(Encoding.Unicode, " \r\n" + ExcelSpreadsheet), Spreadsheet),
			(Marked(Encoding.BigEndianUnicode, " \r\n" + ExcelSpreadsheet), Spreadsheet),
			(Marked(Encoding.UTF8, "<html>"), Markup),
			(Marked(Encoding.Unicode, "\t<html>"), Markup),
			(Marked(Encoding.BigEndianUnicode, "\n<html>"), Markup),
		};

		foreach (var (bytes, message) in cases)
		{
			var e = await RejectAsync(bytes, seekable, async);
			Assert.IsType<NotSupportedException>(e);
			Assert.Equal(message, e.Message);
		}

		var others = new byte[][]
		{
			// Text that doesn't start with markup, after white space, a mark, or neither.
			Ascii("  Id,Name\r\n"),
			Ascii(" \t\r\n"),
			Ascii("Id<Name>"),
			Marked(Encoding.UTF8, ""),
			Marked(Encoding.Unicode, " Id"),
			// Form feed and vertical tab, which aren't the white space that may come before markup.
			Ascii("\f<html>"),
			Ascii("\v<html>"),
			// A mark, then text in the other byte order: its first character is U+3C00, not '<'.
			[0xFF, 0xFE, 0x00, 0x3C, 0x00, 0x68],
			// The first byte of a mark without the rest.
			[0xEF, 0xBB, 0x3C, 0x68, 0x74, 0x6D, 0x6C, 0x3E],
		};

		foreach (var bytes in others)
		{
			var e = await RejectAsync(bytes, seekable, async);
			Assert.IsType<InvalidDataException>(e);
			Assert.Equal(NotAWorkbook, e.Message);
		}
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task LooksForMarkupInTheFirstKilobyte(bool async, bool seekable)
	{
		// '<' as the kilobyte's last byte, and as the first byte after it.
		Assert.Equal(Markup, (await RejectAsync(Ascii(new string(' ', 1023) + "<html>"), seekable, async)).Message);
		Assert.Equal(NotAWorkbook, (await RejectAsync(Ascii(new string(' ', 1024) + "<html>"), seekable, async)).Message);

		// In UTF-16, after the mark's 2 bytes, 510 spaces of 2 bytes put '<' at bytes 1022 and 1023; one more puts it past.
		foreach (var encoding in new[] { Encoding.Unicode, Encoding.BigEndianUnicode })
		{
			Assert.Equal(Markup, (await RejectAsync(Marked(encoding, new string(' ', 510) + "<html>"), seekable, async)).Message);
			Assert.Equal(NotAWorkbook, (await RejectAsync(Marked(encoding, new string(' ', 511) + "<html>"), seekable, async)).Message);
		}

		// SpreadsheetML's namespace ending at the kilobyte's last byte is read; a byte later, its last character isn't.
		const string Root = "<Workbook xmlns=\"";
		const string Namespace = "urn:schemas-microsoft-com:office:spreadsheet";
		var fill = 1024 - Root.Length - Namespace.Length;
		Assert.Equal(Spreadsheet, (await RejectAsync(Ascii(new string(' ', fill) + Root + Namespace + "\">"), seekable, async)).Message);
		Assert.Equal(Markup, (await RejectAsync(Ascii(new string(' ', fill + 1) + Root + Namespace + "\">"), seekable, async)).Message);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task RejectsANonSeekableInputBeforeCopyingIt(bool async)
	{
		// Each followed by more than a copy's buffer, so that a copy would read on. A binary form is read no further than
		// its first 8 bytes; one whose first byte may start markup (a BIFF2-4 BOF's is a tab's) no further than the first
		// kilobyte.
		var padding = new byte[100_000];
		var empty = new byte[22];
		new byte[] { 0x50, 0x4B, 0x05, 0x06 }.CopyTo(empty, 0);
		var cases = new (byte[] Bytes, int Read)[]
		{
			(empty, 8),
			// An executable's first bytes: any binary.
			(Executable(), 8),
			([0x09, 0x00, 0x04, 0x00, 0x00, 0x00, 0x10, 0x00], 1024),
			(Ascii(ExcelSpreadsheet), 1024),
			(Ascii(new string(' ', 2000)), 1024),
			(Marked(Encoding.Unicode, "<html>"), 1024),
		};

		foreach (var (head, read) in cases)
		{
			using var temp = new TempDirectory();
			var stream = new TrickleStream([.. head, .. padding], 7);

			await Assert.ThrowsAnyAsync<Exception>(() => Packages.Run(async, a => WorkbookInput.OpenAsync(stream, false, Packages.Limits, a, CancellationToken.None, temp.Path)));

			Assert.Equal(read, stream.Delivered);
			Assert.False(stream.Disposed);
			Assert.Empty(temp.Files);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LeavesTheCallersStreamOpenWhenTheOpenFails(bool async)
	{
		using var temp = new TempDirectory();

		// A seekable stream rejected by its first bytes, and one whose zip is corrupt, through the archive's open.
		foreach (var bytes in new[] { Executable(), CorruptZip() })
		{
			var stream = new MemoryStream(bytes);
			await Assert.ThrowsAnyAsync<Exception>(() => Packages.Run(async, a => PackageArchive.OpenAsync(stream, false, Packages.Limits, a, CancellationToken.None)));
			Assert.True(stream.CanRead);
		}

		// A non-seekable stream rejected by its first bytes is left open too; one that is copied is disposed once it is
		// copied, unless it is to be left open, and when its zip then fails, the copy is deleted.
		var rejected = new TrickleStream(Executable(), 7);
		await Assert.ThrowsAsync<InvalidDataException>(() => Packages.Run(async, a => PackageArchive.OpenAsync(rejected, false, Packages.Limits, a, CancellationToken.None, temp.Path)));
		Assert.False(rejected.Disposed);
		foreach (var leaveOpen in new[] { false, true })
		{
			var copied = new TrickleStream(CorruptZip(), 7);
			await Assert.ThrowsAsync<InvalidDataException>(() => Packages.Run(async, a => PackageArchive.OpenAsync(copied, leaveOpen, Packages.Limits, a, CancellationToken.None, temp.Path)));
			Assert.Equal(!leaveOpen, copied.Disposed);
			Assert.Empty(temp.Files);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task ClosesAPathsFileWhenTheOpenFails(bool async)
	{
		using var temp = new TempDirectory();
		var path = Path.Combine(temp.Path, "book.xlsx");

		// Rejected by its first bytes, and a zip that is corrupt, through the archive's open.
		foreach (var bytes in new[] { Executable(), CorruptZip() })
		{
			File.WriteAllBytes(path, bytes);
			await Assert.ThrowsAnyAsync<Exception>(() => Packages.Run(async, a => PackageArchive.OpenAsync(path, Packages.Limits, a, CancellationToken.None)));
			Assert.True(Workbooks.IsClosed(path));
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task LeaveOpenKeepsOnlyTheCallersStream(bool async)
	{
		var bytes = TestPackage.Workbook("Data").ToArray();
		using var temp = new TempDirectory();

		// The caller's stream, which the input was to dispose.
		var stream = new MemoryStream(bytes);
		var input = await Packages.Run(async, a => WorkbookInput.OpenAsync(stream, false, Packages.Limits, a, CancellationToken.None));
		input.LeaveOpen();
		await DisposeAsync(input, async);
		Assert.True(stream.CanRead);

		// A temporary copy is still deleted.
		var trickle = new TrickleStream(bytes, 1000);
		input = await Packages.Run(async, a => WorkbookInput.OpenAsync(trickle, true, Packages.Limits, a, CancellationToken.None, temp.Path));
		input.LeaveOpen();
		await DisposeAsync(input, async);
		Assert.Empty(temp.Files);
		Assert.False(trickle.Disposed);

		// And a path's file still closed.
		var path = Path.Combine(temp.Path, "book.xlsx");
		File.WriteAllBytes(path, bytes);
		input = await Packages.Run(async, a => WorkbookInput.OpenAsync(path, Packages.Limits, a, CancellationToken.None));
		input.LeaveOpen();
		await DisposeAsync(input, async);
		Assert.True(Workbooks.IsClosed(path));
	}

	/// <summary>
	/// Opens an input that is rejected, and checks what the failed open leaves: a seekable stream open at its start, or a
	/// non-seekable one open, read no further than the first kilobyte, and not copied.
	/// </summary>
	/// <param name="bytes">The input.</param>
	/// <param name="seekable">Whether to read it from a seekable stream, rather than one that would be copied.</param>
	/// <param name="async">Whether to open it asynchronously.</param>
	/// <returns>The exception the open threw.</returns>
	private static async Task<Exception> RejectAsync(byte[] bytes, bool seekable, bool async)
	{
		using var temp = new TempDirectory();
		var memory = new MemoryStream(bytes);
		var trickle = new TrickleStream(bytes, 7);
		Stream stream = seekable ? memory : trickle;

		var e = await Record.ExceptionAsync(() => Packages.Run(async, a => WorkbookInput.OpenAsync(stream, false, Packages.Limits, a, CancellationToken.None, temp.Path)));

		Assert.NotNull(e);
		if (seekable)
		{
			Assert.True(memory.CanRead);
			Assert.Equal(0, memory.Position);
		}
		else
		{
			Assert.False(trickle.Disposed);
			Assert.InRange(trickle.Delivered, 0, 1024);
		}

		Assert.Empty(temp.Files);

		return e;
	}

	/// <summary>The message of an Excel 2.x-4.0 file.</summary>
	/// <param name="version">Excel's version.</param>
	/// <param name="biff">The BIFF version.</param>
	/// <returns>The message.</returns>
	private static string OldExcel(string version, int biff) =>
		$"The input is an Excel {version} file (BIFF{biff}), which CsvHelper.Excel doesn't read: save it as an .xlsx workbook.";

	/// <summary>
	/// The 512-byte header of an empty version 3 compound file: its signature, version 3.62, little-endian, 512-byte
	/// sectors and 64-byte mini sectors, one FAT sector, the directory at sector 1, no mini FAT or DIFAT sectors, and the
	/// mini stream's cutoff of 4,096 bytes. The input reads only its first 8 bytes; its streams are the compound file's
	/// reader's (<see cref="Compound.TestCompoundFile"/> builds whole files).
	/// </summary>
	/// <returns>The header.</returns>
	private static byte[] CompoundHeader()
	{
		const uint EndOfChain = 0xFFFFFFFE;
		const uint Free = 0xFFFFFFFF;
		var header = new byte[512];
		new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 }.CopyTo(header, 0);

		// The minor and major versions, the byte order mark, and the sector sizes' shifts.
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(24), 0x003E);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), 3);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(28), 0xFFFE);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(30), 9);
		BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), 6);

		// One FAT sector, the first directory sector, the mini stream's cutoff, and neither mini FAT nor DIFAT sectors.
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44), 1);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(48), 1);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(56), 4096);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(60), EndOfChain);
		BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(68), EndOfChain);

		// The header's 109 DIFAT entries: the FAT at sector 0, and the rest free.
		for (var i = 1; i < 109; i++)
		{
			BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(76 + 4 * i), Free);
		}

		return header;
	}

	/// <summary>An executable's first bytes, <c>MZ</c>: an input that is no workbook, rejected by its first bytes.</summary>
	/// <returns>The bytes.</returns>
	private static byte[] Executable() => [0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00];

	/// <summary>A zip that starts with a local file header but has no central directory, which <see cref="ZipArchive"/> can't open.</summary>
	/// <returns>The bytes.</returns>
	private static byte[] CorruptZip()
	{
		var bytes = new byte[100];
		new byte[] { 0x50, 0x4B, 0x03, 0x04 }.CopyTo(bytes, 0);

		return bytes;
	}

	/// <summary>Text's bytes in ASCII.</summary>
	/// <param name="text">The text.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

	/// <summary>Text's bytes in an encoding, after the encoding's byte-order mark.</summary>
	/// <param name="encoding">The encoding: <see cref="Encoding.UTF8"/>, <see cref="Encoding.Unicode"/> or <see cref="Encoding.BigEndianUnicode"/>.</param>
	/// <param name="text">The text.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Marked(Encoding encoding, string text) => [.. encoding.GetPreamble(), .. encoding.GetBytes(text)];

	/// <summary>Reads a stream from where it is to its end.</summary>
	/// <param name="stream">The stream.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <returns>The bytes read.</returns>
	private static async Task<byte[]> ReadAllAsync(Stream stream, bool async)
	{
		var output = new MemoryStream();
		if (async)
		{
			await stream.CopyToAsync(output);
		}
		else
		{
			stream.CopyTo(output);
		}

		return output.ToArray();
	}

	/// <summary>Disposes an input, synchronously or not.</summary>
	/// <param name="input">The input.</param>
	/// <param name="async">Whether to dispose it asynchronously.</param>
	/// <returns>A task that completes when it is disposed.</returns>
	private static async Task DisposeAsync(WorkbookInput input, bool async)
	{
		if (async)
		{
			await input.DisposeAsync();
		}
		else
		{
			input.Dispose();
		}
	}
}
