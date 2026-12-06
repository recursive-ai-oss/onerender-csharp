using System.Globalization;
using System.Numerics;
using System.Text;
using OneRender.Layout;
using OneRender.Tree;

namespace OneRender.Style;

/// <summary>Serializes the computed value of a property of a styled node the way <c>getComputedStyle()</c> does.</summary>
public static class ComputedStyleSerializer
{
    /// <summary>The serialization of one property of a node's computed style.</summary>
    /// <param name="node">A node of a styled tree.</param>
    /// <param name="property">A longhand property name in lower case, such as <c>background-color</c>.</param>
    /// <returns>The value as text, or null when the engine does not compute that property or the node is null or was removed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    public static string? Get(StyledNode node, string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        if (property.StartsWith("--", StringComparison.Ordinal) && CustomProperty(node, property) is { } custom)
        {
            return custom;
        }

        if (!node.IsValid)
        {
            return null;
        }

        double previous = CssText.Unzoom;
        CssText.Unzoom = node.Values.Zoom;
        try
        {
            return WithAttributes(node, property, Modeled(property, node));
        }
        finally
        {
            CssText.Unzoom = previous;
        }
    }

    // The properties the engine computes come from its own values; custom properties and the properties it has no use for (no layout or
    // paint effect) are read from the OneHtml computed style the node came from.
    private static string? Modeled(string property, StyledNode node)
    {
        ref readonly ComputedValues values = ref node.Values;
        RecursiveAI.OneHtml.Css.ComputedStyle? sourceStyle = node.Tree!.ComputedSourceOf(node.Index);
        // --host-scope is an ordinary custom property to a style reader (CSS Variables 1 §2): it reads as written; the engine's number is
        // only the host's scope id.
        if (property == "--host-scope" && sourceStyle is { } hostSource)
        {
            return hostSource.TryGetCustomProperty(property, out string hostText) ? hostText : string.Empty;
        }

        string? text;
        ComputedValueText.UrlBase = node.Tree.DocumentBaseUrl;
        ComputedValueText.CurrentSource = sourceStyle;
        try
        {
            text = ComputedValueText.Get(property, in values);
            if (text is null && sourceStyle is { } written && property is "counter-reset" or "counter-increment" or "counter-set")
            {
                return CounterList(written.GetPropertyValue(property), property == "counter-increment" ? 1 : 0);
            }
        }
        finally
        {
            ComputedValueText.UrlBase = null;
            ComputedValueText.CurrentSource = null;
        }

        if (text is not null)
        {
            // CSS Containment 3 §3.1: container-type applies layout, style and size containment to the box, but only as used values;
            // the computed `contain` stays what was written.
            if (property == "contain" && values.Ext.ContainerType != 0 && sourceStyle is { } containWritten)
            {
                string writtenContain = containWritten.GetPropertyValue("contain");
                return writtenContain.Length == 0 ? "none" : writtenContain;
            }

            // CSS Display 3 §2.7: the display of an item of a flex or grid container is blockified in the computed value.
            if (property == "display" && node.Kind == StyledNodeKind.Element && node.Parent is { IsNull: false } container
                && container.Values.Display.Inside is InnerDisplay.Flex or InnerDisplay.Grid or InnerDisplay.GridLanes
                && !values.Display.IsNone && !values.Display.IsContents)
            {
                text = values.Display.Blockified().ToCss();
            }

            if (property == "font-size-adjust")
            {
                text = FontSizeAdjustText(text, node, in values);
            }

            // CSS Content 3 §2: on an element (not a pseudo-element) none computes to normal.
            if (property == "content" && text == "none" && node.Kind == StyledNodeKind.Element)
            {
                return "normal";
            }

            return sourceStyle is null ? text : WrittenKeyword(property, text, sourceStyle);
        }

        RecursiveAI.OneHtml.Css.ComputedStyle? source = sourceStyle;
        if (source is null)
        {
            return null;
        }

        if (property.StartsWith("--", StringComparison.Ordinal))
        {
            return source.TryGetCustomProperty(property, out string custom) ? custom : string.Empty; // CSSOM §6.7.2: an unset custom property reads as the empty string
        }

        switch (property)
        {
            // CSSOM §6.7.2: a shorthand reads as the shortest text its longhands make.
            case "overflow":
                return Pair(Modeled("overflow-x", node), Modeled("overflow-y", node));
            case "background-position":
                {
                    string[]? xs = Modeled("background-position-x", node)?.Split(", ");
                    string[]? ys = Modeled("background-position-y", node)?.Split(", ");
                    if (xs is null || ys is null)
                    {
                        return null;
                    }

                    var layers = new StringBuilder();
                    for (int i = 0; i < xs.Length; i++)
                    {
                        layers.Append(i > 0 ? ", " : string.Empty).Append(xs[i]).Append(' ').Append(ys[Math.Min(i, ys.Length - 1)]);
                    }

                    return layers.ToString();
                }

            case "font-variant":
                {
                    var parts = new StringBuilder();
                    foreach (string longhand in FontVariantLonghands)
                    {
                        string? part = Modeled(longhand, node);
                        if (part is null)
                        {
                            return null;
                        }

                        if (part != "normal")
                        {
                            parts.Append(parts.Length > 0 ? " " : string.Empty).Append(part);
                        }
                    }

                    return parts.Length == 0 ? "normal" : parts.ToString();
                }
        }

        // CSS Fonts 4 §6 and §7: the feature properties are held as written by the engine (an unset one is `normal`), and the written text
        // is their computed value; the cascade's own text is only the fallback for font-variant-emoji, which shaping does not read.
        int featureKind = property switch
        {
            "font-variant-ligatures" => FontFeatureSet.Ligatures,
            "font-variant-caps" => FontFeatureSet.Caps,
            "font-variant-numeric" => FontFeatureSet.Numeric,
            "font-variant-east-asian" => FontFeatureSet.EastAsian,
            "font-variant-position" => FontFeatureSet.Position,
            "font-variant-alternates" => FontFeatureSet.Alternates,
            "font-feature-settings" => FontFeatureSet.Settings,
            _ => -1,
        };
        if (featureKind >= 0)
        {
            string? written = values.Ext.Features?.Get(featureKind);
            return written is null ? "normal" : featureKind == FontFeatureSet.Settings ? FeatureSettings(written) : written;
        }

        string other = source.GetPropertyValue(property);
        if (property == "font-variant-emoji" && other.Length == 0)
        {
            return "normal";
        }

        if (other == "currentcolor")
        {
            return values.Color.ToCss();
        }

        return other.Length == 0 ? null : property switch
        {
            "font-feature-settings" => FeatureSettings(other),
            "font-size-adjust" => FontSizeAdjustText(other, node, in values),
            // The property is an absolute length: the initial 0 serializes with its unit (CSSOM 6.7.2).
            "-webkit-text-stroke-width" => other == "0" ? "0px" : other,
            _ => other,
        };
    }

    // CSS Fonts 5 §2.5: from-font takes the metric's ratio from the first available font, written as the number it is; ex-height is the
    // default metric and is left out.
    private static string FontSizeAdjustText(string written, StyledNode node, in ComputedValues values)
    {
        if (written.StartsWith("ex-height ", StringComparison.Ordinal))
        {
            written = written.Substring(10);
        }

        if (!written.EndsWith("from-font", StringComparison.Ordinal))
        {
            return written;
        }

        Layout.IFontProvider? fonts = node.Tree!.Styles.Fonts;
        if (fonts is null || !(values.FontSize > 0))
        {
            return written;
        }

        Text.FontMetricsInfo m = fonts.GetMetrics(in values);
        string metric = written.Length > 9 ? written.Substring(0, written.Length - 10) : string.Empty;
        double size = values.FontSize;
        double basis = metric switch
        {
            "cap-height" => m.CapHeight,
            "ch-width" => m.ZeroAdvance,
            "ic-width" or "ic-height" => m.IdeographicAdvance,
            _ => m.XHeight,
        };
        string ratio = CssText.Number(basis / size);
        return metric.Length == 0 ? ratio : metric + " " + ratio;
    }

    // CSS Properties and Values API 1 §5: the computed value of a custom property on the node, or what a running transition or animation
    // shows for it (CSS Transitions 1 §3). Null when the element declares none.
    private static string? CustomProperty(StyledNode node, string name)
    {
        if (!node.IsValid)
        {
            return null;
        }

        StyledTree tree = node.Tree!;
        int index = node.Index;
        if (tree.CustomMotion is { } motion && motion.TryGetCustomValue(tree, index, name, out string animated))
        {
            return animated;
        }

        return tree.CustomOf(index) is { } own && own.TryGetValue(name, out string? value) ? value : null;
    }

    // CSS Generated Content 3 section 2: attr() in content is replaced by the attribute's value (the fallback, or nothing, when the
    // originating element has none), so a list of strings and attr() reads back as one string.
    private static string? WithAttributes(StyledNode node, string property, string? value)
    {
        if (value is null || node.Values.Content != ContentKind.Other || property != "content" || !value.Contains("attr(", StringComparison.OrdinalIgnoreCase) || value.Contains('/', StringComparison.Ordinal))
        {
            return value;
        }

        StyledNode owner = node.Kind is StyledNodeKind.Before or StyledNodeKind.After ? node.Parent : node;
        RecursiveAI.OneHtml.Document? doc = node.Tree!.SourceDocument;
        int src = owner.IsValid ? owner.SourceIndex : -1;
        if (doc is null || src < 0)
        {
            return value;
        }

        var element = doc.GetNode(src);
        var sb = new StringBuilder();
        foreach (GeneratedItem it in ContentList.Parse(value).Items)
        {
            switch (it.Kind)
            {
                case GeneratedItemKind.Text:
                    sb.Append(it.A);
                    break;
                case GeneratedItemKind.Attr:
                    sb.Append(element.IsElement ? element.GetAttribute(it.A) ?? it.B : it.B);
                    break;
                default:
                    return value;
            }
        }

        return "\"" + sb.ToString().Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\a ", StringComparison.Ordinal) + "\"";
    }

    /// <summary>
    /// The resolved value of a property (CSSOM §7.1.2), which is what <c>getComputedStyle()</c> returns: the computed value, except
    /// that for a node with a box the properties that resolve to the used value are given as the used px (<c>width</c>,
    /// <c>height</c>, <c>padding-*</c> and <c>margin-*</c> that are percentages or <c>auto</c>), <c>currentcolor</c> is replaced by
    /// the color, a unitless <c>line-height</c> is multiplied out, <c>min-width</c> and <c>min-height</c> of <c>auto</c> are
    /// <c>0px</c> outside flex and grid containers, <c>word-spacing</c> of <c>normal</c> is <c>0px</c>, an unused <c>outline-width</c>
    /// is the medium width, and numbers have at most six significant digits.
    /// </summary>
    /// <param name="node">A node of a styled tree.</param>
    /// <param name="property">A longhand property name in lower case.</param>
    /// <param name="fragment">The first fragment of the node's box, or the null fragment.</param>
    /// <returns>The value as text, or null when the engine does not compute that property or the node is null or was removed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    public static string? Get(StyledNode node, string property, Fragment fragment)
    {
        ArgumentNullException.ThrowIfNull(property);
        if (property.StartsWith("--", StringComparison.Ordinal) && CustomProperty(node, property) is { } custom)
        {
            return custom;
        }

        if (!node.IsValid)
        {
            return null;
        }

        double previous = CssText.Unzoom;
        CssText.Unzoom = node.Values.Zoom;
        try
        {
            return UsedValue(node, property, fragment);
        }
        finally
        {
            CssText.Unzoom = previous;
        }
    }

    private static string? UsedValue(StyledNode node, string property, Fragment fragment)
    {
        string? value = WithAttributes(node, property, Modeled(property, node));
        if (value is null)
        {
            return null;
        }

        bool box = !fragment.IsNull && fragment.Kind == FragmentKind.Box;
        switch (property)
        {
            case "width":
            case "height":
                if (box && fragment.Box.Kind != BoxKind.Inline)
                {
                    bool isWidth = property[0] == 'w';
                    Rect bb = fragment.BorderBox;
                    double used = isWidth ? bb.Width : bb.Height;
                    if (node.Values.BoxSizing != BoxSizingKind.BorderBox)
                    {
                        Insets border = fragment.Border;
                        Insets padding = fragment.Padding;
                        used -= isWidth ? border.Horizontal + padding.Horizontal : border.Vertical + padding.Vertical;
                    }

                    return Px(Math.Max(0, used));
                }

                break;
            case "grid-template-columns":
            case "grid-template-rows":
                // CSSOM §7.1: a grid container resolves to its used track sizes; any other element keeps the computed value.
                if (box && node.Values.Display.Inside == InnerDisplay.Grid)
                {
                    bool cols = property[14] == 'c';
                    GridTrackList template = cols ? node.Values.GridTemplateColumns : node.Values.GridTemplateRows;
                    if (!template.IsSubgrid && fragment.Tree!.TryGridTracks(fragment.Index, cols ? 0 : 1, out ReadOnlySpan<double> sizes, out int before, out int explicitCount) && sizes.Length > 0)
                    {
                        return template.ResolvedText(sizes, before, explicitCount) ?? value;
                    }
                }

                break;
            case "top":
            case "right":
            case "bottom":
            case "left":
                if (box && node.Values.Position is not (PositionKind.Static or PositionKind.Sticky))
                {
                    return Px(UsedInset(node, fragment, property[0] == 't' ? 0 : property[0] == 'r' ? 1 : property[0] == 'b' ? 2 : 3));
                }

                break;
            case "padding-top":
                return box && fragment.Box.Kind != BoxKind.Inline && !node.Values.PaddingTop.IsPx ? Px(fragment.Padding.Top) : Numbers(value);
            case "padding-right":
                return box && fragment.Box.Kind != BoxKind.Inline && !node.Values.PaddingRight.IsPx ? Px(fragment.Padding.Right) : Numbers(value);
            case "padding-bottom":
                return box && fragment.Box.Kind != BoxKind.Inline && !node.Values.PaddingBottom.IsPx ? Px(fragment.Padding.Bottom) : Numbers(value);
            case "padding-left":
                return box && fragment.Box.Kind != BoxKind.Inline && !node.Values.PaddingLeft.IsPx ? Px(fragment.Padding.Left) : Numbers(value);
            case "margin-left":
            case "margin-right":
                if (box && fragment.Box.Kind != BoxKind.Inline && (property[7] == 'l' ? node.Values.MarginLeft : node.Values.MarginRight) is { IsPx: false } side)
                {
                    // A percentage resolves against the containing block; only auto takes what the used layout left over.
                    return side.Kind == LengthKind.Percent ? UsedPercentMargin(node, fragment, side) ?? value : UsedSideMargin(node, fragment, property[7] == 'l') ?? value;
                }

                return Numbers(value);
            case "margin-top":
            case "margin-bottom":
                if (box && (property[7] == 't' ? node.Values.MarginTop : node.Values.MarginBottom) is { IsPx: false } m)
                {
                    if (m.Kind == LengthKind.Auto)
                    {
                        // Flexbox 1 §8.1: an auto margin on the cross axis of a single-line row container takes the free space, so its used value
                        // is the distance from the item's border box to the container's content edge.
                        return UsedFlexCrossMargin(fragment, property[7] == 't') ?? "0px";
                    }

                    return UsedPercentMargin(node, fragment, m) ?? value;
                }

                break;
            case "min-width":
            case "min-height":
                if (string.Equals(value, "auto", StringComparison.Ordinal) && !IsFlexOrGridItem(node))
                {
                    return "0px";
                }

                break;
            case "word-spacing":
                if (string.Equals(value, "normal", StringComparison.Ordinal))
                {
                    return "0px";
                }

                break;
            case "outline-width":
                if (string.Equals(value, "0px", StringComparison.Ordinal) && node.Values.OutlineStyle == BorderStyleKind.None)
                {
                    return "3px";
                }

                break;
            case "transform":
                if (box)
                {
                    return ResolvedTransform(node, fragment);
                }

                break;
            case "transform-origin":
            case "perspective-origin":
                if (box)
                {
                    return ResolvedOrigin(node, fragment, property[0] == 'p');
                }

                break;
            case "line-height":
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double factor))
                {
                    return Px(factor * node.Values.FontSize);
                }

                break;
        }

        if (string.Equals(value, "currentcolor", StringComparison.Ordinal))
        {
            return node.Values.Color.ToCss();
        }

        return Numbers(value);
    }

    // CSS Transforms 1 §... resolved value of transform: none, or the matrix() / matrix3d() of the transform list with the reference box of the element.
    internal static string ResolvedTransform(StyledNode node, Fragment f)
    {
        ref readonly ComputedValues v = ref node.Values;
        if (v.Transform.IsNone)
        {
            return "none";
        }

        Rect bb = f.BorderBox;
        Insets bd = f.Border, pd = f.Padding;
        double w = v.TransformBox == TransformBoxKind.ContentBox ? Math.Max(0, bb.Width - bd.Horizontal - pd.Horizontal) : bb.Width;
        double h = v.TransformBox == TransformBoxKind.ContentBox ? Math.Max(0, bb.Height - bd.Vertical - pd.Vertical) : bb.Height;
        Matrix4x4 m = v.Transform.ToMatrix(w, h);
        bool flat = m.M13 == 0 && m.M14 == 0 && m.M23 == 0 && m.M24 == 0 && m.M31 == 0 && m.M32 == 0 && m.M34 == 0 && m.M43 == 0 && m.M33 == 1 && m.M44 == 1;
        if (flat)
        {
            return "matrix(" + string.Join(", ", Num(m.M11), Num(m.M12), Num(m.M21), Num(m.M22), Num(m.M41 / CssText.Unzoom), Num(m.M42 / CssText.Unzoom)) + ")";
        }

        return "matrix3d(" + string.Join(", ",
            Num(m.M11), Num(m.M12), Num(m.M13), Num(m.M14),
            Num(m.M21), Num(m.M22), Num(m.M23), Num(m.M24),
            Num(m.M31), Num(m.M32), Num(m.M33), Num(m.M34),
            Num(m.M41 / CssText.Unzoom), Num(m.M42 / CssText.Unzoom), Num(m.M43 / CssText.Unzoom), Num(m.M44)) + ")";
    }

    // CSS Transforms 1 §... resolved value of transform-origin and perspective-origin: the used offsets from the reference box's top left.
    private static string ResolvedOrigin(StyledNode node, Fragment f, bool perspective)
    {
        ref readonly ComputedValues v = ref node.Values;
        Rect bb = f.BorderBox;
        Insets bd = f.Border, pd = f.Padding;
        bool content = !perspective && v.TransformBox == TransformBoxKind.ContentBox;
        double w = content ? Math.Max(0, bb.Width - bd.Horizontal - pd.Horizontal) : bb.Width;
        double h = content ? Math.Max(0, bb.Height - bd.Vertical - pd.Vertical) : bb.Height;
        PositionSpec o = perspective ? v.PerspectiveOrigin : v.TransformOrigin;
        double x = o.X.Offset.ResolveOr(w, 0), y = o.Y.Offset.ResolveOr(h, 0);
        if (o.X.FromEnd)
        {
            x = w - x;
        }

        if (o.Y.FromEnd)
        {
            y = h - y;
        }

        string text = Px(x) + " " + Px(y);
        return !perspective && v.TransformOriginZ != 0 ? text + " " + Px(v.TransformOriginZ) : text;
    }

    // CSSOM §7.1.2: for a positioned box the resolved top, right, bottom and left are the used offsets. A relative box takes the
    // specified offset (or the negated opposite one, or 0); an absolute or fixed box's offsets are measured from the padding edge of its
    // containing block, the nearest positioned ancestor or the initial containing block.
    private static double UsedInset(StyledNode node, Fragment fragment, int side)
    {
        ref readonly ComputedValues v = ref node.Values;
        Fragment parent = fragment.Parent;
        if (v.Position is PositionKind.Absolute or PositionKind.Fixed)
        {
            Rect self = fragment.Tree!.AbsoluteBorderBox(fragment);
            double cbLeft = 0, cbTop = 0, cbWidth = node.Tree!.Styles.ViewportWidth, cbHeight = node.Tree!.Styles.ViewportHeight;
            if (v.Position == PositionKind.Absolute)
            {
                for (Fragment a = parent; !a.IsNull; a = a.Parent)
                {
                    if (a.Kind != FragmentKind.Box || a.Box.IsNull)
                    {
                        continue;
                    }

                    ref readonly ComputedValues av = ref a.Box.Values;
                    if (av.Position != PositionKind.Static || av.CreatesTransformContext)
                    {
                        Rect ab = fragment.Tree.AbsoluteBorderBox(a);
                        cbLeft = ab.X + a.Border.Left;
                        cbTop = ab.Y + a.Border.Top;
                        cbWidth = ab.Width - a.Border.Horizontal;
                        cbHeight = ab.Height - a.Border.Vertical;
                        break;
                    }
                }
            }

            // An inset that is not auto reads as itself, even when the box is over-constrained and the used offset is another number
            // (Chrome 156 does this; the used offset is only reported for an auto inset).
            Length written = side switch { 0 => v.Top, 1 => v.Right, 2 => v.Bottom, _ => v.Left };
            if (written.Kind != LengthKind.Auto)
            {
                return written.ResolveOr(side is 0 or 2 ? cbHeight : cbWidth, 0);
            }

            return side switch
            {
                0 => self.Y - cbTop,
                1 => cbLeft + cbWidth - self.Right,
                2 => cbTop + cbHeight - self.Bottom,
                _ => self.X - cbLeft,
            };
        }

        double basisW = 0, basisH = 0;
        if (!parent.IsNull && parent.Kind == FragmentKind.Box)
        {
            basisW = parent.BorderBox.Width - parent.Border.Horizontal - parent.Padding.Horizontal;
            basisH = parent.BorderBox.Height - parent.Border.Vertical - parent.Padding.Vertical;
        }

        Length own = side switch { 0 => v.Top, 1 => v.Right, 2 => v.Bottom, _ => v.Left };
        Length opposite = side switch { 0 => v.Bottom, 1 => v.Left, 2 => v.Top, _ => v.Right };
        double Basis(int sd) => sd is 0 or 2 ? basisH : basisW;
        if (own.Kind != LengthKind.Auto)
        {
            return own.ResolveOr(Basis(side), 0);
        }

        return opposite.Kind != LengthKind.Auto ? -opposite.ResolveOr(Basis(side ^ 2), 0) : 0;
    }

    private static readonly string[] FontVariantLonghands = ["font-variant-ligatures", "font-variant-caps", "font-variant-alternates", "font-variant-numeric", "font-variant-east-asian", "font-variant-position"];

    private static string? Pair(string? a, string? b) => a is null || b is null ? null : a == b ? a : a + " " + b;

    private static readonly string[] AppearanceWords = ["auto", "none", "textfield", "menulist-button", "button", "checkbox", "radio", "menulist", "listbox", "meter", "progress-bar", "push-button", "slider-horizontal", "square-button", "searchfield", "textarea", "base", "base-select", "searchfield-cancel-button", "slider-vertical"];
    private static readonly string[] PointerWords = ["auto", "none", "visiblepainted", "visiblefill", "visiblestroke", "visible", "painted", "fill", "stroke", "all", "bounding-box"];

    // Some keywords have no field in the engine's values because nothing in layout or paint depends on them: the specified keyword is the
    // computed value (CSS Cascade 5 §4.4), so it is read from the style the node came from.
    private static string WrittenKeyword(string property, string engine, RecursiveAI.OneHtml.Css.ComputedStyle source)
    {
        switch (property)
        {
            case "float":
            case "clear":
                // CSS Logical 1 §4.1: the flow-relative keywords stay as written in the computed value.
                {
                    string logical = source.GetPropertyValue(property);
                    return logical is "inline-start" or "inline-end" ? logical : engine;
                }

            case "appearance":
                return Array.IndexOf(AppearanceWords, source.GetPropertyValue(property)) >= 0 ? source.GetPropertyValue(property) : engine;
            case "pointer-events":
                // The written keyword only stands for engine auto; a running animation can have moved the engine value to none.
                return engine == "auto" && Array.IndexOf(PointerWords, source.GetPropertyValue(property)) >= 0 ? source.GetPropertyValue(property) : engine;
            case "display":
                // CSS Ruby 1 §2: the ruby box types are kept as written; layout treats them all as inline ruby.
                return engine == "ruby" && source.GetPropertyValue(property) is "ruby-text" or "ruby-base" or "ruby-text-container" or "ruby-base-container" ? source.GetPropertyValue(property) : engine;
            case "justify-items":
                return engine == "normal" && source.GetPropertyValue(property) is { } w && w.StartsWith("legacy ", StringComparison.Ordinal) ? w : engine;
            case "color-scheme":
                return ColorSchemeWritten(source.GetPropertyValue(property), engine);
            case "text-underline-position":
                return UnderlinePositionWritten(source.GetPropertyValue(property), engine);
            case "text-decoration-line":
                return DecorationLineWritten(source.GetPropertyValue(property), engine);
            case "rotate":
                {
                    // Transforms 2 §3: an axis written as x, y or z stays that keyword.
                    string written = source.GetPropertyValue(property);
                    int space = engine.LastIndexOf(' ');
                    return written.Length > 2 && written[1] == ' ' && written[0] is 'x' or 'y' or 'z' && space > 0 ? written[0] + engine.Substring(space) : engine;
                }

            case "letter-spacing":
                // CSS Text 4: a percentage stays a percentage in the computed value (of the font size of the element it is read on); layout uses the px.
                return source.GetPropertyValue(property) is { Length: > 1 } ls && ls[^1] == '%' && !ls.Contains('(', StringComparison.Ordinal) ? ls : engine;
            case "text-align":
                return source.GetPropertyValue(property) is "-webkit-center" or "-webkit-left" or "-webkit-right" ? source.GetPropertyValue(property) : engine;
            case "animation-duration":
                // Animations 2 §3.2: an auto duration only shows while a scroll or view timeline drives the animation; Chrome reads 0s otherwise.
                return engine == "0s" && source.GetPropertyValue(property) == "auto" && source.GetPropertyValue("animation-timeline") is { Length: > 0 } tl && tl != "auto" ? "auto" : engine;
            case "font-kerning":
                return source.GetPropertyValue(property) is "auto" or "normal" or "none" ? source.GetPropertyValue(property) : engine;
            case "font-family":
                // The initial family is the standard font, which is Times New Roman; a generic keyword only shows when some style wrote it.
                return engine == "serif" && !FamilyWritten(source) ? "\"Times New Roman\"" : engine;
            case "perspective":
                // Transforms 2 §7: the computed value keeps 0; the engine clamps to 1px, which is the used value.
                return engine == "1px" && source.GetPropertyValue(property).StartsWith('0') ? "0px" : engine;
            case "outline-width":
            case "column-rule-width":
                return WidthIgnoringStyle(property, engine, source);
            default:
                return engine;
        }
    }

    private static bool FamilyWritten(RecursiveAI.OneHtml.Css.ComputedStyle style)
    {
        for (RecursiveAI.OneHtml.Css.ComputedStyle? s = style; s is not null; s = s.Parent)
        {
            if (s.IsDeclared("font-family") && !s.IsExplicitInherit("font-family"))
            {
                return true;
            }
        }

        return false;
    }

    // CSS Fonts 4 §6.12: tags in double quotes, sorted, the value left out when it is 1 (on), off written 0.
    private static string FeatureSettings(string written)
    {
        if (written is "normal" or "")
        {
            return "normal";
        }

        var items = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (string item in written.Split(','))
        {
            string[] w = item.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (w.Length == 0)
            {
                continue;
            }

            string tag = w[0].Trim('"', '\'');
            string value = w.Length > 1 ? (w[1] == "on" ? "1" : w[1] == "off" ? "0" : w[1]) : "1";
            items[tag] = value;
        }

        var sb = new StringBuilder();
        foreach (KeyValuePair<string, string> kv in items)
        {
            sb.Append(sb.Length > 0 ? ", " : string.Empty).Append('"').Append(kv.Key).Append('"');
            if (kv.Value != "1")
            {
                sb.Append(' ').Append(kv.Value);
            }
        }

        return sb.ToString();
    }

    // Chrome keeps the written width when the style is none; the engine stores 0 then because nothing is drawn.
    private static string WidthIgnoringStyle(string property, string engine, RecursiveAI.OneHtml.Css.ComputedStyle source)
    {
        if (engine != "0px")
        {
            return engine;
        }

        string written = source.GetPropertyValue(property);
        return written switch
        {
            "thin" => "1px",
            "medium" => "3px",
            "thick" => "5px",
            _ => written.EndsWith("px", StringComparison.Ordinal) ? written : engine,
        };
    }

    // CSS Color Adjust 1 §2.1: the computed value is the specified list, with only last; unknown identifiers are kept.
    private static string ColorSchemeWritten(string written, string engine)
    {
        if (written.Length == 0 || written == "normal")
        {
            return engine;
        }

        string[] words = written.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var sb = new StringBuilder();
        bool only = false;
        foreach (string w in words)
        {
            if (w == "only")
            {
                only = true;
                continue;
            }

            sb.Append(sb.Length > 0 ? " " : string.Empty).Append(w);
        }

        return only ? sb.Append(" only").ToString() : sb.ToString();
    }

    // CSS Text Decoration 4 §3.3: [ from-font | under ] || [ left | right ], in that order.
    private static string UnderlinePositionWritten(string written, string engine)
    {
        if (written.Length == 0)
        {
            return engine;
        }

        string vertical = string.Empty, side = string.Empty;
        foreach (string w in written.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            switch (w)
            {
                case "from-font" or "under":
                    vertical = w;
                    break;
                case "left" or "right":
                    side = w;
                    break;
                case "auto":
                    return "auto";
                default:
                    return engine;
            }
        }

        return vertical.Length > 0 && side.Length > 0 ? vertical + " " + side : vertical.Length > 0 ? vertical : side.Length > 0 ? side : engine;
    }

    // CSS Text Decoration 3 §2.1: none | [ underline || overline || line-through || blink ] | spelling-error | grammar-error.
    private static string DecorationLineWritten(string written, string engine)
    {
        if (engine != "none" || written.Length == 0 || written == "none")
        {
            return engine;
        }

        foreach (string w in written.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (w is not ("blink" or "spelling-error" or "grammar-error" or "underline" or "overline" or "line-through"))
            {
                return engine;
            }
        }

        return written;
    }

    // CSS Lists 3 §4.3: each counter is written with its integer, the default being 1 for counter-increment and 0 otherwise.
    private static string CounterList(string written, int defaultValue)
    {
        if (written.Length == 0 || written == "none")
        {
            return "none";
        }

        var tokens = new List<string>();
        var current = new StringBuilder();
        for (int i = 0; i < written.Length; i++)
        {
            char c = written[i];
            if (c == '\\' && i + 1 < written.Length)
            {
                // CSS Syntax 3 §4.3.7: a hex escape takes up to six digits and one whitespace character that ends it.
                current.Append(c).Append(written[++i]);
                if (Uri.IsHexDigit(written[i]))
                {
                    for (int digits = 1; digits < 6 && i + 1 < written.Length && Uri.IsHexDigit(written[i + 1]); digits++)
                    {
                        current.Append(written[++i]);
                    }

                    if (i + 1 < written.Length && written[i + 1] == ' ')
                    {
                        current.Append(written[++i]);
                    }
                }
            }
            else if (c == ' ')
            {
                if (current.Length > 0)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                }
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
        {
            tokens.Add(current.ToString());
        }

        var sb = new StringBuilder();
        for (int i = 0; i < tokens.Count; i++)
        {
            string name = tokens[i];
            if (name.StartsWith("reversed(", StringComparison.Ordinal))
            {
                return "none";
            }

            string number = defaultValue.ToString(CultureInfo.InvariantCulture);
            if (i + 1 < tokens.Count && int.TryParse(tokens[i + 1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n))
            {
                number = n.ToString(CultureInfo.InvariantCulture);
                i++;
            }

            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(name).Append(' ').Append(number);
        }

        return sb.ToString();
    }

    private static bool IsFlexOrGridItem(StyledNode node)
    {
        StyledNode parent = node.Parent;
        return !parent.IsNull && parent.Values.Display.Inside is InnerDisplay.Flex or InnerDisplay.Grid or InnerDisplay.GridLanes;
    }

    // The distance from the containing block's content edge to the box's margin edge, for a block-level box in normal flow whose
    // parent is a block container: what an auto or percentage margin came out as.
    private static string? UsedSideMargin(StyledNode node, Fragment fragment, bool left)
    {
        Fragment parent = fragment.Parent;
        if (parent.IsNull || parent.Kind != FragmentKind.Box || fragment.Box.Level != BoxLevel.Block || node.Values.Position is PositionKind.Absolute or PositionKind.Fixed || node.Values.Floating != FloatKind.None)
        {
            return null;
        }

        Insets pb = parent.Border;
        Insets pp = parent.Padding;
        Rect bb = fragment.BorderBox;
        double contentLeft = pb.Left + pp.Left;
        double contentRight = parent.BorderBox.Width - pb.Right - pp.Right;
        return Px(left ? bb.X - contentLeft : contentRight - bb.Right);
    }

    private static string? UsedFlexCrossMargin(Fragment fragment, bool top)
    {
        Fragment parent = fragment.Parent;
        if (parent.IsNull || parent.Kind != FragmentKind.Box || parent.Box.Context != FormattingContext.Flex)
        {
            return null;
        }

        ref readonly ComputedValues pv = ref parent.Box.Values;
        if (pv.FlexDirection is not (FlexDirectionKind.Row or FlexDirectionKind.RowReverse) || pv.FlexWrap != FlexWrapKind.NoWrap
            || pv.WritingMode != WritingModeKind.HorizontalTb)
        {
            return null;
        }

        Rect bb = fragment.BorderBox;
        double contentTop = parent.Border.Top + parent.Padding.Top;
        double contentBottom = parent.BorderBox.Height - parent.Border.Bottom - parent.Padding.Bottom;
        return Px(top ? bb.Y - contentTop : contentBottom - bb.Bottom);
    }

    private static string? UsedPercentMargin(StyledNode node, Fragment fragment, Length margin)
    {
        _ = node;
        Fragment parent = fragment.Parent;
        if (margin.Kind != LengthKind.Percent || parent.IsNull || parent.Kind != FragmentKind.Box)
        {
            return null;
        }

        double basis = parent.BorderBox.Width - parent.Border.Horizontal - parent.Padding.Horizontal;
        return Px(margin.Value / 100 * basis);
    }

    private static string Number(double v) => Numbers(CssText.Number(v));

    /// <summary>A length in px as <c>getComputedStyle()</c> prints it.</summary>
    internal static string Px(double v) => Number(v / CssText.Unzoom) + "px";

    /// <summary>A number as <c>getComputedStyle()</c> prints it.</summary>
    internal static string Num(double v) => Number(v);

    // A browser keeps at most six significant digits of a number when it serializes a computed value.
    private static string Numbers(string text)
    {
        StringBuilder? sb = null;
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (!(char.IsAsciiDigit(c) || (c == '.' && i + 1 < text.Length && char.IsAsciiDigit(text[i + 1]))) || (i > 0 && (char.IsAsciiLetter(text[i - 1]) || text[i - 1] == '-' && i > 1 && char.IsAsciiLetter(text[i - 2]))))
            {
                sb?.Append(c);
                i++;
                continue;
            }

            int start = i;
            bool dot = false;
            while (i < text.Length && (char.IsAsciiDigit(text[i]) || (text[i] == '.' && !dot)))
            {
                dot |= text[i] == '.';
                i++;
            }

            ReadOnlySpan<char> run = text.AsSpan(start, i - start);
            if (dot && SignificantDigits(run) > 6 && double.TryParse(run, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
            {
                sb ??= new StringBuilder(text.Length).Append(text, 0, start);
                sb.Append(CssText.Number(Math.Round(d, DecimalsFor(d), MidpointRounding.AwayFromZero)));
            }
            else
            {
                sb?.Append(run);
            }
        }

        return sb is null ? text : sb.ToString();
    }

    private static int SignificantDigits(ReadOnlySpan<char> run)
    {
        int n = 0;
        bool leading = true;
        foreach (char c in run)
        {
            if (c == '.')
            {
                continue;
            }

            if (leading && c == '0')
            {
                continue;
            }

            leading = false;
            n++;
        }

        return n;
    }

    private static int DecimalsFor(double d)
    {
        double a = Math.Abs(d);
        int integerDigits = a < 1 ? 0 : (int)Math.Floor(Math.Log10(a)) + 1;
        return Math.Max(0, 6 - integerDigits);
    }
}
