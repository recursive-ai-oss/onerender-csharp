using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Text;
using OneRender.Tree;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Tests;

/// <summary>The limits on what one rule repeats on many elements: keyframe values and generated text.</summary>
public class RepeatedContentLimitTests
{
    private static bool Reported(HtmlPage page) => page.Styled.Diagnostics.Items.Any(d => d.Kind == DiagnosticKind.LimitExceeded);

    private static float WidthOf(InteractivePage page, string id)
    {
        Assert.True(page.Page.Fragments.TryGetBorderBox(page.Page.Document.GetElementById(id), out var box));
        return (float)box.Width;
    }

    [Fact]
    public void AnimationsBeyondTheKeyframeLimitDoNotRunAndRemovedOnesFreeTheirShare()
    {
        // Each element holds two blocks (from and to), so a limit of five runs two of the three.
        var md = MutableDocument.Parse("<!DOCTYPE html><style>@keyframes k{from{width:50px}to{width:50px}}div{width:10px;height:5px;animation:k 9s}</style>"
            + "<body><div id=a></div><div id=b></div><div id=c></div>");
        using var page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 100, KeyframeBlockLimit = 5 }, null, TestContext.Current.CancellationToken);
        page.Flush(TestContext.Current.CancellationToken);

        Assert.Equal((50f, 50f, 10f), (WidthOf(page, "a"), WidthOf(page, "b"), WidthOf(page, "c")));
        Assert.True(Reported(page.Page));

        md.GetElementById("a").SetAttribute("style", "animation:none");
        md.Commit();
        page.Flush(TestContext.Current.CancellationToken);
        md.GetElementById("c").SetAttribute("style", "color:red");
        md.Commit();
        page.Flush(TestContext.Current.CancellationToken);

        Assert.Equal((10f, 50f, 50f), (WidthOf(page, "a"), WidthOf(page, "b"), WidthOf(page, "c")));
    }

    [Fact]
    public void GeneratedTextBeyondTheLimitIsLeftOut()
    {
        var tree = new StyledTree(null, new TreeLimits { MaxGeneratedTextLength = 10 });
        int root = tree.NewNode(StyledNodeKind.Element, -1, default, -1);
        int before = tree.NewNode(StyledNodeKind.Before, root, default, -1);
        int first = tree.AppendText(before, "abcdefgh");
        int second = tree.AppendText(before, "ijk");
        int own = tree.AppendText(root, "text of the document is not counted");

        Assert.Equal(("abcdefgh", ""), (tree.TextOf(first).ToString(), tree.TextOf(second).ToString()));
        Assert.NotEqual(0, tree.TextOf(own).Length);
        Assert.Contains(tree.Styles.Diagnostics.Items, d => d.Kind == DiagnosticKind.LimitExceeded);

        // A text written again counts once.
        tree.SetText(first, "abcd");
        tree.SetText(second, "ijk");
        Assert.Equal("ijk", tree.TextOf(second).ToString());
    }
}
