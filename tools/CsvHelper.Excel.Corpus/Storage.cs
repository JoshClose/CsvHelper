using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;

namespace CsvHelper.Excel.Corpus;

/// <summary>
/// Compound files through Windows' structured storage (ole32's <c>StgOpenStorageEx</c> and <c>StgCreateStorageEx</c>):
/// the <c>windows</c> command's copies of Excel's files in Windows' own layout, a version 3 file of 512-byte sectors or a
/// version 4 one of 4,096, and the streams the other commands read or replace.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class Storage
{
	/// <summary><c>STGM_READ</c>.</summary>
	private const uint Read = 0x00000000;

	/// <summary><c>STGM_READWRITE</c>.</summary>
	private const uint ReadWrite = 0x00000002;

	/// <summary><c>STGM_SHARE_EXCLUSIVE</c>, which a stream must be opened with.</summary>
	private const uint ShareExclusive = 0x00000010;

	/// <summary><c>STGM_SHARE_DENY_WRITE</c>.</summary>
	private const uint ShareDenyWrite = 0x00000020;

	/// <summary><c>STGM_CREATE</c>.</summary>
	private const uint Create = 0x00001000;

	/// <summary><c>STGFMT_DOCFILE</c>: a compound file.</summary>
	private const uint Docfile = 5;

	/// <summary><c>STATFLAG_NONAME</c>: a stream's statistics without its name.</summary>
	private const int NoName = 1;

	/// <summary><c>STG_E_FILEALREADYEXISTS</c>, which <c>StgOpenStorageEx</c> returns for a file that isn't a compound file.</summary>
	private const int FileAlreadyExists = unchecked((int)0x80030050);

	/// <summary><c>STG_E_FILENOTFOUND</c>: the storage has no such stream.</summary>
	private const int StreamNotFound = unchecked((int)0x80030002);

	/// <summary>The IID of <c>IStorage</c>.</summary>
	private static readonly Guid StorageId = new("0000000B-0000-0000-C000-000000000046");

	/// <summary>
	/// Copies every stream and storage of a compound file, and its class, into a new compound file that Windows lays out:
	/// <c>IStorage::CopyTo</c> and <c>Commit</c>.
	/// </summary>
	/// <param name="source">The compound file.</param>
	/// <param name="destination">The new file, replaced if it exists.</param>
	/// <param name="sectorSize">512 for a version 3 file, 4,096 for a version 4 one.</param>
	public static void Copy(string source, string destination, uint sectorSize)
	{
		var from = Open(source);
		try
		{
			var to = CreateFile(destination, sectorSize);
			try
			{
				from.CopyTo(0, IntPtr.Zero, IntPtr.Zero, to);
				to.Commit(0);
			}
			finally
			{
				Marshal.ReleaseComObject(to);
			}
		}
		finally
		{
			Marshal.ReleaseComObject(from);
		}
	}

	/// <summary>
	/// Copies a compound file into a new one that Windows lays out, as <see cref="Copy"/> does, with one of its root's
	/// streams replaced.
	/// </summary>
	/// <param name="source">The compound file.</param>
	/// <param name="destination">The new file, replaced if it exists.</param>
	/// <param name="sectorSize">512 for a version 3 file, 4,096 for a version 4 one.</param>
	/// <param name="stream">The name of the root's stream to replace.</param>
	/// <param name="bytes">Its new bytes.</param>
	public static void CopyReplacing(string source, string destination, uint sectorSize, string stream, byte[] bytes)
	{
		var from = Open(source);
		try
		{
			var to = CreateFile(destination, sectorSize);
			try
			{
				from.CopyTo(0, IntPtr.Zero, IntPtr.Zero, to);
				to.OpenStream(stream, IntPtr.Zero, ReadWrite | ShareExclusive, 0, out var replaced);
				try
				{
					replaced.SetSize(bytes.Length);
					replaced.Seek(0, 0, IntPtr.Zero);
					replaced.Write(bytes, bytes.Length, IntPtr.Zero);
					replaced.Commit(0);
				}
				finally
				{
					Marshal.ReleaseComObject(replaced);
				}

				to.Commit(0);
			}
			finally
			{
				Marshal.ReleaseComObject(to);
			}
		}
		finally
		{
			Marshal.ReleaseComObject(from);
		}
	}

	/// <summary>Reads a stream of a compound file's root.</summary>
	/// <param name="file">The compound file.</param>
	/// <param name="stream">The stream's name.</param>
	/// <returns>Its bytes, or <see langword="null"/> when the file isn't a compound file or its root has no such stream.</returns>
	public static byte[]? ReadStream(string file, string stream)
	{
		var header = new byte[8];
		using (var input = File.OpenRead(file))
		{
			if (input.Read(header, 0, 8) != 8 || BitConverter.ToUInt64(header) != 0xE11AB1A1E011CFD0)
			{
				return null;
			}
		}

		var storage = Open(file);
		try
		{
			IStream opened;
			try
			{
				storage.OpenStream(stream, IntPtr.Zero, Read | ShareExclusive, 0, out opened);
			}
			catch (Exception e) when (e is FileNotFoundException || e.HResult == StreamNotFound)
			{
				return null;
			}

			try
			{
				opened.Stat(out var stat, NoName);
				var bytes = new byte[stat.cbSize];
				var read = Marshal.AllocHGlobal(sizeof(int));
				try
				{
					opened.Read(bytes, bytes.Length, read);
					if (Marshal.ReadInt32(read) != bytes.Length)
					{
						throw new InvalidOperationException($"{file}'s {stream} stream read short.");
					}
				}
				finally
				{
					Marshal.FreeHGlobal(read);
				}

				return bytes;
			}
			finally
			{
				Marshal.ReleaseComObject(opened);
			}
		}
		finally
		{
			Marshal.ReleaseComObject(storage);
		}
	}

	/// <summary>Opens a compound file's root storage to read.</summary>
	/// <param name="file">The file.</param>
	/// <returns>The storage.</returns>
	/// <exception cref="InvalidOperationException">Windows can't open it.</exception>
	private static IStorage Open(string file)
	{
		var iid = StorageId;
		var result = StgOpenStorageEx(Path.GetFullPath(file), Read | ShareDenyWrite, Docfile, 0, IntPtr.Zero, IntPtr.Zero, ref iid, out var storage);
		if (result != 0)
		{
			throw new InvalidOperationException(result == FileAlreadyExists ? $"{file} is not a compound file." : $"StgOpenStorageEx failed on {file}: 0x{result:X8}.");
		}

		return (IStorage)storage;
	}

	/// <summary>Creates a compound file, replacing any file there.</summary>
	/// <param name="file">The file.</param>
	/// <param name="sectorSize">512 for a version 3 file, 4,096 for a version 4 one.</param>
	/// <returns>Its root storage.</returns>
	/// <exception cref="InvalidOperationException">Windows can't create it.</exception>
	private static IStorage CreateFile(string file, uint sectorSize)
	{
		var iid = StorageId;
		var options = new StgOptions { Version = 1, Reserved = 0, SectorSize = sectorSize, TemplateFile = IntPtr.Zero };
		var result = StgCreateStorageEx(Path.GetFullPath(file), Create | ReadWrite | ShareExclusive, Docfile, 0, ref options, IntPtr.Zero, ref iid, out var storage);
		if (result != 0)
		{
			throw new InvalidOperationException($"StgCreateStorageEx failed on {file}: 0x{result:X8}.");
		}

		return (IStorage)storage;
	}

	/// <summary>Opens a storage object (ole32).</summary>
	/// <param name="name">The file.</param>
	/// <param name="mode">The <c>STGM</c> flags.</param>
	/// <param name="format">The <c>STGFMT</c>.</param>
	/// <param name="attributes">0.</param>
	/// <param name="options">Null.</param>
	/// <param name="reserved">Null.</param>
	/// <param name="iid">The interface wanted.</param>
	/// <param name="storage">The storage.</param>
	/// <returns>The HRESULT.</returns>
	[DllImport("ole32.dll", CharSet = CharSet.Unicode)]
	private static extern int StgOpenStorageEx(string name, uint mode, uint format, uint attributes, IntPtr options, IntPtr reserved, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object storage);

	/// <summary>Creates a storage object (ole32).</summary>
	/// <param name="name">The file.</param>
	/// <param name="mode">The <c>STGM</c> flags.</param>
	/// <param name="format">The <c>STGFMT</c>.</param>
	/// <param name="attributes">0.</param>
	/// <param name="options">The version and sector size.</param>
	/// <param name="securityDescriptor">Null.</param>
	/// <param name="iid">The interface wanted.</param>
	/// <param name="storage">The storage.</param>
	/// <returns>The HRESULT.</returns>
	[DllImport("ole32.dll", CharSet = CharSet.Unicode)]
	private static extern int StgCreateStorageEx(string name, uint mode, uint format, uint attributes, ref StgOptions options, IntPtr securityDescriptor, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object storage);

	/// <summary><c>STGOPTIONS</c>.</summary>
	[StructLayout(LayoutKind.Sequential)]
	private struct StgOptions
	{
		/// <summary><c>usVersion</c>: 1 allows the sector size.</summary>
		public ushort Version;

		/// <summary><c>reserved</c>.</summary>
		public ushort Reserved;

		/// <summary><c>ulSectorSize</c>: 512 or 4,096.</summary>
		public uint SectorSize;

		/// <summary><c>pwcsTemplateFile</c>: null.</summary>
		public IntPtr TemplateFile;
	}

	/// <summary><c>IStorage</c>, in its vtable's order; the methods not called take no parameters here.</summary>
	[ComImport]
	[Guid("0000000B-0000-0000-C000-000000000046")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	private interface IStorage
	{
		/// <summary>Not used.</summary>
		void CreateStream();

		/// <summary>Opens a stream of the storage.</summary>
		/// <param name="name">The stream's name.</param>
		/// <param name="reserved1">Null.</param>
		/// <param name="mode">The <c>STGM</c> flags, with <c>STGM_SHARE_EXCLUSIVE</c>.</param>
		/// <param name="reserved2">0.</param>
		/// <param name="stream">The stream.</param>
		void OpenStream([MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr reserved1, uint mode, uint reserved2, out IStream stream);

		/// <summary>Not used.</summary>
		void CreateStorage();

		/// <summary>Not used.</summary>
		void OpenStorage();

		/// <summary>Copies the whole storage into another.</summary>
		/// <param name="excludeCount">0.</param>
		/// <param name="exclude">Null.</param>
		/// <param name="snbExclude">Null.</param>
		/// <param name="destination">The destination storage.</param>
		void CopyTo(uint excludeCount, IntPtr exclude, IntPtr snbExclude, IStorage destination);

		/// <summary>Not used.</summary>
		void MoveElementTo();

		/// <summary>Commits the changes.</summary>
		/// <param name="flags">0.</param>
		void Commit(uint flags);
	}
}
