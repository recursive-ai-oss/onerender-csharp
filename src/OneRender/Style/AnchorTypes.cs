using System.Globalization;
using System.Text;

namespace OneRender.Style;

// Computed values of CSS Anchor Positioning 1 (anchor-name, anchor-scope, position-anchor, position-area, position-try-*, position-visibility)
// and the anchor() / anchor-size() functions that can stand in the inset, sizing and margin properties.

/// <summary>Which edge or position of an anchor box an <c>anchor()</c> function names (Anchor Positioning 1 §3.2).</summary>
internal enum AnchorSideKind : byte
{
    Inside,
    Outside,
    Top,
    Left,
    Right,
    Bottom,
    Start,
    End,
    SelfStart,
    SelfEnd,
    Percent,
}

/// <summary>Which dimension an <c>anchor-size()</c> function names (Anchor Positioning 1 §5.1); <see cref="Auto"/> is the axis of the property it stands in.</summary>
internal enum AnchorSizeKind : byte
{
    Auto,
    Width,
    Height,
    Block,
    Inline,
    SelfBlock,
    SelfInline,
}

/// <summary>The properties whose value can be an expression that contains an anchor function.</summary>
internal enum AnchorSlot : byte
{
    Top,
    Right,
    Bottom,
    Left,
    Width,
    Height,
    MinWidth,
    MinHeight,
    MaxWidth,
    MaxHeight,
    MarginTop,
    MarginRight,
    MarginBottom,
    MarginLeft,
}

/// <summary>Answers the lookups an anchor expression makes while it is evaluated during layout.</summary>
internal abstract class AnchorEnv
{
    /// <summary>The value of an <c>anchor()</c> in the property <paramref name="slot"/>, in px, or NaN when it is not resolvable.</summary>
    public abstract double Anchor(AnchorExpr e, AnchorSlot slot);

    /// <summary>The value of an <c>anchor-size()</c> in the property <paramref name="slot"/>, in px, or NaN when it is not resolvable.</summary>
    public abstract double AnchorSize(AnchorExpr e, AnchorSlot slot);
}

/// <summary>
/// A length expression that contains at least one <c>anchor()</c> or <c>anchor-size()</c>: a tree of sums, products, <c>min()</c>, <c>max()</c>
/// and <c>clamp()</c> over lengths, percentages, numbers and anchor functions. It cannot be resolved until layout knows where the anchors are.
/// </summary>
internal sealed class AnchorExpr
{
    public enum K : byte { Px, Percent, Number, Anchor, AnchorSize, Add, Sub, Mul, Div, Min, Max, Clamp }

    /// <summary>Most nodes one expression may have; larger ones are invalid.</summary>
    public const int MaxNodes = 256;

    public K Kind;
    public double Value;
    public AnchorExpr[] Args = Array.Empty<AnchorExpr>();

    // anchor() and anchor-size()
    public string? Name;
    public AnchorSideKind Side;

    // In an anchor function: the tree its name was declared in, as DeclarationSource.TreeOf numbers them.
    public int Tree;
    public AnchorSizeKind Size;
    public AnchorExpr? Fallback;

    public static AnchorExpr Leaf(K kind, double value) => new() { Kind = kind, Value = value };

    /// <summary>Evaluates the expression: percentages against <paramref name="basis"/>; NaN when an anchor function is not resolvable and has no fallback.</summary>
    public double Eval(AnchorEnv env, AnchorSlot slot, double basis, int depth = 0)
    {
        if (depth > 64)
        {
            return double.NaN;
        }

        switch (Kind)
        {
            case K.Px:
            case K.Number:
                return Value;
            case K.Percent:
                return Value / 100 * basis;
            case K.Anchor:
            case K.AnchorSize:
            {
                double v = Kind == K.Anchor ? env.Anchor(this, slot) : env.AnchorSize(this, slot);
                if (double.IsNaN(v) && Fallback is not null)
                {
                    return Fallback.Eval(env, slot, basis, depth + 1);
                }

                return v;
            }

            case K.Add: return Args[0].Eval(env, slot, basis, depth + 1) + Args[1].Eval(env, slot, basis, depth + 1);
            case K.Sub: return Args[0].Eval(env, slot, basis, depth + 1) - Args[1].Eval(env, slot, basis, depth + 1);
            case K.Mul: return Args[0].Eval(env, slot, basis, depth + 1) * Args[1].Eval(env, slot, basis, depth + 1);
            case K.Div: return Args[0].Eval(env, slot, basis, depth + 1) / Args[1].Eval(env, slot, basis, depth + 1);
            case K.Min:
            case K.Max:
            {
                double r = Args[0].Eval(env, slot, basis, depth + 1);
                for (int i = 1; i < Args.Length; i++)
                {
                    double o = Args[i].Eval(env, slot, basis, depth + 1);
                    r = double.IsNaN(r) || double.IsNaN(o) ? double.NaN : (Kind == K.Min ? Math.Min(r, o) : Math.Max(r, o));
                }

                return r;
            }

            default:
            {
                // clamp(min, value, max): the minimum wins over the maximum (CSS Values 4 §10.3).
                double lo = Args[0].Eval(env, slot, basis, depth + 1), mid = Args[1].Eval(env, slot, basis, depth + 1), hi = Args[2].Eval(env, slot, basis, depth + 1);
                return Math.Max(lo, Math.Min(mid, hi));
            }
        }
    }

