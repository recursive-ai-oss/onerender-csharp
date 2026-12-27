using System.Linq;
using System.Text;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>An SVG file shown in part through the fragment of its address (SVG 2 section 16.3; Selectors 4 section 9.3, :target).</summary>
public sealed class SvgImageFragmentTests
{
    // Parts shown through :target only: a red square at the left and a blue one at the right.
    private const string Sprite = "<svg xmlns='http://www.w3.org/2000/svg' width='40' height='20'><style>.x\\:target{fill:lime} svg>[id]{display:none} svg>[id]:target{display:inline}</style>"
        + "<rect id='a' width='20' height='20' fill='#f00'/><rect id='b' x='20' width='20' height='20' fill='#00f'/></svg>";

    // Two views of one drawing: its left half red, its right half blue.
    private const string Views = "<svg xmlns='http://www.w3.org/2000/svg' width='20' height='20' viewBox='0 0 40 20' preserveAspectRatio='none'><view id='right' viewBox='20 0 20 20'/>"
        + "<rect width='20' height='20' fill='#f00'/><rect x='20' width='20' height='20' fill='#00f'/></svg>";

    private const string Red = "255,0,0", Blue = "0,0,255", White = "255,255,255";

    private static byte[]? Files(string address) => address switch
    {
        "http://t/s.svg" => Encoding.UTF8.GetBytes(Sprite),
        "http://t/v.svg" => Encoding.UTF8.GetBytes(Views),
        _ => null,
    };

    private static RgbaImage Render(string body, Func<string, byte[]?>? files = null) => HtmlRender.ToImage(
        "<body style='margin:0;font-size:0'>" + body,
        new HtmlRenderOptions { Width = 120, Height = 60, BaseUrl = "http://t/page.html", Resources = files ?? Files });

    private static string At(RgbaImage image, int x, int y)
    {
        int o = ((y * image.Width) + x) * 4;
        return image.Pixels[o] + "," + image.Pixels[o + 1] + "," + image.Pixels[o + 2];
    }

    [Theory]
    [InlineData("<img src='s.svg#{0}'>")]
    [InlineData("<div style='width:40px;height:20px;background:url(s.svg#{0}) no-repeat'></div>")]
    [InlineData("<div style='width:40px;height:20px;background:rgb({1});mask:url(s.svg#{0}) no-repeat'></div>")]
    [InlineData("<div style='width:40px;height:20px;background:rgb({1});mask:url(http://t/s.svg#{0}) no-repeat'></div>")]
    [InlineData("<div style='display:inline-block;content:url(s.svg#{0})'></div>")]
    public void TheNamedPartIsShown(string body)
    {
        foreach ((string name, int shown, int hidden, string colour) in new[] { ("a", 10, 30, Red), ("b", 30, 10, Blue) })
        {
            RgbaImage image = Render(string.Format(System.Globalization.CultureInfo.InvariantCulture, body, name, colour));
            Assert.Equal(colour, At(image, shown, 10));
            Assert.Equal(White, At(image, hidden, 10));
        }
    }

    [Fact]
    public void AListMarkerAndABorderImageShowTheNamedPart()
    {
        RgbaImage marker = Render("<ul style='margin:0;padding:0 0 0 60px;font-size:16px;list-style-image:url(s.svg#a)'><li></li></ul>");
        RgbaImage border = Render("<div style='width:20px;height:20px;border:10px solid transparent;border-image:url(s.svg#b) 0 0 0 100% fill / 0 0 0 40px stretch'></div>");
        Assert.Contains(Enumerable.Range(0, 60 * 30), i => At(marker, i % 60, i / 60) == Red);
        Assert.Contains(Enumerable.Range(0, 40 * 40), i => At(border, i % 40, i / 40) == Blue);
    }

    [Fact]
    public void PartsOfOneFileAreNotMixedUpAndTheFileIsAskedForOnce()
    {
        var asked = new List<string>();
        RgbaImage image = Render("<img src='s.svg#a'><br><img src='s.svg#b'><br><img src='s.svg#none'>", a =>
        {
            asked.Add(a);
            return a.StartsWith("http://t/s.svg", StringComparison.Ordinal) ? Encoding.UTF8.GetBytes(Sprite) : null;
        });
        Assert.Equal((Red, White, White, Blue), (At(image, 10, 10), At(image, 30, 10), At(image, 10, 30), At(image, 30, 30)));
        Assert.Equal((White, White), (At(image, 10, 50), At(image, 30, 50)));
        Assert.Single(asked);
    }

    [Theory]
    [InlineData("v.svg", Red, Blue)]
    [InlineData("v.svg#right", Blue, Blue)]
    [InlineData("v.svg#svgView(viewBox(0,0,20,20))", Red, Red)]
    public void AViewChoosesTheViewBox(string source, string left, string right)
    {
        RgbaImage image = Render("<img src='" + source + "'>");
        Assert.Equal((left, right), (At(image, 5, 10), At(image, 15, 10)));
    }

    [Theory]
    [InlineData("data:image/svg+xml;base64,{0}#b")]
    [InlineData("data:image/svg+xml,{1}#b")]
    public void ADataAddressTakesAFragment(string form)
    {
        string source = string.Format(System.Globalization.CultureInfo.InvariantCulture, form, Convert.ToBase64String(Encoding.UTF8.GetBytes(Sprite)), Uri.EscapeDataString(Sprite));
        RgbaImage image = Render("<img src=\"" + source + "\">");
        Assert.Equal((White, Blue), (At(image, 10, 10), At(image, 30, 10)));
    }

    [Fact]
    public void ForgettingTheFileDropsEveryPartOfIt()
    {
        byte[]? held = null;
        var store = new ImageStore(_ => held, "http://t/");
        Assert.False(store.TryGetImage("s.svg#a", out _));
        held = Encoding.UTF8.GetBytes(Sprite);
        store.Forget("s.svg");
        Assert.True(store.TryGetImage("s.svg#a", out _));
        held = null;
        store.Forget("http://t/s.svg#b");
        Assert.False(store.TryGetImage("s.svg#a", out _));
    }

    [Fact]
    public void ThePartsOfOneLargeFileHaveALimit()
    {
        string large = Sprite.Replace("</svg>", "<!--" + new string('x', 1 << 20) + "--></svg>", StringComparison.Ordinal);
        var file = new SvgFile(large);
        int parts = 0;
        while (parts < 1000 && file.Show("a")!.Fragment is not null)
        {
            parts++;
        }

        Assert.Equal((int)(SvgFile.MaxPartCharacters / large.Length), parts);
    }
}
