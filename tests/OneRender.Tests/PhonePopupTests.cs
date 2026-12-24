using System.Linq;
using OneRender.Interaction;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

// Form controls at a phone's width, by finger: popups at the edges of the screen, a long list, and a slider.
public class PhonePopupTests
{
    private double _time = 1;

    private PointerInput Finger(PointerAction action, double x, double y) => new()
    {
        Action = action,
        X = x,
        Y = y,
        Time = _time += 16,
        PointerType = "touch",
        PointerId = 2,
        Button = action == PointerAction.Move ? -1 : 0,
        Buttons = action == PointerAction.Up ? MouseButtons.None : MouseButtons.Primary,
    };

    private void Drag(InteractivePage p, params (double X, double Y)[] path)
    {
        p.HandlePointer(Finger(PointerAction.Down, path[0].X, path[0].Y));
        for (int leg = 1; leg < path.Length; leg++)
        {
            for (int i = 1; i <= 5; i++)
            {
                p.HandlePointer(Finger(PointerAction.Move, path[leg - 1].X + ((path[leg].X - path[leg - 1].X) * i / 5), path[leg - 1].Y + ((path[leg].Y - path[leg - 1].Y) * i / 5)));
            }
        }

        p.HandlePointer(Finger(PointerAction.Up, path[^1].X, path[^1].Y));
        _time += 500;
    }

    private static List<(string Text, double X, double Y, double Right, double Bottom)> Texts(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        var texts = new List<(string, double, double, double, double)>();
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.GlyphRun)
            {
                var b = list[i].RootBounds;
                texts.Add((list[i].GlyphRun.Text.ToString(), b.X + (b.Width / 2), b.Y + (b.Height / 2), b.X + b.Width, b.Y + b.Height));
            }
        }

        return texts;
    }

    [Theory]
    [InlineData("type=date value=2027-03-10", "right:4px;bottom:4px", "31")]
    [InlineData("type=time value=10:20:30", "right:4px;bottom:4px", "PM")]
    [InlineData("type=datetime-local value=2027-03-10T10:00", "left:200px;top:400px", "PM")]
    public void APopupStaysOnTheScreen(string control, string place, string text)
    {
        InteractivePage p = Ix.Page("<body style='margin:0;height:800px'><input id=c " + control + " style='position:absolute;" + place + "'>", 412, 800);
        p.OpenPicker(Ix.Id(p, "c"));
        var found = Texts(p).Find(t => t.Text == text);
        Assert.Equal(text, found.Text);
        Assert.InRange(found.Right, 0, 412);
        Assert.InRange(found.Bottom, 0, 800);
    }

    [Fact]
    public void AFingerScrollsALongListAndATapChooses()
    {
        string options = string.Concat(System.Linq.Enumerable.Range(0, 60).Select(i => "<option>Number " + i));
        InteractivePage p = Ix.Page("<body style=margin:0><select id=s style='position:absolute;left:10px;top:10px'>" + options + "</select>", 412, 800);
        Drag(p, (50, 20));
        Drag(p, (50, 300), (50, 100));
        Assert.True(p.IsDropdownOpen(Ix.Id(p, "s")));
        Assert.Equal(0, p.GetSelectedIndex(Ix.Id(p, "s")));
        var row = Texts(p).Find(t => t.Text == "Number 20");
        Drag(p, (row.X, row.Y));
        Assert.False(p.IsDropdownOpen(Ix.Id(p, "s")));
        Assert.Equal(20, p.GetSelectedIndex(Ix.Id(p, "s")));
    }

    [Fact]
    public void ASliderDraggedAlongKeepsTheFinger()
    {
        InteractivePage p = Ix.Page("<body style=margin:0><input id=r type=range style='position:absolute;left:20px;top:100px;width:200px;margin:0'><div style=height:2000px></div>", 412, 800);
        Drag(p, (60, 108), (120, 106), (210, 30));
        Assert.InRange(p.GetRangeValue(Ix.Id(p, "r")), 95, 100);
        Assert.Equal(100, p.Layout.GetBoundingClientRect(Ix.Id(p, "r")).Y, 3);

        // A drag across it scrolls the page.
        Drag(p, (120, 108), (120, 20));
        Assert.True(p.Layout.GetBoundingClientRect(Ix.Id(p, "r")).Y < 50);
    }
}
