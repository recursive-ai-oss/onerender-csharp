using System.Numerics;
using OneRender.Layout;
using OneRender.Tree;

namespace OneRender.Painting;

/// <summary>What a scroll transform of a painted list moves.</summary>
public enum ScrollTransformKind
{
    /// <summary>The document: everything under it scrolls with the viewport.</summary>
    Viewport,

    /// <summary>The content of a scroll container. One container can have several of these, which move by the same amount.</summary>
    ScrollContainer,

    /// <summary>A fixed positioned box: it undoes the viewport's scroll.</summary>
    Fixed,

    /// <summary>A sticky positioned box: the shift that keeps it in view (CSS Positioned Layout 3 §3.4).</summary>
    Sticky,

    /// <summary>A scroll bar thumb, moved along its track.</summary>
    ScrollbarThumb,

    /// <summary>A box that follows its anchor when a scroll container holding the anchor scrolls (CSS Anchor Positioning 1 §3.5).</summary>
    AnchorShift,
}

/// <summary>One transform of a painted list that scrolling moves, with where it stands for some scroll positions.</summary>
/// <param name="Id">The <see cref="ItemKind.PushTransform"/> item.</param>
/// <param name="Kind">What it moves.</param>
/// <param name="Offset">The item's translation in CSS px, relative to the transforms around it.</param>
/// <param name="Box">
/// The scroll container (also for its thumbs), or the fixed, sticky or anchored box; the null handle for the viewport and its thumbs. Valid until the
/// page is laid out or painted again.
/// </param>
/// <param name="Range">The scroll range of what scrolls (the viewport's for a fixed box); zero for sticky and anchored boxes.</param>
public readonly record struct ScrollTransform(ItemId Id, ScrollTransformKind Kind, Vector2 Offset, Box Box, ScrollRange Range)
{
    /// <summary>The translation as the change to hand to a backend for one drawing.</summary>
    public TransformOverride Override => new(Id, Matrix3x2.CreateTranslation(Offset));
}

public sealed partial class Painter
{
    /// <summary>
    /// How many transforms <see cref="GetScrollTransforms"/> gives for the last paint. It is 0 for what cannot scroll, and the viewport,
    /// containers, fixed boxes and thumbs have none when the paint had no <see cref="PaintOptions.Scroll"/>.
    /// </summary>
    public int ScrollTransformCount
    {
        get
        {
            int count = 0;
            for (int k = 0; k < _patchCount && !_trimmed; k++)
            {
                count += _patch[k].Kind is PatchAnimTransformKind or PatchAnimOpacityKind ? 0 : 1;
            }

            return count;
        }
    }

    /// <summary>
    /// Says what a scroll moves: every scroll driven transform of the last paint with the translation <see cref="PatchScroll(RetainedDisplayList)"/>
    /// would give it if <paramref name="at"/> held the scroll positions. Nothing is changed, neither the list nor the painter's scroll state, and
    /// nothing is allocated.
    /// </summary>
    /// <param name="at">
    /// The positions to ask about, usually a scratch state: <see cref="ScrollState.CopyFrom"/> the live one, then set the position that differs.
    /// </param>
    /// <param name="destination">Receives the entries; at least <see cref="ScrollTransformCount"/> long.</param>
    /// <returns>The number written, or -1 when the painter's memory was freed since the last paint and the page must be painted again.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="at"/> is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is too short.</exception>
    public int GetScrollTransforms(ScrollState at, Span<ScrollTransform> destination)
    {
        ArgumentNullException.ThrowIfNull(at);
        if (_trimmed && _patchCount > 0)
        {
            return -1;
        }

        if (destination.Length < ScrollTransformCount)
        {
            throw new ArgumentException("The destination is shorter than ScrollTransformCount.", nameof(destination));
        }

        if (_patchCount == 0)
        {
            return 0;
        }

        ScrollState? live = _scroll;
        FragmentTree? tree = _tree;
        if (tree is null)
        {
            _tree = _lastTree!;
            _boxes = _lastTree!.Boxes;
        }

        _scroll = at;
        int count = 0;
        try
        {
            for (int k = 0; k < _patchCount; k++)
            {
                ref PatchEntry e = ref _patch[k];
                ScrollTransformKind kind;
                switch (e.Kind)
                {
                    case PatchViewportKind: kind = ScrollTransformKind.Viewport; break;
                    case PatchScrollKind: kind = ScrollTransformKind.ScrollContainer; break;
                    case PatchFixedKind: kind = ScrollTransformKind.Fixed; break;
                    case PatchStickyKind: kind = ScrollTransformKind.Sticky; break;
                    case PatchThumbKind: kind = ScrollTransformKind.ScrollbarThumb; break;
                    case PatchAnchorShiftKind: kind = ScrollTransformKind.AnchorShift; break;
                    default: continue;
                }

                // A sticky box's total is what the boxes stuck inside it build on; it is put back below.
                e.KeptX = e.TotalX;
                e.KeptY = e.TotalY;
                ComputeEntry(k, out float tx, out float ty);
                Box box = e.Box < 0 || (e.Kind == PatchThumbKind && e.OnViewport) ? default : _boxes.Make(e.Box);
                destination[count++] = new ScrollTransform(new ItemId(e.Id), kind, new Vector2(tx, ty), box, e.Range);
            }
        }
        finally
        {
            for (int k = 0; k < _patchCount; k++)
            {
                if (_patch[k].Kind == PatchStickyKind)
                {
                    _patch[k].TotalX = _patch[k].KeptX;
                    _patch[k].TotalY = _patch[k].KeptY;
                }
            }

            _scroll = live;
            if (tree is null)
            {
                _tree = null!;
                _boxes = null!;
            }
        }

        return count;
    }

    /// <summary>
    /// Whether the last painted list has all the content that <paramref name="at"/> brings into view. A paint leaves out what lies further than a
    /// page outside a scroll container's visible band; past that margin the transforms alone show gaps, and <c>PatchScroll</c> or a repaint is
    /// needed. False also when the painter's memory was freed since the last paint. Nothing is changed or allocated.
    /// </summary>
    /// <param name="at">The positions to ask about.</param>
    /// <returns>True when drawing the list with those transforms shows everything a fresh paint would.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="at"/> is null.</exception>
    public bool ScrollCovers(ScrollState at)
    {
        ArgumentNullException.ThrowIfNull(at);
        if (_trimmed && _patchCount > 0)
        {
            return false;
        }

        if (!_cullUsed)
        {
            return true;
        }

        ScrollState? live = _scroll;
        _scroll = at;
        try
        {
            return ScrollWithinCull();
        }
        finally
        {
            _scroll = live;
        }
    }
}
