using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Generated boxes that use container units follow their container when it is resized.</summary>
public class ContainerUnitPseudoTests
{
    private static readonly OneRender.Text.TextFontProvider Fonts = FontProviders.CreateDefault();

    private static InteractivePage Open(MutableDocument md, double width)
    {
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(Fonts) { ViewportWidth = width, ViewportHeight = 300 });
        page.Flush();
        return page;
    }

    private static string Read(MutableDocument md, InteractivePage page, string pseudo)
    {
        DocumentStyles styles = page.FlushStyles();
        PseudoElementKind kind = pseudo == "before" ? PseudoElementKind.Before : pseudo == "after" ? PseudoElementKind.After : PseudoElementKind.Marker;
        ComputedStyle s = styles.GetPseudoStyle(md.Snapshot().ToNode(md.GetElementById("x")), kind)!;
        return s.GetComputedValue("letter-spacing");
    }

    // The line length of a vertical box comes from the viewport less its scroll bars, so a bar that comes or goes lays it out again.
    [Theory]
    [InlineData("")]
    [InlineData("container-type:inline-size")]
    public void VerticalBoxFollowsAHorizontalScrollBar(string container)
    {
        static string Html(string container, string style) => "<!DOCTYPE html><style>body{font:10px/12px Liberation Sans;margin:4px}#x::before{content:'word';letter-spacing:5cqi}</style>"
            + "<body><div id=w style='" + style + "'>w</div><div style='writing-mode:vertical-rl'><div>" + string.Concat(System.Linq.Enumerable.Repeat("word ", 40))
            + "</div><div id=x style='" + container + "'></div></div>";

        MutableDocument md = MutableDocument.Parse(Html(container, ""));
        InteractivePage page = Open(md, 400);
        foreach (string style in new[] { "position:relative;left:600px", "", "width:900px", "" })
        {
            md.GetElementById("w").SetAttribute("style", style);
            page.Flush();
            InteractivePage fresh = Open(MutableDocument.Parse(Html(container, style)), 400);
            Assert.Equal(fresh.Page.Fragments.Dump(), page.Page.Fragments.Dump());
        }
    }

    public static TheoryData<string, string, string> Cases()
    {
        var data = new TheoryData<string, string, string>();
        foreach (string pseudo in new[] { "before", "after", "marker" })
        {
            foreach (string value in new[] { "10cqw", "10cqh", "10cqi", "10cqb", "10cqmin", "10cqmax", "var(--w)", "calc(10cqi + 1px)", "calc(var(--w) * 2)" })
            {
                foreach (string resize in new[] { "script", "viewport", "animation" })
                {
                    data.Add(pseudo, value, resize);
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ResizedContainer(string pseudo, string value, string resize)
    {
        foreach (bool nested in new[] { false, true })
        {
            var css = new StringBuilder("<!DOCTYPE html><style>body{font:10px/12px Liberation Sans;margin:0}.c{container-type:size;height:50%}#outer{width:50%;height:200px}");
            if (nested)
            {
                css.Append("#mid{width:50cqw;height:80cqh}.c{width:80cqw}");
            }

            css.Append("@keyframes k{from{width:200px;height:200px}to{width:120px;height:120px}}");
            if (resize == "animation")
            {
                css.Append("#outer{animation:k 10s linear forwards}");
            }

            // Only a custom property and the pseudo-element name a unit: the element's own style stays as it is.
            css.Append("#x{display:list-item;--w:10cqmin}#x::").Append(pseudo).Append(pseudo == "marker" ? "{content:'m ';" : "{content:'word word';").Append("letter-spacing:").Append(value).Append("}</style>");
            string html = css.Append("<div id=outer class=c><div id=mid class=c><div class=c><div id=x>e</div></div></div></div>").ToString();
            MutableDocument md = MutableDocument.Parse(html), other = MutableDocument.Parse(html);
            double width = 400;
            InteractivePage page = Open(md, width);
            page.Advance(0);
            string first = Read(md, page, pseudo);
            if (resize == "script")
            {
                md.GetElementById("outer").SetAttribute("style", "width:120px;height:120px");
                other.GetElementById("outer").SetAttribute("style", "width:120px;height:120px");
                page.Flush();
            }
            else if (resize == "viewport")
            {
                width = 240;
                page.Resize(width, 300);
            }
            else
            {
                page.Advance(10000);
            }

            string got = Read(md, page, pseudo);
            InteractivePage fresh = Open(other, width);
            fresh.Advance(0);
            if (resize == "animation")
            {
                fresh.Advance(10000);
            }

            Assert.Equal(Read(other, fresh, pseudo), got);
            Assert.Equal(fresh.Page.Fragments.Dump(), page.Page.Fragments.Dump());
        }
    }
}
