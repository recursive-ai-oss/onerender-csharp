using System.Text;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

/// <summary>What a <see cref="Length"/> holds.</summary>
public enum LengthKind : byte
{
    /// <summary>The keyword <c>auto</c>. Layout resolves it by the rules of the property.</summary>
    Auto,

    /// <summary>An absolute length in CSS px. Every absolute, font-relative and viewport-relative unit computes to this.</summary>
    Px,

    /// <summary>A percentage; <see cref="Length.Value"/> is the number as written (50 for <c>50%</c>). Layout supplies the basis.</summary>
    Percent,

    /// <summary>A <c>calc()</c>, <c>min()</c>, <c>max()</c> or <c>clamp()</c> that still contains a percentage; resolve with <see cref="Length.Resolve(double)"/>.</summary>
    Calc,

    /// <summary>A plain number (<c>line-height: 1.5</c>); <see cref="Length.Value"/> is the factor.</summary>
    Number,

    /// <summary>The keyword <c>normal</c> (<c>line-height</c>, <c>letter-spacing</c>, <c>word-spacing</c>).</summary>
    Normal,

    /// <summary>The keyword <c>none</c> (<c>max-width</c>, <c>max-height</c>).</summary>
    None,

    /// <summary>The keyword <c>min-content</c>.</summary>
    MinContent,

    /// <summary>The keyword <c>max-content</c>.</summary>
    MaxContent,

    /// <summary>The keyword <c>fit-content</c>.</summary>
    FitContent,

    /// <summary><c>fit-content(&lt;length&gt;)</c> with an absolute argument in <see cref="Length.Value"/> (px).</summary>
    FitContentPx,

    /// <summary><c>fit-content(&lt;percentage&gt;)</c> with the percentage in <see cref="Length.Value"/>.</summary>
    FitContentPercent,

    /// <summary>The keyword <c>stretch</c> (also written <c>-webkit-fill-available</c>).</summary>
    Stretch,

    /// <summary>The keyword <c>content</c> (<c>flex-basis</c>); reserved for the flex layout.</summary>
    Content,

    /// <summary>A <c>calc-size()</c> (CSS Values 5 §calc-size): a calculation over the size its basis resolves to during layout.</summary>
    CalcSize,
}

