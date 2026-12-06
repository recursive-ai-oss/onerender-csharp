using OneRender.Image;
using OneRender.Style;
using OneRender.Text;

namespace OneRender.WptRunner;

/// <summary>
/// The fonts web-platform-tests expects the machine to have installed by name: Ahem (<c>fonts/Ahem.ttf</c>), which tests name in
/// <c>font-family</c> without an <c>@font-face</c>. They sit beside the package fonts, so every other family still resolves as it does
/// for any host that registers no system fonts.
/// </summary>
internal sealed class WptSystemFonts : ISystemFontProvider
{
    private readonly List<SystemFontFace> _faces = [];

    /// <summary>Reads the required fonts from the <c>fonts</c> directory of the WPT checkout; a missing file is an error.</summary>
    public WptSystemFonts(string wptRoot, bool namedLikeGenerics = false)
    {
        byte[] ahem = File.ReadAllBytes(Path.Combine(wptRoot, "fonts", "Ahem.ttf"));
        _faces.Add(new SystemFontFace("Ahem", 400, FontStyleKind.Normal, 100, "Ahem", "Ahem", () => ahem));

        // The CSSTest fonts (fonts/CSSTest) are the "test fonts must be installed" of the CSS 2 and css-fonts font-family, font-weight and
        // font-style tests, which name them without an @font-face. Each file carries its family, weight and slant in its own tables.
        string dir = Path.Combine(wptRoot, "fonts", "CSSTest");
        if (Directory.Exists(dir))
        {
            foreach (string file in Directory.GetFiles(dir, "*.ttf").OrderBy(f => f, StringComparer.Ordinal))
            {
                byte[] bytes = File.ReadAllBytes(file);
                if (TryDescribe(bytes, out List<string> families, out string full, out string post, out int weight, out bool italic))
                {
                    foreach (string family in families)
                    {
                        _faces.Add(new SystemFontFace(family, weight, italic ? FontStyleKind.Italic : FontStyleKind.Normal, 100, full, post, () => bytes));
                    }
                }
            }
        }

        // The CSS 2 font tests name more Ahem variants as installed fonts (a family called "White Space", "default", "inherit", ...).
        string extra = Path.Combine(wptRoot, "fonts", "ahem-extra");
        if (Directory.Exists(extra))
        {
            foreach (string file in Directory.GetFiles(extra, "*.TTF").OrderBy(f => f, StringComparer.Ordinal))
            {
                byte[] bytes = File.ReadAllBytes(file);
                if (TryDescribe(bytes, out List<string> families, out string full, out string post, out int weight, out bool italic))
                {
                    foreach (string family in families)
                    {
                        // The fonts called cursive and fantasy belong only to the tests that ask for them (the prerequisite line of
                        // font-family-rule-014 and -015): installed everywhere they would answer for the quoted names that
                        // quoted-generic-ignored says must not match anything.
                        if (!namedLikeGenerics && (family.Equals("cursive", StringComparison.OrdinalIgnoreCase) || family.Equals("fantasy", StringComparison.OrdinalIgnoreCase)))
                        {
                            continue;
                        }

                        _faces.Add(new SystemFontFace(family, weight, italic ? FontStyleKind.Italic : FontStyleKind.Normal, 100, full, post, () => bytes));
                    }
                }
            }
        }
    }

    // Reads the family names (the typographic family, name id 16, when the file has one, else the family, id 1, in every language), full name (4),
    // PostScript name (6), weight class and italic bit of a TrueType file.
    private static bool TryDescribe(byte[] f, out List<string> families, out string full, out string post, out int weight, out bool italic)
    {
        families = [];
        var plain = new List<string>();
        var typographic = new List<string>();
        full = post = string.Empty;
        weight = 400;
        italic = false;
        int tables = U16(f, 4);
        int name = -1, os2 = -1;
        for (int i = 0; i < tables; i++)
        {
            int rec = 12 + (i * 16);
            string tag = System.Text.Encoding.ASCII.GetString(f, rec, 4);
            if (tag == "name")
            {
                name = (int)U32(f, rec + 8);
            }
            else if (tag == "OS/2")
            {
                os2 = (int)U32(f, rec + 8);
            }
        }

        if (name < 0)
        {
            return false;
        }

        int count = U16(f, name + 2), strings = name + U16(f, name + 4);
        for (int i = 0; i < count; i++)
        {
            int r = name + 6 + (i * 12);
            int platform = U16(f, r), id = U16(f, r + 6), len = U16(f, r + 8), off = U16(f, r + 10);
            if (platform != 3 && platform != 0)
            {
                continue;
            }

            bool english = platform == 0 || U16(f, r + 4) == 0x409;

            string v = System.Text.Encoding.BigEndianUnicode.GetString(f, strings + off, len);
            switch (id)
            {
                case 1: plain.Add(v); break;
                case 16: typographic.Add(v); break;
                case 4 when english: full = v; break;
                case 6 when english: post = v; break;
                default: break;
            }
        }

        if (os2 >= 0)
        {
            weight = U16(f, os2 + 4);
            italic = (U16(f, os2 + 62) & 1) != 0;
        }

        families = typographic.Count > 0 ? typographic : plain;
        return families.Count > 0;
    }

    private static int U16(byte[] b, int o) => (b[o] << 8) | b[o + 1];

    private static uint U32(byte[] b, int o) => ((uint)b[o] << 24) | ((uint)b[o + 1] << 16) | ((uint)b[o + 2] << 8) | b[o + 3];

    public IReadOnlyList<SystemFontFace> GetFaces(string family) =>
        _faces.FindAll(f => string.Equals(f.Family, family, StringComparison.OrdinalIgnoreCase));

    public SystemFontFace? FindByName(string name) =>
        _faces.Find(f => string.Equals(f.FullName, name, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(f.PostScriptName, name, StringComparison.OrdinalIgnoreCase));

    // Ahem draws its square for most of ASCII and nothing for the rest; it is never a fallback, as an installed font only
    // takes part when a font-family names it.
    public SystemFontFace? FindFallback(int codePoint) => null;

    private static readonly ThreadLocal<(string Root, TextFontProvider Provider)?> PerThread = new(() => null);
    private static readonly ThreadLocal<(string Root, TextFontProvider Provider)?> PerThreadWithGenericNames = new(() => null);

    private static (string Root, ReadOnlyMemory<byte>[] Files)? s_files;

    /// <summary>The font files text in inline SVG may use: the same Ahem the page text uses.</summary>
    public static IReadOnlyList<ReadOnlyMemory<byte>> SvgFiles(string wptRoot)
    {
        (string Root, ReadOnlyMemory<byte>[] Files)? cur = s_files;
        if (cur is null || cur.Value.Root != wptRoot)
        {
            cur = (wptRoot, [File.ReadAllBytes(Path.Combine(wptRoot, "fonts", "Ahem.ttf"))]);
            s_files = cur;
        }

        return cur.Value.Files;
    }

    /// <summary>The calling thread's provider: the package fonts plus the WPT fonts. Providers are single-thread objects.</summary>
    public static TextFontProvider ForCurrentThread(string wptRoot, bool namedLikeGenerics = false)
    {
        ThreadLocal<(string Root, TextFontProvider Provider)?> slot = namedLikeGenerics ? PerThreadWithGenericNames : PerThread;
        (string Root, TextFontProvider Provider)? cur = slot.Value;
        if (cur is null || cur.Value.Root != wptRoot)
        {
            cur = (wptRoot, FontProviders.CreateDefault(null, new WptSystemFonts(wptRoot, namedLikeGenerics)));
            slot.Value = cur;
        }

        return cur.Value.Provider;
    }
}
