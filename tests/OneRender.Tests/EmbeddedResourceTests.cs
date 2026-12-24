using System;
using System.Collections.Generic;
using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// What a host is asked about the addresses of iframe, object and embed: nothing it refused, and no picture for a frame it runs.
public class EmbeddedResourceTests
{
    private sealed class Lookups : IImageSource, IResourceResolver, IFrameHost
    {
        private readonly ImageStore _store = new(_ => new RgbaImage(20, 20, Enumerable.Range(0, 400).SelectMany(_ => new byte[] { 0, 255, 0, 255 }).ToArray()).ToPng());

        public readonly List<(string Method, string Address)> Asked = [];
        public readonly List<string> Gate = [];
        public readonly HashSet<string> Refused = new(StringComparer.Ordinal);

        // The lookups that carried the address, apart from the question whether it may be used.
        public string[] For(string address) => Asked.Where(a => a.Address.EndsWith(address, StringComparison.Ordinal)).Select(a => a.Method).Distinct().ToArray();

        private void Note(string method, string address) => Asked.Add((method, address));

        public bool AllowsEmbeddedResource(Node element, string address)
        {
            Gate.Add(element.LocalName + " " + address);
            return !Refused.Any(r => address.EndsWith(r, StringComparison.Ordinal));
        }

        public bool TryGetImage(string address, out ImageInfo image)
        {
            Note("image", address);
            return _store.TryGetImage(address, out image);
        }

        public bool TryGetImage(string address, bool storedOrientation, out ImageInfo image)
        {
            Note("image", address);
            return _store.TryGetImage(address, storedOrientation, out image);
        }

        public bool TryGetImageRatio(string address, out double ratio)
        {
            Note("ratio", address);
            ratio = 0;
            return false;
        }

        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
        {
            Note("size", source.ToString());
            return ((IResourceResolver)_store).TryGetNaturalSize(kind, source, out width, out height);
        }

        public bool TryGetNaturalRatio(ReplacedKind kind, ReadOnlySpan<char> source, out double ratio)
        {
            Note("size ratio", source.ToString());
            ratio = 0;
            return false;
        }

        public bool TryGetImageAlpha(ReadOnlySpan<char> address, out int width, out int height, out ReadOnlyMemory<byte> alpha)
        {
            Note("alpha", address.ToString());
            width = height = 0;
            alpha = default;
            return false;
        }

        public bool TryGetSvg(string address, out string? svg)
        {
            Note("svg", address);
            svg = null;
            return false;
        }

        public bool TryGetDocument(string address, out string? html)
        {
            Note("document", address);
            html = null;
            return false;
        }

        // Declines every frame.
        public bool TryGetFrame(Node element, double width, double height, out InteractivePage page)
        {
            page = null!;
            return false;
        }
    }

    // Only a resolver, which refuses everything.
    private sealed class Refusing : IResourceResolver
    {
        public int Lookups;

        public bool AllowsEmbeddedResource(Node element, string address) => false;

        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
        {
            Lookups += source.IsEmpty ? 0 : 1;
            width = height = 0;
            return false;
        }

        public bool TryGetDocument(string address, out string? html)
        {
            Lookups++;
            html = null;
            return false;
        }
    }

    private const string Fallback = "<div style='width:10px;height:10px;background:#0f0'></div>";

    private static (MutableDocument Document, InteractivePage Page) Make(string body, Lookups host, bool frames)
    {
        MutableDocument document = MutableDocument.Parse("<!DOCTYPE html><body style='margin:0'>" + body);
        var options = new HtmlPageOptions(FontProviders.CreateDefault())
        {
            Images = host,
            Replaced = host,
            FrameHost = frames ? host : null,
            BaseUrl = "http://site.test/dir/page",
            ViewportWidth = 400,
            ViewportHeight = 600,
        };
        return (document, InteractivePage.Create(document, options));
    }

    // Painted twice; the number of pictures of the second paint.
    private static int Pictures(InteractivePage page)
    {
        var list = new RetainedDisplayList();
        var painter = new Painter();
        page.Repaint(painter, list, new PaintOptions(400, 600) { Images = page.Page.Options.Images });
        page.Repaint(painter, list, new PaintOptions(400, 600) { Images = page.Page.Options.Images });
        int count = 0;
        for (int i = 0; i < list.Current.Count; i++)
        {
            count += list.Current[i].Kind == ItemKind.Image ? 1 : 0;
        }

        return count;
    }

    private static void Set(MutableDocument document, InteractivePage page, string name, string value)
    {
        MutableNode body = document.Root.LastChild.LastChild;
        body.FirstChild.SetAttribute(name, value);
        page.Flush();
    }

