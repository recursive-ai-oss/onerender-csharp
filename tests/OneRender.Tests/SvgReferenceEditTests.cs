using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>An edit of what a filter or a clip path refers to reaches the boxes that use it: an edited page equals a fresh one.</summary>
public class SvgReferenceEditTests
{
    private static InteractivePage Open(MutableDocument doc) =>
        InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 }, new InteractionOptions { AnimationStartTime = 0 });

    private static byte[] Draw(DisplayList list) => DisplayListRasterizer.Render(list, 300, 200, new RasterOptions { Background = PaintColor.White }).Pixels;

    private static byte[] Fresh(string html)
    {
        var list = new DisplayList();
        new Painter().Paint(Open(MutableDocument.Parse(html)).Page.Fragments, list, new PaintOptions(300, 200) { Fonts = FontProviders.CreateDefault() });
        return Draw(list);
    }

    private static MutableNode Find(MutableNode n, string name)
    {
        if (n.Kind == NodeKind.Element && n.LocalName == name)
        {
            return n;
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            MutableNode f = Find(c, name);
            if (!f.IsNull)
            {
                return f;
            }
        }

        return default;
    }

    private const string Box = "<!DOCTYPE html><style>body{margin:0}div{width:100px;height:100px;background:green}</style>";

    [Theory]
    [InlineData("<div style='filter:url(#f)'></div><svg height=0><filter id=g><feFlood flood-color=blue /></filter></svg>", "filter", "id", "f")]
    [InlineData("<div style='filter:url(#f)'></div><svg height=0><filter id=f><feFlood flood-color=blue /></filter></svg>", "feFlood", "flood-color", "red")]
    [InlineData("<div style='clip-path:url(#c)'></div><svg height=0><clipPath id=c><rect width=10 height=10 /></clipPath></svg>", "rect", "width", "80")]
    [InlineData("<div style='clip-path:url(#c)'></div><svg height=0><clipPath id=c><rect width=10 height=10 /></clipPath></svg>", "clipPath", "style", "transform:scale(5)")]
    [InlineData("<div style='mask-image:url(#m)'></div><svg height=0><mask id=m><rect width=10 height=10 fill=white /></mask></svg>", "rect", "width", "80")]
    [InlineData("<svg width=200 height=200><rect x=100 width=100 height=200 style='transform-box:fill-box;transform:translate(-50%,0)' /></svg>", "rect", "width", "200")]
    public void AnEditOfTheReferencedElementRepaintsItsUsers(string body, string element, string attribute, string value)
    {
        MutableDocument doc = MutableDocument.Parse(Box + body);
        InteractivePage page = Open(doc);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(300, 200) { Fonts = FontProviders.CreateDefault() };
        page.Repaint(painter, list, in options);
        MutableNode target = Find(doc.Root, element);
        target.SetAttribute(attribute, value);
        page.Flush();
        page.Repaint(painter, list, in options);

        MutableDocument after = MutableDocument.Parse(Box + body);
        Find(after.Root, element).SetAttribute(attribute, value);
        var wanted = new DisplayList();
        new Painter().Paint(Open(after).Page.Fragments, wanted, new PaintOptions(300, 200) { Fonts = FontProviders.CreateDefault() });
        Assert.Equal(Draw(wanted), Draw(list.Current));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ADrawingThatComesOrGoesReachesTheBoxesThatReferToIt(bool comes)
    {
        const string uses = "<div style='clip-path:url(#c)'></div>";
        const string holds = "<svg height=0><clipPath id=c><rect width=10 height=10 /></clipPath></svg>";
        MutableDocument doc = MutableDocument.Parse(Box + uses + (comes ? string.Empty : holds));
        InteractivePage page = Open(doc);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(300, 200) { Fonts = FontProviders.CreateDefault() };
        page.Repaint(painter, list, in options);
        MutableNode body = Find(doc.Root, "body");
        if (comes)
        {
            body.SetInnerHtml(uses + holds);
        }
        else
        {
            Find(doc.Root, "svg").Remove();
        }

        page.Flush();
        page.Repaint(painter, list, in options);
        Assert.Equal(Fresh(Box + uses + (comes ? holds : string.Empty)), Draw(list.Current));
    }
}
