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
/// A text field being edited next to a big page: a blink, a selection change and a typed character rewrite the items they change and
/// leave the rest of the list as it was. Every step is compared with a full paint of the same page, pixel for pixel.
/// </summary>
public class EditPatchTests
{
    private const int W = 600, H = 400;

    private sealed class Surface
    {
        public readonly InteractivePage Page;
        public readonly Painter Painter = new();
        public readonly RetainedDisplayList List = new();
        public readonly PaintOptions Options;
        private double _time = 1000;

        public Surface(string html)
        {
            var fonts = FontProviders.CreateDefault();
            Page = InteractivePage.Create(html, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H });
            Options = new PaintOptions(W, H) { Fonts = fonts, Scroll = Page.Page.Scroll, Images = new ImageStore(_ => null) };
            Page.Repaint(Painter, List, in Options);
        }

        public int Patches => Painter.CaretPatches + Painter.PatchedPaints;

        // Runs one step, paints, and checks the picture against a page painted from nothing. Returns whether the step was a patch.
        public bool Step(Action act, string what)
        {
            int before = Patches;
            act();
            _time += 16;
            Page.Advance(_time);
            Page.Repaint(Painter, List, in Options);
            byte[] now = DisplayListRasterizer.Render(List.Current, W, H, new RasterOptions()).ToPng();
            var fresh = new DisplayList();
            Page.Page.Paint(fresh);
            Assert.True(DisplayListRasterizer.Render(fresh, W, H, new RasterOptions()).ToPng().SequenceEqual(now), what + ": differs from a full paint");
            return Patches > before;
        }

        public void Blink()
        {
            _time = Page.NextCaretBlinkTime(_time);
            Page.Advance(_time);
        }

        public void Key(string key) => Page.HandleKey(new KeyInput { Key = key, Code = key, Down = true, Time = ++_time });

