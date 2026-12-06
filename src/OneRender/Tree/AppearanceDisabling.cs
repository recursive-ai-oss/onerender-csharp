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
            if (style.GetValue(id)?.Source is { Origin: StyleOrigin.Author })
            {
                return true;
            }
        }

        return false;
    }
}
