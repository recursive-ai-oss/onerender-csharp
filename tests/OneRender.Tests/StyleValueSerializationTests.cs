using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Computed and resolved value text (CSSOM §7.1, CSS Values 4, CSS Images 4, CSS Grid 2) as <c>getComputedStyle()</c> reads it.</summary>
public class StyleValueSerializationTests
{
    private static string Value(string body, string property, string id = "t", string css = "")
    {
        InteractivePage p = Ix.Page(body, 400, 300, css);
        return p.GetResolvedValue(Ix.Id(p, id), property)!;
    }

    [Fact]
    public void AGridContainerResolvesToUsedTrackSizesWithLineNames()
    {
        // Grid 2 §7.2.3.2 and CSSOM §7.1: fr tracks, repeat() and auto tracks all read as px; line names stay.
        Assert.Equal("100px 200px", Value("<div id=t style='display:grid;width:300px;grid-template-columns:1fr 2fr'></div>", "grid-template-columns"));
        Assert.Equal("[a] 100px [b c] 200px [d]", Value("<div id=t style='display:grid;width:300px;grid-template-columns:[a] 100px [b c] 1fr [d]'></div>", "grid-template-columns"));
        Assert.Equal("[x] 50px [y x] 50px [y]", Value("<div id=t style='display:grid;width:300px;grid-template-columns:repeat(2,[x] 50px [y])'></div>", "grid-template-columns"));
        Assert.Equal("30px 60px", Value("<div id=t style='display:grid;height:90px;grid-template-rows:1fr 2fr'></div>", "grid-template-rows"));
    }

    [Fact]
    public void ATrackListOfAnElementThatIsNotAGridContainerKeepsItsRepeat()
    {
        const string Wrap = "<div style='display:grid'><div id=t style='grid-template-columns:repeat(3, 50px)'></div></div>";
        Assert.Equal("repeat(3, 50px)", Value(Wrap, "grid-template-columns"));
        Assert.Equal("repeat(2, [x] 10px [y])", Value("<div id=t style='grid-template-rows:repeat(2, [x] 10px [y])'></div>", "grid-template-rows"));
        Assert.Equal("50px 50px", Value("<div id=t style='display:grid;width:100px;grid-template-columns:50px 50px'></div>", "grid-template-columns"));
    }

    [Fact]
    public void GradientsKeepTheirDirectionShapeAndInterpolation()
    {
        Assert.Equal("linear-gradient(to right, rgb(255, 0, 0), rgb(0, 0, 255))", Value("<div id=t style='background-image:linear-gradient(to right, red, blue)'></div>", "background-image"));
        Assert.Equal("radial-gradient(circle at 10px 20px, rgb(255, 0, 0), rgb(0, 0, 255))", Value("<div id=t style='background-image:radial-gradient(circle at 10px 20px, red, blue)'></div>", "background-image"));
        Assert.Equal("linear-gradient(in oklch, rgb(255, 0, 0), rgb(0, 0, 255))", Value("<div id=t style='background-image:linear-gradient(in oklch, red, blue)'></div>", "background-image"));
        Assert.Equal("linear-gradient(rgb(255, 0, 0), rgb(0, 0, 255))", Value("<div id=t style='background-image:linear-gradient(red, blue)'></div>", "background-image"));
    }

    [Fact]
    public void AnImageSetKeepsEveryCandidateInDppx()
    {
        string text = Value("<div id=t style='background-image:image-set(url(a.png) 1x, url(b.png) 2x)'></div>", "background-image");
        Assert.Equal("image-set(url(\"a.png\") 1dppx, url(\"b.png\") 2dppx)", text);
        Assert.Equal("image-set(url(\"a.png\") 1dppx)", Value("<div id=t style='background-image:image-set(\"a.png\")'></div>", "background-image"));
    }

    [Fact]
    public void ATableHeaderCentresUnlessItsParentAligns()
    {
        const string Table = "<table><tbody><tr id=r><th id=t>x</th></tr></tbody></table>";
        Assert.Equal("center", Value(Table, "text-align"));
        Assert.Equal("right", Value("<table><tbody><tr id=r style='text-align:right'><th id=t>x</th></tr></tbody></table>", "text-align"));
    }

    [Fact]
    public void RubyBoxTypesStayAsWritten()
    {
        Assert.Equal("ruby-text", Value("<ruby><rt id=t>x</rt></ruby>", "display"));
        Assert.Equal("ruby", Value("<ruby id=t>x</ruby>", "display"));
    }

    [Fact]
    public void ADisplayOfAFlexItemIsBlockified()
    {
        Assert.Equal("block", Value("<div style='display:flex'><span id=t>x</span></div>", "display"));
        Assert.Equal("inline", Value("<div><span id=t>x</span></div>", "display"));
    }

    [Fact]
    public void AHostScopeReadsAsAnOrdinaryCustomProperty()
    {
        Assert.Equal("foo bar", Value("<div id=t style='--host-scope: foo bar'></div>", "--host-scope"));
    }

    [Fact]
    public void AnEllipseKeepsAWrittenCentre()
    {
        Assert.Equal("ellipse(50% 25% at 50% 50%)", Value("<div id=t style='clip-path:ellipse(50% 25% at center)'></div>", "clip-path"));
        Assert.Equal("ellipse(50% 25%)", Value("<div id=t style='clip-path:ellipse(50% 25%)'></div>", "clip-path"));
    }

