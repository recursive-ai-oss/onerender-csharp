using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Interaction;

// What activating or focusing a scroll marker does (CSS Overflow 5 sections 3.1.6, 3.1.8 and 3.1.9). In tabs mode the marker keeps the focus,
// arrow keys move between the markers of its group and the focus follows the current marker; in links mode activation gives the focus up and
// sequential navigation goes on from the marker's element.
public sealed partial class InteractivePage
{
    private bool IsTabsMode(Node container)
    {
        StyledNode sn = container.IsNull ? default : _page.Styled.FindBySource(container.Index);
        return !sn.IsNull && (sn.Values.Ext.ScrollMarkerGroup & 4) != 0;
    }

    // The marker under a point, with its element, the container of its group and its key.
    private bool TryPressedMarker(in PointerInput p, out Node owner, out Node container, out long key)
    {
        owner = container = default;
        key = -1;
        StyledTree st = _page.Styled;
        if (ScrollPartAt(p.X, p.Y) is not (var part and >= 0) || (StyledNodeKind)st.KindOf(part) != StyledNodeKind.ScrollMarker)
        {
            return false;
        }

        int ownerSource = st.PartOwnerOf(part), groupOwner = st.PartOwnerOf(st.ParentOf(part));
        if (ownerSource < 0 || groupOwner < 0)
        {
            return false;
        }

        owner = _page.Document.GetNode(ownerSource);
        container = _page.Document.GetNode(groupOwner);
        key = PartKey(part);
        return true;
    }

    // The container is focused already; the focus is on this marker of it.
    private void FocusMarker(long key, bool visible)
    {
        if (_focused.IsNull || (_focusPart == key && _focusVisible == visible))
        {
            return;
        }

        _focusPart = key;
        _focusVisible = visible;
        _controlsVersion = -1;
        MarkDirty();
    }

    private void MarkerActivated(long key, Node container, Node owner, bool tabs, bool byArrowKey)
    {
        container = Renode(container);
        owner = Renode(owner);
        if (tabs)
        {
            bool visible = byArrowKey || (_focusPart == key && _focusVisible);
            SetFocus(container, byArrowKey ? FocusReason.Keyboard : FocusReason.PointingDevice, scroll: false);
            FocusMarker(key, visible);
            return;
        }

        // A press has already taken the focus away. A marker the keyboard activates keeps it, as in the reference browser.
        if (_focusPart < 0)
        {
            _navigationStart = Renode(owner);
        }
    }

    // The marker of a group that Tab stops at in tabs mode: the current one, else the first.
    private int TabStopMarker(int group)
    {
        StyledTree st = _page.Styled;
        int first = -1;
        for (int m = st.FirstChildOf(group); m >= 0; m = st.NextSiblingOf(m))
        {
            if ((StyledNodeKind)st.KindOf(m) != StyledNodeKind.ScrollMarker)
            {
                continue;
            }

            if (st.ColumnIndexOf(m) is var column and >= 0 ? _page.Scroll.Columns.CurrentOf(st.PartOwnerOf(m)) == column : Array.IndexOf(_appliedCurrent, st.PartOwnerOf(m)) >= 0)
            {
                return m;
            }

            first = first < 0 ? m : first;
        }

        return first;
    }

    // CSS Overflow 5 section 3.1.8: when the focus was on the group's current marker and another becomes current, the focus goes with it.
    private void MoveFocusToCurrentMarker(int group, int target)
    {
        if (FocusedPartNode() is not (var focused and >= 0) || (StyledNodeKind)_page.Styled.KindOf(focused) != StyledNodeKind.ScrollMarker)
        {
            return;
        }

        StyledTree st = _page.Styled;
        int was = st.PartOwnerOf(focused);
        if (st.ParentOf(focused) != group || st.ColumnIndexOf(focused) >= 0 || was == target || Array.IndexOf(_appliedCurrent, was) < 0)
        {
            return;
        }

        for (int m = st.FirstChildOf(group); m >= 0; m = st.NextSiblingOf(m))
        {
            if ((StyledNodeKind)st.KindOf(m) == StyledNodeKind.ScrollMarker && st.ColumnIndexOf(m) < 0 && st.PartOwnerOf(m) == target)
            {
                _focusPart = PartKey(m);
                MarkDirty();
                return;
            }
        }
    }

    // An arrow key on a focused marker in tabs mode moves to the next or previous marker of the group, around its ends, and activates it. Which
    // arrows go forward follows the container's writing mode and direction, as the names of the scroll buttons do.
    private bool TryMarkerArrow(string key, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        PseudoElementKind arrow;
        switch (key)
        {
            case "ArrowUp":
                arrow = PseudoElementKind.ScrollButtonUp;
                break;
            case "ArrowDown":
                arrow = PseudoElementKind.ScrollButtonDown;
                break;
            case "ArrowLeft":
                arrow = PseudoElementKind.ScrollButtonLeft;
                break;
            case "ArrowRight":
                arrow = PseudoElementKind.ScrollButtonRight;
                break;
            default:
                return false;
        }

        StyledTree st = _page.Styled;
        if (FocusedPartNode() is not (var part and >= 0) || (StyledNodeKind)st.KindOf(part) != StyledNodeKind.ScrollMarker || !IsTabsMode(_focused))
        {
            return false;
        }

        bool forward = arrow == PhysicalDirection(_focused, PseudoElementKind.ScrollButtonInlineEnd)
            || arrow == PhysicalDirection(_focused, PseudoElementKind.ScrollButtonBlockEnd);
        var markers = new List<int>();
        for (int m = st.FirstChildOf(st.ParentOf(part)); m >= 0; m = st.NextSiblingOf(m))
        {
            if ((StyledNodeKind)st.KindOf(m) == StyledNodeKind.ScrollMarker)
            {
                markers.Add(m);
            }
        }

        int at = markers.IndexOf(part);
        int next = markers[(at + (forward ? 1 : markers.Count - 1)) % markers.Count];
        outcome = InputOutcome.FocusChanged;
        if (ActivateScrollPart(next, byArrowKey: true))
        {
            outcome |= InputOutcome.Scrolled;
        }

        return true;
    }
}
