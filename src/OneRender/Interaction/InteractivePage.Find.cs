using System.Text;
using OneRender.Forms;
using OneRender.Layout;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

/// <summary>How <see cref="InteractivePage.FindText"/> compares text.</summary>
[Flags]
public enum FindOptions : byte
{
    /// <summary>Letters match without regard to case.</summary>
    None = 0,

    /// <summary>Letters must have the case the query has.</summary>
    MatchCase = 1,

    /// <summary>A match must not touch a letter or digit on either side.</summary>
    WholeWord = 2,
}

/// <summary>One place the searched text was found: a range of the page's text or of a text control's value.</summary>
/// <remarks>The nodes belong to the page's snapshot at the time of the search; after a change to the document, read the matches again.</remarks>
public readonly struct FindMatch
{
    internal FindMatch(Node startNode, int startOffset, Node endNode, int endOffset, bool inControl)
    {
        StartNode = startNode;
        StartOffset = startOffset;
        EndNode = endNode;
        EndOffset = endOffset;
        InControl = inControl;
    }

    /// <summary>The text node the match starts in, or the <c>input</c> or <c>textarea</c> whose value holds it (<see cref="InControl"/>).</summary>
    public Node StartNode { get; }

    /// <summary>UTF-16 offset of the start in <see cref="StartNode"/>'s data, or in the control's value.</summary>
    public int StartOffset { get; }

    /// <summary>The text node the match ends in (the same control when <see cref="InControl"/>).</summary>
    public Node EndNode { get; }

    /// <summary>UTF-16 offset of the end (exclusive) in <see cref="EndNode"/>.</summary>
    public int EndOffset { get; }

    /// <summary>True when the match lies in the value of a text control.</summary>
    public bool InControl { get; }
}

// Find in page. The text a person sees is the text nodes that have boxes, in tree order, with a space for each run of white space and a
// break between blocks and at line breaks, so a query matches across inline elements ("hel<b>lo</b>") but not across paragraphs. Matches are
// highlighted by the same painter path as spelling marks: every match yellow, the active one orange with black text.
public sealed partial class InteractivePage
{
    // The highlight colors of the browser's own find: other matches yellow, the active one orange.
    private static readonly PaintColor FindOtherColor = new(1f, 1f, 0f, 1f);
    private static readonly PaintColor FindActiveColor = new(1f, 150 / 255f, 50 / 255f, 1f);
    private const int MaxFindMatches = 10_000;
    private const int MaxFindText = 4_000_000;

    private sealed class FindState(string query, FindOptions options)
    {
        public readonly string Query = query;
        public readonly FindOptions Options = options;
        public List<FindMatch> Matches = [];
        public int Active = -1;
        public int Generation = -1;

        // What the matches' nodes belong to. An edit that changes nothing on the page replaces it without a new generation.
        public object? Snapshot;
    }

    private FindState? _find;

    /// <summary>How many matches the last <see cref="FindText"/> found (0 when none or after <see cref="ClearFind"/>).</summary>
    public int FindCount => FreshFind()?.Matches.Count ?? 0;

    /// <summary>The index in <see cref="FindMatches"/> of the active match, or -1.</summary>
    public int FindActiveIndex => FreshFind()?.Active ?? -1;

    /// <summary>The matches of the last <see cref="FindText"/>, in document order.</summary>
    public IReadOnlyList<FindMatch> FindMatches => FreshFind()?.Matches ?? [];

    // The current search with its matches brought up to date with the document.
    private FindState? FreshFind()
    {
        if (_find is { } f)
        {
            FlushPending();
            RefreshFindIfStale(f);
        }

        return _find;
    }

    /// <summary>
    /// Finds text in the page, as the browser's find does: all matches are highlighted, one of them is active (orange), selected as the document
    /// selection and scrolled into view. The active match is the first at or below the top of the viewport, or the first of the page when none is.
    /// Text of <c>input</c> and <c>textarea</c> values is searched too; hidden text, scripts and styles are not.
    /// </summary>
    /// <param name="query">The text to find. Runs of white space match one space; an empty or white-space-only query clears the search.</param>
    /// <param name="options">How to compare.</param>
    /// <returns>The number of matches (at most 10,000). The host repaints afterwards (<see cref="Repaint"/>), since the highlights are part of the paint.</returns>
    /// <remarks>Must be called on the thread that drives the page. The highlights follow edits to the document: the search is repeated when the page changes.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
    public int FindText(string query, FindOptions options = FindOptions.None)
    {
        ArgumentNullException.ThrowIfNull(query);
        FlushPending();
        string q = CollapseFindSpace(query);
        if (q.Length == 0)
        {
            ClearFind();
            return 0;
        }

        var find = new FindState(q, options);
        _find = find;
        CollectFindMatches(find);
        find.Active = ChooseFirstFindMatch(find);
        ActivateFindMatch(find);
        return find.Matches.Count;
    }

