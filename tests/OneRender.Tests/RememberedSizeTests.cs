using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>The last remembered size of contain-intrinsic-size: auto (CSS Sizing 4 §5.2.1), recorded when the host runs a frame.</summary>
public class RememberedSizeTests
{
    private const string Html = "<!DOCTYPE html><body style='margin:0'><div style='height:2000px'></div>"
        + "<div id=t style='contain-intrinsic-width:auto 1px;contain-intrinsic-height:auto 1px;width:max-content'><div id=c style='width:100px;height:50px'></div></div>";

    [Theory]
    [InlineData("content-visibility:hidden")]
    [InlineData("content-visibility:auto;contain:size")]
    public void ASkippingBoxUsesTheSizeItHadAtTheLastFrame(string skip)
    {
        var md = MutableDocument.Parse(Html);
        InteractivePage page = InteractivePage.Create(md, Options());
        page.Advance(0);
        Find(md, "c").SetAttribute("style", "width:30px;height:30px");
        page.Flush();
        Find(md, "t").SetAttribute("style", "contain-intrinsic-width:auto 1px;contain-intrinsic-height:auto 1px;width:max-content;" + skip);
        page.Flush();
        var box = page.GetBoundingClientRect(Find(md, "t"));
        Assert.Equal((100d, 50d), (box.Width, box.Height));
    }

    [Fact]
    public void WithoutAFrameOrWithoutAutoTheLengthIsUsed()
    {
        var md = MutableDocument.Parse(Html);
        InteractivePage page = InteractivePage.Create(md, Options());
        const string skip = "width:max-content;content-visibility:hidden;contain-intrinsic-width:1px;contain-intrinsic-height:";
        Find(md, "t").SetAttribute("style", skip + "auto 1px");
        page.Flush();
        Assert.Equal(1, page.GetBoundingClientRect(Find(md, "t")).Height);

        Find(md, "t").SetAttribute("style", "width:max-content");
        page.Flush();
        page.Advance(16);
        Find(md, "t").SetAttribute("style", skip + "7px");
        page.Flush();
        page.Advance(32);
        Assert.Equal(7, page.GetBoundingClientRect(Find(md, "t")).Height);

        // The frame above found no auto, so what was remembered is gone.
        Find(md, "t").SetAttribute("style", skip + "auto 9px");
        page.Flush();
        Assert.Equal(9, page.GetBoundingClientRect(Find(md, "t")).Height);
    }
}
