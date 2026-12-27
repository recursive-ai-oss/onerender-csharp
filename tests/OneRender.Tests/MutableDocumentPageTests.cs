using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Image;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>An interactive page that follows a mutable document: structural edits are shown in place, equal to a fresh page, and keep state.</summary>
public class MutableDocumentPageTests
{
    // Flex, grid, floats, a list with structural selectors, :empty, a scroll container, a form.
    private const string Head =
        "<!DOCTYPE html><html><head><style>" +
        "html,body{margin:0}*{box-sizing:border-box}body{font:14px Liberation Sans}" +
        "#flex{display:flex;gap:7px}#flex>div{flex:1 1 30%;height:30px;background:#9c9}" +
        "#grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(90px,1fr));gap:5px}#grid>div{height:20px;background:#99c}" +
        "#fl{overflow:hidden}.f{float:left;width:33.3%;height:25px;background:#c99}" +
        "ul{margin:0;padding-left:20px}li:nth-child(odd){background:#eef}li:first-child{font-weight:bold}li+li{color:#333}li:last-child{border-bottom:1px solid #000}" +
        "#e:empty{height:9px;background:#fcc}.on{background:#ffd}.hi{color:#a00}" +
        "#scroller{height:60px;overflow:auto;width:40%;background:#fff}#scroller>div{height:30px;background:#ffd}" +
        ".row:hover{background:#def}#t:focus-visible{outline:2px solid #f0f}" +
        "</style></head><body>";

    private const string Pseudo = "<style>#list li::before{content:'> '}</style>";

    private const string Body =
        "<div id=flex><div>a</div><div>b</div><div>c</div></div>" +
        "<div id=grid><div>1</div><div>2</div><div>3</div></div>" +
        "<div id=fl><div class=f></div><div class=f></div></div>" +
        "<ul id=list><li>one</li><li>two</li><li>three</li></ul>" +
        "<div id=e></div>" +
        "<div id=scroller><div>s1</div><div>s2</div><div>s3</div><div>s4</div><div>s5</div></div>" +
        "<form id=form><input id=t value=hello><input id=c type=checkbox><input id=c2 type=checkbox checked></form>" +
        "<div id=tail>tail</div></body></html>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 400 };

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

    private static (MutableDocument Doc, InteractivePage Page) Make(string head, string body)
    {
        MutableDocument md = MutableDocument.Parse(head + body);
        return (md, InteractivePage.Create(md, Options()));
    }

    private static string Describe(InteractivePage p) => p.Page.Styled.Dump() + "\n--\n" + p.Page.Boxes.Dump() + "\n--\n" + p.Page.Fragments.Dump();

    // The page must equal one created from the same snapshot (and so from its serialization, when markup can express the tree).
    private static void AssertSameAsFresh(InteractivePage p, MutableDocument md, string where)
    {
        p.Flush();
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
        string a = Describe(p), b = Describe(fresh);
        if (!string.Equals(a, b, StringComparison.Ordinal))
        {
            string[] x = a.Split('\n'), y = b.Split('\n');
            int n = 0;
            while (n < x.Length && n < y.Length && x[n] == y[n])
            {
                n++;
            }

            Assert.Fail($"{where}: first difference at line {n}\n incremental: {(n < x.Length ? x[n] : "(end)")}\n fresh:       {(n < y.Length ? y[n] : "(end)")}");
        }

        var la = new DisplayList();
        var lb = new DisplayList();
        p.Page.Paint(la);
        fresh.Page.Paint(lb);
        Assert.True(la.Count == lb.Count, where + ": display list length " + la.Count + " vs " + lb.Count);
        for (int k = 0; k < la.Count; k++)
        {
            Assert.True(la[k].Kind == lb[k].Kind && la[k].ContentHash == lb[k].ContentHash && la[k].ContextHash == lb[k].ContextHash && la[k].RootBounds == lb[k].RootBounds,
                where + ": item " + k + " " + la[k].Kind + " " + la[k].RootBounds + " vs " + lb[k].RootBounds);
        }
    }

