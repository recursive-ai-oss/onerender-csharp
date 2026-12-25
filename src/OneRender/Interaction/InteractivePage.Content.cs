using System.Text;
using OneRender.Forms;
using OneRender.Tree;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Editing;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    // The document the cascade is made for. It starts as the page's own document and, after each text or class change, is the next
    // snapshot: the same tree shape and node indices, with the new characters or class attribute. The page's own document (what hosts
    // hold node handles from) never changes, so handles, listeners, focus, hover and form state stay valid.
    private Document? _snapshot;

    private Document Snapshot => _snapshot ?? _page.Document;

    /// <summary>The element's text now: the characters of its text children, including changes made with <see cref="SetTextContent"/> (a <see cref="Node"/> handle still reads the text the page was created with).</summary>
    /// <param name="element">An element of the page.</param>
    /// <returns>The concatenated text of the element and its descendants (DOM <c>textContent</c>); empty for the null node.</returns>
    public string GetTextContent(Node element)
    {
        if (element.IsNull || !ReferenceEquals(element.Document, _page.Document))
        {
            return string.Empty;
        }

        Node live = Snapshot.GetNode(element.Index);
        Dictionary<int, string>? content = _page.ContentOverrides;
        if (_page.TextOverrides is not { Count: > 0 } overrides && content is not { Count: > 0 })
        {
            return live.TextContent ?? string.Empty;
        }

        var sb = new StringBuilder();
        if (!live.IsElement)
        {
            return live.TextContent ?? string.Empty;
        }

        // Preorder walk of the element's subtree without recursion; an element whose children were replaced contributes its new text
        // and its old children are skipped. A handle of a removed node reads the document as the page was created (it is not on the page).
        if (content is not null && content.TryGetValue(live.Index, out string? own))
        {
            return own;
        }

        Node n = live.FirstChild;
        while (!n.IsNull)
        {
            bool descend = false;
            if (n.Kind == NodeKind.Text)
            {
                sb.Append(_page.TextOverrides is { } o && o.TryGetValue(n.Index, out string? replaced) ? replaced : n.Data.ToString());
            }
            else if (n.IsElement)
            {
                if (content is not null && content.TryGetValue(n.Index, out string? replacement))
                {
                    sb.Append(replacement);
                }
                else
                {
                    descend = !n.FirstChild.IsNull;
                }
            }

            if (descend)
            {
                n = n.FirstChild;
                continue;
            }

            while (n.NextSibling.IsNull)
            {
                n = n.Parent;
                if (n.IsNull || n.Equals(live))
                {
                    return sb.ToString();
                }
            }

            n = n.NextSibling;
        }

        return sb.ToString();
    }

    /// <summary>The element's <c>class</c> attribute now, including changes made through this page.</summary>
    /// <param name="element">An element of the page.</param>
    /// <returns>The attribute's value; empty when absent or for the null node.</returns>
    public string GetClassName(Node element)
    {
        if (element.IsNull || !element.IsElement || !ReferenceEquals(element.Document, _page.Document))
        {
            return string.Empty;
        }

        return Snapshot.GetNode(element.Index).GetAttribute("class") ?? string.Empty;
    }

    /// <summary>
    /// Replaces the content of an element with a text, as setting <c>textContent</c> does (DOM Standard §4.4 "string replace all"): all
    /// the element's children go, and one text node holding the string takes their place, or nothing when the string is empty. The page
    /// restyles, lays out and repaints only what the change reaches. Focus, hover, scroll positions, form state and listeners of the
    /// nodes that stay are kept.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The result equals a page created from the equivalent HTML: geometry, display list and <see cref="GetTextContent"/>. An element
    /// with one text child that stays one text child is updated in place: the cascade does not read text, so the new characters are
    /// kept beside the document and shown without restyling, and once warm this allocates nothing when the new text fits the room the
    /// old text had. Any other change (an empty element, element children, several children, the empty string) builds the page again from
    /// the document with the children left out.
    /// </para>
    /// <para>
    /// Node handles: the page's <see cref="Node"/> handles stay valid. A handle of a node that was removed (a descendant of the
    /// element) still reads the document as it was created, but the node is no longer part of the page: it has no box, is never hit,
    /// focused or found by tab navigation, <see cref="GetTextContent"/> of it still reads its old text, and its text cannot be replaced.
    /// Listeners on removed nodes stay registered and never run. If the focused element was removed, focus moves to nothing (HTML
    /// focus fixup) and <c>blur</c> and <c>focusout</c> fire at it; a hovered element that was removed stops being hovered without
    /// leave events, and the element now under the pointer takes the hover. An open drop-down inside the removed content closes.
    /// </para>
    /// <para>
    /// Refused: <c>style</c>, <c>script</c>, <c>textarea</c>, <c>title</c>, <c>option</c>, <c>optgroup</c>, <c>select</c> and
    /// <c>template</c> elements and elements that are not HTML elements, because their children are not content that is laid out (they
    /// are a control's value, options, a style sheet or a script). When a style sheet uses <c>:empty</c> or <c>:has()</c> the cascade
    /// reads the element's children, which this edit cannot restyle; only the change of one text child into another text then works.
    /// </para>
    /// </remarks>
    /// <param name="element">An element of this page's document that is still part of the page.</param>
    /// <param name="text">The new text, not markup. May be empty, which leaves the element with no children.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns><see cref="InputOutcome.Relaid"/> when the content changed; <see cref="InputOutcome.None"/> when the element already held exactly that text.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is null.</exception>
    /// <exception cref="ArgumentException">The element is null, not an element, or belongs to another document.</exception>
    /// <exception cref="InvalidOperationException">The element is not an HTML element, is one of the refused elements above, was removed by an earlier change, the content holds a <c>style</c>, <c>link</c> or <c>script</c> element (their sheets and scripts would stay in force), or the style sheets read its children (see above).</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public InputOutcome SetTextContent(Node element, string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        CheckOwnElement(element);
        Node live = Snapshot.GetNode(element.Index);
        string tag = live.LocalName;
        if (tag is "style" or "script" or "textarea" or "title" or "option" or "optgroup" or "select" or "template")
        {
            throw new InvalidOperationException("The content of a <" + tag + "> element is not content that can be replaced this way.");
        }

        if (_mutable is not null)
        {
            return MutableEdit(element, MutableOp.SetText, null, text, cancellationToken);
        }

        if (live.Namespace != ElementNamespace.Html)
        {
            throw new InvalidOperationException("Only the content of HTML elements can be replaced this way.");
        }

        if (_page.IsRemoved(element))
        {
            throw new InvalidOperationException("The element was removed from the page by an earlier change.");
        }

        Dictionary<int, string>? content = _page.ContentOverrides;
        bool replacedBefore = content is not null && content.ContainsKey(element.Index);
        Node only = live.FirstChild;
        bool oneText = !only.IsNull && only.Kind == NodeKind.Text && only.NextSibling.IsNull;
        Dictionary<int, string>? overrides = _page.TextOverrides;
        if (oneText && !replacedBefore && text.Length > 0)
        {
            ReadOnlySpan<char> now = overrides is not null && overrides.TryGetValue(only.Index, out string? shown) ? shown : only.Data;
            if (now.SequenceEqual(text))
            {
                return InputOutcome.None;
            }

            if (UsesEmptySelector())
            {
                // A selector may read whether the element has text, so the cascade needs the edited snapshot; drop an older override of this node.
                overrides?.Remove(only.Index);
                return ApplyEdit(Edit.ReplaceText(only, text), element.Index, text, cancellationToken);
            }

            // The cascade does not read text, so the characters are kept beside the document (rebuilds read them from there) and the page
            // just shows them: no new snapshot, no restyle.
            InputOutcome fast = FlushStates(cancellationToken);
            (_page.TextOverrides ??= [])[only.Index] = text;
            fast |= ShowText(element.Index, text, cancellationToken);
            RefreshHover();
            return fast | FlushStates(cancellationToken);
        }

        // What the element holds now, to tell a no-op: the replacement, one equal text child, or nothing.
        if (replacedBefore)
        {
            if (string.Equals(content![element.Index], text, StringComparison.Ordinal))
            {
                return InputOutcome.None;
            }
        }
        else if (only.IsNull ? text.Length == 0 : oneText && (overrides is not null && overrides.TryGetValue(only.Index, out string? cur) ? cur : only.Data.ToString()).Equals(text, StringComparison.Ordinal))
        {
            return InputOutcome.None;
        }

        foreach (Node d in live.Descendants)
        {
            if (d.IsElement && d.Namespace == ElementNamespace.Html && d.LocalName is "style" or "link" or "script")
            {
                throw new InvalidOperationException("The content holds a <" + d.LocalName + "> element, which would take its style sheet or script with it.");
            }
        }

        if (UsesStructureSelector())
        {
            throw new InvalidOperationException("A style sheet uses :empty or :has(), which read the element's children; only one text child can be replaced by another text.");
        }

        InputOutcome outcome = FlushStates(cancellationToken);
        (_page.ContentOverrides ??= [])[element.Index] = text;
        DropStatesInRemovedContent();
        outcome |= ShowText(element.Index, text, cancellationToken);
        RefreshHover();

        // HTML "focus fixup": a focused element that was removed no longer renders and loses focus.
        if (!_focused.IsNull && !IsFocusableNode(_focused))
        {
            outcome |= SetFocus(default, FocusReason.Script, false);
        }

        return outcome | FlushStates(cancellationToken);
    }

    // Pointer, press and drag state that names a removed node is dropped; the hover is found again from the pointer afterwards.
    private void DropStatesInRemovedContent()
    {
        if (_page.IsRemoved(_hovered))
        {
            _hovered = default;
            MarkDirty();
        }

        if (_page.IsRemoved(_active))
        {
            _active = default;
            MarkDirty();
        }

        for (int i = 0; i < _downTarget.Length; i++)
        {
            if (_page.IsRemoved(_downTarget[i]))
            {
                _downTarget[i] = default;
            }
        }

        if (_page.IsRemoved(_lastDownNode))
        {
            _lastDownNode = default;
        }

        if (_page.IsRemoved(_dragRange))
        {
            _dragRange = default;
        }

        int open = _page.Form.OpenIndex;
        if (open >= 0 && _page.IsRemoved(_page.Document.GetNode(open)))
        {
            _page.Form.SetOpen(_page.Document.GetNode(open), false);
        }
    }

    private System.Collections.Generic.IReadOnlyList<StyleSheetInfo>? _scannedSheets;
    private bool _emptySelector;

    private bool UsesStructureSelector()
    {
        foreach (StyleSheetInfo info in _view.Sheets)
        {
            if (info.Sheet.Mentions(":empty") || info.Sheet.Mentions(":has("))
            {
                return true;
            }
        }

        return false;
    }

    // Whether any sheet has a `:empty` selector, the one thing in a cascade that reads whether an element has text.
    private bool UsesEmptySelector()
    {
        IReadOnlyList<StyleSheetInfo> sheets = _view.Sheets;
        if (!ReferenceEquals(_scannedSheets, sheets))
        {
            _scannedSheets = sheets;
            _emptySelector = false;
            foreach (StyleSheetInfo info in sheets)
            {
                if (info.Sheet.Mentions(":empty"))
                {
                    _emptySelector = true;
                    break;
                }
            }
        }

        return _emptySelector;
    }

    /// <summary>Sets the element's <c>class</c> attribute (<c>className</c>); the page restyles and relays out only what the new classes change.</summary>
    /// <param name="element">An element of this page's document.</param>
    /// <param name="className">The attribute's value; empty keeps an empty attribute.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns><see cref="InputOutcome.Relaid"/> when the attribute changed; <see cref="InputOutcome.None"/> when it already had that value.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="className"/> is null.</exception>
    /// <exception cref="ArgumentException">The element is null, not an element, or belongs to another document.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public InputOutcome SetClassName(Node element, string className, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(className);
        CheckOwnElement(element);
        if (_mutable is not null)
        {
            return MutableEdit(element, MutableOp.SetAttribute, "class", className, cancellationToken);
        }

        Node live = Snapshot.GetNode(element.Index);
        if (string.Equals(live.GetAttribute("class") ?? string.Empty, className, StringComparison.Ordinal) && live.HasAttribute("class"))
        {
            return InputOutcome.None;
        }

        return ApplyEdit(Edit.SetAttribute(live, "class", className), -1, null, cancellationToken);
    }

    /// <summary>Adds a class token to the element (<c>classList.add</c>); nothing happens when it is already there.</summary>
    /// <param name="element">An element of this page's document.</param>
    /// <param name="token">One class name: not empty, no ASCII white space.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns>What happened: <see cref="InputOutcome.Relaid"/> when the classes changed.</returns>
    /// <exception cref="ArgumentException">The element is invalid or the token is empty or holds white space.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public InputOutcome AddClass(Node element, string token, CancellationToken cancellationToken = default) =>
        ChangeClass(element, token, add: true, remove: false, cancellationToken);

    /// <summary>Removes a class token from the element (<c>classList.remove</c>); nothing happens when it is not there.</summary>
    /// <param name="element">An element of this page's document.</param>
    /// <param name="token">One class name: not empty, no ASCII white space.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns>What happened: <see cref="InputOutcome.Relaid"/> when the classes changed.</returns>
    /// <exception cref="ArgumentException">The element is invalid or the token is empty or holds white space.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public InputOutcome RemoveClass(Node element, string token, CancellationToken cancellationToken = default) =>
        ChangeClass(element, token, add: false, remove: true, cancellationToken);

    /// <summary>Adds the token when it is absent and removes it when present, or forces it on or off (<c>classList.toggle</c>).</summary>
    /// <param name="element">An element of this page's document.</param>
    /// <param name="token">One class name: not empty, no ASCII white space.</param>
    /// <param name="force">True to make sure the token is present, false to make sure it is absent, null (the default) to flip it.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns>What happened: <see cref="InputOutcome.Relaid"/> when the classes changed.</returns>
    /// <exception cref="ArgumentException">The element is invalid or the token is empty or holds white space.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public InputOutcome ToggleClass(Node element, string token, bool? force = null, CancellationToken cancellationToken = default)
    {
        CheckOwnElement(element);
        CheckToken(token);
        bool present = HasToken(Snapshot.GetNode(element.Index).GetAttribute("class"), token);
        bool want = force ?? !present;
        return ChangeClass(element, token, add: want, remove: !want, cancellationToken);
    }

    private InputOutcome ChangeClass(Node element, string token, bool add, bool remove, CancellationToken ct)
    {
        CheckOwnElement(element);
        CheckToken(token);
        if (_mutable is not null)
        {
            FlushPending();
        }

        Node live = Snapshot.GetNode(element.Index);
        string current = (_mutable is not null ? _snap!.ToMutable(element).GetAttribute("class") : live.GetAttribute("class")) ?? string.Empty;
        bool present = HasToken(current, token);
        if ((add && present) || (remove && !present))
        {
            return InputOutcome.None;
        }

        string next;
        if (add)
        {
            // DOM "ordered set serializer": the tokens in order, single-space separated.
            next = string.Join(' ', Tokens(current)) is { Length: > 0 } joined ? joined + " " + token : token;
        }
        else
        {
            // DOM "ordered set serializer": the remaining tokens in order, single-space separated.
            var sb = new StringBuilder(current.Length);
            foreach (string t in Tokens(current))
            {
                if (!t.Equals(token, StringComparison.Ordinal))
                {
                    sb.Append(sb.Length == 0 ? "" : " ").Append(t);
                }
            }

            next = sb.ToString();
        }

        if (_mutable is not null)
        {
            return MutableEdit(element, MutableOp.SetAttribute, "class", next, ct);
        }

        return ApplyEdit(Edit.SetAttribute(live, "class", next), -1, null, ct);
    }

    private static List<string> Tokens(string value)
    {
        var list = new List<string>();
        int i = 0;
        while (i < value.Length)
        {
            while (i < value.Length && IsAsciiSpace(value[i]))
            {
                i++;
            }

            int start = i;
            while (i < value.Length && !IsAsciiSpace(value[i]))
            {
                i++;
            }

            if (i > start)
            {
                string t = value.Substring(start, i - start);
                if (!list.Contains(t))
                {
                    list.Add(t);
                }
            }
        }

        return list;
    }

    private static bool HasToken(string? value, string token) => !string.IsNullOrEmpty(value) && Tokens(value).Contains(token);

    private static bool IsAsciiSpace(char c) => c is ' ' or '\t' or '\n' or '\f' or '\r';

    private static void CheckToken(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        if (token.Length == 0)
        {
            throw new ArgumentException("A class token cannot be empty.", nameof(token));
        }

        foreach (char c in token)
        {
            if (IsAsciiSpace(c))
            {
                throw new ArgumentException("A class token cannot contain white space.", nameof(token));
            }
        }
    }

    private void CheckOwnElement(Node element)
    {
        if (element.IsNull || !element.IsElement)
        {
            throw new ArgumentException("The node is not an element.", nameof(element));
        }

        if (!ReferenceEquals(element.Document, _page.Document))
        {
            throw new ArgumentException("The element belongs to another document.", nameof(element));
        }
    }

    /// <summary>An attribute's current value, including changes made through this page (DOM <c>getAttribute</c>).</summary>
    /// <param name="element">An element of the page.</param>
    /// <param name="name">The attribute name; compared as ASCII lower case, as HTML elements do.</param>
    /// <returns>The value, or null when the attribute is absent or the element is the null node.</returns>
    public string? GetAttribute(Node element, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (element.IsNull || !element.IsElement || !ReferenceEquals(element.Document, _page.Document))
        {
            return null;
        }

        return Snapshot.GetNode(element.Index).GetAttribute(AsciiLower(name));
    }

    /// <summary>
    /// Sets an attribute of an HTML element, as <c>setAttribute</c> does, and brings the page up to date. <c>class</c> takes the path of
    /// <see cref="SetClassName"/>. Every other attribute builds the page again from the edited document (the result is a page equal to one
    /// created from the equivalent HTML) and keeps focus, hover, scroll positions and listeners. See <c>docs/game-hosts.md</c> for what
    /// each kind of attribute does and costs.
    /// </summary>
    /// <remarks>
    /// <para>
    /// What follows from the new document: <c>disabled</c> (the control and, on a <c>fieldset</c>, its controls: focusability, tab order,
    /// clicks, <c>:disabled</c> styling and painting), <c>hidden</c>, <c>style</c>, <c>href</c>, <c>tabindex</c>, <c>inert</c>,
    /// <c>src</c>, <c>value</c>, <c>placeholder</c>, <c>min</c>, <c>max</c>, <c>step</c>, <c>size</c>, <c>multiple</c>, <c>selected</c>,
    /// <c>checked</c>, <c>readonly</c>, <c>maxlength</c>, <c>id</c>, <c>name</c>, <c>form</c>, <c>for</c> and the rest of the markup the engine reads.
    /// A focused element that stops being focusable loses focus (HTML focus fixup).
    /// </para>
    /// <para>
    /// Care: <c>checked</c>, <c>value</c> and <c>selected</c> are the control's default state. A control the user (or <c>SetChecked</c>,
    /// <c>SetValue</c>) has already changed keeps that state, as in a browser, so the attribute shows only when nothing changed it.
    /// <c>type</c> changes what kind of control an <c>input</c> is; the control's user-changed state is dropped, and the change is refused
    /// while the control has focus. <c>id</c>, <c>name</c>, <c>form</c> and <c>for</c> move controls between forms and radio groups, which
    /// the tab order and arrow keys follow.
    /// </para>
    /// <para>
    /// Refused with <see cref="InvalidOperationException"/>: elements that are not HTML elements (inline SVG), and <c>link</c>,
    /// <c>style</c>, <c>script</c>, <c>base</c>, <c>meta</c>, <c>template</c> and <c>head</c> elements, whose attributes load or change
    /// style sheets and base addresses. Refused with <see cref="ArgumentException"/>: an empty or malformed attribute name.
    /// </para>
    /// </remarks>
    /// <param name="element">An HTML element of this page's document.</param>
    /// <param name="name">The attribute name (ASCII letters, digits, <c>-</c>, <c>_</c>, <c>:</c> and <c>.</c>); lower-cased.</param>
    /// <param name="value">The value; may be empty (a boolean attribute is set with an empty value).</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns><see cref="InputOutcome.Relaid"/> when the attribute changed; <see cref="InputOutcome.None"/> when it already had that value.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The element is invalid or the name is malformed.</exception>
    /// <exception cref="InvalidOperationException">The element or attribute is refused, or the value cannot be written to the document.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public InputOutcome SetAttribute(Node element, string name, string value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        string lower = CheckAttributeEdit(element, name);
        if (lower == "class")
        {
            return SetClassName(element, value, cancellationToken);
        }

        if (_mutable is not null)
        {
            return MutableEdit(element, MutableOp.SetAttribute, lower, value, cancellationToken);
        }

        Node live = Snapshot.GetNode(element.Index);
        if (live.HasAttribute(lower) && string.Equals(live.GetAttribute(lower), value, StringComparison.Ordinal))
        {
            return InputOutcome.None;
        }

        BeforeAttributeEdit(element, lower);
        return ApplyEdit(Edit.SetAttribute(live, lower, value), -1, null, cancellationToken, rebuild: !PatchesInPlace(lower), () => RefreshSession(element));
    }

    /// <summary>Removes an attribute of an HTML element, as <c>removeAttribute</c> does; see <see cref="SetAttribute"/> for what follows and what is refused.</summary>
    /// <param name="element">An HTML element of this page's document.</param>
    /// <param name="name">The attribute name; lower-cased.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns><see cref="InputOutcome.Relaid"/> when the attribute was removed; <see cref="InputOutcome.None"/> when it was absent.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The element is invalid or the name is malformed.</exception>
    /// <exception cref="InvalidOperationException">The element or attribute is refused.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public InputOutcome RemoveAttribute(Node element, string name, CancellationToken cancellationToken = default)
    {
        string lower = CheckAttributeEdit(element, name);
        if (_mutable is not null)
        {
            return MutableEdit(element, MutableOp.RemoveAttribute, lower, null, cancellationToken);
        }

        Node live = Snapshot.GetNode(element.Index);
        if (!live.HasAttribute(lower))
        {
            return InputOutcome.None;
        }

        BeforeAttributeEdit(element, lower);
        return ApplyEdit(Edit.RemoveAttribute(live, lower), -1, null, cancellationToken, rebuild: !PatchesInPlace(lower), () => RefreshSession(element));
    }

    // Attributes whose effect reaches the page only through the cascade, so the changed elements are restyled in place. The rest
    // (anything a control or replaced element reads when its boxes are made) build the page again from the edited document.
    private static bool PatchesInPlace(string lower) => lower is "class" or "disabled" or "style" or "hidden" or "title" or "tabindex" or "href" or "role" or "lang";

    private string CheckAttributeEdit(Node element, string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        CheckOwnElement(element);
        if (name.Length == 0 || name.Length > 128)
        {
            throw new ArgumentException("The attribute name must be 1 to 128 characters.", nameof(name));
        }

        foreach (char c in name)
        {
            bool ok = c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_' or ':' or '.';
            if (!ok)
            {
                throw new ArgumentException("The attribute name has a character that is not allowed: letters, digits, '-', '_', ':' and '.'.", nameof(name));
            }
        }

        Node live = Snapshot.GetNode(element.Index);
        if (live.Namespace != ElementNamespace.Html)
        {
            throw new InvalidOperationException("Only the attributes of HTML elements can be edited.");
        }

        if (live.LocalName is "link" or "style" or "script" or "base" or "meta" or "template" or "head")
        {
            throw new InvalidOperationException("The attributes of <" + live.LocalName + "> elements load or change style sheets and base addresses and cannot be edited.");
        }

        return AsciiLower(name);
    }

    // A control that becomes another kind of control starts again: what the user changed in it no longer applies.
    private void BeforeAttributeEdit(Node element, string lower)
    {
        if (lower != "type" || !FocusRules.IsHtml(element, "input"))
        {
            return;
        }

        if (_focused.Equals(element) || _editElement.Equals(element))
        {
            throw new InvalidOperationException("The type of a focused control cannot be changed; blur it first.");
        }

        _page.Form.ClearElement(element);
        if (_live is not null)
        {
            Node inSnapshot = InSnapshot(element);
            _live.ApplyFormState([FormStateChange.Checked(inSnapshot, null), FormStateChange.Indeterminate(inSnapshot, null)]);
            _viewStale = true;
        }
    }

    // A text control the user has not changed follows its value attribute (HTML: the dirty value flag is false); one they changed keeps
    // its text. Either way the attributes the session reads (placeholder, readonly, maxlength) are read again.
    private void RefreshSession(Node element)
    {
        if (!_page.Form.TryGetText(element, out TextEditSession? s))
        {
            return;
        }

        ControlKind kind = HtmlFrontEnd.Classify(element);
        if (s.DocumentValue is null && !s.FedCascade && s.Editor.Text.SequenceEqual(s.Initial))
        {
            s.Editor.SetValue(HtmlFrontEnd.InitialValue(element, kind));
            s.Editor.Select(0, 0);
            s.Initial = s.Editor.Text.ToString();
            s.CascadeEmpty = s.Editor.Length == 0;
        }

        s.Placeholder = HtmlFrontEnd.PlaceholderOf(element, kind);
        ReadControlAttributes(element, s);
        s.RebuildDisplay();
        _page.Form.SetText(element, s);
    }

    private static string AsciiLower(string s)
    {
        foreach (char c in s)
        {
            if (c is >= 'A' and <= 'Z')
            {
                return string.Create(s.Length, s, static (span, src) =>
                {
                    for (int i = 0; i < src.Length; i++)
                    {
                        char ch = src[i];
                        span[i] = ch is >= 'A' and <= 'Z' ? (char)(ch + 32) : ch;
                    }
                });
            }
        }

        return s;
    }

    private enum MutableOp { SetAttribute, RemoveAttribute, SetText }

    // On a page that follows a mutable document the document is the one place edits are made: an edit through the page's own methods goes to
    // the mutable node, and the page takes it with the next flush like any other change (two writers would leave the snapshots disagreeing).
    private InputOutcome MutableEdit(Node element, MutableOp op, string? name, string? value, CancellationToken ct)
    {
        FlushPending();
        MutableNode m = _snap!.ToMutable(element);
        switch (op)
        {
            case MutableOp.SetAttribute:
                if (m.HasAttribute(name!) && string.Equals(m.GetAttribute(name!), value, StringComparison.Ordinal))
                {
                    return InputOutcome.None;
                }

                m.SetAttribute(name!, value!);
                break;
            case MutableOp.RemoveAttribute:
                if (!m.RemoveAttribute(name!))
                {
                    return InputOutcome.None;
                }

                break;
            default:
                // Equal characters are a no-op only when the element already holds just that text: "Hello <b>world</b>" replaced by
                // "Hello world" still loses its <b> (DOM textContent setter replaces all children).
                MutableNode first = m.FirstChild;
                bool same = first.IsNull ? value!.Length == 0 : first.Kind == NodeKind.Text && first.NextSibling.IsNull
                    && string.Equals(m.TextContent, value, StringComparison.Ordinal);
                if (same)
                {
                    return InputOutcome.None;
                }

                m.SetTextContent(value!);
                break;
        }

        return FlushMutation(ct);
    }

    // Applies one edit to the cascade's snapshot, restyles from what the edit reaches, and updates the page from it.
    private InputOutcome ApplyEdit(Edit edit, int textElement, string? text, CancellationToken ct, bool rebuild = false, Action? afterSnapshot = null)
    {
        // The page must show the view the edit starts from, or ChangedElements would not say what differs from the screen.
        InputOutcome outcome = FlushStates(ct);
        Document before = Snapshot;
        EditResult result = before.Apply([edit], null, ct);
        if (!result.Succeeded || result.Document is null)
        {
            throw new InvalidOperationException(result.Failure ?? "The edit could not be applied.");
        }

        if (result.Document.NodeCount != before.NodeCount || result.Changes!.Added.Count != 0 || result.Changes.Removed.Count != 0)
        {
            throw new InvalidOperationException("The edit would change the shape of the document.");
        }

        // The edit starts from the cascade as it stands (hover, focus and form state included); the live cascade is made again from the result.
        DocumentStyles view = DocumentStylesEditing.Restyle(CurrentView(), result, ct).Styles;
        _snapshot = result.Document;
        DocumentSnapshots.Set(_page.Document, result.Document);
        _view = view;
        _live = null;
        _viewStale = false;
        afterSnapshot?.Invoke();
        outcome |= ShowStyles(view, false, true, textElement, text, ct, rebuild);
        // The content may have moved under a stationary pointer, as after a scroll: boundary events and :hover follow, as in a browser.
        RefreshHover();

        // HTML "focus fixup": a focused element that stopped being focusable (disabled, hidden, inert, no longer rendered) loses focus.
        if (!_focused.IsNull && !IsFocusableNode(_focused))
        {
            outcome |= SetFocus(default, FocusReason.Script, false);
        }

        return outcome | FlushStates(ct);
    }

    /// <summary>
    /// Tells the page that an image it could not show before is available now, or that the host chose another image, canvas bitmap or video frame for
    /// an element (<see cref="Painting.IImageSource.TryGetElementSource"/>, <see cref="Painting.IImageSource.TryGetCanvas"/>): the host's
    /// image source is asked again for every image and canvas, so a late image gets its natural size, a broken-image box with alt text
    /// becomes the image (HTML §4.8.4.3, §15.4.3). An img whose used size does not depend on the file (width and height given by style or
    /// attributes) is only painted again: nothing is laid out. Other images whose answer changed are made and laid out again, and the whole
    /// page only when an image a style uses (<c>list-style-image</c>, <c>content</c>) changed, or it holds image shapes, objects, embeds or
    /// image buttons. One call takes every image that has arrived, so call it once for many. The result equals a fresh page; scroll
    /// positions, focus and form state are kept. When only the pixels behind a handle changed, repaint instead and
    /// use <see cref="LivePage.InvalidateImage(Painting.ImageHandle)"/> or the damage of your display list: nothing is laid out.
    /// </summary>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns><see cref="InputOutcome.Relaid"/>; <see cref="Generation"/> has moved, so paint again.</returns>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public InputOutcome ImageAvailable(CancellationToken cancellationToken = default)
    {
        InputOutcome outcome = FlushStates(cancellationToken);
        _imageArrivals++;
        HtmlPage before = _page;
        if (!DisableInPlaceRestyle && before.TryImagesAvailable(new StyleSource(CurrentView()), cancellationToken, out bool relaid))
        {
            _generation++;
            _imagesArrived = true;
            _visualEvents++;
            if (!relaid)
            {
                return outcome | InputOutcome.Relaid;
            }

            _hits.Invalidate();
            SettleContainers(cancellationToken);
            return outcome | InputOutcome.Relaid | ClampScrollPositions();
        }

        outcome |= Rebuild(cancellationToken);
        _page.Scroll.Remap(before.Styled, _page.Styled);
        return outcome;
    }
}
