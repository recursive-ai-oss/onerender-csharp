using System.Linq;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

/// <summary>
/// A set of declared property values for one node of a builder-made tree, written as CSS text:
/// <c>new StyleDeclaration().Set("width", "50%").Set("margin", "0 auto")</c>. The text goes through the same parsers
/// as a stylesheet, so a game UI and an HTML page compute identically. Longhands and the shorthands OneHtml expands
/// (<c>margin</c>, <c>padding</c>, <c>border</c>, <c>font</c>, ...) are accepted, and <c>white-space</c>, <c>border-radius</c>
/// and <c>overflow</c> too. Declarations are not inherited from other declarations; inheritance comes from the tree.
/// </summary>
/// <remarks>
/// A declaration object can be shared by many nodes and reused across rebuilds; the style it produces is cached per
/// parent style, so rebuilding with the same objects computes nothing. Changing it afterwards makes the next build
/// compute again. Not thread-safe.
/// </remarks>
public sealed class StyleDeclaration
{
    private readonly ValueOrigin[] _origin = new ValueOrigin[Properties.Count];
    private readonly ComponentValueList[] _values = new ComponentValueList[Properties.Count];
    private readonly string?[] _urlOverride = new string?[Properties.Count];
    private readonly List<(PropertyId Id, ComponentValueList Value)> _scratch = new(8);

    /// <summary>Changes whenever a value is set; part of the key that caches the computed style.</summary>
    internal int Version { get; private set; }

    /// <summary>Declares one property, ignoring a declaration the library cannot parse or does not know (see <see cref="TrySet"/>).</summary>
    /// <param name="property">A property name in any ASCII case, for example <c>margin-top</c> or <c>padding</c>.</param>
    /// <param name="value">The value as CSS text. <c>inherit</c>, <c>initial</c> and <c>unset</c> work. <c>var()</c> is not available here.</param>
    /// <returns>This declaration, for chaining.</returns>
    public StyleDeclaration Set(string property, string value)
    {
        TrySet(property, value);
        return this;
    }

    /// <summary>Declares a length property in px. A property that takes a plain number rather than a length (<c>flex-grow</c>, <c>flex-shrink</c>, <c>opacity</c>, <c>z-index</c>, <c>order</c>, <c>column-count</c>, <c>orphans</c>, <c>widows</c>) gets the number itself.</summary>
    /// <param name="property">A property name that takes a length or a number.</param>
    /// <param name="px">The size in px, or the number; a non-finite number is ignored.</param>
    /// <returns>This declaration, for chaining.</returns>
    public StyleDeclaration SetPx(string property, double px)
    {
        if (double.IsFinite(px))
        {
            // CSS Flexbox 1 §7.2, CSS Color 4 (opacity), CSS2 §9.9.1: these values are numbers, and "1px" is not one.
            bool number = property.Equals("flex-grow", StringComparison.OrdinalIgnoreCase) || property.Equals("flex-shrink", StringComparison.OrdinalIgnoreCase)
                || property.Equals("opacity", StringComparison.OrdinalIgnoreCase) || property.Equals("z-index", StringComparison.OrdinalIgnoreCase)
                || property.Equals("order", StringComparison.OrdinalIgnoreCase) || property.Equals("column-count", StringComparison.OrdinalIgnoreCase)
                || property.Equals("orphans", StringComparison.OrdinalIgnoreCase) || property.Equals("widows", StringComparison.OrdinalIgnoreCase);
            TrySet(property, number ? CssText.Number(px) : CssText.Number(px) + "px");
        }

        return this;
    }

