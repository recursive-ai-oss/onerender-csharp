using System.Collections.Generic;

namespace OneRender.Tree;

public sealed partial class BoxTree
{
    /// <summary>The principal box of a styled node, or -1.</summary>
    internal int BoxOfNode(int node) => node >= 0 && node < _nodeBox.Length ? _nodeBox[node] : -1;

    /// <summary>
    /// Takes the pending style changes of images that keep their geometry, and notes those boxes for paint. The boxes of
    /// <paramref name="images"/> are marked changed without being laid out, so the next layout does not copy what it recorded about them.
    /// </summary>
    internal void PatchImages(List<int>? images, List<int>? repainted)
    {
        StyledTree st = Styled;
        for (int k = 0; k < st.PendingCount; k++)
        {
            int node = st.PendingNode(k);
            if ((st.PendingKinds(k) & NodeChanges.Style) != 0)
            {
                for (int b = BoxOfNode(node); b >= 0; b = _nextPiece[b])
                {
                    PatchStyle(b, st.StyleOf(node), layout: false);
                }
            }
        }

        if (images is not null)
        {
            foreach (int node in images)
            {
                for (int b = BoxOfNode(node); b >= 0; b = _nextPiece[b])
                {
                    Touch(b);
                    MarkDirty(b);
                }
            }
        }

        if (repainted is not null)
        {
            TouchNodes(repainted);
        }
    }

    /// <summary>Notes the boxes of styled nodes whose picture changed, for paint.</summary>
    internal void TouchNodes(List<int> nodes)
    {
        foreach (int node in nodes)
        {
            for (int b = BoxOfNode(node); b >= 0; b = _nextPiece[b])
            {
                Touch(b);
            }
        }
    }
}
