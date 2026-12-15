using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// What the host's answers to a picker and the host's reports about a control do to the page: a picked date or time keeps what it was given, a
/// picker holds the keyboard, a picked option is selected, and a custom error or a user interaction reaches <c>:invalid</c> and <c>:user-invalid</c>.
/// </summary>
public class HostFormParityTests
{
    private static List<string> Record(InteractivePage p, Node target, params string[] types)
    {
        var log = new List<string>();
        Ix.Record(p, log, EventTarget.Of(target), "t", false, types);
        return log;
    }

    [Theory]
    [InlineData("datetime-local", "2026-12-12T13:45:30.5", "2026-12-12T13:45:30.5")]
    [InlineData("datetime-local", "2026-12-12T13:45:30", "2026-12-12T13:45:30")]
    [InlineData("datetime-local", "2026-12-12T13:45", "2026-12-12T13:45")]
    [InlineData("time", "13:45:30", "13:45:30")]
    [InlineData("time", "13:45:30.25", "13:45:30.25")]
    public void APickedDateAndTimeKeepsItsSecondsAndFraction(string type, string picked, string expected)
    {
        InteractivePage p = Ix.Page($"<input id=i type={type}>");
        Node input = Ix.Id(p, "i");
        List<string> log = Record(p, input, "input", "change");
        p.ChooseDateTime(input, picked);
        Assert.Equal(expected, p.GetValue(input));
        Assert.Equal(["input@t*", "change@t*"], log);
    }

    [Fact]
    public void ADatePickedThatDiffersOnlyInItsSecondsStillFiresInputAndChange()
    {
        InteractivePage p = Ix.Page("<input id=i type=datetime-local value='2026-12-12T13:45'>");
        Node input = Ix.Id(p, "i");
        List<string> log = Record(p, input, "input", "change");
        p.ChooseDateTime(input, "2026-12-12T13:45:30.5");
        Assert.Equal("2026-12-12T13:45:30.5", p.GetValue(input));
        Assert.Equal(2, log.Count);
        log.Clear();
        p.ChooseDateTime(input, "2026-12-12T13:45:30.5");
        Assert.Empty(log);
        p.ChooseDateTime(input, "2026-12-12T13:45");
        Assert.Equal("2026-12-12T13:45", p.GetValue(input));
        Assert.Equal(2, log.Count);
    }

