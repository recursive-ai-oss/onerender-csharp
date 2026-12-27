using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Casing follows the language (CSS Text 3 section 2.1), so a changed lang attribute cases the text again.</summary>
public class LanguageChangeTests
{
    private const string Head = "<!DOCTYPE html><style>.t{text-transform:uppercase;font-size:40px}</style>";

    [Theory]
    [InlineData("<div class=t lang=lt><span id=s>i\u0307\u0303 \u0128</span></div>", "<div class=t lang=lt><span id=s lang=my>i\u0307\u0303 \u0128</span></div>", "my")]
    [InlineData("<div class=t id=s lang=en>i i</div>", "<div class=t id=s lang=tr>i i</div>", "tr")]
    [InlineData("<div class=t id=s lang=en><span>i i</span></div>", "<div class=t id=s lang=tr><span>i i</span></div>", "tr")]
    public void ASetLanguagePaintsAsAFreshPageDoes(string before, string after, string language)
    {
        MutableDocument document = MutableDocument.Parse(Head + before);
        InteractivePage live = InteractivePage.Create(document, Options());
        var list = new RetainedDisplayList();
        var painter = new Painter();
        var paint = new PaintOptions(200, 80);
        live.Repaint(painter, list, in paint);

        Find(document.Root).SetAttribute("lang", language);
        live.Flush();
        live.Repaint(painter, list, in paint);

        var fresh = new DisplayList();
        HtmlPage.Create(Head + after, Options()).Paint(fresh, null);
        Assert.Equal(Pixels(fresh), Pixels(list.Current));
    }

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 80 };

    private static byte[] Pixels(DisplayList list) => DisplayListRasterizer.Render(list, 200, 80, new RasterOptions { Background = PaintColor.White }).Pixels;

    private static MutableNode Find(MutableNode node)
    {
        for (MutableNode c = node.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == RecursiveAI.OneHtml.NodeKind.Element && c.GetAttribute("id") == "s")
            {
                return c;
            }

            MutableNode found = Find(c);
            if (!found.IsNull)
            {
                return found;
            }
        }

        return default;
    }
}