        public void Type(string s) => Page.InsertText(s, ++_time);
    }

    private static string Page(string field, int rows, bool animation)
    {
        var sb = new StringBuilder("<!DOCTYPE html><style>@keyframes spin{to{transform:rotate(360deg)}}</style><body style='margin:0'>");
        if (animation)
        {
            sb.Append("<div style='position:absolute;left:400px;top:10px;width:30px;height:30px;background:#c33;animation:spin 1s linear infinite'></div>");
        }

        sb.Append(field).Append("<div>");
        for (int i = 0; i < rows; i++)
        {
            sb.Append("<div style='height:20px'>Row ").Append(i).Append("</div>");
        }

        return sb.Append("</div></body>").ToString();
    }

    private const string Field = "<input id=f value='hello world' style='width:90px'>";

    public static TheoryData<string, bool> Shapes() => new()
    {
        { Field, false },
        { Field, true },
        { "<div style='transform:translate(13px,7px) rotate(2deg);width:200px'>" + Field + "</div>", false },
        { "<div style='overflow:hidden;border-radius:12px;width:120px;padding:4px;margin:10px'>" + Field + "</div>", false },
        { "<div style='height:60px;overflow:auto;width:200px'><div style='height:40px'></div>" + Field + "<div style='height:200px'></div></div>", false },
        { "<input id=f value='a longer value than the box can show' style='width:60px;font:15px monospace;padding:3px 9px'>", true },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public void TypingSelectingAndBlinkingPatchAndMatchAFullPaint(string field, bool animation)
    {
        var s = new Surface(Page(field, 2000, animation));
        Node f = Ix.Id(s.Page, "f");
        s.Page.Focus(f);
        s.Page.SetSelection(f, 3, 3);
        s.Page.Advance(1000);
        s.Page.Repaint(s.Painter, s.List, in s.Options);

        Assert.True(s.Step(s.Blink, "blink off"), "blink off was a full paint");
        Assert.True(s.Step(s.Blink, "blink on"), "blink on was a full paint");
        Assert.True(s.Step(() => s.Page.SetSelection(f, 1, 6), "select"), "select was a full paint");
        Assert.True(s.Step(() => s.Page.SetSelection(f, 4, 4), "caret"), "caret move was a full paint");
        foreach (char c in "typed text that runs past the edge of the field")
        {
            Assert.True(s.Step(() => s.Type(c.ToString()), "type " + c), "typing '" + c + "' was a full paint");
        }

        Assert.True(s.Step(() => s.Key("Backspace"), "backspace"), "backspace was a full paint");
        Assert.True(s.Step(() => s.Key("ArrowLeft"), "arrow"), "arrow was a full paint");
        Assert.True(s.Step(() => s.Key("Home"), "home"), "home was a full paint");
        Assert.True(s.Step(s.Blink, "blink after home"), "blink after home was a full paint");
        s.Step(() => s.Page.SelectAll(), "select all");
        Assert.True(s.Step(() => s.Type("replaced"), "replace selection"), "replacing the selection was a full paint");
    }

    // A line that was empty holds text once something is typed on it, and the field is still rewritten in place.
    [Fact]
    public void TypingOnAnEmptyLineAndSelectingItMatchesAFullPaint()
    {
        var s = new Surface("<!DOCTYPE html><body><textarea id=f style='width:200px;height:100px'>one\n\nthree</textarea>");
        Node f = Ix.Id(s.Page, "f");
        s.Page.Focus(f);
        s.Page.SetSelection(f, 4, 4);
        s.Step(s.Blink, "first paint");
        s.Step(() => s.Type("x"), "type on the empty line");
        Assert.True(s.Step(() => s.Type("y"), "type again"), "typing was a full paint");
        Assert.True(s.Step(() => s.Page.SetSelection(f, 1, 8), "select"), "select was a full paint");
        Assert.True(s.Step(() => s.Page.SetSelection(f, 0, 0), "collapse"), "collapse was a full paint");
    }

    // The selected glyphs are drawn again over the highlight: the rewrite has to move them with it, over wrapped and scrolled lines and
    // right-to-left runs, and give the pixels of a full paint.
    [Theory]
    [InlineData("<textarea id=f style='width:120px;height:60px'>one two three four five six seven eight nine ten\n\neleven twelve thirteen fourteen fifteen sixteen</textarea>")]
    [InlineData("<input id=f style='width:200px' value='abc אבג def דה ghi'>")]
    public void SelectionsRewrittenInPlaceMatchAFullPaint(string field)
    {
        var s = new Surface("<!DOCTYPE html><body>" + field);
        Node f = Ix.Id(s.Page, "f");
        s.Page.Focus(f);
        s.Page.SetSelection(f, 0, 0);
        s.Step(s.Blink, "first paint");
        foreach ((int from, int to) in new[] { (1, 6), (2, 25), (0, 9), (14, 18), (3, 3), (5, 21), (0, 0) })
        {
            bool patched = s.Step(() => s.Page.SetSelection(f, from, to), $"select {from} to {to}");
            // A move that scrolls the field's window paints it again.
            Assert.True(patched || !field.StartsWith("<textarea", StringComparison.Ordinal), $"select {from} to {to} was a full paint");
        }
    }

    [Fact]
    public void AnImeCompositionPaintsInFullAndTheFieldPatchesAgainAfterIt()
    {
        var s = new Surface(Page(Field, 500, true));
        Node f = Ix.Id(s.Page, "f");
        s.Page.Focus(f);
        s.Page.SetSelection(f, 5, 5);
        s.Page.Advance(1000);
        s.Page.Repaint(s.Painter, s.List, in s.Options);

        s.Step(() => s.Page.CompositionUpdate("ni", 2, 0, 2, 2000), "composition starts");
        s.Step(() => s.Page.CompositionUpdate("nihao", 5, 2, 5, 2010), "composition changes");
        s.Step(() => s.Page.CompositionEnd("你好", 2020), "composition ends");
        Assert.True(s.Step(s.Blink, "blink after composition"), "blink after composition was a full paint");
        Assert.True(s.Step(() => s.Type("z"), "type after composition"), "typing after composition was a full paint");
    }

    [Fact]
    public void ATextareaStillPatchesWhileTyping()
    {
        var s = new Surface(Page("<textarea id=f style='width:160px;height:50px'>one\ntwo\nthree\nfour</textarea>", 1000, true));
        Node f = Ix.Id(s.Page, "f");
        s.Page.Focus(f);
        s.Page.SetSelection(f, 4, 4);
        s.Page.Advance(1000);
        s.Page.Repaint(s.Painter, s.List, in s.Options);
        Assert.True(s.Step(s.Blink, "blink"));
        // A character that makes a line wrap or adds a line changes how many items the text has; that one is painted in full.
        int patched = 0;
        const string Typed = "abc def ghi jkl mno pqr";
        foreach (char c in Typed)
        {
            if (s.Step(() => s.Type(c.ToString()), "type " + c))
            {
                patched++;
            }
        }

        Assert.True(patched >= Typed.Length * 2 / 3, $"{patched} of {Typed.Length} typed characters were patched");
        s.Step(() => s.Type("\n"), "newline");
    }

    // The cost of a blink must not depend on the page: with a long page the list a blink touches is the field's own items.
    [Fact]
    public void ABlinkNextToAnAnimationLeavesTheItemsOfTheRestOfThePageAlone()
    {
        var s = new Surface(Page(Field, 20000, true));
        Node f = Ix.Id(s.Page, "f");
        s.Page.Focus(f);
        s.Page.SetSelection(f, 3, 3);
        s.Page.Advance(1000);
        s.Page.Repaint(s.Painter, s.List, in s.Options);
        int items = s.List.Current.Count;
        s.List.ClearDamage();
        Assert.True(s.Step(s.Blink, "blink"));
        Assert.Equal(items, s.List.Current.Count);

        // The damage is the caret and the spinner's own area, nothing like the page.
        Assert.False(s.List.Damage.IsEmpty);
        Assert.True(s.List.Damage.Bounds.Width < 450 && s.List.Damage.Bounds.Height < 60, $"damage {s.List.Damage.Bounds}");
    }
}
