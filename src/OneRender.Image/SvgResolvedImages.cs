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

    // Documents whose pictures were all there, so that each is written once; and each picture's PNG.
    private static readonly ConditionalWeakTable<string, string> s_embedded = new();
    private static readonly ConditionalWeakTable<RgbaImage, string> s_urls = new();

    internal static string Embed(string markup, IImageResolver images)
    {
        if (!SvgImageRefs.MayName(markup))
        {
            return markup;
        }

        if (s_embedded.TryGetValue(markup, out string? done))
        {
            return done;
        }

        ImageHandle?[] handles = SvgImageRefs.Handles(markup);
        if (handles.Length == 0)
        {
            return markup;
        }

        List<(int Start, int Length)> hrefs = SvgImageRefs.Hrefs(markup);
        StringBuilder? sb = null;
        int copied = 0, budget = MaxEmbeddedChars;
        bool complete = true;
        for (int i = 0; i < hrefs.Count && i < handles.Length; i++)
        {
            if (handles[i] is not { } handle)
            {
                continue;
            }

            if (images.Resolve(handle) is not { } image)
            {
                complete = false;
                continue;
            }

            // A PNG of noise is a little over its pixels, and base64 a third more: what cannot fit is not encoded.
            if (image.Pixels.Length > budget)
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
        if (complete)
        {
            s_embedded.AddOrUpdate(markup, result);
        }

        return result;
    }

    private static string Encode(RgbaImage image) => "data:image/png;base64," + Convert.ToBase64String(image.ToPng());
}
