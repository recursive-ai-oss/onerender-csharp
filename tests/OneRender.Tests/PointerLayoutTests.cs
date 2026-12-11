using OneRender.Image;
using OneRender.Interaction;
using OneRender.Style;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The pointer and hover features of Media Queries 4 §6 only reach a page through its own media queries and the resize handle's
/// hit area: with none of those in the markup, controls and blocks lay out identically for a mouse, a finger and no pointer.
/// </summary>
public class PointerLayoutTests
{
    private const string Markup = "<style>body{margin:8px}</style><textarea id=a style='width:160px;height:80px'>hello</textarea>"
        + "<div id=b style='resize:both;overflow:auto;width:120px;height:60px;border:1px solid #888'>box</div><div id=c>x</div>"
        + "<textarea id=d>t</textarea><div id=e>y</div><input id=f><select id=g><option>o</option></select><button id=h>b</button><div id=i>z</div>";

    private static string Boxes(PointerCapability pointer, HoverCapability hover)
    {
        var media = new MediaFeatures { PrimaryPointer = pointer, AnyPointer = pointer, Hover = hover, AnyHover = hover };
        InteractivePage p = InteractivePage.Create(Ix.Head + Markup + "</body></html>", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 400, Media = media });
        var sb = new System.Text.StringBuilder();
        foreach (char id in "abcdefghi")
        {
            Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, id.ToString()));
            sb.Append(id).Append(' ').Append(r.X).Append(',').Append(r.Y).Append(' ').Append(r.Width).Append('x').Append(r.Height).Append('\n');
        }

        return sb.ToString();
    }

    [Theory]
    [InlineData(PointerCapability.Coarse, HoverCapability.None)]
    [InlineData(PointerCapability.None, HoverCapability.None)]
    [InlineData(PointerCapability.Coarse, HoverCapability.Hover)]
    [InlineData(PointerCapability.Fine, HoverCapability.None)]
    public void LayoutDoesNotDependOnThePointerOrHover(PointerCapability primary, HoverCapability hover) =>
        Assert.Equal(Boxes(PointerCapability.Fine, HoverCapability.Hover), Boxes(primary, hover));
}
