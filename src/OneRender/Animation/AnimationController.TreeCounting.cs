using OneRender.Tree;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Animation;

// sibling-index() and sibling-count() in keyframes (CSS Values 5, tree-counting functions). A keyframe rule is shared by every element it
// animates, so the numbers are put into its values here, for the element of each animation.
internal sealed partial class AnimationController
{
    // Each parent's element children are numbered once per style pass, so a long list costs one walk and not one for every child.
    private readonly Dictionary<int, (int Index, int Count)> _siblingPositions = [];
    private int _siblingPositionsStamp = -1;

    // Set once an animation counts, so that pages without one do not look through their effects at every change.
    private bool _anyCounts;

    // An element whose siblings came or went keeps its style, so nothing else looks at it again: those whose numbers changed are recalculated.
    private void RecountSiblings(StyledTree tree, double now)
    {
        if (!_anyCounts)
        {
            return;
        }

        List<int>? stale = null;
        foreach (ElementEffects e in _effects.Values)
        {
            foreach (AnimationInstance inst in e.Animations)
            {
                if (inst.CountsTree && e.Stamp != _stamp && e.NodeIndex >= 0 && e.NodeIndex < tree.Count
                    && SiblingPosition(tree, e.NodeIndex) != (inst.SiblingIndex, inst.SiblingCount))
                {
                    (stale ??= []).Add(e.NodeIndex);
                    break;
                }
            }
        }

        if (stale is null)
        {
            return;
        }

        stale.Sort();
        foreach (int node in stale)
        {
            RecalcNode(tree, node, null, true, tree.StyleOf(node), now);
        }

        // These nodes are on no change list, so the boxes are built again to show the new values.
        _mustRebuild = true;
    }

    // Whether the element's numbers differ from those the animation's values were computed with, which are replaced by the current ones.
    private bool Recount(StyledTree tree, int node, AnimationInstance inst)
    {
        (int index, int count) = SiblingPosition(tree, node);
        bool changed = index != inst.SiblingIndex || count != inst.SiblingCount;
        inst.SiblingIndex = index;
        inst.SiblingCount = count;
        return changed;
    }

    private (int Index, int Count) SiblingPosition(StyledTree tree, int node)
    {
        // A generated box counts as the element it belongs to.
        if (tree.KindOf(node) is (byte)StyledNodeKind.Before or (byte)StyledNodeKind.After)
        {
            node = tree.ParentOf(node);
        }

        int source = node < 0 || _styles.IsNull ? -1 : tree.SourceIndexOf(node);
        RecursiveAI.OneHtml.Node element = source < 0 ? default : _styles.Document.GetNode(source);
        if (element.IsNull || element.Parent.IsNull)
        {
            return (1, 1);
        }

        if (_siblingPositionsStamp != _stamp)
        {
            _siblingPositions.Clear();
            _siblingPositionsStamp = _stamp;
        }

        if (_siblingPositions.TryGetValue(element.Index, out (int Index, int Count) known))
        {
            return known;
        }

        var children = new List<int>();
        for (RecursiveAI.OneHtml.Node child = element.Parent.FirstChild; !child.IsNull; child = child.NextSibling)
        {
            if (child.IsElement)
            {
                children.Add(child.Index);
            }
        }

        for (int i = 0; i < children.Count; i++)
        {
            _siblingPositions[children[i]] = (i + 1, children.Count);
        }

        return _siblingPositions.TryGetValue(element.Index, out known) ? known : (1, 1);
    }

    private static bool CountsTree(string value) => value.Contains("sibling-", StringComparison.OrdinalIgnoreCase);

    private static bool CountsTree(ResolvedKeyframes resolved)
    {
        foreach (ResolvedKeyframe frame in resolved.Keyframes)
        {
            foreach (KeyframeValue v in frame.Values)
            {
                if (CountsTree(v.Value))
                {
                    return true;
                }
            }

            foreach (KeyframeValue v in frame.CustomValues)
            {
                if (CountsTree(v.Value))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string Counted(string value, AnimationInstance inst) =>
        !inst.CountsTree || !CountsTree(value)
            ? value
            : value.Replace("sibling-index()", inst.SiblingIndex.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
                .Replace("sibling-count()", inst.SiblingCount.ToString(System.Globalization.CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase);
}
