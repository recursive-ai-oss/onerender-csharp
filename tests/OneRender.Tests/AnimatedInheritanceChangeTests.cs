using OneRender.Interaction;
using OneRender.Image;
using OneRender.Text;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// What happens to inherited values when the tree below an animated element changes, or the animation above it does.
public class AnimatedInheritanceChangeTests
{
    private const string Sheet =
        "<style>body{margin:0}@keyframes show{to{visibility:visible;color:rgb(255,0,0);opacity:.5}}@keyframes dim{to{opacity:.8}}" +
        "@keyframes push{to{margin-left:4px}}#h{visibility:hidden;color:rgb(0,0,255)}.go #h{animation:show 1s linear forwards}" +
        ".live{animation:push 9s infinite}.i{opacity:inherit}button{width:100px;height:40px;color:inherit;transition:all 1s}" +
        "button::before{content:'b'}</style>";

    private static InteractivePage Make(string body, out MutableDocument doc)
    {
        InteractivePage p = InteractivePage.Create(MutableDocument.Parse("<!DOCTYPE html>" + Sheet + "<body id=top>" + body), new HtmlPageOptions(FontProviders.CreateDefault()));
        doc = p.MutableDocument!;
        return p;
    }

    private static void Run(InteractivePage p, ref double now, double to)
    {
        for (; now <= to; now += 100)
        {
            p.Advance(now);
        }
    }

    private static void Shows(InteractivePage p, MutableNode n, string visibility, string color)
    {
        Assert.Equal((visibility, color), (p.GetResolvedValue(n, "visibility")!, p.GetResolvedValue(n, "color")!));
    }

    private const string Red = "rgb(255, 0, 0)", Blue = "rgb(0, 0, 255)";

    [Theory]
    [InlineData("")]
    [InlineData("live")]
    public void InsertedAndMovedNodesInheritAndTheMovedOutOnesDoNot(string cls)
    {
        InteractivePage p = Make("<div class=go><div id=h><div id=d></div></div><button id=m class='" + cls + "'><span id=s>x</span></button></div>", out MutableDocument doc);
        double now = 0;
        Run(p, ref now, 2000);
        MutableNode made = doc.CreateElement("button"), moved = doc.GetElementById("m"), inner = doc.GetElementById("s");
        made.SetAttribute("class", cls);
        made.AppendChild(doc.CreateTextNode("new"));
        doc.GetElementById("d").AppendChild(made);
        doc.GetElementById("d").AppendChild(moved);
        Run(p, ref now, 4000);
        foreach (MutableNode n in (MutableNode[])[made, moved, inner])
        {
            Shows(p, n, "visible", Red);
        }

        doc.GetElementById("top").AppendChild(moved);
        Run(p, ref now, 6000);
        Shows(p, moved, "visible", "rgb(0, 0, 0)");
        Shows(p, inner, "visible", "rgb(0, 0, 0)");
        Shows(p, made, "visible", Red);
    }

    [Theory]
    [InlineData("")]
    [InlineData("live")]
    public void AScriptAnimationAboveIsInheritedWhilePausedAndGoneWhenCancelled(string cls)
    {
        InteractivePage p = Make("<div id=h><div id=d><button id=b class='" + cls + "'><span id=s class=i>x</span></button></div></div>", out MutableDocument doc);
        double now = 0;
        Run(p, ref now, 100);
        MutableNode h = doc.GetElementById("h"), b = doc.GetElementById("b"), s = doc.GetElementById("s");
        PageAnimation a = p.Animate(h, [new AnimationKeyframe().Set("visibility", "visible").Set("color", "red"), new AnimationKeyframe().Set("visibility", "visible").Set("color", "red")],
            new AnimationTiming { Duration = 100_000 });
        Run(p, ref now, 500);
        Shows(p, b, "visible", Red);
        a.Pause();
        b.SetAttribute("class", cls + " x");
        s.SetAttribute("title", "t");
        Run(p, ref now, 900);
        Shows(p, b, "visible", Red);
        Shows(p, s, "visible", Red);
        a.Cancel();
        Run(p, ref now, 4000);
        Shows(p, b, "hidden", Blue);
        Shows(p, s, "hidden", Blue);
    }

    [Fact]
    public void ATransitionAboveIsInheritedByARestyledDescendantWithItsOwnAnimation()
    {
        InteractivePage p = Make("<style>#h{transition:visibility 1s,color 1s linear}#h.on{visibility:visible;color:rgb(255,0,0)}.a{animation:dim 9s}</style>" +
            "<div id=h><div><button id=b style=transition:none><span id=s>x</span></button></div></div>", out MutableDocument doc);
        double now = 0;
        Run(p, ref now, 100);
        MutableNode h = doc.GetElementById("h"), b = doc.GetElementById("b"), s = doc.GetElementById("s");
        h.SetAttribute("class", "on");
        Run(p, ref now, 600);
        b.SetAttribute("class", "a");
        Run(p, ref now, 700);
        Shows(p, b, "visible", p.GetResolvedValue(h, "color")!);
        Shows(p, s, "visible", p.GetResolvedValue(h, "color")!);
        Run(p, ref now, 3000);
        Shows(p, b, "visible", Red);
        Shows(p, s, "visible", Red);
    }

