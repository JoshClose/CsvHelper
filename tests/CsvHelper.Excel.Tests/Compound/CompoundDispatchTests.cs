using System.Buffers.Binary;
using CsvHelper.Excel.Tests.Api;
using CsvHelper.Excel.Tests.Package;

namespace CsvHelper.Excel.Tests.Compound;

/// <summary>
/// The open's dispatch of a compound file by its root's streams (<see cref="WorkbookSource.OpenAsync"/>), through the
/// public API: rights management first, an encrypted package (read from step 6: a damaged one, and one that needs its
/// password), an <c>.xls</c> by its <c>Workbook</c> stream's first records (read from step 13; an encrypted one refused
/// until step 14), Excel 5.0/95, and a compound file that is no workbook, each with its message, or its open; and what a
/// failed open leaves of a path, a seekable stream and a non-seekable one, whose copy is made first since the reader seeks.
/// </summary>
public class CompoundDispatchTests
{
	/// <summary>A data space of a password's encryption, as Excel writes it.</summary>
	private static readonly string StrongEncryption = Compounds.DataSpaces + "/DataSpaceInfo/StrongEncryptionDataSpace";

	public static TheoryData<string, bool> Kinds()
	{
		var data = new TheoryData<string, bool>();
		foreach (var kind in Cases.Keys)
		{
			data.Add(kind, false);
			data.Add(kind, true);
		}

		return data;
	}

