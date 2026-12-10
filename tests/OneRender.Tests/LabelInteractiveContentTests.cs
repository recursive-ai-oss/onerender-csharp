using OneRender.Interaction;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>HTML §4.10.4: a click on interactive content inside a label is that content's click, not the label's activation.</summary>
public class LabelInteractiveContentTests
{
    private const string Style = "display:block;margin:10px;font:16px 'Liberation Sans'";

    private static (double X, double Y) Center(InteractivePage p, string id)
    {
        Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, id));
        return (r.X + (r.Width / 2), r.Y + (r.Height / 2));
    }

    private static void Click(InteractivePage p, double x, double y)
    {
        p.HandlePointer(Ix.Move(x, y, 1));
        p.HandlePointer(Ix.Down(x, y, 2));
        p.HandlePointer(Ix.Up(x, y, 3));
    }

    [Fact]
    public void AClickOnAFileInputInsideALabelOpensTheFileChooser()
    {
        InteractivePage p = Ix.Page("<label id=l style=\"" + Style + "\">File <input type=file id=f></label>", 400, 300);
        var host = new RecordingHost { TakeFiles = true };
        p.FormHost = host;
        (double x, double y) = Center(p, "f");
        Click(p, x, y);
        Assert.Single(host.FileRequests);
    }

    [Fact]
    public void AClickOnTheLabelTextOpensTheFileChooserOnce()
    {
        InteractivePage p = Ix.Page("<label id=l style=\"" + Style + "\"><span id=t>File</span> <input type=file id=f></label>", 400, 300);
        var host = new RecordingHost { TakeFiles = true };
        p.FormHost = host;
        (double x, double y) = Center(p, "t");
        Click(p, x, y);
        Assert.Single(host.FileRequests);
    }

    [Fact]
    public void AClickOnAColorInputInsideALabelOpensTheColorPicker()
    {
        InteractivePage p = Ix.Page("<label id=l style=\"" + Style + "\">Color <input type=color id=c value='#336699'></label>", 400, 300);
        var host = new RecordingHost { TakeColor = true };
        p.FormHost = host;
        (double x, double y) = Center(p, "c");
        Click(p, x, y);
        Assert.Single(host.Colors);
    }

    [Fact]
    public void AClickOnADateInputsIndicatorInsideALabelOpensThePopup()
    {
        InteractivePage p = Ix.Page("<label id=l style=\"" + Style + "\">Day <input type=date id=d value='2024-05-10'></label>", 400, 300);
        Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Click(p, r.X + r.Width - 12, r.Y + (r.Height / 2));
        Assert.True(p.IsPickerOpen(Ix.Id(p, "d")));
    }
}
