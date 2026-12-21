using System.Globalization;
using System.Reflection;
using System.Text;

namespace CsvHelper.Tests;

/// <summary>
/// CsvHelper 33 binary signatures that libraries still call after an app upgrades to 34. Optional parameters
/// are part of the compiled signature, so the tests look the members up the way the runtime does.
/// </summary>
[CsvRecord]
public partial class CompatRow
{
	public string Name { get; set; } = "";
	public int Age { get; set; }
}

public class BinaryCompatTests
{
	private const string Sample = "Name,Age\r\nAda,36\r\n";


	[Fact]
	public void ReaderConstructorSignatureMatchesVersion33()
	{
		var ctor = typeof(CsvReader).GetConstructor([typeof(TextReader), typeof(CultureInfo), typeof(bool)]);
		Assert.NotNull(ctor);
		Assert.True(ctor!.GetParameters()[2].HasDefaultValue);
		Assert.Equal(false, ctor.GetParameters()[2].DefaultValue);
	}

	[Fact]
	public void WriterConstructorSignatureMatchesVersion33()
	{
		var ctor = typeof(CsvWriter).GetConstructor([typeof(TextWriter), typeof(CultureInfo), typeof(bool)]);
		Assert.NotNull(ctor);
		Assert.True(ctor!.GetParameters()[2].HasDefaultValue);
		Assert.Equal(false, ctor.GetParameters()[2].DefaultValue);
	}

	[Fact]
	public void ReaderConstructorReadsFieldsAndRecords()
	{
		using var csv = new CsvReader(new StringReader(Sample), CultureInfo.InvariantCulture);
		Assert.Same(CultureInfo.InvariantCulture, csv.Options.FormatProvider);
		Assert.Equal(',', csv.Options.Separator);

		Assert.Equal(["Name", "Age"], csv.HeaderRecord);
		Assert.True(csv.Read());
		Assert.Equal("Ada", csv.GetField(0));
		Assert.Equal("36", csv.GetField("Age"));
		Assert.Equal("36", csv.GetField("Age", 0));
		Assert.Equal(1, csv.GetFieldIndex("Age", 0, false));
		Assert.Equal(-1, csv.GetFieldIndex("Missing", 0, true));
		Assert.Null(csv.GetField("Missing"));
		Assert.Equal(36, csv.GetField<int>(1));
		Assert.Equal(36, csv.GetField<int>("Age"));
		Assert.True(csv.TryGetField<int>("Age", out var age));
		Assert.Equal(36, age);
		Assert.False(csv.TryGetField<int>("Missing", out _));
		Assert.False(csv.Read());
	}

	[Fact]
	public void ReaderConstructorGetRecordsReadsCsvRecordTypes()
	{
		using var csv = new CsvReader(new StringReader(Sample), CultureInfo.InvariantCulture);
		var rows = csv.GetRecords<CompatRow>().ToList();
		Assert.Single(rows);
		Assert.Equal("Ada", rows[0].Name);
		Assert.Equal(36, rows[0].Age);
	}

	[Fact]
	public void ReaderConstructorInvokedByReflectionReadsLikeACompiledVersion33Caller()
	{
		var ctor = typeof(CsvReader).GetConstructor([typeof(TextReader), typeof(CultureInfo), typeof(bool)])!;
		using var input = new StringReader(Sample);
		var csv = (CsvReader)ctor.Invoke([input, CultureInfo.InvariantCulture, false]);
		using (csv)
		{
			Assert.True(csv.Read());
			Assert.Equal("Ada", csv.GetField("Name"));
			Assert.False(csv.Read());
		}

		Assert.Throws<ObjectDisposedException>(() => input.Read());
	}

	[Fact]
	public void ReaderConstructorLeaveOpenKeepsTheTextReaderOpen()
	{
		using var input = new StringReader(Sample);
		using (var csv = new CsvReader(input, CultureInfo.InvariantCulture, leaveOpen: true))
		{
			Assert.True(csv.Read());
		}

		Assert.Equal(-1, input.Read());
	}

	[Fact]
	public void ReaderConstructorUsesTheCultureListSeparator()
	{
		var culture = (CultureInfo)CultureInfo.GetCultureInfo("de-DE").Clone();
		Assert.Equal(";", culture.TextInfo.ListSeparator);

		using var csv = new CsvReader(new StringReader("Name;Age\r\nAda;36\r\n"), culture);
		Assert.Equal(';', csv.Options.Separator);
		Assert.Same(culture, csv.Options.FormatProvider);
		Assert.True(csv.Read());
		Assert.Equal("Ada", csv.GetField("Name"));
		Assert.Equal(36, csv.GetField<int>("Age"));
		Assert.False(csv.Read());
	}

	[Fact]
	public void ReaderConstructorRejectsNullArguments()
	{
		Assert.Throws<ArgumentNullException>(() => new CsvReader(null!, CultureInfo.InvariantCulture));
		Assert.Throws<ArgumentNullException>(() => new CsvReader(new StringReader(Sample), null!));
	}

	[Fact]
	public void ReaderConstructorDoesNotHideCreate()
	{
		using var csv = CsvReader.Create(new StringReader(Sample));
		Assert.True(csv.Read());
		Assert.Equal("Ada", csv.GetString(0));
		Assert.Equal(0, csv.GetFieldIndex("Name"));
	}

