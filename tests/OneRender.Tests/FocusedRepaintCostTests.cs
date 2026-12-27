using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A pointer move over a long list and an edit to a row repaint what changed whether or not a text field has focus. Timings run only when ONERENDER_TIMING is set.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class FocusedRepaintCostTests
{
    private const int W = 960, H = 700;

    private static MutableDocument Page(int rows) 
    {
        var html = new StringBuilder("<!DOCTYPE html><style>.r{margin:0}.r:hover{background:#eee}#ed{min-height:20px;border:1px solid #888}</style><body style=\"margin:0;font:14px/20px sans-serif\">");
        html.Append("<button id=bt>b</button><label id=lb for=f>Name</label><input id=f value=hello style=\"width:300px;height:24px;box-sizing:border-box\">");
        html.Append("<div id=ed contenteditable=true><p>one</p><p>two</p></div><ul id=list style=\"margin:0;padding:0;list-style:none\">");
        for (int i = 0; i < rows; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<li class=r>row {i}</li>");
        }

        return MutableDocument.Parse(html.Append("</ul></body>").ToString());
    }

    [Theory]
    [InlineData("none", 1000)]
    [InlineData("button", 1000)]
    [InlineData("input", 1000)]
    [InlineData("editor", 1000)]
    [InlineData("input", 20000)]
    [InlineData("editor", 20000)]
    [InlineData("input", 100000)]
    public void AHoverRepaintsWhatChangedWithAFieldFocused(string focus, int rows)
    {
        bool timing = Environment.GetEnvironmentVariable("ONERENDER_TIMING") is not null;
        if (!timing && rows > 1000)
        {
            return;
        }

        var fonts = FontProviders.CreateDefault();
        MutableDocument md = Page(rows);
        var page = InteractivePage.Create(md, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H, Scrollbars = OneRender.Layout.ScrollbarMode.Classic }, null);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = page.Page.Scroll, DevicePixelRatio = 1 };
        page.Repaint(painter, list, in options);
        list.ClearDamage();
        if (focus != "none")
        {
            page.Focus(md.Root.QuerySelectorAll(focus == "button" ? "#bt" : focus == "editor" ? "#ed" : "#f")[0]);
            page.Flush();
            page.Repaint(painter, list, in options);
            list.ClearDamage();
        }

        var ro = new RasterOptions();
        RgbaImage surface = rows <= 1000 ? DisplayListRasterizer.Render(list.Current, W, H, ro) : null!;
        double t = 1000;
        int step = 0, patched0 = painter.PatchedPaints;
        var times = new List<double>();
        string declines = "";
        for (int i = 0; i < 18; i++)
        {
            long s0 = Stopwatch.GetTimestamp();
            InputOutcome oc = page.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 100 + (step * 7 % 300), Y = 60 + (step++ * 20 % 600), PointerId = 1, Time = t += 16 });
            page.Flush();
            page.Repaint(painter, list, in options);
            if (i >= 3)
            {
                times.Add(Stopwatch.GetElapsedTime(s0).TotalMilliseconds);
            }

            declines = $"{oc} patch '{painter.LastPatchDecline}' unit '{painter.LastUnitDecline}' fragment {painter.LastReclassifyFragment} {painter.DebugSpan(painter.LastReclassifyFragment)} of {page.Page.Fragments.Count}";
            if (surface is not null)
            {
                DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
                var fresh = new RetainedDisplayList();
                new Painter().Paint(page.Page.Fragments, fresh, options with { Form = page.Page.Form, Editing = page.Page.Form.ActiveView, HostEditing = page.Page.Form.HostView, Spelling = page.Page.Form.Spelling, SmallResizeHandle = false });
                Assert.True(DisplayListRasterizer.Render(fresh.Current, W, H, ro).Pixels.AsSpan().SequenceEqual(surface.Pixels), $"{focus} step {i}");
            }

            list.ClearDamage();
        }

        times.Sort();
        if (timing)
        {
            File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt", $"focused-hover {focus} rows={rows}: median {times[times.Count / 2]:F2} ms; patched {painter.PatchedPaints - patched0} of 18; last {declines}\n");
        }
        else
        {
            Assert.True(painter.PatchedPaints - patched0 >= 8, $"{focus}: hover repainted in place only {painter.PatchedPaints - patched0} of 18 times; {declines}");
        }
    }

    [Theory]
    [InlineData("label", "none", 1000)]
    [InlineData("rowadd", "none", 1000)]
    [InlineData("rowdel", "none", 1000)]
    [InlineData("label", "input", 1000)]
    [InlineData("rowadd", "input", 1000)]
    [InlineData("label", "none", 20000)]
    [InlineData("rowadd", "none", 20000)]
    [InlineData("rowdel", "none", 20000)]
    [InlineData("label", "none", 100000)]
    [InlineData("rowadd", "none", 100000)]
    [InlineData("rowdel", "none", 100000)]
    [InlineData("rowadd", "input", 100000)]
    public void AnEditThatRelaysOutRepaintsWhatTheLayoutMoved(string edit, string focus, int rows)
    {
        bool timing = Environment.GetEnvironmentVariable("ONERENDER_TIMING") is not null;
        if (!timing && rows > 1000)
        {
            return;
        }

        var fonts = FontProviders.CreateDefault();
        MutableDocument md = Page(rows);
        var page = InteractivePage.Create(md, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H, Scrollbars = OneRender.Layout.ScrollbarMode.Classic }, null);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = page.Page.Scroll, DevicePixelRatio = 1 };
        page.Repaint(painter, list, in options);
        list.ClearDamage();
        if (focus != "none")
        {
            page.Focus(md.Root.QuerySelectorAll("#f")[0]);
            page.Flush();
            page.Repaint(painter, list, in options);
            list.ClearDamage();
        }

        var ro = new RasterOptions();
        RgbaImage surface = rows <= 1000 ? DisplayListRasterizer.Render(list.Current, W, H, ro) : null!;
        MutableNode lst = md.Root.QuerySelector("#list");
        MutableNode mid = lst.FirstChild;
        for (int i = 0; i < rows / 2 && !mid.IsNull; i++)
        {
            mid = mid.NextSibling;
        }

        var added = new List<MutableNode>();
        if (edit == "rowdel")
        {
            for (int i = 0; i < 30; i++)
            {
                MutableNode li = md.CreateElement("li");
                li.SetAttribute("class", "r");
                li.AppendChild(md.CreateTextNode("new " + i));
                lst.InsertBefore(li, mid);
                added.Add(li);
            }

            page.Flush();
            page.Repaint(painter, list, in options);
            list.ClearDamage();
            if (surface is not null)
            {
                surface = DisplayListRasterizer.Render(list.Current, W, H, ro);
            }
        }

        int n = 0, patched0 = painter.PatchedPaints;
        var times = new List<double>();
        string last = "";
        for (int i = 0; i < 16; i++)
        {
            long s0 = Stopwatch.GetTimestamp();
            switch (edit)
            {
                case "label":
                    md.Root.QuerySelector("#lb").SetTextContent("Name " + n++);
                    break;
                case "rowadd":
                    MutableNode li = md.CreateElement("li");
                    li.SetAttribute("class", "r");
                    li.AppendChild(md.CreateTextNode("new " + n++));
                    lst.InsertBefore(li, mid);
                    break;
                default:
                    added[^1].Remove();
                    added.RemoveAt(added.Count - 1);
                    break;
            }

            page.Flush();
            page.Repaint(painter, list, in options);
            if (i >= 3)
            {
                times.Add(Stopwatch.GetElapsedTime(s0).TotalMilliseconds);
            }

            last = $"patch '{painter.LastPatchDecline}' unit '{painter.LastUnitDecline}' fragment {painter.LastReclassifyFragment} shifted {painter.ShiftedPaints} reshaped {painter.ReshapedPaints} delta why {page.Page.Updater!.LayoutDelta.Why}@{page.Page.Updater.LayoutDelta.WhyAt} count {page.Page.Fragments.Count}";
            if (surface is not null)
            {
                DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
                var fresh = new RetainedDisplayList();
                new Painter().Paint(page.Page.Fragments, fresh, options with { Form = page.Page.Form, Editing = page.Page.Form.ActiveView, HostEditing = page.Page.Form.HostView, Spelling = page.Page.Form.Spelling, SmallResizeHandle = false });
                Assert.True(DisplayListRasterizer.Render(fresh.Current, W, H, ro).Pixels.AsSpan().SequenceEqual(surface.Pixels), $"{edit} {focus} step {i}");
            }

            list.ClearDamage();
        }

        if (edit == "label")
        {
            Assert.True(painter.PatchedPaints - patched0 >= 8, $"a label whose text node is replaced is painted in place {painter.PatchedPaints - patched0} of 16 times; {last}");
        }

        times.Sort();
        if (timing)
        {
            File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt", $"relayout-{edit} {focus} rows={rows}: flush+repaint median {times[times.Count / 2]:F2} ms; patched {painter.PatchedPaints - patched0} of 16; {last}\n");
        }
    }
}
