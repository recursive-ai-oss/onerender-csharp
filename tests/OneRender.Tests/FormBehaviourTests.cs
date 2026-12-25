using OneRender.Forms;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Form behaviour that follows the HTML Standard: autofocus, selectedness, number sanitization, caret state, builder controls.</summary>
public class FormBehaviourTests
{
    private static InteractivePage Page(string body, int w = 600, int h = 400) => Ix.Page(body, w, h, "");

    [Fact]
    public void AutofocusFocusesTheFirstFocusableCandidateAtTheFirstFlush()
    {
        // HTML §6.6.4 (autofocus): the first element in tree order with the attribute that can take focus.
        InteractivePage p = Page("<input id=a disabled autofocus><input id=b autofocus><input id=c autofocus>");
        p.Flush();
        Assert.Equal("b", p.FocusedElement.GetAttribute("id"));
    }

    [Fact]
    public void SelectedIndexOfAMultipleSelectIsTheFirstSelectedOption()
    {
        // HTML §4.10.7: selectedIndex is the index of the first option whose selectedness is true.
        InteractivePage p = Page("<select id=s multiple><option>a<option selected>b<option>c<option selected>d</select>");
        Assert.Equal(1, p.GetSelectedIndex(Ix.Id(p, "s")));
    }

    [Fact]
    public void ANumberFieldDropsTextThatIsNotAFloatingPointNumber()
    {
        // HTML §4.10.5.1.12: value sanitization empties a value that is not a valid floating-point number.
        InteractivePage p = Page("<input id=a type=number value=abc><input id=b type=number value='5.'><input id=c type=number value='+5'><input id=d type=number value='1.5e3'>");
        Assert.Equal(string.Empty, p.GetValue(Ix.Id(p, "a")));
        Assert.Equal(string.Empty, p.GetValue(Ix.Id(p, "b")));
        Assert.Equal(string.Empty, p.GetValue(Ix.Id(p, "c")));
        Assert.Equal("1.5e3", p.GetValue(Ix.Id(p, "d")));
    }

    [Fact]
    public void ATypedNumberKeepsOnlyWhatCanStillBecomeANumber()
    {
        InteractivePage p = Page("<input id=n type=number>");
        Node n = Ix.Id(p, "n");
        p.Focus(n);
        foreach (char c in "12ab.5e-3+")
        {
            p.InsertText(c.ToString());
        }

        Assert.Equal("12.5e-3", p.GetValue(n));
    }

    [Fact]
    public void ProgressPositionClampsAndAcceptsALeadingPlus()
    {
        // HTML §4.10.13: a specified value that does not parse counts as 0; the rules for parsing floating-point numbers read a leading plus.
        Assert.Equal(0, FormValues.ProgressFraction("abc", null));
        Assert.Equal(0, FormValues.ProgressFraction("-1", null));
        Assert.Equal(0.5, FormValues.ProgressFraction("+1", "2"));
        Assert.Equal(0, FormValues.ProgressFraction(string.Empty, null));
        Assert.True(double.IsNaN(FormValues.ProgressFraction(null, null)));
    }

    [Fact]
    public void BackspaceRemovesACombiningMarkAndKeepsItsLetter()
    {
        InteractivePage p = Page("<input id=t value='abce\u0301'>");
        Node t = Ix.Id(p, "t");
        p.Focus(t);
        p.SetSelection(t, 5, 5);
        p.HandleKey(Ix.Key("Backspace"));
        Assert.Equal("abce", p.GetValue(t));
    }

    [Fact]
    public void TheCaretIsVisibleAfterFocusAndBlinksOnHostTime()
    {
        InteractivePage p = Page("<input id=t value=hello>");
        Node t = Ix.Id(p, "t");
        p.Focus(t);
        p.SetSelection(t, 5, 5);
        p.Advance(0);
        Assert.True(p.IsCaretVisible);
        p.Advance(600);
        Assert.False(p.IsCaretVisible);
        p.Blur();
        Assert.False(p.IsCaretVisible);
    }

