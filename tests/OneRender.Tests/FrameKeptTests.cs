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
/// A patch leaves the items of a frame that did not change. Changes in frames, in frames inside frames and around them, drawn from
/// the damage alone, always give the picture of a fresh paint.
/// </summary>
public class FrameKeptTests
{
    private const int W = 300, H = 260;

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

    private const string Inner = "<!DOCTYPE html><style>body{margin:0;font:12px Liberation Sans}.r{height:14px}.r:hover{background:#fc0}"
        + "@keyframes m{to{transform:translateX(60px)}}#a{width:10px;height:6px;background:#08f;animation:m 2s linear infinite alternate}"
        + "#c{height:30px;overflow:auto}input{width:60px;height:14px}</style>"
        + "<div id=x class=r>words</div><div class=r><img src=a width=10 height=10><img src=b></div><div id=c><div class=r>one</div><div class=r>two</div><div class=r>three</div><div class=r>four</div></div>"
        + "<input id=i><div id=a></div><div class=r>end</div>";

    private sealed class Scene
    {
        public readonly Host Host = new();
        public readonly Dictionary<string, byte[]> Bytes = new(StringComparer.Ordinal) { ["a"] = Png(10, 10, 1), ["b"] = Png(8, 8, 2), ["c"] = Png(12, 12, 3) };
        public readonly ImageStore Images;
        public readonly InteractivePage Page;
        public readonly Painter Painter = new();
        private readonly RetainedDisplayList _list = new();
        private byte[]? _last;
        private readonly HtmlPageOptions _options;

        public Scene()
        {
            Images = new ImageStore(a => Bytes.GetValueOrDefault(a));
            var fonts = FontProviders.CreateDefault();
            _options = new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H, FrameHost = Host, Images = Images, Replaced = Images, Scrollbars = Layout.ScrollbarMode.Hidden };
            foreach (string id in new[] { "h0", "h1", "h2" })
            {
                Host.Frames[id] = Child(Inner);
            }

            // h2 holds a frame of its own.
            Host.Frames["h2"] = Child(Inner + "<iframe srcdoc=\"<body style='margin:0'><img src=c><p style='margin:0'>deep\"></iframe>");
            string outer = "<!DOCTYPE html><style>body{margin:0;font:12px Liberation Sans}iframe{display:block;border:0;width:90px;height:50px}.row{display:flex;gap:4px}#s{height:45px;overflow:auto}</style>"
                + "<div class=row><div id=w0><iframe id=h0></iframe></div><div id=s><iframe id=h1></iframe><p>under</p><p>more</p></div><iframe id=h2 style='height:90px'></iframe></div>"
                + "<p id=t style='margin:0'>words</p><iframe id=d srcdoc=\"" + Inner.Replace("\"", "&quot;") + "\"></iframe><div style='height:300px'></div>";
            Page = InteractivePage.Create(MutableDocument.Parse(outer), _options);
        }

        public InteractivePage Child(string html) => InteractivePage.Create(MutableDocument.Parse(html), _options, new InteractionOptions { AnimationStartTime = 0 });

        public Node Node(string id) => Page.Page.Document.GetElementById(id);

        public PaintOptions Painting => new(W, H) { Scroll = Page.Page.Scroll, Images = Images, Fonts = _options.Fonts };

        public void Draw(string where)
        {
            Painter.PatchScroll(_list);
            Page.Repaint(Painter, _list, Painting);
            var raster = new RasterOptions { Background = PaintColor.White, Images = Images };
            byte[] shown = DisplayListRasterizer.Render(_list.Current, W, H, raster).Pixels;

            PaintOptions framed = Painting with { Frames = Page.Page.NestedFrames, Form = Page.Page.Form, Editing = Page.Page.Form.ActiveView, HostEditing = Page.Page.Form.HostView };
            var fresh = new RetainedDisplayList();
            new Painter().Paint(Page.Page.Fragments, fresh, in framed);
            byte[] expected = DisplayListRasterizer.Render(fresh.Current, W, H, raster).Pixels;
            Assert.True(expected.AsSpan().SequenceEqual(shown), where + ": the list does not draw what a fresh paint draws");

            // What a window draws again is the damage alone: nothing outside it may have changed.
            for (int i = 0; _last is not null && i < shown.Length; i += 4)
            {
                if (!shown.AsSpan(i, 4).SequenceEqual(_last.AsSpan(i, 4)))
                {
                    float x = (i / 4 % W) + 0.5f, y = (i / 4 / W) + 0.5f;
                    bool damaged = false;
                    for (int r = 0; r < _list.Damage.Count; r++)
                    {
                        RectF d = _list.Damage[r];
                        damaged |= x >= d.X - 1 && x <= d.Right + 1 && y >= d.Y - 1 && y <= d.Bottom + 1;
                    }

                    Assert.True(damaged, $"{where}: pixel {x},{y} changed outside the damage");
                }
            }

            _last = shown;
            _list.ClearDamage();
        }

        public static byte[] Png(int w, int h, int tint)
        {
            byte[] pixels = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++)
            {
                pixels[i * 4] = (byte)(tint * 53);
                pixels[(i * 4) + 1] = (byte)(tint * 97);
                pixels[(i * 4) + 2] = (byte)((i % w) * 255 / w);
                pixels[(i * 4) + 3] = 255;
            }

