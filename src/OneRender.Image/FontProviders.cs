using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using OneRender.Fonts;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Text;

namespace OneRender.Image;

/// <summary>
/// The engine's text service over the fonts that ship with <c>RecursiveAI.OneRender.Fonts</c>: all twenty faces registered with
/// the package's family aliases (Arial, Helvetica, Times New Roman, Courier New, Calibri, Cambria and the generic names), so
/// matching, per-character fallback, <c>@font-face</c> and shaping work as described in <c>docs/text.md</c>. The faces of every opt-in fonts
/// package the application references (Noto scripts, CJK, emoji; see <see cref="OptionalFonts"/>) are registered after them as fallback faces.
/// </summary>
public static class FontProviders
{
    // Keyed by thread rather than thread-static, so that any thread can let all of them go.
    private static readonly ConditionalWeakTable<Thread, Shared> s_shared = [];

    /// <summary>
    /// Creates a provider with the packaged faces registered. Add <c>@font-face</c> rules or other fonts to its
    /// <see cref="TextFontProvider.Catalog"/>. Each call loads the faces again; keep the provider for the life of the document or host.
    /// </summary>
    /// <param name="resolver">Supplies the bytes of <c>@font-face</c> <c>url()</c> sources; null for none (they become diagnostics).</param>
    /// <param name="systemFonts">Opt-in system fonts for <c>local()</c> and fallback; null (the default) uses none.</param>
    /// <returns>A new provider. It is not thread-safe.</returns>
    public static TextFontProvider CreateDefault(IFontResourceResolver? resolver = null, ISystemFontProvider? systemFonts = null)
    {
        var catalog = new FontCatalog(resolver, new PackagedAliases(), systemFonts);
        foreach (FontFaceInfo info in DefaultFonts.Faces)
        {
            catalog.AddFont(SharedFonts.Bytes(info), info.Family, info.Weight, info.Slant == FontSlant.Italic ? FontStyleKind.Italic : FontStyleKind.Normal, info.Stretch);
        }

        AddOptionalPackages(catalog);
        AddFallbackFaces(catalog);
        catalog.HostChanged = false;
        return new TextFontProvider(catalog);
    }

    /// <summary>
    /// A default provider shared by the calling thread: created on first use and reused, so one-call helpers do not reload the
    /// faces on every call. Providers are single-thread objects, hence one per thread. <see cref="ImageMemory.Trim"/> lets it go, and the
    /// next call makes another, unless fonts, generic families, system fonts, a resolver, aliases or a hyphenator were set on it.
    /// </summary>
    /// <returns>The calling thread's provider.</returns>
    public static TextFontProvider ForCurrentThread()
    {
        // A fonts package registered after the provider was made (a late Register call) starts a new provider so its faces take part.
        int version = OptionalFonts.Version;
        Thread thread = Thread.CurrentThread;
        if (!s_shared.TryGetValue(thread, out Shared? shared) || shared.Version != version)
        {
            shared = new Shared(CreateDefault(), version);
            s_shared.AddOrUpdate(thread, shared);
        }

        return shared.Provider;
    }

    // Lets go of every thread's provider that is still as it was made: one the host has added fonts or settings to is the host's, and
    // a new one would draw differently.
    internal static void ReleaseShared()
    {
        foreach ((Thread thread, Shared shared) in s_shared)
        {
            if (!shared.Provider.Catalog.HostChanged && shared.Provider.Hyphenator is null)
            {
                s_shared.Remove(thread);
            }
        }
    }

    // The faces of every registered opt-in package (Noto scripts, CJK, emoji) follow the default fonts, so they only supply characters
    // the default fonts and the listed families lack. A file shared by several faces (a TrueType Collection) is read once.
    private static void AddOptionalPackages(FontCatalog catalog)
    {
        foreach (OptionalFontPackage package in OptionalFonts.Packages)
        {
            string? lastFile = null;
            byte[]? bytes = null;
            foreach (FontFaceInfo info in package.Faces)
            {
                if (!string.Equals(lastFile, info.FileName, StringComparison.Ordinal))
                {
                    bytes = SharedFonts.Bytes(info);
                    lastFile = info.FileName;
                }

                FontStyleKind style = info.Slant == FontSlant.Italic ? FontStyleKind.Italic : FontStyleKind.Normal;
                if (info.FaceIndex == 0)
                {
                    catalog.AddFont(bytes!, info.Family, info.Weight, style, info.Stretch);
                }
                else
                {
                    catalog.AddFont(OneFont.FontFace.Load(bytes!, info.FaceIndex), info.Family, info.Weight, style, info.Stretch);
                }
            }
        }
    }

    // The symbol face of the base fonts package comes last, so it only supplies characters nothing else has (a star, an arrow).
    // The opt-in Noto Symbols package ships the same face; when it is registered the face is already in the catalog and is not added twice.
    private static void AddFallbackFaces(FontCatalog catalog)
    {
        foreach (FontFaceInfo info in DefaultFonts.FallbackFaces)
        {
            bool present = false;
            foreach (OptionalFontPackage package in OptionalFonts.Packages)
            {
                foreach (FontFaceInfo f in package.Faces)
                {
                    present |= string.Equals(f.Family, info.Family, StringComparison.Ordinal) && f.Weight == info.Weight && f.Slant == info.Slant;
                }
            }

            if (!present)
            {
                catalog.AddFont(SharedFonts.Bytes(info), info.Family, info.Weight, info.Slant == FontSlant.Italic ? FontStyleKind.Italic : FontStyleKind.Normal, info.Stretch);
            }
        }
    }

    private sealed record Shared(TextFontProvider Provider, int Version);

    private sealed class PackagedAliases : IFontFamilyAliases
    {
        public bool TryResolve(ReadOnlySpan<char> name, [NotNullWhen(true)] out string? family) => DefaultFonts.TryResolveFamily(name, out family);
    }
}
