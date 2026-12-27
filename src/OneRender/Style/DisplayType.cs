namespace OneRender.Style;

/// <summary>A computed <c>display</c> value in the two-value form of CSS Display 3 §2 (<c>block flow</c>, <c>inline flow-root</c>, <c>block flow list-item</c>, ...).</summary>
public readonly struct DisplayType : IEquatable<DisplayType>
{
    /// <summary>Creates a display value.</summary>
    /// <param name="outside">The outer type.</param>
    /// <param name="inside">The inner type.</param>
    /// <param name="isListItem">True for <c>list-item</c>.</param>
    public DisplayType(OuterDisplay outside, InnerDisplay inside, bool isListItem = false)
        : this(outside, inside, isListItem, false)
    {
    }

    /// <summary>Creates a display type that may be a run-in.</summary>
    /// <param name="outside">The outer type.</param>
    /// <param name="inside">The inner type.</param>
    /// <param name="isListItem">True for <c>list-item</c>.</param>
    /// <param name="isRunIn">True for <c>run-in</c>: an inline-level box that merges into the block that follows it (CSS Display 3 §7).</param>
    public DisplayType(OuterDisplay outside, InnerDisplay inside, bool isListItem, bool isRunIn)
    {
        Outside = outside;
        Inside = inside;
        IsListItem = isListItem;
        IsRunIn = isRunIn;
    }

    /// <summary>The outer display type.</summary>
    public OuterDisplay Outside { get; }

    /// <summary>The inner display type, or the table role for <see cref="OuterDisplay.TableInternal"/>.</summary>
    public InnerDisplay Inside { get; }

    /// <summary>True when the box also generates a marker.</summary>
    public bool IsListItem { get; }

    /// <summary>True for <c>run-in</c> (<c>run-in flow</c>): an inline-level box that, with the sequence of run-ins around it, is moved into the block that follows (CSS Display 3 §7). Blockifying drops it.</summary>
    public bool IsRunIn { get; }

    /// <summary><c>inline flow</c>, the initial value.</summary>
    public static DisplayType Inline => new(OuterDisplay.Inline, InnerDisplay.Flow);

    /// <summary><c>block flow</c>.</summary>
    public static DisplayType Block => new(OuterDisplay.Block, InnerDisplay.Flow);

    /// <summary><c>none</c>.</summary>
    public static DisplayType None => new(OuterDisplay.None, InnerDisplay.Flow);

    /// <summary>True for the ruby-base, ruby-text and ruby container types, which take part in a ruby container's structure (CSS Ruby 1 §2.1).</summary>
    public bool IsRubyInternal => Inside is InnerDisplay.RubyBase or InnerDisplay.RubyText or InnerDisplay.RubyBaseContainer or InnerDisplay.RubyTextContainer;

    /// <summary>True for <c>display: none</c>.</summary>
    public bool IsNone => Outside == OuterDisplay.None;

    /// <summary>True for <c>display: contents</c>.</summary>
    public bool IsContents => Outside == OuterDisplay.Contents;

    /// <summary>True for block-level display types.</summary>
    public bool IsBlockLevel => Outside == OuterDisplay.Block;

    /// <summary>True for inline-level display types.</summary>
    public bool IsInlineLevel => Outside == OuterDisplay.Inline;

    /// <summary>
    /// The blockified value (CSS Display 3 §2.7): inline-level types become block-level with the same inner type;
    /// plain <c>inline</c> becomes <c>block flow</c>; table-internal types become <c>block flow</c>; <c>none</c> and <c>contents</c> stay.
    /// </summary>
    public DisplayType Blockified() => Outside switch
    {
        OuterDisplay.Inline => new DisplayType(OuterDisplay.Block, IsRubyInternal ? InnerDisplay.Flow : Inside, IsListItem),
        OuterDisplay.TableInternal => Block,
        _ => this,
    };

    /// <summary>The value as CSS text, in the shortest form CSSOM serializes (<c>block</c>, <c>inline-block</c>, <c>list-item</c>, <c>flex</c>, ...).</summary>
    public string ToCss()
    {
        switch (Outside)
        {
            case OuterDisplay.None:
                return "none";
            case OuterDisplay.Contents:
                return "contents";
            case OuterDisplay.TableInternal:
                return Inside switch
                {
                    InnerDisplay.TableRowGroup => "table-row-group",
                    InnerDisplay.TableHeaderGroup => "table-header-group",
                    InnerDisplay.TableFooterGroup => "table-footer-group",
                    InnerDisplay.TableRow => "table-row",
                    InnerDisplay.TableCell => "table-cell",
                    InnerDisplay.TableColumnGroup => "table-column-group",
                    InnerDisplay.TableColumn => "table-column",
                    _ => "table-caption",
                };
        }

        bool block = Outside == OuterDisplay.Block;
        if (IsRunIn)
        {
            return "run-in";
        }

        if (IsListItem)
        {
            return Inside == InnerDisplay.Flow ? (block ? "list-item" : "inline list-item") : (block ? string.Empty : "inline ") + InsideName(Inside) + " list-item";
        }

        return Inside switch
        {
            InnerDisplay.Flow => block ? "block" : "inline",
            InnerDisplay.FlowRoot => block ? "flow-root" : "inline-block",
            InnerDisplay.Table => block ? "table" : "inline-table",
            InnerDisplay.Flex => block ? "flex" : "inline-flex",
            InnerDisplay.Grid => block ? "grid" : "inline-grid",
            InnerDisplay.GridLanes => block ? "grid-lanes" : "inline-grid-lanes",
            InnerDisplay.RubyBase => "ruby-base",
            InnerDisplay.RubyText => "ruby-text",
            InnerDisplay.RubyBaseContainer => "ruby-base-container",
            InnerDisplay.RubyTextContainer => "ruby-text-container",
            _ => block ? "block ruby" : "ruby",
        };
    }

    private static string InsideName(InnerDisplay inside) => inside switch
    {
        InnerDisplay.FlowRoot => "flow-root",
        InnerDisplay.Table => "table",
        InnerDisplay.Flex => "flex",
        InnerDisplay.Grid => "grid",
        InnerDisplay.GridLanes => "grid-lanes",
        _ => "flow",
    };

    /// <inheritdoc />
    public bool Equals(DisplayType other) => Outside == other.Outside && Inside == other.Inside && IsListItem == other.IsListItem && IsRunIn == other.IsRunIn;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is DisplayType d && Equals(d);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Outside, Inside, IsListItem, IsRunIn);

    /// <summary>Equality.</summary>
    public static bool operator ==(DisplayType left, DisplayType right) => left.Equals(right);

    /// <summary>Inequality.</summary>
    public static bool operator !=(DisplayType left, DisplayType right) => !left.Equals(right);

    /// <inheritdoc />
    public override string ToString() => ToCss();
}