    /// <summary>A copy with the sides and sizes mirrored by a position try tactic (Anchor Positioning 1 §6.5.2): <paramref name="swapX"/> and <paramref name="swapY"/> flip left/right and top/bottom, <paramref name="transpose"/> swaps the axes.</summary>
    public AnchorExpr Flipped(bool swapX, bool swapY, bool transpose)
    {
        var c = new AnchorExpr { Kind = Kind, Value = Value, Name = Name, Side = Side, Size = Size, Tree = Tree };
        if (Kind == K.Anchor)
        {
            c.Side = FlipSide(Side, swapX, swapY, transpose);
            c.Value = Value;
            if (Side == AnchorSideKind.Percent && (swapX || swapY) && !transpose)
            {
                c.Value = 100 - Value;
            }
        }
        else if (Kind == K.AnchorSize)
        {
            c.Size = transpose ? Size switch
            {
                AnchorSizeKind.Width => AnchorSizeKind.Height,
                AnchorSizeKind.Height => AnchorSizeKind.Width,
                _ => Size,
            } : Size;
        }

        c.Fallback = Fallback?.Flipped(swapX, swapY, transpose);
        c.Args = new AnchorExpr[Args.Length];
        for (int i = 0; i < Args.Length; i++)
        {
            c.Args[i] = Args[i].Flipped(swapX, swapY, transpose);
        }

        return c;
    }

    private static AnchorSideKind FlipSide(AnchorSideKind s, bool swapX, bool swapY, bool transpose)
    {
        if (transpose)
        {
            return s switch
            {
                AnchorSideKind.Top => AnchorSideKind.Left,
                AnchorSideKind.Left => AnchorSideKind.Top,
                AnchorSideKind.Bottom => AnchorSideKind.Right,
                AnchorSideKind.Right => AnchorSideKind.Bottom,
                _ => s,
            };
        }

        return s switch
        {
            AnchorSideKind.Left when swapX => AnchorSideKind.Right,
            AnchorSideKind.Right when swapX => AnchorSideKind.Left,
            AnchorSideKind.Top when swapY => AnchorSideKind.Bottom,
            AnchorSideKind.Bottom when swapY => AnchorSideKind.Top,
            AnchorSideKind.Start when swapX || swapY => AnchorSideKind.End,
            AnchorSideKind.End when swapX || swapY => AnchorSideKind.Start,
            AnchorSideKind.SelfStart when swapX || swapY => AnchorSideKind.SelfEnd,
            AnchorSideKind.SelfEnd when swapX || swapY => AnchorSideKind.SelfStart,
            _ => s,
        };
    }

    /// <summary>Gives every function in the expression the tree it was declared in.</summary>
    public void SetTree(int tree)
    {
        Tree = tree;
        Fallback?.SetTree(tree);
        foreach (AnchorExpr arg in Args)
        {
            arg.SetTree(tree);
        }
    }

    /// <summary>The expression as CSS text; also its identity for equality.</summary>
    public string ToCss()
    {
        var sb = new StringBuilder();
        Write(sb);
        return sb.ToString();
    }

