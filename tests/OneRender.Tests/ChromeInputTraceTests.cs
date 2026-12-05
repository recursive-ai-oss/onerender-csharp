using System.Text;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Replays a click, double click, right click, wheel and typing trace and compares every event's type, target, phase, trust, flags, detail,
/// buttons, screen position, related target and key fields with what Chrome 156 reported for the same steps (headless, driven over the
/// DevTools protocol, screen origin (10, 210)). Fields a host supplies (pressure, pointer size) and the legacy fields no listener reads
/// here (offsetX, movement) are left out.
/// </summary>
public class ChromeInputTraceTests
{
    private const string Page =
        "<div id=box tabindex=-1 style='position:absolute;left:20px;top:20px;width:200px;height:80px;background:#dde'></div>" +
        "<input id=inp style='position:absolute;left:20px;top:120px;width:160px;height:24px'>" +
        "<button id=btn style='position:absolute;left:20px;top:170px;width:100px;height:30px'>go</button>";

    private static string Name(EventTarget t)
    {
        if (t.IsNull)
        {
            return "-";
        }

        if (t.IsDocument)
        {
            return "#document";
        }

        string id = t.Node.GetAttribute("id") ?? string.Empty;
        return t.Node.LocalName + (id.Length > 0 ? "#" + id : string.Empty);
    }

    private static string Line(DomEvent e)
    {
        var sb = new StringBuilder();
        sb.Append(e.Type).Append(' ').Append(Name(e.Target)).Append(" p").Append((int)e.Phase).Append(" t").Append(e.IsTrusted ? 1 : 0)
            .Append(" b").Append(e.Bubbles ? 1 : 0).Append(" c").Append(e.Cancelable ? 1 : 0).Append(" m").Append(e.Composed ? 1 : 0);
        string cls = e switch { PointerEvent => "PointerEvent", WheelEvent => "WheelEvent", MouseEvent => "MouseEvent", KeyboardEvent => "KeyboardEvent", FocusEvent => "FocusEvent", _ => string.Empty };
        if (cls.Length > 0)
        {
            sb.Append(' ').Append(cls);
        }

        if (e is MouseEvent m)
        {
            sb.Append(" d").Append(m.Detail).Append(" s").Append(m.ScreenX).Append(',').Append(m.ScreenY);
            if (e.Type is "pointerdown" or "pointerup" or "mousedown" or "mouseup" or "click" or "auxclick" or "contextmenu" or "dblclick")
            {
                sb.Append(" btn").Append(m.Button);
            }

            sb.Append(" btns").Append((int)m.Buttons).Append(" mods").Append(Mods(m.CtrlKey, m.ShiftKey, m.AltKey, m.MetaKey));
            if (e is not WheelEvent)
            {
                sb.Append(" rel=").Append(Name(m.RelatedTarget));
            }
        }
        else if (e is FocusEvent f)
        {
            sb.Append(" d").Append(f.Detail).Append(" rel=").Append(Name(f.RelatedTarget));
        }
        else if (e is KeyboardEvent k)
        {
            sb.Append(" key=").Append(k.Key).Append(" kc").Append(k.KeyCode).Append(" cc").Append(k.CharCode).Append(" mods").Append(Mods(k.CtrlKey, k.ShiftKey, k.AltKey, k.MetaKey));
        }

        return sb.ToString();
    }

    private static string Mods(bool ctrl, bool shift, bool alt, bool meta) => string.Concat(ctrl ? '1' : '0', shift ? '1' : '0', alt ? '1' : '0', meta ? '1' : '0');

