using System.Collections.Generic;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender;

public sealed partial class HtmlPage
{
    // The elements of a top layer that changed and is not shown yet, by document index.
    private readonly List<int> _topMembers = [];
    private bool _topLayerChanged;

    /// <summary>The next restyle in place shows the top layer with these elements in it.</summary>
    internal void NoteTopLayerChange(IReadOnlyList<int> members)
    {
        _topMembers.Clear();
        _topMembers.AddRange(members);
        _topLayerChanged = true;
    }

    // Called before the restyle: the elements that are or were in the top layer take their place in it, or lose it.
    private void MarkTopLayerDirty()
    {
        if (_topLayerChanged)
        {
            _front!.MarkTopLayerDirty(_topMembers);
        }
    }

    // Called after the restyle, with the elements' new styles: the ::backdrop boxes come, go and are styled.
    private void SyncTopLayer(StyleSource styles)
    {
        if (_front!.HasBackdropOwners)
        {
            _front.SyncBackdrops(styles);
            _updater!.Restyle();
        }
    }

    // Called after the boxes were brought up to date: what a modal blocks may have changed.
    private void SettleTopLayer(StyleSource styles)
    {
        if (_topLayerChanged)
        {
            _topLayerChanged = false;
            _front!.RefreshInert(styles.Document);
        }
    }
}
