using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

/// <summary>The scripting media feature and noscript follow whether the host runs the page's scripts.</summary>
public class ScriptingMediaTests
{
    private const string Html = "<!doctype html><style>@media (scripting:none){#a{display:none}}@media (scripting:enabled){#b{display:none}}</style>"
        + "<body><div id=a>a</div><div id=b>b</div><noscript id=n>n</noscript>";

    private static InteractivePage Page(bool runs) => InteractivePage.Create(
        Html,
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, HostRunsScripts = runs });

    private static string Shown(InteractivePage p) => string.Concat(
        Display(p, "a") == "none" ? "" : "a", Display(p, "b") == "none" ? "" : "b", Display(p, "n") == "none" ? "" : "n");

    private static string? Display(InteractivePage p, string id) => p.GetResolvedValue(p.Page.Document.GetElementById(id), "display");

    [Fact]
    public void TheFeatureAndNoscriptFollowTheOption()
    {
        Assert.Equal("bn", Shown(Page(false)));
        Assert.Equal("a", Shown(Page(true)));
    }

    [Fact]
    public void TheyFollowTheOptionWhenItChangesAndSurviveNewMedia()
    {
        InteractivePage p = Page(false);
        p.HostRunsScripts = true;
        Assert.Equal("a", Shown(p));
        p.SetMedia(MediaFeatures.Default with { ColorScheme = PrefersColorScheme.Dark });
        p.Flush();
        Assert.Equal("a", Shown(p));
        p.HostRunsScripts = false;
        Assert.Equal("bn", Shown(p));
    }
}
