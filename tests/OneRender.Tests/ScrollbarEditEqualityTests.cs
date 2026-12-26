using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// Changes of what makes a box scroll, and of what its scrollbars are, in and around boxes sized by their content, leave the boxes, the
/// repainted display list and the scroll ranges of a page built from the same document.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class ScrollbarEditEqualityTests
{
    private const string Head = "<!DOCTYPE html><style>body{margin:0;font:14px/18px Liberation Sans}.w{width:max-content}.min{width:min-content}"
        + ".fit{width:fit-content;border:1px solid}.row{display:flex;gap:4px}.col{display:flex;flex-direction:column;align-items:flex-start;height:90px}"
        + ".grid{display:grid;grid-template-columns:auto max-content;justify-content:start}.fl{float:left}.ib{display:inline-block}"
        + ".abs{position:absolute;top:400px;left:4px}.rel{position:relative}.h{height:40px}.mh{max-height:50px}.sw{width:100px}.pc{width:100%;height:100%}"
        + "table{border-spacing:2px}</style>";

    // Every element with an id gets changed; those of the second kind hold text only.
    private const string Body = "<div class=w id=t0><div id=t1 style='overflow:scroll'><div style='width:100px' id=t2>x</div></div></div>"
        + "<div class=sw id=t3 style='overflow:auto'><div style='width:300px' id=t4>wide</div></div>"
        + "<div class='row'><div id=t5><div id=t6>one two</div></div><div class=fit id=t7><div id=t8 class=mh><p id=t9>alpha beta gamma delta</p></div></div></div>"
        + "<div class=grid><div id=t10><div id=t11 class=h><span id=t12>cell text</span></div></div><div id=t13>g</div></div>"
        + "<div class=fl id=t14><div id=t15 class=h><div class=pc id=t16>inside</div></div></div><div class=ib id=t17><div id=t18 class=mh>in line block text</div></div>"
        + "<div class=col><div id=t19><div id=t20>column item</div></div></div>"
        + "<table><tr><td id=t21><div id=t22 class=mh>in a cell of a table</div></td><td>b</td></tr></table>"
        + "<div class=rel><div class=abs id=t23><div id=t24 class=sw><div id=t25>positioned words here</div></div></div></div>"
        + "<div class=min id=t26><div id=t27><div id=t28>min content words</div></div></div>";

    private const int Ids = 29;

    private static readonly string[] Overflows = ["visible", "hidden", "clip", "scroll", "auto"];

    private static readonly string[] Texts =
        ["x", "", "one two", "a much longer run of words that has to wrap onto more lines somewhere, and then some more of them", "WWWWWWWWWWWWWWWWWWWWWWWW"];

    private static HtmlPageOptions Classic() =>
        new(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 600, Scrollbars = ScrollbarMode.Classic };

    private static string Declaration(Random random) => random.Next(12) switch
    {
        0 or 1 or 2 => "overflow:" + Overflows[random.Next(5)],
        3 => "overflow-x:" + Overflows[random.Next(5)],
        4 => "overflow-y:" + Overflows[random.Next(5)],
        5 => "scrollbar-gutter:" + (random.Next(3) switch { 0 => "auto", 1 => "stable", _ => "stable both-edges" }),
        6 => "scrollbar-width:" + (random.Next(3) switch { 0 => "auto", 1 => "thin", _ => "none" }),
        7 => "width:" + (random.Next(5) switch { 0 => "auto", 1 => "60px", 2 => "300px", 3 => "max-content", _ => "50%" }),
        8 => "height:" + (random.Next(4) switch { 0 => "auto", 1 => "10px", 2 => "40px", _ => "200px" }),
        9 => "direction:" + (random.Next(2) == 0 ? "ltr" : "rtl"),
        _ => "overflow:" + Overflows[random.Next(5)] + " " + Overflows[random.Next(5)],
    };

    private static void Change(MutableDocument md, Random random)
    {
        int what = random.Next(24);
        MutableNode n = what == 0 ? md.DocumentElement : what == 1 ? md.DocumentElement.LastChild : Find(md, "t" + random.Next(Ids));
        if (n.IsNull)
        {
            return;
        }

        if (what >= 20 && n.FirstChild is { IsNull: false, Kind: RecursiveAI.OneHtml.NodeKind.Text } text)
        {
            text.SetData(Texts[random.Next(Texts.Length)]);
        }
        else if (random.Next(6) == 0)
        {
            n.RemoveAttribute("style");
        }
        else
        {
            // A declaration is added to what the element has, so that both axes, the gutter and the width of the bars meet.
            string had = n.GetAttribute("style") ?? string.Empty;
            n.SetAttribute("style", had.Length > 120 ? Declaration(random) : had + ";" + Declaration(random));
        }
    }

    private static void Run(string body, int steps, Action<MutableDocument, int> change)
    {
        var md = MutableDocument.Parse(Head + body);
        HtmlPageOptions options = Classic();
        InteractivePage p = InteractivePage.Create(md, options);
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var paint = new PaintOptions(options.ViewportWidth, options.ViewportHeight);
        p.Repaint(painter, retained, in paint);
        for (int step = 0; step < steps; step++)
        {
            change(md, step);
            p.Flush();
            p.Repaint(painter, retained, in paint);
            retained.ClearDamage();
            string where = "step " + step;
            var full = new RetainedDisplayList();
            InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), options);
            fresh.Repaint(new Painter(), full, in paint);
            AssertSameAsFresh(p, md, where, options, fresh: fresh);
            DisplayList a = retained.Current, b = full.Current;
            Assert.True(a.Count == b.Count, where + ": repainted list length " + a.Count + " vs " + b.Count);
            for (int k = 0; k < a.Count; k++)
            {
                Assert.True(a[k].Kind == b[k].Kind && a[k].ContentHash == b[k].ContentHash && a[k].ContextHash == b[k].ContextHash && a[k].RootBounds == b[k].RootBounds,
                    where + ": repainted item " + k + " " + a[k].Kind + " " + a[k].RootBounds + " vs " + b[k].RootBounds);
            }
        }
    }

    [Fact]
    public void ABoxThatLosesItsScrollbarGivesTheRoomBackToTheBoxesAroundIt() =>
        Run("<div class=w><div id=s style='overflow:scroll'><div style='width:100px'>x</div></div></div>", 1,
            (md, _) => Find(md, "s").SetAttribute("style", "overflow:visible"));

    [Fact]
    public void AScrollbarThatIsGoneIsNotPainted()
    {
        string[] values = ["visible", "clip"];
        Run("<div id=s style='width:100px;overflow:auto'><div style='width:300px'>x</div></div>", 2,
            (md, step) => Find(md, "s").SetAttribute("style", "width:100px;overflow:" + values[step]));
    }

    [Theory]
    [InlineData("<body style='overflow:scroll'><div style='height:2000px'>x</div>", "html", "overflow:hidden")]
    [InlineData("<div class=w><div id=s style='overflow:scroll'><div style='width:100px'>x</div></div></div>", "s", "overflow:scroll;scrollbar-width:none")]
    public void TheOtherWaysToLoseAScrollbar(string body, string id, string style) =>
        Run(body, 1, (md, _) => (id == "html" ? md.DocumentElement : Find(md, id)).SetAttribute("style", style));

    // The box around narrows the inline block, which gets a bar; when it widens again the content fits without one, though not beside it.
    [Fact]
    public void ABarGoesWhenTheBoxGetsRoomForItsContentWithoutIt() =>
        Run("<style>html{overflow:hidden}body{overflow-x:hidden;width:60px}</style><div class=ib style='overflow-y:auto'><div class=mh>in line block text</div></div>"
            + "<table><tr><td><div class=mh>in a cell of a table</div></td><td>b</td></tr></table>", 1,
            (md, _) => md.DocumentElement.LastChild.SetAttribute("style", "overflow-x:visible"));

    public static TheoryData<int> Seeds() => EditSeeds.With(12);

    [Theory]
    [MemberData(nameof(Seeds))]
    [InlineData(1119)]
    public void RandomChangesOfOverflowAndScrollbarsEqualAFreshPage(int seed)
    {
        var random = new Random(seed);
        Run(Body, 40, (md, _) =>
        {
            for (int edit = random.Next(1, 4); edit > 0; edit--)
            {
                Change(md, random);
            }
        });
    }
}
