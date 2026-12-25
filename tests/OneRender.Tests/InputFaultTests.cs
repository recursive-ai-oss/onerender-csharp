using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Carets beside floats.</summary>
public class InputFaultTests
{
    [Fact]
    public void AGapBetweenParagraphsBesideATallFloatBelongsToTheParagraphs()
    {
        InteractivePage p = Ix.Page(
            "<div style='float:right;width:150px'><div>one</div><div>two</div><div>three</div><div>four</div><div>five</div><div>six</div></div>" +
            "<p>first words</p><p>second words</p><p>third words</p>", 700, 400, "p{margin:0 0 40px}body{font:16px/20px monospace}");
        Assert.True(p.CaretPositionFromPoint(200, 100, out Node text, out int offset));
        Assert.Equal("third words", text.Data);
        Assert.Equal(0, offset);
    }
}
