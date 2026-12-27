using System.Linq;
using System.Text;
using OneRender.Forms;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// <see cref="InteractivePage.VisualVersion"/> never stays the same when the picture changed, a repaint with nothing to do gives the list
/// back untouched, and neither allocates.
/// </summary>
public class VisualVersionTests
{
    private const string Html = "<!DOCTYPE html><style>body{margin:0;font:12px Liberation Sans}p{margin:0;height:16px}p:hover{background:#ff0}.on{color:#c00}"
        + ".spin{animation:s 1s linear infinite;width:20px;height:10px;background:#000}@keyframes s{to{transform:translateX(50px)}}"
        + ".fade{transition:color .3s}::selection{background:#0f0}#s{height:50px;overflow:auto}</style>"
        + "<p id=a class=fade>alpha beta gamma</p><input id=text value=hello><select id=sel><option id=o1>one</option><option>two</option></select>"
        + "<input id=range type=range value=20><input id=check type=checkbox><details><summary id=sum>more</summary><p>hidden</p></details>"
        + "<iframe id=frame style='width:200px;height:40px;border:0' srcdoc='<style>p:hover{color:red}</style><p>inside<p>more<p>rows'></iframe>"
        + "<div id=s><p id=b>one</p><p>two</p><p>three</p><p>four</p><p>five</p></div><div style='position:sticky;top:0'>stuck</div><p style='height:800px'>tall</p>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    private static string Picture(InteractivePage p, in PaintOptions options)
    {
        p.Flush();
        var list = new RetainedDisplayList();
        PaintOptions framed = options with { Frames = p.Page.NestedFrames, Form = p.Page.Form, Editing = p.Page.Form.ActiveView, HostEditing = p.Page.Form.HostView, Spelling = p.Page.Form.Spelling };
        new Painter().Paint(p.Page.Fragments, list, in framed);
        return Seen(list.Current, in options);
    }

    // The items in the viewport: what lies outside it is not the picture, and animations out there leave the number as it is.
    private static string Seen(DisplayList list, in PaintOptions options)
    {
        var text = new StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem item = list[i];
            if (item.RootBounds.Right > 0 && item.RootBounds.Bottom > 0 && item.RootBounds.X < options.ViewportWidth && item.RootBounds.Y < options.ViewportHeight)
            {
                text.Append((int)item.Kind).Append(' ').Append(item.ContentHash).Append(' ').Append(item.RootBounds).Append('\n');
            }
        }

