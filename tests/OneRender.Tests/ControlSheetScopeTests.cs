using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>The control defaults belong to HTML elements, and only properties Chrome knows take a control's native look away.</summary>
public class ControlSheetScopeTests
{
    [Theory]
    [InlineData("<svg><textarea id=t></textarea></svg>")]
    [InlineData("<svg><button id=t></button></svg>")]
    public void AnElementOfAnotherNamespaceGetsNoControlDefaults(string body)
    {
        var p = Ix.Page(body, 200, 100);
        Assert.Equal("0px", p.GetResolvedValue(Ix.Id(p, "t"), "border-top-width"));
        Assert.Equal("0px", p.GetResolvedValue(Ix.Id(p, "t"), "padding-top"));
    }
}
