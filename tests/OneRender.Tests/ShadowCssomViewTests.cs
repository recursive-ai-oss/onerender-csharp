using RecursiveAI.OneHtml;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSSOM View queries over shadow trees (CSSOM View 1 sections 5 to 7, DOM 4.2.2 retargeting).</summary>
public sealed class ShadowCssomViewTests
{
    private static Node In(Node root, string id)
    {
        foreach (Node d in root.Descendants)
        {
            if (d.IsElement && d.GetAttribute("id") == id)
            {
                return d;
            }
        }

        return default;
    }

    [Fact]
    public void ElementFromPointOnSlottedTextReportsTheHost()
    {
        InteractivePage p = Ix.Page("<div id=host style='margin:0;font:16px/20px sans-serif'><template shadowrootmode=open><div id=wrap style='padding:10px'><slot></slot></div></template>Hello</div>");
        Assert.Equal("host", Ix.At(p, 15, 15));
    }

    [Fact]
    public void ElementFromPointOnShadowContentReportsTheHost()
    {
        InteractivePage p = Ix.Page("<div id=host style='margin:0'><template shadowrootmode=closed><p id=inner style='margin:0;height:30px'>in</p></template></div>");
        Assert.Equal("host", Ix.At(p, 5, 5));
    }

    [Fact]
    public void ASlottedElementIsItsOwnTarget()
    {
        InteractivePage p = Ix.Page("<div id=host style='margin:0'><template shadowrootmode=open><div style='padding:10px'><slot></slot></div></template><b id=lit style='display:block;height:20px'>x</b></div>");
        Assert.Equal("lit", Ix.At(p, 15, 15));
    }

    [Fact]
    public void OffsetParentOfShadowContentIsThePositionedHost()
    {
        InteractivePage p = Ix.Page("<div id=host style='position:relative;margin:0;padding:0;width:100px;height:60px'><template shadowrootmode=open><div id=inner style='position:absolute;left:5px;top:6px;width:10px;height:10px'></div></template></div>");
        Node host = Ix.Id(p, "host");
        Node inner = In(host.ShadowRoot, "inner");
        Assert.True(p.Layout.OffsetParent(inner).Equals(host));
        Assert.Equal(5, p.Layout.OffsetLeft(inner));
        Assert.Equal(6, p.Layout.OffsetTop(inner));
    }

    [Fact]
    public void OffsetParentOfASlottedElementSkipsPositionedBoxesInTheShadowTree()
    {
        InteractivePage p = Ix.Page("<div id=outer style='position:relative;margin:0;padding:0'><div id=host style='margin:0'><template shadowrootmode=closed><div style='position:relative;left:30px'><slot></slot></div></template><i id=lit style='display:block;height:10px'>x</i></div></div>");
        Assert.True(p.Layout.OffsetParent(Ix.Id(p, "lit")).Equals(Ix.Id(p, "outer")));
    }
}
