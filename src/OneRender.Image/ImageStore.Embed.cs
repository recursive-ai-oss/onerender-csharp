using System.Runtime.CompilerServices;
using System.Text;
using OneRender.Painting;

namespace OneRender.Image;

// An inline svg's image and feImage elements name files the SVG renderer cannot ask for: it reads data: URLs only. The bytes come from the
// same lookup as those of img elements and are written into the document it is given.
public sealed partial class ImageStore
{
    // The most characters of embedded files one document may take.
    private const int MaxEmbeddedChars = 16 * 1024 * 1024;

    // Documents whose files were all there, so that each is read once and the same string is drawn again.
    private readonly ConditionalWeakTable<string, string> _embedded = new();

    /// <summary>The document with the files its image and feImage elements name written into it; the same string when it names none.</summary>
    internal string EmbedSvgImages(string markup)
    {
        if (!markup.Contains("<image", StringComparison.Ordinal) && !markup.Contains("<feImage", StringComparison.Ordinal))
        {
            return markup;
        }

        if (_embedded.TryGetValue(markup, out string? done))
        {
            return done;
        }

        StringBuilder? sb = null;
        int copied = 0, budget = MaxEmbeddedChars;
        bool complete = true;
        bool stored = markup.EndsWith(Painter.StoredOrientationMark, StringComparison.Ordinal);
        for (int tag = markup.IndexOf('<', StringComparison.Ordinal); tag >= 0; tag = markup.IndexOf('<', tag + 1))
        {
            ReadOnlySpan<char> rest = markup.AsSpan(tag + 1);
            int name = rest.StartsWith("image ", StringComparison.Ordinal) ? 5 : rest.StartsWith("feImage ", StringComparison.Ordinal) ? 7 : 0;
            if (name == 0)
            {
                continue;
            }

            // The attributes of the start tag, each name="value" as the serializer writes them.
            int i = tag + 1 + name;
            while (i < markup.Length && markup[i] != '>')
            {
                int equals = markup.IndexOf('=', i);
                if (equals < 0 || equals + 1 >= markup.Length || markup[equals + 1] is not ('"' or '\''))
                {
                    break;
                }

                int close = markup.IndexOf(markup[equals + 1], equals + 2);
                if (close < 0)
                {
                    break;
                }

                ReadOnlySpan<char> attribute = markup.AsSpan(i, equals - i).Trim();
                if (attribute is "href" or "xlink:href" && !TryEmbed(markup.AsSpan(equals + 2, close - equals - 2), stored, ref budget, out string? data, ref complete)
                    && data is not null)
                {
                    (sb ??= new StringBuilder(markup.Length + data.Length)).Append(markup, copied, equals + 2 - copied).Append(data);
                    copied = close;
                }

                i = close + 1;
            }
        }

        string result = sb is null ? markup : sb.Append(markup, copied, markup.Length - copied).ToString();
        if (complete)
        {
            _embedded.AddOrUpdate(markup, result);
        }

        return result;
    }

    // False when the reference is to be replaced by data; true when it stays as written.
    private bool TryEmbed(ReadOnlySpan<char> value, bool stored, ref int budget, out string? data, ref bool complete)
    {
        data = null;
        value = value.Trim();
        if (value.IsEmpty || value[0] == '#' || value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        int hash = value.IndexOf('#');
        string address = (hash < 0 ? value : value[..hash]).ToString().Replace("&amp;", "&", StringComparison.Ordinal);
        byte[]? bytes = _resources(ResourceAddress.Resolve(_baseUrl, address)) ?? _resources(address);
        if (bytes is null)
        {
            complete = false;
            return true;
        }

        string? type = bytes switch
        {
            [0x89, (byte)'P', ..] => "image/png",
            [0xFF, 0xD8, ..] => "image/jpeg",
            [(byte)'G', (byte)'I', (byte)'F', ..] => "image/gif",
            [(byte)'R', (byte)'I', (byte)'F', (byte)'F', ..] => "image/webp",
            [(byte)'B', (byte)'M', ..] => "image/bmp",
            _ => SvgMarkup.LooksLikeSvg(bytes) ? "image/svg+xml" : null,
        };
        if (type is null || (bytes.Length + 2L) / 3 * 4 > budget)
        {
            return true;
        }

        if (stored && type == "image/jpeg")
        {
            bytes = WithoutExif(bytes);
        }

        data = "data:" + type + ";base64," + Convert.ToBase64String(bytes);
        budget -= data.Length;
        return false;
    }

    // The file without its Exif segments, so that the renderer draws the pixels as stored (ITU-T T.81 section B.1: a segment is FF,
    // a marker and a length that counts itself; the header ends at the first scan).
    private static byte[] WithoutExif(byte[] jpeg)
    {
        var kept = new System.IO.MemoryStream(jpeg.Length);
        kept.Write(jpeg, 0, 2);
        int i = 2;
        while (i + 4 <= jpeg.Length && jpeg[i] == 0xFF && jpeg[i + 1] != 0xDA)
        {
            int end = i + 2 + ((jpeg[i + 2] << 8) | jpeg[i + 3]);
            if (end < i + 4 || end > jpeg.Length)
            {
                break;
            }

            if (!(jpeg[i + 1] == 0xE1 && jpeg.AsSpan(i + 4, end - i - 4).StartsWith("Exif"u8)))
            {
                kept.Write(jpeg, i, end - i);
            }

            i = end;
        }

        kept.Write(jpeg, i, jpeg.Length - i);
        return kept.ToArray();
    }
}
