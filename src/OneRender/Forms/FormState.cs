using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Selectors;

namespace OneRender.Forms;

/// <summary>
/// What the user changed in a document's form controls, kept beside the document because a parsed document is read-only: the
/// checkedness of checkboxes and radio buttons, range values, which options are selected and which drop-down is open. The page reads
/// it when it styles a control, so a control with an entry shows that state instead of the one its attributes give.
/// </summary>
internal sealed class FormState
{
    private readonly Dictionary<int, bool> _checked = [];
    private readonly Dictionary<int, bool> _indeterminate = [];
    private readonly Dictionary<int, double> _range = [];
    private readonly Dictionary<int, bool> _selected = [];
    private readonly Dictionary<int, TextEditSession> _text = [];
    private readonly Dictionary<int, TemporalEditor> _temporal = [];
    private readonly Dictionary<int, string> _color = [];
    private readonly Dictionary<int, Interaction.HostFile[]> _files = [];
    private int _open = -1;
    private readonly Dictionary<int, Interaction.HtmlMediaElement> _media = [];

    /// <summary>The state of the page's <c>video</c> and <c>audio</c> elements, by node number; the front end reads it for natural sizes and controls.</summary>
    internal bool TryGetMedia(int index, out Interaction.HtmlMediaElement media) => _media.TryGetValue(index, out media!);

    internal bool TryGetMedia(Node element, out Interaction.HtmlMediaElement media) => _media.TryGetValue(element.Index, out media!);

    internal void SetMedia(int index, Interaction.HtmlMediaElement media) => _media[index] = media;

    internal IEnumerable<Interaction.HtmlMediaElement> MediaElements => _media.Values;

    internal int MediaCount => _media.Count;

    /// <summary>What the painter draws over the control being edited, or null.</summary>
    internal TextEditView? ActiveView { get; set; }

    /// <summary>What the painter draws for the editing host being edited, or null.</summary>
    internal HostEditView? HostView { get; set; }

    // The custom highlights the painter draws, or null for none.
    internal Painting.HighlightView? Highlights { get; set; }

    // The misspelled ranges of editable text, kept by the page that checks spelling; null when there are none.
    internal SpellingView? Spelling { get; set; }

    /// <summary>True when some control has checkedness or selection state that the cascade reads.</summary>
    /// <summary>
    /// Answers where an element stands in the top layer (1 for the first one added, 0 when it is not in it). Set by the interactive page, which
    /// is fed the state by the host; the front end reads it while it builds the styled tree.
    /// </summary>
    internal Func<Node, int>? TopLayerOrderOf { get; set; }

    /// <summary>How many elements are in the top layer; the front end asks nothing while it is 0.</summary>
    internal int TopLayerCount { get; set; }

    /// <summary>
    /// Answers whether a modal dialog blocks an element (HTML "blocked by a modal dialog": the document has a modal dialog and the element is
    /// not an inclusive descendant of the topmost one). Set by the interactive page; the front end reads it while it builds the styled tree.
    /// </summary>
    internal Func<Node, bool>? BlockedByModal { get; set; }

    /// <summary>How many modal dialogs the page has; the front end asks nothing while it is 0.</summary>
    internal int ModalCount { get; set; }

    internal bool HasStyleState => _checked.Count + _indeterminate.Count + _selected.Count > 0 || _held.Count > 0 || HasDocumentValue();

