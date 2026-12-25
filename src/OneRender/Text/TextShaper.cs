using OneFont;

namespace OneRender.Text;

/// <summary>
/// The text service inline layout calls: it chooses a face for every character (CSS Fonts 4 §5.2 to §5.4), shapes the text
/// with OneFont and returns <see cref="ShapedText"/>s, caching them by text, font, size, direction and features.
/// </summary>
/// <remarks>
/// A shaper belongs to one thread at a time. Frame-path use is allocation-free: <see cref="Shape(System.ReadOnlySpan{char}, FontRequest, bool, VerticalTextMode)"/> returns a cached run
/// without allocating, and <see cref="ShapeInto(ShapedText, System.ReadOnlySpan{char}, FontRequest, bool, VerticalTextMode)"/> reuses the caller's run once its buffers have grown to fit.
/// </remarks>
public sealed class TextShaper
{
    /// <summary>The longest text one call shapes, in UTF-16 code units. Longer text is refused with an <see cref="ArgumentException"/>.</summary>
    public const int MaxRunLength = 1 << 20;

    /// <summary>The longest text the cache keeps; longer runs are shaped but not cached.</summary>
    public const int MaxCachedLength = 2048;

    private const int MaxClusterCodePoints = 32;
    private const int Ways = 4;

    private struct CacheEntry
    {
        public int Hash;
        public int Tick;
        public float Size;
        public bool Rtl;
        public VerticalTextMode Vertical;
        public ResolvedFontList? List;
        public ShapedText? Run;
    }

    private readonly FontCatalog _fonts;
    private readonly CacheEntry[] _cache;
    private readonly int _mask;
    private int _tick;
    private int _cached;
    private readonly ShapedRun _shaped = new();
    private int[] _segStart = new int[16];
    private int[] _segLength = new int[16];
    private ResolvedFace?[] _segFace = new ResolvedFace?[16];
    private byte[] _segOrient = new byte[16]; // 0 sideways, 1 upright, 2 upright only where the font has a vertical form
    private int _segCount;
    private int[] _oStart = new int[16];
    private int[] _oLength = new int[16];
    private ResolvedFace?[] _oFace = new ResolvedFace?[16];
    private byte[] _oOrient = new byte[16];
    private int[] _probe = new int[8];
    private ShapingOptions? _verticalOptions;
    private ResolvedFontList? _verticalFor;

    /// <summary>Creates a shaper over a collection.</summary>
    /// <param name="fonts">The faces to match and shape with.</param>
    /// <param name="cacheCapacity">The most runs the cache holds, rounded up to a power of two (at least 4, at most 1,048,576). Default 4096. A full cache replaces its least recently used entry.</param>
    public TextShaper(FontCatalog fonts, int cacheCapacity = 4096)
    {
        ArgumentNullException.ThrowIfNull(fonts);
        ArgumentOutOfRangeException.ThrowIfLessThan(cacheCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(cacheCapacity, 1 << 20);
        _fonts = fonts;
        int size = Ways;
        while (size < cacheCapacity)
        {
            size <<= 1;
        }

        _cache = new CacheEntry[size];
        _mask = size - 1;
    }

    /// <summary>The collection the shaper matches against.</summary>
    public FontCatalog Fonts => _fonts;

    /// <summary>The number of runs in the cache.</summary>
    public int CachedRuns => _cached;

    /// <summary>The most runs the cache holds.</summary>
    public int CacheCapacity => _cache.Length;

    /// <summary>Empties the cache.</summary>
    public void ClearCache()
    {
        Array.Clear(_cache);
        _cached = 0;
    }

    /// <summary>
    /// Shapes text, or returns the cached run for the same text, font, size, direction and features. A cache hit allocates nothing.
    /// </summary>
    /// <param name="text">The text of one directional run (the caller splits paragraphs by bidi level; see <see cref="TextAnalysis"/>).</param>
    /// <param name="request">The computed font properties, including the size.</param>
    /// <param name="rightToLeft">Whether the run is right to left.</param>
    /// <returns>The shared run; do not change it. An empty text gives an empty run.</returns>
    /// <exception cref="ArgumentException">The text is longer than <see cref="MaxRunLength"/>.</exception>
    public ShapedText Shape(ReadOnlySpan<char> text, FontRequest request, bool rightToLeft = false) => Shape(text, request, rightToLeft, VerticalTextMode.None);

    /// <summary>Shapes a run that may stand in a vertical line; see <see cref="Shape(ReadOnlySpan{char}, FontRequest, bool)"/>.</summary>
    /// <param name="text">The text.</param>
    /// <param name="request">The computed font properties, including the size.</param>
    /// <param name="rightToLeft">Whether the run is right to left.</param>
    /// <param name="vertical">How the characters stand in a vertical line; <see cref="VerticalTextMode.None"/> shapes a horizontal run.</param>
    /// <returns>The shared run; do not change it. An empty text gives an empty run.</returns>
    /// <exception cref="ArgumentException">The text is longer than <see cref="MaxRunLength"/>.</exception>
    public ShapedText Shape(ReadOnlySpan<char> text, FontRequest request, bool rightToLeft, VerticalTextMode vertical)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (text.Length > MaxCachedLength)
        {
            var big = new ShapedText();
            ShapeInto(big, text, request, rightToLeft, vertical);
            return big;
        }

        ResolvedFontList list = _fonts.Resolve(request);
        int hash = Hash(text, list.Id, request.Size, rightToLeft, vertical);
        // Two candidate sets from independent bits of the hash: a word whose first set is full goes to the second, so a cache that is
        // far from full does not evict (one set alone overflows by chance, with 1000 words in 4096 slots).
        int baseIndex = hash & _mask & ~(Ways - 1);
        int altIndex = (int)((((uint)hash * 2654435761u) >> 11) & (uint)_mask) & ~(Ways - 1);
        for (int set = 0; set < 2; set++)
        {
            int at = set == 0 ? baseIndex : altIndex;
            for (int k = 0; k < Ways; k++)
            {
                ref CacheEntry e = ref _cache[at + k];
                if (e.Run is not null && e.Hash == hash && ReferenceEquals(e.List, list) && e.Size == request.Size && e.Rtl == rightToLeft && e.Vertical == vertical && text.SequenceEqual(e.Run.Text))
                {
                    e.Tick = ++_tick;
                    return e.Run;
                }
            }
        }

        var run = new ShapedText();
        ShapeInto(run, text, request, rightToLeft, vertical);
        list = _fonts.Resolve(request); // a font that failed to load while shaping makes the first list stale

        int victim = -1;
        for (int set = 0; set < 2 && victim < 0; set++)
        {
            int at = set == 0 ? baseIndex : altIndex;
            for (int k = 0; k < Ways; k++)
            {
                if (_cache[at + k].Run is null)
                {
                    victim = at + k;
                    break;
                }
            }
        }

        if (victim < 0)
        {
            // Both sets are full: replace the least recently used entry of either.
            victim = baseIndex;
            for (int set = 0; set < 2; set++)
            {
                int at = set == 0 ? baseIndex : altIndex;
                for (int k = 0; k < Ways; k++)
                {
                    if (_cache[at + k].Tick < _cache[victim].Tick)
                    {
                        victim = at + k;
                    }
                }
            }
        }

        if (_cache[victim].Run is null)
        {
            _cached++;
        }

        _cache[victim] = new CacheEntry { Hash = Hash(text, list.Id, request.Size, rightToLeft, vertical), Tick = ++_tick, Size = request.Size, Rtl = rightToLeft, Vertical = vertical, List = list, Run = run };
        return run;
    }