    private static string Num(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    private void Write(StringBuilder sb)
    {
        switch (Kind)
        {
            case K.Px: sb.Append(Num(Value)).Append("px"); break;
            case K.Percent: sb.Append(Num(Value)).Append('%'); break;
            case K.Number: sb.Append(Num(Value)); break;
            case K.Anchor:
                sb.Append("anchor(");
                if (Name is not null)
                {
                    sb.Append(Name).Append(' ');
                }

                sb.Append(Side == AnchorSideKind.Percent ? Num(Value) + "%" : SideWords[(int)Side]);
                if (Fallback is not null)
                {
                    sb.Append(", ");
                    Fallback.Write(sb);
                }

                sb.Append(')');
                break;
            case K.AnchorSize:
                sb.Append("anchor-size(");
                if (Name is not null)
                {
                    sb.Append(Name).Append(' ');
                }

                if (Size != AnchorSizeKind.Auto)
                {
                    sb.Append(SizeWords[(int)Size]);
                }

                if (Fallback is not null)
                {
                    sb.Append(", ");
                    Fallback.Write(sb);
                }

                sb.Append(')');
                break;
            case K.Add: Binary(sb, " + "); break;
            case K.Sub: Binary(sb, " - "); break;
            case K.Mul: Binary(sb, " * "); break;
            case K.Div: Binary(sb, " / "); break;
            default:
                sb.Append(Kind == K.Min ? "min(" : Kind == K.Max ? "max(" : "clamp(");
                for (int i = 0; i < Args.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(", ");
                    }

                    Args[i].Write(sb);
                }

                sb.Append(')');
                break;
        }
    }

    private void Binary(StringBuilder sb, string op)
    {
        sb.Append("calc(");
        Args[0].Write(sb);
        sb.Append(op);
        Args[1].Write(sb);
        sb.Append(')');
    }

    internal static readonly string[] SideWords = ["inside", "outside", "top", "left", "right", "bottom", "start", "end", "self-start", "self-end", "center"];
    internal static readonly string[] SizeWords = ["", "width", "height", "block", "inline", "self-block", "self-inline"];
}

/// <summary>One keyword of a <c>position-area</c> value (Anchor Positioning 1 §3.1.2).</summary>
internal readonly record struct AreaKeyword(byte Axis, bool Physical, bool Self, byte Pos)
{
    /// <summary>Axis: ambiguous.</summary>
    public const byte AxisAny = 0;
    public const byte AxisX = 1;
    public const byte AxisY = 2;
    public const byte AxisBlock = 3;
    public const byte AxisInline = 4;

    // Pos
    public const byte Start = 0;
    public const byte End = 1;
    public const byte Center = 2;
    public const byte SpanAll = 3;
    public const byte SpanStart = 4;
    public const byte SpanEnd = 5;
}

/// <summary>A <c>position-area</c> value: none, or two keywords that select a region of the 3×3 grid around the anchor.</summary>
internal readonly record struct PositionAreaSpec(bool IsSet, AreaKeyword First, AreaKeyword Second)
{
    public static PositionAreaSpec None => default;
}

/// <summary>One entry of <c>position-try-fallbacks</c>: a named <c>@position-try</c> rule and/or tactics, or a bare <c>position-area</c>.</summary>
internal sealed class TryOption
{
    public string? Name;
    public byte[] Tactics = Array.Empty<byte>();
    public bool IsArea;
    public PositionAreaSpec Area;

    public const byte FlipBlock = 1, FlipInline = 2, FlipStart = 3, FlipX = 4, FlipY = 5;

    public string Text
    {
        get
        {
            if (IsArea)
            {
                return AnchorStyle.AreaText(Area);
            }

            var sb = new StringBuilder();
            if (Name is not null)
            {
                sb.Append(Name);
            }

            foreach (byte t in Tactics)
            {
                if (sb.Length > 0)
                {
                    sb.Append(' ');
                }

                sb.Append(TacticWords[t]);
            }

            return sb.ToString();
        }
    }

    internal static readonly string[] TacticWords = ["", "flip-block", "flip-inline", "flip-start", "flip-x", "flip-y"];
}

/// <summary>The anchor-positioning part of a style. Immutable once it is in a computed style; a style without any of it holds null.</summary>
internal sealed class AnchorStyle : IEquatable<AnchorStyle>
{
    public static readonly AnchorStyle Default = new();

    /// <summary><c>anchor-name</c>: the names, or null for none.</summary>
    public string[]? Names;

