using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Many shadow trees hold the same rules, and many elements run the same animation: a sheet change and a started animation read each rule
/// once, not once for each pair.
/// </summary>
public class ManySheetRulesTests
{
    private const int Hosts = 600;

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    private static void AddSheet(MutableDocument md, string rules)
    {
        MutableNode style = md.CreateElement("style");
        style.AppendChild(md.CreateTextNode(rules));
        md.Root.QuerySelector("head").AppendChild(style);
    }

    [Fact]
    public void ASheetChangeDoesNotJoinTheRulesOfEveryShadowTree()
    {
        var frames = new StringBuilder("@keyframes k{");
        for (int i = 0; i <= 50; i++)
        {
            frames.Append(i).Append("%{opacity:0.5;transform:translateX(1px)}");
        }

        frames.Append("}@counter-style c{system:cyclic;symbols:'a' 'b' 'c'}");
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><head></head><body></body>");
        MutableNode body = md.Root.QuerySelector("body");
        for (int i = 0; i < Hosts; i++)
        {
            MutableNode host = md.CreateElement("div");
            body.AppendChild(host);
            host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open)).SetInnerHtml($"<style>{frames}</style><b>x</b>");
        }

        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        AddSheet(md, "body{color:red}");
        p.Flush();
        AddSheet(md, "body{color:lime}");
        long before = GC.GetAllocatedBytesForCurrentThread();
        p.Flush();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        // One text for each name, joined rule by rule, is over 1 GB here.
        Assert.True(allocated < 100_000_000, $"{allocated:N0} bytes");
    }

    [Fact]
    public void AnAnimationNameIsSearchedOnceForAllItsElements()
    {
        var html = new StringBuilder("<!DOCTYPE html><head><style>@property --w{syntax:'<length>';inherits:false;initial-value:0px}"
            + "@keyframes k{from{--w:10px}to{--w:30px}}.a{width:var(--w);height:2px;animation:k 10s linear -5s paused}</style></head><body>");
        for (int i = 0; i < 50; i++)
        {
            html.Append("<div class=a></div>");
        }

        MutableDocument md = MutableDocument.Parse(html.ToString());
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        MutableNode first = md.Root.QuerySelector(".a");
        Assert.Equal(20, p.GetBoundingClientRect(first).Width);
        Assert.Equal(1, p.Page.Motion!.KeyframeSearches);

        // Other sheets are searched again: the last rule of the name wins.
        AddSheet(md, "@keyframes k{from{--w:50px}to{--w:70px}}");
        p.Flush();
        p.Advance(10);
        Assert.Equal(60, p.GetBoundingClientRect(first).Width);
    }
}
