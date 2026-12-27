using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// Floats end at the block formatting context that holds them (CSS2 §9.5), so a box around one is taken from the layout before and the page is as
/// a build of the same document makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class ContainedFloatReuseTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px/18px Liberation Sans}p{margin:4px 0}"
        + ".fc{display:flow-root}.clip{overflow:hidden}.scroll{overflow:auto;height:44px}.fx{display:flex;gap:4px}.gr{display:grid;grid-template-columns:auto 1fr}"
        + ".fl{float:left;width:60px;margin:2px}.fr{float:right;width:40px}.tall{height:70px}.h{height:20px}.pad{padding:6px;border:1px solid}.rel{position:relative;top:3px}"
        + ".abs{position:absolute}.big{font-size:22px}.gone{display:none}.cl{clear:both}</style></head><body>";

    private const string Cases =
        "<div><div class=fc><div id=a class='fl tall'>float taller than the text</div><p id=b>short</p></div></div>"
        + "<div><div class='clip pad'><div><div id=c class=fr>right</div></div><p id=d>beside the float in a box of its own</p></div></div>"
        + "<div><div class='scroll'><div><div id=e class='fl tall'>overflows</div></div>text</div></div>"
        + "<div><div class='fc h'><div id=f class='fl tall rel'>sticks out of a box of a given height</div></div></div>"
        + "<div class=fx><div><div id=g class=fl>in a flex item</div><span id=h>item text</span></div><div class=gr><div><div id=i class='fr tall'>grid</div></div></div></div>"
        + "<div><table><tr><td><div id=j class='fl tall'>in a cell</div><span id=k>cell text</span></td><td>two<br>three</td></tr></table></div>"
        + "<div><div class=fc><div id=l class=fl>before a clear</div><div id=m class=cl>cleared</div></div></div>"
        + "<div><div><div id=n class=fl>escapes to the body</div></div></div><p id=o>beside what escapes</p>"
        + "<div class=cl><div class=fc><div class=fc><div id=q class=fr>deep</div></div><p id=r>after</p></div></div>";

    private static readonly string[] Ids = ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "k", "l", "m", "n", "o", "q", "r"];
    private static readonly string[] Texts = ["", "a", "some longer words that wrap onto more lines of the box", "mid dle"];
    private static readonly string[] Classes = ["", "fl", "fr", "fl tall", "big", "gone", "cl", "abs", "fc", "pad"];

    private static (InteractivePage Page, MutableDocument Document) Load(string extra)
    {
        var md = MutableDocument.Parse(Head + "<p id=before>before</p>" + extra + Cases + "<p id=after>after</p>");
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load", Options());
        return (p, md);
    }

    [Fact]
    public void BoxesAroundContainedFloatsAreTakenFromTheLayoutBefore()
    {
        (InteractivePage p, MutableDocument md) = Load("");
        Find(md, "before").SetTextContent("another text before them");
        AssertSameAsFresh(p, md, "outside", Options());
        Assert.True(p.Page.Updater!.ReusedSubtrees >= 6, "reused " + p.Page.Updater.ReusedSubtrees);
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
        (InteractivePage p, MutableDocument md) = Load("");
        var rng = new Random(seed);
        for (int step = 0; step < 60; step++)
        {
            string id = Ids[rng.Next(Ids.Length)];
            int op = rng.Next(6);
            switch (op)
            {
                case 0:
                    Find(md, rng.Next(2) == 0 ? "before" : "after").SetTextContent(Texts[rng.Next(Texts.Length)]);
                    break;
                case 1:
                case 2:
                    Find(md, id).SetTextContent(Texts[rng.Next(Texts.Length)]);
                    break;
                case 3:
                case 4:
                    Find(md, id).SetAttribute("class", Classes[rng.Next(Classes.Length)]);
                    break;
                default:
                    Find(md, "before").SetAttribute("class", Classes[rng.Next(Classes.Length)]);
                    break;
            }

            AssertSameAsFresh(p, md, "seed " + seed + " step " + step + " op " + op + " " + id, Options());
        }
    }
}
