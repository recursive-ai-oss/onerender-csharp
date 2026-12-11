using OneRender.Image;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>The built-in controls of a media element that has no resource, as Chrome 156 draws them.</summary>
public class MediaNoSourceControlsTests
{
    private static string Texts(string html, int width, int height)
    {
        var list = new DisplayList();
        HtmlPage.Create("<!DOCTYPE html><html><head><style>body{margin:8px;font:12px 'Liberation Sans'}audio,video{display:block}</style></head><body>" + html + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = width, ViewportHeight = height }).Paint(list);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.GlyphRun)
            {
                sb.Append(list[i].GlyphRun.Text).Append('|');
            }
        }

        return sb.ToString();
    }

    private static byte Red(RgbaImage img, int x, int y) => img.Pixels[((y * img.Width) + x) * 4];

    [Fact]
    public void AWideAudioBoxWithNoResourceLabelsItZeroOverZero()
    {
        Assert.Equal("0:00 / 0:00|", Texts("<audio controls></audio>", 340, 80));
    }

    [Fact]
    public void ANarrowAudioBoxWithNoResourceShowsOnlyTheTime()
    {
        // Under about 215 px Chrome decides at random whether a duration shows, so it is left out.
        Assert.Equal("0:00|", Texts("<audio controls style='width:200px'></audio>", 340, 80));
    }

    [Fact]
    public void TheOverflowButtonOfAnAudioBoxWithNoResourceIsNotDimmed()
    {
        RgbaImage img = HtmlRender.ToImage("<!DOCTYPE html><html><body style='margin:8px'><audio controls style='display:block'></audio></body></html>", new HtmlRenderOptions { Width = 340, Height = 80 });
        // The three dots sit in the last 40 px of the 300 px pill; at full strength they are black, dimmed they would be a light grey.
        byte darkest = 255;
        for (int y = 10; y < 62; y++)
        {
            for (int x = 268; x < 306; x++)
            {
                darkest = Math.Min(darkest, Red(img, x, y));
            }
        }

        Assert.True(darkest < 40, "darkest red value " + darkest);
    }

    [Fact]
    public void AVideoShorterThanTheScrimShowsTheBottomOfItsRamp()
    {
        // The scrim is 111 px of ramp ending at the bottom of the box; an 80 px box is already dimmed at its top row (#333 under it).
        RgbaImage img = HtmlRender.ToImage("<!DOCTYPE html><html><body style='margin:0'><video controls width=120 height=80></video></body></html>", new HtmlRenderOptions { Width = 130, Height = 90 });
        Assert.True(Red(img, 60, 0) < 48, "top row red value " + Red(img, 60, 0));
        Assert.True(Red(img, 60, 0) > 20);
    }
}
