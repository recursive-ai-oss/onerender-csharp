using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>An address or a way of loading that changes builds the element it belongs to again, not the page.</summary>
public class ResourceAttributeEditTests
{
    // The image a picture's img shows is the one its source names, as a host that reads the picture chooses it.
    private sealed class Host : IImageSource
    {
        private readonly ImageStore _store = new(a => a.EndsWith("small.png", StringComparison.Ordinal) ? Square(10) : a.EndsWith("big.png", StringComparison.Ordinal) ? Square(30) : null);

        private static byte[] Square(int side) =>
            new RgbaImage(side, side, Enumerable.Range(0, side * side).SelectMany(_ => new byte[] { 0, 128, 0, 255 }).ToArray()).ToPng();

        public bool TryGetImage(string address, out ImageInfo image) => _store.TryGetImage(address, out image);

        public bool TryGetElementSource(Node element, out string address)
        {
            address = element.Parent is { IsElement: true, LocalName: "picture" } picture && picture.FirstChild is { IsElement: true, LocalName: "source" } source
                ? source.GetAttribute("srcset") ?? string.Empty : string.Empty;
            return address.Length > 0;
        }
    }

    [Theory]
    [InlineData("<picture><source id=t><img src=small.png></picture>", "srcset", "big.png")]
    [InlineData("<picture><source id=t srcset=big.png><img src=small.png></picture>", "media", "print")]
    [InlineData("<picture><source id=t srcset=big.png><img src=small.png></picture>", "sizes", "10px")]
    [InlineData("<iframe id=t></iframe>", "src", "a.html")]
    [InlineData("<iframe id=t></iframe>", "srcdoc", "<p>y")]
    [InlineData("<iframe id=t></iframe>", "loading", "lazy")]
    [InlineData("<embed id=t width=40 height=20>", "src", "big.png")]
    [InlineData("<object id=t>none</object>", "data", "big.png")]
    [InlineData("<video id=t></video>", "src", "a.webm")]
    [InlineData("<video id=t></video>", "poster", "big.png")]
    [InlineData("<audio id=t controls></audio>", "src", "a.webm")]
    [InlineData("<input id=t type=image>", "src", "big.png")]
    [InlineData("<script id=t></script>", "src", "a.js")]
    [InlineData("<script id=t style=display:block>s</script>", "loading", "lazy")]
    [InlineData("<div id=t>d</div>", "src", "big.png")]
    [InlineData("<div id=t>d</div>", "srcset", "big.png")]
    [InlineData("<link id=t>", "sizes", "16x16")]
    public void ThePageIsNotBuiltAgain(string markup, string name, string value)
    {
        var host = new Host();
        HtmlPageOptions options = new(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Images = host };
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body><p>before</p>" + markup + "<p>after</p>");
        InteractivePage p = InteractivePage.Create(md, options);
        p.Flush();
        md.Root.QuerySelector("#t")!.SetAttribute(name, value);
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, name + " set", options);
        md.Root.QuerySelector("#t")!.RemoveAttribute(name);
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, name + " removed", options);
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }
}
