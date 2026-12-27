using OneRender.Image;
using System.Text;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>A page with sticky boxes is patched after a layout, and the retained list is then what a full paint gives.</summary>
public class StickyPatchTests
{
    private const string Style = "<style>body{margin:0;font:12px Liberation Sans}p{margin:0;height:14px}"
        + ".s{position:sticky;top:0;background:#ddd}#foot{position:sticky;bottom:4px;background:#bde}#side{position:sticky;left:6px;width:60px;background:#fd8}"
        + "#scroll{overflow:auto;height:90px;width:220px;border:2px solid black}#fade{opacity:.6}#turn{transform:translate(3px,0)}"
        + "#inner{position:sticky;top:14px;background:#cdc}#dot{position:relative;width:12px;height:12px;background:red}</style>";

    private static string Markup()
    {
        var html = new StringBuilder("<!DOCTYPE html>").Append(Style)
            .Append("<p id=a>above<div id=wrap><div class=s id=head><p id=in-head>head<div id=inner>inner <span id=count>00</span></div><p>under</div><p id=b>first<p>second<div id=dot></div></div>")
            .Append("<div id=scroll><p id=c>one<div id=box><div class=s id=in-scroll>stuck <span id=n>0</span></div><p id=d>two<p>three<p>four</div><p>five<p>six<p>seven<p>eight</div>")
            .Append("<div id=fade><div id=turn><p id=e>turned<div class=s id=deep style='top:30px'>deep</div><p id=f>more<p>and more</div></div>")
            .Append("<div id=side>side</div>");
        for (int i = 0; i < 24; i++)
        {
            html.Append("<p id=row").Append(i).Append(">row ").Append(i);
        }

        return html.Append("<div id=foot>foot <span id=m>0</span></div><p>end").ToString();
    }

    private static readonly string[] Targets = ["a", "wrap", "head", "in-head", "inner", "b", "dot", "scroll", "c", "box", "in-scroll", "d", "fade", "turn", "e", "deep", "f", "side", "row3", "row20", "foot"];

    private static readonly string[] Texts = ["count", "n", "m", "b", "row3", "in-head"];

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    private static string StyleFor(Random rng) => rng.Next(12) switch
    {
        0 => "background:#cfc",
        1 => "height:40px",
        2 => "height:4px",
        3 => "padding:3px",
        4 => "margin-bottom:9px",
        5 => "width:150px",
        6 => "left:20px",
        7 => "opacity:.5",
        8 => "color:red",
        9 => "border:3px solid green",
        10 => "display:none",
        _ => "",
    };

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    public void RandomChangesEqualAFullPaint(int seed)
    {
        var rng = new Random(seed);
        InteractivePage p = InteractivePage.Create(Markup(), Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, in options);
        var done = new StringBuilder();
        for (int step = 0; step < 300; step++)
        {
            var before = new RetainedDisplayList();
            PatchAroundWholeBoxesTests.Full(p, before, in options);
            retained.ClearDamage();
            var what = new StringBuilder();
            bool scrolled = false;
            for (int k = 1 + rng.Next(2); k > 0; k--)
            {
                switch (rng.Next(6))
                {
                    case 0:
                        int x = rng.Next(200), y = rng.Next(280), dy = rng.Next(-60, 90);
                        what.Append($" wheel {x},{y} {dy}");
                        scrolled |= (p.HandleWheel(new WheelInput { X = x, Y = y, DeltaY = dy, Time = step }) & InputOutcome.Scrolled) != 0;
                        break;
                    case 1:
                    case 2:
                        string text = Texts[rng.Next(Texts.Length)], value = rng.Next(3) == 0 ? "a much longer text that may well wrap onto a second line of the box" : rng.Next(100).ToString(System.Globalization.CultureInfo.InvariantCulture);
                        what.Append($" {text}='{value}'");
                        if (p.Page.Document.GetElementById(text) is { IsNull: false } t)
                        {
                            p.SetTextContent(t, value);
                        }

                        break;
                    default:
                        string id = Targets[rng.Next(Targets.Length)], style = StyleFor(rng);
                        what.Append($" {id}:{style}");
                        if (p.Page.Document.GetElementById(id) is { IsNull: false } e)
                        {
                            p.SetAttribute(e, "style", id == "deep" ? "top:30px;" + style : style);
                        }

                        break;
                }
            }

            if (scrolled && rng.Next(2) == 0)
            {
                painter.PatchScroll(retained);
            }

            done.Append(" |").Append(what);
            p.Repaint(painter, retained, in options);
            PatchAroundWholeBoxesTests.Equal(p, before.Current, retained, in options, $"step {step}:{what}");
        }

        Assert.True(painter.PatchedPaints > 60, $"patched {painter.PatchedPaints}");
    }

    // What holds or surrounds a sticky box changes while the box stands: nothing is painted in full, and the box moves if it now sticks elsewhere.
    [Theory]
    [InlineData("dot", "left:30px", 0)]
    [InlineData("dot", "background:blue", 100)]
    [InlineData("row20", "color:red", 40)]
    [InlineData("count", "color:red", 80)]
    [InlineData("in-head", "color:red", 0)]
    public void AChangeAroundStickyBoxesIsPatched(string id, string style, int scrolled)
    {
        InteractivePage p = InteractivePage.Create(Markup(), Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, in options);
        if (scrolled != 0)
        {
            p.HandleWheel(new WheelInput { X = 300, Y = 100, DeltaY = scrolled, Time = 1 });
            p.Repaint(painter, retained, in options);
        }

        var before = new RetainedDisplayList();
        PatchAroundWholeBoxesTests.Full(p, before, in options);
        retained.ClearDamage();
        int patched = painter.PatchedPaints;
        p.SetAttribute(p.Page.Document.GetElementById(id), "style", style);
        p.Repaint(painter, retained, in options);
        Assert.True(painter.PatchedPaints == patched + 1, $"declined {painter.LastPatchDecline}");
        PatchAroundWholeBoxesTests.Equal(p, before.Current, retained, in options, id);
    }

    // The containing block takes another size while the sticky box stands, so only the measures tell where it is stuck now.
    [Theory]
    [InlineData("height:40px")]
    [InlineData("height:400px")]
    [InlineData("padding-bottom:190px")]
    public void AChangedContainingBlockMovesTheStuckBox(string change)
    {
        var html = new StringBuilder("<!DOCTYPE html>").Append(Style).Append("<div id=held style='position:absolute;left:250px;top:0;width:100px;height:200px'><div class=s>held</div></div>");
        for (int i = 0; i < 40; i++)
        {
            html.Append("<p>row ").Append(i);
        }

        InteractivePage p = InteractivePage.Create(html.ToString(), Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, in options);
        p.HandleWheel(new WheelInput { X = 30, Y = 100, DeltaY = 150, Time = 1 });
        p.Repaint(painter, retained, in options);

        var before = new RetainedDisplayList();
        PatchAroundWholeBoxesTests.Full(p, before, in options);
        retained.ClearDamage();
        int patched = painter.PatchedPaints;
        p.SetAttribute(p.Page.Document.GetElementById("held"), "style", "position:absolute;left:250px;top:0;width:100px;height:200px;" + change);
        p.Repaint(painter, retained, in options);
        Assert.True(painter.PatchedPaints == patched + 1, $"declined {painter.LastPatchDecline}");
        PatchAroundWholeBoxesTests.Equal(p, before.Current, retained, in options, change);
    }
}
