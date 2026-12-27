using System.Globalization;
using System.Text;
using OneRender.Painting;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

// CSS mask layers on an element inside an inline svg (Masking 1 §6). The svg renderer reads only <mask> elements, so the layers are
// written as one: each image or gradient is placed as a background layer would be, against the element's reference boxes, and the
// compositing operators are expressed with nested masks.
public sealed partial class HtmlFrontEnd
{
    private readonly record struct SvgBoxes(RectF Fill, RectF Stroke, RectF View);

    private Func<Node, ComputedStyle, int, (string Defs, string Url)?> SvgCssMaskOf(StyleSource styles, StyleId rootStyle) =>
        (element, cascaded, serial) => SvgCssMask(element, cascaded, serial, styles, rootStyle);

    private (string Defs, string Url)? SvgCssMask(Node element, ComputedStyle cascaded, int serial, StyleSource styles, StyleId rootStyle)
    {
        if (element.LocalName is not ("rect" or "circle" or "ellipse" or "line" or "polyline" or "polygon" or "path" or "g" or "image"))
        {
            return null;
        }

        ComputedValues v = _tree.Styles[Resolve(cascaded, rootStyle, !rootStyle.IsNone, false)];
        MaskSpec mask = v.Mask;
        if (!mask.HasImages || !TrySvgBoxes(element, cascaded, out SvgBoxes boxes))
        {
            return null;
        }

        string prefix = string.Create(CultureInfo.InvariantCulture, $"or-css-mask-{serial}");
        int layers = Math.Min(mask.Images.Length, MaskSpec.MaxLayers);
        string[]? origins = BoxWords(cascaded, "mask-origin"), clips = BoxWords(cascaded, "mask-clip");

        // A lone <mask> element reference with nothing overridden is the element's mask as it stands.
        if (layers == 1 && mask.Modes[0] == MaskModeKind.MatchSource && MaskElementOf(element, mask.Images[0]) is { } only)
        {
            return (string.Empty, "url(#" + only.Id + ")");
        }

        // A single layer whose image cannot be had is ignored, leaving the element as it is; among several, such a layer is transparent
        // black (WPT css-masking, and what browsers do).
        if (layers == 1 && mask.Images[0] is { Kind: ImageSourceKind.Url } lone && MaskElementOf(element, lone) is null && !HasSvgMaskImage(lone))
        {
            return null;
        }

        // The painting areas of the layers together are the region of the mask.
        var areas = new (RectF Origin, RectF Clip)[layers];
        RectF region = boxes.Fill;
        for (int i = 0; i < layers; i++)
        {
            RectF origin = SvgBoxOf(mask.Origins[i % mask.Origins.Length], origins, i, boxes);
            RectF clip = SvgBoxOf(mask.Clips[i % mask.Clips.Length], clips, i, boxes);
            areas[i] = (origin, clip);
            region = Union(region, clip);
        }

        var defs = new StringBuilder("<defs>");
        string regionAttributes = " x=\"" + N(region.X) + "\" y=\"" + N(region.Y) + "\" width=\"" + N(region.Width) + "\" height=\"" + N(region.Height) + "\"";
        string composite = string.Empty;
        bool any = false;
        for (int i = layers - 1; i >= 0; i--)
        {
            ImageSpec image = mask.Images[i];
            if (image.Kind == ImageSourceKind.None)
            {
                continue;
            }

            string id = string.Create(CultureInfo.InvariantCulture, $"{prefix}-{i}");
            MaskModeKind mode = mask.Modes[i % mask.Modes.Length];
            string? layer;
            if (MaskElementOf(element, image) is { } referenced)
            {
                layer = MaskReferenceLayer(referenced, mode, id, boxes.Fill, styles, v, defs);
            }
            else
            {
                (RectF origin, RectF clip) = areas[i];
                layer = SvgMaskImageLayer(image, mask, i, origin, clip, id, v, defs);
                if (layer is null)
                {
                    return null;
                }

                if (mode == MaskModeKind.Luminance && layer.Length > 0)
                {
                    AppendMask(defs, id + "-lum", regionAttributes, "luminance", layer);
                    layer = "<rect" + regionAttributes + " fill=\"white\" mask=\"url(#" + id + "-lum)\"/>";
                }
            }

            // Masking 1 §6.7: each layer is composited with the layers below it; the bottom one has nothing to composite with.
            MaskCompositeKind op = any ? mask.Composites[i % mask.Composites.Length] : MaskCompositeKind.Add;
            any = true;
            switch (op)
            {
                case MaskCompositeKind.Intersect:
                    AppendMask(defs, id + "-in", regionAttributes, "alpha", layer);
                    composite = "<g mask=\"url(#" + id + "-in)\">" + composite + "</g>";
                    break;
                case MaskCompositeKind.Subtract:
                case MaskCompositeKind.Exclude:
                    defs.Append("<g id=\"").Append(id).Append("-below\">").Append(composite).Append("</g><g id=\"").Append(id).Append("-source\">").Append(layer).Append("</g>");
                    composite = Outside(id, "below", "source", regionAttributes, defs)
                        + (op == MaskCompositeKind.Exclude ? Outside(id, "source", "below", regionAttributes, defs) : string.Empty);
                    break;
                default:
                    composite += layer;
                    break;
            }

            if (defs.Length + composite.Length > SvgSerializer.MaxChars)
            {
                _tree.Diagnostics.Add(DiagnosticKind.LimitExceeded, "mask-image: the mask of an svg element is too large; it is not applied");
                return null;
            }
        }

        AppendMask(defs, prefix, regionAttributes, "alpha", composite);
        defs.Append("</defs>");
        return (defs.ToString(), "url(#" + prefix + ")");
    }

