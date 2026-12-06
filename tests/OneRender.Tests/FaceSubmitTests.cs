using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using OneRender.Image;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;
using Xunit;

namespace OneRender.Tests;

/// <summary>Interactive validation includes form-associated custom elements; keyboard activation clicks are not pointer clicks.</summary>
public class FaceSubmitTests
{
    private const string Doc = "<!DOCTYPE html><html><head><style>html,body{margin:0}button,input,x-f{display:block;height:20px;width:100px}</style></head><body>";

    private static InteractivePage Make(string body, bool faceValid, out MutableNode face)
    {
        MutableDocument doc = MutableDocument.Parse(Doc + body + "</body></html>");
        InteractivePage p = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        face = p.MutableNodeOf(Ix.Id(p, "face"));
        doc.SetFormState(face, FormStateKind.Valid, faceValid);
        return p;
    }

    private static void Click(InteractivePage p, string id)
    {
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, id));
        p.HandlePointer(Ix.Move(r.X + 2, r.Y + 2, 1));
        p.HandlePointer(Ix.Down(r.X + 2, r.Y + 2, 2));
        p.HandlePointer(Ix.Up(r.X + 2, r.Y + 2, 3));
    }

    private static List<string> Watch(InteractivePage p, params string[] ids)
    {
        var log = new List<string>();
        p.Events.AddEventListener(p.DocumentTarget, "submit", e => log.Add("submit"), new EventListenerOptions { Capture = true });
        foreach (string id in ids)
        {
            string i = id;
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, i)), "invalid", e => log.Add("invalid:" + i));
        }

        return log;
    }

    [Fact]
    public void AnInvalidFaceBlocksSubmitAndTakesFocus()
    {
        InteractivePage p = Make("<form id=f><x-f id=face tabindex=0></x-f><button id=s>Go</button></form>", false, out _);
        List<string> log = Watch(p, "face");
        Click(p, "s");
        Assert.Equal(["invalid:face"], log);
        Assert.Equal("face", p.FocusedElement.GetAttribute("id"));
    }

    [Fact]
    public void AFaceAndAnInputAreBothToldInTreeOrder()
    {
        InteractivePage p = Make("<form id=f><x-f id=face tabindex=0></x-f><input id=req required><button id=s>Go</button></form>", false, out _);
        List<string> log = Watch(p, "face", "req");
        Click(p, "s");
        Assert.Equal(["invalid:face", "invalid:req"], log);
        Assert.Equal("face", p.FocusedElement.GetAttribute("id"));
    }

    [Fact]
    public void AValidFaceSubmits()
    {
        InteractivePage p = Make("<form id=f><x-f id=face tabindex=0></x-f><button id=s>Go</button></form>", true, out _);
        List<string> log = Watch(p, "face");
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "f")), "submit", e => e.PreventDefault());
        Click(p, "s");
        Assert.Equal(["submit"], log);
    }

    [Fact]
    public void KeyboardActivationClicksAreNotPointerClicks()
    {
        InteractivePage p = Ix.Page("<button id=b>Go</button>");
        var seen = new List<PointerEvent>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "b")), "click", e => seen.Add((PointerEvent)e));
        var info = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "b")), "click", e =>
        {
            var pe = (PointerEvent)e;
            info.Add($"{pe.PointerId}|{pe.PointerType}|{pe.IsTrusted}");
        });
        p.Focus(Ix.Id(p, "b"));
        p.HandleKey(Ix.Key("Enter"));
        p.HandleKey(Ix.Key(" "));
        p.HandleKey(Ix.Key(" ", down: false));
        Assert.Equal(["-1||True", "-1||True"], info);

        info.Clear();
        Click(p, "b");
        Assert.Single(info);
        Assert.StartsWith("1|mouse|True", info[0]);
    }
}
