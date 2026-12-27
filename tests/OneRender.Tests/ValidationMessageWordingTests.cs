using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

// The wording of constraint problems, as Chrome 156 gives it in validationMessage, and the host's own wording over it.
public class ValidationMessageWordingTests
{
    private static string Message(string control)
    {
        InteractivePage p = Ix.Page(control, 400, 300);
        return p.GetValidationMessage(Ix.Id(p, "c"));
    }

    [Theory]
    [InlineData("abc", "Please include an '@' in the email address. 'abc' is missing an '@'.")]
    [InlineData("a@", "Please enter a part following '@'. 'a@' is incomplete.")]
    [InlineData("@b", "Please enter a part followed by '@'. '@b' is incomplete.")]
    [InlineData("a b@c", "A part followed by '@' should not contain the symbol ' '.")]
    [InlineData("a@b@c", "A part following '@' should not contain the symbol '@'.")]
    [InlineData("a@b..c", "'.' is used at a wrong position in 'b..c'.")]
    [InlineData("a@-b", "Please enter an email address.")]
    public void AnEmailAddress(string value, string expected) => Assert.Equal(expected, Message("<input id=c type=email value='" + value + "'>"));

    [Theory]
    [InlineData("type=email multiple value='a@b.com,x'", "Please include an '@' in the email address. 'x' is missing an '@'.")]
    [InlineData("type=email multiple value='a@b.com,'", "Please enter a non-empty email address.")]
    [InlineData("type=number value=50 max=10", "Value must be less than or equal to 10.")]
    [InlineData("type=number value=5 min=1.50 max=3.0", "Value must be less than or equal to 3.")]
    [InlineData("type=number value=2 min=0.5 step=1", "Please enter a valid value. The two nearest valid values are 1.5 and 2.5.")]
    [InlineData("type=number value=7 step=5 min=0 max=8", "Please enter a valid value. The nearest valid value is 5.")]
    [InlineData("type=date value=2030-01-01 max=2027-03-05", "Value must be 03/05/2027 or earlier.")]
    [InlineData("type=date value=2027-03-06 step=7 min=2027-03-04", "Please enter a valid value. The two nearest valid values are 03/04/2027 and 03/11/2027.")]
    [InlineData("type=month value=2020-01 min=2027-03", "Value must be March 2027 or later.")]
    [InlineData("type=week value=2027-W10 min=2027-W09 step=2", "Please enter a valid value. The two nearest valid values are Week 09, 2027 and Week 11, 2027.")]
    [InlineData("type=time value=08:00:05 min=09:00:30 step=1", "Value must be 9:00:30 AM or later.")]
    [InlineData("type=time value=08:00 min=22:00 max=06:00", "Value must be between 10:00 PM and 6:00 AM.")]
    [InlineData("type=time value=09:07 step=900 min=09:00", "Please enter a valid value. The two nearest valid values are 9:00 AM and 9:15 AM.")]
    [InlineData("type=datetime-local value=2020-01-01T10:00 min=2027-03-05T09:30", "Value must be 03/05/2027, 9:30 AM or later.")]
    [InlineData("pattern='[0-9]+' value=a title='Digits only'", "Please match the requested format.")]
    public void OtherProblems(string attributes, string expected) => Assert.Equal(expected, Message("<input id=c " + attributes + ">"));

    private sealed class Wording : IFormHost
    {
        public string? ValidationMessage(Node control) => "Say it properly.";
    }

    private static List<string> Bubble(InteractivePage p)
    {
        p.ReportValidity(Ix.Id(p, "c"));
        var list = new DisplayList();
        p.Page.Paint(list);
        var texts = new List<string>();
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.GlyphRun)
            {
                texts.Add(list[i].GlyphRun.Text.ToString());
            }
        }

        return texts;
    }

    [Fact]
    public void TheHostsWordingIsShownForAnInvalidControlOnly()
    {
        InteractivePage p = Ix.Page("<input id=c required><input id=ok value=x>", 400, 300);
        p.FormHost = new Wording();
        Assert.Equal("Say it properly.", p.GetValidationMessage(Ix.Id(p, "c")));
        Assert.Equal(string.Empty, p.GetValidationMessage(Ix.Id(p, "ok")));
        Assert.Contains("Say it properly.", string.Join(" ", Bubble(p)));
    }

    [Fact]
    public void TheBubbleShowsThePatternsTitleOnItsOwnLine()
    {
        List<string> texts = Bubble(Ix.Page("<input id=c pattern='[0-9]+' value=a title='Digits only'>", 500, 300));
        Assert.Contains("Digits only", texts);
    }
}
