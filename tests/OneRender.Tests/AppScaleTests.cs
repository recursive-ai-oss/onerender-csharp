using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// What an app-sized page costs: a blinking caret repaints only the caret, and a checker answering every paragraph of a long text
/// does not make the page paint again and again. The tests count operations, not time.
/// </summary>
public class AppScaleTests
{
    private const int W = 600, H = 400;

    private sealed class Surface
    {
        public readonly InteractivePage Page;
        public readonly Painter Painter = new();
        public readonly RetainedDisplayList List = new();
        public readonly PaintOptions Options;

        public Surface(string html)
        {
            var fonts = FontProviders.CreateDefault();
            Page = InteractivePage.Create(html, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H });
            Options = new PaintOptions(W, H) { Fonts = fonts, Scroll = Page.Page.Scroll };
            Paint();
        }

        public int Paint() => Page.Repaint(Painter, List, in Options);

        public byte[] Png() => DisplayListRasterizer.Render(List.Current, W, H, new RasterOptions()).ToPng();

        // The same page painted from nothing by another painter, as a window that was just opened would show it.
        public byte[] FreshPng()
        {
            var list = new DisplayList();
            Page.Page.Paint(list);
            return DisplayListRasterizer.Render(list, W, H, new RasterOptions()).ToPng();
        }
    }

    private static string Rows(int rows)
    {
        var sb = new StringBuilder("<!DOCTYPE html><body style='margin:0'><input id=in value=hello style='width:200px'><div style='height:300px;overflow:auto'>");
        for (int i = 0; i < rows; i++)
        {
            sb.Append("<div style='height:20px'>Row ").Append(i).Append("</div>");
        }

        return sb.Append("</div></body>").ToString();
    }

    [Fact]
    public void ABlinkRewritesTheCaretAndNothingElse()
    {
        var s = new Surface(Rows(400));
        Node input = Ix.Id(s.Page, "in");
        s.Page.Focus(input);
        s.Page.SetSelection(input, 5, 5);
        s.Page.Advance(0);
        s.Paint();
        int items = s.List.Current.Count;
        Assert.True(s.Page.IsCaretVisible);
        byte[] on = s.Png();
        Assert.Equal(s.FreshPng(), on);

        int before = s.Painter.CaretPatches;
        s.Page.Advance(s.Page.NextCaretBlinkTime(0));
        Assert.False(s.Page.IsCaretVisible);
        s.List.ClearDamage();
        s.Paint();
        Assert.Equal(before + 1, s.Painter.CaretPatches);
        Assert.Equal(items, s.List.Current.Count);
        Assert.Equal(s.FreshPng(), s.Png());
        Assert.NotEqual(on, s.Png());

        // The damage is the caret's own rectangle, not the page.
        Assert.False(s.List.Damage.IsEmpty);
        RectF d = s.List.Damage.Bounds;
        Assert.True(d.Width < 4 && d.Height < 40, $"damage {d}");

        // On again, and the result is what a full paint gives.
        s.Page.Advance(s.Page.NextCaretBlinkTime(600));
        s.Paint();
        Assert.Equal(before + 2, s.Painter.CaretPatches);
        Assert.Equal(on, s.Png());
    }

    [Fact]
    public void ABlinkAfterAnyOtherChangePaintsInFull()
    {
        var s = new Surface(Rows(50));
        Node input = Ix.Id(s.Page, "in");
        s.Page.Focus(input);
        s.Page.SetSelection(input, 5, 5);
        s.Page.Advance(0);
        s.Paint();
        int patches = s.Painter.CaretPatches;

        // Typing moves the caret and changes the text: a full paint, and the picture is the fresh one.
        s.Page.InsertText("x", 10);
        s.Paint();
        Assert.Equal(patches, s.Painter.CaretPatches);
        Assert.Equal(s.FreshPng(), s.Png());

        // A selection is painted in full, then blinks nothing.
        s.Page.SetSelection(input, 1, 3);
        s.Paint();
        Assert.Equal(patches, s.Painter.CaretPatches);
        Assert.Equal(s.FreshPng(), s.Png());
    }

    [Fact]
    public void AnswersThatChangeNothingDoNotAskForAPaint()
    {
        var sb = new StringBuilder("<!DOCTYPE html><body><textarea id=ta style='width:300px;height:200px'>");
        for (int i = 0; i < 300; i++)
        {
            sb.Append("line ").Append(i).Append(" is fine\n");
        }

        var s = new Surface(sb.Append("</textarea>").ToString());
        var host = new CollectingHost();
        s.Page.SpellingHost = host;
        Node ta = Ix.Id(s.Page, "ta");
        s.Page.Focus(ta);
        Assert.True(host.Held.Count >= 300);
        int builds = s.Page.SpellViewBuilds;
        int changed = 0;
        foreach (SpellCheckRequest r in host.Held.ToArray())
        {
            if (s.Page.CompleteSpellCheck(r, []) != InputOutcome.None)
            {
                changed++;
            }
        }

        Assert.Equal(0, changed);
        Assert.Equal(builds, s.Page.SpellViewBuilds);
    }

    [Fact]
    public void ManyMarksBuildTheViewOnceNotOncePerAnswer()
    {
        var sb = new StringBuilder("<!DOCTYPE html><body><textarea id=ta style='width:300px;height:200px'>");
        for (int i = 0; i < 300; i++)
        {
            sb.Append("line ").Append(i).Append(" xyzzy\n");
        }

        var s = new Surface(sb.Append("</textarea>").ToString());
        var host = new CollectingHost();
        s.Page.SpellingHost = host;
        Node ta = Ix.Id(s.Page, "ta");
        s.Page.Focus(ta);
        int builds = s.Page.SpellViewBuilds;
        foreach (SpellCheckRequest r in host.Held.ToArray())
        {
            int at = r.Text.IndexOf("xyzzy", StringComparison.Ordinal);
            Assert.Equal(InputOutcome.EditChanged, s.Page.CompleteSpellCheck(r, [new SpellRange(at, 5)]));
        }

        // Reading the page, or painting it, builds the view the answers made, once.
        s.Paint();
        Assert.True(s.Page.SpellViewBuilds - builds <= 2, $"{s.Page.SpellViewBuilds - builds} builds");
        Assert.NotNull(s.Page.Page.Form.Spelling);
        Assert.True(s.Page.Page.Form.Spelling!.Count >= 300);
    }

    private sealed class CollectingHost : ISpellingHost
    {
        public readonly List<SpellCheckRequest> Held = [];

        public bool RequestCheck(SpellCheckRequest request)
        {
            Held.Add(request);
            return true;
        }
    }
}
