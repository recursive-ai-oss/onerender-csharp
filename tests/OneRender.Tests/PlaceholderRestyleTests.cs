using OneRender.Interaction;
using OneRender.Image;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>An empty field's placeholder keeps its colour (#757575) through every restyle: focus, blur and hover.</summary>
public class PlaceholderRestyleTests
{
    private const string Doc =
        "<!DOCTYPE html><html><body style='margin:0'><input id=f placeholder='Placeholder text'></body></html>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 100 };

    private static void AssertPlaceholderGrey(InteractivePage p, RetainedDisplayList list, Painter painter, PaintOptions paint, string step)
    {
        p.Repaint(painter, list, paint);
        DisplayList l = list.Current;
        bool found = false;
        for (int i = 0; i < l.Count; i++)
        {
            DisplayItem it = l[i];
            if (it.Kind == ItemKind.GlyphRun && it.GlyphRun.Text.ToString() == "Placeholder text")
            {
                found = true;
                PaintColor c = it.GlyphRun.Color;
                Assert.True(Math.Abs(c.R - 117 / 255f) < 0.01 && Math.Abs(c.G - 117 / 255f) < 0.01 && Math.Abs(c.B - 117 / 255f) < 0.01, step + ": placeholder colour");
            }
        }

        Assert.True(found, step + ": placeholder painted");
    }

    private static void Run(InteractivePage p, Func<InteractivePage, Node> field, Action<InteractivePage, Node> focus, Action<InteractivePage> blur)
    {
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var paint = new PaintOptions(300, 100) { Scroll = p.Page.Scroll };
        painter.Paint(p.Page.Fragments, list, paint);
        AssertPlaceholderGrey(p, list, painter, paint, "initially");

        Node f = field(p);
        focus(p, f);
        AssertPlaceholderGrey(p, list, painter, paint, "focused");
        blur(p);
        AssertPlaceholderGrey(p, list, painter, paint, "after blur");

        p.HandlePointer(Ix.Move(20, 10));
        AssertPlaceholderGrey(p, list, painter, paint, "hovered");
        p.HandlePointer(Ix.Move(290, 90));
        AssertPlaceholderGrey(p, list, painter, paint, "after hover");
    }

    [Fact]
    public void APageFromHtmlKeepsThePlaceholderColour()
    {
        InteractivePage p = InteractivePage.Create(Doc, Options());
        Run(p, q => Ix.Id(q, "f"), (q, n) => q.Focus(n), q => q.Blur());
    }

    [Fact]
    public void APageFromAMutableDocumentKeepsThePlaceholderColour()
    {
        MutableDocument md = MutableDocument.Parse(Doc);
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode input = Find(md.Root);
        Run(p, q => q.NodeOf(input), (q, _) => q.Focus(input), q => q.Blur());
    }

    private static MutableNode Find(MutableNode root)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == "f")
            {
                return n;
            }

            for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
        }

        return default;
    }
}
