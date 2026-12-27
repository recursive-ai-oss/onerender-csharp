using OneRender.Style;

namespace OneRender;

/// <summary>
/// The values of the CSS system colors (CSS Color 4 §6.2: <c>Canvas</c>, <c>CanvasText</c>, <c>AccentColor</c>, <c>Highlight</c> and the rest) a host
/// gives a page, laid over the engine's defaults (the values Chrome reports under <c>color-scheme: light</c> and <c>dark</c>). Pass one in
/// <see cref="HtmlPageOptions.SystemColors"/> or to <see cref="Interaction.InteractivePage.SetMedia"/>.
/// </summary>
/// <remarks>
/// A palette is immutable: each <c>With</c> returns a new one. It drives the keywords wherever they are used (author styles, the user agent style
/// sheet, the page canvas) and the colors native form controls draw with: <c>Field</c> is a field's face, <c>ButtonBorder</c> its border,
/// <c>AccentColor</c> the accent of <c>accent-color: auto</c> and <c>AccentColorText</c> the mark on it. A deprecated keyword (<c>Window</c>, <c>WindowText</c>…)
/// follows the current keyword it stands for unless it is set itself. The presets <see cref="ForcedLight"/> and <see cref="ForcedDark"/> are the forced colors
/// mode palettes of CSS Color Adjust 1 §5.2; use them, or the operating system's own colors, with a <see cref="RecursiveAI.OneHtml.Css.MediaFeatures"/> that has <c>ForcedColors</c> true.
/// </remarks>
public sealed class SystemColorPalette : IEquatable<SystemColorPalette>
{
    private readonly SortedDictionary<string, (ColorValue Light, ColorValue Dark)> _entries;
    private FormPaletteCache? _forms;

    private SystemColorPalette(SortedDictionary<string, (ColorValue, ColorValue)> entries) => _entries = entries;

    /// <summary>The engine's own colors: no overrides.</summary>
    public static SystemColorPalette Default { get; } = new(new SortedDictionary<string, (ColorValue, ColorValue)>(StringComparer.Ordinal));

    /// <summary>The light forced colors mode palette (CSS Color Adjust 1 §5.2): black on white, <c>Mark</c> and <c>MarkText</c> left alone.</summary>
    public static SystemColorPalette ForcedLight { get; } = Build(light: true);

    /// <summary>The dark forced colors mode palette (CSS Color Adjust 1 §5.2): white on black, <c>Mark</c> and <c>MarkText</c> left alone.</summary>
    public static SystemColorPalette ForcedDark { get; } = Build(light: false);

    private static SystemColorPalette Build(bool light)
    {
        // CSS Color Adjust 1 §5.2 tables, as 0xRRGGBB.
        (string, uint, uint)[] rows =
        [
            ("AccentColor", 0xFFFFFF, 0x000000), ("AccentColorText", 0x000000, 0xFFFFFF), ("ActiveText", 0x00009F, 0xFFFF00),
            ("ButtonBorder", 0x000000, 0xFFFFFF), ("ButtonFace", 0xFFFFFF, 0x000000), ("ButtonText", 0x000000, 0xFFFFFF),
            ("Canvas", 0xFFFFFF, 0x000000), ("CanvasText", 0x000000, 0xFFFFFF), ("Field", 0xFFFFFF, 0x000000),
            ("FieldText", 0x000000, 0xFFFFFF), ("GrayText", 0x600000, 0x3FF23F), ("Highlight", 0x37006E, 0x1AEBFF),
            ("HighlightText", 0xFFFFFF, 0x000000), ("LinkText", 0x00009F, 0xFFFF00), ("SelectedItem", 0x37006E, 0x1AEBFF),
            ("SelectedItemText", 0xFFFFFF, 0x000000), ("VisitedText", 0x00009F, 0xFFFF00),
        ];
        var d = new SortedDictionary<string, (ColorValue, ColorValue)>(StringComparer.Ordinal);
        foreach ((string name, uint l, uint k) in rows)
        {
            ColorValue c = FromArgb(0xFF000000u | (light ? l : k));
            d[name] = (c, c);
        }

        return new SystemColorPalette(d);
    }

    /// <summary>Whether this palette overrides no color.</summary>
    public bool IsDefault => _entries.Count == 0;

    /// <summary>A palette with the keyword <paramref name="name"/> set to <paramref name="argb"/> under both schemes.</summary>
    /// <param name="name">A CSS system color keyword, compared ignoring ASCII case: <c>AccentColor</c>, <c>Canvas</c>, <c>Highlight</c>…</param>
    /// <param name="argb">The color as <c>0xAARRGGBB</c> in sRGB.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a system color keyword.</exception>
    public SystemColorPalette With(string name, uint argb) => With(name, argb, argb);

