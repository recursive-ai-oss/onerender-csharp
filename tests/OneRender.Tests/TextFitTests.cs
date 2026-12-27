using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Text;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>text-fit (CSS Text 5 section 1.1): lines keep their breaks and their text is set larger or smaller to fill them.</summary>
public class TextFitTests
{
    // The font size and text of every glyph run, in paint order.
    private static string Runs(InteractivePage page)
    {
        var list = new DisplayList();
        page.Page.Paint(list);
        var runs = new System.Collections.Generic.List<string>();
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.GlyphRun)
            {
                runs.Add(System.FormattableString.Invariant($"{list[i].GlyphRun.Text.ToString()}@{list[i].GlyphRun.FontSize:0}"));
            }
        }

        return string.Join("|", runs);
    }

    private static InteractivePage Fit(string value, string text, int width = 400) =>
        Ix.Page($"<div id=t style='font:10px monospace;white-space:pre;width:{width}px;text-fit:{value}'>{text}</div>");

    // Liberation Mono advances 0.6 em: ten characters are 60 px at 10 px, so they fill 120 px at 20 px.
    [Theory]
    [InlineData("grow", "aaaaaaaaaa\nbbbbb", "aaaaaaaaaa@20|bbbbb@20")]
    [InlineData("grow per-line-all", "aaaaaaaaaa\nbbbbb", "aaaaaaaaaa@20|bbbbb@40")]
    [InlineData("grow per-line", "aaaaaaaaaa\nbbbbb", "aaaaaaaaaa@10|bbbbb@10")]
    [InlineData("grow 150%", "aaaaaaaaaa", "aaaaaaaaaa@15")]
    [InlineData("shrink", "aaaaaaaaaa", "aaaaaaaaaa@10")]
    public void TheTextIsSetAtTheSizeThatFillsTheLine(string value, string text, string expected)
    {
        Assert.Equal(expected, Runs(Fit(value, text, 120)));
    }

    [Fact]
    public void ShrinkStopsAtItsPercentage()
    {
        Assert.Equal("aaaaaaaaaa@5", Runs(Fit("shrink", "aaaaaaaaaa", 30)));
        Assert.Equal("aaaaaaaaaa@8", Runs(Fit("shrink 80%", "aaaaaaaaaa", 30)));
    }

    [Fact]
    public void AFittedParagraphAfterAnEditMatchesAFreshOne()
    {
        MutableDocument document = MutableDocument.Parse(Ix.Head + "<div id=t style='font:10px monospace;white-space:pre;width:120px;text-fit:grow'>aaaaaaaaaa</div>");
        InteractivePage edited = InteractivePage.Create(document, Options());
        Runs(edited);
        document.GetElementById("t").FirstChild.SetTextContent("bbbbb\ncc");
        Assert.Equal("bbbbb@40|cc@40", Runs(edited));

        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(document.Snapshot().Document), Options());
        Assert.Equal(Runs(fresh), Runs(edited));
        Assert.Equal(fresh.Page.Fragments.Dump(), edited.Page.Fragments.Dump());
    }

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };
}
