using System.Globalization;
using OneRender.Interaction;
using OneRender.Layout;

namespace OneRender.Forms;

/// <summary>What a <see cref="TextEditSession"/> needs from the page that owns the control: layout answers, events and a way to put the new text on screen.</summary>
internal abstract class EditHost
{
    /// <summary>Geometry of the control's text as laid out now.</summary>
    public abstract TextGeometry Geometry { get; }

    /// <summary>The host's clipboard, or null.</summary>
    public virtual ITextClipboard? Clipboard => null;

    /// <summary>Fires <c>beforeinput</c>; false when a listener canceled it.</summary>
    public virtual bool BeforeInput(string inputType, string? data, bool composing, double time) => true;

    /// <summary>Fires <c>input</c>.</summary>
    public virtual void Input(string inputType, string? data, bool composing, double time)
    {
    }

    /// <summary>The selection changed through user input; <paramref name="select"/> asks for a <c>select</c> event as well.</summary>
    public virtual void SelectionChanged(bool select, double time)
    {
    }

    /// <summary>Fires a composition event of the given type.</summary>
    public virtual void Composition(string type, string data, double time)
    {
    }

    /// <summary>Fires <c>copy</c>, <c>cut</c> or <c>paste</c>; false when a listener canceled it.</summary>
    public virtual bool ClipboardEvent(string type, double time) => true;

    /// <summary>Writes the session's display text into the tree and lays out what changed.</summary>
    public abstract void Sync();
}

/// <summary>
/// The editing state of one text control: its value and selection, an IME composition in progress, the caret blink and the rules that
/// turn keys and pointer input into edits (UI Events, Input Events Level 2, HTML §4.10.5 and §4.10.11). It is shared by the HTML page
/// and by builder trees; each reaches the tree and the DOM events through an <see cref="EditHost"/>.
/// </summary>
internal sealed class TextEditSession
{
    private const double BlinkHalfPeriod = 500;
    private readonly char _bullet;

    private char[] _display = new char[64];
    private int _displayLength;
    private char[] _preedit = new char[32];
    private char[] _scratch = new char[64];
    private double _goalX = double.NaN;
    private double _activity;
    private int _wordAnchorStart, _wordAnchorEnd, _granularity;

    public TextEditSession(ControlKind kind, char bullet = '\u2022')
    {
        _bullet = bullet;
        Kind = kind;
        Multiline = kind == ControlKind.TextArea;
        Password = kind == ControlKind.Password;
    }

    public ControlKind Kind { get; }

    public TextEditor Editor { get; } = new();

    public TextEditView View { get; } = new();

    public bool Multiline { get; }

    public bool Password { get; }

    /// <summary>The placeholder shown while the value is empty (no line breaks in a single-line field), or empty.</summary>
    public string Placeholder { get; set; } = string.Empty;

    /// <summary>The value the session started with; the session is untouched while the text still equals it.</summary>
    public string Initial { get; set; } = string.Empty;

    public bool ReadOnly { get; set; }

    public bool Disabled { get; set; }

    /// <summary>Only the characters of a number are accepted (<c>type=number</c>).</summary>
    public bool Numeric { get; set; }

    public bool Editable => !ReadOnly && !Disabled;

    public bool Composing { get; private set; }

    public int ReplaceStart { get; private set; }

    public int ReplaceEnd { get; private set; }

    public int PreeditLength { get; private set; }

    private int _preeditCaret;

    /// <summary>The caret inside the preedit while composing.</summary>
    public int PreeditCaret => _preeditCaret;
    private int _targetStart, _targetEnd;

    /// <summary>The text the control shows: the value with the preedit in place, a password as bullets.</summary>
    public ReadOnlySpan<char> Display => new(_display, 0, _displayLength);

    /// <summary>The value at the moment the control got focus, for deciding whether to fire <c>change</c>.</summary>
    public string? ValueAtFocus { get; set; }

    // The value the document holds for the control, as far as the page knows: null while it holds none (the dirty value flag is not set).
    public string? DocumentValue { get; set; }

    // Whether the cascade last saw the control empty, and whether the page ever told it the value.
    public bool CascadeEmpty { get; set; }

    public bool FedCascade { get; set; }

    // Whether the text is what the user left there: a value replaced since is not. Only such a value can be too long (HTML §4.10.19.3).
    private int _typedAt = -1;

