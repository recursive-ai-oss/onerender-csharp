using OneRender.Forms;
using OneRender.Layout;

namespace OneRender.Painting;

// The blinking caret of a focused text field. A blink changes one rectangle's color and nothing else, so a page that is otherwise
// unchanged does not need painting again: the caret is always an item of the list while the selection is collapsed (transparent during the
// off half of the blink), and a blink rewrites that one item in place. Anything else that differs since the last paint (layout, styles,
// the selection, the scroll of the field, other paint options) is left to a full paint.
public sealed partial class Painter
{
    /// <summary>How many repaints were only a caret blink rewritten in place (a diagnostic for tests and benchmarks).</summary>
    internal int CaretPatches { get; private set; }

    // What the last full paint recorded; valid only until the next paint through this painter.
    private bool _caretValid;
    private int _caretItem = -1;
    private ItemId _caretId;
    private RectF _caretRect;
    private PaintColor _caretColor;
    private bool _caretOn;
    private FragmentTree? _caretTree;
    private RetainedDisplayList? _caretRetained;
    private int _caretVersion;
    private int _caretCount;
    private PaintOptions _caretOptions;
    private TextEditView? _caretView;
    private EditSignature _caretSignature;

    // Everything about a text field's view that decides what is painted, except whether the caret is in its on phase.
    private readonly record struct EditSignature(
        int Source, int SelStart, int SelEnd, int Caret, int CompStart, int CompEnd, int TargetStart, int TargetEnd, double ScrollX, double LineHeight,
        PaintColor CaretColor, PaintColor SelBackground, PaintColor SelForeground, bool Multiline)
    {
        internal static EditSignature Of(TextEditView e) => new(
            e.SourceElement, e.SelectionStart, e.SelectionEnd, e.CaretOffset, e.CompositionStart, e.CompositionEnd, e.TargetStart, e.TargetEnd, e.ScrollX,
            e.LineHeight, e.CaretColor, e.SelectionBackground, e.SelectionForeground, e.Multiline);
    }

    // Set while painting a field's caret: where the item went, so the end of the paint can keep it.
    private int _paintedCaretItem = -1;
    private ItemId _paintedCaretId;
    private RectF _paintedCaretRect;
    private PaintColor _paintedCaretColor;
    private bool _paintedCaretOn;

    private void NoteCaret(int item, ItemId id, in RectF rect, PaintColor color, bool on)
    {
        if (_list.Rewriting || _list.IdSalt != 0)
        {
            return;
        }

        _paintedCaretItem = item;
        _paintedCaretId = id;
        _paintedCaretRect = rect;
        _paintedCaretColor = color;
        _paintedCaretOn = on;
    }

    private void RecordCaret(FragmentTree fragments, RetainedDisplayList retained, in PaintOptions options)
    {
        _caretValid = _paintedCaretItem >= 0 && options.Editing is not null && !(options.Frames is not null && fragments.Boxes.Styled.HasEmbedded) && options.HostEditing is null && !options.Tags
            && Observer is null && Diagnostics.Items.Count == 0 && Diagnostics.Dropped == 0;
        if (!_caretValid)
        {
            return;
        }

        _caretItem = _paintedCaretItem;
        _caretId = _paintedCaretId;
        _caretRect = _paintedCaretRect;
        _caretColor = _paintedCaretColor;
        _caretOn = _paintedCaretOn;
        _caretTree = fragments;
        _caretRetained = retained;
        _caretVersion = fragments.Version;
        _caretCount = retained.Current.Count;
        _caretOptions = options;
        _caretView = options.Editing;
        _caretSignature = EditSignature.Of(options.Editing!);
    }

    /// <summary>
    /// Brings the retained list up to date when the only thing that changed since the last paint through this painter is the blink phase of
    /// a text field's caret: that one item is rewritten in place and its damage is added to <see cref="RetainedDisplayList.Damage"/>.
    /// </summary>
    /// <param name="fragments">The laid-out tree.</param>
    /// <param name="retained">The list the last paint through this painter produced.</param>
    /// <param name="options">The options of this paint; they must equal the last paint's apart from the caret's phase.</param>
    /// <returns>False when anything else may differ; nothing was changed and the caller paints in the usual way.</returns>
    internal bool TryPatchCaret(FragmentTree fragments, RetainedDisplayList retained, in PaintOptions options)
    {
        if (!_caretValid || !ReferenceEquals(_caretTree, fragments) || !ReferenceEquals(_caretRetained, retained) || Observer is not null
            || fragments.Version != _caretVersion || fragments.Boxes.TouchedCount != 0 || retained.Current.Count != _caretCount || retained.Current.Rewriting
            || options.Editing is not { } e || !ReferenceEquals(e, _caretView) || !EditSignature.Of(e).Equals(_caretSignature) || !SameCaretOptions(in options))
        {
            return false;
        }

        bool on = e.CaretVisible;
        if (on == _caretOn)
        {
            return true;
        }

        DisplayList list = retained.Current;
        list.BeginRewrite(_caretItem, 1, retained.Damage);
        list.FillRect(_caretId, _caretRect, on ? _caretColor : default(PaintColor));
        if (!list.EndRewrite())
        {
            _caretValid = false;
            return false;
        }

        _caretOn = on;
        CaretPatches++;
        return true;
    }

    private bool SameCaretOptions(in PaintOptions o)
    {
        PaintOptions j = _caretOptions;
        return o.ViewportWidth == j.ViewportWidth && o.ViewportHeight == j.ViewportHeight && ReferenceEquals(o.Scroll, j.Scroll)
            && ReferenceEquals(o.Images, j.Images) && ReferenceEquals(o.Fonts, j.Fonts) && o.DevicePixelRatio == j.DevicePixelRatio
            && !o.Tags && o.HostEditing is null && ReferenceEquals(o.Frames, j.Frames) && ReferenceEquals(o.Spelling, j.Spelling) && ReferenceEquals(o.Form, j.Form)
            && string.Equals(o.BaseUrl, j.BaseUrl, StringComparison.Ordinal) && o.SmallResizeHandle == j.SmallResizeHandle && o.NoResizeHandle == j.NoResizeHandle
            && o.EmbedderDarkScheme == j.EmbedderDarkScheme;
    }
}