    [Fact]
    public void AnOpenPickerTakesTheKeyThatClosesItEvenWhenItsInputHasNoFocus()
    {
        InteractivePage p = Ix.Page("<input id=d type=date><button id=b>b</button>");
        Node date = Ix.Id(p, "d");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(p.Page.Document.DocumentElement), "keydown", e => log.Add("down"), new EventListenerOptions { Capture = true });
        p.Events.AddEventListener(EventTarget.Of(p.Page.Document.DocumentElement), "keyup", e => log.Add("up"), new EventListenerOptions { Capture = true });
        p.OpenPicker(date);
        Assert.True(p.IsPickerOpen(date));
        p.HandleKey(Ix.Key("Escape", true));
        Assert.False(p.IsPickerOpen(date));
        p.HandleKey(Ix.Key("Escape", false));
        // The press went to the popup; the page hears only the release, which comes after the popup has closed.
        Assert.Equal(["up"], log);
    }

    private const string Selects = "<select id=m multiple size=4><option>a<option disabled>b<option>c<option>d</select><select id=s><option>x<option>y<option disabled>z<option>w</select>";

    [Fact]
    public void ADropDownReportsItsFirstOptionSelectedWhileNoneIsMarked()
    {
        InteractivePage p = Ix.Page(Selects);
        Node s = Ix.Id(p, "s");
        Assert.Equal([true, false, false, false], Options(p, s));
        Assert.Equal([false, false, false, false], Options(p, Ix.Id(p, "m")));
    }

    [Fact]
    public void ChosenOptionsAreSelectedAndInputThenChangeFire()
    {
        InteractivePage p = Ix.Page(Selects);
        Node m = Ix.Id(p, "m"), s = Ix.Id(p, "s");
        List<string> log = Record(p, m, "input", "change");
        p.ChooseSelectOptions(m, [0, 2]);
        Assert.Equal([true, false, true, false], Options(p, m));
        Assert.Equal(2, log.Count);
        p.ChooseSelectOptions(m, [0, 2]);
        Assert.Equal(2, log.Count);
        p.ChooseSelectOptions(m, [2, 3]);
        Assert.Equal([false, false, true, true], Options(p, m));
        p.ChooseSelectOptions(s, [3, 1]);
        Assert.Equal([false, false, false, true], Options(p, s));
        p.ChooseSelectOptions(s, [1]);
        Assert.Equal([false, true, false, false], Options(p, s));
    }

    private static bool[] Options(InteractivePage p, Node select)
    {
        var list = new List<bool>();
        foreach (Node c in select.Children)
        {
            if (c.LocalName == "option")
            {
                list.Add(p.IsOptionSelected(c));
            }
        }

        return [.. list];
    }

    private const string Style = "input{display:block;margin:0;width:50px;height:20px}input:invalid{margin-left:40px}form:invalid{padding-top:9px}input:user-invalid{margin-left:80px}input:user-valid{margin-left:20px}";

    private static double Left(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id)).X;

    private static double Top(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id)).Y;

    [Fact]
    public void ACustomErrorMakesAControlAndItsFormInvalid()
    {
        InteractivePage p = Ix.Page("<form id=f><input id=a><input id=b value=ok></form>", extraStyle: Style);
        Assert.Equal(0, Left(p, "b"));
        Assert.Equal(0, Top(p, "a"));
        p.SetCustomValidity(Ix.Id(p, "b"), "taken");
        InputOutcome shown = p.Flush();
        Assert.Equal(40, Left(p, "b"));
        Assert.Equal(9, Top(p, "a"));
        Assert.NotEqual(InputOutcome.None, shown);
        p.SetCustomValidity(Ix.Id(p, "b"), "");
        p.Flush();
        Assert.Equal(0, Left(p, "b"));
        Assert.Equal(0, Top(p, "a"));
    }

    [Fact]
    public void ACustomErrorDoesNotOverrideAValidityTheHostReported()
    {
        InteractivePage p = Ix.Page("<input id=b value=ok>", extraStyle: Style);
        Node b = Ix.Id(p, "b");
        p.SetValidity(b, true);
        p.SetCustomValidity(b, "taken");
        p.SetCustomValidity(b, "");
        p.Flush();
        Assert.Equal(0, Left(p, "b"));
        Assert.True(p.GetValidity(b).Valid);
    }

    [Fact]
    public void UserInteractionMakesAnInvalidControlUserInvalid()
    {
        InteractivePage p = Ix.Page("<input id=a required><input id=c value=ok>", extraStyle: Style.Replace("input:invalid{margin-left:40px}", string.Empty, StringComparison.Ordinal));
        Assert.Equal(0, Left(p, "a"));
        Assert.Equal(0, Left(p, "c"));
        p.SetUserInteracted(Ix.Id(p, "a"), true);
        p.SetUserInteracted(Ix.Id(p, "c"), true);
        p.Flush();
        Assert.Equal(80, Left(p, "a"));
        Assert.Equal(20, Left(p, "c"));
    }

    [Fact]
    public void IsUserInvalidAndIsUserValidFollowTheInteractionAndTheValidity()
    {
        InteractivePage p = Ix.Page("<input id=a required><input id=c value=ok><input id=d disabled required><div id=n></div>", extraStyle: Style);
        Node a = Ix.Id(p, "a"), c = Ix.Id(p, "c"), d = Ix.Id(p, "d");
        Assert.False(p.IsUserInvalid(a) || p.IsUserValid(a) || p.IsUserValid(c));
        p.SetUserInteracted(a, true);
        p.SetUserInteracted(c, true);
        p.SetUserInteracted(d, true);
        p.SetUserInteracted(Ix.Id(p, "n"), true);
        Assert.True(p.IsUserInvalid(a));
        Assert.False(p.IsUserValid(a));
        Assert.True(p.IsUserValid(c));
        Assert.False(p.IsUserInvalid(c));
        Assert.False(p.IsUserInvalid(d) || p.IsUserValid(d)); // barred from validation
        Assert.False(p.IsUserInvalid(Ix.Id(p, "n")) || p.IsUserValid(Ix.Id(p, "n")));
        p.SetValidity(c, false); // the host's report replaces the page's own check
        Assert.True(p.IsUserInvalid(c));
        p.SetUserInteracted(a, null);
        Assert.False(p.IsUserInvalid(a));
        Assert.False(p.IsUserInvalid(default));
    }

    [Fact]
    public void ADateOrTimeInputIsSetInTheMonospaceFaceUnlessTheAuthorSaysOtherwise()
    {
        static double Width(string style, string type)
        {
            string html = $"<!doctype html><body style='margin:0'><input id=i type={type} style='{style}'>";
            InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
            return p.Layout.GetBoundingClientRect(Ix.Id(p, "i")).Width;
        }

        foreach (string type in new[] { "date", "time", "month", "week", "datetime-local" })
        {
            Assert.Equal(Width("font-family:monospace", type), Width(string.Empty, type));
            Assert.NotEqual(Width("font-family:Arial", type), Width(string.Empty, type));
        }
    }

    // Chrome 156 with the Liberation fonts, no author font: the fields of these inputs are set in the monospace face, 13.33 px.
    [Theory]
    [InlineData("date", 124.328)]
    [InlineData("time", 99)]
    [InlineData("month", 154.328)]
    [InlineData("week", 146.328)]
    [InlineData("datetime-local", 206.328)]
    public void ADefaultDateOrTimeInputIsAsWideAsChromes(string type, double chrome)
    {
        string html = $"<!doctype html><body style='margin:0'><input id=i type={type} style='position:absolute;box-sizing:border-box;margin:0'>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        double width = p.Layout.GetBoundingClientRect(Ix.Id(p, "i")).Width;
        Assert.True(Math.Abs(width - chrome) <= 0.5, $"{type}: {width:0.000} against Chrome's {chrome}");
    }

    [Fact]
    public void ANarrowNoBreakSpaceInAFontWithoutOneIsHalfItsSpace()
    {
        // Liberation Mono has a space and no U+202F; Chrome sets the character as half the space, not in another font.
        string html = "<!doctype html><body style='margin:0;font:16px \"Liberation Mono\"'><span id=n style='position:absolute;white-space:pre'>\u202F</span><span id=s style='position:absolute;white-space:pre'> </span>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        double narrow = p.Layout.GetBoundingClientRect(Ix.Id(p, "n")).Width, space = p.Layout.GetBoundingClientRect(Ix.Id(p, "s")).Width;
        Assert.True(Math.Abs((space / 2) - narrow) < 0.05, $"narrow {narrow}, space {space}");
    }
}
