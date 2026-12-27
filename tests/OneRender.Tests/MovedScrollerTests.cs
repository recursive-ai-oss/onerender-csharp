using System.Diagnostics;
using System.IO;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>A scroll container that stands after a box that changed height is moved with its bars and content, not painted again, and the picture is the one a fresh paint gives.</summary>
[Collection("ContainedLayoutSwitch")]
public class MovedScrollerTests
{
    private const int W = 600, H = 400;

    public static TheoryData<string, string, float> Scenes()
    {
        var d = new TheoryData<string, string, float>();
        foreach (float dpr in new[] { 1f, 2f })
        {
            d.Add("plain", "height:200px;overflow:auto", dpr);
            d.Add("rounded-bordered", "height:200px;overflow:auto;border:3px solid #888;border-radius:8px;background:#eef", dpr);
            d.Add("gutter", "height:200px;overflow:auto;scrollbar-gutter:stable;border:1px solid #666", dpr);
            d.Add("shadow", "height:200px;overflow:auto;box-shadow:0 1px 4px #0005;margin:6px", dpr);
        }

        return d;
    }

    [Theory]
    [MemberData(nameof(Scenes))]
    public void AScrollerAfterABoxThatChangedHeightIsMoved(string name, string style, float dpr)
    {
        string html = ScrollCostTests.Doc("<div id=t style='height:30px;background:#c33'></div><div id=s style='" + style + "'>" + ScrollCostTests.Rows2(300) + "</div><div style='height:40px;background:#3c3'>tail</div>");
        var fonts = FontProviders.CreateDefault();
        MutableDocument md = MutableDocument.Parse(html);
        var page = InteractivePage.Create(md, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H, Scrollbars = OneRender.Layout.ScrollbarMode.Classic }, null);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = page.Page.Scroll, DevicePixelRatio = dpr, Images = new ImageStore(_ => null) };
        page.Repaint(painter, list, in options);
        var ro = new RasterOptions { DevicePixelRatio = dpr };
        int pw = (int)(W * dpr), ph = (int)(H * dpr);
        RgbaImage surface = DisplayListRasterizer.Render(list.Current, pw, ph, ro);
        list.ClearDamage();
        Node s = Ix.Id(page, "s");
        Assert.True(page.ScrollBy(s, new ScrollToOptions { Top = 100 }));
        painter.PatchScroll(list);
        DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
        list.ClearDamage();
        MutableNode t = md.Root.QuerySelector("#t");
        int shifted0 = painter.ShiftedPaints;
        for (int i = 0; i < 6; i++)
        {
            string hs = (i % 2 == 0 ? 54 : 30) + "px";
            t.SetAttribute("style", "height:" + hs + ";background:#c33");
            page.Flush();
            page.Repaint(painter, list, in options);
            DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
            list.ClearDamage();
            var fresh = new RetainedDisplayList();
            new Painter().Paint(page.Page.Fragments, fresh, options);
            Assert.True(DisplayListRasterizer.Render(fresh.Current, pw, ph, ro).Pixels.AsSpan().SequenceEqual(surface.Pixels), $"{name} dpr {dpr} step {i}");
            Assert.True(DisplayListRasterizer.Render(fresh.Current, pw, ph, ro).Pixels.AsSpan().SequenceEqual(DisplayListRasterizer.Render(list.Current, pw, ph, ro).Pixels), $"{name} dpr {dpr} step {i}: retained list");
        }

        Assert.True(painter.ShiftedPaints - shifted0 >= 5, $"{name}: the scroller moved in place {painter.ShiftedPaints - shifted0} of 6 times; patch '{painter.LastPatchDecline}' {painter.LastMoveRefusal}");

        // The moved scroller still scrolls, and what a scroll leaves is a fresh paint too.
        s = Ix.Id(page, "s");
        Assert.True(page.ScrollBy(s, new ScrollToOptions { Top = 40 }), "scrolls");
        painter.PatchScroll(list);
        DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
        var again = new RetainedDisplayList();
        new Painter().Paint(page.Page.Fragments, again, options);
        Assert.True(DisplayListRasterizer.Render(again.Current, pw, ph, ro).Pixels.AsSpan().SequenceEqual(surface.Pixels), name + " scrolls after the move");
    }
}
