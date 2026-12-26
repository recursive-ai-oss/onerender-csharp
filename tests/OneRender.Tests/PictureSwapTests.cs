using System;
using System.Threading;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Text;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// An img whose address changes and whose size comes from the style sheet keeps its box: it is painted again with its new picture and
/// nothing is laid out. Whatever the change, the page stays as a build of the same document makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class PictureSwapTests
{
    // Addresses start with the width of the picture; the height is always 20. "gone" is missing.
    private sealed class Pictures : IImageSource, IResourceResolver
    {
        public readonly ImageStore Store = new(a =>
        {
            if (!int.TryParse(a.Split('.')[0], out int width))
            {
                return null;
            }

            byte[] pixels = new byte[width * 20 * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                (pixels[i], pixels[i + 1], pixels[i + 3]) = ((byte)(a.Length * 30), (byte)width, 255);
            }

            return new RgbaImage(width, 20, pixels).ToPng();
        });

        public bool TryGetImage(string address, out ImageInfo image) => Store.TryGetImage(address, out image);

        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height) =>
            ((IResourceResolver)Store).TryGetNaturalSize(kind, source, out width, out height);
    }

    private static readonly string[] Addresses = ["20.png", "20.again.png", "30.png", "30.again.png", "55.png", "gone", ""];

    private const string Page = "<!DOCTYPE html><style>body{margin:0;font:14px/18px Liberation Sans}.px{width:18px;height:30px}.pc{width:50%;height:30px}"
        + ".w{width:40px}.flex{display:flex;width:200px}.fit{display:inline-block}.abs{position:absolute;width:100%;height:100%}"
        + ".rel{position:relative;width:90px;height:50px}.block{display:block}</style><body>"
        + "<div id=t0><img id=i0 class=px src=20.png> text <img id=i1 src=20.png></div><div class=flex id=t1><img id=i2 class=px src=30.png><img id=i3 class=w src=20.png></div>"
        + "<div class=fit id=t2><img id=i4 class=pc src=20.png></div><div class=rel id=t3><img id=i5 class=abs src=55.png></div><p id=t4><img id=i6 class='px block' src=20.png alt=alt></p>";

    private static (InteractivePage Page, MutableDocument Document, HtmlPageOptions Options) Load(string page)
    {
        var pictures = new Pictures();
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { Images = pictures, Replaced = pictures, ViewportWidth = 500, ViewportHeight = 700 };
        var md = MutableDocument.Parse(page);
        InteractivePage p = InteractivePage.Create(md, options);
        AssertSameAsFresh(p, md, "load", options);
        return (p, md, options);
    }

    [Theory]
    [InlineData("i0")]
    [InlineData("i2")]
    [InlineData("i5")]
    public void ANewPictureInABoxSizedByTheSheetIsOnlyPainted(string id)
    {
        (InteractivePage p, MutableDocument md, HtmlPageOptions options) = Load(Page);
        MutableNode img = Find(md, id);
        foreach (string address in new[] { "30.again.png", "20.png", "55.png" })
        {
            img.SetAttribute("src", address);
            p.Flush();
            Assert.False(p.Page.LastRestyleRelaid, id + " " + address + " was laid out");
            AssertSameAsFresh(p, md, id + " " + address, options);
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
    public void RandomEditsEqualAFreshPage(int seed)
    {
        (InteractivePage p, MutableDocument md, HtmlPageOptions options) = Load(Page);
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var paint = new PaintOptions(options.ViewportWidth, options.ViewportHeight);
        p.Repaint(painter, retained, in paint);
        var random = new Random(seed);
        string[] classes = ["", "px", "pc", "w", "abs", "block", "px block"];
        string[] containers = ["", "flex", "fit", "rel"];
        for (int step = 0; step < 50; step++)
        {
            string where = "seed " + seed + " step " + step;
            for (int edit = random.Next(2) == 0 ? random.Next(2, 5) : 1; edit > 0; edit--)
            {
                MutableNode img = Find(md, "i" + random.Next(7));
                switch (random.Next(10))
                {
                    case 0:
                        img.SetAttribute("class", classes[random.Next(classes.Length)]);
                        break;
                    case 1:
                        Find(md, "t" + random.Next(4)).SetAttribute("class", containers[random.Next(containers.Length)]);
                        break;
                    case 2:
                        Find(md, "t" + random.Next(5)).AppendChild(md.CreateTextNode(" more"));
                        break;
                    case 3:
                        Find(md, "t" + random.Next(5)).AppendChild(img);
                        break;
                    default:
                        img.SetAttribute("src", Addresses[random.Next(Addresses.Length)]);
                        break;
                }
            }

            p.Flush();
            p.Repaint(painter, retained, in paint);
            retained.ClearDamage();
            var full = new RetainedDisplayList();
            new Painter().Paint(p.Page.Fragments, full, paint with { Form = p.Page.Form });
            DisplayList a = retained.Current, b = full.Current;
            Assert.True(a.Count == b.Count, where + ": repainted list length " + a.Count + " vs " + b.Count);
            for (int k = 0; k < a.Count; k++)
            {
                Assert.True(a[k].Kind == b[k].Kind && a[k].ContentHash == b[k].ContentHash && a[k].ContextHash == b[k].ContextHash && a[k].RootBounds == b[k].RootBounds, where + ": item " + k + " " + a[k].Kind);
            }

            AssertSameAsFresh(p, md, where, options);
        }
    }
}