    [Fact]
    public void FontSizeAdjustFromFontReadsAsTheFontsRatio()
    {
        string text = Value("<div id=t style='font-size-adjust:from-font'></div>", "font-size-adjust");
        Assert.True(double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double ratio) && ratio is > 0.3 and < 0.7, text);
    }

    [Fact]
    public void FontRelativeTermsInAMathFunctionAreAbsoluteInTheComputedValue()
    {
        // CSS Values 4 §10.10: a percentage keeps the function from folding, but the em term is still a px length.
        Assert.Equal("max(10px, 5%, 48px)", Value("<div id=t style='font-size:16px;text-indent:max(10px, 5%, 3em)'></div>", "text-indent"));
    }

    [Fact]
    public void RlhIsTheRootsLineHeight()
    {
        Assert.Equal("30px", Value("<div id=t style='font-size:10px;line-height:20px;text-indent:1rlh'></div>", "text-indent", css: "html{font-size:20px;line-height:1.5}"));
    }

    [Fact]
    public void ALetterSpacingPercentageStaysAPercentage()
    {
        Assert.Equal("10%", Value("<div id=t style='font-size:16px;letter-spacing:10%'></div>", "letter-spacing"));
        Assert.Equal("2px", Value("<div id=t style='letter-spacing:2px'></div>", "letter-spacing"));
    }

    [Fact]
    public void AGridLineNameIsSerializedAsAnIdentifier()
    {
        // CSSOM §2.1: an identifier that starts with a digit is written with an escape.
        Assert.Equal("\\31 x", Value("<div id=t style='grid-row-start:\\31 x'></div>", "grid-row-start"));
        Assert.Equal("A", Value("<div id=t style='grid-row-start:A'></div>", "grid-row-start"));
    }

    [Fact]
    public void ABackgroundShorthandGivesEveryLonghandOneValuePerLayerAndALonghandKeepsItsList()
    {
        // Backgrounds 3 §2.1: the shorthand fills every layer; a longhand's own list is not cut or stretched to the number of images.
        Assert.Equal("repeat, repeat, repeat", Value("<div id=t style='background:url(a.png),url(b.png),url(c.png)'></div>", "background-repeat"));
        Assert.Equal("no-repeat", Value("<div id=t style='background-image:url(a.png),url(b.png);background-repeat:no-repeat'></div>", "background-repeat"));
    }

    [Fact]
    public void TheInitialTextStrokeWidthIsAnAbsoluteLengthWithItsUnit()
    {
        // CSSOM 6.7.2: a computed length serializes with its unit, also when it is the initial 0.
        Assert.Equal("0px", Value("<div id=t></div>", "-webkit-text-stroke-width"));
        Assert.Equal("2px", Value("<div id=t style='-webkit-text-stroke-width:2px'></div>", "-webkit-text-stroke-width"));
    }

    [Fact]
    public void FontFeatureLonghandsReadAsWrittenOrNormal()
    {
        // CSS Fonts 4 sections 6 and 7: an unset feature property computes to normal; a set one reads as written.
        const string Div = "<div id=t></div>";
        foreach (string p in new[] { "font-variant-ligatures", "font-variant-caps", "font-variant-numeric", "font-variant-east-asian", "font-variant-position", "font-variant-alternates", "font-variant-emoji", "font-feature-settings" })
        {
            Assert.Equal("normal", Value(Div, p));
        }

        Assert.Equal("small-caps", Value("<div id=t style='font-variant:small-caps'></div>", "font-variant-caps"));
        Assert.Equal("none", Value("<div id=t style='font-variant:none'></div>", "font-variant-ligatures"));
        Assert.Equal("emoji", Value("<div id=t style='font-variant-emoji:emoji'></div>", "font-variant-emoji"));
        Assert.Equal("text", Value("<div><div id=t></div></div>", "font-variant-emoji", css: "div{font-variant-emoji:text}"));
        Assert.Equal("oldstyle-nums tabular-nums", Value("<div id=t style='font-variant-numeric:oldstyle-nums tabular-nums'></div>", "font-variant-numeric"));
        Assert.Equal("small-caps", Value("<div><div id=t></div></div>", "font-variant-caps", css: "div{font-variant-caps:small-caps}"));
        Assert.Equal("\"liga\" 0", Value("<div id=t style='font-feature-settings:\"liga\" off'></div>", "font-feature-settings"));
        Assert.Equal("\"onum\", \"smcp\"", Value("<div id=t style='font-feature-settings:\"smcp\", \"onum\"'></div>", "font-feature-settings"));
    }

    [Fact]
    public void PlaceholderAndSelectionWithoutRulesInheritFromTheirElement()
    {
        // CSS Pseudo 4 sections 3 and 4.2: no rule, still a computed style: inherited properties follow the element, others are initial.
        InteractivePage p = Ix.Page("<input id=t style='color:rgb(10, 20, 30);font-style:italic'>", 400, 300, "");
        Node t = Ix.Id(p, "t");
        Assert.Equal("rgb(10, 20, 30)", p.GetResolvedValue(t, "color", PseudoElementTarget.Selection));
        Assert.Equal("rgba(0, 0, 0, 0)", p.GetResolvedValue(t, "background-color", PseudoElementTarget.Selection));
        Assert.Equal("rgb(10, 20, 30)", p.GetResolvedValue(t, "color", PseudoElementTarget.Placeholder));
        Assert.Equal("italic", p.GetResolvedValue(t, "font-style", PseudoElementTarget.Placeholder));
    }
}
