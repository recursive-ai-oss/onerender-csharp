using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// What rules under a container query set in motion.
/// </summary>
public class ContainerMotionTests
{
    private const string Head = "<!DOCTYPE html><style>body{margin:0;font:14px/18px Liberation Sans}.c{width:300px}.narrow{width:100px}"
        + "@keyframes paint{from{color:rgb(0,0,0)}to{color:rgb(0,200,0)}}@keyframes hide{from,to{visibility:hidden}}";

    private const string Body = "<div class=c id=box><div id=p><div id=v>words <span id=w>and more</span></div></div></div>";

    [Theory]
    [InlineData("visibility", "animation:hide 100s", "hidden")]
    [InlineData("visibility", "visibility:hidden;transition:visibility 100s", "visible")]
    [InlineData("display", "display:none;transition:display 100s allow-discrete", "block")]
    public void AReadOfOnePropertySeesWhatAContainerRuleSetsInMotion(string property, string declarations, string shown)
    {
        foreach (bool shadow in (bool[])[false, true])
        {
            string rule = "@container (max-width:150px){" + (shadow ? ":host" : "#v") + "{" + declarations + "}}";
            var md = MutableDocument.Parse(Head + ".c{container-type:inline-size}" + (shadow ? "" : rule) + "</style>" + Body);
            InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
            MutableNode v = md.GetElementById("v");
            if (shadow)
            {
                v.AttachShadow(new ShadowRootInit(ShadowRootMode.Open)).SetInnerHtml(
                    "<style>@keyframes hide{from,to{visibility:hidden}}" + rule + "</style><slot></slot>");
            }

            page.Flush();
            page.Advance(0);
            md.GetElementById("box").SetAttribute("class", "c narrow");
            page.FlushStylesFor(v, property);
            Assert.False(page.HasPendingChanges, "shadow " + shadow);
            page.Advance(1000);
            Assert.Equal(shown, page.GetResolvedValue(v, property));
        }
    }

    [Fact]
    public void AReadOfOnePropertyStillNeedsNoLayoutWhereNoContainerRuleCanSayAnything()
    {
        var md = MutableDocument.Parse(Head + ".c{container-type:inline-size}@container (max-width:150px){#v{color:red}}#v{transition:color 1s cubic-bezier(0,0,1,1)}</style>" + Body);
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        page.Flush();
        md.GetElementById("box").SetAttribute("class", "c narrow");
        page.FlushStylesFor(md.GetElementById("v"), "visibility");
        Assert.True(page.HasPendingChanges);
    }
}
