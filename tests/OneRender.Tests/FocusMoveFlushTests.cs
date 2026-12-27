using OneRender.Interaction;
using OneRender.Image;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A listener of the field losing focus may edit the page and ask for layout. The document designates no element at that moment (HTML, focus
/// update steps), which is not the removal of the field about to take focus: it keeps focus and takes typing.
/// </summary>
public class FocusMoveFlushTests
{
    public static TheoryData<string, string, bool, string> Cases()
    {
        var data = new TheoryData<string, string, bool, string>();
        foreach (string how in new[] { "click", "doubleclick", "touch", "tab", "script" })
        {
            foreach (string field in new[] { "input", "textarea", "editable" })
            {
                foreach (bool shadow in new[] { false, true })
                {
                    data.Add(how, field, shadow, shadow ? "focusout" : "blur");
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void TheNewFieldKeepsFocusWhenTheOldOnesListenerAsksForLayout(string how, string field, bool shadow, string type)
    {
        string control = field switch
        {
            "input" => "<input id=f value=ab style='" + Box + "'>",
            "textarea" => "<textarea id=f style='" + Box + "'>ab</textarea>",
            _ => "<div id=f contenteditable style='" + Box + "'>ab</div>",
        };
        string second = shadow ? "<div id=h><template shadowrootmode=open>" + control + "</template></div>" : control;
        MutableDocument md = MutableDocument.Parse(Ix.Head + "<input id=a style='" + Box + "'>" + second + "<p id=p></p></body></html>");
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = ScrollbarMode.Hidden });

        Node Field() => shadow ? page.Page.Document.GetElementById("h").ShadowRoot.FirstChild : page.Page.Document.GetElementById("f");

        Click(page, 0, 0);
        int heard = 0;
        Node old = Ix.Id(page, "a");
        MutableNode note = page.MutableNodeOf(Ix.Id(page, "p"));
        page.Events.AddEventListener(EventTarget.Of(old), type, _ =>
        {
            note.SetAttribute("data-n", (++heard).ToString(System.Globalization.CultureInfo.InvariantCulture));
            page.Flush();
        });

        switch (how)
        {
            case "click":
                Click(page, 20, 1000);
                break;
            case "doubleclick":
                Click(page, 20, 1000);
                Click(page, 20, 1100);
                break;
            case "touch":
                page.HandlePointer(Touch(PointerAction.Down, 20, 1000));
                page.HandlePointer(Touch(PointerAction.Up, 20, 1010));
                break;
            case "tab":
                page.HandleKey(Ix.Key("Tab"));
                page.HandleKey(Ix.Key("Tab", down: false));
                break;
            default:
                page.Focus(Field());
                break;
        }

        Assert.Equal(1, heard);
        Assert.Equal(Field(), page.FocusedElement);
        page.InsertText("z");
        page.Flush();
        Assert.Contains("z", field == "editable" ? Field().FirstChild.Data.ToString() : page.GetValue(Field()), StringComparison.Ordinal);
    }

    private const string Box = "display:block;width:200px;height:20px;margin:0;border:0;padding:0";

    private static PointerInput Touch(PointerAction action, double y, double t) =>
        new() { Action = action, X = 150, Y = y + 10, Time = t, PointerType = "touch", PointerId = 2, Button = 0, Buttons = action == PointerAction.Up ? MouseButtons.None : MouseButtons.Primary };

    private static void Click(InteractivePage p, double y, double t)
    {
        p.HandlePointer(Ix.Down(150, y + 10, t));
        p.HandlePointer(Ix.Up(150, y + 10, t + 10));
    }
}
