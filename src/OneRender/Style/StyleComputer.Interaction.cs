using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

internal sealed partial class StyleComputer
{
    private static readonly string[] PointerEventsWords =
    [
        "auto", "none", "visiblepainted", "visiblefill", "visiblestroke", "visible", "painted", "fill", "stroke", "all", "bounding-box",
    ];

    private static readonly string[] AppearanceWords =
    [
        "auto", "base", "base-select", "menulist-button", "textfield", "checkbox", "radio", "button", "menulist", "listbox", "meter", "progress-bar", "push-button", "slider-horizontal", "square-button", "searchfield", "textarea",
    ];

    private bool ApplyInteraction(PropertyId id, ComponentValueList v)
    {
        switch (id)
        {
            case PropertyId.FontVariationSettings:
            case PropertyId.FontOpticalSizing:
            case PropertyId.WillChange:
            case PropertyId.WritingMode:
            case PropertyId.TextOrientation:
            case PropertyId.TextCombineUpright:
                return ApplyEffects(id, v);
            case PropertyId.OffsetPath:
            case PropertyId.OffsetDistance:
            case PropertyId.OffsetPosition:
            case PropertyId.OffsetAnchor:
            case PropertyId.OffsetRotate:
                return ApplyOffset(id, v);
            case PropertyId.ColumnHeight:
            case PropertyId.ColumnWrap:
                return ApplyFragmentation(id, v);
            case PropertyId.TouchAction:
                return ParseTouchAction(v);
            case PropertyId.OverflowAnchor: // appended after the gap and text-extension properties, so it must be matched before their range
            {
                if (!Word(v, OverflowAnchorWords, out int oa))
                {
                    return false;
                }

                _r.OverflowAnchor = (OverflowAnchorKind)oa;
                return true;
            }

            case PropertyId.ScrollInitialTarget: // also appended after the range below
            {
                if (!Word(v, ScrollInitialTargetWords, out int sit))
                {
                    return false;
                }

                _r.ScrollInitialTarget = sit == 1;
                return true;
            }

            case PropertyId.ObjectViewBox: // appended after the range below, so it must be matched first
                return ParseViewBox(v);
            case PropertyId.OverscrollBehaviorX: // appended too
            case PropertyId.OverscrollBehaviorY:
            {
                if (!Word(v, OverscrollWords, out int k))
                {
                    return false;
                }

                if (id == PropertyId.OverscrollBehaviorX)
                {
                    _r.OverscrollX = (OverscrollKind)k;
                }
                else
                {
                    _r.OverscrollY = (OverscrollKind)k;
                }

                return true;
            }

            case PropertyId.Overlay:
                // CSS Position 4 §3.3: the user agent's !important rule decides the value, so a valid declaration changes nothing.
                return Word(v, OverlayWords, out _);

            case >= PropertyId.FlowTolerance:
                return ApplyGaps(id, v);
            case PropertyId.PointerEvents:
            {
                if (!Word(v, PointerEventsWords, out int k))
                {
                    return false;
                }

                _r.PointerEvents = k == 1 ? PointerEventsKind.None : PointerEventsKind.Auto;
                return true;
            }

            case PropertyId.Appearance:
            {
                // CSS UI 4 §6.1: auto, none, base, base-select and the compatibility keywords; anything else is invalid.
                if (IsWord(v, "none"))
                {
                    _r.Appearance = AppearanceKind.None;
                    return true;
                }

                if (!Word(v, AppearanceWords, out int kw))
                {
                    return false;
                }

                _r.Appearance = AppearanceWords[kw] == "menulist-button" ? AppearanceKind.MenulistButton : AppearanceWords[kw] == "base" ? AppearanceKind.Base : AppearanceKind.Auto;
                return true;
            }

            case PropertyId.Contain:
                return ApplyFragmentation(id, v);

            case PropertyId.HostScope:
            {
                // --host-scope: none | <integer>. Anything else is invalid and the element has no scope.
                if (IsWord(v, "none"))
                {
                    _r.HasHostScope = false;
                    _r.HostScope = 0;
                    return true;
                }

                if (!SinglePart(v, out ComponentValue hs) || hs.Kind != ComponentValueKind.Token || hs.Token.Kind != CssTokenKind.Number
                    || double.IsInfinity(hs.Token.NumberValue) || hs.Token.NumberValue != Math.Floor(hs.Token.NumberValue)
                    || hs.Token.NumberValue < int.MinValue || hs.Token.NumberValue > int.MaxValue)
                {
                    return false;
                }

                _r.HasHostScope = true;
                _r.HostScope = (int)hs.Token.NumberValue;
                return true;
            }

            case PropertyId.CaretColor:
            {
                if (IsWord(v, "auto"))
                {
                    _r.CaretColorAuto = true;
                    return true;
                }

                if (!TryColorList(v, out ColorValue caret))
                {
                    return false;
                }

                _r.CaretColorAuto = false;
                _r.CaretColor = caret;
                return true;
            }

            case PropertyId.AccentColor:
            {
                if (IsWord(v, "auto"))
                {
                    _r.AccentColorAuto = true;
                    return true;
                }

                if (!TryColorList(v, out ColorValue accent))
                {
                    return false;
                }

                _r.AccentColorAuto = false;
                _r.AccentColor = accent;
                return true;
            }

            case PropertyId.ColorScheme:
                return ParseColorScheme(v);

            case PropertyId.TextOverflow:
            {
                // CSS Overflow 3 §3: clip | ellipsis | <string>. The two-value form is not supported, so it is invalid.
                if (!SinglePart(v, out ComponentValue to))
                {
                    return false;
                }

                if (IsIdent(to) && to.Raw.Equals("clip", StringComparison.OrdinalIgnoreCase))
                {
                    _r.TextOverflow = TextOverflowKind.Clip;
                    _r.TextOverflowString = null;
                    return true;
                }

                if (IsIdent(to) && to.Raw.Equals("ellipsis", StringComparison.OrdinalIgnoreCase))
                {
                    _r.TextOverflow = TextOverflowKind.Ellipsis;
                    _r.TextOverflowString = null;
                    return true;
                }

                if (to.Kind == ComponentValueKind.Token && to.Token.Kind == CssTokenKind.QuotedString)
                {
                    _r.TextOverflow = TextOverflowKind.Custom;
                    _r.TextOverflowString = to.Token.Value;
                    return true;
                }

                return false;
            }

            case PropertyId.Cursor:
                return ParseCursor(v);

            case PropertyId.ScrollbarWidth:
            {
                // CSS Scrollbars 1 §3: auto | thin | none.
                if (!Word(v, ScrollbarWidthWords, out int k))
                {
                    return false;
                }

                _r.ScrollbarWidth = (ScrollbarWidthKind)k;
                return true;
            }

            case PropertyId.ScrollbarColor:
                return ParseScrollbarColor(v);

            case PropertyId.ScrollbarGutter:
                return ParseScrollbarGutter(v);

            case PropertyId.ContainIntrinsicWidth:
            case PropertyId.ContainIntrinsicHeight:
            {
                // CSS Sizing 4 §6.1: auto? [ none | <length [0,∞]> ].
                int n = SplitParts(v);
                int at = 0;
                if (n == 2 && IsIdentPart(_parts[0], out ReadOnlySpan<char> au) && au.Equals("auto", StringComparison.OrdinalIgnoreCase))
                {
                    at = 1;
                }
                else if (n != 1)
                {
                    return false;
                }

                double size;
                if (IsIdentPart(_parts[at], out ReadOnlySpan<char> w))
                {
                    if (!w.Equals("none", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }

                    size = double.NaN;
                }
                else if (TryLengthPart(_parts[at], LengthAllow.Length, out Length cl) && cl.Kind == LengthKind.Px && cl.Value >= 0)
                {
                    size = cl.Value;
                }
                else
                {
                    return false;
                }

                if (id == PropertyId.ContainIntrinsicWidth)
                {
                    _r.ContainIntrinsicWidth = size;
                    _r.ContainIntrinsicAuto = (byte)((_r.ContainIntrinsicAuto & ~1) | at);
                }
                else
                {
                    _r.ContainIntrinsicHeight = size;
                    _r.ContainIntrinsicAuto = (byte)((_r.ContainIntrinsicAuto & ~2) | (at << 1));
                }

                return true;
            }

            case PropertyId.ContentVisibility:
            {
                if (!Word(v, ContentVisibilityWords, out int cv))
                {
                    return false;
                }

                _r.ContentVisibility = (ContentVisibilityKind)cv;
                return true;
            }

            case PropertyId.ScrollBehavior:
            {
                if (!Word(v, ScrollBehaviorWords, out int k))
                {
                    return false;
                }

                _r.ScrollBehavior = (ScrollBehaviorKind)k;
                return true;
            }

            case PropertyId.ScrollSnapType:
                return ParseScrollSnapType(v);
            case PropertyId.ScrollSnapAlign:
                return ParseScrollSnapAlign(v);
            case PropertyId.ScrollSnapStop:
            {
                if (!Word(v, ScrollSnapStopWords, out int k))
                {
                    return false;
                }

                _r.ScrollSnapStop = (ScrollSnapStopKind)k;
                return true;
            }

            case PropertyId.ScrollMarginTop:
            case PropertyId.ScrollMarginRight:
            case PropertyId.ScrollMarginBottom:
            case PropertyId.ScrollMarginLeft:
            {
                // CSS Scroll Snap 1 §3.1: <length>, which may be negative. Computes to an absolute length.
                if (!Len(v, LengthAllow.Length, out Length margin) || margin.Kind != LengthKind.Px)
                {
                    return false;
                }

                switch (id)
                {
                    case PropertyId.ScrollMarginTop: _r.ScrollMarginTop = margin.Value; break;
                    case PropertyId.ScrollMarginRight: _r.ScrollMarginRight = margin.Value; break;
                    case PropertyId.ScrollMarginBottom: _r.ScrollMarginBottom = margin.Value; break;
                    default: _r.ScrollMarginLeft = margin.Value; break;
                }

                return true;
            }

            case PropertyId.ScrollPaddingTop:
            case PropertyId.ScrollPaddingRight:
            case PropertyId.ScrollPaddingBottom:
            case PropertyId.ScrollPaddingLeft:
            {
                // CSS Scroll Snap 1 §3.2: auto | <length-percentage [0,inf]>.
                if (!Len(v, LengthAllow.Percent | LengthAllow.Auto | LengthAllow.NonNegative, out Length padding))
                {
                    return false;
                }

                switch (id)
                {
                    case PropertyId.ScrollPaddingTop: _r.ScrollPaddingTop = padding; break;
                    case PropertyId.ScrollPaddingRight: _r.ScrollPaddingRight = padding; break;
                    case PropertyId.ScrollPaddingBottom: _r.ScrollPaddingBottom = padding; break;
                    default: _r.ScrollPaddingLeft = padding; break;
                }

                return true;
            }

            default: return ApplyTextExt(id, v);
        }
    }

    private static readonly string[] ScrollbarWidthWords = ["auto", "thin", "none"];

    private static readonly string[] ContentVisibilityWords = ["visible", "auto", "hidden"];

    private static readonly string[] ScrollInitialTargetWords = ["none", "nearest"];
    private static readonly string[] OverflowAnchorWords = ["auto", "none"];
    private static readonly string[] ScrollBehaviorWords = ["auto", "smooth"];
    private static readonly string[] ScrollSnapStopWords = ["normal", "always"];
    private static readonly string[] OverscrollWords = ["auto", "chain", "contain", "none"];
    private static readonly string[] ScrollSnapAxisWords = ["none", "x", "y", "block", "inline", "both", "pair"];
    private static readonly string[] ScrollSnapAlignWords = ["none", "start", "end", "center"];

    // CSS Scroll Snap 1 §4.1: none | [ x | y | block | inline | both ] [ mandatory | proximity ]?
    // Pointer Events 3 / CSS Pan and Zoom: auto | none | manipulation | [ pan-x | pan-left | pan-right ] || [ pan-y | pan-up | pan-down ] || pinch-zoom.
    private bool ParseTouchAction(ComponentValueList v)
    {
        if (Word(v, ["auto", "none", "manipulation"], out int single))
        {
            _r.TouchAction = single switch { 0 => TouchActionKinds.Auto, 1 => TouchActionKinds.None, _ => TouchActionKinds.Manipulation };
            return true;
        }

        TouchActionKinds x = TouchActionKinds.None, y = TouchActionKinds.None, pinch = TouchActionKinds.None;
        int parts = 0;
        foreach (ComponentValue cv in v)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (++parts > 3 || !IsIdent(cv))
            {
                return false;
            }

            ReadOnlySpan<char> w = cv.Raw;
            if (w.Equals("pan-x", StringComparison.OrdinalIgnoreCase) || w.Equals("pan-left", StringComparison.OrdinalIgnoreCase) || w.Equals("pan-right", StringComparison.OrdinalIgnoreCase))
            {
                if (x != TouchActionKinds.None)
                {
                    return false;
                }

                x = w.Equals("pan-left", StringComparison.OrdinalIgnoreCase) ? TouchActionKinds.PanLeft
                    : w.Equals("pan-right", StringComparison.OrdinalIgnoreCase) ? TouchActionKinds.PanRight : TouchActionKinds.PanLeft | TouchActionKinds.PanRight;
            }
            else if (w.Equals("pan-y", StringComparison.OrdinalIgnoreCase) || w.Equals("pan-up", StringComparison.OrdinalIgnoreCase) || w.Equals("pan-down", StringComparison.OrdinalIgnoreCase))
            {
                if (y != TouchActionKinds.None)
                {
                    return false;
                }

                y = w.Equals("pan-up", StringComparison.OrdinalIgnoreCase) ? TouchActionKinds.PanUp
                    : w.Equals("pan-down", StringComparison.OrdinalIgnoreCase) ? TouchActionKinds.PanDown : TouchActionKinds.PanUp | TouchActionKinds.PanDown;
            }
            else if (w.Equals("pinch-zoom", StringComparison.OrdinalIgnoreCase))
            {
                if (pinch != TouchActionKinds.None)
                {
                    return false;
                }

                pinch = TouchActionKinds.PinchZoom;
            }
            else
            {
                return false;
            }
        }

        if (parts == 0)
        {
            return false;
        }

        _r.TouchAction = x | y | pinch;
        return true;
    }