    private bool HasSvgMaskImage(ImageSpec image)
    {
        if (image.Url is not { Length: > 0 } url || url[0] == '#')
        {
            return false;
        }

        NoteStyleImage(url);
        return (Images is not null && Images.TryGetImage(url, out _))
            || (_tree.Resolver is not null && _tree.Resolver.TryGetNaturalSize(ReplacedKind.Image, url, out _, out _));
    }

    private static void AppendMask(StringBuilder defs, string id, string region, string type, string content) =>
        defs.Append("<mask id=\"").Append(id).Append("\" maskUnits=\"userSpaceOnUse\"").Append(region).Append(" style=\"mask-type:").Append(type).Append("\">")
            .Append(content).Append("</mask>");

    // The part of the group "shown" that the group "hidden" does not cover: a luminance mask that is white but for a black copy of it.
    private static string Outside(string id, string hidden, string shown, string region, StringBuilder defs)
    {
        string name = id + "-not-" + hidden;
        defs.Append("<filter id=\"").Append(name).Append("-black\" filterUnits=\"userSpaceOnUse\"").Append(region)
            .Append("><feColorMatrix type=\"matrix\" values=\"0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 0 1 0\"/></filter>");
        AppendMask(defs, name, region, "luminance", "<rect" + region + " fill=\"white\"/><g filter=\"url(#" + name + "-black)\"><use href=\"#" + id + "-" + hidden + "\"/></g>");
        return "<g mask=\"url(#" + name + ")\"><use href=\"#" + id + "-" + shown + "\"/></g>";
    }

    // The <mask> element of an inline svg that a url(#id) layer names.
    private static (Node Node, string Id)? MaskElementOf(Node element, ImageSpec image)
    {
        if (image.Kind != ImageSourceKind.Url || image.Url is not ['#', ..] url)
        {
            return null;
        }

        string id = url[1..];
        Node scope = element.ContainingShadowRoot;
        Node target = scope.IsNull ? element.Document!.GetElementById(id) : scope.GetElementById(id);
        return !target.IsNull && target.LocalName == "mask" && target.Namespace == ElementNamespace.Svg ? (target, id) : null;
    }

