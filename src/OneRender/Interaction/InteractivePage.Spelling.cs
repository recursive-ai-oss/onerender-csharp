using OneFont;
using OneRender.Forms;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Spelling and grammar checking of editable text (HTML §6.8.8 spellcheck, CSS Pseudo-Elements 4 §3 ::spelling-error). The page cuts the text of a
// text field, a text area or an editing host into paragraphs, asks the host to check the ones whose text changed, keeps the answers as ranges
// and gives the painter the ranges to draw. Nothing is requested, kept or drawn while there is no SpellingHost.
public sealed partial class InteractivePage
{
    // Longest paragraph handed to the host, in UTF-16 units; a longer one is left unchecked.
    private const int MaxSpellParagraph = 20_000;

    // Most misspelled ranges kept for one paragraph.
    private const int MaxSpellMarks = 512;

    private ISpellingHost? _spellHost;
    private readonly List<SpellContainer> _spell = [];
    private long _spellNextId;
    private int _spellMarkCount;

    // A text field or editing host the page keeps spelling marks for, and the paragraphs it had when it was last read.
    private sealed class SpellContainer
    {
        public bool IsHost;
        public MutableNode Host;
        public Node Control;
        public List<SpellPara> Paras = [];
        public string Language = string.Empty;
    }

    private sealed class SpellPara
    {
        public string Text = string.Empty;

        // Where the paragraph starts in the text of its control (a text field's value); unused for editing hosts.
        public int Offset;
        public SpellRange[] Marks = [];
        public long Pending;
        public bool Checked;
        public bool Declined;

        // A word the caret touched when the answer came is left unmarked until the caret leaves it, as a word being typed is.
        public int DeferredStart = -1;
        public int DeferredEnd;

        // True for a paragraph that replaced another when the text changed: its answer is the user's edit in progress.
        public bool Edited;

        // Set when a later diff dropped the paragraph, so an answer that arrives for it is ignored without searching the list.
        public bool Dead;

        // Where the paragraph sits in its container's list.
        public int Index;
    }

    // What one paragraph of an editing host is made of: the text nodes in order and where each starts in the paragraph's text.
    private readonly record struct SpellPiece(MutableNode Node, int Start);

    private sealed class SpellFresh
    {
        public string Text = string.Empty;
        public int Offset;
        public List<SpellPiece>? Pieces;
    }

    /// <summary>
    /// The host that checks spelling for editable text. Null (the default) turns spellchecking off: nothing is requested and no squiggle is drawn.
    /// Setting it checks the field or editing host that has focus right away; others are checked when they get focus. Set it on the page's thread.
    /// </summary>
    public ISpellingHost? SpellingHost
    {
        get => _spellHost;
        set
        {
            if (ReferenceEquals(_spellHost, value))
            {
                return;
            }

            _spellHost = value;
            _spell.Clear();
            RefreshSpellingView();
            if (value is not null)
            {
                SpellFocusChanged();
            }
        }
    }

    /// <summary>Forgets every mark and checks the editable text again. Call it after the user adds or ignores a word, or the dictionary or language changed. On the page's thread.</summary>
    public void InvalidateSpelling()
    {
        foreach (SpellContainer c in _spell)
        {
            foreach (SpellPara p in c.Paras)
            {
                p.Pending = 0;
                p.Checked = false;
                p.Declined = false;
                p.DeferredStart = -1;
            }

            SpellRequestPending(c);
        }

        RefreshSpellingView();
    }

    // ------------------------------------------------------------------ which text is checked

    // HTML §6.8.8: the spellcheck attribute of the element or its nearest ancestor that has a valid one: "true" or the empty string is true,
    // "false" is false; null when none says.
    private static bool? ExplicitSpellcheck(Node element)
    {
        int guard = 0;
        for (Node e = element; !e.IsNull && e.IsElement && guard++ < 100_000; e = e.Parent)
        {
            if (ParseSpellcheck(e.GetAttribute("spellcheck")) is { } v)
            {
                return v;
            }
        }

        return null;
    }

    private static bool? ExplicitSpellcheck(MutableNode element)
    {
        int guard = 0;
        for (MutableNode e = element; !e.IsNull && e.Kind == NodeKind.Element && guard++ < 100_000; e = e.Parent)
        {
            if (ParseSpellcheck(e.GetAttribute("spellcheck")) is { } v)
            {
                return v;
            }
        }

        return null;
    }

