using System.Collections.Generic;
using OneRender.Layout;
using OneRender.Tree;

namespace OneRender;

/// <summary>
/// The retained front half of the pipeline: brings boxes and fragments up to date with the pending changes of a styled tree.
/// <see cref="LivePage"/> adds painting on top; the HTML page uses it directly.
/// </summary>
internal sealed class PipelineUpdater
{
    private readonly BlockLayoutEngine _engine;
    private readonly IFontProvider _fonts;
    private bool _dirtyAll;
    private bool _boxesStale;

    public PipelineUpdater(StyledTree styled, BoxTree boxes, FragmentTree fragments, BlockLayoutEngine engine, IFontProvider fonts, double width, double height)
    {
        Styled = styled;
        Boxes = boxes;
        Fragments = fragments;
        _engine = engine;
        _fonts = fonts;
        Width = width;
        Height = height;
    }

    public StyledTree Styled { get; }

    public BoxTree Boxes { get; }

    public FragmentTree Fragments { get; }

    /// <summary>Whether layout gives scroll containers scrollbars.</summary>
    public ScrollbarMode Scrollbars { get; init; }

    public double Width { get; private set; }

    public double Height { get; private set; }

    public int ReusedSubtrees => _engine.ReusedSubtrees;

    /// <summary>How many layouts were done on one contained subtree instead of the page.</summary>
    internal int ContainedLayouts => _engine.ContainedLayouts;

    /// <summary>How many item measurements kept from earlier layouts were made again because nothing said which question they answered (a diagnostic for tests).</summary>
    internal int MeasuredAgain => _engine.MeasuredAgain;

    /// <summary>How many spare fragment trees the layout holds for laying out one box alone (a diagnostic for tests).</summary>
    internal int SpareTrees => _engine.SpareTrees;

    /// <summary>How many of those gave their box another outer size, with the boxes around it moved and resized without a layout of their own.</summary>
    internal int ShiftedLayouts => _engine.ShiftedLayouts;

    /// <summary>How many layouts added or dropped rows of a container in place.</summary>
    internal int StructuralLayouts => _engine.StructuralLayouts;

    /// <summary>Why the last table laid out was not remembered for row edits.</summary>

    /// <summary>Where the last windowed regeneration of boxes gave up.</summary>
    internal int WindowDecline => Boxes.WindowDecline;

    /// <summary>Why the last attempt at laying out rows of a table alone gave up.</summary>
    internal string? TableRefusal => _engine.TableRefusal;

    /// <summary>How many layouts wrote rows of a long table in place.</summary>
    internal int TableRowLayouts => _engine.TableRowLayouts;

    /// <summary>Why the last attempt at laying out one contained subtree gave up.</summary>
    internal string? ContainedRefusal => _engine.ContainedRefusal;

    /// <summary>Why the last layout that started at the changed boxes left the change to the page; <c>None</c> when it did not, or when none started there.</summary>
    internal BlockLayoutEngine.Why FromChangeRefusal => _engine.LastWhy;

    /// <summary>The numbers that say which condition made the last attempt to lay out a block of another size give up.</summary>
    internal string ContainedRefusalDetail => _engine.ContainedRefusalDetail;

    /// <summary>Frees what the next layout would reuse; that layout then runs in full.</summary>
    internal void TrimMemory() => _engine.ReleaseReuseState();

    /// <summary>How the last layout differs from the one before it; valid right after <see cref="UpdateBoxesAndLayout"/> reported <see cref="FlushWork.Relaid"/>.</summary>
    internal LayoutDelta LayoutDelta => _engine.Delta;

    internal FragmentTree? ReplacedTree => _engine.ReplacedTree;

    /// <summary>What the last <see cref="UpdateBoxesAndLayout"/> did.</summary>
    internal FlushWork LastWork { get; private set; }

    public bool NeedsFlush => _dirtyAll || _boxesStale || Styled.HasPending;

    /// <summary>The initial containing block when it is locked apart from the viewport.</summary>
    public (double Width, double Height)? LockedIcb { get; set; }

    public void Resize(double width, double height)
    {
        if (width == Width && height == Height)
        {
            return;
        }

        Width = width;
        Height = height;
        _dirtyAll = true;
    }

    /// <summary>
    /// Takes a new viewport size and device pixel ratio (computed border widths snap to device pixels) for a restyle the caller marks node by node: the styles that depend on the viewport are computed again
    /// when the caller restyles, and the next <see cref="UpdateBoxesAndLayout"/> lays out for the new initial containing block.
    /// </summary>
    public void ChangeViewport(double width, double height, double devicePixelRatio)
    {
        double before = Styled.Styles.DevicePixelRatio;
        Styled.Styles.DevicePixelRatio = devicePixelRatio;
        if (width == Width && height == Height && before == Styled.Styles.DevicePixelRatio)
        {
            return;
        }

        Width = width;
        Height = height;
        Styled.Styles.SetViewport(width, height);
        _boxesStale = true;
    }

