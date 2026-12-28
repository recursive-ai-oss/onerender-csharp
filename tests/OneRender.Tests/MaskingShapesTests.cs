using OneImage;
using OneRender.Image;

namespace OneRender.Tests;

/// <summary>
/// CSS Masking 1 and CSS Shapes 1 through the whole pipeline: the <c>clip</c> property, <c>shape()</c> and friends, <c>url(#id)</c> clip
/// paths and masks of an inline svg, CSS shapes on SVG elements, SVG files as images and embedded image documents.
/// Expected pixels follow the specifications and are worked out by hand.
/// </summary>
public class MaskingShapesTests
{
    private const string Head = "<!DOCTYPE html><html><body style='margin:0'>";

    private static RgbaImage Render(string body, int w = 80, int h = 80) =>
        HtmlRender.ToImage(Head + body, new HtmlRenderOptions { Width = w, Height = h });

    private static bool IsRed(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return img.Pixels[o] > 200 && img.Pixels[o + 1] < 60 && img.Pixels[o + 2] < 60;
    }

    private static bool IsWhite(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return img.Pixels[o] > 240 && img.Pixels[o + 1] > 240 && img.Pixels[o + 2] > 240;
    }

    [Fact]
    public void TheClipPropertyClipsAnAbsolutelyPositionedBox()
    {
        // Masking 1 Appendix A: rect(top, right, bottom, left) measured from the border box's top-left corner.
        RgbaImage img = Render("<div style='position:absolute;left:0;top:0;width:40px;height:40px;background:#f00;clip:rect(10px,30px,30px,10px)'></div>");
        Assert.True(IsRed(img, 20, 20));
        Assert.True(IsWhite(img, 5, 5));
        Assert.True(IsWhite(img, 35, 35));
    }

    [Fact]
    public void TheClipPropertyAlsoClipsAFixedDescendant()
    {
        RgbaImage img = Render(
            "<div style='position:absolute;left:0;top:0;width:20px;height:20px;clip:rect(0,auto,auto,0)'>" +
            "<div style='position:fixed;left:0;top:0;width:60px;height:60px;background:#f00'></div></div>");
        Assert.True(IsRed(img, 10, 10));
        Assert.True(IsWhite(img, 40, 40));
    }

    [Fact]
    public void XywhAndRectShapesClipTheirReferenceBox()
    {
        RgbaImage a = Render("<div style='width:40px;height:40px;background:#f00;clip-path:xywh(10px 10px 20px 20px)'></div>");
        Assert.True(IsRed(a, 20, 20));
        Assert.True(IsWhite(a, 5, 5));
        Assert.True(IsWhite(a, 35, 35));
        RgbaImage b = Render("<div style='width:40px;height:40px;background:#f00;clip-path:rect(10px 30px 30px 10px)'></div>");
        Assert.True(IsRed(b, 20, 20));
        Assert.True(IsWhite(b, 35, 35));
    }

    [Fact]
    public void TheShapeFunctionDrawsItsCommands()
    {
        // CSS Shapes 2: a triangle from (0,0) down to (40,0) and (0,40); the far corner stays clipped.
        RgbaImage img = Render("<div style='width:40px;height:40px;background:#f00;clip-path:shape(from 0 0, hline to 40px, line to 0 40px, close)'></div>");
        Assert.True(IsRed(img, 5, 5));
        Assert.True(IsWhite(img, 35, 35));
    }

    [Fact]
    public void MarginBoxReferenceBoxGrowsTheRoundedCorner()
    {
        // The border box is 20 x 20 with a 10 px radius (a circle); the margin box is 40 x 40 and its corners grow by the margin,
        // so the clip is a circle of radius 20 and the 8 px outline inside it shows.
        RgbaImage img = Render("<div style='margin:10px;width:20px;height:20px;border-radius:10px;background:#f00;outline:8px solid #f00;clip-path:margin-box'></div>");
        Assert.True(IsRed(img, 20, 20));
        Assert.True(IsRed(img, 32, 12)); // inside the margin circle, outside the border box
        Assert.True(IsWhite(img, 2, 2));   // the outline's corner lies outside the circle
    }

