using System.Text;
using OneRender.Painting;

namespace OneRender.Style;

internal static partial class ComputedValueText
{
    private static readonly string[] WritingModeNames = ["horizontal-tb", "vertical-rl", "vertical-lr", "sideways-rl", "sideways-lr"];
    private static readonly string[] TextOrientationNames = ["mixed", "upright", "sideways"];
    private static readonly string[] TextCombineNames = ["none", "all", "digits 2", "digits 3", "digits 4"];

    private static readonly string[] BlendNames =
    [
        "normal", "multiply", "screen", "overlay", "darken", "lighten", "color-dodge", "color-burn", "hard-light", "soft-light",
        "difference", "exclusion", "hue", "saturation", "color", "luminosity", "plus-lighter",
    ];

    private static readonly string[] TransformBoxNames = ["content-box", "border-box", "fill-box", "stroke-box", "view-box"];

    private static string ContainIntrinsicText(double size, bool auto) =>
        (auto ? "auto " : string.Empty) + (double.IsNaN(size) ? "none" : CssText.Px(size));

    private static string? EffectsText(PropertyId id, in ComputedValues v)
    {
        switch (id)
        {
            case PropertyId.Transform: return TransformText(v.Transform, 0, 0);
            case PropertyId.Translate: return TranslateText(v.Translate);
            case PropertyId.Rotate: return RotateText(v.Rotate);
            case PropertyId.Scale: return ScaleText(v.Scale);
            case PropertyId.TransformOrigin: return PositionText(v.TransformOrigin) + (v.TransformOriginZ != 0 ? " " + CssText.Px(v.TransformOriginZ) : string.Empty);
            case PropertyId.TransformBox: return TransformBoxNames[(int)v.TransformBox];
            case PropertyId.Perspective: return v.Perspective > 0 ? CssText.Px(v.Perspective) : "none";
            case PropertyId.PerspectiveOrigin: return PositionText(v.PerspectiveOrigin);
            case PropertyId.TransformStyle: return v.TransformStyle == TransformStyleKind.Flat ? "flat" : "preserve-3d";
            case PropertyId.BackfaceVisibility: return v.BackfaceHidden ? "hidden" : "visible";
            case PropertyId.Filter: return FilterText(v.Filter, in v);
            case PropertyId.BackdropFilter: return FilterText(v.BackdropFilter, in v);
            case PropertyId.ClipPath: return ClipPathText(v.ClipPath);
            case PropertyId.Clip: return v.ClipRect?.Text ?? "auto";
            case PropertyId.MaskImage: return JoinLayers(v.Mask.Images, v.Mask.Images.Length, ImageText, id, in v);
            case PropertyId.MaskMode: return JoinLayers(v.Mask.Modes, v.Mask.Images.Length, m => m == MaskModeKind.Alpha ? "alpha" : m == MaskModeKind.Luminance ? "luminance" : "match-source", id, in v);
            case PropertyId.MaskRepeat: return JoinLayers(v.Mask.Repeats, v.Mask.Images.Length, RepeatText, id, in v);
            case PropertyId.MaskPosition:
                {
                    var sb = new StringBuilder();
                    // The computed value keeps the whole list, however many layers there are (CSS Masking 1 §6.5).
                    int entries = Math.Max(v.Mask.PositionsX.Length, v.Mask.PositionsY.Length);
                    for (int i = 0; i < entries; i++)
                    {
                        sb.Append(i > 0 ? ", " : string.Empty).Append(AxisText(v.Mask.PositionsX[i % v.Mask.PositionsX.Length])).Append(' ').Append(AxisText(v.Mask.PositionsY[i % v.Mask.PositionsY.Length]));
                    }

                    return sb.ToString();
                }

            case PropertyId.MaskSize: return JoinLayers(v.Mask.Sizes, v.Mask.Images.Length, SizeText, id, in v);
            case PropertyId.MaskOrigin: return JoinLayers(v.Mask.Origins, v.Mask.Images.Length, b => BoxNames[(int)b], id, in v);
            case PropertyId.MaskClip: return JoinLayers(v.Mask.Clips, v.Mask.Images.Length, b => BoxNames[(int)b], id, in v);
            case PropertyId.MaskComposite: return JoinLayers(v.Mask.Composites, v.Mask.Images.Length, c => c.ToString().ToLowerInvariant(), id, in v);
            case PropertyId.MixBlendMode: return BlendNames[(int)v.MixBlendMode];
            case PropertyId.Isolation: return v.Isolate ? "isolate" : "auto";
            case PropertyId.WillChange: return v.WillChange ?? "auto";
            case PropertyId.ObjectViewBox: return v.ObjectViewBox.ToCss();
            case PropertyId.ContainIntrinsicWidth: return ContainIntrinsicText(v.ContainIntrinsicWidth, (v.RemembersSize & 1) != 0);
            case PropertyId.ContainIntrinsicHeight: return ContainIntrinsicText(v.ContainIntrinsicHeight, (v.RemembersSize & 2) != 0);
            case PropertyId.ImageOrientation: return v.ImageOrientationNone ? "none" : "from-image";
            case PropertyId.FontVariationSettings: return v.FontVariationSettings is null ? "normal" : v.FontVariationSettings.ToString();
            case PropertyId.WritingMode: return WritingModeNames[(int)v.WritingMode];
            case PropertyId.TextOrientation: return TextOrientationNames[(int)v.TextOrientation];
            case PropertyId.TextCombineUpright: return TextCombineNames[(int)v.TextCombineUpright];
            case PropertyId.FontOpticalSizing: return v.FontOpticalSizingNone ? "none" : "auto";
            case PropertyId.OffsetPath: return OffsetPathText(v.OffsetPath);
            case PropertyId.OffsetDistance: return v.OffsetDistance.ToCss();
            case PropertyId.OffsetPosition: return v.OffsetPosition.Kind switch { OffsetPositionKind.Normal => "normal", OffsetPositionKind.Auto => "auto", _ => PositionText(v.OffsetPosition.Position) };
            case PropertyId.OffsetAnchor: return v.OffsetAnchor.IsAuto ? "auto" : PositionText(v.OffsetAnchor.Position);
            case PropertyId.OffsetRotate: return v.OffsetRotate.Auto ? (v.OffsetRotate.Degrees == 0 ? "auto" : "auto " + CssText.Number(v.OffsetRotate.Degrees) + "deg") : CssText.Number(v.OffsetRotate.Degrees) + "deg";
            case PropertyId.BackgroundBlendMode: return JoinLayers(v.BackgroundBlendModes, v.Background.Images.Length, b => BlendNames[(int)b], id, in v);
            default: return AnchorText(id, in v) ?? TextExt.Text(id, in v);
        }
    }
}
