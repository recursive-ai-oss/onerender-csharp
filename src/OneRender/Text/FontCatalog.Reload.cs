using System.Linq;
using OneRender.Style;

namespace OneRender.Text;

public sealed partial class FontCatalog
{
    // The entries of the rules being read again, by rule text: a rule that did not change keeps its face, loaded file and all.
    private Dictionary<string, FaceEntry>? _retired;

    // The collection of a document nested in the one that uses this one. The fonts the host registered are in both; @font-face faces belong
    // to the document that declares them (CSS Fonts 4 section 4), so the new collection starts with none and its own never show here.
    internal FontCatalog ForNestedDocument()
    {
        var nested = new FontCatalog(Resolver, Aliases, SystemFonts, Limits) { Diagnostics = Diagnostics, _roundLineMetricsUp = _roundLineMetricsUp };
        int registered = 0;
        foreach ((string family, List<FaceEntry> faces) in _registered)
        {
            nested._registered[family] = [.. faces];
            registered += faces.Count;
        }

        nested._registeredOrder.AddRange(_registeredOrder);
        foreach ((GenericFamily generic, string family) in _generic)
        {
            nested._generic[generic] = family;
        }

        // Ids go on from here, so they stay different from those of the shared faces.
        nested._nextId = _nextId;
        nested._released = _nextId - registered;
        return nested;
    }

    // Reads the @font-face rules again and returns the families whose faces are not the ones they were.
    internal HashSet<string> ReplaceFontFaces(Action<FontCatalog> add)
    {
        var before = new Dictionary<string, List<FaceEntry>>(_web, _web.Comparer);
        _retired = new Dictionary<string, FaceEntry>(StringComparer.Ordinal);
        foreach (List<FaceEntry> entries in before.Values)
        {
            foreach (FaceEntry e in entries)
            {
                if (e.RuleText is { } text)
                {
                    _retired.TryAdd(text, e);
                }
            }
        }

        try
        {
            ClearFontFaces();
            add(this);
        }
        finally
        {
            _retired = null;
        }

        var changed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string family, List<FaceEntry> entries) in before)
        {
            if (!_web.TryGetValue(family, out List<FaceEntry>? now) || !now.SequenceEqual(entries))
            {
                changed.Add(family);
            }
        }

        foreach (string family in _web.Keys)
        {
            if (!before.ContainsKey(family))
            {
                changed.Add(family);
            }
        }

        return changed;
    }

    // Lets the faces that wait for their files ask again, and returns their families.
    internal HashSet<string> RetryPendingFaces()
    {
        var families = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach ((string family, List<FaceEntry> entries) in _web)
        {
            foreach (FaceEntry e in entries)
            {
                if (e.Retry())
                {
                    families.Add(family);
                }
            }
        }

        if (families.Count > 0)
        {
            ForgetBlocked();
            Changed();
        }

        return families;
    }

    // Whether text set in this family list may be drawn with a face of one of these families (CSS Fonts 4 section 5.2). The families
    // that stand behind every list (the registered ones and the generic defaults) reach all text.
    internal bool MayUse(FontFamilyList families, HashSet<string> changed)
    {
        foreach (string family in changed)
        {
            if (_registeredOrder.Contains(family, StringComparer.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        if (changed.Contains(ResolveGeneric(GenericFamily.SansSerif)) || changed.Contains(ResolveGeneric(GenericFamily.Serif))
            || changed.Contains(ResolveGeneric(GenericFamily.Monospace)))
        {
            return true;
        }

        for (int i = 0; i < families.Count; i++)
        {
            string name = families[i];
            if (families.IsGeneric(i))
            {
                name = ResolveGeneric(FontFamilyName.GenericFromKeyword(name));
            }

            if (changed.Contains(name) || (Aliases is not null && Aliases.TryResolve(name, out string? alias) && changed.Contains(alias)))
            {
                return true;
            }
        }

        return false;
    }
}
