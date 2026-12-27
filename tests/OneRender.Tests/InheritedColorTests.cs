using Xunit;

namespace OneRender.Tests;

/// <summary>An inherited color is the parent's computed color (CSS Color 4 section 4.5).</summary>
public class InheritedColorTests
{
    [Fact]
    public void AColorFunctionOfCurrentColorIsNotAppliedAgainByDescendants()
    {
        var p = Ix.Page("<div id=a style='color:color-mix(currentColor 50%, transparent)'><span id=b><i id=c>x</i></span></div>", 200, 100, string.Empty);
        string Color(string id) => p.GetResolvedValue(Ix.Id(p, id), "color") ?? string.Empty;
        Assert.Equal(Color("a"), Color("b"));
        Assert.Equal(Color("a"), Color("c"));
    }

    [Theory]
    [InlineData("color:inherit")]
    [InlineData("all:unset")]
    public void AnExplicitlyInheritedColorFunctionIsNotAppliedAgainEither(string style)
    {
        var p = Ix.Page("<div id=a style='color:color-mix(currentColor 50%, transparent)'><span id=b style='" + style + "'>x</span></div>", 200, 100, string.Empty);
        Assert.Equal(p.GetResolvedValue(Ix.Id(p, "a"), "color"), p.GetResolvedValue(Ix.Id(p, "b"), "color"));
    }
}