/// <summary>
/// A computed <c>&lt;length-percentage&gt;</c> or sizing keyword. Lengths are in CSS px; percentages and calculations
/// that contain percentages stay unresolved because their basis is only known during layout (CSS Values 4 §5.1.2).
/// </summary>
public readonly struct Length : IEquatable<Length>
{
    private readonly object? _calc;

    internal Length(LengthKind kind, double value, CalcValue? calc = null)
    {
        Kind = kind;
        Value = value;
        _calc = calc;
    }

    internal Length(CalcSizeValue calcSize)
    {
        Kind = LengthKind.CalcSize;
        Value = 0;
        _calc = calcSize;
    }

    /// <summary>The <c>calc-size()</c> behind a <see cref="LengthKind.CalcSize"/> value; null for every other kind.</summary>
    internal CalcSizeValue? CalcSize => _calc as CalcSizeValue;

    /// <summary>What the value is.</summary>
    public LengthKind Kind { get; }

    /// <summary>The number: px for <see cref="LengthKind.Px"/>, the percentage for <see cref="LengthKind.Percent"/>, the factor for <see cref="LengthKind.Number"/>; 0 for keywords.</summary>
    public double Value { get; }

    /// <summary>The keyword <c>auto</c>.</summary>
    public static Length Auto => new(LengthKind.Auto, 0);

    /// <summary>Zero px.</summary>
    public static Length Zero => new(LengthKind.Px, 0);

    /// <summary>The keyword <c>none</c>.</summary>
    public static Length None => new(LengthKind.None, 0);

    /// <summary>The keyword <c>normal</c>.</summary>
    public static Length Normal => new(LengthKind.Normal, 0);

    /// <summary>A length in px.</summary>
    /// <param name="px">The size; NaN becomes 0, and a size beyond ±<see cref="MaxMagnitude"/> (or infinite) is held at that limit.</param>
    public static Length FromPx(double px) => new(LengthKind.Px, Clamp(px));

    /// <summary>A percentage.</summary>
    /// <param name="percent">The number as written (50 for <c>50%</c>); NaN becomes 0.</param>
    public static Length FromPercent(double percent) => new(LengthKind.Percent, Clamp(percent));

    /// <summary>
    /// The largest size, in px, a length or percentage keeps. CSS Values 4 section 5.1 lets an implementation hold a number it cannot
    /// represent at its limit; without this a width such as <c>1e911px</c> reads as infinity and the geometry built from it is NaN.
    /// The limit is the one other browsers use for layout units.
    /// </summary>
    internal const double MaxMagnitude = 33554428;

    /// <summary>A number held to ±<see cref="MaxMagnitude"/>; NaN becomes 0.</summary>
    internal static double Clamp(double v) => double.IsNaN(v) ? 0 : Math.Clamp(v, -MaxMagnitude, MaxMagnitude);

    /// <summary>True for <see cref="LengthKind.Auto"/>.</summary>
    public bool IsAuto => Kind == LengthKind.Auto;

    /// <summary>True for an absolute length.</summary>
    public bool IsPx => Kind == LengthKind.Px;

    /// <summary>True when the value needs a percentage basis: a percentage, a calculation with one, or <c>fit-content(&lt;percentage&gt;)</c>.</summary>
    public bool IsPercentage => Kind is LengthKind.Percent or LengthKind.Calc or LengthKind.FitContentPercent || (Kind == LengthKind.CalcSize && ((CalcSizeValue)_calc!).UsesPercent);

    /// <summary>True for the intrinsic sizing keywords (<c>min-content</c>, <c>max-content</c>, <c>fit-content</c> in any form, <c>stretch</c>).</summary>
    public bool IsIntrinsicKeyword => Kind is LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContent or LengthKind.FitContentPx or LengthKind.FitContentPercent or LengthKind.Stretch;

    /// <summary>Resolves a <see cref="LengthKind.Px"/>, <see cref="LengthKind.Percent"/> or <see cref="LengthKind.Calc"/> value.</summary>
    /// <param name="percentBasis">What 100% is, in px. Ignored for absolute lengths.</param>
    /// <returns>The size in px; for any other kind 0.</returns>
    public double Resolve(double percentBasis) => Kind switch
    {
        LengthKind.Px => Value,
        LengthKind.Percent => Value / 100 * percentBasis,
        LengthKind.Calc => ((CalcValue)_calc!).Resolve(percentBasis),
        _ => 0,
    };

    /// <summary>Resolves like <see cref="Resolve(double)"/>, but a calculation with a percentage against an indefinite (NaN) basis is NaN, as a plain percentage is.</summary>
    internal double ResolveIndefinite(double percentBasis) => Kind == LengthKind.Calc ? ((CalcValue)_calc!).ResolveRaw(percentBasis) : Resolve(percentBasis);

    /// <summary>Resolves the value like <see cref="Resolve(double)"/>, or returns <paramref name="fallback"/> for keywords.</summary>
    /// <param name="percentBasis">What 100% is, in px.</param>
    /// <param name="fallback">The result for <c>auto</c>, <c>none</c>, <c>normal</c> and the sizing keywords.</param>
    public double ResolveOr(double percentBasis, double fallback) =>
        Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? Resolve(percentBasis) : fallback;

    /// <summary>The length scaled by <paramref name="factor"/> (CSS Viewport 1 §4): an absolute length and the absolute part of a calculation grow; percentages, numbers and keywords do not.</summary>
    /// <param name="factor">The factor.</param>
    internal Length Scaled(double factor) => Kind switch
    {
        LengthKind.Px or LengthKind.FitContentPx => new Length(Kind, Value * factor),
        LengthKind.Calc => new Length(Kind, 0, ((CalcValue)_calc!).Scaled(factor)),
        LengthKind.CalcSize => new Length(((CalcSizeValue)_calc!).Scaled(factor)),
        _ => this,
    };

    /// <summary>The value as CSS text in the form a computed style serializes.</summary>
    public string ToCss() => Kind switch
    {
        LengthKind.Auto => "auto",
        LengthKind.Px => CssText.Px(Value),
        LengthKind.Percent => CssText.Number(Value) + "%",
        LengthKind.Calc => ((CalcValue)_calc!).Text,
        LengthKind.CalcSize => ((CalcSizeValue)_calc!).Text,
        LengthKind.Number => CssText.Number(Value),
        LengthKind.Normal => "normal",
        LengthKind.None => "none",
        LengthKind.MinContent => "min-content",
        LengthKind.MaxContent => "max-content",
        LengthKind.FitContent => "fit-content",
        LengthKind.FitContentPx => "fit-content(" + CssText.Px(Value) + ")",
        LengthKind.FitContentPercent => "fit-content(" + CssText.Number(Value) + "%)",
        LengthKind.Stretch => "stretch",
        _ => "content",
    };

    /// <inheritdoc />
    public bool Equals(Length other) => Kind == other.Kind && Value.Equals(other.Value) && (ReferenceEquals(_calc, other._calc) || (_calc is not null && _calc.Equals(other._calc)));

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Length l && Equals(l);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Kind, Value);

    /// <summary>Equality.</summary>
    public static bool operator ==(Length left, Length right) => left.Equals(right);

    /// <summary>Inequality.</summary>
    public static bool operator !=(Length left, Length right) => !left.Equals(right);

    /// <inheritdoc />
    public override string ToString() => ToCss();
}

