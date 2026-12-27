using OneRender.Style;
using RecursiveAI.OneHtml;

namespace OneRender.Tree;

// The filters, clip paths and masks of the page's inline drawings, which boxes anywhere in the page refer to by id. They are read when
// a drawing is first made; after an edit of a drawing that has any, they are all read again, so that the first definition of an id in
// the document is still the one used and one that was removed or renamed is gone.
public sealed partial class HtmlFrontEnd
{
    private bool _svgDefsStale;

    // Whether a drawing's markup holds something a box outside it can refer to.
    private static bool HasSvgDefs(string? markup) =>
        markup is not null && (markup.Contains("<filter", StringComparison.Ordinal) || markup.Contains("<clipPath", StringComparison.Ordinal)
            || markup.Contains("<mask", StringComparison.Ordinal));

    /// <summary>Notes that a subtree is about to go, with whatever definitions its drawings hold.</summary>
    internal void NoteSvgRemoval(StyledTree tree, int removed)
    {
        if (tree.FilterDefs.Count == 0 && tree.ClipPaths.Count == 0 && tree.SvgDefs.Count == 0)
        {
            return;
        }

        for (int node = removed; node >= 0 && !_svgDefsStale;)
        {
            _svgDefsStale = tree.ReplacedOf(node) == ReplacedKind.Svg && HasSvgDefs(tree.ReplacedSourceOf(node));
            int next = tree.FirstChildOf(node);
            while (next < 0 && node != removed)
            {
                next = tree.NextSiblingOf(node);
                node = next < 0 ? tree.ParentOf(node) : node;
            }

            node = next;
        }
    }

    private void RereadSvgDefs(StyledTree tree)
    {
        _svgDefsStale = false;
        StyleSource styles = _current;
        if (styles.IsNull || tree.Root.IsNull)
        {
            return;
        }

        tree.ClipPaths.Clear();
        tree.FilterDefs.Clear();
        tree.SvgDefs.Clear();
        int node = 0;
        while (node >= 0)
        {
            int source = tree.ReplacedOf(node) == ReplacedKind.Svg ? tree.SourceIndexOf(node) : -1;
            if (source >= 0 && HasSvgDefs(tree.ReplacedSourceOf(node)))
            {
                Node element = styles.Document.GetNode(source);
                ComputedValues v = tree.Styles[tree.StyleOf(node)];
                SvgClipDefs.Collect(element, tree.ClipPaths, _svgText, tree.SvgDefs, styles, v.Color, v.DarkScheme);
                SvgFilterDefs.Collect(element, tree.FilterDefs, _svgText, styles, v.Color, v.DarkScheme);
            }

            int next = tree.FirstChildOf(node);
            while (next < 0 && node >= 0)
            {
                next = tree.NextSiblingOf(node);
                node = next < 0 ? tree.ParentOf(node) : node;
            }

            node = next;
        }

        tree.SvgDefsVersion++;
    }
}
