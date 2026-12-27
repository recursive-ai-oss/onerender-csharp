using System.Text;

namespace OneRender.Style;

/// <summary>Serializes computed values the way <c>getComputedStyle</c> does, for tests and debug dumps.</summary>
internal static partial class ComputedValueText
{
    private static readonly string[] BorderStyles = ["none", "hidden", "dotted", "dashed", "solid", "double", "groove", "ridge", "inset", "outset"];
    private static readonly string[] Overflows = ["visible", "hidden", "clip", "scroll", "auto"];
    private static readonly string[] ClipMarginBoxes = ["padding-box", "content-box", "border-box"];
    private static readonly string[] VerticalAligns = ["baseline", "sub", "super", "text-top", "text-bottom", "middle", "top", "bottom"];
    private static readonly string[] Collapses = ["collapse", "preserve", "preserve-breaks", "preserve-spaces", "break-spaces", "discard"];
    private static readonly string[] TextTransforms = ["none", "capitalize", "uppercase", "lowercase"];
    private static readonly string[] WordBreaks = ["normal", "break-all", "keep-all", "break-word", "auto-phrase", "manual"];
    private static readonly string[] OverflowWraps = ["normal", "break-word", "anywhere"];
    private static readonly string[] LineBreaks = ["auto", "loose", "normal", "strict", "anywhere"];
    private static readonly string[] HyphenWords = ["manual", "none", "auto"];
    private static readonly string[] AlignLasts = ["auto", "start", "end", "left", "right", "center", "justify", "match-parent"];
    private static readonly string[] Justifies = ["auto", "none", "inter-word", "inter-character"];
    private static readonly string[] Aligns = ["start", "end", "left", "right", "center", "justify", "match-parent", "justify-all"];
    private static readonly string[] Bidis = ["normal", "embed", "isolate", "bidi-override", "isolate-override", "plaintext"];

    /// <summary>
    /// The address that <c>url()</c> values are made absolute against while one property is serialized (CSS Values 4 §4.5.1, resolved value of a
    /// url); set by the caller around <see cref="Get(string, in ComputedValues)"/>, null when the serialization should keep the text as written.
    /// </summary>
    [ThreadStatic]
    internal static string? UrlBase;

    /// <summary>The OneHtml computed style of the node being read back, or null (builder-made or none). Set around a read, like <see cref="UrlBase"/>.</summary>
    [ThreadStatic]
    internal static RecursiveAI.OneHtml.Css.ComputedStyle? CurrentSource;

    internal static string AbsoluteUrl(string url) => UrlBase is null || url.Length == 0 || url[0] == '#' ? url : ResourceAddress.Resolve(UrlBase, url);

    // Rewrites every url(...) in a serialized value to a quoted absolute address.
    internal static string AbsoluteUrls(string text)
    {
        if (UrlBase is null || !text.Contains("url(", StringComparison.Ordinal))
        {
            return text;
        }

        var sb = new StringBuilder(text.Length + 32);
        int i = 0;
        while (i < text.Length)
        {
            int at = text.IndexOf("url(", i, StringComparison.Ordinal);
            if (at < 0)
            {
                sb.Append(text, i, text.Length - i);
                break;
            }

            sb.Append(text, i, at - i);
            int p = at + 4;
            while (p < text.Length && text[p] == ' ')
            {
                p++;
            }

            string url;
            int end;
            if (p < text.Length && text[p] is '"' or '\'')
            {
                char q = text[p];
                int close = text.IndexOf(q, p + 1);
                if (close < 0)
                {
                    sb.Append(text, at, text.Length - at);
                    break;
                }

                url = text.Substring(p + 1, close - p - 1);
                end = text.IndexOf(')', close);
            }
            else
            {
                end = text.IndexOf(')', p);
                url = end < 0 ? string.Empty : text.Substring(p, end - p).Trim();
            }

            if (end < 0)
            {
                sb.Append(text, at, text.Length - at);
                break;
            }

            sb.Append("url(\"").Append(AbsoluteUrl(url).Replace("\"", "%22", StringComparison.Ordinal)).Append("\")");
            i = end + 1;
        }

        return sb.ToString();
    }

