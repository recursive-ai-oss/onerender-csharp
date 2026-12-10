using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// CSS Color Adjust 1 section 3.1: forced colors keep a system color the author wrote, whatever the property and however important, and replace
/// every other color. The cases and outcomes were measured in Chrome with forced-colors emulation, light and dark (pixels for the properties
/// that are adjusted when painted).
/// </summary>
public class ForcedColorsSpecifiedTests
{
    private static InteractivePage Create(string html, bool dark) =>
        InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault())
        {
            ViewportWidth = 400,
            ViewportHeight = 300,
            Scrollbars = OneRender.Layout.ScrollbarMode.Hidden,
            Media = new MediaFeatures { ForcedColors = true, ColorScheme = dark ? PrefersColorScheme.Dark : PrefersColorScheme.Light },
            SystemColors = dark ? SystemColorPalette.ForcedDark : SystemColorPalette.ForcedLight,
        });

    // Each property with the declarations that make it show: the border, outline, rule, decoration and emphasis need their own style.
    private static readonly (string Property, string Setup)[] Properties =
    [
        ("color", ""),
        ("background-color", ""),
        ("border-top-color", "border:3px solid;"),
        ("outline-color", "outline:3px solid;"),
        ("text-decoration-color", "text-decoration:underline;"),
        ("text-emphasis-color", "text-emphasis-style:filled circle;"),
        ("column-rule-color", "column-count:2;column-rule:3px solid;"),
    ];

    private static string Html(string property, string setup, string value) =>
        $"<div style='{property}:Highlight'><div id=x style='{setup}{property}:{value}'>x</div></div>";

    private static string Resolved(string property, string setup, string value, bool dark)
    {
        // A reference page for each outcome is the same property read on a fresh page, so palette values never appear in the test.
        InteractivePage p = Create("<!DOCTYPE html><html><body style='margin:0'>" + Html(property, setup, value) + "</body></html>", dark);
        return p.GetResolvedValue(Ix.Id(p, "x"), property)!;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASystemColorTheAuthorWroteIsKeptOnEveryAdjustedProperty(bool dark)
    {
        foreach ((string property, string setup) in Properties)
        {
            string highlight = Resolved(property, setup, "Highlight", dark);
            string canvas = Resolved(property, setup, "Canvas", dark);
            Assert.NotEqual(highlight, canvas);
            // Replaced colors become the text color, except a background, which becomes Canvas.
            string replaced = property == "background-color" ? canvas : Resolved(property, setup, "currentcolor", dark);
            if (property == "color")
            {
                replaced = Resolved("color", "", "initial", dark);
            }

            foreach (string value in new[] { "Highlight", "Highlight !important", "Canvas" })
            {
                Assert.Equal(value == "Canvas" ? canvas : highlight, Resolved(property, setup, value, dark));
            }

            foreach (string value in new[] { "red", "#336699", "red !important", "rgb(0 0 159)", "color-mix(in srgb, Highlight, red)" })
            {
                Assert.True(replaced == Resolved(property, setup, value, dark), $"{property}: {value} should be forced ({dark})");
            }

            // CSS-wide keywords hand over what the parent has (already forced) or the initial value.
            Assert.True(highlight == Resolved(property, setup, "inherit", dark), $"{property}: inherit ({dark})");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALinkKeepsAnAuthorSystemColorAndTakesLinkTextForEveryOtherWayOfSayingItsColor(bool dark)
    {
        string[] rules =
        [
            "#a{color:CanvasText}", "#b{color:LinkText}", "#c{color:red}", "#d{color:#369}", "#e{color:inherit}", "#f{color:CanvasText !important}",
            "#g{color:red !important}", "#h{color:initial}", "#i{color:unset}", "#j{color:Highlight}", "#k{color:revert}",
        ];
        var html = new StringBuilder("<!DOCTYPE html><html><head><style>" + string.Concat(rules) + "</style></head><body style='margin:0'><p id=t style='color:green'>");
        foreach (char id in "abcdefghijk")
        {
            html.Append($"<a id={id} href=/x>{id}</a>");
        }

        html.Append("<span id=s style='color:LinkText'>s</span><span id=r style='color:red'>r</span><a id=u href=/x>u</a></p></body></html>");
        InteractivePage p = Create(html.ToString(), dark);
        string V(string id) => p.GetResolvedValue(Ix.Id(p, id), "color")!;
        string canvasText = V("t"), linkText = V("u"), highlight = V("j");
        Assert.NotEqual(canvasText, linkText);
        Assert.NotEqual(highlight, linkText);
        // Chrome: kept for a, b (LinkText), f, j and the span; LinkText for the rest; red text is the text color.
        foreach (char kept in "af")
        {
            Assert.Equal(canvasText, V(kept.ToString()));
        }

        Assert.Equal(linkText, V("b"));
        Assert.Equal(highlight, V("j"));
        foreach (char reset in "cdeghik")
        {
            Assert.Equal(linkText, V(reset.ToString()));
        }

        Assert.Equal(linkText, V("s"));
        Assert.Equal(canvasText, V("r"));
    }
}
