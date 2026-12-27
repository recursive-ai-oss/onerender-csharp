using System.Runtime.CompilerServices;
using System.Text;
using OneRender.Painting;

namespace OneRender.Image;

// The pictures an inline svg names, for a resolver that is not an ImageStore: it gives pixels by handle, so each is written into the
// document as a PNG, through the handles the painter left at its end.
internal static class SvgResolvedImages
{
    // The most characters of embedded pictures one document may take, as for an ImageStore.
    private const int MaxEmbeddedChars = 16 * 1024 * 1024;

    // Each document with the pictures that were written into it, so that it is written once while they stay; and each picture's PNG.
    private static readonly ConditionalWeakTable<string, Written> s_embedded = new();
    private static readonly ConditionalWeakTable<RgbaImage, string> s_urls = new();

    private sealed record Written(RgbaImage?[] Pictures, string Document);

    internal static string Embed(string markup, ReadOnlySpan<ImageHandle?> handles, IImageResolver images)
    {
        int count = handles.Length;
        if (count == 0)
        {
            return markup;
        }

        if (s_embedded.TryGetValue(markup, out Written? done) && done.Pictures.Length == count && Unchanged(done.Pictures, handles, images))
        {
            return done.Document;
        }

        var pictures = new RgbaImage?[count];
        List<(int Start, int Length)> hrefs = SvgImageRefs.Hrefs(markup);
        StringBuilder? sb = null;
        int copied = 0, budget = MaxEmbeddedChars;
        for (int i = 0; i < count; i++)
        {
            // A PNG of noise is a little over its pixels, and base64 a third more: what cannot fit is not encoded.
            if (handles[i] is not { } handle || (pictures[i] = images.Resolve(handle)) is not { } image || i >= hrefs.Count || image.Pixels.Length > budget)
            {
                continue;
            }

            string url = s_urls.GetValue(image, Encode);
            if (url.Length > budget)
            {
                continue;
            }

            budget -= url.Length;
            (int start, int length) = hrefs[i];
            (sb ??= new StringBuilder(markup.Length + url.Length)).Append(markup, copied, start - copied).Append(url);
            copied = start + length;
        }

        string result = sb is null ? markup : sb.Append(markup, copied, markup.Length - copied).ToString();
        s_embedded.AddOrUpdate(markup, new Written(pictures, result));
        return result;
    }

    private static bool Unchanged(RgbaImage?[] pictures, ReadOnlySpan<ImageHandle?> handles, IImageResolver images)
    {
        for (int i = 0; i < pictures.Length; i++)
        {
            if (!ReferenceEquals(pictures[i], handles[i] is { } handle ? images.Resolve(handle) : null))
            {
                return false;
            }
        }

        return true;
    }

    private static string Encode(RgbaImage image) => "data:image/png;base64," + Convert.ToBase64String(image.ToPng());
}