    /// <summary>Makes the next (or previous) match of the last search the active one, wrapping around, and scrolls it into view.</summary>
    /// <param name="forward">True for the next match in the document, false for the previous one.</param>
    /// <returns>False when there is no search or it found nothing.</returns>
    public bool FindNext(bool forward = true)
    {
        FlushPending();
        if (_find is not { } f)
        {
            return false;
        }

        RefreshFindIfStale(f);
        int n = f.Matches.Count;
        if (n == 0)
        {
            return false;
        }

        f.Active = f.Active < 0 ? 0 : ((f.Active + (forward ? 1 : n - 1)) % n);
        ActivateFindMatch(f);
        return true;
    }

    /// <summary>Removes the highlights and forgets the search. The document selection stays where it is.</summary>
    public void ClearFind()
    {
        if (_find is null)
        {
            return;
        }

        _find = null;
        RefreshSpellingView();
    }

    private static string CollapseFindSpace(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (IsFindSpace(c))
            {
                if (sb.Length > 0 && sb[^1] != ' ')
                {
                    sb.Append(' ');
                }
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.ToString().Trim(' ');
    }

    private static bool IsFindSpace(char c) => c is ' ' or '\t' or '\n' or '\r' or '\f' or '\u00A0';

    // The page changed since the matches were found: look again, keeping the position in the list.
    private void RefreshFindIfStale(FindState f)
    {
        if (f.Generation == _generation && ReferenceEquals(f.Snapshot, _snap))
        {
            return;
        }

        int was = f.Active;
        CollectFindMatches(f);
        f.Active = f.Matches.Count == 0 ? -1 : Math.Min(Math.Max(was, 0), f.Matches.Count - 1);
    }

    private void CollectFindMatches(FindState f)
    {
        f.Generation = _generation;
        f.Snapshot = _snap;
        f.Matches = [];
        var chars = new StringBuilder();
        var mapNode = new List<Node>();
        var mapOffset = new List<int>();
        var mapControl = new List<bool>();
        Node lastBlock = default;

        void Separator()
        {
            if (chars.Length > 0 && chars[^1] != '\n')
            {
                chars.Append('\n');
                mapNode.Add(default);
                mapOffset.Add(0);
                mapControl.Add(false);
            }
        }

        void AddText(Node node, string data, bool control)
        {
            for (int i = 0; i < data.Length && chars.Length < MaxFindText; i++)
            {
                char c = data[i];
                if (IsFindSpace(c))
                {
                    if (chars.Length == 0 || chars[^1] is ' ' or '\n')
                    {
                        continue;
                    }

                    c = ' ';
                }

                chars.Append(c);
                mapNode.Add(node);
                mapOffset.Add(i);
                mapControl.Add(control);
            }
        }

        Span<Rect> probe = stackalloc Rect[1];
        for (Node n = _page.Document.Root; !n.IsNull && chars.Length < MaxFindText; )
        {
            if (n.IsElement && n.Namespace == ElementNamespace.Html)
            {
                string name = n.LocalName;
                if (name == "br")
                {
                    Separator();
                }
                else if (name == "textarea" || (name == "input" && FocusRules.IsTextEntry(n)) )
                {
                    // A control is searched through its value; the text inside a textarea is only its default and has no box of its own.
                    if (!FocusRules.TryGetAttribute(n, "type", out ReadOnlySpan<char> t) || !t.Equals("password", StringComparison.OrdinalIgnoreCase))
                    {
                        if (_queries.GetBoundingClientRect(n).Height > 0)
                        {
                            Separator();
                            AddText(n, GetValue(n), control: true);
                            Separator();
                        }
                    }

                    n = AfterSubtree(n);
                    continue;
                }
                else if (name is "select" or "option" or "script" or "style" or "template" or "noscript" or "head")
                {
                    n = AfterSubtree(n);
                    continue;
                }
            }
            else if (n.Kind == NodeKind.Text && n.Data.Length > 0 && !IsSkippedFromFind(n) && _queries.GetRangeClientRects(n, 0, n, n.Data.Length, probe) > 0)
            {
                Node block = FindBlockOf(n);
                if (!block.Equals(lastBlock))
                {
                    Separator();
                    lastBlock = block;
                }

                AddText(n, n.Data.ToString(), control: false);
            }

            n = NextInTree(n);
        }

        string flat = chars.ToString();
        string hay = (f.Options & FindOptions.MatchCase) != 0 ? flat : flat.ToLowerInvariant();
        string needle = (f.Options & FindOptions.MatchCase) != 0 ? f.Query : f.Query.ToLowerInvariant();
        if (hay.Length != flat.Length || needle.Length == 0)
        {
            return;
        }

        int from = 0;
        while (from <= hay.Length - needle.Length && f.Matches.Count < MaxFindMatches)
        {
            int at = hay.IndexOf(needle, from, StringComparison.Ordinal);
            if (at < 0)
            {
                break;
            }

            int end = at + needle.Length;
            from = end;
            if ((f.Options & FindOptions.WholeWord) != 0
                && ((at > 0 && char.IsLetterOrDigit(hay[at - 1])) || (end < hay.Length && char.IsLetterOrDigit(hay[end]))))
            {
                continue;
            }

            Node sn = mapNode[at], en = mapNode[end - 1];
            if (sn.IsNull || en.IsNull)
            {
                continue;
            }

            f.Matches.Add(new FindMatch(sn, mapOffset[at], en, mapOffset[end - 1] + 1, mapControl[at]));
        }
    }

    // CSS Containment 2 §4: find in page does not look into skipped contents, except those of hidden=until-found (HTML, the hidden
    // attribute), which a match reveals.
    private bool IsSkippedFromFind(Node text)
    {
        for (Node p = text.Parent; !p.IsNull && p.IsElement; p = p.Parent)
        {
            Tree.StyledNode s = _page.Styled.FindBySource(p.Index);
            if (!s.IsNull && s.Values.SkipsContents && !string.Equals(p.GetAttribute("hidden"), "until-found", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // The block a text node flows in: its nearest ancestor that is not inline-level. Text of different blocks never forms one match.
    private Node FindBlockOf(Node text)
    {
        for (Node p = text.Parent; !p.IsNull; p = p.Parent)
        {
            if (!p.IsElement)
            {
                continue;
            }

            Tree.StyledNode s = _page.Styled.FindBySource(p.Index);
            if (s.IsNull || !s.Values.Display.IsInlineLevel)
            {
                return p;
            }
        }

        return default;
    }

    private static Node AfterSubtree(Node n)
    {
        for (Node c = n; !c.IsNull; c = c.Parent)
        {
            if (!c.NextSibling.IsNull)
            {
                return c.NextSibling;
            }
        }

        return default;
    }

    // The match to start at: the first one at or below the top of the viewport, else the first of the page.
    private int ChooseFirstFindMatch(FindState f)
    {
        Span<Rect> buf = stackalloc Rect[1];
        for (int i = 0; i < f.Matches.Count; i++)
        {
            FindMatch m = f.Matches[i];
            int n = m.InControl ? 0 : _queries.GetRangeClientRects(m.StartNode, m.StartOffset, m.StartNode, m.StartOffset, buf);
            Rect r = m.InControl ? _queries.GetBoundingClientRect(m.StartNode) : n > 0 ? buf[0] : default;
            if (r.Height > 0 && r.Y >= 0)
            {
                return i;
            }
        }

        return f.Matches.Count > 0 ? 0 : -1;
    }

    private bool _revealingFindMatch;

    // HTML, the ancestor revealing algorithm: a match in hidden=until-found content shows it. beforematch listeners may change the document,
    // so the page is searched again and the same match looked up. When a listener took it away, the one now in its place is revealed instead,
    // once; a listener that searches from inside the event reveals nothing further.
    private void RevealFindMatch(FindState f)
    {
        for (int attempt = 0; attempt < 2 && !_revealingFindMatch && f.Active >= 0 && f.Active < f.Matches.Count; attempt++)
        {
            FindMatch wanted = f.Matches[f.Active];
            MutableNode key = _mutable is not null ? _snap!.ToMutable(wanted.StartNode) : default;
            int index = f.Active;
            bool fired;
            _revealingFindMatch = true;
            try
            {
                Reveal(wanted.StartNode, default, out fired);
            }
            finally
            {
                _revealingFindMatch = false;
            }

            if (!fired)
            {
                return;
            }

            FlushPending();
            if (!ReferenceEquals(_find, f))
            {
                return;
            }

            CollectFindMatches(f);
            for (int i = 0; i < f.Matches.Count; i++)
            {
                FindMatch m = f.Matches[i];
                bool same = key.IsNull ? m.StartNode.Index == wanted.StartNode.Index : _snap!.ToMutable(m.StartNode).Equals(key);
                if (same && m.StartOffset == wanted.StartOffset)
                {
                    f.Active = i;
                    return;
                }
            }

            f.Active = Math.Min(index, f.Matches.Count - 1);
        }
    }

    private void ActivateFindMatch(FindState f)
    {
        RevealFindMatch(f);
        if (!ReferenceEquals(_find, f))
        {
            return;
        }

        if (f.Active >= 0 && f.Active < f.Matches.Count)
        {
            FindMatch m = f.Matches[f.Active];
            if (!m.InControl)
            {
                SetSelectionPoints(m.StartNode, m.StartOffset, m.EndNode, m.EndOffset);
            }

            ScrollFindMatchIntoView(m);
        }

        RefreshSpellingView();
    }

    private void ScrollFindMatchIntoView(FindMatch m)
    {
        Rect[] buf = new Rect[1];
        bool Visible(out Rect r)
        {
            r = m.InControl ? _queries.GetBoundingClientRect(m.StartNode) : _queries.GetRangeClientRects(m.StartNode, m.StartOffset, m.EndNode, m.EndOffset, buf) > 0 ? buf[0] : default;
            return r.Height > 0 && r.Y >= 0 && r.Bottom <= ViewportHeight;
        }

        if (Visible(out _))
        {
            return;
        }

        // Centre the match in the viewport; a match inside a scroll container the viewport does not move needs the container scrolled first.
        if (CenterInViewport(m) || Visible(out _))
        {
            return;
        }

        Node el = m.InControl ? m.StartNode : m.StartNode.Parent;
        if (!el.IsNull)
        {
            ScrollIntoView(el, new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Center, Inline = ScrollLogicalPosition.Nearest });
            CenterInViewport(m);
        }
    }

    private bool CenterInViewport(FindMatch m)
    {
        Rect[] buf = new Rect[1];
        Rect r = m.InControl ? _queries.GetBoundingClientRect(m.StartNode) : _queries.GetRangeClientRects(m.StartNode, m.StartOffset, m.EndNode, m.EndOffset, buf) > 0 ? buf[0] : default;
        if (!(r.Height > 0))
        {
            return false;
        }

        double dy = r.Y + (r.Height / 2) - (ViewportHeight / 2);
        return Math.Abs(dy) < 0.5 || ScrollViewportBy(new ScrollToOptions { Top = dy });
    }

    // Adds the highlights of the current search to the view the painter draws (called while that view is rebuilt).
    private void AddFindEntries(ref SpellingView? view)
    {
        if (_find is not { } f)
        {
            return;
        }

        RefreshFindIfStale(f);
        if (f.Matches.Count == 0)
        {
            return;
        }

        view ??= new SpellingView();
        var other = new SpellingStyle { Background = FindOtherColor, Color = new PaintColor(0f, 0f, 0f, 1f), Custom = true };
        var active = new SpellingStyle { Background = FindActiveColor, Color = new PaintColor(0f, 0f, 0f, 1f), Custom = true };
        for (int i = 0; i < f.Matches.Count; i++)
        {
            FindMatch m = f.Matches[i];
            SpellingStyle style = i == f.Active ? active : other;
            if (m.InControl)
            {
                view.Add(m.StartNode.Index, true, m.StartOffset, m.EndOffset, style);
                continue;
            }

            for (Node n = m.StartNode; !n.IsNull; n = NextInTree(n))
            {
                if (n.Kind == NodeKind.Text)
                {
                    int from = n.Equals(m.StartNode) ? m.StartOffset : 0;
                    int to = n.Equals(m.EndNode) ? m.EndOffset : n.Data.Length;
                    view.Add(n.Index, false, from, to, style);
                }

                if (n.Equals(m.EndNode))
                {
                    break;
                }
            }
        }
    }
}
