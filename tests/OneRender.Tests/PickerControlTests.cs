using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Date and time fields, the color and file pickers, datalist suggestions and the number keys of an interactive page.</summary>
public class PickerControlTests
{
    private static List<string> Log(InteractivePage p, params string[] types)
    {
        var log = new List<string>();
        Ix.Record(p, log, EventTarget.Of(p.Page.Document.DocumentElement), "html", false, types);
        return log;
    }

    private static string Value(InteractivePage p, string id) => p.GetValue(Ix.Id(p, id));

    private static void Key(InteractivePage p, string key, KeyModifiers m = KeyModifiers.None)
    {
        p.HandleKey(Ix.Key(key, true, m));
        p.HandleKey(Ix.Key(key, false, m));
    }

    private static void Type(InteractivePage p, string text)
    {
        foreach (char c in text)
        {
            Key(p, c.ToString());
        }
    }

    private static void Click(InteractivePage p, double x, double y)
    {
        p.HandlePointer(Ix.Move(x, y, 1));
        p.HandlePointer(Ix.Down(x, y, 2));
        p.HandlePointer(Ix.Up(x, y, 3));
    }

    [Fact]
    public void AClickOnAColorInputFiresPointerEventsAndOpensTheChooser()
    {
        InteractivePage p = Ix.Page("<input type=color id=c style='display:block;margin:10px'>", 300, 100);
        List<string> log = Log(p, "pointerover", "pointerdown", "click");
        Assert.Equal("c", Ix.At(p, 35, 23) + "|" + Ix.At(p, 5, 5) + "|" + p.Layout.GetBoundingClientRect(Ix.Id(p, "c")));
        Click(p, 35, 23);
        Assert.Contains("click@html", log);
        Assert.True(p.IsPickerOpen(Ix.Id(p, "c")));
    }
}
