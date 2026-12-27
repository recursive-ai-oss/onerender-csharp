using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

// Parsing of the paint properties: backgrounds, gradients, border-image, shadows, outline, text decoration, object-fit and friends.
internal sealed partial class StyleComputer
{
    private static readonly string[] RepeatWords = ["repeat", "no-repeat", "space", "round"];
    private static readonly string[] BoxWords = ["border-box", "padding-box", "content-box", "text", "border-area"];
    private static readonly string[] AttachmentWords = ["scroll", "fixed", "local"];
    private static readonly string[] OutlineStyleWords = ["none", "hidden", "dotted", "dashed", "solid", "double", "groove", "ridge", "inset", "outset", "auto"];
    private static readonly string[] DecorationStyleWords = ["solid", "double", "dotted", "dashed", "wavy"];
    private static readonly string[] ObjectFitWords = ["fill", "contain", "cover", "none", "scale-down"];
    private static readonly string[] BorderRepeatWords = ["stretch", "repeat", "round", "space"];
    private static readonly string[] RenderingWords = ["auto", "smooth", "high-quality", "crisp-edges", "pixelated", "-webkit-optimize-contrast"];

    private bool ApplyPaint(PropertyId id, ComponentValueList v)
    {
        switch (id)
        {
            case PropertyId.BackgroundImage:
                return Layers(v, p => TryImage(p, out ImageSpec i) ? i : null, out ImageSpec[] images) && Bg(images: images);
            case PropertyId.BackgroundRepeat:
                return LayerSegments(v, ParseRepeatPair, out (BackgroundRepeatKind, BackgroundRepeatKind)[] repeats) && Bg(repeats: repeats);
            case PropertyId.BackgroundPositionX:
                return LayerSegments(v, (ComponentValue[] s, out PositionAxis a) => ParseAxis(s, true, out a), out PositionAxis[] xs) && Bg(positionsX: xs);
            case PropertyId.BackgroundPositionY:
                return LayerSegments(v, (ComponentValue[] s, out PositionAxis a) => ParseAxis(s, false, out a), out PositionAxis[] ys) && Bg(positionsY: ys);
            case PropertyId.BackgroundSize:
                return LayerSegments(v, ParseSizePair, out BackgroundSizeSpec[] sizes) && Bg(sizes: sizes);
            case PropertyId.BackgroundOrigin:
                return LayerSegments(v, (ComponentValue[] s, out BackgroundBoxKind k) => ParseBox(s, false, out k), out BackgroundBoxKind[] origins) && Bg(origins: origins);
            case PropertyId.BackgroundClip:
                return LayerSegments(v, (ComponentValue[] s, out BackgroundBoxKind k) => ParseBox(s, true, out k), out BackgroundBoxKind[] clips) && Bg(clips: clips);
            case PropertyId.BackgroundAttachment:
                return LayerSegments(v, ParseAttachment, out BackgroundAttachmentKind[] attachments) && Bg(attachments: attachments);
            case PropertyId.BorderImageSource:
                if (SinglePart(v, out ComponentValue sp) && TryImage(sp, out ImageSpec src))
                {
                    _r.BorderImage = _r.BorderImage.With(source: src);
                    return true;
                }

                return false;
            case PropertyId.BorderImageSlice: return ParseBorderImageSlice(v);
            case PropertyId.BorderImageWidth: return ParseBorderImageSides(v, true);
            case PropertyId.BorderImageOutset: return ParseBorderImageSides(v, false);
            case PropertyId.BorderImageRepeat: return ParseBorderImageRepeat(v);
            case PropertyId.BoxShadow: return ParseShadows(v, true, out ShadowList bs) && Assign(ref _r, bs, true);
            case PropertyId.TextShadow: return ParseShadows(v, false, out ShadowList ts) && Assign(ref _r, ts, false);
            case PropertyId.OutlineWidth:
                if (ParseLineWidth(v, out double ow))
                {
                    // CSS UI 4 section 4.1: like border widths, an outline width computes to whole pixels, at least one when it is above zero.
                    _r.OutlineWidth = ow > 0 ? Math.Max(1, Math.Floor(ow)) : 0;
                    return true;
                }

                return false;
            case PropertyId.OutlineStyle:
                if (Word(v, OutlineStyleWords, out int os) && os != 1)
                {
                    _r.OutlineAuto = os == 10;
                    _r.OutlineStyle = os == 10 ? BorderStyleKind.None : (BorderStyleKind)os;
                    return true;
                }

                return false;
            case PropertyId.OutlineColor:
                if (IsWord(v, "invert") || IsWord(v, "auto"))
                {
                    _r.OutlineColor = ColorValue.CurrentColor;
                    return true;
                }

                return TryColorList(v, out ColorValue oc) && SetColor(ref _r, id, oc);
            case PropertyId.OutlineOffset:
                if (IsWord(v, "inset"))
                {
                    _r.OutlineOffset = 0;
                    _r.OutlineOffsetInset = true;
                    return true;
                }

                if (Len(v, LengthAllow.Length, out Length off))
                {
                    _r.OutlineOffset = off.Value;
                    _r.OutlineOffsetInset = false;
                    return true;
                }

                return false;
            case PropertyId.TextDecorationLine: return ParseDecorationLine(v);
            case PropertyId.TextDecorationStyle:
                if (Word(v, DecorationStyleWords, out int ds))
                {
                    _r.TextDecorationStyle = (TextDecorationStyleKind)ds;
                    return true;
                }

                return false;
            case PropertyId.TextDecorationColor:
                return TryColorList(v, out ColorValue dc) && SetColor(ref _r, id, dc);
            case PropertyId.TextDecorationThickness:
                if (IsWord(v, "auto"))
                {
                    _r.TextDecorationThickness = Length.Auto;
                    return true;
                }

                if (IsWord(v, "from-font"))
                {
                    _r.TextDecorationThickness = Length.Normal;
                    return true;
                }

                if (Len(v, LengthAllow.Percent | LengthAllow.NonNegative, out Length th))
                {
                    _r.TextDecorationThickness = th;
                    return true;
                }

                return false;
            case PropertyId.TextUnderlineOffset:
                if (IsWord(v, "auto"))
                {
                    _r.TextUnderlineOffset = Length.Auto;
                    return true;
                }

                if (Len(v, LengthAllow.Percent, out Length uo))
                {
                    _r.TextUnderlineOffset = uo;
                    return true;
                }

                return false;
            case PropertyId.TextUnderlinePosition:
                return ParseUnderlinePosition(v);
            case PropertyId.ObjectFit:
                if (Word(v, ObjectFitWords, out int of))
                {
                    _r.ObjectFit = (ObjectFitKind)of;
                    return true;
                }

                return false;
            case PropertyId.ObjectPosition:
            {
                int n = SplitParts(v);
                if (n < 1 || !ParsePosition(_parts.AsSpan(0, n), out PositionSpec pos))
                {
                    return false;
                }

                _r.ObjectPosition = pos;
                return true;
            }

            case PropertyId.ImageRendering:
                if (Word(v, RenderingWords, out int ir))
                {
                    _r.ImageRendering = ir switch { 0 => ImageRenderingKind.Auto, 1 or 2 => ImageRenderingKind.Smooth, 3 or 5 => ImageRenderingKind.CrispEdges, _ => ImageRenderingKind.Pixelated };
                    return true;
                }

                return false;
            case PropertyId.ListStyleImage:
                if (SinglePart(v, out ComponentValue lp) && TryImage(lp, out ImageSpec li))
                {
                    _r.ListStyleImage = li;
                    return true;
                }

                return false;
            default:
                return ApplyEffects(id, v);
        }
    }

    private static bool Assign(ref ComputedValues r, ShadowList list, bool box)
    {
        if (box)
        {
            r.BoxShadow = list;
        }
        else
        {
            r.TextShadow = list;
        }

        return true;
    }

    private static bool SetColor(ref ComputedValues r, PropertyId id, ColorValue c)
    {
        if (id == PropertyId.OutlineColor)
        {
            r.OutlineColor = c;
        }
        else
        {
            r.TextDecorationColor = c;
        }

        return true;
    }

    private bool Bg(
        ImageSpec[]? images = null,
        (BackgroundRepeatKind X, BackgroundRepeatKind Y)[]? repeats = null,
        PositionAxis[]? positionsX = null,
        PositionAxis[]? positionsY = null,
        BackgroundSizeSpec[]? sizes = null,
        BackgroundBoxKind[]? origins = null,
        BackgroundBoxKind[]? clips = null,
        BackgroundAttachmentKind[]? attachments = null)
    {
        _r.Background = _r.Background.With(images, repeats, positionsX, positionsY, sizes, origins, clips, attachments);
        return true;
    }