    /// <summary>
    /// Puts the element in a host scope (display list 1.3): its paint sits between a <c>PushHostScope</c> and a <c>PopHostScope</c> item carrying
    /// <paramref name="value"/>, which the engine does not interpret. The element paints as a unit, like one with <c>isolation: isolate</c>.
    /// The same as <c>Set("--host-scope", value)</c>.
    /// </summary>
    /// <param name="value">The host's number (a material or layer id); any <see cref="int"/>.</param>
    /// <returns>This declaration, for chaining.</returns>
    public StyleDeclaration SetHostScope(int value)
    {
        TrySet("--host-scope", value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return this;
    }

    /// <summary>Declares one property.</summary>
    /// <param name="property">A property name in any ASCII case.</param>
    /// <param name="value">The value as CSS text, at most 65,536 characters.</param>
    /// <returns>False when the property is unknown, the value is too long or empty, or a shorthand's value does not match its grammar; the declaration is unchanged then. A value that is well-formed for the tokenizer but wrong for the property is accepted here and reported as a diagnostic when the style is computed.</returns>
    public bool TrySet(string property, string value)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(value);
        if (value.Length is 0 or > StyleComputer.MaxValueLength || property.Length > 64)
        {
            return false;
        }

        ComponentValueList list = CssTree.ParseComponentValueList(value).Values;
        if (list.IsEmpty)
        {
            return false;
        }

        if (Properties.TryGet(property, out PropertyId id))
        {
            Put(id, list);
            return true;
        }

        _scratch.Clear();
        if (ShorthandFallbacks.IsHandled(property))
        {
            if (!ShorthandFallbacks.Expand(property, list, _scratch))
            {
                return false;
            }
        }
        else
        {
            ShorthandExpansion e = Shorthands.Expand(property.ToLowerInvariant(), list);
            if (e.Status != ShorthandStatus.Expanded)
            {
                return false;
            }

            foreach (ExpandedLonghand l in e.Longhands)
            {
                if (Properties.TryGet(l.Name, out PropertyId lid))
                {
                    _scratch.Add((lid, l.Keyword != CssWideKeyword.None ? CssTree.ParseComponentValueList(CssWideKeywords.ToCss(l.Keyword)).Values : l.Value));
                }
            }
        }

        foreach ((PropertyId Id, ComponentValueList Value) item in _scratch)
        {
            Put(item.Id, item.Value);
        }

        return true;
    }

    // TrySet for a name that may be flow-relative: it sets the physical properties the name stands for in the given writing mode.
    internal void TrySetFor(string property, string value, WritingModeKind mode, bool rtl)
    {
        if (!LogicalProperties.TryMap(property, mode, rtl, out string[] physical, out bool perSide))
        {
            TrySet(property, value);
            return;
        }

        if (physical.Length == 1 || !perSide)
        {
            foreach (string name in physical)
            {
                TrySet(name, value);
            }

            return;
        }

        if (value.Length is 0 or > StyleComputer.MaxValueLength)
        {
            return;
        }

        ShorthandExpansion expansion = Shorthands.Expand(property, CssTree.ParseComponentValueList(value).Values);
        if (expansion.Status == ShorthandStatus.Expanded)
        {
            foreach (ExpandedLonghand l in expansion.Longhands)
            {
                if (LogicalProperties.TryMap(l.Name, mode, rtl, out string[] side, out _) && Properties.TryGet(side[0], out PropertyId id))
                {
                    Put(id, l.Keyword != CssWideKeyword.None ? CssTree.ParseComponentValueList(CssWideKeywords.ToCss(l.Keyword)).Values : l.Value);
                }
            }
        }
    }

    /// <summary>Forgets every declared value.</summary>
    public void Clear()
    {
        Array.Clear(_origin);
        Array.Clear(_values);
        Version++;
    }

    internal ValueOrigin Get(PropertyId id, out ComponentValueList value)
    {
        value = _values[(int)id];
        return _origin[(int)id];
    }

