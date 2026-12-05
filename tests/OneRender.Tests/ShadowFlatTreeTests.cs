using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Boxes, geometry and hit testing follow the flat tree of shadow hosts and slots (CSS Scoping 1 section 2.2).</summary>
public class ShadowFlatTreeTests
{
    private const string Box = "display:block;width:50px;height:10px;";

    private static InteractivePage Page(string body) => Ix.Page(body, 400, 300, "slot{color:#000}");

    // The node with the id, looked up in the document tree or in the shadow tree of the host that has it.
    private static Node Find(InteractivePage p, string id)
    {
        Node n = p.Page.Document.GetElementById(id);
        if (!n.IsNull)
        {
            return n;
        }

        foreach (Node e in p.Page.Document.Root.Descendants)
        {
            if (e.IsShadowHost)
            {
                Node inside = Search(e.ShadowRoot, id);
                if (!inside.IsNull)
                {
                    return inside;
                }
            }
        }

        return default;
    }

    private static Node Search(Node root, string id)
    {
        Node n = root.GetElementById(id);
        if (!n.IsNull)
        {
            return n;
        }

        foreach (Node e in root.Descendants)
        {
            if (e.IsShadowHost)
            {
                n = Search(e.ShadowRoot, id);
                if (!n.IsNull)
                {
                    return n;
                }
            }
        }

        return default;
    }

    private static Rect R(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Find(p, id));

    [Fact]
    public void NamedAndDefaultSlotsPlaceAssignedNodesInTheRootsOrder()
    {
        // The root lists the default slot first, then the named one; the light children come in the opposite order.
        InteractivePage p = Page(
            "<div id=host><template shadowrootmode=open><div id=wrap><slot id=def></slot><slot id=named name=n></slot></div></template>" +
            "<div id=lightN slot=n style='" + Box + "'></div><div id=lightD style='" + Box + "'></div></div>");
        Assert.Equal(0, R(p, "lightD").Y);
        Assert.Equal(10, R(p, "lightN").Y);
        Assert.Equal(20, R(p, "wrap").Height);
        // A slot is display: contents, so it has no box of its own.
        Assert.Equal(0, R(p, "def").Height);
    }

    [Fact]
    public void FallbackContentShowsOnlyWhenNothingIsAssigned()
    {
        InteractivePage p = Page(
            "<div id=h1><template shadowrootmode=open><slot><div id=fb1 style='" + Box + "'></div></slot></template></div>" +
            "<div id=h2><template shadowrootmode=open><slot><div id=fb2 style='" + Box + "'></div></slot></template><div id=given style='" + Box + "'></div></div>");
        Assert.Equal(10, R(p, "fb1").Height);
        Assert.Equal(0, R(p, "fb2").Height);
        Assert.Equal(10, R(p, "given").Height);
        // The second host starts where the first one ends.
        Assert.Equal(10, R(p, "given").Y);
    }

    [Fact]
    public void LightChildrenWithoutASlotRenderNothing()
    {
        InteractivePage p = Page(
            "<div id=host><template shadowrootmode=open><div id=x style='" + Box + "'></div></template><div id=orphan style='" + Box + "'>text</div></div><div id=after style='" + Box + "'></div>");
        Assert.Equal(0, R(p, "orphan").Height);
        Assert.Equal(10, R(p, "after").Y);
        Assert.Equal(10, R(p, "x").Height);
    }

    [Fact]
    public void HostWithoutRootKeepsItsLightChildren()
    {
        InteractivePage p = Page("<div id=host><div id=kid style='" + Box + "'></div></div>");
        Assert.Equal(10, R(p, "kid").Height);
    }

    [Fact]
    public void NestedShadowRootsRender()
    {
        InteractivePage p = Page(
            "<div id=outer><template shadowrootmode=open><div style='padding-top:5px'>" +
            "<div id=inner><template shadowrootmode=closed><div id=deep style='" + Box + "'></div><slot></slot></template><div id=passed style='" + Box + "'></div></div>" +
            "</div></template></div>");
        Assert.Equal(5, R(p, "deep").Y);
        Assert.Equal(15, R(p, "passed").Y);
    }

    [Fact]
    public void ASlotInsideASlotLaysOutTheNodesAssignedToTheOuterOne()
    {
        // `outerSlot` is a light child of `inner`, so it is assigned to inner's slot; the outer host's own light child fills outerSlot.
        InteractivePage p = Page(
            "<div id=outer><template shadowrootmode=open>" +
            "<div id=inner><template shadowrootmode=open><div style='padding-left:7px'><slot></slot></div></template><slot id=outerSlot></slot></div>" +
            "</template><div id=light style='" + Box + "'></div></div>");
        Rect r = R(p, "light");
        Assert.Equal(7, r.X);
        Assert.Equal(10, r.Height);
    }

    [Fact]
    public void HitTestingFindsTheDeepestNodeInsideAClosedRoot()
    {
        InteractivePage p = Page(
            "<div id=host><template shadowrootmode=closed><div id=a style='" + Box + "'><span id=s style='display:block;width:20px;height:10px'></span></div></template></div>");
        // The hit test finds the deepest node; document.elementFromPoint then retargets it to the host (CSSOM View 1 section 5, DOM 4.2.2).
        Assert.Equal("s", Deepest(p, 5, 5));
        Assert.Equal("a", Deepest(p, 30, 5));
        Assert.Equal("host", Deepest(p, 200, 5));
        Assert.Equal("host", Ix.At(p, 5, 5));
        Assert.Equal("host", Ix.At(p, 30, 5));
    }

    private static string Deepest(InteractivePage p, double x, double y)
    {
        Span<Node> hit = new Node[8];
        return p.ElementsFromPoint(x, y, hit) > 0 ? Ix.IdOf(hit[0]) : "(none)";
    }

    [Fact]
    public void HitTestingFindsSlottedNodesNotTheirSlot()
    {
        InteractivePage p = Page(
            "<div id=host><template shadowrootmode=open><div style='padding-top:10px'><slot></slot></div></template><div id=light style='" + Box + "'></div></div>");
        Assert.Equal("light", Ix.At(p, 5, 15));
        // The padding of the unnamed wrapper in the root is the deepest node there.
        Assert.Equal("div", Deepest(p, 5, 5));
        Assert.Equal("host", Ix.At(p, 5, 5));
    }

    [Fact]
    public void QueriesWorkInsideARoot()
    {
        InteractivePage p = Page(
            "<div id=host style='position:relative;margin-left:30px'><template shadowrootmode=closed><div style='padding:4px'><div id=in style='" + Box + "'></div></div></template></div>");
        Node n = Find(p, "in");
        Assert.Equal(50, p.Layout.OffsetWidth(n));
        Assert.Equal(4, p.Layout.OffsetLeft(n));
        Assert.Equal("host", Ix.IdOf(p.Layout.OffsetParent(n)));
    }
}
