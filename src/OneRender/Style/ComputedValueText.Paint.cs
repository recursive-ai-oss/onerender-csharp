using System.Text;

namespace OneRender.Style;

// Serialization of the paint properties, as getComputedStyle gives them.
internal static partial class ComputedValueText
{
    private static readonly string[] RepeatNames = ["repeat", "no-repeat", "space", "round"];
    private static readonly string[] BoxNames = ["border-box", "padding-box", "content-box", "text", "border-area", "margin-box", "no-clip", "border-area text"];
    private static readonly string[] AttachmentNames = ["scroll", "fixed", "local"];
    private static readonly string[] DecorationStyleNames = ["solid", "double", "dotted", "dashed", "wavy"];
    private static readonly string[] ObjectFitNames = ["fill", "contain", "cover", "none", "scale-down"];
    private static readonly string[] BorderRepeatNames = ["stretch", "repeat", "round", "space"];

    private static string? PaintText(PropertyId id, in ComputedValues v)
    {
        switch (id)
        {
            case PropertyId.BackgroundImage: return JoinEach(v.Background.Images, ImageText);
            case PropertyId.BackgroundRepeat: return JoinLayers(v.Background.Repeats, v.Background.Images.Length, RepeatText, id, in v);
            case PropertyId.BackgroundPositionX: return JoinLayers(v.Background.PositionsX, v.Background.Images.Length, AxisText, id, in v);
            case PropertyId.BackgroundPositionY: return JoinLayers(v.Background.PositionsY, v.Background.Images.Length, AxisText, id, in v);
            case PropertyId.BackgroundSize: return JoinLayers(v.Background.Sizes, v.Background.Images.Length, SizeText, id, in v);
            case PropertyId.BackgroundOrigin: return JoinLayers(v.Background.Origins, v.Background.Images.Length, b => BoxNames[(int)b], id, in v);
            case PropertyId.BackgroundClip: return JoinLayers(v.Background.Clips, v.Background.Images.Length, b => BoxNames[(int)b], id, in v);
            case PropertyId.BackgroundAttachment: return JoinLayers(v.Background.Attachments, v.Background.Images.Length, a => AttachmentNames[(int)a], id, in v);
            case PropertyId.BorderImageSource: return ImageText(v.BorderImage.Source);
            case PropertyId.BorderImageSlice: return Sides(v.BorderImage.Slice) + (v.BorderImage.Fill ? " fill" : string.Empty);
            case PropertyId.BorderImageWidth: return Sides(v.BorderImage.Width);
            case PropertyId.BorderImageOutset: return Sides(v.BorderImage.Outset);
            case PropertyId.BorderImageRepeat: return v.BorderImage.RepeatX == v.BorderImage.RepeatY ? BorderRepeatNames[(int)v.BorderImage.RepeatX] : BorderRepeatNames[(int)v.BorderImage.RepeatX] + " " + BorderRepeatNames[(int)v.BorderImage.RepeatY];
            case PropertyId.BoxShadow: return ShadowsText(v.BoxShadow, true, v.Color);
            case PropertyId.TextShadow: return ShadowsText(v.TextShadow, false, v.Color);
            case PropertyId.OutlineWidth: return CssText.Px(v.OutlineWidth);
            case PropertyId.OutlineStyle: return v.OutlineAuto ? "auto" : BorderStyles[(int)v.OutlineStyle];
            case PropertyId.OutlineColor: return v.OutlineColor.ToCss();
            case PropertyId.OutlineOffset: return v.OutlineOffsetInset ? "inset" : CssText.Px(v.OutlineOffset);
            case PropertyId.TextDecorationLine: return LineText(v.TextDecorationLine);
            case PropertyId.TextDecorationStyle: return DecorationStyleNames[(int)v.TextDecorationStyle];
            case PropertyId.TextDecorationColor: return v.TextDecorationColor.ToCss();
            case PropertyId.TextDecorationThickness: return v.TextDecorationThickness.Kind == LengthKind.Normal ? "from-font" : v.TextDecorationThickness.ToCss();
            case PropertyId.TextUnderlineOffset: return v.TextUnderlineOffset.ToCss();
            case PropertyId.TextUnderlinePosition: return (v.TextUnderlinePosition & (TextUnderlinePositionKind.FromFont | TextUnderlinePositionKind.Under)) switch { TextUnderlinePositionKind.FromFont => "from-font", TextUnderlinePositionKind.Under => "under", _ => "auto" };
            case PropertyId.ObjectFit: return ObjectFitNames[(int)v.ObjectFit];
            case PropertyId.ObjectPosition: return PositionText(v.ObjectPosition);
            case PropertyId.ImageRendering: return v.ImageRendering switch { ImageRenderingKind.CrispEdges => "crisp-edges", ImageRenderingKind.Pixelated => "pixelated", _ => "auto" };
            case PropertyId.ListStyleImage: return ImageText(v.ListStyleImage);
            default: return EffectsText(id, in v);
        }
    }