	/// <summary>Each kind of compound file: its file, its exception's type and its message; an <c>.xls</c>'s none, since it opens (step 13).</summary>
	private static Dictionary<string, (Func<byte[]> File, Type? Exception, string? Message)> Cases { get; } = new()
	{
		["xls"] = (() => new TestCompoundFile().Add("Workbook", Biff8()).Add(Compounds.SummaryInformation, new byte[4096]).ToArray(), null, null),
		["xls version 4"] = (() => new TestCompoundFile { Version = 4 }.Add("Workbook", Biff8()).ToArray(), null, null),
		["xls in the mini stream"] = (() => new TestCompoundFile { MiniStreamFirst = true, MinorVersion = 0x21 }.Add("Workbook", Biff8(1620)).ToArray(), null, null),
		["xls and Book"] = (() => new TestCompoundFile().Add("Book", Biff5()).Add("WORKBOOK", Biff8()).ToArray(), null, null),
		["encrypted xls"] = (() => new TestCompoundFile().Add("Workbook", Biff8(filePass: true)).ToArray(), typeof(NotSupportedException), WorkbookSource.EncryptedXlsNotRead),
		// A password to modify too: a WriteProtect right after the BOF, as [MS-XLS]'s grammar puts it, or after the FilePass.
		["encrypted xls with a password to modify"] = (() => new TestCompoundFile().Add("Workbook", Biff8(filePass: true, writeProtectFirst: true)).ToArray(), typeof(NotSupportedException), WorkbookSource.EncryptedXlsNotRead),
		["encrypted xls, its WriteProtect after the FilePass"] = (() => new TestCompoundFile().Add("Workbook", Biff8(filePass: true, writeProtectFirst: false)).ToArray(), typeof(NotSupportedException), WorkbookSource.EncryptedXlsNotRead),
		["xls with a password to modify"] = (() => new TestCompoundFile().Add("Workbook", Biff8(writeProtectFirst: true)).ToArray(), null, null),
		["BIFF5 Workbook"] = (() => new TestCompoundFile().Add("Workbook", Biff5()).ToArray(), typeof(NotSupportedException), WorkbookSource.Biff5NotRead),
		["Book"] = (() => new TestCompoundFile().Add("Book", Biff5()).ToArray(), typeof(NotSupportedException), WorkbookSource.Biff5NotRead),
		// Its streams of zeros: an EncryptionInfo of version 0.0, which step 6's reader refuses as damage.
		["encrypted package"] = (() => Encrypted().ToArray(), typeof(InvalidDataException), "The workbook's EncryptionInfo is version 0.0, which is none of Office's encryptions: standard 2.2, 3.2 or 4.2, extensible 3.3 or 4.3, or agile 4.4."),
		["encrypted package, all red, POI's"] = (() => Encrypted(new TestCompoundFile { Colours = TestCompoundFile.TreeColours.AllRed, MinorVersion = 0x3B, DirectoryFirst = true }).ToArray(), typeof(InvalidDataException), "The workbook's EncryptionInfo is version 0.0, which is none of Office's encryptions: standard 2.2, 3.2 or 4.2, extensible 3.3 or 4.3, or agile 4.4."),
		["encrypted package without its password"] = (() => RealEncrypted(), typeof(ExcelPasswordException), EncryptedPackage.NeedsPassword),
		["rights management content"] = (() => new TestCompoundFile().Add(Compounds.DrmContent, new byte[5000]).Add(Compounds.DataSpaces + "/DataSpaceInfo/" + (char)9 + "DRMDataSpace", new byte[64]).ToArray(), typeof(NotSupportedException), WorkbookSource.RightsManaged),
		["rights management data space"] = (() => Encrypted().Add(Compounds.DataSpaces + "/DataSpaceInfo/DRMEncryptedDataSpace", new byte[64]).ToArray(), typeof(NotSupportedException), WorkbookSource.RightsManaged),
		["rights management transform"] = (() => Encrypted().Add(Compounds.DataSpaces + "/TransformInfo/DRMEncryptedTransform/" + Compounds.Primary, new byte[200]).ToArray(), typeof(NotSupportedException), WorkbookSource.RightsManaged),
		// As MS-OFFCRYPTO 2.2.11 lays a rights-managed package out, from memory: its package and the data spaces of a DRM
		// transform, but no EncryptionInfo; and a binary document's protected content beside a Workbook stream.
		["rights-managed package without EncryptionInfo"] = (() => RightsManagedPackage().ToArray(), typeof(NotSupportedException), WorkbookSource.RightsManaged),
		["rights-managed xls"] = (() => new TestCompoundFile().Add("Workbook", Biff8()).Add(Compounds.DrmContent, new byte[5000]).ToArray(), typeof(NotSupportedException), WorkbookSource.RightsManaged),
		["Word document"] = (() => new TestCompoundFile().Add("WordDocument", new byte[5000]).Add("1Table", new byte[3000]).Add(Compounds.SummaryInformation, new byte[4096]).ToArray(), typeof(InvalidDataException), WorkbookSource.NotAWorkbook),
		["no streams"] = (() => new TestCompoundFile().ToArray(), typeof(InvalidDataException), WorkbookSource.NotAWorkbook),
		["a storage named Workbook"] = (() => new TestCompoundFile().AddStorage("Workbook").AddStorage("EncryptionInfo").ToArray(), typeof(InvalidDataException), WorkbookSource.NotAWorkbook),
		["EncryptionInfo alone"] = (() => new TestCompoundFile().Add("EncryptionInfo", new byte[300]).ToArray(), typeof(InvalidDataException),
			"The compound file has an EncryptionInfo stream but no EncryptedPackage: it is a damaged password-protected workbook."),
		["EncryptedPackage alone"] = (() => new TestCompoundFile().Add("EncryptedPackage", new byte[5000]).ToArray(), typeof(InvalidDataException),
			"The compound file has an EncryptedPackage stream but no EncryptionInfo: it is a damaged password-protected workbook."),
		["Workbook of something else"] = (() => new TestCompoundFile().Add("Workbook", Compounds.Pattern(5000, 1)).ToArray(), typeof(InvalidDataException),
			"The compound file's Workbook stream doesn't start as an Excel workbook's does: its first record is not a BOF of BIFF5 or BIFF8."),
		["Workbook too short"] = (() => new TestCompoundFile().Add("Workbook", Biff8().AsSpan(0, 7).ToArray()).ToArray(), typeof(InvalidDataException),
			"The compound file's Workbook stream doesn't start as an Excel workbook's does: its first record is not a BOF of BIFF5 or BIFF8."),
		["damaged header"] = (() => Damaged(new TestCompoundFile().Add("Workbook", Biff8()).ToArray(), 0x1E, 11), typeof(InvalidDataException),
			"The compound file's header is damaged: its sector shift is 11, where a compound file's is 9 (512-byte sectors) or 12 (4,096-byte sectors)."),
	};

	[Theory]
	[MemberData(nameof(Kinds))]
	public async Task NamesWhatACompoundFileIsFromAPath(string kind, bool async)
	{
		var (file, type, message) = Cases[kind];
		using var temp = new TempDirectory();
		var path = Path.Combine(temp.Path, "book.xls");
		File.WriteAllBytes(path, file());

		var e = await Record.ExceptionAsync(async () =>
		{
			using var workbook = async ? await ExcelWorkbook.OpenAsync(path) : ExcelWorkbook.Open(path);
			Assert.Equal(ExcelFileFormat.Xls, workbook.Format);
		});

		AssertOutcome(type, message, e);
		Assert.True(Workbooks.IsClosed(path));
	}