	[Fact]
	public void WriterConstructorWritesFieldsAndNextRecord()
	{
		var output = new StringWriter();
		using (var csv = new CsvWriter(output, CultureInfo.InvariantCulture, leaveOpen: true))
		{
			Assert.Same(CultureInfo.InvariantCulture, csv.Options.FormatProvider);
			Assert.Equal(',', csv.Options.Separator);
			csv.WriteField("Name");
			csv.WriteField("Note");
			csv.NextRecord();
			csv.WriteField("Ada");
			csv.WriteField("a,b", shouldQuote: true);
			csv.NextRecord();
		}

		Assert.Equal("Name,Note\r\nAda,\"a,b\"\r\n", output.ToString());
		output.Write("still open");
	}

	[Fact]
	public async Task WriterConstructorNextRecordAsyncWritesTheRecord()
	{
		var output = new StringWriter();
		await using (var csv = new CsvWriter(output, CultureInfo.InvariantCulture, leaveOpen: true))
		{
			csv.WriteField("Name");
			await csv.NextRecordAsync();
			csv.WriteField("Ada");
			await csv.NextRecordAsync();
		}

		Assert.Equal("Name\r\nAda\r\n", output.ToString());
	}

	[Fact]
	public void WriterConstructorInvokedByReflectionWritesLikeACompiledVersion33Caller()
	{
		var ctor = typeof(CsvWriter).GetConstructor([typeof(TextWriter), typeof(CultureInfo), typeof(bool)])!;
		var output = new StringWriter();
		var csv = (CsvWriter)ctor.Invoke([output, CultureInfo.InvariantCulture, false]);
		using (csv)
		{
			csv.WriteField("Name");
			csv.NextRecord();
			csv.WriteField("Ada");
			csv.NextRecord();
		}

		Assert.Equal("Name\r\nAda\r\n", output.ToString());
		Assert.Throws<ObjectDisposedException>(() => output.Write("closed"));
	}

	[Fact]
	public void WriterConstructorUsesTheCultureListSeparator()
	{
		var culture = (CultureInfo)CultureInfo.GetCultureInfo("de-DE").Clone();
		var output = new StringWriter();
		using (var csv = new CsvWriter(output, culture, leaveOpen: true))
		{
			Assert.Equal(';', csv.Options.Separator);
			csv.WriteField("Name");
			csv.WriteField("Age");
			csv.NextRecord();
		}

		Assert.Equal("Name;Age\r\n", output.ToString());
	}

	[Fact]
	public void WriterConstructorRejectsNullArguments()
	{
		Assert.Throws<ArgumentNullException>(() => new CsvWriter(null!, CultureInfo.InvariantCulture));
		Assert.Throws<ArgumentNullException>(() => new CsvWriter(new StringWriter(), null!));
	}

	[Fact]
	public void WriterConstructorDoesNotHideCreate()
	{
		var stream = new MemoryStream();
		using (var csv = CsvWriter.Create(stream, leaveOpen: true))
		{
			csv.WriteField("Name");
			csv.EndRecord();
		}

		Assert.Equal("Name\r\n", Encoding.UTF8.GetString(stream.ToArray()));
	}

	[Fact]
	public void GetFieldIndexVersion33SignatureDoesNotClashWithCurrentOverloads()
	{
		var version33 = typeof(CsvReader).GetMethod(nameof(CsvReader.GetFieldIndex), [typeof(string), typeof(int), typeof(bool)]);
		var byName = typeof(CsvReader).GetMethod(nameof(CsvReader.GetFieldIndex), [typeof(string)]);
		var byNameIndex = typeof(CsvReader).GetMethod(nameof(CsvReader.GetFieldIndex), [typeof(string), typeof(int)]);
		Assert.NotNull(version33);
		Assert.NotNull(byName);
		Assert.NotNull(byNameIndex);
		Assert.False(version33!.GetParameters()[1].HasDefaultValue);
		Assert.False(version33.GetParameters()[2].HasDefaultValue);
	}

	[Fact]
	public void Version33MemberSignaturesArePresent()
	{
		Assert.Contains(typeof(CsvReader).GetMethods(), m => IsGetField(m, typeof(int)));
		Assert.Contains(typeof(CsvReader).GetMethods(), m => IsGetField(m, typeof(string)));
		Assert.Contains(typeof(CsvReader).GetMethods(), m => IsGetField(m, typeof(string), typeof(int)));
		Assert.NotNull(typeof(CsvReader).GetProperty(nameof(CsvReader.HeaderRecord)));
		Assert.NotNull(typeof(CsvWriter).GetMethod(nameof(CsvWriter.NextRecord), Type.EmptyTypes));
		Assert.NotNull(typeof(CsvWriter).GetMethod(nameof(CsvWriter.WriteField), [typeof(string), typeof(bool)]));
		Assert.Equal(typeof(Task), typeof(CsvWriter).GetMethod(nameof(CsvWriter.NextRecordAsync), Type.EmptyTypes)!.ReturnType);
	}

	private static bool IsGetField(MethodInfo method, params Type[] parameterTypes)
	{
		if (method.IsGenericMethod || method.Name != nameof(CsvReader.GetField)) return false;
		var parameters = method.GetParameters();
		if (parameters.Length != parameterTypes.Length) return false;
		for (var i = 0; i < parameters.Length; i++)
		{
			if (parameters[i].ParameterType != parameterTypes[i]) return false;
		}

		return true;
	}
}