    private void Put(PropertyId id, ComponentValueList list)
    {
        switch (CssWideKeywords.Detect(list))
        {
            case CssWideKeyword.Initial:
                _origin[(int)id] = ValueOrigin.Initial;
                break;
            case CssWideKeyword.Inherit:
                _origin[(int)id] = ValueOrigin.Inherit;
                break;
            case CssWideKeyword.Unset:
            case CssWideKeyword.Revert:
            case CssWideKeyword.RevertLayer:
                // A builder tree has no earlier origin or layer to revert to, so these behave as unset (CSS Cascade 5 §7.3.2).
                _origin[(int)id] = ValueOrigin.Unset;
                break;
            default:
                _origin[(int)id] = ValueOrigin.Specified;
                _values[(int)id] = list;
                break;
        }

        Version++;
    }

    /// <summary>Adapts a declaration to the computer's input.</summary>
    internal sealed class Source : DeclarationSource
    {
        public StyleDeclaration? Declaration { get; set; }

        public override ValueOrigin Get(PropertyId id, out ComponentValueList value)
        {
            if (Declaration is null)
            {
                value = default;
                return ValueOrigin.Unset;
            }

            return Declaration.Get(id, out value);
        }
    }
}

/// <summary>Reads the cascaded values of OneHtml's <c>ComputedStyle</c>.</summary>
internal sealed class OneHtmlSource : DeclarationSource
{
    public override int TreeOf(PropertyId id)
    {
        // A constructed sheet has no owner element to find its tree by.
        if (_style?.GetSource(Properties.NameOf(id))?.Owner is not { IsNull: false } owner)
        {
            return 0;
        }

        var root = owner.GetRootNode();
        return root.IsShadowRoot ? root.Host.Index + 2 : 1;
    }

    private readonly ValueOrigin[] _originOverride = new ValueOrigin[Properties.Count];
    private readonly ComponentValueList[] _valueOverride = new ComponentValueList[Properties.Count];
    private readonly string?[] _urlOverride = new string?[Properties.Count];
    private readonly List<(PropertyId Id, ComponentValueList Value)> _scratch = new(8);
    private readonly bool[] _logicalWins = new bool[Properties.Count];
    private ComputedStyle? _style;
    private bool _hasOverride;
    private bool _anyLogicalWins;

    // A pseudo-element whose parent in this tree is not the element the cascade inherited it from (::first-letter, which inherits from the
    // element holding its text, CSS Pseudo-Elements 4 section 2.2): inherited properties it does not declare itself take the parent's value here.
    private bool _inheritUndeclared;

    // Everything read for each element, by number: a lookup by name at every read is measurable while a page is styled.
    private static readonly CascadeProperty[] Longhands = [.. Enumerable.Range(0, Properties.Count).Select(i => new CascadeProperty(Properties.NameOf((PropertyId)i)))];
    private static readonly CascadeProperty[] Shorthands = [.. ShorthandFallbacks.Names.Where(n => !ShorthandFallbacks.IsExpandedByCascade(n)).Select(n => new CascadeProperty(n))];
    private static readonly CascadeProperty LegacyUserSelect = new("-webkit-user-select");
    private static readonly CascadeProperty WritingMode = new("writing-mode");
    private static readonly CascadeProperty Direction = new("direction");

    // What the cascade may hold a value for: the longhands read for every element and the shorthands it keeps whole.
    private static readonly CascadeProperty[] Listable = [.. Longhands.Concat(Shorthands).Where(p => p.Id >= 0)];

    // The property a cascade number stands for, or -1.
    private static readonly int[] ByCascadeId = BuildByCascadeId();

    // Asked for whatever the list says: a host scope is a custom property, the legacy spelling of user-select competes with it from a number of
    // its own, and a property without a number is read by name.
    private static readonly int[] AlwaysAsked = [.. Enumerable.Range(0, Properties.Count)
        .Where(i => (PropertyId)i is PropertyId.HostScope or PropertyId.UserSelect || Longhands[i].Id < 0)];

    private static readonly int[] InheritedNumbered = [.. Enumerable.Range(0, Properties.Count)
        .Where(i => Properties.IsInherited((PropertyId)i) && Longhands[i].Id >= 0)];

