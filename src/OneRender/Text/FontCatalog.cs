using OneRender.Style;
using System.Globalization;
using System.Text;
using OneFont;

namespace OneRender.Text;

/// <summary>
/// The fonts a document can use and the CSS Fonts 4 §5 matching of a <see cref="FontRequest"/> against them. It holds the
/// faces registered by the host (usually the packaged default fonts), the faces of <c>@font-face</c> rules, and, when the host
/// opts in, a provider of installed fonts. Font files named by <c>@font-face</c> are read through the host's
/// <see cref="IFontResourceResolver"/>, once, the first time text needs them.
/// </summary>
/// <remarks>
/// A collection and everything resolved from it belong to one thread at a time. Share fonts between threads by giving each
/// thread its own collection (the font files are parsed per collection).
/// </remarks>
public sealed partial class FontCatalog
{
    /// <summary>The most faces a collection holds (registered, <c>@font-face</c> and installed together). Further ones are refused.</summary>
    public const int MaxFaces = 4096;

    private const int MaxResolved = 4096;
    private const int MaxMissingMemo = 4096;

    private readonly Dictionary<string, List<FaceEntry>> _registered = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<FaceEntry>> _web = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<FaceEntry>> _installed = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _registeredOrder = [];
    private readonly Dictionary<GenericFamily, string> _generic = [];
    private readonly Dictionary<FontRequest, ResolvedFontList> _resolved = new(StyleComparer.Instance);
    private readonly Dictionary<SystemFontFace, FaceEntry> _systemFallback = [];
    private readonly HashSet<(int, string?, float, FontStyleKind)> _noSystemFallback = [];
    private int _nextId;
    private int _released;
    private int _nextListId;

    /// <summary>Creates a collection.</summary>
    /// <param name="resolver">Supplies <c>@font-face</c> files; null means every <c>url()</c> source is reported missing.</param>
    /// <param name="aliases">Maps generic keywords and alias names to registered families; null maps nothing.</param>
    /// <param name="systemFonts">Opt-in installed fonts; null (the default) uses only registered and <c>@font-face</c> fonts.</param>
    /// <param name="limits">Bounds on font data; <see cref="FontLimits.Default"/> when null.</param>
    public FontCatalog(IFontResourceResolver? resolver = null, IFontFamilyAliases? aliases = null, ISystemFontProvider? systemFonts = null, FontLimits? limits = null)
    {
        Resolver = resolver;
        Aliases = aliases;
        SystemFonts = systemFonts;
        Limits = limits ?? FontLimits.Default;
    }

    /// <summary>Problems found while loading and using fonts. Bounded; equal reports are kept once.</summary>
    public TextDiagnostics Diagnostics { get; private init; } = new();

    /// <summary>The host's font file source for <c>@font-face</c>. May be set at any time; changing it does not retry fonts that already failed.</summary>
    public IFontResourceResolver? Resolver
    {
        get => _resolver;
        set
        {
            _resolver = value;
            HostChanged = true;
        }
    }

    private IFontResourceResolver? _resolver;

    // Who names a font source with request modifiers for the page using the catalog. Kept past the page's own scope: a host may put its
    // own resolver on the catalog for later loads, and the modifiers still have to reach the page's host.
    private IFontResourceResolver? _keys;

    internal void SetRequestKeys(IFontResourceResolver? keys) => _keys = keys;

    // Set by the public members that change how text comes out, so that a shared catalog knows it is no longer as it was made.
    internal volatile bool HostChanged;

    // A page's own resolver for the length of one of its passes, put back afterwards.
    internal void ScopeResolver(IFontResourceResolver? resolver) => _resolver = resolver;

    private bool _roundLineMetricsUp;

    /// <summary>
    /// Whether every face reports its ascent, descent and line gap rounded up to whole CSS pixels, as WebKit on iOS does (16 px Arial has a
    /// 20 px line there, 18.4 px elsewhere). Default false. A host that draws pages the way Safari on iOS does (<see cref="Forms.FormTheme.Ios"/>)
    /// sets it before layout so the page's own lines are as tall as Safari's; changing it later re-measures on the next layout.
    /// </summary>
    public bool RoundLineMetricsUp
    {
        get => _roundLineMetricsUp;
        set
        {
            if (_roundLineMetricsUp == value)
            {
                return;
            }

            _roundLineMetricsUp = value;
            HostChanged = true;
            foreach (Dictionary<string, List<FaceEntry>> group in (ReadOnlySpan<Dictionary<string, List<FaceEntry>>>)[_registered, _web, _installed])
            {
                foreach (List<FaceEntry> list in group.Values)
                {
                    foreach (FaceEntry e in list)
                    {
                        e.RoundLineMetricsUp = value;
                    }
                }
            }

            Changed();
        }
    }

    private FaceEntry Stamp(FaceEntry e)
    {
        e.RoundLineMetricsUp = _roundLineMetricsUp;
        return e;
    }

    /// <summary>Alias and generic family names.</summary>
    public IFontFamilyAliases? Aliases
    {
        get => _aliases;
        set
        {
            _aliases = value;
            HostChanged = true;
        }
    }

    private IFontFamilyAliases? _aliases;