    [Fact]
    public void AMaskLayerWithNoClipPaintsBeyondTheBox()
    {
        // Masking 1 §6.5: no-clip lets the layer reach past every box, so the child that sticks out of the masked box is not cut off.
        RgbaImage img = Render(
            "<div style='position:relative;margin:10px;width:20px;height:20px;mask-image:linear-gradient(#000,#000);mask-clip:no-clip'>" +
            "<div style='position:absolute;left:-6px;top:-6px;width:32px;height:32px;background:#f00'></div></div>");
        Assert.True(IsRed(img, 6, 6));
    }

    [Fact]
    public void TheBottomMaskLayerIgnoresItsCompositeOperator()
    {
        // Masking 1 §6.7: with `intersect` on both layers the bottom one has nothing below it to intersect with, so two equal layers
        // give that layer's own coverage.
        RgbaImage img = Render(
            "<div style='width:40px;height:40px;background:#f00;mask-image:linear-gradient(#000,#000),linear-gradient(#000,#000);mask-composite:intersect'></div>");
        Assert.True(IsRed(img, 20, 20));
    }

    [Fact]
    public void AnInlineSvgMaskMasksAnHtmlBox()
    {
        const string Svg = "<svg height='0' width='0'><mask id='m' maskUnits='userSpaceOnUse' x='0' y='0' width='40' height='40'><rect width='20' height='40' fill='#fff'/></mask></svg>";
        RgbaImage img = Render(Svg + "<div style='width:40px;height:40px;background:#f00;mask-image:url(#m)'></div>");
        Assert.True(IsRed(img, 10, 20));
        Assert.True(IsWhite(img, 30, 20));
    }

    [Fact]
    public void AMaskCoversTheBoxShadowOfItsElement()
    {
        // The mask applies to everything the element paints, the shadow outside the border box included.
        const string Svg = "<svg height='0' width='0'><mask id='m' maskUnits='userSpaceOnUse' x='-50' y='-50' width='200' height='200'><rect x='-50' y='-50' width='200' height='200' fill='#fff'/></mask></svg>";
        RgbaImage img = Render(Svg + "<div style='margin:20px;width:20px;height:20px;box-shadow:0 0 0 10px #f00;mask-image:url(#m)'></div>");
        Assert.True(IsRed(img, 15, 30));
    }

    [Fact]
    public void AClipPathReferencePaintsThroughTheSvgRenderer()
    {
        // A percentage in a userSpaceOnUse clipPath is a share of the viewport, so the right half of a 60 px wide box shows.
        const string Svg = "<svg width='0' height='0'><clipPath id='c'><rect x='50%' y='0' width='50%' height='100%'/></clipPath></svg>";
        RgbaImage img = Render(Svg + "<div style='width:60px;height:40px;background:#f00;clip-path:url(#c)'></div>", 60, 40);
        Assert.True(IsWhite(img, 10, 20));
        Assert.True(IsRed(img, 50, 20));
    }

    [Fact]
    public void ACssCircleOnAnSvgShapeClipsIt()
    {
        // Masking 1 §5.1: on an SVG element without a CSS box, border-box is the stroke box; circle(50%) is inscribed in the 40 x 40 rect.
        RgbaImage img = Render("<svg width='60' height='60'><rect x='10' y='10' width='40' height='40' fill='#f00' style='clip-path:circle(50%)'/></svg>", 60, 60);
        Assert.True(IsRed(img, 30, 30));
        Assert.True(IsWhite(img, 12, 12)); // a corner of the rect lies outside the circle
    }

    [Fact]
    public void ACssPolygonOnAnSvgGroupUsesTheGroupsBoundingBox()
    {
        RgbaImage img = Render(
            "<svg width='60' height='60'><g style='clip-path:polygon(0 0, 50% 0, 50% 100%, 0 100%)'><rect x='10' y='10' width='40' height='40' fill='#f00'/></g></svg>", 60, 60);
        Assert.True(IsRed(img, 15, 30));
        Assert.True(IsWhite(img, 45, 30));
    }