    private readonly int[] _set = new int[PropertyTable.Count];
    private readonly ulong[] _listed = new ulong[(PropertyTable.Count + 63) / 64];
    private int _setCount;

    private static int[] BuildByCascadeId()
    {
        var by = new int[PropertyTable.Count];
        Array.Fill(by, -1);
        for (int i = 0; i < Longhands.Length; i++)
        {
            if (Longhands[i].Id >= 0)
            {
                by[Longhands[i].Id] = i;
            }
        }

        return by;
    }

    /// <summary>
    /// Writes the cascade's numbers of the properties whose value is not simply the initial one: every number left out reads as initial and has
    /// no declaration behind it. This is the one place that asks the cascade which those are.
    /// </summary>
    private static int ListSet(ComputedStyle style, Span<int> ids)
    {
        int count = 0;
        foreach (CascadeProperty property in Listable)
        {
            if (property.ValueIn(style) is { } value && (!value.IsInitial || value.Source is not null))
            {
                ids[count++] = property.Id;
            }
        }

        return count;
    }

    private bool IsListed(int cascadeId) => (_listed[cascadeId >> 6] & (1UL << cascadeId)) != 0;

    public override bool TryMarkCandidates(Span<ulong> candidates)
    {
        if (_style is null)
        {
            return false;
        }

        for (int i = 0; i < _setCount; i++)
        {
            int id = ByCascadeId[_set[i]];
            if (id >= 0)
            {
                candidates[id >> 6] |= 1UL << id;
            }
        }

        foreach (int id in AlwaysAsked)
        {
            candidates[id >> 6] |= 1UL << id;
        }

        if (_hasOverride)
        {
            for (int id = 0; id < _originOverride.Length; id++)
            {
                if (_originOverride[id] != ValueOrigin.Unset)
                {
                    candidates[id >> 6] |= 1UL << id;
                }
            }
        }

        // An inherited property declared with a keyword that ends at the initial value (color: initial) is not listed, and it replaces what
        // the parent hands down, so the declaration has to be asked about.
        foreach (int id in InheritedNumbered)
        {
            if ((candidates[id >> 6] & (1UL << id)) == 0 && _style.IsDeclared(Longhands[id].Id))
            {
                candidates[id >> 6] |= 1UL << id;
            }
        }

        return true;
    }

    public void Reset(ComputedStyle? style, bool inheritUndeclared = false)
    {
        _style = style;
        _inheritUndeclared = inheritUndeclared;
        _hasOverride = false;
        if (_anyLogicalWins)
        {
            Array.Clear(_logicalWins);
            _anyLogicalWins = false;
        }

        if (style is null)
        {
            return;
        }

        _setCount = ListSet(style, _set);
        Array.Clear(_listed);
        for (int i = 0; i < _setCount; i++)
        {
            _listed[_set[i] >> 6] |= 1UL << _set[i];
        }

        ApplyLogicalCornerShapes(style);

        // The cascade keeps these shorthands whole; expand the ones that were declared so the longhands can be computed.
        foreach (CascadeProperty property in Shorthands)
        {
            if (property.Id >= 0 && !IsListed(property.Id))
            {
                continue;
            }

            StyleValue? sv = property.ValueIn(style);
            if (sv is null || sv.IsInitial || sv.Tokens.IsEmpty)
            {
                continue;
            }

            if (sv.IsInherited)
            {
                continue;
            }

            _scratch.Clear();
            if (!ShorthandFallbacks.Expand(property.Name, sv.Tokens, _scratch))
            {
                continue;
            }

            if (!_hasOverride)
            {
                Array.Clear(_originOverride);
                _hasOverride = true;
            }

            foreach ((PropertyId id, ComponentValueList value) in _scratch)
            {
                // The cascade ranks a shorthand and its longhands as unrelated properties, so which of the two came later is decided here
                // (CSS Cascade 4 section 6: the later declaration of equal rank wins, and a shorthand sets every longhand it names).
                StyleValue? longhand = Longhands[(int)id].ValueIn(style);
                int later = Later(sv.Source, Properties.NameOf(id));
                if (later > 0)
                {
                    continue; // the longhand was declared after the shorthand: whatever it says, including inherit, stands
                }

                if (later < 0 && longhand is { IsInitial: false, IsInherited: false, Tokens.IsEmpty: false })
                {
                    _logicalWins[(int)id] = true; // the shorthand came after a longhand value: it resets it
                    _anyLogicalWins = true;
                }

                switch (CssWideKeywords.Detect(value))
                {
                    case CssWideKeyword.Initial: _originOverride[(int)id] = ValueOrigin.Initial; break;
                    case CssWideKeyword.Inherit: _originOverride[(int)id] = ValueOrigin.Inherit; break;
                    case CssWideKeyword.Unset: _originOverride[(int)id] = ValueOrigin.Unset; break;
                    default:
                        _originOverride[(int)id] = ValueOrigin.Specified;
                        _valueOverride[(int)id] = value;
                        _urlOverride[(int)id] = sv.Source?.SheetUrl;
                        break;
                }
            }
        }
    }

