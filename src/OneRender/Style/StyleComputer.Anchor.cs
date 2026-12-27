using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

// Parsing of CSS Anchor Positioning 1: anchor-name, anchor-scope, position-anchor, position-area, position-try-fallbacks, position-try-order,
// position-visibility, and the anchor() / anchor-size() functions in the inset, sizing and margin properties.
internal sealed partial class StyleComputer
{
    private const int MaxAnchorDepth = 16;
    private const int MaxAnchorNames = 64;
    private const int MaxTryOptions = 32;

    private int _anchorNodes;
    private bool _anchorCenterParsed;

    private AnchorStyle EditAnchor()
    {
        AnchorStyle a = (_r.AnchorData ?? AnchorStyle.Default).Clone();
        _r.AnchorData = a;
        return a;
    }

    private void FinishAnchor()
    {
        if (_r.AnchorData is { } a && a.Equals(AnchorStyle.Default))
        {
            _r.AnchorData = null;
        }
    }

    // ---- anchor() and anchor-size() in lengths ----

    /// <summary>
    /// A declaration of an inset, sizing or margin property. When its value holds an anchor function the expression goes into the style's
    /// anchor data and the property keeps its initial length until layout can tell where the anchors are; returns false when it is not
    /// such a declaration (the caller parses an ordinary length) and sets <paramref name="valid"/> to the verdict when it is.
    /// </summary>
    private bool TryApplyAnchorLength(PropertyId id, ComponentValueList v, out bool valid)
    {
        valid = false;
        AnchorSlot? maybe = AnchorStyle.SlotOf(id);
        if (maybe is not { } slot)
        {
            return false;
        }

        if (v.Raw.IndexOf("anchor", StringComparison.OrdinalIgnoreCase) < 0)
        {
            if (_r.AnchorData?.Exprs is not null && _r.AnchorData.Exprs[(int)slot] is not null)
            {
                EditAnchor().SetExpr(slot, null);
                FinishAnchor();
            }

            return false;
        }

        _anchorNodes = 0;
        var toks = new List<ComponentValue>();
        foreach (ComponentValue cv in v)
        {
            if (!cv.IsWhitespace)
            {
                toks.Add(cv);
                if (toks.Count > MaxParts)
                {
                    return true;
                }
            }
        }

        int i = 0;
        AnchorExpr? e = ParseAnchorSum(toks, ref i, 0, toks.Count, id);
        if (e is null || i != toks.Count || !ContainsAnchorFunction(e))
        {
            return true;
        }

        // anchor() belongs to the inset properties only (§3.2); anchor-size() is also allowed in sizes and margins (§5.1).
        if (!IsInsetSlot(slot) && ContainsKind(e, AnchorExpr.K.Anchor))
        {
            return true;
        }

        e.SetTree(DeclaringTree(id));
        EditAnchor().SetExpr(slot, e);
        Assign(ref _r, id, slot is AnchorSlot.MaxWidth or AnchorSlot.MaxHeight ? Length.None : slot >= AnchorSlot.MarginTop ? Length.Zero : Length.Auto);
        valid = true;
        return true;
    }

    private static bool IsInsetSlot(AnchorSlot s) => s <= AnchorSlot.Left;

    private static bool ContainsAnchorFunction(AnchorExpr e) => ContainsKind(e, AnchorExpr.K.Anchor) || ContainsKind(e, AnchorExpr.K.AnchorSize);

    private static bool ContainsKind(AnchorExpr e, AnchorExpr.K k)
    {
        if (e.Kind == k)
        {
            return true;
        }

        foreach (AnchorExpr a in e.Args)
        {
            if (ContainsKind(a, k))
            {
                return true;
            }
        }

        return e.Fallback is not null && ContainsKind(e.Fallback, k);
    }

