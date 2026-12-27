using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>A scroll that follows a snap area after a layout rests on whole device pixels, as a scroll a script asks for does.</summary>
public class ResnapRoundingTests
{
    [Fact]
    public void AResnapRestsOnWholeDevicePixels()
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><body style='margin:0'><div id=s style='width:100px;height:100px;overflow:hidden;scroll-snap-type:y mandatory;position:relative'>"
            + "<div style='height:1000px'></div><div id=a style='position:absolute;top:0;height:10px;width:10px;scroll-snap-align:start'></div></div>");
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 200 });
        md.GetElementById("a").SetAttribute("style", "position:absolute;top:50.4px;height:10px;width:10px;scroll-snap-align:start");
        page.Flush();
        var shown = page.Page;
        var box = shown.Boxes.PrincipalBox(shown.Styled.FindBySource(shown.Document.GetElementById("s").Index));
        Assert.Equal(50, shown.Scroll.GetOffset(shown.Fragments, box).Y);
    }
}