    // As Chrome: an ancestor's animation is no change of style for the descendants' own transitions; its end is.
    [Fact]
    public void ADescendantWithATransitionInheritsAnAnimationAndTransitionsWhenItIsRemoved()
    {
        InteractivePage p = Make("<div id=w><div id=h><button id=b>x</button></div></div>", out MutableDocument doc);
        double now = 0;
        Run(p, ref now, 100);
        MutableNode w = doc.GetElementById("w"), b = doc.GetElementById("b");
        w.SetAttribute("class", "go");
        Run(p, ref now, 600);
        Assert.Equal(p.GetResolvedValue(doc.GetElementById("h"), "color"), p.GetResolvedValue(b, "color"));
        Run(p, ref now, 2000);
        Shows(p, b, "visible", Red);
        w.RemoveAttribute("class");
        Run(p, ref now, 2500);
        Assert.NotEqual(Red, p.GetResolvedValue(b, "color"));
        Assert.NotEqual(Blue, p.GetResolvedValue(b, "color"));
        Run(p, ref now, 4000);
        Shows(p, b, "hidden", Blue);
    }

    [Fact]
    public void PaintAndHitTestingAgreeWithTheInheritedValue()
    {
        InteractivePage p = Make("<style>button:hover{animation:dim 9s}</style><div class=go><div id=h><div><button id=b>x</button></div></div></div>", out MutableDocument doc);
        double now = 0;
        Run(p, ref now, 2000);
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 50, Y = 20, Time = now, PointerType = "mouse" });
        Run(p, ref now, 2500);
        Assert.Equal("b", p.MutableElementFromPoint(50, 20).GetAttribute("id"));
        Shows(p, doc.GetElementById("b"), "visible", Red);
        Assert.Equal("visible", p.GetResolvedValue(doc.GetElementById("b"), "visibility", PseudoElementTarget.Before));
    }

    // Nested animated elements, a slotted one, a generated box with an animation of its own, and one whose own animation ends.
    [Fact]
    public void EveryLevelInheritsFromTheNearestAnimatedAncestor()
    {
        InteractivePage p = Make("<style>.m{animation:push 9s infinite}button:hover{animation:push 1s}button::after{content:'a';animation:dim 9s}</style>" +
            "<div class=go><div id=h><div id=mid class=m><div id=host><template shadowrootmode=open><div class=m><slot></slot></div></template>" +
            "<button id=b><span id=s>x</span></button></div></div></div></div>", out MutableDocument doc);
        double now = 0;
        Run(p, ref now, 2000);
        MutableNode b = doc.GetElementById("b"), s = doc.GetElementById("s");
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 50, Y = 20, Time = now, PointerType = "mouse" });
        foreach (double to in (double[])[2300, 5000])
        {
            Run(p, ref now, to);
            Shows(p, b, "visible", Red);
            Shows(p, s, "visible", Red);
            Assert.Equal(("visible", Red), (p.GetResolvedValue(b, "visibility", PseudoElementTarget.After)!, p.GetResolvedValue(b, "color", PseudoElementTarget.After)!));
            Assert.Contains(p.MutableElementFromPoint(10, 10).GetAttribute("id"), (string[])["b", "s"]);
        }
    }

    // An element animating a custom property resolves its other properties again: what it inherits still comes from its parent.
    [Theory]
    [InlineData("")]
    [InlineData("#h{--y:0}.go #h{animation:show 1s linear forwards,y 1s linear forwards}@keyframes y{to{--y:1}}")]
    public void ACustomPropertyAnimationKeepsTheInheritedValues(string above)
    {
        InteractivePage p = Make("<style>" + above + "@property --a{syntax:'<angle>';initial-value:0deg;inherits:false}@keyframes spin{to{--a:360deg}}" +
            "button:hover{animation:spin 4s linear infinite}</style><div class=go><div id=h><div><button id=b><span id=s>x</span></button></div></div></div>", out MutableDocument doc);
        double now = 0;
        Run(p, ref now, 2000);
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 50, Y = 10, Time = now, PointerType = "mouse" });
        Run(p, ref now, 3500);
        Shows(p, doc.GetElementById("b"), "visible", Red);
        Shows(p, doc.GetElementById("s"), "visible", Red);
        Assert.Contains(p.MutableElementFromPoint(10, 10).GetAttribute("id"), (string[])["b", "s"]);
    }
}
