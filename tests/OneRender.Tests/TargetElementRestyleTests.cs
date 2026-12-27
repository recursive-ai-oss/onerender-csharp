using System;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Selectors 4 section 9.3: <c>:target</c> restyles when the document's target element changes.</summary>
public class TargetElementRestyleTests
{
    private const string Html = "<!DOCTYPE html><style>body{margin:0}div{height:10px}div:target{height:50px}main:target-within div{width:30px}"
        + "#b:target::before{content:'';display:block;height:7px}</style><main><div id=a></div><div id=b></div></main>";

    private static (MutableDocument Md, InteractivePage Page) Make(string? target)
    {
        var md = MutableDocument.Parse(Html);
        if (target is not null)
        {
            md.TargetElement = md.GetElementById(target);
        }

        return (md, InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 200 }));
    }

    private static (double Width, double Height) Size(MutableDocument md, InteractivePage page, string id)
    {
        Node n = page.NodeOf(md.GetElementById(id));
        var box = page.Page.Boxes.PrincipalBox(page.Page.Styled.FindBySource(n.Index));
        var f = page.Page.Fragments.FragmentOf(box);
        return (f.BorderBox.Width, f.BorderBox.Height);
    }

    [Fact]
    public void ATargetSetBeforeThePageIsMadeApplies()
    {
        var (md, page) = Make("a");
        Assert.Equal((30, 50), Size(md, page, "a"));
        Assert.Equal(InputOutcome.None, page.Flush());
    }

    [Fact]
    public void ChangingTheTargetRestylesAsAFreshPageWould()
    {
        var (md, page) = Make(null);
        foreach (string? target in new[] { "a", "b", null, "b", "a" })
        {
            md.TargetElement = target is null ? default : md.GetElementById(target);
            Assert.NotEqual(InputOutcome.None, page.Flush());
            var (freshMd, fresh) = Make(target);
            Assert.Equal(Size(freshMd, fresh, "a"), Size(md, page, "a"));
            Assert.Equal(Size(freshMd, fresh, "b"), Size(md, page, "b"));
        }
    }

    [Fact]
    public void AQueryShowsTheNewTargetAndAnUnchangedOneAllocatesNothing()
    {
        var (md, page) = Make(null);
        md.TargetElement = md.GetElementById("a");
        Assert.Equal((30, 50), Size(md, page, "a"));
        for (int i = 0; i < 3; i++)
        {
            page.Flush();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        page.Flush();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
