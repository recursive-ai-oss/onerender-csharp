using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A fixed box leaves the clips above its stacking context but keeps its place in that context's order: what the context draws over it stays
/// over it, in painting and in hit tests (CSS2 Appendix E). The expected answers are those of the reference browser.
/// </summary>
public class ClipEscapeOrderTests
{
    private const string Panel = "position:fixed;left:500px;top:0;width:300px;height:200px;z-index:50;overflow-y:auto";

    private static string Box(string id, string style, string inner = "") => "<div id=" + id + " style='" + style + "'>" + inner + "</div>";

    private static string Catcher(string z = "z-index:49") => Box("catcher", "position:fixed;inset:0;background:rgb(255,0,0);" + z);

    private static string List(string z) => Box("list", "position:absolute;left:0;top:36px;width:200px;height:28px;background:rgb(0,128,0);" + z);

    private static string Rel(string inner) => "<div style='position:relative;height:40px'>" + inner + "</div>";

    private static string Body(string name) => name switch
    {
        "after" => Box("panel", Panel, Rel(Catcher() + List("z-index:50"))),
        "inline-flex" => Box("panel", Panel + ";display:flex;flex-direction:column", "<div><span style='position:relative;display:inline-flex'><button style='width:200px;height:32px'>t</button>" + Catcher() + Box("layer", "position:absolute;left:0;top:36px;z-index:50", Box("list", "width:200px;height:28px;background:rgb(0,128,0)")) + "</span></div>"),
        "before" => Box("panel", Panel, Rel(List("z-index:50") + Catcher())),
        "under" => Box("panel", Panel, Rel(Catcher() + List("z-index:48"))),
        "autos" => Box("panel", Panel, Rel(Catcher("") + List(""))),
        "earlier-equal" => Box("panel", Panel, Rel(List("z-index:49") + Catcher())),
        "clip-relative" => "<div style='position:relative;overflow:hidden;width:300px;height:200px'>" + Box("panel", "position:relative;z-index:1", Catcher() + List("z-index:50")) + "</div>",
        "nested" => "<div style='position:relative;overflow:hidden;width:300px;height:200px;z-index:2'>" + Box("panel", "position:relative;z-index:1", Catcher()) + List("z-index:3") + "</div>",
        "two" => Box("panel", Panel, Rel(Catcher() + Box("c2", "position:fixed;left:0;top:0;width:100px;height:100px;z-index:60;background:rgb(0,0,255)") + List("z-index:50"))),
        _ => "<div style='height:100px'></div>" + Box("panel", Panel, Rel(Catcher() + List("z-index:50"))) + "<div style='height:3000px'></div>",
    };

    [Theory]
    [InlineData("after", "list", "catcher")]
    [InlineData("inline-flex", "list", "catcher")]
    [InlineData("before", "list", "catcher")]
    [InlineData("under", "catcher", "catcher")]
    [InlineData("autos", "list", "catcher")]
    [InlineData("earlier-equal", "catcher", "catcher")]
    [InlineData("clip-relative", "list", "list")]
    [InlineData("nested", "list", "list")]
    [InlineData("two", "list", "c2")]
    [InlineData("scrolled", "list", "catcher")]
    public void WhatTheContextDrawsOverAFixedBoxStaysOverIt(string name, string atList, string at50)
    {
        InteractivePage p = Ix.Page(Body(name), 800, 600);
        if (name == "scrolled")
        {
            p.ScrollViewport(new ScrollToOptions { Top = 150 });
        }

        Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "list"));
        Assert.Equal(36, r.Y);
        Assert.Equal(atList, Ix.At(p, r.X + 20, r.Y + 14));
        Assert.Equal(at50, Ix.At(p, 50, 50));
        Assert.Equal("catcher", Ix.At(p, 100, 250));
        Assert.Equal("catcher", Ix.At(p, r.X + 250, r.Y + 100));

        var list = new RetainedDisplayList();
        p.Repaint(new Painter(), list, new PaintOptions(800, 600));
        RgbaImage img = DisplayListRasterizer.Render(list.Current, 800, 600);
        string Pixel(double x, double y)
        {
            int o = (((int)y * img.Width) + (int)x) * 4;
            return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]) switch { (255, 0, 0) => "catcher", (0, 128, 0) => "list", (0, 0, 255) => "c2", _ => "?" };
        }

        Assert.Equal(atList, Pixel(r.X + 20, r.Y + 14));
        Assert.Equal(at50, Pixel(50, 50));
    }

    [Theory]
    [InlineData("after")]
    [InlineData("scrolled")]
    [InlineData("nested")]
    public void ARepaintAfterAChangeOrAScrollEqualsAFreshOne(string name)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><body style='margin:0'>" + Body(name) + "<div style='height:3000px'></div>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        p.Repaint(painter, list, new PaintOptions(800, 600));

        p.ScrollViewport(new ScrollToOptions { Top = 40 });
        p.Repaint(painter, list, new PaintOptions(800, 600));
        Assert.Equal(Fresh(), DisplayListRasterizer.Render(list.Current, 800, 600).Pixels);

        Node target = p.Page.Document.GetElementById("list");
        p.MutableDocument!.GetElementById("list").SetAttribute("style", target.GetAttribute("style") + ";width:150px");
        p.Repaint(painter, list, new PaintOptions(800, 600));
        Assert.Equal(Fresh(), DisplayListRasterizer.Render(list.Current, 800, 600).Pixels);

        byte[] Fresh()
        {
            var other = new RetainedDisplayList();
            p.Repaint(new Painter(), other, new PaintOptions(800, 600));
            return DisplayListRasterizer.Render(other.Current, 800, 600).Pixels;
        }
    }
}
