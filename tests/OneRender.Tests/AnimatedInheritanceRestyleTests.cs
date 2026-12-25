using System.Text;
using OneRender.Interaction;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

// A node inherits its parent's value with the animations applied, however it comes to be styled again (CSS Cascade 5 section 7.1).
public class AnimatedInheritanceRestyleTests
{
    private const string Properties =
        "visibility:visible;color:rgb(255,0,0);font-size:20px;letter-spacing:4px;cursor:pointer;pointer-events:auto;opacity:.5";

    private const string Sheet =
        "<style>@keyframes show{to{" + Properties + "}}@keyframes dim{to{opacity:.8}}@keyframes slide{to{margin-left:10px}}" +
        "#h{visibility:hidden;color:rgb(0,0,255);font-size:10px;letter-spacing:0px;cursor:auto;pointer-events:none}" +
        "button{width:100px;height:40px;font:inherit;color:inherit;cursor:inherit;letter-spacing:inherit}button::before{content:'b'}" +
        ".o{opacity:inherit}.run #h{animation:show 10s linear -5s paused}.filled #h{animation:show 1s linear forwards}" +
        ".trans #b{transition:all 1s}.hover #b:hover{animation:dim 4s infinite}.look #b:hover{text-decoration:underline}" +
        ".own #b{animation:slide 2s linear forwards}#b.on{animation:dim 2s linear forwards}#b.mark{text-decoration:underline}</style>";

    private const string Body = "<div id=h><div id=d class=o><button id=b class=o><span id=s class=o>Ok</span></button></div></div><div id=away></div>";

    private static InteractivePage Make(string mode) => Ix.Page(Sheet + "<div class='" + mode + "'>" + Body + "</div>");

    private static string Dump(InteractivePage p)
    {
        StyledTree tree = p.Page.Styled;
        var text = new StringBuilder();
        var stack = new Stack<int>();
        stack.Push(0);
        while (stack.Count > 0)
        {
            int i = stack.Pop();
            ComputedValues v = tree.Styles[tree.StyleOf(i)];
            text.Append(tree.KindOf(i)).Append(' ').Append(v.Visibility).Append(' ').Append(v.Color).Append(' ').Append(v.FontSize).Append(' ')
                .Append(v.LetterSpacing).Append(' ').Append(v.Cursor).Append(' ').Append(v.PointerEvents).Append(' ').Append(v.Opacity).AppendLine();
            var children = new List<int>();
            for (int c = tree.FirstChildOf(i); c >= 0; c = tree.NextSiblingOf(c))
            {
                children.Add(c);
            }

            for (int k = children.Count - 1; k >= 0; k--)
            {
                stack.Push(children[k]);
            }
        }

        text.Append("hit ").Append(Ix.At(p, 20, 10));
        return text.ToString();
    }

    private static void Act(InteractivePage p, string action, double time)
    {
        switch (action)
        {
            case "hover":
                p.HandlePointer(Ix.Move(20, 10, time));
                break;
            case "class":
                p.SetAttribute(Ix.Id(p, "b"), "class", "o mark");
                break;
            case "animate":
                p.SetAttribute(Ix.Id(p, "b"), "class", "o on");
                break;
            case "wrapper":
                p.SetAttribute(Ix.Id(p, "d"), "data-x", "1");
                p.SetAttribute(Ix.Id(p, "d"), "style", "text-decoration:underline");
                break;
            default:
                p.SetAttribute(Ix.Id(p, "b"), "title", "t");
                break;
        }
    }

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (string mode in (string[])["run", "filled", "run hover", "filled hover", "filled look", "filled trans", "filled hover trans", "filled own", "run own", "filled hover own"])
        {
            foreach (string action in (string[])["hover", "class", "animate", "wrapper"])
            {
                data.Add(mode, action);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ARestyledDescendantStillInheritsTheAnimatedValues(string mode, string action)
    {
        InteractivePage p = Make(mode);
        for (int t = 0; t <= 3000; t += 100)
        {
            p.Advance(t);
        }

        Act(p, action, 3000);
        for (int t = 3100; t <= 9000; t += 100)
        {
            p.Advance(t);
        }

        foreach (string id in (string[])["d", "b", "s"])
        {
            Node n = Ix.Id(p, id);
            Assert.True(p.GetResolvedValue(Ix.Id(p, "h"), "visibility") == p.GetResolvedValue(n, "visibility"), id + " " + p.GetResolvedValue(Ix.Id(p, "h"), "visibility") + "\n" + Dump(p));
            Assert.Equal(p.GetResolvedValue(Ix.Id(p, "h"), "color"), p.GetResolvedValue(n, "color"));
            // The button animates opacity itself in some cases, and the span inherits the button's.
            Assert.True(p.GetResolvedValue(Ix.Id(p, id == "d" ? "h" : "b"), "opacity") == p.GetResolvedValue(n, "opacity"), id + " opacity " + p.GetResolvedValue(n, "opacity") + " h=" + p.GetResolvedValue(Ix.Id(p, "h"), "opacity") + " b=" + p.GetResolvedValue(Ix.Id(p, "b"), "opacity"));
            Assert.Equal(p.GetResolvedValue(Ix.Id(p, "h"), "cursor"), p.GetResolvedValue(n, "cursor"));
        }

        // Removing what animates the ancestor gives every node its plain value again.
        Node root = Ix.Id(p, "h").Parent;
        p.SetAttribute(root, "class", mode.Replace("run", string.Empty).Replace("filled", string.Empty));
        for (int t = 9100; t <= 15000; t += 100)
        {
            p.Advance(t);
        }

        foreach (string id in (string[])["d", "b", "s"])
        {
            Node n = Ix.Id(p, id);
            Assert.Equal("hidden", p.GetResolvedValue(n, "visibility"));
            Assert.Equal("rgb(0, 0, 255)", p.GetResolvedValue(n, "color"));
            Assert.Equal("auto", p.GetResolvedValue(n, "cursor"));
        }
    }

    // Not hover: a fresh page has nothing under the pointer until the animation shows it.
    [Theory]
    [MemberData(nameof(Cases))]
    public void AnEditedPageEqualsAFreshOne(string mode, string action)
    {
        if (action == "hover")
        {
            return;
        }

        InteractivePage edited = Make(mode);
        edited.Advance(0);
        edited.Advance(4000);
        Act(edited, action, 4000);
        edited.Advance(4000);
        edited.Advance(12000);

        InteractivePage fresh = Make(mode);
        fresh.Advance(0);
        Act(fresh, action, 0);
        fresh.Advance(0);
        fresh.Advance(12000);

        string want = Dump(fresh), got = Dump(edited);
        Assert.True(want == got, "want\n" + want + "\ngot\n" + got);
    }
}