    [Theory]
    [InlineData("<iframe src=a.png></iframe>")]
    [InlineData("<iframe src=a.png style='width:auto;height:auto;object-fit:cover;image-orientation:none'></iframe>")]
    [InlineData("<base href='http://other.test/'><iframe src=a.png></iframe>")]
    [InlineData("<iframe srcdoc=\"<iframe src=a.png></iframe>\"></iframe>")]
    public void TheAddressOfAFrameTheHostRunsIsNeverAPicture(string body)
    {
        var host = new Lookups();
        (_, InteractivePage page) = Make(body, host, frames: true);
        Assert.Equal(0, Pictures(page));
        Assert.DoesNotContain(host.For("a.png"), m => m != "document");
        // The frame host declined, so the engine may still ask for it as a document.
        Assert.Contains("document", host.For("a.png"));
    }

    [Fact]
    public void AChangedFrameAddressIsNotAPictureEither()
    {
        var host = new Lookups();
        (MutableDocument document, InteractivePage page) = Make("<iframe src=a.png></iframe>", host, frames: true);
        Pictures(page);
        Set(document, page, "src", "b.png");
        Assert.Equal(0, Pictures(page));
        Assert.DoesNotContain(host.For("b.png"), m => m != "document");
        Assert.Contains("iframe b.png", host.Gate);
    }

    [Theory]
    [InlineData("<iframe src=a.png></iframe>")]
    [InlineData("<object data=a.png></object>")]
    [InlineData("<embed src=a.png>")]
    [InlineData("<iframe srcdoc='<object data=a.png></object>'></iframe>")]
    public void WithoutAFrameHostThePictureIsShown(string body)
    {
        var host = new Lookups();
        (_, InteractivePage page) = Make(body, host, frames: false);
        Assert.Equal(1, Pictures(page));
        Assert.Contains("image", host.For("a.png"));
    }

    [Theory]
    [InlineData("<iframe src=a.png></iframe>", "iframe a.png", false)]
    [InlineData("<iframe src=a.png></iframe>", "iframe a.png", true)]
    [InlineData("<object data=a.png></object>", "object a.png", false)]
    [InlineData("<embed src=a.png>", "embed a.png", false)]
    [InlineData("<object data=a.png></object>", "object a.png", true)]
    [InlineData("<base href='http://other.test/'><object data=a.png></object>", "object http://other.test/a.png", false)]
    [InlineData("<iframe srcdoc='<object data=a.png></object>'></iframe>", "object http://site.test/dir/a.png", false)]
    [InlineData("<iframe srcdoc='<embed src=a.png>'></iframe>", "embed http://site.test/dir/a.png", true)]
    [InlineData("<iframe srcdoc=\"<iframe src=a.png></iframe>\"></iframe>", "iframe http://site.test/dir/a.png", false)]
    public void ARefusedAddressIsLookedUpNowhere(string body, string asked, bool frames)
    {
        var host = new Lookups { Refused = { "a.png" } };
        (_, InteractivePage page) = Make(body, host, frames);
        Assert.Equal(0, Pictures(page));
        Assert.Empty(host.For("a.png"));
        // Once for the box, however often it is painted.
        Assert.Equal([asked], host.Gate);
    }

    [Theory]
    [InlineData("object", "data")]
    [InlineData("embed", "src")]
    [InlineData("iframe", "src")]
    public void TheAnswerIsAskedAgainForANewAddress(string tag, string attribute)
    {
        var host = new Lookups { Refused = { "no.png" } };
        (MutableDocument document, InteractivePage page) = Make($"<{tag} {attribute}=no.png></{tag}>", host, frames: false);
        Assert.Equal(0, Pictures(page));
        Set(document, page, attribute, "yes.png");
        Assert.Equal(1, Pictures(page));
        Set(document, page, attribute, "no.png");
        Assert.Equal(0, Pictures(page));
        Assert.Empty(host.For("no.png"));
        Assert.Equal([$"{tag} no.png", $"{tag} yes.png", $"{tag} no.png"], host.Gate);
    }

    [Fact]
    public void ARefusedObjectShowsItsFallback()
    {
        var host = new Lookups { Refused = { "a.png" } };
        (_, InteractivePage page) = Make("<object data=a.png>" + Fallback + "</object>", host, frames: false);
        var list = new RetainedDisplayList();
        page.Repaint(new Painter(), list, new PaintOptions(400, 600) { Images = page.Page.Options.Images });
        Assert.Contains(Enumerable.Range(0, list.Current.Count), i => list.Current[i].Kind == ItemKind.FillRect && list.Current[i].Paint.Color is { G: > 0.9f, R: < 0.1f });
        Assert.Empty(host.For("a.png"));
    }

    [Theory]
    [InlineData("<iframe src=a.html></iframe>")]
    [InlineData("<object data=a.png></object>")]
    [InlineData("<embed src=a.png>")]
    public void AResolverWithoutAnImageSourceCanRefuse(string body)
    {
        var resolver = new Refusing();
        InteractivePage page = InteractivePage.Create("<!DOCTYPE html>" + body, new HtmlPageOptions(FontProviders.CreateDefault()) { Replaced = resolver });
        Pictures(page);
        Assert.Equal(0, resolver.Lookups);
    }
}
