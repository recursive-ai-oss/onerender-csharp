using System.Linq;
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

/// <summary>An image button (<c>input type=image</c>) with an image, and with none to show.</summary>
public class ImageButtonTests
{
    private static (double Width, double Height) Size(string attributes)
    {
        var options = new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) ;
        InteractivePage p = InteractivePage.Create("<body style='font:16px sans-serif'><input type=image id=e " + attributes + ">", options);
        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, "e"));
        return (r.Width, r.Height);
    }

    [Fact]
    public void WithNoImageItIsAsWideAsItsAltTextOnOneLine()
    {
        // Chrome 156: 23.42 by 16 for alt=b, the icon and the letter.
        (double one, double line) = Size("alt=b");
        Assert.Equal(23.42, one, 1);
        Assert.Equal(57.48, Size("").Width, 1);
        Assert.Equal(22.67, Size("value=v").Width, 1);
        Assert.Equal(19.7, Size("title=t").Width, 1);
        Assert.InRange(line, 14, 24);
        (double longer, double height) = Size("alt='b b b b b b b b' src=missing.png");
        Assert.True(longer > 3 * one);
        Assert.Equal(line, height);
        Assert.Equal((0, 0), Size("alt=''"));
        Assert.Equal((50, 40), Size("alt=b width=50 height=40"));
        Assert.Equal((50, 40), Size("width=50 height=40"));
    }
}

/// <summary>HTML: while the user agent's media controls are used, the page gets no user interaction events.</summary>
public class MediaControlEventTests
{
    [Fact]
    public void APressOnAControlReachesNoListenerAndOneOnThePictureDoes()
    {
        InteractivePage p = Ix.Page("<video id=v controls width=300 height=168 src=a.webm></video>");
        var seen = new List<string>();
        foreach (string type in new[] { "pointerdown", "mousedown", "pointerup", "mouseup", "click" })
        {
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "v")), type, e => seen.Add(e.Type));
        }

        var play = p.GetMediaControls(Ix.Id(p, "v")).Single(c => c.Kind == MediaControlKind.PlayPause).Bounds;
        double x = play.X + (play.Width / 2), y = play.Y + (play.Height / 2);
        p.HandlePointer(Ix.Move(x, y, 1));
        p.HandlePointer(Ix.Down(x, y, 2));
        p.HandlePointer(Ix.Up(x, y, 3));
        Assert.Empty(seen);
        Assert.Equal("v", Ix.IdOf(p.FocusedElement));

        // The bar between the parts is the controls' too.
        p.HandlePointer(Ix.Down(120, play.Y + 4, 500));
        p.HandlePointer(Ix.Up(120, play.Y + 4, 501));
        Assert.Empty(seen);

        p.HandlePointer(Ix.Down(150, 40, 1000));
        p.HandlePointer(Ix.Up(150, 40, 1001));
        Assert.Equal(["pointerdown", "mousedown", "pointerup", "mouseup", "click"], seen);
    }

    [Fact]
    public void APressOnThePictureAfterTheBarWasUsedReachesTheLinkAroundTheVideo()
    {
        InteractivePage p = Ix.Page("<body style=margin:0><a id=a href=#x><video id=v controls style=display:block;width:400px;height:300px src=a.webm></video></a>");
        var seen = new List<string>();
        foreach (string type in new[] { "pointerdown", "click" })
        {
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "a")), type, e => { seen.Add(e.Type); e.PreventDefault(); });
        }

        double time = 0;
        void Click(double x, double y)
        {
            p.HandlePointer(Ix.Move(x, y, time += 10));
            p.HandlePointer(Ix.Down(x, y, time += 10));
            p.HandlePointer(Ix.Up(x, y, time += 10));
        }

        foreach (MediaControlKind kind in new[] { MediaControlKind.PlayPause, MediaControlKind.Mute })
        {
            var at = p.GetMediaControls(Ix.Id(p, "v")).Single(c => c.Kind == kind).Bounds;
            Click(at.X + (at.Width / 2), at.Y + (at.Height / 2));
        }

        var play = p.GetMediaControls(Ix.Id(p, "v")).Single(c => c.Kind == MediaControlKind.PlayPause).Bounds;
        Click(390, play.Y + 1);
        Assert.Empty(seen);
        Click(200, 100);
        Assert.Equal(["pointerdown", "click"], seen);
    }
}