    /// <summary>The opt-in installed-font provider; null by default.</summary>
    public ISystemFontProvider? SystemFonts
    {
        get => _systemFonts;
        set
        {
            _systemFonts = value;
            HostChanged = true;
        }
    }

    private ISystemFontProvider? _systemFonts;

    /// <summary>The bounds applied to every font file.</summary>
    public FontLimits Limits { get; }

    /// <summary>The number of faces held.</summary>
    public int FaceCount => _nextId - _released;

    /// <summary>Increases whenever the set of faces changes. A <see cref="ResolvedFontList"/> made under an older version is not returned again.</summary>
    public int Version { get; private set; }

    /// <summary>Registers a font file. The family, weight, style and stretch come from the font unless given.</summary>
    /// <param name="data">The font file (TrueType, OpenType, WOFF or WOFF2).</param>
    /// <param name="family">The family name to register under; the font's own family name when null.</param>
    /// <param name="weight">The weight; the font's own when null.</param>
    /// <param name="style">The style; the font's own (italic or normal) when null.</param>
    /// <param name="stretch">The stretch percentage; the font's width class when null.</param>
    /// <returns>True when the face was added; false when the data could not be loaded (see <see cref="Diagnostics"/>) or the collection is full.</returns>
    public bool AddFont(byte[] data, string? family = null, float? weight = null, FontStyleKind? style = null, float? stretch = null)
    {
        FontLoadResult r = FontLoader.Load(data, Limits);
        if (r.Face is null)
        {
            Diagnostics.Report(new TextDiagnostic(TextDiagnosticKind.FontLoadFailed, Subject: family, Detail: r.Detail));
            return false;
        }

        return AddFont(r.Face, family ?? r.Face.FamilyName, weight ?? r.Face.Weight, style ?? (r.Face.IsItalic ? FontStyleKind.Italic : FontStyleKind.Normal), stretch ?? WidthClassToPercent(r.Face));
    }

    /// <summary>Registers an already loaded face.</summary>
    /// <param name="face">The face.</param>
    /// <param name="family">The family name to register under.</param>
    /// <param name="weight">The weight, 1 to 1000.</param>
    /// <param name="style">The style kind.</param>
    /// <param name="stretch">The stretch as a percentage of normal.</param>
    /// <returns>False when the collection is full.</returns>
    public bool AddFont(FontFace face, string family, float weight, FontStyleKind style, float stretch = 100)
    {
        ArgumentNullException.ThrowIfNull(face);
        ArgumentNullException.ThrowIfNull(family);
        if ((_nextId - _released) >= MaxFaces)
        {
            Diagnostics.Report(new TextDiagnostic(TextDiagnosticKind.FontLoadFailed, Subject: family, Detail: "The collection is full."));
            return false;
        }

        var e = Stamp(FaceEntry.FromFace(_nextId++, family, face, weight, style, stretch));
        if (!_registered.TryGetValue(family, out List<FaceEntry>? list))
        {
            _registered[family] = list = [];
            _registeredOrder.Add(family);
        }

        list.Add(e);
        HostChanged = true;
        Changed();
        return true;
    }

    /// <summary>Adds the faces of an <c>@font-face</c> rule. The font file is read the first time text needs it.</summary>
    /// <param name="rule">The parsed rule.</param>
    /// <returns>False when the collection is full.</returns>
    public bool AddFontFace(FontFaceRule rule) => AddFontFace(rule, null);

    // With the rule's text, so that a later reload can keep the face if the text is the same.
    internal bool AddFontFace(FontFaceRule rule, string? ruleText)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if ((_nextId - _released) >= MaxFaces)
        {
            Diagnostics.Report(new TextDiagnostic(TextDiagnosticKind.InvalidFontFaceRule, Subject: rule.Family, Detail: "The collection is full."));
            return false;
        }

        // A rule whose only source is local() of a platform UI family, that no installed font answers, takes every face of the family the
        // host maps that keyword to (regular and bold, upright and italic), as the real UI family has real bold and italic faces.
        if (rule.Sources.Count == 1 && rule.Sources[0].Kind == FontSourceKind.Local && SystemFonts?.FindByName(rule.Sources[0].Value) is null
            && FontFamilyName.GenericFromKeyword(rule.Sources[0].Value) is >= GenericFamily.SystemUi and <= GenericFamily.UiRounded and var ui
            && FindFamily(ResolveGeneric(ui), true, !_generic.ContainsKey(ui), out _) is { Count: > 0 } uiFaces)
        {
            if (!_web.TryGetValue(rule.Family, out List<FaceEntry>? uiList))
            {
                _web[rule.Family] = uiList = [];
            }

            int added = 0;
            foreach (FaceEntry src in uiFaces.ToArray())
            {
                if ((_nextId - _released) < MaxFaces && src.EnsureLoaded(this) && src.Face is { } f)
                {
                    uiList.Add(Stamp(FaceEntry.FromFace(_nextId++, rule.Family, f, src.WeightMin, src.Style, src.StretchMin)));
                    added++;
                }
            }

            if (added > 0)
            {
                Changed();
                return true;
            }
        }

        FaceEntry? e = null;
        if (ruleText is not null && _retired is not null && _retired.Remove(ruleText, out e))
        {
            _released--;
        }

        if (e is null)
        {
            e = Stamp(FaceEntry.FromRule(_nextId++, rule));
            e.RuleText = ruleText;
        }

