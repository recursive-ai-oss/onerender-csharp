using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Values 4 section 10.12: math functions in filter arguments are clamped to the argument's range.</summary>
public class FilterMathTests
{
    [Theory]
    [InlineData("brightness(calc(-10))", FilterOpKind.Brightness, 0f)]
    [InlineData("contrast(calc(sign(1em - 1px) * 2%))", FilterOpKind.Contrast, 0.02f)]
    [InlineData("saturate(calc(-10%))", FilterOpKind.Saturate, 0f)]
    [InlineData("blur(calc(2px - 10px))", FilterOpKind.Blur, 0f)]
    public void AMathArgumentIsClamped(string filter, FilterOpKind kind, float expected)
    {
        InteractivePage page = Ix.Page("<!DOCTYPE html><div style='width:10px;height:10px;filter:" + filter + "'></div>", 50, 50, "");
        var list = new DisplayList();
        var paint = new PaintOptions(50, 50);
        new Painter().Paint(page.Page.Fragments, list, in paint);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.PushFilter)
            {
                Assert.Equal(kind, list[i].GetFilterOp(0).Kind);
                Assert.Equal(expected, list[i].GetFilterOp(0).A, 5);
                return;
            }
        }

        Assert.Fail("no filter was painted");
    }
}
