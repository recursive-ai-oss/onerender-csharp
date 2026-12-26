using OneRender.Interaction;
using OneRender.Image;
using OneRender.Tests.Support;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Sizes in grid and flex layout where the expected values are Chrome's: boxes with a preferred aspect ratio stretched to a definite height,
/// scroll containers narrower than their scrollbar, items spanning flexible tracks, and <c>calc-size(auto, ...)</c> minimums.
/// </summary>
public class SizingAgainstChromeTests
{
    // Name, content with the boxes "o" and "i", then the width of "o" and the width and height of "i".
    public static TheoryData<string, string, double, double, double> Cases => new()
    {
        { "r: grid;columns:auto 1fr;width:0;height:100px|aspect-ratio:1/2", """<div id=o style="display:grid;grid-template-columns:auto 1fr;width:0;height:100px"><div id=i style="aspect-ratio:1/2"></div></div>""", 0, 50, 100 },
        { "r: grid;columns:auto 1fr;width:0;height:100px|aspect-ratio:1/2;max-height:60px", """<div id=o style="display:grid;grid-template-columns:auto 1fr;width:0;height:100px"><div id=i style="aspect-ratio:1/2;max-height:60px"></div></div>""", 0, 30, 60 },
        { "r: grid;columns:auto 1fr;width:0;height:100px|aspect-ratio:1/2;margin:10px 0;padding:5px", """<div id=o style="display:grid;grid-template-columns:auto 1fr;width:0;height:100px"><div id=i style="aspect-ratio:1/2;margin:10px 0;padding:5px"></div></div>""", 0, 45, 80 },
        { "r: grid;width:800px;columns:auto 1fr;rows:100px|aspect-ratio:2/1", """<div id=o style="display:grid;width:800px;grid-template-columns:auto 1fr;grid-template-rows:100px"><div id=i style="aspect-ratio:2/1"></div></div>""", 800, 200, 100 },
        { "r: grid;width:800px;height:100px;justify-items:start|aspect-ratio:1/2", """<div id=o style="display:grid;width:800px;height:100px;justify-items:start"><div id=i style="aspect-ratio:1/2"></div></div>""", 800, 50, 100 },
        { "r: flex;width:0;height:100px|aspect-ratio:1/2;min-height:200px", """<div id=o style="display:flex;width:0;height:100px"><div id=i style="aspect-ratio:1/2;min-height:200px"></div></div>""", 0, 100, 200 },
        { "r: flex;width:min-content;height:100px|aspect-ratio:1/2;overflow:hidden", """<div id=o style="display:flex;width:min-content;height:100px"><div id=i style="aspect-ratio:1/2;overflow:hidden"></div></div>""", 50, 50, 100 },
        { "r: inline-flex;height:100px|aspect-ratio:1/2;min-height:200px", """<div id=o style="display:inline-flex;height:100px"><div id=i style="aspect-ratio:1/2;min-height:200px"></div></div>""", 100, 100, 200 },
        { "s: grid;columns:auto 1fr;width:0|overflow:scroll", """<div id=o style="display:grid;grid-template-columns:auto 1fr;width:0"><div id=i style="overflow:scroll"><div style="width:3000px;height:10px"></div></div></div>""", 0, 0, 25 },
        { "s: grid;columns:auto 1fr;width:0|overflow:scroll;padding:0 4px;border:2px solid", """<div id=o style="display:grid;grid-template-columns:auto 1fr;width:0"><div id=i style="overflow:scroll;padding:0 4px;border:2px solid"><div style="width:3000px;height:10px"></div></div></div>""", 0, 12, 29 },
        { "s: grid;columns:auto 1fr;width:0|overflow:scroll;width:0", """<div id=o style="display:grid;grid-template-columns:auto 1fr;width:0"><div id=i style="overflow:scroll;width:0"><div style="width:3000px;height:10px"></div></div></div>""", 0, 0, 25 },
        { "s: grid;columns:0px 1fr;width:100px|overflow:scroll", """<div id=o style="display:grid;grid-template-columns:0px 1fr;width:100px"><div id=i style="overflow:scroll"><div style="width:3000px;height:10px"></div></div></div>""", 100, 0, 25 },
        { "s: grid;columns:0px 1fr;width:100px|overflow:scroll;padding:0 4px;border:2px solid", """<div id=o style="display:grid;grid-template-columns:0px 1fr;width:100px"><div id=i style="overflow:scroll;padding:0 4px;border:2px solid"><div style="width:3000px;height:10px"></div></div></div>""", 100, 12, 29 },
        { "s: grid;columns:0px 1fr;width:100px|overflow:scroll;width:0", """<div id=o style="display:grid;grid-template-columns:0px 1fr;width:100px"><div id=i style="overflow:scroll;width:0"><div style="width:3000px;height:10px"></div></div></div>""", 100, 0, 25 },
        { "s: grid;columns:5px;|overflow:scroll", """<div id=o style="display:grid;grid-template-columns:5px;"><div id=i style="overflow:scroll"><div style="width:3000px;height:10px"></div></div></div>""", 1280, 5, 25 },
        { "s: grid;columns:5px;|overflow:scroll;padding:0 4px;border:2px solid", """<div id=o style="display:grid;grid-template-columns:5px;"><div id=i style="overflow:scroll;padding:0 4px;border:2px solid"><div style="width:3000px;height:10px"></div></div></div>""", 1280, 12, 29 },
        { "s: grid;columns:5px;|overflow:scroll;width:0", """<div id=o style="display:grid;grid-template-columns:5px;"><div id=i style="overflow:scroll;width:0"><div style="width:3000px;height:10px"></div></div></div>""", 1280, 0, 25 },
        { "s: flex;width:0|overflow:scroll", """<div id=o style="display:flex;width:0"><div id=i style="overflow:scroll"><div style="width:3000px;height:10px"></div></div></div>""", 0, 0, 25 },
        { "s: flex;width:0|overflow:scroll;padding:0 4px;border:2px solid", """<div id=o style="display:flex;width:0"><div id=i style="overflow:scroll;padding:0 4px;border:2px solid"><div style="width:3000px;height:10px"></div></div></div>""", 0, 12, 29 },
        { "s: flex;width:0|overflow:scroll;width:0", """<div id=o style="display:flex;width:0"><div id=i style="overflow:scroll;width:0"><div style="width:3000px;height:10px"></div></div></div>""", 0, 0, 25 },
        { "s: flex;width:5px|overflow:scroll", """<div id=o style="display:flex;width:5px"><div id=i style="overflow:scroll"><div style="width:3000px;height:10px"></div></div></div>""", 5, 5, 25 },
        { "s: flex;width:5px|overflow:scroll;padding:0 4px;border:2px solid", """<div id=o style="display:flex;width:5px"><div id=i style="overflow:scroll;padding:0 4px;border:2px solid"><div style="width:3000px;height:10px"></div></div></div>""", 5, 12, 29 },
        { "s: flex;width:5px|overflow:scroll;width:0", """<div id=o style="display:flex;width:5px"><div id=i style="overflow:scroll;width:0"><div style="width:3000px;height:10px"></div></div></div>""", 5, 0, 25 },
        { "p: grid;width:max-content;columns:minmax(min-content,1fr) 1fr|grid-column:span 2", """<div id=o style="display:grid;width:max-content;grid-template-columns:minmax(min-content,1fr) 1fr"><div id=i style="grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 6000, 6000, 10 },
        { "p: grid;width:min-content;columns:minmax(min-content,1fr) 1fr|grid-column:span 2", """<div id=o style="display:grid;width:min-content;grid-template-columns:minmax(min-content,1fr) 1fr"><div id=i style="grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 10 },
        { "p: grid;width:max-content;columns:minmax(100px,1fr) 1fr|grid-column:span 2", """<div id=o style="display:grid;width:max-content;grid-template-columns:minmax(100px,1fr) 1fr"><div id=i style="grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 10 },
        { "p: grid;width:min-content;columns:minmax(100px,1fr) 1fr|grid-column:span 2", """<div id=o style="display:grid;width:min-content;grid-template-columns:minmax(100px,1fr) 1fr"><div id=i style="grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 100, 100, 10 },
        { "p: grid;width:max-content;columns:minmax(min-content,1fr) 3fr|grid-column:span 2", """<div id=o style="display:grid;width:max-content;grid-template-columns:minmax(min-content,1fr) 3fr"><div id=i style="grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 12000, 12000, 10 },
        { "p: grid;width:min-content;columns:minmax(min-content,1fr) 3fr|grid-column:span 2", """<div id=o style="display:grid;width:min-content;grid-template-columns:minmax(min-content,1fr) 3fr"><div id=i style="grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 10 },
        { "p: grid;width:max-content;columns:minmax(min-content,1fr) 1fr 1fr|grid-column:span 2", """<div id=o style="display:grid;width:max-content;grid-template-columns:minmax(min-content,1fr) 1fr 1fr"><div id=i style="grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 9000, 6000, 10 },
        { "p: grid;width:min-content;columns:minmax(min-content,1fr) 1fr 1fr|grid-column:span 2", """<div id=o style="display:grid;width:min-content;grid-template-columns:minmax(min-content,1fr) 1fr 1fr"><div id=i style="grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 10 },
        { "p: grid;width:max-content;columns:minmax(max-content,1fr) 1fr|grid-column:span 2", """<div id=o style="display:grid;width:max-content;grid-template-columns:minmax(max-content,1fr) 1fr"><div id=i style="grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 6000, 6000, 10 },
        { "p: grid;width:min-content;columns:minmax(max-content,1fr) 1fr|grid-column:span 2", """<div id=o style="display:grid;width:min-content;grid-template-columns:minmax(max-content,1fr) 1fr"><div id=i style="grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 10 },
        { "p: grid;width:max-content;columns:minmax(min-content,0.3fr) 0.3fr|grid-column:span 2", """<div id=o style="display:grid;width:max-content;grid-template-columns:minmax(min-content,0.3fr) 0.3fr"><div id=i style="grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3900, 3270, 10 },
        { "p: grid;width:min-content;columns:minmax(min-content,0.3fr) 0.3fr|grid-column:span 2", """<div id=o style="display:grid;width:min-content;grid-template-columns:minmax(min-content,0.3fr) 0.3fr"><div id=i style="grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 10 },
        { "c: grid;width:800px;columns:auto|min-width:calc-size(auto,size + 10px)", """<div id=o style="display:grid;width:800px;grid-template-columns:auto"><div id=i style="min-width:calc-size(auto,size + 10px)"><div style="width:3000px;height:10px"></div></div></div>""", 800, 3000, 10 },
        { "c: grid;width:min-content|min-width:calc-size(auto,size * 2)", """<div id=o style="display:grid;width:min-content"><div id=i style="min-width:calc-size(auto,size * 2)"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 10 },
        { "c: grid;columns:auto 1fr;width:0|min-width:calc-size(auto,size + 10px);width:100px", """<div id=o style="display:grid;grid-template-columns:auto 1fr;width:0"><div id=i style="min-width:calc-size(auto,size + 10px);width:100px"><div style="width:3000px;height:10px"></div></div></div>""", 0, 100, 10 },
        { "c: grid;columns:100px|min-width:calc-size(auto,size)", """<div id=o style="display:grid;grid-template-columns:100px"><div id=i style="min-width:calc-size(auto,size)"><div style="width:3000px;height:10px"></div></div></div>""", 1280, 100, 10 },
        { "c: flex;width:0|min-width:calc-size(auto,size + 10px);overflow:auto", """<div id=o style="display:flex;width:0"><div id=i style="min-width:calc-size(auto,size + 10px);overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 10, 25 },
        { "c: flex;flex-direction:column;width:800px;height:0|min-width:calc-size(auto,size * 2)", """<div id=o style="display:flex;flex-direction:column;width:800px;height:0"><div id=i style="min-width:calc-size(auto,size * 2)"><div style="width:3000px;height:10px"></div></div></div>""", 800, 800, 10 },
        { "c: flex;flex-direction:column;width:800px;height:0|min-width:calc-size(auto,size + 10px);width:100px", """<div id=o style="display:flex;flex-direction:column;width:800px;height:0"><div id=i style="min-width:calc-size(auto,size + 10px);width:100px"><div style="width:3000px;height:10px"></div></div></div>""", 800, 100, 10 },
        { "g: flex;width:0px|flex:1;overflow:scroll", """<div id=o style="display:flex;width:0px"><div id=i style="flex:1;overflow:scroll"><div style="width:3000px;height:10px"></div></div><div style="flex:1"></div></div>""", 0, 0, 25 },
        { "g: flex;width:0px|flex:0 0 0;overflow:scroll", """<div id=o style="display:flex;width:0px"><div id=i style="flex:0 0 0;overflow:scroll"><div style="width:3000px;height:10px"></div></div><div style="flex:1"></div></div>""", 0, 0, 25 },
        { "g: flex;width:0px|flex:0 1 10px;overflow:scroll", """<div id=o style="display:flex;width:0px"><div id=i style="flex:0 1 10px;overflow:scroll"><div style="width:3000px;height:10px"></div></div><div style="flex:1"></div></div>""", 0, 0, 25 },
        { "g: flex;width:0px|overflow:scroll;width:5px", """<div id=o style="display:flex;width:0px"><div id=i style="overflow:scroll;width:5px"><div style="width:3000px;height:10px"></div></div><div style="flex:1"></div></div>""", 0, 0, 25 },
        { "f: grid;columns:auto auto;width:0px|overflow:scroll;width:5px", """<div style="display:grid;grid-template-columns:auto auto;width:0px"><div id=o style="overflow:scroll;width:5px"><div style="width:3000px;height:10px"></div></div><div id=i style="flex:1"></div></div>""", 5, 0, 25 },
        { "g: flex;width:10px|flex:1;overflow:scroll", """<div id=o style="display:flex;width:10px"><div id=i style="flex:1;overflow:scroll"><div style="width:3000px;height:10px"></div></div><div style="flex:1"></div></div>""", 10, 5, 25 },
        { "g: flex;width:10px|flex:0 0 0;overflow:scroll", """<div id=o style="display:flex;width:10px"><div id=i style="flex:0 0 0;overflow:scroll"><div style="width:3000px;height:10px"></div></div><div style="flex:1"></div></div>""", 10, 0, 25 },
        { "g: flex;width:10px|flex:0 1 10px;overflow:scroll", """<div id=o style="display:flex;width:10px"><div id=i style="flex:0 1 10px;overflow:scroll"><div style="width:3000px;height:10px"></div></div><div style="flex:1"></div></div>""", 10, 10, 25 },
        { "g: flex;width:10px|overflow:scroll;width:5px", """<div id=o style="display:flex;width:10px"><div id=i style="overflow:scroll;width:5px"><div style="width:3000px;height:10px"></div></div><div style="flex:1"></div></div>""", 10, 5, 25 },
        { "f: grid;columns:auto auto;width:10px|overflow:scroll;width:5px", """<div style="display:grid;grid-template-columns:auto auto;width:10px"><div id=o style="overflow:scroll;width:5px"><div style="width:3000px;height:10px"></div></div><div id=i style="flex:1"></div></div>""", 5, 2.5, 25 },
        { "g: flex;width:100px|flex:1;overflow:scroll", """<div id=o style="display:flex;width:100px"><div id=i style="flex:1;overflow:scroll"><div style="width:3000px;height:10px"></div></div><div style="flex:1"></div></div>""", 100, 50, 25 },
        { "g: flex;width:100px|flex:0 0 0;overflow:scroll", """<div id=o style="display:flex;width:100px"><div id=i style="flex:0 0 0;overflow:scroll"><div style="width:3000px;height:10px"></div></div><div style="flex:1"></div></div>""", 100, 0, 25 },
        { "g: flex;width:100px|flex:0 1 10px;overflow:scroll", """<div id=o style="display:flex;width:100px"><div id=i style="flex:0 1 10px;overflow:scroll"><div style="width:3000px;height:10px"></div></div><div style="flex:1"></div></div>""", 100, 10, 25 },
        { "g: flex;width:100px|overflow:scroll;width:5px", """<div id=o style="display:flex;width:100px"><div id=i style="overflow:scroll;width:5px"><div style="width:3000px;height:10px"></div></div><div style="flex:1"></div></div>""", 100, 5, 25 },
        { "f: grid;columns:auto auto;width:100px|overflow:scroll;width:5px", """<div style="display:grid;grid-template-columns:auto auto;width:100px"><div id=o style="overflow:scroll;width:5px"><div style="width:3000px;height:10px"></div></div><div id=i style="flex:1"></div></div>""", 5, 47.5, 25 },
        { "g: width:max-content|overflow:scroll;width:5px", """<div id=o style="width:max-content"><div id=i style="overflow:scroll;width:5px"><div style="width:3000px;height:10px"></div></div></div>""", 5, 5, 25 },
        { "g: width:max-content|overflow:scroll;width:0", """<div id=o style="width:max-content"><div id=i style="overflow:scroll;width:0"><div style="width:3000px;height:10px"></div></div></div>""", 0, 0, 25 },
        { "g: width:max-content|overflow:scroll;width:5px;padding:0 4px", """<div id=o style="width:max-content"><div id=i style="overflow:scroll;width:5px;padding:0 4px"><div style="width:3000px;height:10px"></div></div></div>""", 13, 13, 25 },
        { "g: table|overflow:scroll;width:5px", """<div id=o style="display:table"><div id=i style="overflow:scroll;width:5px"><div style="width:3000px;height:10px"></div></div></div>""", 5, 5, 25 },
        { "g: table|overflow:scroll;width:0", """<div id=o style="display:table"><div id=i style="overflow:scroll;width:0"><div style="width:3000px;height:10px"></div></div></div>""", 0, 0, 25 },
        { "g: table|overflow:scroll;width:5px;padding:0 4px", """<div id=o style="display:table"><div id=i style="overflow:scroll;width:5px;padding:0 4px"><div style="width:3000px;height:10px"></div></div></div>""", 13, 13, 25 },
        { "c: calc on a width below it", """<div id=o style="display:grid;grid-template-columns:auto 1fr;width:0"><div id=i style="min-width:calc-size(auto,size + 40px);width:10px"><div style="width:40px;height:10px"></div></div><div></div></div>""", 0, 40, 10 },
        { "c: calc below the content minimum", """<div id=o style="display:grid;grid-template-columns:auto auto;width:min-content"><div id=i style="min-width:calc-size(auto,size + 5px);width:10px"><div style="width:40px;height:10px"></div></div><div></div></div>""", 10, 10, 10 },
        { "c: calc in a min-content grid", """<div id=o style="display:grid;grid-template-columns:auto auto;width:min-content"><div id=i style="min-width:calc-size(auto,size + 40px)"><div style="width:40px;height:10px"></div></div><div></div></div>""", 40, 40, 10 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheSizesAreThoseOfChrome(string name, string content, double outer, double width, double height)
    {
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><body style='margin:0'>" + content,
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 1280, ViewportHeight = 720 });
        var o = p.Layout.GetBoundingClientRect(Ix.Id(p, "o"));
        var i = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.Equal((name, outer, width, height), (name, o.Width, i.Width, i.Height));
    }
}