    /// <summary>The serialization of one property of a computed style.</summary>
    public static string Get(PropertyId id, in ComputedValues v)
    {
        // An inset, size or margin written with anchor() or anchor-size() reads back as the specified expression.
        if (v.AnchorData?.Exprs is { } exprs && AnchorStyle.SlotOf(id) is { } slot && exprs[(int)slot] is { } expr)
        {
            return expr.ToCss();
        }

        switch (id)
        {
            case PropertyId.FontSize:
                // The minimum logical font size (6 px) shows in the computed value of a size that derives from a keyword through percentages
                // and em only; lengths resolved against the size use the unraised one (Chrome 156: :root at 25% reports 6px, 25rem is 100px).
                return CssText.Px(v.FontSizeRelative && v.FontSize > 0 && v.FontSize < 6 * v.Zoom ? 6 * v.Zoom : v.FontSize);
            case PropertyId.Display: return v.Display.ToCss();
            case PropertyId.Position: return v.Position.ToString().ToLowerInvariant();
            case PropertyId.Float: return v.Floating.ToString().ToLowerInvariant();
            case PropertyId.Clear: return v.Clear.ToString().ToLowerInvariant();
            case PropertyId.BoxSizing: return v.BoxSizing == BoxSizingKind.BorderBox ? "border-box" : "content-box";
            case PropertyId.Top: return v.Top.ToCss();
            case PropertyId.Right: return v.Right.ToCss();
            case PropertyId.Bottom: return v.Bottom.ToCss();
            case PropertyId.Left: return v.Left.ToCss();
            case PropertyId.Width: return v.Width.ToCss();
            case PropertyId.Height: return v.Height.ToCss();
            case PropertyId.MinWidth: return v.MinWidth.ToCss();
            case PropertyId.MinHeight: return v.MinHeight.ToCss();
            case PropertyId.MaxWidth: return v.MaxWidth.ToCss();
            case PropertyId.MaxHeight: return v.MaxHeight.ToCss();
            case PropertyId.AspectRatio: return AspectRatioText(in v);
            case PropertyId.MarginTop: return v.MarginTop.ToCss();
            case PropertyId.MarginRight: return v.MarginRight.ToCss();
            case PropertyId.MarginBottom: return v.MarginBottom.ToCss();
            case PropertyId.MarginLeft: return v.MarginLeft.ToCss();
            case PropertyId.PaddingTop: return v.PaddingTop.ToCss();
            case PropertyId.PaddingRight: return v.PaddingRight.ToCss();
            case PropertyId.PaddingBottom: return v.PaddingBottom.ToCss();
            case PropertyId.PaddingLeft: return v.PaddingLeft.ToCss();
            case PropertyId.BorderTopWidth: return CssText.Px(v.BorderTopWidth);
            case PropertyId.BorderRightWidth: return CssText.Px(v.BorderRightWidth);
            case PropertyId.BorderBottomWidth: return CssText.Px(v.BorderBottomWidth);
            case PropertyId.BorderLeftWidth: return CssText.Px(v.BorderLeftWidth);
            case PropertyId.BorderTopStyle: return BorderStyles[(int)v.BorderTopStyle];
            case PropertyId.BorderRightStyle: return BorderStyles[(int)v.BorderRightStyle];
            case PropertyId.BorderBottomStyle: return BorderStyles[(int)v.BorderBottomStyle];
            case PropertyId.BorderLeftStyle: return BorderStyles[(int)v.BorderLeftStyle];
            case PropertyId.BorderTopColor: return v.BorderTopColor.ToCss();
            case PropertyId.BorderRightColor: return v.BorderRightColor.ToCss();
            case PropertyId.BorderBottomColor: return v.BorderBottomColor.ToCss();
            case PropertyId.BorderLeftColor: return v.BorderLeftColor.ToCss();
            case PropertyId.BorderTopLeftRadius: return RadiusText(v.BorderTopLeftRadius);
            case PropertyId.BorderTopRightRadius: return RadiusText(v.BorderTopRightRadius);
            case PropertyId.BorderBottomRightRadius: return RadiusText(v.BorderBottomRightRadius);
            case PropertyId.BorderBottomLeftRadius: return RadiusText(v.BorderBottomLeftRadius);
            case PropertyId.OverflowX: return Overflows[(int)v.OverflowX];
            case PropertyId.OverflowY: return Overflows[(int)v.OverflowY];
            case PropertyId.OverflowClipMargin:
                return OverflowClipMarginText(in v);
            case PropertyId.ZIndex: return v.ZIndexAuto ? "auto" : v.ZIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
            case PropertyId.Visibility: return v.Visibility.ToString().ToLowerInvariant();
            case PropertyId.FontFamily: return v.FontFamily.ToCss();
            case PropertyId.FontWeight: return CssText.Number(v.FontWeight);
            case PropertyId.FontStyle:
                return v.FontStyle switch
                {
                    FontStyleKind.Italic => "italic",
                    FontStyleKind.Oblique => v.ObliqueAngle == 14 ? "oblique" : "oblique " + CssText.Number(v.ObliqueAngle) + "deg",
                    _ => "normal",
                };
            case PropertyId.FontStretch: return CssText.Number(v.FontStretch) + "%";
            case PropertyId.LineHeight: return v.LineHeight.ToCss();
            case PropertyId.VerticalAlign: return v.VerticalAlign == VerticalAlignKind.Length ? v.VerticalAlignOffset.ToCss() : v.VerticalAlign == VerticalAlignKind.Center ? "center" : VerticalAligns[(int)v.VerticalAlign];
            case PropertyId.WhiteSpaceCollapse: return Collapses[(int)v.WhiteSpaceCollapse];
            case PropertyId.TextWrapMode: return v.TextWrapMode == TextWrapModeKind.NoWrap ? "nowrap" : "wrap";
            case PropertyId.TextAlign: return v.TextAlignBlocks ? "-webkit-" + Aligns[(int)v.TextAlign] : Aligns[(int)v.TextAlign];
            case PropertyId.TextIndent:
                return v.TextIndent.ToCss() + (v.TextIndentHanging ? " hanging" : string.Empty) + (v.TextIndentEachLine ? " each-line" : string.Empty);
            case PropertyId.LetterSpacing: return v.LetterSpacing is { Kind: LengthKind.Px, Value: 0 } ? "normal" : v.LetterSpacing.ToCss();
            case PropertyId.WordSpacing: return v.WordSpacing.ToCss();
            case PropertyId.Direction: return v.Direction == DirectionKind.Rtl ? "rtl" : "ltr";
            case PropertyId.UnicodeBidi: return Bidis[(int)v.UnicodeBidi];
            case PropertyId.Color: return v.Color.ToCss();
            case PropertyId.Opacity: return CssText.Number(v.Opacity);
            case PropertyId.BackgroundColor: return v.BackgroundColor.ToCss();
            case PropertyId.Content:
                return v.Content switch
                {
                    ContentKind.None => "none",
                    ContentKind.Text => ContentString(v.ContentText) + (v.ContentAlt.Length > 0 ? " / " + v.ContentAlt : string.Empty),
                    ContentKind.Other => Requote(AbsoluteUrls(v.ContentText)),
                    _ => "normal",
                };
            case PropertyId.ListStyleType:
                return v.ListStyleTypeIsString ? "\"" + v.ListStyleType.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"" : v.ListStyleType;
            case PropertyId.FontKerning: return v.FontKerningNone ? "none" : "auto";
            case PropertyId.FontSynthesisWeight: return (v.FontSynthesisOff & 1) != 0 ? "none" : "auto";
            case PropertyId.FontSynthesisStyle: return (v.FontSynthesisOff & 2) != 0 ? "none" : (v.FontSynthesisOff & 8) != 0 ? "oblique-only" : "auto";
            case PropertyId.FontSynthesisSmallCaps: return (v.FontSynthesisOff & 4) != 0 ? "none" : "auto";
            case PropertyId.Quotes:
            {
                if (v.Quotes is "auto" or "none")
                {
                    return v.Quotes;
                }

                var parts = v.Quotes.Split('\u0001');
                for (int i = 0; i < parts.Length; i++)
                {
                    parts[i] = "\"" + parts[i].Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
                }

                return string.Join(' ', parts);
            }
            case PropertyId.ListStylePosition: return v.ListStylePosition == ListStylePositionKind.Inside ? "inside" : "outside";
            case PropertyId.TextTransform: return TextExt.TransformText(in v);
            case PropertyId.WordBreak: return WordBreaks[(int)v.WordBreak];
            case PropertyId.OverflowWrap: return OverflowWraps[(int)v.OverflowWrap];
            case PropertyId.LineBreak: return LineBreaks[(int)v.LineBreak];
            case PropertyId.Hyphens: return HyphenWords[(int)v.Hyphens];
            case PropertyId.TabSize: return v.TabSize.ToCss();
            case PropertyId.TextAlignLast: return AlignLasts[(int)v.TextAlignLast];
            case PropertyId.TextJustify: return Justifies[(int)v.TextJustify];
            case PropertyId.FlexDirection: return v.FlexDirection switch { FlexDirectionKind.RowReverse => "row-reverse", FlexDirectionKind.Column => "column", FlexDirectionKind.ColumnReverse => "column-reverse", _ => "row" };
            case PropertyId.FlexWrap: return v.FlexWrap switch { FlexWrapKind.Wrap => "wrap", FlexWrapKind.WrapReverse => "wrap-reverse", FlexWrapKind.Balance => "balance", FlexWrapKind.BalanceReverse => "balance wrap-reverse", _ => "nowrap" };
            case PropertyId.FlexGrow: return CssText.Number(v.FlexGrow);
            case PropertyId.FlexShrink: return CssText.Number(v.FlexShrink);
            case PropertyId.FlexBasis: return v.FlexBasisContent ? "content" : v.FlexBasis.ToCss();
            case PropertyId.Order: return v.Order.ToString(System.Globalization.CultureInfo.InvariantCulture);
            case PropertyId.JustifyContent: return AlignText(v.JustifyContent, v.JustifyContentOverflow);
            case PropertyId.AlignContent: return AlignText(v.AlignContent, v.AlignContentOverflow);
            case PropertyId.AlignItems: return AlignText(v.AlignItems, v.AlignItemsOverflow);
            case PropertyId.AlignSelf: return AlignText(v.AlignSelf, v.AlignSelfOverflow);
            case PropertyId.RowGap: return v.RowGap.ToCss();
            case PropertyId.ColumnGap: return v.ColumnGap.ToCss();
            case PropertyId.BreakBefore: return BreakText(v.BreakBefore);
            case PropertyId.BreakAfter: return BreakText(v.BreakAfter);
            case PropertyId.BreakInside: return v.BreakInside switch { BreakInsideKind.Avoid => "avoid", BreakInsideKind.AvoidPage => "avoid-page", BreakInsideKind.AvoidColumn => "avoid-column", BreakInsideKind.AvoidRegion => "avoid-region", _ => "auto" };
            case PropertyId.Contain: return ContainText(v.Contain);
            case PropertyId.Orphans: return v.Orphans.ToString(System.Globalization.CultureInfo.InvariantCulture);
            case PropertyId.Widows: return v.Widows.ToString(System.Globalization.CultureInfo.InvariantCulture);
            case PropertyId.BoxDecorationBreak: return v.BoxDecorationBreak == BoxDecorationBreakKind.Clone ? "clone" : "slice";
            case PropertyId.ColumnCount: return v.ColumnCount == 0 ? "auto" : v.ColumnCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
            case PropertyId.ColumnWidth: return v.ColumnWidth.ToCss();
            case PropertyId.ColumnHeight: return v.ColumnHeight.ToCss();
            case PropertyId.ColumnWrap: return v.ColumnWrap == ColumnWrapKind.Auto ? "auto" : v.ColumnWrap == ColumnWrapKind.Nowrap ? "nowrap" : "wrap";
            case PropertyId.ColumnFill: return v.ColumnFill == ColumnFillKind.Auto ? "auto" : "balance";
            case PropertyId.ColumnSpan: return v.ColumnSpan == ColumnSpanKind.All ? "all" : "none";
            case PropertyId.ColumnRuleWidth or PropertyId.ColumnRuleStyle or PropertyId.ColumnRuleColor: return GapText(id, in v)!;
            case PropertyId.GridTemplateColumns: return TrackListText(v.GridTemplateColumns, in v);
            case PropertyId.GridTemplateRows: return TrackListText(v.GridTemplateRows, in v);
            case PropertyId.GridTemplateAreas: return v.GridTemplateAreas.Text;
            case PropertyId.GridAutoColumns: return string.Join(' ', Array.ConvertAll(v.GridAutoColumns, t => t.ToCss()));
            case PropertyId.GridAutoRows: return string.Join(' ', Array.ConvertAll(v.GridAutoRows, t => t.ToCss()));
            case PropertyId.GridAutoFlow: return (v.GridAutoFlow == GridAutoFlowKind.Column ? "column" + (v.GridAutoFlowDense ? " dense" : string.Empty) : v.GridAutoFlowDense ? "dense" : "row");
            case PropertyId.GridRowStart: return v.GridRowStart.ToCss();
            case PropertyId.GridRowEnd: return v.GridRowEnd.ToCss();
            case PropertyId.GridColumnStart: return v.GridColumnStart.ToCss();
            case PropertyId.GridColumnEnd: return v.GridColumnEnd.ToCss();
            case PropertyId.JustifyItems: return AlignText(v.JustifyItems, v.JustifyItemsOverflow);
            case PropertyId.JustifySelf: return AlignText(v.JustifySelf, v.JustifySelfOverflow);
            case PropertyId.BorderCollapse: return v.BorderCollapse == BorderCollapseKind.Collapse ? "collapse" : "separate";
            case PropertyId.BorderSpacing: return v.BorderSpacingH.Equals(v.BorderSpacingV) ? CssText.Px(v.BorderSpacingH) : CssText.Px(v.BorderSpacingH) + " " + CssText.Px(v.BorderSpacingV);
            case PropertyId.EmptyCells: return v.EmptyCells == EmptyCellsKind.Hide ? "hide" : "show";
            case PropertyId.CaptionSide: return v.CaptionSide == CaptionSideKind.Bottom ? "bottom" : "top";
            case PropertyId.TableLayout: return v.TableLayout == TableLayoutKind.Fixed ? "fixed" : "auto";
            case PropertyId.Page: return v.PageName ?? "auto";
            case PropertyId.PointerEvents: return v.PointerEvents == PointerEventsKind.None ? "none" : "auto";
            case PropertyId.Appearance: return v.Appearance == AppearanceKind.None ? "none" : v.Appearance == AppearanceKind.MenulistButton ? "menulist-button" : v.Appearance == AppearanceKind.Base ? "base" : "auto";
            // CSS UI 4 §5.2: auto is currentColor for the caret, and that is what getComputedStyle reports.
            case PropertyId.CaretColor: return v.CaretColorAuto ? v.Color.ToCss() : v.CaretColor.Resolve(v.Color).ToCss();
            case PropertyId.HostScope: return v.HasHostScope ? v.HostScope.ToString(System.Globalization.CultureInfo.InvariantCulture) : "none";
            case PropertyId.AccentColor: return v.AccentColorAuto ? "auto" : v.AccentColor.ToCss();
            case PropertyId.Cursor: return CursorText(in v);
            case PropertyId.ScrollbarWidth: return v.ScrollbarWidth switch { ScrollbarWidthKind.Thin => "thin", ScrollbarWidthKind.None => "none", _ => "auto" };
            case PropertyId.ScrollbarColor: return v.ScrollbarColorAuto ? "auto" : v.ScrollbarThumbColor.Resolve(v.Color).ToCss() + " " + v.ScrollbarTrackColor.Resolve(v.Color).ToCss();
            case PropertyId.ScrollbarGutter: return v.ScrollbarGutter switch { ScrollbarGutterKind.Stable => "stable", ScrollbarGutterKind.StableBothEdges => "stable both-edges", _ => "auto" };
            case PropertyId.ColorScheme: return ColorSchemeText(v.ColorScheme);
            case PropertyId.ContentVisibility: return v.ContentVisibility switch { ContentVisibilityKind.Hidden => "hidden", ContentVisibilityKind.Auto => "auto", _ => "visible" };
            case PropertyId.TouchAction: return TouchActionText(v.TouchAction);
            case PropertyId.OverflowAnchor: return v.OverflowAnchor == OverflowAnchorKind.None ? "none" : "auto";
            case PropertyId.ScrollBehavior: return v.ScrollBehavior == ScrollBehaviorKind.Smooth ? "smooth" : "auto";
            case PropertyId.ScrollSnapType: return ScrollSnapTypeText(in v);
            case PropertyId.ScrollSnapAlign: return v.ScrollSnapAlignBlock == v.ScrollSnapAlignInline ? ScrollAlignWord(v.ScrollSnapAlignBlock) : ScrollAlignWord(v.ScrollSnapAlignBlock) + " " + ScrollAlignWord(v.ScrollSnapAlignInline);
            case PropertyId.ScrollInitialTarget: return v.ScrollInitialTarget ? "nearest" : "none";
            case PropertyId.OverscrollBehaviorX: return OverscrollText(v.OverscrollX);
            case PropertyId.OverscrollBehaviorY: return OverscrollText(v.OverscrollY);
            case PropertyId.Overlay: return v.TopLayerOrder > 0 ? "auto" : "none";
            case PropertyId.ScrollSnapStop: return v.ScrollSnapStop == ScrollSnapStopKind.Always ? "always" : "normal";
            case PropertyId.ScrollMarginTop: return CssText.Px(v.ScrollMarginTop);
            case PropertyId.ScrollMarginRight: return CssText.Px(v.ScrollMarginRight);
            case PropertyId.ScrollMarginBottom: return CssText.Px(v.ScrollMarginBottom);
            case PropertyId.ScrollMarginLeft: return CssText.Px(v.ScrollMarginLeft);
            case PropertyId.ScrollPaddingTop: return v.ScrollPaddingTop.ToCss();
            case PropertyId.ScrollPaddingRight: return v.ScrollPaddingRight.ToCss();
            case PropertyId.ScrollPaddingBottom: return v.ScrollPaddingBottom.ToCss();
            case PropertyId.ScrollPaddingLeft: return v.ScrollPaddingLeft.ToCss();
            // CSS Fonts 4 sections 6 and 7: the feature properties are held as written (an unset one is normal), and the written text is their computed value.
            case PropertyId.FontVariantLigatures: return v.Ext.Features?.Get(FontFeatureSet.Ligatures) ?? "normal";
            case PropertyId.FontVariantCaps: return v.Ext.Features?.Get(FontFeatureSet.Caps) ?? "normal";
            case PropertyId.FontVariantNumeric: return v.Ext.Features?.Get(FontFeatureSet.Numeric) ?? "normal";
            case PropertyId.FontVariantEastAsian: return v.Ext.Features?.Get(FontFeatureSet.EastAsian) ?? "normal";
            case PropertyId.FontVariantPosition: return v.Ext.Features?.Get(FontFeatureSet.Position) ?? "normal";
            case PropertyId.FontVariantEmoji: return v.Ext.Features?.Get(FontFeatureSet.Emoji) ?? "normal";
            case PropertyId.FontVariantAlternates: return v.Ext.Features?.Get(FontFeatureSet.Alternates) ?? "normal";
            case PropertyId.FontFeatureSettings: return v.Ext.Features?.Get(FontFeatureSet.Settings) is { } settings ? ComputedStyleSerializer.FeatureSettings(settings) : "normal";
            case PropertyId.TextOverflow: return v.TextOverflow switch { TextOverflowKind.Ellipsis => "ellipsis", TextOverflowKind.Custom => QuoteCssString(v.TextOverflowString ?? string.Empty), _ => "clip" };
            default: return GapText(id, in v) ?? (id >= PropertyId.TransitionProperty && id <= PropertyId.AnimationPlayState ? MotionText(id, in v) : PaintText(id, in v)) ?? string.Empty;
        }
    }