/// <summary>
/// A computed color: gamma-encoded sRGB for painting, or the keyword <c>currentcolor</c> (CSS Color 4 §4.5: it stays a keyword in the
/// computed value). A color written in a modern space (<c>lab()</c>, <c>oklch()</c>, <c>color()</c>, <c>color-mix()</c>, relative colors)
/// also remembers its components in that space, because its serialization keeps them (CSS Color 4 §15, serializing a color).
/// </summary>
public readonly struct ColorValue : IEquatable<ColorValue>
{
    /// <summary>Creates a color.</summary>
    /// <param name="r">Red, 0 to 1.</param>
    /// <param name="g">Green, 0 to 1.</param>
    /// <param name="b">Blue, 0 to 1.</param>
    /// <param name="a">Alpha, 0 to 1.</param>
    /// <param name="isCurrentColor">True for <c>currentcolor</c>; the components are then ignored.</param>
    public ColorValue(float r, float g, float b, float a, bool isCurrentColor = false)
    {
        R = r;
        G = g;
        B = b;
        A = a;
        IsCurrentColor = isCurrentColor;
    }

    // The system color ButtonBorder (CSS Color 4 §6.2): the form-control look recognises it as the user agent's default border color.
    private ColorValue(float r, float g, float b, float a, bool isCurrentColor, bool isButtonBorder)
        : this(r, g, b, a, isCurrentColor)
    {
        IsButtonBorder = isButtonBorder;
    }

    internal static ColorValue SystemButtonBorder(float r, float g, float b) => new(r, g, b, 1, false, true);

    // A color that serializes in its own space: the sRGB channels paint, the components in space (code - 1) serialize.
    internal ColorValue(float r, float g, float b, float a, byte spaceCode, float c1, float c2, float c3, byte missing)
        : this(r, g, b, a)
    {
        SpaceCode = spaceCode;
        Missing = missing;
        C1 = c1;
        C2 = c2;
        C3 = c3;
    }

    // A color-mix() or relative color that uses currentcolor stays a function until it is used (CSS Color 5 section 10): it is evaluated
    // against the `color` of the element that paints it, also where it was inherited from another.
    private readonly DeferredColor? _deferred;

    internal ColorValue(RecursiveAI.OneHtml.Css.CssColor function)
        : this(0, 0, 0, 1) => _deferred = new DeferredColor(function);

    internal bool IsFunctionOfCurrentColor => _deferred is not null;

    /// <summary>Red, 0 to 1.</summary>
    public float R { get; }

    /// <summary>Green, 0 to 1.</summary>
    public float G { get; }

    /// <summary>Blue, 0 to 1.</summary>
    public float B { get; }

    /// <summary>Alpha, 0 to 1.</summary>
    public float A { get; }

    /// <summary>True for the keyword <c>currentcolor</c>.</summary>
    public bool IsCurrentColor { get; }

    // 0 for a color serialized as rgb() / rgba(); otherwise the OneHtml color space plus one, with the components below.
    internal byte SpaceCode { get; }

    // Bit i set: component i was written as `none` (CSS Color 4 §4.4), kept so the serialization says so.
    internal byte Missing { get; }

    // Set in Missing of a legacy color that came from hsl() or hwb() with a `none`: its component bits are not red, green and blue.
    internal const byte FromHslMask = 0x10;

    internal float C1 { get; }

    internal float C2 { get; }

    internal float C3 { get; }

    // Whether the color came from the system color keyword ButtonBorder. Its value is black or white, so the value alone cannot tell a
    // button's default border from an author's black one.
    internal bool IsButtonBorder { get; }

    /// <summary>Opaque black.</summary>
    public static ColorValue Black => new(0, 0, 0, 1);

    /// <summary>Transparent black.</summary>
    public static ColorValue Transparent => new(0, 0, 0, 0);

    /// <summary>The keyword <c>currentcolor</c>.</summary>
    public static ColorValue CurrentColor => new(0, 0, 0, 1, true);

    /// <summary>
    /// The color with <c>currentcolor</c> replaced by <paramref name="current"/>: the keyword becomes that color, and a <c>color-mix()</c> or
    /// relative color that uses it is computed with it.
    /// </summary>
    /// <param name="current">The element's <c>color</c>.</param>
    public ColorValue Resolve(ColorValue current) => IsCurrentColor ? current : _deferred is { } d ? d.Resolve(current) : this;

    /// <summary>
    /// The color in the form <c>getComputedStyle</c> serializes: <c>rgb(r, g, b)</c> or <c>rgba(r, g, b, a)</c> (alpha to three decimals,
    /// CSS Color 4 §16.1.1), the color's own function for a modern space (<c>lab(50 40 59.5)</c>, <c>color(srgb 1 0 0)</c>), or
    /// <c>currentcolor</c>.
    /// </summary>
    public string ToCss()
    {
        if (IsCurrentColor)
        {
            return "currentcolor";
        }

        if (_deferred is { } deferred)
        {
            return deferred.Function.ToCss();
        }

        if (SpaceCode != 0)
        {
            string text = RecursiveAI.OneHtml.Css.CssColor.Create((RecursiveAI.OneHtml.Css.ColorSpace)(SpaceCode - 1), C1, C2, C3, A).ToCss();
            return Missing == 0 ? text : WithNone(text, Missing);
        }

        return RecursiveAI.OneHtml.Css.CssColor.FromRgb(Channel(R), Channel(G), Channel(B), A).ToCss();
    }

    // Replaces the components flagged in <paramref name="missing"/> by the keyword none in "lab(a b c / alpha)" or "color(space a b c)".
    private static string WithNone(string text, byte missing)
    {
        int open = text.IndexOf('(', StringComparison.Ordinal);
        int slash = text.IndexOf(" / ", StringComparison.Ordinal);
        int end = slash >= 0 ? slash : text.Length - 1;
        string[] parts = text.Substring(open + 1, end - open - 1).Split(' ');
        int offset = parts.Length == 4 ? 1 : 0;
        for (int i = 0; i < 3 && offset + i < parts.Length; i++)
        {
            if ((missing & (1 << i)) != 0)
            {
                parts[offset + i] = "none";
            }
        }

        return string.Concat(text.AsSpan(0, open + 1), string.Join(' ', parts), text.AsSpan(end));
    }

    private static int Channel(float v) => (int)Math.Round(Math.Clamp(v, 0f, 1f) * 255, MidpointRounding.AwayFromZero);

    /// <inheritdoc />
    public bool Equals(ColorValue other) => R.Equals(other.R) && G.Equals(other.G) && B.Equals(other.B) && A.Equals(other.A) && IsCurrentColor == other.IsCurrentColor
        && SpaceCode == other.SpaceCode && Missing == other.Missing && C1.Equals(other.C1) && C2.Equals(other.C2) && C3.Equals(other.C3)
        && IsButtonBorder == other.IsButtonBorder && (_deferred is null ? other._deferred is null : other._deferred is { } o && _deferred.Function.Equals(o.Function));

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ColorValue c && Equals(c);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(R, G, B, A, IsCurrentColor, IsButtonBorder, _deferred?.Function);

    /// <summary>Equality.</summary>
    public static bool operator ==(ColorValue left, ColorValue right) => left.Equals(right);

    /// <summary>Inequality.</summary>
    public static bool operator !=(ColorValue left, ColorValue right) => !left.Equals(right);

    /// <inheritdoc />
    public override string ToString() => ToCss();
}

