using System;
using System.Collections.Generic;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A host announcing content for a frame: the list is painted again only as far as it shows, and a picture drawn from its damage alone
/// always equals one of a fresh paint.
/// </summary>
public class FrameNoticeTests
{
    private const int W = 300, H = 240;

    private sealed class Host : IFrameHost
    {
        public readonly Dictionary<string, InteractivePage> Frames = [];

        public bool TryGetFrame(Node element, double width, double height, out InteractivePage page)
        {
            if (!Frames.TryGetValue(element.GetAttribute("id") ?? "", out page!))
            {
                return false;
            }

            page.Resize(width, height);
            return true;
        }
    }

    private static HtmlPageOptions Options(IFrameHost? host) =>
        new(FontProviders.CreateDefault()) { ViewportWidth = W, ViewportHeight = H, FrameHost = host, Scrollbars = Layout.ScrollbarMode.Hidden };

    private static InteractivePage Inner(int color, int height) =>
        InteractivePage.Create($"<!DOCTYPE html><body style='margin:0'><div style='width:40px;height:{height}px;background:#{color % 8 * 36:x2}{color % 5 * 60:x2}80'></div>", Options(null));

    // What a window does with the list: scrolled boxes first, then the repaint, then only the damaged areas of its picture are drawn.
    private sealed class Window
    {
        public readonly InteractivePage Page;
        public readonly MutableDocument Document;
        public readonly Painter Painter = new();
        private readonly RetainedDisplayList _list = new();
        private readonly RgbaImage _picture = new(W, H, new byte[W * H * 4]);

        public Window(string body, IFrameHost host)
        {
            Document = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0;font:14px Liberation Sans}iframe{display:block;border:0;width:60px;height:24px}</style>" + body);
            Page = InteractivePage.Create(Document, Options(host));
            _picture.Pixels.AsSpan().Fill(byte.MaxValue);
        }

        public PaintOptions Painting => new(W, H) { Scroll = Page.Page.Scroll };

        public void Draw(string where)
        {
            Painter.PatchScroll(_list);
            Page.Repaint(Painter, _list, Painting);
            var raster = new RasterOptions { Background = PaintColor.White };
            DisplayListRasterizer.RenderDamage(_list.Current, _picture, _list.Damage, raster);
            _list.ClearDamage();

            PaintOptions framed = Painting with { Frames = Page.Page.NestedFrames, Form = Page.Page.Form, Editing = Page.Page.Form.ActiveView, HostEditing = Page.Page.Form.HostView };
            var fresh = new RetainedDisplayList();
            new Painter().Paint(Page.Page.Fragments, fresh, in framed);
            byte[] expected = DisplayListRasterizer.Render(fresh.Current, W, H, raster).Pixels;
            Assert.True(expected.AsSpan().SequenceEqual(_picture.Pixels), where + ": the picture is not that of a fresh paint");
        }

        public Node Node(string id) => Page.Page.Document.GetElementById(id);

