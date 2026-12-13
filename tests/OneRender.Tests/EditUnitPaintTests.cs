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
/// A text field or text area whose paint changes in how many items it has (a line more, a first character, an IME underline, spelling marks, a selection of many
/// lines) is painted again alone, over its old items, and the picture equals a full paint of the same page after every step.
/// </summary>
[Collection("ContainedLayoutSwitch")]
[ReshapedSplice]
public class EditUnitPaintTests
{
    private const int W = 600, H = 400;

    private sealed class Words : ISpellingHost
    {
        public InteractivePage? Page;

        public bool RequestCheck(SpellCheckRequest request)
        {
            var bad = new List<SpellRange>();
            foreach (SpellWord w in request.Words)
            {
                if (w.Length > 4)
                {
                    bad.Add(new SpellRange(w.Start, w.Length));
                }
            }

            Page!.CompleteSpellCheck(request, bad);
            return true;
        }
    }

    private sealed class Surface
    {
        public readonly InteractivePage Page;
        public readonly Painter Painter = new();
        public readonly RetainedDisplayList List = new();
        public readonly PaintOptions Options;
        private double _time = 1000;

        public Surface(string html, bool spelling = false)
        {
            var fonts = FontProviders.CreateDefault();
            Page = InteractivePage.Create(html, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H });
            if (spelling)
            {
                Page.SpellingHost = new Words { Page = Page };
            }

            Options = new PaintOptions(W, H) { Fonts = fonts, Scroll = Page.Page.Scroll, Images = new ImageStore(_ => null) };
            Page.Repaint(Painter, List, in Options);
        }

        public int Units => Painter.UnitRepaints;

        public string Why => "declined at Painter.Unit.cs line " + Painter.LastUnitDecline;

        // Runs one step, paints, and checks the picture against a page painted from nothing. Returns whether the control was painted again alone.
        public bool Step(Action act, string what)
        {
            int before = Units;
            act();
            _time += 16;
            Page.Advance(_time);
            Page.Repaint(Painter, List, in Options);
            byte[] now = DisplayListRasterizer.Render(List.Current, W, H, new RasterOptions()).ToPng();
            var fresh = new DisplayList();
            Page.Page.Paint(fresh);
            Assert.True(DisplayListRasterizer.Render(fresh, W, H, new RasterOptions()).ToPng().SequenceEqual(now), what + ": differs from a full paint; " + FirstDifference(List.Current, fresh));
            Log.Append(Units > before ? "U" : "-").Append(Painter.LastUnitDecline == 0 ? "" : Painter.LastUnitDecline.ToString()).Append(Page.Page.Fragments.ReshapeVersion == Page.Page.Fragments.Version ? "R " : " ");
            return Units > before;
        }

        public readonly StringBuilder Log = new();

        public void Key(string key) => Page.HandleKey(new KeyInput { Key = key, Code = key, Down = true, Time = ++_time });

        public void Type(string s) => Page.InsertText(s, ++_time);

