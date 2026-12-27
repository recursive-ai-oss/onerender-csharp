using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

/// <summary>
/// The event of CSS Scroll Snap 2 §5.2: <c>scrollsnapchanging</c>, when the position a scroll is going to snaps a container to other
/// boxes, and <c>scrollsnapchange</c>, when the container has come to be snapped to other boxes. Fired at the element, or at the
/// document for the viewport, where it bubbles to the window; it cannot be canceled. Only mutable pages fire it.
/// </summary>
public sealed class SnapEvent : DomEvent
{
    internal SnapEvent()
        : base("scrollsnapchange")
    {
    }

    /// <summary>The element the container is snapped to on its block axis, or a null node when it is not snapped on that axis. For a box of a pseudo-element, the element it belongs to.</summary>
    public Node SnapTargetBlock { get; internal set; }

    /// <summary>The element the container is snapped to on its inline axis, or a null node when it is not snapped on that axis. For a box of a pseudo-element, the element it belongs to.</summary>
    public Node SnapTargetInline { get; internal set; }
}
