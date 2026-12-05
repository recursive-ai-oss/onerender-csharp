using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// CSS UI 4 section 6.1.1: an author declaration of an appearance-disabling property, even with the value the user agent gives, turns a
/// button, text field, text area, list box, meter or progress bar into a plain box, drawn exactly as with <c>appearance: none</c>.
/// Drop-down selects, check boxes, radios and ranges keep their look; <c>revert</c> and unrelated properties change nothing.
/// </summary>
public class AppearanceDisablingTests
{
    private static readonly string[] Controls =
    [
        "<button>button</button>",
        "<input type=button value=ok>",
        "<input type=submit value=ok>",
        "<input type=reset value=ok>",
        "<input type=text value=text>",
        "<input type=search value=text>",
        "<textarea>text</textarea>",
        "<select multiple><option>one</option></select>",
        "<meter value=0.5></meter>",
        "<progress value=0.5></progress>",
    ];

    private static readonly string[] Declarations =
    [
        "background-color:rgb(239,239,239)", "background-image:none", "background-attachment:scroll", "background-position:0% 0%", "background-clip:border-box",
        "background-origin:padding-box", "background-size:auto", "background:none",
        "border-top-color:rgb(118,118,118)", "border-right-style:solid", "border-bottom-width:2px", "border-left-width:medium", "border-block-start-color:red", "border-inline-end-style:none",
        "border-image-source:none", "border-image-slice:100%", "border-image-width:1", "border-image-outset:0", "border-image-repeat:stretch",
        "border-top-left-radius:0", "border-bottom-right-radius:0", "border-start-end-radius:0", "border-radius:0", "border:2px solid rgb(118,118,118)",
    ];

    private static byte[] Pixels(string control, string style)
    {
        string tag = control.Insert(control.IndexOf('>'), " style='" + style + "'");
        InteractivePage p = Ix.Page("<div style='padding:10px'>" + tag + "</div>", 300, 120);
        var list = new DisplayList();
        p.Page.Paint(list);
        return DisplayListRasterizer.Render(list, 300, 120).Pixels;
    }

    public static TheoryData<string, string> Switching()
    {
        var d = new TheoryData<string, string>();
        foreach (string c in Controls)
        {
            foreach (string s in Declarations)
            {
                d.Add(c, s);
            }
        }

        return d;
    }

    [Theory]
    [MemberData(nameof(Switching))]
    public void AnAuthorDeclarationDrawsTheControlAsWithAppearanceNone(string control, string declaration) =>
        Assert.True(Pixels(control, declaration + ";appearance:none").AsSpan().SequenceEqual(Pixels(control, declaration)), control + " " + declaration);

    [Theory]
    [InlineData("<input type=checkbox>", "background-color:rgb(255,255,255)")]
    [InlineData("<input type=radio>", "border-top-width:2px")]
    [InlineData("<input type=range>", "background-image:none")]
    [InlineData("<select><option>one</option></select>", "background-position:0% 0%")]
    public void WidgetsThatKeepTheirLookIgnoreTheDeclaration(string control, string declaration) =>
        Assert.False(Pixels(control, declaration).AsSpan().SequenceEqual(Pixels(control, declaration + ";appearance:none")), control);

    [Theory]
    [InlineData("background-color:rgb(239,239,239)")]
    [InlineData("border-top-width:1px")]
    [InlineData("background-image:none")]
    public void ADropDownFallsBackToMenulistButton(string declaration)
    {
        const string Select = "<select><option>select</option></select>";
        Assert.True(Pixels(Select, "appearance:none;appearance:menulist-button").AsSpan().SequenceEqual(Pixels(Select, declaration)));
    }

    [Theory]
    [InlineData("<button>button</button>")]
    [InlineData("<input type=text value=text>")]
    [InlineData("<progress value=0.5></progress>")]
    public void RevertAndUnrelatedPropertiesKeepTheNativeLook(string control)
    {
        byte[] plain = Pixels(control, "");
        Assert.True(plain.AsSpan().SequenceEqual(Pixels(control, "background-color:revert;border-top-width:revert;border-image-source:revert")), "revert");
        Assert.True(plain.AsSpan().SequenceEqual(Pixels(control, "color:rgb(0,0,0);margin-top:0;background-repeat:repeat")), "unrelated");
        Assert.False(plain.AsSpan().SequenceEqual(Pixels(control, "appearance:none")), "native look differs from none");
    }

    /// <summary>
    /// CSS UI 4 section 6.1.2: menulist-button is not an alias of auto on a drop-down select, because the computed background and border are
    /// not disregarded: the face is the button colour (#efefef) where auto draws the field colour.
    /// </summary>
    [Fact]
    public void MenulistButtonOnADropDownKeepsTheButtonFaceWhereAutoDrawsTheFieldColour()
    {
        const string Select = "<select><option>select</option></select>";
        byte[] auto = Pixels(Select, "appearance:auto");
        byte[] button = Pixels(Select, "appearance:none;appearance:menulist-button");
        Assert.False(auto.AsSpan().SequenceEqual(button));
        Assert.True(auto.AsSpan().SequenceEqual(Pixels(Select, "appearance:menulist")));
    }
}
