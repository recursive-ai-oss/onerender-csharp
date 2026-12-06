using System.Text;
using OneImage;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Style;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// CSS Viewport 1 §4: a computed length that is inherited keeps its unscaled value when the child's effective zoom differs from the
/// parent's; its used value is scaled once by the child's zoom and not twice. The sweep follows the shape of the web-platform test that tries
/// every property with a set of length-carrying values.
/// </summary>
public class ZoomInheritanceTests
{
    private static readonly string[] Candidates =
    [
        "10px", "10px 20px", "10px 20px 30px", "10px 20px 30px 40px", "10px / 20px", "10px 20px / 30px 40px", "10px auto", "auto 10px", "10px normal",
        "normal 10px", "10px solid black", "solid 10px black", "translate(10px, 20px)", "translateX(10px)", "perspective(10px)", "blur(10px)",
        "drop-shadow(10px 20px 30px black)", "10px 20px 30px black", "inset 10px 20px 30px black", "inset(10px)", "circle(10px at 20px 30px)",
        "ellipse(10px 20px at 30px 40px)", "rect(10px 20px 30px 40px)", "xywh(10px 20px 30px 40px)", "polygon(10px 20px, 30px 40px, 50px 60px)",
        "linear-gradient(black 10px, white 20px)", "radial-gradient(circle 10px at 20px 30px, black, white)", "below 10px",
        "path('M 10 10 L 20 20 L 10 30')", "url(a.png) 10px 20px", "10px 20px, 30px 40px", "url(a.png) 10px 20px / 30px 40px",
    ];

    private static InteractivePage Open(string body) =>
        InteractivePage.Create("<!DOCTYPE html><html><head><style>html,body{margin:0}</style></head><body>" + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 600, ViewportHeight = 400, Scrollbars = ScrollbarMode.Hidden });

    [Fact]
    public void ExplicitlyInheritedLengthsAreUnchangedByTheChildsZoom()
    {
        var failures = new StringBuilder();
        int checkedCount = 0;
        var done = new HashSet<string>(StringComparer.Ordinal);
        foreach (string candidate in Candidates)
        {
            var sb = new StringBuilder();
            var names = new List<string>();
            for (int i = 0; i < Properties.Count; i++)
            {
                string name = Properties.NameOf((PropertyId)i);
                if (name is "zoom" or "font-size" or "display" or "position" or "content-visibility" or "container-type" or "contain" or "all")
                {
                    continue;
                }

                int k = names.Count;
                names.Add(name);
                sb.Append("<div id=d").Append(k).Append("></div><div id=p").Append(k).Append(" style=\"").Append(name).Append(':').Append(candidate).Append("\">")
                    .Append("<div id=a").Append(k).Append(" style=\"").Append(name).Append(":inherit\"></div>")
                    .Append("<div id=b").Append(k).Append(" style=\"zoom:3;").Append(name).Append(":inherit\"></div></div>");
            }

            InteractivePage p = Open(sb.ToString());
            for (int k = 0; k < names.Count; k++)
            {
                string? parent = p.GetResolvedValue(p.Page.Document.GetElementById("p" + k), names[k]);
                // A declaration the property does not take leaves the initial value, which an element with no declaration also has.
                if (!parent!.Contains("px", StringComparison.Ordinal) || parent == p.GetResolvedValue(p.Page.Document.GetElementById("d" + k), names[k]))
                {
                    continue;
                }

                if (p.GetResolvedValue(p.Page.Document.GetElementById("a" + k), names[k]) != parent)
                {
                    continue;
                }

                if (!done.Add(names[k]))
                {
                    continue;
                }

                checkedCount++;
                string? zoomed = p.GetResolvedValue(p.Page.Document.GetElementById("b" + k), names[k]);
                if (zoomed != parent)
                {
                    failures.Append(names[k]).Append(": ").Append(candidate).Append(" parent=").Append(parent).Append(" child=").Append(zoomed).Append('\n');
                }
            }
        }

        Assert.True(failures.Length == 0, failures.ToString());
        Assert.True(checkedCount > 80, "the sweep found only " + checkedCount + " usable properties");
    }
}
