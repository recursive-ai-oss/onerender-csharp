namespace OneRender.Painting;

/// <summary>
/// The hard limits of a display list. Every one is checked before the storage it guards grows, so hostile input fails
/// with a <see cref="DisplayListLimitException"/> instead of exhausting memory.
/// </summary>
public static class DisplayListLimits
{
    /// <summary>Items in one list, structural pushes and pops included.</summary>
    public const int MaxItems = 1 << 20;

    /// <summary>Nesting depth of open clips, transforms, groups and tags together.</summary>
    public const int MaxNestingDepth = 256;

    /// <summary>Verbs in one path.</summary>
    public const int MaxPathVerbsPerPath = 1 << 20;

    /// <summary>Path verbs over all paths of a list.</summary>
    public const int MaxPathVerbs = 1 << 23;

    /// <summary>Glyphs over all glyph runs of a list.</summary>
    public const int MaxGlyphs = 1 << 22;

    /// <summary>UTF-16 code units of source text over all glyph runs of a list.</summary>
    public const int MaxTextChars = 1 << 23;

    /// <summary>Stops of one gradient.</summary>
    public const int MaxStopsPerGradient = 1024;

    /// <summary>Gradients in a list.</summary>
    public const int MaxGradients = 1 << 18;

    /// <summary>Distinct font faces referenced by one list.</summary>
    public const int MaxFaces = 4096;

    /// <summary>Strings (alternative texts, link targets, languages) in one list.</summary>
    public const int MaxStrings = 1 << 20;

    /// <summary>The most picture handles one <see cref="ItemKind.SvgImage"/> item carries.</summary>
    public const int MaxSvgImages = 1024;

    /// <summary>The most picture handles the <see cref="ItemKind.SvgImage"/> items of one list carry together.</summary>
    public const int MaxSvgImageHandles = 1 << 20;

    /// <summary>
    /// Background tiles of gradients and tiles of repeated <c>border-image</c> edges a <see cref="Painter"/> draws one by one in one paint,
    /// over all boxes (the whole document when its pages are painted; a gradient
    /// piece of a <c>border-image</c> edge with more than 128 pieces counts as thirty-two). Past it a gradient layer is filled with its average colour, a
    /// <c>border-image</c> edge is stretched, and a diagnostic says so. A gradient layer is also filled with its average colour when the list has
    /// no room for another gradient (<see cref="MaxGradients"/>), which gradient tiles reach first.
    /// </summary>
    public const int MaxTileFills = 1 << 19;

    /// <summary>Rectangles a <see cref="DamageRegion"/> keeps before it merges them all into one.</summary>
    public const int MaxDamageRects = 16;
}

/// <summary>A display list was asked to hold more than a documented limit.</summary>
public sealed class DisplayListLimitException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    public DisplayListLimitException()
    {
    }

    /// <summary>Creates the exception with a message naming the limit.</summary>
    /// <param name="message">What was exceeded.</param>
    public DisplayListLimitException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and an inner exception.</summary>
    /// <param name="message">What was exceeded.</param>
    /// <param name="innerException">The cause.</param>
    public DisplayListLimitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>A display list was built wrongly: unbalanced pushes and pops, a duplicate or zero id, or a value that is not finite.</summary>
public sealed class DisplayListException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    public DisplayListException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What is wrong.</param>
    public DisplayListException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and an inner exception.</summary>
    /// <param name="message">What is wrong.</param>
    /// <param name="innerException">The cause.</param>
    public DisplayListException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The screen area that changed between two versions of a list, in the list's root coordinate space (CSS pixels, before any
/// device-pixel ratio). It keeps up to <see cref="DisplayListLimits.MaxDamageRects"/> rectangles; rectangles that overlap or
/// touch are merged, and past the maximum everything collapses into one bounding rectangle. A region is reusable and
/// allocates only while it grows to its first working size.
/// </summary>
public sealed class DamageRegion
{
    private readonly RectF[] _rects = new RectF[DisplayListLimits.MaxDamageRects];
    private int _count;

    /// <summary>Number of rectangles.</summary>
    public int Count => _count;

    /// <summary>True when nothing changed.</summary>
    public bool IsEmpty => _count == 0;