/// <summary>A computed border radius for one corner: horizontal and vertical radii, each a non-negative length-percentage (CSS Backgrounds 3 §5.1).</summary>
public readonly struct CornerRadius
{
    internal CornerRadius(Length horizontal, Length vertical)
    {
        Horizontal = horizontal;
        Vertical = vertical;
    }

    internal CornerRadius Scaled(double factor) => new(Horizontal.Scaled(factor), Vertical.Scaled(factor));

    /// <summary>The horizontal radius.</summary>
    public Length Horizontal { get; }

    /// <summary>The vertical radius.</summary>
    public Length Vertical { get; }
}

// The unresolved function of a color that depends on currentcolor, with the last value computed from it, so painting the same page again
// does not compute it again.
internal sealed class DeferredColor(RecursiveAI.OneHtml.Css.CssColor function)
{
    private Evaluated? _last;

    public RecursiveAI.OneHtml.Css.CssColor Function { get; } = function;

    public ColorValue Resolve(ColorValue current)
    {
        // A function cannot be evaluated against another function; `color` never is one.
        if (current.IsFunctionOfCurrentColor)
        {
            return current;
        }

        Evaluated? last = _last;
        if (last is not null && last.Current == current)
        {
            return last.Result;
        }

        var from = current.SpaceCode != 0
            ? RecursiveAI.OneHtml.Css.CssColor.Create((RecursiveAI.OneHtml.Css.ColorSpace)(current.SpaceCode - 1), current.C1, current.C2, current.C3, current.A)
            : RecursiveAI.OneHtml.Css.CssColor.Create(RecursiveAI.OneHtml.Css.ColorSpace.Srgb, current.R, current.G, current.B, current.A);
        RecursiveAI.OneHtml.Css.CssColor c = Function.Resolve(from);
        (double r, double g, double b, double a) = c.ToSrgb();
        ColorValue result = c.IsLegacy ? new ColorValue((float)r, (float)g, (float)b, (float)a)
            : new ColorValue((float)r, (float)g, (float)b, (float)a, (byte)((int)c.Space + 1), (float)c.C1, (float)c.C2, (float)c.C3, c.MissingMask);
        _last = new Evaluated(current, result);
        return result;
    }

    private sealed record Evaluated(ColorValue Current, ColorValue Result);
}