	[Theory]
	[MemberData(nameof(Kinds))]
	public async Task NamesWhatACompoundFileIsFromAStreamAndLeavesItOpen(string kind, bool async)
	{
		var (file, type, message) = Cases[kind];
		var stream = new MemoryStream(file()) { Position = 100 };

		var e = await Record.ExceptionAsync(async () =>
		{
			using var workbook = async ? await ExcelWorkbook.OpenAsync(stream) : ExcelWorkbook.Open(stream);
			Assert.Empty(workbook.Sheets);
		});

		// A failed open leaves the caller's stream open; a workbook that opened closes it once disposed.
		AssertOutcome(type, message, e);
		Assert.Equal(type is not null, stream.CanRead);
	}

	[Theory]
	[InlineData(false, false)]
	[InlineData(false, true)]
	[InlineData(true, false)]
	[InlineData(true, true)]
	public async Task CopiesANonSeekableCompoundFileBeforeReadingIt(bool async, bool leaveOpen)
	{
		// The reader seeks, so a non-seekable compound file is copied whole, as a zip is, and the copy is deleted when the
		// open fails; the caller's stream is disposed once it is copied, unless it is to be left open.
		foreach (var kind in new[] { "encrypted xls", "encrypted package", "Word document", "damaged header" })
		{
			var (file, type, message) = Cases[kind];
			var bytes = file();
			using var temp = new TempDirectory();
			var stream = new TrickleStream(bytes, 1000);

			var e = await Record.ExceptionAsync(() => Packages.Run(async, async a =>
			{
				var input = await WorkbookInput.OpenAsync(stream, leaveOpen, Packages.Limits, a, CancellationToken.None, temp.Path);
				Assert.True(input.IsCompound);
				Assert.Equal(bytes.Length, input.Guard.Total);

				return await WorkbookSource.OpenAsync(input, ExcelReaderOptions.Default, a, CancellationToken.None);
			}));

			AssertOutcome(type, message, e);
			Assert.Equal(bytes.Length, stream.Delivered);
			Assert.Equal(!leaveOpen, stream.Disposed);
			Assert.Empty(temp.Files);
		}
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task CountsTheCopyTowardTheLimit(bool async)
	{
		var bytes = Cases["xls"].File();
		var stream = new TrickleStream(bytes, 1000);
		var options = new ExcelReaderOptions { MaxUncompressedSize = 5000 };

		var e = await Assert.ThrowsAsync<InvalidDataException>(async () => _ = async ? await ExcelWorkbook.OpenAsync(stream, options) : ExcelWorkbook.Open(stream, options));

		Assert.Equal("The input stream is longer than ExcelReaderOptions.MaxUncompressedSize (5000 bytes), which bounds its copy to a temporary file too.", e.Message);
		Assert.False(stream.Disposed);
	}

	[Theory]
	[InlineData(false)]
	[InlineData(true)]
	public async Task NamesWhatACompoundFileIsThroughEveryEntryPoint(bool async)
	{
		var bytes = Cases["encrypted xls"].File();
		using var temp = new TempDirectory();
		var path = Path.Combine(temp.Path, "book.xls");
		File.WriteAllBytes(path, bytes);

		var opens = new Func<Task>[]
		{
			async () => { using var reader = async ? await ExcelReader.FromFileAsync(path) : ExcelReader.FromFile(path); },
			async () => { using var reader = async ? await ExcelReader.CreateAsync(new MemoryStream(bytes)) : ExcelReader.Create(new MemoryStream(bytes)); },
			async () =>
			{
				var csv = Path.Combine(temp.Path, "book.csv");
				if (async)
				{
					await ExcelConvert.ToCsvAsync(path, csv);
				}
				else
				{
					ExcelConvert.ToCsv(path, csv);
				}
			},
		};
		foreach (var open in opens)
		{
			var e = await Assert.ThrowsAsync<NotSupportedException>(open);
			Assert.Equal(WorkbookSource.EncryptedXlsNotRead, e.Message);
		}
	}

	/// <summary>Checks an open's outcome: the exception of its type and message, or none.</summary>
	/// <param name="type">The exception's type, or <see langword="null"/> for an open that succeeds.</param>
	/// <param name="message">The exception's message.</param>
	/// <param name="e">What the open threw.</param>
	private static void AssertOutcome(Type? type, string? message, Exception? e)
	{
		if (type is null)
		{
			Assert.Null(e);

			return;
		}

		Assert.IsType(type, e);
		Assert.Equal(message, e!.Message);
	}

	/// <summary>An encrypted package's streams, as Excel's <c>encrypted.xlsx</c> has them.</summary>
	/// <param name="compound">The file to add them to, or <see langword="null"/> for a new one.</param>
	/// <returns>The file.</returns>
	private static TestCompoundFile Encrypted(TestCompoundFile? compound = null) =>
		(compound ?? new TestCompoundFile { Colours = TestCompoundFile.TreeColours.RedRoot })
			.Add(StrongEncryption, new byte[64])
			.Add(Compounds.DataSpaces + "/TransformInfo/StrongEncryptionTransform/" + Compounds.Primary, new byte[200])
			.Add("EncryptionInfo", new byte[1289])
			.Add("EncryptedPackage", new byte[17448]);

	/// <summary>Excel's <c>encrypted.xlsx</c>'s two streams of encryption, in another compound file: a package that needs its password.</summary>
	/// <returns>The file.</returns>
	private static byte[] RealEncrypted()
	{
		var (info, package) = Crypto.EncryptedFiles.StreamsAsync("excel/encrypted.xlsx").GetAwaiter().GetResult();

		return Crypto.EncryptedFiles.Pack(info, package, new TestCompoundFile { Colours = TestCompoundFile.TreeColours.RedRoot });
	}

	/// <summary>
	/// A rights-managed package as [MS-OFFCRYPTO] 2.2.11 lays it out, from memory: <c>EncryptedPackage</c>, and the data
	/// spaces of a DRM transform (<c>DRMEncryptedDataSpace</c>, <c>DRMEncryptedTransform</c>), without <c>EncryptionInfo</c>.
	/// </summary>
	/// <returns>The file.</returns>
	private static TestCompoundFile RightsManagedPackage() =>
		new TestCompoundFile { Colours = TestCompoundFile.TreeColours.RedRoot }
			.Add(Compounds.DataSpaces + "/Version", new byte[76])
			.Add(Compounds.DataSpaces + "/DataSpaceMap", new byte[112])
			.Add(Compounds.DataSpaces + "/DataSpaceInfo/DRMEncryptedDataSpace", new byte[64])
			.Add(Compounds.DataSpaces + "/TransformInfo/DRMEncryptedTransform/" + Compounds.Primary, new byte[400])
			.Add("EncryptedPackage", new byte[17448]);

	/// <summary>
	/// A BIFF8 workbook stream of globals without sheets: its globals' BOF, then a FilePass or a CodePage, and a WriteProtect
	/// (a password to modify) before or after it when asked, then, without a FilePass, the globals' EOF, padded with zeros to
	/// a length.
	/// </summary>
	/// <param name="length">The stream's bytes.</param>
	/// <param name="filePass">Whether a FilePass follows the BOF, as in an encrypted <c>.xls</c>.</param>
	/// <param name="writeProtectFirst">Whether a WriteProtect comes right after the BOF (<see langword="true"/>), after the FilePass or CodePage (<see langword="false"/>), or not at all.</param>
	/// <returns>The bytes.</returns>
	private static byte[] Biff8(int length = 5000, bool filePass = false, bool? writeProtectFirst = null)
	{
		var bytes = new byte[length];

		// BOF: type 0x0809, 16 bytes, BIFF8 (0x0600), the workbook's globals (5); then the next records' headers.
		BinaryPrimitives.WriteUInt16LittleEndian(bytes, 0x0809);
		BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), 16);
		BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), 0x0600);
		BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(6), 5);
		var at = 20;
		if (writeProtectFirst == true)
		{
			// WriteProtect: type 0x0086, an empty body.
			BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), 0x0086);
			at += 4;
		}

		BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), filePass ? (ushort)0x002F : (ushort)0x0042);
		BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 2), filePass ? (ushort)200 : (ushort)2);
		at += 4 + (filePass ? 200 : 2);
		if (writeProtectFirst == false)
		{
			BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), 0x0086);
			at += 4;
		}

		if (!filePass)
		{
			// The globals' EOF (0x000A).
			BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), 0x000A);
		}

		return bytes;
	}

	/// <summary>The start of a BIFF5 workbook stream: its globals' BOF, of version <c>0x0500</c>.</summary>
	/// <returns>The bytes.</returns>
	private static byte[] Biff5()
	{
		var bytes = Biff8();
		BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), 8);
		BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), 0x0500);

		return bytes;
	}

	/// <summary>A file with 2 bytes of its header changed.</summary>
	/// <param name="bytes">The file.</param>
	/// <param name="offset">Where in the header.</param>
	/// <param name="value">The value.</param>
	/// <returns>The file.</returns>
	private static byte[] Damaged(byte[] bytes, int offset, ushort value)
	{
		BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(offset), value);

		return bytes;
	}
}
