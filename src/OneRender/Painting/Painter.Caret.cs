using OneRender.Forms;
using OneRender.Layout;
using OneRender.Tree;

namespace OneRender.Painting;

// The caret and selection of a focused text field. While nothing but them changes (a blink, a caret move, a selection change), the page
// does not need painting again. The painter writes the items they touch in a fixed shape: a block of highlight slots before the text
// (empty ones are transparent) and one caret item after it (transparent in the off phase of the blink or while text is selected). A later
// change rewrites those items in place, and only their old and new rectangles are damaged. Anything else that differs since the last
// paint (text, layout, styles, the scroll of a single-line field, an IME composition, other paint options) is left to a full paint, as
// is a selection of more lines than there are slots.
public sealed partial class Painter
{
    private const int SelectionSlots = 256;

    /// <summary>How many repaints were only a caret or selection change rewritten in place (a diagnostic for tests and benchmarks).</summary>
    internal int CaretPatches { get; private set; }

    // What the last paint noted while painting the edited control (see PaintEditedText and EmitCaret).
    private int _edCaretItem = -1;
    private ItemId _edCaretId;
    private int _edCaretFrag = -1;
    private bool _edEmpty;
    private int _edSlotFirst = -1;
    private int _edFirst = -1;
    private bool _edSlotsOk;
    private readonly ItemId[] _edSlotIds = new ItemId[SelectionSlots];

    private int _edRecolorFirst = -1;
    private int _edRecolorSlots;
    private int _edRecolorTemplate = -1;
    private int _edRecolorIds;
    private readonly ItemId[] _edRecolorClipIds = new ItemId[SelectionSlots];
    private readonly ItemId[] _edRecolorFillIds = new ItemId[SelectionSlots];
    private readonly ItemId[] _edRecolorGlyphIds = new ItemId[SelectionSlots];

    // What the last paint through this painter recorded; valid until the next one.
    private bool _caretValid;
    private int _caretItem = -1;
    private ItemId _caretId;
    private int _caretFrag;
    private bool _caretEmpty;
    private int _slotFirst = -1;
    private int _slotFragment = -1;
    private int _recolorFirst = -1;
    private int _recolorSlots;
    private int _recolorTemplate = -1;
    private readonly ItemId[] _slotIds = new ItemId[SelectionSlots];
    private FragmentTree? _caretTree;
    private RetainedDisplayList? _caretRetained;
    private int _caretVersion;
    private int _caretCount;
    private PaintOptions _caretOptions;
    private TextEditView? _caretView;
    private EditSignature _caretSignature;

    // Everything about a text field's view that decides what is painted, except the caret and selection.
    private readonly record struct EditSignature(
        int Source, int CompStart, int CompEnd, int TargetStart, int TargetEnd, double ScrollX, double LineHeight,
        PaintColor CaretColor, CaretLook Caret, PaintColor SelBackground, PaintColor SelForeground, bool Multiline)
    {
        internal static EditSignature Of(TextEditView e) => new(
            e.SourceElement, e.CompositionStart, e.CompositionEnd, e.TargetStart, e.TargetEnd, e.ScrollX,
            e.LineHeight, e.CaretColor, e.Caret, e.SelectionBackground, e.SelectionForeground, e.Multiline);
    }

    private void RecordCaret(FragmentTree fragments, RetainedDisplayList retained, in PaintOptions options)
    {
        _caretValid = _edCaretItem >= 0 && options.Editing is { CompositionStart: < 0 } && !(options.Frames is not null && fragments.Boxes.Styled.HasEmbedded)
            && options.HostEditing is null && !options.Tags && Observer is null && Diagnostics.Items.Count == 0 && Diagnostics.Dropped == 0
            && (_edEmpty ? _edSlotFirst < 0 : _edSlotFirst >= 0 && _edSlotsOk);
        if (!_caretValid)
        {
            return;
        }

        _caretItem = _edCaretItem;
        _caretId = _edCaretId;
        _caretFrag = _edCaretFrag;
        _caretEmpty = _edEmpty;
        _slotFirst = _edSlotFirst;
        _slotFragment = _edFirst;
        _recolorFirst = _edRecolorFirst;
        _recolorSlots = _edRecolorSlots;
        _recolorTemplate = _edRecolorTemplate;
        Array.Copy(_edSlotIds, _slotIds, SelectionSlots);
        _caretTree = fragments;
        _caretRetained = retained;
        _caretVersion = fragments.Version;
        _caretCount = retained.Current.Count;
        _caretOptions = options;
        _caretView = options.Editing;
        _caretSignature = EditSignature.Of(options.Editing!);
    }

    /// <summary>
    /// Brings the retained list up to date when the only thing that changed since the last paint through this painter is the caret or the
    /// selection of a text field (a blink included): the items they are made of are rewritten in place and only their old and new
    /// rectangles are added to <see cref="RetainedDisplayList.Damage"/>.
    /// </summary>
    /// <param name="fragments">The laid-out tree.</param>
    /// <param name="retained">The list the last paint through this painter produced.</param>
    /// <param name="options">The options of this paint; they must equal the last paint's apart from the field's caret and selection.</param>
    /// <returns>False when anything else may differ; the caller paints in the usual way.</returns>
    internal bool TryPatchCaret(FragmentTree fragments, RetainedDisplayList retained, in PaintOptions options)
    {
        if (!_caretValid || !ReferenceEquals(_caretTree, fragments) || !ReferenceEquals(_caretRetained, retained) || Observer is not null
            || fragments.Version != _caretVersion || fragments.Boxes.TouchedCount != 0 || retained.Current.Count != _caretCount || retained.Current.Rewriting
            || options.Editing is not { } e || !ReferenceEquals(e, _caretView) || !EditSignature.Of(e).Equals(_caretSignature) || !SameCaretOptions(in options))
        {
            return false;
        }

        _tree = fragments;
        _boxes = fragments.Boxes;
        _list = retained.Current;
        _list.RemapClashes = true;
        _dpr = options.DevicePixelRatio > 0 && double.IsFinite(options.DevicePixelRatio) ? options.DevicePixelRatio : 1;
        try
        {
            return PatchCaret(retained, e, in options);
        }
        finally
        {
            _tree = null!;
            _boxes = null!;
            retained.Current.RemapClashes = false;
            _list = null!;
        }
    }

