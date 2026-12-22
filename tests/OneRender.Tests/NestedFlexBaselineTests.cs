using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>Flexbox §8.5 and Box Alignment 3 §9.1: the baseline of a flex container inside an inline-level box, while an outer flex container measures it.</summary>
public class NestedFlexBaselineTests
{
    [Theory]
    [InlineData("<span style='display:inline-flex'><a class=x><i></i></a></span>")]
    [InlineData("<span style='display:inline-block'><a class=x><i></i></a></span>")]
    [InlineData("<span style='display:inline-flex'><a class=x style='flex-direction:column'><i></i></a></span>")]
    public void TheLineSitsOnTheIconsBaselineNotTheBoxsBottom(string content)
    {
        const string Css = "<style>body{margin:0;font:12px/16px sans-serif}ul{display:flex;margin:0;padding:0;list-style:none}.x{display:flex;width:32px;height:32px;align-items:center;justify-content:center}i{display:block;width:20px;height:20px}</style>";
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html>" + Css + "<ul><li id=li>" + content + "</li></ul>", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        Assert.Equal(32, p.Layout.GetBoundingClientRect(p.Page.Document.GetElementById("li")).Height);
    }
}