    [Fact]
    public void RestartingTheBlinkShowsTheCaretOfATextFieldAndNothingElse()
    {
        InteractivePage p = Page("<input id=t value=hello><button id=b>b</button>");
        Node t = Ix.Id(p, "t");
        p.RestartCaretBlink();
        Assert.False(p.IsCaretVisible);
        Assert.Equal(double.PositiveInfinity, p.NextCaretBlinkTime(0));

        p.Focus(t);
        p.SetSelection(t, 2, 2);
        p.Advance(0);
        p.Advance(600);
        Assert.False(p.IsCaretVisible);
        int events = 0;
        foreach (string type in new[] { "selectionchange", "select", "focus", "blur", "input", "change", "scroll" })
        {
            p.Events.AddEventListener(EventTarget.Of(t), type, _ => events++);
        }

        long version = p.VisualVersion;
        p.RestartCaretBlink();
        Assert.True(p.IsCaretVisible);
        Assert.NotEqual(version, p.VisualVersion);
        Assert.Equal(1100, p.NextCaretBlinkTime(600), 0.01);
        p.Advance(1050);
        Assert.True(p.IsCaretVisible);
        p.Advance(1150);
        Assert.False(p.IsCaretVisible);
        Assert.Equal(0, events);

        // A selection has no caret, and a page without a focused field is left alone.
        p.SetSelection(t, 0, 3);
        p.RestartCaretBlink();
        Assert.False(p.IsCaretVisible);
        p.Focus(Ix.Id(p, "b"));
        version = p.VisualVersion;
        p.RestartCaretBlink();
        Assert.False(p.IsCaretVisible);
        Assert.Equal(version, p.VisualVersion);
    }