    // sum := product (('+' | '-') product)*
    private AnchorExpr? ParseAnchorSum(List<ComponentValue> t, ref int i, int depth, int end, PropertyId owner)
    {
        AnchorExpr? left = ParseAnchorProduct(t, ref i, depth, end, owner);
        while (left is not null && i < end && IsDelim(t[i], '+', '-'))
        {
            bool plus = t[i].Raw[0] == '+';
            i++;
            AnchorExpr? right = ParseAnchorProduct(t, ref i, depth, end, owner);
            if (right is null || ++_anchorNodes > AnchorExpr.MaxNodes)
            {
                return null;
            }

            left = new AnchorExpr { Kind = plus ? AnchorExpr.K.Add : AnchorExpr.K.Sub, Args = [left, right] };
        }

        return left;
    }

    private AnchorExpr? ParseAnchorProduct(List<ComponentValue> t, ref int i, int depth, int end, PropertyId owner)
    {
        AnchorExpr? left = ParseAnchorUnary(t, ref i, depth, end, owner);
        while (left is not null && i < end && IsDelim(t[i], '*', '/'))
        {
            bool mul = t[i].Raw[0] == '*';
            i++;
            AnchorExpr? right = ParseAnchorUnary(t, ref i, depth, end, owner);
            if (right is null || ++_anchorNodes > AnchorExpr.MaxNodes)
            {
                return null;
            }

            left = new AnchorExpr { Kind = mul ? AnchorExpr.K.Mul : AnchorExpr.K.Div, Args = [left, right] };
        }

        return left;
    }

    private static bool IsDelim(ComponentValue p, char a, char b) =>
        p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.Delim && p.Raw.Length == 1 && (p.Raw[0] == a || p.Raw[0] == b);

    private static List<ComponentValue> Flatten(ComponentValueList l)
    {
        var r = new List<ComponentValue>();
        foreach (ComponentValue c in l)
        {
            if (!c.IsWhitespace)
            {
                r.Add(c);
            }
        }

        return r;
    }

    private AnchorExpr? ParseAnchorUnary(List<ComponentValue> t, ref int i, int depth, int end, PropertyId owner)
    {
        if (i >= end || depth > MaxAnchorDepth || ++_anchorNodes > AnchorExpr.MaxNodes)
        {
            return null;
        }

        ComponentValue p = t[i++];
        if (p.Kind == ComponentValueKind.Function)
        {
            if (p.IsFunctionNamed("anchor"))
            {
                return ParseAnchorCall(p, depth, owner, size: false);
            }

            if (p.IsFunctionNamed("anchor-size"))
            {
                return ParseAnchorCall(p, depth, owner, size: true);
            }

            bool calc = p.IsFunctionNamed("calc") || p.IsFunctionNamed("-webkit-calc");
            bool min = p.IsFunctionNamed("min"), max = p.IsFunctionNamed("max"), clamp = p.IsFunctionNamed("clamp");
            if (!calc && !min && !max && !clamp)
            {
                return null;
            }

            List<ComponentValue> inner = Flatten(p.Children);
            if (calc)
            {
                int j = 0;
                AnchorExpr? e = ParseAnchorSum(inner, ref j, depth + 1, inner.Count, owner);
                return e is not null && j == inner.Count ? e : null;
            }

            var args = new List<AnchorExpr>();
            int k = 0;
            while (true)
            {
                AnchorExpr? a = ParseAnchorSum(inner, ref k, depth + 1, inner.Count, owner);
                if (a is null)
                {
                    return null;
                }

                args.Add(a);
                if (k >= inner.Count)
                {
                    break;
                }

                if (inner[k].Kind != ComponentValueKind.Token || inner[k].Token.Kind != CssTokenKind.Comma)
                {
                    return null;
                }

                k++;
                if (args.Count > 32)
                {
                    return null;
                }
            }

            if (clamp ? args.Count != 3 : args.Count < 1)
            {
                return null;
            }

            return new AnchorExpr { Kind = clamp ? AnchorExpr.K.Clamp : min ? AnchorExpr.K.Min : AnchorExpr.K.Max, Args = args.ToArray() };
        }

        if (p.Kind == ComponentValueKind.Token)
        {
            switch (p.Token.Kind)
            {
                case CssTokenKind.Number:
                    return AnchorExpr.Leaf(AnchorExpr.K.Number, p.Token.NumberValue);
                case CssTokenKind.Percentage:
                    return AnchorExpr.Leaf(AnchorExpr.K.Percent, p.Token.NumberValue);
                case CssTokenKind.Dimension:
                {
                    if (!CssQuantity.TryParse(ListOf(p), QuantityKinds.Length | QuantityKinds.UnitlessZeroLength, out CssQuantity q) || q.IsPercentage)
                    {
                        return null;
                    }

                    return AnchorExpr.Leaf(AnchorExpr.K.Px, Px(q, in _ctx));
                }

                default:
                    return null;
            }
        }

        // A parenthesised block inside calc().
        if (p.Kind == ComponentValueKind.SimpleBlock && p.Token.Kind == CssTokenKind.LeftParen)
        {
            List<ComponentValue> inner = Flatten(p.Children);
            int j = 0;
            AnchorExpr? e = ParseAnchorSum(inner, ref j, depth + 1, inner.Count, owner);
            return e is not null && j == inner.Count ? e : null;
        }

        return null;
    }

