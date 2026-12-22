using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>HTML section 15.3.1: noscript is not rendered where scripting is enabled, whatever the author's styles say.</summary>
public class NoscriptTests
{
    [Theory]
    [InlineData(true, 0)]
    [InlineData(false, 50)]
    public void NoscriptIsRenderedOnlyWithScriptingOff(bool scripting, double expected)
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><style>body{margin:0}noscript{display:block!important}p{margin:0;height:50px}</style><body><noscript><p>x</p></noscript><div id=d style='height:1px'></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, ScriptingEnabled = scripting });
        Assert.Equal(expected, p.Layout.GetBoundingClientRect(Ix.Id(p, "d")).Y, 0.5);
    }
}
