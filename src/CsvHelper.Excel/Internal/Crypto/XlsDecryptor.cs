using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;

namespace CsvHelper.Excel;

/// <summary>
/// The decryptor of an encrypted <c>.xls</c>'s <c>Workbook</c> stream, unlocked by its password
/// (<see cref="XlsEncryption.Unlock"/>): RC4 keyed again for each 1,024-byte block of the stream, by the block of each
/// byte's offset, and XORed into record bodies only ([MS-XLS] 2.2.10), as Excel's, LibreOffice's and POI's files were
/// verified (Phase 10's decision 18).
/// </summary>
/// <remarks>
/// <para>
/// <b>The key stream</b> runs over every byte of the stream, record headers and clear records included: a body byte at
/// offset <c>n</c> takes byte <c>n % 1024</c> of block <c>n / 1024</c>'s key stream. So a body decrypts alone, by its
/// offset, whatever the reader skipped or sought before it. One block's key stream is held, 1,024 bytes, and made again
/// when a body reaches another block: a block's key (one hash) and RC4's key schedule, then 1,024 bytes of its stream. A
/// reader that goes back to an earlier block pays that again.
/// </para>
/// <para>
/// <b>What stays clear</b> (2.2.10): the bodies of <c>BOF</c>, <c>FilePass</c>, <c>UsrExcl</c>, <c>FileLock</c>,
/// <c>InterfaceHdr</c>, <c>RRDInfo</c> and <c>RRDHead</c>, and the first 4 bytes of <c>BoundSheet8</c>, its sheet's offset
/// (<c>lbPlyPos</c>). Record headers are never encrypted, so the reader finds records before it decrypts them. A body is
/// given whole, one physical record's, before any <c>Continue</c> is joined to it: <c>lbPlyPos</c> is counted from the
/// body's start, and each <c>Continue</c> is a record of its own, decrypted by its own offset.
/// </para>
/// <para>
/// <b>Its state.</b> It isn't safe for two threads at once: a workbook's readers are used in turn, as its stream is. It
/// holds the base of the keys (5 or 20 bytes, never the password) and the held block, and clears them when it is disposed.
/// </para>
/// </remarks>
internal sealed class XlsDecryptor : IBiff8Decryptor, IDisposable
{
	/// <summary>The bytes of a block, each keyed again.</summary>
	public const int BlockSize = 1024;

	/// <summary>The type of <c>BoundSheet8</c>, whose first 4 bytes stay clear.</summary>
	private const ushort BoundSheetType = 0x0085;

	/// <summary>The bytes of <c>BoundSheet8</c>'s <c>lbPlyPos</c>.</summary>
	private const int SheetOffsetSize = 4;

	/// <summary>The offset past the last block a 4-byte block number counts: 2^32 blocks of 1,024 bytes.</summary>
	private const long EndOffset = (uint.MaxValue + 1L) * BlockSize;

	private readonly PasswordHash hash;
	private readonly byte[] keyBase;
	private readonly int keyBytes;
	private readonly byte[] key;
	private readonly byte[] keyStream = new byte[BlockSize];
	private Rc4? rc4;
	private long heldBlock = -1;
	private bool disposed;

	/// <summary>Creates the decryptor from the base of its keys.</summary>
	/// <param name="algorithm">The hash of the keys: MD5 (binary RC4) or SHA-1 (RC4 CryptoAPI).</param>
	/// <param name="keyBase">The base: binary RC4's 5 bytes, or RC4 CryptoAPI's <c>H0</c>, 20. It is copied.</param>
	/// <param name="keyBytes">
	/// The bytes of each block's hash taken for its key: 16 for MD5, 5 to 16 for SHA-1. Its one caller,
	/// <see cref="XlsEncryption.TryUnlock"/>, passes sizes it checked; they aren't checked again here.
	/// </param>
	/// <param name="rc4KeyBytes">
	/// The bytes of the RC4 key, the hash's bytes then zeros: 16 for a 40-bit key, else <paramref name="keyBytes"/>; never
	/// fewer than <paramref name="keyBytes"/>, nor more than 16.
	/// </param>
	/// <exception cref="NotSupportedException">The system's cryptography policy or the platform refuses the algorithm.</exception>
	public XlsDecryptor(HashAlgorithmName algorithm, ReadOnlySpan<byte> keyBase, int keyBytes, int rc4KeyBytes)
	{
		Debug.Assert(keyBytes is >= 5 and <= 16 && rc4KeyBytes >= keyBytes && rc4KeyBytes <= 16, "The key's sizes are checked by XlsEncryption.");
		hash = new PasswordHash(algorithm);
		this.keyBase = keyBase.ToArray();
		this.keyBytes = keyBytes;
		key = new byte[rc4KeyBytes];
	}

	/// <summary>
	/// Whether a record's body stays clear ([MS-XLS] 2.2.10): <c>BOF</c>, <c>FilePass</c>, <c>UsrExcl</c>,
	/// <c>FileLock</c>, <c>InterfaceHdr</c>, <c>RRDInfo</c> and <c>RRDHead</c>. <c>BoundSheet8</c>'s first 4 bytes stay
	/// clear too, its others not.
	/// </summary>
	/// <param name="type">The record's type.</param>
	/// <returns>Whether its body is never encrypted.</returns>
	public static bool IsClear(ushort type) => type is 0x0809 or 0x002F or 0x0194 or 0x0195 or 0x00E1 or 0x0196 or 0x0138;