        if (!_web.TryGetValue(rule.Family, out List<FaceEntry>? list))
        {
            _web[rule.Family] = list = [];
        }

        list.Add(e);
        Changed();
        return true;
    }

    /// <summary>Chooses the family a generic keyword stands for, overriding <see cref="Aliases"/>.</summary>
    /// <param name="generic">The generic family.</param>
    /// <param name="family">A registered or <c>@font-face</c> family name.</param>
    public void SetGenericFamily(GenericFamily generic, string family)
    {
        ArgumentNullException.ThrowIfNull(family);
        _generic[generic] = family;
        HostChanged = true;
        Changed();
    }

    /// <summary>
    /// Matches a request against the collection (CSS Fonts 4 §5.2). Equal requests (ignoring size) return the same object, with no
    /// allocation, until the faces change.
    /// </summary>
    /// <param name="request">The computed font properties.</param>
    /// <returns>The matching faces in family order, then the default faces.</returns>
    public ResolvedFontList Resolve(FontRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_resolved.TryGetValue(request, out ResolvedFontList? hit))
        {
            return hit;
        }

        if (_resolved.Count >= MaxResolved)
        {
            _resolved.Clear();
        }

        FontSlot[] slots = BuildSlots(request, out int listed);
        var list = new ResolvedFontList(this, request, slots, listed, ++_nextListId);
        _resolved[request] = list;
        return list;
    }

    /// <summary>The <c>@font-feature-values</c> rules of the document being laid out; null when it has none. Replaced with the faces.</summary>
    internal FontFeatureValues? FeatureValues { get; set; }

    /// <summary>The <c>@font-palette-values</c> rules of the document being laid out, in source order; null when it has none. Replaced with the faces.</summary>
    internal List<PaletteRule>? PaletteRules { get; set; }

    /// <summary>The family name an <c>@font-face</c> or registered face was added under, or null for a face the catalog did not add (a variable instance, say).</summary>
    internal string? FamilyOfFace(OneFont.FontFace face)
    {
        foreach (KeyValuePair<string, List<FaceEntry>> kv in _web)
        {
            foreach (FaceEntry e in kv.Value)
            {
                if (ReferenceEquals(e.Face, face))
                {
                    return kv.Key;
                }
            }
        }

        foreach (KeyValuePair<string, List<FaceEntry>> kv in _registered)
        {
            foreach (FaceEntry e in kv.Value)
            {
                if (ReferenceEquals(e.Face, face))
                {
                    return kv.Key;
                }
            }
        }

        return null;
    }

    /// <summary>The last rule named <paramref name="name"/> that applies to a family of the list, or null.</summary>
    internal PaletteRule? FindPaletteRule(string name, Style.FontFamilyList? families, string? usedFamily = null)
    {
        if (PaletteRules is null)
        {
            return null;
        }

        for (int i = PaletteRules.Count - 1; i >= 0; i--)
        {
            PaletteRule r = PaletteRules[i];
            if (string.Equals(r.Name, name, StringComparison.Ordinal) && (usedFamily is not null ? r.AppliesTo(usedFamily) : r.AppliesTo(families)))
            {
                return r;
            }
        }

        return null;
    }

    internal void NoteFaceFailed() => Changed();

    /// <summary>
    /// Removes every <c>@font-face</c> face, keeping registered and installed fonts. A page calls it before adding the rules of its
    /// own style sheets, so one document's web fonts never affect another's output.
    /// </summary>
    public void ClearFontFaces()
    {
        HasHeld = false;
        _waits.Clear();
        _hiddenSvg.Clear();
        FeatureValues = null;
        PaletteRules = null;
        int removed = 0;
        foreach (List<FaceEntry> l in _web.Values)
        {
            removed += l.Count;
        }

        if (removed == 0)
        {
            return;
        }

        _released += removed;
        _web.Clear();
        Changed();
    }

    private void Changed()
    {
        Version++;
        StatusVersion++;
        // Lists made before the change keep working but are no longer handed out.
        foreach (ResolvedFontList l in _resolved.Values)
        {
            l.IsStale = true;
        }

        _resolved.Clear();
    }

    private sealed class StyleComparer : IEqualityComparer<FontRequest>
    {
        public static readonly StyleComparer Instance = new();

        public bool Equals(FontRequest? x, FontRequest? y) => x is null ? y is null : x.StyleEquals(y);

        public int GetHashCode(FontRequest obj) => obj.StyleHash;
    }

    // ---- matching --------------------------------------------------------------------------------------------------

    private FontSlot[] BuildSlots(FontRequest request, out int listed)
    {
        var slots = new List<FontSlot>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (FontFamilyName f in request.Families)
        {
            AddSlot(slots, seen, f, request);
            if (f.Generic == GenericFamily.SystemUi)
            {
                // CSS Fonts 4 section 2.1.1: system-ui is the platform's UI font, whose own fallback covers the scripts the platform has fonts for, so
                // the registered fonts answer for it, in registration order, before the families listed after it.
                foreach (string family in _registeredOrder)
                {
                    AddSlot(slots, seen, new FontFamilyName(family), request);
                }
            }
        }

        listed = slots.Count;

        // The default faces: the three generic families, then every other registered family, in registration order.
        AddSlot(slots, seen, FontFamilyName.OfGeneric(GenericFamily.SansSerif), request);
        AddSlot(slots, seen, FontFamilyName.OfGeneric(GenericFamily.Serif), request);
        AddSlot(slots, seen, FontFamilyName.OfGeneric(GenericFamily.Monospace), request);
        // The default faces are the registered ones themselves: a rule of the same name answers only to CSS that names it.
        foreach (string family in _registeredOrder)
        {
            AddSlot(slots, seen, new FontFamilyName(family), request, standIn: true);
        }

        return slots.ToArray();
    }

    private void AddSlot(List<FontSlot> slots, HashSet<string> seen, FontFamilyName name, FontRequest request, bool standIn = false)
    {
        bool generic = name.Generic != GenericFamily.None;
        string lookup = name.Name;
        if (generic)
        {
            lookup = ResolveGeneric(name.Generic);
            // Unless the host chose the family itself, the CSS never named it: the face standing in is a registered or installed one.
            standIn = !_generic.ContainsKey(name.Generic);
            // The keyword ui-serif is drawn in the default serif by Chrome 156 on Linux (checked against exactly these fonts), so a Tailwind
            // font-serif stack sets its bold and italic text at Liberation Serif's widths. The quoted family name "ui-serif" and a
            // local() source naming it keep answering with the alias table's own face (CSS Fonts 4 section 2.1.1 leaves the platform face to the UA).
            if (name.Generic == GenericFamily.UiSerif && !_generic.ContainsKey(GenericFamily.UiSerif))
            {
                lookup = ResolveGeneric(GenericFamily.Serif);
            }
        }

        List<FaceEntry>? faces = FindFamily(lookup, generic, standIn, out string canonical);
        if (faces is null || faces.Count == 0 || !seen.Add(canonical))
        {
            return;
        }

        FaceEntry[] group = Narrow(faces, request);
        if (group.Length == 0)
        {
            return;
        }

        var resolved = new ResolvedFace[group.Length];
        for (int i = 0; i < group.Length; i++)
        {
            FaceEntry e = group[i];
            resolved[i] = Matched(e, request);
        }

        slots.Add(new FontSlot(group, resolved, generic));
    }

    // A face as a request uses it, with what has to be synthesised (CSS Fonts 4, font-synthesis).
    internal static ResolvedFace Matched(FaceEntry e, FontRequest request)
    {
        bool bold = (request.Synthesis & FontSynthesis.Weight) != 0 && request.Weight >= 600 && e.WeightMax < 600;
        // oblique-only fakes a slant for an oblique request but not for italic (CSS Fonts 4, font-synthesis-style).
        bool italic = (request.Synthesis & FontSynthesis.Style) != 0 && request.Style != FontStyleKind.Normal && e.Style == FontStyleKind.Normal && !((request.Synthesis & FontSynthesis.ObliqueOnly) != 0 && request.Style == FontStyleKind.Italic);
        return new ResolvedFace(e, bold, italic, request.SyntheticSlant, request);
    }

    private string ResolveGeneric(GenericFamily generic)
    {
        if (_generic.TryGetValue(generic, out string? set))
        {
            return set;
        }

        if (Aliases is not null && Aliases.TryResolve(FontFamilyName.GenericKeyword(generic), out string? mapped))
        {
            return mapped;
        }

        // Without a mapping the first registered family stands in, so text still renders.
        return _registeredOrder.Count > 0 ? _registeredOrder[0] : string.Empty;
    }

    // @font-face first, then registered fonts, then aliases, then installed fonts (CSS Fonts 4 §5.2). When a family is defined
    // by @font-face rules, a font of the same name is never matched instead. A name standing in for what the CSS asked for (standIn,
    // or an alias target) is not a name the CSS asked for, so no rule answers to it (CSS Fonts 4 §4.1: a rule defines a family for
    // the font-family values that name it).
    private List<FaceEntry>? FindFamily(string name, bool generic, bool standIn, out string canonical)
    {
        canonical = name;
        if (standIn)
        {
            return name.Length == 0 ? null : FindStandIn(name, out canonical);
        }

        // An empty family name is a name like any other when an @font-face rule defines it (CSS Fonts 4 §4.1 takes a string), and
        // matches nothing else.
        if (_web.TryGetValue(name, out List<FaceEntry>? web))
        {
            return web;
        }

        if (name.Length == 0)
        {
            return null;
        }

        if (_registered.TryGetValue(name, out List<FaceEntry>? reg))
        {
            return reg;
        }

        // A quoted family named like a generic keyword is an ordinary name (CSS Fonts 4 §2.1), so the generic aliases do not answer for it.
        if (!generic && Aliases is not null && FontFamilyName.GenericFromKeyword(name) is GenericFamily.None or (>= GenericFamily.SystemUi and <= GenericFamily.UiRounded) && Aliases.TryResolve(name.AsSpan(), out string? target))
        {
            if (FindStandIn(target, out string found) is { Count: > 0 } standing)
            {
                canonical = found;
                return standing;
            }

            canonical = target;
        }

        return FindInstalled(name);
    }

    // The registered or installed family of a name; an alias target may be either (system-ui, ui-monospace, emoji on a real system).
    private List<FaceEntry>? FindStandIn(string name, out string canonical)
    {
        // Beside a rule of the same name these are other faces, and a font list may hold both.
        canonical = _web.ContainsKey(name) ? "\0" + name : name;
        return _registered.TryGetValue(name, out List<FaceEntry>? reg) ? reg : FindInstalled(name);
    }

    // Installed faces of one family name, cached per name (also for names that match nothing).
    private List<FaceEntry>? FindInstalled(string name)
    {
        if (SystemFonts is null)
        {
            return null;
        }

        if (!_installed.TryGetValue(name, out List<FaceEntry>? sys))
        {
            sys = [];
            foreach (SystemFontFace f in SystemFonts.GetFaces(name))
            {
                if ((_nextId - _released) < MaxFaces)
                {
                    sys.Add(Stamp(FaceEntry.FromSystem(_nextId++, f)));
                }
            }

            _installed[name] = sys;
        }

        return sys;
    }

    // CSS Fonts 4 §5.2: narrow by width, then style, then weight. Faces whose font failed to load are treated as not present.
    private static FaceEntry[] Narrow(List<FaceEntry> family, FontRequest request, bool includeFailed = false)
    {
        var set = new List<FaceEntry>(family.Count);
        foreach (FaceEntry e in family)
        {
            if (includeFailed || !e.IsFailed)
            {
                set.Add(e);
            }
        }

        if (set.Count == 0)
        {
            return [];
        }

        NarrowByStretch(set, request.Stretch);
        NarrowByStyle(set, request);
        NarrowByWeight(set, request.Weight);

        // Last defined first: of faces with overlapping unicode-range, the later rule wins.
        var result = new FaceEntry[set.Count];
        for (int i = 0; i < result.Length; i++)
        {
            result[i] = set[set.Count - 1 - i];
        }

        return result;
    }

    // A rank is (tier, distance): lower is better. The best value of a range is the one with the lowest rank.
    private delegate (int Tier, float Dist) RankFunc(float value, float desired);

    private static (int, float) StretchRank(float v, float d)
    {
        if (d <= 100)
        {
            return v <= d ? (0, d - v) : (1, v - d);
        }

        return v >= d ? (0, v - d) : (1, d - v);
    }

    private static (int, float) WeightRank(float v, float d)
    {
        if (d >= 400 && d <= 500)
        {
            if (v >= d && v <= 500)
            {
                return (0, v - d);
            }

            if (v < d)
            {
                return (1, d - v);
            }

            return (2, v - 500);
        }

        if (d < 400)
        {
            return v <= d ? (0, d - v) : (1, v - d);
        }

        return v >= d ? (0, v - d) : (1, d - v);
    }

    private static void NarrowByStretch(List<FaceEntry> set, float desired) =>
        NarrowByRank(set, desired, static e => (e.StretchMin, e.StretchMax), StretchRank, null);

    private static void NarrowByWeight(List<FaceEntry> set, float desired) =>
        NarrowByRank(set, desired, static e => (e.WeightMin, e.WeightMax), WeightRank, 500f);

    private static void NarrowByRank(List<FaceEntry> set, float desired, Func<FaceEntry, (float Lo, float Hi)> range, RankFunc rank, float? pivot)
    {
        if (set.Count <= 1)
        {
            return;
        }

        bool have = false;
        (int Tier, float Dist) best = default;
        float bestValue = 0;
        foreach (FaceEntry e in set)
        {
            (float lo, float hi) = range(e);
            // Candidate values of a range: its ends, the desired value clamped into it, and the pivot clamped into it.
            Span<float> cands = [lo, hi, Math.Clamp(desired, lo, hi), Math.Clamp(pivot ?? desired, lo, hi)];
            foreach (float v in cands)
            {
                (int, float) r = rank(v, desired);
                if (!have || r.CompareTo(best) < 0 || (r.CompareTo(best) == 0 && v < bestValue))
                {
                    have = true;
                    best = r;
                    bestValue = v;
                }
            }
        }

        set.RemoveAll(e =>
        {
            (float lo, float hi) = range(e);
            return bestValue < lo || bestValue > hi;
        });
    }

    private const float Eps = 1e-4f;

    private static void NarrowByStyle(List<FaceEntry> set, FontRequest request)
    {
        // Italic faces and oblique-like faces (normal is oblique 0deg). A step that finds something wins.
        float theta = request.Style == FontStyleKind.Oblique ? request.ObliqueAngle : 0;
        bool mirror = request.Style == FontStyleKind.Oblique && theta < 0;
        if (mirror)
        {
            theta = -theta;
        }

        List<FaceEntry>? picked = null;
        switch (request.Style)
        {
            case FontStyleKind.Normal:
                picked = Oblique(set, 0, float.PositiveInfinity, ascending: true, mirror: false)
                    ?? Italic(set)
                    ?? Oblique(set, float.NegativeInfinity, -Eps, ascending: false, mirror: false);
                break;
            case FontStyleKind.Italic when (request.Synthesis & FontSynthesis.ObliqueOnly) != 0:
                // font-synthesis-style: oblique-only: an oblique face stands in for italic only when the family has no upright one, and then
                // every oblique face stays a candidate for the weight and stretch steps (CSS Fonts 4, font-synthesis-style).
                picked = Italic(set) ?? Upright(set) ?? set.FindAll(static e => e.Style == FontStyleKind.Oblique);
                if (picked.Count == 0)
                {
                    picked = null;
                }

                break;
            case FontStyleKind.Italic:
                picked = Italic(set)
                    ?? Oblique(set, 11, float.PositiveInfinity, ascending: true, mirror: false)
                    ?? Oblique(set, Eps, 11 - Eps, ascending: false, mirror: false)
                    ?? Oblique(set, float.NegativeInfinity, 0, ascending: false, mirror: false);
                break;
            default:
                if (theta >= 11)
                {
                    picked = Contains(set, theta, mirror)
                        ?? Oblique(set, theta + Eps, float.PositiveInfinity, ascending: true, mirror: mirror)
                        ?? Oblique(set, Eps, theta - Eps, ascending: false, mirror: mirror)
                        ?? Oblique(set, float.NegativeInfinity, 0, ascending: false, mirror: mirror)
                        ?? Italic(set); // an oblique request takes an italic face only as a last resort (csswg-drafts issue 9389)
                }
                else
                {
                    picked = Contains(set, theta, mirror)
                        ?? Oblique(set, Eps, theta - Eps, ascending: false, mirror: mirror)
                        ?? Oblique(set, theta + Eps, float.PositiveInfinity, ascending: true, mirror: mirror)
                        ?? Oblique(set, float.NegativeInfinity, 0, ascending: false, mirror: mirror)
                        ?? Italic(set); // an oblique request takes an italic face only as a last resort (csswg-drafts issue 9389)
                }

                break;
        }

        if (picked is not null)
        {
            set.Clear();
            set.AddRange(picked);
        }
    }

    private static List<FaceEntry>? Upright(List<FaceEntry> set)
    {
        List<FaceEntry>? r = null;
        foreach (FaceEntry e in set)
        {
            if (e.Style == FontStyleKind.Normal)
            {
                (r ??= []).Add(e);
            }
        }

        return r;
    }

    private static List<FaceEntry>? Italic(List<FaceEntry> set)
    {
        List<FaceEntry>? r = null;
        foreach (FaceEntry e in set)
        {
            if (e.Style == FontStyleKind.Italic)
            {
                (r ??= []).Add(e);
            }
        }

        return r;
    }

    private static (float Lo, float Hi)? Angles(FaceEntry e, bool mirror)
    {
        switch (e.Style)
        {
            case FontStyleKind.Normal:
                return (0, 0);
            case FontStyleKind.Oblique:
                return mirror ? (-e.ObliqueMax, -e.ObliqueMin) : (e.ObliqueMin, e.ObliqueMax);
            default:
                return null;
        }
    }

    private static List<FaceEntry>? Contains(List<FaceEntry> set, float angle, bool mirror)
    {
        List<FaceEntry>? r = null;
        foreach (FaceEntry e in set)
        {
            if (Angles(e, mirror) is { } a && angle >= a.Lo && angle <= a.Hi)
            {
                (r ??= []).Add(e);
            }
        }

        return r;
    }

    // The faces holding the nearest angle inside the window [wlo, whi]: the lowest angle when ascending, the highest when not.
    private static List<FaceEntry>? Oblique(List<FaceEntry> set, float wlo, float whi, bool ascending, bool mirror)
    {
        bool have = false;
        float best = 0;
        foreach (FaceEntry e in set)
        {
            if (Angles(e, mirror) is not { } a)
            {
                continue;
            }

            float lo = Math.Max(a.Lo, wlo);
            float hi = Math.Min(a.Hi, whi);
            if (lo > hi)
            {
                continue;
            }

            float v = ascending ? lo : hi;
            if (!have || (ascending ? v < best : v > best))
            {
                have = true;
                best = v;
            }
        }

        if (!have)
        {
            return null;
        }

        List<FaceEntry>? r = null;
        foreach (FaceEntry e in set)
        {
            if (Angles(e, mirror) is { } a && best >= a.Lo && best <= a.Hi)
            {
                (r ??= []).Add(e);
            }
        }

        return r;
    }

    private static float WidthClassToPercent(FontFace face)
    {
        ReadOnlySpan<byte> os2 = face.GetTable("OS/2").Span;
        if (os2.Length >= 8)
        {
            int w = (os2[6] << 8) | os2[7];
            return w switch
            {
                1 => 50,
                2 => 62.5f,
                3 => 75,
                4 => 87.5f,
                6 => 112.5f,
                7 => 125,
                8 => 150,
                9 => 200,
                _ => 100,
            };
        }

        return 100;
    }

    // ---- fallback --------------------------------------------------------------------------------------------------

    // The host's installed colour emoji face, asked for once per provider and loaded on first use.
    private ISystemFontProvider? _emojiProvider;
    private ResolvedFace? _installedEmoji;

    internal ResolvedFace? FindInstalledColorEmoji()
    {
        ISystemFontProvider? provider = SystemFonts;
        if (provider is null)
        {
            return null;
        }

        if (!ReferenceEquals(_emojiProvider, provider))
        {
            _emojiProvider = provider;
            _installedEmoji = null;
            SystemFontFace? sf = provider.FindColorEmojiFace();
            if (sf is not null && (_nextId - _released) < MaxFaces)
            {
                _installedEmoji = new ResolvedFace(FaceEntry.FromSystem(_nextId++, sf), false, false, 0);
            }
        }

        if (_installedEmoji is { } rf && !rf.Entry.IsFailed && rf.Entry.EnsureLoaded(this))
        {
            return rf;
        }

        return null;
    }

    internal ResolvedFace? FindSystemFallback(int codePoint, ResolvedFontList list)
    {
        FontRequest request = list.Request;
        string? language = request.Language;
        ISystemFontProvider? provider = SystemFonts;
        if (string.IsNullOrEmpty(language))
        {
            language = null;
        }

        if (provider is null || _noSystemFallback.Contains((codePoint, language, request.Weight, request.Style)))
        {
            return null;
        }

        SystemFontFace? sf = provider.FindFallback(codePoint, language, request.Weight, request.Style);
        if (sf is not null)
        {
            if (!_systemFallback.TryGetValue(sf, out FaceEntry? entry))
            {
                if ((_nextId - _released) >= MaxFaces)
                {
                    return null;
                }

                entry = FaceEntry.FromSystem(_nextId++, sf);
                _systemFallback[sf] = entry;
            }

            if (entry.EnsureLoaded(this) && entry.HasGlyph(codePoint, this))
            {
                return list.Installed(entry);
            }
        }

        if (_noSystemFallback.Count >= MaxMissingMemo)
        {
            _noSystemFallback.Clear();
        }

        _noSystemFallback.Add((codePoint, language, request.Weight, request.Style));
        return null;
    }

    // ---- loading ---------------------------------------------------------------------------------------------------

    // local() of a platform UI family (system-ui, ui-serif, ui-rounded, ...) that no installed font answers stands for the registered family
    // the host maps that keyword to; any other name is never matched against the packaged fonts.
    private FontFace? PlatformUiFace(string name, FaceEntry self)
    {
        GenericFamily g = FontFamilyName.GenericFromKeyword(name);
        if (g is < GenericFamily.SystemUi or > GenericFamily.UiRounded)
        {
            return null;
        }

        if (FindFamily(ResolveGeneric(g), true, !_generic.ContainsKey(g), out _) is { Count: > 0 } faces && !ReferenceEquals(faces[0], self) && faces[0].EnsureLoaded(this))
        {
            return faces[0].Face;
        }

        return null;
    }

    /// <summary>The bounds on installed fonts (<see cref="ISystemFontProvider"/> faces and <c>local()</c> sources). Default <see cref="FontLimits.Installed"/>; web fonts use <see cref="Limits"/>.</summary>
    public FontLimits InstalledLimits { get; set; } = FontLimits.Installed;

    private readonly Dictionary<string, WeakReference<byte[]>> _installedFiles = new(StringComparer.Ordinal);

    // One copy of a font file for all the faces that name it (FileKey) while one of them is alive.
    private byte[]? ReadInstalled(SystemFontFace face)
    {
        string? key = face.FileKey;
        if (key is not null && _installedFiles.TryGetValue(key, out WeakReference<byte[]>? weak) && weak.TryGetTarget(out byte[]? shared))
        {
            return shared;
        }

        byte[]? bytes = face.Load();
        if (key is not null && bytes is not null)
        {
            if (_installedFiles.Count > 256)
            {
                _installedFiles.Clear();
            }

            _installedFiles[key] = new WeakReference<byte[]>(bytes);
        }

        return bytes;
    }

    internal FontFace? LoadFace(FaceEntry entry, byte[]? data, FontFaceRule? rule, SystemFontFace? system)
    {
        if (data is not null)
        {
            return Finish(FontLoader.Load(data, Limits), entry.Family);
        }

        if (system is not null)
        {
            byte[]? bytes = ReadInstalled(system);
            if (bytes is null)
            {
                Diagnostics.Report(new TextDiagnostic(TextDiagnosticKind.FontResourceMissing, Subject: system.Family, Detail: "The installed font could not be read."));
                return null;
            }

            return Finish(FontLoader.Load(bytes, InstalledLimits, true, system.FaceIndex), system.Family);
        }

        if (rule is null)
        {
            return null;
        }

        // CSS Fonts 4 §4.3: try each src entry in order; the first that loads is used.
        foreach (FontSource src in rule.Sources)
        {
            if (src.Kind == FontSourceKind.Local)
            {
                ISystemFontProvider? provider = SystemFonts;
                if (provider is null)
                {
                    if (PlatformUiFace(src.Value, entry) is { } uiFace)
                    {
                        return uiFace;
                    }

                    Diagnostics.Report(new TextDiagnostic(TextDiagnosticKind.SourceSkipped, Subject: src.Value, Detail: "local() needs a system font provider."));
                    continue;
                }

                SystemFontFace? sf = provider.FindByName(src.Value);
                byte[]? local = sf is null ? null : ReadInstalled(sf);
                if (local is null)
                {
                    if (PlatformUiFace(src.Value, entry) is { } uiFace)
                    {
                        return uiFace;
                    }

                    Diagnostics.Report(new TextDiagnostic(TextDiagnosticKind.SourceSkipped, Subject: src.Value, Detail: "No installed font has this name."));
                    continue;
                }

                FontFace? lf = Finish(FontLoader.Load(local, InstalledLimits, true, sf!.FaceIndex), src.Value);
                if (lf is not null)
                {
                    return lf;
                }

                continue;
            }

            if (!FormatSupported(src.Format) || !TechSupported(src.Tech))
            {
                Diagnostics.Report(new TextDiagnostic(TextDiagnosticKind.SourceSkipped, Subject: src.Value, Detail: "The format or technology is not supported."));
                continue;
            }

            string address = src.Modifiers is { } m && (_keys ?? Resolver) is { } host && !src.Value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? host.AddressWithModifiers(rule.BaseUrl is null ? src.Value : ResourceAddress.Resolve(rule.BaseUrl, src.Value), m)
                : src.Value;
            byte[]? file = address.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                ? DecodeDataUrl(address, Limits.MaxInputBytes)
                : Resolver?.LoadFont(address, rule.BaseUrl);
            if (file is null && !address.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && Resolver?.IsPending(address, rule.BaseUrl) == true)
            {
                // The sources are tried in order, so the ones after this one wait with it.
                entry.Waiting = true;
                Hold(entry, address, rule.BaseUrl);
                return null;
            }

            if (file is null)
            {
                Diagnostics.Report(new TextDiagnostic(TextDiagnosticKind.FontResourceMissing, Subject: src.Value, Detail: Resolver is null && !src.Value.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? "No resource resolver is set." : "The resource was not found."));
                continue;
            }

            FontFace? face = Finish(FontLoader.Load(file, Limits), src.Value);
            if (face is not null)
            {
                entry.Source = file;
                return face;
            }
        }

        return null;
    }

    private FontFace? Finish(FontLoadResult r, string subject)
    {
        if (r.Face is null)
        {
            Diagnostics.Report(new TextDiagnostic(TextDiagnosticKind.FontLoadFailed, Subject: subject, Detail: r.Detail));
        }

        return r.Face;
    }

    private static bool FormatSupported(string? format)
    {
        if (format is null)
        {
            return true;
        }

        return format is "woff2" or "woff" or "truetype" or "opentype" or "woff2-variations" or "woff-variations" or "truetype-variations" or "opentype-variations";
    }

    private static bool TechSupported(IReadOnlyList<string> tech)
    {
        foreach (string t in tech)
        {
            // Variable fonts load at their default instance; colour, AAT and palette technologies are not drawn.
            if (t is not ("features-opentype" or "variations" or "incremental"))
            {
                return false;
            }
        }

        return true;
    }

    // RFC 2397: data:[<mediatype>][;base64],<data>. Bounded by the input limit before anything is allocated.
    internal static byte[]? DecodeDataUrl(string url, int maxBytes)
    {
        int comma = url.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0)
        {
            return null;
        }

        bool base64 = url.AsSpan(5, comma - 5).EndsWith(";base64", StringComparison.OrdinalIgnoreCase);
        ReadOnlySpan<char> payload = url.AsSpan(comma + 1);
        if (base64)
        {
            if (payload.Length / 4L * 3 > maxBytes + 3)
            {
                return null;
            }

            var sb = new StringBuilder(payload.Length);
            string text = payload.Contains('%') ? PercentDecode(url, comma + 1, maxBytes * 2)[(comma + 1)..] : payload.ToString();
            foreach (char c in text)
            {
                if (c is not (' ' or '\t' or '\n' or '\r' or '\f'))
                {
                    sb.Append(c);
                }
            }

            byte[] buffer = new byte[(sb.Length / 4 * 3) + 3];
            return Convert.TryFromBase64String(sb.ToString(), buffer, out int written) && written <= maxBytes ? buffer.AsSpan(0, written).ToArray() : null;
        }

        if (payload.Length > maxBytes * 3L)
        {
            return null;
        }

        var bytes = new List<byte>(payload.Length);
        for (int i = 0; i < payload.Length; i++)
        {
            char c = payload[i];
            if (c == '%' && i + 2 < payload.Length && IsHex(payload[i + 1]) && IsHex(payload[i + 2]))
            {
                bytes.Add((byte)((CssValueTokenizer.HexValue(payload[i + 1]) << 4) | CssValueTokenizer.HexValue(payload[i + 2])));
                i += 2;
            }
            else if (c < 0x80)
            {
                bytes.Add((byte)c);
            }
            else
            {
                return null;
            }

            if (bytes.Count > maxBytes)
            {
                return null;
            }
        }

        return bytes.ToArray();
    }

    private static bool IsHex(char c) => c is (>= '0' and <= '9') or (>= 'a' and <= 'f') or (>= 'A' and <= 'F');

    private static string PercentDecode(string url, int from, int cap)
    {
        var sb = new StringBuilder(url.Length);
        sb.Append(url, 0, from);
        for (int i = from; i < url.Length && sb.Length < cap; i++)
        {
            if (url[i] == '%' && i + 2 < url.Length && IsHex(url[i + 1]) && IsHex(url[i + 2]))
            {
                sb.Append((char)((CssValueTokenizer.HexValue(url[i + 1]) << 4) | CssValueTokenizer.HexValue(url[i + 2])));
                i += 2;
            }
            else
            {
                sb.Append(url[i]);
            }
        }

        return sb.ToString();
    }
}