    [Fact]
    public void AnSvgFileIsDrawnAsAVectorImage()
    {
        const string Svg = "<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='10' height='10' fill='#f00'/></svg>";
        string uri = "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Svg));
        RgbaImage img = Render("<div style='width:60px;height:60px;background:url(" + uri + ") 0 0 / 60px 60px no-repeat'></div>", 60, 60);
        Assert.True(IsRed(img, 30, 30));
        Assert.True(IsRed(img, 58, 58)); // scaled up as a vector, not a stretched bitmap of the natural size
    }

    [Fact]
    public void AnEmbeddedImageDocumentAndAVideoPosterShowTheirImage()
    {
        const string Svg = "<svg xmlns='http://www.w3.org/2000/svg' width='10' height='10'><rect width='10' height='10' fill='#f00'/></svg>";
        string uri = "data:image/svg+xml;base64," + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(Svg));
        RgbaImage img = Render("<embed src='" + uri + "' style='display:block;width:20px;height:20px'><video poster='" + uri + "' style='display:block;width:20px;height:20px'></video>", 40, 60);
        Assert.True(IsRed(img, 10, 10));
        Assert.True(IsRed(img, 10, 30));
    }

    [Fact]
    public void ADataAddressIsDecodedWithoutAResolver()
    {
        byte[]? bytes = ResourceAddress.DecodeDataUrl("data:text/plain;base64,AAEC");
        Assert.Equal(new byte[] { 0, 1, 2 }, bytes);
        Assert.Null(ResourceAddress.DecodeDataUrl("http://example.test/a.png"));
        Assert.Null(ResourceAddress.DecodeDataUrl("data:text/plain;base64,AAEC", 2));
    }

    [Fact]
    public void ARootThatClipsItselfClipsItsBackground()
    {
        // Masking 1 §5.1: the background that would go to the canvas is clipped with the root.
        RgbaImage img = HtmlRender.ToImage(
            "<!DOCTYPE html><html style='background:#f00;clip-path:polygon(10px 10px, 40px 10px, 40px 40px, 10px 40px)'><body style='margin:0'><div style='width:60px;height:60px'></div></body></html>",
            new HtmlRenderOptions { Width = 60, Height = 60 });
        Assert.True(IsRed(img, 20, 20));
        Assert.True(IsWhite(img, 50, 50));
    }

    [Fact]
    public void ACssTransformOnAClipPathElementScalesIt()
    {
        RgbaImage img = Render("<div style='width:40px;height:40px;background:red;clip-path:url(#c)'></div>"
            + "<svg width='0' height='0'><clipPath id='c' style='transform:scale(30)'><rect width='1' height='1'/></clipPath></svg>");

        Assert.True(IsRed(img, 25, 25));
        Assert.True(IsWhite(img, 35, 35));
    }

    [Fact]
    public void AnSvgWithoutAViewBoxZoomsItsShapes()
    {
        RgbaImage img = Render("<svg style='display:block;zoom:2'><rect width='20' height='20' fill='red'/></svg>");

        Assert.True(IsRed(img, 35, 35));
        Assert.True(IsWhite(img, 45, 45));
    }

    [Fact]
    public void ABackdropFilterReadsThroughItsOwnMaskedClipPath()
    {
        // A clip path with a transformed shape is drawn as a mask, which must not hide the backdrop from the element it clips.
        RgbaImage img = Render("<div style='position:absolute;width:40px;height:40px;background:#00ffff'></div>"
            + "<div style='position:relative;width:40px;height:40px;clip-path:url(#c);backdrop-filter:invert(1)'></div>"
            + "<svg width='0' height='0'><clipPath id='c'><rect width='40' height='40' transform='translate(0)'/></clipPath></svg>");

        Assert.True(IsRed(img, 20, 20));
    }

    [Theory]
    [InlineData("<div style='width:40px;height:40px;background:red'></div>")]
    [InlineData("<div style='float:left;width:40px;height:40px;background:red'></div>")]
    public void TheOpacityOfAnInlineCoversItsBlocksAndFloats(string child)
    {
        RgbaImage img = Render("<span style='opacity:0'>" + child + "</span>");

        Assert.True(IsWhite(img, 20, 20));
    }
}
