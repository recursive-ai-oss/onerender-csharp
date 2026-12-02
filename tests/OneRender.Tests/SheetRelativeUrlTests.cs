using System.IO;
using System.Text;
using OneImage;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Style;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// CSS Values 4 §4.5.1: a relative <c>url()</c> in a style sheet is relative to that sheet; inline <c>&lt;style&gt;</c> and
/// <c>style=""</c> are relative to the document.
/// </summary>
public class SheetRelativeUrlTests
{
    private const string Doc = "http://host/site/pages/doc.html";

    private static byte[] RedPng()
    {
        string file = Path.Combine(Path.GetTempPath(), "onerender-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var px = new Rgba32[16];
            Array.Fill(px, new Rgba32(255, 0, 0, 255));
            OneImage.Image.FromPixels<Rgba32>(px, 4, 4).Save(file);
            return File.ReadAllBytes(file);
        }
        finally
        {
            File.Delete(file);
        }
    }

    private sealed class Host
    {
        private readonly Dictionary<string, byte[]> _files = new(StringComparer.Ordinal);
        public List<string> Requested { get; } = [];

        public Host Add(string address, string text) => Add(address, Encoding.UTF8.GetBytes(text));

        public Host Add(string address, byte[] bytes)
        {
            _files[address] = bytes;
            return this;
        }

        public byte[]? Load(string address)
        {
            Requested.Add(address);
            return _files.TryGetValue(address, out byte[]? b) ? b : null;
        }
    }

    private static RgbaImage Render(string html, Host host) =>
        HtmlRender.ToImage(html, new HtmlRenderOptions { Width = 60, Height = 40, BaseUrl = Doc, Resources = host.Load });

    private static bool IsRed(RgbaImage img, int x, int y) => img.Pixels[((y * img.Width) + x) * 4] > 240 && img.Pixels[(((y * img.Width) + x) * 4) + 1] < 20;

    private const string Page = "<!DOCTYPE html><html><head>{0}</head><body style='margin:0'><div class=bg style='{1}'></div></body></html>";

    private static string Html(string head, string style = "") => Page.Replace("{0}", head, StringComparison.Ordinal).Replace("{1}", style, StringComparison.Ordinal);

    [Fact]
    public void ALinkedSheetInASubdirectoryResolvesAgainstItself()
    {
        var host = new Host()
            .Add("http://host/site/styles/deep/s.css", ".bg{width:20px;height:20px;background-image:url(\"../../img/red.png\")}")
            .Add("http://host/site/img/red.png", RedPng());
        RgbaImage img = Render(Html("<link rel=stylesheet href='../styles/deep/s.css'>"), host);
        Assert.Contains("http://host/site/img/red.png", host.Requested);
        Assert.DoesNotContain("http://host/site/pages/../../img/red.png", host.Requested);
        Assert.True(IsRed(img, 5, 5));
    }

    [Fact]
    public void TheBackgroundShorthandInASheetResolvesAgainstItself()
    {
        var host = new Host()
            .Add("http://host/site/styles/deep/s.css", ".bg{width:20px;height:20px;background:url(../../img/red.png)}")
            .Add("http://host/site/img/red.png", RedPng());
        RgbaImage img = Render(Html("<link rel=stylesheet href='../styles/deep/s.css'>"), host);
        Assert.Contains("http://host/site/img/red.png", host.Requested);
        Assert.True(IsRed(img, 5, 5));
    }

    [Fact]
    public void InlineStyleElementAndStyleAttributeResolveAgainstTheDocument()
    {
        var host = new Host().Add("http://host/site/pages/red.png", RedPng());
        RgbaImage fromElement = Render(Html("<style>.bg{width:20px;height:20px;background-image:url(red.png)}</style>"), host);
        Assert.True(IsRed(fromElement, 5, 5));
        Assert.NotEmpty(host.Requested);
        Assert.All(host.Requested, r => Assert.Equal("http://host/site/pages/red.png", r));

        host.Requested.Clear();
        RgbaImage fromAttribute = Render(Html("", "width:20px;height:20px;background-image:url(red.png)"), host);
        Assert.True(IsRed(fromAttribute, 5, 5));
        Assert.NotEmpty(host.Requested);
        Assert.All(host.Requested, r => Assert.Equal("http://host/site/pages/red.png", r));
    }