    private static string MaskReferenceLayer((Node Node, string Id) referenced, MaskModeKind mode, string id, RectF fill, StyleSource styles, in ComputedValues v, StringBuilder defs)
    {
        string target = referenced.Id;

        // Masking 1 §6.2: mask-mode other than match-source overrides the mask-type of the element referred to, so a copy carries it.
        if (mode != MaskModeKind.MatchSource
            && SvgSerializer.Serialize(referenced.Node, new StringBuilder(), styles, v.Color, v.DarkScheme, referenced: true, idOverride: id + "-ref") is { } copy)
        {
            target = id + "-ref";
            defs.Append(Painter.WithStyle(copy, mode == MaskModeKind.Alpha ? "mask-type:alpha" : "mask-type:luminance"));
        }

        // The rect has the element's own bounds, which objectBoundingBox units of the mask are relative to.
        return "<rect x=\"" + N(fill.X) + "\" y=\"" + N(fill.Y) + "\" width=\"" + N(fill.Width) + "\" height=\"" + N(fill.Height)
            + "\" fill=\"white\" mask=\"url(#" + SvgText(target) + ")\"/>";
    }

    // One image or gradient layer as SVG content; empty when it paints nothing, null when it is of a kind this cannot write.
    private string? SvgMaskImageLayer(ImageSpec image, MaskSpec mask, int i, RectF origin, RectF clip, string id, in ComputedValues v, StringBuilder defs)
    {
        double naturalWidth = 0, naturalHeight = 0;
        string? address = null;
        if (image.Kind == ImageSourceKind.Url && image.Url is { Length: > 0 } url)
        {
            address = url;
            NoteStyleImage(url);
            if (Images is not null && Images.TryGetImage(url, out ImageInfo info))
            {
                (naturalWidth, naturalHeight) = (info.Width, info.Height);
            }
            else if (_tree.Resolver is not null && _tree.Resolver.TryGetNaturalSize(ReplacedKind.Image, url, out double width, out double height))
            {
                (naturalWidth, naturalHeight) = (width, height);
            }

            naturalWidth /= image.Resolution;
            naturalHeight /= image.Resolution;
        }
        else if (image.Gradient is not { Kind: GradientKind.Linear })
        {
            _tree.Diagnostics.Add(DiagnosticKind.Unsupported, "mask-image: only url() and linear gradients mask an element inside an svg");
            return null;
        }

        (BackgroundRepeatKind rx, BackgroundRepeatKind ry) = mask.Repeats[i % mask.Repeats.Length];
        // The computed lengths are zoomed (CSS Viewport 1 section 4), and these are written in user units, which the zoom scales again.
        double unzoom = 1 / v.Zoom;
        BackgroundSizeSpec size = mask.Sizes[i % mask.Sizes.Length].Scaled(unzoom);
        Painter.ComputeTileSize(size, address is not null, naturalWidth, naturalHeight, origin.Width, origin.Height, rx, ry, out double w, out double h);
        if (!(w > 0.01) || !(h > 0.01) || !(clip.Width > 0) || !(clip.Height > 0))
        {
            return string.Empty;
        }

        double x = origin.X + mask.PositionsX[i % mask.PositionsX.Length].Scaled(unzoom).Resolve(origin.Width - w);
        double y = origin.Y + mask.PositionsY[i % mask.PositionsY.Length].Scaled(unzoom).Resolve(origin.Height - h);
        bool repeatX = SvgTiles(rx, origin.X, origin.Width, w, ref x, out double periodX);
        bool repeatY = SvgTiles(ry, origin.Y, origin.Height, h, ref y, out double periodY);

        string tile;
        if (address is not null)
        {
            tile = "<image href=\"" + SvgText(address) + "\" width=\"" + N(w) + "\" height=\"" + N(h) + "\" preserveAspectRatio=\"none\"/>";
        }
        else
        {
            AppendGradient(defs, id + "-gradient", image.Gradient!.Scaled(unzoom), w, h, v.Color);
            tile = "<rect width=\"" + N(w) + "\" height=\"" + N(h) + "\" fill=\"url(#" + id + "-gradient)\"/>";
        }

        // What is painted: the clip area, narrowed to the one tile along an axis that does not repeat.
        double left = repeatX ? clip.X : Math.Max(clip.X, x), right = repeatX ? clip.X + clip.Width : Math.Min(clip.X + clip.Width, x + w);
        double top = repeatY ? clip.Y : Math.Max(clip.Y, y), bottom = repeatY ? clip.Y + clip.Height : Math.Min(clip.Y + clip.Height, y + h);
        if (!(right > left) || !(bottom > top))
        {
            return string.Empty;
        }

        string area = " x=\"" + N(left) + "\" y=\"" + N(top) + "\" width=\"" + N(right - left) + "\" height=\"" + N(bottom - top) + "\"";
        if (!repeatX && !repeatY)
        {
            string placed = "<g transform=\"translate(" + N(x) + " " + N(y) + ")\">" + tile + "</g>";
            if (x >= left && y >= top && x + w <= right && y + h <= bottom)
            {
                return placed;
            }

            defs.Append("<clipPath id=\"").Append(id).Append("-clip\"><rect").Append(area).Append("/></clipPath>");
            return "<g clip-path=\"url(#" + id + "-clip)\">" + placed + "</g>";
        }

        defs.Append("<pattern id=\"").Append(id).Append("-tile\" patternUnits=\"userSpaceOnUse\" x=\"").Append(N(x)).Append("\" y=\"").Append(N(y))
            .Append("\" width=\"").Append(N(periodX)).Append("\" height=\"").Append(N(periodY)).Append("\">").Append(tile).Append("</pattern>");
        return "<rect" + area + " fill=\"url(#" + id + "-tile)\"/>";
    }