    private static void CopyPaintProperty(PropertyId id, ref ComputedValues d, in ComputedValues s, bool fromParent)
    {
        switch (id)
        {
            case PropertyId.BackgroundImage: d.Background = d.Background.With(images: s.Background.Images); break;
            case PropertyId.BackgroundRepeat: d.Background = d.Background.With(repeats: s.Background.Repeats); break;
            case PropertyId.BackgroundPositionX: d.Background = d.Background.With(positionsX: s.Background.PositionsX); break;
            case PropertyId.BackgroundPositionY: d.Background = d.Background.With(positionsY: s.Background.PositionsY); break;
            case PropertyId.BackgroundSize: d.Background = d.Background.With(sizes: s.Background.Sizes); break;
            case PropertyId.BackgroundOrigin: d.Background = d.Background.With(origins: s.Background.Origins); break;
            case PropertyId.BackgroundClip: d.Background = d.Background.With(clips: s.Background.Clips); break;
            case PropertyId.BackgroundAttachment: d.Background = d.Background.With(attachments: s.Background.Attachments); break;
            case PropertyId.BorderImageSource: d.BorderImage = d.BorderImage.With(source: s.BorderImage.Source); break;
            case PropertyId.BorderImageSlice: d.BorderImage = d.BorderImage.With(slice: s.BorderImage.Slice, fill: s.BorderImage.Fill); break;
            case PropertyId.BorderImageWidth: d.BorderImage = d.BorderImage.With(width: s.BorderImage.Width); break;
            case PropertyId.BorderImageOutset: d.BorderImage = d.BorderImage.With(outset: s.BorderImage.Outset); break;
            case PropertyId.BorderImageRepeat: d.BorderImage = d.BorderImage.With(rx: s.BorderImage.RepeatX, ry: s.BorderImage.RepeatY); break;
            case PropertyId.BoxShadow: d.BoxShadow = s.BoxShadow; break;
            case PropertyId.TextShadow: d.TextShadow = s.TextShadow; break;
            case PropertyId.OutlineWidth: d.OutlineWidth = fromParent ? Math.Max(s.OutlineWidth, s.Ext.OutlineWidthDeclared) : s.OutlineWidth; break;
            case PropertyId.OutlineStyle: d.OutlineStyle = s.OutlineStyle; d.OutlineAuto = s.OutlineAuto; break;
            case PropertyId.OutlineColor: d.OutlineColor = s.OutlineColor; break;
            case PropertyId.OutlineOffset: d.OutlineOffset = s.OutlineOffset; d.OutlineOffsetInset = s.OutlineOffsetInset; break;
            case PropertyId.TextDecorationLine: d.TextDecorationLine = s.TextDecorationLine; break;
            case PropertyId.TextDecorationStyle: d.TextDecorationStyle = s.TextDecorationStyle; break;
            case PropertyId.TextDecorationColor: d.TextDecorationColor = s.TextDecorationColor; break;
            case PropertyId.TextDecorationThickness: d.TextDecorationThickness = s.TextDecorationThickness; break;
            case PropertyId.TextUnderlineOffset: d.TextUnderlineOffset = s.TextUnderlineOffset; break;
            case PropertyId.TextUnderlinePosition: d.TextUnderlinePosition = s.TextUnderlinePosition; break;
            case PropertyId.ObjectFit: d.ObjectFit = s.ObjectFit; break;
            case PropertyId.ObjectPosition: d.ObjectPosition = s.ObjectPosition; break;
            case PropertyId.ImageRendering: d.ImageRendering = s.ImageRendering; break;
            case PropertyId.ListStyleImage: d.ListStyleImage = s.ListStyleImage; break;
        }
    }

    // ---- lists ----

    private delegate bool SegmentParser<T>(ComponentValue[] segment, out T result);

    /// <summary>Splits at top-level commas into segments of non-whitespace component values. Empty segments make the value invalid.</summary>
    private static bool SplitCommas(ComponentValueList v, out List<ComponentValue[]> segments, int maxSegments = 64)
    {
        segments = [];
        var cur = new List<ComponentValue>();
        foreach (ComponentValue cv in v)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (cv.Kind == ComponentValueKind.Token && cv.Token.Kind == CssTokenKind.Comma)
            {
                if (cur.Count == 0)
                {
                    return false;
                }

                segments.Add(cur.ToArray());
                cur.Clear();
                continue;
            }

            cur.Add(cv);
            if (segments.Count > maxSegments || cur.Count > MaxParts)
            {
                return false;
            }
        }

        if (cur.Count == 0)
        {
            return false;
        }

