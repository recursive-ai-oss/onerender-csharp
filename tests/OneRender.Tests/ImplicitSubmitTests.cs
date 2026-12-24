using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>HTML §4.10.21.2 implicit submission: what Enter does in a form, checked against Chrome.</summary>
public class ImplicitSubmitTests
{
    // Focuses #t, presses Enter and returns what fired, in order.
    private static List<string> Enter(string body, out InteractivePage page, string? focus = "t")
    {
        InteractivePage p = Ix.Page(body, 600, 400, "");
        page = p;
        var log = new List<string>();
        var capture = new EventListenerOptions { Capture = true };
        foreach (string type in new[] { "beforeinput", "change", "invalid" })
        {
            p.Events.AddEventListener(p.DocumentTarget, type, e => log.Add(e.Type), capture);
        }

        p.Events.AddEventListener(p.DocumentTarget, "click", e => log.Add("click " + e.Target.Node.GetAttribute("id")), capture);
        p.Events.AddEventListener(p.DocumentTarget, "submit", e =>
        {
            EventTarget s = ((SubmitEvent)e).Submitter;
            log.Add("submit " + (s.IsNull ? "-" : s.Node.GetAttribute("id")));
            Assert.True(e.IsTrusted);
        }, capture);
        p.Focus(Ix.Id(p, focus!));
        p.HandleKey(Ix.Key("Enter"));
        return log;
    }

    [Theory]
    [InlineData("<form><input id=t type=search></form>")]
    [InlineData("<form><input id=t></form>")]
    [InlineData("<form><input id=t type=password></form>")]
    [InlineData("<form><input id=t type=number></form>")]
    [InlineData("<form><input id=t><input type=checkbox><input type=hidden><input type=range><textarea></textarea><select><option>a</select></form>")]
    [InlineData("<form><input id=t><button type=button>b</button><button type=reset>r</button></form>")]
    [InlineData("<form><input id=t><input form=g></form><form id=g></form>")]
    [InlineData("<form id=f></form><input id=t form=f>")]
    [InlineData("<form><input id=t><button form=g>b</button></form><form id=g></form>")]
    [InlineData("<form novalidate><input id=t required></form>")]
    public void AFormWithoutASubmitButtonIsSubmittedFromItself(string body)
    {
        Assert.Equal(["beforeinput", "submit -"], Enter(body, out _));
    }

    [Theory]
    [InlineData("text")]
    [InlineData("search")]
    [InlineData("email")]
    [InlineData("url")]
    [InlineData("tel")]
    [InlineData("password")]
    [InlineData("date")]
    [InlineData("month")]
    [InlineData("week")]
    [InlineData("time")]
    [InlineData("datetime-local")]
    [InlineData("number")]
    public void ASecondFieldThatBlocksStopsIt(string type)
    {
        Assert.Equal(["beforeinput"], Enter($"<form><input id=t><input type={type}></form>", out _));
    }

    [Theory]
    [InlineData("<input disabled>")]
    [InlineData("<input readonly>")]
    [InlineData("<input style=display:none>")]
    [InlineData("<input type=unknown>")]
    public void AFieldBlocksWhateverItsState(string other)
    {
        Assert.Equal(["beforeinput"], Enter("<form id=f><input id=t></form>" + other.Replace("<input", "<input form=f", StringComparison.Ordinal), out _));
    }

    [Theory]
    [InlineData("<button id=o form=f>o</button><form id=f><input id=t><button id=i>i</button></form>")]
    [InlineData("<form id=f><input id=t><input></form><input type=submit id=o form=f>")]
    [InlineData("<form><input id=t><input type=image id=o alt=x></form>")]
    public void TheDefaultButtonIsTheFirstOwnedSubmitButtonInTreeOrder(string body)
    {
        Assert.Equal(["beforeinput", "click o", "submit o"], Enter(body, out _));
    }

    [Fact]
    public void ADisabledDefaultButtonStopsTheSubmission()
    {
        Assert.Equal(["beforeinput"], Enter("<form><input id=t><button disabled>d</button><button id=e>e</button></form>", out _));
    }

    [Fact]
    public void AnInvalidFieldStopsTheSubmissionFromTheForm()
    {
        Assert.Equal(["beforeinput", "invalid"], Enter("<form><input id=t type=email value=zz></form>", out _));
    }

    [Fact]
    public void AReadOnlyFieldSubmitsWithoutBeforeInput()
    {
        Assert.Equal(["submit -"], Enter("<form><input id=t readonly></form>", out _));
    }

    [Fact]
    public void AnEditedFieldFiresChangeBeforeSubmitAndCancelingStopsIt()
    {
        foreach (string? canceled in new[] { null, "keydown", "beforeinput" })
        {
            InteractivePage p = Ix.Page("<form id=f><input id=t></form>", 600, 400, "");
            var log = new List<string>();
            foreach (string type in new[] { "keydown", "beforeinput", "change", "submit" })
            {
                p.Events.AddEventListener(p.DocumentTarget, type, e =>
                {
                    if (e is InputEvent { InputType: not "insertLineBreak" })
                    {
                        return;
                    }

                    log.Add(e.Type);
                    if (e.Type == canceled)
                    {
                        e.PreventDefault();
                    }
                }, new EventListenerOptions { Capture = true });
            }

            p.Focus(Ix.Id(p, "t"));
            p.InsertText("x");
            p.HandleKey(Ix.Key("Enter"));
            string[] expected = canceled switch { "keydown" => ["keydown"], "beforeinput" => ["keydown", "beforeinput"], _ => ["keydown", "beforeinput", "change", "submit"] };
            Assert.Equal(expected, log);
        }
    }

    [Fact]
    public void TheHostGetsTheEntriesOfASubmissionWithoutASubmitter()
    {
        InteractivePage p = Ix.Page("<form><input id=t name=q value=abc></form>", 600, 400, "");
        FormEntries? sent = null;
        p.FormSubmitted += (_, entries) => sent = entries;
        p.Focus(Ix.Id(p, "t"));
        p.HandleKey(Ix.Key("Enter"));
        Assert.NotNull(sent);
        Assert.Equal(1, sent.Count);
    }

    [Theory]
    [InlineData("<input id=t>", "")]
    [InlineData("<input id=t><button>b</button>", "x")]
    [InlineData("<input id=t><button value=v>b</button>", "v")]
    public void ADialogFormClosesItsDialog(string fields, string returnValue)
    {
        InteractivePage p = Ix.Page($"<dialog id=d><form method=dialog>{fields}</form></dialog>", 600, 400, "");
        p.ShowDialog(Ix.Id(p, "d"));
        p.CloseDialog(Ix.Id(p, "d"), "x");
        p.ShowDialog(Ix.Id(p, "d"));
        p.Focus(Ix.Id(p, "t"));
        p.HandleKey(Ix.Key("Enter"));
        Assert.Null(Ix.Id(p, "d").GetAttribute("open"));
        Assert.Equal(returnValue, p.GetReturnValue(Ix.Id(p, "d")));
    }

    [Theory]
    [InlineData("<input id=t type=checkbox>")]
    [InlineData("<input id=t type=radio>")]
    [InlineData("<input id=t type=range>")]
    [InlineData("<input id=t type=date>")]
    [InlineData("<select id=t size=3><option>a</select>")]
    public void OtherControlsPressTheDefaultButtonAndNeverSubmitWithoutOne(string control)
    {
        Assert.Equal(["click b", "submit b"], Enter($"<form>{control}<button id=b>b</button></form>", out _));
        Assert.Empty(Enter($"<form>{control}</form>", out _));
    }
}