	/// <summary>
	/// Decrypts one record's body in place, by its offset in the <c>Workbook</c> stream; a clear record, or
	/// <c>BoundSheet8</c>'s sheet offset, is left as it is.
	/// </summary>
	/// <param name="type">The record's type.</param>
	/// <param name="bodyOffset">The offset of the body's first byte in the <c>Workbook</c> stream.</param>
	/// <param name="body">The record's body, decrypted in place.</param>
	/// <exception cref="ArgumentOutOfRangeException"><paramref name="bodyOffset"/> is negative, or the body passes the 2^32 blocks a block's number counts.</exception>
	/// <exception cref="ObjectDisposedException">The decryptor is disposed.</exception>
	public void Decrypt(ushort type, long bodyOffset, Span<byte> body)
	{
		if (disposed)
		{
			throw new ObjectDisposedException("ExcelWorkbook", "The workbook is disposed.");
		}

		if (bodyOffset < 0 || bodyOffset > EndOffset - body.Length)
		{
			throw new ArgumentOutOfRangeException(
				nameof(bodyOffset), bodyOffset, $"A body's offset is 0 or more, and its end at most {EndOffset}, the end of the last block a block's number counts.");
		}

		if (IsClear(type))
		{
			return;
		}

		var skip = type == BoundSheetType ? Math.Min(SheetOffsetSize, body.Length) : 0;
		var offset = bodyOffset + skip;
		var rest = body.Slice(skip);
		while (!rest.IsEmpty)
		{
			Load(offset / BlockSize);
			var at = (int)(offset % BlockSize);
			var count = Math.Min(rest.Length, BlockSize - at);
			var stream = keyStream.AsSpan(at, count);
			for (var i = 0; i < count; i++)
			{
				rest[i] ^= stream[i];
			}

			rest = rest.Slice(count);
			offset += count;
		}
	}

	/// <summary>
	/// Whether the password that made the keys verifies: one RC4 stream of block 0's key over the encrypted verifier and
	/// then its encrypted hash, and the verifier's hash, compared in fixed time.
	/// </summary>
	/// <param name="encryptedVerifier">The encrypted verifier, 16 bytes.</param>
	/// <param name="encryptedVerifierHash">The encrypted verifier's hash: the hash's size, 16 (MD5) or 20 (SHA-1).</param>
	/// <returns>Whether it verifies.</returns>
	/// <exception cref="ArgumentException">The hash isn't the hash's size.</exception>
	/// <exception cref="ObjectDisposedException">The decryptor is disposed.</exception>
	public bool Verifies(ReadOnlySpan<byte> encryptedVerifier, ReadOnlySpan<byte> encryptedVerifierHash)
	{
		if (disposed)
		{
			throw new ObjectDisposedException("ExcelWorkbook", "The workbook is disposed.");
		}

		var size = hash.HashSize;
		if (encryptedVerifierHash.Length != size)
		{
			throw new ArgumentException($"The verifier's hash is {encryptedVerifierHash.Length} bytes, not the hash's {size}.", nameof(encryptedVerifierHash));
		}

		Span<byte> verifier = stackalloc byte[16];
		Span<byte> stored = stackalloc byte[PasswordHash.MaxHashSize];
		Span<byte> expected = stackalloc byte[PasswordHash.MaxHashSize];
		try
		{
			// One stream: the verifier's bytes, then its hash's, from block 0's key.
			var stream = Key(0);
			encryptedVerifier.Slice(0, verifier.Length).CopyTo(verifier);
			stream.Apply(verifier);
			encryptedVerifierHash.CopyTo(stored);
			stream.Apply(stored.Slice(0, size));
			hash.Hash(verifier, default, expected);

			return CryptographicOperations.FixedTimeEquals(expected.Slice(0, size), stored.Slice(0, size));
		}
		finally
		{
			CryptographicOperations.ZeroMemory(verifier);
			CryptographicOperations.ZeroMemory(stored);
			CryptographicOperations.ZeroMemory(expected);
		}
	}

	/// <summary>Clears the keys and the held block, and disposes the hash.</summary>
	public void Dispose()
	{
		if (disposed)
		{
			return;
		}

		disposed = true;
		CryptographicOperations.ZeroMemory(keyBase);
		CryptographicOperations.ZeroMemory(key);
		CryptographicOperations.ZeroMemory(keyStream);
		heldBlock = -1;
		rc4?.Dispose();
		hash.Dispose();
	}

	/// <summary>Holds a block's key stream, unless it is held already.</summary>
	/// <param name="block">The block's number.</param>
	private void Load(long block)
	{
		if (block == heldBlock)
		{
			return;
		}

		heldBlock = -1;
		var stream = Key((uint)block);
		Array.Clear(keyStream, 0, keyStream.Length);
		stream.Apply(keyStream);
		heldBlock = block;
	}

	/// <summary>
	/// Keys RC4 for a block, at the block's start: the hash of the base and the block's number, 4 bytes little endian, cut
	/// to the key's bytes, zeros after them to the RC4 key's.
	/// </summary>
	/// <param name="block">The block's number.</param>
	/// <returns>RC4, keyed.</returns>
	private Rc4 Key(uint block)
	{
		Span<byte> number = stackalloc byte[4];
		Span<byte> full = stackalloc byte[PasswordHash.MaxHashSize];
		try
		{
			BinaryPrimitives.WriteUInt32LittleEndian(number, block);
			hash.Hash(keyBase, number, full);
			full.Slice(0, keyBytes).CopyTo(key);
			Array.Clear(key, keyBytes, key.Length - keyBytes);
			if (rc4 is null)
			{
				rc4 = new Rc4(key);
			}
			else
			{
				rc4.Reset(key);
			}

			return rc4;
		}
		finally
		{
			CryptographicOperations.ZeroMemory(full);
			CryptographicOperations.ZeroMemory(key);
		}
	}
}