    [Fact]
    public void TheEngineFiresWhatChromeFiresForTheTrace()
    {
        InteractivePage p = Ix.Page(Page, 400, 260);
        p.ScreenOffsetX = 10;
        p.ScreenOffsetY = 210;
        var log = new List<string>();
        foreach (string t in new[]
        {
            "pointerover", "pointerenter", "pointerdown", "pointermove", "pointerup", "pointerout", "pointerleave",
            "mouseover", "mouseenter", "mousedown", "mousemove", "mouseup", "mouseout", "mouseleave", "click", "dblclick", "auxclick", "contextmenu", "wheel",
            "keydown", "keypress", "keyup", "beforeinput", "input", "change", "focus", "blur", "focusin", "focusout", "select",
        })
        {
            p.Events.AddEventListener(p.DocumentTarget, t, e => log.Add(Line(e)), new EventListenerOptions { Capture = true, Passive = true });
        }

        long time = 0;
        void Click(double x, double y, int count = 0)
        {
            p.HandlePointer(Ix.Move(x, y, ++time));
            p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = x, Y = y, Time = ++time, Button = 0, Buttons = MouseButtons.Primary, ClickCount = count });
            p.HandlePointer(Ix.Up(x, y, ++time));
        }

        void Key(string key, string code, bool down, KeyModifiers mods = KeyModifiers.None) =>
            p.HandleKey(new KeyInput { Key = key, Code = code, Down = down, Modifiers = mods, Time = ++time });

        Click(70, 185);
        Click(120, 60, 2);
        p.HandlePointer(Ix.Move(120, 60, ++time));
        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = 120, Y = 60, Time = ++time, Button = 2, Buttons = MouseButtons.Secondary });
        p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = 120, Y = 60, Time = ++time, Button = 2, Buttons = MouseButtons.None });
        p.HandleWheel(new WheelInput { X = 120, Y = 60, DeltaY = 100, Time = ++time });
        Click(104, 135);
        Key("a", "KeyA", true);
        Key("a", "KeyA", false);
        Key("b", "KeyB", true);
        Key("b", "KeyB", false);
        Key("Backspace", "Backspace", true);
        Key("Backspace", "Backspace", false);
        Key("A", "KeyA", true, KeyModifiers.Shift);
        Key("A", "KeyA", false, KeyModifiers.Shift);
        Key("Tab", "Tab", true);
        Key("Tab", "Tab", false);

        string[] expected = Expected.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(expected.Length, log.Count);
        for (int i = 0; i < expected.Length; i++)
        {
            Assert.True(expected[i] == log[i], "line " + i + "\n  chrome: " + expected[i] + "\n  ours:   " + log[i]);
        }
    }

    // One line per event, as Line formats them; the Chrome 156 capture of the same steps.
    private const string Expected = """
pointerover button#btn p1 t1 b1 c1 m1 PointerEvent d0 s80,395 btns0 mods0000 rel=-
pointerenter #document p2 t1 b0 c0 m0 PointerEvent d0 s80,395 btns0 mods0000 rel=-
pointerenter html p1 t1 b0 c0 m0 PointerEvent d0 s80,395 btns0 mods0000 rel=-
pointerenter body p1 t1 b0 c0 m0 PointerEvent d0 s80,395 btns0 mods0000 rel=-
pointerenter button#btn p1 t1 b0 c0 m0 PointerEvent d0 s80,395 btns0 mods0000 rel=-
mouseover button#btn p1 t1 b1 c1 m1 MouseEvent d0 s80,395 btns0 mods0000 rel=-
mouseenter #document p2 t1 b0 c0 m0 MouseEvent d0 s80,395 btns0 mods0000 rel=-
mouseenter html p1 t1 b0 c0 m0 MouseEvent d0 s80,395 btns0 mods0000 rel=-
mouseenter body p1 t1 b0 c0 m0 MouseEvent d0 s80,395 btns0 mods0000 rel=-
mouseenter button#btn p1 t1 b0 c0 m0 MouseEvent d0 s80,395 btns0 mods0000 rel=-
pointermove button#btn p1 t1 b1 c1 m1 PointerEvent d0 s80,395 btns0 mods0000 rel=-
mousemove button#btn p1 t1 b1 c1 m1 MouseEvent d0 s80,395 btns0 mods0000 rel=-
pointerdown button#btn p1 t1 b1 c1 m1 PointerEvent d0 s80,395 btn0 btns1 mods0000 rel=-
mousedown button#btn p1 t1 b1 c1 m1 MouseEvent d1 s80,395 btn0 btns1 mods0000 rel=-
focus button#btn p1 t1 b0 c0 m1 FocusEvent d0 rel=-
focusin button#btn p1 t1 b1 c0 m1 FocusEvent d0 rel=-
pointerup button#btn p1 t1 b1 c1 m1 PointerEvent d0 s80,395 btn0 btns0 mods0000 rel=-
mouseup button#btn p1 t1 b1 c1 m1 MouseEvent d1 s80,395 btn0 btns0 mods0000 rel=-
click button#btn p1 t1 b1 c1 m1 PointerEvent d1 s80,395 btn0 btns0 mods0000 rel=-
pointerout button#btn p1 t1 b1 c1 m1 PointerEvent d0 s130,270 btns0 mods0000 rel=div#box
pointerleave button#btn p1 t1 b0 c0 m0 PointerEvent d0 s130,270 btns0 mods0000 rel=div#box
pointerover div#box p1 t1 b1 c1 m1 PointerEvent d0 s130,270 btns0 mods0000 rel=button#btn
pointerenter div#box p1 t1 b0 c0 m0 PointerEvent d0 s130,270 btns0 mods0000 rel=button#btn
mouseout button#btn p1 t1 b1 c1 m1 MouseEvent d0 s130,270 btns0 mods0000 rel=div#box
mouseleave button#btn p1 t1 b0 c0 m0 MouseEvent d0 s130,270 btns0 mods0000 rel=div#box
mouseover div#box p1 t1 b1 c1 m1 MouseEvent d0 s130,270 btns0 mods0000 rel=button#btn
mouseenter div#box p1 t1 b0 c0 m0 MouseEvent d0 s130,270 btns0 mods0000 rel=button#btn
pointermove div#box p1 t1 b1 c1 m1 PointerEvent d0 s130,270 btns0 mods0000 rel=-
mousemove div#box p1 t1 b1 c1 m1 MouseEvent d0 s130,270 btns0 mods0000 rel=-
pointerdown div#box p1 t1 b1 c1 m1 PointerEvent d0 s130,270 btn0 btns1 mods0000 rel=-
mousedown div#box p1 t1 b1 c1 m1 MouseEvent d2 s130,270 btn0 btns1 mods0000 rel=-
blur button#btn p1 t1 b0 c0 m1 FocusEvent d0 rel=div#box
focusout button#btn p1 t1 b1 c0 m1 FocusEvent d0 rel=div#box
focus div#box p1 t1 b0 c0 m1 FocusEvent d0 rel=button#btn
focusin div#box p1 t1 b1 c0 m1 FocusEvent d0 rel=button#btn
pointerup div#box p1 t1 b1 c1 m1 PointerEvent d0 s130,270 btn0 btns0 mods0000 rel=-
mouseup div#box p1 t1 b1 c1 m1 MouseEvent d2 s130,270 btn0 btns0 mods0000 rel=-
click div#box p1 t1 b1 c1 m1 PointerEvent d2 s130,270 btn0 btns0 mods0000 rel=-
dblclick div#box p1 t1 b1 c1 m1 MouseEvent d2 s130,270 btn0 btns0 mods0000 rel=-
pointermove div#box p1 t1 b1 c1 m1 PointerEvent d0 s130,270 btns0 mods0000 rel=-
mousemove div#box p1 t1 b1 c1 m1 MouseEvent d0 s130,270 btns0 mods0000 rel=-
pointerdown div#box p1 t1 b1 c1 m1 PointerEvent d0 s130,270 btn2 btns2 mods0000 rel=-
mousedown div#box p1 t1 b1 c1 m1 MouseEvent d1 s130,270 btn2 btns2 mods0000 rel=-
contextmenu div#box p1 t1 b1 c1 m1 PointerEvent d0 s130,270 btn2 btns2 mods0000 rel=-
pointerup div#box p1 t1 b1 c1 m1 PointerEvent d0 s130,270 btn2 btns0 mods0000 rel=-
mouseup div#box p1 t1 b1 c1 m1 MouseEvent d1 s130,270 btn2 btns0 mods0000 rel=-
auxclick div#box p1 t1 b1 c1 m1 PointerEvent d1 s130,270 btn2 btns0 mods0000 rel=-
wheel div#box p1 t1 b1 c1 m1 WheelEvent d0 s130,270 btns0 mods0000
pointerout div#box p1 t1 b1 c1 m1 PointerEvent d0 s114,345 btns0 mods0000 rel=input#inp
pointerleave div#box p1 t1 b0 c0 m0 PointerEvent d0 s114,345 btns0 mods0000 rel=input#inp
pointerover input#inp p1 t1 b1 c1 m1 PointerEvent d0 s114,345 btns0 mods0000 rel=div#box
pointerenter input#inp p1 t1 b0 c0 m0 PointerEvent d0 s114,345 btns0 mods0000 rel=div#box
mouseout div#box p1 t1 b1 c1 m1 MouseEvent d0 s114,345 btns0 mods0000 rel=input#inp
mouseleave div#box p1 t1 b0 c0 m0 MouseEvent d0 s114,345 btns0 mods0000 rel=input#inp
mouseover input#inp p1 t1 b1 c1 m1 MouseEvent d0 s114,345 btns0 mods0000 rel=div#box
mouseenter input#inp p1 t1 b0 c0 m0 MouseEvent d0 s114,345 btns0 mods0000 rel=div#box
pointermove input#inp p1 t1 b1 c1 m1 PointerEvent d0 s114,345 btns0 mods0000 rel=-
mousemove input#inp p1 t1 b1 c1 m1 MouseEvent d0 s114,345 btns0 mods0000 rel=-
pointerdown input#inp p1 t1 b1 c1 m1 PointerEvent d0 s114,345 btn0 btns1 mods0000 rel=-
mousedown input#inp p1 t1 b1 c1 m1 MouseEvent d1 s114,345 btn0 btns1 mods0000 rel=-
blur div#box p1 t1 b0 c0 m1 FocusEvent d0 rel=input#inp
focusout div#box p1 t1 b1 c0 m1 FocusEvent d0 rel=input#inp
focus input#inp p1 t1 b0 c0 m1 FocusEvent d0 rel=div#box
focusin input#inp p1 t1 b1 c0 m1 FocusEvent d0 rel=div#box
pointerup input#inp p1 t1 b1 c1 m1 PointerEvent d0 s114,345 btn0 btns0 mods0000 rel=-
mouseup input#inp p1 t1 b1 c1 m1 MouseEvent d1 s114,345 btn0 btns0 mods0000 rel=-
click input#inp p1 t1 b1 c1 m1 PointerEvent d1 s114,345 btn0 btns0 mods0000 rel=-
keydown input#inp p1 t1 b1 c1 m1 KeyboardEvent key=a kc65 cc0 mods0000
keypress input#inp p1 t1 b1 c1 m1 KeyboardEvent key=a kc97 cc97 mods0000
beforeinput input#inp p1 t1 b1 c1 m1
input input#inp p1 t1 b1 c0 m1
keyup input#inp p1 t1 b1 c1 m1 KeyboardEvent key=a kc65 cc0 mods0000
keydown input#inp p1 t1 b1 c1 m1 KeyboardEvent key=b kc66 cc0 mods0000
keypress input#inp p1 t1 b1 c1 m1 KeyboardEvent key=b kc98 cc98 mods0000
beforeinput input#inp p1 t1 b1 c1 m1
input input#inp p1 t1 b1 c0 m1
keyup input#inp p1 t1 b1 c1 m1 KeyboardEvent key=b kc66 cc0 mods0000
keydown input#inp p1 t1 b1 c1 m1 KeyboardEvent key=Backspace kc8 cc0 mods0000
beforeinput input#inp p1 t1 b1 c1 m1
input input#inp p1 t1 b1 c0 m1
keyup input#inp p1 t1 b1 c1 m1 KeyboardEvent key=Backspace kc8 cc0 mods0000
keydown input#inp p1 t1 b1 c1 m1 KeyboardEvent key=A kc65 cc0 mods0100
keypress input#inp p1 t1 b1 c1 m1 KeyboardEvent key=A kc65 cc65 mods0100
beforeinput input#inp p1 t1 b1 c1 m1
input input#inp p1 t1 b1 c0 m1
keyup input#inp p1 t1 b1 c1 m1 KeyboardEvent key=A kc65 cc0 mods0100
keydown input#inp p1 t1 b1 c1 m1 KeyboardEvent key=Tab kc9 cc0 mods0000
change input#inp p1 t1 b1 c0 m0
blur input#inp p1 t1 b0 c0 m1 FocusEvent d0 rel=button#btn
focusout input#inp p1 t1 b1 c0 m1 FocusEvent d0 rel=button#btn
focus button#btn p1 t1 b0 c0 m1 FocusEvent d0 rel=input#inp
focusin button#btn p1 t1 b1 c0 m1 FocusEvent d0 rel=input#inp
keyup button#btn p1 t1 b1 c1 m1 KeyboardEvent key=Tab kc9 cc0 mods0000
""";
}