    /// <summary>A palette with the keyword <paramref name="name"/> set to one color under the light scheme and another under the dark one.</summary>
    /// <param name="name">A CSS system color keyword, compared ignoring ASCII case.</param>
    /// <param name="lightArgb">The color under the light scheme as <c>0xAARRGGBB</c>.</param>
    /// <param name="darkArgb">The color under the dark scheme as <c>0xAARRGGBB</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="name"/> is not a system color keyword.</exception>
    public SystemColorPalette With(string name, uint lightArgb, uint darkArgb)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!SystemColors.IsName(name))
        {
            throw new ArgumentException("Not a CSS system color keyword: " + name, nameof(name));
        }

        string key = Canonical(name);
        var copy = new SortedDictionary<string, (ColorValue, ColorValue)>(_entries, StringComparer.Ordinal)
        {
            [key] = (FromArgb(lightArgb), FromArgb(darkArgb)),
        };
        return new SystemColorPalette(copy);
    }

    /// <summary>The color a keyword has under a scheme in this palette, or false when this palette leaves it to the defaults.</summary>
    /// <param name="name">A system color keyword.</param>
    /// <param name="dark">True for the dark scheme.</param>
    /// <param name="argb">The color as <c>0xAARRGGBB</c>.</param>
    public bool TryGet(string name, bool dark, out uint argb)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (TryGetValue(name, dark, out ColorValue c))
        {
            argb = ToArgb(c);
            return true;
        }

        argb = 0;
        return false;
    }

    internal bool TryGetValue(string name, bool dark, out ColorValue color)
    {
        if (_entries.Count > 0 && _entries.TryGetValue(Canonical(name), out (ColorValue Light, ColorValue Dark) e))
        {
            color = dark ? e.Dark : e.Light;
            return true;
        }

        color = default;
        return false;
    }

    // The keyword in the spelling the engine stores, so lookups ignore ASCII case.
    private static string Canonical(string name)
    {
        foreach (string known in KnownNames)
        {
            if (string.Equals(known, name, StringComparison.OrdinalIgnoreCase))
            {
                return known;
            }
        }

        return name;
    }

    private static readonly string[] KnownNames =
    [
        "AccentColor", "AccentColorText", "ActiveText", "ButtonBorder", "ButtonFace", "ButtonText", "Canvas", "CanvasText", "Field", "FieldText",
        "GrayText", "Highlight", "HighlightText", "LinkText", "Mark", "MarkText", "SelectedItem", "SelectedItemText", "VisitedText",
        "ActiveBorder", "ActiveCaption", "AppWorkspace", "Background", "ButtonHighlight", "ButtonShadow", "CaptionText", "InactiveBorder",
        "InactiveCaption", "InactiveCaptionText", "InfoBackground", "InfoText", "Menu", "MenuText", "Scrollbar", "ThreeDDarkShadow", "ThreeDFace",
        "ThreeDHighlight", "ThreeDLightShadow", "ThreeDShadow", "Window", "WindowFrame", "WindowText",
    ];

    private static ColorValue FromArgb(uint argb) =>
        new(((argb >> 16) & 255) / 255f, ((argb >> 8) & 255) / 255f, (argb & 255) / 255f, ((argb >> 24) & 255) / 255f);

    private static uint ToArgb(ColorValue c)
    {
        static uint Ch(float v) => (uint)Math.Round(Math.Clamp(v, 0f, 1f) * 255, MidpointRounding.AwayFromZero);
        return (Ch(c.A) << 24) | (Ch(c.R) << 16) | (Ch(c.G) << 8) | Ch(c.B);
    }

    private ColorValue[]? _lightAll, _darkAll;

    internal ColorValue[] AllColors(bool dark) => dark ? _darkAll ??= SystemColors.Collect(true, this) : _lightAll ??= SystemColors.Collect(false, this);

    /// <summary>The form-control colors derived from this palette for a scheme; made once per palette, scheme and forced colors mode.</summary>
    internal Painting.FormPalette Forms(bool dark, bool forced = false)
    {
        _forms ??= new FormPaletteCache();
        if (forced)
        {
            return dark ? _forms.ForcedDark ??= Painting.FormPalette.Derive(this, true, true) : _forms.ForcedLight ??= Painting.FormPalette.Derive(this, false, true);
        }

        return dark ? _forms.Dark ??= Painting.FormPalette.Derive(this, true) : _forms.Light ??= Painting.FormPalette.Derive(this, false);
    }

    private sealed class FormPaletteCache
    {
        public Painting.FormPalette? Light;
        public Painting.FormPalette? Dark;
        public Painting.FormPalette? ForcedLight;
        public Painting.FormPalette? ForcedDark;
    }

    /// <inheritdoc/>
    public bool Equals(SystemColorPalette? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        if (other is null || other._entries.Count != _entries.Count)
        {
            return false;
        }

        foreach (KeyValuePair<string, (ColorValue Light, ColorValue Dark)> e in _entries)
        {
            if (!other._entries.TryGetValue(e.Key, out (ColorValue Light, ColorValue Dark) o) || !o.Light.Equals(e.Value.Light) || !o.Dark.Equals(e.Value.Dark))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is SystemColorPalette p && Equals(p);

    /// <inheritdoc/>
    public override int GetHashCode()
    {
        var h = new HashCode();
        foreach (KeyValuePair<string, (ColorValue Light, ColorValue Dark)> e in _entries)
        {
            h.Add(e.Key);
            h.Add(e.Value.Light);
            h.Add(e.Value.Dark);
        }

        return h.ToHashCode();
    }
}
