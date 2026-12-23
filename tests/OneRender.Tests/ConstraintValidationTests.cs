using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Constraint validation (HTML §4.10.20.3): per-flag validity, checkValidity and the invalid event.</summary>
public class ConstraintValidationTests
{
    private const string Html =
        "<form id=f><input id=req required><input id=email type=email value='nope'><input id=pat pattern='[a-z]+' value='AB1'>" +
        "<input id=num type=number min=2 max=5 step=2 value='7'><input id=ok value='fine'><input id=dis required disabled>" +
        "<input id=cb type=checkbox required><input id=r1 type=radio name=g required><input id=r2 type=radio name=g checked>" +
        "<select id=sel required><option value=''>pick</option><option value=a>A</option></select>" +
        "<textarea id=ta maxlength=3 minlength=2></textarea></form>";

    [Fact]
    public void FlagsFollowTheAttributesAndTheCurrentValue()
    {
        InteractivePage p = Ix.Page(Html, 400, 300);
        Assert.True(p.GetValidity(Ix.Id(p, "req")).ValueMissing);
        Assert.True(p.GetValidity(Ix.Id(p, "email")).TypeMismatch);
        Assert.True(p.GetValidity(Ix.Id(p, "pat")).PatternMismatch);
        ValidityState n = p.GetValidity(Ix.Id(p, "num"));
        Assert.True(n.RangeOverflow);
        Assert.True(n.StepMismatch);
        Assert.False(n.RangeUnderflow);
        Assert.True(p.GetValidity(Ix.Id(p, "ok")).Valid);
        Assert.True(p.GetValidity(Ix.Id(p, "dis")).Valid);
        Assert.True(p.GetValidity(Ix.Id(p, "cb")).ValueMissing);
        Assert.True(p.GetValidity(Ix.Id(p, "r1")).Valid);
        Assert.True(p.GetValidity(Ix.Id(p, "sel")).ValueMissing);
        Assert.True(p.GetValidity(Ix.Id(p, "ta")).Valid);
    }

    [Fact]
    public void FlagsChangeWithEditsAndCustomValidity()
    {
        InteractivePage p = Ix.Page(Html, 400, 300);
        Node req = Ix.Id(p, "req"), num = Ix.Id(p, "num"), ta = Ix.Id(p, "ta");
        p.SetValue(req, "x");
        Assert.True(p.GetValidity(req).Valid);
        p.SetValue(num, "3");
        ValidityState n = p.GetValidity(num);
        Assert.True(n.StepMismatch);
        Assert.False(n.RangeOverflow);
        p.SetValue(num, "4");
        Assert.True(p.GetValidity(num).Valid);
        // Only what the user typed can be too long (HTML §4.10.19.3), and typing stops at maxlength.
        p.SetValue(ta, "abcd");
        Assert.False(p.GetValidity(ta).TooLong);
        p.Focus(ta);
        p.HandleKey(new KeyInput { Key = "Backspace", Down = true });
        Assert.Equal(p.GetValue(ta).Length > 3, p.GetValidity(ta).TooLong);
        p.Blur();
        p.SetValue(ta, "a");
        Assert.True(p.GetValidity(ta).TooShort);
        p.SetCustomValidity(req, "no");
        Assert.True(p.GetValidity(req).CustomError);
        Assert.Equal("no", p.GetCustomValidity(req));
        p.SetCustomValidity(req, "");
        Assert.True(p.GetValidity(req).Valid);
        p.SetChecked(Ix.Id(p, "cb"), true);
        Assert.True(p.GetValidity(Ix.Id(p, "cb")).Valid);
        p.SetSelectedIndex(Ix.Id(p, "sel"), 1);
        Assert.True(p.GetValidity(Ix.Id(p, "sel")).Valid);
    }

    [Fact]
    public void CheckValidityFiresInvalidAtEachInvalidControl()
    {
        InteractivePage p = Ix.Page(Html, 400, 300);
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Window, "invalid", e => log.Add(e.Target.Node.GetAttribute("id") ?? ""), new EventListenerOptions { Capture = true });
        Assert.True(p.CheckValidity(Ix.Id(p, "ok")));
        Assert.True(p.CheckValidity(Ix.Id(p, "dis")));
        Assert.Empty(log);
        Assert.False(p.CheckValidity(Ix.Id(p, "req")));
        Assert.Equal(["req"], log);
        log.Clear();
        Assert.False(p.CheckValidity(Ix.Id(p, "f")));
        Assert.Equal(["req", "email", "pat", "num", "cb", "sel"], log);
    }
}