    [Fact]
    public void ImageAttributesAndPseudoElementRulesAreShownWithoutBuildingThePageAgain()
    {
        const string body = "<style>.on::before{content:'on '}.k::after{content:attr(data-v)}.red::before{color:red}p::before{content:'* '}.h{display:none}.blue{color:blue}</style>" +
            "<p id=a>a</p><p id=b class=k data-v=1>b</p><div>m<div id=c><p>c</p></div></div><img id=i src=x.png width=10 height=10 alt=i></body></html>";
        (MutableDocument md, InteractivePage p) = Make("<!DOCTYPE html><html><head></head><body>", body);
        void Set(string id, string name, string value, string where)
        {
            Find(md, id).SetAttribute(name, value);
            AssertSameAsFresh(p, md, where);
        }

        Set("a", "class", "blue", "element color");
        Set("c", "class", "h", "display none first");
        Set("c", "class", "", "display back first");
        Set("a", "class", "red", "style of a box");
        Set("b", "data-v", "2", "attr()");
        Set("c", "class", "on", "a box appears");
        Set("c", "class", "h", "display none");
        Set("c", "class", "on", "display back");
        Set("i", "src", "y.png", "image source");
        Set("i", "width", "30", "image width");
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Fact]
    public void HiddenContentComesAndGoesInPlaceOnAPageThatCounts()
    {
        const string body = "<style>body{counter-reset:n}p{counter-increment:n}p::before{content:counter(n)}.gone{display:none}</style><p>a</p><div id=d><p>b</p></div></body></html>";
        (MutableDocument md, InteractivePage p) = Make("<!DOCTYPE html><html><head></head><body>", body);
        MutableNode d = Find(md, "d");
        MutableNode script = md.CreateElement("script");
        d.AppendChild(script);
        MutableNode hidden = md.CreateElement("p");
        hidden.SetAttribute("class", "gone");
        d.InsertBefore(hidden, d.FirstChild);
        AssertSameAsFresh(p, md, "inserted");
        script.Remove();
        hidden.Remove();
        AssertSameAsFresh(p, md, "removed");
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);