        return text.ToString();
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
    public void ThePictureNeverChangesWithoutTheNumberChanging(int seed)
    {
        var rng = new Random(seed);
        InteractivePage p = InteractivePage.Create(Html, Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        p.Advance(0);
        p.Repaint(painter, retained, in options);
        string shown = Picture(p, in options);
        long version = p.VisualVersion;
        double time = 0;
        int kept = 0, changed = 0;
        var done = new StringBuilder();
        for (int step = 0; step < 250; step++)
        {
            Document d = p.Page.Document;
            string[] ids = ["a", "b", "text", "sel", "range", "check", "sum", "frame"];
            string id = ids[rng.Next(ids.Length)];
            Node element = d.GetElementById(id);
            int op = rng.Next(16);
            done.Append(' ').Append(op).Append(':').Append(id);
            double x = rng.Next(220), y = rng.Next(200);
            switch (op)
            {
                case 0:
                    p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x, Y = y, Time = time });
                    break;
                case 1:
                    p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = x, Y = y, Time = time });
                    p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x + 30, Y = y, Time = time });
                    p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = x + 30, Y = y, Time = time });
                    break;
                case 2:
                    p.HandleWheel(new WheelInput { X = x, Y = y, DeltaY = rng.Next(-40, 50), Time = time });
                    break;
                case 3:
                    time += rng.Next(20, 700);
                    p.Advance(time);
                    break;
                case 4 when id is "a" or "b":
                    p.SetAttribute(element, "class", rng.Next(2) == 0 ? "on fade" : "fade");
                    break;
                case 5 when id is "a" or "b":
                    p.SetAttribute(element, "class", rng.Next(2) == 0 ? "spin" : "");
                    break;
                case 6 when id is "a" or "b":
                    p.SetTextContent(element, "text " + rng.Next(100));
                    break;
                case 7 when id == "text":
                    p.SetValue(element, "v" + rng.Next(1000));
                    break;
                case 8 when id == "sel":
                    p.SetSelectedIndex(element, rng.Next(2));
                    break;
                case 9 when id == "range":
                    p.SetRangeValue(element, rng.Next(100));
                    break;
                case 10 when id == "check":
                    p.SetChecked(element, rng.Next(2) == 0);
                    break;
                case 11:
                    p.HandleKey(new KeyInput { Key = rng.Next(3) switch { 0 => "Tab", 1 => "ArrowDown", _ => "ArrowLeft" }, Time = time });
                    break;
                case 12:
                    p.InsertText("k", time);
                    break;
                case 13:
                    p.FindText(rng.Next(2) == 0 ? "a" : "zzz");
                    break;
                case 14:
                    p.ClearFind();
                    break;
                case 15:
                    // A script changes the document and nothing is flushed here.
                    if (rng.Next(2) == 0)
                    {
                        p.CollapseSelection(d.GetElementById("a"), 0);
                    }

                    break;
            }

            if (rng.Next(3) == 0)
            {
                continue;
            }

            long now = p.VisualVersion;
            string picture = Picture(p, in options);
            now = p.VisualVersion;
            Assert.True(picture == shown || now != version, $"step {step}:{done}");
            if (now == version)
            {
                kept++;
                int commits = retained.Current.Count;
                p.Repaint(painter, retained, in options);
                Assert.Equal(commits, retained.Current.Count);
            }
            else
            {
                changed++;
                p.Repaint(painter, retained, in options);
                version = p.VisualVersion;
            }

            shown = Picture(p, in options);
            Assert.Equal(version, p.VisualVersion);
            Assert.True(shown == Seen(retained.Current, in options), $"the list after step {step}:{done}");
        }

        Assert.True(kept > 10 && changed > 10, $"kept {kept}, changed {changed}");
    }

    [Fact]
    public void ReadingTheNumberAndRepaintingWithNothingToDoAllocateNothingAndPaintNothing()
    {
        // A missing picture and a sticky box: the list of such a page cannot be patched, and is not painted again either.
        InteractivePage p = InteractivePage.Create(Html + "<img src=missing width=10 height=10><div style='background:url(none)'>x</div>", Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, in options);
        p.Repaint(painter, retained, in options);
        _ = p.VisualVersion;
        retained.ClearDamage();
        DisplayList list = retained.Current;
        long version = p.VisualVersion;
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            p.Repaint(painter, retained, in options);
            Assert.True(version == p.VisualVersion);
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, bytes);
        Assert.Same(list, retained.Current);
        Assert.True(retained.Damage.IsEmpty);

        // A new size asks for a paint although the page is the same.
        var wider = new PaintOptions(420, 300) { Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, in wider);
        Assert.NotSame(list, retained.Current);
    }

    // Two views that differ in the sign of two neighbouring values: a mixing step that leaves the top bit where it is gave both the same number.
    [Fact]
    public void ViewsThatDifferInTwoSignsGiveTwoNumbers()
    {
        using InteractivePage p = InteractivePage.Create(Html, Options());
        p.Focus(p.Page.Document.GetElementById("text"));
        p.Flush();
        TextEditView view = p.Page.Form.ActiveView!;
        view.ScrollX = 3;
        view.LineHeight = 16;
        long before = p.VisualVersion;
        Assert.Equal(before, p.VisualVersion);

        view.ScrollX = -3;
        view.LineHeight = -16;
        Assert.NotEqual(before, p.VisualVersion);
    }
}