    /// <summary>
    /// Gives a property the value of a presentation attribute (SVG 2 §6.4): it counts only where the cascade declares nothing for the
    /// property, so any author rule or style attribute wins. Call after <see cref="Reset"/>.
    /// </summary>
    public void AddHint(PropertyId id, string text)
    {
        ComponentValueList value = CssTree.ParseComponentValueList(text).Values;
        if (value.IsEmpty)
        {
            return;
        }

        if (!_hasOverride)
        {
            Array.Clear(_originOverride);
            _hasOverride = true;
        }

        _originOverride[(int)id] = ValueOrigin.Specified;
        _valueOverride[(int)id] = value;
        _urlOverride[(int)id] = null;
    }

    // Whether the longhand was declared after the shorthand: 1 yes, -1 before it, 0 when no declaration of it shares the shorthand's block (a
    // rule, or a style attribute), where specificity would decide and the cascade does not hand it over. The block is read rather than the
    // longhand's own source, because a CSS-wide keyword's value reports the declaration it was resolved from, not the one that said it.
    private static int Later(RecursiveAI.OneHtml.Css.DeclarationSource? shorthand, string longhand)
    {
        if (shorthand is null)
        {
            return 0;
        }

        int result = 0;
        bool seenShorthand = false;
        foreach (RecursiveAI.OneHtml.Css.CssNode d in shorthand.Declaration.Parent.Declarations)
        {
            if (d.Equals(shorthand.Declaration))
            {
                seenShorthand = true;
            }
            else if (d.IsImportant == shorthand.IsImportant && d.NameEqualsIgnoreCase(longhand))
            {
                result = seenShorthand ? 1 : -1; // the last one in the block is the one that counts
            }
        }

        return result;
    }

