using OneRender.Interaction;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// <c>offsetParent</c> follows the element's shadow-including ancestors along with the flat tree in one walk. These compare it, on random
/// pages with shadow trees and slots and after random edits, with the definition applied ancestor by ancestor.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class OffsetParentWalkTests
{
    private const string Style = "<!DOCTYPE html><style>body{margin:0}div{min-width:4px;min-height:4px}.rel{position:relative}.abs{position:absolute}"
        + ".fix{position:fixed}.sticky{position:sticky;top:0}.tf{transform:translate(1px)}.fl{filter:blur(1px)}.con{display:contents}.off{display:none}"
        + ".td{display:table-cell}.tab{display:table}</style>";

    private static readonly string[] Classes = ["", "", "", "rel", "abs", "fix", "fix", "sticky", "tf", "fl", "con", "off", "td", "tab", "fix tf", "rel fl"];

    private static readonly string[] Tags = ["div", "div", "div", "div", "span", "table", "td", "th"];

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AnswersAsTheDefinitionDoes(int group)
    {
        var rects = 0;
        for (int seed = group * 100; seed < (group + 1) * 100; seed++)
        {
            var random = new Random(seed);
            var md = MutableDocument.Parse(Style + "<body><div id=top></div>");
            var made = new List<MutableNode> { Find(md, "top") };
            var roots = new List<MutableNode>();
            InteractivePage p = InteractivePage.Create(md, Options());
            for (int step = 0; step < 4; step++)
            {
                for (int i = step == 0 ? 30 : 5; i > 0; i--)
                {
                    Add(md, random, made, roots);
                }

                if (step > 0)
                {
                    made[random.Next(made.Count)].SetAttribute("class", Classes[random.Next(Classes.Length)]);
                    made[random.Next(made.Count)].SetAttribute("slot", random.Next(2) == 0 ? "a" : "");
                }

                p.Flush();
                var nodes = new Stack<Node>();
                nodes.Push(p.Page.Document.Root);
                while (nodes.Count > 0)
                {
                    Node node = nodes.Pop();
                    if (node.IsShadowHost)
                    {
                        nodes.Push(node.ShadowRoot);
                    }

                    for (Node c = node.FirstChild; !c.IsNull; c = c.NextSibling)
                    {
                        nodes.Push(c);
                    }

                    if (node.IsElement)
                    {
                        Node expected = ByDefinition(p, node);
                        Node actual = p.Layout.OffsetParent(node);
                        Assert.True(expected.Equals(actual), "seed " + seed + " step " + step + ": " + node.GetAttribute("id") + " expected "
                            + (expected.IsNull ? "none" : expected.GetAttribute("id") ?? expected.LocalName) + " got " + (actual.IsNull ? "none" : actual.GetAttribute("id") ?? actual.LocalName));
                        rects += expected.IsNull ? 0 : 1;
                    }
                }
            }
        }

        Assert.True(rects > 1000, "too few elements had an offsetParent: " + rects);
    }

    // Adds an element to a random one, to its shadow tree when it has one, or gives it a shadow tree.
    private static void Add(MutableDocument md, Random random, List<MutableNode> made, List<MutableNode> roots)
    {
        MutableNode parent = made[random.Next(made.Count)];
        if (random.Next(8) == 0 && parent.LocalName == "div" && parent.ShadowRoot.IsNull)
        {
            roots.Add(parent.AttachShadow(new ShadowRootInit(ShadowRootMode.Open)));
            return;
        }

        if (roots.Count > 0 && random.Next(3) == 0)
        {
            parent = roots[random.Next(roots.Count)];
        }

        bool slot = random.Next(7) == 0;
        MutableNode n = md.CreateElement(slot ? "slot" : Tags[random.Next(Tags.Length)]);
        n.SetAttribute("id", "n" + made.Count);
        n.SetAttribute("class", Classes[random.Next(Classes.Length)]);
        if (random.Next(6) == 0)
        {
            n.SetAttribute(slot ? "name" : "slot", "a");
        }

        n.AppendChild(md.CreateTextNode("x"));
        parent.AppendChild(n);
        made.Add(n);
    }

    // CSSOM View §7.1, asking of every flat-tree ancestor whether it is a shadow-including ancestor by walking to the root.
    private static Node ByDefinition(InteractivePage p, Node element)
    {
        StyledNode s = Styled(p, element);
        if (s.IsNull || p.Page.Fragments.FragmentOf(p.Page.Boxes.PrincipalBox(s)).IsNull || s.Equals(p.Page.Styled.Root) || FocusRules.IsHtml(element, "body"))
        {
            return default;
        }

        bool isStatic = s.Values.Position == PositionKind.Static;
        bool isFixed = s.Values.Position == PositionKind.Fixed;
        if (isFixed && !BlockAbove(p, element))
        {
            return default;
        }

        bool inBlock = false;
        for (Node a = element.FlatParent; isFixed && a.IsElement; a = a.FlatParent)
        {
            inBlock |= IsBlock(p, a) && IsAncestor(a, element);
        }

        for (Node a = element.FlatParent; a.IsElement; a = a.FlatParent)
        {
            StyledNode sa = Styled(p, a);
            if (!IsAncestor(a, element))
            {
                if (!sa.IsNull && sa.Values.Position == PositionKind.Fixed && !BlockAbove(p, a))
                {
                    return default;
                }

                continue;
            }

            bool root = !sa.IsNull && sa.Equals(p.Page.Styled.Root);
            if (inBlock ? IsBlock(p, a)
                : (!sa.IsNull && !root && (sa.Values.Position != PositionKind.Static || IsBlock(p, a))) || FocusRules.IsHtml(a, "body")
                    || (isStatic && (FocusRules.IsHtml(a, "td") || FocusRules.IsHtml(a, "th") || FocusRules.IsHtml(a, "table"))))
            {
                return a;
            }
        }

        return default;
    }

    private static StyledNode Styled(InteractivePage p, Node n) => p.Page.Styled.FindBySource(n.Index);

    private static bool IsBlock(InteractivePage p, Node a)
    {
        StyledNode s = Styled(p, a);
        return !s.IsNull && !s.Equals(p.Page.Styled.Root) && (s.Values.CreatesTransformContext || s.Values.CreatesFilterContainingBlock);
    }

    private static bool BlockAbove(InteractivePage p, Node n)
    {
        for (Node a = n.FlatParent; a.IsElement; a = a.FlatParent)
        {
            if (IsBlock(p, a))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAncestor(Node ancestor, Node node)
    {
        for (Node n = node; !n.IsNull; n = n.Parent.IsNull && n.IsShadowRoot ? n.Host : n.Parent)
        {
            if (n.Equals(ancestor))
            {
                return true;
            }
        }

        return false;
    }
}