    private AnchorExpr? ParseAnchorCall(ComponentValue fn, int depth, PropertyId owner, bool size)
    {
        List<ComponentValue> a = Flatten(fn.Children);
        int comma = a.FindIndex(static c => c.Kind == ComponentValueKind.Token && c.Token.Kind == CssTokenKind.Comma);
        int headEnd = comma < 0 ? a.Count : comma;
        string? name = null;
        int sideIndex = -1;
        for (int k = 0; k < headEnd; k++)
        {
            ComponentValue c = a[k];
            if (IsIdent(c) && c.Raw.Length > 2 && c.Raw[0] == '-' && c.Raw[1] == '-')
            {
                if (name is not null)
                {
                    return null;
                }

                name = c.Raw.ToString();
            }
            else if (sideIndex < 0)
            {
                sideIndex = k;
            }
            else
            {
                return null;
            }
        }

        var e = new AnchorExpr { Kind = size ? AnchorExpr.K.AnchorSize : AnchorExpr.K.Anchor, Name = name };
        if (size)
        {
            if (sideIndex >= 0)
            {
                if (!IsIdent(a[sideIndex]))
                {
                    return null;
                }

                int w = WordIndex(a[sideIndex].Raw, AnchorExpr.SizeWords);
                if (w <= 0)
                {
                    return null;
                }

                e.Size = (AnchorSizeKind)w;
            }
        }
        else
        {
            if (sideIndex < 0)
            {
                return null;
            }

            ComponentValue s = a[sideIndex];
            if (s.Kind == ComponentValueKind.Token && s.Token.Kind == CssTokenKind.Percentage)
            {
                e.Side = AnchorSideKind.Percent;
                e.Value = s.Token.NumberValue;
            }
            else if (IsIdent(s))
            {
                int w = WordIndex(s.Raw, AnchorExpr.SideWords);
                if (w < 0)
                {
                    return null;
                }

                if (w == (int)AnchorSideKind.Percent)
                {
                    e.Side = AnchorSideKind.Percent;
                    e.Value = 50;
                }
                else
                {
                    e.Side = (AnchorSideKind)w;
                }
            }
            else
            {
                return null;
            }
        }

        if (comma >= 0)
        {
            List<ComponentValue> rest = a.GetRange(comma + 1, a.Count - comma - 1);
            if (rest.Count == 0)
            {
                return null;
            }

            int j = 0;
            AnchorExpr? fb = ParseAnchorSum(rest, ref j, depth + 1, rest.Count, owner);
            if (fb is null || j != rest.Count)
            {
                return null;
            }

            e.Fallback = fb;
        }

        return e;
    }