    // CSS Borders 4 section 3.7 and 3.8: corner-start-start-shape and its three siblings, and the corner-block-start-shape family of two-corner
    // shorthands, name corners relative to the writing mode and direction. The cascade does not know their physical partners, so the
    // longhands they stand for are filled in here, from the element's own writing mode and direction.
    private void ApplyLogicalCornerShapes(ComputedStyle style)
    {
        string wm = WritingMode.ValueIn(style)?.Text ?? "horizontal-tb";
        bool rtl = string.Equals(Direction.ValueIn(style)?.Text, "rtl", StringComparison.OrdinalIgnoreCase);
        for (int k = 0; k < LogicalCorners.Length; k++)
        {
            StyleValue? sv = LogicalCorners[k].ValueIn(style);
            if (sv is null || sv.IsInitial || sv.IsInherited || sv.Tokens.IsEmpty)
            {
                continue;
            }

            SetLogicalCorner(style, k, sv, sv.Tokens, wm, rtl);
        }

        for (int k = 0; k < LogicalSides.Length; k++)
        {
            StyleValue? sv = LogicalSides[k].Property.ValueIn(style);
            if (sv is null || sv.IsInitial || sv.IsInherited || sv.Tokens.IsEmpty)
            {
                continue;
            }

            var parts = new List<ComponentValueList>(2);
            bool ok = true;
            foreach (ComponentValue part in sv.Tokens)
            {
                if (part.IsWhitespace)
                {
                    continue;
                }

                if (parts.Count == 2)
                {
                    ok = false;
                    break;
                }

                parts.Add(CssTree.ParseComponentValueList(part.Raw.ToString()).Values);
            }

            if (!ok || parts.Count == 0)
            {
                continue;
            }

            SetLogicalCorner(style, LogicalSides[k].First, sv, parts[0], wm, rtl);
            SetLogicalCorner(style, LogicalSides[k].Second, sv, parts.Count > 1 ? parts[1] : parts[0], wm, rtl);
        }
    }

    // Logical corner index: 0 start-start, 1 start-end, 2 end-start, 3 end-end (block side first, then inline side).
    private static readonly CascadeProperty[] LogicalCorners = [new("corner-start-start-shape"), new("corner-start-end-shape"), new("corner-end-start-shape"), new("corner-end-end-shape")];

    private static readonly (CascadeProperty Property, int First, int Second)[] LogicalSides =
    [
        (new("corner-block-start-shape"), 0, 1), (new("corner-block-end-shape"), 2, 3), (new("corner-inline-start-shape"), 0, 2), (new("corner-inline-end-shape"), 1, 3),
    ];

    private static readonly PropertyId[] PhysicalShapeIds = [PropertyId.CornerTopLeftShape, PropertyId.CornerTopRightShape, PropertyId.CornerBottomRightShape, PropertyId.CornerBottomLeftShape];

    // CSS Writing Modes 4 section 6.2 and CSS Logical Properties 1 section 4: the physical corner a logical one stands for, as an index into
    // top-left, top-right, bottom-right, bottom-left.
    private static int PhysicalCorner(int logical, string writingMode, bool rtl)
    {
        bool blockEndSide = (logical & 2) != 0, inlineEndSide = (logical & 1) != 0;
        bool horizontal = !writingMode.StartsWith("vertical", StringComparison.OrdinalIgnoreCase) && !writingMode.StartsWith("sideways", StringComparison.OrdinalIgnoreCase);
        bool rightToLeftBlocks = writingMode.Equals("vertical-rl", StringComparison.OrdinalIgnoreCase) || writingMode.Equals("sideways-rl", StringComparison.OrdinalIgnoreCase);
        if (horizontal)
        {
            bool bottom = blockEndSide;
            bool right = rtl != inlineEndSide;
            return bottom ? (right ? 2 : 3) : (right ? 1 : 0);
        }

        // Vertical: the block axis is horizontal (start on the right for rl), the inline axis is vertical.
        bool rightSide = rightToLeftBlocks != blockEndSide;
        bool startTop = writingMode.Equals("sideways-lr", StringComparison.OrdinalIgnoreCase) ? rtl : !rtl;
        bool bottomSide = startTop == inlineEndSide;
        return bottomSide ? (rightSide ? 2 : 3) : (rightSide ? 1 : 0);
    }