    // The written repeat() stands for an element that is not a grid container; grid lanes report their tracks.
    private static string TrackListText(GridTrackList list, in ComputedValues v) =>
        v.Display.Inside == InnerDisplay.GridLanes ? list.ToString() : list.Written ?? list.ToString();

    // CSS Overflow 4 §3.2: the box is left out when it is the default (padding-box), and the length when it is zero, unless nothing else would remain.
    private static string OverflowClipMarginText(in ComputedValues v)
    {
        bool defaultBox = v.OverflowClipMarginBox == ClipMarginBoxKind.PaddingBox;
        string length = CssText.Px(v.OverflowClipMarginPx);
        if (defaultBox)
        {
            return length;
        }

        return v.OverflowClipMarginPx == 0 ? ClipMarginBoxes[(int)v.OverflowClipMarginBox] : ClipMarginBoxes[(int)v.OverflowClipMarginBox] + " " + length;
    }

    // CSSOM §2.2 (serialize a string): double quotes, backslash and quote escaped, control characters as hex escapes ending in a space.
    private static string ContentString(string s)
    {
        var sb = new StringBuilder(s.Length + 2).Append('"');
        foreach (char c in s)
        {
            if (c is '"' or '\\')
            {
                sb.Append('\\').Append(c);
            }
            else if (c < 0x20 || c == 0x7f)
            {
                sb.Append('\\').Append(((int)c).ToString("x", System.Globalization.CultureInfo.InvariantCulture)).Append(' ');
            }
            else
            {
                sb.Append(c);
            }
        }

        return sb.Append('"').ToString();
    }

