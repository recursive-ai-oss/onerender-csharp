using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Carets beside floats, frames that come after the page was built, and releases a listener cancels.</summary>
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

    private sealed class Frames(InteractivePage child) : IFrameHost
    {
        public bool TryGetFrame(Node element, double width, double height, out InteractivePage page)
        {
            page = child;
            return true;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AFrameInsertedAfterTheBuildTakesInputBeforeItIsPainted(bool painted)
    {
        InteractivePage child = Ix.Page("<button id=b style='width:100px;height:100px'>Go</button>");
        MutableDocument md = MutableDocument.Parse("<body style='margin:0'><p style='margin:0;height:20px'>Around</p>");
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { FrameHost = new Frames(child) });
        MutableNode frame = md.CreateElement("iframe");
        frame.SetAttribute("src", "https://other.test/");
        frame.SetAttribute("style", "display:block;border:0;width:300px;height:150px");
        md.DocumentElement.LastChild.AppendChild(frame);
        if (painted)
        {
            page.Page.Paint(new OneRender.Painting.DisplayList());
        }

        var released = new List<string>();
        child.Events.AddEventListener(EventTarget.Of(Ix.Id(child, "b")), "mouseup", e => { released.Add(e.Type); e.PreventDefault(); });
        page.HandlePointer(Ix.Move(20, 40));
        page.HandlePointer(Ix.Down(20, 40, 1));
        page.HandlePointer(Ix.Up(20, 40, 2));
        Assert.Equal("b", Ix.IdOf(child.FocusedElement));
        Assert.Equal(["mouseup"], released);
        Assert.True(page.ReleaseDefaultPrevented);
    }

    [Theory]
    [InlineData("pointerup", true)]
    [InlineData("mouseup", true)]
    [InlineData("pointerdown", false)]
    [InlineData("click", false)]
    public void ACanceledReleaseIsReportedUntilTheNextInput(string type, bool reported)
    {
        InteractivePage p = Ix.Page("<button id=b>b</button>");
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "b")), type, e => e.PreventDefault());
        p.HandlePointer(Ix.Down(5, 5, 1));
        p.HandlePointer(Ix.Up(5, 5, 2));
        Assert.Equal(reported, p.ReleaseDefaultPrevented);
        p.HandlePointer(Ix.Move(6, 6, 3));
        Assert.False(p.ReleaseDefaultPrevented);
    }
}
