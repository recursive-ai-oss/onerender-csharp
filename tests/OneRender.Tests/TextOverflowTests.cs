using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Overflow 3 §3 text-overflow: whole clusters are dropped for the ellipsis; layout and scroll extents do not change.</summary>
public class TextOverflowTests
{
    // The box's content edge: 20 margin + 1 border + 4 padding, then 160 wide.
    private const float ContentLeft = 25f;
    private const float ContentRight = 185f;
    // A glyph run's bounds extend 4 px beyond its advance on each side (room for overhang).
    private const float SlopPx = 4.5f;
    private const string Long = "A long meeting title that does not fit the box";

    private static string Page(string boxStyle, string inner, string extraCss = "") =>
        "<!doctype html><meta charset=utf-8><style>body{margin:20px;font:16px sans-serif}" +
        ".t{width:160px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis;border:1px solid #36c;padding:4px;" + boxStyle + "}" + extraCss + "</style><div class=t id=d>" + inner + "</div>";

    private static InteractivePage Open(string html) =>
        InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 200 });

    private static DisplayList Paint(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        return list;
    }

    private static List<(string Text, float Left, float Right)> Runs(DisplayList list)
    {
        var runs = new List<(string, float, float)>();
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.GlyphRun)
            {
                runs.Add((it.GlyphRun.Text.ToString(), it.RootBounds.X, it.RootBounds.Right));
            }
        }

        return runs;
    }

    private static string Joined(List<(string Text, float Left, float Right)> runs, bool ltr = true)
    {
        var sb = new StringBuilder();
        foreach ((string t, _, _) in runs)
        {
            sb.Append(t);
        }

        _ = ltr;
        return sb.ToString();
    }

    [Fact]
    public void AnOverflowingLineEndsWithAnEllipsisThatFitsTheContentBox()
    {
        var runs = Runs(Paint(Open(Page(string.Empty, Long))));
        Assert.EndsWith("\u2026", runs[^1].Text);
        Assert.All(runs, r => Assert.True(r.Right <= ContentRight + SlopPx, r.Text + " ends at " + r.Right));
        string visible = Joined(runs);
        Assert.StartsWith("A long meeting", visible);
        Assert.DoesNotContain("the box", visible, StringComparison.Ordinal);
        // Not just a stub: it is the longest prefix that fits, so the ellipsis ends within one letter of the edge.
        Assert.True(runs[^1].Right > ContentRight - 8f, "the ellipsis ends at " + runs[^1].Right);
    }

    [Fact]
    public void TextThatFitsHasNoEllipsis()
    {
        var runs = Runs(Paint(Open(Page(string.Empty, "Short"))));
        Assert.Equal("Short", Joined(runs));
    }

    [Fact]
    public void ClipAndVisibleOverflowDrawTheWholeText()
    {
        Assert.Equal(Long, Joined(Runs(Paint(Open(Page("text-overflow:clip", Long))))));
        Assert.Equal(Long, Joined(Runs(Paint(Open(Page("overflow:visible", Long))))));
    }

    [Fact]
    public void TextOverflowOnAFlexOrGridContainerDoesNotReachItsItems()
    {
        // The container is not a block container, and an item (anonymous or not) does not inherit text-overflow.
        foreach (string display in new[] { "display:flex", "display:grid" })
        {
            Assert.Equal(Long, Joined(Runs(Paint(Open(Page(display, Long))))));
            Assert.Equal(Long, Joined(Runs(Paint(Open(Page(display, "<div>" + Long + "</div>"))))));
        }
    }

    [Fact]
    public void AStringReplacesTheEllipsis()
    {
        var runs = Runs(Paint(Open(Page("text-overflow:'[..]'", Long))));
        Assert.EndsWith("[..]", runs[^1].Text);
        Assert.All(runs, r => Assert.True(r.Right <= ContentRight + SlopPx));
        Assert.DoesNotContain("\u2026", Joined(runs), StringComparison.Ordinal);
    }

    [Fact]
    public void RightToLeftCutsTheLeftEnd()
    {
        var runs = Runs(Paint(Open(Page("direction:rtl", Long))));
        Assert.All(runs, r => Assert.True(r.Left >= ContentLeft - SlopPx, r.Text + " starts at " + r.Left));
        (string text, float left, _) = runs[0];
        Assert.StartsWith("\u2026", runs.Find(r => r.Text.StartsWith('\u2026')).Text);
        Assert.True(runs.Exists(r => r.Text.StartsWith('\u2026') && r.Left < 40f), "the ellipsis sits at the left edge");
        Assert.Contains("the box", Joined(runs), StringComparison.Ordinal);
        _ = (text, left);
    }

    [Fact]
    public void NestedInlineBoxesAreCutAsOneLine()
    {
        var runs = Runs(Paint(Open(Page(string.Empty, "Alpha <span>beta <b>gamma delta epsilon</b> zeta</span> eta theta"))));
        Assert.EndsWith("\u2026", runs[^1].Text);
        Assert.All(runs, r => Assert.True(r.Right <= ContentRight + SlopPx, r.Text + " ends at " + r.Right));
        Assert.DoesNotContain("theta", Joined(runs), StringComparison.Ordinal);
    }

    [Fact]
    public void AnAtomicInlineAtTheCutIsHiddenWhole()
    {
        const string Boxes = "Hi <span style='display:inline-block;width:20px;height:10px;background:#0a0'></span>" +
            "<span style='display:inline-block;width:150px;height:10px;background:#f00'></span>";
        DisplayList list = Paint(Open(Page(string.Empty, Boxes)));
        bool small = false, wide = false;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRect && Math.Abs(it.RootBounds.Width - 20f) < 0.5f)
            {
                small = true;
            }

            if (it.Kind == ItemKind.FillRect && Math.Abs(it.RootBounds.Width - 150f) < 0.5f)
            {
                wide = true;
            }
        }

        Assert.True(small, "the first inline-block fits and stays");
        Assert.False(wide, "the second crosses the cut and is hidden");
        Assert.EndsWith("\u2026", Runs(list)[^1].Text);
    }

    [Fact]
    public void LayoutIsUnchanged()
    {
        InteractivePage a = Open(Page(string.Empty, Long));
        InteractivePage b = Open(Page("text-overflow:clip", Long));
        Assert.Equal(b.Page.Fragments.Dump(), a.Page.Fragments.Dump());
    }

    [Fact]
    public void AnEditThatMakesTheTextOverflowShowsTheEllipsis()
    {
        InteractivePage p = Open(Page(string.Empty, "Short"));
        Assert.Equal("Short", Joined(Runs(Paint(p))));
        p.SetTextContent(Ix.Id(p, "d"), Long);
        var runs = Runs(Paint(p));
        Assert.EndsWith("\u2026", runs[^1].Text);
        InteractivePage fresh = Open(Page(string.Empty, Long));
        Assert.Equal(Joined(Runs(Paint(fresh))), Joined(runs));
        p.SetTextContent(Ix.Id(p, "d"), "Short again");
        Assert.Equal("Short again", Joined(Runs(Paint(p))));
    }

    [Fact]
    public void TheEllipsisReachesThePixels()
    {
        string html = Page(string.Empty, Long);
        string clip = Page("text-overflow:clip", Long);
        RgbaImage e = HtmlRender.ToImage(html, new HtmlRenderOptions { Width = 220, Height = 60 });
        RgbaImage c = HtmlRender.ToImage(clip, new HtmlRenderOptions { Width = 220, Height = 60 });
        Assert.NotEqual(c.Pixels, e.Pixels);
        // Three dots sit on the baseline at the end of the line: ink in the last 14 px, lower half of the line.
        int ink = 0;
        for (int y = 36; y < 42; y++)
        {
            for (int x = 170; x < 185; x++)
            {
                int o = ((y * e.Width) + x) * 4;
                if (e.Pixels[o] < 200)
                {
                    ink++;
                }
            }
        }

        Assert.True(ink > 3, "dots drawn near the baseline: " + ink);
    }

    [Fact]
    public void ATextareaWithWrapOffKeepsLongLinesWholeAndEllipsesThem()
    {
        // HTML rendering, textarea: wrap=off does not wrap lines, so a long line passes the inline-end edge and takes the string.
        InteractivePage p = Open("<!doctype html><meta charset=utf-8><style>textarea{text-overflow:'[...]'}</style><textarea id=a wrap=off rows=2>aa\naaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa</textarea>");
        Assert.Equal("pre", p.GetResolvedValue(Ix.Id(p, "a"), "white-space"));
        Assert.Contains("[...]", Joined(Runs(Paint(p))), StringComparison.Ordinal);
    }

    [Fact]
    public void ABlockEllipsisWiderThanTheLineTakesTheTextOverflowEllipsis()
    {
        // CSS Overflow 4 section 5: clamping happens first, then text-overflow applies to the line including the block ellipsis.
        string src = ("<!DOCTYPE html>\n<meta charset=\"utf-8\">\n<title>CSS Overflow: interaction with text-overflo</title>\n<link rel=\"author\" title=\"Florian Rivoal\" href=\"https://florian.rivoal.net/\">\n<link rel=\"help\" href=\"https://drafts.csswg.org/css-overflow-4/#line-clamp\">\n<link rel=\"match\" href=\"reference/line-clamp-text-overflow-001-ref.html\">\n<meta name=\"assert\" content=\"clamping happens first, then if the line still overflows, text-overflow applies to the line including the block ellipsis\">\n<style>\n.clamp {\n  line-clamp: 3 \"very long block ellipsis\";\n  text-overflow: ellipsis;\n  overflow: hidden;\n  font-family: monospace;\n  width: 10ch;\n}\n.ref {\n  font-family: monospace;\n  width: 10ch;\n}\ndiv {\n    border: solid;\n    margin: 1em;\n    float: left;\n}\nspan {\n    white-space: pre;\n}\n</style>\n<p>Test passes if both box below have identical content\n<div class=ref>\n    text text\n    text text\n    very long…\n</div>\n<div class=\"clamp\">\n    text text\n    text text\n    text text\n    text text\n    text text\n    text text\n    text text\n    text text\n    text text\n</div>\n");
        InteractivePage p = Open(src);
        // The block ellipsis has no source text, so its glyph run is found by position: the run before the text-overflow ellipsis is the
        // block ellipsis cut to the cluster boundary that leaves room, never the whole string and never nothing.
        var runs = Runs(Paint(p));
        Assert.Equal("\u2026", runs[^2].Text);
        Assert.True(runs[^3].Right - runs[^3].Left > 50f && runs[^3].Right - runs[^3].Left < 80f && runs[^2].Left > 190f, runs[^3].Left + ".." + runs[^3].Right + " ell " + runs[^2].Left + ".." + runs[^2].Right);
    }

    [Fact]
    public void AHiddenBlockStillMakesRoomForItsEllipsisButDrawsNone()
    {
        // CSS Overflow 3 section 3.1: with a visible descendant of a hidden block, the text is cut for an ellipsis that is not drawn.
        InteractivePage p = Open("<!doctype html><meta charset=utf-8><style>div{font:16px monospace;visibility:hidden;text-overflow:ellipsis;white-space:nowrap;overflow:hidden;width:4ch}span{visibility:visible}</style><div><span>ABCABCABC</span></div>");
        string joined = Joined(Runs(Paint(p)));
        Assert.Equal("ABC", joined);
    }

    [Fact]
    public void TheEllipsisGoesAtTheEdgeOfTheLineBoxBesideAFloat()
    {
        // CSS Overflow 3 section 3: the line box, not the block container, is the edge; a right float takes room from the line.
        InteractivePage p = Open("<!doctype html><meta charset=utf-8><style>body{margin:0}div{white-space:pre;font:16px monospace;text-overflow:ellipsis;overflow:hidden;width:9.5ch}span{float:right}</style><div><span>    </span>PASS FAIL</div>");
        var runs = Runs(Paint(p));
        string joined = Joined(runs);
        Assert.True(joined.Contains("PASS\u2026", StringComparison.Ordinal) && !joined.Contains("FAIL", StringComparison.Ordinal), "[" + joined + "]");
    }
}
