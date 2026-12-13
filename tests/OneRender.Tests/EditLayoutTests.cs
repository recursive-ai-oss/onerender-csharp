using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// An edit inside a box whose outer size the content cannot change is laid out on that box alone, and the page comes out exactly as a layout of the whole page makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
[ReshapedSplice]
public class EditLayoutTests
{
    private const int W = 600, H = 400;

    private sealed class Clip : ITextClipboard
    {
        public string? Text;

        public string? GetText() => Text;

        public void SetText(string text) => Text = text;
    }

    private static string Rows(int n)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            sb.Append("<div style='height:20px'>Row ").Append(i).Append("</div>");
        }

        return sb.ToString();
    }

    private static InteractivePage Make(string body) => Make(body, out _);

    private static InteractivePage Make(string body, out MutableDocument md, bool classicScrollbars = true)
    {
        string html = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}</style></head><body>" + body + "</body></html>";
        md = MutableDocument.Parse(html);
        return InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = W, ViewportHeight = H, Scrollbars = classicScrollbars ? ScrollbarMode.Classic : ScrollbarMode.Hidden });
    }

    private static string? LastRefusal;

    private static int Contained(InteractivePage p) => p.Page.Updater!.ContainedLayouts;

    // The page as an engine with nothing to reuse lays it out, against what the page holds.
    private static void AssertSameAsFullLayout(InteractivePage p, string what)
    {
        HtmlPage hp = p.Page;
        var fresh = new FragmentTree(hp.Boxes);
        new BlockLayoutEngine().Layout(hp.Boxes, new LayoutInput(W, H, hp.Options.Fonts) { Scrollbars = hp.Options.EffectiveScrollbars }, fresh);
        // A box that was laid out on its own and came out with other fragments leaves free slots behind, so the trees are compared as they are read.
        Assert.True(null == fresh.FirstDifferenceByWalk(hp.Fragments), what + ": " + fresh.FirstDifferenceByWalk(hp.Fragments));
        if (hp.Fragments.ReshapeVersion < 0 && fresh.Count == hp.Fragments.Count)
        {
            Assert.Null(fresh.FirstDifferenceFrom(hp.Fragments));
        }

        Assert.True(hp.Fragments.BoxChainsAgreeWithTree(), what + ": the fragments of a box are not chained in tree order");
    }

    private static void Settle(InteractivePage p, ref double time)
    {
        p.Advance(time += 16);
        _ = p.Page.Fragments;
    }

    // Runs the edit and says whether it was laid out on one box; the result is the same as a full layout either way.
    private static bool Edit(InteractivePage p, Action edit, string what)
    {
        int before = Contained(p);
        edit();
        bool contained = Contained(p) > before;
        AssertSameAsFullLayout(p, what);
        LastRefusal = contained ? null : p.Page.Updater!.ContainedRefusal;
        return contained;
    }

    [Theory]
    [InlineData("<input id=f value='hello world' style='width:120px'>")]
    [InlineData("<input id=f value='hello world'>")]
    [InlineData("<div style='padding:6px'><input id=f value='hello world' style='width:90px;height:30px;border:1px solid #888;padding:2px 8px'></div>")]
    [InlineData("<div style='display:flex;gap:8px'><input id=f value='hello world' style='width:100px;height:28px'><button>Go</button></div>")]
    [InlineData("<p>Name <input id=f value='hello world' style='width:100px'> and more text after the field</p>")]
    public void TypingDeletingAndPastingInAFixedSizeFieldIsLaidOutOnTheFieldAlone(string field)
    {
        InteractivePage p = Make(field + Rows(3000));
        var clip = new Clip { Text = "pasted text that is longer than the field" };
        p.Clipboard = clip;
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        p.SetSelection(f, 3, 3);
        double t = 1000;
        int contained = 0, steps = 0;
        foreach (char c in "typed text that runs past the edge of the field")
        {
            steps++;
            contained += Edit(p, () => p.InsertText(c.ToString(), t += 16), "type " + c) ? 1 : 0;
        }

        for (int i = 0; i < 6; i++)
        {
            steps++;
            contained += Edit(p, () => p.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 }), "backspace") ? 1 : 0;
        }

        steps++;
        contained += Edit(p, () => p.Paste(), "paste") ? 1 : 0;
        steps++;
        contained += Edit(p, () => p.SelectAll(), "select all") ? 1 : 0;
        steps++;
        contained += Edit(p, () => p.InsertText("replaced", t += 16), "replace") ? 1 : 0;
        Assert.True(contained >= steps - 3, $"{contained} of {steps} edits were laid out on the field alone");
    }

    [Fact]
    public void AnEditInAFixedFieldDoesNotLayOutThePage()
    {
        InteractivePage p = Make("<input id=f value='abc' style='width:120px'>" + Rows(5000));
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        p.SetSelection(f, 3, 3);
        p.InsertText("x", 1000);
        int fragments = p.Page.Fragments.Count;
        int reusedBefore = Contained(p);
        p.InsertText("y", 1016);
        Assert.Equal(reusedBefore + 1, Contained(p));
        Assert.Equal(fragments, p.Page.Fragments.Count);
        AssertSameAsFullLayout(p, "type y");
    }

    [Theory]
    [InlineData("<textarea id=f style='width:200px;height:60px'>one\ntwo</textarea>")]
    [InlineData("<textarea id=f rows=3 cols=20>one\ntwo</textarea>")]
    [InlineData("<textarea id=f style='width:200px;height:60px;field-sizing:content'>one\ntwo</textarea>")]
    public void ATextareaIsLaidOutLikeThePageWhateverLinesTheEditAdds(string field)
    {
        InteractivePage p = Make(field + Rows(1500));
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        p.SetSelection(f, 3, 3);
        double t = 1000;
        int contained = 0;
        foreach (string s in new[] { "a", "b", "\n", "c", "wrapping words that run past the edge of the box and keep going", "\n\n", "d" })
        {
            contained += Edit(p, () => p.InsertText(s, t += 16), "textarea " + s) ? 1 : 0;
        }

        for (int i = 0; i < 8; i++)
        {
            contained += Edit(p, () => p.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 }), "backspace") ? 1 : 0;
        }

        Assert.True(contained >= 14, $"{contained} of 15 edits were laid out on the textarea alone");
    }

    [Theory]
    [InlineData("<input id=f value='' style='width:120px'>")]
    [InlineData("<div style='padding:6px'><input id=f value='' style='width:90px;height:30px;border:1px solid #888;padding:2px 8px'></div>")]
    public void TheFirstCharacterIntoAnEmptyFieldAndTheLastOneOutAreLaidOutOnTheFieldAlone(string field)
    {
        InteractivePage p = Make(field + Rows(1500));
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        double t = 1000;
        // The first edit after the page is made lays out in full and records what later ones reuse.
        p.InsertText("z", t += 16);
        p.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 });
        int fragments = p.Page.Fragments.Count;
        for (int round = 0; round < 6; round++)
        {
            Assert.True(Edit(p, () => p.InsertText("a", t += 16), "first character"), "first: " + LastRefusal);
            Assert.True(Edit(p, () => p.InsertText("b", t += 16), "second character"), "second: " + LastRefusal);
            Assert.True(Edit(p, () => p.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 }), "backspace"), "backspace: " + LastRefusal);
            Assert.True(Edit(p, () => p.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 }), "last character out"), "last: " + LastRefusal);
        }

        // Slots of removed fragments are used again: the columns do not grow with every round.
        Assert.True(p.Page.Fragments.Count <= fragments + 4, $"{fragments} fragments grew to {p.Page.Fragments.Count}");
    }

    [Fact]
    public void ATextareaThatGainsAndLosesLinesKeepsTheSlotsItUses()
    {
        InteractivePage p = Make("<textarea id=f style='width:200px;height:60px;display:block'>one</textarea>" + Rows(1000));
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        p.SetSelection(f, 3, 3);
        double t = 1000;
        for (int i = 0; i < 4; i++)
        {
            p.InsertText("\n", t += 16);
        }

        int fragments = p.Page.Fragments.Count;
        for (int round = 0; round < 12; round++)
        {
            Assert.True(Edit(p, () => p.InsertText("\nx", t += 16), "two lines more"), "lines: " + LastRefusal);
            for (int k = 0; k < 2; k++)
            {
                Assert.True(Edit(p, () => p.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 }), "backspace"), "backspace: " + LastRefusal);
            }
        }

        Assert.True(p.Page.Fragments.Count <= fragments + 8, $"{fragments} fragments grew to {p.Page.Fragments.Count}");
    }

    [Fact]
    public void AnInlineTextareaThatEmptiesSitsOnTheLineAsAFullLayoutPutsIt()
    {
        // An inline-block textarea with no text sits on its bottom edge, with text on its last line: emptying it moves it in its line, so the line is laid out again.
        InteractivePage p = Make("<p>Notes <textarea id=f style='width:200px;height:60px'>ab</textarea> after</p>" + Rows(500));
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        p.SetSelection(f, 2, 2);
        double t = 1000;
        p.InsertText("c", t += 16);
        for (int i = 0; i < 3; i++)
        {
            Edit(p, () => p.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 }), "backspace");
        }

        Edit(p, () => p.InsertText("x", t += 16), "first character again");
    }

    [Fact]
    public void AFieldThatChangesTheSizeOfItsBoxIsLaidOutLikeThePage()
    {
        // The field's width is its content, so typing moves what follows it on the line: the paragraph is laid out alone, and the page comes out as a full layout makes it.
        InteractivePage p = Make("<p><input id=f value='ab' style='width:min-content'> after</p>" + Rows(500));
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        p.SetSelection(f, 2, 2);
        double t = 1000;
        foreach (char c in "cdefghij")
        {
            Assert.True(Edit(p, () => p.InsertText(c.ToString(), t += 16), "grow " + c), "grow " + c + ": " + LastRefusal);
        }
    }

    [Fact]
    public void AnEditingHostInAFlowIsLaidOutWithThePage()
    {
        InteractivePage p = Make("<div id=ed contenteditable=true style='width:300px;white-space:pre-wrap'>abc</div>" + Rows(800), out MutableDocument md);
        MutableNode ed = Find(md, "ed");
        p.Focus(ed, FocusReason.Script);
        p.CollapseSelection(ed.FirstChild, 1);
        foreach (char c in "typing in a block that grows with its content")
        {
            Edit(p, () => p.HandleKey(Ix.Key(c.ToString())), "host " + c);
        }

        Edit(p, () => p.HandleKey(Ix.Key("Enter")), "host enter");
    }

    [Fact]
    public void ABoxWithLayoutAndSizeContainmentIsLaidOutOnItsOwn()
    {
        InteractivePage p = Make("<div id=box style='contain:layout;width:200px;height:50px;overflow:hidden'><div id=ed contenteditable=true style='white-space:pre-wrap'>abc</div></div>" + Rows(2000), out MutableDocument md);
        MutableNode ed = Find(md, "ed");
        p.Focus(ed, FocusReason.Script);
        p.CollapseSelection(ed.FirstChild, 1);
        int contained = 0;
        string typed = "typing in a box that keeps its size however much it holds";
        foreach (char c in typed)
        {
            contained += Edit(p, () => p.HandleKey(Ix.Key(c.ToString())), "contained " + c) ? 1 : 0;
        }

        Assert.True(contained >= typed.Length - 2, $"{contained} of {typed.Length} edits were laid out on the box alone");
        Edit(p, () => p.HandleKey(Ix.Key("Enter")), "contained enter");
    }

    [Fact]
    public void AScrollContainerAroundTheFieldKeepsItsRangeCurrent()
    {
        InteractivePage p = Make("<div id=s style='width:250px;height:120px;overflow:auto'><input id=f value='hello' style='width:100px'><div style='height:400px'></div></div>" + Rows(400));
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        p.SetSelection(f, 5, 5);
        double t = 1000;
        foreach (char c in "abcdefghijklmnopqrstuvwxyz")
        {
            Edit(p, () => p.InsertText(c.ToString(), t += 16), "scroller " + c);
        }
    }

    // The page's hit tester, kept current by the refresh after a contained edit, answers as one built from nothing on the same fragments
    // (and, with the cross-check the test run turns on, as the full walk).
    private static void AssertHitsLikeAFreshIndex(InteractivePage p, string what, bool coarse = false)
    {
        HtmlPage hp = p.Page;
        var fresh = new HitTester(hp.Fragments, hp.Scroll, W, H);
        for (double y = 0; y < 90; y += coarse ? 11 : 3)
        {
            for (double x = 0; x < 260; x += coarse ? 23 : 7)
            {
                bool a = p.Hits.HitTest(x, y, out HitResult ra);
                bool b = fresh.HitTest(x, y, out HitResult rb);
                Assert.True(a == b, $"{what}: hit at {x},{y}");
                if (a)
                {
                    Assert.True(ra.Element == rb.Element && ra.TextOffset == rb.TextOffset && ra.LocalX == rb.LocalX && ra.LocalY == rb.LocalY && ra.Fragment.Equals(rb.Fragment), $"{what}: result at {x},{y}");
                }
            }
        }

        // Far down the page, where the index has to skip almost everything.
        for (double y = 100; y < H; y += 41)
        {
            Assert.Equal(fresh.HitTest(30, y, out HitResult fa), p.Hits.HitTest(30, y, out HitResult pa));
            Assert.True(fa.Element == pa.Element, what + ": far hit");
        }
    }

    [Theory]
    [InlineData("<input id=f value='hello world' style='width:120px;height:26px'>")]
    [InlineData("<div style='padding:6px;position:relative'><input id=f value='hello world' style='width:90px;height:30px;border:1px solid #888;padding:2px 8px'><span style='position:absolute;left:60px;top:2px'>tag</span></div>")]
    [InlineData("<div style='overflow:auto;width:200px;height:50px'><textarea id=f style='width:160px;height:40px'>one\ntwo</textarea></div>")]
    [InlineData("<div style='contain:layout;width:200px;height:40px;overflow:hidden'><div id=f style='border:1px solid red' contenteditable=true>abc</div></div>")]
    public void HitTestingAroundAnEditedBoxAnswersLikeAFreshIndex(string field)
    {
        InteractivePage p = Make(field + Rows(900), out MutableDocument md);
        MutableNode host = Find(md, "f");
        bool control = host.TagName == "input" || host.TagName == "textarea";
        double t = 1000;
        if (control)
        {
            Node f = Ix.Id(p, "f");
            p.Focus(f);
            p.SetSelection(f, 3, 3);
        }
        else
        {
            p.Focus(host, FocusReason.Script);
            p.CollapseSelection(host.FirstChild, 1);
        }

        AssertHitsLikeAFreshIndex(p, "before");
        int contained = 0;
        foreach (char c in "typing and deleting around the field")
        {
            int before = Contained(p);
            if (control)
            {
                p.InsertText(c.ToString(), t += 16);
            }
            else
            {
                p.HandleKey(Ix.Key(c.ToString()));
            }

            contained += Contained(p) > before ? 1 : 0;
            AssertHitsLikeAFreshIndex(p, "type " + c);
        }

        for (int i = 0; i < 5; i++)
        {
            p.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 });
            AssertHitsLikeAFreshIndex(p, "backspace");
        }

        Assert.True(contained > 0, "no edit was laid out on the box alone");
        if (control)
        {
            Assert.True(p.Hits.RefreshedInPlace > 0, "the index was always built again in full");
        }
    }

    [Theory]
    [InlineData("<textarea id=f style='width:200px;height:60px;display:block'>one</textarea>")]
    [InlineData("<div style='overflow:auto;width:220px;height:70px'><textarea id=f style='width:200px;height:60px'>one</textarea></div>")]
    [InlineData("<input id=f value='' style='width:120px;height:26px'>")]
    public void HitTestingAfterAFieldGainsAndLosesLinesAnswersLikeAFreshIndex(string field)
    {
        InteractivePage p = Make(field + Rows(900));
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        p.SetSelection(f, 0, 0);
        double t = 1000;
        p.InsertText("z", t += 16);
        p.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 });
        int refreshed = p.Hits.RefreshedInPlace;
        int reshaped = 0;
        // Past 32 lines the unit's lists get bounding trees; the lines go and come back.
        for (int i = 0; i < 70; i++)
        {
            p.InsertText(i % 4 == 3 ? "ab" : "\n", t += 16);
            reshaped += p.Page.Fragments.ReshapeVersion == p.Page.Fragments.Version ? 1 : 0;
            AssertHitsLikeAFreshIndex(p, "grow " + i, coarse: true);
        }

        for (int i = 0; i < 80; i++)
        {
            p.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 });
            reshaped += p.Page.Fragments.ReshapeVersion == p.Page.Fragments.Version ? 1 : 0;
            AssertHitsLikeAFreshIndex(p, "shrink " + i, coarse: true);
        }

        if (!field.StartsWith("<input", StringComparison.Ordinal))
        {
            Assert.True(reshaped >= 10, "the text area never changed its set of fragments");
        }

        Assert.True(p.Hits.RefreshedInPlace - refreshed >= reshaped / 2, $"{p.Hits.RefreshedInPlace - refreshed} refreshes in place for {reshaped} reshapes");
    }

    private static MutableNode Find(MutableDocument md, string id)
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
}
