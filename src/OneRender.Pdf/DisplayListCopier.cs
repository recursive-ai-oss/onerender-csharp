using System.Numerics;
using OneRender.Painting;

namespace OneRender.Pdf;

/// <summary>Copies a run of items from one display list into another, by calling the public builder methods with what the reader properties give.</summary>
internal static class DisplayListCopier
{
    /// <summary>
    /// Copies items <paramref name="from"/> to <paramref name="to"/> (inclusive) of <paramref name="source"/> into <paramref name="target"/>.
    /// The run must be balanced: every push has its pop inside it. Tag scopes are not copied (they carry no pixels). The caller moves the
    /// copy by pushing a translation; <paramref name="moved"/> is the same one, for the filter regions, which no transform moves.
    /// </summary>
    public static void Copy(DisplayList source, int from, int to, DisplayList target, Vector2 moved = default)
    {
        target.SystemFonts ??= source.SystemFonts;
        for (int i = from; i <= to; i++)
        {
            DisplayItem it = source[i];
            switch (it.Kind)
            {
                case ItemKind.FillRect:
                    target.FillRect(it.Id, it.Rect, PaintOf(source, target, in it));
                    break;
                case ItemKind.FillRoundedRect:
                    target.FillRoundedRect(it.Id, it.Rect, it.Radii, PaintOf(source, target, in it));
                    break;
                case ItemKind.FillPath:
                    target.FillPath(it.Id, it.PathVerbs, it.PathCoords, PaintOf(source, target, in it), it.FillRule);
                    break;
                case ItemKind.Border:
                    target.DrawBorder(it.Id, it.Rect, it.Radii, it.BorderTop, it.BorderRight, it.BorderBottom, it.BorderLeft);
                    break;
                case ItemKind.BoxShadow:
                    target.DrawBoxShadow(it.Id, it.Rect, it.Radii, it.ShadowColor, it.ShadowOffsetX, it.ShadowOffsetY, it.ShadowBlur, it.ShadowSpread, it.ShadowInset);
                    break;
                case ItemKind.Image:
                    if (it.IsTiledImage)
                    {
                        target.DrawImageTiled(it.Id, it.Image, it.ImageSource, it.ImageDestination, it.ImageTileArea, it.ImageTileGapX, it.ImageTileGapY, it.Sampling);
                    }
                    else
                    {
                        target.DrawImage(it.Id, it.Image, it.ImageSource, it.ImageDestination, it.Sampling);
                    }

                    break;
                case ItemKind.GlyphRun:
                    {
                        GlyphRunView r = it.GlyphRun;
                        target.DrawGlyphRun(it.Id, r.Face, r.FontSize, r.OriginX, r.OriginY, r.Color, r.GlyphIds, r.X, r.Y, r.Clusters, r.Text, r.RightToLeft, r.Blur, r.SyntheticBold);
                        break;
                    }

                case ItemKind.SvgImage:
                    var pictures = new ImageHandle?[it.SvgImageCount];
                    for (int k = 0; k < pictures.Length; k++)
                    {
                        pictures[k] = it.GetSvgImage(k);
                    }

                    target.SvgImage(it.Id, it.Rect, it.SvgMarkup ?? string.Empty, it.SvgColor, pictures);
                    break;
                case ItemKind.BackdropFilter:
                    BackdropFilter(target, in it);
                    break;
                case ItemKind.PushClipRect:
                    target.PushClipRect(it.Id, it.Rect);
                    break;
                case ItemKind.PushClipRoundedRect:
                    target.PushClipRoundedRect(it.Id, it.Rect, it.Radii);
                    break;
                case ItemKind.PushClipPath:
                    target.PushClipPath(it.Id, it.PathVerbs, it.PathCoords, it.FillRule);
                    break;
                case ItemKind.PopClip:
                    target.PopClip();
                    break;
                case ItemKind.PushTransform:
                    target.PushTransform(it.Id, it.Matrix);
                    break;
                case ItemKind.PushTransform3D:
                    target.PushTransform3D(it.Id, it.Matrix4);
                    break;
                case ItemKind.PopTransform:
                    target.PopTransform();
                    break;
                case ItemKind.PushGroup:
                    target.PushGroup(it.Id, it.Opacity, it.Blend);
                    break;
                case ItemKind.PopGroup:
                    target.PopGroup();
                    break;
                case ItemKind.PushFilter:
                    PushFilter(target, in it, moved);
                    break;
                case ItemKind.PopFilter:
                    target.PopFilter();
                    break;
                case ItemKind.PushMask:
                    target.PushMask(it.Id);
                    break;
                case ItemKind.PopMask:
                    target.PopMask();
                    break;
                case ItemKind.PushMaskLayer:
                    target.PushMaskLayer(it.Id, it.MaskMode, it.MaskComposite);
                    break;
                case ItemKind.PopMaskLayer:
                    target.PopMaskLayer();
                    break;
            }
        }
    }

    // A url step holds a handle to its markup in the source list, and names it by an index into the references in the call that writes it.
    private static void PushFilter(DisplayList target, in DisplayItem it, Vector2 moved)
    {
        FilterOp[] ops = Ops(in it);
        FilterReference[]? references = References(in it, ops, moved);
        target.PushFilter(it.Id, ops, references);
    }

    private static void BackdropFilter(DisplayList target, in DisplayItem it)
    {
        FilterOp[] ops = Ops(in it);
        FilterReference[]? references = References(in it, ops, default);
        target.BackdropFilter(it.Id, it.Rect, it.Radii, ops, it.BackdropThrough, references);
    }

    // The references of the url steps of a chain, which ops then name by index.
    private static FilterReference[]? References(in DisplayItem it, FilterOp[] ops, Vector2 moved)
    {
        List<FilterReference>? references = null;
        for (int i = 0; i < ops.Length; i++)
        {
            if (ops[i].Kind == FilterOpKind.Url
                && it.GetFilterReference(i, out RectF region, out float x, out float y, out float width, out float height) is { } markup)
            {
                var there = new RectF(region.X + moved.X, region.Y + moved.Y, region.Width, region.Height);
                var pictures = new ImageHandle?[it.GetFilterImageCount(i)];
                for (int k = 0; k < pictures.Length; k++)
                {
                    pictures[k] = it.GetFilterImage(i, k);
                }

                (references ??= []).Add(new FilterReference(markup, there, x, y, width, height) { Pictures = pictures });
                ops[i] = ops[i] with { A = references.Count - 1 };
            }
        }

        return references?.ToArray();
    }

    private static FilterOp[] Ops(in DisplayItem it)
    {
        var ops = new FilterOp[it.FilterOpCount];
        for (int i = 0; i < ops.Length; i++)
        {
            ops[i] = it.GetFilterOp(i);
        }

        return ops;
    }

    private static Paint PaintOf(DisplayList source, DisplayList target, in DisplayItem it)
    {
        Paint p = it.Paint;
        if (p.Kind == PaintKind.Solid)
        {
            return p;
        }

        GradientView g = it.Gradient;
        var stops = new GradientStop[g.StopCount];
        for (int i = 0; i < stops.Length; i++)
        {
            stops[i] = g.GetStop(i);
        }

        return p.Kind switch
        {
            PaintKind.Linear => target.LinearGradient(g.X0, g.Y0, g.X1, g.Y1, stops, g.Repeating),
            PaintKind.Radial => target.RadialGradient(g.X0, g.Y0, g.X1, g.Y1, stops, g.Repeating),
            _ => target.ConicGradient(g.X0, g.Y0, g.FromAngle, stops, g.Repeating),
        };
    }
}
