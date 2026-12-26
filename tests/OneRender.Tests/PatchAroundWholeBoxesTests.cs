using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Some boxes are painted from their parts (a line's ellipsis, a select, column rules). A page that holds them is still patched where it
/// changes elsewhere, and after any change the retained list is what a full paint gives, with every changed item damaged.
/// </summary>
public class PatchAroundWholeBoxesTests
{
    private const string Style = "<style>body{margin:0;font:12px Liberation Sans}p{margin:0;height:16px}p:hover,td:hover,li:hover,div.r:hover{background:#ff0}"
        + ".on{color:#c00}.el{width:90px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis;height:16px}#s{height:60px;overflow:auto}</style>";

    private static readonly (string Name, string Markup)[] Kinds =
    [
        ("ellipsis", "<div class='el r'><span id=in>a long line that does not fit its box at all</span></div>"),
        ("select", "<select id=sel><option>one</option><option id=in>two</option></select>"),
        ("listbox", "<select id=list size=3><option>one<option id=in>two<option>three<option>four</select>"),
        ("range", "<input id=range type=range value=20>"),
        ("fieldset", "<fieldset style='margin:0;width:200px'><legend id=leg>legend</legend><p id=in>inside</fieldset>"),
        ("sticky", "<div id=s><p style='position:sticky;top:0;background:#eee' id=in>head<p>a<p>b<p>c<p>d<p>e</div>"),
        ("columns", "<div style='columns:2;column-rule:2px solid #000;width:300px'><p id=in>one<p>two<p>three<p>four</div>"),
        ("collapsed", "<table style='border-collapse:collapse' border=1><tr><td id=in>a<td>b<tr><td>c<td>d</table>"),
        ("rowgroup", "<table><tbody style='background:#ddd'><tr><td id=in>a<td>b<tr><td>c<td>d</tbody></table>"),
        ("gaps", "<div style='display:flex;column-gap:10px;column-rule:2px solid #00f;width:200px'><div id=in>a</div><div>b</div></div>"),
    ];

    private static string Markup(string features)
    {
        var html = new StringBuilder("<!DOCTYPE html>").Append(Style).Append("<p id=top>top</p><p id=o1>outside one</p>").Append(features);
        for (int i = 0; i < 30; i++)
        {
            html.Append("<p id=row").Append(i).Append(">row ").Append(i);
        }

        return html.ToString();
    }

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    // A full paint that leaves the page's own record of what it last painted alone.
    internal static void Full(InteractivePage p, RetainedDisplayList list, in PaintOptions options)
    {
        p.Flush();
        PaintOptions framed = options with { Frames = p.Page.NestedFrames, Form = p.Page.Form, Editing = p.Page.Form.ActiveView, HostEditing = p.Page.Form.HostView, Spelling = p.Page.Form.Spelling };
        new Painter().Paint(p.Page.Fragments, list, in framed);
    }

    internal static void Equal(InteractivePage p, DisplayList before, RetainedDisplayList retained, in PaintOptions options, string where)
    {
        var fresh = new RetainedDisplayList();
        Full(p, fresh, in options);
        DisplayList a = retained.Current, b = fresh.Current;
        Assert.True(a.Count == b.Count, $"{where}: {a.Count} items, {b.Count} in a full paint");
        // How deep inside a group that kept an older opacity the walk is.
        int inBehind = 0;
        bool behind = false;
        for (int k = 0; k < a.Count; k++)
        {
            if (inBehind > 0)
            {
                inBehind += a[k].Kind == ItemKind.PushGroup ? 1 : a[k].Kind == ItemKind.PopGroup ? -1 : 0;
            }

            // A scroll patched in place leaves the context noted on the item that closes it, which draws nothing.
            if (a[k].Kind != b[k].Kind || a[k].Id != b[k].Id || a[k].ContentHash != b[k].ContentHash || (a[k].ContextHash != b[k].ContextHash && a[k].Kind is not (ItemKind.PopTransform or ItemKind.PopClip)) || a[k].RootBounds != b[k].RootBounds)
            {
                // An animation that nothing can show may leave the list behind: the group keeps an older opacity, which the items in it
                // carry in their context. That is right only while both lists give the same picture, checked below.
                bool same = a[k].Kind == b[k].Kind && a[k].Id == b[k].Id && a[k].RootBounds == b[k].RootBounds;
                bool older = same && a[k].Kind == ItemKind.PushGroup && a[k].ContentHash != b[k].ContentHash;
                if (older || (same && a[k].ContentHash == b[k].ContentHash && inBehind > 0))
                {
                    inBehind += older && inBehind == 0 ? 1 : 0;
                    behind = true;
                    continue;
                }

                string near = string.Join(" | ", Enumerable.Range(Math.Max(0, k - 3), Math.Min(k, 3) + 1).Select(i => $"{i} {a[i].Kind} {a[i].RootBounds.Y}/{b[i].RootBounds.Y} {a[i].Id == b[i].Id}{a[i].ContentHash == b[i].ContentHash}{a[i].ContextHash == b[i].ContextHash}"));
                Assert.Fail($"{where}: item {k} {near}");
            }
        }

        byte[]? shown = null;
        if (behind)
        {
            shown = Picture(a);
            Assert.True(shown.AsSpan().SequenceEqual(Picture(b)), $"{where}: the list differs from a full paint where it shows");
        }

        byte[]? shownBefore = null;
        var had = new HashSet<(ItemKind, ulong, ulong, RectF)>();
        for (int k = 0; k < before.Count; k++)
        {
            had.Add((before[k].Kind, before[k].ContentHash, before[k].ContextHash, before[k].RootBounds));
        }

        for (int k = 0; k < a.Count; k++)
        {
            RectF r = a[k].RootBounds;
            float x = r.X + (r.Width / 2), y = r.Y + (r.Height / 2);
            if (r.Width <= 0 || r.Height <= 0 || x < 0 || y < 0 || x > 399 || y > 299 || had.Contains((a[k].Kind, a[k].ContentHash, a[k].ContextHash, r)))
            {
                continue;
            }

            bool covered = retained.Damage.MoveCount != 0;
            for (int j = 0; j < retained.Damage.Count; j++)
            {
                RectF d = retained.Damage[j];
                covered |= x >= d.X && x <= d.X + d.Width && y >= d.Y && y <= d.Y + d.Height;
            }

            // An item that changed where no pixel did, such as one under a group of opacity 0, needs no damage of its own.
            Assert.True(covered || StalePixels(shownBefore ??= Picture(before), shown ??= Picture(a), r, retained.Damage) == 0, $"{where}: changed item {k} {a[k].Kind} {r} is not damaged");
        }
    }

    private static byte[] Picture(DisplayList list) => DisplayListRasterizer.Render(list, 400, 300).Pixels;

    // The pixels under the rectangle that differ between two 400 by 300 pictures and lie in no damaged area.
    private static int StalePixels(byte[] one, byte[] other, RectF r, DamageRegion damage)
    {
        int stale = 0;
        for (int y = Math.Clamp((int)MathF.Floor(r.Y), 0, 300); y < Math.Clamp((int)MathF.Ceiling(r.Y + r.Height), 0, 300); y++)
        {
            for (int x = Math.Clamp((int)MathF.Floor(r.X), 0, 400); x < Math.Clamp((int)MathF.Ceiling(r.X + r.Width), 0, 400); x++)
            {
                int at = ((y * 400) + x) * 4;
                if (one.AsSpan(at, 4).SequenceEqual(other.AsSpan(at, 4)))
                {
                    continue;
                }

                bool covered = false;
                for (int j = 0; j < damage.Count; j++)
                {
                    covered |= x + 0.5f >= damage[j].X && x + 0.5f <= damage[j].X + damage[j].Width && y + 0.5f >= damage[j].Y && y + 0.5f <= damage[j].Y + damage[j].Height;
                }

                stale += covered ? 0 : 1;
            }
        }

        return stale;
    }

    public static TheoryData<string> Names()
    {
        var names = new TheoryData<string>();
        foreach ((string name, _) in Kinds)
        {
            names.Add(name);
        }

        return names;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void AChangeElsewhereIsPatchedAndNothingToDoAllocatesNothing(string kind)
    {
        InteractivePage p = InteractivePage.Create(Markup(Kinds.First(k => k.Name == kind).Markup), Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, in options);

        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 30, Y = 24, Time = 1 });
        var before = new RetainedDisplayList();
        Full(p, before, in options);
        p.Repaint(painter, retained, in options);
        Assert.True(painter.PatchedPaints == 1, $"patched {painter.PatchedPaints}, declined {painter.LastPatchDecline}");
        Equal(p, before.Current, retained, in options, "hover");

        p.Repaint(painter, retained, in options);
        p.Repaint(painter, retained, in options);
        retained.ClearDamage();
        long start = GC.GetAllocatedBytesForCurrentThread();
        p.Repaint(painter, retained, in options);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.Equal(0, bytes);
        Assert.True(retained.Damage.IsEmpty);
        // Nothing could show, so the list was given back without a look at it.
        Assert.Equal(1, painter.PatchedPaints);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void RandomChangesEqualAFullPaint(int seed)
    {
        var rng = new Random(seed);
        // Every kind alone and all of them together: one kind that asks for a full paint must not hide a fault of another.
        var sets = Kinds.Select(k => (k.Name, k.Markup)).Append(("all", string.Concat(Kinds.Select(k => k.Markup).Where(m => !m.Contains("id=s>")))));
        int patched = 0;
        foreach ((string name, string features) in sets)
        {
            InteractivePage p = InteractivePage.Create(Markup(features), Options());
            var painter = new Painter();
            var retained = new RetainedDisplayList();
            var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
            p.Repaint(painter, retained, in options);
            var done = new StringBuilder();
            for (int step = 0; step < 100; step++)
            {
                var before = new RetainedDisplayList();
                Full(p, before, in options);
                retained.ClearDamage();
                var what = new StringBuilder();
                bool scrolled = false;
                // Several changes, and several layouts, may come between two paints.
                for (int n = rng.Next(4); n > 0; n--)
                {
                    string[] targets = ["in", "top", "o1", "row2", "row7", "leg", "sel", "list", "range"];
                    string id = targets[rng.Next(targets.Length)];
                    Node element = p.Page.Document.GetElementById(id);
                    int op = rng.Next(10);
                    what.Append(' ').Append(op).Append(':').Append(id);
                    switch (op)
                    {
                        case 0:
                            p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = rng.Next(300), Y = rng.Next(300), Time = step });
                            break;
                        case 1:
                            scrolled |= (p.HandleWheel(new WheelInput { X = rng.Next(200), Y = rng.Next(300), DeltaY = rng.Next(-30, 40), Time = step }) & InputOutcome.Scrolled) != 0;
                            break;
                        case 2 when !element.IsNull:
                            p.SetAttribute(element, "class", rng.Next(2) == 0 ? "on r" : "r");
                            break;
                        case 3 when !element.IsNull:
                            p.SetAttribute(element, "style", rng.Next(3) switch { 0 => "background:#cfc", 1 => "height:22px", _ => "" });
                            break;
                        case 4 when !element.IsNull && element.LocalName != "option" && id is "in" or "o1" or "row2" or "row7" or "leg" or "top":
                            p.SetTextContent(element, "text " + rng.Next(1000) + new string('x', rng.Next(20)));
                            break;
                        case 5 when id == "range" && !element.IsNull:
                            p.SetValue(element, rng.Next(100).ToString(System.Globalization.CultureInfo.InvariantCulture));
                            break;
                        case 6 when id is "sel" or "list" && !element.IsNull:
                            p.SetValue(element, rng.Next(2) == 0 ? "one" : "two");
                            break;
                        case 7:
                            p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = rng.Next(150), Y = rng.Next(200), Time = step });
                            p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = rng.Next(150), Y = rng.Next(200), Time = step });
                            break;
                        default:
                            p.Flush();
                            break;
                    }

                    if (rng.Next(2) == 0)
                    {
                        p.Flush();
                    }
                }

                if (scrolled && rng.Next(2) == 0)
                {
                    painter.PatchScroll(retained);
                }

                done.Append(" |").Append(what);
                p.Repaint(painter, retained, in options);
                Equal(p, before.Current, retained, in options, $"{name} step {step}:{what}");
            }

            patched += painter.PatchedPaints;
        }

        Assert.True(patched > 200, $"patched {patched}");
    }

    // Rows that come, go and move beside boxes painted from their parts, and beside frames, are followed in place.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RowsThatComeAndGoBesideThemEqualAFullPaint(int seed)
    {
        var rng = new Random(seed);
        const string Frame = "<iframe style='display:block;width:120px;height:30px' srcdoc='<p>inside a frame'></iframe><p>then <iframe style='width:60px;height:14px' srcdoc=x></iframe>";
        var sets = Kinds.Where(k => k.Name != "sticky").Select(k => (k.Name, k.Markup)).Append(("frames", Frame)).Prepend(("plain", "<p>plain"))
            .Append(("all", Frame + string.Concat(Kinds.Where(k => k.Name is "ellipsis" or "select" or "listbox" or "range").Select(k => k.Markup))));
        var followed = new Dictionary<string, int>();
        foreach ((string name, string features) in sets)
        {
            MutableDocument md = MutableDocument.Parse(Markup(features));
            InteractivePage p = InteractivePage.Create(md, Options(), null);
            var painter = new Painter();
            var retained = new RetainedDisplayList();
            var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
            p.Repaint(painter, retained, in options);
            MutableNode body = md.Root.QuerySelector("body");
            var added = new List<MutableNode>();
            var log = new StringBuilder();
            for (int step = 0; step < 60; step++)
            {
                var before = new RetainedDisplayList();
                Full(p, before, in options);
                retained.ClearDamage();
                int op = rng.Next(6);
                if (op <= 1 || added.Count == 0)
                {
                    MutableNode row = md.CreateElement("p");
                    row.AppendChild(md.CreateTextNode("new " + step));
                    string at = rng.Next(5) == 0 ? "top" : rng.Next(4) == 0 ? "o1" : "row" + rng.Next(12);
                    body.InsertBefore(row, md.Root.QuerySelector("#" + at));
                    added.Add(row);
                }
                else if (op == 2)
                {
                    int k = rng.Next(added.Count);
                    added[k].Remove();
                    added.RemoveAt(k);
                }
                else if (op == 3)
                {
                    Node element = p.Page.Document.GetElementById("row" + rng.Next(12));
                    p.SetAttribute(element, "style", rng.Next(3) switch { 0 => "background:#cfc", 1 => "height:22px", _ => "" });
                }
                else if (op == 4)
                {
                    p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = rng.Next(300), Y = rng.Next(300), Time = step });
                }
                else
                {
                    Node element = p.Page.Document.GetElementById(rng.Next(2) == 0 ? "in" : "leg");
                    if (!element.IsNull && element.LocalName != "option")
                    {
                        p.SetTextContent(element, "text " + rng.Next(1000));
                    }
                }

                p.Flush();
                p.Repaint(painter, retained, in options);
                Equal(p, before.Current, retained, in options, $"{name} step {step}: {op} {log.Append(' ').Append(step).Append(':').Append(op).Append($"/m{painter.MappedPaints}p{painter.PatchedPaints}s{painter.ShiftedPaints}")}");
            }

            followed[name] = painter.MappedPaints;
        }

        Assert.True(followed["frames"] > 5 && followed["select"] > 5 && followed["ellipsis"] > 5, string.Join(", ", followed.Select(f => $"{f.Key} {f.Value}")));
    }
}
