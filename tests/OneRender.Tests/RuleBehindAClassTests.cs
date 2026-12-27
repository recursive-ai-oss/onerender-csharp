using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A class on an ancestor turns on a rule for something below it, while the values of the elements in between stay what they were: what
/// is below is brought up to date whether or not the cascade names it among the restyled elements.
/// Only the public surface is used, so that the class also runs against a released package of the engine.
/// </summary>
public class RuleBehindAClassTests
{
    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 700 };

    private const string Body = "<div id=w><div><input id=r type=range><input id=p placeholder=hint><br><input id=f type=file><br>"
        + "<input id=n type=number value=1><input id=c type=color><br><progress value=.5></progress><meter value=.5></meter>"
        + "<p id=t>some text</p><ul><li>item</li></ul><select><option>one</option></select>"
        + "<svg width=40 height=40><circle cx=20 cy=20 r=15></circle></svg><details open><summary>s</summary>more</details>"
        + "<div id=s style='width:100px;height:40px;overflow:scroll'>a<br>b<br>c<br>d</div></div></div>";

    [Theory]
    [InlineData("#r::-webkit-slider-thumb{-webkit-appearance:none;width:30px;height:30px;background:red}", false)]
    [InlineData("#r::-webkit-slider-thumb{-webkit-appearance:none;width:30px;height:30px;background:red}", true)]
    [InlineData("#r::-webkit-slider-runnable-track{height:12px;background:red}", false)]
    [InlineData("#r::-webkit-slider-runnable-track{height:12px;background:red}", true)]
    [InlineData("#p::placeholder{color:red}", false)]
    [InlineData("#p::placeholder{color:red}", true)]
    [InlineData("#f::file-selector-button{color:red}", false)]
    [InlineData("#f::file-selector-button{color:red}", true)]
    [InlineData("progress::-webkit-progress-value{background:red}", false)]
    [InlineData("progress::-webkit-progress-value{background:red}", true)]
    [InlineData("meter::-webkit-meter-optimum-value{background:red}", false)]
    [InlineData("meter::-webkit-meter-optimum-value{background:red}", true)]
    [InlineData("#n::-webkit-inner-spin-button{opacity:0}", false)]
    [InlineData("#n::-webkit-inner-spin-button{opacity:0}", true)]
    [InlineData("#c::-webkit-color-swatch{border-radius:8px}", false)]
    [InlineData("#c::-webkit-color-swatch{border-radius:8px}", true)]
    [InlineData("#t::before{content:'x '}", false)]
    [InlineData("#t::before{content:'x '}", true)]
    [InlineData("#t::after{content:' y';color:red}", false)]
    [InlineData("#t::after{content:' y';color:red}", true)]
    [InlineData("#t::first-line{color:red}", false)]
    [InlineData("#t::first-line{color:red}", true)]
    [InlineData("#t::first-letter{color:red}", false)]
    [InlineData("#t::first-letter{color:red}", true)]
    [InlineData("li::marker{color:red}", false)]
    [InlineData("li::marker{color:red}", true)]
    [InlineData("circle{fill:red}", false)]
    [InlineData("circle{fill:red}", true)]
    [InlineData("details::details-content{color:red}", false)]
    [InlineData("details::details-content{color:red}", true)]
    [InlineData("#s::-webkit-scrollbar{width:30px}", false)]
    [InlineData("#s::-webkit-scrollbar{width:30px}", true)]
    public void ARuleBehindAClassApplies(string rule, bool redundant)
    {
        // With `redundant` the class also declares what the element declares already: it gets a new style with the same values.
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0;color:black}#w{color:black}" + (redundant ? "#w.on{color:black}" : string.Empty)
            + ".on " + rule + "</style>" + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        MutableNode w = md.GetElementById("w");
        w.SetAttribute("class", "on");
        AssertPaintsAsFresh(p, md, "on");
        w.RemoveAttribute("class");
        AssertPaintsAsFresh(p, md, "off");
    }

    [Theory]
    [InlineData("#w{animation:k 10s -5s linear paused}@keyframes k{from{color:black}to{color:red}}")]
    [InlineData("#w{animation:k 10s -5s linear paused}@keyframes k{from{--c:0px;letter-spacing:0px}to{letter-spacing:8px}}")]
    public void WhatIsInheritedFromAnAnimatedElementStays(string rules)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0;color:black}#w{color:black}#w.on{color:black}" + rules + "</style>" + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        MutableNode w = md.GetElementById("w");
        w.SetAttribute("class", "on");
        AssertPaintsAsFresh(p, md, "on");
        w.RemoveAttribute("class");
        AssertPaintsAsFresh(p, md, "off");
    }

    // The page paints as a page built from the document as it is now.
    private static void AssertPaintsAsFresh(InteractivePage page, MutableDocument document, string where)
    {
        page.Flush();
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(document.Snapshot().Document), Options());
        var a = new DisplayList();
        var b = new DisplayList();
        page.Page.Paint(a);
        fresh.Page.Paint(b);
        Assert.True(a.Count == b.Count, where + ": display list length " + a.Count + " vs " + b.Count);
        for (int k = 0; k < a.Count; k++)
        {
            Assert.True(a[k].Kind == b[k].Kind && a[k].ContentHash == b[k].ContentHash && a[k].ContextHash == b[k].ContextHash && a[k].RootBounds == b[k].RootBounds,
                where + ": item " + k + " " + a[k].Kind + " " + a[k].RootBounds + " vs " + b[k].RootBounds);
        }
    }
}
