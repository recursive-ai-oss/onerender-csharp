using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>A style sheet that redefines the keyframes of a running animation changes what the animation shows, as a build does.</summary>
public class RedefinedKeyframesTests
{
    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 };

    // An element restyled earlier keeps a record of its custom properties from then, which says nothing about the rules.
    [Fact]
    public void ARestyledElementTakesTheNewKeyframes()
    {
        MutableDocument md = MutableDocument.Parse(
            "<!DOCTYPE html><html><head><style>body{font:14px Liberation Sans}@keyframes v{from{color:#0f0}to{color:#0f0}}" +
            ".anim{animation:v 10s linear -5s paused}</style></head><body><div id=a class=anim>a</div></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        md.GetElementById("a").SetAttribute("style", "width:80px");
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "restyled", Options(), x => x.Advance(1000));
        MutableNode style = md.CreateElement("style");
        style.AppendChild(md.CreateTextNode("@keyframes v{from{color:blue}to{color:red}}"));
        md.Root.QuerySelector("head").AppendChild(style);
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, "redefined", Options(), x => x.Advance(2000));
    }
}