    // ---- the properties ----

    private static readonly string[] AreaWordsPlain =
    [
        "left", "right", "top", "bottom", "x-start", "x-end", "y-start", "y-end", "block-start", "block-end", "inline-start", "inline-end", "start", "end",
    ];

    // There is no source while a declaration is only being validated.
    private int DeclaringTree(PropertyId id) => _source is { } source ? source.TreeOf(id) : 0;

    private bool ApplyAnchor(PropertyId id, ComponentValueList v)
    {
        switch (id)
        {
            case PropertyId.AnchorName:
            {
                if (IsWord(v, "none"))
                {
                    EditAnchor().Names = null;
                    FinishAnchor();
                    return true;
                }

                if (!ParseDashedList(v, out string[]? names))
                {
                    return false;
                }

                AnchorStyle named = EditAnchor();
                named.Names = names;
                named.NameTree = DeclaringTree(id);
                return true;
            }

            case PropertyId.AnchorScope:
            {
                if (IsWord(v, "none"))
                {
                    AnchorStyle a0 = EditAnchor();
                    a0.ScopeKind = 0;
                    a0.ScopeNames = null;
                    FinishAnchor();
                    return true;
                }

                if (IsWord(v, "all"))
                {
                    AnchorStyle a1 = EditAnchor();
                    a1.ScopeKind = 1;
                    a1.ScopeNames = null;
                    a1.ScopeTree = DeclaringTree(id);
                    return true;
                }

                if (!ParseDashedList(v, out string[]? names))
                {
                    return false;
                }

                AnchorStyle a2 = EditAnchor();
                a2.ScopeKind = 2;
                a2.ScopeNames = names;
                a2.ScopeTree = DeclaringTree(id);
                return true;
            }

            case PropertyId.PositionAnchor:
            {
                if (!SinglePart(v, out ComponentValue p) || !IsIdent(p))
                {
                    return false;
                }

                ReadOnlySpan<char> t = p.Raw;
                byte kind;
                string? aname = null;
                if (t.Equals("normal", StringComparison.OrdinalIgnoreCase))
                {
                    kind = 0;
                }
                else if (t.Equals("none", StringComparison.OrdinalIgnoreCase))
                {
                    kind = 1;
                }
                else if (t.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    kind = 2;
                }
                else if (t.Equals("match-parent", StringComparison.OrdinalIgnoreCase))
                {
                    kind = 4;
                }
                else if (t.Length > 2 && t[0] == '-' && t[1] == '-')
                {
                    kind = 3;
                    aname = t.ToString();
                }
                else
                {
                    return false;
                }

                AnchorStyle a = EditAnchor();
                a.AnchorKind = kind;
                a.AnchorName = aname;
                a.AnchorTree = kind == 3 ? DeclaringTree(id) : 0;
                FinishAnchor();
                return true;
            }

            case PropertyId.PositionArea:
            {
                if (IsWord(v, "none"))
                {
                    EditAnchor().Area = PositionAreaSpec.None;
                    FinishAnchor();
                    return true;
                }

                if (!ParsePositionArea(v, out PositionAreaSpec area))
                {
                    return false;
                }

                EditAnchor().Area = area;
                return true;
            }

            case PropertyId.PositionTryFallbacks:
                return ParseTryFallbacks(v);
            case PropertyId.PositionTryOrder:
            {
                if (!Word(v, ["normal", "most-width", "most-height", "most-block-size", "most-inline-size"], out int k))
                {
                    return false;
                }

                EditAnchor().TryOrder = (byte)k;
                FinishAnchor();
                return true;
            }

            case PropertyId.PositionVisibility:
            {
                int n = SplitParts(v);
                if (n < 1 || n > 3)
                {
                    return false;
                }

                byte flags = 0;
                bool always = false;
                for (int k = 0; k < n; k++)
                {
                    if (!IsIdentPart(_parts[k], out ReadOnlySpan<char> w))
                    {
                        return false;
                    }

                    byte f;
                    if (w.Equals("always", StringComparison.OrdinalIgnoreCase))
                    {
                        always = true;
                        continue;
                    }

                    if (w.Equals("anchor-valid", StringComparison.OrdinalIgnoreCase) || w.Equals("anchors-valid", StringComparison.OrdinalIgnoreCase))
                    {
                        f = AnchorStyle.VisAnchorValid;
                    }
                    else if (w.Equals("anchor-visible", StringComparison.OrdinalIgnoreCase) || w.Equals("anchors-visible", StringComparison.OrdinalIgnoreCase))
                    {
                        f = AnchorStyle.VisAnchorVisible;
                    }
                    else if (w.Equals("no-overflow", StringComparison.OrdinalIgnoreCase))
                    {
                        f = AnchorStyle.VisNoOverflow;
                    }
                    else
                    {
                        return false;
                    }

                    if ((flags & f) != 0)
                    {
                        return false;
                    }

                    flags |= f;
                }

                if (always && n != 1)
                {
                    return false;
                }

                EditAnchor().Visibility = flags;
                FinishAnchor();
                return true;
            }

            default:
                return false;
        }
    }

