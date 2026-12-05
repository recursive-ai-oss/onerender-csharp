using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A script animation on a generated box names its element and the box (Web Animations 1 §4.4 and §6.1.3), and keeps both when the
/// document changes around it: the node indices are renumbered but the effect stays on the same ::before or ::after.
/// </summary>
public class PseudoScriptAnimationTests
{
    private const string Head =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:14px Liberation Sans}" +
        "#a::before{content:'';display:block;width:10px;height:10px;background:#c00}" +
        "#a::after{content:'';display:block;width:10px;height:10px;background:#00c}" +
        "</style></head><body>";

    private const string Body = "<p id=p0>first</p><div id=a>x</div><p id=p1>last</p></body></html>";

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

    private static (MutableDocument Doc, InteractivePage Page) Make()
    {
        MutableDocument md = MutableDocument.Parse(Head + Body);
        return (md, InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 }));
    }

    private static List<AnimationKeyframe> Fade() =>
        [new AnimationKeyframe().Set("opacity", "0"), new AnimationKeyframe().Set("opacity", "1")];

    private static PageAnimation Start(InteractivePage p, MutableDocument md, PseudoElementTarget pseudo) =>
        p.Animate(p.NodeOf(Find(md, "a")), pseudo, Fade(), new AnimationTiming { Duration = 300 });

    private static void Edit(MutableDocument md, string how)
    {
        MutableNode body = Find(md, "p0").Parent;
        switch (how)
        {
            case "prepend":
                body.InsertBefore(md.CreateElement("div"), body.FirstChild);
                break;
            case "append":
                body.AppendChild(md.CreateElement("div"));
                break;
            case "around":
                body.InsertBefore(md.CreateElement("div"), body.FirstChild);
                body.AppendChild(md.CreateElement("div"));
                body.InsertBefore(md.CreateElement("section"), Find(md, "a"));
                break;
            case "remove-before":
                body.RemoveChild(Find(md, "p0"));
                break;
            case "remove-after":
                body.RemoveChild(Find(md, "p1"));
                break;
        }
    }

    [Theory]
    [InlineData(PseudoElementTarget.Before, "prepend")]
    [InlineData(PseudoElementTarget.Before, "append")]
    [InlineData(PseudoElementTarget.Before, "around")]
    [InlineData(PseudoElementTarget.Before, "remove-before")]
    [InlineData(PseudoElementTarget.Before, "remove-after")]
    [InlineData(PseudoElementTarget.After, "prepend")]
    [InlineData(PseudoElementTarget.After, "append")]
    [InlineData(PseudoElementTarget.After, "around")]
    [InlineData(PseudoElementTarget.After, "remove-before")]
    [InlineData(PseudoElementTarget.After, "remove-after")]
    public void TheEffectKeepsItsElementAndBoxAndFinishes(PseudoElementTarget pseudo, string edit)
    {
        (MutableDocument md, InteractivePage p) = Make();
        PageAnimation anim = Start(p, md, pseudo);
        p.Advance(16);
        Edit(md, edit);
        p.Flush();
        p.Advance(32);
        Assert.Equal(p.NodeOf(Find(md, "a")), anim.Target);
        Assert.Equal(pseudo, anim.PseudoElement);
        Assert.Equal(AnimationPlayState.Running, anim.PlayState);
        for (int t = 64; t <= 600; t += 16)
        {
            p.Advance(t);
        }

        Assert.Equal(AnimationPlayState.Finished, anim.PlayState);
        Assert.True(anim.FinishedPromiseResolved);
        Assert.Equal(pseudo, anim.PseudoElement);
    }

    [Fact]
    public void RemovingTheTargetElementLeavesNoStaleTarget()
    {
        (MutableDocument md, InteractivePage p) = Make();
        PageAnimation anim = Start(p, md, PseudoElementTarget.Before);
        p.Advance(16);
        Find(md, "a").Parent.RemoveChild(Find(md, "a"));
        p.Flush();
        p.Advance(32);
        // A removed element has no box; the effect no longer targets anything in the page.
        Assert.True(anim.Target.IsNull);
    }

    [Theory]
    [InlineData(PseudoElementTarget.Marker)]
    [InlineData(PseudoElementTarget.Placeholder)]
    [InlineData(PseudoElementTarget.Selection)]
    public void OtherPseudoElementsAreRefusedInsteadOfLandingOnBefore(PseudoElementTarget pseudo)
    {
        (MutableDocument md, InteractivePage p) = Make();
        Assert.Throws<ArgumentException>(() => Start(p, md, pseudo));
    }
}