    public bool UserEdited => _typedAt == Editor.ValueSets;

    public void NoteUserEdit() => _typedAt = Editor.ValueSets;

    // Ends a composition without events and without committing it, for a value that comes from the document.
    public void DropComposition()
    {
        Composing = false;
        PreeditLength = 0;
    }

    // ------------------------------------------------------------------ display text

    public void RebuildDisplay()
    {
        ReadOnlySpan<char> v = Editor.Text;
        int cs = Composing ? ReplaceStart : v.Length, ce = Composing ? Math.Min(ReplaceEnd, v.Length) : v.Length;
        int len = Composing ? cs + PreeditLength + (v.Length - ce) : v.Length;

        if (_display.Length < len)
        {
            _display = new char[Math.Max(len, _display.Length * 2)];
        }

        if (Composing)
        {
            v[..cs].CopyTo(_display);
            _preedit.AsSpan(0, PreeditLength).CopyTo(_display.AsSpan(cs));
            v[ce..].CopyTo(_display.AsSpan(cs + PreeditLength));
        }
        else
        {
            v.CopyTo(_display);
        }

        _displayLength = len;
        if (Password)
        {
            _display.AsSpan(0, len).Fill(_bullet);
        }
        else if (!Multiline)
        {
            // A single-line field keeps its text on one line even if a stray break got in.
            Span<char> d = _display.AsSpan(0, len);
            for (int i = 0; i < d.Length; i++)
            {
                if (d[i] is '\n' or '\r')
                {
                    d[i] = ' ';
                }
            }
        }
    }

    /// <summary>The display offset of an offset into the value.</summary>
    public int ToDisplay(int committed)
    {
        if (!Composing || committed <= ReplaceStart)
        {
            return committed;
        }

        return committed >= ReplaceEnd ? committed - (ReplaceEnd - ReplaceStart) + PreeditLength : ReplaceStart;
    }

    /// <summary>The offset into the value for a display offset (offsets inside the preedit map to its start).</summary>
    public int ToCommitted(int display)
    {
        if (!Composing || display <= ReplaceStart)
        {
            return display;
        }

        int preEnd = ReplaceStart + PreeditLength;
        return display >= preEnd ? display - PreeditLength + (ReplaceEnd - ReplaceStart) : ReplaceStart;
    }

    public void UpdateView(double time)
    {
        TextEditView w = View;
        int caret = Composing ? ReplaceStart + _preeditCaret : Editor.Focus;
        w.CaretOffset = caret;
        w.KeepScroll = false;
        w.SelectionStart = Composing ? caret : ToDisplay(Editor.Start);
        w.SelectionEnd = Composing ? caret : ToDisplay(Editor.End);
        w.CompositionStart = Composing ? ReplaceStart : -1;
        w.CompositionEnd = Composing ? ReplaceStart + PreeditLength : 0;
        w.TargetStart = Composing ? ReplaceStart + _targetStart : 0;
        w.TargetEnd = Composing ? ReplaceStart + _targetEnd : 0;
        w.Multiline = Multiline;
        UpdateBlink(time);
    }

    /// <summary>Marks user activity: the caret shows solid, then blinks.</summary>
    public void Touch(double time) => _activity = time;

    /// <summary>Applies the blink phase for <paramref name="time"/>.</summary>
    /// <returns>True when the caret turned on or off.</returns>
    public bool UpdateBlink(double time)
    {
        double elapsed = Math.Max(0, time - _activity);
        bool visible = !ReadOnly && Editor.IsCollapsed && (View.Caret.Manual || Math.Floor(elapsed / BlinkHalfPeriod) % 2 == 0);
        if (Composing)
        {
            visible = Math.Floor(elapsed / BlinkHalfPeriod) % 2 == 0;
        }

        bool changed = visible != View.CaretVisible;
        View.CaretVisible = visible;
        return changed;
    }

    /// <summary>The time at which the caret next turns on or off, so a host can sleep until then.</summary>
    public double NextBlinkTime(double time) => _activity + ((Math.Floor(Math.Max(0, time - _activity) / BlinkHalfPeriod) + 1) * BlinkHalfPeriod);

    // ------------------------------------------------------------------ selection