    private bool HasDocumentValue()
    {
        foreach (KeyValuePair<int, TextEditSession> kv in _text)
        {
            if (kv.Value.DocumentValue is not null)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Bumped on every change, so a page can tell whether it is up to date.</summary>
    public int Version { get; private set; }

    public bool TryGetChecked(Node element, out bool value) => _checked.TryGetValue(element.Index, out value);

    public void SetChecked(Node element, bool value)
    {
        _checked[element.Index] = value;
        _indeterminate.Remove(element.Index);
        Version++;
    }

    public bool IsIndeterminate(Node element) => _indeterminate.TryGetValue(element.Index, out bool v) && v;

    public void SetIndeterminate(Node element, bool value)
    {
        _indeterminate[element.Index] = value;
        Version++;
    }

    public bool TryGetRangeValue(Node element, out double value) => _range.TryGetValue(element.Index, out value);

    public void SetRangeValue(Node element, double value)
    {
        _range[element.Index] = value;
        Version++;
    }

    /// <summary>The fields of a date or time input the user (or a script) has edited or focused.</summary>
    /// <summary>The editors of the date and time inputs the user or a script has touched, by node index.</summary>
    internal IReadOnlyDictionary<int, TemporalEditor> Temporals => _temporal;

    internal bool TryGetTemporal(Node element, out TemporalEditor editor) => _temporal.TryGetValue(element.Index, out editor!);

    internal void SetTemporal(Node element, TemporalEditor editor)
    {
        _temporal[element.Index] = editor;
        Version++;
    }

    /// <summary>The value of a color input the user (or a script) has chosen, as <c>#rrggbb</c>.</summary>
    internal bool TryGetColor(Node element, out string value) => _color.TryGetValue(element.Index, out value!);

    internal void SetColor(Node element, string value)
    {
        _color[element.Index] = value;
        Version++;
    }

    /// <summary>The files chosen for a file input.</summary>
    internal bool TryGetFiles(Node element, out Interaction.HostFile[] files) => _files.TryGetValue(element.Index, out files!);

    internal void SetFiles(Node element, Interaction.HostFile[] files)
    {
        _files[element.Index] = files;
        Version++;
    }

    /// <summary>The node index of the focused date or time input (its active field is drawn highlighted), or -1.</summary>
    internal int TemporalFocus { get; set; } = -1;

    /// <summary>The open picker popup of a date, color or datalist control, or null.</summary>
    internal PickerState? Picker { get; private set; }

    internal void OpenPicker(PickerState picker)
    {
        Picker = picker;
        Version++;
    }

    internal void ClosePicker()
    {
        if (Picker is not null)
        {
            Picker = null;
            Version++;
        }
    }

    /// <summary>Marks the picker as changed (its highlight, month or cursor moved), so a page knows to build it again.</summary>
    internal void TouchPicker() => Version++;

    /// <summary>The editing session of a text control the user (or a script) has edited or focused.</summary>
    internal bool TryGetText(Node element, out TextEditSession session) => _text.TryGetValue(element.Index, out session!);

    internal void SetText(Node element, TextEditSession session)
    {
        _text[element.Index] = session;
        Version++;
    }

    /// <summary>Forgets what the user changed in one element (its type changed, so the state no longer applies).</summary>
    internal void ClearElement(Node element)
    {
        _checked.Remove(element.Index);
        _indeterminate.Remove(element.Index);
        _range.Remove(element.Index);
        _selected.Remove(element.Index);
        _text.Remove(element.Index);
        _temporal.Remove(element.Index);
        _color.Remove(element.Index);
        _files.Remove(element.Index);
        _held.Remove(element.Index);
        Version++;
    }

    /// <summary>Forgets what the user changed in the elements under <paramref name="root"/> (a form reset).</summary>
    public void ClearUnder(Node root)
    {
        RemoveUnder(_text, root);
        RemoveUnder(_checked, root);
        RemoveUnder(_indeterminate, root);
        RemoveUnder(_range, root);
        RemoveUnder(_selected, root);
        RemoveUnder(_temporal, root);
        RemoveUnder(_color, root);
        RemoveUnder(_files, root);
        RemoveUnder(_held, root);
        if (Picker is not null)
        {
            foreach (Node n in root.Descendants)
            {
                if (n.Index == Picker.Index)
                {
                    Picker = null;
                    break;
                }
            }
        }

        Version++;
    }

    private static void RemoveUnder<T>(Dictionary<int, T> map, Node root)
    {
        if (map.Count == 0)
        {
            return;
        }

        foreach (Node n in root.Descendants)
        {
            map.Remove(n.Index);
        }
    }

    public bool TryGetSelected(Node option, out bool value) => _selected.TryGetValue(option.Index, out value);

    public void SetSelected(Node option, bool value)
    {
        _selected[option.Index] = value;
        Version++;
    }

    // The option follows its attribute again.
    public void ClearSelected(Node option)
    {
        if (_selected.Remove(option.Index))
        {
            Version++;
        }
    }

    // The value the mutable document holds for a range, date, time or color input, as far as the page knows.
    private readonly Dictionary<int, string> _held = [];

    internal string? GetHeld(Node element) => _held.TryGetValue(element.Index, out string? v) ? v : null;

    internal void SetHeld(Node element, string? value)
    {
        if (value is null)
        {
            _held.Remove(element.Index);
        }
        else
        {
            _held[element.Index] = value;
        }
    }

    internal void ClearRangeValue(Node element)
    {
        if (_range.Remove(element.Index))
        {
            Version++;
        }
    }

    internal void ClearColor(Node element)
    {
        if (_color.Remove(element.Index))
        {
            Version++;
        }
    }

    public bool IsOpen(Node select) => _open == select.Index;

    /// <summary>The index of the node of the open drop-down, or -1.</summary>
    public int OpenIndex => _open;

    private int _highlight = -1;

    /// <summary>The option of the open drop-down that is highlighted (by the pointer or the keyboard), or -1.</summary>
    public int HighlightIndex => _highlight;

    public bool IsHighlighted(Node option) => _highlight == option.Index;

    public void SetHighlight(Node option)
    {
        int want = option.IsNull ? -1 : option.Index;
        if (_highlight != want)
        {
            _highlight = want;
            Version++;
        }
    }

    /// <summary>Whether the open drop-down's list opens above its select because it does not fit below.</summary>
    public bool PopupAbove { get; set; }

    public void SetOpen(Node select, bool open)
    {
        int want = open ? select.Index : -1;
        if (_open != want && (open || _open == select.Index))
        {
            PopupAbove = false;
            _open = want;
            _highlight = -1;
            Version++;
        }
    }
    // ------------------------------------------------------------------ a mutable document's snapshots renumber the nodes

    /// <summary>What a removed node's state was, kept until the node is inserted again (the DOM keeps a control's value while it is detached).</summary>
    internal sealed class Parked
    {
        public bool? Checked;
        public bool? Indeterminate;
        public double? Range;
        public bool? Selected;
        public TextEditSession? Text;
        public TemporalEditor? Temporal;
        public string? Color;
        public Interaction.HostFile[]? Files;
        public string? Held;
    }

    private static void Carry<T>(Dictionary<int, T> map, ReadOnlySpan<int> oldToNew, Func<int, ulong> keyOfOld, Dictionary<ulong, Parked> parked, Action<Parked, T> park)
    {
        if (map.Count == 0)
        {
            return;
        }

        var items = new KeyValuePair<int, T>[map.Count];
        ((ICollection<KeyValuePair<int, T>>)map).CopyTo(items, 0);
        map.Clear();
        foreach (KeyValuePair<int, T> kv in items)
        {
            int n = kv.Key >= 0 && kv.Key < oldToNew.Length ? oldToNew[kv.Key] : -1;
            if (n >= 0)
            {
                map[n] = kv.Value;
            }
            else
            {
                ulong key = keyOfOld(kv.Key);
                if (!parked.TryGetValue(key, out Parked? p))
                {
                    parked[key] = p = new Parked();
                }

                park(p, kv.Value);
            }
        }
    }

    /// <summary>Gives every entry its node's new index; the entries of nodes that are not in the new document are parked under the node's identity.</summary>
    internal void Remap(ReadOnlySpan<int> oldToNew, Func<int, ulong> keyOfOld, Dictionary<ulong, Parked> parked)
    {
        Carry(_checked, oldToNew, keyOfOld, parked, static (p, v) => p.Checked = v);
        Carry(_indeterminate, oldToNew, keyOfOld, parked, static (p, v) => p.Indeterminate = v);
        Carry(_range, oldToNew, keyOfOld, parked, static (p, v) => p.Range = v);
        Carry(_selected, oldToNew, keyOfOld, parked, static (p, v) => p.Selected = v);
        Carry(_text, oldToNew, keyOfOld, parked, static (p, v) => p.Text = v);
        Carry(_temporal, oldToNew, keyOfOld, parked, static (p, v) => p.Temporal = v);
        Carry(_color, oldToNew, keyOfOld, parked, static (p, v) => p.Color = v);
        Carry(_files, oldToNew, keyOfOld, parked, static (p, v) => p.Files = v);
        Carry(_held, oldToNew, keyOfOld, parked, static (p, v) => p.Held = v);
        if (Picker is not null)
        {
            int moved = Picker.Index >= 0 && Picker.Index < oldToNew.Length ? oldToNew[Picker.Index] : -1;
            if (moved < 0)
            {
                Picker = null;
            }
            else
            {
                Picker.Index = moved;
            }
        }
        _open = _open >= 0 && _open < oldToNew.Length ? oldToNew[_open] : -1;
        _highlight = _highlight >= 0 && _highlight < oldToNew.Length ? oldToNew[_highlight] : -1;
        RemapMedia(oldToNew);
        Version++;
    }

    // A media element that left the document stops (HTML §4.8.11.5, removing steps: pause); its state does not wait for a return.
    private void RemapMedia(ReadOnlySpan<int> oldToNew)
    {
        if (_media.Count == 0)
        {
            return;
        }

        var items = new List<Interaction.HtmlMediaElement>(_media.Values);
        _media.Clear();
        foreach (Interaction.HtmlMediaElement m in items)
        {
            int n = m.Index >= 0 && m.Index < oldToNew.Length ? oldToNew[m.Index] : -1;
            if (n >= 0)
            {
                m.Index = n;
                _media[n] = m;
            }
            else
            {
                m.Dispose();
            }
        }
    }

    /// <summary>Puts parked state back on a node that was inserted again.</summary>
    internal void Restore(int index, Parked p)
    {
        if (p.Checked is { } c)
        {
            _checked[index] = c;
        }

        if (p.Indeterminate is { } i)
        {
            _indeterminate[index] = i;
        }

        if (p.Range is { } r)
        {
            _range[index] = r;
        }

        if (p.Selected is { } s)
        {
            _selected[index] = s;
        }

        if (p.Text is { } t)
        {
            _text[index] = t;
        }

        if (p.Temporal is { } te)
        {
            _temporal[index] = te;
        }

        if (p.Color is { } co)
        {
            _color[index] = co;
        }

        if (p.Held is { } h)
        {
            _held[index] = h;
        }

        if (p.Files is { } fi)
        {
            _files[index] = fi;
        }

        Version++;
    }

    /// <summary>The nodes that have state: their indices, for restyling the cascade after a renumbering.</summary>
    internal void CollectStyleState(List<FormStateChange> into, Func<int, Node> nodeOf)
    {
        foreach (KeyValuePair<int, bool> kv in _checked)
        {
            into.Add(FormStateChange.Checked(nodeOf(kv.Key), kv.Value));
        }

        foreach (KeyValuePair<int, bool> kv in _indeterminate)
        {
            into.Add(FormStateChange.Indeterminate(nodeOf(kv.Key), kv.Value ? true : null));
        }

        foreach (KeyValuePair<int, bool> kv in _selected)
        {
            into.Add(FormStateChange.Checked(nodeOf(kv.Key), kv.Value));
        }

        foreach (KeyValuePair<int, string> kv in _held)
        {
            into.Add(FormStateChange.InputValue(nodeOf(kv.Key), kv.Value));
        }

        foreach (KeyValuePair<int, TextEditSession> kv in _text)
        {
            if (kv.Value.DocumentValue is { } value)
            {
                into.Add(FormStateChange.InputValue(nodeOf(kv.Key), value));
            }
        }
    }
}
