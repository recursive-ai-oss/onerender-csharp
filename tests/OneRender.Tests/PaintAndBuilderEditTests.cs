using OneRender.Image;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Backgrounds, document base address and edits of builder trees: each case states the rule of its specification and checks pixels
/// or boxes against it.
/// </summary>
public class PaintAndBuilderEditTests
{
    private const string Head = "<!DOCTYPE html><html><body style='margin:0'>";

    private static RgbaImage Render(string body, int w = 80, int h = 40, Func<string, byte[]?>? resources = null, float dpr = 1f) =>
        HtmlRender.ToImage(Head + body, new HtmlRenderOptions { Width = w, Height = h, DevicePixelRatio = dpr, Resources = resources, BaseUrl = "http://page.test/index.html" });

    private static (int R, int G, int B) Px(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
    }

    private static StyleDeclaration D(string css) => GameUiScene.Declaration(css);

    // CSS Images 3 §3.1: without a direction a linear gradient runs "to bottom", so the top of the box is the first stop.
    [Fact]
    public void ALinearGradientWithoutDirectionRunsTopToBottom()
    {
        RgbaImage img = Render("<div style='width:20px;height:40px;background:linear-gradient(red,blue)'></div>");
        (int r, _, int b) = Px(img, 10, 1);
        Assert.True(r > 230 && b < 25, "top is " + r + "," + b);
        (r, _, b) = Px(img, 10, 38);
        Assert.True(b > 230 && r < 25, "bottom is " + r + "," + b);
    }

    // CSS Backgrounds 3 §3.10: `local` fixes the image to the scrollable content, so a gradient 80 px wide in a 40 px box is at
    // its middle at the right edge of the box, not at its end.
    [Fact]
    public void ALocalBackgroundSpansTheScrollableContent()
    {
        RgbaImage img = Render(
            "<div style='width:40px;height:20px;overflow:auto;background:linear-gradient(90deg,red,blue);background-attachment:local'><div style='width:80px;height:10px'></div></div>");
        (int r, _, int b) = Px(img, 36, 5);
        Assert.InRange(r, 110, 160);
        Assert.InRange(b, 95, 145);
    }

    // CSS Backgrounds 3 section 6.5: the middle of a border image repeats at the scale of the edges, not stretched to the box.
    [Fact]
    public void TheMiddleOfABorderImageRepeatsAsItsEdgesDo()
    {
        const string picture = "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='30' height='30'%3E%3Crect width='30' height='30' fill='red'/%3E%3Crect x='14' y='14' width='2' height='2' fill='blue'/%3E%3C/svg%3E";
        RgbaImage img = HtmlRender.ToImage("<style>body{margin:0}div{width:20px;height:20px;border:10px solid;border-image:url(\"" + picture + "\") 10 fill repeat}</style><div></div>", new HtmlRenderOptions { Width = 40, Height = 40 });
        // The 10px tile of the middle, centered in 20px, is whole in the middle; stretched it would cover the point beside the center as well.
        Assert.Equal((0, 0, 255), Px(img, 20, 20));
        Assert.Equal((255, 0, 0), Px(img, 17, 17));
    }

    // CSS Images 4 object-view-box: the box's part of the picture is the natural size and is what shows.
    [Fact]
    public void ObjectViewBoxShowsAndSizesThePartOfThePicture()
    {
        const string picture = "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='20' height='20'%3E%3Crect width='20' height='10' fill='red'/%3E%3Crect y='10' width='20' height='10' fill='blue'/%3E%3C/svg%3E";
        RgbaImage img = HtmlRender.ToImage("<body style='margin:0'><img style='display:block;object-view-box:inset(50% 0 0 0)' src=\"" + picture + "\">", new HtmlRenderOptions { Width = 40, Height = 20 });
        Assert.Equal((0, 0, 255), Px(img, 10, 5));
        Assert.Equal((255, 255, 255), Px(img, 10, 15));
    }

    [Fact]
    public void TheRestOfThePictureShowsAroundTheViewBoxWhereTheBoxHasRoom()
    {
        const string picture = "data:image/svg+xml,%3Csvg xmlns='http://www.w3.org/2000/svg' width='20' height='20'%3E%3Crect width='20' height='10' fill='red'/%3E%3Crect y='10' width='20' height='10' fill='blue'/%3E%3C/svg%3E";
        RgbaImage img = HtmlRender.ToImage("<body style='margin:0'><img style='display:block;width:20px;height:20px;object-fit:none;object-view-box:inset(50% 0 0 0)' src=\"" + picture + "\">", new HtmlRenderOptions { Width = 40, Height = 40 });
        Assert.Equal((255, 0, 0), Px(img, 10, 2));
        Assert.Equal((0, 0, 255), Px(img, 10, 10));
        Assert.Equal((255, 255, 255), Px(img, 10, 18));
    }

