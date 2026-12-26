using System.Buffers;
using System.Globalization;
using System.Linq;
using System.Text;
using OneImage.Svg;
using OneRender.Text;

namespace OneRender.Image;

// The host's installed fonts for the text of an SVG document: the SVG text engine does its own font matching and knows only the files it
// is given. The host's provider is asked, as for HTML text, for the characters the packaged fonts lack and for emoji.
internal static class SvgSystemFonts
{
    private const int MaxCharacters = 256;
    private const int MaxFaces = 6;
    private const int MaxOptions = 4;

    internal readonly record struct Face(SystemFontFace File, bool Emoji);

    private static Lazy<OneFont.FontFace[]> s_packaged = NewPackaged();
    private static readonly List<(bool Inline, int Packages, Face[] Faces, OneImage.LoadOptions Options)> s_options = [];
    private static readonly Lock s_lock = new();

    private static Lazy<OneFont.FontFace[]> NewPackaged() => new(LoadPackaged, LazyThreadSafetyMode.ExecutionAndPublication);

    // Lets go of the parsed fonts; a drawing that holds them goes on with them.
    internal static void Release()
    {
        Volatile.Write(ref s_packaged, NewPackaged());
        lock (s_lock)
        {
            s_options.Clear();
            s_options.TrimExcess();
        }
    }

    // Whether a document has characters outside ASCII, written out or as character references: only those can need another font.
    internal static bool BeyondAscii(string markup) => markup.AsSpan().ContainsAnyExceptInRange((char)0, (char)0x7F) || markup.Contains("&#", StringComparison.Ordinal);

    // The installed faces a document's text needs; empty when it has no text or the packaged fonts have every character.
    internal static Face[] Find(ISystemFontProvider? provider, string markup)
    {
        if (provider is null || !(markup.Contains("<text", StringComparison.Ordinal) || markup.Contains(":text", StringComparison.Ordinal)) || !BeyondAscii(markup))
        {
            return [];
        }

        var found = new List<Face>();
        var seen = new HashSet<int>();
        for (int i = 0; i < markup.Length && seen.Count < MaxCharacters && found.Count < MaxFaces;)
        {
            int cp = Next(markup, ref i);
            // Controls, joiners, selectors and tags draw nothing of their own.
            if (cp < 0xA1 || cp is 0xAD or (>= 0x200B and <= 0x200F) or (>= 0x2028 and <= 0x202E) or (>= 0x2060 and <= 0x206F) or (>= 0xFE00 and <= 0xFE0F) or 0xFEFF or >= 0xE0000)
            {
                continue;
            }

            int after = i;
            bool selected = after < markup.Length && Next(markup, ref after) == 0xFE0F && EmojiTables.Contains(EmojiTables.Emoji, cp);
            bool emoji = selected || EmojiTables.Contains(EmojiTables.EmojiPresentation, cp);
            if (!seen.Add(cp) || (!emoji && Packaged(cp)))
            {
                continue;
            }

            SystemFontFace? file = (emoji ? provider.FindColorEmojiFace() : null) ?? provider.FindFallback(cp, null);
            if (file is not null && !found.Exists(f => Same(f.File, file)))
            {
                found.Add(new Face(file, emoji));
            }
        }

        return [.. found];
    }

    // Adds the faces after the packaged ones, which makes them fallbacks. An emoji font also goes ahead of the text fonts that happen to have
    // one of its characters (UTS #51 section 4), as in the page's own text.
    internal static void Add(SvgFontOptions fonts, Face[] faces)
    {
        foreach (Face face in faces)
        {
            if (face.File.Load() is not { } bytes)
            {
                continue;
            }

            try
            {
                IReadOnlyList<string> families = fonts.AddFont(bytes);
                if (face.Emoji)
                {
                    foreach (string family in families)
                    {
                        fonts.FallbackFamilies.Add(family);
                    }
                }
            }
            catch (Exception ex) when (ex is OneImage.ImageException or ArgumentException or InvalidOperationException or FormatException or NotSupportedException)
            {
                // A file the SVG text engine cannot read is skipped.
            }
        }
    }

    // Load options that differ only in which packaged and installed files they hold are built once: parsing a large font for every drawing
    // of an icon would cost more than the drawing.
    internal static OneImage.LoadOptions Options(bool inline, Face[] faces, Func<Face[], OneImage.LoadOptions> build)
    {
        int packages = OneRender.Fonts.OptionalFonts.Version;
        lock (s_lock)
        {
            foreach ((bool Inline, int Packages, Face[] Faces, OneImage.LoadOptions Options) made in s_options)
            {
                if (made.Inline == inline && made.Packages == packages && SameAll(made.Faces, faces))
                {
                    return made.Options;
                }
            }

            OneImage.LoadOptions options = build(faces);
            if (s_options.Count >= MaxOptions)
            {
                s_options.RemoveAt(0);
            }

            s_options.Add((inline, packages, faces, options));
            return options;
        }
    }

    private static bool SameAll(Face[] a, Face[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (a[i].Emoji != b[i].Emoji || !Same(a[i].File, b[i].File))
            {
                return false;
            }
        }

        return true;
    }

    // A provider may describe the same file afresh each time it is asked.
    private static bool Same(SystemFontFace a, SystemFontFace b) =>
        ReferenceEquals(a, b) || (a.FileKey is { } key && key == b.FileKey && a.FaceIndex == b.FaceIndex);

    private static int Next(string s, ref int i)
    {
        if (s[i] == '&' && i + 2 < s.Length && s[i + 1] == '#')
        {
            bool hex = s[i + 2] == 'x';
            int from = i + (hex ? 3 : 2);
            int end = s.IndexOf(';', from, Math.Min(9, s.Length - from));
            if (end > from && int.TryParse(s.AsSpan(from, end - from), hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value is >= 0 and <= 0x10FFFF)
            {
                i = end + 1;
                return value;
            }
        }

        if (Rune.DecodeFromUtf16(s.AsSpan(i), out Rune rune, out int used) == OperationStatus.Done)
        {
            i += used;
            return rune.Value;
        }

        i++;
        return 0;
    }

    private static bool Packaged(int cp)
    {
        foreach (OneFont.FontFace face in Volatile.Read(ref s_packaged).Value)
        {
            if (face.HasGlyph(cp))
            {
                return true;
            }
        }

        return false;
    }

    private static OneFont.FontFace[] LoadPackaged()
    {
        var faces = new List<OneFont.FontFace>();
        foreach (OneRender.Fonts.FontFaceInfo info in OneRender.Fonts.DefaultFonts.Faces.Concat(OneRender.Fonts.DefaultFonts.FallbackFaces))
        {
            // The serif face stands for the packaged families: it is where characters a named family lacks are taken from.
            if (info.Family is "Liberation Serif" or "Liberation Sans" or "Noto Sans Symbols 2" && info.Weight == 400 && info.Slant != OneRender.Fonts.FontSlant.Italic
                && FontLoader.Load(SharedFonts.Bytes(info)).Face is { } face)
            {
                faces.Add(face);
            }
        }

        return [.. faces];
    }
}
