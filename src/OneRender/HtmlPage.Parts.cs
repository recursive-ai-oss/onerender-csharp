using OneRender.Forms;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender;

public sealed partial class HtmlPage
{
    // The parts of a control, its placeholder and the content box of a details element have rules of their own, and none of them has an
    // element the cascade can name. A rule that starts or stops to match one names the owner among the elements whose pseudo-elements may
    // differ, while the owner's own values, and so its boxes, can be what they were: the parts are brought up to date from that list.
    // Parts that take a new style where they stand are marked for it. Parts that are only made with their control are compared with
    // what the styles the page shows said of them, and the control is built again where that changed.
    private void UpdateParts(StyledTree st, StyleSource styles, DocumentStyles oldView, ReadOnlySpan<int> oldToNew, IReadOnlyList<int> owners, ref List<int>? rebuild)
    {
        int[]? newToOld = null;
        foreach (int index in owners)
        {
            StyledNode sn = st.FindBySource(index);
            if (sn.IsNull || st.KindOf(sn.Index) != (byte)StyledNodeKind.Element || IsDead(st, sn.Index))
            {
                continue;
            }

            ControlKind control = st.Styles[st.StyleOf(sn.Index)].Control;
            switch (control)
            {
                case ControlKind.Range:
                    st.MarkStyleDirty(sn.Index); // computing a slider marks its parts
                    continue;
                case ControlKind.TextField or ControlKind.Password or ControlKind.TextArea:
                    for (int c = st.FirstChildOf(sn.Index); c >= 0; c = st.NextSiblingOf(c))
                    {
                        if (st.KindOf(c) == (byte)StyledNodeKind.Text)
                        {
                            st.MarkStyleDirty(c);
                        }
                    }

                    continue;
            }

            string tag = st.TagNameOf(sn.Index);
            if (tag.Equals("details", StringComparison.Ordinal))
            {
                for (int c = st.FirstChildOf(sn.Index); c >= 0; c = st.NextSiblingOf(c))
                {
                    if (_front!.IsDetailsContent(c))
                    {
                        st.MarkStyleDirty(c);
                    }
                }

                continue;
            }

            bool bar = control is ControlKind.Progress or ControlKind.Meter;
            if (!bar && !tag.Equals("input", StringComparison.Ordinal))
            {
                continue;
            }

            Node element = styles.Document.GetNode(index);
            string? type = bar ? null : element.GetAttribute("type");
            bool file = string.Equals(type, "file", StringComparison.OrdinalIgnoreCase);
            if (!bar && !file && !string.Equals(type, "color", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (newToOld is null)
            {
                newToOld = new int[styles.Document.NodeCount];
                Array.Fill(newToOld, -1);
                for (int i = 0; i < oldToNew.Length; i++)
                {
                    if (oldToNew[i] >= 0)
                    {
                        newToOld[oldToNew[i]] = i;
                    }
                }
            }

            if (newToOld[index] < 0)
            {
                continue; // a new element is built with its parts
            }

            Node was = oldView.Document.GetNode(newToOld[index]);
            bool changed = file
                ? PartChanged(oldView, was, styles, element, PseudoElementKind.FileSelectorButton)
                : bar
                    ? PartChanged(oldView, was, styles, element, PseudoElementKind.SliderTrack) || PartChanged(oldView, was, styles, element, PseudoElementKind.SliderFill)
                    : PartChanged(oldView, was, styles, element, PseudoElementKind.WebkitColorSwatchWrapper) || PartChanged(oldView, was, styles, element, PseudoElementKind.WebkitColorSwatch);
            if (changed)
            {
                (rebuild ??= []).Add(sn.Index);
            }
        }
    }

    private static bool PartChanged(DocumentStyles oldView, Node was, StyleSource styles, Node element, PseudoElementKind part)
    {
        ComputedStyle? before = oldView.GetPseudoStyle(was, part), now = styles.GetPseudoStyle(element, part);
        // A bar has its parts only where the author styles them, also where the rule says what the user agent's does.
        return !SameRule(before, now)
            || (before is not null && now is not null && AppearanceDisabling.PartDeclaredByAuthor(before) != AppearanceDisabling.PartDeclaredByAuthor(now));
    }
}