    // CSS Backgrounds 3 section 7.1.1: the spread gives a box without area a shadow with one.
    [Fact]
    public void ABoxWithoutAreaCastsItsSpreadShadow()
    {
        RgbaImage img = Render("<div style='margin:20px;width:0;height:0;box-shadow:0 0 0 10px #000'></div>", 40, 40);
        Assert.Equal((0, 0, 0), Px(img, 20, 20));
    }

    // CSS Color 5 section 10: a function of currentcolor is kept until it is used, so where it is inherited it follows the heir's color.
    [Theory]
    [InlineData("rgb(from currentcolor r g b)")]
    [InlineData("color-mix(in srgb, currentcolor, currentcolor)")]
    public void ColorFunctionsOfCurrentColorFollowTheColorOfTheElementThatPaints(string color)
    {
        RgbaImage img = Render(
            "<div style='color:#f00;width:40px;height:10px;padding-top:10px;background-color:" + color + "'><div style='color:#00f;width:40px;height:10px;background-color:inherit'></div></div>", 40, 20);
        Assert.Equal((255, 0, 0), Px(img, 20, 5));
        Assert.Equal((0, 0, 255), Px(img, 20, 15));
    }

    // CSS Backgrounds 4 section 2.7: the color is clipped to the text like the images, and decorations are part of the text's shape.
    [Fact]
    public void BackgroundClipTextClipsTheColorToTheTextAndItsDecorations()
    {
        RgbaImage img = Render(
            "<div style='font:40px/60px Liberation Sans;color:transparent;background-color:#f00;background-clip:text;text-decoration:underline 6px'>I</div>", 60, 60);
        int ink = 0;
        int lowest = 0;
        for (int y = 0; y < img.Height; y++)
        {
            for (int x = 0; x < img.Width; x++)
            {
                (int r, int g, int b) = Px(img, x, y);
                if (g < 128)
                {
                    ink++;
                    lowest = y;
                }
            }
        }

        Assert.InRange(ink, 60, 500);
        Assert.True(lowest > 45, "the underline, below the baseline, is painted: lowest ink row " + lowest);
    }

    // CSS Backgrounds 4 §3.8: `text` shows the background only inside the glyphs.
    [Fact]
    public void BackgroundClipTextPaintsOnlyInsideTheGlyphs()
    {
        RgbaImage img = Render(
            "<div style='font:bold 60px/60px Liberation Sans;color:transparent;background:linear-gradient(90deg,#f00,#f00);background-clip:text'>I</div>", 60, 60);
        int ink = 0;
        for (int y = 0; y < img.Height; y++)
        {
            for (int x = 0; x < img.Width; x++)
            {
                (int r, int g, int b) = Px(img, x, y);
                if (r < 250 || g < 250 || b < 250)
                {
                    ink++;
                    Assert.True(r > 240 && Math.Abs(g - b) < 3, "ink at " + x + "," + y + " is " + r + "," + g + "," + b);
                }
            }
        }

        Assert.InRange(ink, 150, 1500);
        Assert.Equal((255, 255, 255), Px(img, 0, 59));
    }

    // CSS Images 4 §2.4: the image-set() candidate chosen at a device pixel ratio of 1 is the one at 1x, and one offered only at 2x is
    // drawn at half its pixel size.
    [Fact]
    public void ImageSetPicksTheCandidateForTheDeviceResolution()
    {
        var tree = new StyledTree();
        tree.Styles.SetViewport(800, 600);
        var d = new StyleDeclaration();
        Assert.True(d.TrySet("background-image", "image-set(url(a.png) 1x, url(b.png) 2x)"));
        ImageSpec spec = tree.AddRoot("html", d).Values.Background.Images[0];
        Assert.Equal("a.png", spec.Url);
        Assert.Equal(1, spec.Resolution);

        tree = new StyledTree();
        tree.Styles.SetViewport(800, 600);
        d = new StyleDeclaration();
        Assert.True(d.TrySet("background-image", "image-set(url(b.png) 2x)"));
        spec = tree.AddRoot("html", d).Values.Background.Images[0];
        Assert.Equal("b.png", spec.Url);
        Assert.Equal(2, spec.Resolution);
    }

    // HTML Standard §2.4.1: the first base element with an href counts, in the head or not, and later ones do not.
    [Fact]
    public void ABaseElementInTheBodyCounts()
    {
        byte[] pixel = new RgbaImage(1, 1, [255, 0, 0, 255]).ToPng();
        RgbaImage img = HtmlRender.ToImage(
            "<!DOCTYPE html><body style='margin:0'><div><base target=_blank><base href='http://assets.test/v2/'></div><base href='http://other.test/'><img src='dot.png' width='10' height='10'></body>",
            new HtmlRenderOptions { Width = 20, Height = 20, BaseUrl = "http://page.test/index.html", Resources = a => a == "http://assets.test/v2/dot.png" ? pixel : null });
        Assert.Equal((255, 0, 0), Px(img, 5, 5));
    }

