using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// A subtree that holds positioned boxes whose containing block lies outside it, or floated flex and grid items, is taken from the layout before
/// and the page is as a build of the same document makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class LooseBoxReuseTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px/18px Liberation Sans}"
        + ".rel{position:relative}.abs{position:absolute}.br{position:absolute;right:2px;bottom:1px}.in{position:absolute;left:1px;top:1px}"
        + ".out{position:absolute;left:300px;top:-6px;width:60px}.under{position:absolute;top:100%;left:0;height:30px}.fill{position:absolute;inset:0}"
        + ".fc{display:flow-root}.fx{display:flex;gap:4px}.col{display:flex;flex-direction:column;align-items:center}.gr{display:grid;grid-template-columns:auto 1fr}"
        + ".fl{float:left}.fr{float:right}.pad{padding:6px;border:1px solid}.scroll{overflow:auto;height:44px}.clip{overflow:hidden}.tf{transform:translateX(1px)}"
        + ".ib{display:inline-block}.h{height:50px}.left{position:absolute;left:-150px;top:-20px;width:180px}.turn{position:absolute;left:0;top:0;width:90px;transform:translate(-40px,60px)}.wide{width:240px}.red{color:#900}p{margin:4px 0}</style></head><body>";

    // The positioned boxes here lie inside the boxes they stand in, and their containing block is further out.
    private const string Inside =
        "<div class='rel pad'><div class=fc><div class=fc><p id=t0>alpha beta gamma delta</p><i class=abs>x</i></div></div></div>"
        + "<div class='rel pad'><div class=fx><a class=fx><span class=fl>*</span><b class=in>i</b><span id=t1>label of a link</span></a><a class=fx><span id=t2>two</span></a></div></div>"
        + "<div class='rel pad'><div class=fc><div class='fx wide'><p id=t3>one two three</p><div class=br><span id=t4>9</span></div></div></div></div>"
        + "<div class=rel><div class='gr pad'><div class=fc><div class=abs id=t5>static place</div><p id=t6>under it</p></div><div class='fl pad'>g</div></div></div>"
        + "<div class=fc><div class=col><div class=abs>c</div><p id=t7>centred</p></div></div>";

    // Here they reach outside the boxes they stand in: to the left of them, below them, or moved there by a transform; in a box that scrolls; or
    // with a containing block that is an inline box.
    private const string Outside =
        "<div class='rel pad h'><div class=fc><div class=fc><div class=out id=t8>out</div><p id=t9>beside</p></div></div></div>"
        + "<div class=rel><div class=fc><div class=fc><p id=t10>menu</p><div class=under id=t11>entries</div></div></div></div>"
        + "<div class=fc><p class=fc><span class=rel>inline <b class=fill></b><span id=t12>holder</span></span> and more words after it</p></div>"
        + "<div class='rel pad'><div class='scroll'><div class=fc><p id=t13>scrolled</p><i class=br>s</i></div></div></div>"
        + "<div class='rel pad'><div class=fx><a class=fx><b class=left>view as a list</b><span id=t15>list</span></a><a class=fx><b class=turn>turned</b><span id=t16>grid</span></a></div></div>"
        + "<div class='rel pad'><div class=fx><button class=h><i class=abs>static in a button</i><span id=t17>press</span></button><div class='fc h' style=align-content:center><b class=abs>centred</b><p id=t18>middle</p></div></div></div>";

    private const string Tail = "<div class=pad><p id=t14>tail</p></div>";

    private static (InteractivePage Page, MutableDocument Document) Load(string body, HtmlPageOptions options)
    {
        var md = MutableDocument.Parse(Head + body);
        InteractivePage p = InteractivePage.Create(md, options);
        AssertSameAsFresh(p, md, "load", options);
        return (p, md);
    }

    private static void SetText(MutableDocument md, string id, string text)
    {
        MutableNode n = Find(md, id);
        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == RecursiveAI.OneHtml.NodeKind.Text)
            {
                c.SetData(text);
                return;
            }
        }

        n.AppendChild(md.CreateTextNode(text));
    }

    [Fact]
    public void BoxesHoldingPositionedAndFloatedItemsAreTakenFromTheLayoutBefore()
    {
        (InteractivePage p, MutableDocument md) = Load(Inside + Tail, Options());
        Find(md, "t14").SetAttribute("class", "fl");
        AssertSameAsFresh(p, md, "float");
        Assert.True(p.Page.Updater!.ReusedSubtrees >= 8, "reused " + p.Page.Updater.ReusedSubtrees);
    }

    [Fact]
    public void BoxesWhosePositionedBoxesReachOutsideThemAreTakenFromTheLayoutBefore()
    {
        (InteractivePage p, MutableDocument md) = Load(Outside + Tail, Options());
        Find(md, "t14").SetAttribute("class", "fl");
        AssertSameAsFresh(p, md, "float");
        Assert.True(p.Page.Updater!.ReusedSubtrees >= 6, "reused " + p.Page.Updater.ReusedSubtrees);
    }

    // What a scroll container adds after its content (CSS Overflow 3 section 2.2) depends on where that content ends, which is known from laying it
    // out: a copy of it has to keep that.
    [Theory]
    [InlineData("<div class=sc><div class=rel style=left:40px;width:200px>shifted</div></div>")]
    [InlineData("<div class='sc abs' style=left:0><div class=rel style=left:40px;width:200px>shifted</div></div>")]
    [InlineData("<div class='sc fx'><div style=flex:none;width:120px;margin-right:9px>one</div><div class=rel style=flex:none;width:120px;left:30px>two</div></div>")]
    [InlineData("<div class='sc fx' style=flex-direction:column-reverse><div style=flex:none;height:40px>one</div><div style=flex:none;height:40px>two</div></div>")]
    [InlineData("<div class='sc fx' style=flex-direction:row-reverse><div style=flex:none;width:120px>one</div><div style=flex:none;width:120px>two</div></div>")]
    [InlineData("<div class='sc gr' style=grid-template-columns:140px_140px><div>one</div><div class=rel style=left:30px>two</div></div>")]
    [InlineData("<div class='sc gr abs' style=left:0;grid-template-columns:140px_140px><div>one</div><div>two</div></div>")]
    public void AScrollerTakenFromTheLayoutBeforeScrollsAsFarAsALaidOne(string scroller)
    {
        (InteractivePage p, MutableDocument md) = Load("<style>.sc{overflow:auto;width:150px;height:60px;padding:4px 12px 7px 5px}</style><div class=rel style=height:90px>"
            + scroller.Replace('_', ' ') + "</div>" + Tail, Options());
        Find(md, "t14").SetAttribute("class", "fl");
        AssertSameAsFresh(p, md, "float");
        Assert.True(p.Page.Updater!.ReusedSubtrees >= 1, "reused " + p.Page.Updater.ReusedSubtrees);
    }

    // The positioned box stops reaching out of the scroll box, so the boxes around that one no longer scroll to where it was.
    [Fact]
    public void APositionedBoxThatStopsReachingOutLeavesNothingToScrollTo()
    {
        (InteractivePage p, MutableDocument md) = Load("<div class=rel><div class=scroll><div id=i><p>menu</p><div class=under>entries</div></div></div></div>", Options());
        Find(md, "i").SetAttribute("class", "rel");
        AssertSameAsFresh(p, md, "held");
    }

    [Theory]
    // Seed 15 with classic scroll bars is left out: after step 55 the page has two layouts in which the viewport bar agrees with the content
    // (with the bar it is 302 px high in a 300 px window, without it 266), and the edited page keeps the bar it had (CSS Overflow 3 section 3).
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    [InlineData(6, false)]
    [InlineData(7, false)]
    [InlineData(8, false)]
    [InlineData(9, true)]
    [InlineData(10, true)]
    [InlineData(11, true)]
    [InlineData(12, true)]
    [InlineData(44, false)]
    [InlineData(50, true)]
    public void RandomEditsEqualAFreshPage(int seed, bool classic)
    {
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 300, Scrollbars = classic ? ScrollbarMode.Classic : ScrollbarMode.Hidden };
        (InteractivePage p, MutableDocument md) = Load((seed % 2 == 0 ? Inside + Outside : Inside) + Tail, options);
        var random = new Random(seed);
        string[] texts = ["a", "beta alpha", "a much longer run of words that has to wrap onto more lines somewhere else", "", "x y z", "WWWWWWWWWW", "two"];
        string[] classes = ["", "red", "pad", "fc", "fx", "col", "gr", "clip", "h", "rel", "abs", "br", "in", "out", "under", "fill", "tf", "fl", "fr", "ib", "scroll", "wide", "left", "turn"];
        for (int step = 0; step < 100; step++)
        {
            string id = "t" + random.Next(19);
            MutableNode n = Find(md, id);
            int what = random.Next(14);
            if (n.IsNull)
            {
                continue;
            }

            if (what < 6)
            {
                SetText(md, id, texts[random.Next(texts.Length)]);
            }
            else if (what == 6)
            {
                MutableNode made = md.CreateElement(random.Next(2) == 0 ? "span" : "div");
                made.SetAttribute("class", classes[random.Next(classes.Length)]);
                made.AppendChild(md.CreateTextNode(texts[random.Next(texts.Length)]));
                (random.Next(2) == 0 || n.Parent.Kind != RecursiveAI.OneHtml.NodeKind.Element ? n : n.Parent).AppendChild(made);
            }
            else if (what == 7 && !n.LastChild.IsNull)
            {
                n.RemoveChild(n.LastChild);
            }
            else
            {
                MutableNode target = n;
                for (int up = random.Next(3); up > 0 && target.Parent.Kind == RecursiveAI.OneHtml.NodeKind.Element; up--)
                {
                    target = target.Parent;
                }

                target.SetAttribute("class", classes[random.Next(classes.Length)]);
            }

            AssertSameAsFresh(p, md, "seed " + seed + " step " + step + " " + id + " " + what, options);
        }
    }
}
