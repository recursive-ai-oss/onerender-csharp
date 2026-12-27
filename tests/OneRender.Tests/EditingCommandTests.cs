using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The editing commands: joining lines across blocks that treat white space differently, line breaks and paragraphs by the host and its
/// white-space, <c>insertHTML</c>, <c>defaultParagraphSeparator</c> and the state queries (execCommand draft).
/// </summary>
public class EditingCommandTests
{
    // Puts the markup in the host, with the selection where [ and ] stand in its text.
    private static (InteractivePage Page, MutableNode Host) Host(string markup, string host = "<div contenteditable></div>")
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body>" + host);
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        MutableNode body = md.Root.LastChild.LastChild;
        MutableNode ed = body.FirstChild;
        ed.SetInnerHtml(markup);
        page.Focus(ed, FocusReason.Script);
        (MutableNode Node, int Offset) start = default, end = default;
        var stack = new Stack<MutableNode>();
        stack.Push(ed);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Text)
            {
                int open = n.Data.IndexOf('[', StringComparison.Ordinal);
                if (open >= 0)
                {
                    n.DeleteData(open, 1);
                    start = (n, open);
                }

                int close = n.Data.IndexOf(']', StringComparison.Ordinal);
                if (close >= 0)
                {
                    n.DeleteData(close, 1);
                    end = (n, close);
                }
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        if (!start.Node.IsNull)
        {
            end = end.Node.IsNull ? start : end;
            page.SetBaseAndExtent(start.Node, start.Offset, end.Node, end.Offset);
        }

        return (page, ed);
    }

    [Theory]
    [InlineData("<div style=\"white-space:pre\">abc[</div><div>]def</div>", "<div style=\"white-space:pre\">abc<span style=\"white-space: normal;\">def</span></div>")]
    [InlineData("abc[<div style=\"white-space:pre-line\">]def\nghi</div>", "abc<span style=\"white-space: pre-line;\">def</span><div style=\"white-space:pre-line\">ghi</div>")]
    [InlineData("<div>abc[</div>]def<br>ghi", "<div>abcdef</div>ghi")]
    [InlineData("abc[<div><b>]def<br></b>ghi</div>", "abc<b>def</b><div>ghi</div>")]
    [InlineData("<pre>abc[</pre><div>]def</div>", "<pre>abcdef</pre>")]
    [InlineData("abc<br>[<br><div>]def</div>", "abc<br><div>def</div>")]
    public void DeletingAcrossBlocksJoinsOneLine(string before, string after)
    {
        (InteractivePage page, MutableNode ed) = Host(before);
        Assert.True(page.ExecCommand("delete"));
        Assert.Equal(after, ed.GetHtml());
    }

    [Fact]
    public void DeletingEverythingAfterAnUneditableBlockRemovesTheEmptiedParagraph()
    {
        (InteractivePage page, MutableNode ed) = Host("<div contenteditable=\"false\">x</div><p>abc</p>");
        Assert.True(page.ExecCommand("selectAll"));
        Assert.True(page.ExecCommand("delete"));
        Assert.Equal("<br>", ed.GetHtml());
    }

    [Theory]
    [InlineData("<span contenteditable></span>", "a[]b", "a<br>b")]
    [InlineData("<p contenteditable></p>", "ab[]", "ab<br><br>")]
    [InlineData("<div contenteditable style=\"display:inline\"></div>", "a[]b", "a<br>b")]
    [InlineData("<span contenteditable style=\"white-space:pre\"></span>", "<span style=\"white-space:normal\">a[]b</span>", "<span style=\"white-space:normal\">a<br>b</span>")]
    [InlineData("<span contenteditable style=\"white-space:pre\"></span>", "ab[]", "ab\n\n")]
    public void ParagraphWhereNoneFitsIsALineBreak(string host, string before, string after)
    {
        (InteractivePage page, MutableNode ed) = Host(before, host);
        Assert.True(page.ExecCommand("insertParagraph"));
        Assert.Equal(after, ed.GetHtml());
    }

    [Theory]
    [InlineData("<p>abc</p>\n<div contenteditable=\"false\">x</div>")]
    [InlineData("<div contenteditable=\"false\">x</div>\n<p>abc</p>\n<div contenteditable=\"false\">y</div>")]
    public void DeletingEverythingLeavesNoEmptiedParagraphBesideUneditableBlocks(string before)
    {
        (InteractivePage page, MutableNode ed) = Host(before);
        Assert.True(page.ExecCommand("selectAll"));
        Assert.True(page.ExecCommand("delete"));
        Assert.Equal("<br>", ed.GetHtml());
    }

    [Fact]
    public void DeletingALineBreakAfterAnEmptyParagraphKeepsTheParagraph()
    {
        (InteractivePage page, MutableNode ed) = Host("<p><br></p><br>");
        page.CollapseSelection(ed, 1);
        Assert.True(page.ExecCommand("delete"));
        Assert.Equal("<p><br></p>", ed.GetHtml());
    }

    [Theory]
    [InlineData("<p>A[]B</p>", "insertParagraph", "", "<p>A</p><p>B</p>")]
    [InlineData("[]", "insertHTML", "<div>abc</div><div>d<br>e</div>", "abc\nd\ne")]
    public void PlainTextHostSplitsBlocksAndTakesOnlyTheTextOfMarkup(string before, string command, string value, string after)
    {
        (InteractivePage page, MutableNode ed) = Host(before, "<div contenteditable=plaintext-only></div>");
        Assert.True(page.ExecCommand(command, value));
        Assert.Equal(after, ed.GetHtml());
    }

    [Fact]
    public void ForwardDeleteAtTheEndOfAParagraphSkipsTheWhiteSpaceBetweenParagraphs()
    {
        (InteractivePage page, MutableNode ed) = Host("<div>abc[]</div>\n<div><b>def</b></div>");
        Assert.True(page.ExecCommand("forwardDelete"));
        Assert.Equal("<div>abc<b>def</b></div>", ed.GetHtml());
    }

    [Fact]
    public void ParagraphSeparatorNamesTheNewElement()
    {
        (InteractivePage page, MutableNode ed) = Host("ab[]");
        Assert.False(page.ExecCommand("defaultParagraphSeparator", "span"));
        Assert.True(page.ExecCommand("defaultParagraphSeparator", "p"));
        Assert.Equal("p", page.QueryCommandValue("defaultParagraphSeparator"));
        Assert.True(page.ExecCommand("insertText", "\nc"));
        Assert.Equal("ab<p>c</p>", ed.GetHtml());
    }

    [Fact]
    public void InsertHtmlPutsMarkupOutsideTheFormattingAroundTheCaret()
    {
        (InteractivePage page, MutableNode ed) = Host("<b>a[]c</b>");
        Assert.True(page.ExecCommand("insertHTML", "<i>x</i>"));
        Assert.Equal("<b>a</b><i>x</i><b>c</b>", ed.GetHtml());
        Assert.True(page.QueryCommandState("italic"));
        Assert.False(page.QueryCommandState("bold"));
    }
}
