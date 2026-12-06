using OneRender.Image;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

/// <summary>A line that holds only an outside list marker (the item's content wrapped to the next line) still has a finite height.</summary>
public class OutsideMarkerLineTests
{
    // CSS Lists 3 §3.1: an outside marker takes no room in the line and does not size it; CSS2 §10.8.1: the line then takes its height from
    // the strut. In quirks mode (no doctype) a line has no strut when its root box holds no text of its own, but a line with nothing else
    // on it keeps the strut, as one holding only a line break does. Without it the line's baseline and top were infinite.
    // The input is the minimized fuzz finding: lists squeezed to no width, so the marker of an item ends up alone on a line.
    [Fact]
    public void MarkerOnlyLineKeepsAFiniteHeight()
    {
        byte[] data = Convert.FromBase64String("QDg8cD5vbmVvPGk+NDxwPv////88cD5vQmVdYj48b2w+YUJlPGI+PG9sPmFCZTxiPjxvbD5hYmMg15BvQmU8Yj48b2w+15IgZNeR15JvQmU8Yj48b2w+15IgZGVmIDw+YWJjINeQb0JlPGI+PG9sPteSZGl2IGRpciI9JXdvPGk+ODxsaS9uWDxkaXY+PHNwYW4gOgEAAAAAPGxpL25YPGRpdj48c3BhbiBpPjhwbz48bmU8Yj48PGLXkiBkZWYgPHFwbj4=");
        string html = "<style></style>" + System.Text.Encoding.UTF8.GetString(data, 1, data.Length - 1);
        Document doc = Document.Parse(html);
        DocumentStyles styles = DocumentStyles.Create(doc, new StyleContext(), new StyleSourceOptions { IncludeUserAgentSheet = true, DeclarationValidator = StyleValidation.Validator });
        var tree = new StyledTree(null, new TreeLimits { MaxNodes = 1 << 12, MaxDepth = 128, MaxTextLength = 1 << 16 });
        new HtmlFrontEnd(tree).Build(styles);
        var boxes = new BoxTree(tree);
        boxes.Build();
        var fragments = new FragmentTree(boxes);
        new BlockLayoutEngine().Layout(boxes, new LayoutInput(180, double.NaN, FontProviders.ForCurrentThread()), fragments);
        var stack = new System.Collections.Generic.Stack<Fragment>();
        stack.Push(fragments.Root);
        while (stack.Count > 0)
        {
            Fragment f = stack.Pop();
            Rect r = f.BorderBox;
            Assert.True(double.IsFinite(r.X + r.Y + r.Width + r.Height) && r.Width >= 0 && r.Height >= 0, f.ToString());
            for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
        }
    }
}