    // CSS Backgrounds 3 §3.4: whether an axis repeats, and the distance from one tile to the next. With space, whole tiles are spread
    // from edge to edge of the positioning area when two or more fit.
    private static bool SvgTiles(BackgroundRepeatKind repeat, double start, double extent, double size, ref double position, out double period)
    {
        period = size;
        if (repeat != BackgroundRepeatKind.Space)
        {
            return repeat != BackgroundRepeatKind.NoRepeat;
        }

        double count = Math.Floor(extent / size);
        if (count < 2)
        {
            return false;
        }

        position = start;
        period = size + ((extent - (count * size)) / (count - 1));
        return true;
    }

    // CSS Images 3 §3.1 and §3.4: the gradient line through the centre of the tile, and the stops placed along it.
    private static void AppendGradient(StringBuilder defs, string id, GradientSpec gradient, double w, double h, ColorValue current)
    {
        double dx, dy;
        if (gradient.CornerKeyword)
        {
            double norm = Math.Sqrt((w * w) + (h * h));
            (dx, dy) = (gradient.CornerX * h / norm, gradient.CornerY * w / norm);
        }
        else
        {
            (dx, dy) = (Math.Sin(gradient.Angle), -Math.Cos(gradient.Angle));
        }

        double length = Math.Abs(w * dx) + Math.Abs(h * dy);
        var colors = new List<ColorValue>(gradient.Stops.Length);
        var at = new List<double>(gradient.Stops.Length);
        foreach (GradientStopSpec stop in gradient.Stops)
        {
            if (!stop.IsHint)
            {
                colors.Add(stop.Color.IsCurrentColor ? current : stop.Color);
                at.Add(stop.Position.ResolveOr(length, double.NaN));
            }
        }

        if (at.Count == 0)
        {
            return;
        }

        if (double.IsNaN(at[0]))
        {
            at[0] = 0;
        }

        if (double.IsNaN(at[^1]))
        {
            at[^1] = length;
        }

        double floor = at[0];
        for (int k = 1; k < at.Count; k++)
        {
            if (!double.IsNaN(at[k]))
            {
                at[k] = floor = Math.Max(floor, at[k]);
                continue;
            }

            int next = k + 1;
            while (double.IsNaN(at[next]))
            {
                next++;
            }

            double step = (Math.Max(floor, at[next]) - floor) / (next - k + 1);
            for (; k < next; k++)
            {
                at[k] = floor += step;
            }

            k--;
        }

        double first = at[0], span = Math.Max(at[^1] - first, 0.001);
        double x0 = (w / 2) + (dx * (first - (length / 2))), y0 = (h / 2) + (dy * (first - (length / 2)));
        defs.Append("<linearGradient id=\"").Append(id).Append("\" gradientUnits=\"userSpaceOnUse\" x1=\"").Append(N(x0)).Append("\" y1=\"").Append(N(y0))
            .Append("\" x2=\"").Append(N(x0 + (dx * span))).Append("\" y2=\"").Append(N(y0 + (dy * span))).Append('"');
        if (gradient.Repeating)
        {
            defs.Append(" spreadMethod=\"repeat\"");
        }

        defs.Append('>');
        for (int k = 0; k < at.Count; k++)
        {
            defs.Append("<stop offset=\"").Append(N((at[k] - first) / span)).Append("\" stop-color=\"").Append(SvgSerializer.Rgb(colors[k]))
                .Append("\" stop-opacity=\"").Append(N(colors[k].A)).Append("\"/>");
        }

        defs.Append("</linearGradient>");
    }

