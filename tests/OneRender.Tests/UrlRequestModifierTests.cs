using System;
using System.Collections.Generic;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using OneRender.Text;
using OneRender.Tests.Text;
using Xunit;

namespace OneRender.Tests;

// url() request modifiers (CSS Values 5): the host names the file as modified, and computed values keep what was written.
public class UrlRequestModifierTests
{
    private sealed class Host : IImageSource, IFontResourceResolver
    {
        public readonly List<string> Asked = [];

        public string AddressWithModifiers(string address, in UrlRequestModifiers modifiers) =>
            modifiers.CrossOrigin + "," + modifiers.Integrity + "," + modifiers.ReferrerPolicy + "|" + address;

        public bool TryGetImage(string address, out ImageInfo image)
        {
            Asked.Add(address);
            image = default;
            return false;
        }

        public byte[]? LoadFont(string url, string? baseUrl)
        {
            Asked.Add(url);
            return null;
        }
    }

    [Fact]
    public void TheHostIsAskedByItsOwnKeyAndTheComputedValueKeepsTheAddress()
    {
        var host = new Host();
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><style>#a { width: 9px; height: 9px; background-image: url('a.png' cross-origin(anonymous) integrity('x') referrer-policy(origin)) }"
            + " #b { width: 9px; height: 9px; background-image: url('b.png') }</style><div id=a></div><div id=b></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 100, ViewportHeight = 100, Images = host });
        p.Page.Paint(new DisplayList());

        Assert.Contains("anonymous,x,origin|a.png", host.Asked);
        Assert.Contains("b.png", host.Asked);
        Assert.DoesNotContain("a.png", host.Asked);
        Assert.Equal(
            "url(\"a.png\" cross-origin(anonymous) integrity(\"x\") referrer-policy(origin))",
            p.GetResolvedValue(Ix.Id(p, "a"), "background-image"));
    }

    [Fact]
    public void AFontSourceWithModifiersIsLoadedByTheHostKey()
    {
        var host = new Host();
        var catalog = new FontCatalog(host);
        catalog.AddFontFace(TestFonts.Rule("f", "url('f.ttf' cross-origin(use-credentials)) format('truetype')"));
        _ = catalog.Resolve(TestFonts.Request("f")).PrimaryFace;

        Assert.Equal(["use-credentials,,|https://example.test/css/f.ttf"], host.Asked);
    }
}
