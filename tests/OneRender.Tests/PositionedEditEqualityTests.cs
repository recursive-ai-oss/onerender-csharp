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
    [InlineData(1032)] // positioned boxes beside scrollbars that only they call for
    [InlineData(1064)]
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

    // As many more seeds as ONERENDER_EDIT_SEEDS asks for.
    [Theory]
    [MemberData(nameof(EditSeeds.More), MemberType = typeof(EditSeeds))]
    public void MoreRandomEditsEqualAFreshPage(int seed) => RandomEditsEqualAFreshPage(seed);

    [Theory]
    [MemberData(nameof(EditSeeds.More), MemberType = typeof(EditSeeds))]
    public void MoreRandomEditsInsidePositionedBoxesEqualAFreshPage(int seed) => RandomEditsInsidePositionedBoxesEqualAFreshPage(seed);

    private const string Styles = "<style>.box{position:absolute;left:8px;width:200px;height:60px}.fit{position:absolute}.tall{position:absolute;width:180px}"
        + ".ins{position:absolute;top:2px;bottom:2px;left:2px;right:2px}.fx{display:flex;gap:4px}.gr{display:grid;grid-template-columns:auto 1fr}"
        + ".col{display:flex;flex-direction:column;justify-content:space-between}.mid{position:absolute;left:0;right:0;margin:auto;width:150px;height:40px}"
        + ".cap{max-height:30px;min-width:40px}.pct{width:60%;height:50%}.back{position:absolute;right:4px;bottom:4px}.big{font-size:22px}.ph{height:100%}</style>";

    // Positioned boxes with content of their own: given sizes, sizes taken from the content and from the insets, under flow, flex, grid and scrolling boxes.
    private const string Absolutes = Styles
        + "<div class=rel style='height:80px'><div class='box fx'><span id=t0>one</span><span id=t1>two</span></div></div>"
        + "<div class=rel style='height:60px'><div class=fit><div class=fx><button id=t2>go</button><p id=t3>label</p></div></div></div>"
        + "<div class='rel fx' style='height:90px'><div class=rel style='width:240px'><div class=tall id=t4>runs of text that wrap in here</div></div></div>"
        + "<div class=rel style='height:70px;width:300px'><div class='ins col'><div id=t5>head</div><div class=ph id=t6>foot</div></div></div>"
        + "<div class='rel gr' style='height:70px'><span>k</span><div class=rel><div class='box gr'><i id=t7>a</i><i id=t8>b</i></div></div></div>"
        + "<div class='rel scroll'><div class='box cap' id=t9>capped</div><div class='mid fx'><div id=t10>centred</div></div></div>"
        + "<div class=rel style='height:80px'><div class='box pct'><div class=rel id=t11>inner<span class=back id=t12>corner</span></div></div><div class=back id=t13>back</div></div>"
        + "<div class=rel style='height:40px'><div class=fit id=t14>static</div></div><div class=pad><p id=t18>tail</p></div>";

    [Theory]
    [InlineData("t0", "eno")]
    [InlineData("t3", "bells")]
    [InlineData("t4", "in here runs of text that wrap")]
    [InlineData("t5", "daeh")]
    [InlineData("t9", "deppac")]
    [InlineData("t10", "centered")]
    [InlineData("t12", "renroc")]
    public void AChangeInsideAPositionedBoxOfTheSameSizeIsLaidOutOnItsOwn(string id, string text)
    {
        (InteractivePage p, MutableDocument md) = Load(Absolutes);
        int before = p.Page.Updater!.ContainedLayouts + p.Page.Updater.ShiftedLayouts;
        SetText(md, id, text);
        AssertSameAsFresh(p, md, id);
        Assert.True(p.Page.Updater.ContainedLayouts + p.Page.Updater.ShiftedLayouts > before, p.Page.Updater.ContainedRefusal);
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
    [InlineData(1001)] // a positioned box beside a scrollbar that only it calls for
    [InlineData(1005)] // an item measured by a layout that notes no questions, then changed
    [InlineData(1027)]
    public void RandomEditsInsidePositionedBoxesEqualAFreshPage(int seed)
    {
        (InteractivePage p, MutableDocument md) = Load(Absolutes);
        var random = new Random(seed);
        string[] texts = ["a", "b", "go", "og", "one", "eno", "label", "a much longer run of words that has to wrap onto more lines somewhere", "", "WWWWWWWWWWWWWWWWWWWWWWWWWWWWWW", "x y z"];
        string[] classes = ["", "red", "big", "pad", "rel", "abs", "box", "fit", "tall", "ins col", "box fx", "box gr", "fx", "gr", "mid fx", "back", "box cap", "box pct", "clip", "scroll rel", "fl", "ph"];
        for (int step = 0; step < 100; step++)
        {
            string id = "t" + random.Next(15);
            MutableNode n = Find(md, id);
            int what = random.Next(16);
            if (n.IsNull)
            {
                continue;
            }

            if (what < 10)
            {
                SetText(md, id, texts[random.Next(texts.Length)]);
            }
            else if (what == 10)
            {
                MutableNode made = md.CreateElement(random.Next(2) == 0 ? "span" : "div");
                made.SetAttribute("class", classes[random.Next(classes.Length)]);
                made.AppendChild(md.CreateTextNode(texts[random.Next(texts.Length)]));
                n.AppendChild(made);
            }
            else if (what == 11 && !n.LastChild.IsNull)
            {
                n.RemoveChild(n.LastChild);
            }
            else
            {
                (what < 14 || n.Parent.Kind != NodeKind.Element ? n : n.Parent).SetAttribute("class", classes[random.Next(classes.Length)]);
            }

            AssertSameAsFresh(p, md, "seed " + seed + " step " + step + " " + id + " " + what);
        }
    }
}
