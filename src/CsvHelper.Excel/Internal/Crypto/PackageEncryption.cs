using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace CsvHelper.Excel;

/// <summary>
/// The encryption of a password-protected workbook's package, as its <c>EncryptionInfo</c> stream gives it, read and
/// checked before any hashing: agile encryption (<see cref="AgileEncryption"/>) or standard encryption
/// (<see cref="StandardEncryption"/>). It tries passwords and checks the package's integrity, if it has one.
/// </summary>
internal abstract class PackageEncryption
{
	/// <summary>Whether the encryption is agile, whose segments are numbered in 32 bits and whose package has an integrity check.</summary>
	public abstract bool IsAgile { get; }

	/// <summary>
	/// Tries a password: hashes it with the encryption's salt and spin, on the caller's thread, and checks the verifier.
	/// </summary>
	/// <param name="password">The password, used whole.</param>
	/// <param name="cancellationToken">Cancels the spin, checked every 1,024 iterations.</param>
	/// <returns>The package's secret key when the password verifies, which the caller disposes; else <see langword="null"/>.</returns>
	/// <exception cref="System.OperationCanceledException">The spin is canceled.</exception>
	/// <exception cref="System.NotSupportedException">The system's cryptography policy or the platform refuses an algorithm.</exception>
	/// <exception cref="InvalidDataException">A decryption failed in the platform, which it never should.</exception>
	public abstract PackageKey? TryUnlock(string password, CancellationToken cancellationToken);

	/// <summary>Checks the package's integrity, when the encryption has an integrity check; standard encryption has none.</summary>
	/// <param name="key">The package's secret key.</param>
	/// <param name="package">The <c>EncryptedPackage</c> stream, read from its start: its size and its ciphertext.</param>
	/// <param name="async">Whether to read asynchronously.</param>
	/// <param name="cancellationToken">Cancels an asynchronous read.</param>
	/// <returns>A task that completes when the package is checked.</returns>
	/// <exception cref="InvalidDataException">The package fails its integrity check, or the compound file is damaged.</exception>
	public virtual ValueTask CheckIntegrityAsync(PackageKey key, Stream package, bool async, CancellationToken cancellationToken) => default;
}
