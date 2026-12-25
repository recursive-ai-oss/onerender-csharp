using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Style sheets that arrive on a page and bring counter styles and counting are followed without building the page again.</summary>
public class ArrivingSheetTests
{
    private const string Html = "<!DOCTYPE html><html lang=en><head><style>body{margin:0;font:14px Liberation Sans}</style></head><body>" +
        "<h2>One</h2><ol id=o><li>a</li><li>b</li></ol><ul id=u><li>c</li></ul><h2>Two</h2><p class=n>text</p><h2>Three</h2><div class=d>plain</div></body></html>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 500 };

    [Theory]
    [InlineData("@counter-style unused{system:cyclic;symbols:'x';}", "@counter-style other{system:cyclic;symbols:'y'}")]
    [InlineData("@counter-style star{system:cyclic;symbols:'*'} .absent{list-style-type:star}", "#o{list-style-type:star}")]
    [InlineData("body{counter-reset:s} h2{counter-increment:s} h2::before{content:counter(s) '. '}", "p{counter-increment:s} p::after{content:' ' counter(s,upper-roman)}")]
    [InlineData(".absent{display:list-item}", ".absent2{counter-increment:x}")]
    [InlineData(".x::after{content:'list-item'}", "ol{counter-reset:list-item 4}")]
    [InlineData("@counter-style pip{system:cyclic;symbols:'o'} ul{list-style:pip}", ".d::before{content:counter(z,pip)}")]
    public void TheyAreFollowedInPlace(string first, string second)
    {
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        HtmlPage page = p.Page;
        MutableNode head = md.Root.QuerySelector("head");
        var added = new List<MutableNode>();
        foreach (string css in new[] { first, second })
        {
            MutableNode style = md.CreateElement("style");
            style.AppendChild(md.CreateTextNode(css));
            head.AppendChild(style);
            added.Add(style);
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, css, Options());
            Assert.True(ReferenceEquals(page, p.Page), css + ": " + p.LastMutationRebuildReason);
        }

        md.Root.QuerySelector("#o").AppendChild(md.CreateElement("li"));
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "new item", Options());

        // Taking the sheets away again may build the page again, and gives what a build gives.
        foreach (MutableNode style in added)
        {
            style.Remove();
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, "removed", Options());
        }
    }

    [Theory]
    [InlineData("#o{list-style-type:star}", "@counter-style star{system:cyclic;symbols:'*'}")]
    [InlineData(".n::before{content:counter(q,star)}", "@counter-style star{system:cyclic;symbols:'*'}")]
    [InlineData("#o{list-style-type:star} @counter-style star{system:extends dot} @counter-style dot{system:cyclic;symbols:'.'}", "@counter-style dot{system:cyclic;symbols:'+'}")]
    [InlineData("p{color:red}", "@counter-style lower-alpha{system:cyclic;symbols:'*'}")]
    public void ACounterStyleInUseShows(string first, string second)
    {
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode head = md.Root.QuerySelector("head");
        foreach (string css in new[] { first, second })
        {
            MutableNode style = md.CreateElement("style");
            style.AppendChild(md.CreateTextNode(css));
            head.AppendChild(style);
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, css, Options());
        }
    }
}
