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
    public WptSystemFonts(string wptRoot)
    {
        byte[] ahem = File.ReadAllBytes(Path.Combine(wptRoot, "fonts", "Ahem.ttf"));
        _faces.Add(new SystemFontFace("Ahem", 400, FontStyleKind.Normal, 100, "Ahem", "Ahem", () => ahem));

        // The CSS 2 font tests name more Ahem variants as installed fonts (a family called "White Space", "default", "inherit", ...). The
        // family and style come from each file's name table.
        string extra = Path.Combine(wptRoot, "fonts", "ahem-extra");
        if (Directory.Exists(extra))
        {
            foreach (string file in Directory.GetFiles(extra, "*.TTF").Order(StringComparer.Ordinal))
            {
                byte[] bytes = File.ReadAllBytes(file);
                if (!TryReadNames(bytes, out string family, out string subfamily, out string full, out string postScript))
                {
                    continue;
                }

                int weight = subfamily.Contains("Bold", StringComparison.OrdinalIgnoreCase) ? 700 : 400;
                FontStyleKind style = subfamily.Contains("Italic", StringComparison.OrdinalIgnoreCase) ? FontStyleKind.Italic
                    : subfamily.Contains("Oblique", StringComparison.OrdinalIgnoreCase) ? FontStyleKind.Oblique : FontStyleKind.Normal;
                _faces.Add(new SystemFontFace(family, weight, style, 100, full, postScript, () => bytes));
            }
        }
    }

    // Family (name id 1), subfamily (2), full name (4) and PostScript name (6) from a TrueType file's name table; false when it has none.
    private static bool TryReadNames(byte[] d, out string family, out string subfamily, out string full, out string postScript)
    {
        family = subfamily = full = postScript = string.Empty;
        if (d.Length < 12)
        {
            return false;
        }

        int tables = (d[4] << 8) | d[5];
        for (int i = 0; i < tables && 12 + (16 * i) + 16 <= d.Length; i++)
        {
            int at = 12 + (16 * i);
            if (d[at] != 'n' || d[at + 1] != 'a' || d[at + 2] != 'm' || d[at + 3] != 'e')
            {
                continue;
            }

            int offset = (d[at + 8] << 24) | (d[at + 9] << 16) | (d[at + 10] << 8) | d[at + 11];
            int count = (d[offset + 2] << 8) | d[offset + 3], strings = offset + ((d[offset + 4] << 8) | d[offset + 5]);
            for (int j = 0; j < count; j++)
            {
                int r = offset + 6 + (12 * j);
                int platform = (d[r] << 8) | d[r + 1], id = (d[r + 6] << 8) | d[r + 7], len = (d[r + 8] << 8) | d[r + 9], off = (d[r + 10] << 8) | d[r + 11];
                if (platform != 3 || id is not (1 or 2 or 4 or 6))
                {
                    continue; // the Windows records are UTF-16, the same names as the Macintosh ones
                }

                string text = System.Text.Encoding.BigEndianUnicode.GetString(d, strings + off, len);
                switch (id)
                {
                    case 1: family = text; break;
                    case 2: subfamily = text; break;
                    case 4: full = text; break;
                    default: postScript = text; break;
                }
            }

            return family.Length > 0;
        }

        return false;
    }

    public IReadOnlyList<SystemFontFace> GetFaces(string family) =>
        _faces.FindAll(f => string.Equals(f.Family, family, StringComparison.OrdinalIgnoreCase));

    public SystemFontFace? FindByName(string name) =>
        _faces.Find(f => string.Equals(f.FullName, name, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(f.PostScriptName, name, StringComparison.OrdinalIgnoreCase));

    // Ahem draws its square for most of ASCII and nothing for the rest; it is never a fallback, as an installed font only
    // takes part when a font-family names it.
    public SystemFontFace? FindFallback(int codePoint) => null;

    private static readonly ThreadLocal<(string Root, TextFontProvider Provider)?> PerThread = new(() => null);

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
    public static TextFontProvider ForCurrentThread(string wptRoot)
    {
        (string Root, TextFontProvider Provider)? cur = PerThread.Value;
        if (cur is null || cur.Value.Root != wptRoot)
        {
            cur = (wptRoot, FontProviders.CreateDefault(null, new WptSystemFonts(wptRoot)));
            PerThread.Value = cur;
        }

        return cur.Value.Provider;
    }
}
