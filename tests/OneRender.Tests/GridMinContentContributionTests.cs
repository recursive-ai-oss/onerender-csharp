using OneRender.Image;
using OneRender.Interaction;
using OneRender.Tests.Support;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// What the items of a grid add to its min-content and max-content width. The expected widths are those Chrome gives: under a min-content
/// constraint a track with an automatic minimum takes the minimum contribution of its items (CSS Grid 2 sections 6.6 and 11.5), so a scroll
/// container adds nothing there, although it would add its content to a block around it.
/// </summary>
public class GridMinContentContributionTests
{
    // Name, content, its width at min-content and max-content, and the width of a box of "width: 100%; max-width: 1280px" holding it in an
    // 800px grid: the automatic minimum of that box is its min-content width.
    public static TheoryData<string, string, double, double, double> Cases => new()
    {
        { "block", """<div style="overflow:auto"><div style="width:3000px;height:10px"></div></div>""", 3000, 3000, 1280 },
        { "t:None", """<div style="display:grid;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "t:auto", """<div style="display:grid;grid-template-columns:auto;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "t:1fr", """<div style="display:grid;grid-template-columns:1fr;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "t:minmax(auto,1fr)", """<div style="display:grid;grid-template-columns:minmax(auto,1fr);"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "t:minmax(0,1fr)", """<div style="display:grid;grid-template-columns:minmax(0,1fr);"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "t:minmax(auto,auto)", """<div style="display:grid;grid-template-columns:minmax(auto,auto);"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "t:minmax(min-content,1fr)", """<div style="display:grid;grid-template-columns:minmax(min-content,1fr);"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "t:min-content", """<div style="display:grid;grid-template-columns:min-content;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "t:max-content", """<div style="display:grid;grid-template-columns:max-content;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "t:fit-content(200px)", """<div style="display:grid;grid-template-columns:fit-content(200px);"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 200, 800 },
        { "t:fit-content(5000px)", """<div style="display:grid;grid-template-columns:fit-content(5000px);"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "t:100px", """<div style="display:grid;grid-template-columns:100px;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 100, 100, 800 },
        { "t:minmax(auto,200px)", """<div style="display:grid;grid-template-columns:minmax(auto,200px);"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 200, 800 },
        { "t:minmax(100px,auto)", """<div style="display:grid;grid-template-columns:minmax(100px,auto);"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 100, 3000, 800 },
        { "t:minmax(auto,max-content)", """<div style="display:grid;grid-template-columns:minmax(auto,max-content);"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "t:minmax(auto,min-content)", """<div style="display:grid;grid-template-columns:minmax(auto,min-content);"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "t:minmax(auto,5000px)", """<div style="display:grid;grid-template-columns:minmax(auto,5000px);"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 5000, 800 },
        { "t:50%", """<div style="display:grid;grid-template-columns:50%;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "t:repeat(auto-fill,200px)", """<div style="display:grid;grid-template-columns:repeat(auto-fill,200px);"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 200, 200, 800 },
        { "t:repeat(auto-fit,minmax(200px,1fr))", """<div style="display:grid;grid-template-columns:repeat(auto-fit,minmax(200px,1fr));"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 200, 3000, 800 },
        { "i:overflow:hidden", """<div style="display:grid;"><div style="overflow:hidden"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "i:overflow:clip", """<div style="display:grid;"><div style="overflow:clip"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "i:overflow:scroll", """<div style="display:grid;"><div style="overflow:scroll"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3015, 800 },
        { "i:overflow:visible", """<div style="display:grid;"><div style="overflow:visible"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "i:overflow-x:auto", """<div style="display:grid;"><div style="overflow-x:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "i:overflow-y:auto", """<div style="display:grid;"><div style="overflow-y:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "i:overflow:auto;min-width:0", """<div style="display:grid;"><div style="overflow:auto;min-width:0"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "i:overflow:auto;min-width:200px", """<div style="display:grid;"><div style="overflow:auto;min-width:200px"><div style="width:3000px;height:10px"></div></div></div>""", 200, 3000, 800 },
        { "i:overflow:auto;min-width:auto", """<div style="display:grid;"><div style="overflow:auto;min-width:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "i:overflow:auto;min-width:min-content", """<div style="display:grid;"><div style="overflow:auto;min-width:min-content"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "i:overflow:auto;width:50%", """<div style="display:grid;"><div style="overflow:auto;width:50%"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "i:overflow:auto;width:300px", """<div style="display:grid;"><div style="overflow:auto;width:300px"><div style="width:3000px;height:10px"></div></div></div>""", 300, 300, 800 },
        { "i:overflow:auto;max-width:400px", """<div style="display:grid;"><div style="overflow:auto;max-width:400px"><div style="width:3000px;height:10px"></div></div></div>""", 0, 400, 800 },
        { "i:overflow:auto;width:min-content", """<div style="display:grid;"><div style="overflow:auto;width:min-content"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "i:overflow:auto;padding:0 7px;border:3px solid;margin:0 5px", """<div style="display:grid;"><div style="overflow:auto;padding:0 7px;border:3px solid;margin:0 5px"><div style="width:3000px;height:10px"></div></div></div>""", 30, 3030, 800 },
        { "i:overflow:visible;min-width:0", """<div style="display:grid;"><div style="overflow:visible;min-width:0"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "i:overflow:visible;width:50%", """<div style="display:grid;"><div style="overflow:visible;width:50%"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "i:overflow:visible;max-width:400px", """<div style="display:grid;"><div style="overflow:visible;max-width:400px"><div style="width:3000px;height:10px"></div></div></div>""", 400, 400, 800 },
        { "i:overflow:auto;min-width:10%", """<div style="display:grid;"><div style="overflow:auto;min-width:10%"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "i:width:50%;min-width:0", """<div style="display:grid;"><div style="width:50%;min-width:0"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "two-rows S+T", """<div style="display:grid;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div><div style="width:50px;height:10px"></div></div>""", 50, 3000, 800 },
        { "two-cols S,T", """<div style="display:grid;grid-template-columns:auto auto;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div><div style="width:50px;height:10px"></div></div>""", 50, 3050, 800 },
        { "two-cols S,S", """<div style="display:grid;grid-template-columns:auto auto;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div><div style="overflow:auto"><div style="width:2000px;height:10px"></div></div></div>""", 0, 5000, 800 },
        { "two-cols S,V", """<div style="display:grid;grid-template-columns:auto auto;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div><div style="overflow:visible"><div style="width:200px;height:10px"></div></div></div>""", 200, 3200, 800 },
        { "span auto auto", """<div style="display:grid;grid-template-columns:auto auto;"><div style="overflow:auto;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "span-vis auto auto", """<div style="display:grid;grid-template-columns:auto auto;"><div style="overflow:visible;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "span 1fr 1fr", """<div style="display:grid;grid-template-columns:1fr 1fr;"><div style="overflow:auto;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "span-vis 1fr 1fr", """<div style="display:grid;grid-template-columns:1fr 1fr;"><div style="overflow:visible;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "span auto 1fr", """<div style="display:grid;grid-template-columns:auto 1fr;"><div style="overflow:auto;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "span-vis auto 1fr", """<div style="display:grid;grid-template-columns:auto 1fr;"><div style="overflow:visible;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "span 100px auto", """<div style="display:grid;grid-template-columns:100px auto;"><div style="overflow:auto;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 100, 3000, 800 },
        { "span-vis 100px auto", """<div style="display:grid;grid-template-columns:100px auto;"><div style="overflow:visible;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "span min-content auto", """<div style="display:grid;grid-template-columns:min-content auto;"><div style="overflow:auto;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "span-vis min-content auto", """<div style="display:grid;grid-template-columns:min-content auto;"><div style="overflow:visible;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "span auto fit-content(100px)", """<div style="display:grid;grid-template-columns:auto fit-content(100px);"><div style="overflow:auto;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "span-vis auto fit-content(100px)", """<div style="display:grid;grid-template-columns:auto fit-content(100px);"><div style="overflow:visible;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "span minmax(auto,100px) auto", """<div style="display:grid;grid-template-columns:minmax(auto,100px) auto;"><div style="overflow:auto;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "span-vis minmax(auto,100px) auto", """<div style="display:grid;grid-template-columns:minmax(auto,100px) auto;"><div style="overflow:visible;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "span minmax(min-content,auto) auto", """<div style="display:grid;grid-template-columns:minmax(min-content,auto) auto;"><div style="overflow:auto;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "span-vis minmax(min-content,auto) auto", """<div style="display:grid;grid-template-columns:minmax(min-content,auto) auto;"><div style="overflow:visible;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "span-min200", """<div style="display:grid;grid-template-columns:auto auto;"><div style="overflow:auto;grid-column:span 2;min-width:200px"><div style="width:3000px;height:10px"></div></div></div>""", 200, 3000, 800 },
        { "flex row", """<div style="display:flex"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "flex row vis", """<div style="display:flex"><div style="overflow:visible"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "flex column", """<div style="display:flex;flex-direction:column"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "flex wrap", """<div style="display:flex;flex-wrap:wrap"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "grid-in-grid-in", """<div style="display:grid;"><div style="display:grid;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div></div>""", 0, 3000, 800 },
        { "block-in-grid", """<div style="display:grid;"><div><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div></div>""", 3000, 3000, 1280 },
        { "block-in-grid scroll-outer", """<div style="display:grid;"><div style="overflow:auto"><div style="overflow:visible"><div style="width:3000px;height:10px"></div></div></div></div>""", 0, 3000, 800 },
        { "grid vis nested", """<div style="display:grid;"><div style="overflow:visible"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "grid-inline-flow", """<div style="display:grid;grid-auto-flow:column"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div><div style="width:50px;height:10px"></div></div>""", 50, 3050, 800 },
        { "grid-autocols", """<div style="display:grid;grid-auto-columns:minmax(auto,1fr)"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "fit-content width", """<div style="display:grid;"><div style="overflow:auto;width:fit-content"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "pct width vis", """<div style="display:grid;"><div style="overflow:visible;width:100%"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "pct width scroll", """<div style="display:grid;"><div style="overflow:auto;width:100%;max-width:1280px"><div style="width:3000px;height:10px"></div></div></div>""", 0, 1280, 800 },
        { "calc-min scroll", """<div style="display:grid;"><div style="overflow:auto;min-width:calc(50% + 100px)"><div style="width:3000px;height:10px"></div></div></div>""", 100, 3000, 800 },
        { "flex item scroll", """<div style="display:grid;"><div style="display:flex;overflow-x:scroll"><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div></div></div>""", 0, 2160, 800 },
        { "pad grid flex scroll", """<div style="display:grid;"><div style="display:grid;padding:0 16px"><div style="display:flex;overflow-x:scroll"><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div><div style="width:180px;height:5px"></div></div></div></div>""", 32, 2192, 800 },
        { "fixed+auto two", """<div style="display:grid;grid-template-columns:100px auto;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 100, 3100, 800 },
        { "fr two", """<div style="display:grid;grid-template-columns:1fr 2fr;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div><div style="overflow:visible"><div style="width:200px;height:10px"></div></div></div>""", 200, 9000, 800 },
        { "fr two min0 vis", """<div style="display:grid;grid-template-columns:1fr 1fr;"><div style="overflow:visible;min-width:0"><div style="width:3000px;height:10px"></div></div><div style="overflow:visible"><div style="width:200px;height:10px"></div></div></div>""", 200, 6000, 800 },
        { "span auto auto + singles", """<div style="display:grid;grid-template-columns:auto auto;"><div style="overflow:auto;grid-column:span 2"><div style="width:3000px;height:10px"></div></div><div style="width:50px;height:10px"></div><div style="width:50px;height:10px"></div></div>""", 100, 3000, 800 },
        { "span 3 mixed", """<div style="display:grid;grid-template-columns:100px auto min-content;"><div style="overflow:auto;grid-column:span 3"><div style="width:3000px;height:10px"></div></div><div style="width:50px;height:10px"></div></div>""", 3000, 3000, 1280 },
        { "span flex+min-content", """<div style="display:grid;grid-template-columns:min-content 1fr;"><div style="overflow:auto;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "span-vis flex+min-content", """<div style="display:grid;grid-template-columns:min-content 1fr;"><div style="overflow:visible;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "span flex minmax(min-content)", """<div style="display:grid;grid-template-columns:minmax(min-content,1fr) minmax(min-content,1fr);"><div style="overflow:auto;grid-column:span 2"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "flex minmax(min-content) single", """<div style="display:grid;grid-template-columns:minmax(min-content,1fr);"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 3000, 3000, 1280 },
        { "subgrid", """<div style="display:grid;grid-template-columns:auto auto;"><div style="display:grid;grid-template-columns:subgrid;grid-column:span 2"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div><div style="width:50px;height:10px"></div></div></div>""", 50, 3050, 800 },
        { "subgrid vis", """<div style="display:grid;grid-template-columns:auto auto;"><div style="display:grid;grid-template-columns:subgrid;grid-column:span 2"><div style="overflow:visible"><div style="width:3000px;height:10px"></div></div><div style="width:50px;height:10px"></div></div></div>""", 3050, 3050, 1280 },
        { "gap", """<div style="display:grid;grid-template-columns:auto auto;column-gap:11px"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 11, 6011, 800 },
        { "inner float", """<div style="float:left"><div style="display:grid;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div></div>""", 0, 3000, 800 },
        { "inline-grid", """<div style="display:inline-grid"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 3000, 800 },
        { "grid min-content width", """<div style="display:grid;width:min-content"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0, 0, 800 },
        { "grid as flex item", """<div style="display:flex"><div style="display:grid;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div></div>""", 0, 3000, 800 },
        { "grid in table", """<table style="border-spacing:0"><tr><td style="padding:0"><div style="display:grid;"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div></td></tr></table>""", 0, 3000, 800 },
        { "img scroll", """<div style="display:grid;"><img style="overflow:hidden" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==" width=300 height=10></div>""", 300, 300, 800 },
        { "aspect scroll", """<div style="display:grid;"><div style="overflow:auto;aspect-ratio:2;height:100px"></div></div>""", 0, 200, 800 },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheWidthsAreThoseOfChrome(string name, string content, double minContent, double maxContent, double outer)
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><body style='margin:0;font:16px sans-serif'><div id=a style='width:min-content'>" + content
            + "</div><div id=b style='width:max-content'>" + content
            + "</div><div style='display:grid;width:800px'><div id=c style='width:100%;max-width:1280px;margin:0 auto'>" + content + "</div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 1280, ViewportHeight = 720, Replaced = new ImageStore(address => Convert.FromBase64String(address[(address.IndexOf(',') + 1)..])) });
        double Width(string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id)).Width;
        Assert.Equal((name, minContent, maxContent, outer), (name, Width("a"), Width("b"), Width("c")));
    }

    // Name, a grid, and the size Chrome gives its first item: the height for the rows, the width for the rest.
    public static TheoryData<string, string, double> ItemSizes => new()
    {
        { "overflow:auto @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto;min-width:calc(50% + 100px) @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;min-width:calc(50% + 100px)"><div style="width:3000px;height:10px"></div></div></div>""", 150 },
        { "overflow:visible;min-width:calc(50% + 100px) @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:visible;min-width:calc(50% + 100px)"><div style="width:3000px;height:10px"></div></div></div>""", 150 },
        { "overflow:auto;min-width:min(50%,100px) @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;min-width:min(50%,100px)"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto;min-width:max(50%,100px) @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;min-width:max(50%,100px)"><div style="width:3000px;height:10px"></div></div></div>""", 100 },
        { "overflow:auto;width:calc(50% + 100px) @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;width:calc(50% + 100px)"><div style="width:3000px;height:10px"></div></div></div>""", 100 },
        { "overflow:auto;min-width:fit-content @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;min-width:fit-content"><div style="width:3000px;height:10px"></div></div></div>""", 3000 },
        { "overflow:auto;min-width:max-content @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;min-width:max-content"><div style="width:3000px;height:10px"></div></div></div>""", 3000 },
        { "overflow:auto;max-width:max-content @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;max-width:max-content"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "rows overflow:auto @ height:min-content", """<div style="display:grid;height:min-content"><div style="overflow:auto"><div style="width:3000px;height:3000px"></div></div></div>""", 3015 },
        { "rows overflow:auto @ height:0px", """<div style="display:grid;height:0px"><div style="overflow:auto"><div style="width:3000px;height:3000px"></div></div></div>""", 0 },
        { "rows overflow:auto @ height:50px", """<div style="display:grid;height:50px"><div style="overflow:auto"><div style="width:3000px;height:3000px"></div></div></div>""", 50 },
        { "rows overflow:auto @ grid-template-rows:minmax(auto,1fr);height:40px", """<div style="display:grid;grid-template-rows:minmax(auto,1fr);height:40px"><div style="overflow:auto"><div style="width:3000px;height:3000px"></div></div></div>""", 40 },
        { "rows overflow:auto @ height:max-content", """<div style="display:grid;height:max-content"><div style="overflow:auto"><div style="width:3000px;height:3000px"></div></div></div>""", 3015 },
        { "rows overflow:visible @ height:min-content", """<div style="display:grid;height:min-content"><div style="overflow:visible"><div style="width:3000px;height:3000px"></div></div></div>""", 3000 },
        { "rows overflow:visible @ height:0px", """<div style="display:grid;height:0px"><div style="overflow:visible"><div style="width:3000px;height:3000px"></div></div></div>""", 3000 },
        { "rows overflow:visible @ height:50px", """<div style="display:grid;height:50px"><div style="overflow:visible"><div style="width:3000px;height:3000px"></div></div></div>""", 3000 },
        { "rows overflow:visible @ grid-template-rows:minmax(auto,1fr);height:40px", """<div style="display:grid;grid-template-rows:minmax(auto,1fr);height:40px"><div style="overflow:visible"><div style="width:3000px;height:3000px"></div></div></div>""", 3000 },
        { "rows overflow:visible @ height:max-content", """<div style="display:grid;height:max-content"><div style="overflow:visible"><div style="width:3000px;height:3000px"></div></div></div>""", 3000 },
        { "rows overflow:scroll @ height:min-content", """<div style="display:grid;height:min-content"><div style="overflow:scroll"><div style="width:3000px;height:3000px"></div></div></div>""", 3015 },
        { "rows overflow:scroll @ height:0px", """<div style="display:grid;height:0px"><div style="overflow:scroll"><div style="width:3000px;height:3000px"></div></div></div>""", 0 },
        { "rows overflow:scroll @ height:50px", """<div style="display:grid;height:50px"><div style="overflow:scroll"><div style="width:3000px;height:3000px"></div></div></div>""", 50 },
        { "rows overflow:scroll @ grid-template-rows:minmax(auto,1fr);height:40px", """<div style="display:grid;grid-template-rows:minmax(auto,1fr);height:40px"><div style="overflow:scroll"><div style="width:3000px;height:3000px"></div></div></div>""", 40 },
        { "rows overflow:scroll @ height:max-content", """<div style="display:grid;height:max-content"><div style="overflow:scroll"><div style="width:3000px;height:3000px"></div></div></div>""", 3015 },
        { "overflow:scroll;min-width:200px @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:scroll;min-width:200px"><div style="width:3000px;height:10px"></div></div></div>""", 200 },
        { "overflow:scroll;width:200px @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:scroll;width:200px"><div style="width:3000px;height:10px"></div></div></div>""", 200 },
        { "overflow:auto;min-width:calc-size(auto,size) @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;min-width:calc-size(auto,size)"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto;min-width:calc-size(auto,size + 10px) @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;min-width:calc-size(auto,size + 10px)"><div style="width:3000px;height:10px"></div></div></div>""", 10 },
        { "overflow:auto;min-width:calc-size(min-content,size) @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;min-width:calc-size(min-content,size)"><div style="width:3000px;height:10px"></div></div></div>""", 3000 },
        { "overflow:visible;min-width:10% @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:visible;min-width:10%"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:visible;min-width:fit-content @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:visible;min-width:fit-content"><div style="width:3000px;height:10px"></div></div></div>""", 3000 },
        { "overflow:visible;min-width:-webkit-fill-available @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:visible;min-width:-webkit-fill-available"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto;min-width:stretch @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;min-width:stretch"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:visible;min-width:stretch @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:visible;min-width:stretch"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto;contain:inline-size;contain-intrinsic-width:70px @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;contain:inline-size;contain-intrinsic-width:70px"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto;margin:0 5px;padding:0 10% @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;margin:0 5px;padding:0 10%"><div style="width:3000px;height:10px"></div></div></div>""", 2 },
        { "overflow:auto;width:10% @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:auto;width:10%"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:visible;width:fit-content @ grid-template-columns:auto 1fr;width:0px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px"><div style="overflow:visible;width:fit-content"><div style="width:3000px;height:10px"></div></div></div>""", 3000 },
        { "height:100px;aspect-ratio:1/2 content 0 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="height:100px;aspect-ratio:1/2"></div></div>""", 50 },
        { "height:100px;aspect-ratio:1/2;overflow:hidden content 0 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="height:100px;aspect-ratio:1/2;overflow:hidden"></div></div>""", 50 },
        { "height:100px;aspect-ratio:1/2;overflow:hidden content 200 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="height:100px;aspect-ratio:1/2;overflow:hidden"><div style="width:200px;height:1px"></div></div></div>""", 50 },
        { "height:100px;aspect-ratio:1/2;min-width:0 content 0 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="height:100px;aspect-ratio:1/2;min-width:0"></div></div>""", 50 },
        { "height:100px;aspect-ratio:1/2;min-width:0 content 200 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="height:100px;aspect-ratio:1/2;min-width:0"><div style="width:200px;height:1px"></div></div></div>""", 50 },
        { "height:100px;aspect-ratio:1;max-width:25px content 0 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="height:100px;aspect-ratio:1;max-width:25px"></div></div>""", 25 },
        { "height:100px;aspect-ratio:1;max-width:25px content 200 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="height:100px;aspect-ratio:1;max-width:25px"><div style="width:200px;height:1px"></div></div></div>""", 25 },
        { "height:100px;aspect-ratio:.1;min-width:25px content 0 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="height:100px;aspect-ratio:.1;min-width:25px"></div></div>""", 25 },
        { "height:100px;aspect-ratio:.1;min-width:25px content 200 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="height:100px;aspect-ratio:.1;min-width:25px"><div style="width:200px;height:1px"></div></div></div>""", 25 },
        { "height:100%;aspect-ratio:1/2 content 0 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="height:100%;aspect-ratio:1/2"></div></div>""", 50 },
        { "height:100%;aspect-ratio:1/2 content 200 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="height:100%;aspect-ratio:1/2"><div style="width:200px;height:1px"></div></div></div>""", 200 },
        { "min-height:100px;aspect-ratio:1/2 content 0 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="min-height:100px;aspect-ratio:1/2"></div></div>""", 50 },
        { "min-height:100px;aspect-ratio:1/2 content 200 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="min-height:100px;aspect-ratio:1/2"><div style="width:200px;height:1px"></div></div></div>""", 200 },
        { "max-height:100px;aspect-ratio:1/2 content 200 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="max-height:100px;aspect-ratio:1/2"><div style="width:200px;height:1px"></div></div></div>""", 50 },
        { "aspect-ratio:1/2 content 200 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><div style="aspect-ratio:1/2"><div style="width:200px;height:1px"></div></div></div>""", 200 },
        { "img height:100px @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><img style="height:100px" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 200 },
        { "img height:5px @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><img style="height:5px" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 10 },
        { "img min-height:100px @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><img style="min-height:100px" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 200 },
        { "img width:100% @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><img style="width:100%" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 0 },
        { "img height:100px;min-width:0 @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><img style="height:100px;min-width:0" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 200 },
        { "img height:100px;max-width:30px @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><img style="height:100px;max-width:30px" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 30 },
        { "img height:100% @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><img style="height:100%" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 200 },
        { "img max-width:100% @ grid-template-columns:auto 1fr;width:0px;height:100px", """<div style="display:grid;grid-template-columns:auto 1fr;width:0px;height:100px"><img style="max-width:100%" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 0 },
    };

    [Theory]
    [MemberData(nameof(ItemSizes))]
    public void TheItemIsAsLargeAsInChrome(string name, string grid, double size)
    {
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><body style='margin:0'><div id=a>" + grid + "</div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 1280, ViewportHeight = 720, Replaced = new ImageStore(address => Convert.FromBase64String(address[(address.IndexOf(',') + 1)..])) });
        var box = p.Layout.GetBoundingClientRect(Ix.Id(p, "a").FirstElementChild.FirstElementChild);
        Assert.Equal((name, size), (name, name.StartsWith("rows", StringComparison.Ordinal) ? box.Height : box.Width));
    }

    // Name, a grid of "width: min-content", and the width Chrome gives it.
    public static TheoryData<string, string, double> MinContentWidths => new()
    {
        { "overflow:scroll @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:scroll"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:scroll;padding:0 7px;border:3px solid @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:scroll;padding:0 7px;border:3px solid"><div style="width:3000px;height:10px"></div></div></div>""", 20 },
        { "overflow:scroll;scrollbar-gutter:stable @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:scroll;scrollbar-gutter:stable"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:hidden;scrollbar-gutter:stable @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:hidden;scrollbar-gutter:stable"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:scroll;min-width:0 @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:scroll;min-width:0"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto;min-width:calc(50% + 100px) @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;min-width:calc(50% + 100px)"><div style="width:3000px;height:10px"></div></div></div>""", 100 },
        { "overflow:visible;min-width:calc(50% + 100px) @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:visible;min-width:calc(50% + 100px)"><div style="width:3000px;height:10px"></div></div></div>""", 100 },
        { "overflow:auto;min-width:min(50%,100px) @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;min-width:min(50%,100px)"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto;min-width:max(50%,100px) @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;min-width:max(50%,100px)"><div style="width:3000px;height:10px"></div></div></div>""", 100 },
        { "overflow:auto;width:calc(50% + 100px) @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;width:calc(50% + 100px)"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto;min-width:fit-content @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;min-width:fit-content"><div style="width:3000px;height:10px"></div></div></div>""", 3000 },
        { "overflow:auto;min-width:max-content @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;min-width:max-content"><div style="width:3000px;height:10px"></div></div></div>""", 3000 },
        { "overflow:auto;max-width:max-content @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;max-width:max-content"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:scroll;min-width:200px @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:scroll;min-width:200px"><div style="width:3000px;height:10px"></div></div></div>""", 200 },
        { "overflow:scroll;min-width:5px @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:scroll;min-width:5px"><div style="width:3000px;height:10px"></div></div></div>""", 5 },
        { "overflow:scroll;width:200px @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:scroll;width:200px"><div style="width:3000px;height:10px"></div></div></div>""", 200 },
        { "overflow:auto;min-width:calc-size(auto,size) @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;min-width:calc-size(auto,size)"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto;min-width:calc-size(auto,size + 10px) @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;min-width:calc-size(auto,size + 10px)"><div style="width:3000px;height:10px"></div></div></div>""", 10 },
        { "overflow:auto;min-width:calc-size(min-content,size) @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;min-width:calc-size(min-content,size)"><div style="width:3000px;height:10px"></div></div></div>""", 3000 },
        { "overflow:visible;min-width:10% @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:visible;min-width:10%"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:visible;min-width:fit-content @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:visible;min-width:fit-content"><div style="width:3000px;height:10px"></div></div></div>""", 3000 },
        { "overflow:visible;min-width:-webkit-fill-available @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:visible;min-width:-webkit-fill-available"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto;min-width:stretch @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;min-width:stretch"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:visible;min-width:stretch @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:visible;min-width:stretch"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto;contain:inline-size;contain-intrinsic-width:70px @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;contain:inline-size;contain-intrinsic-width:70px"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:auto;margin:0 5px;padding:0 10% @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;margin:0 5px;padding:0 10%"><div style="width:3000px;height:10px"></div></div></div>""", 10 },
        { "overflow:auto;width:10% @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:auto;width:10%"><div style="width:3000px;height:10px"></div></div></div>""", 0 },
        { "overflow:visible;width:fit-content @ width:min-content", """<div style="display:grid;width:min-content"><div style="overflow:visible;width:fit-content"><div style="width:3000px;height:10px"></div></div></div>""", 3000 },
        { "height:100px;aspect-ratio:1/2 content 0 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="height:100px;aspect-ratio:1/2"></div></div>""", 50 },
        { "height:100px;aspect-ratio:1/2 content 200 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="height:100px;aspect-ratio:1/2"><div style="width:200px;height:1px"></div></div></div>""", 200 },
        { "height:100px;aspect-ratio:1/2;overflow:hidden content 0 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="height:100px;aspect-ratio:1/2;overflow:hidden"></div></div>""", 0 },
        { "height:100px;aspect-ratio:1/2;overflow:hidden content 200 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="height:100px;aspect-ratio:1/2;overflow:hidden"><div style="width:200px;height:1px"></div></div></div>""", 0 },
        { "height:100px;aspect-ratio:1/2;min-width:0 content 0 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="height:100px;aspect-ratio:1/2;min-width:0"></div></div>""", 0 },
        { "height:100px;aspect-ratio:1/2;min-width:0 content 200 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="height:100px;aspect-ratio:1/2;min-width:0"><div style="width:200px;height:1px"></div></div></div>""", 0 },
        { "height:100px;aspect-ratio:1;max-width:25px content 0 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="height:100px;aspect-ratio:1;max-width:25px"></div></div>""", 25 },
        { "height:100px;aspect-ratio:1;max-width:25px content 200 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="height:100px;aspect-ratio:1;max-width:25px"><div style="width:200px;height:1px"></div></div></div>""", 25 },
        { "height:100px;aspect-ratio:.1;min-width:25px content 0 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="height:100px;aspect-ratio:.1;min-width:25px"></div></div>""", 25 },
        { "height:100px;aspect-ratio:.1;min-width:25px content 200 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="height:100px;aspect-ratio:.1;min-width:25px"><div style="width:200px;height:1px"></div></div></div>""", 25 },
        { "height:100%;aspect-ratio:1/2 content 0 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="height:100%;aspect-ratio:1/2"></div></div>""", 50 },
        { "height:100%;aspect-ratio:1/2 content 200 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="height:100%;aspect-ratio:1/2"><div style="width:200px;height:1px"></div></div></div>""", 200 },
        { "min-height:100px;aspect-ratio:1/2 content 0 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="min-height:100px;aspect-ratio:1/2"></div></div>""", 50 },
        { "min-height:100px;aspect-ratio:1/2 content 200 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="min-height:100px;aspect-ratio:1/2"><div style="width:200px;height:1px"></div></div></div>""", 200 },
        { "aspect-ratio:1/2 content 200 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><div style="aspect-ratio:1/2"><div style="width:200px;height:1px"></div></div></div>""", 200 },
        { "img height:100px @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><img style="height:100px" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 200 },
        { "img height:5px @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><img style="height:5px" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 10 },
        { "img min-height:100px @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><img style="min-height:100px" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 200 },
        { "img width:100% @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><img style="width:100%" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 0 },
        { "img height:100px;min-width:0 @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><img style="height:100px;min-width:0" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 0 },
        { "img height:100px;max-width:30px @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><img style="height:100px;max-width:30px" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 30 },
        { "img height:100% @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><img style="height:100%" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 200 },
        { "img max-width:100% @ width:min-content;height:100px", """<div style="display:grid;width:min-content;height:100px"><img style="max-width:100%" src="data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAABQAAAAKCAAAAACRPiE6AAAAD0lEQVR4nGNowAIYhrIgAAc5ZAHyxX4TAAAAAElFTkSuQmCC"></div>""", 0 },
    };

    [Theory]
    [MemberData(nameof(MinContentWidths))]
    public void TheMinContentWidthIsThatOfChrome(string name, string grid, double size)
    {
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><body style='margin:0'><div id=a>" + grid + "</div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 1280, ViewportHeight = 720, Replaced = new ImageStore(address => Convert.FromBase64String(address[(address.IndexOf(',') + 1)..])) });
        var box = p.Layout.GetBoundingClientRect(Ix.Id(p, "a").FirstElementChild);
        Assert.Equal((name, size), (name, name.StartsWith("rows", StringComparison.Ordinal) ? box.Height : box.Width));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void EditedNestedGridsEqualAFreshPage(int seed)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><body style='margin:0'><div style='display:grid;width:800px'><div style='max-width:1280px;margin:0 auto'>"
            + "<div style='display:grid;padding:0 16px'><div id=s style='overflow:hidden'><div id=w style='width:3000px'>x</div></div><div id=t>y</div></div></div></div>");
        InteractivePage p = InteractivePage.Create(md, StructuralEditEqualityTests.Options());
        // No box with a scrollbar here: the styles change what the scroll container asks of the tracks.
        string[] outer = ["overflow:hidden", "overflow:visible", "overflow:clip", "overflow:hidden;min-width:200px", "overflow:hidden;min-width:min-content",
            "overflow:hidden;min-width:calc(10% + 30px)", "overflow:hidden;width:300px", "overflow:visible;min-width:0"];
        string[] inner = ["width:3000px", "width:100px", "width:900px;height:40px", "width:50%"];
        var random = new Random(seed);
        for (int step = 0; step < 40; step++)
        {
            if (random.Next(2) == 0)
            {
                StructuralEditEqualityTests.Find(md, "s").SetAttribute("style", outer[random.Next(outer.Length)]);
            }
            else
            {
                StructuralEditEqualityTests.Find(md, "w").SetAttribute("style", inner[random.Next(inner.Length)]);
            }

            StructuralEditEqualityTests.AssertSameAsFresh(p, md, "step " + step);
        }
    }
}