    public void SetSelection(EditHost h, int anchor, int focus, bool user, double time)
    {
        if (Composing)
        {
            return;
        }

        int a = Editor.Anchor, f = Editor.Focus;
        Editor.Select(anchor, focus);
        _goalX = double.NaN;
        Touch(time);
        UpdateView(time);
        if (a != Editor.Anchor || f != Editor.Focus)
        {
            h.SelectionChanged(user && !Editor.IsCollapsed, time);
        }
    }

    // ------------------------------------------------------------------ editing

    private ReadOnlySpan<char> Filter(ReadOnlySpan<char> text)
    {
        bool needs = false;
        foreach (char c in text)
        {
            if (c == '\r' || (!Multiline && c == '\n') || Numeric)
            {
                needs = true;
                break;
            }
        }

        if (!needs)
        {
            return text;
        }

        if (_scratch.Length < text.Length)
        {
            _scratch = new char[Math.Max(text.Length, _scratch.Length * 2)];
        }

        int n = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                {
                    continue;
                }

                c = '\n';
            }

            if (c == '\n' && !Multiline)
            {
                c = ' ';
            }

            if (Numeric)
            {
                // HTML §4.10.5.1.12: a number field takes only what can still grow into a valid floating-point number: a sign at the
                // start or after the exponent mark, one dot before any exponent mark, one exponent mark after a digit or dot.
                ReadOnlySpan<char> before = Editor.Text[..Math.Min(Editor.Start, Editor.Length)];
                if (!NumberCharFits(before, _scratch.AsSpan(0, n), c))
                {
                    continue;
                }
            }