/// <summary>A calculation that contains a percentage, kept as parsed with the font and viewport context it was written in.</summary>
internal sealed class CalcValue(CssQuantity quantity, in LengthContext context, double zoom = 1) : IEquatable<CalcValue>
{
    private readonly CssQuantity _quantity = quantity;
    private readonly LengthContext _context = context;

    /// <summary>The effective zoom (CSS Viewport 1 §4) the calculation was written under; the context holds the unzoomed font and viewport.</summary>
    private readonly double _zoom = zoom;

    // A calculation is homogeneous of degree one in its lengths, so with every absolute length scaled by the zoom it equals zoom times the
    // unzoomed calculation of the unzoomed percentage basis.
    public CalcValue Scaled(double factor) => new(_quantity, in _context, _zoom * factor);

    /// <summary>The value, NaN when a percentage of an indefinite basis is part of it.</summary>
    public double ResolveRaw(double percentBasis)
    {
        double v = _zoom == 1 ? _quantity.Resolve(in _context, percentBasis) : _zoom * _quantity.Resolve(in _context, percentBasis / _zoom);
        return double.IsNaN(v) ? v : Math.Clamp(v, -Length.MaxMagnitude, Length.MaxMagnitude);
    }

    public double Resolve(double percentBasis)
    {
        double v = _zoom == 1 ? _quantity.Resolve(in _context, percentBasis) : _zoom * _quantity.Resolve(in _context, percentBasis / _zoom);
        return Length.Clamp(v);
    }

    // CSS Values 4 §10.10 / CSSOM: a font- or viewport-relative term is absolute in the computed value, so it is written in px.
    public string Text => AbsoluteTerms(_quantity.ToCss(), in _context);

