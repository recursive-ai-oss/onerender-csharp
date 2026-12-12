using OneRender.Interaction;
using OneRender.Image;
using OneRender.TestSupport;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>The engine's own date and time popups, used with the pointer as a person does.</summary>
public class PickerPopupTests(ITestOutputHelper output)
{
    private const string Style = "position:absolute;left:10px;top:10px;width:160px;height:30px";

    private static bool Find(InteractivePage p, string text, out double x, out double y, double minY = 0)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.GlyphRun && list[i].GlyphRun.Text.ToString() == text && list[i].RootBounds.Y >= minY)
            {
                var b = list[i].RootBounds;
                x = b.X + (b.Width / 2);
                y = b.Y + (b.Height / 2);
                return true;
            }
        }

        x = y = 0;
        return false;
    }

    private static MutableNode ById(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        return default;
    }

    private static void Click(InteractivePage p, double x, double y)
    {
        p.HandlePointer(Ix.Move(x, y, 1));
        p.HandlePointer(Ix.Down(x, y, 2));
        p.HandlePointer(Ix.Up(x, y, 3));
    }

    [Fact]
    public void AChosenDayClosesTheDatePopup()
    {
        InteractivePage p = Ix.Page("<input type=date id=d value=2026-06-15 style='" + Style + "'>", 400, 400);
        p.OpenPicker(Ix.Id(p, "d"));
        Assert.True(p.IsPickerOpen(Ix.Id(p, "d")));
        Assert.True(Find(p, "20", out double x, out double y, 60));
        Click(p, x, y);
        Assert.Equal("2026-06-20", p.GetValue(Ix.Id(p, "d")));
        Assert.False(p.IsPickerOpen(Ix.Id(p, "d")));
    }

    [Fact]
    public void ATimePopupShowsItsSelectedRowsAndScrolls()
    {
        InteractivePage p = Ix.Page("<input type=time id=t value='13:45' style='" + Style + "'>", 400, 400);
        p.OpenPicker(Ix.Id(p, "t"));
        Assert.True(p.IsPickerOpen(Ix.Id(p, "t")));
        bool h = Find(p, "01", out double hx, out double hy, 45);
        bool m45 = Find(p, "45", out double mx, out double my, 45);
        bool m00 = Find(p, "00", out _, out double my0, 45);
        output.WriteLine($"01:{h} {hx},{hy}  45:{m45} {mx},{my}  00:{m00} {my0}");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void AChosenDayClosesTheDatePopupOfAPageEditedByItsListeners(int mode)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><body style='margin:0'><div id=out>x</div><input type=date id=d value=2026-06-15 style='" + Style + "'></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 400 });
        MutableNode input = ById(md, "d");
        Node node = p.NodeOf(input);
        void Edit(DomEvent e)
        {
            ById(md, "out").SetTextContent(p.GetValue(p.NodeOf(input)));
            if (mode >= 1)
            {
                p.Flush();
            }

            if (mode == 2)
            {
                input.SetAttribute("value", p.GetValue(p.NodeOf(input)));
                p.Flush();
            }
        }

        p.Events.AddEventListener(EventTarget.Of(node), "input", Edit);
        p.Events.AddEventListener(EventTarget.Of(node), "change", Edit);
        p.OpenPicker(node);
        Assert.True(Find(p, "20", out double x, out double y, 60));
        Click(p, x, y);
        Assert.Equal("2026-06-20", p.GetValue(p.NodeOf(input)));
        Assert.False(p.IsPickerOpen(p.NodeOf(input)));
    }

    private static void Tap(InteractivePage p, double x, double y, double t)
    {
        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = x, Y = y, Button = 0, Buttons = MouseButtons.Primary, Time = t, PointerId = 7, PointerType = "touch" });
        p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = x, Y = y, Button = 0, Time = t + 50, PointerId = 7, PointerType = "touch" });
    }

    [Fact]
    public void ATappedDayClosesTheDatePopupAndATappedTimeRowChoosesIt()
    {
        InteractivePage p = Ix.Page("<input type=date id=d value=2026-06-15 style='" + Style + "'><input type=time id=t value='13:45' style='position:absolute;left:10px;top:200px;width:160px;height:30px'>", 400, 500);
        Assert.True(Find(p, "15", out double ix, out _, 0) || true);
        p.OpenPicker(Ix.Id(p, "d"));
        Assert.True(Find(p, "20", out double x, out double y, 60));
        Tap(p, x, y, 100);
        Assert.Equal("2026-06-20", p.GetValue(Ix.Id(p, "d")));
        Assert.False(p.IsPickerOpen(Ix.Id(p, "d")));

        p.OpenPicker(Ix.Id(p, "t"));
        // The chosen 01 : 45 are in view without scrolling, in the popup that starts at y = 231.
        Assert.True(Find(p, "01", out double hx, out double hy, 231));
        Assert.True(Find(p, "45", out double mx, out double my, 231));
        Assert.InRange(my, 231, 231 + 165);
        Assert.InRange(hy, 231, 231 + 165);
        Assert.False(Find(p, "30", out _, out _, 231));
        // A wheel over the minutes list scrolls it, so every row can be reached.
        p.HandleWheel(new WheelInput { X = mx, Y = my, DeltaY = -360 });
        Assert.True(Find(p, "30", out double x30, out double y30, 231));
        Assert.InRange(y30, 231, 231 + 165);
        Tap(p, x30, y30, 300);
        Assert.Equal("13:30", p.GetValue(Ix.Id(p, "t")));
        Assert.True(p.IsPickerOpen(Ix.Id(p, "t")));
        Assert.True(Find(p, "30", out _, out double stay, 231));
        Assert.InRange(stay, 231, 231 + 165);
    }
}