    private static bool? ParseSpellcheck(string? value)
    {
        if (value is null)
        {
            return null;
        }

        string t = value.Trim();
        if (t.Length == 0 || t.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return t.Equals("false", StringComparison.OrdinalIgnoreCase) ? false : null;
    }

    private static bool SpellEnabledControl(Node control)
    {
        if (!IsEditableText(control))
        {
            return false;
        }

        ControlKind kind = HtmlFrontEnd.Classify(control);
        if (kind == ControlKind.Password || IsDisabledControl(control))
        {
            return false;
        }

        if (ExplicitSpellcheck(control) is { } explicitValue)
        {
            return explicitValue;
        }

        if (FocusRules.HasAttribute(control, "readonly"))
        {
            return false;
        }

        if (kind == ControlKind.TextArea)
        {
            return true;
        }

        // A single-line field the user types prose into: no type, text and search. The other types hold addresses, numbers and codes.
        string? type = DocumentSnapshots.Attr(control, "type");
        return string.IsNullOrEmpty(type) || type.Equals("text", StringComparison.OrdinalIgnoreCase) || type.Equals("search", StringComparison.OrdinalIgnoreCase);
    }

    private static bool SpellEnabledHost(MutableNode host) => ExplicitSpellcheck(host) ?? true;

    // ------------------------------------------------------------------ paragraphs

    private static void AddFreshControlParagraphs(string value, List<SpellFresh> into)
    {
        int start = 0;
        while (true)
        {
            int nl = value.IndexOf('\n', start);
            int end = nl < 0 ? value.Length : nl;
            into.Add(new SpellFresh { Text = value.Substring(start, end - start), Offset = start });
            if (nl < 0)
            {
                break;
            }

            start = nl + 1;
        }
    }

    // The paragraphs of an editing host: the text of each block, with a line break, an atomic element (an image, a control) or an element that
    // opts out with spellcheck="false" ending one.
    private void EnumerateHostParagraphs(MutableNode host, List<SpellFresh> into)
    {
        var sb = new System.Text.StringBuilder();
        List<SpellPiece> pieces = [];
        void Flush()
        {
            if (sb.Length > 0)
            {
                into.Add(new SpellFresh { Text = sb.ToString(), Pieces = pieces });
                pieces = [];
                sb.Clear();
            }
        }

        MutableNode node = host.FirstChild;
        int guard = 0;
        while (!node.IsNull && guard++ < 2_000_000)
        {
            bool descend = false;
            if (node.Kind == NodeKind.Text)
            {
                pieces.Add(new SpellPiece(node, sb.Length));
                sb.Append(node.Data);
            }
            else if (node.Kind == NodeKind.Element)
            {
                if (SpellSkipsElement(node))
                {
                    Flush();
                }
                else
                {
                    if (IsBlockMutable(node))
                    {
                        Flush();
                    }

                    descend = true;
                }
            }

            if (descend && !node.FirstChild.IsNull)
            {
                node = node.FirstChild;
                continue;
            }

            while (!node.IsNull)
            {
                if (!node.NextSibling.IsNull)
                {
                    node = node.NextSibling;
                    break;
                }

                node = node.Parent;
                if (node.IsNull || node.Equals(host))
                {
                    node = default;
                    break;
                }

                if (IsBlockMutable(node))
                {
                    Flush();
                }
            }
        }

        Flush();
    }

    private static bool SpellSkipsElement(MutableNode e)
    {
        switch (e.LocalName)
        {
            case "br":
            case "img":
            case "input":
            case "textarea":
            case "select":
            case "button":
            case "hr":
            case "svg":
            case "canvas":
            case "video":
            case "audio":
            case "iframe":
            case "object":
            case "embed":
            case "script":
            case "style":
                return true;
        }

        if (string.Equals(e.GetAttribute("contenteditable"), "false", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return ParseSpellcheck(e.GetAttribute("spellcheck")) == false;
    }

    // UAX #29 word segments of the text that hold a letter and no digit: the words a spell checker is asked about. Han, kana and bopomofo
    // letters do not count: those scripts are written without spaces and UAX #29 cuts them at every character, so no segment is a word a
    // dictionary can judge (Chrome marks none of them either).
    private static List<SpellWord> SpellWordsOf(string text)
    {
        var words = new List<SpellWord>();
        int[] bounds = TextSegmentation.GetWordBoundaries(text);
        for (int i = 0; i + 1 < bounds.Length; i++)
        {
            int a = bounds[i], b = bounds[i + 1];
            bool letter = false, digit = false;
            for (int k = a; k < b; k++)
            {
                int cp = text[k];
                if (char.IsHighSurrogate(text[k]) && k + 1 < b && char.IsLowSurrogate(text[k + 1]))
                {
                    cp = char.ConvertToUtf32(text[k], text[k + 1]);
                    k++;
                }

                letter |= (cp > 0xFFFF || char.IsLetter((char)cp)) && !IsUnsegmentedScript(cp);
                digit |= cp <= 0xFFFF && char.IsDigit((char)cp);
            }

            if (letter && !digit)
            {
                words.Add(new SpellWord(a, b - a));
            }
        }

        return words;
    }

    private static bool IsUnsegmentedScript(int cp) =>
        cp is >= 0x3400 and <= 0x4DBF or >= 0x4E00 and <= 0x9FFF or >= 0xF900 and <= 0xFAFF
            or >= 0x3040 and <= 0x30FF or >= 0x31F0 and <= 0x31FF or >= 0x3100 and <= 0x312F or >= 0x31A0 and <= 0x31BF
            or >= 0xFF66 and <= 0xFF9F or >= 0x20000 and <= 0x3FFFF;

    // ------------------------------------------------------------------ keeping the marks in step with the text

    private SpellContainer? SpellContainerOf(Node control)
    {
        foreach (SpellContainer c in _spell)
        {
            if (!c.IsHost && c.Control.Equals(control))
            {
                return c;
            }
        }

        return null;
    }

    private SpellContainer? SpellContainerOf(MutableNode host)
    {
        foreach (SpellContainer c in _spell)
        {
            if (c.IsHost && c.Host.Equals(host))
            {
                return c;
            }
        }

        return null;
    }

    // Reads the text of a field and checks the paragraphs that changed. A field that is not the focused one is only read when it already has marks.
    private void SpellSyncControl(Node control, bool create)
    {
        if (_spellHost is null || control.IsNull)
        {
            return;
        }

        SpellContainer? c = SpellContainerOf(control);
        if (c is null && !create)
        {
            return;
        }

        if (!SpellEnabledControl(control))
        {
            if (c is not null)
            {
                _spell.Remove(c);
                RefreshSpellingView();
            }

            return;
        }

        TextEditSession? session = SessionFor(control, create: false);
        if (session is { Composing: true })
        {
            return;
        }

        if (c is null)
        {
            c = new SpellContainer { Control = control };
            _spell.Add(c);
        }

        c.Language = SpellLanguageOf(_page.Styled.FindBySource(control.Index));
        var fresh = new List<SpellFresh>();
        AddFreshControlParagraphs(GetValue(control), fresh);
        SpellDiff(c, fresh);
        RefreshSpellingView();
    }

    // HTML 3.2.6.2: the nearest ancestor's lang, then the document's (set on the root when the styled tree is built). The styled tree is
    // indexed by styled index, which differs from the source node index as soon as a node without a box precedes the field.
    private string SpellLanguageOf(StyledNode s)
    {
        return s.IsNull ? string.Empty : _page.Styled.LanguageOf(s.Index);
    }

    private void SpellSyncHost(MutableNode host, bool create)
    {
        if (_spellHost is null || _mutable is null || host.IsNull)
        {
            return;
        }

        SpellContainer? c = SpellContainerOf(host);
        if (c is null && !create)
        {
            return;
        }

        if (!SpellEnabledHost(host))
        {
            if (c is not null)
            {
                _spell.Remove(c);
                RefreshSpellingView();
            }

            return;
        }

        if (c is null)
        {
            c = new SpellContainer { IsHost = true, Host = host };
            _spell.Add(c);
        }

        c.Language = SpellLanguageOf(StyledOfMutable(host));
        var fresh = new List<SpellFresh>();
        EnumerateHostParagraphs(host, fresh);
        SpellDiff(c, fresh);
        RefreshSpellingView();
    }

    // Matches the new paragraphs to the old ones: the unchanged paragraphs at the start and the end keep their answers, a paragraph of the same
    // text elsewhere keeps its answer too, and an edited paragraph keeps the marks that lie outside the edit until its new answer arrives.
    private void SpellDiff(SpellContainer c, List<SpellFresh> fresh)
    {
        List<SpellPara> old = c.Paras;
        int pre = 0;
        while (pre < old.Count && pre < fresh.Count && string.Equals(old[pre].Text, fresh[pre].Text, StringComparison.Ordinal))
        {
            pre++;
        }

        int suf = 0;
        while (suf < old.Count - pre && suf < fresh.Count - pre
            && string.Equals(old[old.Count - 1 - suf].Text, fresh[fresh.Count - 1 - suf].Text, StringComparison.Ordinal))
        {
            suf++;
        }

        int oldMid = old.Count - pre - suf, newMid = fresh.Count - pre - suf;
        var result = new List<SpellPara>(fresh.Count);
        for (int i = 0; i < pre; i++)
        {
            result.Add(old[i]);
        }

        var spare = new Dictionary<string, Queue<SpellPara>>(StringComparer.Ordinal);
        for (int i = 0; i < oldMid; i++)
        {
            SpellPara o = old[pre + i];
            if (!spare.TryGetValue(o.Text, out Queue<SpellPara>? q))
            {
                spare[o.Text] = q = new Queue<SpellPara>();
            }

            q.Enqueue(o);
        }

        for (int i = 0; i < newMid; i++)
        {
            SpellFresh f = fresh[pre + i];
            if (spare.TryGetValue(f.Text, out Queue<SpellPara>? q) && q.Count > 0)
            {
                result.Add(q.Dequeue());
                continue;
            }

            var p = new SpellPara { Text = f.Text, Edited = old.Count > 0 };
            if (oldMid == newMid)
            {
                p.Marks = CarryMarks(old[pre + i], f.Text);
            }

            result.Add(p);
        }

        for (int i = old.Count - suf; i < old.Count; i++)
        {
            result.Add(old[i]);
        }

        foreach (SpellPara o in old)
        {
            o.Dead = true;
        }

        for (int i = 0; i < result.Count; i++)
        {
            result[i].Dead = false;
            result[i].Index = i;
            result[i].Offset = fresh[i].Offset;
        }

        c.Paras = result;
        SpellRequestPending(c);
    }

    // The marks of an edited paragraph that lie wholly before the first changed unit or wholly after the last, moved by the change in length.
    private static SpellRange[] CarryMarks(SpellPara before, string text)
    {
        if (before.Marks.Length == 0)
        {
            return [];
        }

        string a = before.Text;
        int pre = 0;
        while (pre < a.Length && pre < text.Length && a[pre] == text[pre])
        {
            pre++;
        }

        int suf = 0;
        while (suf < a.Length - pre && suf < text.Length - pre && a[a.Length - 1 - suf] == text[text.Length - 1 - suf])
        {
            suf++;
        }

        int delta = text.Length - a.Length;
        var kept = new List<SpellRange>(before.Marks.Length);
        foreach (SpellRange m in before.Marks)
        {
            int end = m.Start + m.Length;
            if (end <= pre)
            {
                kept.Add(m);
            }
            else if (m.Start >= a.Length - suf)
            {
                kept.Add(new SpellRange(m.Start + delta, m.Length));
            }
        }

        return [.. kept];
    }

    private void SpellRequestPending(SpellContainer c)
    {
        ISpellingHost? host = _spellHost;
        if (host is null)
        {
            return;
        }

        Node element = c.IsHost ? SnapNode(c.Host) : c.Control;
        // The list can change while the host answers inside the call, so walk a copy.
        foreach (SpellPara p in c.Paras.ToArray())
        {
            if (p.Checked || p.Pending != 0 || p.Declined)
            {
                continue;
            }

            if (p.Text.Length > MaxSpellParagraph)
            {
                p.Declined = true;
                continue;
            }

            List<SpellWord> words = SpellWordsOf(p.Text);
            if (words.Count == 0)
            {
                p.Checked = true;
                p.Marks = [];
                continue;
            }

            long id = ++_spellNextId;
            p.Pending = id;
            bool taken;
            try
            {
                taken = host.RequestCheck(new SpellCheckRequest(id, p.Text, c.Language, words, element, c, p));
            }
            catch
            {
                p.Pending = 0;
                p.Declined = true;
                throw;
            }

            if (!taken && p.Pending == id)
            {
                p.Pending = 0;
                p.Declined = true;
            }
        }
    }

    // A mark belongs on a word the request listed: text the page left out (digits, unsegmented scripts) is not the host's to mark, so a
    // range is cut down to the parts of it that lie on listed words.
    private static void AddOnWords(List<SpellRange> into, IReadOnlyList<SpellWord> words, SpellRange r)
    {
        long end = (long)r.Start + r.Length;
        foreach (SpellWord w in words)
        {
            int from = Math.Max(r.Start, w.Start);
            long to = Math.Min(end, (long)w.Start + w.Length);
            if (to > from)
            {
                into.Add(new SpellRange(from, (int)(to - from)));
            }
        }
    }

    /// <summary>
    /// Gives the page the host's answer to a <see cref="ISpellingHost.RequestCheck"/>. Call it on the page's thread, once per request. Ranges that are
    /// empty or leave the text are dropped, and so is a range the caret touches while the user is typing in it (that word is checked when the
    /// caret leaves it). An answer for a paragraph that changed since the request is ignored: the page asked again.
    /// </summary>
    /// <param name="request">The request being answered.</param>
    /// <param name="misspelled">The misspelled ranges of <see cref="SpellCheckRequest.Text"/>, in any order; empty when all is spelled right.</param>
    /// <returns><see cref="InputOutcome.EditChanged"/> when the marks changed, so the host paints again.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The request was not made by this page.</exception>
    public InputOutcome CompleteSpellCheck(SpellCheckRequest request, IReadOnlyList<SpellRange> misspelled)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(misspelled);
        if (request.Owner is not SpellContainer c || request.Paragraph is not SpellPara p)
        {
            throw new ArgumentException("The request was not made by this page.", nameof(request));
        }

        if (p.Dead || p.Pending != request.Id || !_spell.Contains(c))
        {
            return InputOutcome.None;
        }

        p.Pending = 0;
        p.Checked = true;
        var list = new List<SpellRange>(Math.Min(misspelled.Count, MaxSpellMarks));
        foreach (SpellRange r in misspelled)
        {
            long end = (long)r.Start + r.Length;
            if (r.Start >= 0 && r.Length > 0 && end <= p.Text.Length)
            {
                AddOnWords(list, request.Words, r);
            }
        }

        list.Sort((x, y) => x.Start.CompareTo(y.Start));
        var marks = new List<SpellRange>(list.Count);
        // Only an answer for text the user is editing can touch the caret; reading the caret of an editing host costs a pass over the host.
        int caret = p.Edited && list.Count > 0 ? SpellCaretIn(c, p) : -1;
        int deferredBefore = p.DeferredStart;
        p.DeferredStart = -1;
        foreach (SpellRange r in list)
        {
            if (marks.Count >= MaxSpellMarks)
            {
                break;
            }

            if (marks.Count > 0 && r.Start < marks[^1].Start + marks[^1].Length)
            {
                continue;
            }

            if (p.Edited && caret >= r.Start && caret <= r.Start + r.Length && caret >= 0)
            {
                p.DeferredStart = r.Start;
                p.DeferredEnd = r.Start + r.Length;
                continue;
            }

            marks.Add(r);
        }

        // An answer that leaves the marks as they were changes nothing on screen. A host that repaints on every answer would otherwise paint a
        // whole long text once per paragraph.
        if (p.Marks.AsSpan().SequenceEqual(marks.ToArray()) && deferredBefore == p.DeferredStart)
        {
            return InputOutcome.None;
        }

        p.Marks = [.. marks];

        // The view the painter reads is rebuilt once, when the page is painted or read, not once per answer.
        _spellViewStale = true;
        _visualEvents++;
        return InputOutcome.EditChanged;
    }

    // The caret's offset in the paragraph's text when the container is being edited and the selection is a caret; -1 otherwise.
    private int SpellCaretIn(SpellContainer c, SpellPara p)
    {
        if (!c.IsHost)
        {
            TextEditSession? s = Active();
            if (s is null || !_editElement.Equals(c.Control) || s.Editor.Start != s.Editor.End || s.Composing)
            {
                return -1;
            }

            int at = s.Editor.Start - p.Offset;
            return at >= 0 && at <= p.Text.Length ? at : -1;
        }

        if (_snap is null || _selAnchor.IsNull || !_selAnchor.Equals(_selFocus) || _selAnchorOffset != _selFocusOffset || _selFocus.Kind != NodeKind.Text)
        {
            return -1;
        }

        MutableNode caretNode = _snap.ToMutable(_selFocus);
        var fresh = new List<SpellFresh>();
        EnumerateHostParagraphs(c.Host, fresh);
        int index = p.Dead ? -1 : p.Index;
        if (index < 0 || index >= fresh.Count || fresh[index].Pieces is not { } pieces)
        {
            return -1;
        }

        foreach (SpellPiece piece in pieces)
        {
            if (piece.Node.Equals(caretNode))
            {
                return piece.Start + _selFocusOffset;
            }
        }

        return -1;
    }

    // Called when the caret may have moved: a word left unmarked because the caret was in it is checked once the caret is out of it.
    private void SpellCaretMoved()
    {
        if (_spellHost is null)
        {
            return;
        }

        foreach (SpellContainer c in _spell)
        {
            bool any = false;
            foreach (SpellPara p in c.Paras)
            {
                if (p.DeferredStart < 0)
                {
                    continue;
                }

                int caret = SpellCaretIn(c, p);
                if (caret < p.DeferredStart || caret > p.DeferredEnd)
                {
                    p.DeferredStart = -1;
                    p.Checked = false;
                    p.Pending = 0;
                    any = true;
                }
            }

            if (any)
            {
                SpellRequestPending(c);
            }
        }
    }

    // ------------------------------------------------------------------ hooks from the editing code

    // A field gained focus, or an editing host now holds the selection: read its text if the page has not yet, and check what is unchecked.
    private void SpellFocusChanged()
    {
        if (_spellHost is null)
        {
            return;
        }

        if (Active() is not null)
        {
            SpellSyncControl(_editElement, create: true);
        }
        else if (_mutable is not null && _snap is not null && !_selAnchor.IsNull)
        {
            Node host = HostOf(_selFocus);
            if (!host.IsNull && HostAcceptsKeys(host))
            {
                MutableNode hm = _snap.ToMutable(host);
                if (SpellContainerOf(hm) is null)
                {
                    SpellSyncHost(hm, create: true);
                }
            }
        }

        SpellCaretMoved();
        RefreshSpellingView();
    }

    // After a mutation flush: the hosts the page keeps marks for are read again, so typing, deleting, pasting and scripts keep the marks in step.
    private void SpellAfterFlush()
    {
        if (_spellHost is null || _spell.Count == 0)
        {
            return;
        }

        foreach (SpellContainer c in _spell.ToArray())
        {
            if (c.IsHost)
            {
                if (!c.Host.IsNull && ReferenceEquals(c.Host.Document, _mutable) && c.Host.IsConnected)
                {
                    SpellSyncHost(c.Host, create: false);
                }
                else
                {
                    _spell.Remove(c);
                }
            }
            else if (c.Control.IsNull)
            {
                _spell.Remove(c);
            }
        }

        SpellFocusChanged();
    }

    private void SpellRemapControls(Func<Node, Node> remap)
    {
        for (int i = _spell.Count - 1; i >= 0; i--)
        {
            SpellContainer c = _spell[i];
            if (c.IsHost)
            {
                continue;
            }

            c.Control = remap(c.Control);
            if (c.Control.IsNull)
            {
                _spell.RemoveAt(i);
            }
        }
    }

    // ------------------------------------------------------------------ the view the painter draws

    private int _spellViewGeneration = -1;
    private bool _spellViewStale;

    /// <summary>How many times the view of misspelled ranges was built (for tests: an answer must not build it).</summary>
    internal int SpellViewBuilds { get; private set; }

    private void RefreshSpellingView()
    {
        SpellViewBuilds++;
        _spellViewGeneration = _generation;
        _spellViewStale = false;
        _spellMarkCount = 0;
        foreach (SpellContainer c in _spell)
        {
            foreach (SpellPara p in c.Paras)
            {
                _spellMarkCount += p.Marks.Length;
            }
        }

        SpellingView? view = null;
        if (_spellHost is not null && _spellMarkCount > 0)
        {
            view = BuildSpellingView();
        }

        // The highlights of find in page ride on the same view.
        AddFindEntries(ref view);
        _page.Form.Spelling = view is null || view.Count == 0 ? null : view;
        _visualEvents++;
    }

    private SpellingView BuildSpellingView()
    {
        var view = new SpellingView();
        foreach (SpellContainer c in _spell)
        {
            SpellingStyle? style = null;
            bool styled = false;
            SpellingStyle? StyleOf()
            {
                if (!styled)
                {
                    styled = true;
                    Node el = c.IsHost ? SnapNode(c.Host) : c.Control;
                    style = el.IsNull ? null : ReadSpellingStyle(el);
                }

                return style;
            }

            if (c.IsHost)
            {
                AddHostSpellingEntries(c, view, StyleOf);
                continue;
            }

            if (c.Control.IsNull || SessionFor(c.Control, create: false) is { Composing: true })
            {
                continue;
            }

            foreach (SpellPara p in c.Paras)
            {
                foreach (SpellRange m in p.Marks)
                {
                    view.Add(c.Control.Index, true, p.Offset + m.Start, p.Offset + m.Start + m.Length, StyleOf());
                }
            }
        }

        return view;
    }

    private void AddHostSpellingEntries(SpellContainer c, SpellingView view, Func<SpellingStyle?> style)
    {
        if (_snap is null || c.Host.IsNull)
        {
            return;
        }

        bool any = false;
        foreach (SpellPara p in c.Paras)
        {
            any |= p.Marks.Length > 0;
        }

        if (!any)
        {
            return;
        }

        var fresh = new List<SpellFresh>();
        EnumerateHostParagraphs(c.Host, fresh);
        for (int i = 0; i < c.Paras.Count && i < fresh.Count; i++)
        {
            SpellPara p = c.Paras[i];
            if (p.Marks.Length == 0 || fresh[i].Pieces is not { } pieces || !string.Equals(p.Text, fresh[i].Text, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (SpellRange m in p.Marks)
            {
                int ms = m.Start, me = m.Start + m.Length;
                foreach (SpellPiece piece in pieces)
                {
                    int len = piece.Node.Data.Length;
                    int a = Math.Max(ms, piece.Start), b = Math.Min(me, piece.Start + len);
                    if (b > a && _snap.Contains(piece.Node))
                    {
                        view.Add(SnapNode(piece.Node).Index, false, a - piece.Start, b - piece.Start, style());
                    }
                }
            }
        }
    }

    // CSS Pseudo-Elements 4 §3: the author's ::spelling-error rule, when there is one. Null means the user agent's own look (a red wave).
    private SpellingStyle? ReadSpellingStyle(Node element)
    {
        Node inSnapshot = InSnapshot(element);
        ComputedStyle? s = _live is not null ? _live.GetPseudoStyle(inSnapshot, PseudoElementKind.SpellingError) : _view.GetPseudoStyle(inSnapshot, PseudoElementKind.SpellingError);
        if (s is null)
        {
            return null;
        }

        var style = new SpellingStyle();
        if (s.GetValue("background-color") is { IsInitial: false })
        {
            (double r, double g, double b, double a) = s.BackgroundColor.Resolve(s.Color).ToSrgb();
            if (a > 0)
            {
                style.Background = new PaintColor((float)r, (float)g, (float)b, (float)a);
            }
        }

        if (s.GetValue("text-decoration-line") is { IsInitial: false } line)
        {
            string t = line.Text;
            TextDecorationLines lines = TextDecorationLines.None;
            if (t.Contains("underline", StringComparison.OrdinalIgnoreCase))
            {
                lines |= TextDecorationLines.Underline;
            }

            if (t.Contains("overline", StringComparison.OrdinalIgnoreCase))
            {
                lines |= TextDecorationLines.Overline;
            }

            if (t.Contains("line-through", StringComparison.OrdinalIgnoreCase))
            {
                lines |= TextDecorationLines.LineThrough;
            }

            style.Lines = lines;
            style.Custom = true;
        }

        if (style.Custom)
        {
            string kind = s.GetValue("text-decoration-style") is { IsInitial: false } ds ? ds.Text.Trim().ToLowerInvariant() : "solid";
            style.LineStyle = kind switch
            {
                "wavy" => TextDecorationStyleKind.Wavy,
                "dotted" => TextDecorationStyleKind.Dotted,
                "dashed" => TextDecorationStyleKind.Dashed,
                "double" => TextDecorationStyleKind.DoubleLine,
                _ => TextDecorationStyleKind.Solid,
            };
            CssColor color = s.Color;
            if (s.GetValue("text-decoration-color") is { IsInitial: false } dc && CssColor.TryParse(dc.Text, out CssColor parsed) && !parsed.IsCurrentColor)
            {
                color = parsed;
            }

            (double cr, double cg, double cb, double ca) = color.ToSrgb();
            style.LineColor = new PaintColor((float)cr, (float)cg, (float)cb, (float)ca);
        }

        // Color and text-shadow are inherited, so a value counts as the rule's own only when it differs from the element's.
        ComputedStyle own = _live is not null ? _live.GetStyle(inSnapshot) : _view.GetStyle(inSnapshot);
        if (!s.Color.Equals(own.Color))
        {
            (double r, double g, double b, double a) = s.Color.ToSrgb();
            style.Color = new PaintColor((float)r, (float)g, (float)b, (float)a);
        }

        if (s.GetValue("text-shadow") is { IsInitial: false } sh && sh.Text != own.GetValue("text-shadow")?.Text)
        {
            style.Shadows = ParseHighlightShadows(sh.Text, s.Color);
        }

        if (s.GetValue("text-decoration-thickness") is { IsInitial: false } th)
        {
            string tt = th.Text.Trim();
            if (tt.EndsWith("px", StringComparison.Ordinal) && double.TryParse(tt.AsSpan(0, tt.Length - 2), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double px) && px > 0)
            {
                style.Thickness = px;
            }
        }

        return style.Background is null && !style.Custom && style.Color is null && style.Shadows.Length == 0 ? null : style;
    }

    // The computed text-shadow of a highlight pseudo-element: comma-separated "<color> <x> <y> <blur>" in px, the color either side of the lengths.
    private static SpellingShadow[] ParseHighlightShadows(string text, CssColor current)
    {
        var list = new List<SpellingShadow>();
        int depth = 0, from = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            char c = i < text.Length ? text[i] : ',';
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                if (TryParseOneShadow(text.AsSpan(from, i - from).Trim(), current, out SpellingShadow one))
                {
                    list.Add(one);
                }

                from = i + 1;
            }
        }

        return [.. list];
    }

    private static bool TryParseOneShadow(ReadOnlySpan<char> seg, CssColor current, out SpellingShadow shadow)
    {
        shadow = default;
        Span<double> nums = stackalloc double[3];
        int n = 0;
        CssColor color = current;
        int i = 0;
        while (i < seg.Length)
        {
            while (i < seg.Length && seg[i] == ' ')
            {
                i++;
            }

            int j = i, depth = 0;
            while (j < seg.Length && (depth > 0 || seg[j] != ' '))
            {
                depth += seg[j] == '(' ? 1 : seg[j] == ')' ? -1 : 0;
                j++;
            }

            ReadOnlySpan<char> tok = seg[i..j];
            i = j;
            if (tok.IsEmpty)
            {
                continue;
            }

            ReadOnlySpan<char> numText = tok.EndsWith("px", StringComparison.Ordinal) ? tok[..^2] : tok;
            if (n < 3 && (char.IsDigit(tok[0]) || tok[0] is '-' or '.' or '+') && double.TryParse(numText, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
            {
                nums[n++] = v;
            }
            else if (CssColor.TryParse(tok.ToString(), out CssColor parsed))
            {
                color = parsed.IsCurrentColor ? current : parsed;
            }
        }

        if (n < 2)
        {
            return false;
        }

        (double r, double g, double b, double a) = color.ToSrgb();
        shadow = new SpellingShadow(nums[0], nums[1], n > 2 ? Math.Max(0, nums[2]) : 0, new PaintColor((float)r, (float)g, (float)b, (float)a));
        return true;
    }

    // ------------------------------------------------------------------ suggestions and replacement

    /// <summary>
    /// Finds the marked word under a point, for a context menu. Call it with the <c>contextmenu</c> event's <c>clientX</c> and <c>clientY</c>.
    /// </summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <param name="misspelling">The word, or null.</param>
    /// <returns>True when a word the page marked as misspelled is under the point.</returns>
    public bool TryGetMisspellingAt(double x, double y, out Misspelling? misspelling)
    {
        misspelling = null;
        if (_spellHost is null || _spellMarkCount == 0)
        {
            return false;
        }

        FlushPending();
        foreach (SpellContainer c in _spell)
        {
            List<SpellFresh>? fresh = null;
            if (c.IsHost)
            {
                fresh = [];
                EnumerateHostParagraphs(c.Host, fresh);
            }

            for (int i = 0; i < c.Paras.Count; i++)
            {
                SpellPara p = c.Paras[i];
                foreach (SpellRange m in p.Marks)
                {
                    Rect[] rects = SpellRects(c, p, i, fresh, m);
                    foreach (Rect r in rects)
                    {
                        if (x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height)
                        {
                            Node el = c.IsHost ? SnapNode(c.Host) : c.Control;
                            misspelling = new Misspelling(p.Text.Substring(m.Start, m.Length), c.Language, el, rects[0], c, p, m.Start, m.Length);
                            return true;
                        }
                    }
                }
            }
        }

        return false;
    }

    private Rect[] SpellRects(SpellContainer c, SpellPara p, int index, List<SpellFresh>? fresh, SpellRange m)
    {
        if (!c.IsHost)
        {
            return SpellControlRects(c, p.Offset + m.Start, p.Offset + m.Start + m.Length);
        }

        if (fresh is null || index >= fresh.Count || fresh[index].Pieces is not { } pieces || !string.Equals(fresh[index].Text, p.Text, StringComparison.Ordinal))
        {
            return [];
        }

        MutableNode sn = default, en = default;
        int so = 0, eo = 0;
        int ms = m.Start, me = m.Start + m.Length;
        foreach (SpellPiece piece in pieces)
        {
            int len = piece.Node.Data.Length;
            if (sn.IsNull && ms >= piece.Start && ms < piece.Start + len)
            {
                sn = piece.Node;
                so = ms - piece.Start;
            }

            if (me > piece.Start && me <= piece.Start + len)
            {
                en = piece.Node;
                eo = me - piece.Start;
            }
        }

        if (sn.IsNull || en.IsNull || !_snap!.Contains(sn) || !_snap.Contains(en))
        {
            return [];
        }

        var buf = new Rect[16];
        int n = Layout.GetRangeClientRects(SnapNode(sn), so, SnapNode(en), eo, buf);
        return n == 0 ? [] : buf.AsSpan(0, n).ToArray();
    }

    private Rect[] SpellControlRects(SpellContainer c, int from, int to)
    {
        StyledNode control = _page.Styled.FindBySource(c.Control.Index);
        if (control.IsNull)
        {
            return [];
        }

        Box box = _page.Boxes.PrincipalBox(control);
        Fragment frag = _page.Fragments.FragmentOf(box);
        StyledNode text = TextControls.ValueNode(control);
        if (frag.IsNull || text.IsNull)
        {
            return [];
        }

        ref readonly ComputedValues cv = ref box.Values;
        bool multiline = HtmlFrontEnd.Classify(c.Control) == ControlKind.TextArea;
        double lh = FormMetrics.LineSpacing(_page.Options.Fonts, in cv, withGap: false);
        var g = new TextGeometry(_page.Fragments, control, text, lh, multiline);
        if (!g.TryCaret(from, out double x0, out double y, out double h) || !g.TryCaret(to, out double x1, out double y1, out _))
        {
            return [];
        }

        double sx = 0, sy = 0;
        if (multiline)
        {
            (sx, sy) = _page.Scroll.GetOffset(_page.Fragments, box);
        }
        else if (SessionFor(c.Control, create: false) is { } s)
        {
            sx = s.View.ScrollX;
        }

        // A word that wraps ends on a later line: the rectangle then covers its first line, from its start to the right edge of the text.
        double w = Math.Abs(y1 - y) < 0.5 ? Math.Max(1, x1 - x0) : 1;
        return [_hits.ToViewport(frag, new Rect(x0 - sx, y - sy, w, h))];
    }

    /// <summary>
    /// Asks the spelling host for suggestions for a misspelled word. <paramref name="done"/> is called on the page's thread with the list, empty when
    /// the host has none, either before this method returns or later.
    /// </summary>
    /// <param name="misspelling">A word from <see cref="TryGetMisspellingAt"/>.</param>
    /// <param name="done">Receives the suggestions.</param>
    /// <returns>False when there is no host or it declined; <paramref name="done"/> is not called then.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public bool RequestSuggestions(Misspelling misspelling, Action<IReadOnlyList<string>> done)
    {
        ArgumentNullException.ThrowIfNull(misspelling);
        ArgumentNullException.ThrowIfNull(done);
        return _spellHost is not null && _spellHost.RequestSuggestions(new SpellSuggestionRequest(misspelling.Word, misspelling.Language, done));
    }

    /// <summary>
    /// Replaces a misspelled word through the editing path: <c>beforeinput</c> and <c>input</c> with <c>inputType</c> <c>insertReplacementText</c> and the
    /// replacement as <c>data</c>, one undo step. Nothing happens when the text at that place is no longer the word.
    /// </summary>
    /// <param name="misspelling">A word from <see cref="TryGetMisspellingAt"/>.</param>
    /// <param name="replacement">The text to put in its place.</param>
    /// <param name="time">The host's time in milliseconds.</param>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>What changed on the page.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public InputOutcome ReplaceMisspelling(Misspelling misspelling, string replacement, double time = 0, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(misspelling);
        ArgumentNullException.ThrowIfNull(replacement);
        if (misspelling.Owner is not SpellContainer c || misspelling.Paragraph is not SpellPara p || !_spell.Contains(c) || c.Paras.IndexOf(p) < 0)
        {
            return InputOutcome.None;
        }

        if (!c.IsHost)
        {
            return ReplaceInControl(c, p, misspelling, replacement, time, cancellationToken);
        }

        FlushPending();
        var fresh = new List<SpellFresh>();
        EnumerateHostParagraphs(c.Host, fresh);
        int index = c.Paras.IndexOf(p);
        if (index >= fresh.Count || fresh[index].Pieces is not { } pieces || !string.Equals(fresh[index].Text, p.Text, StringComparison.Ordinal) || _snap is null)
        {
            return InputOutcome.None;
        }

        MutableNode sn = default, en = default;
        int so = 0, eo = 0;
        int ms = misspelling.Start, me = ms + misspelling.Length;
        foreach (SpellPiece piece in pieces)
        {
            int len = piece.Node.Data.Length;
            if (sn.IsNull && ms >= piece.Start && ms < piece.Start + len)
            {
                sn = piece.Node;
                so = ms - piece.Start;
            }

            if (me > piece.Start && me <= piece.Start + len)
            {
                en = piece.Node;
                eo = me - piece.Start;
            }
        }

        if (sn.IsNull || en.IsNull || !_snap.Contains(sn) || !_snap.Contains(en))
        {
            return InputOutcome.None;
        }

        _lastTime = Math.Max(_lastTime, time);
        SetSelectionPoints(SnapNode(sn), so, SnapNode(en), eo);
        return HostEdit("insertReplacementText", replacement, time, (d, s, e) => d.InsertText(ReplaceSelection(d, s, e), replacement), cancellationToken);
    }

    private InputOutcome ReplaceInControl(SpellContainer c, SpellPara p, Misspelling m, string replacement, double time, CancellationToken ct)
    {
        string value = GetValue(c.Control);
        int from = p.Offset + m.Start, to = from + m.Length;
        if (to > value.Length || !string.Equals(value.Substring(from, m.Length), m.Word, StringComparison.Ordinal))
        {
            return InputOutcome.None;
        }

        InputOutcome focus = InputOutcome.None;
        if (Active() is null || !_editElement.Equals(c.Control))
        {
            focus = Focus(c.Control, FocusReason.Script, false, ct);
            if (Active() is null || !_editElement.Equals(c.Control))
            {
                return focus;
            }
        }

        return focus | RunEdit(s =>
        {
            s.Editor.Select(from, to);
            return s.Insert(_editHost!, replacement, "insertReplacementText", replacement, TextEditor.EditKind.Other, time);
        }, time, ct);
    }
}