    private static string JoinEach<T>(T[] items, Func<T, string> f)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < items.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append(f(items[i]));
        }

        return sb.ToString();
    }

    // CSS Backgrounds 3 §2.1: a shorthand gives every longhand one value per layer, so the lists it leaves short repeat to the layer count;
    // a longhand written on its own keeps the list it was given, whatever the number of images (the layer count of a property is not
    // influenced by background-image in the computed value).
    private static string JoinLayers<T>(T[] items, int layers, Func<T, string> f, PropertyId id, in ComputedValues v)
    {
        string name = Properties.NameOf(id);
        string imageName = name.StartsWith("mask", StringComparison.Ordinal) ? "mask-image" : "background-image";
        bool own = CurrentSource?.GetSource(name) is { } declared && declared.Declaration.NameEqualsIgnoreCase(name);
        bool cycle = !own && CurrentSource?.GetSource(imageName) is { } images && !images.Declaration.NameEqualsIgnoreCase(imageName);
        if (items.Length == 0 || layers < 1 || !cycle)
        {
            return JoinEach(items, f);
        }

        var sb = new StringBuilder();
        for (int i = 0; i < layers; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append(f(items[i % items.Length]));
        }

        return sb.ToString();
    }

    private static string RepeatText((BackgroundRepeatKind X, BackgroundRepeatKind Y) r) =>
        r.X == r.Y ? RepeatNames[(int)r.X] : r is (BackgroundRepeatKind.Repeat, BackgroundRepeatKind.NoRepeat) ? "repeat-x" : r is (BackgroundRepeatKind.NoRepeat, BackgroundRepeatKind.Repeat) ? "repeat-y" : RepeatNames[(int)r.X] + " " + RepeatNames[(int)r.Y];

    private static string SizeText(BackgroundSizeSpec s) =>
        s.Kind == BackgroundSizeKind.Cover ? "cover" : s.Kind == BackgroundSizeKind.Contain ? "contain" : s.Width.IsAuto && s.Height.IsAuto ? "auto" : s.Width.ToCss() + " " + s.Height.ToCss();

    private static string Sides(Length[] four)
    {
        // The shortest form that gives the same four sides (CSSOM, serializing a CSS value).
        string t = four[0].ToCss(), r = four[1].ToCss(), b = four[2].ToCss(), l = four[3].ToCss();
        if (l != r)
        {
            return t + " " + r + " " + b + " " + l;
        }

        if (b != t)
        {
            return t + " " + r + " " + b;
        }

        return r != t ? t + " " + r : t;
    }

    private static string AxisText(PositionAxis a)
    {
        if (!a.FromEnd)
        {
            return a.Offset.ToCss();
        }

        return a.Offset.Kind == LengthKind.Percent ? CssText.Number(100 - a.Offset.Value) + "%" : "calc(100% - " + a.Offset.ToCss() + ")";
    }

    private static string PositionText(PositionSpec p) => AxisText(p.X) + " " + AxisText(p.Y);

    private static string LineText(TextDecorationLines l)
    {
        if (l == TextDecorationLines.None)
        {
            return "none";
        }

        var parts = new List<string>(3);
        if ((l & TextDecorationLines.Underline) != 0)
        {
            parts.Add("underline");
        }

        if ((l & TextDecorationLines.Overline) != 0)
        {
            parts.Add("overline");
        }

        if ((l & TextDecorationLines.LineThrough) != 0)
        {
            parts.Add("line-through");
        }

        return string.Join(' ', parts);
    }

    internal static string ImageText(ImageSpec i) => i.Set is { } set ? SetText(set) : i.Kind switch
    {
        ImageSourceKind.Url => "url(\"" + AbsoluteUrl(i.Request?.Written ?? i.Url!).Replace("\"", "%22", StringComparison.Ordinal) + "\"" + i.Request?.Modifiers.CssText() + ")",
        ImageSourceKind.Gradient => GradientText(i.Gradient!),
        ImageSourceKind.Filter => "filter(" + ImageText(i.FilterInner!) + ", " + CssText.UnscaleText(i.FilterOps!.Text) + ")",
        ImageSourceKind.CrossFade => CrossFadeText(i.FadeItems!),
        ImageSourceKind.Paint => i.Painted!.Arguments.Length == 0 ? "paint(" + RecursiveAI.OneHtml.Css.CssSerializer.SerializeIdentifier(i.Painted.Name) + ")" : "paint(" + RecursiveAI.OneHtml.Css.CssSerializer.SerializeIdentifier(i.Painted.Name) + ", " + string.Join(", ", i.Painted.Arguments) + ")",
        _ => "none",
    };

    // CSS Images 4 §2.6: every argument with its computed percentage.
    private static string CrossFadeText(CrossFadeItem[] items)
    {
        var sb = new StringBuilder("cross-fade(");
        for (int k = 0; k < items.Length; k++)
        {
            if (k > 0)
            {
                sb.Append(", ");
            }

            sb.Append(CssText.Number(items[k].Percent)).Append("% ").Append(items[k].Image is { } img ? ImageText(img) : items[k].Color.ToCss());
        }

        return sb.Append(')').ToString();
    }

    // CSS Images 4 §2.4: each candidate with its resolution in dppx (a candidate written without one is 1dppx).
    private static string SetText(ImageSetItem[] set)
    {
        var sb = new StringBuilder("image-set(");
        for (int i = 0; i < set.Length; i++)
        {
            sb.Append(i > 0 ? ", " : string.Empty).Append(ImageText(set[i].Image)).Append(' ').Append(CssText.Number(set[i].Resolution)).Append("dppx");
            if (set[i].Type is { } type)
            {
                sb.Append(" type(\"").Append(type).Append("\")");
            }
        }

        return sb.Append(')').ToString();
    }

    private static string GradientText(GradientSpec g)
    {
        var sb = new StringBuilder();
        sb.Append(g.Repeating ? "repeating-" : string.Empty);
        sb.Append(g.Kind switch { GradientKind.Linear => "linear-gradient(", GradientKind.Radial => "radial-gradient(", _ => "conic-gradient(" });
        bool first = true;
        if (g.Header is not null)
        {
            sb.Append(g.Header);
            first = false;
        }

        foreach (GradientStopSpec s in g.Stops)
        {
            if (!first)
            {
                sb.Append(", ");
            }

            first = false;
            if (!s.IsHint)
            {
                sb.Append(s.Color.ToCss());
                if (!s.Position.IsAuto)
                {
                    sb.Append(' ');
                }
            }

            if (!s.Position.IsAuto)
            {
                sb.Append(s.Position.Kind == LengthKind.Number ? CssText.Number(s.Position.Value * 180 / Math.PI) + "deg" : s.Position.ToCss());
            }
        }

        return sb.Append(')').ToString();
    }

    // CSS Color 4 §4.5: a shadow without a color takes currentcolor, which resolves to the element's color in the resolved value.
    private static string ShadowsText(ShadowList list, bool box, ColorValue current)
    {
        if (list.Count == 0)
        {
            return "none";
        }

        return JoinEach(list.Items, s =>
            s.Color.Resolve(current).ToCss() + " " + CssText.Px(s.OffsetX) + " " + CssText.Px(s.OffsetY) + " " + CssText.Px(s.Blur)
            + (box ? " " + CssText.Px(s.Spread) : string.Empty) + (s.Inset ? " inset" : string.Empty));
    }
}
