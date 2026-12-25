using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Container queries answer for the sizes an animation or a transition has brought the containers to.</summary>
public class ContainerAnimationQueryTests
{
    private const string Query = "@container (max-width:150px){#x{color:rgb(0,0,200);margin-left:7px}}";

    private static readonly OneRender.Text.TextFontProvider Fonts = FontProviders.CreateDefault();

    private static InteractivePage Open(MutableDocument md)
    {
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(Fonts) { ViewportWidth = 400, ViewportHeight = 300 });
        page.Flush();
        page.Advance(0);
        return page;
    }

    private static string Read(InteractivePage page, MutableDocument md)
    {
        var styles = page.FlushStylesFor(md.GetElementById("x"));
        var style = styles.GetStyle(md.Snapshot().ToNode(md.GetElementById("x")))!;
        return style.GetComputedValue("color") + " " + style.GetComputedValue("margin-left");
    }

    [Theory]
    [InlineData("@keyframes k{from{width:300px}to{width:100px}}.c{width:300px;animation:k 10s linear forwards}")]
    [InlineData("@keyframes k{from{width:300px}to{width:100px}}.c{width:300px;animation:k 10s linear forwards}#p{width:auto}")]
    [InlineData("@keyframes k{from{width:300px}to{width:100px}}#p{width:300px;animation:k 10s linear forwards}")]
    public void AnimationPassingAQueryAppliesAndLeavesIt(string motion)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>.c{container-type:inline-size}" + motion + Query + "</style><div id=p><div class=c><div id=x>e</div></div></div>");
        InteractivePage page = Open(md);
        Assert.Equal("rgb(0, 0, 0) 0px", Read(page, md));

        page.Advance(8000);
        Assert.Equal("rgb(0, 0, 200) 7px", Read(page, md));
        InteractivePage fresh = Open(md);
        fresh.Advance(8000);
        Assert.Equal(fresh.Page.Fragments.Dump(), page.Page.Fragments.Dump());
    }

    [Fact]
    public void TransitionPassingAQueryAppliesAndLeavesIt()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>.c{container-type:inline-size;width:300px;transition:width 10s linear}" + Query + "</style><div class=c id=c><div id=x>e</div></div>");
        InteractivePage page = Open(md);
        md.GetElementById("c").SetAttribute("style", "width:100px");
        page.Flush();
        Assert.Equal("rgb(0, 0, 0) 0px", Read(page, md));

        page.Advance(8000);
        Assert.Equal("rgb(0, 0, 200) 7px", Read(page, md));

        md.GetElementById("c").SetAttribute("style", "width:300px");
        page.Flush();
        page.Advance(20000);
        Assert.Equal("rgb(0, 0, 0) 0px", Read(page, md));
    }

    // Frames that move a container without passing a query allocate nothing more than on a page without containers.
    [Fact]
    public void AFrameThatMovesNoContainerAllocatesNothing()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>@keyframes k{from{height:1px}to{height:100px}}.c{container-type:inline-size;width:300px}"
            + "#x{animation:k 10s linear forwards}" + Query + "</style><div class=c><div id=x>e</div></div>");
        InteractivePage page = Open(md);
        for (int t = 100; t < 2000; t += 100)
        {
            page.Advance(t);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int t = 2000; t < 3000; t += 100)
        {
            page.Advance(t);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
