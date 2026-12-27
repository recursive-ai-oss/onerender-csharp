using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

namespace OneRender.Painting;

// The files an inline svg's image and feImage elements name. The SVG renderer of a backend cannot ask for them, and a backend may only be
// able to turn an ImageHandle into pixels. So the painter looks each address up as it does that of an img, and writes the handles it got at
// the end of the markup: the backend reads the pictures through them, and the markup changes, so is painted again, when one arrives.
internal static class SvgImageRefs
{
    private const string MarkStart = "<!--images:";
    private const string MarkEnd = "-->";

    // The most references of one document that are looked up.
    private const int MaxReferences = 1024;

    internal static bool MayName(string markup) =>
        markup.Contains("<image ", StringComparison.Ordinal) || markup.Contains("<feImage ", StringComparison.Ordinal);

    /// <summary>Where the values of the href attributes of the image and feImage elements are, in document order.</summary>
    internal static List<(int Start, int Length)> Hrefs(string markup)
    {
        var found = new List<(int, int)>();
        for (int tag = markup.IndexOf('<', StringComparison.Ordinal); tag >= 0 && found.Count < MaxReferences; tag = markup.IndexOf('<', tag + 1))
        {
            ReadOnlySpan<char> rest = markup.AsSpan(tag + 1);
            int i = rest.StartsWith("image ", StringComparison.Ordinal) ? tag + 6 : rest.StartsWith("feImage ", StringComparison.Ordinal) ? tag + 8 : -1;
            if (i < 0)
            {
                continue;
            }

            // The attributes of the start tag, each name="value" as the serializer writes them.
            while (i < markup.Length && markup[i] != '>' && found.Count < MaxReferences)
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

                if (markup.AsSpan(i, equals - i).Trim() is "href" or "xlink:href")
                {
                    found.Add((equals + 2, close - equals - 2));
                }

                i = close + 1;
            }
        }

        return found;
    }

    /// <summary>The address to look up for an href value; empty for a fragment of the document itself and for a data URL.</summary>
    internal static string Address(ReadOnlySpan<char> value)
    {
        value = value.Trim();
        if (value.IsEmpty || value[0] == '#' || value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return string.Empty;
        }

        int hash = value.IndexOf('#');
        return (hash < 0 ? value : value[..hash]).ToString().Replace("&amp;", "&", StringComparison.Ordinal);
    }

    // The mark holds one entry per href, in order: the handle, or nothing.
    internal static string Mark(string markup, ReadOnlySpan<ImageHandle?> handles)
    {
        var sb = new StringBuilder(markup, markup.Length + 16 + (handles.Length * 8)).Append(MarkStart);
        for (int i = 0; i < handles.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(',');
            }

            if (handles[i] is { } handle)
            {
                sb.Append(handle.Value.ToString(CultureInfo.InvariantCulture));
            }
        }

        return sb.Append(MarkEnd).ToString();
    }

    // The handles of a marked document; empty when it is not marked. Only a mark after the document's own end is read, where nothing the
    // page wrote can be.
    internal static ImageHandle?[] Handles(string markup)
    {
        int end = markup.EndsWith(Painter.StoredOrientationMark, StringComparison.Ordinal) ? markup.Length - Painter.StoredOrientationMark.Length : markup.Length;
        if (!markup.AsSpan(0, end).EndsWith(MarkEnd, StringComparison.Ordinal))
        {
            return [];
        }

        int start = markup.LastIndexOf(MarkStart, end - 1, StringComparison.Ordinal);
        if (start < 0 || !markup.AsSpan(0, start).EndsWith("</svg>", StringComparison.Ordinal))
        {
            return [];
        }

        string[] parts = markup[(start + MarkStart.Length)..(end - MarkEnd.Length)].Split(',');
        var handles = new ImageHandle?[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (int.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int value))
            {
                handles[i] = new ImageHandle(value);
            }
        }

        return handles;
    }
}

public sealed partial class Painter
{
    private sealed class SvgImages(string[] addresses)
    {
        public readonly string[] Addresses = addresses;
        public readonly ImageHandle?[] Handles = new ImageHandle?[addresses.Length];
        public string? Marked;
    }

    // By document and whether it takes its pictures as stored, so that a frame that changes nothing makes no string.
    private readonly ConditionalWeakTable<string, SvgImages> _svgImages = new();

    private string WithSvgImages(string markup)
    {
        if (_images is null || !SvgImageRefs.MayName(markup))
        {
            return markup;
        }

        bool stored = markup.EndsWith(StoredOrientationMark, StringComparison.Ordinal);
        if (!_svgImages.TryGetValue(markup, out SvgImages? entry))
        {
            List<(int Start, int Length)> hrefs = SvgImageRefs.Hrefs(markup);
            var addresses = new string[hrefs.Count];
            for (int i = 0; i < addresses.Length; i++)
            {
                addresses[i] = SvgImageRefs.Address(markup.AsSpan(hrefs[i].Start, hrefs[i].Length));
            }

            _svgImages.Add(markup, entry = new SvgImages(addresses));
        }

        bool any = false, changed = false;
        for (int i = 0; i < entry.Addresses.Length; i++)
        {
            ImageHandle? handle = entry.Addresses[i].Length > 0 && TryImage(entry.Addresses[i], out ImageInfo info, stored) ? info.Handle : null;
            any |= handle is not null;
            changed |= handle != entry.Handles[i];
            entry.Handles[i] = handle;
        }

        if (!any)
        {
            return markup;
        }

        if (changed || entry.Marked is null)
        {
            entry.Marked = stored
                ? SvgImageRefs.Mark(markup[..^StoredOrientationMark.Length], entry.Handles) + StoredOrientationMark
                : SvgImageRefs.Mark(markup, entry.Handles);
        }

        return entry.Marked;
    }
}
