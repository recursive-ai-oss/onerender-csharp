using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// Edits around absolutely positioned boxes whose containing block is inside the part laid out alone, or copied, leave the page as a build of the
/// same document makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class PositionedEditEqualityTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px/18px Liberation Sans}"
        + ".rel{position:relative}.abs{position:absolute}.br{position:absolute;right:2px;bottom:1px}.out{position:absolute;left:90%;top:-6px;width:60px}"
        + ".deep{position:absolute;top:100%;left:0;height:30px}.half{position:absolute;width:50%;height:50%}.clip{overflow:hidden}.scroll{overflow:auto;height:44px}"
        + ".fc{display:flow-root}.row{display:flex;gap:4px}.pad{padding:4px;border:1px solid}.h{height:50px}.red{color:#900}.tf{transform:translateX(1px)}"
        + ".ib{display:inline-block}.fl{float:left}.fix{position:fixed;top:2px;right:2px}p{margin:4px 0}</style></head><body>";

    // Every positioned box here has its containing block around it.
    private const string Held =
        "<div class=fc><div class='rel pad' id=t0>card one<span class=br id=t1>corner</span></div></div>"
        + "<div><div class=rel><p id=t2>alpha beta</p><i class=out id=t3>sticks out</i></div></div>"
        + "<div class='fc pad'><div class=rel><div><div class=abs id=t4>static place</div><p id=t5>under it</p></div></div></div>"
        + "<div class='rel fc'><div class=fc><div class=rel><p id=t6>nested</p><div class=deep id=t7>menu</div></div></div></div>"
        + "<div class='rel clip h'><div id=t8>clipped</div><div class=half id=t9>half</div></div>";

    private const string Body = Held
        + "<p><span class=rel id=t10>inline <b class=abs id=t11>tip</b> holder</span> and more words after it</p>"
        + "<div class=row><div class=rel><span id=t12>item</span><span class=br>1</span></div><div id=t13>other</div></div>"
        + "<div class='rel scroll'><p id=t14>scrolled</p><div class=deep>below the fold</div></div>"
        + "<div class=fc><div class=tf><div class=fix id=t15>fixed</div><p id=t16>moved</p></div></div>"
        + "<div class=fc><div class=fc><div class=abs id=t17>loose</div><p id=t18>beside</p></div></div>";

    private static (InteractivePage Page, MutableDocument Document) Load(string body)
    {
        var md = MutableDocument.Parse(Head + body);
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        return (p, md);
    }

    private static void SetText(MutableDocument md, string id, string text)
    {
        MutableNode n = Find(md, id);
        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Text)
            {
                c.SetData(text);
                return;
            }
        }

        n.AppendChild(md.CreateTextNode(text));
    }

    [Fact]
    public void ABoxHoldingItsPositionedBoxesIsLaidOutAlone()
    {
        (InteractivePage p, MutableDocument md) = Load("<div class=fc><div class='rel pad' id=t0>card one<span class=br>corner</span></div></div><div><div class=rel><p id=t2>alpha</p><i class=br>i</i></div></div><p>after</p>");
        int before = p.Page.Updater!.ContainedLayouts + p.Page.Updater.ShiftedLayouts;
        SetText(md, "t0", "card two");
        AssertSameAsFresh(p, md, "text beside a positioned box");
        Assert.True(p.Page.Updater.ContainedLayouts + p.Page.Updater.ShiftedLayouts > before, p.Page.Updater.ContainedRefusal);
    }

    [Fact]
    public void AWholeLayoutCopiesBoxesHoldingTheirPositionedBoxes()
    {
        (InteractivePage p, MutableDocument md) = Load(Held + "<div class=pad><p id=tail>tail</p></div>");
        Find(md, "tail").SetAttribute("class", "fl");
        AssertSameAsFresh(p, md, "float");
        Assert.True(p.Page.Updater!.ReusedSubtrees >= 3, "reused " + p.Page.Updater.ReusedSubtrees);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void RandomEditsEqualAFreshPage(int seed)
    {
        // Odd seeds keep to the boxes that hold their positioned boxes, so that more edits are laid out in part.
        (InteractivePage p, MutableDocument md) = Load((seed % 2 == 0 ? Body : Held) + "<div class=pad><p id=t18>tail</p></div>");
        var random = new Random(seed);
        string[] texts = ["a", "beta alpha", "alpha beta", "a much longer run of words that has to wrap onto more lines somewhere", "", "x y z", "WWWWWWWWWW"];
        string[] classes = ["", "red", "pad", "fc", "clip", "h", "rel", "abs", "br", "out", "deep", "half", "rel fc", "rel pad", "tf", "fix", "fl", "ib", "rel scroll", "row"];
        for (int step = 0; step < 90; step++)
        {
            string id = "t" + random.Next(19);
            MutableNode n = Find(md, id);
            int what = random.Next(12);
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
                n.AppendChild(made);
            }
            else if (what == 7 && !n.LastChild.IsNull)
            {
                n.RemoveChild(n.LastChild);
            }
            else
            {
                (what < 10 || n.Parent.Kind != NodeKind.Element ? n : n.Parent).SetAttribute("class", classes[random.Next(classes.Length)]);
            }

            AssertSameAsFresh(p, md, "seed " + seed + " step " + step + " " + id + " " + what);
        }
    }
}