    /// <summary>
    /// Shapes text into a run the caller keeps and reuses. After the run's buffers have grown to fit, a call allocates nothing.
    /// The cache is not used.
    /// </summary>
    /// <param name="run">Receives the result; its previous content is replaced.</param>
    /// <param name="text">The text of one directional run.</param>
    /// <param name="request">The computed font properties, including the size.</param>
    /// <param name="rightToLeft">Whether the run is right to left.</param>
    /// <exception cref="ArgumentException">The text is longer than <see cref="MaxRunLength"/>.</exception>
    public void ShapeInto(ShapedText run, ReadOnlySpan<char> text, FontRequest request, bool rightToLeft = false) => ShapeInto(run, text, request, rightToLeft, VerticalTextMode.None);

    /// <summary>Shapes into a caller-owned run a text that may stand in a vertical line; see <see cref="ShapeInto(ShapedText, ReadOnlySpan{char}, FontRequest, bool)"/>.</summary>
    /// <param name="run">The run to fill.</param>
    /// <param name="text">The text.</param>
    /// <param name="request">The computed font properties, including the size.</param>
    /// <param name="rightToLeft">Whether the run is right to left.</param>
    /// <param name="vertical">How the characters stand in a vertical line; <see cref="VerticalTextMode.None"/> shapes a horizontal run.</param>
    /// <exception cref="ArgumentException">The text is longer than <see cref="MaxRunLength"/>.</exception>
    public void ShapeInto(ShapedText run, ReadOnlySpan<char> text, FontRequest request, bool rightToLeft, VerticalTextMode vertical)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(request);
        if (text.Length > MaxRunLength)
        {
            throw new ArgumentException("The text is too long to shape in one run.", nameof(text));
        }