    [Fact]
    public void AnImportedSheetResolvesAgainstItsOwnUrl()
    {
        var host = new Host()
            .Add("http://host/site/styles/main.css", "@import url(deep/inner.css);")
            .Add("http://host/site/styles/deep/inner.css", ".bg{width:20px;height:20px;background-image:url(../../img/red.png)}")
            .Add("http://host/site/img/red.png", RedPng());
        RgbaImage img = Render(Html("<link rel=stylesheet href='../styles/main.css'>"), host);
        Assert.Contains("http://host/site/img/red.png", host.Requested);
        Assert.True(IsRed(img, 5, 5));
    }

    [Fact]
    public void AbsoluteUrlsInASheetAreUnchanged()
    {
        var host = new Host()
            .Add("http://host/site/styles/s.css", ".bg{width:20px;height:20px;background-image:url(http://other/x/red.png)}")
            .Add("http://other/x/red.png", RedPng());
        RgbaImage img = Render(Html("<link rel=stylesheet href='../styles/s.css'>"), host);
        Assert.Contains("http://other/x/red.png", host.Requested);
        Assert.True(IsRed(img, 5, 5));
    }

    [Fact]
    public void ListStyleImageInASheetResolvesAgainstItself()
    {
        var host = new Host()
            .Add("http://host/site/styles/deep/s.css", "li{list-style-image:url(../../img/red.png)}")
            .Add("http://host/site/img/red.png", RedPng());
        Render("<!DOCTYPE html><html><head><link rel=stylesheet href='../styles/deep/s.css'></head><body><ul><li>x</li></ul></body></html>", host);
        Assert.Contains("http://host/site/img/red.png", host.Requested);
    }

    [Fact]
    public void BorderImageAndMaskImageInASheetResolveAgainstItself()
    {
        var host = new Host()
            .Add("http://host/site/styles/deep/s.css", ".bg{width:20px;height:20px;border:4px solid;border-image:url(../../img/b.png) 1;mask-image:url(../../img/m.png)}")
            .Add("http://host/site/img/b.png", RedPng())
            .Add("http://host/site/img/m.png", RedPng());
        Render(Html("<link rel=stylesheet href='../styles/deep/s.css'>"), host);
        Assert.Contains("http://host/site/img/b.png", host.Requested);
        Assert.Contains("http://host/site/img/m.png", host.Requested);
    }

    [Fact]
    public void CursorUrlInASheetIsAbsolute()
    {
        var options = new HtmlPageOptions(FontProviders.CreateDefault())
        {
            ViewportWidth = 100,
            ViewportHeight = 100,
            BaseUrl = Doc,
            StylesheetBytes = a => a == "http://host/site/styles/deep/s.css"
                ? Encoding.UTF8.GetBytes("div{height:50px;cursor:url(../../img/c.png) 2 3, pointer}")
                : null,
        };
        var p = InteractivePage.Create("<!DOCTYPE html><html><head><link rel=stylesheet href='../styles/deep/s.css'></head><body style='margin:0'><div></div></body></html>", options);
        Assert.Equal("http://host/site/img/c.png", p.GetCursor(5, 5).Url);

        // The same declaration in a <style> element stays as written, for the host to resolve against the document.
        var inline = InteractivePage.Create("<!DOCTYPE html><html><head><style>div{height:50px;cursor:url(c.png), pointer}</style></head><body style='margin:0'><div></div></body></html>", options);
        Assert.Equal("c.png", inline.GetCursor(5, 5).Url);
    }

    [Fact]
    public void AVariableHoldingAUrlResolvesAgainstTheSheetThatUsesIt()
    {
        // Documented deviation: the cascade substitutes var() before the engine sees the value, so the sheet is the one holding the
        // declaration that uses the variable; for a variable declared and used in one sheet the two agree.
        var host = new Host()
            .Add("http://host/site/styles/deep/s.css", ":root{--u:url(../../img/red.png)}.bg{width:20px;height:20px;background-image:var(--u)}")
            .Add("http://host/site/img/red.png", RedPng());
        RgbaImage img = Render(Html("<link rel=stylesheet href='../styles/deep/s.css'>"), host);
        Assert.Contains("http://host/site/img/red.png", host.Requested);
        Assert.True(IsRed(img, 5, 5));
    }
}
