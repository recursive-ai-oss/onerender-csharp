namespace OneRender.Style;

/// <summary>
/// Computed values of the CSS Text 4, Text Decoration 4 and Inline 3 properties that sit beside the long-standing text ones. They live in
/// one field so the cascade, equality and serialization hooks stay small.
/// </summary>
internal struct TextExt
{
    /// <summary><c>text-decoration-inset</c>, start side: a length, a percentage, or <see cref="Length.Auto"/>.</summary>
    public Length InsetStart;

    /// <summary><c>text-decoration-inset</c>, end side.</summary>
    public Length InsetEnd;

    /// <summary><c>word-space-transform</c>: 0 none, 1 space, 2 ideographic-space; <see cref="WordSpaceAutoPhrase"/> is added for auto-phrase.</summary>
    public byte WordSpaceTransform;

    /// <summary>The auto-phrase flag of <see cref="WordSpaceTransform"/>.</summary>
    public const byte WordSpaceAutoPhrase = 4;

    /// <summary><c>text-transform</c> keywords beyond the case ones: 1 full-width, 2 full-size-kana.</summary>
    public byte TransformFlags;

    /// <summary><c>reading-flow</c> (CSS Display 4 section 5): a <see cref="ReadingFlowKind"/>; 0 is <c>normal</c>.</summary>
    public byte ReadingFlow;

    /// <summary><c>reading-order</c> (CSS Display 4 section 5.1): the ordinal group of an item of a reading flow container; 0 initially.</summary>
    public int ReadingOrder;

    /// <summary><c>frame-sizing</c> (CSS Sizing 4 section 6): 0 is <c>auto</c>, 1 is <c>content-height</c>.</summary>
    public byte FrameSizing;
    /// <summary><c>scroll-marker-group</c> (CSS Overflow 5 section 3.2): 0 none, 1 before, 2 after; 4 is added for tabs, 0 for links.</summary>
    public byte ScrollMarkerGroup;

    /// <summary>The initial values.</summary>
    public static TextExt Initial => new() { InsetStart = Length.Zero, InsetEnd = Length.Zero };

    /// <summary>The values a child gets from its parent without declaring anything: the inherited properties only.</summary>
    public static TextExt Inherited(in TextExt parent)
    {
        TextExt t = Initial;
        t.WordSpaceTransform = parent.WordSpaceTransform;
        t.TransformFlags = parent.TransformFlags;
        return t;
    }

    public readonly bool Equals(in TextExt o) => InsetStart.Equals(o.InsetStart) && InsetEnd.Equals(o.InsetEnd) && WordSpaceTransform == o.WordSpaceTransform && TransformFlags == o.TransformFlags
        && ReadingFlow == o.ReadingFlow && ReadingOrder == o.ReadingOrder && FrameSizing == o.FrameSizing && ScrollMarkerGroup == o.ScrollMarkerGroup;

    public readonly void Add(ref HashCode h)
    {
        h.Add(InsetStart);
        h.Add(InsetEnd);
        h.Add(WordSpaceTransform);
        h.Add(TransformFlags);
        h.Add(ReadingFlow);
        h.Add(ReadingOrder);
        h.Add(FrameSizing);
        h.Add(ScrollMarkerGroup);
    }

    /// <summary>Copies one property (all the fields that make it up) from <paramref name="s"/>.</summary>
    public static void Copy(PropertyId id, ref TextExt d, in TextExt s)
    {
        switch (id)
        {
            case PropertyId.TextDecorationInset: d.InsetStart = s.InsetStart; d.InsetEnd = s.InsetEnd; break;
            case PropertyId.WordSpaceTransform: d.WordSpaceTransform = s.WordSpaceTransform; break;
            case PropertyId.ReadingFlow: d.ReadingFlow = s.ReadingFlow; break;
            case PropertyId.ReadingOrder: d.ReadingOrder = s.ReadingOrder; break;
            case PropertyId.FrameSizing: d.FrameSizing = s.FrameSizing; break;
            case PropertyId.ScrollMarkerGroup: d.ScrollMarkerGroup = s.ScrollMarkerGroup; break;
        }
    }

