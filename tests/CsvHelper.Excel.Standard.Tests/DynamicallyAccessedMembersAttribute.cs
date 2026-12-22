namespace System.Diagnostics.CodeAnalysis;

/// <summary>
/// The attribute CsvHelper.Excel.Tests' sources put on the type parameters of the writers' helpers. On net10.0 this project
/// sees two: .NET's, and the stand-in the netstandard2.1 build of CsvHelper.Excel declares for itself, visible here through
/// <c>InternalsVisibleTo</c>, which make the name ambiguous. A type in source wins over imported ones (warning CS0436, not
/// shown), so the sources build with this one. It does nothing: this assembly isn't trimmed.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Field | AttributeTargets.GenericParameter | AttributeTargets.Interface | AttributeTargets.Method | AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.ReturnValue | AttributeTargets.Struct, Inherited = false)]
internal sealed class DynamicallyAccessedMembersAttribute : Attribute
{
	/// <summary>Creates the attribute.</summary>
	/// <param name="memberTypes">
	/// The members reflection uses: <c>MemberFormats.Members</c>, which in the netstandard2.1 build is a value of the
	/// library's stand-in enum, not of .NET's.
	/// </param>
	public DynamicallyAccessedMembersAttribute(object memberTypes)
	{
		MemberTypes = memberTypes;
	}

	/// <summary>The members reflection uses, as given.</summary>
	public object MemberTypes { get; }
}
