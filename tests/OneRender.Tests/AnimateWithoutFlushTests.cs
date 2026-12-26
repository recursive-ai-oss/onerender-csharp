using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// <c>Animate</c> does no styling or layout: the animation reaches its element at the next update, also one that was made or inserted since the
/// last, and the page then equals a fresh one with the same animation.
/// </summary>
public class AnimateWithoutFlushTests
{
    private const string Html =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:14px Liberation Sans}" +
        ".k{display:block;width:40px;height:10px;background:#9c9}#gen::before{content:'x';display:block;width:30px}</style></head>" +
        "<body><div id=host></div><div id=list><p id=a class=k></p></div><p id=gen></p></body></html>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    private static AnimationKeyframe[] Grow() => [new AnimationKeyframe().Set("width", "100px"), new AnimationKeyframe().Set("width", "200px")];

    private static AnimationTiming Second() => new() { Duration = 1000, Fill = AnimationFill.Both };

    private static (MutableDocument, InteractivePage) Make()
    {
        MutableDocument md = MutableDocument.Parse(Html);
        return (md, InteractivePage.Create(md, Options()));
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

            if (n.Kind == NodeKind.Element && !n.ShadowRoot.IsNull)
            {
                stack.Push(n.ShadowRoot);
            }
        }

        return default;
    }

    private static MutableNode Box(MutableDocument md, string id)
    {
        MutableNode n = md.CreateElement("div");
        n.SetAttribute("id", id);
        n.SetAttribute("class", "k");
        return n;
    }

    // A shadow tree made and animated before the page has seen either.
    private static MutableNode Attach(MutableDocument md)
    {
        MutableNode root = Find(md, "host").AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        MutableNode inner = md.CreateElement("div");
        inner.SetAttribute("id", "in");
        inner.SetAttribute("style", "height:20px;width:40px;background:#c99");
        root.AppendChild(inner);
        return inner;
    }

    private static void AssertSame(InteractivePage p, InteractivePage fresh, string where)
    {
        static string Describe(InteractivePage q) => q.Page.Styled.Dump() + "\n--\n" + q.Page.Boxes.Dump() + "\n--\n" + q.Page.Fragments.Dump();
        string a = Describe(p), b = Describe(fresh);
        Assert.True(a == b, where + "\n" + a + "\n==\n" + b);
        var la = new DisplayList();
        var lb = new DisplayList();
        p.Page.Paint(la);
        fresh.Page.Paint(lb);
        Assert.Equal(lb.Count, la.Count);
        for (int k = 0; k < la.Count; k++)
        {
            Assert.True(la[k].Kind == lb[k].Kind && la[k].ContentHash == lb[k].ContentHash && la[k].RootBounds == lb[k].RootBounds, where + ": item " + k);
        }
    }

    [Theory]
    [InlineData(PseudoElementTarget.None)]
    [InlineData(PseudoElementTarget.Before)]
    public void AnElementNewSinceTheLastUpdateIsAnimatedWithoutAFlush(PseudoElementTarget pseudo)
    {
        (MutableDocument md, InteractivePage p) = Make();
        p.Advance(0);
        int flushes = p.MutationFlushCount;

        MutableNode inner = Attach(md);
        MutableNode made = Box(md, "new");
        Find(md, "list").AppendChild(made);
        MutableNode gen = Find(md, "gen");
        PageAnimation a = p.Animate(inner, Grow(), Second());
        PageAnimation b = p.Animate(made, Grow(), Second());
        PageAnimation c = p.Animate(gen, pseudo, Grow(), Second());

        Assert.True(a.Pending && double.IsNaN(a.StartTime));
        Assert.Equal(AnimationPlayState.Running, a.PlayState);
        Assert.Equal(0, a.CurrentTime);
        Assert.Equal(pseudo, c.PseudoElement);
        Assert.Equal(flushes, p.MutationFlushCount);
        Assert.True(p.HasPendingChanges);
        Assert.True(p.NextAnimationFrameTime <= p.AnimationTime);

        p.Advance(100);
        p.Advance(600);
        Assert.Equal(100, a.StartTime);
        Assert.Equal(500, b.CurrentTime);

        MutableDocument copy = MutableDocument.Create(md.Snapshot().Document);
        InteractivePage fresh = InteractivePage.Create(copy, Options());
        fresh.Advance(0);
        fresh.Animate(Find(copy, "in"), Grow(), Second());
        fresh.Animate(Find(copy, "new"), Grow(), Second());
        fresh.Animate(Find(copy, "gen"), pseudo, Grow(), Second());
        fresh.Advance(100);
        fresh.Advance(600);
        AssertSame(p, fresh, "after two frames");
        Assert.Equal("150px", p.GetAnimatedValue(inner, "width"));
    }

    [Fact]
    public void OperationsOnAnAnimationNotYetAppliedDoNotFlush()
    {
        (MutableDocument md, InteractivePage p) = Make();
        int flushes = p.MutationFlushCount;
        MutableNode made = Box(md, "new");
        Find(md, "list").AppendChild(made);
        PageAnimation a = p.Animate(made, Grow(), Second(), play: false);
        a.Play();
        a.CurrentTime = 250;
        a.Pause();
        PageAnimation b = p.Animate(made, Grow(), Second());
        b.Cancel();
        Assert.Equal(AnimationPlayState.Idle, b.PlayState);
        Assert.Equal(flushes, p.MutationFlushCount);

        Assert.False(a.Target.IsNull);
        Assert.Equal(flushes + 1, p.MutationFlushCount);
        Assert.Equal("125px", p.GetAnimatedValue(made, "width"));
    }

    [Fact]
    public void AnElementInsertedBeforeTheUpdateIsAnimatedAndOneThatIsNotKeepsItsAnimation()
    {
        (MutableDocument md, InteractivePage p) = Make();
        p.Advance(0);
        MutableNode later = Box(md, "later");
        MutableNode never = Box(md, "never");
        MutableNode gone = Find(md, "a");
        PageAnimation a = p.Animate(later, Grow(), Second());
        PageAnimation b = p.Animate(never, Grow(), Second());
        PageAnimation c = p.Animate(gone, Grow(), Second());
        Find(md, "list").AppendChild(later);
        gone.Remove();
        p.Advance(16);

        Assert.Equal("100px", p.GetAnimatedValue(later, "width"));
        Assert.False(a.Target.IsNull);
        Assert.True(b.Target.IsNull && c.Target.IsNull);
        Assert.Equal(never, b.TargetElement);
        Assert.Equal(gone, c.TargetElement);
        Assert.Equal(later, a.TargetElement);
        Assert.DoesNotContain(b, p.GetAnimations());
        p.Advance(2000);
        Assert.Equal(AnimationPlayState.Finished, b.PlayState);
        Assert.True(b.FinishedPromiseResolved && c.FinishedPromiseResolved);

        // The fill is still in force, so it applies from the insertion.
        Find(md, "list").AppendChild(never);
        p.Flush();
        Assert.Equal("200px", p.GetAnimatedValue(never, "width"));
        Assert.False(b.Target.IsNull);
        Assert.Contains(b, p.GetAnimations());
    }

    [Theory]
    [InlineData(PseudoElementTarget.None, AnimationFill.None)]
    [InlineData(PseudoElementTarget.Before, AnimationFill.Both)]
    public void AnElementAppendedWhileItsAnimationRunsTakesItAtItsTimeThen(PseudoElementTarget pseudo, AnimationFill fill)
    {
        var timing = new AnimationTiming { Duration = 1000, Fill = fill };
        (MutableDocument md, InteractivePage p) = Make();
        p.Advance(0);
        MutableNode made = Box(md, "new");
        if (pseudo != PseudoElementTarget.None)
        {
            made.SetAttribute("id", "gen");
            Find(md, "gen").Remove();
        }

        PageAnimation a = p.Animate(made, pseudo, Grow(), timing);
        p.Advance(100);
        p.Advance(400);
        Assert.Equal(pseudo, a.PseudoElement);
        Assert.Equal(made, a.TargetElement);
        Find(md, "list").AppendChild(made);
        p.Advance(600);

        MutableDocument copy = MutableDocument.Create(md.Snapshot().Document);
        InteractivePage fresh = InteractivePage.Create(copy, Options());
        fresh.Advance(0);
        fresh.Animate(Find(copy, pseudo == PseudoElementTarget.None ? "new" : "gen"), pseudo, Grow(), timing);
        fresh.Advance(100);
        fresh.Advance(600);
        Assert.Equal(500, a.CurrentTime);
        AssertSame(p, fresh, "appended while running");

        p.Advance(1500);
        fresh.Advance(1500);
        AssertSame(p, fresh, "after the end");
    }

    [Fact]
    public void AnElementThatWasReleasedIsNoTargetAnyMore()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode never = Box(md, "never");
        PageAnimation a = p.Animate(never, Grow(), Second());
        p.Advance(16);
        md.Release(never);
        md.Commit();
        p.Advance(32);
        Assert.True(a.TargetElement.IsNull);
        Assert.True(a.Target.IsNull);
        p.Advance(2000);
        Assert.Equal(AnimationPlayState.Finished, a.PlayState);
    }

    [Fact]
    public void TheTargetCanBeSetToAnElementNotYetInTheDocument()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode first = Find(md, "a");
        MutableNode second = Box(md, "second");
        PageAnimation a = p.Animate(first, Grow(), Second());
        p.Advance(16);
        a.SetTargetElement(second);
        Assert.Equal(second, a.TargetElement);
        Assert.Null(p.GetAnimatedValue(first, "width"));
        Find(md, "list").AppendChild(second);
        p.Flush();
        Assert.Equal("100px", p.GetAnimatedValue(second, "width"));
        a.SetTargetElement(default);
        Assert.True(a.TargetElement.IsNull);
        Assert.Null(p.GetAnimatedValue(second, "width"));
    }

    [Fact]
    public void AnElementWithoutABoxIsAnimatedOnceItHasOne()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode hidden = Box(md, "hidden");
        hidden.SetAttribute("style", "display:none");
        Find(md, "list").AppendChild(hidden);
        p.Animate(hidden, Grow(), Second());
        p.Advance(16);
        hidden.RemoveAttribute("style");
        p.Flush();
        Assert.Equal("100px", p.GetAnimatedValue(hidden, "width"));
    }

    [Fact]
    public void FlushAloneAppliesWhatWasMade()
    {
        (MutableDocument md, InteractivePage p) = Make();
        PageAnimation a = p.Animate(Find(md, "a"), Grow(), Second());
        Assert.False(p.HasPendingChanges);
        p.Flush();
        Assert.True(a.Pending);
        var list = new DisplayList();
        p.Page.Paint(list);
        Assert.Equal("100px", p.GetAnimatedValue(Find(md, "a"), "width"));
    }

    [Fact]
    public void ArgumentsAreStillRefusedAtTheCall()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Assert.Throws<ArgumentException>(() => p.Animate(md.CreateTextNode("t"), Grow()));
        Assert.Throws<ArgumentException>(() => p.Animate(Find(md, "a"), PseudoElementTarget.Marker, Grow()));
        Assert.Throws<ArgumentException>(() => p.Animate(MutableDocument.Parse(Html).Root, Grow()));
    }
}
