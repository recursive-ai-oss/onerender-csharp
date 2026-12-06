using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The page's style sheets and style attributes reach the elements of an inline svg (SVG 2 section 6: author rules and the style
/// attribute beat presentation attributes, which beat inherited values).
/// </summary>
public class InlineSvgStyleTests
{
    private static readonly (int, int, int) Red = (255, 0, 0);
    private static readonly (int, int, int) Green = (0, 128, 0);
    private static readonly (int, int, int) Blue = (0, 0, 255);
    private static readonly (int, int, int) White = (255, 255, 255);
    private static readonly (int, int, int) Black = (0, 0, 0);

    private static RgbaImage Render(string style, string body) =>
        HtmlRender.ToImage("<!DOCTYPE html><html><head><style>" + style + "</style></head><body style='margin:0'>" + body + "</body></html>",
            new HtmlRenderOptions { Width = 40, Height = 40 });

    private static void Is((int R, int G, int B) expected, RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        int r = img.Pixels[o], g = img.Pixels[o + 1], b = img.Pixels[o + 2];
        Assert.True(Math.Abs(r - expected.R) <= 3 && Math.Abs(g - expected.G) <= 3 && Math.Abs(b - expected.B) <= 3,
            "pixel (" + x + "," + y + ") is " + r + "," + g + "," + b + ", expected " + expected.R + "," + expected.G + "," + expected.B);
    }

    // A 40 x 40 svg whose one rect covers a 20 x 20 square at the top left; the square's centre is (10, 10), the rest is white.
    private static string Square(string attrs, string parentOpen = "", string parentClose = "") =>
        "<svg width='40' height='40'>" + parentOpen + "<rect " + attrs + " width='20' height='20'/>" + parentClose + "</svg>";

    // SVG 2 section 6.6 and CSS Transforms 1 section 6: the transform-origin attribute turns the transform about that point exactly once,
    // whether the transform came from the attribute or from the page's cascade. Rotating the 20 x 20 square a quarter turn about
    // (0, 20) moves it from the top left to the bottom left.
    [Theory]
    [InlineData("transform='rotate(90)' transform-origin='0 20px'")]
    [InlineData("transform='rotate(90)' style='transform-origin:0 20px'")]
    [InlineData("style='transform:rotate(90deg);transform-origin:0 20px'")]
    public void TheTransformOriginTurnsTheTransformOnce(string attrs)
    {
        RgbaImage img = Render("", Square(attrs + " fill='#00f'"));
        Is(Blue, img, 10, 30);
        Is(White, img, 10, 10);
        Is(White, img, 30, 30);
    }

    [Fact]
    public void AClassRuleStrokesAPath()
    {
        RgbaImage img = Render(".p{stroke:red}", "<svg width='40' height='40' viewBox='0 0 8 8'><path class='p' d='M0 4h8'/></svg>");
        Is(Red, img, 20, 20);
        Is(White, img, 20, 5);
    }

    [Fact]
    public void TheIssueRepro()
    {
        RgbaImage img = Render(".p{stroke:red}", "<svg width='40' height='40' viewBox='0 0 8 8'><path class='p' d='M0 4h8'/></svg>");
        Is(Red, img, 20, 20);
    }

    [Theory]
    [InlineData("rect{fill:#00f}", "")]
    [InlineData("#r{fill:#00f}", "id='r'")]
    [InlineData(".c{fill:#00f}", "class='c'")]
    [InlineData("svg rect{fill:#00f}", "")]
    [InlineData("svg > rect{fill:#00f}", "")]
    [InlineData("rect[data-k]{fill:#00f}", "data-k='1'")]
    [InlineData("rect:first-child{fill:#00f}", "")]
    public void SelectorsMatchSvgElements(string css, string attrs)
    {
        Is(Blue, Render(css, Square(attrs)), 10, 10);
        Is(White, Render(css, Square(attrs)), 30, 30);
    }

    [Fact]
    public void ADescendantSelectorCanStartInHtml()
    {
        Is(Blue, Render("div.icon rect{fill:#00f}", "<div class='icon'>" + Square("") + "</div>"), 10, 10);
    }

    [Fact]
    public void RulesReachCirclesGroupsAndText()
    {
        RgbaImage img = Render("circle{fill:#00f}g.x rect{fill:#0f0}", "<svg width='40' height='40'><circle cx='10' cy='10' r='8'/><g class='x'><rect x='20' y='20' width='10' height='10'/></g></svg>");
        Is(Blue, img, 10, 10);
        Is((0, 255, 0), img, 25, 25);
    }

    [Fact]
    public void AGroupRuleIsInheritedByItsChildren()
    {
        Is(Blue, Render("g{fill:#00f}", Square("", "<g>", "</g>")), 10, 10);
    }

    [Fact]
    public void FillSetOnTheSvgElementIsInherited()
    {
        Is(Blue, Render("svg{fill:#00f}", Square("")), 10, 10);
    }

