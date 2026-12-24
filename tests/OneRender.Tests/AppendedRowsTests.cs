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

    private static (MutableDocument, MutableNode) Make(bool shadow)
    {
        string style = "<style>body{margin:0}x-item{display:block}" + Css + "</style>";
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
    public void RandomRowEditsEqualAFreshPage(bool shadow, bool ownRoot, int seed)
    {
        var rng = new Random(seed);
        (MutableDocument md, MutableNode list) = Make(shadow);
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
            if (rows.Count > 2 && rng.Next(4) == 0)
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

        // Rows that are blocks to the list are not laid out with the rest of it.
        if (!ownRoot)
        {
            Assert.True(page.Page.Updater!.StructuralLayouts > 12, $"{page.Page.Updater.StructuralLayouts} of 24 laid out in place; {page.Page.Updater.ContainedRefusal} window {page.Page.Updater.WindowDecline}");
        }
    }

    private static byte[] Pixels(DisplayList list) => DisplayListRasterizer.Render(list, W, H, new RasterOptions()).Pixels;
}