        d.AppendChild(md.CreateElement("p"));
        AssertSameAsFresh(p, md, "counted");
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Fact]
    public void InsertingARemovingAMovingAndEditingTextAreShownInPlaceAndEqualAFreshPage()
    {
        (MutableDocument md, InteractivePage p) = Make(Head, Body);
        AssertSameAsFresh(p, md, "start");
        MutableNode list = Find(md, "list");
        MutableNode li = md.CreateElement("li");
        li.AppendChild(md.CreateTextNode("new"));
        list.InsertBefore(li, list.FirstChild.NextSibling);
        AssertSameAsFresh(p, md, "insert");
        list.RemoveChild(list.LastChild);
        AssertSameAsFresh(p, md, "remove");
        MutableNode flex = Find(md, "flex");
        flex.AppendChild(list.FirstChild);
        AssertSameAsFresh(p, md, "move");
        md.CreateTextNode("x");
        list.FirstChild.FirstChild.SetData("changed text");
        AssertSameAsFresh(p, md, "text");
        Find(md, "e").AppendChild(md.CreateTextNode("not empty any more"));
        AssertSameAsFresh(p, md, "empty selector");
        Find(md, "grid").SetInnerHtml("<div>x</div><div>y</div><span>z</span>");
        AssertSameAsFresh(p, md, "innerHTML");
        Find(md, "grid").ToggleClass("on");
        Find(md, "tail").SetAttribute("title", "t");
        Find(md, "fl").SetStyleProperty("height", "40px");
        AssertSameAsFresh(p, md, "class, attribute, style");
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
        Assert.True(p.MutationFlushCount >= 7);
    }

    // The parser moves content out of a table and reparents misnested formatting elements, so it creates these nodes out of tree order. The
    // first change after parsing adds and removes no node, and the page must still follow each one by where it now is.
    [Theory]
    [InlineData("<table><tr><td id=t>y</td></tr><a>x</a></table>")]
    [InlineData("<b><p id=t>x</b>y</p><i>z</i>")]
    public void TheFirstAttributeChangeOnMarkupTheParserReordersIsShown(string body)
    {
        (MutableDocument md, InteractivePage p) = Make("<!DOCTYPE html>", body);
        Find(md, "t").SetAttribute("style", "text-align: right; color: red");
        AssertSameAsFresh(p, md, "style attribute");
    }

    [Fact]
    public void SeveralCommitsBetweenFlushesAreMerged()
    {
        (MutableDocument md, InteractivePage p) = Make(Head, Body);
        MutableNode list = Find(md, "list");
        for (int i = 0; i < 5; i++)
        {
            MutableNode li = md.CreateElement("li");
            li.AppendChild(md.CreateTextNode("n" + i));
            list.AppendChild(li);
            md.Commit();
        }

        list.RemoveChild(list.FirstChild);
        md.Commit();
        Assert.True(p.HasPendingChanges);
        AssertSameAsFresh(p, md, "merged");
        Assert.Equal(1, p.MutationFlushCount);
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Fact]
    public void ListenersFocusHoverScrollAndFormStateSurviveEdits()
    {
        (MutableDocument md, InteractivePage p) = Make(Head, Body);
        MutableNode two = Find(md, "list").FirstChild.NextSibling;
        int clicks = 0;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(two)), "click", _ => clicks++);
        MutableNode input = Find(md, "t");
        p.Focus(p.NodeOf(input));
        p.SetValue(p.NodeOf(input), "typed");
        MutableNode box = Find(md, "c");
        p.SetChecked(p.NodeOf(box), true);
        MutableNode scroller = Find(md, "scroller");
        p.ScrollElementTo(p.NodeOf(scroller), 0, 25);
        Assert.Equal(25, p.Layout.ScrollTop(p.NodeOf(scroller)));

        // Edits above everything renumber every node.
        MutableNode flex = Find(md, "flex");
        for (int i = 0; i < 3; i++)
        {
            MutableNode d = md.CreateElement("div");
            d.AppendChild(md.CreateTextNode("added" + i));
            flex.InsertBefore(d, flex.FirstChild);
        }

        md.DocumentElement.LastChild.InsertBefore(md.CreateElement("p"), md.DocumentElement.LastChild.FirstChild);
        p.Flush();
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
        Assert.Equal(input, p.MutableNodeOf(p.FocusedElement));
        Assert.Equal("typed", p.GetValue(p.NodeOf(input)));
        Assert.True(p.IsChecked(p.NodeOf(box)));
        Assert.Equal(25, p.Layout.ScrollTop(p.NodeOf(scroller)));
        Node target = p.NodeOf(two);
        Assert.False(target.IsNull);
        p.Click(target, 0);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void ARemovedNodeThatComesBackKeepsItsFormStateAndListeners()
    {
        (MutableDocument md, InteractivePage p) = Make(Head, Body);
        MutableNode box = Find(md, "c");
        MutableNode form = Find(md, "form");
        int clicks = 0;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(box)), "click", _ => clicks++);
        p.SetChecked(p.NodeOf(box), true);
        form.RemoveChild(box);
        p.Flush();
        Assert.True(p.NodeOf(box).IsNull);
        form.AppendChild(box);
        p.Flush();
        Assert.True(p.IsChecked(p.NodeOf(box)));
        p.Click(p.NodeOf(box), 0);
        Assert.Equal(1, clicks);
        Assert.False(p.IsChecked(p.NodeOf(box)));
    }

    [Fact]
    public void ARemovedFocusedElementLosesFocusAndFiresBlur()
    {
        (MutableDocument md, InteractivePage p) = Make(Head, Body);
        MutableNode input = Find(md, "t");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(input)), "blur", _ => log.Add("blur"));
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(input)), "focusout", _ => log.Add("focusout"));
        p.Focus(p.NodeOf(input));
        input.Remove();
        p.Flush();
        Assert.True(p.FocusedElement.IsNull);
        Assert.Equal(["blur", "focusout"], log);
        AssertSameAsFresh(p, md, "after removing focus");
    }

    [Fact]
    public void FocusByMutableNodeWorksForANodeInsertedInTheSameTransactionAndFiresEventsWithRelatedTargets()
    {
        (MutableDocument md, InteractivePage p) = Make(Head, Body);
        MutableNode first = Find(md, "t");
        Assert.True((p.Focus(first) & InputOutcome.FocusChanged) != 0);
        Assert.Equal(first, p.FocusedMutableNode);

        MutableNode added = md.CreateElement("input");
        added.SetAttribute("id", "added");
        Find(md, "form").AppendChild(added);
        Assert.True(p.HasPendingChanges);

        var log = new List<string>();
        void Watch(MutableNode m)
        {
            foreach (string type in new[] { "blur", "focusout", "focus", "focusin" })
            {
                string t = type;
                p.Events.AddEventListener(EventTarget.Of(p.NodeOf(m)), t, e =>
                {
                    Node related = ((FocusEvent)e).RelatedTarget.Node;
                    log.Add(t + ":" + (related.IsNull ? "-" : related.GetAttribute("id")));
                });
            }
        }

        Watch(first);
        Watch(added);
        Assert.True((p.Focus(added, FocusReason.Keyboard) & InputOutcome.FocusChanged) != 0);
        Assert.Equal(["blur:added", "focusout:added", "focus:t", "focusin:t"], log);
        Assert.Equal(added, p.FocusedMutableNode);
        Assert.True(p.Focus(added) == InputOutcome.None);

        log.Clear();
        Assert.True((p.Focus(first) & InputOutcome.FocusChanged) != 0);
        Assert.Equal(["blur:t", "focusout:t", "focus:added", "focusin:added"], log);

        log.Clear();
        Assert.True((p.Focus(default(MutableNode)) & InputOutcome.FocusChanged) != 0);
        Assert.Equal(["blur:-", "focusout:-"], log);
        Assert.True(p.FocusedMutableNode.IsNull);
        AssertSameAsFresh(p, md, "after focus changes");
    }

    [Fact]
    public void FocusByMutableNodeIgnoresUnattachedReleasedAndForeignNodes()
    {
        (MutableDocument md, InteractivePage p) = Make(Head, Body);
        MutableNode loose = md.CreateElement("input");
        Assert.Equal(InputOutcome.None, p.Focus(loose));

        MutableNode input = Find(md, "t");
        input.Remove();
        p.ReleaseState(input);
        Assert.Equal(InputOutcome.None, p.Focus(input));

        MutableDocument other = MutableDocument.Parse("<!DOCTYPE html><html><body><input id=x></body></html>");
        Assert.Equal(InputOutcome.None, p.Focus(Find(other, "x")));
        Assert.True(p.FocusedMutableNode.IsNull);
    }

    [Fact]
    public void AQueryWithPendingEditsEqualsTheAnswerAfterTheFlushAndCostsNothingWhenNothingIsPending()
    {
        (MutableDocument md, InteractivePage p) = Make(Head, Body);
        MutableNode tail = Find(md, "tail");
        Rect before = p.GetBoundingClientRect(tail);
        MutableNode flex = Find(md, "flex");
        MutableNode d = md.CreateElement("div");
        d.SetStyleProperty("height", "100px");
        Find(md, "list").InsertBefore(d, Find(md, "list").FirstChild);
        Assert.True(p.HasPendingChanges);
        Rect during = p.GetBoundingClientRect(tail);
        Assert.False(p.HasPendingChanges);
        Assert.Equal(before.Y + 100, during.Y, 3);
        Assert.Equal(during, p.GetBoundingClientRect(tail));
        Assert.Equal(p.OffsetHeight(flex), p.OffsetHeight(flex));
        Rect dr = p.GetBoundingClientRect(d);
        Assert.Equal(d, p.MutableElementFromPoint(dr.X + 2, dr.Y + 50));

        // Warm up, then measure the no-edit query.
        for (int i = 0; i < 4; i++)
        {
            p.GetBoundingClientRect(tail);
            p.OffsetWidth(tail);
        }

        TestSupport.Allocation.AssertZero(() =>
        {
            p.GetBoundingClientRect(tail);
            p.OffsetWidth(tail);
        }, "layout queries with no pending edit", warmup: 4, iterations: 100);
    }

    [Fact]
    public void ValueSheetAndControlChangesEqualAFreshPage()
    {
        (MutableDocument md, InteractivePage p) = Make(Head, Body);
        Find(md, "t").SetAttribute("value", "other");
        AssertSameAsFresh(p, md, "value attribute");
        Assert.Equal(0, p.MutationRebuildCount);
        MutableNode st = md.CreateElement("style");
        st.AppendChild(md.CreateTextNode(".hi{color:#0a0}#tail{color:#a00}"));
        md.DocumentElement.FirstChild.AppendChild(st);
        Find(md, "tail").AddClass("hi");
        AssertSameAsFresh(p, md, "style sheet");
        Assert.Equal(0, p.MutationRebuildCount);
        Find(md, "form").AppendChild(md.CreateElement("input"));
        AssertSameAsFresh(p, md, "control inserted");
    }

    [Fact]
    public void HoverAndARunningTransitionSurviveAnInsertAboveThem()
    {
        string head = Head.Replace("</style>", ".box{width:100px;height:20px;background:#00f;transition:width 1000ms linear}.box.wide{width:300px}</style>", StringComparison.Ordinal);
        (MutableDocument md, InteractivePage p) = Make(head, "<ul id=list><li class=row>one</li><li class=row>two</li></ul><div id=b class=box></div></body></html>");
        MutableNode two = Find(md, "list").LastChild;
        Rect r = p.GetBoundingClientRect(two);
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = r.X + 3, Y = r.Y + 3, Time = 1 });
        Assert.Equal(two, p.MutableNodeOf(p.HoveredElement));
        MutableNode box = Find(md, "b");
        p.Advance(0);
        box.AddClass("wide");
        p.Advance(1);
        p.Advance(500);
        Assert.True(p.OffsetWidth(box) > 100 && p.OffsetWidth(box) < 300);

        MutableNode one = Find(md, "list").FirstChild;
        MutableNode li = md.CreateElement("li");
        li.SetAttribute("class", "row");
        li.AppendChild(md.CreateTextNode("first"));
        Find(md, "list").PrependChild(li);
        p.Advance(750);
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
        // The rows moved down under a still pointer, so the hover follows the pointer to the row that is there now, as after a scroll.
        Assert.Equal(one, p.MutableNodeOf(p.HoveredElement));
        Assert.InRange(p.OffsetWidth(box), 249, 251);
        p.Advance(1000);
        Assert.Equal(300, p.OffsetWidth(box));
    }

    [Fact]
    public void AListenerThatEditsAndQueriesWhileAnEventIsDispatchedKeepsDispatching()
    {
        (MutableDocument md, InteractivePage p) = Make(Head, Body);
        MutableNode flex = Find(md, "flex");
        MutableNode first = flex.FirstChild;
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(first)), "click", _ =>
        {
            MutableNode d = md.CreateElement("div");
            d.AppendChild(md.CreateTextNode("new"));
            flex.InsertBefore(d, flex.FirstChild);
            log.Add("first " + p.OffsetWidth(first));
        });
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(flex)), "click", e => log.Add("bubbled to " + p.MutableNodeOf(e.CurrentTarget.Node).LocalName));
        p.Click(p.NodeOf(first), 0);
        Assert.Equal(2, log.Count);
        Assert.StartsWith("first ", log[0], StringComparison.Ordinal);
        Assert.Equal("bubbled to div", log[1]);
        AssertSameAsFresh(p, md, "after listener edit");
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Fact]
    public void EditsThatCancelOutCostNoRelayoutAndAReleasedRemovedNodeIsStillRemoved()
    {
        (MutableDocument md, InteractivePage p) = Make(Head, Body);
        MutableNode list = Find(md, "list");
        int generation = p.Generation;
        MutableNode temp = md.CreateElement("li");
        list.AppendChild(temp);
        md.Commit();
        list.RemoveChild(temp);
        md.Commit();
        p.Flush();
        Assert.Equal(generation, p.Generation);
        Assert.False(p.HasPendingChanges);
        Assert.Equal(0, p.MutationFlushCount);
        AssertSameAsFresh(p, md, "cancelled out");

        // Released after the flush or before it, the node costs nothing more: the page stays in place.
        MutableNode victim = list.FirstChild.NextSibling;
        list.RemoveChild(victim);
        p.Flush();
        md.Release(victim);
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
        AssertSameAsFresh(p, md, "released after");
        MutableNode early = list.FirstChild.NextSibling;
        list.RemoveChild(early);
        md.Release(early);
        p.Flush();
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
        AssertSameAsFresh(p, md, "released before");

        // The page takes commits made with edits pending, and the next query commits what is pending.
        list.AppendChild(md.CreateElement("li"));
        Assert.True(p.HasPendingChanges);
        Assert.True(p.OffsetHeight(list) > 0);
        Assert.False(p.HasPendingChanges);
    }

    [Fact]
    public void AClickListenerThatInsertsAnOverlayAndQueriesItGetsTheHoverMoveWithoutBreakingItsOwnEvent()
    {
        (MutableDocument md, InteractivePage p) = Make(Head, Body);
        MutableNode target = Find(md, "tail");
        Rect r = p.GetBoundingClientRect(target);
        double x = r.X + 2, y = r.Y + 2;
        p.HandlePointer(Ix.Move(x, y));

        MutableNode overlay = md.CreateElement("div");
        overlay.SetAttribute("id", "overlay");
        overlay.SetAttribute("style", "position:fixed;inset:0");
        var log = new List<string>();
        bool after = false;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(target)), "click", _ =>
        {
            md.Root.LastChild.LastChild.AppendChild(overlay);
            Rect box = p.GetBoundingClientRect(overlay);
            log.Add("queried:" + (int)box.Width);
            after = true;
        });
        p.Events.AddEventListener(EventTarget.Window, "pointerover", e => log.Add("over:" + ((PointerEvent)e).Type + ":" + Ix.IdOf(e.Target.Node)));
        p.Events.AddEventListener(EventTarget.Window, "pointerenter", e => log.Add("enter:" + Ix.IdOf(e.Target.Node)));
        p.Events.ListenerExceptionHandler = (ex, _, _) => log.Add("EXCEPTION " + ex.Message);

        p.HandlePointer(Ix.Down(x, y));
        p.HandlePointer(Ix.Up(x, y));
        Assert.True(after);
        Assert.DoesNotContain(log, l => l.StartsWith("EXCEPTION", StringComparison.Ordinal));
        Assert.Equal(0, p.Events.ListenerExceptionCount);
        Assert.Equal("overlay", Ix.IdOf(p.HoveredElement));
        Assert.Single(log.FindAll(l => l.StartsWith("over:", StringComparison.Ordinal) && l.EndsWith("overlay", StringComparison.Ordinal)));
        Assert.Contains("queried:500", log);
    }

    [Fact]
    public void ReorderingTheTextOfAStyleElementEqualsAFreshPage()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style id=s>#a{height:10px}</style></head><body><div id=a>x</div></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode style = Find(md, "s");
        style.AppendChild(md.CreateTextNode("#a{height:30px}"));
        p.Flush();
        int rebuilds = p.MutationRebuildCount;
        style.InsertBefore(style.LastChild, style.FirstChild);
        p.Flush();
        Assert.Equal(rebuilds, p.MutationRebuildCount);
        AssertSameAsFresh(p, md, "style text reordered");
    }

    private static void RandomEdits(MutableDocument md, Random rng, string[] containers)
    {
        MutableNode c = Find(md, containers[rng.Next(containers.Length)]);
        switch (rng.Next(8))
        {
            case 0:
            case 1:
            {
                MutableNode n = md.CreateElement(c.LocalName == "ul" ? "li" : rng.Next(3) == 0 ? "span" : "div");
                if (rng.Next(3) > 0)
                {
                    n.AppendChild(md.CreateTextNode("t" + rng.Next(100)));
                }

                if (rng.Next(3) == 0)
                {
                    n.SetAttribute("class", rng.Next(2) == 0 ? "f" : "on");
                }

                c.InsertBefore(n, Nth(c, rng.Next(CountChildren(c) + 1)));
                break;
            }

            case 2:
                if (CountChildren(c) > 0)
                {
                    c.RemoveChild(Nth(c, rng.Next(CountChildren(c))));
                }

                break;
            case 3:
            {
                MutableNode to = Find(md, containers[rng.Next(containers.Length)]);
                if (CountChildren(c) > 0 && !IsInside(to, Nth(c, 0)))
                {
                    MutableNode m = Nth(c, rng.Next(CountChildren(c)));
                    if (!IsInside(to, m))
                    {
                        to.InsertBefore(m, Nth(to, rng.Next(CountChildren(to) + 1)));
                    }
                }

                break;
            }

            case 4:
                foreach (MutableNode k in c.Children)
                {
                    if (k.Kind == NodeKind.Text || (!k.FirstChild.IsNull && k.FirstChild.Kind == NodeKind.Text))
                    {
                        (k.Kind == NodeKind.Text ? k : k.FirstChild).SetData("text " + rng.Next(1000));
                        break;
                    }
                }

                break;
            case 5:
                if (CountChildren(c) > 0 && Nth(c, rng.Next(CountChildren(c))) is { Kind: NodeKind.Element } k5)
                {
                    k5.ToggleClass(rng.Next(2) == 0 ? "on" : "hi");
                }

                break;
            case 6:
                if (CountChildren(c) > 0 && Nth(c, 0).Kind == NodeKind.Element)
                {
                    MutableNode k = Nth(c, rng.Next(CountChildren(c)));
                    if (k.Kind == NodeKind.Element)
                    {
                        if (rng.Next(2) == 0)
                        {
                            k.SetStyleProperty("height", rng.Next(10, 50) + "px");
                        }
                        else
                        {
                            k.SetAttribute("data-x", "v" + rng.Next(5));
                        }
                    }
                }

                break;
            default:
                if (c.LocalName != "ul" && rng.Next(4) == 0)
                {
                    c.SetInnerHtml("<div>a</div><span>b</span>");
                }

                break;
        }
    }

    private static int CountChildren(MutableNode n)
    {
        int k = 0;
        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            k++;
        }

        return k;
    }

    private static MutableNode Nth(MutableNode n, int i)
    {
        MutableNode c = n.FirstChild;
        while (i-- > 0 && !c.IsNull)
        {
            c = c.NextSibling;
        }

        return c;
    }

    private static bool IsInside(MutableNode container, MutableNode moved)
    {
        for (MutableNode a = container; !a.IsNull; a = a.Parent)
        {
            if (a.Equals(moved))
            {
                return true;
            }
        }

        return false;
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, true)]
    [InlineData(5, true)]
    public void SeededRandomStructuralEditsEqualAFreshPage(int seed, bool generatedContent)
    {
        (MutableDocument md, InteractivePage p) = Make(generatedContent ? Head.Replace("</head>", Pseudo + "</head>", StringComparison.Ordinal) : Head, Body);
        var rng = new Random(seed);
        string[] containers = ["flex", "grid", "fl", "list", "e", "scroller", "tail"];
        for (int step = 0; step < 60; step++)
        {
            int edits = rng.Next(1, 4);
            for (int k = 0; k < edits; k++)
            {
                RandomEdits(md, rng, containers);
                if (rng.Next(4) == 0)
                {
                    md.Commit();
                }
            }

            if (rng.Next(3) == 0)
            {
                // A query in the middle of the edits.
                p.OffsetHeight(Find(md, "tail"));
            }

            AssertSameAsFresh(p, md, $"seed {seed} step {step}");
        }

        if (!generatedContent)
        {
            Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
        }
    }
}
