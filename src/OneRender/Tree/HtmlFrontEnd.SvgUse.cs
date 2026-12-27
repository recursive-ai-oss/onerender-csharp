using System.Text;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

// SVG 2 section 5.6 (use) and HTML (an id names an element anywhere in its tree): a use, gradient or clip path of one inline svg can name an
// element of another, and a use can name an element of a separate SVG file. The SVG renderer, hit testing and geometry queries each read one
// svg's markup, so what an svg names but does not hold is copied into a <defs> at the end of its markup. A copy carries only what is declared
// on the element itself, so that it inherits from the use that shows it.
public sealed partial class HtmlFrontEnd
{
    /// <summary>The attribute that marks the appended definitions, which no element of the svg corresponds to.</summary>
    internal const string SvgCopyMarker = "data-or-copies";

    private const int MaxSvgCopies = 64;
    private const int MaxSvgCopyChars = 1 << 18;
    private const int MaxSvgCopiedCharsPerDocument = 1 << 24;
    private const int MaxSpriteFiles = 64;
    private const int MaxSpriteFileChars = 1 << 21;
    private const int MaxSpriteCharsPerDocument = 1 << 23;

    // The ids some svg takes from outside itself with the copy each was last given (null: nothing drawable had the id), and the styled nodes of
    // those svgs: when a copy would now differ they are drawn again.
    private readonly Dictionary<(string Id, bool Dark), string?> _svgOutsideIds = new();
    private readonly Dictionary<int, int> _svgBorrowers = [];
    private int _svgCopiedChars;

    // Copies of the current cascade, by source node index; cleared whenever the cascade or the document changes.
    private readonly Dictionary<(int Node, bool Dark), string?> _svgCopies = new();
    private readonly Dictionary<string, Document?> _spriteFiles = new(StringComparer.Ordinal);
    private int _spriteChars;

    // The files asked for that the host did not have, and the styled nodes of the svgs waiting for them.
    private readonly HashSet<string> _spriteMissing = new(StringComparer.Ordinal);
    private readonly HashSet<int> _spriteWaiters = [];

