using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>The retained repaint draws the focused form control's caret and selection the way a plain paint does (HTML §4.10.5.1, §4.10.11; CSS UI 4 caret; CSS Pseudo 4 ::selection).</summary>
public class RepaintEditingTests
{
    private const string Html = "<body style='margin:0'><input id='f' style='width:200px;font-size:16px'><textarea id='t' style='width:200px;height:60px;font-size:16px'></textarea>";

    private static InteractivePage Create(string focusId)
    {
        InteractivePage p = InteractivePage.Create(MutableDocument.Parse(Html), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 }, new InteractionOptions());
        p.Focus(p.FindElement(focusId), FocusReason.Script);
        p.InsertText("Ada Lovelace", 0);
        return p;
    }

    private static PaintOptions Options(InteractivePage p) => new(300, 200) { Scroll = p.Page.Scroll, Fonts = p.Page.Options.Fonts };

    private static void AssertSame(DisplayList full, DisplayList mine, string what)
    {
        Assert.Equal(full.Count, mine.Count);
        for (int k = 0; k < full.Count; k++)
        {
            Assert.True(full[k].Id == mine[k].Id && full[k].ContentHash == mine[k].ContentHash && full[k].ContextHash == mine[k].ContextHash
                && full[k].RootBounds == mine[k].RootBounds && full[k].Kind == mine[k].Kind, what + " item " + k);
        }
    }

    [Theory]
    [InlineData("f", false)]
    [InlineData("f", true)]
    [InlineData("t", false)]
    [InlineData("t", true)]
    public void RepaintEqualsPlainPaintWithCaretAndWithSelection(string id, bool select)
    {
        InteractivePage p = Create(id);
        if (select)
        {
            p.SelectAll();
        }

        var painter = new Painter();
        var retained = new RetainedDisplayList();
        p.Repaint(painter, retained, Options(p));
        var plain = new DisplayList();
        p.Page.Paint(plain);
        AssertSame(plain, retained.Current, id + (select ? " selection" : " caret"));
        if (select)
        {
            Assert.False(p.Page.Form.ActiveView!.CaretVisible); // a non-collapsed selection hides the caret
        }

        var without = new DisplayList();
        new Painter().Paint(p.Page.Fragments, without, Options(p) with { Editing = null });
        Assert.True(plain.Count > without.Count, "the overlay adds items");
    }

    [Fact]
    public void BlinkSelectionAndCaretMovesDamageAndEqualFullPaint()
    {
        InteractivePage p = Create("f");
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        PaintOptions o = Options(p);
        p.Repaint(painter, retained, o);
        retained.ClearDamage();
        bool sawOn = false, sawOff = false;
        double t = 0;
        for (int i = 0; i < 30; i++)
        {
            t += 250;
            p.Advance(t);
            p.Repaint(painter, retained, o);
            if (p.Page.Form.ActiveView!.CaretVisible) { sawOn = true; } else { sawOff = true; }
            var plain = new DisplayList();
            p.Page.Paint(plain);
            AssertSame(plain, retained.Current, "blink " + i);
        }

        Assert.True(sawOn && sawOff);
        Assert.False(retained.Damage.IsEmpty);

        // Selection change damages the highlight.
        retained.ClearDamage();
        p.SelectAll();
        p.Repaint(painter, retained, o);
        Assert.False(retained.Damage.IsEmpty);
        var sel = new DisplayList();
        p.Page.Paint(sel);
        AssertSame(sel, retained.Current, "select all");

        // Caret move back to a collapsed selection.
        retained.ClearDamage();
        p.SetSelection(p.FindElement("f"), 3, 3);
        p.Repaint(painter, retained, o);
        Assert.False(retained.Damage.IsEmpty);
        var moved = new DisplayList();
        p.Page.Paint(moved);
        AssertSame(moved, retained.Current, "caret move");
    }

    [Fact]
    public void BlinkingRepaintAllocatesNothingOnceWarm()
    {
        InteractivePage p = Create("f");
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        PaintOptions o = Options(p);
        p.Repaint(painter, retained, o);
        double t = 0;

        void Frame()
        {
            t += 250;
            p.Advance(t);
            p.Repaint(painter, retained, o);
            retained.ClearDamage();
        }

        Allocation.AssertZero(Frame, "blink tick and repaint of a focused input", warmup: 40, iterations: 40);
    }
}
