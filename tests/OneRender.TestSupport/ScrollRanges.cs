using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using OneRender.Layout;
using OneRender.Tree;

namespace OneRender.TestSupport;

/// <summary>
/// What a laid-out page can be scrolled to, as text: the viewport's range, its bars and the root's scrollable overflow, then the range, the
/// scrollable overflow and the border box of every scroll container. Two pages of the same document give the same text.
/// </summary>
public static class ScrollRanges
{
    /// <summary>One line for the viewport and one per scroll container, in tree order; box numbers are left out because an edited page numbers its boxes differently.</summary>
    /// <param name="tree">The laid-out tree.</param>
    /// <param name="viewportWidth">Viewport width in px.</param>
    /// <param name="viewportHeight">Viewport height in px.</param>
    public static string Describe(FragmentTree tree, double viewportWidth, double viewportHeight)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var sb = new StringBuilder();
        if (tree.Count == 0)
        {
            return string.Empty;
        }

        sb.Append("viewport ").Append(ScrollState.GetViewportRange(tree, viewportWidth, viewportHeight).ToString())
            .Append(" bars ").Append(tree.Boxes.ViewportBars.ToString(CultureInfo.InvariantCulture))
            .Append(" overflow ").Append(tree.OverflowOf(0).ToString()).Append('\n');
        ViewportOverflow.Resolve(tree.Boxes, out _, out _, out int source);
        var next = new Stack<(int Fragment, int Depth)>();
        var children = new List<int>();
        next.Push((0, 0));
        int ordinal = 0;
        while (next.Count > 0)
        {
            (int f, int depth) = next.Pop();
            ordinal++;
            int box = tree.BoxOf(f);
            if ((FragmentKind)tree.KindOf(f) == FragmentKind.Box && box >= 0 && box != source)
            {
                Box b = tree.Boxes.Make(box);
                if (b.Kind == BoxKind.Container && b.Values.IsScrollContainer)
                {
                    sb.Append("scroller ").Append(ordinal.ToString(CultureInfo.InvariantCulture)).Append(" depth ").Append(depth.ToString(CultureInfo.InvariantCulture))
                        .Append(' ').Append(ScrollRange.Of(tree, f, in b.Values).ToString())
                        .Append(" overflow ").Append(tree.OverflowOf(f).ToString())
                        .Append(" box ").Append(tree.BorderBoxOf(f).ToString()).Append('\n');
                }
            }

            children.Clear();
            for (int c = tree.FirstChildOf(f); c >= 0; c = tree.NextSiblingOf(c))
            {
                children.Add(c);
            }

            for (int i = children.Count - 1; i >= 0; i--)
            {
                next.Push((children[i], depth + 1));
            }
        }

        return sb.ToString();
    }
}