    [Fact]
    public void FillAndColorInheritFromTheHtmlParent()
    {
        Is(Blue, Render("div{fill:#00f}", "<div>" + Square("") + "</div>"), 10, 10);
        Is(Blue, Render("div{color:#00f}", "<div>" + Square("fill='currentColor'") + "</div>"), 10, 10);
        Is(Blue, Render("body{color:#00f}", Square("fill='currentColor'")), 10, 10);
    }

    [Fact]
    public void ColorSetOnAGroupIsTheCurrentColorOfItsChildren()
    {
        Is(Blue, Render("g{color:#00f}", Square("fill='currentColor'", "<g>", "</g>")), 10, 10);
    }

    [Fact]
    public void AnAuthorRuleBeatsAPresentationAttribute()
    {
        Is(Blue, Render("rect{fill:#00f}", Square("fill='red'")), 10, 10);
    }

    [Fact]
    public void APresentationAttributeBeatsAnInheritedValue()
    {
        Is(Red, Render("g{fill:#00f}", Square("fill='red'", "<g>", "</g>")), 10, 10);
        Is(Red, Render("div{fill:#00f}", "<div>" + Square("").Replace("<svg ", "<svg fill='red' ") + "</div>"), 10, 10);
    }

    [Fact]
    public void TheStyleAttributeBeatsRulesAndAttributes()
    {
        Is(Green, Render("rect{fill:#00f}", Square("fill='red' style='fill:green'")), 10, 10);
        Is(Green, Render("#r{fill:#00f}", Square("id='r' fill='red' style='fill:green'")), 10, 10);
    }

    [Fact]
    public void AStyleAttributeAloneStillWorks()
    {
        Is(Green, Render("", Square("style='fill:green'")), 10, 10);
    }

    [Fact]
    public void ASpecificRuleBeatsAGeneralOne()
    {
        Is(Green, Render("rect{fill:#00f}rect.a{fill:green}", Square("class='a'")), 10, 10);
    }

    [Fact]
    public void ImportantRulesWin()
    {
        Is(Blue, Render("rect{fill:#00f !important}", Square("style='fill:green'")), 10, 10);
    }

    [Fact]
    public void DisplayNoneAndVisibilityHiddenFromCss()
    {
        Is(White, Render("rect{display:none}", Square("fill='red'")), 10, 10);
        Is(White, Render("rect{visibility:hidden}", Square("fill='red'")), 10, 10);
        Is(White, Render("g{display:none}", Square("fill='red'", "<g>", "</g>")), 10, 10);
        Is(Red, Render("rect.no{display:none}", Square("fill='red'")), 10, 10);
    }

    [Fact]
    public void OpacityFromCss()
    {
        RgbaImage img = Render("rect{opacity:0.5;fill:#000}", Square(""));
        int o = ((10 * img.Width) + 10) * 4;
        Assert.InRange((int)img.Pixels[o], 120, 135);
    }

    [Fact]
    public void ASvgWithoutAnyRuleIsUnchanged()
    {
        Is(Red, Render("", Square("fill='red'")), 10, 10);
        Is(Black, Render("", Square("")), 10, 10);
    }

    [Fact]
    public void ValuesAreEscapedIntoTheMarkup()
    {
        // A quote and an ampersand in a font-family must not break the serialization.
        RgbaImage img = Render("rect{font-family:\"A&B\";fill:#00f}", Square(""));
        Is(Blue, img, 10, 10);
    }

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 40, ViewportHeight = 40, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden };

    private static RgbaImage Raster(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        return DisplayListRasterizer.Render(list, 40, 40);
    }

    [Fact]
    public void HoveringTheSvgRestylesItsShapes()
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><html><head><style>html,body{margin:0}rect{fill:red}svg:hover rect{fill:#00f}</style></head><body>" + Square("") + "</body></html>", Options());
        Is(Red, Raster(p), 10, 10);
        p.HandlePointer(Ix.Move(10, 10, 1));
        Is(Blue, Raster(p), 10, 10);
        p.HandlePointer(Ix.Move(200, 200, 2));
        Is(Red, Raster(p), 10, 10);
    }

    [Fact]
    public void AMutableDocumentRepaintsWhenAShapesClassChanges()
    {
        MutableDocument md = MutableDocument.Parse(
            "<!DOCTYPE html><html><head><style>html,body{margin:0}.a{fill:red}.b{fill:#00f}</style></head><body>" + Square("id='r' class='a'") + "</body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        Is(Red, Raster(p), 10, 10);
        MutableNode rect = Find(md, "r");
        rect.SetAttribute("class", "b");
        p.Flush();
        Is(Blue, Raster(p), 10, 10);
        rect.SetAttribute("style", "fill:green");
        p.Flush();
        Is(Green, Raster(p), 10, 10);
    }

    private static MutableNode Find(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        return default;
    }
}
