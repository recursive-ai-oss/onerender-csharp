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
