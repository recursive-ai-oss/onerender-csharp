using OneRender.Image;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Keyboard use of <c>input type=range</c> (HTML §4.10.5.1.13).</summary>
public sealed class RangeKeyboardTests
{
    private static Node In(Node root, string id)
    {
        foreach (Node d in root.Descendants)
        {
            if (d.IsElement && d.GetAttribute("id") == id)
            {
                return d;
            }
        }

        return default;
    }

    private static List<string> Log(InteractivePage p, Node n)
    {
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(n), "input", _ => log.Add("input"));
        p.Events.AddEventListener(EventTarget.Of(n), "change", _ => log.Add("change"));
        return log;
    }

    [Fact]
    public void ArrowsStepAndFireInputThenChange()
    {
        InteractivePage p = Ix.Page("<input id=r type=range min=0 max=100 step=1 value=30>");
        Node r = Ix.Id(p, "r");
        List<string> log = Log(p, r);
        p.Focus(r);
        p.HandleKey(Ix.Key("ArrowRight"));
        Assert.Equal(31, p.GetRangeValue(r));
        Assert.Equal(["input", "change"], log);
        p.HandleKey(Ix.Key("ArrowUp"));
        Assert.Equal(32, p.GetRangeValue(r));
        p.HandleKey(Ix.Key("ArrowLeft"));
        p.HandleKey(Ix.Key("ArrowDown"));
        Assert.Equal(30, p.GetRangeValue(r));
        p.HandleKey(Ix.Key("End"));
        Assert.Equal(100, p.GetRangeValue(r));
        log.Clear();
        p.HandleKey(Ix.Key("ArrowRight"));
        Assert.Empty(log);
    }

    [Fact]
    public void StepsFollowTheStepAttributeAndPagesMoveByATenthOfTheRange()
    {
        InteractivePage p = Ix.Page("<input id=r type=range min=10 max=60 step=5 value=20>");
        Node r = Ix.Id(p, "r");
        p.Focus(r);
        p.HandleKey(Ix.Key("ArrowRight"));
        Assert.Equal(25, p.GetRangeValue(r));
        p.HandleKey(Ix.Key("PageUp"));
        Assert.Equal(30, p.GetRangeValue(r));
        p.HandleKey(Ix.Key("PageDown"));
        p.HandleKey(Ix.Key("PageDown"));
        Assert.Equal(20, p.GetRangeValue(r));
        p.HandleKey(Ix.Key("Home"));
        Assert.Equal(10, p.GetRangeValue(r));
    }

    [Fact]
    public void ACanceledKeydownAndADisabledRangeDoNothing()
    {
        InteractivePage p = Ix.Page("<input id=r type=range value=30><input id=d type=range value=30 disabled>");
        Node r = Ix.Id(p, "r");
        p.Events.AddEventListener(EventTarget.Of(r), "keydown", e => e.PreventDefault());
        p.Focus(r);
        p.HandleKey(Ix.Key("ArrowRight"));
        Assert.Equal(30, p.GetRangeValue(r));
        Node d = Ix.Id(p, "d");
        p.Focus(d);
        p.HandleKey(Ix.Key("ArrowRight"));
        Assert.Equal(30, p.GetRangeValue(d));
    }

    [Fact]
    public void ARangeInAShadowRootFollowsTheKeyboardToo()
    {
        InteractivePage p = Ix.Page("<div id=host><template shadowrootmode=open><input id=r type=range min=0 max=100 step=1 value=30></template></div>");
        Node r = In(Ix.Id(p, "host").ShadowRoot, "r");
        List<string> log = Log(p, r);
        p.Focus(r);
        p.HandleKey(Ix.Key("ArrowRight"));
        Assert.Equal(31, p.GetRangeValue(r));
        Assert.Equal(["input", "change"], log);
    }

    [Fact]
    public void ARangeOfAMutablePageFollowsTheKeyboardAndTheDocumentSeesTheValue()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><body><input id=r type=range min=0 max=100 step=1 value=30></body></html>");
        InteractivePage p = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        Node r = p.Page.Document.GetElementById("r");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(r), "input", _ => log.Add("input"));
        p.Events.AddEventListener(EventTarget.Of(r), "change", _ => log.Add("change"));
        p.Focus(r);
        p.HandleKey(Ix.Key("ArrowRight"));
        Assert.Equal(31, p.GetRangeValue(r));
        Assert.Equal(["input", "change"], log);
    }

    [Fact]
    public void KeysWorkAfterAClickOnTheRangeAndAfterAListenerRewritesTheValueAttribute()
    {
        // A component library keeps its own state in step with the control: its input listener writes the value back to the attribute.
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0}</style></head><body><input id=r type=range min=0 max=100 step=1 value=30 style='width:200px;margin:0'></body></html>");
        InteractivePage p = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        Node r = p.Page.Document.GetElementById("r");
        MutableNode m = p.MutableNodeOf(r);
        p.Events.AddEventListener(EventTarget.Of(r), "input", _ => m.SetAttribute("value", p.GetRangeValue(r).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Layout.Rect box = p.Layout.GetBoundingClientRect(r);
        p.HandlePointer(Ix.Down(box.X + box.Width / 2, box.Y + 8, 1));
        p.HandlePointer(Ix.Up(box.X + box.Width / 2, box.Y + 8, 2));
        double afterClick = p.GetRangeValue(r);
        Assert.True(afterClick is > 40 and < 60, afterClick.ToString());
        for (int i = 0; i < 5; i++)
        {
            p.HandleKey(Ix.Key("ArrowRight"));
        }

        Assert.Equal(afterClick + 5, p.GetRangeValue(r));
    }

    // Chrome 156-style arrow directions, probed in headless Chrome: ltr (+ right, + up), rtl (- right, + up), vertical (+ right, - up),
    // vertical rtl (+ right, + up). The expected values are the results of Right, Left, Up, Down from 30.
    [Theory]
    [InlineData("", 31, 29, 31, 29)]
    [InlineData("direction:rtl", 29, 31, 31, 29)]
    [InlineData("writing-mode:vertical-lr", 31, 29, 29, 31)]
    [InlineData("writing-mode:vertical-rl", 31, 29, 29, 31)]
    [InlineData("writing-mode:vertical-lr;direction:rtl", 31, 29, 31, 29)]
    public void ArrowsFollowDirectionAndWritingMode(string style, double right, double left, double up, double down)
    {
        InteractivePage p = Ix.Page("<input id=r type=range min=0 max=100 value=30 style='" + style + "'>");
        Node r = Ix.Id(p, "r");
        p.Focus(r);
        foreach ((string key, double want) in new[] { ("ArrowRight", right), ("ArrowLeft", left), ("ArrowUp", up), ("ArrowDown", down) })
        {
            p.SetRangeValue(r, 30);
            p.HandleKey(Ix.Key(key));
            Assert.Equal(want, p.GetRangeValue(r));
        }
    }
}
