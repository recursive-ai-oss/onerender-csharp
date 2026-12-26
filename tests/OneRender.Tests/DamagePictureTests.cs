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
/// A window keeps its picture and draws only the damaged areas of it again. Through animations, scrolling, frames, pictures that
/// arrive and sticky and fixed boxes, that picture is pixel for pixel the one of a fresh paint.
/// </summary>
public class DamagePictureTests
{
    private const int W = 240, H = 200;

    private static byte[] Png(int w, int h, int tint)
    {
        var rng = new Random((tint * 1000) + w);
        byte[] pixels = new byte[w * h * 4];
        rng.NextBytes(pixels);
        for (int i = 3; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
        }

        return new RgbaImage(w, h, pixels).ToPng();
    }

    private sealed class Host : IFrameHost
    {
        public InteractivePage? Frame;

        public bool TryGetFrame(Node element, double width, double height, out InteractivePage page)
        {
            page = Frame!;
            page.Resize(width, height);
            return true;
        }
    }

    private const string Markup = "<!DOCTYPE html><style>body{margin:0;font:13px Liberation Sans}"
        + "#top{position:sticky;top:0;height:14px;background:#cde}#fix{position:fixed;right:3px;bottom:3px;width:30px;height:20px;background:#a3c8}"
        + "@keyframes m{to{transform:translateX(70.5px)}}@keyframes o{to{opacity:.2}}@keyframes c{to{background-color:#f40}}"
        + ".m{width:14.3px;height:9px;background:#08f;animation:m 1.3s linear infinite alternate}.o{width:40px;height:11px;background:#262;animation:o 1.7s infinite alternate}"
        + ".c{width:40px;height:8px;background-color:#880;animation:c 2.1s infinite alternate}"
        + "#s{height:47.5px;overflow:auto;margin:0 3.3px}#s div{height:13.3px}.tile{width:150.5px;height:31.3px;margin:2.7px;background:url(t) 1.3px 2px/13.3px 9.1px}"
        + ".cone{width:100px;height:40px;background:conic-gradient(red,blue)}iframe{display:block;border:0;width:88.7px;height:40.5px}</style>"
        + "<div id=top>top</div><div class=m></div><p id=p style='margin:2px'>words here</p><img id=i src=a style='width:37.3px;height:23.7px'><img src=b><div class=tile></div>"
        + "<div id=s><div>one</div><div class=m></div><div>two <img src=c></div><div class=tile></div><div>three</div><div class=o></div><div>four</div></div>"
        + "<iframe id=f></iframe><div class=cone></div><div class=o></div><div style='height:260px'></div><div class=m></div><div class=c></div><img src=d><div class=tile></div><div style='height:90px'></div><div id=fix></div>";

    private const string Inner = "<!DOCTYPE html><style>body{margin:0;font:11px Liberation Sans;background:#eee}@keyframes m{to{transform:translateX(50px)}}"
        + "div{width:9.5px;height:7px;background:#c06;animation:m 900ms linear infinite alternate}</style><p id=p style='margin:0'>deep <img src=e width=17 height=9></p><div></div>";