    private static string AbsoluteTerms(string text, in LengthContext context)
    {
        StringBuilder? sb = null;
        int copied = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (!(char.IsAsciiDigit(c) || (c == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]))) || (i > 0 && (char.IsAsciiLetter(text[i - 1]) || text[i - 1] == '-' && i > 1 && char.IsAsciiLetter(text[i - 2]))))
            {
                continue;
            }

            int numEnd = i;
            while (numEnd < text.Length && (char.IsAsciiDigit(text[numEnd]) || text[numEnd] == '.'))
            {
                numEnd++;
            }

            if (numEnd + 1 < text.Length && text[numEnd] is 'e' or 'E' && (char.IsAsciiDigit(text[numEnd + 1]) || text[numEnd + 1] is '+' or '-' && numEnd + 2 < text.Length && char.IsAsciiDigit(text[numEnd + 2])))
            {
                numEnd += 2;
                while (numEnd < text.Length && char.IsAsciiDigit(text[numEnd]))
                {
                    numEnd++;
                }
            }

            int unitEnd = numEnd;
            while (unitEnd < text.Length && char.IsAsciiLetter(text[unitEnd]))
            {
                unitEnd++;
            }

            if (unitEnd > numEnd && CssUnits.TryParse(text.AsSpan(numEnd, unitEnd - numEnd), out CssUnit unit) && (CssUnits.IsFontRelative(unit) || CssUnits.IsViewportRelative(unit))
                && double.TryParse(text.AsSpan(i, numEnd - i), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double number))
            {
                double px = context.ToPx(number, unit);
                if (double.IsFinite(px))
                {
                    sb ??= new StringBuilder(text.Length + 8);
                    sb.Append(text, copied, i - copied).Append(CssText.PxUnzoomed(px));
                    copied = unitEnd;
                }
            }

            i = unitEnd - 1;
        }

        if (sb is null)
        {
            return text;
        }

        return sb.Append(text, copied, text.Length - copied).ToString();
    }

    /// <summary>Two calculations are the same when they print the same and were written in the same font and viewport context.</summary>
    public bool Equals(CalcValue? other) => other is not null && _zoom.Equals(other._zoom) && _context.Equals(other._context) && string.Equals(Text, other.Text, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as CalcValue);

    public override int GetHashCode() => _context.FontSize.GetHashCode();
}

/// <summary>
/// <c>calc-size(&lt;basis&gt;, &lt;calc-sum&gt;)</c> (CSS Values 5): the basis names a size (<c>auto</c>, an intrinsic keyword, a length or another
/// <c>calc-size()</c>, or <c>any</c> for none) and the calculation may use <c>size</c> for it. Layout resolves the basis, then calls <see cref="TryEval"/>.
/// </summary>
internal sealed class CalcSizeValue : IEquatable<CalcSizeValue>
{
    private readonly string _expr;
    private readonly LengthContext _context;

    /// <summary>The effective zoom (CSS Viewport 1 section 4) the value was written under. The basis is already in zoomed px; the calculation's own lengths are not.</summary>
    private readonly double _zoom;

    public CalcSizeValue(Length basis, bool any, string expr, in LengthContext context, double zoom = 1)
    {
        Basis = basis;
        Any = any;
        _expr = expr;
        _context = context;
        _zoom = zoom;
    }

    // The calculation is homogeneous of degree one in its lengths and in size, so zoomed it equals zoom times the unzoomed calculation of the
    // unzoomed size and percentage basis.
    public CalcSizeValue Scaled(double factor) => new(Basis.Scaled(factor), Any, _expr, in _context, _zoom * factor);

    /// <summary>The basis; meaningless when <see cref="Any"/>.</summary>
    public Length Basis { get; }

    /// <summary>True for the basis <c>any</c>: there is no size to read and the calculation must not use <c>size</c>.</summary>
    public bool Any { get; }

    /// <summary>True when the calculation or the basis contains a percentage, so the value needs the percentage basis.</summary>
    public bool UsesPercent => _expr.Contains('%', StringComparison.Ordinal) || (!Any && Basis.IsPercentage);

    /// <summary>The serialized form.</summary>
    public string Text => "calc-size(" + (Any ? "any" : Basis.ToCss()) + ", " + _expr + ")";