    private bool PatchCaret(RetainedDisplayList retained, TextEditView e, in PaintOptions options)
    {
        ResolveEditing(in options);
        if (_edit is null || _tree.Count <= _caretFrag)
        {
            _caretValid = false;
            return false;
        }

        Box box = _boxes.Make(_tree.BoxOf(_caretFrag));
        TextGeometry g = EditGeometry(e.LineHeight > 0 ? e.LineHeight : box.Values.FontSize * 1.15);
        if (!_caretEmpty && !e.Multiline)
        {
            // The window onto a single-line field follows the caret; when it would move, the clip and shift items change.
            e.FollowCaret(g, _editTextNode.Text.Length);
            if (e.ScrollX != _caretSignature.ScrollX)
            {
                return false;
            }
        }

        // The selected glyphs have a slot each; a selection of more lines than there are slots is painted again. Counted before the highlight is collected: both use the same list.
        if (!_caretEmpty && _recolorSlots < CountRecolored(in g, e))
        {
            return false;
        }

        List<RectF> rects = _editRects;
        rects.Clear();
        if (!_caretEmpty)
        {
            CollectSelection(in g, e, _slotFragment, rects);
            if (rects.Count > SelectionSlots)
            {
                return false;
            }
        }

        if (!g.TryCaret(_caretEmpty ? 0 : e.CaretOffset, out double x, out double y, out double h, painted: true))
        {
            return false;
        }

        if (!_caretEmpty)
        {
            x = CaretInWindow(in g, e, x);
        }

        DisplayList list = _list;
        if (!_caretEmpty)
        {
            list.BeginRewrite(_slotFirst, SelectionSlots, retained.Damage);
            for (int k = 0; k < SelectionSlots; k++)
            {
                list.FillRect(_slotIds[k], k < rects.Count ? rects[k] : default, k < rects.Count ? e.SelectionBackground : default(PaintColor));
            }

            if (!list.EndRewrite())
            {
                _caretValid = false;
                return false;
            }
        }

        if (!_caretEmpty && _recolorSlots > 0)
        {
            // Each slot is a clip, the highlight under the glyphs, the glyphs and the end of the clip.
            list.BeginRewrite(_recolorFirst, _recolorSlots * 4, retained.Damage);
            RewriteRecolorSlots(in g, e);
            if (!list.EndRewrite())
            {
                _caretValid = false;
                return false;
            }
        }

        list.BeginRewrite(_caretItem, 1, retained.Damage);
        list.FillRect(_caretId, CaretRectOf(x, y, h), e.CaretVisible ? CaretColorOf(in box.Values) : default(PaintColor));
        if (!list.EndRewrite())
        {
            _caretValid = false;
            return false;
        }

        CaretPatches++;
        return true;
    }

    private int CountRecolored(in TextGeometry g, TextEditView e)
    {
        int count = 0;
        for (int i = _slotFragment; !e.SelectionForeground.IsTransparent && i >= 0 && e.SelectionEnd > e.SelectionStart && _tree.TextStartOf(i) < e.SelectionEnd; i = g.NextFragment(i))
        {
            if (HasInk(i))
            {
                _editRects.Clear();
                FragmentSelection(in g, e, i, _editRects);
                count += _editRects.Count > 0 && !_editRects[0].IsEmpty ? 1 : 0;
            }
        }

        return count;
    }

    private void RewriteRecolorSlots(in TextGeometry g, TextEditView e)
    {
        int used = 0;
        for (int i = _slotFragment; i >= 0 && e.SelectionEnd > e.SelectionStart && _tree.TextStartOf(i) < e.SelectionEnd; i = g.NextFragment(i))
        {
            if (!HasInk(i))
            {
                continue;
            }

            _editRects.Clear();
            FragmentSelection(in g, e, i, _editRects);
            if (_editRects.Count > 0 && !_editRects[0].IsEmpty)
            {
                EmitRecolorSlot(used++, i, _editRects[0], e);
            }
        }

        for (; used < _recolorSlots; used++)
        {
            EmitRecolorSlot(used, _recolorTemplate, default, e);
        }
    }

    private bool SameCaretOptions(in PaintOptions o)
    {
        PaintOptions j = _caretOptions;
        return o.ViewportWidth == j.ViewportWidth && o.ViewportHeight == j.ViewportHeight && ReferenceEquals(o.Scroll, j.Scroll)
            && ReferenceEquals(o.Images, j.Images) && ReferenceEquals(o.Fonts, j.Fonts) && o.DevicePixelRatio == j.DevicePixelRatio
            && !o.Tags && o.HostEditing is null && ReferenceEquals(o.Frames, j.Frames) && ReferenceEquals(o.Spelling, j.Spelling) && ReferenceEquals(o.Form, j.Form)
            && string.Equals(o.BaseUrl, j.BaseUrl, StringComparison.Ordinal) && o.SmallResizeHandle == j.SmallResizeHandle && o.NoResizeHandle == j.NoResizeHandle && o.FormTheme == j.FormTheme
            && o.EmbedderDarkScheme == j.EmbedderDarkScheme;
    }
}