    [Fact]
    public void ABuiltRangeThumbSitsWhereItsFractionIs()
    {
        // The thumb's centre travels from 8 px inside the track's start edge to 8 px inside its end edge.
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("div", GameUiScene.Declaration("display:block;width:200px;height:60px"));
        StyledNode input = tree.AddElement(root, "input", GameUiScene.Declaration("display:flex;width:160px;height:16px;margin:0;box-sizing:border-box"));
        StyledNode track = tree.AddElement(input, "div", GameUiScene.Declaration("display:block;flex:1 1 0%;align-self:center;height:16px;box-sizing:border-box"));
        StyledNode thumb = tree.AddElement(track, "div", GameUiScene.Declaration("display:block;width:16px;height:16px"));
        tree.SetControl(input, ControlKind.Range, ControlStates.None, 0.25);
        tree.SetControl(thumb, ControlKind.RangeThumb, ControlStates.None, 0.25);
        var page = new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()) { ViewportWidth = 220, ViewportHeight = 80 });
        page.Flush();
        var hits = new HitTester(page.Fragments, page.Scroll, 220, 80);
        hits.Rebuild();
        Layout.Rect r = new LayoutQueries(page, hits).GetBoundingClientRect(thumb);
        Assert.Equal(0.25 * (160 - 16), r.X, 3);
    }

    [Fact]
    public void ABuiltRangeThumbInAnAbsolutelyPositionedRangeSitsWhereItsFractionIs()
    {
        // Several out-of-flow ranges in one page: each thumb is drawn where its own value puts it, the box's own offset adding to the thumb's.
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("html", GameUiScene.Declaration("display:block"));
        StyledNode body = tree.AddElement(root, "body", GameUiScene.Declaration("display:block;margin:0"));
        double[] fractions = [0, 0.25, 0.5, 1];
        var thumbs = new StyledNode[fractions.Length];
        for (int k = 0; k < fractions.Length; k++)
        {
            // The control is set as each node is made, before its children exist.
            StyledNode input = tree.AddElement(body, "input", GameUiScene.Declaration($"display:flex;position:absolute;left:20px;top:{20 + (40 * k)}px;width:160px;height:16px;margin:0;box-sizing:border-box"));
            tree.SetControl(input, ControlKind.Range, ControlStates.None, fractions[k]);
            // A builder writes the grow factor as a number through SetPx; it must grow the track like "flex-grow: 1".
            StyleDeclaration trackStyle = new StyleDeclaration().Set("display", "block").SetPx("flex-grow", 1).SetPx("flex-shrink", 1).Set("flex-basis", "0%").Set("align-self", "center").SetPx("height", 16).Set("box-sizing", "border-box");
            StyledNode track = tree.AddElement(input, "div", trackStyle);
            thumbs[k] = tree.AddElement(track, "div", GameUiScene.Declaration("display:block;width:16px;height:16px"));
            tree.SetControl(thumbs[k], ControlKind.RangeThumb, ControlStates.None, fractions[k]);
        }

        var page = new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 180 });
        page.Flush();
        var hits = new HitTester(page.Fragments, page.Scroll, 200, 180);
        hits.Rebuild();
        var queries = new LayoutQueries(page, hits);
        DisplayList list = page.Display.Current;
        for (int k = 0; k < fractions.Length; k++)
        {
            Layout.Rect r = queries.GetBoundingClientRect(thumbs[k]);
            Assert.Equal(20 + (fractions[k] * (160 - 16)), r.X, 3);
            bool drawn = false;
            for (int i = 0; i < list.Count; i++)
            {
                DisplayItem it = list[i];
                if (it.Kind == ItemKind.FillRoundedRect && it.Paint.Kind == PaintKind.Solid && it.Paint.Color.A > 0.99f && it.Paint.Color.B > 0.9f && it.Paint.Color.R < 0.1f)
                {
                    drawn |= Math.Abs(it.Rect.X - r.X) < 0.01 && Math.Abs(it.Rect.Width - 16) < 0.01;
                }
            }

            Assert.True(drawn, $"the thumb circle of range {k} is drawn where its box is");
        }
    }

    [Fact]
    public void ABuiltDisabledFieldAndAPressedButtonGetTheNativeFace()
    {
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("div", GameUiScene.Declaration("display:block;width:200px;height:100px"));
        StyledNode field = tree.AddElement(root, "input", GameUiScene.Declaration("display:block;width:100px;height:24px"));
        StyledNode button = tree.AddElement(root, "button", GameUiScene.Declaration("display:block;width:100px;height:24px"));
        tree.SetControl(field, ControlKind.TextField, ControlStates.Disabled);
        tree.SetControl(button, ControlKind.Button, ControlStates.Pressed);
        var page = new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()) { ViewportWidth = 220, ViewportHeight = 120 });
        page.Flush();
        DisplayList list = page.Display.Current;
        bool pressedFace = false;
        bool disabledFace = false;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRoundedRect && it.Paint.Kind == PaintKind.Solid)
            {
                pressedFace |= Math.Abs(it.Paint.Color.R - 245 / 255f) < 0.01f && it.Paint.Color.A > 0.99f;
                disabledFace |= Math.Abs(it.Paint.Color.R - 239 / 255f) < 0.01f && it.Paint.Color.A < 0.5f;
            }
        }

        Assert.True(pressedFace);
        Assert.True(disabledFace);
    }

    [Fact]
    public void ArrowUpAndDownInABuiltTextareaKeepTheGoalColumn()
    {
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("div", GameUiScene.Declaration("display:block;width:300px;height:120px"));
        StyledNode field = tree.AddElement(root, "textarea", GameUiScene.Declaration("display:inline-block;box-sizing:border-box;width:160px;height:80px;padding:2px;border:1px solid #666;font:16px/20px Arial;overflow:hidden;white-space:pre-wrap"));
        tree.SetControl(field, ControlKind.TextArea);
        tree.AddText(field, "line one\nline two");
        var page = new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()) { ViewportWidth = 320, ViewportHeight = 140 });
        var editor = new LiveTextEditor(page, field, multiline: true);
        editor.Focus(0);
        editor.Select(8, 8);
        editor.HandleKey(Ix.Key("Enter"));
        editor.InsertText("new");
        Assert.Equal("line one\nnew\nline two", editor.Value);
        editor.HandleKey(Ix.Key("ArrowUp"));
        Assert.Equal(5, editor.SelectionStart);
        editor.HandleKey(Ix.Key("End"));
        editor.HandleKey(Ix.Key("ArrowDown"));
        Assert.Equal(12, editor.SelectionStart);
    }

    [Fact]
    public void ConstraintValidationRunsBeforeTheSubmitEventAndFocusesTheFirstInvalidControl()
    {
        // HTML §4.10.21.3 "submit": invalid events first (no submit event follows), then the first invalid control takes focus.
        InteractivePage p = Page("<form id=f><input id=a><input id=b required><button id=s>Go</button></form>");
        var log = new List<string>();
        p.Events.AddEventListener(p.DocumentTarget, "submit", e => log.Add("submit"), new EventListenerOptions { Capture = true });
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "b")), "invalid", e => log.Add("invalid"));
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "s"));
        p.HandlePointer(Ix.Move(r.X + 2, r.Y + 2, 1));
        p.HandlePointer(Ix.Down(r.X + 2, r.Y + 2, 2));
        p.HandlePointer(Ix.Up(r.X + 2, r.Y + 2, 3));
        Assert.Equal(["invalid"], log);
        Assert.Equal("b", p.FocusedElement.GetAttribute("id"));
    }

    [Fact]
    public void EnterInASingleLineFieldAsksForALineBreakBeforeSubmitting()
    {
        // Input Events 2 §5: the beforeinput of insertLineBreak comes first; HTML §4.10.21.2: canceling it stops the implicit submission.
        InteractivePage p = Page("<form id=f><input id=a><button id=s>Go</button></form>");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "f")), "submit", e => { log.Add("submit"); e.PreventDefault(); });
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "a")), "beforeinput", e => log.Add(((InputEvent)e).InputType));
        p.Focus(Ix.Id(p, "a"));
        p.HandleKey(Ix.Key("Enter"));
        Assert.Equal(["insertLineBreak", "submit"], log);
    }

    [Fact]
    public void EnterInAnEditedFieldFiresBeforeInputThenChangeAndACanceledBeforeInputSuppressesChange()
    {
        // Input Events 2 §5 and HTML §4.10.21.2 (order probed in Chrome): beforeinput, then change, then submit; canceling beforeinput stops the rest.
        foreach (bool cancel in new[] { false, true })
        {
            InteractivePage p = Page("<input id=a>");
            var log = new List<string>();
            Node a = Ix.Id(p, "a");
            p.Events.AddEventListener(EventTarget.Of(a), "beforeinput", e => { if (((InputEvent)e).InputType == "insertLineBreak") { log.Add("beforeinput"); if (cancel) { e.PreventDefault(); } } });
            p.Events.AddEventListener(EventTarget.Of(a), "change", e => log.Add("change"));
            p.Focus(a);
            p.InsertText("x");
            p.HandleKey(Ix.Key("Enter"));
            Assert.Equal(cancel ? ["beforeinput"] : ["beforeinput", "change"], log);
        }
    }

    [Fact]
    public void ANumberInputWithARangeIsAsWideAsItsWidestBoundPlusTheSpinButton()
    {
        // Widths measured from Chrome (Liberation Sans 13.33 px): 8 px per character, 40 px of padding, border and spin button.
        InteractivePage p = Page("<input id=a type=number min=5 max=10><input id=b type=number min=-100 max=5><input id=c type=number min=0 max=100 step=0.1><input id=d type=number min=0 max=9 step=any><input id=e type=number min=5>");
        Assert.Equal(56, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width, 0.5);
        Assert.Equal(72, p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Width, 0.5);
        Assert.Equal(80, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Width, 0.5);
        Assert.Equal(185, p.Layout.GetBoundingClientRect(Ix.Id(p, "d")).Width, 0.5);
        Assert.Equal(185, p.Layout.GetBoundingClientRect(Ix.Id(p, "e")).Width, 0.5);
    }

    private static string GlyphText(DisplayList list)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.GlyphRun)
            {
                sb.Append(it.GlyphRun.Text).Append(':').Append(string.Join(",", it.GlyphRun.GlyphIds.ToArray())).Append('@').Append(it.GlyphRun.OriginX).Append(',').Append(it.GlyphRun.OriginY).Append('|');
            }
        }

        return sb.ToString();
    }

    [Fact]
    public void ChangingTheSelectedIndexRepaintsTheDropDownLabel()
    {
        // HTML §15.5.x: a drop-down shows its selected option's text; a script's selectedIndex change must reach the retained list.
        InteractivePage p = Page("<select id=s><option>Reader<option>Writer</select>");
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(600, 400) { Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, in options);
        string textBefore = GlyphText(retained.Current);
        Assert.Contains("Reader", textBefore);
        RgbaImage before = DisplayListRasterizer.Render(retained.Current, 600, 400);
        retained.ClearDamage();
        p.SetSelectedIndex(Ix.Id(p, "s"), 1);
        p.Repaint(painter, retained, in options);
        // The damage names the label, so a host that redraws only damage sees the new text.
        Assert.False(retained.Damage.IsEmpty);
        Layout.Rect box = p.Layout.GetBoundingClientRect(Ix.Id(p, "s"));
        Assert.True(retained.Damage.Bounds.X < box.X + 20 && retained.Damage.Bounds.Y < box.Y + box.Height);
        DisplayList fullAfter = new();
        p.Page.Paint(fullAfter);
        Assert.Equal(DisplayListRasterizer.Render(fullAfter, 600, 400).Pixels, DisplayListRasterizer.Render(retained.Current, 600, 400).Pixels);
        Assert.True(!before.Pixels.AsSpan().SequenceEqual(DisplayListRasterizer.Render(fullAfter, 600, 400).Pixels), textBefore + " => " + GlyphText(fullAfter));
        string after = GlyphText(retained.Current);
        Assert.Contains("Writer", after);
        Assert.DoesNotContain("Reader", after);
        DisplayList full = new();
        p.Page.Paint(full);
        Assert.Equal(GlyphText(full), after);
    }

    [Fact]
    public void ChangingTheSelectedIndexOfALiveSelectRepaintsTheDropDownLabel()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><body style='margin:0'><select id=s><option>Reader<option>Writer</select></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        MutableNode sel = default;
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == "s")
            {
                sel = n;
                break;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(300, 200) { Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, in options);
        Assert.Contains("Reader", GlyphText(retained.Current));
        p.SetSelectedIndex(p.NodeOf(sel), 1);
        p.Repaint(painter, retained, in options);
        Assert.Contains("Writer", GlyphText(retained.Current));
        Assert.DoesNotContain("Reader", GlyphText(retained.Current));
    }

    private static int DarkPixels(RgbaImage img, int x0, int y0, int x1, int y1)
    {
        int n = 0;
        for (int y = y0; y <= y1; y++)
        {
            for (int x = x0; x <= x1; x++)
            {
                int o = ((y * img.Width) + x) * 4;
                if (img.Pixels[o] < 200 && img.Pixels[o + 1] < 200)
                {
                    n++;
                }
            }
        }

        return n;
    }

    [Fact]
    public void AStyledDropDownKeepsItsArrowAndATextareaItsResizeHandleUnlessResizeIsNone()
    {
        // CSS UI 4 §6.1: author borders and backgrounds replace the frame, not the arrow of a menu list or the handle of a resizable textarea.
        const string html = "<!doctype html><body style='margin:0;font:14px sans-serif'>"
            + "<select style='position:absolute;left:10px;top:10px;width:200px;border:1px solid #888;background:#eee'><option>Reader</option></select>"
            + "<select style='position:absolute;left:10px;top:40px;width:200px;appearance:none;border:1px solid #888;background:#eee'><option>Reader</option></select>"
            + "<textarea style='position:absolute;left:10px;top:70px;width:200px;height:50px;border:1px solid #888;background:#eee'></textarea>"
            + "<textarea style='position:absolute;left:10px;top:130px;width:200px;height:50px;border:1px solid #888;background:#eee;resize:none'></textarea></body>";
        RgbaImage img = HtmlRender.ToImage(html, new HtmlRenderOptions { Width = 240, Height = 200 });
        Assert.True(DarkPixels(img, 190, 13, 206, 26) > 10, "arrow of a styled drop-down");
        Assert.Equal(0, DarkPixels(img, 190, 43, 206, 54));
        Assert.True(DarkPixels(img, 205, 114, 214, 123) > 4, "handle of a styled textarea");
        Assert.Equal(0, DarkPixels(img, 205, 174, 214, 183));
    }

    private static MutableNode FindById(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        return default;
    }

    private static int RedFills(DisplayList list)
    {
        int n = 0;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind is ItemKind.FillRect or ItemKind.FillRoundedRect && it.Paint.Kind == PaintKind.Solid && it.Paint.Color.R > 0.9f && it.Paint.Color.G < 0.1f)
            {
                n++;
            }
        }

        return n;
    }

    [Fact]
    public void OptionSelectednessSetOnTheNodeRestylesAndRepaintsAListBox()
    {
        // HTML §4.10.10: a script that sets an option's selectedness changes what :checked matches and which rows a list box highlights.
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>option:checked{background:#f00 !important}</style></head><body style='margin:0'><select id=m multiple style='height:60px'><option id=a>A<option id=b selected>B<option id=c>C</select></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        var list = new DisplayList();
        p.Page.Paint(list);
        Assert.Equal(1, RedFills(list));
        FindById(md, "a").Checked = true;
        FindById(md, "b").Checked = false;
        FindById(md, "c").Checked = true;
        InputOutcome outcome = p.Flush();
        Assert.NotEqual(InputOutcome.None, outcome);
        Assert.True(p.IsOptionSelected(p.NodeOf(FindById(md, "a"))));
        Assert.False(p.IsOptionSelected(p.NodeOf(FindById(md, "b"))));
        list = new DisplayList();
        p.Page.Paint(list);
        Assert.Equal(2, RedFills(list));
    }

    [Fact]
    public void OptionSelectednessOfAnInsertedListBoxIsShownToo()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>option:checked{background:#f00 !important}</style></head><body style='margin:0'><div id=root></div></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        FindById(md, "root").SetInnerHtml("<select id=m multiple style='height:60px'><option id=a>A<option id=b selected>B<option id=c>C</select><select id=m2 multiple style='height:60px'><option id=d>D<option id=e>E</select>");
        p.Flush();
        var list = new DisplayList();
        p.Page.Paint(list);
        Assert.Equal(1, RedFills(list));
        FindById(md, "a").Checked = true;
        FindById(md, "b").Checked = false;
        FindById(md, "d").Checked = true;
        FindById(md, "e").Checked = true;
        InputOutcome outcome = p.Flush();
        Assert.NotEqual(InputOutcome.None, outcome);
        list = new DisplayList();
        p.Page.Paint(list);
        Assert.Equal(3, RedFills(list));
        Assert.True(p.IsOptionSelected(p.NodeOf(FindById(md, "e"))));
    }

    [Fact]
    public void ASelectednessChangeShownByAQueryIsStillReportedByTheNextFlush()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><body style='margin:0'><select id=m multiple style='height:60px'><option id=a>A<option id=b>B</select></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        Assert.Equal(InputOutcome.None, p.Flush());
        FindById(md, "b").Checked = true;
        _ = p.GetBoundingClientRect(FindById(md, "m"));
        Assert.NotEqual(InputOutcome.None, p.Flush());
        Assert.Equal(InputOutcome.None, p.Flush());
    }

    [Fact]
    public void SetOptionSelectedHighlightsAListBoxRowAndMovesADropDown()
    {
        InteractivePage p = Page("<select id=m multiple><option id=a>A<option id=b selected>B</select><select id=d><option id=x>X<option id=y>Y</select>");
        Assert.NotEqual(InputOutcome.None, p.SetOptionSelected(Ix.Id(p, "a"), true));
        Assert.True(p.IsOptionSelected(Ix.Id(p, "a")));
        Assert.True(p.IsOptionSelected(Ix.Id(p, "b")));
        Assert.NotEqual(InputOutcome.None, p.SetOptionSelected(Ix.Id(p, "b"), false));
        Assert.False(p.IsOptionSelected(Ix.Id(p, "b")));
        Assert.Equal(InputOutcome.None, p.SetOptionSelected(Ix.Id(p, "b"), false));
        p.SetOptionSelected(Ix.Id(p, "y"), true);
        Assert.Equal(1, p.GetSelectedIndex(Ix.Id(p, "d")));
    }
}
