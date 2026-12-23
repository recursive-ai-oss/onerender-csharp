using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Query container sizes stay with the cascade through changes, and every change equals a fresh page (CSS Conditional 5 section 5).</summary>
public class ContainerKeptSizesTests
{
    private const string Head =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:10px/12px Liberation Sans}div{border:0 solid #888;padding:1px}" +
        ".ct{container-type:inline-size}.cs{container-type:size;height:90px}.nm{container-name:side}.w1{width:120px}.w2{width:260px}.w3{width:50%}" +
        ".x{width:10cqw;text-indent:5cqw;margin-left:2cqh;height:14px}" +
        "@container (min-width:150px){.q{text-indent:7px;height:20px}.q>.q{width:44px}}@container side (max-width:200px){.n{margin-left:9px;width:33px}}" +
        "@container (min-width:100px){@container side (min-width:200px){.m{height:25px}}}.q::before{content:'b';font-size:3cqw}" +
        ".d{display:none}.c{display:contents}</style></head><body>";

    private const string Body =
        "<div id=a class='ct w2'><div id=b class='q x'>b</div><div id=c class='ct w1 nm'><div id=d class='q x n'>d</div><div id=e class='x m'>e</div></div></div>" +
        "<div id=f class='cs w1'><div id=g class='x q n m'>g</div></div><div id=h class='w3'><div id=i class='x q'>i</div></div><div id=j class='x'>j</div></body></html>";

    private static readonly string[] Ids = ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j"];

    private static readonly string[] Classes = ["ct", "cs", "nm", "w1", "w2", "w3", "x", "q", "n", "m", "d", "c"];

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    private static (MutableDocument Doc, InteractivePage Page) Make()
    {
        MutableDocument md = MutableDocument.Parse(Head + Body);
        return (md, InteractivePage.Create(md, Options()));
    }

    private static MutableNode Find(MutableDocument md, string id) => StructuralEditEqualityTests.Find(md, id);

    private static void AssertFresh(InteractivePage p, MutableDocument md, string where)
    {
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, where, Options());
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
        StyleFlushTests.AssertSameStyles(p.FlushStyles(), fresh.FlushStyles(), where);
    }

    private static void Toggle(MutableNode n, string name)
    {
        List<string> classes = [.. (n.GetAttribute("class") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)];
        if (!classes.Remove(name))
        {
            classes.Add(name);
        }

        n.SetAttribute("class", string.Join(' ', classes));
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
    public void RandomChangesAroundContainersEqualAFreshPage(int seed)
    {
        (MutableDocument md, InteractivePage p) = Make();
        var rng = new Random(seed);
        var log = new List<string>();
        for (int step = 0; step < 40; step++)
        {
            MutableNode n = Find(md, Ids[rng.Next(Ids.Length)]);
            MutableNode other = Find(md, Ids[rng.Next(Ids.Length)]);
            int op = rng.Next(12);
            if (n.IsNull || other.IsNull)
            {
                continue;
            }

            // Now and then the page is built again, as it is for changes it cannot take in place.
            p.DisableInPlaceRestyle = rng.Next(4) == 0;
            string what;
            if (op < 6)
            {
                string name = Classes[rng.Next(Classes.Length)];
                Toggle(n, name);
                what = n.GetAttribute("id") + " toggle " + name;
            }
            else if (op == 6 && !Contains(n, other))
            {
                what = n.GetAttribute("id") + " into " + other.GetAttribute("id");
                other.AppendChild(n);
            }
            else if (op == 7)
            {
                what = "replace " + n.GetAttribute("id") + " by a copy";
                n.Parent.ReplaceChild(n.CloneNode(true), n);
            }
            else if (op == 8)
            {
                // A style element is a change of style sheets.
                what = "add a sheet";
                MutableNode sheet = md.CreateElement("style");
                sheet.SetTextContent("#i{letter-spacing:" + (step % 3) + "px}");
                Find(md, "j").AppendChild(sheet);
            }
            else if (op == 9)
            {
                what = "resize";
                p.Resize(400, rng.Next(2) == 0 ? 300 : 320);
                p.Resize(400, 300);
            }
            else
            {
                what = "text of " + n.GetAttribute("id");
                if (n.FirstChild.IsNull || n.FirstChild.Kind != NodeKind.Text)
                {
                    continue;
                }

                n.FirstChild.AppendData(" more");
            }

            log.Add(p.DisableInPlaceRestyle ? what + " (built again)" : what);
            AssertFresh(p, md, "seed " + seed + " after " + string.Join("; ", log));
        }
    }

    private static bool Contains(MutableNode ancestor, MutableNode n)
    {
        for (MutableNode x = n; !x.IsNull; x = x.Parent)
        {
            if (x.Equals(ancestor))
            {
                return true;
            }
        }

        return false;
    }

    [Fact]
    public void APageBuiltAgainKeepsItsContainerSizes()
    {
        (MutableDocument md, InteractivePage p) = Make();
        p.DisableInPlaceRestyle = true;
        Toggle(Find(md, "j"), "w1");
        p.Flush();
        Toggle(Find(md, "j"), "w2");
        p.Flush();
        Assert.Equal(0, p.ContainerRestyleCount);
        Assert.NotEqual(0, p.FlushStyles().Context.ContainerSizes.Count);
        AssertFresh(p, md, "built again");
    }

    [Fact]
    public void AChangeAfterARebuildReadsTheSizesTheRebuiltPageHas()
    {
        (MutableDocument md, InteractivePage p) = Make();
        // The container narrows while the page is built again, then a change in place reaches one of its descendants.
        p.DisableInPlaceRestyle = true;
        Toggle(Find(md, "a"), "w2");
        Toggle(Find(md, "a"), "w1");
        p.Flush();
        p.DisableInPlaceRestyle = false;
        Toggle(Find(md, "e"), "q");
        AssertFresh(p, md, "after a rebuild");
    }

    [Fact]
    public void AContainerReplacedByItsCopyIsQueriedAtOnce()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode a = Find(md, "a");
        a.Parent.ReplaceChild(a.CloneNode(true), a);
        AssertFresh(p, md, "replaced");
    }
}