    // Masking 1 §6.4 and §6.5: without a CSS layout box, content-box and padding-box mean fill-box and border-box (the initial value)
    // means stroke-box. view-box computes to another keyword for boxes, so the declared words are read for it.
    private static RectF SvgBoxOf(BackgroundBoxKind computed, string[]? words, int layer, in SvgBoxes boxes)
    {
        if (words is not null && words[layer % words.Length] == "view-box")
        {
            return boxes.View;
        }

        return computed switch
        {
            BackgroundBoxKind.ContentBox or BackgroundBoxKind.PaddingBox => boxes.Fill,
            BackgroundBoxKind.NoClip => Union(boxes.View, boxes.Stroke),
            _ => boxes.Stroke,
        };
    }

    private static string[]? BoxWords(ComputedStyle style, string property)
    {
        if (!style.IsDeclared(property) || style.GetValue(property) is not { IsInitial: false } value)
        {
            return null;
        }

        string[] words = value.Text.Split(',');
        for (int i = 0; i < words.Length; i++)
        {
            words[i] = words[i].Trim();
        }

        return words;
    }

    // The fill, stroke and view boxes of the element (SVG 2 §8.11), in its own user units; CSS geometry properties beat attributes.
    private static bool TrySvgBoxes(Node e, ComputedStyle cascaded, out SvgBoxes boxes)
    {
        double x, y, w, h;
        double Geometry(string name)
        {
            if (cascaded.IsDeclared(name) && cascaded.GetValue(name) is { IsInitial: false } declared)
            {
                return SvgShapeClips.Number(declared.Text, 0);
            }

            return SvgShapeClips.Number(e.GetAttribute(name), 0);
        }

        if (e.LocalName is "rect" or "image")
        {
            (x, y, w, h) = (Geometry("x"), Geometry("y"), Geometry("width"), Geometry("height"));
        }
        else if (!SvgShapeClips.BoundingBox(e, out x, out y, out w, out h))
        {
            boxes = default;
            return false;
        }

        double stroke = SvgShapeClips.StrokeWidth(e);
        var fill = new RectF((float)x, (float)y, (float)w, (float)h);
        var outer = new RectF((float)(x - (stroke / 2)), (float)(y - (stroke / 2)), (float)(w + stroke), (float)(h + stroke));
        RectF view = SvgShapeClips.ViewBox(e, out _, out _, out double vw, out double vh) ? new RectF(0, 0, (float)vw, (float)vh) : outer;
        boxes = new SvgBoxes(fill, outer, view);
        return true;
    }

    private static RectF Union(in RectF a, in RectF b)
    {
        float left = Math.Min(a.X, b.X), top = Math.Min(a.Y, b.Y);
        return new RectF(left, top, Math.Max(a.X + a.Width, b.X + b.Width) - left, Math.Max(a.Y + a.Height, b.Y + b.Height) - top);
    }

    private static string N(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static string SvgText(string value)
    {
        var sb = new StringBuilder(value.Length);
        SvgSerializer.Escape(sb, value, true);
        return sb.ToString();
    }
}
