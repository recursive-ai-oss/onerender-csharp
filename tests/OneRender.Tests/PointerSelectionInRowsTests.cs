using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A list row holds a small badge with two letters, then a column of a name and a grey line. A person clicks, double-clicks or drags
/// over the text and the caret, word and range land on the text under the pointer (CSSOM View <c>caretPositionFromPoint</c>, Selection API).
/// </summary>
public class PointerSelectionInRowsTests
{
    private const string Badge = "<span id=badge style='{B}width:32px;height:32px;flex-shrink:0;background:#eee;font-size:12px;align-items:center;justify-content:center;display:flex'>P0</span>";

    private static string Row(string rowStyle, string badgeStyle, string textStyle, string wrapStyle = "display:flex;flex:1;flex-direction:column;min-width:0") =>
        "<div id=row style='font:14px/20px sans-serif;padding:8px 12px;gap:12px;align-items:center;" + rowStyle + "'>" +
        Badge.Replace("{B}", badgeStyle, StringComparison.Ordinal) +
        "<span style='" + wrapStyle + "'>" +
        "<span id=name style='" + textStyle + "'>Person 0</span>" +
        "<span id=mail style='" + textStyle + ";font-size:12px;line-height:16px'>person0@example.com</span>" +
        "</span></div>";

    private const string Clip = "white-space:nowrap;overflow:hidden;text-overflow:ellipsis";

    public static TheoryData<string, string> Pages() => new()
    {
        { "flex row, ellipsis, rounded badge", Row("display:flex", "border-radius:9999px;", Clip) },
        { "flex row, no clip", Row("display:flex", "", "white-space:nowrap") },
        { "flex row, plain text", Row("display:flex", "", "") },
        { "flex row, square badge", Row("display:flex", "", Clip) },
        { "grid row", Row("display:grid;grid-template-columns:32px 1fr", "border-radius:9999px;", Clip, "display:grid;min-width:0") },
        { "inline-flex badge", Row("display:flex", "border-radius:9999px;", Clip).Replace("display:flex'>P0", "display:inline-flex'>P0", StringComparison.Ordinal) },
        { "clipped column, nowrap", Row("display:flex", "", "white-space:nowrap;overflow:hidden") },
    };

    private static InteractivePage Open(string body) => Ix.Page(body, 400, 120);

    private static (double X, double Y) Center(InteractivePage p, string id)
    {
        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, id));
        return (r.X + r.Width / 2, r.Y + r.Height / 2);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void ACaretOverTextTakesThatText(string name, string body)
    {
        InteractivePage p = Open(body);
        foreach (string id in new[] { "name", "mail" })
        {
            var (x, y) = Center(p, id);
            Assert.True(p.CaretPositionFromPoint(x, y, out Node text, out int off), name);
            Assert.Equal(id, Ix.IdOf(text.Parent));
            // Chrome 155 (tools/interaction/caret-rows-chrome.py): the centre of each line is past its text, so the caret is at the end of the text.
            Assert.Equal(id == "name" ? 8 : 19, off);
        }
    }

    // The host's double click takes the word at the caret position, a drag moves the selection's focus to the caret position under the pointer.
    [Theory]
    [MemberData(nameof(Pages))]
    public void ADoubleClickTakesTheWordOfTheTextUnderThePointer(string name, string body)
    {
        InteractivePage p = Open(body);
        var (x, y) = Center(p, "mail");
        Assert.True(p.CaretPositionFromPoint(x, y, out Node text, out int off), name);
        string data = text.TextContent ?? "";
        HostDom.WordAt(data, off, out int from, out int to);
        string word = data.Substring(from, to - from);
        // Chrome 155 selects "com" for a double click past the end of the grey line.
        Assert.Equal("com", word);
    }

    [Theory]
    [MemberData(nameof(Pages))]
    public void ADragFromTheNameToTheGreyLineSelectsBoth(string name, string body)
    {
        InteractivePage p = Open(body);
        var (x1, y1) = Center(p, "name");
        var (x2, y2) = Center(p, "mail");
        x1 = p.Layout.GetBoundingClientRect(Ix.Id(p, "name")).X + 2;
        Assert.True(p.CaretPositionFromPoint(x1, y1, out Node a, out int ao), name);
        Assert.True(p.CaretPositionFromPoint(x2, y2, out Node b, out int bo), name);
        p.CollapseSelection(a, ao);
        p.ExtendSelection(b, bo);
        string got = p.GetDocumentSelectionText();
        Assert.Equal("Person 0person0@example.com", got.Replace("\n", string.Empty, StringComparison.Ordinal));
    }
}

/// <summary>A press past the end of a line in a block that is not the last puts the caret at the end of that line, not in the next block.</summary>
public class CaretPastTheEndOfStackedBlocksTests
{
    private const string Stacked =
        "<div id=col style='position:absolute;left:68px;top:20px;width:352px;font:14px/20px sans-serif'>" +
        "<div id=name style='font-weight:500'>Person 0</div><div id=mail>person0@example.com</div></div>";

    [Fact]
    public void ABlankPressInTheFirstBlockStaysInTheFirstBlock()
    {
        InteractivePage p = Ix.Page(Stacked, 440, 120);
        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, "name"));
        Assert.True(p.CaretPositionFromPoint(r.X + r.Width / 2, r.Y + r.Height / 2, out Node text, out int off));
        Assert.Equal("name", Ix.IdOf(text.Parent));
        Assert.Equal(8, off);
    }
}