    private static bool ParseDashedList(ComponentValueList v, out string[]? names)
    {
        names = null;
        var list = new List<string>();
        bool expectName = true;
        foreach (ComponentValue cv in v)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (expectName)
            {
                if (!IsIdent(cv) || cv.Raw.Length <= 2 || cv.Raw[0] != '-' || cv.Raw[1] != '-' || list.Count >= MaxAnchorNames)
                {
                    return false;
                }

                list.Add(cv.Raw.ToString());
                expectName = false;
            }
            else
            {
                if (cv.Kind != ComponentValueKind.Token || cv.Token.Kind != CssTokenKind.Comma)
                {
                    return false;
                }

                expectName = true;
            }
        }

        if (expectName || list.Count == 0)
        {
            return false;
        }

        names = list.ToArray();
        return true;
    }

    // ---- position-area ----

    private static bool TryAreaKeyword(ReadOnlySpan<char> w, out AreaKeyword kw, out char family)
    {
        kw = default;
        family = 'n';
        if (w.Equals("center", StringComparison.OrdinalIgnoreCase))
        {
            kw = new AreaKeyword(AreaKeyword.AxisAny, false, false, AreaKeyword.Center);
            return true;
        }

        if (w.Equals("span-all", StringComparison.OrdinalIgnoreCase))
        {
            kw = new AreaKeyword(AreaKeyword.AxisAny, false, false, AreaKeyword.SpanAll);
            return true;
        }

        bool span = false, self = false;
        if (w.StartsWith("span-", StringComparison.OrdinalIgnoreCase))
        {
            span = true;
            w = w[5..];
        }

        if (w.StartsWith("self-", StringComparison.OrdinalIgnoreCase))
        {
            self = true;
            w = w[5..];
        }

        int idx = WordIndex(w, AreaWordsPlain);
        if (idx < 0)
        {
            return false;
        }

        byte axis;
        bool physical = false;
        byte pos;
        switch (idx)
        {
            case 0: case 1: axis = AreaKeyword.AxisX; physical = true; pos = (byte)(idx == 0 ? 0 : 1); family = 'x'; break;
            case 2: case 3: axis = AreaKeyword.AxisY; physical = true; pos = (byte)(idx == 2 ? 0 : 1); family = 'y'; break;
            case 4: case 5: axis = AreaKeyword.AxisX; pos = (byte)(idx - 4); family = 'x'; break;
            case 6: case 7: axis = AreaKeyword.AxisY; pos = (byte)(idx - 6); family = 'y'; break;
            case 8: case 9: axis = AreaKeyword.AxisBlock; pos = (byte)(idx - 8); family = 'b'; break;
            case 10: case 11: axis = AreaKeyword.AxisInline; pos = (byte)(idx - 10); family = 'i'; break;
            default: axis = AreaKeyword.AxisAny; pos = (byte)(idx - 12); family = 'g'; break;
        }

        if (physical && self)
        {
            return false; // left, right, top and bottom have no self- forms
        }

        if (span)
        {
            pos = pos == 0 ? AreaKeyword.SpanStart : AreaKeyword.SpanEnd;
        }

        kw = new AreaKeyword(axis, physical, self, pos);
        return true;
    }

    private bool ParsePositionArea(ComponentValueList v, out PositionAreaSpec area)
    {
        area = default;
        int n = SplitParts(v);
        if (n is < 1 or > 2)
        {
            return false;
        }

        return ParsePositionAreaParts(_parts, n, out area);
    }

    private static bool ParsePositionAreaParts(ComponentValue[] parts, int n, out PositionAreaSpec area)
    {
        area = default;
        AreaKeyword k1 = default, k2 = default;
        char f1 = 'n', f2 = 'n';
        if (!IsIdentPartStatic(parts[0], out ReadOnlySpan<char> w1) || !TryAreaKeyword(w1, out k1, out f1))
        {
            return false;
        }

        if (n == 2)
        {
            if (!IsIdentPartStatic(parts[1], out ReadOnlySpan<char> w2) || !TryAreaKeyword(w2, out k2, out f2))
            {
                return false;
            }

            if (f1 != 'n' && f2 != 'n')
            {
                bool ok = (f1, f2) switch
                {
                    ('x', 'y') or ('y', 'x') => true,
                    ('b', 'i') or ('i', 'b') => k1.Self == k2.Self,
                    ('g', 'g') => k1.Self == k2.Self,
                    _ => false,
                };
                if (!ok)
                {
                    return false;
                }
            }
        }
        else
        {
            // One keyword: an unambiguous one pairs with span-all, an ambiguous one with itself.
            if (f1 is 'x' or 'y' or 'b' or 'i')
            {
                k2 = new AreaKeyword(AreaKeyword.AxisAny, false, false, AreaKeyword.SpanAll);
            }
            else
            {
                k2 = k1;
            }
        }

        area = new PositionAreaSpec(true, k1, k2);
        return true;
    }

    private static bool IsIdentPartStatic(ComponentValue part, out ReadOnlySpan<char> text)
    {
        if (part.Kind == ComponentValueKind.Token && part.Token.Kind == CssTokenKind.Ident)
        {
            text = part.Raw;
            return true;
        }

        text = default;
        return false;
    }

    // ---- position-try ----

    private bool ParseTryFallbacks(ComponentValueList v)
    {
        if (IsWord(v, "none"))
        {
            EditAnchor().Fallbacks = null;
            FinishAnchor();
            return true;
        }

        var options = new List<TryOption>();
        var entry = new List<ComponentValue>();
        bool pending = false;
        foreach (ComponentValue cv in v)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (cv.Kind == ComponentValueKind.Token && cv.Token.Kind == CssTokenKind.Comma)
            {
                if (!TryEntry(entry, options))
                {
                    return false;
                }

                entry.Clear();
                pending = false;
                continue;
            }

            entry.Add(cv);
            pending = true;
        }

        if (!pending || !TryEntry(entry, options) || options.Count > MaxTryOptions)
        {
            return false;
        }

        EditAnchor().Fallbacks = options.ToArray();
        return true;
    }

    private static bool TryEntry(List<ComponentValue> entry, List<TryOption> options)
    {
        if (entry.Count == 0 || options.Count >= MaxTryOptions)
        {
            return false;
        }

        // <dashed-ident> || <try-tactic>+ , or a <position-area>.
        string? name = null;
        var tactics = new List<byte>();
        bool tacticsOnly = true;
        foreach (ComponentValue c in entry)
        {
            if (!IsIdent(c))
            {
                return false;
            }

            ReadOnlySpan<char> w = c.Raw;
            if (w.Length > 2 && w[0] == '-' && w[1] == '-')
            {
                if (name is not null)
                {
                    return false;
                }

                name = w.ToString();
                continue;
            }

            int t = WordIndex(w, TryOption.TacticWords);
            if (t <= 0 || tactics.Contains((byte)t))
            {
                tacticsOnly = false;
                break;
            }

            tactics.Add((byte)t);
        }

        if (tacticsOnly && (name is not null || tactics.Count > 0))
        {
            options.Add(new TryOption { Name = name, Tactics = tactics.ToArray() });
            return true;
        }

        if (entry.Count > 2)
        {
            return false;
        }

        var parts = new ComponentValue[2];
        for (int i = 0; i < entry.Count; i++)
        {
            parts[i] = entry[i];
        }

        if (!ParsePositionAreaParts(parts, entry.Count, out PositionAreaSpec area))
        {
            return false;
        }

        options.Add(new TryOption { IsArea = true, Area = area });
        return true;
    }

    // ---- inherit / initial ----

    private static void CopyAnchorProperty(PropertyId id, ref ComputedValues d, in ComputedValues s)
    {
        if (s.AnchorData is null && d.AnchorData is null)
        {
            return;
        }

        AnchorSlot? slot = AnchorStyle.SlotOf(id);
        if (slot is null && id is not (>= PropertyId.AnchorName and <= PropertyId.PositionVisibility or PropertyId.AlignSelf or PropertyId.JustifySelf))
        {
            return;
        }

        AnchorStyle from = s.AnchorData ?? AnchorStyle.Default;
        AnchorStyle to = (d.AnchorData ?? AnchorStyle.Default).Clone();
        if (slot is { } sl)
        {
            to.SetExpr(sl, from.ExprOf(sl));
        }
        else
        {
            switch (id)
            {
                case PropertyId.AnchorName: to.Names = from.Names; to.NameTree = from.NameTree; break;
                case PropertyId.AnchorScope: to.ScopeKind = from.ScopeKind; to.ScopeNames = from.ScopeNames; to.ScopeTree = from.ScopeTree; break;
                case PropertyId.PositionAnchor: to.AnchorKind = from.AnchorKind; to.AnchorName = from.AnchorName; to.AnchorTree = from.AnchorTree; break;
                case PropertyId.PositionArea: to.Area = from.Area; break;
                case PropertyId.PositionTryFallbacks: to.Fallbacks = from.Fallbacks; break;
                case PropertyId.PositionTryOrder: to.TryOrder = from.TryOrder; break;
                case PropertyId.PositionVisibility: to.Visibility = from.Visibility; break;
                case PropertyId.AlignSelf: to.AlignAnchorCenter = from.AlignAnchorCenter; break;
                case PropertyId.JustifySelf: to.JustifyAnchorCenter = from.JustifyAnchorCenter; break;
            }
        }

        d.AnchorData = to.Equals(AnchorStyle.Default) ? null : to;
    }

    /// <summary>Records that the justify-self or align-self that was just parsed was <c>anchor-center</c> (its AlignKind is <c>center</c>).</summary>
    private void NoteAnchorCenter(PropertyId id)
    {
        bool had = id == PropertyId.AlignSelf ? _r.AnchorData?.AlignAnchorCenter == true : _r.AnchorData?.JustifyAnchorCenter == true;
        if (!_anchorCenterParsed && !had)
        {
            return;
        }

        AnchorStyle a = EditAnchor();
        if (id == PropertyId.AlignSelf)
        {
            a.AlignAnchorCenter = _anchorCenterParsed;
        }
        else
        {
            a.JustifyAnchorCenter = _anchorCenterParsed;
        }

        FinishAnchor();
    }
}
