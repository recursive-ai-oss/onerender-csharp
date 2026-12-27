using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using OneRender.Image;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// The index of a box's text fragments, which the geometry queries read, holds after any change what a search of the whole fragment tree
/// finds, so the queries answer as they did when they searched.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class TextFragmentIndexTests
{
    private const string Page = "<!DOCTYPE html><style>body{margin:0;font:14px/18px Liberation Sans;width:300px}.cols{columns:3;height:60px}"
        + ".rtl{direction:rtl}.gen::before{content:'before '}.gen::after{content:' after'}.con{display:contents}.off{display:none}.hid{visibility:hidden}"
        + ".big{font-size:22px}.narrow{width:60px}.pre{white-space:pre-wrap}.clip{overflow:hidden;height:40px}.abs{position:absolute;left:4px}"
        + "td{border:1px solid}ul{margin:0}</style>"
        + "<p id=t0>a <span id=t1>split <b id=t2>inline over several lines of text that wraps and wraps</b> again</span> end</p>"
        + "<div class=cols id=t3>one two three four five six seven eight nine ten eleven twelve thirteen fourteen fifteen sixteen</div>"
        + "<p id=t4>abc \u05d0\u05d1\u05d2 def \u05d3\u05d4\u05d5 ghi<span class=rtl id=t5> \u05d6\u05d7 jkl</span></p>"
        + "<p class=gen id=t6>generated</p><div class=con id=t7>contents <i id=t8>child</i></div>"
        + "<table><tr><td id=t9>cell</td><td>other</td></tr></table><ul><li id=t10>item</li></ul>"
        + "<p id=t11>456<span id=t12>&shy;789</span> hyphen&shy;ation</p><div id=t13>host child</div>"
        + "<iframe srcdoc='frame' width=40 height=20></iframe><input value=typed><textarea>area text</textarea><p id=t14>last</p>";

    private static readonly string[] Texts =
    [
        "a", "", "alpha beta", "a much longer run of words that has to wrap onto more lines somewhere, and then some more of them",
        "\u05d0\u05d1 mixed \u05d2\u05d3", "456", "\u00adx", "line one\nline two", "   ", "WWWWWWWWWWWWWWWWWWWWWWWW",
    ];

    private static readonly string[] Classes = ["", "cols", "rtl", "gen", "con", "off", "hid", "big", "narrow", "pre", "clip", "abs"];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void HoldsWhatASearchFindsOnAnEditedDocument(int seed)
    {
        var md = MutableDocument.Parse(Page);
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode shadow = Find(md, "t13").AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        MutableNode wrap = md.CreateElement("div");
        wrap.AppendChild(md.CreateTextNode("in the shadow "));
        wrap.AppendChild(md.CreateElement("slot"));
        shadow.AppendChild(wrap);
        var random = new Random(seed);
        var rects = new Rect[32];
        for (int step = 0; step < 150; step++)
        {
            MutableNode n = Find(md, "t" + random.Next(15));
            int what = random.Next(10);
            if (!n.IsNull)
            {
                if (what < 4)
                {
                    for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
                    {
                        if (c.Kind == NodeKind.Text && random.Next(2) == 0)
                        {
                            c.SetData(Texts[random.Next(Texts.Length)]);
                            break;
                        }
                    }
                }
                else if (what == 4)
                {
                    MutableNode made = md.CreateElement("span");
                    made.AppendChild(md.CreateTextNode(Texts[random.Next(Texts.Length)]));
                    n.AppendChild(made);
                }
                else if (what == 5)
                {
                    n.AppendChild(md.CreateTextNode(Texts[random.Next(Texts.Length)]));
                }
                else if (what == 6 && !n.LastChild.IsNull)
                {
                    n.RemoveChild(n.LastChild);
                }
                else
                {
                    n.SetAttribute("class", Classes[random.Next(Classes.Length)]);
                }
            }

            p.Flush();
            AssertHoldsWhatASearchFinds(p.Page.Fragments, "seed " + seed + " step " + step);

            // The queries read the index between edits, so the next edit finds one that is made and has to be made again.
            foreach (Node node in p.Page.Document.Root.Descendants)
            {
                if (node.Kind == NodeKind.Text)
                {
                    p.Layout.GetRangeClientRects(node, 0, node, node.Data.Length, rects);
                    p.Layout.GetRangeClientRects(node, node.Data.Length, node, node.Data.Length, rects);
                }
            }
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    [InlineData(4, true)]
    [InlineData(5, false)]
    [InlineData(6, true)]
    public void HoldsWhatASearchFindsOnAnEditedStyledTree(int seed, bool churn)
    {
        var session = new EditSession(FontProviders.CreateDefault(), new Chooser(seed), size: 60, calm: seed % 2 == 0, churn: churn);
        for (int step = 0; step < 120; step++)
        {
            session.Step();
            AssertHoldsWhatASearchFinds(session.Page.Fragments, "seed " + seed + " step " + step);
        }
    }

    [Fact]
    public void AQueryAllocatesNothingAlsoAfterAChange()
    {
        var md = MutableDocument.Parse(Page);
        InteractivePage p = InteractivePage.Create(md, Options());
        Node text = p.Page.Document.GetElementById("t2").FirstChild;
        var rects = new Rect[32];
        FragmentTree tree = p.Page.Fragments;
        int box = tree.Boxes.PrincipalBox(p.Page.Styled.FindBySource(text.Index)).Index;
        Allocation.AssertZero(() => p.Layout.GetRangeClientRects(text, 0, text, 5, rects), "range rectangles");

        // A layout that replaces the tree's contents makes the index again in the storage it has.
        Allocation.AssertZero(() =>
        {
            tree.BeginStructural();
            _ = tree.FirstTextOf(box);
        }, "the index made again");
        Assert.True(tree.FirstTextOf(box) >= 0);
    }

    private static void AssertHoldsWhatASearchFinds(FragmentTree tree, string where)
    {
        var found = new Dictionary<int, List<int>>();
        for (int i = 0; i < tree.Count; i++)
        {
            if ((FragmentKind)tree.KindOf(i) == FragmentKind.Text)
            {
                if (!found.TryGetValue(tree.BoxOf(i), out List<int>? list))
                {
                    found.Add(tree.BoxOf(i), list = []);
                }

                list.Add(i);
            }
        }

        for (int box = -1; box <= tree.Boxes.Count; box++)
        {
            int k = 0;
            found.TryGetValue(box, out List<int>? expected);
            for (int i = tree.FirstTextOf(box); i >= 0; i = tree.NextTextOf(i), k++)
            {
                Assert.True(expected is not null && k < expected.Count && expected[k] == i, where + ": box " + box + " has fragment " + i + " at " + k);
            }

            Assert.True(k == (expected?.Count ?? 0), where + ": box " + box + " has " + k + " of " + (expected?.Count ?? 0));
        }
    }
}