    /// <summary>Evaluates the calculation with <c>size</c> equal to <paramref name="size"/> px and 100% equal to <paramref name="percentBasis"/> px (NaN counts as 0).</summary>
    /// <returns>False when the calculation is not valid.</returns>
    public bool TryEval(double size, double percentBasis, out double result)
    {
        if (_zoom != 1)
        {
            bool ok = TryEvalUnzoomed(size / _zoom, percentBasis / _zoom, out double r);
            result = r * _zoom;
            return ok;
        }

        return TryEvalUnzoomed(size, percentBasis, out result);
    }

    private bool TryEvalUnzoomed(double size, double percentBasis, out double result)
    {
        result = 0;
        if (!double.IsFinite(size))
        {
            size = 0;
        }

        var sb = new StringBuilder(_expr.Length + 24).Append("calc(");
        int i = 0;
        while (i < _expr.Length)
        {
            char c = _expr[i];
            if (char.IsAsciiLetter(c) || c == '_' || c == '-')
            {
                int j = i;
                while (j < _expr.Length && (char.IsAsciiLetterOrDigit(_expr[j]) || _expr[j] == '_' || _expr[j] == '-'))
                {
                    j++;
                }

                // A number's unit or exponent (20px, 1e3) is part of the number, not an identifier.
                bool afterNumber = i > 0 && (char.IsAsciiDigit(_expr[i - 1]) || _expr[i - 1] == '.');
                if (!afterNumber && j - i == 4 && string.Compare(_expr, i, "size", 0, 4, StringComparison.OrdinalIgnoreCase) == 0)
                {
                    sb.Append('(').Append(size.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append("px)");
                }
                else
                {
                    sb.Append(_expr, i, j - i);
                }

                i = j;
                continue;
            }

            if (char.IsAsciiDigit(c) || c == '.')
            {
                int j = i;
                while (j < _expr.Length && (char.IsAsciiLetterOrDigit(_expr[j]) || _expr[j] == '.' || _expr[j] == '%'))
                {
                    j++;
                }

                sb.Append(_expr, i, j - i);
                i = j;
                continue;
            }

            sb.Append(c);
            i++;
        }

        sb.Append(')');
        ComponentValueList list = CssTree.ParseComponentValueList(sb.ToString()).Values;
        if (!CssQuantity.TryParse(list, QuantityKinds.Length | QuantityKinds.Percentage | QuantityKinds.UnitlessZeroLength, out CssQuantity q))
        {
            return false;
        }

        double v = q.Resolve(in _context, double.IsFinite(percentBasis) ? percentBasis : 0);
        result = double.IsNaN(v) ? 0 : v;
        return true;
    }

    public bool Equals(CalcSizeValue? other) => other is not null && string.Equals(Text, other.Text, StringComparison.Ordinal) && _context.Equals(other._context) && _zoom == other._zoom;

    public override bool Equals(object? obj) => Equals(obj as CalcSizeValue);

    public override int GetHashCode() => _expr.GetHashCode(StringComparison.Ordinal);
}

/// <summary>Number formatting for serialized values: invariant, shortest round-trip, no exponent for ordinary sizes.</summary>
internal static class CssText
{
    /// <summary>CSSOM §2.1 "serialize an identifier": characters that cannot stand in an identifier are escaped (a leading digit as <c>\31 </c>).</summary>
    public static string Ident(string name)
    {
        bool plain = name.Length > 0;
        for (int i = 0; i < name.Length && plain; i++)
        {
            char c = name[i];
            plain = c >= 0x80 || c == '_' || char.IsAsciiLetter(c) || (i > 0 && char.IsAsciiDigit(c)) || (c == '-' && name.Length > 1);
        }

        if (plain && !(name.Length == 1 && name[0] == '-') && !(name.Length > 1 && name[0] == '-' && char.IsAsciiDigit(name[1])))
        {
            return name;
        }

        var sb = new StringBuilder();
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c == '\0')
            {
                sb.Append('\uFFFD');
            }
            else if (c is < ' ' or '\u007F' || (i == 0 && char.IsAsciiDigit(c)) || (i == 1 && name[0] == '-' && char.IsAsciiDigit(c)))
            {
                sb.Append('\\').Append(((int)c).ToString("x", System.Globalization.CultureInfo.InvariantCulture)).Append(' ');
            }
            else if (i == 0 && c == '-' && name.Length == 1)
            {
                sb.Append("\\-");
            }
            else if (c >= 0x80 || c == '_' || c == '-' || char.IsAsciiLetterOrDigit(c))
            {
                sb.Append(c);
            }
            else
            {
                sb.Append('\\').Append(c);
            }
        }

