using OneRender.Text;

namespace OneRender.Style;

/// <summary>
/// The written values of the properties that choose OpenType features (CSS Fonts 4 section 6 <c>font-variant-*</c> and section 7
/// <c>font-feature-settings</c>), each a validated keyword list or null for <c>normal</c>. Immutable, so a child shares its parent's.
/// The shaper's feature list is built from it on first use.
/// </summary>
internal sealed class FontFeatureSet : IEquatable<FontFeatureSet>
{
    public const int Ligatures = 0, Caps = 1, Numeric = 2, EastAsian = 3, Position = 4, Settings = 5, Alternates = 6, Emoji = 7, Kinds = 8;

    private readonly string?[] _text;
    private FontFeatureSettings? _resolved;

    private FontFeatureSet(string?[] text) => _text = text;

    public static FontFeatureSet Empty { get; } = new(new string?[Kinds]);

    public string? Get(int kind) => _text[kind];

    /// <summary>This set with one property changed; <c>normal</c> (or empty text) clears it.</summary>
    public FontFeatureSet With(int kind, string? text)
    {
        if (text is not null && (text.Length == 0 || text.Equals("normal", StringComparison.OrdinalIgnoreCase)))
        {
            text = null;
        }

        if (string.Equals(_text[kind], text, StringComparison.Ordinal))
        {
            return this;
        }

        var copy = (string?[])_text.Clone();
        copy[kind] = text;
        bool any = false;
        foreach (string? t in copy)
        {
            any |= t is not null;
        }

        return any ? new FontFeatureSet(copy) : Empty;
    }

    /// <summary>The settings the shaper takes, with kerning as <c>font-kerning</c> chose it and the optional ligatures off when letters are spaced.</summary>
    public FontFeatureSettings Resolve(bool kerningNone, bool spaced = false, FontFeatureValues? values = null, ReadOnlySpan<string> families = default)
    {
        FontFeatureSettings plain = ResolveFeatures(kerningNone, spaced, values, families);
        return _text[Emoji] is { } emoji ? plain.WithEmoji(EmojiCode(emoji)) : plain;
    }

    // font-variant-emoji (CSS Fonts 4 section 6.7) picks which face draws a character, not an OpenType feature: it travels with the features so
    // that requests, resolved font lists and shaped runs that differ in it stay apart.
    private static byte EmojiCode(string written) => written.Equals("text", StringComparison.OrdinalIgnoreCase) ? FontFeatureSettings.EmojiText : written.Equals("emoji", StringComparison.OrdinalIgnoreCase) ? FontFeatureSettings.EmojiEmoji : FontFeatureSettings.EmojiUnicode;

    private FontFeatureSettings ResolveFeatures(bool kerningNone, bool spaced, FontFeatureValues? values, ReadOnlySpan<string> families)
    {
        string? settings = _text[Settings];
        if (_text[Alternates] is { } alternates)
        {
            // font-variant-alternates sits below font-feature-settings: the settings come last and win.
            string alt = FontFeatureValues.ToSettings(alternates, values, families);
            settings = alt.Length == 0 ? settings : settings is null ? alt : alt + ", " + settings;
            string? ligs = SpacedLigatures(_text[Ligatures], spaced);
            return FontFeatureSettings.FromCss(kerningNone ? "none" : null, ligs, _text[Caps], _text[Numeric], _text[EastAsian], _text[Position], settings);
        }

        if (!kerningNone && !spaced)
        {
            return _resolved ??= FontFeatureSettings.FromCss(null, _text[Ligatures], _text[Caps], _text[Numeric], _text[EastAsian], _text[Position], _text[Settings]);
        }

        string? ligatures = SpacedLigatures(_text[Ligatures], spaced);
        return FontFeatureSettings.FromCss(kerningNone ? "none" : null, ligatures, _text[Caps], _text[Numeric], _text[EastAsian], _text[Position], _text[Settings]);
    }

    // CSS Text 3 §7.2 and the feature resolution order of CSS Fonts 4 §6.12: letter-spacing sits above font-variant-ligatures, so spaced letters
    // lose the optional ligatures whatever the property asked for; contextual forms stay as the property left them. font-feature-settings,
    // applied after, can still turn them on.
    private static string? SpacedLigatures(string? written, bool spaced)
    {
        const string off = "no-common-ligatures no-discretionary-ligatures no-historical-ligatures";
        if (!spaced)
        {
            return written;
        }

        return written is null or "normal" or "none" ? written is "none" ? written : off : written + " " + off;
    }

    /// <summary>The same features without <c>font-variant-position</c> and any <c>subs</c>/<c>sups</c> setting, for a font that lacks the glyphs.</summary>
    public FontFeatureSettings ResolveWithoutPosition(bool kerningNone) =>
        FontFeatureSettings.FromCss(kerningNone ? "none" : null, _text[Ligatures], _text[Caps], _text[Numeric], _text[EastAsian], null, _text[Settings]);

    public bool Equals(FontFeatureSet? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null)
        {
            return false;
        }

        for (int i = 0; i < Kinds; i++)
        {
            if (!string.Equals(_text[i], other._text[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    public override bool Equals(object? obj) => obj is FontFeatureSet o && Equals(o);

    public override int GetHashCode()
    {
        var h = new HashCode();
        foreach (string? t in _text)
        {
            h.Add(t, StringComparer.Ordinal);
        }

        return h.ToHashCode();
    }
}