        public double Time => _time += 16;
    }

    private static string FirstDifference(DisplayList a, DisplayList b)
    {
        var sb = new StringBuilder($"items {a.Count} against {b.Count}");
        for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
        {
            DisplayItem x = a[i], y = b[i];
            if (x.Kind != y.Kind || x.Id.Value != y.Id.Value)
            {
                sb.Append($"; first difference at {i}:");
                for (int k = Math.Max(0, i - 2); k < Math.Min(Math.Min(a.Count, b.Count), i + 8); k++)
                {
                    sb.Append($" [{k}] {a[k].Kind}/{a[k].Id.Value:x} | {b[k].Kind}/{b[k].Id.Value:x};");
                }

                break;
            }
        }

        return sb.ToString();
    }

    private static string Page(string field, int rows)
    {
        var sb = new StringBuilder("<!DOCTYPE html><body style='margin:0;font:16px Liberation Sans'>").Append(field).Append("<div>");
        for (int i = 0; i < rows; i++)
        {
            sb.Append("<div style='height:20px'>Row ").Append(i).Append("</div>");
        }

        return sb.Append("</div></body>").ToString();
    }

    [Fact]
    public void ATextareaThatGainsAndLosesLinesIsPaintedAgainAlone()
    {
        var s = new Surface(Page("<textarea id=f style='width:200px;height:60px;display:block'>one two</textarea>", 600));
        Node f = Ix.Id(s.Page, "f");
        s.Page.Focus(f);
        s.Page.SetSelection(f, 7, 7);
        s.Page.Advance(1000);
        s.Page.Repaint(s.Painter, s.List, in s.Options);
        s.Step(() => s.Type("x"), "warm up");
        int alone = 0, steps = 0;
        foreach (string text in new[] { "\n", "a", "\n", "bb", "\n\n", "a long line of words that wraps around the edge of the box", "\n" })
        {
            steps++;
            alone += s.Step(() => s.Type(text), "type " + text) ? 1 : 0;
        }

        for (int i = 0; i < 12; i++)
        {
            steps++;
            alone += s.Step(() => s.Key("Backspace"), "backspace") ? 1 : 0;
        }

        // Lines that come and go are the steps that change what the control paints in number; the rest are patched item by item.
        Assert.True(alone >= 3, $"{alone} of {steps} steps painted the text area alone; {s.Log}");
    }

    [Fact]
    public void TheFirstCharacterIntoAnEmptyFieldAndTheLastOneOutArePaintedAlone()
    {
        var s = new Surface(Page("<input id=f value='' style='width:120px'>", 600));
        Node f = Ix.Id(s.Page, "f");
        s.Page.Focus(f);
        s.Step(() => s.Type("z"), "warm up");
        s.Step(() => s.Key("Backspace"), "warm down");
        int alone = 0;
        for (int round = 0; round < 3; round++)
        {
            alone += s.Step(() => s.Type("a"), "first") ? 1 : 0;
            s.Step(() => s.Type("b"), "second");
            s.Step(() => s.Key("Backspace"), "back");
            alone += s.Step(() => s.Key("Backspace"), "last out") ? 1 : 0;
        }

        Assert.True(alone >= 4, $"{alone} of 6 edges were painted alone; {s.Why}");
    }

    [Fact]
    public void AnImeCompositionIsPaintedAloneAndTheFieldPatchesAfterIt()
    {
        var s = new Surface(Page("<input id=f value='hello world' style='width:120px'>", 600));
        Node f = Ix.Id(s.Page, "f");
        s.Page.Focus(f);
        s.Page.SetSelection(f, 5, 5);
        s.Page.Advance(1000);
        s.Page.Repaint(s.Painter, s.List, in s.Options);
        int alone = 0;
        alone += s.Step(() => s.Page.CompositionUpdate("ni", 2, 0, 2, s.Time), "composition starts") ? 1 : 0;
        alone += s.Step(() => s.Page.CompositionUpdate("nihao", 5, 2, 5, s.Time), "composition changes") ? 1 : 0;
        alone += s.Step(() => s.Page.CompositionEnd("你好", s.Time), "composition ends") ? 1 : 0;
        s.Step(() => s.Type("z"), "type after composition");
        Assert.True(alone >= 3, $"{alone} of 3 composition steps painted the field alone; {s.Why}");
    }

    [Fact]
    public void TypingWithSpellingMarksIsPaintedAlone()
    {
        var s = new Surface(Page("<textarea id=f spellcheck=true style='width:200px;height:60px;display:block'>wrongg wordz here</textarea>", 600), spelling: true);
        Node f = Ix.Id(s.Page, "f");
        s.Page.Focus(f);
        s.Page.SetSelection(f, 4, 4);
        s.Page.Advance(1000);
        s.Page.Repaint(s.Painter, s.List, in s.Options);
        int alone = 0, steps = 0;
        foreach (char c in "typed with misspelled words")
        {
            steps++;
            alone += s.Step(() => s.Type(c.ToString()), "type " + c) ? 1 : 0;
        }

        for (int i = 0; i < 10; i++)
        {
            steps++;
            alone += s.Step(() => s.Key("Backspace"), "backspace") ? 1 : 0;
        }

        Assert.True(alone >= steps / 3, $"{alone} of {steps} steps painted the text area alone; {s.Log}");
    }

    [Fact]
    public void ASelectionOverManyLinesIsPaintedAlone()
    {
        string text = string.Join("\n", Enumerable.Range(0, 400).Select(i => "line " + i));
        var s = new Surface(Page("<textarea id=f style='width:200px;height:120px;display:block'>" + text + "</textarea>", 600));
        Node f = Ix.Id(s.Page, "f");
        s.Page.Focus(f);
        s.Page.SetSelection(f, 0, 0);
        s.Page.Advance(1000);
        s.Page.Repaint(s.Painter, s.List, in s.Options);
        int alone = 0;
        alone += s.Step(() => s.Page.SetSelection(f, 0, text.Length), "select everything") ? 1 : 0;
        alone += s.Step(() => s.Page.SetSelection(f, 100, text.Length - 100), "select less") ? 1 : 0;
        alone += s.Step(() => s.Page.SetSelection(f, 20, 20), "collapse") ? 1 : 0;
        Assert.True(alone >= 2, $"{alone} of 3 selection steps painted the text area alone; {s.Why}");
    }
}