    /// <summary>The serialized <c>text-transform</c>: the case keyword (omitted when none and a flag follows), then the flags.</summary>
    public static string TransformText(in ComputedValues v)
    {
        string kase = v.TextTransform switch
        {
            TextTransformKind.Capitalize => "capitalize",
            TextTransformKind.Uppercase => "uppercase",
            TextTransformKind.Lowercase => "lowercase",
            _ => "none",
        };
        int f = v.Ext.TransformFlags;
        if (f == 0)
        {
            return kase;
        }

        string flags = (f & 1) != 0 ? ((f & 2) != 0 ? "full-width full-size-kana" : "full-width") : "full-size-kana";
        return v.TextTransform == TextTransformKind.None ? flags : kase + " " + flags;
    }

    /// <summary>The computed value as CSS text, or null when <paramref name="id"/> is not one of these properties.</summary>
    public static string? Text(PropertyId id, in ComputedValues v)
    {
        switch (id)
        {
            case PropertyId.TextDecorationInset:
                return v.Ext.InsetStart.Equals(v.Ext.InsetEnd) ? v.Ext.InsetStart.ToCss() : v.Ext.InsetStart.ToCss() + " " + v.Ext.InsetEnd.ToCss();
            case PropertyId.BaselineShift:
                return v.VerticalAlign switch
                {
                    VerticalAlignKind.Length => v.VerticalAlignOffset.ToCss(),
                    VerticalAlignKind.Sub => "sub",
                    VerticalAlignKind.Super => "super",
                    VerticalAlignKind.Top => "top",
                    VerticalAlignKind.Bottom => "bottom",
                    VerticalAlignKind.Center => "center",
                    _ => "0px",
                };
            case PropertyId.WordSpaceTransform:
            {
                int k = v.Ext.WordSpaceTransform & 3;
                string ap = (v.Ext.WordSpaceTransform & WordSpaceAutoPhrase) != 0 ? " auto-phrase" : string.Empty;
                return k == 0 ? "none" : (k == 1 ? "space" : "ideographic-space") + ap;
            }

            case PropertyId.ReadingFlow:
                return ReadingFlowWords[Math.Min(v.Ext.ReadingFlow, (byte)(ReadingFlowWords.Length - 1))];
            case PropertyId.ReadingOrder:
                return v.Ext.ReadingOrder.ToString(System.Globalization.CultureInfo.InvariantCulture);
            case PropertyId.FrameSizing:
                return v.Ext.FrameSizing == 0 ? "auto" : "content-height";
            case PropertyId.ScrollMarkerGroup:
            {
                int g = v.Ext.ScrollMarkerGroup;
                return (g & 3) == 0 ? "none" : ((g & 3) == 1 ? "before" : "after") + ((g & 4) != 0 ? " tabs" : " links");
            }

            default:
                return null;
        }
    }

    /// <summary>The keywords of <c>reading-flow</c>, indexed by <see cref="ReadingFlowKind"/>.</summary>
    internal static readonly string[] ReadingFlowWords = ["normal", "source-order", "flex-visual", "flex-flow", "grid-rows", "grid-columns", "grid-order"];
}

/// <summary><c>reading-flow</c> keywords (CSS Display 4 section 5).</summary>
internal enum ReadingFlowKind : byte
{
    /// <summary>Follow the order of elements in the DOM; the container is not a reading flow container.</summary>
    Normal,

    /// <summary>DOM order, but <c>reading-order</c> applies to the container's children.</summary>
    SourceOrder,

    /// <summary>The visual reading order of flex items.</summary>
    FlexVisual,

    /// <summary>The flex-flow direction: <c>order</c>-modified document order.</summary>
    FlexFlow,

    /// <summary>The visual order of grid items by row.</summary>
    GridRows,

    /// <summary>The visual order of grid items by column.</summary>
    GridColumns,

    /// <summary>The <c>order</c>-modified document order.</summary>
    GridOrder,
}
