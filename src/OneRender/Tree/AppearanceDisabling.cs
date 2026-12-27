using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

/// <summary>
/// CSS UI 4 §6.1.1 ("appearance-disabling properties", the widget rules of HTML §15.5): a button, text field, text area, list box, meter or
/// progress bar whose author style declares one of these properties is drawn as a plain box, whatever the declared value is. The user
/// agent's own declarations and a <c>revert</c> that rolls back to them do not count; the cascade reports the origin of the winner.
/// </summary>
internal static class AppearanceDisabling
{
    // Physical longhands; the cascade maps a logical property (border-block-start-color, border-start-start-radius) onto its physical partner.
    // border-radius is kept whole by the cascade, so the shorthand is read too. Other shorthands are expanded to the longhands below.
    private static readonly string[] Names =
    [
        "background-color", "background-image", "background-attachment", "background-position-x", "background-position-y", "background-clip", "background-origin", "background-size",
        "border-top-color", "border-right-color", "border-bottom-color", "border-left-color",
        "border-top-style", "border-right-style", "border-bottom-style", "border-left-style",
        "border-top-width", "border-right-width", "border-bottom-width", "border-left-width",
        "border-image-source", "border-image-slice", "border-image-width", "border-image-outset", "border-image-repeat",
        "border-top-left-radius", "border-top-right-radius", "border-bottom-right-radius", "border-bottom-left-radius",
        "border-radius", "background-position",
    ];

    private static readonly int[] Ids = ResolveIds();

    private static int[] ResolveIds()
    {
        var ids = new List<int>(Names.Length);
        foreach (string n in Names)
        {
            int id = PropertyTable.IdOf(n);
            if (id >= 0)
            {
                ids.Add(id);
            }
        }

        return ids.ToArray();
    }

    /// <summary>Whether an author declaration of the named property won the cascade for the element (base appearance gives way to it).</summary>
    public static bool IsAuthorDeclared(ComputedStyle style, string name)
    {
        int id = PropertyTable.IdOf(name);
        return id >= 0 && style.GetValue(id)?.Source is { Origin: StyleOrigin.Author };
    }

    /// <summary>Whether an author declaration of an appearance-disabling property won the cascade for the element. Allocation-free.</summary>
    public static bool IsDeclaredByAuthor(ComputedStyle style)
    {
        foreach (int id in Ids)
        {
            if (style.GetValue(id)?.Source is { Origin: StyleOrigin.Author } source && !IsLogicalBackgroundPosition(source))
            {
                return true;
            }
        }

        return false;
    }

    // background-position-inline and -block cascade onto the physical longhands, but Chrome 156 does not know them, so a page that writes every
    // property back keeps its native look there. The declaration's own text is compared: reading its name makes a string, and this runs on
    // every restyle of a part.
    private static bool IsLogicalBackgroundPosition(DeclarationSource source)
    {
        ReadOnlySpan<char> text = source.Declaration.Raw;
        return text.StartsWith("background-position-inline", StringComparison.OrdinalIgnoreCase)
            || text.StartsWith("background-position-block", StringComparison.OrdinalIgnoreCase);
    }

    // What an author may set on a bar part (meter or progress ::slider-track and ::slider-fill) beyond the appearance-disabling paint
    // properties; the user agent sheet itself styles the meter parts since OneHtml 1.9.1, so a style for the part says nothing about the author.
    private static readonly string[] PartNames =
    [
        "width", "height", "min-width", "min-height", "max-width", "max-height", "opacity", "box-shadow", "filter", "transform",
        "margin-top", "margin-right", "margin-bottom", "margin-left", "padding-top", "padding-right", "padding-bottom", "padding-left",
        "display", "position", "overflow-x", "overflow-y", "clip-path", "mask-image", "outline-style",
    ];

    private static readonly int[] PartIds = ResolvePartIds();

    private static int[] ResolvePartIds()
    {
        var ids = new List<int>(PartNames.Length);
        foreach (string n in PartNames)
        {
            int id = PropertyTable.IdOf(n);
            if (id >= 0)
            {
                ids.Add(id);
            }
        }

        return ids.ToArray();
    }

    /// <summary>Whether an author declaration reached the style of a bar part (a meter's or progress bar's <c>::slider-track</c> or <c>::slider-fill</c>). Allocation-free.</summary>
    public static bool PartDeclaredByAuthor(ComputedStyle style)
    {
        if (IsDeclaredByAuthor(style))
        {
            return true;
        }

        foreach (int id in PartIds)
        {
            if (style.GetValue(id)?.Source is { Origin: StyleOrigin.Author })
            {
                return true;
            }
        }

        return false;
    }
}