        segments.Add(cur.ToArray());
        return true;
    }

    private static bool Layers(ComponentValueList v, Func<ComponentValue, ImageSpec?> parse, out ImageSpec[] result)
    {
        result = [];
        if (!SplitCommas(v, out List<ComponentValue[]> segs))
        {
            return false;
        }

        result = new ImageSpec[segs.Count];
        for (int i = 0; i < segs.Count; i++)
        {
            if (segs[i].Length != 1 || parse(segs[i][0]) is not { } image)
            {
                return false;
            }

            result[i] = image;
        }

        return true;
    }

    private static bool LayerSegments<T>(ComponentValueList v, SegmentParser<T> parse, out T[] result)
    {
        result = [];
        if (!SplitCommas(v, out List<ComponentValue[]> segs))
        {
            return false;
        }

        result = new T[segs.Count];
        for (int i = 0; i < segs.Count; i++)
        {
            if (!parse(segs[i], out result[i]))
            {
                return false;
            }
        }

        return true;
    }

    // ---- small value parsers ----

    // The environment colors are parsed in: light-dark() picks by the element's used color scheme (CSS Color 5 §4).
    private static readonly ColorParseOptions DarkColorOptions = new() { DarkScheme = true };

    private ColorParseOptions ColorOptions => _r.DarkScheme ? DarkColorOptions : ColorParseOptions.Default;

    // A parsed color as a computed one. A system color keyword takes its value under the element's used scheme (CSS Color Adjust 1 §2.2).
    private ColorValue ToColorValue(in CssColor c)
    {
        if (c.Kind == ColorKind.CurrentColorFunction)
        {
            return new ColorValue(c);
        }

        if (c.SystemName is { } system && SystemColors.TryResolve(system, _r.DarkScheme, _env.Palette, out ColorValue resolved))
        {
            return resolved;
        }

        (double r, double g, double b, double a) = c.ToSrgb();
        if (!c.IsLegacy && c.Space is not (ColorSpace.Hsl or ColorSpace.Hwb) && !(_legacyFunction && c.MissingMask != 0))
        {
            // CSS Color 4 §15: a color written in a modern space keeps its components in the serialization.
            return new ColorValue((float)r, (float)g, (float)b, (float)a, (byte)((int)c.Space + 1), (float)c.C1, (float)c.C2, (float)c.C3, c.MissingMask);
        }

        // A `none` component written in rgb(), hsl() or hwb() still serializes as the legacy form but the color is no longer a legacy color for
        // interpolation (CSS Color 4 §12.1), so the mask stays with it.
        return c.MissingMask == 0 ? new ColorValue((float)r, (float)g, (float)b, (float)a)
            : new ColorValue((float)r, (float)g, (float)b, (float)a, 0, 0, 0, 0, (byte)(c.MissingMask | (_legacyFunction ? 0 : ColorValue.FromHslMask)));
    }

    // CSS Color 4 §15.1: rgb() with a none component still serializes as the legacy rgb(), as hsl() and hwb() always do.
    private bool _legacyFunction;

    private static bool IsLegacyFunction(ComponentValue p) =>
        p.Kind == ComponentValueKind.Function && (p.IsFunctionNamed("rgb") || p.IsFunctionNamed("rgba"));

    private bool TryColorPart(ComponentValue p, out ColorValue color)
    {
        color = default;
        if (!CssColor.TryParse(ListOf(p), out CssColor c, ColorOptions))
        {
            return false;
        }

        _legacyFunction = IsLegacyFunction(p);
        color = c.IsCurrentColor ? ColorValue.CurrentColor : ToColorValue(in c);
        _legacyFunction = false;
        return true;
    }

    private bool TryColorList(ComponentValueList v, out ColorValue color)
    {
        color = default;
        return SinglePart(v, out ComponentValue p) && TryColorPart(p, out color);
    }

    private bool TryLengthPart(ComponentValue p, LengthAllow allow, out Length l) => Len(ListOf(p), allow, out l);

    private bool TryAnglePart(ComponentValue p, out double radians)
    {
        radians = 0;
        if (p.Kind == ComponentValueKind.Function && CssQuantity.TryParse(ListOf(p), QuantityKinds.Angle, out CssQuantity math))
        {
            // CSS Values 4 §10: calc(), min(), max(), clamp(), round() and the trigonometric functions can make an angle; sign() and
            // atan2() may take lengths in font or viewport units, so the element's length context is used. The result is in degrees.
            radians = math.Resolve(in _ctx) * Math.PI / 180;
            // CSS Values 4 section 10.9: not a number is zero; an infinite angle has no direction left to keep, so it is zero as well.
            radians = double.IsFinite(radians) ? radians : 0;
            return true;
        }

        if (p.Kind != ComponentValueKind.Token)
        {
            return false;
        }

        CssToken t = p.Token;
        if (t.Kind == CssTokenKind.Number && t.NumberValue == 0)
        {
            return true;
        }

        if (t.Kind != CssTokenKind.Dimension)
        {
            return false;
        }

        double n = t.NumberValue;
        string unit = t.Value;
        if (unit.Equals("deg", StringComparison.OrdinalIgnoreCase))
        {
            radians = n * Math.PI / 180;
        }
        else if (unit.Equals("grad", StringComparison.OrdinalIgnoreCase))
        {
            radians = n * Math.PI / 200;
        }
        else if (unit.Equals("rad", StringComparison.OrdinalIgnoreCase))
        {
            radians = n;
        }
        else if (unit.Equals("turn", StringComparison.OrdinalIgnoreCase))
        {
            radians = n * 2 * Math.PI;
        }
        else
        {
            return false;
        }

        return double.IsFinite(radians);
    }

    private static bool Ident(ComponentValue p, string word) => IsIdent(p) && p.Raw.Equals(word, StringComparison.OrdinalIgnoreCase);

    // ---- images and gradients ----

    /// <summary>
    /// CSS Values 4 §4.5.1: a relative <c>url()</c> resolves against the style sheet that holds the declaration, so its computed value is
    /// absolute. Without a sheet URL (inline style, the builder, an address with a scheme, a same-document <c>#fragment</c>) the text stays
    /// as written and the host resolves it against the document. Runs once per cascade of a node, never per frame.
    /// </summary>
    private string ResolveUrl(string url)
    {
        if (!_resolveUrls || url.Length == 0 || url[0] == '#' || HasScheme(url) || _source.SheetUrl(_applying) is not { } sheet)
        {
            return url;
        }

        return ResourceAddress.Resolve(sheet, url);
    }

    private static bool HasScheme(string url)
    {
        // RFC 3986 §3.1: ALPHA *( ALPHA / DIGIT / "+" / "-" / "." ) ":"
        if (!char.IsAsciiLetter(url[0]))
        {
            return false;
        }

        for (int i = 1; i < url.Length; i++)
        {
            char c = url[i];
            if (c == ':')
            {
                return true;
            }

            if (!char.IsAsciiLetterOrDigit(c) && c != '+' && c != '-' && c != '.')
            {
                return false;
            }
        }

        return false;
    }

    // The hosts asked for the key of an address with request modifiers; null where there is none to ask (validation, the builder).
    internal Painting.IImageSource? ImageKeys { get; set; }

    internal Tree.IResourceResolver? FileKeys { get; set; }

    private ImageSpec UrlImage(string url, UrlRequestModifiers? modifiers) =>
        modifiers is { } m && ImageKeys is { } host
            ? ImageSpec.FromRequest(host.AddressWithModifiers(url, m), url, m)
            : ImageSpec.FromUrl(url);

    private FilterFunction UrlFilter(string url, UrlRequestModifiers? modifiers) =>
        modifiers is { } m && FileKeys is { } host
            ? new FilterFunction(FilterKind.Url, 0, 0, 0, default, host.AddressWithModifiers(url, m)) { Request = (url, m) }
            : new FilterFunction(FilterKind.Url, 0, 0, 0, default, url);

    private bool TryImage(ComponentValue p, out ImageSpec image)
    {
        image = ImageSpec.None;
        if (p.Kind == ComponentValueKind.Token)
        {
            if (p.Token.Kind == CssTokenKind.Url)
            {
                image = ImageSpec.FromUrl(ResolveUrl(p.Token.Value));
                return true;
            }

            return Ident(p, "none");
        }

        if (p.Kind != ComponentValueKind.Function)
        {
            return false;
        }

        if (p.IsFunctionNamed("url"))
        {
            foreach (ComponentValue c in p.Children)
            {
                if (c.IsWhitespace)
                {
                    continue;
                }

                if (c.Kind == ComponentValueKind.Token && c.Token.Kind == CssTokenKind.QuotedString)
                {
                    image = UrlImage(ResolveUrl(c.Token.Value), UrlRequestModifiers.Of(p.Children));
                    return true;
                }

                return false;
            }

            return false;
        }

        if (p.IsFunctionNamed("light-dark"))
        {
            // CSS Color 5 section 4: light-dark() takes two images as well as two colors and picks by the used color scheme.
            if (!SplitCommas(p.Children, out List<ComponentValue[]> pair) || pair.Count != 2 || pair[0].Length != 1 || pair[1].Length != 1
                || !TryImage(pair[0][0], out ImageSpec light) || !TryImage(pair[1][0], out ImageSpec dark))
            {
                return false;
            }

            image = _r.DarkScheme ? dark : light;
            return true;
        }

        if (p.IsFunctionNamed("image-set") || p.IsFunctionNamed("-webkit-image-set"))
        {
            return TryImageSet(p, out image);
        }

        if (p.IsFunctionNamed("cross-fade"))
        {
            return TryCrossFade(p, out image);
        }

        if (p.IsFunctionNamed("paint"))
        {
            return TryPaintFunction(p, out image);
        }

        if (p.IsFunctionNamed("filter"))
        {
            // Filter Effects 1 §6: filter(<image>, <filter-value-list>).
            if (!SplitCommas(p.Children, out List<ComponentValue[]> parts) || parts.Count != 2 || parts[0].Length != 1
                || !TryImage(parts[0][0], out ImageSpec inner) || inner.Kind is ImageSourceKind.None or ImageSourceKind.Filter)
            {
                return false;
            }

            var filterText = new System.Text.StringBuilder();
            foreach (ComponentValue cv in parts[1])
            {
                filterText.Append(cv.Raw).Append(' ');
            }

            if (!ParseFilterList(CssTree.ParseComponentValueList(filterText.ToString()).Values, out FilterSpec filter) || filter.IsNone)
            {
                return false;
            }

            image = ImageSpec.FromFilter(inner, filter);
            return true;
        }

        if (p.IsFunctionNamed("image-set") || p.IsFunctionNamed("-webkit-image-set"))
        {
            return TryImageSet(p, out image);
        }

        if (p.IsFunctionNamed("image") && SinglePart(p.Children, out ComponentValue imageColorPart) && TryColorPart(imageColorPart, out ColorValue solid))
        {
            // CSS Images 4 §2.5: image(<color>) is an image of that one color, which is how a gradient of two equal stops paints.
            var flat = new GradientStopSpec(solid, Length.Auto, false);
            image = ImageSpec.FromGradient(new GradientSpec(GradientKind.Linear, false, [flat, flat]));
            return true;
        }

        string name = p.Token.Value;
        GradientKind kind;
        bool repeating = name.StartsWith("repeating-", StringComparison.OrdinalIgnoreCase);
        string baseName = repeating ? name.Substring(10) : name;
        if (baseName.Equals("linear-gradient", StringComparison.OrdinalIgnoreCase))
        {
            kind = GradientKind.Linear;
        }
        else if (baseName.Equals("radial-gradient", StringComparison.OrdinalIgnoreCase))
        {
            kind = GradientKind.Radial;
        }
        else if (baseName.Equals("conic-gradient", StringComparison.OrdinalIgnoreCase))
        {
            kind = GradientKind.Conic;
        }
        else
        {
            return false;
        }

        if (!ParseGradient(p.Children, kind, repeating, out GradientSpec? g))
        {
            return false;
        }

        image = ImageSpec.FromGradient(g!);
        return true;
    }

    private const int MaxCrossFadeItems = 64;

    // CSS Images 4 §2.6: cross-fade( [ <image> | <color> ] && <percentage [0,100]>? , ... ). Omitted percentages share what the written ones
    // leave of 100% (floored at 0%) at computed-value time, and a directly nested cross-fade() is flattened by distributing its percentage (§2.6.3).
    private const int MaxPaintArguments = 64;
    private const int MaxPaintArgumentLength = 4096;

    // CSS Painting API 1 section 3: paint( <ident>, <declaration-value>? ).
    private static bool TryPaintFunction(ComponentValue fn, out ImageSpec image)
    {
        image = ImageSpec.None;
        string? name = null;
        var arguments = new List<string>();
        var argument = new System.Text.StringBuilder();
        bool comma = false;
        foreach (ComponentValue c in fn.Children)
        {
            bool separator = c.Kind == ComponentValueKind.Token && c.Token.Kind == CssTokenKind.Comma;
            if (name is null)
            {
                if (c.IsWhitespace)
                {
                    continue;
                }

                if (c.Kind != ComponentValueKind.Token || c.Token.Kind != CssTokenKind.Ident)
                {
                    return false;
                }

                name = c.Token.Value;
            }
            else if (!comma)
            {
                if (c.IsWhitespace)
                {
                    continue;
                }

                if (!separator)
                {
                    return false;
                }

                comma = true;
            }
            else if (separator)
            {
                if (!Add())
                {
                    return false;
                }
            }
            else
            {
                argument.Append(c.Raw);
                if (argument.Length > MaxPaintArgumentLength)
                {
                    return false;
                }
            }
        }

        if (name is null || (comma && !Add()))
        {
            return false;
        }

        image = ImageSpec.FromPaint(new PaintFunction(name, [.. arguments]));
        return true;

        bool Add()
        {
            string text = argument.ToString().Trim();
            argument.Clear();
            arguments.Add(text);
            return text.Length > 0 && arguments.Count <= MaxPaintArguments;
        }
    }

    private bool TryCrossFade(ComponentValue fn, out ImageSpec image)
    {
        image = ImageSpec.None;
        if (!SplitCommas(fn.Children, out List<ComponentValue[]> args) || args.Count == 0 || args.Count > MaxCrossFadeItems)
        {
            return false;
        }

        var items = new List<CrossFadeItem>(args.Count);
        double sum = 0;
        int omitted = 0;
        foreach (ComponentValue[] arg in args)
        {
            if (arg.Length is < 1 or > 2)
            {
                return false;
            }

            double percent = -1;
            ComponentValue? subject = null;
            foreach (ComponentValue part in arg)
            {
                if (part.Kind == ComponentValueKind.Token && part.Token.Kind == CssTokenKind.Percentage)
                {
                    if (percent >= 0 || !(part.Token.NumberValue >= 0 && part.Token.NumberValue <= 100))
                    {
                        return false;
                    }

                    percent = part.Token.NumberValue;
                }
                else if (subject is null)
                {
                    subject = part;
                }
                else
                {
                    return false;
                }
            }

            if (subject is not { } s)
            {
                return false;
            }

            ImageSpec? img = null;
            ColorValue color = default;
            // image(<color>) is a solid-color image (Images 4 section 2.5), the same as the bare color here.
            bool imageColor = s.IsFunctionNamed("image") && SinglePart(s.Children, out ComponentValue innerColor) && TryColorPart(innerColor, out color);
            if (!imageColor && !TryColorPart(s, out color))
            {
                if (!TryImage(s, out ImageSpec parsed) || parsed.Kind == ImageSourceKind.None)
                {
                    return false;
                }

                img = parsed;
            }

            if (percent < 0)
            {
                omitted++;
            }
            else
            {
                sum += percent;
            }

            items.Add(new CrossFadeItem(img, color, percent));
        }

        double share = omitted > 0 ? Math.Max(0, 100 - sum) / omitted : 0;
        var flat = new List<CrossFadeItem>(items.Count);
        foreach (CrossFadeItem it in items)
        {
            double pct = it.Percent >= 0 ? it.Percent : share;
            if (it.Image is { Kind: ImageSourceKind.CrossFade, FadeItems: { } inner })
            {
                foreach (CrossFadeItem n in inner)
                {
                    flat.Add(n with { Percent = n.Percent * pct / 100 });
                }
            }
            else
            {
                flat.Add(it with { Percent = pct });
            }

            if (flat.Count > MaxCrossFadeItems * 4)
            {
                return false;
            }
        }

        image = ImageSpec.FromCrossFade(flat.ToArray());
        return true;
    }

    // CSS Images 4 §2.4: image-set( [ <image> | <string> ] [ <resolution> || type(<string>) ]? , ... ). The chosen candidate is the lowest
    // resolution that is at least the device pixel ratio, else the highest; the computed value keeps every candidate.
    private bool TryImageSet(ComponentValue fn, out ImageSpec image)
    {
        image = ImageSpec.None;
        if (!SplitCommas(fn.Children, out List<ComponentValue[]> candidates) || candidates.Count == 0)
        {
            return false;
        }

        var items = new ImageSetItem[candidates.Count];
        double dpr = _env.DevicePixelRatio > 0 ? _env.DevicePixelRatio : 1;
        int best = -1;
        for (int i = 0; i < candidates.Count; i++)
        {
            ComponentValue[] c = candidates[i];
            ImageSpec spec;
            if (c[0].Kind == ComponentValueKind.Token && c[0].Token.Kind == CssTokenKind.QuotedString)
            {
                spec = ImageSpec.FromUrl(ResolveUrl(c[0].Token.Value));
            }
            else if (!TryImage(c[0], out spec) || spec.Kind == ImageSourceKind.None)
            {
                return false;
            }

            double resolution = 1;
            string? type = null;
            bool haveResolution = false;
            for (int j = 1; j < c.Length; j++)
            {
                ComponentValue part = c[j];
                if (part.Kind is ComponentValueKind.Token or ComponentValueKind.Function && !haveResolution && !part.IsFunctionNamed("type")
                    && CssQuantity.TryParse(ListOf(part), QuantityKinds.Resolution, out CssQuantity quantity))
                {
                    // calc() is allowed and clamps to the range; a literal must be positive (CSS Images 4 section 2.4).
                    LengthContext none = default;
                    resolution = quantity.Resolve(in none);
                    if (!(resolution > 0) || !double.IsFinite(resolution))
                    {
                        return false;
                    }

                    haveResolution = true;
                }
                else if (part.IsFunctionNamed("type") && type is null && SinglePart(part.Children, out ComponentValue t) && t.Kind == ComponentValueKind.Token && t.Token.Kind == CssTokenKind.QuotedString)
                {
                    type = t.Token.Value;
                }
                else
                {
                    return false;
                }
            }

            items[i] = new ImageSetItem(spec, resolution, type);
            if ((type is null || IsSupportedImageType(type))
                && (best < 0 || (items[best].Resolution < dpr ? resolution > items[best].Resolution : resolution >= dpr && resolution < items[best].Resolution)))
            {
                best = i;
            }
        }

        // With no option of a supported type the declaration stays valid and the image is empty (CSS Images 4 section 2.4).
        image = best < 0 ? ImageSpec.FromSet(ImageSpec.None, 1, items) : ImageSpec.FromSet(items[best].Image, items[best].Resolution, items);
        return true;
    }

    private static readonly string[] ImageTypes = ["image/png", "image/apng", "image/jpeg", "image/gif", "image/webp", "image/bmp", "image/svg+xml"];

    private static bool IsSupportedImageType(string type) => Array.Exists(ImageTypes, t => t.Equals(type, StringComparison.OrdinalIgnoreCase));

    private bool ParseGradient(ComponentValueList args, GradientKind kind, bool repeating, out GradientSpec? gradient)
    {
        gradient = null;
        if (!SplitCommas(args, out List<ComponentValue[]> segs))
        {
            return false;
        }

        int first = 0;
        // Images 3 §3.1: without a direction a linear gradient runs `to bottom` (180deg); a conic one starts at 0.
        double angle = kind == GradientKind.Linear ? Math.PI : 0;
        bool corner = false;
        int cx = 0, cy = 0;
        bool circle = false;
        RadialExtent extent = RadialExtent.FarthestCorner;
        Length rx = Length.Zero, ry = Length.Zero;
        PositionAxis centerX = CenterAxis, centerY = CenterAxis;
        ComponentValue[] head = segs[0];
        string? header = null;
        bool interpolation = false;
        byte space = 0;
        int hueMethod = 0;
        if (!SplitInterpolation(ref head, out interpolation, out space, out hueMethod))
        {
            return false;
        }

        if (interpolation && head.Length == 0)
        {
            first = 1;
        }

        switch (head.Length == 0 ? (GradientKind)255 : kind)
        {
            case GradientKind.Linear:
                if (head.Length == 1 && TryAnglePart(head[0], out double a))
                {
                    angle = a;
                    first = 1;
                }
                else if (Ident(head[0], "to"))
                {
                    if (!ParseLinearSide(head, out angle, out corner, out cx, out cy))
                    {
                        return false;
                    }

                    first = 1;
                }

                break;
            case GradientKind.Radial:
                if (IsRadialConfig(head))
                {
                    if (!ParseRadialConfig(head, out circle, out extent, out rx, out ry, out centerX, out centerY))
                    {
                        return false;
                    }

                    first = 1;
                }

                break;
            case (GradientKind)255:
                break;
            default:
                if (Ident(head[0], "from") || Ident(head[0], "at"))
                {
                    if (!ParseConicConfig(head, out angle, out centerX, out centerY))
                    {
                        return false;
                    }

                    first = 1;
                }

                break;
        }

        if (first == 1)
        {
            var text = new System.Text.StringBuilder();
            switch (head.Length == 0 ? (GradientKind)255 : kind)
            {
                case GradientKind.Linear:
                    AppendLinearHeader(text, head, angle);
                    break;
                case GradientKind.Radial:
                    if (extent == RadialExtent.Explicit)
                    {
                        text.Append(RadiusText(rx));
                        if (!circle)
                        {
                            text.Append(' ').Append(RadiusText(ry));
                        }
                    }
                    else
                    {
                        // The defaults (ellipse, farthest-corner, the center) are left out (CSS Images 3 section 3.2).
                        text.Append(circle ? "circle" : string.Empty);
                        if (extent != RadialExtent.FarthestCorner)
                        {
                            text.Append(text.Length > 0 ? " " : string.Empty).Append(ExtentWord(extent));
                        }
                    }

                    AppendCenter(text, centerX, centerY);
                    break;
                case GradientKind.Conic:
                    if (angle != 0)
                    {
                        text.Append("from ").Append(CssText.Number(angle * 180 / Math.PI)).Append("deg");
                    }

                    AppendCenter(text, centerX, centerY);
                    break;
            }

            if (interpolation)
            {
                text.Append(text.Length > 0 ? " " : string.Empty).Append("in ").Append(InterpolationSpaceWord(space));
                if (hueMethod != 0)
                {
                    text.Append(' ').Append(HueMethods[hueMethod]).Append(" hue");
                }
            }

            header = text.Length > 0 ? text.ToString() : null;
        }

        var stops = new List<GradientStopSpec>();
        bool lastHint = true;
        for (int i = first; i < segs.Count; i++)
        {
            if (!ParseStop(segs[i], kind == GradientKind.Conic, stops, lastHint, out lastHint))
            {
                return false;
            }
        }

        if (!lastHint && stops.Count == 1)
        {
            // CSS Images 3 §3.4.3: a gradient with one color stop is that color alone, as two stops of it would be.
            stops.Add(stops[0]);
        }

        if (lastHint || stops.Count < 2)
        {
            return false;
        }

        gradient = new GradientSpec(kind, repeating, stops.ToArray())
        {
            Angle = angle,
            CornerKeyword = corner,
            CornerX = cx,
            CornerY = cy,
            Circle = circle,
            Extent = extent,
            RadiusX = rx,
            RadiusY = ry,
            CenterX = centerX,
            CenterY = centerY,
            Header = header,
            InterpolationSpace = space,
            HueMethod = (byte)hueMethod,
        };
        return true;
    }

    private static string RadiusText(Length l) => l.Kind == LengthKind.Px && l.Value < 0 ? "0px" : l.ToCss();

    private static string ExtentWord(RadialExtent extent) => extent switch
    {
        RadialExtent.ClosestCorner => "closest-corner",
        RadialExtent.FarthestSide => "farthest-side",
        RadialExtent.ClosestSide => "closest-side",
        _ => "farthest-corner",
    };

    private static void AppendCenter(System.Text.StringBuilder text, PositionAxis x, PositionAxis y)
    {
        string position = ShapeText.Position(new PositionSpec(x, y));
        if (position != "50% 50%")
        {
            text.Append(text.Length > 0 ? " at " : "at ").Append(position);
        }
    }

    // CSS Images 3 section 3.1: an angle in degrees, or `to` with the horizontal side first; `to bottom` is the default and is left out.
    private static void AppendLinearHeader(System.Text.StringBuilder text, ComponentValue[] head, double angle)
    {
        if (!Ident(head[0], "to"))
        {
            text.Append(CssText.Number(angle * 180 / Math.PI)).Append("deg");
            return;
        }

        string? horizontal = null, vertical = null;
        for (int i = 1; i < head.Length; i++)
        {
            if (Ident(head[i], "left") || Ident(head[i], "right"))
            {
                horizontal = Ident(head[i], "left") ? "left" : "right";
            }
            else if (Ident(head[i], "top") || Ident(head[i], "bottom"))
            {
                vertical = Ident(head[i], "top") ? "top" : "bottom";
            }
        }

        if (horizontal is null && vertical == "bottom")
        {
            return;
        }

        text.Append("to ").Append(horizontal);
        if (vertical is not null)
        {
            text.Append(horizontal is null ? string.Empty : " ").Append(vertical);
        }
    }

    private static string InterpolationSpaceWord(byte space)
    {
        for (int i = 0; i < InterpolationSpaceIds.Length; i++)
        {
            if (InterpolationSpaceIds[i] + 1 == space)
            {
                return InterpolationSpaces[i];
            }
        }

        return "srgb";
    }

    private static readonly string[] InterpolationSpaces = ["srgb", "srgb-linear", "display-p3", "display-p3-linear", "a98-rgb", "prophoto-rgb", "rec2020", "lab", "oklab", "xyz", "xyz-d50", "xyz-d65", "hsl", "hwb", "lch", "oklch"];
    private static readonly string[] HueMethods = ["shorter", "longer", "increasing", "decreasing"];

    // RecursiveAI.OneHtml.Css.ColorSpace values of InterpolationSpaces, in the same order.
    private static readonly byte[] InterpolationSpaceIds =
    [
        (byte)RecursiveAI.OneHtml.Css.ColorSpace.Srgb, (byte)RecursiveAI.OneHtml.Css.ColorSpace.SrgbLinear, (byte)RecursiveAI.OneHtml.Css.ColorSpace.DisplayP3,
        (byte)RecursiveAI.OneHtml.Css.ColorSpace.DisplayP3Linear,
        (byte)RecursiveAI.OneHtml.Css.ColorSpace.A98Rgb, (byte)RecursiveAI.OneHtml.Css.ColorSpace.ProphotoRgb, (byte)RecursiveAI.OneHtml.Css.ColorSpace.Rec2020,
        (byte)RecursiveAI.OneHtml.Css.ColorSpace.Lab, (byte)RecursiveAI.OneHtml.Css.ColorSpace.Oklab, (byte)RecursiveAI.OneHtml.Css.ColorSpace.XyzD65,
        (byte)RecursiveAI.OneHtml.Css.ColorSpace.XyzD50, (byte)RecursiveAI.OneHtml.Css.ColorSpace.XyzD65, (byte)RecursiveAI.OneHtml.Css.ColorSpace.Hsl,
        (byte)RecursiveAI.OneHtml.Css.ColorSpace.Hwb, (byte)RecursiveAI.OneHtml.Css.ColorSpace.Lch, (byte)RecursiveAI.OneHtml.Css.ColorSpace.Oklch,
    ];

    private static int IndexOfWord(string[] words, ComponentValue cv)
    {
        for (int i = 0; i < words.Length; i++)
        {
            if (Ident(cv, words[i]))
            {
                return i;
            }
        }

        return 0;
    }

    private static bool InWords(string[] words, ComponentValue cv)
    {
        foreach (string w in words)
        {
            if (Ident(cv, w))
            {
                return true;
            }
        }

        return false;
    }

    // CSS Images 4 §3.5: `in <color-space> [<hue-interpolation-method> hue]?` may stand before or after the direction. The space is
    // returned as the CSS Color 4 space number + 1 (0 = none written, sRGB) and the hue method as its index in HueMethods.
    private static bool SplitInterpolation(ref ComponentValue[] head, out bool found, out byte space, out int hueMethod)
    {
        found = false;
        space = 0;
        hueMethod = 0;
        for (int i = 0; i < head.Length; i++)
        {
            if (!Ident(head[i], "in"))
            {
                continue;
            }

            if (i + 1 >= head.Length || !InWords(InterpolationSpaces, head[i + 1]))
            {
                return false;
            }

            int len = 2;
            space = (byte)(InterpolationSpaceIds[IndexOfWord(InterpolationSpaces, head[i + 1])] + 1);
            bool polar = Ident(head[i + 1], "hsl") || Ident(head[i + 1], "hwb") || Ident(head[i + 1], "lch") || Ident(head[i + 1], "oklch");
            if (polar && i + 3 < head.Length && InWords(HueMethods, head[i + 2]) && Ident(head[i + 3], "hue"))
            {
                len = 4;
                hueMethod = IndexOfWord(HueMethods, head[i + 2]);
            }

            var rest = new List<ComponentValue>(head.Length);
            for (int k = 0; k < head.Length; k++)
            {
                if (k < i || k >= i + len)
                {
                    rest.Add(head[k]);
                }
            }

            head = rest.ToArray();
            found = true;
            return true;
        }

        return true;
    }

    // CSS Images 3 §3.1.1: `to <side-or-corner>`.
    private static bool ParseLinearSide(ComponentValue[] head, out double angle, out bool corner, out int cx, out int cy)
    {
        angle = 0;
        corner = false;
        cx = cy = 0;
        if (head.Length is < 2 or > 3)
        {
            return false;
        }

        for (int i = 1; i < head.Length; i++)
        {
            if (Ident(head[i], "left"))
            {
                if (cx != 0)
                {
                    return false;
                }

                cx = -1;
            }
            else if (Ident(head[i], "right"))
            {
                if (cx != 0)
                {
                    return false;
                }

                cx = 1;
            }
            else if (Ident(head[i], "top"))
            {
                if (cy != 0)
                {
                    return false;
                }

                cy = -1;
            }
            else if (Ident(head[i], "bottom"))
            {
                if (cy != 0)
                {
                    return false;
                }

                cy = 1;
            }
            else
            {
                return false;
            }
        }

        if (cx != 0 && cy != 0)
        {
            corner = true;
            return head.Length == 3;
        }

        if (head.Length != 2)
        {
            return false;
        }

        angle = cy == -1 ? 0 : cy == 1 ? Math.PI : cx == 1 ? Math.PI / 2 : 3 * Math.PI / 2;
        return true;
    }

    private bool IsRadialConfig(ComponentValue[] head)
    {
        if (TryColorPart(head[0], out _))
        {
            return false;
        }

        return true;
    }

    private bool ParseRadialConfig(ComponentValue[] head, out bool circle, out RadialExtent extent, out Length rx, out Length ry, out PositionAxis cx, out PositionAxis cy)
    {
        circle = false;
        extent = RadialExtent.FarthestCorner;
        rx = ry = Length.Zero;
        cx = cy = CenterAxis;
        bool haveShape = false, ellipse = false, haveExtent = false;
        int nLen = 0;
        Length l0 = Length.Zero, l1 = Length.Zero;
        int i = 0;
        for (; i < head.Length; i++)
        {
            ComponentValue p = head[i];
            if (Ident(p, "at"))
            {
                break;
            }

            if (Ident(p, "circle"))
            {
                if (haveShape)
                {
                    return false;
                }

                haveShape = circle = true;
            }
            else if (Ident(p, "ellipse"))
            {
                if (haveShape)
                {
                    return false;
                }

                haveShape = ellipse = true;
            }
            else if (IsIdent(p))
            {
                int k = WordIndex(p.Raw, ["farthest-corner", "closest-corner", "farthest-side", "closest-side"]);
                if (k < 0 || haveExtent || nLen > 0)
                {
                    return false;
                }

                haveExtent = true;
                extent = k switch { 0 => RadialExtent.FarthestCorner, 1 => RadialExtent.ClosestCorner, 2 => RadialExtent.FarthestSide, _ => RadialExtent.ClosestSide };
            }
            else
            {
                if (haveExtent || nLen == 2 || !TryLengthPart(p, LengthAllow.Percent | LengthAllow.NonNegative, out Length l))
                {
                    return false;
                }

                if (nLen++ == 0)
                {
                    l0 = l;
                }
                else
                {
                    l1 = l;
                }
            }
        }

        if (nLen > 0)
        {
            extent = RadialExtent.Explicit;
            if (nLen == 1)
            {
                // A single length makes a circle; a percentage is not allowed for a circle's radius (Images 3 §3.2).
                if (ellipse || l0.IsPercentage)
                {
                    return false;
                }

                circle = true;
                rx = ry = l0;
            }
            else
            {
                if (circle)
                {
                    return false;
                }

                rx = l0;
                ry = l1;
            }
        }

        if (i < head.Length)
        {
            // `at <position>`
            if (!ParsePosition(head.AsSpan(i + 1), out PositionSpec pos))
            {
                return false;
            }

            cx = pos.X;
            cy = pos.Y;
        }

        return true;
    }

    private bool ParseConicConfig(ComponentValue[] head, out double angle, out PositionAxis cx, out PositionAxis cy)
    {
        angle = 0;
        cx = cy = CenterAxis;
        int i = 0;
        if (Ident(head[0], "from"))
        {
            if (head.Length < 2 || !TryAnglePart(head[1], out angle))
            {
                return false;
            }

            i = 2;
        }

        if (i < head.Length)
        {
            if (!Ident(head[i], "at") || !ParsePosition(head.AsSpan(i + 1), out PositionSpec pos))
            {
                return false;
            }

            cx = pos.X;
            cy = pos.Y;
        }

        return true;
    }

    // CSS Images 3 §3.4: <color> <length-percentage>{0,2} makes one stop, or two of the same color; a lone position is a hint.
    private bool ParseStop(ComponentValue[] seg, bool conic, List<GradientStopSpec> stops, bool afterHint, out bool isHint)
    {
        isHint = false;
        ColorValue color = default;
        bool haveColor = false;
        Length p0 = Length.Auto, p1 = Length.Auto;
        int n = 0;
        foreach (ComponentValue p in seg)
        {
            if (!haveColor && TryColorPart(p, out ColorValue c))
            {
                haveColor = true;
                color = c;
                continue;
            }

            Length l;
            if (conic && p.Kind == ComponentValueKind.Token && p.Token.Kind is CssTokenKind.Dimension or CssTokenKind.Number && TryAnglePart(p, out double rad))
            {
                l = new Length(LengthKind.Number, rad);
            }
            else if (conic && p.Kind == ComponentValueKind.Function && CssQuantity.TryParse(ListOf(p), QuantityKinds.Angle | QuantityKinds.Percentage, out CssQuantity math))
            {
                // CSS Images 4 section 3.3: an <angle-percentage>, where 100% is one turn.
                double degrees = math.Resolve(in _ctx, 360);
                l = new Length(LengthKind.Number, double.IsFinite(degrees) ? degrees * Math.PI / 180 : 0);
            }
            else if (!TryLengthPart(p, LengthAllow.Percent, out l))
            {
                return false;
            }

            if (n == 2)
            {
                return false;
            }

            if (n++ == 0)
            {
                p0 = l;
            }
            else
            {
                p1 = l;
            }
        }

        if (!haveColor)
        {
            if (n != 1 || afterHint)
            {
                return false;
            }

            stops.Add(new GradientStopSpec(default, p0, true));
            isHint = true;
            return true;
        }

        stops.Add(new GradientStopSpec(color, p0, false));
        if (n == 2)
        {
            stops.Add(new GradientStopSpec(color, p1, false));
        }

        return true;
    }

    // ---- positions ----

    // One axis of background-position: [ <keyword> ]? [ <length-percentage> ]? as in Backgrounds 4 §2.1.
    private bool ParseAxis(ComponentValue[] seg, bool horizontal, out PositionAxis axis)
    {
        axis = PositionAxis.Start;
        if (seg.Length is < 1 or > 2)
        {
            return false;
        }

        PosKw a = ClassifyPos(seg[0], out Length la);
        if ((byte)a == 255)
        {
            return false;
        }

        PosKw start = horizontal ? PosKw.Left : PosKw.Top, end = horizontal ? PosKw.Right : PosKw.Bottom;
        if (seg.Length == 1)
        {
            if (a == PosKw.Length)
            {
                axis = new PositionAxis(la, false);
                return true;
            }

            if (a != start && a != end && a != PosKw.Center)
            {
                return false;
            }

            axis = AxisOf(a, default, false);
            return true;
        }

        PosKw b = ClassifyPos(seg[1], out Length lb);
        if (b != PosKw.Length || (a != start && a != end))
        {
            return false;
        }

        axis = AxisOf(a, lb, true);
        return true;
    }

    private enum PosKw : byte
    {
        Length,
        Left,
        Right,
        Top,
        Bottom,
        Center,
    }

    private PosKw ClassifyPos(ComponentValue p, out Length l)
    {
        l = Length.Zero;
        if (IsIdent(p))
        {
            ReadOnlySpan<char> t = p.Raw;
            if (t.Equals("left", StringComparison.OrdinalIgnoreCase))
            {
                return PosKw.Left;
            }

            if (t.Equals("right", StringComparison.OrdinalIgnoreCase))
            {
                return PosKw.Right;
            }

            if (t.Equals("top", StringComparison.OrdinalIgnoreCase))
            {
                return PosKw.Top;
            }

            if (t.Equals("bottom", StringComparison.OrdinalIgnoreCase))
            {
                return PosKw.Bottom;
            }

            if (t.Equals("center", StringComparison.OrdinalIgnoreCase))
            {
                return PosKw.Center;
            }

            return (PosKw)255;
        }

        return TryLengthPart(p, LengthAllow.Percent, out l) ? PosKw.Length : (PosKw)255;
    }

    private static readonly PositionAxis CenterAxis = new(Length.FromPercent(50), false);

    private bool ParsePosition(ReadOnlySpan<ComponentValue> p, out PositionSpec result)
    {
        result = PositionSpec.Center;
        int n = p.Length;
        if (n is < 1 or > 4)
        {
            return false;
        }

        PosKw a = ClassifyPos(p[0], out Length la);
        if ((byte)a == 255)
        {
            return false;
        }

        if (n == 1)
        {
            switch (a)
            {
                case PosKw.Length: result = new PositionSpec(new PositionAxis(la, false), CenterAxis); return true;
                case PosKw.Left: result = new PositionSpec(Edge(false), CenterAxis); return true;
                case PosKw.Right: result = new PositionSpec(Edge(true), CenterAxis); return true;
                case PosKw.Top: result = new PositionSpec(CenterAxis, Edge(false)); return true;
                case PosKw.Bottom: result = new PositionSpec(CenterAxis, Edge(true)); return true;
                default: result = PositionSpec.Center; return true;
            }
        }

        PosKw b = ClassifyPos(p[1], out Length lb);
        if ((byte)b == 255)
        {
            return false;
        }

        if (n == 2)
        {
            bool aVertical = a is PosKw.Top or PosKw.Bottom;
            bool bHorizontal = b is PosKw.Left or PosKw.Right;
            if (aVertical || bHorizontal)
            {
                // y x order: both must be keywords or center.
                if (a == PosKw.Length || b == PosKw.Length || a is PosKw.Left or PosKw.Right || b is PosKw.Top or PosKw.Bottom)
                {
                    return false;
                }

                result = new PositionSpec(AxisOf(b, default, false), AxisOf(a, default, false));
                return true;
            }

            if (a is PosKw.Left or PosKw.Right or PosKw.Center or PosKw.Length && b is PosKw.Top or PosKw.Bottom or PosKw.Center or PosKw.Length)
            {
                result = new PositionSpec(AxisOf(a, la, false), AxisOf(b, lb, false));
                return true;
            }

            return false;
        }

        // Three or four values: <edge> [<offset>]? <edge> [<offset>]?
        if (a is PosKw.Length)
        {
            return false;
        }

        int i = 1;
        Length offA = Length.Zero;
        bool hasA = false;
        if (b == PosKw.Length)
        {
            offA = lb;
            hasA = true;
            i = 2;
        }

        if (i >= n)
        {
            return false;
        }

        PosKw c = ClassifyPos(p[i], out _);
        if ((byte)c == 255 || c == PosKw.Length)
        {
            return false;
        }

        Length offC = Length.Zero;
        bool hasC = false;
        if (i + 1 < n)
        {
            if (i + 2 != n || ClassifyPos(p[i + 1], out offC) != PosKw.Length)
            {
                return false;
            }

            hasC = true;
        }
        else if (i + 1 != n)
        {
            return false;
        }

        if ((hasA && a == PosKw.Center) || (hasC && c == PosKw.Center))
        {
            return false;
        }

        bool aIsX = a is PosKw.Left or PosKw.Right;
        bool aIsY = a is PosKw.Top or PosKw.Bottom;
        bool cIsX = c is PosKw.Left or PosKw.Right;
        bool cIsY = c is PosKw.Top or PosKw.Bottom;
        if ((aIsX && cIsX) || (aIsY && cIsY))
        {
            return false;
        }

        PositionAxis axA = AxisOf(a, hasA ? offA : Length.Zero, hasA);
        PositionAxis axC = AxisOf(c, hasC ? offC : Length.Zero, hasC);
        if (aIsX || cIsY)
        {
            result = new PositionSpec(axA, axC);
        }
        else
        {
            result = new PositionSpec(axC, axA);
        }

        return true;
    }

    private static PositionAxis Edge(bool end) => new(Length.FromPercent(end ? 100 : 0), false);

    private static PositionAxis AxisOf(PosKw k, Length l, bool withOffset = true) => k switch
    {
        PosKw.Length => new PositionAxis(l, false),
        PosKw.Left or PosKw.Top => new PositionAxis(withOffset ? l : Length.FromPercent(0), false),
        PosKw.Right or PosKw.Bottom => withOffset ? new PositionAxis(l, true) : new PositionAxis(Length.FromPercent(100), false),
        _ => CenterAxis,
    };

    // ---- background longhands ----

    private bool ParseRepeatPair(ComponentValue[] seg, out (BackgroundRepeatKind, BackgroundRepeatKind) r)
    {
        r = (BackgroundRepeatKind.Repeat, BackgroundRepeatKind.Repeat);
        if (seg.Length == 1 && IsIdent(seg[0]))
        {
            if (Ident(seg[0], "repeat-x"))
            {
                r = (BackgroundRepeatKind.Repeat, BackgroundRepeatKind.NoRepeat);
                return true;
            }

            if (Ident(seg[0], "repeat-y"))
            {
                r = (BackgroundRepeatKind.NoRepeat, BackgroundRepeatKind.Repeat);
                return true;
            }
        }

        if (seg.Length is < 1 or > 2)
        {
            return false;
        }

        int x = IsIdent(seg[0]) ? WordIndex(seg[0].Raw, RepeatWords) : -1;
        int y = seg.Length == 2 ? (IsIdent(seg[1]) ? WordIndex(seg[1].Raw, RepeatWords) : -1) : x;
        if (x < 0 || y < 0)
        {
            return false;
        }

        r = ((BackgroundRepeatKind)x, (BackgroundRepeatKind)y);
        return true;
    }

    private bool ParseSizePair(ComponentValue[] seg, out BackgroundSizeSpec r)
    {
        r = BackgroundSizeSpec.Auto;
        if (seg.Length == 1 && Ident(seg[0], "cover"))
        {
            r = new BackgroundSizeSpec(BackgroundSizeKind.Cover, Length.Auto, Length.Auto);
            return true;
        }

        if (seg.Length == 1 && Ident(seg[0], "contain"))
        {
            r = new BackgroundSizeSpec(BackgroundSizeKind.Contain, Length.Auto, Length.Auto);
            return true;
        }

        if (seg.Length is < 1 or > 2)
        {
            return false;
        }

        if (!SizeValue(seg[0], out Length w))
        {
            return false;
        }

        Length h = Length.Auto;
        if (seg.Length == 2 && !SizeValue(seg[1], out h))
        {
            return false;
        }

        r = new BackgroundSizeSpec(BackgroundSizeKind.Explicit, w, h);
        return true;
    }

    private bool SizeValue(ComponentValue p, out Length l)
    {
        if (Ident(p, "auto"))
        {
            l = Length.Auto;
            return true;
        }

        return TryLengthPart(p, LengthAllow.Percent | LengthAllow.NonNegative, out l);
    }

    private static bool ParseBox(ComponentValue[] seg, bool allowText, out BackgroundBoxKind k)
    {
        k = default;
        if (allowText && seg.Length == 2 && IsIdent(seg[0]) && IsIdent(seg[1]))
        {
            // Backgrounds 4 section 3.7: `border-area text`, in either order, is the union of the two.
            int a = WordIndex(seg[0].Raw, BoxWords), b = WordIndex(seg[1].Raw, BoxWords);
            if ((a == 4 && b == 3) || (a == 3 && b == 4))
            {
                k = BackgroundBoxKind.BorderAreaText;
                return true;
            }

            return false;
        }

        if (seg.Length != 1 || !IsIdent(seg[0]))
        {
            return false;
        }

        int i = WordIndex(seg[0].Raw, BoxWords);
        if (i < 0 || (i >= 3 && !allowText))
        {
            return false;
        }

        k = (BackgroundBoxKind)i;
        return true;
    }

    private static bool ParseAttachment(ComponentValue[] seg, out BackgroundAttachmentKind k)
    {
        k = default;
        if (seg.Length != 1 || !IsIdent(seg[0]))
        {
            return false;
        }

        int i = WordIndex(seg[0].Raw, AttachmentWords);
        if (i < 0)
        {
            return false;
        }

        k = (BackgroundAttachmentKind)i;
        return true;
    }

    // ---- border-image ----

    private static Length[] Expand4(List<Length> v) => v.Count switch
    {
        1 => [v[0], v[0], v[0], v[0]],
        2 => [v[0], v[1], v[0], v[1]],
        3 => [v[0], v[1], v[2], v[1]],
        _ => [v[0], v[1], v[2], v[3]],
    };

    private bool ParseBorderImageSlice(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n < 1)
        {
            return false;
        }

        bool fill = false;
        var values = new List<Length>();
        for (int i = 0; i < n; i++)
        {
            ComponentValue p = _parts[i];
            if (Ident(p, "fill"))
            {
                if (fill)
                {
                    return false;
                }

                fill = true;
                continue;
            }

            if (!TryLengthPart(p, LengthAllow.Percent | LengthAllow.Number | LengthAllow.NonNegative, out Length l) || l.Kind is not (LengthKind.Number or LengthKind.Percent))
            {
                return false;
            }

            values.Add(l);
        }

        if (values.Count is < 1 or > 4)
        {
            return false;
        }

        _r.BorderImage = _r.BorderImage.With(slice: Expand4(values), fill: fill);
        return true;
    }

    private bool ParseBorderImageSides(ComponentValueList v, bool width)
    {
        int n = SplitParts(v);
        if (n is < 1 or > 4)
        {
            return false;
        }

        var values = new List<Length>();
        for (int i = 0; i < n; i++)
        {
            ComponentValue p = _parts[i];
            Length l;
            if (width && Ident(p, "auto"))
            {
                l = Length.Auto;
            }
            else if (!TryLengthPart(p, (width ? LengthAllow.Percent : LengthAllow.Length) | LengthAllow.Number | LengthAllow.NonNegative, out l))
            {
                return false;
            }

            values.Add(l);
        }

        Length[] four = Expand4(values);
        _r.BorderImage = width ? _r.BorderImage.With(width: four) : _r.BorderImage.With(outset: four);
        return true;
    }

    private bool ParseBorderImageRepeat(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n is < 1 or > 2 || !IsIdent(_parts[0]))
        {
            return false;
        }

        int x = WordIndex(_parts[0].Raw, BorderRepeatWords);
        int y = n == 2 ? (IsIdent(_parts[1]) ? WordIndex(_parts[1].Raw, BorderRepeatWords) : -1) : x;
        if (x < 0 || y < 0)
        {
            return false;
        }

        _r.BorderImage = _r.BorderImage.With(rx: (BorderImageRepeatKind)x, ry: (BorderImageRepeatKind)y);
        return true;
    }

    // ---- shadows ----

    private bool ParseShadows(ComponentValueList v, bool box, out ShadowList list)
    {
        list = ShadowList.None;
        if (IsWord(v, "none"))
        {
            return true;
        }

        if (!SplitCommas(v, out List<ComponentValue[]> segs))
        {
            return false;
        }

        var items = new ShadowSpec[segs.Count];
        for (int i = 0; i < segs.Count; i++)
        {
            ColorValue color = ColorValue.CurrentColor;
            bool haveColor = false, inset = false;
            double[] nums = new double[4];
            int count = 0;
            foreach (ComponentValue p in segs[i])
            {
                if (box && Ident(p, "inset"))
                {
                    if (inset)
                    {
                        return false;
                    }

                    inset = true;
                    continue;
                }

                if (!haveColor && TryColorPart(p, out ColorValue c))
                {
                    haveColor = true;
                    color = c;
                    continue;
                }

                if (count == (box ? 4 : 3) || !TryLengthPart(p, LengthAllow.Length, out Length l))
                {
                    return false;
                }

                nums[count++] = l.Value;
            }

            if (count < 2 || (count >= 3 && nums[2] < 0))
            {
                return false;
            }

            items[i] = new ShadowSpec(color, nums[0], nums[1], count >= 3 ? nums[2] : 0, count == 4 ? nums[3] : 0, inset);
        }

        list = new ShadowList(items);
        return true;
    }

    // ---- outline, decoration ----

    private bool ParseLineWidth(ComponentValueList v, out double px)
    {
        px = 0;
        if (SinglePart(v, out ComponentValue bp) && IsIdent(bp))
        {
            if (Ident(bp, "thin"))
            {
                px = 1 * _zoom;
            }
            else if (Ident(bp, "medium"))
            {
                px = 3 * _zoom;
            }
            else if (Ident(bp, "thick"))
            {
                px = 5 * _zoom;
            }
            else
            {
                return false;
            }

            return true;
        }

        if (!Len(v, LengthAllow.NonNegative, out Length l))
        {
            return false;
        }

        px = l.Value;
        return true;
    }

    private bool ParseDecorationLine(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n < 1)
        {
            return false;
        }

        if (n == 1 && (Ident(_parts[0], "none") || Ident(_parts[0], "spelling-error") || Ident(_parts[0], "grammar-error")))
        {
            _r.TextDecorationLine = TextDecorationLines.None;
            return true;
        }

        TextDecorationLines lines = TextDecorationLines.None;
        for (int i = 0; i < n; i++)
        {
            TextDecorationLines one;
            if (Ident(_parts[i], "underline"))
            {
                one = TextDecorationLines.Underline;
            }
            else if (Ident(_parts[i], "overline"))
            {
                one = TextDecorationLines.Overline;
            }
            else if (Ident(_parts[i], "line-through"))
            {
                one = TextDecorationLines.LineThrough;
            }
            else if (Ident(_parts[i], "blink"))
            {
                continue;
            }
            else
            {
                return false;
            }

            if ((lines & one) != 0)
            {
                return false;
            }

            lines |= one;
        }

        _r.TextDecorationLine = lines;
        return true;
    }

    private bool ParseUnderlinePosition(ComponentValueList v)
    {
        int n = SplitParts(v);
        if (n is < 1 or > 2)
        {
            return false;
        }

        TextUnderlinePositionKind k = TextUnderlinePositionKind.Auto, side = TextUnderlinePositionKind.Auto;
        for (int i = 0; i < n; i++)
        {
            if (Ident(_parts[i], "auto"))
            {
                if (n != 1)
                {
                    return false;
                }
            }
            else if (Ident(_parts[i], "from-font"))
            {
                // CSS Text Decoration 4 §3.3: [ from-font | under ] || [ left | right ]; from-font cannot pair with under.
                if (n == 2 && !Ident(_parts[1 - i], "left") && !Ident(_parts[1 - i], "right"))
                {
                    return false;
                }

                k = TextUnderlinePositionKind.FromFont;
            }
            else if (Ident(_parts[i], "under"))
            {
                k = TextUnderlinePositionKind.Under;
            }
            else if (Ident(_parts[i], "left"))
            {
                side |= TextUnderlinePositionKind.Left;
            }
            else if (Ident(_parts[i], "right"))
            {
                side |= TextUnderlinePositionKind.Right;
            }
            else
            {
                return false;
            }
        }

        _r.TextUnderlinePosition = k | side;
        return true;
    }
}
