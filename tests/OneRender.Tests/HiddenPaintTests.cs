using System.Text;
using System.Threading;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// A hidden element draws nothing through the display list: a host shows a playing video directly only when no item lies over it.
public class HiddenPaintTests
{
    private const string Head = "<!DOCTYPE html><style>body{margin:0}svg,img,video,canvas{display:block}</style><body>";
    private const string Path = "<path d='M0 0H24V24H0Z'/>";

    private static readonly ImageStore s_images = new(_ => new RgbaImage(2, 2, new byte[16]).ToPng());

    private static HtmlPageOptions Options() =>
        new(FontProviders.CreateDefault()) { Images = s_images, Replaced = s_images, ViewportWidth = 200, ViewportHeight = 200, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden };

    private static InteractivePage Create(string body, out MutableDocument document)
    {
        document = MutableDocument.Parse(Head + body);
        return InteractivePage.Create(document, Options());
    }

    private static string Items(InteractivePage page)
    {
        var list = new DisplayList();
        page.Page.Paint(list, null, CancellationToken.None);
        var sb = new StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
            // Clips and other scopes around nothing draw nothing and hide nothing.
            string kind = list[i].Kind.ToString();
            if (kind.StartsWith("Push", StringComparison.Ordinal) || kind.StartsWith("Pop", StringComparison.Ordinal))
            {
                continue;
            }

            sb.Append(kind).Append(' ').Append(list[i].RootBounds).Append('\n');
        }

        return sb.ToString();
    }

    private static string Fresh(string body) => Items(Create(body, out _));

    [Theory]
    [InlineData("<svg width=24 height=24>" + Path + "</svg>")]
    [InlineData("<svg width=24 height=24 style='overflow:visible'><path visibility=hidden d='M0 0H24V24Z'/></svg>")]
    [InlineData("<img width=24 height=24 src=a.png alt=a>")]
    [InlineData("<canvas width=24 height=24></canvas>")]
    [InlineData("<video width=24 height=24 poster=a.png controls></video>")]
    [InlineData("<input value=a><textarea>a</textarea><button>a</button><select><option>a</select><input type=checkbox checked><input type=radio><input type=range><progress value=.5></progress><meter value=.5></meter><input type=color><input type=file>")]
    public void HiddenContentPutsNothingToDrawIntoTheList(string content) =>
        Assert.Equal(Fresh("<div style='visibility:hidden;height:100px'></div>"), Fresh("<div style='visibility:hidden;height:100px'>" + content + "</div>"));

    [Theory]
    [InlineData("<path style='visibility:visible' d='M0 0H24V24Z'/>", "")]
    [InlineData("<g visibility=visible><path d='M0 0H24V24Z'/></g>", "")]
    [InlineData("<path class=v d='M0 0H24V24Z'/>", "<style>.v{visibility:visible}</style>")]
    public void AVisibleChildOfAHiddenSvgIsPainted(string shape, string css) =>
        Assert.Contains("SvgImage", Fresh(css + "<div style='visibility:hidden'><svg width=24 height=24>" + shape + "</svg></div>"), StringComparison.Ordinal);

    [Fact]
    public void ShowingAndHidingAfterwardsEqualsAFreshPage()
    {
        static string Body(string outer, string inner) => "<div id=o style='visibility:" + outer + "'><svg width=24 height=24><path id=p style='visibility:" + inner + "' d='M0 0H24V24Z'/></svg></div>";

        InteractivePage page = Create(Body("hidden", "inherit"), out MutableDocument document);
        Assert.DoesNotContain("SvgImage", Items(page), StringComparison.Ordinal);
        foreach ((string outer, string inner) in new[] { ("visible", "inherit"), ("hidden", "inherit"), ("hidden", "visible"), ("hidden", "hidden"), ("visible", "hidden"), ("hidden", "inherit") })
        {
            Find(document.Root, "o").SetAttribute("style", "visibility:" + outer);
            Find(document.Root, "p").SetAttribute("style", "visibility:" + inner);
            page.Flush();
            Assert.Equal(Fresh(Body(outer, inner)), Items(page));
        }
    }

    private static MutableNode Find(MutableNode from, string id)
    {
        for (MutableNode n = from.FirstChild; !n.IsNull; n = n.NextSibling)
        {
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            MutableNode found = Find(n, id);
            if (!found.IsNull)
            {
                return found;
            }
        }

        return default;
    }
}
