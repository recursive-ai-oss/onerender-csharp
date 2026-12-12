using System.Linq;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>The requests a page makes of its host for a <c>select</c> and for date and time inputs, and the host's answers.</summary>
public class HostPickerRequestTests
{
    private sealed class Host : IFormHost
    {
        public bool Take { get; set; } = true;

        public List<SelectPickerRequest> Selects { get; } = [];

        public List<DateTimePickerRequest> Dates { get; } = [];

        public bool RequestSelect(SelectPickerRequest request)
        {
            Selects.Add(request);
            return Take;
        }

        public bool RequestDateTime(DateTimePickerRequest request)
        {
            Dates.Add(request);
            return Take;
        }
    }

    private const string Style = "position:absolute;left:10px;top:10px;width:160px;height:30px";

    private static void Click(InteractivePage p, double x, double y, KeyModifiers m = KeyModifiers.None)
    {
        if (m != KeyModifiers.None)
        {
            p.HandleKey(Ix.Key("Control", true, m));
        }

        p.HandlePointer(Ix.Move(x, y, 1));
        p.HandlePointer(Ix.Down(x, y, 2));
        p.HandlePointer(Ix.Up(x, y, 3));
    }

    private const string Groups = "<option>Free<optgroup label='Paid'><option value=pro selected>Pro<option disabled>Team</optgroup><optgroup label='Closed' disabled><option>Old</optgroup>";

    [Fact]
    public void AClickOnADropDownAsksTheHostWithLabelsGroupsAndDisabledOptions()
    {
        InteractivePage p = Ix.Page("<select id=s style='" + Style + "'>" + Groups + "</select>", 400, 300);
        var host = new Host();
        p.FormHost = host;
        Click(p, 20, 20);
        SelectPickerRequest r = Assert.Single(host.Selects);
        Assert.Equal(Ix.Id(p, "s"), r.Select);
        Assert.False(r.Multiple);
        Assert.Equal(["Free", "Pro", "Team", "Old"], r.Options.Select(o => o.Label).ToArray());
        Assert.Equal(["Free", "pro", "Team", "Old"], r.Options.Select(o => o.Value).ToArray());
        Assert.Equal([null, "Paid", "Paid", "Closed"], r.Options.Select(o => o.Group).ToArray());
        Assert.Equal([false, false, true, true], r.Options.Select(o => o.IsDisabled).ToArray());
        Assert.Equal(1, r.SelectedIndex);
        Assert.True(r.Options[1].IsSelected);
        Assert.Equal(10, r.Anchor.X);
        Assert.Equal(160, r.Anchor.Width);
        Assert.False(p.IsDropdownOpen(Ix.Id(p, "s")));
    }

    [Fact]
    public void TheHostsChoiceSelectsTheOptionAndFiresInputThenChange()
    {
        InteractivePage p = Ix.Page("<select id=s style='" + Style + "'>" + Groups + "</select>", 400, 300);
        p.FormHost = new Host();
        var log = new List<string>();
        Ix.Record(p, log, EventTarget.Of(Ix.Id(p, "s")), "s", false, "input", "change");
        Click(p, 20, 20);
        p.ChooseSelectOptions(Ix.Id(p, "s"), [0]);
        Assert.Equal(0, p.GetSelectedIndex(Ix.Id(p, "s")));
        Assert.Equal(2, log.Count);
        Assert.StartsWith("input", log[0]);
        Assert.StartsWith("change", log[1]);
        // A disabled option, and a second index for a single select, are ignored.
        p.ChooseSelectOptions(Ix.Id(p, "s"), [2]);
        Assert.Equal(0, p.GetSelectedIndex(Ix.Id(p, "s")));
        p.ChooseSelectOptions(Ix.Id(p, "s"), [1, 0]);
        Assert.Equal(1, p.GetSelectedIndex(Ix.Id(p, "s")));
    }

    [Fact]
    public void ADecliningHostLeavesTheEnginesListOpen()
    {
        InteractivePage p = Ix.Page("<select id=s style='" + Style + "'><option>a<option>b</select>", 400, 300);
        var host = new Host { Take = false };
        p.FormHost = host;
        Click(p, 20, 20);
        Assert.Single(host.Selects);
        Assert.True(p.IsDropdownOpen(Ix.Id(p, "s")));
    }

    [Fact]
    public void AMultipleSelectAsksOnAPlainClickAndTakesAnySetOfOptions()
    {
        InteractivePage p = Ix.Page("<select id=s multiple style='" + Style + ";height:80px'><option>a<option selected>b<option>c<option selected>d</select>", 400, 300);
        var host = new Host();
        p.FormHost = host;
        Click(p, 20, 20);
        SelectPickerRequest r = Assert.Single(host.Selects);
        Assert.True(r.Multiple);
        Assert.Equal([false, true, false, true], r.Options.Select(o => o.IsSelected).ToArray());
        Assert.Equal(1, r.SelectedIndex);
        p.ChooseSelectOptions(Ix.Id(p, "s"), [0, 2]);
        var on = new List<bool>();
        for (Node o = Ix.Id(p, "s").FirstChild; !o.IsNull; o = o.NextSibling)
        {
            on.Add(p.IsOptionSelected(o));
        }

        Assert.Equal([true, false, true, false], on);
    }

    [Theory]
    [InlineData("date", "2026-06-15", "2026-01-01", "2026-12-31", "7")]
    [InlineData("time", "13:45", "09:00", "17:00", "900")]
    [InlineData("datetime-local", "2026-06-15T13:45", "2026-01-01T00:00", "2026-12-31T23:59", "60")]
    [InlineData("month", "2026-06", "2026-01", "2026-12", "2")]
    [InlineData("week", "2026-W24", "2026-W01", "2026-W52", "1")]
    public void EveryDateAndTimeKindAsksTheHostWithItsLimits(string type, string value, string min, string max, string step)
    {
        InteractivePage p = Ix.Page("<input id=d type=" + type + " value='" + value + "' min='" + min + "' max='" + max + "' step='" + step + "' style='" + Style + "'>", 400, 300);
        var host = new Host();
        p.FormHost = host;
        p.OpenPicker(Ix.Id(p, "d"));
        DateTimePickerRequest r = Assert.Single(host.Dates);
        Assert.Equal(type, r.InputType);
        Assert.Equal(value, r.Value);
        Assert.Equal(min, r.Min);
        Assert.Equal(max, r.Max);
        Assert.Equal(step, r.Step);
        Assert.False(p.IsPickerOpen(Ix.Id(p, "d")));
        p.ChooseDateTime(Ix.Id(p, "d"), value);
    }
}