    /// <summary><c>anchor-scope</c>: 0 none, 1 all, 2 the names in <see cref="ScopeNames"/>.</summary>
    public byte ScopeKind;
    public string[]? ScopeNames;

    /// <summary><c>position-anchor</c>: 0 normal, 1 none, 2 auto, 3 a name, 4 match-parent.</summary>
    public byte AnchorKind;
    public string? AnchorName;

    public PositionAreaSpec Area;

    /// <summary><c>position-try-fallbacks</c>; null for none.</summary>
    public TryOption[]? Fallbacks;

    /// <summary><c>position-try-order</c>: 0 normal, 1 most-width, 2 most-height, 3 most-block-size, 4 most-inline-size.</summary>
    public byte TryOrder;

    /// <summary><c>position-visibility</c> flags (<see cref="VisAnchorValid"/> and friends); the initial value is anchor-visible.</summary>
    public byte Visibility = VisAnchorVisible;

    public const byte VisAnchorValid = 1, VisAnchorVisible = 2, VisNoOverflow = 4;

    /// <summary>The justify-self / align-self value is <c>anchor-center</c> (the style's <c>AlignKind</c> then holds <c>center</c>).</summary>
    public bool JustifyAnchorCenter;
    public bool AlignAnchorCenter;

    /// <summary>Expressions that stand in for the property's <see cref="Length"/>, by <see cref="AnchorSlot"/>; null when none does.</summary>
    public AnchorExpr?[]? Exprs;

    /// <summary>In the style of an animated element: by <see cref="AnchorSlot"/> bit, the properties whose value a running transition gives.</summary>
    public ushort Held;

    // The trees anchor-name, anchor-scope and position-anchor were declared in (CSS Anchor Positioning 1 section 2.3); 0 when unknown.
    public int NameTree, ScopeTree, AnchorTree;

    private string? _key;

    public AnchorStyle Clone()
    {
        var c = (AnchorStyle)MemberwiseClone();
        c._key = null;
        if (Exprs is not null)
        {
            c.Exprs = (AnchorExpr?[])Exprs.Clone();
        }

        return c;
    }

    public AnchorExpr? ExprOf(AnchorSlot slot) => Exprs?[(int)slot];

    public void SetExpr(AnchorSlot slot, AnchorExpr? e)
    {
        if (e is null && Exprs is null)
        {
            return;
        }

        Exprs ??= new AnchorExpr?[14];
        Exprs[(int)slot] = e;
    }

    /// <summary>True when layout has anything to do for a box with this style: it has a default anchor, a position area, an anchor function or fallback options.</summary>
    public bool UsesAnchors => AnchorKind is 2 or 3 or 4 || Area.IsSet || Exprs is not null || JustifyAnchorCenter || AlignAnchorCenter || Visibility != VisAnchorVisible
        || Fallbacks is { Length: > 0 } || TryOrder != 0;

    public static AnchorSlot? SlotOf(PropertyId id) => id switch
    {
        PropertyId.Top => AnchorSlot.Top,
        PropertyId.Right => AnchorSlot.Right,
        PropertyId.Bottom => AnchorSlot.Bottom,
        PropertyId.Left => AnchorSlot.Left,
        PropertyId.Width => AnchorSlot.Width,
        PropertyId.Height => AnchorSlot.Height,
        PropertyId.MinWidth => AnchorSlot.MinWidth,
        PropertyId.MinHeight => AnchorSlot.MinHeight,
        PropertyId.MaxWidth => AnchorSlot.MaxWidth,
        PropertyId.MaxHeight => AnchorSlot.MaxHeight,
        PropertyId.MarginTop => AnchorSlot.MarginTop,
        PropertyId.MarginRight => AnchorSlot.MarginRight,
        PropertyId.MarginBottom => AnchorSlot.MarginBottom,
        PropertyId.MarginLeft => AnchorSlot.MarginLeft,
        _ => null,
    };

    private static readonly string[] AreaPosWords = ["start", "end", "center", "span-all", "span-start", "span-end"];