        public void Set(string id, string name, string value)
        {
            Page.MutableNodeOf(Node(id)).SetAttribute(name, value);
            Page.Flush();
        }
    }

    private const string Body = "<input id=in style='display:block;width:100px'>"
        + "<div id=w0><iframe id=f0></iframe></div><div id=w1 style='display:none'><iframe id=f1></iframe></div>"
        + "<div id=w2 style='visibility:hidden'><iframe id=f2></iframe></div><div id=w3><iframe id=f3 style='width:0;height:0'></iframe></div>"
        + "<div id=s style='height:40px;overflow:auto'><p style='margin:0;height:300px'>text</p><div id=w4><iframe id=f4></iframe></div></div>"
        + "<p id=t style='margin:0'>words</p><div id=w5><iframe id=f5></iframe></div><div style='height:200px'></div><iframe id=f6></iframe>";

    private const int Frames = 7;

    private static readonly string[][] Styles =
    [
        ["", "display:none", "visibility:hidden", "opacity:0", "opacity:0.5", "height:0;overflow:hidden", "margin-left:40px"],
        ["width:60px;height:24px", "width:0;height:0", "width:90px;height:30px", "width:60px;height:24px;display:none"],
    ];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void RandomNoticesAndChangesDrawWhatAFreshPaintDraws(int seed)
    {
        var rng = new Random(seed);
        var host = new Host();
        for (int i = 0; i < Frames - 2; i++)
        {
            host.Frames["f" + i] = Inner(i, 10);
        }

        var window = new Window(Body, host);
        window.Draw("first");
        double time = 0;
        for (int step = 0; step < 250; step++)
        {
            string what = "";
            for (int n = rng.Next(1, 4); n > 0; n--)
            {
                int i = rng.Next(Frames);
                string id = "f" + i;
                switch (rng.Next(9))
                {
                    case 0 or 1 or 2:
                        host.Frames[id] = Inner(rng.Next(40), rng.Next(4, 30));
                        window.Page.InvalidateFrame(window.Node(id));
                        what += $" content {id}";
                        break;
                    case 3:
                        if (rng.Next(3) == 0)
                        {
                            host.Frames.Remove(id);
                        }

                        window.Page.InvalidateFrame(window.Node(id));
                        what += $" notice {id}";
                        break;
                    case 4:
                        int w = rng.Next(6);
                        string style = Styles[0][rng.Next(Styles[0].Length)];
                        window.Set("w" + w, "style", style);
                        what += $" w{w} '{style}'";
                        break;
                    case 5:
                        string size = Styles[1][rng.Next(Styles[1].Length)];
                        window.Set(id, "style", size);
                        what += $" {id} '{size}'";
                        break;
                    case 6:
                        double by = rng.Next(-200, 320);
                        Node s = window.Node("s");
                        window.Page.ScrollTo(s, new ScrollToOptions { Top = by });
                        what += $" scroll {by}";
                        break;
                    case 7:
                        window.Page.MutableNodeOf(window.Node("t")).SetInnerHtml(rng.Next(2) == 0 ? "a<br>b" : "words " + rng.Next(100));
                        window.Page.Flush();
                        what += " text";
                        break;
                    default:
                        window.Page.Focus(window.Node("in"));
                        time += 530;
                        window.Page.Advance(time);
                        what += " blink";
                        break;
                }
            }

            window.Draw($"step {step}:{what}");
        }
    }

    [Theory]
    [InlineData("display:none")]
    [InlineData("visibility:hidden")]
    [InlineData("width:0;height:0")]
    public void ANoticeForAFrameThatIsNotShownKeepsTheList(string style)
    {
        var host = new Host();
        host.Frames["f"] = Inner(1, 10);
        var window = new Window($"<p>page</p><iframe id=f style='{style}'></iframe>", host);
        window.Draw("first");
        int patched = window.Painter.PatchedPaints;

        host.Frames["f"] = Inner(2, 20);
        Assert.Equal(InputOutcome.Relaid, window.Page.InvalidateFrame(window.Node("f")));
        window.Draw("notice");
        Assert.Equal(patched + 1, window.Painter.PatchedPaints);

        window.Set("f", "style", "");
        window.Draw("shown");
    }

    [Fact]
    public void AShownFrameThatChangesWhileTheCaretBlinksIsDrawnAgain()
    {
        var host = new Host();
        host.Frames["f"] = Inner(1, 10);
        var window = new Window("<input id=in><iframe id=f></iframe>", host);
        window.Page.Focus(window.Node("in"));
        window.Draw("first");
        window.Page.Advance(530);
        window.Draw("blink");

        host.Frames["f"] = Inner(2, 20);
        window.Page.InvalidateFrame(window.Node("f"));
        window.Page.Advance(1060);
        window.Draw("notice and blink");
    }
}
