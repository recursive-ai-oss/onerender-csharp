using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Interaction;

/// <summary>What a scroll button, scroll marker group or scroll marker is, for an accessibility tree.</summary>
public enum ScrollControlKind : byte
{
    /// <summary>A <c>::scroll-button()</c>: role <c>button</c>.</summary>
    Button,

    /// <summary>A <c>::scroll-marker-group</c>: role <c>tablist</c>, holding the markers.</summary>
    MarkerGroup,

    /// <summary>A <c>::scroll-marker</c>: role <c>tab</c>, selected while it is the current marker.</summary>
    Marker,
}

/// <summary>
/// One scroll button, marker group or marker of a scroll container, as an accessibility tree wants it (the roles, names and states Chrome exposes).
/// </summary>
/// <param name="Kind">Which part.</param>
/// <param name="Role">The ARIA role: <c>button</c>, <c>tablist</c> or <c>tab</c>.</param>
/// <param name="Name">The accessible name: the text of the part's <c>content</c> (empty for a group, and for a marker whose content is empty).</param>
/// <param name="Element">The scroll container for a button or group; the scroll target for a marker.</param>
/// <param name="Bounds">The part's border box in viewport CSS px.</param>
/// <param name="Disabled">Whether a button's container cannot scroll the way it points (a disabled button is not focusable).</param>
/// <param name="Focused">Whether keyboard focus is on the part.</param>
/// <param name="Current">Whether a marker is the current one of its group (<c>:target-current</c>); an accessibility tree exposes it as the tab's <c>selected</c> state.</param>
/// <param name="Index">The part's position among the parts of the same kind of its container, in tree order; pass it to <see cref="InteractivePage.PerformScrollControl"/>.</param>
public readonly record struct ScrollControlInfo(ScrollControlKind Kind, string Role, string Name, Node Element, Rect Bounds, bool Disabled, bool Focused, bool Current, int Index);

public sealed partial class InteractivePage
{
    /// <summary>
    /// The scroll buttons, the marker group and its markers that a scroll container generates, in tree order, so an accessibility tree can list them
    /// next to the container (the parts are boxes beside their element, not elements). Chrome exposes buttons as <c>button</c> (named by their
    /// content, <c>disabled</c> at the scroll limit), the group as <c>tablist</c> and each marker as a focusable <c>tab</c> named by its content and
    /// <c>selected</c> while current. The parts come in the order Chrome lists them among the container's content: the group first for
    /// <c>scroll-marker-group: before</c> (then the buttons), the buttons then the group for <c>after</c>. A marker's <see cref="ScrollControlInfo.Element"/>
    /// is the element it scrolls to, the panel the tab stands for.
    /// </summary>
    /// <param name="scroller">The element the parts were made for.</param>
    /// <returns>The parts; empty when the element has none.</returns>
    public IReadOnlyList<ScrollControlInfo> GetScrollControls(Node scroller)
    {
        FlushPending();
        SyncScrollControls();
        StyledTree st = _page.Styled;
        if (scroller.IsNull || st.ScrollParts.Count == 0 || !st.HasScrollPartHost(scroller.Index))
        {
            return [];
        }

        var parts = new List<int>();
        foreach ((int part, int owner) in st.ScrollParts)
        {
            if (owner == scroller.Index && part < st.Count && !st.IsFreeSlot(part))
            {
                parts.Add(part);
            }
        }

        parts.Sort();
        var list = new List<ScrollControlInfo>(parts.Count);
        var groupBlock = new List<ScrollControlInfo>();
        bool groupFirst = false;
        int buttons = 0, groups = 0, markers = 0;
        foreach (int part in parts)
        {
            StyledNode sn = st.Make(part);
            string name = st.Styles[st.StyleOf(part)].ContentText ?? string.Empty;
            Rect bounds = _queries.GetBoundingClientRect(sn);
            bool focused = _focusPart >= 0 && PartKey(part) == _focusPart;
            switch ((StyledNodeKind)st.KindOf(part))
            {
                case StyledNodeKind.ScrollButton:
                case StyledNodeKind.ScrollButtonSibling:
                    list.Add(new ScrollControlInfo(ScrollControlKind.Button, "button", name, scroller, bounds, ButtonIsDisabled(scroller, st.PseudoOf(part)), focused, false, buttons++));
                    break;
                case StyledNodeKind.ScrollMarkerGroup:
                    StyledNode host = st.FindBySource(scroller.Index);
                    groupFirst = !host.IsNull && (host.Values.Ext.ScrollMarkerGroup & 3) == 1;
                    groupBlock.Add(new ScrollControlInfo(ScrollControlKind.MarkerGroup, "tablist", string.Empty, scroller, bounds, false, false, false, groups++));
                    for (int m = st.FirstChildOf(part); m >= 0; m = st.NextSiblingOf(m))
                    {
                        int target = st.PartOwnerOf(m);
                        if ((StyledNodeKind)st.KindOf(m) != StyledNodeKind.ScrollMarker || target < 0)
                        {
                            continue;
                        }

                        string markerName = st.Styles[st.StyleOf(m)].ContentText ?? string.Empty;
                        groupBlock.Add(new ScrollControlInfo(ScrollControlKind.Marker, "tab", markerName, _page.Document.GetNode(target), _queries.GetBoundingClientRect(st.Make(m)), false, _focusPart >= 0 && PartKey(m) == _focusPart, st.ColumnIndexOf(m) is var column and >= 0 ? _page.Scroll.Columns.CurrentOf(target) == column : Array.IndexOf(_appliedCurrent, target) >= 0, markers++));
                    }

                    break;
            }
        }

        if (groupFirst)
        {
            list.InsertRange(0, groupBlock);
        }
        else
        {
            list.AddRange(groupBlock);
        }

        return list;
    }

    /// <summary>Does what a person does with a scroll part (the action an accessibility client asks for): a button scrolls its container one page, a marker brings its element into view.</summary>
    /// <param name="scroller">The scroll container the part belongs to (the one passed to <see cref="GetScrollControls"/>).</param>
    /// <param name="kind">Which kind of part.</param>
    /// <param name="index">The part's <see cref="ScrollControlInfo.Index"/>.</param>
    /// <returns>False when there is no such part or it is a disabled button.</returns>
    public bool PerformScrollControl(Node scroller, ScrollControlKind kind, int index)
    {
        FlushPending();
        StyledTree st = _page.Styled;
        if (scroller.IsNull || kind == ScrollControlKind.MarkerGroup || index < 0 || !st.HasScrollPartHost(scroller.Index))
        {
            return false;
        }

        var parts = new List<int>();
        foreach ((int part, int owner) in st.ScrollParts)
        {
            if (owner != scroller.Index || part >= st.Count || st.IsFreeSlot(part))
            {
                continue;
            }

            var k = (StyledNodeKind)st.KindOf(part);
            if (kind == ScrollControlKind.Button && k is StyledNodeKind.ScrollButton or StyledNodeKind.ScrollButtonSibling)
            {
                parts.Add(part);
            }
            else if (kind == ScrollControlKind.Marker && k == StyledNodeKind.ScrollMarkerGroup)
            {
                for (int m = st.FirstChildOf(part); m >= 0; m = st.NextSiblingOf(m))
                {
                    if ((StyledNodeKind)st.KindOf(m) == StyledNodeKind.ScrollMarker)
                    {
                        parts.Add(m);
                    }
                }
            }
        }

        if (kind == ScrollControlKind.Button)
        {
            parts.Sort();
        }

        if (index >= parts.Count)
        {
            return false;
        }

        bool done = ActivateScrollPart(parts[index]);
        SyncScrollControls();
        return done;
    }
}
