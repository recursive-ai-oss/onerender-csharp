using OneRender.Interaction;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

// The date popup's Today button: shown only when the host gives a clock, and it picks the host's date.
public class DatePopupTodayTests
{
    private sealed class Clock(DateTimeOffset? now) : IFormHost
    {
        public DateTimeOffset? Now => now;
    }

    private static bool Find(InteractivePage p, string text, out double x, out double y)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.GlyphRun && list[i].GlyphRun.Text.ToString() == text)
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

    [Fact]
    public void TodayPicksTheHostsDate()
    {
        InteractivePage p = Ix.Page("<body style=margin:0><input type=date id=d style='width:150px'>", 400, 400);
        p.FormHost = new Clock(new DateTimeOffset(2027, 3, 14, 23, 30, 0, TimeSpan.FromHours(-6)));
        p.OpenPicker(Ix.Id(p, "d"));
        Assert.True(Find(p, "Today", out double x, out double y));
        p.HandlePointer(Ix.Move(x, y, 1));
        p.HandlePointer(Ix.Down(x, y, 2));
        p.HandlePointer(Ix.Up(x, y, 3));
        Assert.Equal("2027-03-14", p.GetValue(Ix.Id(p, "d")));
    }

    [Fact]
    public void WithoutAClockThereIsNoTodayButton()
    {
        InteractivePage p = Ix.Page("<body style=margin:0><input type=date id=d style='width:150px'>", 400, 400);
        p.FormHost = new Clock(null);
        p.OpenPicker(Ix.Id(p, "d"));
        Assert.True(Find(p, "Clear", out _, out _));
        Assert.False(Find(p, "Today", out _, out _));
    }
}