            _scratch[n++] = c;
        }

        return _scratch.AsSpan(0, n);
    }

    private static bool NumberCharFits(ReadOnlySpan<char> before, ReadOnlySpan<char> accepted, char c)
    {
        bool dot = false, exp = false, any = false;
        char last = '\0';
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (char p in pass == 0 ? before : accepted)
            {
                dot |= p == '.';
                exp |= p is 'e' or 'E';
                any = true;
                last = p;
            }
        }

        if (c is >= '0' and <= '9')
        {
            return true;
        }

        return c switch
        {
            '+' or '-' => !any || last is 'e' or 'E',
            '.' => !dot && !exp,
            'e' or 'E' => !exp && any && (last is (>= '0' and <= '9') or '.'),
            _ => false,
        };
    }

    private void AfterEdit(EditHost h, string inputType, string? data, double time)
    {
        _goalX = double.NaN;
        Touch(time);
        RebuildDisplay();
        UpdateView(time);
        h.Sync();
        h.Input(inputType, data, false, time);
    }

    /// <summary>Inserts text at the selection (<c>insertText</c>, <c>insertFromPaste</c> and the like).</summary>
    public bool Insert(EditHost h, ReadOnlySpan<char> text, string inputType, string? data, TextEditor.EditKind kind, double time, string? clipboardWas = null)
    {
        if (!Editable || Composing)
        {
            return false;
        }

        text = Filter(text);
        int s = Editor.Start, e = Editor.End;
        if (text.IsEmpty && s == e)
        {
            return false;
        }

        if (Editor.Room(s, e, text) == 0 && !text.IsEmpty && s == e)
        {
            return true;
        }

        if (!h.BeforeInput(inputType, data, false, time) || (clipboardWas is not null && h.Clipboard?.GetText() != clipboardWas))
        {
            return true;
        }

        // A listener may have changed the selection; the plan is made again from where it is now.
        s = Editor.Start;
        e = Editor.End;
        if (!Editor.Replace(s, e, text, kind))
        {
            return true;
        }

        AfterEdit(h, inputType, data, time);
        return true;
    }

    private bool DeleteRange(EditHost h, int s, int e, string inputType, TextEditor.EditKind kind, double time)
    {
        if (!Editable || Composing)
        {
            return false;
        }

        // Input Events 2 §5: the beforeinput of a deletion fires even when there is nothing to delete (Backspace at the start); no input follows.
        int set = Editor.ValueSets;
        if (!h.BeforeInput(inputType, null, false, time))
        {
            return true;
        }

        if (set != Editor.ValueSets)
        {
            // A listener replaced the value: the deletion is made in the new one, from where the caret is now, as browsers do.
            (s, e) = !Editor.IsCollapsed ? (Editor.Start, Editor.End) : inputType switch
            {
                "deleteContentBackward" => (Editor.PreviousBackspaceStop(Editor.Focus), Editor.Focus),
                "deleteWordBackward" => (Editor.PreviousWord(Editor.Focus), Editor.Focus),
                "deleteContentForward" => (Editor.Focus, Editor.NextCluster(Editor.Focus)),
                "deleteWordForward" => (Editor.Focus, Editor.NextWord(Editor.Focus)),
                _ => (Editor.Focus, Editor.Focus),
            };
        }

        if (s >= e)
        {
            return true;
        }

        s = Math.Min(s, Editor.Length);
        e = Math.Min(e, Editor.Length);
        if (Editor.Replace(s, e, default, kind))
        {
            AfterEdit(h, inputType, null, time);
        }

        return true;
    }

    /// <summary>Deletes the dragged selection after a move dropped elsewhere (<c>deleteByDrag</c>).</summary>
    public bool DeleteByDrag(EditHost h, int start, int end, double time)
    {
        bool done = DeleteRange(h, start, end, "deleteByDrag", TextEditor.EditKind.Other, time);
        // A move inside one field is one step of undo: the drop's insertion and this deletion go back together.
        if (_dropDepth >= 0 && Editor.UndoDepth == _dropDepth + 1)
        {
            Editor.JoinWithPrevious();
        }

        _dropDepth = -1;
        return done;
    }

    private int _dropDepth = -1;

    /// <summary>Notes that text dropped into this field was just inserted, so a following <see cref="DeleteByDrag"/> joins it in the undo history.</summary>
    public void NoteDrop() => _dropDepth = Editor.UndoDepth;

    public bool Undo(EditHost h, double time) => History(h, redo: false, time);

    public bool Redo(EditHost h, double time) => History(h, redo: true, time);

    private bool History(EditHost h, bool redo, double time)
    {
        if (!Editable || Composing || !(redo ? Editor.CanRedo : Editor.CanUndo))
        {
            return false;
        }

        string type = redo ? "historyRedo" : "historyUndo";
        if (!h.BeforeInput(type, null, false, time))
        {
            return true;
        }

        if (redo ? Editor.Redo() : Editor.Undo())
        {
            AfterEdit(h, type, null, time);
        }

        return true;
    }

    // ------------------------------------------------------------------ keys

    private static bool IsPrintable(string key)
    {
        if (key.Length == 0)
        {
            return false;
        }

        if (key.Length == 1)
        {
            return !char.IsControl(key[0]);
        }

        return !char.IsAsciiLetter(key[0]) && StringInfo.GetNextTextElementLength(key) == key.Length;
    }

    /// <summary>
    /// Runs the editing action of a key press. Returns true when the key was an editing key for this control (so the page does not scroll
    /// or activate anything for it), whether or not it changed anything.
    /// </summary>
    public bool HandleKey(EditHost h, in KeyInput k)
    {
        string key = k.Key ?? string.Empty;
        double time = k.Time;
        bool ctrl = (k.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        bool alt = (k.Modifiers & KeyModifiers.Alt) != 0;
        bool shift = (k.Modifiers & KeyModifiers.Shift) != 0;
        TextEditor ed = Editor;
        if (Composing)
        {
            return true; // the IME owns the keys while a composition is open
        }

        if (ctrl && !alt)
        {
            switch (k.ShortcutKey)
            {
                case "a":
                case "A":
                    SetSelection(h, 0, ed.Length, true, time);
                    return true;
                case "c":
                case "C":
                    Copy(h, cut: false, time);
                    return true;
                case "x":
                case "X":
                    Copy(h, cut: true, time);
                    return true;
                case "v":
                case "V":
                    Paste(h, time);
                    return true;
                case "z":
                case "Z":
                    return shift ? Redo(h, time) | true : Undo(h, time) | true;
                case "y":
                case "Y":
                    return Redo(h, time) | true;
            }
        }

        switch (key)
        {
            case "ArrowLeft":
            case "ArrowRight":
            {
                bool left = key == "ArrowLeft";
                int to;
                if (!shift && !ed.IsCollapsed && !ctrl && !alt)
                {
                    to = left ? ed.Start : ed.End;
                    SetSelection(h, to, to, true, time);
                    return true;
                }

                to = ctrl || alt ? (left ? ed.PreviousWord(ed.Focus) : ed.NextWord(ed.Focus)) : (left ? ed.PreviousCluster(ed.Focus) : ed.NextCluster(ed.Focus));
                SetSelection(h, shift ? ed.Anchor : to, to, true, time);
                return true;
            }

            case "ArrowUp":
            case "ArrowDown":
            {
                bool up = key == "ArrowUp";
                int to;
                if (!Multiline)
                {
                    to = up ? 0 : ed.Length;
                }
                else
                {
                    to = Vertical(h, up ? -1 : 1);
                }

                double keep = _goalX;
                SetSelection(h, shift ? ed.Anchor : to, to, true, time);
                _goalX = keep;
                return true;
            }

            case "PageUp":
            case "PageDown":
            {
                // A single-line field has no page to move by; Chrome leaves the caret alone there.
                if (!Multiline || ctrl || alt)
                {
                    return false;
                }

                bool up = key == "PageUp";
                int from = shift ? ed.Focus : (up ? ed.Start : ed.End);
                int to = PageTarget(h, up, from, shift);
                double keep = _goalX;
                SetSelection(h, shift ? ed.Anchor : to, to, true, time);
                _goalX = keep;
                return true;
            }

            case "Home":
            case "End":
            {
                bool home = key == "Home";
                int to = ctrl || !Multiline
                    ? (home ? 0 : ed.Length)
                    : (home ? VisualLineStart(h, ed.Focus) : VisualLineEnd(h, ed.Focus));
                SetSelection(h, shift ? ed.Anchor : to, to, true, time);
                return true;
            }

            case "Backspace":
                if (!ed.IsCollapsed)
                {
                    return DeleteRange(h, ed.Start, ed.End, "deleteContentBackward", TextEditor.EditKind.Other, time) | true;
                }

                if (ctrl || alt)
                {
                    return DeleteRange(h, ed.PreviousWord(ed.Focus), ed.Focus, "deleteWordBackward", TextEditor.EditKind.Other, time) | true;
                }

                return DeleteRange(h, ed.PreviousBackspaceStop(ed.Focus), ed.Focus, "deleteContentBackward", TextEditor.EditKind.DeleteBackward, time) | true;
            case "Delete":
                if (shift && !ctrl && !ed.IsCollapsed)
                {
                    Copy(h, cut: true, time);
                    return true;
                }

                if (!ed.IsCollapsed)
                {
                    return DeleteRange(h, ed.Start, ed.End, "deleteContentForward", TextEditor.EditKind.Other, time) | true;
                }

                if (ctrl || alt)
                {
                    return DeleteRange(h, ed.Focus, ed.NextWord(ed.Focus), "deleteWordForward", TextEditor.EditKind.Other, time) | true;
                }

                return DeleteRange(h, ed.Focus, ed.NextCluster(ed.Focus), "deleteContentForward", TextEditor.EditKind.DeleteForward, time) | true;
            case "Enter":
                if (Multiline)
                {
                    Insert(h, "\n", "insertLineBreak", null, TextEditor.EditKind.Other, time);
                    return true;
                }

                return false;
        }

        if ((!ctrl && !alt || ctrl && alt) && IsPrintable(key))
        {
            Insert(h, key, "insertText", key, TextEditor.EditKind.Typing, time);
            return true;
        }

        return false;
    }

    private int Vertical(EditHost h, int lines)
    {
        TextGeometry g = h.Geometry;
        int focus = ToDisplay(Editor.Focus);
        if (!g.IsValid)
        {
            return Editor.Focus;
        }

        if (double.IsNaN(_goalX) && g.TryCaret(focus, out double x, out _, out _))
        {
            _goalX = x;
        }

        int target = g.MoveVertical(focus, lines, double.IsNaN(_goalX) ? 0 : _goalX);
        if (target == focus)
        {
            // On the first or last line the caret goes to the start or the end of the text.
            return lines < 0 ? 0 : Editor.Length;
        }

        return ToCommitted(Math.Min(target, _displayLength));
    }

    /// <summary>How the page should scroll the control after the last page key (see <see cref="TakePageScroll"/>).</summary>
    public enum PageScrollKind : byte
    {
        /// <summary>Keep the caret in view with the least scrolling, as any caret move does.</summary>
        Reveal,

        /// <summary>Scroll so the caret line sits at the top of the padding box.</summary>
        AlignCaretTop,

        /// <summary>The caret did not move (the box is shorter than a line): scroll by <see cref="PageScrollDelta"/>.</summary>
        By,
    }

    private PageScrollKind _pageScroll;

    /// <summary>The distance of a <see cref="PageScrollKind.By"/> scroll in CSS px; negative scrolls up.</summary>
    public double PageScrollDelta { get; private set; }

    /// <summary>Returns how the last key wants the control scrolled and resets it to <see cref="PageScrollKind.Reveal"/>.</summary>
    public PageScrollKind TakePageScroll()
    {
        PageScrollKind k = _pageScroll;
        _pageScroll = PageScrollKind.Reveal;
        return k;
    }

    // PageUp/PageDown in a textarea, as probed in Chrome 149 (documented in docs/forms.md): the caret moves by floor(0.875 x clientHeight / line height)
    // lines, keeping the goal column; landing on the first or last line puts it at the start or end of the text. Without Shift the control then
    // scrolls so the caret line is at the top of the padding box; with Shift it scrolls only as far as keeping the caret in view needs.
    private int PageTarget(EditHost h, bool up, int from, bool shift)
    {
        _pageScroll = PageScrollKind.Reveal;
        TextGeometry g = h.Geometry;
        int disp = ToDisplay(from);
        if (!g.IsValid || !g.TryClientRect(out Rect client) || !g.TryCaret(disp, out double x, out double y, out _))
        {
            return from;
        }

        if (double.IsNaN(_goalX))
        {
            _goalX = x;
        }

        double pitch = g.LinePitchAt(disp);
        if (pitch <= 0)
        {
            return from;
        }

        double step = Math.Floor(client.Height * 0.875);
        int lines = (int)Math.Floor(step / pitch);
        if (lines == 0)
        {
            _pageScroll = PageScrollKind.By;
            PageScrollDelta = up ? -step : step;
            return from;
        }

        double ty = y + ((up ? -lines : lines) * pitch);
        g.TryCaret(0, out _, out double firstY, out _);
        g.TryCaret(_displayLength, out _, out double lastY, out _);
        int target;
        if (up && ty <= firstY + 0.5)
        {
            target = 0;
        }
        else if (!up && ty >= lastY - 0.5)
        {
            target = Editor.Length;
        }
        else
        {
            target = ToCommitted(Math.Min(g.OffsetAt(_goalX, ty + (pitch / 2)), _displayLength));
        }

        if (!shift && target != from)
        {
            _pageScroll = PageScrollKind.AlignCaretTop;
        }

        return target;
    }

    private int VisualLineStart(EditHost h, int offset)
    {
        TextGeometry g = h.Geometry;
        // An empty line has no text to lay out, so a visual line is also held within the hard line of the offset.
        return g.IsValid ? Math.Max(ToCommitted(g.LineStart(ToDisplay(offset))), Editor.LineStart(offset)) : Editor.LineStart(offset);
    }

    private int VisualLineEnd(EditHost h, int offset)
    {
        TextGeometry g = h.Geometry;
        return g.IsValid ? Math.Clamp(ToCommitted(g.LineEnd(ToDisplay(offset))), Editor.LineStart(offset), Editor.LineEnd(offset)) : Editor.LineEnd(offset);
    }

    // ------------------------------------------------------------------ clipboard

    public string SelectedText() => Editor.IsCollapsed || Password ? string.Empty : Editor.Text[Editor.Start..Editor.End].ToString();

    public void Copy(EditHost h, bool cut, double time)
    {
        if (!h.ClipboardEvent(cut ? "cut" : "copy", time) || Editor.IsCollapsed || Password)
        {
            return;
        }

        ITextClipboard? clip = h.Clipboard;
        clip?.SetText(SelectedText());
        if (cut)
        {
            DeleteRange(h, Editor.Start, Editor.End, "deleteByCut", TextEditor.EditKind.Other, time);
        }
    }

    public void Paste(EditHost h, double time)
    {
        // What a listener writes to the clipboard while the paste is under way is not pasted, and neither is what it replaced.
        string? text = h.Clipboard?.GetText();
        if (!Editable || !h.ClipboardEvent("paste", time))
        {
            return;
        }

        if (!string.IsNullOrEmpty(text))
        {
            Insert(h, text, "insertFromPaste", text, TextEditor.EditKind.Other, time, clipboardWas: text);
        }
    }

    // ------------------------------------------------------------------ pointer

    /// <summary>A primary-button press at a point in document space. <paramref name="clicks"/> is the click count.</summary>
    public void PointerDown(EditHost h, double x, double y, int clicks, bool shift, double time)
    {
        if (Composing)
        {
            CompositionFinish(h, _preedit.AsSpan(0, PreeditLength).ToString(), time);
        }

        TextGeometry g = h.Geometry;
        int off = g.IsValid ? Math.Min(g.OffsetAt(x, y), _displayLength) : 0;
        off = Math.Clamp(off, 0, Editor.Length);
        _granularity = Math.Min(clicks, 3);
        TextEditor ed = Editor;
        if (_granularity == 2)
        {
            ed.WordAt(off, out _wordAnchorStart, out _wordAnchorEnd);
            SetSelection(h, _wordAnchorStart, _wordAnchorEnd, true, time);
        }
        else if (_granularity >= 3)
        {
            _wordAnchorStart = Multiline ? ed.LineStart(off) : 0;
            _wordAnchorEnd = Multiline ? Math.Min(ed.Length, ed.LineEnd(off) + (ed.LineEnd(off) < ed.Length ? 1 : 0)) : ed.Length;
            SetSelection(h, _wordAnchorStart, _wordAnchorEnd, true, time);
        }
        else
        {
            SetSelection(h, shift ? ed.Anchor : off, off, true, time);
        }
    }

    /// <summary>The pointer moved with the primary button held after <see cref="PointerDown"/>.</summary>
    public void PointerDrag(EditHost h, double x, double y, double time)
    {
        TextGeometry g = h.Geometry;
        if (!g.IsValid)
        {
            return;
        }

        TextEditor ed = Editor;
        int off = Math.Clamp(Math.Min(g.OffsetAt(x, y), _displayLength), 0, ed.Length);
        if (_granularity <= 1)
        {
            SetSelection(h, ed.Anchor, off, true, time);
            return;
        }

        int s, e;
        if (_granularity == 2)
        {
            ed.WordAt(off, out s, out e);
        }
        else
        {
            s = Multiline ? ed.LineStart(off) : 0;
            e = Multiline ? Math.Min(ed.Length, ed.LineEnd(off) + (ed.LineEnd(off) < ed.Length ? 1 : 0)) : ed.Length;
        }

        // The selection always covers the unit pressed on and the unit under the pointer.
        if (s < _wordAnchorStart)
        {
            SetSelection(h, _wordAnchorEnd, s, true, time);
        }
        else
        {
            SetSelection(h, _wordAnchorStart, Math.Max(e, _wordAnchorEnd), true, time);
        }
    }

    // ------------------------------------------------------------------ IME composition (UI Events §5.7, Input Events 2 §5)

    public void CompositionBegin(EditHost h, double time)
    {
        if (Composing || !Editable)
        {
            return;
        }

        Composing = true;
        ReplaceStart = Editor.Start;
        ReplaceEnd = Editor.End;
        PreeditLength = 0;
        _preeditCaret = 0;
        _targetStart = _targetEnd = 0;
        Touch(time);
        h.Composition("compositionstart", SelectedText(), time);
        RebuildDisplay();
        UpdateView(time);
    }

    /// <summary>Replaces the preedit. <paramref name="caret"/> is the caret inside it (-1 for the end); the target clause is [targetStart, targetEnd) (both -1 for none).</summary>
    public bool CompositionUpdate(EditHost h, string preedit, int caret, int targetStart, int targetEnd, double time)
    {
        if (!Editable)
        {
            return false;
        }

        if (!Composing)
        {
            CompositionBegin(h, time);
        }

        int room = Editor.Room(ReplaceStart, ReplaceEnd, preedit);
        string data = room == preedit.Length ? preedit : preedit[..room];
        // UI Events §5.7: compositionupdate comes first, then the Input Events beforeinput of the same change.
        h.Composition("compositionupdate", data, time);
        int set = Editor.ValueSets;
        h.BeforeInput("insertCompositionText", data, true, time);
        if (set != Editor.ValueSets)
        {
            // A listener replaced the value: the composition goes on at the caret in the new one.
            Composing = true;
            ReplaceStart = Editor.Start;
            ReplaceEnd = Editor.End;
        }

        if (_preedit.Length < data.Length)
        {
            _preedit = new char[Math.Max(data.Length, _preedit.Length * 2)];
        }

        data.CopyTo(_preedit);
        PreeditLength = data.Length;
        _preeditCaret = caret < 0 ? data.Length : Math.Min(caret, data.Length);
        _targetStart = targetStart < 0 ? 0 : Math.Min(targetStart, data.Length);
        _targetEnd = targetEnd < 0 ? 0 : Math.Clamp(targetEnd, _targetStart, data.Length);
        Touch(time);
        RebuildDisplay();
        UpdateView(time);
        h.Sync();
        h.Input("insertCompositionText", data, true, time);
        return true;
    }

    /// <summary>Cancels a composition in progress, if any.</summary>
    public void CancelComposition(EditHost h, double time)
    {
        if (Composing)
        {
            CompositionFinish(h, string.Empty, time);
        }
    }

    /// <summary>Ends the composition with <paramref name="committed"/> (empty cancels it).</summary>
    public bool CompositionFinish(EditHost h, string committed, double time)
    {
        if (!Composing)
        {
            return false;
        }

        committed = Filter(committed).ToString();
        if (committed.Length == 0)
        {
            h.Composition("compositionupdate", string.Empty, time);
            h.BeforeInput("insertCompositionText", string.Empty, true, time);
            Composing = false;
            PreeditLength = 0;
            Touch(time);
            RebuildDisplay();
            UpdateView(time);
            h.Sync();
            h.Input("insertCompositionText", null, true, time);
            h.Composition("compositionend", string.Empty, time);
            return true;
        }

        h.Composition("compositionupdate", committed, time);
        int set = Editor.ValueSets;
        h.BeforeInput("insertCompositionText", committed, true, time);
        int s = ReplaceStart, e = Math.Min(ReplaceEnd, Editor.Length);
        if (set != Editor.ValueSets)
        {
            (s, e) = (Editor.Start, Editor.End);
        }
        Composing = false;
        PreeditLength = 0;
        Editor.Replace(s, e, committed, TextEditor.EditKind.Typing);
        Touch(time);
        RebuildDisplay();
        UpdateView(time);
        h.Sync();
        h.Input("insertCompositionText", committed, true, time);
        h.Composition("compositionend", committed, time);
        return true;
    }

    /// <summary>
    /// Keeps the preedit as the text it shows when the control loses focus mid-composition (UI Events: the composition ends; Chrome confirms
    /// the text and fires only <c>compositionend</c>, with no further <c>beforeinput</c>, <c>input</c> or <c>compositionupdate</c>).
    /// </summary>
    public bool CompositionConfirm(EditHost h, double time)
    {
        if (!Composing)
        {
            return false;
        }

        string text = Filter(Display.Slice(ReplaceStart, PreeditLength)).ToString();
        int s = ReplaceStart, e = Math.Min(ReplaceEnd, Editor.Length);
        Composing = false;
        PreeditLength = 0;
        if (text.Length > 0)
        {
            Editor.Replace(s, e, text, TextEditor.EditKind.Typing);
        }

        Touch(time);
        RebuildDisplay();
        UpdateView(time);
        h.Sync();
        h.Composition("compositionend", text, time);
        return true;
    }

    /// <summary>The preedit's rectangle (or the caret when it is empty) in document space.</summary>
    public bool TryGetCompositionRect(EditHost h, out double x, out double y, out double width, out double height)
    {
        x = y = width = height = 0;
        TextGeometry g = h.Geometry;
        int s = Composing ? ReplaceStart : ToDisplay(Editor.Focus);
        int e = Composing ? ReplaceStart + PreeditLength : s;
        if (!g.IsValid || !g.TryCaret(s, out x, out y, out height))
        {
            return false;
        }

        if (e > s && g.TryCaret(e, out double x2, out double y2, out _) && y2 == y)
        {
            width = Math.Max(0, x2 - x);
        }

        return true;
    }
}
