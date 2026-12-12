using OneRender.Image;
using OneRender.Layout;
using OneRender.TestSupport;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A subtree is taken from the earlier layout only when everything it was laid out against is the same. These cases change one
/// input of a clean subtree (the height its percentages resolve against, the width, the viewport) and require the fresh result.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class ReuseKeyTests : IDisposable
{
    // These cases look at what a layout of the whole page takes from the one before it; a block that is laid out alone and the boxes around it moved never gets there.
    private readonly bool _shifted = BlockLayoutEngine.ShiftedLayoutEnabled;

    public ReuseKeyTests() => BlockLayoutEngine.ShiftedLayoutEnabled = false;

    public void Dispose()
    {
        BlockLayoutEngine.ShiftedLayoutEnabled = _shifted;
        GC.SuppressFinalize(this);
    }

    private static (LivePage Page, StyledNode Root, StyledNode Mid, StyledNode Leaf, StyledNode Sibling) Build(string rootCss, string midCss, string siblingCss = "height:20px;")
    {
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("div", GameUiScene.Declaration("display:block;" + rootCss));
        StyledNode mid = tree.AddElement(root, "div", GameUiScene.Declaration(midCss));
        StyledNode leaf = tree.AddElement(mid, "div", GameUiScene.Declaration("display:block;height:50%;background:#123;"));
        StyledNode p = tree.AddElement(mid, "p", GameUiScene.Declaration("display:block;margin:0;"));
        tree.AddText(p, "Lorem ipsum dolor sit amet consectetur adipiscing elit sed do eiusmod tempor");
        StyledNode sibling = tree.AddElement(root, "div", GameUiScene.Declaration("display:block;" + siblingCss));
        var page = new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        return (page, root, mid, leaf, sibling);
    }

    private static void AssertSameAsFresh(LivePage live, string rootCss, string midCss, string siblingCss = "height:20px;")
    {
        var fresh = Build(rootCss, midCss, siblingCss).Page;
        Assert.Equal(EditSession.Snapshot(fresh), EditSession.Snapshot(live));
    }

    [Fact]
    public void ThePercentageBasisOfAReusableBoxIsPartOfTheKey()
    {
        const string Mid = "display:flow-root;height:50%;";
        var s = Build("height:200px;width:400px;", Mid);
        s.Page.Styled.SetDeclaration(s.Root, GameUiScene.Declaration("height:300px;width:400px;"));
        s.Page.Flush();
        AssertSameAsFresh(s.Page, "height:300px;width:400px;", Mid);
        s.Page.Styled.SetDeclaration(s.Root, GameUiScene.Declaration("height:120px;width:400px;"));
        s.Page.Flush();
        AssertSameAsFresh(s.Page, "height:120px;width:400px;", Mid);
    }

    [Fact]
    public void TheWidthOfAReusableBoxIsPartOfTheKey()
    {
        const string Mid = "display:flow-root;";
        var s = Build("width:400px;", Mid);
        s.Page.Styled.SetDeclaration(s.Root, GameUiScene.Declaration("width:150px;"));
        s.Page.Flush();
        AssertSameAsFresh(s.Page, "width:150px;", Mid);
    }

    [Fact]
    public void ACleanSubtreeIsReusedWhenOnlyASiblingChanges()
    {
        const string Mid = "display:flow-root;height:100px;";
        var s = Build("width:400px;", Mid);
        s.Page.Styled.SetDeclaration(s.Sibling, GameUiScene.Declaration("display:block;height:30px;"));
        s.Page.Flush();
        s.Page.Styled.SetDeclaration(s.Sibling, GameUiScene.Declaration("display:block;height:35px;"));
        FlushResult r = s.Page.Flush();
        Assert.True(r.ReusedSubtrees > 0, "the clean subtree should have been taken from the earlier layout");
        AssertSameAsFresh(s.Page, "width:400px;", Mid, "height:35px;");
    }

    [Fact]
    public void AResizeDoesNotReuseAnythingLaidOutAtAnotherViewport()
    {
        const string Mid = "display:flow-root;height:20vh;";
        var s = Build("width:50vw;", Mid);
        s.Page.Resize(500, 300);
        s.Page.Flush();
        var fresh = Build("width:50vw;", Mid).Page;
        fresh.Resize(500, 300);
        fresh.Flush();
        Assert.Equal(EditSession.Snapshot(fresh), EditSession.Snapshot(s.Page));
    }

    // Plain blocks that are not formatting context roots are reused as well; what sits around them (margins that pile up, floats, clearance,
    // roots beside them) changes where their lines go, so each of those is edited and compared with a page built from scratch.
    private static (LivePage Page, StyledNode[] Texts, StyledNode Host) BuildParagraphs(string kind, string[] words)
    {
        var tree = new StyledTree();
        StyledNode host = tree.AddRoot("div", GameUiScene.Declaration("display:block;width:300px;"));
        int count = words.Length;
        var texts = new StyledNode[count];
        for (int i = 0; i < count; i++)
        {
            string css = "display:block;margin:" + (i % 3 == 0 ? "12px 0 20px" : "8px 0") + ";";
            switch (kind)
            {
                case "collapse" when i % 2 == 1:
                    tree.AddElement(host, "div", GameUiScene.Declaration("display:block;margin:30px 0 -6px;"));
                    break;
                case "float" when i == 4:
                    tree.AddElement(host, "div", GameUiScene.Declaration("float:left;width:90px;height:70px;margin:4px;"));
                    break;
                case "clear" when i == 5:
                    css += "clear:both;";
                    break;
                case "root" when i % 4 == 2:
                    css += "display:flow-root;";
                    break;
            }

            StyledNode p = tree.AddElement(host, "p", GameUiScene.Declaration(css));
            texts[i] = tree.AddText(p, words[i]);
        }

        var page = new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        return (page, texts, host);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("collapse")]
    [InlineData("float")]
    [InlineData("clear")]
    [InlineData("root")]
    public void EditingOneParagraphEqualsAFreshPageAndKeepsTheOthers(string kind)
    {
        string[] words = new string[12];
        for (int i = 0; i < words.Length; i++)
        {
            words[i] = "Paragraph " + i + " of some words that wrap around in a narrow column more than once, to make lines.";
        }

        var s = BuildParagraphs(kind, words);
        long reused = 0;
        foreach (int i in new[] { 0, 3, 7, 11, 4, 5, 0 })
        {
            words[i] = "Edited " + i + (i % 2 == 0 ? " into something quite a bit longer than before, so that it wraps onto a second and a third line." : " short");
            s.Page.Styled.SetText(s.Texts[i], words[i]);
            FlushResult r = s.Page.Flush();
            reused += r.ReusedSubtrees;
            var fresh = BuildParagraphs(kind, words);
            Assert.Equal(EditSession.Snapshot(fresh.Page), EditSession.Snapshot(s.Page));
        }

        if (kind is "plain" or "collapse" or "root")
        {
            Assert.True(reused > 0, "the paragraphs that did not change should have been taken from the earlier layout");
        }
    }
}