        // A face that fails or starts to wait while we work changes the faces; match again with the new list. A list also stays stale
        // while one of its faces waits for its file, and then the same list comes back: there is nothing to do again.
        for (int attempt = 0; ; attempt++)
        {
            ResolvedFontList list = _fonts.Resolve(request);
            run.Begin(text, request.Size, rightToLeft);
            if (text.Length == 0)
            {
                return;
            }

            if (list.PrimaryFace is null)
            {
                _fonts.Diagnostics.Report(new TextDiagnostic(TextDiagnosticKind.NoFonts));
                run.Finish(false);
                return;
            }

            _emojiRequest = request.Features.EmojiPresentation;
            Segmentations++;
            SegmentByFace(text, list);
            if (vertical != VerticalTextMode.None)
            {
                SplitByOrientation(text, vertical);
            }

            bool stale = list.IsStale;
            if (stale && attempt < FontCatalog.MaxFaces && !ReferenceEquals(_fonts.Resolve(request), list))
            {
                continue;
            }

            ShapeSegments(run, text, list, request.Size, rightToLeft);
            return;
        }
    }

    // How often text was matched against its faces (for tests).
    internal long Segmentations { get; private set; }

    // ---- choosing faces --------------------------------------------------------------------------------------------

    private byte _emojiRequest; // font-variant-emoji of the run being segmented: 0 normal, else a FontFeatureSettings.Emoji* value

    private void SegmentByFace(ReadOnlySpan<char> text, ResolvedFontList list)
    {
        _segCount = 0;
        ResolvedFace primary = list.PrimaryFace!;
        ResolvedFace? previous = null;
        // Joiners that open the run (a ZWJ at the start of a line asks the letter after it for its joined form) belong to the face of that
        // letter: in the primary face they would be a segment of their own and the letter would be shaped without them.
        int lead = 0;
        while (lead < text.Length && (text[lead] == (char)0x200C || text[lead] == (char)0x200D))
        {
            lead++;
        }

        int pos = lead < text.Length ? lead : 0;
        bool attach = pos > 0;
        while (pos < text.Length)
        {
            int length = TextSegmentation.GetGraphemeLength(text[pos..]);
            if (length < 1)
            {
                length = 1;
            }

            previous = ChooseForCluster(text.Slice(pos, length), pos, list, primary, previous);
            pos += length;
            if (attach && _segCount > 0)
            {
                _segLength[0] += _segStart[0];
                _segStart[0] = 0;
                attach = false;
            }
        }

        if (_fonts.HasHeld)
        {
            KeepWaitingTextApart(text, list);
        }
    }

    private int[] _heldStart = [];
    private int[] _heldLength = [];
    private ResolvedFace?[] _heldFace = [];

    // Splits the segments where the pending faces a character would come from change (CSS Fonts 4 section 4.9).
    private void KeepWaitingTextApart(ReadOnlySpan<char> text, ResolvedFontList list)
    {
        int count = _segCount;
        if (_heldStart.Length < count)
        {
            _heldStart = new int[_segStart.Length];
            _heldLength = new int[_segStart.Length];
            _heldFace = new ResolvedFace?[_segStart.Length];
        }

        Array.Copy(_segStart, _heldStart, count);
        Array.Copy(_segLength, _heldLength, count);
        Array.Copy(_segFace, _heldFace, count);
        _segCount = 0;
        for (int s = 0; s < count; s++)
        {
            ResolvedFace face = _heldFace[s]!;
            FontWait? wait = null;
            for (int pos = _heldStart[s], end = pos + _heldLength[s]; pos < end;)
            {
                int length = Math.Clamp(TextSegmentation.GetGraphemeLength(text[pos..]), 1, end - pos);
                // A cluster of invisible characters only goes with the one before it.
                for (int i = 0; i < length;)
                {
                    int cp = CodePointAt(text, pos + i, out int used);
                    if (!IsInvisible(cp))
                    {
                        wait = _fonts.WaitFor(list, cp, face.Entry);
                        break;
                    }

                    i += used;
                }

                AddUnit(pos, length, wait is null ? face : face.Waiting(wait));
                pos += length;
            }
        }
    }

    private ResolvedFace ChooseForCluster(ReadOnlySpan<char> cluster, int offset, ResolvedFontList list, ResolvedFace primary, ResolvedFace? previous)
    {
        Span<int> cps = stackalloc int[MaxClusterCodePoints];
        Span<int> at = stackalloc int[MaxClusterCodePoints];
        int count = 0;
        int baseIndex = -1;
        for (int i = 0; i < cluster.Length && count < MaxClusterCodePoints;)
        {
            int cp = CodePointAt(cluster, i, out int len);
            at[count] = i;
            cps[count] = cp;
            if (baseIndex < 0 && !IsInvisible(cp))
            {
                baseIndex = count;
            }

            count++;
            i += len;
        }

        if (baseIndex < 0)
        {
            // Only invisible characters (line feeds, joiners, selectors): they follow the cluster before.
            ResolvedFace f = previous ?? primary;
            AddUnit(offset, cluster.Length, f);
            return f;
        }

        int baseCp = cps[baseIndex];
        int presentation = PresentationOf(cps, count, baseIndex, baseCp, out bool byDefault);
        ResolvedFace? cover = null;
        ResolvedFace? whole = null;
        ResolvedFace? preferred = null; // the first face that covers the cluster and draws it in the presentation asked for
        bool wholeNamed = false; // the first covering face is one the author named in font-family
        bool preferredNamed = false;
        int slots = IsPrivateUse(baseCp) ? list.ListedSlots : list.Slots.Length;
        for (int s = 0; s < slots && (whole is null || (presentation != 0 && preferred is null)); s++)
        {
            FontSlot slot = list.Slots[s];
            if (IsPrivateUse(baseCp) && slot.IsGeneric)
            {
                continue; // §5.4: private-use characters are matched only against named families
            }

            ResolvedFace? f = slot.Select(baseCp, list);
            if (f is null)
            {
                continue;
            }

            cover ??= f;
            if (CoversAll(f, cps, count, baseIndex))
            {
                bool named = s < list.ListedSlots && !slot.IsGeneric;
                if (whole is null)
                {
                    whole = f;
                    wholeNamed = named;
                }

                if (presentation != 0 && IsColorFace(f) == (presentation == 2))
                {
                    preferred = f;
                    preferredNamed = named;
                }
            }
        }

        // A presentation that is only the character's default (no selector, sequence or property) keeps a font the author named that has it.
        if (byDefault && wholeNamed)
        {
            preferred = null;
        }

        // UTS #51 section 4: a cluster in emoji presentation draws with a colour emoji font before any text face that happens to cover it
        // (a symbol font has U+1F44D and U+2764 as outlines). The installed system emoji face comes first, a registered colour face next; a
        // font the author named in font-family that does the job still wins.
        if (presentation == 2 && !IsPrivateUse(baseCp) && !(preferred is not null && preferredNamed) && !(byDefault && wholeNamed))
        {
            ResolvedFace? installed = _fonts.FindInstalledColorEmoji();
            if (installed is not null && installed.Entry.InRange(baseCp) && installed.Entry.HasGlyph(baseCp, _fonts) && CoversAll(installed, cps, count, baseIndex))
            {
                AddUnit(offset, cluster.Length, installed);
                return installed;
            }
        }

        // A host that names no installed emoji face may still answer the fallback query with one (fontconfig picks a colour font for an emoji
        // character). When no listed face draws the cluster as colour emoji, that face beats a text face that merely covers the base character:
        // otherwise a heart with U+FE0F comes out as a black text heart and a skin-tone modifier as a separate square.
        if (presentation == 2 && preferred is null && !IsPrivateUse(baseCp) && !(byDefault && wholeNamed))
        {
            ResolvedFace? sys = _fonts.FindSystemFallback(baseCp, list);
            if (sys is not null && IsColorFace(sys) && CoversAll(sys, cps, count, baseIndex))
            {
                AddUnit(offset, cluster.Length, sys);
                return sys;
            }
        }

        // Text presentation, and the listed fonts that have the cluster are all colour fonts the author did not name: a text font of the
        // host's comes first.
        if (presentation == 1 && preferred is null && whole is not null && !wholeNamed && !IsPrivateUse(baseCp))
        {
            ResolvedFace? sys = _fonts.FindSystemFallback(baseCp, list);
            if (sys is not null && !IsColorFace(sys) && CoversAll(sys, cps, count, baseIndex))
            {
                preferred = sys;
            }
        }

        whole = preferred ?? whole;
        if (whole is not null)
        {
            AddUnit(offset, cluster.Length, whole);
            return whole;
        }

        if (cover is null)
        {
            ResolvedFace? sys = IsPrivateUse(baseCp) ? null : _fonts.FindSystemFallback(baseCp, list);
            if (sys is not null && CoversAll(sys, cps, count, baseIndex))
            {
                AddUnit(offset, cluster.Length, sys);
                return sys;
            }

            // Nothing has the base character: the first available face draws the missing-glyph shape for the whole cluster.
            AddUnit(offset, cluster.Length, primary);
            return primary;
        }

        // §5.3 step 3: the longest prefix one face supports stays together; the rest are matched one character at a time.
        int split = baseIndex + 1;
        while (split < count && (IsInvisible(cps[split]) || (cover.Entry.InRange(cps[split]) && cover.Entry.HasGlyph(cps[split], _fonts))))
        {
            split++;
        }

        int firstEnd = split < count ? at[split] : cluster.Length;
        AddUnit(offset, firstEnd, cover);
        for (int k = split; k < count; k++)
        {
            int from = at[k];
            int to = k + 1 < count ? at[k + 1] : cluster.Length;
            ResolvedFace? single = IsInvisible(cps[k]) ? cover : FindSingle(list, cps[k]);
            AddUnit(offset + from, to - from, single ?? cover);
        }

        // Code points beyond the inspected ones stay with the face of the last inspected one.
        return cover;
    }

    // CSS Fonts 4 section 6.7 and UTS #51 section 4.2: the presentation a character is drawn in. A variation selector after it decides (U+FE0E text,
    // U+FE0F emoji); else font-variant-emoji does for the characters that have an emoji form, where unicode means the character's own default.
    // 0 leaves the choice of face to the font list as it is, 1 asks for a text face, 2 for a color emoji face.
    private int PresentationOf(Span<int> cps, int count, int baseIndex, int baseCp, out bool byDefault)
    {
        byDefault = false;
        for (int i = baseIndex + 1; i < count; i++)
        {
            // UTS #51 section 1.4.2: a selector after a character with no emoji form is ignored.
            if (cps[i] == 0xFE0E && EmojiTables.Contains(EmojiTables.Emoji, baseCp))
            {
                return 1;
            }

            if (cps[i] == 0xFE0F && EmojiTables.Contains(EmojiTables.Emoji, baseCp))
            {
                return 2;
            }
        }

        // UTS #51 section 2: keycap, ZWJ, modifier, flag and tag sequences are emoji sequences; a face that draws them whole as colour
        // emoji beats a text face that has only their first character.
        if (IsEmojiSequence(cps, count, baseIndex, baseCp))
        {
            return 2;
        }

        if (!EmojiTables.Contains(EmojiTables.Emoji, baseCp))
        {
            return 0;
        }

        if (_emojiRequest == 0)
        {
            // UTS #51 section 4: where nothing says otherwise a character is drawn in its default presentation, an emoji with
            // Emoji_Presentation=Yes and text without it (U+2714 is a check mark in the text colour, not a picture). The default yields
            // to a font the author named. The ASCII ones (digits, # and *) follow the font list: every text font has them.
            byDefault = baseCp >= 0x80;
            return !byDefault ? 0 : EmojiTables.Contains(EmojiTables.EmojiPresentation, baseCp) ? 2 : 1;
        }

        return _emojiRequest == FontFeatureSettings.EmojiText ? 1 : _emojiRequest == FontFeatureSettings.EmojiEmoji ? 2 : EmojiTables.Contains(EmojiTables.EmojiPresentation, baseCp) ? 2 : 1;
    }

    private static bool IsEmojiSequence(Span<int> cps, int count, int baseIndex, int baseCp)
    {
        bool emojiBase = EmojiTables.Contains(EmojiTables.Emoji, baseCp);
        for (int i = baseIndex + 1; i < count; i++)
        {
            int cp = cps[i];
            if (cp == 0x20E3 && baseCp is '#' or '*' or (>= '0' and <= '9'))
            {
                return true;
            }

            if (emojiBase && (cp is >= 0x1F3FB and <= 0x1F3FF or >= 0xE0020 and <= 0xE007F || (cp == 0x200D && i + 1 < count && EmojiTables.Contains(EmojiTables.Emoji, cps[i + 1]))))
            {
                return true;
            }

            if (cp is >= 0x1F1E6 and <= 0x1F1FF && baseCp is >= 0x1F1E6 and <= 0x1F1FF)
            {
                return true;
            }
        }

        return false;
    }

    // A face with color glyphs in any of the formats a font can carry them in draws emoji presentation.
    internal static bool IsColorFace(ResolvedFace f)
    {
        FontFace? face = f.Entry.Face;
        return face is not null && ((face.HasTable("CBLC") && face.HasTable("CBDT")) || face.HasTable("COLR") || face.HasTable("sbix") || face.HasTable("SVG "));
    }

    private bool CoversAll(ResolvedFace f, Span<int> cps, int count, int baseIndex)
    {
        for (int i = 0; i < count; i++)
        {
            if (i == baseIndex || IsInvisible(cps[i]))
            {
                continue;
            }

            if (!f.Entry.InRange(cps[i]) || !f.Entry.HasGlyph(cps[i], _fonts))
            {
                return false;
            }
        }

        return true;
    }

    private ResolvedFace? FindSingle(ResolvedFontList list, int cp)
    {
        int slots = IsPrivateUse(cp) ? list.ListedSlots : list.Slots.Length;
        for (int s = 0; s < slots; s++)
        {
            FontSlot slot = list.Slots[s];
            if (IsPrivateUse(cp) && slot.IsGeneric)
            {
                continue;
            }

            ResolvedFace? f = slot.Select(cp, list);
            if (f is not null)
            {
                return f;
            }
        }

        return IsPrivateUse(cp) ? null : _fonts.FindSystemFallback(cp, list);
    }

    private void AddUnit(int start, int length, ResolvedFace face)
    {
        if (length <= 0)
        {
            return;
        }

        if (_segCount > 0 && ReferenceEquals(_segFace[_segCount - 1], face) && _segStart[_segCount - 1] + _segLength[_segCount - 1] == start)
        {
            _segLength[_segCount - 1] += length;
            return;
        }

        if (_segCount == _segStart.Length)
        {
            int n = _segCount * 2;
            Array.Resize(ref _segStart, n);
            Array.Resize(ref _segLength, n);
            Array.Resize(ref _segFace, n);
            Array.Resize(ref _segOrient, n);
        }

        _segOrient[_segCount] = 0;
        _segStart[_segCount] = start;
        _segLength[_segCount] = length;
        _segFace[_segCount] = face;
        _segCount++;
    }

    internal static int CodePointAt(ReadOnlySpan<char> s, int index, out int length)
    {
        // A lone surrogate decodes as U+FFFD with length 1, as the shaper treats it.
        System.Text.Rune.DecodeFromUtf16(s[index..], out System.Text.Rune r, out length);
        return r.Value;
    }

    private static bool IsPrivateUse(int cp) => cp is (>= 0xE000 and <= 0xF8FF) or (>= 0xF0000 and <= 0xFFFFD) or (>= 0x100000 and <= 0x10FFFD);

    // Characters that draw nothing and so never decide which face a cluster uses.
    internal static bool IsInvisible(int cp) =>
        cp < 0x20 || (cp >= 0x7F && cp <= 0x9F) || cp is 0x00AD or 0x034F or 0x061C or 0xFEFF
        || (cp >= 0x180B && cp <= 0x180F) || (cp >= 0x200B && cp <= 0x200F) || (cp >= 0x2028 && cp <= 0x202E)
        || (cp >= 0x2060 && cp <= 0x206F) || (cp >= 0xFE00 && cp <= 0xFE0F) || (cp >= 0xE0000 && cp <= 0xE0FFF);

    // Default-ignorable format characters that are not spaces: they take part in bidi and joining but draw nothing.
    private static bool IsFormatControl(int cp) =>
        cp is 0x034F or 0x061C or 0xFEFF || (cp >= 0x180B && cp <= 0x180F) || (cp >= 0x200B && cp <= 0x200F) || (cp >= 0x202A && cp <= 0x202E) || (cp >= 0x2060 && cp <= 0x206F);

    // ---- orientation (CSS Writing Modes 4 section 5.1) -------------------------------------------------------------

    // Cuts each face segment where the characters change between standing upright and being set sideways. With `upright` every character
    // stands; with `mixed` the Vertical_Orientation of UAX 50 decides (Tu stands unless a sideways form is wanted, Tr is set sideways unless
    // the font has a vertical form for it, which is found out when the piece is shaped).
    private void SplitByOrientation(ReadOnlySpan<char> text, VerticalTextMode mode)
    {
        int n = 0;
        bool afterMong = false;
        for (int s = 0; s < _segCount; s++)
        {
            int pos = _segStart[s];
            int end = pos + _segLength[s];
            while (pos < end)
            {
                int length = Math.Min(TextSegmentation.GetGraphemeLength(text[pos..end]), end - pos);
                if (length < 1)
                {
                    length = 1;
                }

                byte o = 0;
                if (mode == VerticalTextMode.Upright)
                {
                    // CSS Writing Modes 4 section 5.1: text-orientation: upright does not affect Mongolian and Phags-pa, which stay sideways.
                    int u = CodePointAt(text, pos, out _);
                    bool mong = (u >= 0x1800 && u <= 0x18AF) || (u >= 0xA840 && u <= 0xA877);
                    // A space between such words belongs to the sideways run, as in mixed orientation.
                    o = mong || (afterMong && u is 0x20 or 0xA0 or 0x202F) ? (byte)0 : (byte)1;
                    afterMong = mong || (afterMong && u is 0x20 or 0xA0 or 0x202F);
                }
                else
                {
                    int cp = CodePointAt(text, pos, out _);
                    // A line feed or other invisible leader takes the orientation of what it follows; invisible characters never decide.
                    if (IsInvisible(cp) && n > 0 && _oStart[n - 1] + _oLength[n - 1] == pos)
                    {
                        o = _oOrient[n - 1];
                    }
                    else
                    {
                        o = UnicodeProperties.GetVerticalOrientation(cp) switch
                        {
                            VerticalOrientation.Upright or VerticalOrientation.TransformedUpright => (byte)1,
                            VerticalOrientation.TransformedRotated => (byte)2,
                            _ => (byte)0,
                        };
                    }
                }

                if (n > 0 && o != 2 && _oOrient[n - 1] == o && ReferenceEquals(_oFace[n - 1], _segFace[s]) && _oStart[n - 1] + _oLength[n - 1] == pos)
                {
                    _oLength[n - 1] += length;
                }
                else
                {
                    if (n == _oStart.Length)
                    {
                        int m = n * 2;
                        Array.Resize(ref _oStart, m);
                        Array.Resize(ref _oLength, m);
                        Array.Resize(ref _oFace, m);
                        Array.Resize(ref _oOrient, m);
                    }

                    _oStart[n] = pos;
                    _oLength[n] = length;
                    _oFace[n] = _segFace[s];
                    _oOrient[n] = o;
                    n++;
                }

                pos += length;
            }
        }

        if (_segStart.Length < n)
        {
            Array.Resize(ref _segStart, n);
            Array.Resize(ref _segLength, n);
            Array.Resize(ref _segFace, n);
            Array.Resize(ref _segOrient, n);
        }

        Array.Copy(_oStart, _segStart, n);
        Array.Copy(_oLength, _segLength, n);
        Array.Copy(_oFace, _segFace, n);
        Array.Copy(_oOrient, _segOrient, n);
        _segCount = n;
    }

    // The options of a vertical run: those of the list with the vertical mode on.
    private ShapingOptions VerticalOptionsOf(ResolvedFontList list)
    {
        if (_verticalOptions is not null && ReferenceEquals(_verticalFor, list))
        {
            return _verticalOptions;
        }

        var o = new ShapingOptions { Vertical = true };
        // CSS Fonts 4 §6.4 (font-kerning): in vertical text the font's vertical kerning, vkrn, takes the place of kern; the author's
        // settings, added after it, still win.
        if (list.Options is not { Kerning: KerningMode.None })
        {
            o.Features.Add(new FontFeature("vkrn"));
        }

        if (list.Options is { } h)
        {
            o.Language = h.Language;
            o.Kerning = h.Kerning;
            foreach (FontFeature f in h.Features)
            {
                o.Features.Add(f);
            }
        }

        _verticalOptions = o;
        _verticalFor = list;
        return o;
    }

    // ---- shaping ---------------------------------------------------------------------------------------------------

    // CSS Fonts 4 section 4.7: the features a face's own @font-face rule names apply to its text, under what the request asks for.
    private static OneFont.ShapingOptions? WithDescriptor(FaceEntry entry, OneFont.ShapingOptions? request)
    {
        OneFont.FontFeature[]? own = entry.DescriptorFeatures;
        if (own is null || own.Length == 0)
        {
            return request;
        }

        if (entry.Merged is not null && ReferenceEquals(entry.MergedFor, request))
        {
            return entry.Merged;
        }

        var merged = new OneFont.ShapingOptions { Language = request?.Language, Kerning = request?.Kerning ?? OneFont.KerningMode.Normal, Script = request?.Script ?? 0 };
        foreach (OneFont.FontFeature f in own)
        {
            // A tag the request sets itself replaces the descriptor's setting for it.
            bool replaced = false;
            if (request is not null)
            {
                foreach (OneFont.FontFeature r in request.Features)
                {
                    replaced |= string.Equals(r.Tag, f.Tag, StringComparison.Ordinal);
                }
            }

            if (!replaced)
            {
                merged.Features.Add(f);
            }
        }

        if (request is not null)
        {
            foreach (OneFont.FontFeature f in request.Features)
            {
                merged.Features.Add(f);
            }
        }

        entry.MergedFor = request;
        entry.Merged = merged;
        return merged;
    }

    private void ShapeSegments(ShapedText run, ReadOnlySpan<char> text, ResolvedFontList list, float size, bool rtl)
    {
        for (int s = 0; s < _segCount; s++)
        {
            ResolvedFace face = _segFace[s]!.At(size);
            int start = _segStart[s];
            int length = _segLength[s];
            float adjust = list.AdjustFactor(face, size);
            float scale = size * adjust * face.SizeAdjust / face.Face.UnitsPerEm;
            int glyphStart = run.GlyphCount;
            int clusterStart = run.ClusterCountInternal;
            float advance = 0;
            bool upright = _segOrient[s] != 0;
            bool filtered = false;
            try
            {
                if (upright && _segOrient[s] == 2)
                {
                    upright = HasVerticalForm(text.Slice(start, length), face, rtl, list);
                }

                ShapingOptions? shapeOptions = upright ? VerticalOptionsOf(list) : WithDescriptor(face.Entry, list.Options);
                ReadOnlySpan<char> piece = StandIns(text.Slice(start, length), face.Face);
                TextShaping.ShapeRun(piece, face.Face, _shaped, rtl, shapeOptions);
                ShapedRun shaped = _shaped;
                if (!upright)
                {
                    // A font that has no glyph for a variation selector (Noto Color Emoji has none for U+FE0F), or has one but forms its ligature
                    // over the sequence without it (a keycap over 1 U+20E3), still has the ligature for the sequence without the selector: shape
                    // the text with the selectors left out and keep their place in the clusters. A selector that stays a glyph of its own is
                    // hidden below, so leaving it out is only worth it when it lets the font form something.
                    int survivors = SelectorGlyphs();
                    bool missing = SelectorWentMissing();
                    if ((missing || survivors > 0) && face.Entry.GetMorx() is null && FilterSelectors(piece))
                    {
                        TextShaping.ShapeRun(_vsText.AsSpan(0, _vsFiltered), face.Face, _shaped2, rtl, shapeOptions);
                        if (missing || _shaped2.GlyphCount < _shaped.GlyphCount - survivors)
                        {
                            shaped = _shaped2;
                            filtered = true;
                        }
                    }
                }

                FillView(shaped, filtered, length);
                if (!upright && face.Entry.GetMorx() is { } morx)
                {
                    ApplyMorx(morx, face.Face, piece);
                }
            }
            catch (FontFormatException)
            {
                // Damaged glyph data: the segment draws nothing, and the cluster map still covers the text.
                _fonts.Diagnostics.Report(new TextDiagnostic(TextDiagnosticKind.FontLoadFailed, Subject: face.FamilyName, Detail: "The font data is damaged."));
                run.AddCluster(start, length, glyphStart, 0, 0, false);
                run.AddSegment(face, glyphStart, 0, start, length, clusterStart, 1, 0, false, adjust * face.SizeAdjust);
                continue;
            }

            for (int ci = 0; ci < _vcN; ci++)
            {
                ViewCluster c = _vc[ci];
                int cs = c.Start, cl = c.Length;
                int clusterGlyphStart = run.GlyphCount;
                float clusterAdvance = 0;
                // Unicode default-ignorable format characters (bidi controls, joiners, invisible operators) never draw and take no room,
                // even in a font that has a glyph for them (Unicode 15 §5.21).
                // A cluster whose only unanswered characters are default-ignorable (a selector, a tag character) is not a missing glyph.
                bool clusterMissing = c.Missing && !(cl > 1 && HasVariationSelector(text.Slice(start + cs, cl)) && OnlyIgnorablesMissing(face.Face, text.Slice(start + cs, cl)));
                bool formatChar = cl > 0 && IsFormatControl(CodePointAt(text, start + cs, out int fl)) && fl == cl;
                // A space the font lacks is set with its space glyph, as wide as Chrome makes it with the same file: a no-break space as the
                // space (its Unicode decomposition), a figure space as the digit zero if the font has one, a narrow no-break space as half
                // the space, and an ideographic space as one em (a wide character, Unicode East Asian Width).
                char lone = cl == 1 ? text[start + cs] : '\0';
                int space = lone is '\u00A0' or '\u2007' or '\u202F' or '\u3000' && face.Face.GetGlyphIndex(lone) == 0 ? face.Face.GetGlyphIndex(' ') : 0;
                float spaceAdvance = 0;
                if (space != 0)
                {
                    clusterMissing = false;
                    int zero = lone == '\u2007' ? face.Face.GetGlyphIndex('0') : 0;
                    spaceAdvance = lone == '\u3000' ? face.Face.UnitsPerEm : face.Face.GetAdvance(zero != 0 ? zero : space) * (lone == '\u202F' ? 0.5f : 1f);
                }

                for (int gi = c.GlyphStart; gi < c.GlyphStart + c.GlyphCount; gi++)
                {
                    ViewGlyph g = _vg[gi];
                    if (upright)
                    {
                        // A column shaped by OneFont: the pen moves down by -YAdvance and the glyph's origin lies XOffset right and YOffset up
                        // of it. The run is laid out as a line turned a quarter turn, so the advance is along the line and the glyph's x
                        // offset is how far below the line's centre its origin lies.
                        float vadv = formatChar ? 0 : -g.YAdvance * scale;
                        run.AddGlyph(formatChar ? 0 : g.Id, vadv, -g.YOffset * scale, -g.XOffset * scale, start + cs);
                        clusterAdvance += vadv;
                        continue;
                    }

                    // U+2028 and U+2029 only separate lines or paragraphs; where a font has a glyph for one it is set as the font's space, not
                    // drawn as the character (Unicode 15 §5.8: they are not graphic characters).
                    // A variation selector no font glyph answers to (the font has no variation sequence for it) is a default-ignorable character
                    // too: it takes no room and draws nothing next to its base.
                    bool lostSelector = !formatChar && g.Id == 0 && cl > 1 && HasVariationSelector(text.Slice(start + cs, cl));
                    // Unicode 15 §5.21 and CSS Text 3 §4.1.2: a default-ignorable character that is a glyph of its own (a selector, a joiner or
                    // a tag character the font maps, Segoe UI Emoji's U+FE0F is 1.4 em wide) draws nothing and takes no room.
                    // A glyph a ligature made from the joiner and the character after it (Segoe UI Emoji's second figure of a family) is not the joiner's own glyph.
                    bool ignorable = !formatChar && IsDefaultIgnorableOrigin(g.Cp) && (g.Id == 0 || g.Id == face.Face.GetGlyphIndex(g.Cp));
                    int sepGlyph = !c.Missing && cl == 1 && start + cs < text.Length && text[start + cs] is '\u2028' or '\u2029' ? face.Face.GetGlyphIndex(' ') : space;
                    float adv = formatChar || lostSelector || ignorable ? 0 : space != 0 ? spaceAdvance * scale : sepGlyph != 0 ? face.Face.GetAdvance(sepGlyph) * scale : g.XAdvance * scale;
                    run.AddGlyph(formatChar || ignorable ? 0 : sepGlyph != 0 ? sepGlyph : g.Id, adv, ignorable ? 0 : g.XOffset * scale, ignorable ? 0 : -g.YOffset * scale, start + cs);
                    clusterAdvance += adv;
                }

                advance += clusterAdvance;
                run.AddCluster(start + cs, cl, clusterGlyphStart, run.GlyphCount - clusterGlyphStart, clusterAdvance, clusterMissing);
                if (clusterMissing && !formatChar)
                {
                    ReportMissing(run, text, start + cs, cl);
                }
            }

            run.AddSegment(face, glyphStart, run.GlyphCount - glyphStart, start, length, clusterStart, run.ClusterCountInternal - clusterStart, advance, upright, adjust * face.SizeAdjust);
        }

        run.Finish(rtl);
    }

    private char[] _standIns = [];

    // U+2011 is U+2010 with no line break at it (its compatibility decomposition, UnicodeData.txt), and most fonts have only the latter.
    // A font without it shapes U+2010 instead: one code unit for one, so clusters stay put, and only the glyphs change. The run keeps the
    // text as written, which is what line breaking, copying and searching read.
    private ReadOnlySpan<char> StandIns(ReadOnlySpan<char> piece, FontFace face)
    {
        const char NoBreakHyphen = '\u2011', Hyphen = '\u2010';
        if (!piece.Contains(NoBreakHyphen) || face.GetGlyphIndex(NoBreakHyphen) != 0 || face.GetGlyphIndex(Hyphen) == 0)
        {
            return piece;
        }

        if (_standIns.Length < piece.Length)
        {
            _standIns = new char[Math.Max(piece.Length, _standIns.Length * 2)];
        }

        Span<char> copy = _standIns.AsSpan(0, piece.Length);
        piece.CopyTo(copy);
        copy.Replace(NoBreakHyphen, Hyphen);
        return copy;
    }

    // ---- the shaped glyphs of one segment, as the emission loop reads them ----------------------------------------------------------

    private struct ViewCluster
    {
        public int Start;
        public int Length;
        public int GlyphStart;
        public int GlyphCount;
        public bool Missing;
    }

    private struct ViewGlyph
    {
        public int Id;
        public int XAdvance;
        public int XOffset;
        public int YOffset;
        public int YAdvance;
        public int Cp; // the first code point the glyph stands for
    }

    private ViewCluster[] _vc = new ViewCluster[16];
    private ViewGlyph[] _vg = new ViewGlyph[32];
    private ViewCluster[] _wc = new ViewCluster[16];
    private ViewGlyph[] _wg = new ViewGlyph[32];
    private int _vcN;
    private int _vgN;
    private readonly ShapedRun _shaped2 = new();
    private readonly MorxRunner _morx = new();

    // Copies a shaped run into the view, with each cluster's text range as the segment has it (the selectors' place restored when they were
    // left out of what the font saw).
    private void FillView(ShapedRun shaped, bool filtered, int length)
    {
        ReadOnlySpan<ShapedClusterRange> clusters = shaped.Clusters;
        ReadOnlySpan<ShapedGlyphOrigin> origins = shaped.Origins;
        if (_vc.Length < clusters.Length)
        {
            _vc = new ViewCluster[Math.Max(clusters.Length, _vc.Length * 2)];
        }

        if (_vg.Length < shaped.GlyphCount)
        {
            _vg = new ViewGlyph[Math.Max(shaped.GlyphCount, _vg.Length * 2)];
        }

        int gn = 0;
        for (int k = 0; k < clusters.Length; k++)
        {
            ShapedClusterRange c = clusters[k];
            int cs = c.Start, cl = c.Length;
            if (filtered)
            {
                // The selectors were left out of what the font saw; the cluster's text range still covers them (after its base).
                int e = c.Start + c.Length;
                cs = c.Start == 0 ? 0 : _vsMap[c.Start];
                cl = (e >= _vsFiltered ? length : _vsMap[e]) - cs;
            }

            int first = gn;
            ReadOnlySpan<ShapedGlyph> own = shaped.GlyphsOf(c);
            for (int j = 0; j < own.Length; j++)
            {
                ShapedGlyph g = own[j];
                int at = c.GlyphStart + j;
                _vg[gn++] = new ViewGlyph { Id = g.GlyphId, XAdvance = g.XAdvance, XOffset = g.XOffset, YOffset = g.YOffset, YAdvance = g.YAdvance, Cp = at < origins.Length ? origins[at].CodePoint : 0 };
            }

            _vc[k] = new ViewCluster { Start = cs, Length = cl, GlyphStart = first, GlyphCount = gn - first, Missing = c.HasMissingGlyph };
        }

        _vcN = clusters.Length;
        _vgN = gn;
    }

    // AAT morx (a font with it and no GSUB forms its sequences this way): run the table over the glyphs of the segment, then rebuild the
    // clusters. A cluster starts at the text offset its first glyph stands for; a ligature stands for where its earliest component starts and
    // swallows the clusters of the others; a glyph the table moved keeps the cluster of the text it stands for.
    private void ApplyMorx(MorxTable table, FontFace face, ReadOnlySpan<char> piece)
    {
        int length = piece.Length;
        if (_vgN == 0)
        {
            return;
        }

        // The shaper drops default-ignorable characters (joiners, selectors) from its glyphs; the table's states are written over the glyph a
        // font's cmap gives each character, so they are put back from the cmap, between the glyphs the shaper kept.
        _morx.Begin(_vgN);
        for (int k = 0; k < _vcN; k++)
        {
            ViewCluster vc = _vc[k];
            int j = 0;
            for (int at = vc.Start; at < vc.Start + vc.Length && at < length;)
            {
                int cp = CodePointAt(piece, at, out int len);
                int gi = vc.GlyphStart + j;
                if (j < vc.GlyphCount && _vg[gi].Cp == cp)
                {
                    _morx.Add(_vg[gi].Id, vc.Start, cp, gi);
                    j++;
                }
                else if (face.GetGlyphIndex(cp) is var id and not 0)
                {
                    if (_vgN == _vg.Length)
                    {
                        Array.Resize(ref _vg, _vg.Length * 2);
                    }

                    _vg[_vgN] = new ViewGlyph { Id = id, XAdvance = face.GetAdvance(id), Cp = cp };
                    _morx.Add(id, vc.Start, cp, _vgN++);
                }

                at += len;
            }

            for (; j < vc.GlyphCount; j++)
            {
                _morx.Add(_vg[vc.GlyphStart + j].Id, vc.Start, _vg[vc.GlyphStart + j].Cp, vc.GlyphStart + j);
            }
        }

        _morx.Run(table);
        ReadOnlySpan<MorxGlyph> result = _morx.Glyphs;
        if (result.Length == 0)
        {
            return;
        }

        // The two pairs of buffers swap roles below, and the cluster arrays are sized by clusters while the glyph arrays are sized by glyphs, so
        // each is checked on its own: a run of more than 16 clusters in a font with morx once found the spare cluster array too short.
        if (_wg.Length < result.Length)
        {
            _wg = new ViewGlyph[Math.Max(result.Length, _wg.Length * 2)];
        }

        if (_wc.Length < result.Length)
        {
            _wc = new ViewCluster[Math.Max(result.Length, _wc.Length * 2)];
        }

        int cn = 0;
        int clusterStart = 0;
        for (int k = 0; k < result.Length; k++)
        {
            MorxGlyph m = result[k];
            ViewGlyph v = m.Src >= 0 ? _vg[m.Src] : new ViewGlyph { Id = m.Id, XAdvance = face.GetAdvance(m.Id), Cp = m.Cp };
            _wg[k] = v;
            int start = k == 0 ? 0 : m.Start;
            if (k == 0 || start > clusterStart)
            {
                if (k > 0)
                {
                    _wc[cn - 1].Length = start - _wc[cn - 1].Start;
                }

                _wc[cn++] = new ViewCluster { Start = start, GlyphStart = k };
                clusterStart = start;
            }

            ref ViewCluster c = ref _wc[cn - 1];
            c.GlyphCount++;
            c.Missing |= v.Id == 0;
        }

        _wc[cn - 1].Length = length - _wc[cn - 1].Start;
        (_vg, _wg) = (_wg, _vg);
        (_vc, _wc) = (_wc, _vc);
        _vcN = cn;
        _vgN = result.Length;
    }

    // Default-ignorable characters that stand as glyphs of their own in a shaped run: variation selectors, joiners and tag characters.
    private static bool IsDefaultIgnorableOrigin(int cp) => cp is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF) or (>= 0xE0000 and <= 0xE007F) or 0x200C or 0x200D;

    // The number of glyphs of the shaped run that are a variation selector of their own: none went into a ligature.
    private int SelectorGlyphs()
    {
        int n = 0;
        foreach (ShapedGlyphOrigin o in _shaped.Origins)
        {
            if (o.CodePoint is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF))
            {
                n++;
            }
        }

        return n;
    }

    private char[] _vsText = new char[64];
    private int[] _vsMap = new int[65];
    private int _vsFiltered;

    // True when a cluster that holds a variation selector got glyph 0 for some glyph.
    private bool SelectorWentMissing()
    {
        foreach (ShapedGlyph g in _shaped.Glyphs)
        {
            if (g.GlyphId == 0)
            {
                return true;
            }
        }

        return false;
    }

    // Copies the piece without U+FE00..FE0F and U+E0100..E01EF, remembering each kept character's place. False when it holds none.
    private bool FilterSelectors(ReadOnlySpan<char> piece)
    {
        if (_vsText.Length < piece.Length)
        {
            _vsText = new char[Math.Max(piece.Length, _vsText.Length * 2)];
            _vsMap = new int[_vsText.Length + 1];
        }

        int n = 0;
        bool any = false;
        for (int i = 0; i < piece.Length;)
        {
            int cp = CodePointAt(piece, i, out int len);
            if (cp is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0100 and <= 0xE01EF))
            {
                any = true;
            }
            else
            {
                for (int k = 0; k < len; k++)
                {
                    _vsMap[n] = i + k;
                    _vsText[n++] = piece[i + k];
                }
            }

            i += len;
        }

        _vsFiltered = n;
        return any && n > 0;
    }

    private static bool OnlyIgnorablesMissing(FontFace face, ReadOnlySpan<char> cluster)
    {
        for (int i = 0; i < cluster.Length;)
        {
            int cp = CodePointAt(cluster, i, out int len);
            i += len;
            if (cp is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0000 and <= 0xE0FFF) or 0x200D or 0x200C)
            {
                continue;
            }

            if (face.GetGlyphIndex(cp) == 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasVariationSelector(ReadOnlySpan<char> cluster)
    {
        for (int i = 0; i < cluster.Length;)
        {
            int cp = CodePointAt(cluster, i, out int len);
            if (cp is (>= 0xFE00 and <= 0xFE0F) or (>= 0xE0000 and <= 0xE0FFF))
            {
                return true;
            }

            i += len;
        }

        return false;
    }

    // True when the font has a vertical form for the piece: shaping it for a column gives other glyphs than shaping it for a line.
    private bool HasVerticalForm(ReadOnlySpan<char> piece, ResolvedFace face, bool rtl, ResolvedFontList list)
    {
        TextShaping.ShapeRun(piece, face.Face, _shaped, rtl, VerticalOptionsOf(list));
        int n = 0;
        foreach (ShapedGlyph g in _shaped.Glyphs)
        {
            if (n == _probe.Length)
            {
                Array.Resize(ref _probe, n * 2);
            }

            _probe[n++] = g.GlyphId;
        }

        TextShaping.ShapeRun(piece, face.Face, _shaped, rtl, list.Options);
        int i = 0;
        foreach (ShapedGlyph g in _shaped.Glyphs)
        {
            if (i >= n || _probe[i] != g.GlyphId)
            {
                return true;
            }

            i++;
        }

        return i != n;
    }

    private void ReportMissing(ShapedText run, ReadOnlySpan<char> text, int at, int length)
    {
        // Name the first character of the cluster that draws something; controls and joiners never count as missing.
        for (int i = at; i < at + length && i < text.Length;)
        {
            int cp = CodePointAt(text, i, out int len);
            i += len;
            if (IsInvisible(cp))
            {
                continue;
            }

            var d = new TextDiagnostic(TextDiagnosticKind.MissingGlyph, cp, FontPackages.ForCodePoint(cp));
            run.NoteMissing(d);
            _fonts.Diagnostics.Report(d);
            return;
        }
    }

    private static int Hash(ReadOnlySpan<char> text, int listId, float size, bool rtl, VerticalTextMode vertical)
    {
        // FNV-1a over the code units: stable across runs, unlike the framework's randomized string hash.
        uint h = 2166136261;
        foreach (char c in text)
        {
            h = (h ^ c) * 16777619;
        }

        h = (h ^ (uint)listId) * 16777619;
        h = (h ^ (uint)BitConverter.SingleToInt32Bits(size)) * 16777619;
        h = (h ^ (rtl ? 1u : 0u)) * 16777619;
        h = (h ^ (uint)vertical) * 16777619;
        h ^= h >> 15;
        return (int)h;
    }
}
