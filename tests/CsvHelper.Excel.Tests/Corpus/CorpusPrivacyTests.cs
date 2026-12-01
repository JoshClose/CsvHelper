using System.Text;
using CsvHelper.Excel.Corpus;
using CsvHelper.Excel.Tests.Compound;

namespace CsvHelper.Excel.Tests.Corpus;

/// <summary>
/// The corpus tool's privacy check, as K1's review asked of it (<c>PrivacyScan.cs</c>, <c>ProfileMaskingWriter.cs</c> and
/// <c>ScratchFolder.cs</c>, which this project links), on texts the tests make with a dummy name, never a real one: a name
/// across a compound file's sectors that aren't adjacent, in Windows-1252, behind XML character references and JSON
/// escapes, and a company; no save without an Office user name; the output's profile folder masked; and the scratch folder
/// gone, Excel's staging inside it, whatever happens between a save and its copy.
/// </summary>
public class CorpusPrivacyTests
{
	/// <summary>The dummy name the tests look for.</summary>
	private const string DummyName = "Dummy Person";

	/// <summary>A dummy profile folder for the masking writer.</summary>
	private const string Profile = @"C:\Users\Dummy";

	[Fact]
	public void FindsANameAcrossSectorsThatArentAdjacent()
	{
		// POI's layout puts a FAT sector every 128, which a stream of 70 KB runs across: the name goes over that gap.
		var layout = () => new TestCompoundFile { Fat = TestCompoundFile.FatPlacement.Every128 };
		var size = 70_000;
		var runs = CompoundExtents.Of(layout().Add("Data", new byte[size]).ToArray(), "Data");
		var gap = 0;
		var run = 0;
		while (runs[run].Offset + runs[run].Length == runs[run + 1].Offset)
		{
			gap += runs[run].Length;
			run++;
		}

		gap += runs[run].Length;
		var data = new byte[size];
		Encoding.ASCII.GetBytes(DummyName).CopyTo(data, gap - 5);
		var file = layout().Add("Data", data).ToArray();

		Assert.Null(PrivacyScan.Find(file, [DummyName]));
		Assert.Contains(PrivacyScan.Contents(file), p => p.Part == "stream Data" && PrivacyScan.Find(p.Bytes, [DummyName]) == PrivacyScan.NameFound);
	}

	[Fact]
	public void ReadsEveryStreamOfACompoundFile()
	{
		// A storage's stream and a stream in the mini stream, each as the library reads it.
		var file = new TestCompoundFile().Add("Big", Compounds.Pattern(9000, 1)).Add("Small", Compounds.Pattern(100, 2)).Add("Store/Inner", Compounds.Pattern(300, 3)).ToArray();
		var streams = CompoundExtents.Streams(file).ToDictionary(s => s.Name, s => s.Bytes);

		Assert.Equal(["Big", "Inner", "Small"], streams.Keys.OrderBy(k => k, StringComparer.Ordinal));
		Assert.Equal(Compounds.Pattern(9000, 1), streams["Big"]);
		Assert.Equal(Compounds.Pattern(100, 2), streams["Small"]);
		Assert.Equal(Compounds.Pattern(300, 3), streams["Inner"]);
	}

	[Fact]
	public void FindsANameInWindows1252()
	{
		// The capital S with caron (0x8A in Windows-1252) is a control character in Latin-1.
		var name = (char)0x160 + "arka " + DummyName;
		byte[] bytes = [.. Encoding.ASCII.GetBytes("x "), 0x8A, .. Encoding.ASCII.GetBytes("arka " + DummyName + " x")];

		Assert.Equal(PrivacyScan.NameFound, PrivacyScan.Find(bytes, [name]));
	}

	[Theory]
	[InlineData("D&#117;mmy Person")]
	[InlineData("&#x44;ummy Person")]
	[InlineData("<v>\\u0044ummy Person</v>")]
	[InlineData("{\"a\": \"Dumm\\u0079 Person\"}")]
	public void FindsANameBehindEscapes(string text)
	{
		Assert.Equal(PrivacyScan.NameFound, PrivacyScan.Find(Encoding.UTF8.GetBytes(text), [DummyName]));
	}