    private void SetLogicalCorner(ComputedStyle style, int logical, StyleValue source, ComponentValueList value, string wm, bool rtl)
    {
        PropertyId id = PhysicalShapeIds[PhysicalCorner(logical, wm, rtl)];
        if (!_hasOverride)
        {
            Array.Clear(_originOverride);
            _hasOverride = true;
        }

        switch (CssWideKeywords.Detect(value))
        {
            case CssWideKeyword.Initial: _originOverride[(int)id] = ValueOrigin.Initial; break;
            case CssWideKeyword.Inherit: _originOverride[(int)id] = ValueOrigin.Inherit; break;
            case CssWideKeyword.Unset: _originOverride[(int)id] = ValueOrigin.Unset; break;
            default:
                _originOverride[(int)id] = ValueOrigin.Specified;
                _valueOverride[(int)id] = value;
                _urlOverride[(int)id] = source.Source?.SheetUrl;
                break;
        }

        // CSS Cascade 5 section 6.4: a logical and a physical declaration of the same property compete by order. Within one rule or style
        // attribute the later declaration wins; across rules the physical one keeps the place it has always had.
        StyleValue? physical = Longhands[(int)id].ValueIn(style);
        if (physical is not null && !physical.IsInitial && !physical.IsInherited && !physical.Tokens.IsEmpty
            && physical.Source is { } ps && source.Source is { } ls && ps.Kind == ls.Kind && ps.Owner.Equals(ls.Owner) && ps.Rule.Equals(ls.Rule)
            && ls.Declaration.Range.Start > ps.Declaration.Range.Start)
        {
            _logicalWins[(int)id] = true;
            _anyLogicalWins = true;
        }
    }

    // Custom properties inherit, but a host scope belongs to the element that sets it, not to its descendants: a value counts only
    // where it differs from the parent's, so a container that sets it scopes the container once.
    private ValueOrigin GetHostScope(out ComponentValueList value)
    {
        value = default;
        string name = Properties.NameOf(PropertyId.HostScope);
        if (_style is null || !_style.TryGetCustomProperty(name, out string? text) || text is null)
        {
            return ValueOrigin.Unset;
        }

        if (_style.Parent is { } parent && parent.TryGetCustomProperty(name, out string? inherited) && string.Equals(inherited, text, StringComparison.Ordinal))
        {
            return ValueOrigin.Unset;
        }

        value = CssTree.ParseComponentValueList(text).Values;
        return value.IsEmpty ? ValueOrigin.Unset : ValueOrigin.Specified;
    }

    // CSS Compatibility section 3: -webkit-user-select is an alias of user-select, so the two compete as one property. OneHtml's cascade keeps them
    // apart, so the declaration that wins is chosen here: importance, then origin, then the later declaration of one rule or style attribute;
    // across different rules the standard spelling keeps the place it has always had.
    private CascadeProperty Declared(PropertyId id)
    {
        CascadeProperty own = Longhands[(int)id];
        if (id != PropertyId.UserSelect || _style is null)
        {
            return own;
        }

        RecursiveAI.OneHtml.Css.DeclarationSource? standard = own.ValueIn(_style)?.Source;
        RecursiveAI.OneHtml.Css.DeclarationSource? legacy = LegacyUserSelect.ValueIn(_style)?.Source;
        if (legacy is null)
        {
            return own;
        }

        if (standard is null)
        {
            return LegacyUserSelect;
        }

        if (standard.IsImportant != legacy.IsImportant)
        {
            return standard.IsImportant ? own : LegacyUserSelect;
        }

        if (standard.Origin != legacy.Origin)
        {
            return standard.Origin > legacy.Origin ? own : LegacyUserSelect;
        }

        if (standard.Kind == legacy.Kind && standard.Owner.Equals(legacy.Owner) && standard.Rule.Equals(legacy.Rule) && legacy.Declaration.Range.Start > standard.Declaration.Range.Start)
        {
            return LegacyUserSelect;
        }

        return own;
    }

    public override string? SheetUrl(PropertyId id)
    {
        if (_style is null)
        {
            return null;
        }

        StyleValue? sv = Declared(id).ValueIn(_style);
        if ((sv is null || sv.IsInitial || sv.IsInherited || sv.Tokens.IsEmpty) && _hasOverride && _originOverride[(int)id] != ValueOrigin.Unset)
        {
            return _urlOverride[(int)id]; // the longhand came from an expanded shorthand: that declaration's sheet
        }

        return sv?.Source?.SheetUrl;
    }

