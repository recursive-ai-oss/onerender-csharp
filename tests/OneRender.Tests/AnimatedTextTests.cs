using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Text under an animated element shows what its parent shows, and a sheet that changes nothing there leaves the layout alone.</summary>
public class AnimatedTextTests
{
    private const string Custom = "@keyframes k{from{--c:lime}to{--c:lime}} .m{--c:red;animation:k 10s -5s linear paused;color:var(--c)} p{color:var(--c)}";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 500 };

    private static MutableDocument Document(string css, string body) =>
        MutableDocument.Parse("<!DOCTYPE html><html lang=en><head><style>body{margin:0;font:14px Liberation Sans} " + css + "</style></head><body>" + body + "</body></html>");

    private static void TextShowsItsParentsColour(InteractivePage p, string label)
    {
        var st = p.Page.Styled;
        int seen = 0;
        for (int i = 1; i < st.Capacity; i++)
        {
            if (!st.IsFreeSlot(i) && st.ParentOf(i) >= 0 && st.TextOf(i).ToString() == "x")
            {
                seen++;
                Assert.True(st.Styles[st.StyleOf(i)].Color == st.Styles[st.StyleOf(st.ParentOf(i))].Color,
                    $"{label}: text {st.Styles[st.StyleOf(i)].Color}, its parent {st.Styles[st.StyleOf(st.ParentOf(i))].Color}");
            }
        }

        Assert.True(seen > 0, label);
    }

    [Theory]
    [InlineData("<div class=m>x</div>")]
    [InlineData("<div class=m><p>x</p></div>")]
    [InlineData("<div class=m><section><p>x</p></section></div>")]
    [InlineData("<div class=m><ul><li>x</li></ul></div>")]
    public void AnAnimatedCustomPropertyReachesText(string body)
    {
        InteractivePage p = InteractivePage.Create(Document(Custom, body), Options());
        p.Flush();
        TextShowsItsParentsColour(p, body);
    }

    [Theory]
    [InlineData(Custom, "")]
    [InlineData("@keyframes k{from{color:lime}to{color:blue}} .m{animation:k 10s -5s linear paused}", "<input placeholder=type value=v><button>x</button>")]
    [InlineData("@keyframes k{from{color:lime}to{color:blue}} .m{animation:k 10s linear infinite} p::before{content:'x '}", "<input placeholder=type value=v><button>x</button>")]
    public void AnUnrelatedSheetKeepsTheLayout(string css, string controls)
    {
        MutableDocument md = Document(css, "<div class=m><section><p>x</p><p>two <b>x</b></p></section>x" + controls + "</div>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        double now = 0;
        for (int i = 0; i < 6; i++)
        {
            p.Advance(now += 700);
            MutableNode style = md.CreateElement("style");
            style.AppendChild(md.CreateTextNode(".absent" + i + "{width:1px}"));
            md.Root.QuerySelector("head").AppendChild(style);
            p.Flush();
            Assert.False(p.Page.LastRestyleRelaid, "sheet " + i);
            TextShowsItsParentsColour(p, "sheet " + i);
            if (!css.Contains("infinite", System.StringComparison.Ordinal))
            {
                StructuralEditEqualityTests.AssertSameAsFresh(p, md, "sheet " + i, Options());
            }
        }
    }
}