    /// <summary>Makes the next <see cref="UpdateBoxesAndLayout"/> generate the boxes again (style rows were rewritten under their ids).</summary>
    public void InvalidateBoxes() => _boxesStale = true;

    private (HashSet<string> Families, int VersionBefore)? _fontChange;

    // Faces came or went: the next update lays out again the text set in these families and keeps the rest of the layout before.
    internal void ChangeFonts(HashSet<string> families, int versionBefore) => _fontChange = (families, versionBefore);

    /// <summary>Recomputes the styles the pending changes reach (everything after a resize).</summary>
    public void Restyle()
    {
        if (Styled.TakeCleared())
        {
            _dirtyAll = true;
        }

        if (_dirtyAll)
        {
            // Style rows are keyed by the viewport; everything is computed again.
            Styled.Styles.SetViewport(Width, Height);
            Styled.RestyleAll(force: true);
            _boxesStale = true;
            _dirtyAll = false;
        }
        else
        {
            Styled.Restyle();
        }
    }

    /// <summary>Patches or regenerates the boxes for the restyled tree and lays out what changed. Clears the pending changes.</summary>
    public FlushWork UpdateBoxesAndLayout(CancellationToken cancellationToken)
    {
        FlushWork work = FlushWork.Restyled;
        try
        {
            if (_boxesStale)
            {
                Boxes.Build(cancellationToken);
                _boxesStale = false;
                work |= FlushWork.BoxesRebuilt | FlushWork.Relaid;
                LayoutAll(cancellationToken);
            }
            else
            {
                BoxUpdate update = Boxes.ApplyChanges(cancellationToken);
                if (_fontChange is { } fonts && update != BoxUpdate.Rebuilt)
                {
                    _engine.AcceptFontVersion(fonts.VersionBefore, _fonts.Catalog.Version);
                    if (Boxes.MarkFontUsers(_fonts.Catalog, fonts.Families) > 0)
                    {
                        update = BoxUpdate.Patched;
                    }
                }

                switch (update)
                {
                    case BoxUpdate.Rebuilt:
                        work |= FlushWork.BoxesRebuilt | FlushWork.Relaid;
                        LayoutAll(cancellationToken);
                        break;
                    case BoxUpdate.Patched:
                        work |= FlushWork.BoxesPatched | FlushWork.Relaid;
                        LayoutAll(cancellationToken);
                        break;
                    case BoxUpdate.PatchedPaintOnly:
                        work |= FlushWork.BoxesPatched;
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The boxes or fragments may be half built; the next flush generates them again from the styled tree.
            _boxesStale = true;
            throw;
        }

        _fontChange = null;
        LastWork = work;
        Styled.ClearPending();

        // The one point where no style id is in flight: rows nothing refers to any more are freed for reuse.
        Styled.Styles.ReclaimIfNeeded();
        return work;
    }

    /// <summary>
    /// Finishes an update in which images arrived and no box can have moved: the boxes take their new styles and are noted for paint, and
    /// nothing is laid out. False, having done nothing, when the boxes have to be made again.
    /// </summary>
    internal bool TryUpdatePaintOnly(List<int>? images, List<int>? repainted)
    {
        if (_boxesStale)
        {
            return false;
        }

        Boxes.PatchImages(images, repainted);
        LastWork = FlushWork.Restyled | FlushWork.BoxesPatched;
        Styled.ClearPending();
        Styled.Styles.ReclaimIfNeeded();
        return true;
    }

    /// <summary>Notes boxes whose picture alone changed, for paint; after the update of the same change.</summary>
    internal void Repaint(List<int> nodes)
    {
        Boxes.TouchNodes(nodes);
        LastWork |= FlushWork.BoxesPatched;
    }

    /// <summary>Whether a box whose natural size changed still counts the same towards the content sizes around it.</summary>
    internal bool KeepsIntrinsicSizes(int node)
    {
        int box = Boxes.BoxOfNode(node);
        return box >= 0 && !_boxesStale && _engine.KeepsIntrinsicSizes(Boxes, box);
    }

    public void LayoutAll(CancellationToken cancellationToken)
    {
        var input = new LayoutInput(Width, Height, _fonts) { Reuse = true, Scrollbars = Scrollbars, LockedIcb = LockedIcb };
        if (_engine.TryLayoutContained(Boxes, in input, Fragments, cancellationToken))
        {
            return;
        }

        _engine.Layout(Boxes, in input, Fragments, cancellationToken);
        Boxes.ClearDirty();
    }
}