    public override SpecifiedValue GetSpecified(PropertyId id) => _style is null ? default : Declared(id).SpecifiedIn(_style);

    private static bool PicksByScheme(ComponentValueList tokens)
    {
        foreach (ComponentValue part in tokens)
        {
            if (part.IsFunctionNamed("light-dark"))
            {
                return true;
            }
        }

        return false;
    }

    public override bool Declares(PropertyId id) =>
        _style is null || (Declared(id).IsDeclaredIn(_style)
            && Declared(id).SpecifiedIn(_style).Keyword is not (CssWideKeyword.Inherit or CssWideKeyword.Unset));

    public override ValueOrigin Get(PropertyId id, out ComponentValueList value)
    {
        value = default;
        if (id == PropertyId.HostScope)
        {
            return GetHostScope(out value);
        }

        CascadeProperty property = Declared(id);
        if (_inheritUndeclared && _style is not null && Properties.IsInherited(id) && !property.IsDeclaredIn(_style) && !(_hasOverride && _originOverride[(int)id] != ValueOrigin.Unset))
        {
            return ValueOrigin.Unset;
        }

        StyleValue? sv = _style is null ? null : property.ValueIn(_style);
        bool declared = sv is not null && !sv.IsInitial && !sv.IsInherited && !sv.Tokens.IsEmpty && !_logicalWins[(int)id];
        if (!declared && _hasOverride && _originOverride[(int)id] != ValueOrigin.Unset)
        {
            value = _valueOverride[(int)id];
            return _originOverride[(int)id];
        }

        if (sv is null)
        {
            return ValueOrigin.Unset;
        }

        if (sv.IsInherited)
        {
            return ValueOrigin.Inherit;
        }

        if (id is PropertyId.LineHeight or PropertyId.LetterSpacing or PropertyId.WordSpacing or PropertyId.TextIndent or PropertyId.TabSize
                or PropertyId.FontSize or PropertyId.FontWeight or PropertyId.TextAlign
                or PropertyId.BorderSpacing or PropertyId.TextShadow or PropertyId.TextUnderlineOffset or PropertyId.TextEmphasisStyle
            && _style is not null && !property.IsDeclaredIn(_style))
        {
            // The cascade hands a descendant the ancestor's specified text. Values with relative lengths (em, a line-height percentage)
            // inherit as the ancestor's computed value (CSS Values 4 §7.1), not as text to resolve against the descendant's own font.
            // The same holds for font-size (em, %, larger, smaller) and font-weight (bolder, lighter), which are relative to the parent, and
            // for text-align, whose computed value can carry what the written keyword does not (the align attribute on a div).
            return ValueOrigin.Unset;
        }

        if (sv.IsInitial || sv.Tokens.IsEmpty)
        {
            if (_style is not null && Properties.IsInherited(id) && !property.IsDeclaredIn(_style))
            {
                // Nothing in the cascade declared this inherited property for the element or an ancestor, but an ancestor may have set it
                // through a shorthand that was expanded here (white-space, for one): CSS Cascade 4 §7.3 gives such an element its
                // parent's computed value, not the initial one.
                return ValueOrigin.Unset;
            }

            return ValueOrigin.Initial;
        }

        // CSS Color 5 section 4: an inherited light-dark() has already picked by the scheme of the element that declared it, so a descendant
        // with another color-scheme takes the computed color, not the text.
        if (id == PropertyId.Color && _style is not null && !property.IsDeclaredIn(_style) && PicksByScheme(sv.Tokens))
        {
            return ValueOrigin.Unset;
        }

        value = sv.Tokens;
        return ValueOrigin.Specified;
    }
}
