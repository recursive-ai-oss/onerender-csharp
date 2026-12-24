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

// Where the calendar opens: the value's month, else today's, never outside min and max.
public class DatePopupOpeningTests
{
    private sealed class Clock : IFormHost
    {
        public DateTimeOffset? Now => new DateTimeOffset(2027, 3, 14, 15, 45, 10, TimeSpan.FromHours(-6));
    }

    private static KeyInput Press(string key) => new() { Down = true, Key = key };

    // Opens the popup and takes the highlighted entry with Enter.
    private static string Taken(string attributes)
    {
        InteractivePage p = Ix.Page("<input id=d " + attributes + ">", 400, 400);
        p.FormHost = new Clock();
        p.Focus(Ix.Id(p, "d"));
        p.OpenPicker(Ix.Id(p, "d"));
        p.HandleKey(Press("Enter"));
        p.HandleKey(new KeyInput { Down = false, Key = "Enter" });
        return p.GetValue(Ix.Id(p, "d"));
    }

    [Theory]
    [InlineData("type=date", "2027-03-14")]
    [InlineData("type=date min=2027-05-10", "2027-05-10")]
    [InlineData("type=date max=2025-05-20", "2025-05-20")]
    [InlineData("type=date min=2027-03-01 max=2027-04-01", "2027-03-14")]
    [InlineData("type=date value=2020-02-02", "2020-02-02")]
    [InlineData("type=date value=2020-02-02 min=2027-01-01", "2027-01-01")]
    [InlineData("type=month", "2027-03")]
    [InlineData("type=month max=2025-05", "2025-05")]
    [InlineData("type=week", "2027-W10")]
    [InlineData("type=week min=2027-W20", "2027-W20")]
    [InlineData("type=datetime-local", "2027-03-14T15:45")]
    [InlineData("type=datetime-local min=2027-05-10T10:00", "2027-05-10T15:45")]
    [InlineData("type=time", "15:45")]
    public void TheHighlightedEntryIsChromes(string attributes, string expected) => Assert.Equal(expected, Taken(attributes));
}
