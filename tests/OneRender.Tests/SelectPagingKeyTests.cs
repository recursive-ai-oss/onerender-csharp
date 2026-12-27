using System.Linq;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

// Page keys on a select and Space on a checked radio button, as Chrome 156 does them.
public class SelectPagingKeyTests
{
    private static void Press(InteractivePage p, string key)
    {
        p.HandleKey(Ix.Key(key, true, KeyModifiers.None));
        p.HandleKey(Ix.Key(key, false, KeyModifiers.None));
    }

    private static InteractivePage Page(string control)
    {
        InteractivePage p = Ix.Page(control, 600, 600);
        p.Focus(Ix.Id(p, "x"));
        return p;
    }

    private static string Options(int count, int disabled = -1) =>
        string.Concat(Enumerable.Range(0, count).Select(i => (i == disabled ? "<option disabled>" : "<option>") + i));

    [Theory]
    [InlineData("<select id=x>", new[] { 4, 7, 7, 4 })]
    [InlineData("<select id=x size=3>", new[] { 1, 4, 6, 4 })]
    public void PageKeysMoveAPage(string select, int[] expected)
    {
        InteractivePage p = Page(select + Options(8, 3) + "</select>");
        string[] keys = ["PageDown", "PageDown", "PageDown", "PageUp"];
        for (int i = 0; i < keys.Length; i++)
        {
            Press(p, keys[i]);
            Assert.Equal(expected[i], p.GetSelectedIndex(Ix.Id(p, "x")));
        }
    }

    [Fact]
    public void PageKeysMoveInTheOpenList()
    {
        InteractivePage p = Page("<select id=x>" + Options(60) + "</select>");
        Press(p, " ");
        Press(p, "PageDown");
        Press(p, "PageDown");
        Press(p, "Enter");
        Assert.Equal(38, p.GetSelectedIndex(Ix.Id(p, "x")));
    }

    [Fact]
    public void SpaceOnACheckedRadioButtonDoesNotClickIt()
    {
        InteractivePage p = Page("<input type=radio id=x checked>");
        var log = new List<string>();
        Ix.Record(p, log, EventTarget.Of(p.Page.Document.DocumentElement), "", true, ["click", "input", "change"]);
        Press(p, " ");
        Assert.Empty(log);
    }
}