            return new RgbaImage(w, h, pixels).ToPng();
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void RandomChangesInAndAroundFramesDrawWhatAFreshPaintDraws(int seed)
    {
        var rng = new Random(seed);
        var scene = new Scene();
        InteractivePage page = scene.Page;
        scene.Draw("first");
        double time = 0;
        for (int step = 0; step < 150; step++)
        {
            string what = "";
            for (int n = rng.Next(1, 3); n > 0; n--)
            {
                string id = "h" + rng.Next(3);
                InteractivePage child = scene.Host.Frames[id];
                Node In(string name) => child.Page.Document.GetElementById(name);
                time += 100;
                switch (rng.Next(14))
                {
                    case 0:
                        child.MutableNodeOf(In("x")).SetInnerHtml("words " + rng.Next(30));
                        child.Flush();
                        what += $" text {id}";
                        break;
                    case 1:
                        child.MutableNodeOf(In("x")).SetAttribute("style", rng.Next(2) == 0 ? "color:red" : "height:" + rng.Next(10, 30) + "px");
                        child.Flush();
                        what += $" style {id}";
                        break;
                    case 2:
                        string image = rng.Next(3) switch { 0 => "a", 1 => "b", _ => "c" };
                        scene.Bytes[image] = Scene.Png(rng.Next(2) == 0 ? 10 : 16, 10, rng.Next(5));
                        scene.Images.Forget(image);
                        page.ImageAvailable();
                        if (rng.Next(2) == 0)
                        {
                            child.ImageAvailable();
                        }

                        what += $" picture {image}";
                        break;
                    case 3 or 4:
                        double x = rng.Next(W), y = rng.Next(150);
                        page.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x, Y = y, Time = time });
                        what += $" move {x},{y}";
                        break;
                    case 5:
                        double wx = rng.Next(W), wy = rng.Next(150), by = rng.Next(-30, 40);
                        page.HandleWheel(new WheelInput { X = wx, Y = wy, DeltaY = by, Time = time });
                        what += $" wheel {wx},{wy} {by}";
                        break;
                    case 6:
                        double cx = rng.Next(W), cy = rng.Next(150);
                        page.HandlePointer(new PointerInput { Action = PointerAction.Down, X = cx, Y = cy, Button = 0, Buttons = MouseButtons.Primary, Time = time });
                        page.HandlePointer(new PointerInput { Action = PointerAction.Up, X = cx, Y = cy, Button = 0, Time = time });
                        what += $" click {cx},{cy}";
                        break;
                    case 7:
                        time += rng.Next(100, 600);
                        page.Advance(time);
                        child.Advance(time);
                        what += " advance";
                        break;
                    case 8:
                        string wrap = new[] { "", "margin-left:12px", "margin-top:9px", "display:none", "visibility:hidden", "opacity:0.4", "transform:translate(3px,2px)" }[rng.Next(7)];
                        page.MutableNodeOf(scene.Node("w0")).SetAttribute("style", wrap);
                        page.Flush();
                        what += $" w0 '{wrap}'";
                        break;
                    case 9:
                        string size = new[] { "", "width:60px", "height:70px", "width:90px;height:30px", "border-radius:8px", "padding:3px" }[rng.Next(6)];
                        string frame = rng.Next(3) == 0 ? "d" : id;
                        page.MutableNodeOf(scene.Node(frame)).SetAttribute("style", size);
                        page.Flush();
                        what += $" {frame} '{size}'";
                        break;
                    case 10:
                        page.MutableNodeOf(scene.Node("t")).SetInnerHtml(rng.Next(3) == 0 ? "a<br>b" : "words " + rng.Next(100));
                        page.Flush();
                        what += " outer text";
                        break;
                    case 11:
                        page.ScrollTo(scene.Node("s"), new ScrollToOptions { Top = rng.Next(0, 80) });
                        what += " scroller";
                        break;
                    case 12:
                        page.ScrollViewportTo(0, rng.Next(0, 90));
                        what += " page scroll";
                        break;
                    default:
                        if (rng.Next(3) == 0)
                        {
                            scene.Host.Frames[id] = scene.Child(Inner.Replace("words", "other " + rng.Next(9)));
                        }

                        page.InvalidateFrame(scene.Node(id));
                        what += $" notice {id}";
                        break;
                }
            }

            scene.Draw($"step {step}:{what}");
        }

        Assert.True(scene.Painter.FramesKept > 50, $"kept {scene.Painter.FramesKept} frames, patched {scene.Painter.PatchedPaints}");
    }

    [Fact]
    public void APatchThatFindsTheFramesUnchangedKeepsTheirItems()
    {
        var scene = new Scene();
        scene.Draw("first");
        int kept = scene.Painter.FramesKept;

        scene.Page.MutableNodeOf(scene.Node("t")).SetAttribute("style", "margin:0;color:red");
        scene.Page.Flush();
        scene.Draw("outer");

        // Three of the four: the one that holds a frame is painted every time.
        Assert.Equal(kept + 3, scene.Painter.FramesKept);
    }
}
