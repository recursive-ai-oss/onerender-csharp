using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Accessibility;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A virtualised grid or list in a page: positions and sizes the author states, the computed ones of native lists, and <c>aria-owns</c>
/// bringing a heading row from outside the scroller under the grid (WAI-ARIA 1.2 section 6.6.6, Core-AAM section 5.2, HTML-AAM).
/// These facts come from the accessibility tree OneHtml builds from the page's own document and style context.
/// </summary>
public class GridAccessibilityTreeTests
{
    private const string Page =
        "<div id=g role=grid aria-rowcount=100001 aria-colcount=2 style='height:120px;overflow:auto'>"
        + "<div id=r2 role=row aria-rowindex=2 aria-posinset=2 aria-setsize=100000><div role=gridcell id=c>x</div><div role=gridcell>y</div></div></div>"
        + "<div id=head role=row aria-rowindex=1><div role=columnheader>A</div><div role=columnheader>B</div></div>"
        + "<ul id=ul><li id=a>a</li><li id=b>b</li><li id=c3>c</li></ul>"
        + "<div role=listbox><div id=o1 role=option aria-posinset=500 aria-setsize=3000>o</div></div>";

    private static (AccessibilityTree Tree, Document Doc) Build(string html)
    {
        InteractivePage p = Ix.Page(html, 500, 400);
        Document doc = p.Page.Document;
        StyleContext ctx = p.StyleContext;
        return (AccessibilityTree.Build(doc, DocumentStyles.Create(doc, ctx), ctx), doc);
    }

    [Fact]
    public void TheTreeStatesGivenAndComputedPositionsInASet()
    {
        (AccessibilityTree tree, Document doc) = Build(Page);
        AxStates o = tree.Find(doc.GetElementById("o1"))!.States;
        Assert.Equal(500, o.PosInSet);
        Assert.Equal(3000, o.SetSize);
        AxStates b = tree.Find(doc.GetElementById("b"))!.States;
        Assert.Equal(2, b.PosInSet);
        Assert.Equal(3, b.SetSize);
    }

    [Fact]
    public void AHeadingRowOutsideTheScrollerJoinsTheGridThroughAriaOwns()
    {
        (AccessibilityTree tree, Document doc) = Build(Page.Replace("role=grid ", "role=grid aria-owns=head ", StringComparison.Ordinal));
        AxNode grid = tree.Find(doc.GetElementById("g"))!;
        AxNode head = tree.Find(doc.GetElementById("head"))!;
        Assert.Same(grid, head.Parent);
        Assert.Equal(grid.Children[^1], head);
    }
}