    [Theory]
    [InlineData(1, 1.0)]
    [InlineData(2, 1.25)]
    [InlineData(3, 1.5)]
    [InlineData(4, 2.0)]
    [InlineData(5, 1.25)]
    [InlineData(6, 1.5)]
    public void WhatIsDrawnFromDamageAloneIsAFreshPaint(int seed, double dpr)
    {
        var rng = new Random(seed);
        var bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["a"] = Png(19, 13, 1) };
        var store = new ImageStore(a => bytes.GetValueOrDefault(a));
        var fonts = FontProviders.CreateDefault();
        var host = new Host();
        var options = new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H, DevicePixelRatio = dpr, FrameHost = host, Images = store, Replaced = store, Scrollbars = Layout.ScrollbarMode.Hidden };
        var motion = new InteractionOptions { AnimationStartTime = 0 };
        host.Frame = InteractivePage.Create(MutableDocument.Parse(Inner), options, motion);
        InteractivePage page = InteractivePage.Create(MutableDocument.Parse(Markup), options, motion);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        int width = (int)(W * dpr), height = (int)(H * dpr);
        var picture = new RgbaImage(width, height, new byte[width * height * 4]);
        var raster = new RasterOptions { Background = PaintColor.White, Images = store, DevicePixelRatio = (float)dpr };
        var painting = new PaintOptions(W, H) { Scroll = page.Page.Scroll, Images = store, Fonts = fonts, DevicePixelRatio = dpr };
        Node Node(string id) => page.Page.Document.GetElementById(id);
        double time = 0;

        void Draw(string where)
        {
            painter.PatchScroll(list);
            page.Repaint(painter, list, painting);
            DisplayListRasterizer.RenderDamage(list.Current, picture, list.Damage, raster);
            list.ClearDamage();
            PaintOptions framed = painting with { Frames = page.Page.NestedFrames, Form = page.Page.Form, Editing = page.Page.Form.ActiveView, HostEditing = page.Page.Form.HostView };
            var fresh = new RetainedDisplayList();
            new Painter().Paint(page.Page.Fragments, fresh, in framed);
            byte[] expected = DisplayListRasterizer.Render(fresh.Current, width, height, raster).Pixels;
            int wrong = 0, worst = 0, at = 0;
            for (int i = 0; i < expected.Length; i++)
            {
                int d = Math.Abs(expected[i] - picture.Pixels[i]);
                if (d != 0)
                {
                    wrong++;
                    at = d > worst ? i / 4 : at;
                    worst = Math.Max(worst, d);
                }
            }

            // One level is left alone: coverage of a slanted or scaled edge is worked out from coordinates of the region, and rounds
            // another way than those of the whole now and then.
            Assert.True(worst <= 1, $"{where}: {wrong} channels differ, by up to {worst}, at {at % width},{at / width}");
        }

        picture.Pixels.AsSpan().Fill(byte.MaxValue);
        Draw("first");
        for (int step = 0; step < 120; step++)
        {
            string what = "";
            for (int n = rng.Next(1, 4); n > 0; n--)
            {
                switch (rng.Next(9))
                {
                    case 0 or 1:
                        time += rng.Next(1, 700);
                        page.Advance(time);
                        host.Frame.Advance(time);
                        what += $" time {time}";
                        break;
                    case 2:
                        double y = rng.Next(4) == 0 ? 0 : rng.Next(500);
                        page.Page.Scroll.SetViewportOffset(0, y);
                        what += $" page {y}";
                        break;
                    case 3:
                        double by = rng.Next(90);
                        page.ScrollTo(Node("s"), new ScrollToOptions { Top = by });
                        what += $" box {by}";
                        break;
                    case 4:
                        string address = ((char)('a' + rng.Next(5))).ToString();
                        string tile = rng.Next(4) == 0 ? "t" : address;
                        bytes[tile] = Png(tile == "t" ? 7 : 11 + rng.Next(30), 13, rng.Next(9));
                        store.Forget(tile);
                        page.ImageAvailable();
                        host.Frame.ImageAvailable();
                        page.InvalidateFrame(Node("f"));
                        what += $" got {tile}";
                        break;
                    case 5:
                        host.Frame.MutableNodeOf(host.Frame.Page.Document.GetElementById("p")).SetInnerHtml("deep " + rng.Next(100));
                        host.Frame.Flush();
                        what += " frame text";
                        break;
                    case 6:
                        page.MutableNodeOf(Node("p")).SetInnerHtml(rng.Next(3) == 0 ? "a<br>b" : "words " + rng.Next(100));
                        page.Flush();
                        what += " text";
                        break;
                    case 7:
                        string style = rng.Next(5) switch { 0 => "display:none", 1 => "opacity:.5", 2 => "transform:scale(1.1)", 3 => "margin-left:7.5px", _ => "" };
                        string id = rng.Next(3) switch { 0 => "f", 1 => "s", _ => "i" };
                        page.MutableNodeOf(Node(id)).SetAttribute("style", style);
                        page.Flush();
                        what += $" {id} '{style}'";
                        break;
                    default:
                        page.HandlePointer(new PointerInput { Action = PointerAction.Move, X = rng.Next(W), Y = rng.Next(H), Time = time });
                        what += " pointer";
                        break;
                }
            }

            Draw($"step {step}:{what}");
        }
    }
}