    /// <summary>True when <paramref name="element"/> or an ancestor of it is something an svg copies from outside itself.</summary>
    internal bool IsCopiedIntoSvg(Node element)
    {
        if (_svgOutsideIds.Count == 0)
        {
            return false;
        }

        for (Node a = element; !a.IsNull && a.IsElement; a = a.Parent)
        {
            if (a.GetAttribute("id") is { } id && (_svgOutsideIds.ContainsKey((id, false)) || _svgOutsideIds.ContainsKey((id, true))))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// After an edit of the document: marks the borrowing svgs when an element one of them copies was added, removed, renamed or changed. Elements
    /// in shadow trees are not looked up again; such a page redraws them after any edit.
    /// </summary>
    internal void RefreshSvgCopies(StyleSource styles)
    {
        if (_svgOutsideIds.Count == 0)
        {
            return;
        }

        bool changed = HasShadowContent;
        foreach (((string id, bool dark), string? last) in _svgOutsideIds)
        {
            if (changed)
            {
                break;
            }

            Node target = styles.Document.GetElementById(id);
            changed = !string.Equals(target.IsNull || target.Namespace != ElementNamespace.Svg ? null : SvgCopyOf(target, styles, dark), last, StringComparison.Ordinal);
        }

        if (changed)
        {
            MarkSvgBorrowers();
        }
    }

    // A use instance (a symbol or a shape) inherits from the use, so only what is declared on the copied elements goes with it. A paint server,
    // clip path, mask, filter or marker keeps inheriting from where it stands.
    private string? SvgCopyOf(Node target, StyleSource styles, bool dark)
    {
        if (_svgCopies.TryGetValue((target.Index, dark), out string? copy))
        {
            return copy;
        }

        bool definition = target.LocalName is "linearGradient" or "radialGradient" or "pattern" or "clipPath" or "mask" or "filter" or "marker";
        ColorValue color = default;
        if (definition && !styles.IsNull && styles.GetStyle(target).GetValue("color") is { } value
            && CssColor.TryParse(value.Tokens, out CssColor parsed, dark ? SvgSerializer.DarkOptions : ColorParseOptions.Default))
        {
            color = SvgSerializer.ToColorValue(in parsed, dark);
        }

        return _svgCopies[(target.Index, dark)] = SvgSerializer.Serialize(target, _svgText, styles, color, dark, referenced: !definition, styleOf: definition ? null : SvgStyleOf(default));
    }

    /// <summary>Marks every svg that copies something from outside itself, so that its markup is made again.</summary>
    internal void MarkSvgBorrowers()
    {
        foreach (int i in _svgBorrowers.Keys)
        {
            if (i < _tree.Capacity && !_tree.IsFreeSlot(i) && _tree.ReplacedOf(i) == ReplacedKind.Svg)
            {
                _tree.MarkStyleDirty(i);
            }
        }
    }

    // The markup of an inline svg with what it takes from elsewhere (the fonts of its text too), and then the transforms that depend on its elements' bounds.
    private string? WithSvgReferences(Node svg, int idx, string? markup, StyleSource styles, bool dark)
    {
        markup = WithSvgCopies(svg, idx, markup, styles, dark);
        // SVG text is not shaped here, so nothing else would ask for the @font-face files only it names.
        if (markup is not null && markup.Contains("<text", StringComparison.Ordinal))
        {
            (_tree.Styles.Fonts as Text.TextFontProvider)?.Catalog.LoadFacesNamedIn(markup);
        }

        return markup is null || !markup.Contains(Interaction.SvgHitScene.TransformMarker, StringComparison.Ordinal)
            ? markup : Interaction.SvgHitScene.ResolveTransforms(markup, _tree.Styles);
    }

    private string? WithSvgCopies(Node svg, int idx, string? markup, StyleSource styles, bool dark)
    {
        if (markup is null || !(markup.Contains("href=", StringComparison.Ordinal) || markup.Contains("url(", StringComparison.Ordinal)))
        {
            return markup;
        }

        int close = markup.LastIndexOf("</svg>", StringComparison.Ordinal);
        if (close < 0)
        {
            return markup;
        }

        var copies = new StringBuilder();
        markup = CopySpriteFileTargets(svg, idx, markup, dark, copies);
        close = markup.LastIndexOf("</svg>", StringComparison.Ordinal);

        var ids = new List<string>();
        CollectReferencedIds(markup, ids);
        Node scope = svg.ContainingShadowRoot;
        int taken = 0;
        for (int i = 0; i < ids.Count; i++)
        {
            string id = ids[i];
            if (Defines(markup, id) || Defines(copies.ToString(), id))
            {
                continue;
            }

            Node target = scope.IsNull ? svg.Document!.GetElementById(id) : scope.GetElementById(id);
            string? copy = target.IsNull || target.Namespace != ElementNamespace.Svg ? null : SvgCopyOf(target, styles, dark);

            // Recorded also when nothing has the id: an element added later must redraw this svg.
            _svgBorrowers.TryAdd(idx, 0);
            _svgOutsideIds[(id, dark)] = copy;
            if (copy is null || Contains(target, svg))
            {
                continue;
            }

            if (copy is null)
            {
                continue;
            }

            if (taken == MaxSvgCopies || copies.Length + copy.Length > MaxSvgCopyChars)
            {
                _tree.Diagnostics.Add(DiagnosticKind.LimitExceeded, "inline svg: the elements it takes from other svgs are over the limit; the rest are not drawn");
                break;
            }

            copies.Append(copy);
            taken++;
            CollectReferencedIds(copy, ids);
        }

        // Every svg holds its own copy, so what all of them hold together is bounded too.
        int held = _svgBorrowers.GetValueOrDefault(idx);
        if (_svgCopiedChars - held + copies.Length > MaxSvgCopiedCharsPerDocument)
        {
            _tree.Diagnostics.Add(DiagnosticKind.LimitExceeded, "inline svg: the document's svgs take too much from one another; some icons are not drawn");
            copies.Clear();
        }

        if (held != 0 || copies.Length != 0)
        {
            _svgCopiedChars += copies.Length - held;
            _svgBorrowers[idx] = copies.Length;
        }

        return copies.Length == 0
            ? markup
            : new StringBuilder(markup.Length + copies.Length + 32).Append(markup, 0, close).Append("<defs ").Append(SvgCopyMarker).Append("=\"\">")
                .Append(copies).Append("</defs>").Append(markup, close, markup.Length - close).ToString();
    }

    private static bool Contains(Node ancestor, Node node)
    {
        for (Node a = node; !a.IsNull; a = a.Parent)
        {
            if (a.Index == ancestor.Index)
            {
                return true;
            }
        }

        return false;
    }

    private static bool Defines(string markup, string id) => markup.Contains(" id=\"" + id + "\"", StringComparison.Ordinal);

    // The ids a piece of markup names: url(#id) in any attribute or style, and href="#id" or xlink:href="#id". The list is also the worklist
    // of the copies, so it only grows.
    private static void CollectReferencedIds(string s, List<string> ids)
    {
        foreach (string prefix in (ReadOnlySpan<string>)["href=\"#", "url(#", "url(&quot;#", "url('#"])
        {
            for (int i = s.IndexOf(prefix, StringComparison.Ordinal); i >= 0 && ids.Count < 256; i = s.IndexOf(prefix, i, StringComparison.Ordinal))
            {
                int start = i + prefix.Length, end = start;
                while (end < s.Length && end - start <= 128 && s[end] is not (')' or '"' or '\'' or '&' or ' ' or ';'))
                {
                    end++;
                }

                if (end > start && end - start <= 128)
                {
                    string id = s.Substring(start, end - start);
                    if (!ids.Contains(id))
                    {
                        ids.Add(id);
                    }
                }

                i = start;
            }
        }
    }

    // A use of "file.svg#name": the element is copied under a name of its own and the use is pointed at the copy. Only a file of the
    // document's origin is asked for, and only the host supplies it.
    private string CopySpriteFileTargets(Node svg, int idx, string markup, bool dark, StringBuilder copies)
    {
        if (_tree.Resolver is not { } resolver)
        {
            return markup;
        }

        HashSet<string>? done = null;
        Node n = svg.FirstChild;
        int guard = 0, files = 0;
        while (!n.IsNull && guard++ < SvgSerializer.MaxNodes)
        {
            if (n.Kind == NodeKind.Element && n.LocalName == "use" && (n.GetAttribute("href") ?? XLinkHref(n)) is { } href
                && href.IndexOf('#', StringComparison.Ordinal) is int hash && hash > 0 && hash < href.Length - 1 && (done ??= new(StringComparer.Ordinal)).Add(href)
                && done.Count <= MaxSvgCopies
                && SpriteAddress(href[..hash].Trim()) is { } address
                && SpriteFile(resolver, address, idx) is { } file)
            {
                Node target = file.GetElementById(href[(hash + 1)..]);
                if (!target.IsNull && target.Namespace == ElementNamespace.Svg
                    && SvgSerializer.Serialize(target, _svgText, dark: dark, referenced: true, idOverride: "or-file-" + (++files) + "-" + target.GetAttribute("id")) is { } copy
                    && copies.Length + copy.Length <= MaxSvgCopyChars)
                {
                    var from = new StringBuilder("href=\"");
                    SvgSerializer.Escape(from, href, true);
                    from.Append('"');
                    var to = new StringBuilder("href=\"#");
                    SvgSerializer.Escape(to, "or-file-" + files + "-" + target.GetAttribute("id"), true);
                    to.Append('"');
                    markup = markup.Replace(from.ToString(), to.ToString(), StringComparison.Ordinal);
                    copies.Append(copy);

                    CopyNamedInFile(file, target, copy, dark, copies);
                }
            }

            if (!n.FirstChild.IsNull)
            {
                n = n.FirstChild;
                continue;
            }

            while (!n.IsNull)
            {
                Node next = n.NextSibling;
                if (!next.IsNull)
                {
                    n = next;
                    break;
                }

                n = n.Parent;
                if (n.Index == svg.Index)
                {
                    n = default;
                }
            }
        }

        return CopyPaintFileTargets(resolver, idx, markup, dark, copies, ref files);
    }

    // What a copied element names (a gradient, another symbol) is in the same file.
    private void CopyNamedInFile(Document file, Node target, string copy, bool dark, StringBuilder copies)
    {
        var ids = new List<string>();
        CollectReferencedIds(copy, ids);
        for (int i = 0; i < ids.Count && i < MaxSvgCopies; i++)
        {
            Node inner = file.GetElementById(ids[i]);
            if (!inner.IsNull && inner.Namespace == ElementNamespace.Svg && !Contains(inner, target) && !Defines(copies.ToString(), ids[i])
                && SvgSerializer.Serialize(inner, _svgText, dark: dark, referenced: true) is { } more && copies.Length + more.Length <= MaxSvgCopyChars)
            {
                copies.Append(more);
                CollectReferencedIds(more, ids);
            }
        }
    }

    // SVG 2 section 13.1: fill, stroke, the markers and the effects of an element may name a paint server or effect in another file,
    // as url(file.svg#id). It is copied like a use target and the reference pointed at the copy.
    private string CopyPaintFileTargets(IResourceResolver resolver, int idx, string markup, bool dark, StringBuilder copies, ref int files)
    {
        Dictionary<string, string?>? done = null;
        for (int at = markup.IndexOf("url(", StringComparison.Ordinal); at >= 0 && (done?.Count ?? 0) < MaxSvgCopies; at = markup.IndexOf("url(", at + 4, StringComparison.Ordinal))
        {
            int end = markup.IndexOf(')', at + 4);
            if (end < 0 || end - at > 2048)
            {
                continue;
            }

            ReadOnlySpan<char> inner = markup.AsSpan(at + 4, end - at - 4).Trim();
            foreach (string quote in (ReadOnlySpan<string>)["&quot;", "&apos;", "&#39;", "\"", "'"])
            {
                if (inner.Length >= 2 * quote.Length && inner.StartsWith(quote, StringComparison.Ordinal) && inner.EndsWith(quote, StringComparison.Ordinal))
                {
                    inner = inner[quote.Length..^quote.Length].Trim();
                    break;
                }
            }

            int hash = inner.IndexOf('#');
            if (hash <= 0 || hash == inner.Length - 1)
            {
                continue;
            }

            string written = markup.Substring(at, end + 1 - at);
            if ((done ??= new(StringComparer.Ordinal)).ContainsKey(written))
            {
                continue;
            }

            done[written] = null;
            if (SpriteAddress(inner[..hash].ToString().Replace("&amp;", "&", StringComparison.Ordinal)) is not { } address
                || SpriteFile(resolver, address, idx) is not { } file)
            {
                continue;
            }

            Node target = file.GetElementById(Uri.UnescapeDataString(inner[(hash + 1)..].ToString()));
            if (target.IsNull || target.Namespace != ElementNamespace.Svg
                || target.LocalName is not ("linearGradient" or "radialGradient" or "pattern" or "marker" or "filter" or "clipPath" or "mask"))
            {
                continue;
            }

            string name = "or-file-" + (++files).ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (SvgSerializer.Serialize(target, _svgText, dark: dark, referenced: true, idOverride: name) is not { } copy || copies.Length + copy.Length > MaxSvgCopyChars)
            {
                continue;
            }

            done[written] = "url(#" + name + ")";
            copies.Append(copy);
            CopyNamedInFile(file, target, copy, dark, copies);
        }

        if (done is not null)
        {
            foreach ((string written, string? local) in done)
            {
                if (local is not null)
                {
                    markup = markup.Replace(written, local, StringComparison.Ordinal);
                }
            }
        }

        return markup;
    }

    // The address to ask the host for, or null when it is another origin's (browsers do not load a use across origins, nor from data:).
    private string? SpriteAddress(string reference)
    {
        if (reference.Length == 0 || reference.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string address = ResourceAddress.Resolve(_tree.DocumentBaseUrl, reference);
        bool relative = address.IndexOf(':', StringComparison.Ordinal) is var colon && (colon < 0 || address.AsSpan(0, colon).IndexOfAny('/', '?') >= 0)
            && !address.StartsWith("//", StringComparison.Ordinal);
        if (relative)
        {
            return address;
        }

        return Uri.TryCreate(_tree.DocumentAddress, UriKind.Absolute, out Uri? page) && Uri.TryCreate(address, UriKind.Absolute, out Uri? file)
            && string.Equals(page.Scheme, file.Scheme, StringComparison.OrdinalIgnoreCase) && string.Equals(page.Host, file.Host, StringComparison.OrdinalIgnoreCase)
            && page.Port == file.Port
            ? address
            : null;
    }

    // HTML's parser puts xlink:href in the XLink namespace, where a plain attribute lookup does not find it.
    private static string? XLinkHref(Node element)
    {
        foreach (Attr a in element.Attributes)
        {
            if (a.QualifiedName == "xlink:href")
            {
                return a.Value.ToString();
            }
        }

        return null;
    }

    private Document? SpriteFile(IResourceResolver resolver, string address, int waiter)
    {
        if (_spriteFiles.TryGetValue(address, out Document? known))
        {
            return known;
        }

        // Files that are missing count too, so that a page cannot have the host asked without end.
        if (!_spriteMissing.Contains(address) && _spriteFiles.Count + _spriteMissing.Count >= MaxSpriteFiles)
        {
            _tree.Diagnostics.Add(DiagnosticKind.LimitExceeded, "inline svg: the document names too many SVG files; the rest are not read");
            return null;
        }

        if (!resolver.TryGetSvg(address, out string? source) || source is null)
        {
            _spriteMissing.Add(address);
            _spriteWaiters.Add(waiter);
            return null;
        }

        _spriteMissing.Remove(address);
        if (source.Length > MaxSpriteFileChars || source.Length > MaxSpriteCharsPerDocument - _spriteChars)
        {
            _tree.Diagnostics.Add(DiagnosticKind.LimitExceeded, "inline svg: a referenced SVG file is over the size limit and is not read");
            return _spriteFiles[address] = null;
        }

        _spriteChars += source.Length;
        return _spriteFiles[address] = Document.Parse("<!DOCTYPE html><body>" + source);
    }

    /// <summary>
    /// Asks again for the SVG files that were not there when a <c>use</c> named them, and marks the svgs that waited when one is there now.
    /// </summary>
    internal bool SpriteFilesArrived(IResourceResolver resolver)
    {
        if (_spriteMissing.Count == 0)
        {
            return false;
        }

        bool arrived = false;
        foreach (string address in _spriteMissing)
        {
            arrived |= resolver.TryGetSvg(address, out string? source) && source is not null;
        }

        if (arrived)
        {
            foreach (int i in _spriteWaiters)
            {
                if (i == ReferenceWaiter)
                {
                    _tree.SvgDefsVersion++;
                }
                else if (i < _tree.Capacity && !_tree.IsFreeSlot(i) && _tree.ReplacedOf(i) == ReplacedKind.Svg)
                {
                    _tree.MarkStyleDirty(i);
                }
            }

            _spriteWaiters.Clear();
        }

        return arrived;
    }
}
