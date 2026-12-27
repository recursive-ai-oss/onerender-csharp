using OneRender.Style;
using OneRender.Text;

namespace OneRender.Tree;

public sealed partial class BoxTree
{
    // Marks the boxes set in a family whose faces came or went: they are measured, laid out and painted again, the rest is kept.
    internal int MarkFontUsers(FontCatalog catalog, HashSet<string> families)
    {
        if (_count == 0 || families.Count == 0)
        {
            return 0;
        }

        var asked = new Dictionary<FontFamilyList, bool>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<int>();
        stack.Push(0);
        int marked = 0;
        while (stack.TryPop(out int box))
        {
            for (int child = _first[box]; child >= 0; child = _next[child])
            {
                stack.Push(child);
            }

            FontFamilyList list = Styled.Styles[StyleOf(box)].FontFamily;
            if (!asked.TryGetValue(list, out bool uses))
            {
                asked[list] = uses = catalog.MayUse(list, families);
            }

            if (uses)
            {
                marked++;
                Touch(box);
                MarkDirty(box);
            }
        }

        return marked;
    }
}