    /// <summary>The rectangle at <paramref name="index"/>.</summary>
    /// <param name="index">0 to <see cref="Count"/> - 1.</param>
    /// <returns>A non-empty rectangle.</returns>
    public RectF this[int index]
    {
        get
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)_count);
            return _rects[index];
        }
    }

    /// <summary>The bounding rectangle of everything in the region; empty when the region is empty.</summary>
    public RectF Bounds
    {
        get
        {
            RectF b = RectF.Empty;
            for (int i = 0; i < _count; i++)
            {
                b = RectF.Union(b, _rects[i]);
            }

            return b;
        }
    }

    private const int MaxAfterMove = 16;
    private DamageMove _move;
    private bool _hasMove;

    /// <summary>
    /// Number of moves: 0, or 1 when a scroll left content that can be copied from the last frame (see <see cref="DamageMove"/>).
    /// Unless <see cref="KeepsMoveOverLaterDamage"/> is set, any later change added to the region drops the move, so a host that finds one may trust
    /// that the rectangles outside the destination are all there is left to draw. With it set, a host also draws <see cref="AfterMoveCount"/> rectangles.
    /// </summary>
    public int MoveCount => _hasMove ? 1 : 0;

    /// <summary>The move at <paramref name="index"/>.</summary>
    /// <param name="index">0 to <see cref="MoveCount"/> - 1.</param>
    /// <returns>The move.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    public DamageMove GetMove(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)MoveCount);
        return _move;
    }

    private RectF[]? _after;
    private int _afterCount;

    /// <summary>
    /// When true, damage added after a move leaves the move in place and is listed in <see cref="GetAfterMove"/> as well as in the rectangles, so a hover
    /// or a caret that changes in the frame of a scroll does not cost the copy. A host that sets this must draw those rectangles after it copied. The
    /// default is false, which keeps the rule that a move is the whole story. Clearing the region leaves the setting alone.
    /// </summary>
    public bool KeepsMoveOverLaterDamage { get; set; }

    /// <summary>
    /// Number of rectangles that changed after the move was recorded (0 unless <see cref="KeepsMoveOverLaterDamage"/> is set and a move is held). They are
    /// in the new frame's root space and may lie inside the move's destination.
    /// </summary>
    public int AfterMoveCount => _hasMove ? _afterCount : 0;

    /// <summary>
    /// A rectangle to draw from the new frame after the move's copy, over the destination too, because what the copy put there is stale.
    /// </summary>
    /// <param name="index">0 to <see cref="AfterMoveCount"/> - 1.</param>
    /// <returns>A non-empty rectangle.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    public RectF GetAfterMove(int index)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual((uint)index, (uint)AfterMoveCount);
        return _after![index];
    }

    // Records that the rectangles just added are a scroll whose destination can be copied. Only valid when the region was empty before them.
    internal void SetMove(in DamageMove move)
    {
        _move = move;
        _hasMove = true;
        _afterCount = 0;
    }

    /// <summary>Empties the region.</summary>
    public void Clear()
    {
        _count = 0;
        _hasMove = false;
        _afterCount = 0;
    }

    /// <summary>
    /// Adds a rectangle, merging it with every rectangle it overlaps or touches. Empty rectangles are ignored.
    /// </summary>
    /// <param name="rect">The changed area in root coordinates.</param>
    public void Add(in RectF rect)
    {
        if (rect.IsEmpty)
        {
            return;
        }

        if (_hasMove)
        {
            if (KeepsMoveOverLaterDamage && _afterCount < MaxAfterMove)
            {
                // The rectangle joins the damage below as well, so a host that ignores moves still redraws it.
                _after ??= new RectF[MaxAfterMove];
                _after[_afterCount++] = rect;
            }
            else
            {
                // Something else changed: what the move says about the destination no longer holds.
                _hasMove = false;
            }
        }

        RectF r = rect;
        bool merged = true;
        while (merged)
        {
            merged = false;
            for (int i = 0; i < _count; i++)
            {
                if (_rects[i].Touches(r))
                {
                    r = RectF.Union(r, _rects[i]);
                    _rects[i] = _rects[--_count];
                    merged = true;
                    break;
                }
            }
        }

        if (_count == _rects.Length)
        {
            RectF all = r;
            for (int i = 0; i < _count; i++)
            {
                all = RectF.Union(all, _rects[i]);
            }

            _rects[0] = all;
            _count = 1;
            return;
        }

        _rects[_count++] = r;
    }

    /// <summary>Adds every rectangle of another region.</summary>
    /// <param name="other">The region to merge in.</param>
    public void Add(DamageRegion other)
    {
        ArgumentNullException.ThrowIfNull(other);
        bool carry = _count == 0 && other._hasMove;
        for (int i = 0; i < other._count; i++)
        {
            Add(other._rects[i]);
        }

        if (carry)
        {
            // Nothing was in the region before, so the other region's rectangles are all there is, and its move still holds.
            _move = other._move;
            _hasMove = true;
            _afterCount = 0;
            for (int i = 0; i < other.AfterMoveCount && KeepsMoveOverLaterDamage; i++)
            {
                _after ??= new RectF[MaxAfterMove];
                _after[_afterCount++] = other._after![i];
            }

            // Later rectangles the target would have to drop make the move unsafe.
            if (other.AfterMoveCount > _afterCount)
            {
                _hasMove = false;
            }
        }
    }

    /// <summary>The bounding rectangle rounded outward to whole device pixels at a scale.</summary>
    /// <param name="devicePixelRatio">Device pixels per CSS pixel, greater than 0.</param>
    /// <returns>An integer rectangle covering <see cref="Bounds"/>; empty when the region is empty.</returns>
    public RectI ToDevicePixels(float devicePixelRatio)
    {
        RectF b = Bounds;
        if (b.IsEmpty || !(devicePixelRatio > 0f))
        {
            return default;
        }

        int x0 = (int)Math.Floor(Math.Max(b.X * devicePixelRatio, -1e9f));
        int y0 = (int)Math.Floor(Math.Max(b.Y * devicePixelRatio, -1e9f));
        int x1 = (int)Math.Ceiling(Math.Min(b.Right * devicePixelRatio, 1e9f));
        int y1 = (int)Math.Ceiling(Math.Min(b.Bottom * devicePixelRatio, 1e9f));
        return new RectI(x0, y0, x1 - x0, y1 - y0);
    }
}
