using System.Text;

namespace OneRender.Text;

public sealed partial class FontCatalog
{
    private const int MaxHiddenSvg = 64;

    private readonly List<FaceEntry> _blocked = [];
    private readonly List<FontWait> _waits = [];
    private readonly List<FaceEntry> _found = [];
    private readonly Dictionary<string, string> _hiddenSvg = new(StringComparer.Ordinal);

    // Set for the collection of a page that is shown and can be told that a period ended. Documents (PDF, images) never leave text out.
    internal bool HoldsText { get; set; }

    // Whether text may have to be kept apart because a face it would come from is pending.
    internal bool HasHeld { get; private set; }

    internal bool HasBlocked => _blocked.Count > 0;

    private void Hold(FaceEntry entry, string url, string? baseUrl)
    {
        // font-display: swap has no block period.
        if (!HoldsText || entry.Display == FontDisplay.Swap || Resolver is null or HtmlPage.PageFontResolver { CanBlock: false })
        {
            return;
        }

        entry.Held = HasHeld = true;
        entry.WaitUrl = url;
        entry.WaitBase = baseUrl;
        entry.Blocked = Resolver.IsBlocking(url, baseUrl, entry.Display);
        if (entry.Blocked && !_blocked.Contains(entry))
        {
            _blocked.Add(entry);
            _hiddenSvg.Clear();
        }
    }

    // The waiting faces are about to ask again, and each that still waits is noted afresh.
    private void ForgetBlocked()
    {
        _blocked.Clear();
        _hiddenSvg.Clear();
    }

    // A new document starts with nothing held.
    internal void StartDocument(bool holdsText)
    {
        HoldsText = holdsText;
        ForgetBlocked();
    }

    // Asks again about the faces in their block period; true when one of them has left it.
    internal bool EndBlocks()
    {
        bool ended = false;
        for (int i = _blocked.Count - 1; i >= 0; i--)
        {
            FaceEntry e = _blocked[i];
            if (e.Blocked && Resolver?.IsBlocking(e.WaitUrl!, e.WaitBase, e.Display) == true)
            {
                continue;
            }

            e.Blocked = false;
            _blocked.RemoveAt(i);
            ended = true;
        }

        if (ended)
        {
            _hiddenSvg.Clear();
        }

        return ended;
    }

    // The pending faces a character would come from before the face that draws it: those earlier in the list whose unicode-range
    // holds it (CSS Fonts 4 section 5.3). Null when there are none.
    internal FontWait? WaitFor(ResolvedFontList list, int codePoint, FaceEntry chosen)
    {
        List<FaceEntry> found = _found;
        found.Clear();
        foreach (FontSlot slot in list.Slots)
        {
            foreach (FaceEntry e in slot.Group)
            {
                if (ReferenceEquals(e, chosen))
                {
                    return found.Count == 0 ? null : Intern(found);
                }

                if (e.Held && e.InRange(codePoint))
                {
                    found.Add(e);
                }
            }
        }

        return found.Count == 0 ? null : Intern(found);
    }

    private FontWait Intern(List<FaceEntry> faces)
    {
        foreach (FontWait w in _waits)
        {
            if (Same(w.Faces, faces))
            {
                return w;
            }
        }

        var made = new FontWait([.. faces]);
        _waits.Add(made);
        return made;
    }

    private static bool Same(FaceEntry[] a, List<FaceEntry> b)
    {
        if (a.Length != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (!ReferenceEquals(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }

    // SVG text is drawn from the document's markup, so a picture that names a family in its block period has its text hidden there.
    internal string HideBlockedSvgText(string markup)
    {
        if (_blocked.Count == 0 || !markup.Contains("<text", StringComparison.Ordinal))
        {
            return markup;
        }

        if (_hiddenSvg.TryGetValue(markup, out string? hidden))
        {
            return hidden;
        }

        hidden = markup;
        foreach (FaceEntry e in _blocked)
        {
            if (e.Blocked && markup.Contains(e.Family, StringComparison.OrdinalIgnoreCase))
            {
                hidden = HideText(markup);
                break;
            }
        }

        if (_hiddenSvg.Count >= MaxHiddenSvg)
        {
            _hiddenSvg.Clear();
        }

        _hiddenSvg[markup] = hidden;
        return hidden;
    }

    // Puts every text element inside a hidden group, which its visibility is inherited from.
    private static string HideText(string markup)
    {
        const string Open = "<g visibility=\"hidden\">";
        var sb = new StringBuilder(markup.Length + 64);
        int copied = 0, from = 0;
        while (markup.IndexOf("<text", from, StringComparison.Ordinal) is int start and >= 0)
        {
            from = start + 5;
            if (from >= markup.Length || markup[from] is not (' ' or '>' or '\t' or '\r' or '\n'))
            {
                continue;
            }

            int tag = markup.IndexOf('>', from);
            if (tag < 0 || markup[tag - 1] == '/')
            {
                continue;
            }

            int end = markup.IndexOf("</text>", tag, StringComparison.Ordinal);
            if (end < 0)
            {
                break;
            }

            end += 7;
            sb.Append(markup, copied, start - copied).Append(Open).Append(markup, start, end - start).Append("</g>");
            copied = from = end;
        }

        return sb.Append(markup, copied, markup.Length - copied).ToString();
    }
}
