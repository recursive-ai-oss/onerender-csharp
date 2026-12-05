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

    /// <summary>The initial values.</summary>
    public static TextExt Initial => new() { InsetStart = Length.Zero, InsetEnd = Length.Zero };

    /// <summary>The values a child gets from its parent without declaring anything: the inherited properties only.</summary>
    public static TextExt Inherited(in TextExt parent)
    {
        TextExt t = Initial;
        t.WordSpaceTransform = parent.WordSpaceTransform;
        return t;
    }

    public readonly bool Equals(in TextExt o) => InsetStart.Equals(o.InsetStart) && InsetEnd.Equals(o.InsetEnd) && WordSpaceTransform == o.WordSpaceTransform;

    public readonly void Add(ref HashCode h)
    {
        h.Add(InsetStart);
        h.Add(InsetEnd);
        h.Add(WordSpaceTransform);
    }

    /// <summary>Copies one property (all the fields that make it up) from <paramref name="s"/>.</summary>
    public static void Copy(PropertyId id, ref TextExt d, in TextExt s)
    {
        switch (id)
        {
            case PropertyId.TextDecorationInset: d.InsetStart = s.InsetStart; d.InsetEnd = s.InsetEnd; break;
            case PropertyId.WordSpaceTransform: d.WordSpaceTransform = s.WordSpaceTransform; break;
        }
    }

    /// <summary>The computed value as CSS text, or null when <paramref name="id"/> is not one of these properties.</summary>
    public static string? Text(PropertyId id, in ComputedValues v)
    {
        switch (id)
        {
            case PropertyId.TextDecorationInset:
                return v.Ext.InsetStart.Equals(v.Ext.InsetEnd) ? v.Ext.InsetStart.ToCss() : v.Ext.InsetStart.ToCss() + " " + v.Ext.InsetEnd.ToCss();
            case PropertyId.WordSpaceTransform:
            {
                int k = v.Ext.WordSpaceTransform & 3;
                string ap = (v.Ext.WordSpaceTransform & WordSpaceAutoPhrase) != 0 ? " auto-phrase" : string.Empty;
                return k == 0 ? "none" : (k == 1 ? "space" : "ideographic-space") + ap;
            }

            default:
                return null;
        }
    }
}
