using System.Threading;
using OneRender.Animation;
using OneRender.Painting;
using OneRender.Image;
using OneRender.Style;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>A cancelled token is noticed inside long stretches of work, not only between them.</summary>
public class CancellationTests
{
    // Cancels when the painter first asks for an image, which is in the middle of painting.
    private sealed class CancelOnImage(CancellationTokenSource source) : IImageSource
    {
        public bool TryGetImage(string address, out ImageInfo image)
        {
            source.Cancel();
            image = default;
            return false;
        }
    }

    private sealed class Frame(string html) : IResourceResolver
    {
        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
        {
            width = height = 0;
            return false;
        }

        public bool TryGetDocument(string address, out string? document)
        {
            document = html;
            return true;
        }
    }

    [Fact]
    public void PaintingANestedDocumentSeesTheToken()
    {
        using var source = new CancellationTokenSource();
        var rows = new System.Text.StringBuilder("<!DOCTYPE html><p style='background-image:url(a.png)'>a</p>");
        for (int i = 0; i < 2000; i++)
        {
            rows.Append("<div style='background:red'>b</div>");
        }

        HtmlPage page = HtmlPage.Create("<!DOCTYPE html><iframe src=a.html></iframe>", new HtmlPageOptions(FontProviders.CreateDefault())
        {
            ViewportWidth = 400,
            ViewportHeight = 300,
            Replaced = new Frame(rows.ToString()),
            Images = new CancelOnImage(source),
            BaseUrl = "http://host/page.html",
        });

        Assert.Throws<OperationCanceledException>(() => page.Paint(new DisplayList(), null, source.Token));
    }

    [Fact]
    public void WorkingOutAnimationsSeesTheToken()
    {
        HtmlPage page = HtmlPage.Create("<!DOCTYPE html><p>a</p>", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        var controller = new AnimationController { Cancellation = new CancellationToken(canceled: true) };

        Assert.Throws<OperationCanceledException>(() => controller.Recalc(page.Styled, null, 0));
    }
}