    // Strings written with single quotes come back with double quotes.
    private static string Requote(string text)
    {
        if (!text.Contains('\'', StringComparison.Ordinal))
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if (c == '"')
            {
                int close = i + 1;
                while (close < text.Length && text[close] != '"')
                {
                    close += text[close] == '\\' ? 2 : 1;
                }

                close = Math.Min(close, text.Length - 1);
                sb.Append(text, i, close - i + 1);
                i = close + 1;
            }
            else if (c == '\'')
            {
                var inner = new StringBuilder();
                int j = i + 1;
                for (; j < text.Length && text[j] != '\''; j++)
                {
                    if (text[j] == '\\' && j + 1 < text.Length)
                    {
                        j++;
                        if (text[j] != '\'')
                        {
                            inner.Append('\\');
                        }

                        inner.Append(text[j]);
                    }
                    else
                    {
                        inner.Append(text[j] == '"' ? "\\\"" : text[j].ToString());
                    }
                }

                sb.Append('"').Append(inner).Append('"');
                i = j + 1;
            }
            else
            {
                sb.Append(c);
                i++;
            }
        }

        return sb.ToString();
    }

    private static string TouchActionText(TouchActionKinds k)
    {
        if (k == TouchActionKinds.Auto)
        {
            return "auto";
        }

        if (k == TouchActionKinds.Manipulation)
        {
            return "manipulation";
        }

        if (k == TouchActionKinds.None)
        {
            return "none";
        }

        // Serialization follows the grammar's order: the horizontal group, the vertical group, then pinch-zoom.
        string text = "";
        string h = (k & (TouchActionKinds.PanLeft | TouchActionKinds.PanRight)) switch
        {
            TouchActionKinds.PanLeft | TouchActionKinds.PanRight => "pan-x", TouchActionKinds.PanLeft => "pan-left", TouchActionKinds.PanRight => "pan-right", _ => "",
        };
        string vt = (k & (TouchActionKinds.PanUp | TouchActionKinds.PanDown)) switch
        {
            TouchActionKinds.PanUp | TouchActionKinds.PanDown => "pan-y", TouchActionKinds.PanUp => "pan-up", TouchActionKinds.PanDown => "pan-down", _ => "",
        };
        foreach (string part in new[] { h, vt, (k & TouchActionKinds.PinchZoom) != 0 ? "pinch-zoom" : "" })
        {
            if (part.Length > 0)
            {
                text = text.Length == 0 ? part : text + " " + part;
            }
        }

        return text;
    }

    private static string ScrollAlignWord(ScrollSnapAlignKind k) => k switch { ScrollSnapAlignKind.Start => "start", ScrollSnapAlignKind.End => "end", ScrollSnapAlignKind.Center => "center", _ => "none" };

    // The shortest serialization that parses back to the same value (CSS Values 4 §9.1): proximity is the default and is left out.
    private static string OverscrollText(OverscrollKind k) => k switch { OverscrollKind.Chain => "chain", OverscrollKind.Contain => "contain", OverscrollKind.None => "none", _ => "auto" };

    private static string ScrollSnapTypeText(in ComputedValues v)
    {
        string axis = v.ScrollSnapType switch { ScrollSnapAxis.X => "x", ScrollSnapAxis.Y => "y", ScrollSnapAxis.Block => "block", ScrollSnapAxis.Inline => "inline", ScrollSnapAxis.Both => "both", ScrollSnapAxis.Pair => "pair", _ => "none" };
        return v.ScrollSnapType != ScrollSnapAxis.None && v.ScrollSnapStrictness == ScrollSnapStrictness.Mandatory ? axis + " mandatory" : axis;
    }

    private static string CursorText(in ComputedValues v)
    {
        string keyword = CursorWords.Of(v.Cursor);
        if (v.CursorUrl is null)
        {
            return keyword;
        }

        // The engine keeps the first image only; the computed value lists every one that was written (UI 4 §6.1).
        if (CurrentSource is { } source && source.GetPropertyValue("cursor") is { Length: > 0 } written && written.Contains("url(", StringComparison.Ordinal))
        {
            return AbsoluteUrls(written);
        }

        string url = "url(\"" + AbsoluteUrl(v.CursorUrl) + "\")";
        return v.CursorHasHotspot ? url + " " + CssText.Number(v.CursorHotspotX) + " " + CssText.Number(v.CursorHotspotY) + ", " + keyword : url + ", " + keyword;
    }

    private static string ContainText(ContainParts f)
    {
        const ContainParts Strict = ContainParts.Size | ContainParts.Layout | ContainParts.Paint | ContainParts.Style;
        const ContainParts Content = ContainParts.Layout | ContainParts.Paint | ContainParts.Style;
        if (f == ContainParts.None)
        {
            return "none";
        }

        if (f == Strict)
        {
            return "strict";
        }

        if (f == Content)
        {
            return "content";
        }

        var parts = new List<string>(5);
        if ((f & ContainParts.Size) != 0) { parts.Add("size"); }
        if ((f & ContainParts.InlineSize) != 0) { parts.Add("inline-size"); }
        if ((f & ContainParts.Layout) != 0) { parts.Add("layout"); }
        if ((f & ContainParts.Style) != 0) { parts.Add("style"); }
        if ((f & ContainParts.Paint) != 0) { parts.Add("paint"); }
        return string.Join(' ', parts);
    }

    private static string BreakText(BreakKind k) => k switch
    {
        BreakKind.Avoid => "avoid", BreakKind.AvoidPage => "avoid-page", BreakKind.AvoidColumn => "avoid-column", BreakKind.AvoidRegion => "avoid-region",
        BreakKind.Page => "page", BreakKind.Left => "left", BreakKind.Right => "right", BreakKind.Recto => "recto", BreakKind.Verso => "verso",
        BreakKind.Column => "column", BreakKind.Region => "region", _ => "auto",
    };

    private static string AlignText(AlignKind k, AlignOverflowKind o)
    {
        string w = k switch
        {
            AlignKind.Auto => "auto", AlignKind.Normal => "normal", AlignKind.Stretch => "stretch", AlignKind.FlexStart => "flex-start",
            AlignKind.FlexEnd => "flex-end", AlignKind.Start => "start", AlignKind.End => "end", AlignKind.SelfStart => "self-start",
            AlignKind.SelfEnd => "self-end", AlignKind.Center => "center", AlignKind.Baseline => "baseline", AlignKind.LastBaseline => "last baseline",
            AlignKind.Left => "left", AlignKind.Right => "right", AlignKind.SpaceBetween => "space-between", AlignKind.SpaceAround => "space-around",
            _ => "space-evenly",
        };
        return o == AlignOverflowKind.Safe ? "safe " + w : o == AlignOverflowKind.Unsafe ? "unsafe " + w : w;
    }

    /// <summary>The serialization by property name; null for a property the engine does not compute.</summary>
    public static string? Get(string property, in ComputedValues v)
    {
        if (Properties.TryGet(property, out PropertyId id))
        {
            return Get(id, in v);
        }

        return property switch
        {
            "white-space" => WhiteSpaceText(in v),
            "background-position" => BackgroundPositionText(in v),
            _ => null,
        };
    }

    // CSS Text 4 §3: white-space is the shorthand of white-space-collapse and text-wrap-mode (text-wrap-style stays at its initial value here);
    // the keywords of the old property are written back, and a combination none of them names is written as the two longhands.
    private static string WhiteSpaceText(in ComputedValues v)
    {
        bool wrap = v.TextWrapMode == TextWrapModeKind.Wrap;
        switch (v.WhiteSpaceCollapse)
        {
            case WhiteSpaceCollapseKind.Collapse: return wrap ? "normal" : "nowrap";
            case WhiteSpaceCollapseKind.Preserve: return wrap ? "pre-wrap" : "pre";
            case WhiteSpaceCollapseKind.PreserveBreaks when wrap: return "pre-line";
            case WhiteSpaceCollapseKind.BreakSpaces when wrap: return "break-spaces";
        }

        return Collapses[(int)v.WhiteSpaceCollapse] + " " + (wrap ? "wrap" : "nowrap");
    }

    // CSS Backgrounds 3 §3.6: background-position is the shorthand of the two axes; each layer reads "x y".
    private static string BackgroundPositionText(in ComputedValues v)
    {
        var xs = v.Background.PositionsX;
        var ys = v.Background.PositionsY;
        int n = Math.Max(xs.Length, ys.Length);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < n; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append(AxisText(xs[i % xs.Length])).Append(' ').Append(AxisText(ys[i % ys.Length]));
        }

        return sb.ToString();
    }

    /// <summary>Lists the properties whose value differs from the initial value, as <c>name: value</c> separated by <c>; </c>.</summary>
    public static string NonInitial(in ComputedValues v)
    {
        ComputedValues initial = ComputedValues.Initial;
        var parts = new List<string>();
        for (int i = 0; i < Properties.Count; i++)
        {
            var id = (PropertyId)i;
            string now = Get(id, in v);
            if (now != Get(id, in initial))
            {
                parts.Add(Properties.NameOf(id) + ": " + now);
            }
        }

        return string.Join("; ", parts);
    }

    private static string RadiusText(CornerRadius r) =>
        r.Horizontal.Equals(r.Vertical) ? r.Horizontal.ToCss() : r.Horizontal.ToCss() + " " + r.Vertical.ToCss();

    private static string AspectRatioText(in ComputedValues v)
    {
        if (v.AspectRatioWidth <= 0 && v.AspectRatioHeight <= 0)
        {
            return "auto";
        }

        // CSS Sizing 4 §5.1: a ratio serializes as "<number> / <number>", the second number written even when it is 1.
        string ratio = CssText.Number(v.AspectRatioWidth) + " / " + CssText.Number(v.AspectRatioHeight);
        return v.AspectRatioAuto ? "auto " + ratio : ratio;
    }

    // CSS Color Adjust 1 §2.1: the computed value lists the known schemes in the order light, dark, with `only` last (Chrome writes `light only`).
    private static string QuoteCssString(string s) => "\"" + s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";

    private static string ColorSchemeText(ColorSchemes s)
    {
        bool light = (s & ColorSchemes.Light) != 0, dark = (s & ColorSchemes.Dark) != 0, only = (s & ColorSchemes.Only) != 0;
        if (!light && !dark)
        {
            return only ? "light only" : "normal";
        }

        string list = light && dark ? "light dark" : light ? "light" : "dark";
        return only ? list + " only" : list;
    }
}