    // The canonical text of a computed position-area (Anchor Positioning 1 §3.1.2, and CSSOM's shortest form): the horizontal or block
    // keyword comes first; a span-all beside a keyword that names its axis is left out; block and inline keywords paired with each other
    // or with center drop their axis word; a repeated keyword is written once.
    internal static string AreaText(in PositionAreaSpec a)
    {
        if (!a.IsSet)
        {
            return "none";
        }

        AreaKeyword first = a.First, second = a.Second;
        if (second.Axis is AreaKeyword.AxisX or AreaKeyword.AxisBlock || first.Axis is AreaKeyword.AxisY or AreaKeyword.AxisInline)
        {
            (first, second) = (second, first);
        }

        if (second.Pos == AreaKeyword.SpanAll && first.Pos is not (AreaKeyword.Center or AreaKeyword.SpanAll))
        {
            // start and end name no axis by themselves: with the other keyword gone, the axis has to be written out.
            return KeywordText(first.Axis == AreaKeyword.AxisAny ? first with { Axis = AreaKeyword.AxisBlock } : first);
        }

        if (first.Pos == AreaKeyword.SpanAll && second.Pos is not (AreaKeyword.Center or AreaKeyword.SpanAll))
        {
            return KeywordText(second.Axis == AreaKeyword.AxisAny ? second with { Axis = AreaKeyword.AxisInline } : second);
        }

        bool logical = first.Axis is AreaKeyword.AxisBlock or AreaKeyword.AxisInline || second.Axis is AreaKeyword.AxisBlock or AreaKeyword.AxisInline;
        if (logical)
        {
            first = first with { Axis = AreaKeyword.AxisAny };
            second = second with { Axis = AreaKeyword.AxisAny };
        }

        string one = KeywordText(first), two = KeywordText(second);
        return string.Equals(one, two, StringComparison.Ordinal) ? one : one + " " + two;
    }

    private static string KeywordText(in AreaKeyword k)
    {
        string pos = AreaPosWords[k.Pos];
        string axis = k.Axis switch
        {
            AreaKeyword.AxisX => "x-",
            AreaKeyword.AxisY => "y-",
            AreaKeyword.AxisBlock => "block-",
            AreaKeyword.AxisInline => "inline-",
            _ => string.Empty,
        };
        if (k.Pos is AreaKeyword.Center or AreaKeyword.SpanAll)
        {
            return pos;
        }

        string self = k.Self ? "self-" : string.Empty;
        if (k.Physical)
        {
            // left / right / top / bottom and their span forms.
            bool span = k.Pos is AreaKeyword.SpanStart or AreaKeyword.SpanEnd;
            bool first = k.Pos is AreaKeyword.Start or AreaKeyword.SpanStart;
            string side = k.Axis == AreaKeyword.AxisX ? (first ? "left" : "right") : (first ? "top" : "bottom");
            return span ? "span-" + side : side;
        }

        if (k.Pos is AreaKeyword.SpanStart or AreaKeyword.SpanEnd)
        {
            return "span-" + self + axis + (k.Pos == AreaKeyword.SpanStart ? "start" : "end");
        }

        return self + axis + pos;
    }

    /// <summary>The identity of the style: every field as text.</summary>
    public string Key => _key ??= BuildKey();

    private string BuildKey()
    {
        var sb = new StringBuilder();
        sb.Append(Names is null ? "-" : string.Join(",", Names)).Append('|');
        sb.Append(ScopeKind).Append(ScopeNames is null ? string.Empty : string.Join(",", ScopeNames)).Append('|');
        sb.Append(AnchorKind).Append(AnchorName).Append('|');
        sb.Append(AreaText(Area)).Append('|');
        if (Fallbacks is not null)
        {
            foreach (TryOption o in Fallbacks)
            {
                sb.Append(o.Text).Append(',');
            }
        }

        sb.Append('|').Append(NameTree).Append(',').Append(ScopeTree).Append(',').Append(AnchorTree).Append('|').Append(Held).Append('|').Append(TryOrder).Append(Visibility).Append(JustifyAnchorCenter ? 'j' : '-').Append(AlignAnchorCenter ? 'a' : '-').Append('|');
        if (Exprs is not null)
        {
            foreach (AnchorExpr? e in Exprs)
            {
                sb.Append(e is null ? "-" : e.ToCss()).Append(e?.Tree ?? 0).Append(';');
            }
        }

        return sb.ToString();
    }

    public bool Equals(AnchorStyle? other) => other is not null && (ReferenceEquals(this, other) || string.Equals(Key, other.Key, StringComparison.Ordinal));

    public override bool Equals(object? obj) => Equals(obj as AnchorStyle);

    public override int GetHashCode() => Key.GetHashCode(StringComparison.Ordinal);
}
