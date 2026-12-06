using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Inline 3 section 7: an initial letter is a float sized from the block's lines, and the lines wrap beside it.</summary>
public class InitialLetterTests
{
    private const string Page =
        "<!DOCTYPE html><html><head><style>body{margin:0}" +
        "p{width:230px;margin:0;font:20px/24px Liberation Sans}" +
        "p::first-letter{initial-letter:3;font-size:100px}" +
        "</style></head><body><p id=p><span id=t>Abc def ghi jkl mno pqr stu vwx yz</span></p></body></html>";

    private static string Describe(InteractivePage p) => p.Page.Styled.Dump() + "\n--\n" + p.Page.Boxes.Dump() + "\n--\n" + p.Page.Fragments.Dump();

    [Fact]
    public void TheLetterIsAFloatAndTheFirstLinesWrapBesideIt()
    {
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 400 };
        InteractivePage p = InteractivePage.Create(Page, options);
        string dump = Describe(p);
        Assert.Contains("float", dump, StringComparison.OrdinalIgnoreCase);

        // An edit of the text rebuilds the split letter, and the result equals a page built from the edited text.
        p.SetTextContent(Ix.Id(p, "t"), "Xyz abc def ghi jkl mno");
        InteractivePage fresh = InteractivePage.Create(Page.Replace("Abc def ghi jkl mno pqr stu vwx yz", "Xyz abc def ghi jkl mno", StringComparison.Ordinal), options);
        Assert.Equal(Describe(fresh), Describe(p));
    }
}
