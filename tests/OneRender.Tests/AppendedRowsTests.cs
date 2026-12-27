using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Flex rows with controls and a transition, appended to, inserted into and removed from a list in the document, in a shadow tree and as hosts
/// of their own: made and laid out alone, and equal to a fresh page.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class AppendedRowsTests
{
    private const int W = 420, H = 900;

    private const string Css = "ul{margin:0;padding:0}li{display:flex;height:30px;border-bottom:1px solid #ddd;font:14px Liberation Sans}"
        + "li label{flex:1;padding:4px;transition:color .4s}button{width:30px}";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = W, ViewportHeight = H };

    private static MutableNode Row(MutableDocument md, bool ownRoot, int i)
    {
        string markup = $"<input type=checkbox><label>item {i}</label><button>x</button>";
        if (!ownRoot)
        {
            MutableNode li = md.CreateElement("li");
            li.SetInnerHtml(markup);
            return li;
        }

        MutableNode host = md.CreateElement("x-item");
        host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open)).SetInnerHtml($"<style>{Css}</style><li>{markup}</li>");
        return host;
    }

    private static (MutableDocument, MutableNode) Make(bool shadow, string hostRule = "x-item{display:block}")
    {
        string style = "<style>body{margin:0}" + hostRule + Css + "</style>";
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body>" + (shadow ? "<div></div>" : style + "<ul></ul>") + "<p>after the list</p></body>");
        MutableNode body = md.Root.QuerySelector("body");
        if (!shadow)
        {
            return (md, md.Root.QuerySelector("ul"));
        }

        MutableNode root = body.FirstChild.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        root.SetInnerHtml(style + "<ul></ul>");
        return (md, root.LastChild);
    }

    [Theory]
    [InlineData(false, false, 1)]
    [InlineData(true, false, 2)]
    [InlineData(true, false, 3)]
    [InlineData(false, true, 4)]
    [InlineData(true, true, 5)]
    [InlineData(true, true, 6, "")]
    public void RandomRowEditsEqualAFreshPage(bool shadow, bool ownRoot, int seed, string hostRule = "x-item{display:block}")
    {
        var rng = new Random(seed);
        (MutableDocument md, MutableNode list) = Make(shadow, hostRule);
        var rows = new List<MutableNode>();
        int serial = 0;
        for (; serial < 4; serial++)
        {
            rows.Add(Row(md, ownRoot, serial));
            list.AppendChild(rows[^1]);
        }

        InteractivePage page = InteractivePage.Create(md, Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var paint = new PaintOptions(W, H) { Fonts = FontProviders.CreateDefault(), Scroll = page.Page.Scroll };
        page.Repaint(painter, retained, in paint);
        for (int step = 0; step < 24; step++)
        {
            string what;
            if (rng.Next(6) == 0)
            {
                // Rows that were made alone are edited like any other.
                int i = rng.Next(rows.Count);
                MutableNode inside = ownRoot ? rows[i].ShadowRoot.LastChild : rows[i];
                inside.FirstChild.NextSibling.SetTextContent(new string('w', 1 + rng.Next(12)));
                what = "retext " + i;
            }
            else if (rows.Count > 2 && rng.Next(4) == 0)
            {
                int i = rng.Next(rows.Count);
                list.RemoveChild(rows[i]);
                rows.RemoveAt(i);
                what = "remove " + i;
            }
            else
            {
                int i = rng.Next(3) == 0 ? rng.Next(rows.Count + 1) : rows.Count;
                MutableNode row = Row(md, ownRoot, serial++);
                if (i == rows.Count)
                {
                    list.AppendChild(row);
                }
                else
                {
                    list.InsertBefore(row, rows[i]);
                }

                rows.Insert(i, row);
                what = "insert at " + i;
            }

            page.Repaint(painter, retained, in paint);
            string where = $"seed {seed} step {step} {what}";
            InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
            Assert.Equal(fresh.Page.Fragments.Dump(), page.Page.Fragments.Dump());
            var list2 = new DisplayList();
            fresh.Page.Paint(list2);
            Assert.True(Pixels(list2).AsSpan().SequenceEqual(Pixels(retained.Current)), where + ": pixels differ");
            Assert.True(page.MutationRebuildCount == 0, where + ": " + page.LastMutationRebuildReason);
        }

        // Rows that are blocks to the list are not laid out with the rest of it. A host left inline splits around its row and is not made alone.
        if (hostRule.Length > 0)
        {
            Assert.True(page.Page.Updater!.StructuralLayouts > 8, $"{page.Page.Updater.StructuralLayouts} of 24 laid out in place; {page.Page.Updater.ContainedRefusal} window {page.Page.Updater.WindowDecline}");
        }
    }

    [Theory]
    [InlineData("sheet in the document")]
    [InlineData("sheet in an older shadow tree")]
    [InlineData("root on an older element")]
    public void SheetsThatReachOlderElementsTakeEffectBesideANewComponent(string edit)
    {
        (MutableDocument md, MutableNode list) = Make(shadow: true);
        list.AppendChild(Row(md, ownRoot: true, 0));
        list.AppendChild(Row(md, ownRoot: false, 1));
        InteractivePage page = InteractivePage.Create(md, Options());
        list.AppendChild(Row(md, ownRoot: true, 2));
        MutableNode style = md.CreateElement("style");
        style.SetInnerHtml("li{background:#f00}");
        MutableNode older = list.Parent;
        if (edit == "sheet in the document")
        {
            style.SetInnerHtml("ul{background:#0f0}p{color:#f00}");
            md.Root.QuerySelector("body").AppendChild(style);
        }
        else if (edit == "sheet in an older shadow tree")
        {
            older.AppendChild(style);
        }
        else
        {
            MutableNode p = md.Root.QuerySelector("p");
            p.AttachShadow(new ShadowRootInit(ShadowRootMode.Open)).SetInnerHtml("<style>:host{background:#f00}</style><slot></slot>");
        }

        page.Flush();
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
        Assert.Equal(fresh.Page.Styled.Dump(), page.Page.Styled.Dump());
        var a = new DisplayList();
        var b = new DisplayList();
        fresh.Page.Paint(a);
        page.Page.Paint(b);
        Assert.True(Pixels(a).AsSpan().SequenceEqual(Pixels(b)), edit);
    }

    private static byte[] Pixels(DisplayList list) => DisplayListRasterizer.Render(list, W, H, new RasterOptions()).Pixels;
}