	[Theory]
	[InlineData("Dummy &amp; Co", "Dummy & Co")]
	[InlineData("&lt;Dummy&gt; &quot;Co&apos;", "<Dummy> \"Co'")]
	[InlineData("plain", "plain")]
	public void UndoesEscapes(string text, string unescaped) => Assert.Equal(unescaped, PrivacyScan.Unescape(text));

	[Fact]
	public void UndoesASupplementaryCharactersReferenceButNotASurrogates()
	{
		Assert.Equal(char.ConvertFromUtf32(0x1F600) + " and &#xD800;", PrivacyScan.Unescape("&#128512; and &#xD800;"));
	}

	[Fact]
	public void FindsACompanyAndNothingElse()
	{
		var needles = PrivacyScan.Needles(["ab", null, " Dummy Company ", "dummy company", DummyName]);

		Assert.Equal(["Dummy Company", DummyName], needles);
		Assert.Equal(PrivacyScan.NameFound, PrivacyScan.Find(Encoding.Unicode.GetBytes("by Dummy Company Ltd"), needles));
		Assert.Null(PrivacyScan.Find(Encoding.UTF8.GetBytes("nothing here, and someone@example.com"), needles));
		Assert.StartsWith("an email address", PrivacyScan.Find(Encoding.UTF8.GetBytes("someone" + (char)0x40 + "corp-dummy.co"), needles));
	}

	[Fact]
	public void SavesNothingWithoutAnOfficeName()
	{
		Assert.Throws<InvalidOperationException>(() => PrivacyScan.RequireOfficeName([]));
		Assert.Throws<InvalidOperationException>(() => PrivacyScan.RequireOfficeName([" "]));
		PrivacyScan.RequireOfficeName([DummyName]);
	}

	[Fact]
	public void MasksTheProfileFolderInEveryLine()
	{
		var text = new StringWriter();
		var writer = new ProfileMaskingWriter(text, Profile);

		// A path in pieces, the other separator, another case, a longer folder of another user, and a line left open.
		writer.Write(@"  C:\Us");
		writer.Write(@"ers\Dummy\AppData\x.xls" + "\n");
		writer.WriteLine("at c:/users/dummy/p10k/Program.cs:line 9");
		writer.WriteLine(@"C:\Users\Dummy2\y.xls and C:\Users\Dummy");
		writer.Write(@"C:\Users\Dummy\z");
		Assert.DoesNotContain("z", text.ToString());
		writer.Flush();

		Assert.Equal(
			@"  %USERPROFILE%\AppData\x.xls" + "\n" + "at %USERPROFILE%/p10k/Program.cs:line 9" + writer.NewLine + @"C:\Users\Dummy2\y.xls and %USERPROFILE%" + writer.NewLine + @"%USERPROFILE%\z",
			text.ToString());
	}

	[Fact]
	public void LeavesNothingWhenASaveFailsBeforeItsCopy()
	{
		// Excel's save in the staging folder, then a failure before the copy: the folder goes, the save with it.
		ScratchFolder? kept = null;
		Action save = () =>
		{
			using var scratch = new ScratchFolder();
			kept = scratch;
			Assert.StartsWith(scratch.Root + Path.DirectorySeparatorChar, scratch.Staging);
			File.WriteAllBytes(Path.Combine(scratch.Staging, "excel-modify.xls"), Encoding.ASCII.GetBytes(DummyName));
			File.WriteAllBytes(scratch.PathOf("unedited-plaintext.xls"), Encoding.ASCII.GetBytes(DummyName));

			throw new InvalidOperationException("Excel had gone before the copy.");
		};

		var e = Assert.Throws<InvalidOperationException>(save);
		Assert.Equal("Excel had gone before the copy.", e.Message);
		Assert.False(Directory.Exists(kept!.Root));
		kept.Dispose();
	}
}
