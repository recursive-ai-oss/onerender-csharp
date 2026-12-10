using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using Xunit;

namespace OneRender.Tests;

// CSS UI 4 §5.1 resize: the computed value, the handle, and dragging it.
public class ResizeTests
{
    private static void Drag(InteractivePage p, double x0, double y0, double x1, double y1)
    {
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x0, Y = y0, Time = 1 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = x0, Y = y0, Button = 0, Buttons = MouseButtons.Primary, Time = 2 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = (x0 + x1) / 2, Y = (y0 + y1) / 2, Buttons = MouseButtons.Primary, Time = 3 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x1, Y = y1, Buttons = MouseButtons.Primary, Time = 4 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = x1, Y = y1, Button = 0, Time = 5 });
    }

    [Fact]
    public void ResizeIsComputedAndOnlyATextareaHasItByDefault()
    {
        InteractivePage p = Ix.Page("<textarea id=t></textarea><div id=d style='resize:vertical;overflow:auto'></div><p id=n></p>", 400, 300);
        Assert.Equal("both", p.GetResolvedValue(Ix.Id(p, "t"), "resize"));
        Assert.Equal("vertical", p.GetResolvedValue(Ix.Id(p, "d"), "resize"));
        Assert.Equal("none", p.GetResolvedValue(Ix.Id(p, "n"), "resize"));
    }

    [Fact]
    public void DraggingABoxHandleSetsItsInlineSize()
    {
        InteractivePage p = Ix.Page("<div id=d style='resize:both;overflow:auto;width:100px;height:80px;border:1px solid'>x</div>", 400, 300);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Drag(p, r.X + r.Width - 5, r.Y + r.Height - 5, r.X + r.Width + 45, r.Y + r.Height + 25);
        Layout.Rect after = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Assert.Equal(r.Width + 50, after.Width);
        Assert.Equal(r.Height + 30, after.Height);
        Assert.Equal("150px", p.GetResolvedValue(Ix.Id(p, "d"), "width"));
    }

    [Fact]
    public void AHorizontalHandleChangesOnlyTheWidthAndMinAndMaxHold()
    {
        InteractivePage p = Ix.Page("<div id=d style='resize:horizontal;overflow:hidden;width:100px;height:80px;min-width:60px;max-width:130px;box-sizing:border-box'></div>", 400, 300);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Drag(p, r.X + r.Width - 5, r.Y + r.Height - 5, r.X + r.Width + 200, r.Y + r.Height + 40);
        Layout.Rect big = p.Layout.GetBoundingClientRect(Ix.Id(p, "d"));
        Assert.Equal(130, big.Width);
        Assert.Equal(80, big.Height);
        Drag(p, big.X + big.Width - 5, big.Y + big.Height - 5, big.X - 300, big.Y + 40);
        Assert.Equal(60, p.Layout.GetBoundingClientRect(Ix.Id(p, "d")).Width);
    }

    [Fact]
    public void ATextareaResizesAndKeepsItsOtherInlineStyle()
    {
        InteractivePage p = Ix.Page("<textarea id=t style='color:red' rows=3 cols=20></textarea>", 400, 300);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Drag(p, r.X + r.Width - 4, r.Y + r.Height - 4, r.X + r.Width + 36, r.Y + r.Height + 16);
        Layout.Rect after = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Assert.Equal(r.Width + 40, after.Width);
        Assert.Equal(r.Height + 20, after.Height);
        Assert.Equal("rgb(255, 0, 0)", p.GetResolvedValue(Ix.Id(p, "t"), "color"));
        Assert.Equal(CursorKind.SeResize, p.GetCursor(after.X + after.Width - 4, after.Y + after.Height - 4).Kind);
    }

    [Fact]
    public void NoneAndVisibleOverflowHaveNoHandle()
    {
        InteractivePage p = Ix.Page("<div id=a style='resize:none;overflow:auto;width:100px;height:80px'></div><div id=b style='resize:both;width:100px;height:80px'></div>", 400, 300);
        foreach (string id in new[] { "a", "b" })
        {
            Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, id));
            Assert.False(p.IsOverResizeHandle(r.X + r.Width - 5, r.Y + r.Height - 5));
        }
    }

    [Fact]
    public void ABoxHandleIsPaintedAboveItsContent()
    {
        InteractivePage p = Ix.Page("<div style='resize:both;overflow:auto;width:100px;height:80px'><div style='height:300px;background:#00f'></div></div>", 400, 300);
        var list = new DisplayList();
        p.Page.Paint(list);
        int lines = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.FillPath && list[i].Paint.Color is { R: > 0.35f and < 0.45f })
            {
                lines++;
            }
        }

        Assert.True(lines >= 2, "the two dark strokes of the handle");
    }
}
