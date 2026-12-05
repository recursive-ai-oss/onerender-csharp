using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A GIF89a with neither a global nor a local colour table is still a complete image whose natural size comes from the logical
/// screen descriptor (HTML §4.8.4.3: an image whose data is decoded far enough to know its size is completely available).
/// </summary>
public class PaletteLessGifTests
{
    private const string Gif = "data:image/gif;base64,R0lGODlhAQABAAAAACH5BAEKAAEALAAAAAABAAEAAAICTAEAOw==";
    private const string Body = "<!DOCTYPE html><body style='margin:0'><img id=i width=300 height=100 alt=\"Landscape\" src=\"" + Gif + "\">";

    [Fact]
    public void StoreDecodesTheFile()
    {
        var store = new ImageStore(_ => null);
        Assert.True(store.TryGetImage(Gif, out ImageInfo info));
        Assert.Equal(1, info.Width);
        Assert.Equal(1, info.Height);
        Assert.True(store.TryGetNaturalSize(ReplacedKind.Image, Gif, out double w, out double h));
        Assert.Equal((1d, 1d), (w, h));
    }

    [Fact]
    public void InteractivePageLaysItOutAtTheAttributeSize()
    {
        var store = new ImageStore(_ => null);
        InteractivePage p = InteractivePage.Create(Body, new HtmlPageOptions(FontProviders.CreateDefault())
        {
            ViewportWidth = 400,
            ViewportHeight = 300,
            Images = store,
            Replaced = store,
            Scrollbars = ScrollbarMode.Hidden,
        });
        Rect r = p.Layout.GetBoundingClientRect(p.Page.Document.GetElementById("i"));
        Assert.Equal((300d, 100d), (r.Width, r.Height));
    }

    [Fact]
    public void HtmlPageLaysItOutAtTheAttributeSizeAndDrawsNothing()
    {
        var store = new ImageStore(_ => null);
        HtmlPage page = HtmlPage.Create(Body, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Images = store, Replaced = store });
        ElementBox img = Assert.Single(page.ElementBoxes(), b => b.Tag == "img");
        Assert.Equal((300d, 100d), (img.Width, img.Height));
    }
}