    private bool ParseScrollSnapType(ComponentValueList v)
    {
        if (IsWord(v, "none"))
        {
            _r.ScrollSnapType = ScrollSnapAxis.None;
            _r.ScrollSnapStrictness = ScrollSnapStrictness.Proximity;
            return true;
        }

        int axis = -1;
        int strict = -1;
        int parts = 0;
        foreach (ComponentValue cv in v)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (++parts > 2 || !IsIdent(cv))
            {
                return false;
            }

            int a = WordIndex(cv.Raw, ScrollSnapAxisWords);
            if (parts == 1)
            {
                if (a < 1)
                {
                    return false;
                }

                axis = a;
            }
            else if (cv.Raw.Equals("mandatory", StringComparison.OrdinalIgnoreCase))
            {
                strict = 1;
            }
            else if (cv.Raw.Equals("proximity", StringComparison.OrdinalIgnoreCase))
            {
                strict = 0;
            }
            else
            {
                return false;
            }
        }

        if (axis < 0)
        {
            return false;
        }

        _r.ScrollSnapType = (ScrollSnapAxis)axis;
        _r.ScrollSnapStrictness = strict == 1 ? ScrollSnapStrictness.Mandatory : ScrollSnapStrictness.Proximity;
        return true;
    }

    // CSS Scroll Snap 1 §5.1: [ none | start | end | center ]{1,2}; one value serves both axes, the first is the block axis.
    private bool ParseScrollSnapAlign(ComponentValueList v)
    {
        int first = -1, second = -1, parts = 0;
        foreach (ComponentValue cv in v)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (++parts > 2 || !IsIdent(cv))
            {
                return false;
            }

            int k = WordIndex(cv.Raw, ScrollSnapAlignWords);
            if (k < 0)
            {
                return false;
            }

            if (parts == 1)
            {
                first = k;
            }
            else
            {
                second = k;
            }
        }

        if (first < 0)
        {
            return false;
        }

        _r.ScrollSnapAlignBlock = (ScrollSnapAlignKind)first;
        _r.ScrollSnapAlignInline = (ScrollSnapAlignKind)(second < 0 ? first : second);
        return true;
    }

    // CSS Scrollbars 1 §2: auto | <color>{2}, the thumb color first and the track color second.
    private bool ParseScrollbarColor(ComponentValueList v)
    {
        if (IsWord(v, "auto"))
        {
            _r.ScrollbarColorAuto = true;
            return true;
        }

        int count = 0;
        ColorValue thumb = default, track = default;
        foreach (ComponentValue cv in v)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (count == 2 || !TryColorPart(cv, out ColorValue c))
            {
                return false;
            }

            if (count == 0)
            {
                thumb = c;
            }
            else
            {
                track = c;
            }

            count++;
        }

        if (count != 2)
        {
            return false;
        }

        _r.ScrollbarColorAuto = false;
        _r.ScrollbarThumbColor = thumb;
        _r.ScrollbarTrackColor = track;
        return true;
    }

    // CSS Overflow 4 §3: auto | stable && both-edges?
    // none | inset() | rect() | xywh(), without `round`.
    private bool ParseViewBox(ComponentValueList v)
    {
        if (!SinglePart(v, out ComponentValue fn))
        {
            return false;
        }

        if (IsIdentPart(fn, out ReadOnlySpan<char> word))
        {
            _r.ObjectViewBox = default;
            return word.Equals("none", StringComparison.OrdinalIgnoreCase);
        }

        ViewBoxKind kind = fn.IsFunctionNamed("inset") ? ViewBoxKind.Inset : fn.IsFunctionNamed("rect") ? ViewBoxKind.Rect : fn.IsFunctionNamed("xywh") ? ViewBoxKind.Xywh : ViewBoxKind.None;
        if (kind == ViewBoxKind.None)
        {
            return false;
        }

        var sides = new Length[4];
        int n = 0;
        foreach (ComponentValue part in fn.Children)
        {
            if (part.IsWhitespace)
            {
                continue;
            }

            LengthAllow allow = LengthAllow.Percent | (kind == ViewBoxKind.Rect ? LengthAllow.Auto : 0) | (kind == ViewBoxKind.Xywh && n >= 2 ? LengthAllow.NonNegative : 0);
            if (n == 4 || !TryLengthPart(part, allow, out sides[n++]))
            {
                return false;
            }
        }

        if (kind == ViewBoxKind.Inset)
        {
            if (n == 0)
            {
                return false;
            }

            // As margins: the missing sides repeat their opposite ones.
            sides[1] = n > 1 ? sides[1] : sides[0];
            sides[2] = n > 2 ? sides[2] : sides[0];
            sides[3] = n > 3 ? sides[3] : sides[1];
        }
        else if (n != 4)
        {
            return false;
        }

        _r.ObjectViewBox = new ViewBoxSpec(kind, sides[0], sides[1], sides[2], sides[3]);
        return true;
    }

    private bool ParseScrollbarGutter(ComponentValueList v)
    {
        if (IsWord(v, "auto"))
        {
            _r.ScrollbarGutter = ScrollbarGutterKind.Auto;
            return true;
        }

        bool stable = false, both = false;
        foreach (ComponentValue cv in v)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (Ident(cv, "stable") && !stable)
            {
                stable = true;
            }
            else if (Ident(cv, "both-edges") && !both)
            {
                both = true;
            }
            else
            {
                return false;
            }
        }

        if (!stable)
        {
            return false;
        }

        _r.ScrollbarGutter = both ? ScrollbarGutterKind.StableBothEdges : ScrollbarGutterKind.Stable;
        return true;
    }

    private const int MaxCursorImages = 32;

    // CSS UI 4 §5.1: [ [ <url> [ <x> <y> ]? , ]* <cursor-keyword> ]. The images are the host's to fetch; the computed value keeps the
    // first one (with its hotspot) and the keyword. A malformed image makes the whole declaration invalid, as the grammar has no
    // error recovery inside the list.
    private bool ParseCursor(ComponentValueList v)
    {
        string? firstUrl = null;
        bool hasHotspot = false;
        float hotX = 0;
        float hotY = 0;
        int images = 0;
        int count = 0;
        ComponentValue p0 = default;
        ComponentValue p1 = default;
        ComponentValue p2 = default;
        foreach (ComponentValue cv in v)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (cv.Kind == ComponentValueKind.Token && cv.Token.Kind == CssTokenKind.Comma)
            {
                // An image segment: <url> or <url> <x> <y>.
                if ((count != 1 && count != 3) || !TryCursorUrl(p0, out string url) || images == MaxCursorImages)
                {
                    return false;
                }

                if (count == 3)
                {
                    if (!CursorNumber(p1, out double x) || !CursorNumber(p2, out double y))
                    {
                        return false;
                    }

                    if (images == 0)
                    {
                        hasHotspot = true;
                        hotX = (float)x;
                        hotY = (float)y;
                    }
                }

                if (images == 0)
                {
                    firstUrl = ResolveUrl(url);
                }

                images++;
                count = 0;
                continue;
            }

            switch (count)
            {
                case 0: p0 = cv; break;
                case 1: p1 = cv; break;
                case 2: p2 = cv; break;
                default: return false;
            }

            count++;
        }

        if (count != 1 || !IsIdent(p0))
        {
            return false;
        }

        int k = WordIndex(p0.Raw, CursorWords.All);
        if (k < 0)
        {
            return false;
        }

        _r.Cursor = (CursorKind)k;
        _r.CursorUrl = firstUrl;
        _r.CursorHasHotspot = hasHotspot;
        _r.CursorHotspotX = hotX;
        _r.CursorHotspotY = hotY;
        return true;
    }

    private static bool CursorNumber(ComponentValue part, out double value)
    {
        value = 0;
        if (part.Kind != ComponentValueKind.Token || part.Token.Kind != CssTokenKind.Number)
        {
            return false;
        }

        value = part.Token.NumberValue;
        return !double.IsNaN(value) && !double.IsInfinity(value);
    }

    private static bool TryCursorUrl(ComponentValue p, out string url)
    {
        url = string.Empty;
        if (p.Kind == ComponentValueKind.Token)
        {
            if (p.Token.Kind != CssTokenKind.Url)
            {
                return false;
            }

            url = p.Token.Value;
            return true;
        }

        if (p.Kind != ComponentValueKind.Function || !p.IsFunctionNamed("url"))
        {
            return false;
        }

        foreach (ComponentValue c in p.Children)
        {
            if (c.IsWhitespace)
            {
                continue;
            }

            if (c.Kind == ComponentValueKind.Token && c.Token.Kind == CssTokenKind.QuotedString)
            {
                url = c.Token.Value;
                return true;
            }

            return false;
        }

        return false;
    }

    // CSS Color Adjust 1 §2.1: normal | [ light | dark | <custom-ident> ]+ && only?. `only` stands first or last, once; `normal` stands alone;
    // a custom identifier is a scheme the engine does not know and is kept out of the computed value.
    private bool ParseColorScheme(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n < 1)
        {
            return false;
        }

        ColorSchemes found = ColorSchemes.Normal;
        for (int i = 0; i < n; i++)
        {
            ComponentValue p = _parts[i];
            if (!IsIdent(p))
            {
                return false;
            }

            ReadOnlySpan<char> w = p.Raw;
            if (w.Equals("normal", StringComparison.OrdinalIgnoreCase))
            {
                if (n != 1)
                {
                    return false;
                }
            }
            else if (w.Equals("light", StringComparison.OrdinalIgnoreCase))
            {
                found |= ColorSchemes.Light;
            }
            else if (w.Equals("dark", StringComparison.OrdinalIgnoreCase))
            {
                found |= ColorSchemes.Dark;
            }
            else if (w.Equals("only", StringComparison.OrdinalIgnoreCase))
            {
                if ((found & ColorSchemes.Only) != 0 || (i != 0 && i != n - 1) || n == 1)
                {
                    return false;
                }

                found |= ColorSchemes.Only;
            }
            else if (w.Equals("inherit", StringComparison.OrdinalIgnoreCase) || w.Equals("initial", StringComparison.OrdinalIgnoreCase)
                || w.Equals("unset", StringComparison.OrdinalIgnoreCase) || w.Equals("revert", StringComparison.OrdinalIgnoreCase) || w.Equals("default", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        _r.ColorScheme = found;
        return true;
    }

    private static readonly string[] OverlayWords = ["none", "auto"];

    private static void CopyInteractionProperty(PropertyId id, ref ComputedValues d, in ComputedValues s)
    {
        switch (id)
        {
            case PropertyId.PointerEvents: d.PointerEvents = s.PointerEvents; break;
            case PropertyId.Cursor: d.Cursor = s.Cursor; d.CursorUrl = s.CursorUrl; d.CursorHasHotspot = s.CursorHasHotspot; d.CursorHotspotX = s.CursorHotspotX; d.CursorHotspotY = s.CursorHotspotY; break;
            case PropertyId.ScrollbarWidth: d.ScrollbarWidth = s.ScrollbarWidth; break;
            case PropertyId.ScrollbarColor: d.ScrollbarColorAuto = s.ScrollbarColorAuto; d.ScrollbarThumbColor = s.ScrollbarThumbColor; d.ScrollbarTrackColor = s.ScrollbarTrackColor; break;
            case PropertyId.ScrollbarGutter: d.ScrollbarGutter = s.ScrollbarGutter; break;
            case PropertyId.ContentVisibility: d.ContentVisibility = s.ContentVisibility; break;
            case PropertyId.ContainIntrinsicWidth: d.ContainIntrinsicWidth = s.ContainIntrinsicWidth; d.ContainIntrinsicAuto = (byte)((d.ContainIntrinsicAuto & ~1) | (s.ContainIntrinsicAuto & 1)); break;
            case PropertyId.ContainIntrinsicHeight: d.ContainIntrinsicHeight = s.ContainIntrinsicHeight; d.ContainIntrinsicAuto = (byte)((d.ContainIntrinsicAuto & ~2) | (s.ContainIntrinsicAuto & 2)); break;
            case PropertyId.ScrollBehavior: d.ScrollBehavior = s.ScrollBehavior; break;
            case PropertyId.TouchAction: d.TouchAction = s.TouchAction; break;
            case PropertyId.OverflowAnchor: d.OverflowAnchor = s.OverflowAnchor; break;
            case PropertyId.ScrollSnapType: d.ScrollSnapType = s.ScrollSnapType; d.ScrollSnapStrictness = s.ScrollSnapStrictness; break;
            case PropertyId.ScrollSnapAlign: d.ScrollSnapAlignBlock = s.ScrollSnapAlignBlock; d.ScrollSnapAlignInline = s.ScrollSnapAlignInline; break;
            case PropertyId.ScrollSnapStop: d.ScrollSnapStop = s.ScrollSnapStop; break;
            case PropertyId.OverscrollBehaviorX: d.OverscrollX = s.OverscrollX; break;
            case PropertyId.OverscrollBehaviorY: d.OverscrollY = s.OverscrollY; break;
            case PropertyId.ScrollMarginTop: d.ScrollMarginTop = s.ScrollMarginTop; break;
            case PropertyId.ScrollMarginRight: d.ScrollMarginRight = s.ScrollMarginRight; break;
            case PropertyId.ScrollMarginBottom: d.ScrollMarginBottom = s.ScrollMarginBottom; break;
            case PropertyId.ScrollMarginLeft: d.ScrollMarginLeft = s.ScrollMarginLeft; break;
            case PropertyId.ScrollPaddingTop: d.ScrollPaddingTop = s.ScrollPaddingTop; break;
            case PropertyId.ScrollPaddingRight: d.ScrollPaddingRight = s.ScrollPaddingRight; break;
            case PropertyId.ScrollPaddingBottom: d.ScrollPaddingBottom = s.ScrollPaddingBottom; break;
            case PropertyId.ScrollPaddingLeft: d.ScrollPaddingLeft = s.ScrollPaddingLeft; break;
            case PropertyId.Contain: d.Contain = s.Contain; break;
            case PropertyId.ObjectViewBox: d.ObjectViewBox = s.ObjectViewBox; break;
            case PropertyId.ScrollInitialTarget: d.ScrollInitialTarget = s.ScrollInitialTarget; break;
            case PropertyId.HostScope: d.HostScope = s.HostScope; d.HasHostScope = s.HasHostScope; break;
            case PropertyId.Appearance: d.Appearance = s.Appearance; break;
            case PropertyId.CaretColor: d.CaretColor = s.CaretColor; d.CaretColorAuto = s.CaretColorAuto; break;
            case PropertyId.AccentColor: d.AccentColor = s.AccentColor; d.AccentColorAuto = s.AccentColorAuto; break;
            case PropertyId.ColorScheme: d.ColorScheme = s.ColorScheme; d.DarkScheme = s.DarkScheme; break;
            case PropertyId.TextOverflow: d.TextOverflow = s.TextOverflow; d.TextOverflowString = s.TextOverflowString; break;
            default: TextExt.Copy(id, ref d.Ext, in s.Ext); break;
        }
    }
}