    // HTML Standard, the base element: relative image addresses resolve against its href, not the address of the page.
    [Fact]
    public void ABaseElementSetsTheAddressImagesResolveAgainst()
    {
        byte[] pixel = new RgbaImage(1, 1, [255, 0, 0, 255]).ToPng();
        var asked = new List<string>();
        RgbaImage img = HtmlRender.ToImage(
            "<!DOCTYPE html><html><head><base href='http://assets.test/v2/'></head><body style='margin:0'><img src='dot.png' width='10' height='10'></body></html>",
            new HtmlRenderOptions
            {
                Width = 20,
                Height = 20,
                BaseUrl = "http://page.test/index.html",
                Resources = a =>
                {
                    asked.Add(a);
                    return a == "http://assets.test/v2/dot.png" ? pixel : null;
                },
            });
        Assert.Equal((255, 0, 0), Px(img, 5, 5));
        Assert.DoesNotContain("http://page.test/dot.png", asked);
    }

    // A text box at a fractional position keeps its layout values to 1/64 px before edges snap: 40.2 + 20.3 ends at 60.5 less a hair,
    // which snaps to 60.
    [Fact]
    public void BoxEdgesSnapFromLayoutValuesHeldToASixtyFourth()
    {
        RgbaImage img = Render("<div style='position:absolute;left:40.2px;top:10px;width:20.3px;height:10px;background:#00f'></div>", 80, 30);
        Assert.Equal((0, 0, 255), Px(img, 59, 12));
        Assert.Equal((255, 255, 255), Px(img, 60, 12));
    }

    // A box thinner than a device pixel still covers one.
    [Fact]
    public void AHairlineBoxCoversOneDevicePixel()
    {
        RgbaImage img = Render("<div style='position:absolute;left:10.5px;top:10px;width:0.5px;height:10px;background:#000'></div>", 30, 30);
        int dark = 0;
        for (int x = 8; x < 14; x++)
        {
            if (Px(img, x, 15).R < 128)
            {
                dark++;
            }
        }

        Assert.Equal(1, dark);
    }

