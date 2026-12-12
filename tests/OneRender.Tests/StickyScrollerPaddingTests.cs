using System;
using System.Collections.Generic;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// CSS Positioned Layout 3 section 3.4: a sticky box's view rectangle is the scrollport reduced by the scroll container's padding, so a stuck
/// box sits inside the container's padding on every side, for nested scrollers too. Expected rectangles are what Chrome reports for the same pages
/// (getBoundingClientRect of the sticky box after scrolling the container).
/// </summary>
public class StickyScrollerPaddingTests
{
    // name -> (page, scroller id, scrollLeft, scrollTop, expected x, y, width, height of #h in viewport coordinates)
    private static readonly Dictionary<string, (string Html, string Scroller, int Sx, int Sy, double[] Rect)> Cases = new()
    {
        ["a-top-pad"] = ("<!DOCTYPE html><html><head><style>body{margin:0}div{box-sizing:content-box}#sc{margin:10px;width:200px;height:120px;overflow:auto;border:1px solid #444;padding-top:7px}#h{position:sticky;top:0;height:24px;background:#f00}#t{height:3000px}</style></head><body><div id=sc><div id=h></div><div id=t></div></div></body></html>", "sc", 0, 2000, new double[] { 11, 18, 200, 24 }),
        ["b-bottom-pad"] = ("<!DOCTYPE html><html><head><style>body{margin:0}div{box-sizing:content-box}#sc{margin:10px;width:200px;height:120px;overflow:auto;border:1px solid #444;padding-bottom:9px}#sp{height:400px}#h{position:sticky;bottom:0;height:24px;background:#f00}#t{height:300px}</style></head><body><div id=sc><div id=sp></div><div id=h></div><div id=t></div></div></body></html>", "sc", 0, 0, new double[] { 11, 107, 200, 24 }),
        ["c-left-pad"] = ("<!DOCTYPE html><html><head><style>body{margin:0}div{box-sizing:content-box}#sc{margin:10px;width:200px;height:120px;overflow:auto;border:1px solid #444;padding-left:11px}#w{width:3000px;height:40px}#h{position:sticky;left:0;width:30px;height:24px;background:#f00}</style></head><body><div id=sc><div id=w><div id=h></div></div></div></body></html>", "sc", 500, 0, new double[] { 22, 11, 30, 24 }),
        ["d-right-pad"] = ("<!DOCTYPE html><html><head><style>body{margin:0}div{box-sizing:content-box}#sc{margin:10px;width:200px;height:120px;overflow:auto;border:1px solid #444;padding-right:13px}#w{display:flex;width:3000px;height:40px}#sp{flex:none;width:2000px}#h{position:sticky;right:0;width:30px;height:24px;background:#f00}</style></head><body><div id=sc><div id=w><div id=sp></div><div id=h></div></div></div></body></html>", "sc", 0, 0, new double[] { 181, 11, 30, 24 }),
        ["e-top-inset-pad"] = ("<!DOCTYPE html><html><head><style>body{margin:0}div{box-sizing:content-box}#sc{margin:10px;width:200px;height:120px;overflow:auto;border:2px solid #444;padding:7px 5px 9px 3px}#h{position:sticky;top:10px;height:24px;background:#f00}#t{height:3000px}</style></head><body><div id=sc><div id=h></div><div id=t></div></div></body></html>", "sc", 0, 1000, new double[] { 15, 29, 200, 24 }),
        ["f-nested"] = ("<!DOCTYPE html><html><head><style>body{margin:0}div{box-sizing:content-box}#o{margin:10px;width:220px;height:160px;overflow:auto;border:1px solid #444;padding:5px}#sc{width:180px;height:100px;overflow:auto;border:1px solid #444;padding-top:6px}#h{position:sticky;top:0;height:24px;background:#f00}#t{height:3000px}#after{height:400px}</style></head><body><div id=o><div id=sc><div id=h></div><div id=t></div></div><div id=after></div></div></body></html>", "sc", 0, 1000, new double[] { 17, 23, 180, 24 }),
        ["g-outer-sticky"] = ("<!DOCTYPE html><html><head><style>body{margin:0}div{box-sizing:content-box}#o{margin:10px;width:220px;height:160px;overflow:auto;border:1px solid #444;padding:5px 7px}#h{position:sticky;top:0;height:24px;background:#f00}#t{height:3000px}</style></head><body><div id=o><div id=pre style='height:50px'></div><div id=h></div><div id=t></div></div></body></html>", "o", 0, 500, new double[] { 18, 16, 220, 24 }),
    };

    public static IEnumerable<object[]> Names() { foreach (string k in Cases.Keys) { yield return new object[] { k }; } }

    private static MutableNode Find(MutableNode n, string id)
    {
        if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
        {
            return n;
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            MutableNode r = Find(c, id);
            if (!r.IsNull)
            {
                return r;
            }
        }

        return default;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void TheStuckBoxSitsInsideThePaddingOfItsScroller(string name)
    {
        var c = Cases[name];
        MutableDocument doc = MutableDocument.Parse(c.Html);
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 400, Scrollbars = ScrollbarMode.Hidden });
        page.ScrollTo(Find(doc.Root, c.Scroller), new ScrollToOptions { Left = c.Sx, Top = c.Sy });
        Rect r = page.Layout.GetBoundingClientRect(Find(doc.Root, "h"));
        Assert.Equal(c.Rect[0], r.X, 0.5);
        Assert.Equal(c.Rect[1], r.Y, 0.5);
        Assert.Equal(c.Rect[2], r.Width, 0.5);
        Assert.Equal(c.Rect[3], r.Height, 0.5);
    }
}
