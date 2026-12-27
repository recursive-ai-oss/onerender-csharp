using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary><c>selection.modify()</c>: moving and extending by character, word, line and paragraph.</summary>
public class SelectionModifyTests
{
    private static (InteractivePage Page, MutableNode Host) Host(string markup)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>p{margin:0}body{font:16px Liberation Sans}</style><body><div>" + markup + "</div>");
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        return (page, md.Root.LastChild.LastChild.FirstChild);
    }

    private static (MutableNode Node, int Offset) Focus(InteractivePage page)
    {
        Assert.True(page.TryGetMutableSelection(out _, out _, out MutableNode node, out int offset));
        return (node, offset);
    }

    [Theory]
    [InlineData(SelectionModifyDirection.Forward, SelectionGranularity.Character, 3)]
    [InlineData(SelectionModifyDirection.Left, SelectionGranularity.Character, 1)]
    [InlineData(SelectionModifyDirection.Forward, SelectionGranularity.Word, 3)]
    [InlineData(SelectionModifyDirection.Backward, SelectionGranularity.Word, 0)]
    [InlineData(SelectionModifyDirection.Forward, SelectionGranularity.LineBoundary, 7)]
    public void TheCaretMovesByTheUnit(SelectionModifyDirection direction, SelectionGranularity granularity, int expected)
    {
        (InteractivePage page, MutableNode host) = Host("abc def");
        page.CollapseSelection(host.FirstChild, 2);
        Assert.True(page.ModifySelection(SelectionAlteration.Move, direction, granularity));
        Assert.Equal((host.FirstChild, expected), Focus(page));
    }

    [Fact]
    public void ALineStepKeepsTheColumnAndCollapsedSpaceIsPassedOver()
    {
        (InteractivePage page, MutableNode host) = Host("<p>abc</p>\n  <p>def</p>");
        MutableNode first = host.FirstChild.FirstChild, second = host.LastChild.FirstChild;
        page.CollapseSelection(first, 2);
        Assert.True(page.ModifySelection(SelectionAlteration.Extend, SelectionModifyDirection.Forward, SelectionGranularity.Line));
        Assert.Equal((second, 2), Focus(page));
        page.CollapseSelection(first, 3);
        Assert.True(page.ModifySelection(SelectionAlteration.Move, SelectionModifyDirection.Forward, SelectionGranularity.Character));
        Assert.Equal((second, 0), Focus(page));
        Assert.True(page.ModifySelection(SelectionAlteration.Move, SelectionModifyDirection.Backward, SelectionGranularity.Character));
        Assert.Equal((first, 3), Focus(page));
    }
}