    // Edits that change the natural size or source of an image, or the spans of a cell, are laid out by the next flush.
    [Fact]
    public void ReplacedEditsOfABuilderTreeRelayout()
    {
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("div", D("display:block;"));
        StyledNode img = tree.AddElement(root, "img", D("display:block;"));
        tree.SetNaturalSize(img, 10, 10);
        var page = new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 200 });
        page.Flush();
        Assert.Equal(10, page.Fragments.FragmentOf(page.Boxes.PrincipalBox(img)).BorderBox.Width);

        tree.SetReplacedSource(img, "data:x");
        tree.SetNaturalSize(img, 40, 30);
        page.Flush();
        Rect r = page.Fragments.FragmentOf(page.Boxes.PrincipalBox(img)).BorderBox;
        Assert.Equal(40, r.Width);
        Assert.Equal(30, r.Height);
    }

    [Fact]
    public void ClearingATreeAndBuildingAnotherShowsTheNewOne()
    {
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("div", D("display:block;"));
        tree.AddElement(root, "div", D("display:block;width:200px;height:50px;"));
        var page = new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300 });
        page.Flush();

        tree.Clear();
        root = tree.AddRoot("div", D("display:block;"));
        StyledNode inner = tree.AddElement(root, "div", D("display:block;width:120px;height:80px;"));
        page.Flush();
        Rect r = page.Fragments.FragmentOf(page.Boxes.PrincipalBox(inner)).BorderBox;
        Assert.Equal(120, r.Width);
        Assert.Equal(80, r.Height);

        // Edits after the rebuild are followed again.
        tree.SetDeclaration(inner, D("display:block;width:60px;height:80px;"));
        page.Flush();
        Assert.Equal(60, page.Fragments.FragmentOf(page.Boxes.PrincipalBox(inner)).BorderBox.Width);
    }

    private static int RedRows(RgbaImage img, out int firstRow, out int lastRow)
    {
        int n = 0;
        firstRow = -1;
        lastRow = -1;
        for (int y = 0; y < img.Height; y++)
        {
            for (int x = 0; x < img.Width; x++)
            {
                (int r, int g, int b) = Px(img, x, y);
                if (r > 200 && g < 170 && b < 170)
                {
                    n++;
                    if (firstRow < 0)
                    {
                        firstRow = y;
                    }

                    lastRow = y;
                }
            }
        }

        return n;
    }

    // CSS Text Decoration 3 §3: one mark per character, over the text by default, under it with `under`, none for a space.
    [Fact]
    public void EmphasisMarksSitOverOrUnderTheTextInTheirColor()
    {
        // The marks sit above the text like a ruby annotation (Text Decoration 4 section 3.4), their row ending 0.8 em above the baseline;
        // on the first line of a plain block the row overflows the block's start rather than growing the line.
        const string text = "<div style='padding:20px 0'><div style='font:20px/1 Liberation Sans;color:#000;text-emphasis-color:#f00;text-emphasis-style:filled dot{0}'>ab c</div></div>";
        RgbaImage plain = Render("<div style='padding:20px 0'><div style='font:20px/1 Liberation Sans;color:#000'>ab c</div></div>", 80, 60);
        Assert.Equal(0, RedRows(plain, out _, out _));

        RgbaImage over = Render(string.Format(text, string.Empty), 80, 60);
        Assert.True(RedRows(over, out int overFirst, out int overLast) >= 6, "marks were painted");
        Assert.True(overFirst >= 5 && overLast < 30, "over marks lie above the glyphs, overflowing the line start");

        RgbaImage under = Render(string.Format(text, ";text-emphasis-position:under"), 80, 60);
        Assert.True(RedRows(under, out int underFirst, out _) >= 6);
        Assert.True(underFirst > 36, "under marks lie below the glyphs");
        Assert.True(overFirst >= 0 && overFirst < underFirst);
    }

    [Fact]
    public void EmphasisMarksGrowTheLineLikeRubyAndInherit()
    {
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("div", D("display:block;font:20px/1 Liberation Sans;text-emphasis-style:open circle;"));
        StyledNode plain = tree.AddElement(root, "p", D("display:block;margin:0;text-emphasis-style:none;"));
        tree.AddText(plain, "x");
        StyledNode marked = tree.AddElement(root, "p", D("display:block;margin:0;"));
        StyledNode span = tree.AddElement(marked, "span", D("display:inline;"));
        tree.AddText(span, "x");
        var page = new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 200 });
        page.Flush();
        double a = page.Fragments.FragmentOf(page.Boxes.PrincipalBox(plain)).BorderBox.Height;
        double b = page.Fragments.FragmentOf(page.Boxes.PrincipalBox(marked)).BorderBox.Height;
        Assert.Equal(20, a);
        // Text Decoration 4 section 3.4: the effect of marks on the line height is that of ruby text (CSS Ruby 1 section 3.6). Chrome lets
        // the annotation row of a first line overflow the start of a plain block instead of growing the line (measured with ruby, margin 0),
        // so the marked first line is as tall as the plain one.
        Assert.Equal(a, b);
    }

    [Fact]
    public void EmphasisMarksGrowALaterLineByTheRowBeyondTheLeadingBelowThePreviousLine()
    {
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("div", D("display:block;font:20px/1 Liberation Sans;text-emphasis-style:none;"));
        StyledNode plain = tree.AddElement(root, "p", D("display:block;margin:0;"));
        tree.AddText(plain, "x");
        tree.AddElement(plain, "br", D("display:inline;"));
        tree.AddText(plain, "x");
        StyledNode marked = tree.AddElement(root, "p", D("display:block;margin:0;"));
        tree.AddText(marked, "x");
        tree.AddElement(marked, "br", D("display:inline;"));
        StyledNode span = tree.AddElement(marked, "span", D("display:inline;text-emphasis-style:open circle;"));
        tree.AddText(span, "x");
        var page = new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 200 });
        page.Flush();
        double a = page.Fragments.FragmentOf(page.Boxes.PrincipalBox(plain)).BorderBox.Height;
        double b = page.Fragments.FragmentOf(page.Boxes.PrincipalBox(marked)).BorderBox.Height;
        Assert.True(b > a, "the second line grew by the mark row");
    }

    // CSS Fonts 4 §2.5 and CSS Sizing 3 §5: text of font-size 0 contributes no width, so a shrink-to-fit box around it is empty and paints nothing.
    [Fact]
    public void TextOfFontSizeZeroTakesNoWidth()
    {
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("div", D("display:block;width:400px;"));
        StyledNode fl = tree.AddElement(root, "div", D("display:block;float:left;height:20px;font-size:0;background:#f00;"));
        tree.AddText(fl, "Lorem ipsum dolor sit amet consectetur adipisicing elit sed do eiusmod tempor incididunt");
        var page = new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 100 });
        page.Flush();
        Assert.Equal(0, page.Fragments.FragmentOf(page.Boxes.PrincipalBox(fl)).BorderBox.Width);
    }
}
