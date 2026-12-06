using OneRender.Painting;

namespace OneRender.Text;

/// <summary>One <c>@font-palette-values</c> rule (CSS Fonts 4 §9.3): which palette of which families a dashed name selects, and colours that replace entries of it.</summary>
internal sealed class PaletteRule
{
    /// <summary><c>base-palette</c> when it is <c>light</c>.</summary>
    public const int BaseLight = -2;

    /// <summary><c>base-palette</c> when it is <c>dark</c>.</summary>
    public const int BaseDark = -3;

    /// <summary>The rule's dashed name, as written.</summary>
    public string Name = string.Empty;

    /// <summary>The families the rule applies to, lower-cased.</summary>
    public string[] Families = [];

    /// <summary>The palette index, <see cref="BaseLight"/>, <see cref="BaseDark"/>, or -1 for the font's normal palette.</summary>
    public int BasePalette = -1;

    /// <summary>The entries <c>override-colors</c> replaces, with the colours that replace them.</summary>
    public List<(int Entry, PaintColor Color)> Overrides = [];

    /// <summary>Whether the rule applies to a family (the one the face being drawn was added under).</summary>
    public bool AppliesTo(string family)
    {
        foreach (string f in Families)
        {
            if (string.Equals(f, family, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the rule applies to any family of a <c>font-family</c> list.</summary>
    public bool AppliesTo(Style.FontFamilyList? families)
    {
        if (families is null)
        {
            return false;
        }

        for (int i = 0; i < families.Count; i++)
        {
            foreach (string f in Families)
            {
                if (string.Equals(f, families[i], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
