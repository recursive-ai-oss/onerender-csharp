using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Asking for one element's style lays out only when a query container above it could change the answer.</summary>
public class StyleFlushForElementTests
{
    private const string Html = "<!DOCTYPE html><html><head><style>body{font:10px/12px Liberation Sans}.ct{container-type:inline-size}#wrap{width:50px}#wrap.wide{width:300px}"
        + "@container (min-width:100px){.q{color:rgb(255, 0, 0)}}</style></head><body><p id=out class=q>one</p><div id=wrap><div class=ct><p id=in class=q>two</p></div></div></body></html>";

    [Fact]
    public void OnlyAnElementInAContainerLaysThePageOut()
    {
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        page.Flush();
        MutableNode outside = md.GetElementById("out"), inside = md.GetElementById("in"), wrap = md.GetElementById("wrap");
        // Held from before the edits: the property itself brings the page up to date.
        HtmlPage held = page.Page;
        string before = held.Fragments.Dump();

        wrap.SetAttribute("class", "wide");
        Assert.NotNull(ColorOf(page.FlushStylesFor(outside), md, outside));
        Assert.Equal(before, held.Fragments.Dump());

        // A second ask finds the same styles and still owes the layout to an element inside.
        Assert.Equal("rgb(255, 0, 0)", ColorOf(page.FlushStylesFor(inside), md, inside));
        Assert.NotEqual(before, held.Fragments.Dump());

        wrap.RemoveAttribute("class");
        page.FlushStylesFor(outside);
        Assert.NotEqual("rgb(255, 0, 0)", ColorOf(page.FlushStyles(), md, inside));
    }

    private static string? ColorOf(DocumentStyles styles, MutableDocument md, MutableNode element) =>
        styles.GetStyle(md.Snapshot().ToNode(element))?.GetComputedValue("color");
}
