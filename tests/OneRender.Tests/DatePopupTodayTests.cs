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

// The columns a step or value adds to the time popup, and the calendar's arrows at min and max.
public class TimePopupColumnTests
{
    private static List<(string Text, double X, double Y)> Texts(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        var texts = new List<(string, double, double)>();
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.GlyphRun)
            {
                var b = list[i].RootBounds;
                texts.Add((list[i].GlyphRun.Text.ToString(), b.X + (b.Width / 2), b.Y + (b.Height / 2)));
            }
        }

        return texts;
    }

    private static InteractivePage Open(string attributes)
    {
        InteractivePage p = Ix.Page("<body style=margin:0><input id=d " + attributes + ">", 500, 500);
        p.OpenPicker(Ix.Id(p, "d"));
        return p;
    }

    private static void Click(InteractivePage p, double x, double y)
    {
        p.HandlePointer(Ix.Move(x, y, 1));
        p.HandlePointer(Ix.Down(x, y, 2));
        p.HandlePointer(Ix.Up(x, y, 3));
    }

    [Fact]
    public void ASecondsValueHasASecondsColumnThatPicks()
    {
        InteractivePage p = Open("type=time value=10:20:30");
        var second = Texts(p).Find(t => t.Text == "31" && t.Y > 40 && t.X > 90);
        Click(p, second.X, second.Y);
        Assert.Equal("10:20:31", p.GetValue(Ix.Id(p, "d")));
    }

    [Fact]
    public void AMillisecondStepListsTheHundreds()
    {
        InteractivePage p = Open("type=time step=0.001 value=10:20:30.500");
        var hundred = Texts(p).Find(t => t.Text == "600");
        Click(p, hundred.X, hundred.Y);
        Assert.Equal("10:20:30.6", p.GetValue(Ix.Id(p, "d")));
    }

    [Fact]
    public void AnArrowWithNothingInRangeBeyondItDoesNothing()
    {
        InteractivePage p = Open("type=date value=2027-03-10 min=2027-03-05 max=2027-04-20");
        var title = Texts(p).Find(t => t.Text.StartsWith("March", StringComparison.Ordinal));

        // The two arrows are the last 56 px of the title row; the popup is 218 px wide and starts at the left edge.
        Click(p, 176, title.Y);
        Assert.Contains(Texts(p), t => t.Text == "March 2027");
        Click(p, 204, title.Y);
        Assert.Contains(Texts(p), t => t.Text == "April 2027");
    }
}