        return sb.ToString();
    }

    public static string Number(double v)
    {
        if (double.IsNaN(v))
        {
            return "0";
        }

        if (double.IsPositiveInfinity(v))
        {
            return "infinity";
        }

        if (double.IsNegativeInfinity(v))
        {
            return "-infinity";
        }

        double r = Math.Round(v, 6);
        return r.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);
    }

    // Layout lengths saturate at 2^25 - 1/64 px (33554431.98): an infinite or larger length reads as that limit, six digits long.
    /// <summary>
    /// The effective zoom of the element whose values are being written (CSS Viewport 1 §4.1): computed-style text reports unscaled lengths, so
    /// <see cref="Px"/> divides by it. 1 outside a serialization.
    /// </summary>
    internal static double Unzoom
    {
        get => s_unzoom == 0 ? 1 : s_unzoom;
        set => s_unzoom = value;
    }

    // Per thread, so pages serialized on different threads never see each other's zoom; 0 (the thread's default) reads as 1.
    [ThreadStatic]
    private static double s_unzoom;

    public static string Px(double v) => Unzoom != 1 ? PxUnzoomed(v / Unzoom) : PxUnzoomed(v);

    /// <summary>
    /// Computed text that was written with scaled lengths (a filter, a shape) as the unscaled text a script sees (CSS Viewport 1 section 4.1):
    /// every <c>&lt;number&gt;px</c> is divided by the effective zoom of the element being serialized. A string with no <c>px</c> is returned as is.
    /// </summary>
    internal static string UnscaleText(string text) => Unzoom == 1 ? text : ScaleText(text, 1 / Unzoom);

    /// <summary>The text with every <c>&lt;number&gt;px</c> multiplied by <paramref name="factor"/>; the rest is kept.</summary>
    internal static string ScaleText(string text, double factor)
    {
        if (factor == 1 || text.IndexOf("px", StringComparison.Ordinal) < 0)
        {
            return text;
        }

        var sb = new System.Text.StringBuilder(text.Length + 8);
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            bool numberStart = (c is >= '0' and <= '9' || c == '.' || (c is '-' or '+' && i + 1 < text.Length && (text[i + 1] is >= '0' and <= '9' || text[i + 1] == '.')))
                && (i == 0 || !(char.IsLetterOrDigit(text[i - 1]) || text[i - 1] is '_' or '.' or '-' or '#'));
            if (!numberStart)
            {
                sb.Append(c);
                i++;
                continue;
            }

            int j = i + 1;
            while (j < text.Length && (text[j] is >= '0' and <= '9' || text[j] == '.'))
            {
                j++;
            }

            bool px = j + 1 < text.Length && text[j] == 'p' && text[j + 1] == 'x' && (j + 2 >= text.Length || !char.IsLetterOrDigit(text[j + 2]));
            if (px && double.TryParse(text.AsSpan(i, j - i), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double n))
            {
                sb.Append(Number(n * factor)).Append("px");
                i = j + 2;
            }
            else
            {
                sb.Append(text, i, j - i);
                i = j;
            }
        }

        return sb.ToString();
    }

    internal static string PxUnzoomed(double v) => double.IsInfinity(v) || Math.Abs(v) >= 33554428 ? (v < 0 ? "-3.35544e+07px" : "3.35544e+07px") : Number(v) + "px";
}
