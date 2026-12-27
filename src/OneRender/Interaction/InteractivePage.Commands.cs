using System.Globalization;
using System.Text;
using OneRender.Style;
using RecursiveAI.OneHtml.Css;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Commands of the execCommand draft that change no format (insertHTML, insertImage, insertText with line breaks,
// defaultParagraphSeparator), what queryCommandState and queryCommandValue answer, and what the edits need to know of the page's styles.
public sealed partial class InteractivePage
{
    private string _paragraphSeparator = "div";

    private HostDom NewHostDom(Node host, MutableNode mutableHost) =>
        new(_mutable!, mutableHost, HostIsPlain(host), IsBlockMutable, WhiteSpaceOfMutable)
        {
            TakesParagraphs = TakesParagraphs(mutableHost),
            ParagraphTag = _paragraphSeparator,
            AuthorWhiteSpace = AuthorStylesWhiteSpace,
        };

    // Elements whose content is phrasing hold no paragraph (HTML content models), and neither does a box laid out inline.
    private bool TakesParagraphs(MutableNode host)
    {
        if (host.LocalName is "span" or "p" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "a" or "b" or "strong" or "i" or "em" or "u"
            or "s" or "small" or "big" or "sub" or "sup" or "font" or "code" or "label" or "cite" or "q" or "mark" or "abbr")
        {
            return false;
        }

        Node n = SnapNode(host);
        if (n.IsNull)
        {
            return true;
        }

        StyledNode s = _page.Styled.FindBySource(n.Index);
        return s.IsNull || !s.Values.Display.IsInlineLevel;
    }

    // The white-space keyword in effect on a node: what a style attribute says, else what the last style pass found.
    private string WhiteSpaceOfMutable(MutableNode node)
    {
        for (MutableNode x = node; !x.IsNull; x = x.Parent)
        {
            if (x.Kind == NodeKind.Element && InlineWhiteSpace(x.GetAttribute("style")) is { } declared)
            {
                return declared;
            }

            Node n = SnapNode(x);
            if (n.IsNull)
            {
                continue;
            }

            StyledNode s = _page.Styled.FindBySource(n.Index);
            if (!s.IsNull)
            {
                bool wraps = s.Values.TextWrapMode == TextWrapModeKind.Wrap;
                return s.Values.WhiteSpaceCollapse switch
                {
                    WhiteSpaceCollapseKind.Preserve => wraps ? "pre-wrap" : "pre",
                    WhiteSpaceCollapseKind.PreserveBreaks => "pre-line",
                    WhiteSpaceCollapseKind.BreakSpaces => "break-spaces",
                    WhiteSpaceCollapseKind.PreserveSpaces => "pre-wrap",
                    _ => wraps ? "normal" : "nowrap",
                };
            }
        }

        return "normal";
    }

    private static string? InlineWhiteSpace(string? style)
    {
        if (style is null || !style.Contains("white-space", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string? found = null;
        foreach (string declaration in style.Split(';'))
        {
            int colon = declaration.IndexOf(':', StringComparison.Ordinal);
            if (colon < 0 || !declaration.AsSpan(0, colon).Trim().Equals("white-space", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ReadOnlySpan<char> value = declaration.AsSpan(colon + 1).Trim();
            foreach (string keyword in (ReadOnlySpan<string>)["normal", "nowrap", "pre", "pre-wrap", "pre-line", "break-spaces"])
            {
                if (value.Equals(keyword, StringComparison.OrdinalIgnoreCase))
                {
                    found = keyword;
                }
            }
        }

        return found;
    }

    // The browser's own rules make pre preserve white space; a join keeps a difference only where the page asked for one, as browsers do.
    private bool AuthorStylesWhiteSpace(MutableNode a, MutableNode b)
    {
        foreach (MutableNode start in (ReadOnlySpan<MutableNode>)[a, b])
        {
            for (MutableNode x = start; !x.IsNull; x = x.Parent)
            {
                if (x.Kind == NodeKind.Element && (x.GetAttribute("style")?.Contains("white-space", StringComparison.OrdinalIgnoreCase) ?? false))
                {
                    return true;
                }
            }
        }

        foreach (StyleSheetInfo info in (_live is null ? _view : _live.ToSnapshot()).Sheets)
        {
            if (info.Origin == StyleOrigin.Author && info.Sheet.Mentions("white-space"))
            {
                return true;
            }
        }

        return false;
    }

    // ------------------------------------------------------------------ commands

    private bool SetParagraphSeparator(string? value)
    {
        if (string.Equals(value, "div", StringComparison.OrdinalIgnoreCase))
        {
            _paragraphSeparator = "div";
            return true;
        }

        if (string.Equals(value, "p", StringComparison.OrdinalIgnoreCase))
        {
            _paragraphSeparator = "p";
            return true;
        }

        return false;
    }

    // insertText: a line feed in the text makes a paragraph, as the Enter key does (execCommand draft, "insertText").
    private InputOutcome HostInsertCommandText(string text, double time, CancellationToken ct) =>
        HostEdit("insertText", text, time, (d, s, e) =>
        {
            DomPoint p = ReplaceSelection(d, s, e);
            if (d.Plain || !text.Contains('\n', StringComparison.Ordinal))
            {
                return d.InsertText(p, text);
            }

            string[] lines = text.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (i > 0)
                {
                    p = d.InsertParagraph(p);
                }

                p = d.InsertText(p, lines[i]);
            }

            return p;
        }, ct);

    private InputOutcome HostInsertHtml(string html, double time, CancellationToken ct) =>
        HostEdit("insertHTML", null, time, (d, s, e) =>
        {
            DomPoint p = ReplaceSelection(d, s, e);
            MutableNode box = _mutable!.CreateElement("div");
            box.SetInnerHtml(html);
            if (d.Plain)
            {
                string text = PlainTextOf(box, ct);
                return text.Length == 0 ? p : d.InsertText(p, text);
            }

            var nodes = new List<MutableNode>();
            for (MutableNode c = box.FirstChild; !c.IsNull; c = box.FirstChild)
            {
                box.RemoveChild(c);
                nodes.Add(c);
            }

            return d.InsertNodes(p, nodes);
        }, ct);

    // What a plaintext-only host takes of markup: its text, with a line feed for each break and between blocks.
    private static string PlainTextOf(MutableNode root, CancellationToken ct)
    {
        var text = new StringBuilder();
        bool lineOpen = false;
        MutableNode n = root.FirstChild;
        while (!n.IsNull)
        {
            ct.ThrowIfCancellationRequested();
            bool element = n.Kind == NodeKind.Element;
            bool skip = element && n.LocalName is "title" or "style" or "script" or "template";
            bool block = element && IsBlockTag(n.LocalName);
            if (element && n.LocalName == "br")
            {
                text.Append('\n');
                lineOpen = false;
            }
            else if (n.Kind == NodeKind.Text)
            {
                text.Append(n.Data);
                lineOpen = lineOpen || n.Data.Length > 0;
            }
            else if (block && lineOpen)
            {
                text.Append('\n');
                lineOpen = false;
            }

            if (element && !skip && !n.FirstChild.IsNull)
            {
                n = n.FirstChild;
                continue;
            }

            // Leaving a block ends its line, when anything follows.
            while (!n.IsNull && n.NextSibling.IsNull)
            {
                n = n.Parent.Equals(root) ? default : n.Parent;
                if (!n.IsNull && lineOpen && IsBlockTag(n.LocalName) && !n.NextSibling.IsNull)
                {
                    text.Append('\n');
                    lineOpen = false;
                }
            }

            n = n.IsNull ? n : n.NextSibling;
        }

        return text.ToString();
    }

    private InputOutcome HostInsertImage(string source, double time, CancellationToken ct) =>
        HostEdit("insertImage", null, time, (d, s, e) =>
        {
            DomPoint p = ReplaceSelection(d, s, e);
            if (d.Plain)
            {
                return p;
            }

            MutableNode image = _mutable!.CreateElement("img");
            image.SetAttribute("src", source);
            return d.InsertNodes(p, [image]);
        }, ct);

    // ------------------------------------------------------------------ state and value

    /// <summary>
    /// <c>document.queryCommandState</c> (execCommand draft) for <c>bold</c>, <c>italic</c>, <c>underline</c>, <c>strikeThrough</c>,
    /// <c>superscript</c> and <c>subscript</c>: whether the start of the selection has the format. Command names compare without regard to case.
    /// </summary>
    /// <param name="commandId">The command name.</param>
    /// <returns>False without a selection and for every other command.</returns>
    public bool QueryCommandState(string commandId)
    {
        ArgumentNullException.ThrowIfNull(commandId);
        if (FormatByName(commandId) is not { } format || !TrySelectionElement(out Node element, out StyledNode style))
        {
            return false;
        }

        switch (format)
        {
            case TextFormat.Bold:
                return !style.IsNull && style.Values.FontWeight >= 600;
            case TextFormat.Italic:
                return !style.IsNull && style.Values.FontStyle != FontStyleKind.Normal;
        }

        for (Node x = element; !x.IsNull; x = x.Parent)
        {
            if (!x.IsElement)
            {
                continue;
            }

            bool has = format switch
            {
                TextFormat.Underline => x.LocalName == "u" || Decorated(x, "underline"),
                TextFormat.StrikeThrough => x.LocalName is "s" or "strike" or "del" || Decorated(x, "line-through"),
                TextFormat.Superscript => x.LocalName == "sup",
                _ => x.LocalName == "sub",
            };
            if (has)
            {
                return true;
            }
        }

        return false;
    }

    private static bool Decorated(Node element, string line) =>
        element.GetAttribute("style") is { } style && style.Contains("text-decoration", StringComparison.OrdinalIgnoreCase)
        && style.Contains(line, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// <c>document.queryCommandValue</c> (execCommand draft) for <c>fontName</c>, <c>fontSize</c> (1 to 7), <c>foreColor</c>,
    /// <c>backColor</c>/<c>hiliteColor</c> at the start of the selection, and <c>defaultParagraphSeparator</c>. Command names compare
    /// without regard to case.
    /// </summary>
    /// <param name="commandId">The command name.</param>
    /// <returns>The empty string without a selection and for every other command.</returns>
    public string QueryCommandValue(string commandId)
    {
        ArgumentNullException.ThrowIfNull(commandId);
        if (commandId.Equals("defaultParagraphSeparator", StringComparison.OrdinalIgnoreCase))
        {
            return _paragraphSeparator;
        }

        if (!TrySelectionElement(out Node element, out StyledNode style) || style.IsNull)
        {
            return string.Empty;
        }

        if (commandId.Equals("fontName", StringComparison.OrdinalIgnoreCase))
        {
            return GetResolvedValue(element, "font-family") ?? string.Empty;
        }

        if (commandId.Equals("fontSize", StringComparison.OrdinalIgnoreCase))
        {
            // The pixel sizes of <font size> 1 to 7 (HTML rendering, "font size").
            double px = style.Values.FontSize;
            int size = px < 11.5 ? 1 : px < 14.5 ? 2 : px < 17 ? 3 : px < 21 ? 4 : px < 28 ? 5 : px < 40 ? 6 : 7;
            return size.ToString(CultureInfo.InvariantCulture);
        }

        if (commandId.Equals("foreColor", StringComparison.OrdinalIgnoreCase))
        {
            return GetResolvedValue(element, "color") ?? string.Empty;
        }

        if (commandId.Equals("backColor", StringComparison.OrdinalIgnoreCase) || commandId.Equals("hiliteColor", StringComparison.OrdinalIgnoreCase))
        {
            for (Node x = element; !x.IsNull && x.IsElement; x = x.Parent)
            {
                string color = GetResolvedValue(x, "background-color") ?? string.Empty;
                if (color.Length > 0 && color != "rgba(0, 0, 0, 0)" && color != "transparent")
                {
                    return color;
                }
            }

            return "rgba(0, 0, 0, 0)";
        }

        return string.Empty;
    }

    // The element the selection starts in, and its style.
    private bool TrySelectionElement(out Node element, out StyledNode style)
    {
        element = default;
        style = default;
        FlushPending();
        if (_selAnchor.IsNull)
        {
            return false;
        }

        bool backward = ComparePoints(_selFocus, _selFocusOffset, _selAnchor, _selAnchorOffset) < 0;
        element = backward ? _selFocus : _selAnchor;
        while (!element.IsNull && !element.IsElement)
        {
            element = element.Parent;
        }

        if (element.IsNull)
        {
            return false;
        }

        style = _page.Styled.FindBySource(element.Index);
        return true;
    }
}
