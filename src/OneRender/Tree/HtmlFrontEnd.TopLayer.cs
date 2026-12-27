using System.Collections.Generic;
using OneRender.Style;
using RecursiveAI.OneHtml;

namespace OneRender.Tree;

public sealed partial class HtmlFrontEnd
{
    private readonly List<int> _owners = [];
    private readonly List<(int Node, int ParentOld)> _inertWalk = [];

    internal bool HasBackdropOwners => _backdrops.Count > 0;

    /// <summary>Marks the top layer's elements and their ::backdrop boxes to be styled again after the top layer changed.</summary>
    /// <param name="members">The document indices of the elements in the top layer now.</param>
    internal void MarkTopLayerDirty(List<int> members)
    {
        foreach (int source in members)
        {
            StyledNode node = _tree.FindBySource(source);
            if (!node.IsNull)
            {
                _tree.MarkStyleDirty(node.Index);
                _backdrops.TryAdd(node.Index, -1);
            }
        }

        // Those that left it too: their place in it goes, and their backdrop with it.
        foreach (int owner in _backdrops.Keys)
        {
            if (!_tree.IsFreeSlot(owner))
            {
                _tree.MarkStyleDirty(owner);
            }
        }
    }

    /// <summary>
    /// Adds, removes and marks for restyle the ::backdrop boxes, after their elements were styled. The boxes are siblings of their
    /// elements, so no inheritance reaches them. Each stands right after its element, where a build of the page puts it.
    /// </summary>
    internal void SyncBackdrops(StyleSource styles)
    {
        if (_backdrops.Count == 0)
        {
            return;
        }

        _owners.Clear();
        foreach (int owner in _backdrops.Keys)
        {
            _owners.Add(owner);
        }

        foreach (int owner in _owners)
        {
            int source = _tree.IsFreeSlot(owner) ? -1 : _tree.SourceIndexOf(owner);
            int parent = source < 0 ? -1 : _tree.ParentOf(owner);
            if (parent < 0 || _tree.Styles[_tree.StyleOf(owner)].TopLayerOrder <= 0)
            {
                DropBackdrop(owner);
                continue;
            }

            int box = _backdrops[owner];
            if (box >= 0 && _tree.NextSiblingOf(owner) != box)
            {
                // The element moved, or something came between: the box is made again where it belongs.
                RemoveBackdropBox(box);
                _backdrops[owner] = box = -1;
            }

            if (BackdropStyle(styles, styles.Document.GetNode(source), owner) is not { } style)
            {
                RemoveBackdropBox(box);
                _backdrops[owner] = -1;
            }
            else if (box >= 0)
            {
                _tree.MarkStyleDirty(box);
            }
            else
            {
                box = _tree.NewNodeBefore(StyledNodeKind.Element, parent, style, _tree.NextSiblingOf(owner));
                _backdrops[owner] = box;
                if (box >= 0)
                {
                    _backdropOwners[box] = owner;
                }
            }
        }
    }

    /// <summary>Takes the ::backdrop box of an element out of the tree, as when the element is removed or built again.</summary>
    internal void DropBackdrop(int owner)
    {
        if (_backdrops.Remove(owner, out int box))
        {
            RemoveBackdropBox(box);
        }
    }

    /// <summary>The ::backdrop box of an element, or -1.</summary>
    internal int BackdropOf(int owner) => _backdrops.TryGetValue(owner, out int box) ? box : -1;

    private void RemoveBackdropBox(int box)
    {
        if (box >= 0 && _backdropOwners.Remove(box) && !_tree.IsFreeSlot(box) && _tree.ParentOf(box) >= 0)
        {
            _tree.Remove(_tree.Make(box));
        }
    }

    /// <summary>
    /// Works out again which elements are inert, after what a modal dialog or full screen element blocks changed (HTML 6.6.3). Only hit
    /// testing, focus and selection read it, from the styled tree: no box is laid out or painted differently, so no change is recorded.
    /// </summary>
    internal void RefreshInert(Document document)
    {
        if (_tree.Count == 0)
        {
            return;
        }

        _inertWalk.Clear();
        _inertWalk.Add((0, -1));
        while (_inertWalk.Count > 0)
        {
            (int node, int parentOld) = _inertWalk[^1];
            _inertWalk.RemoveAt(_inertWalk.Count - 1);
            int parent = _tree.ParentOf(node);
            StyleId old = _tree.StyleOf(node), next = old;
            var kind = (StyledNodeKind)_tree.KindOf(node);
            int source = _tree.SourceIndexOf(node);
            if (kind == StyledNodeKind.Element && source >= 0)
            {
                next = ApplyInert(document.GetNode(source), old, parent < 0 ? default : _tree.StyleOf(parent));
            }
            else if (kind == StyledNodeKind.Text && old.Index == parentOld)
            {
                next = _tree.StyleOf(parent);
            }

            if (next != old)
            {
                _tree.ReplaceStyle(node, next);
            }

            for (int c = _tree.FirstChildOf(node); c >= 0; c = _tree.NextSiblingOf(c))
            {
                _inertWalk.Add((c, old.Index));
            }
        }
    }
}
