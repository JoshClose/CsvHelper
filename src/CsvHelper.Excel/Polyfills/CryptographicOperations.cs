#if NETSTANDARD2_0 || NETFRAMEWORK
// .NET's CryptographicOperations, which .NET Standard 2.1 and .NET have, for the .NET Standard 2.0 and .NET Framework
// builds: so that the crypto's call sites are the same on every target.
using System.Runtime.CompilerServices;

namespace System.Security.Cryptography
{
	/// <summary>Comparisons and clearing that the compiler and the JIT can't shorten; stands in for the .NET class.</summary>
	internal static class CryptographicOperations
	{
		/// <summary>Whether two spans hold the same bytes, in a time that depends on their length alone, not their contents.</summary>
		/// <param name="left">The first span.</param>
		/// <param name="right">The second span.</param>
		/// <returns>Whether they are the same length and hold the same bytes.</returns>
		[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
		public static bool FixedTimeEquals(ReadOnlySpan<byte> left, ReadOnlySpan<byte> right)
		{
			if (left.Length != right.Length)
			{
				return false;
			}

			var difference = 0;
			for (var i = 0; i < left.Length; i++)
			{
				difference |= left[i] ^ right[i];
			}

			return difference == 0;
		}

		/// <summary>Clears bytes, in a way the compiler and the JIT don't remove when the bytes aren't read again.</summary>
		/// <param name="buffer">The bytes.</param>
		[MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.NoOptimization)]
		public static void ZeroMemory(Span<byte> buffer) => buffer.Clear();
	}
}
#endif
