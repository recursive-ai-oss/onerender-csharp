using System.Globalization;
using System.Text;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// Masking 1 §5.1 and §6.3: url(#id) to a <clipPath> or <mask> of an inline svg. The SVG renderer draws the referenced element over the
// referencing box into a mask layer, so transforms, nested clips and masks, <use> and every paint server it supports apply as in SVG.
public sealed partial class Painter
{
    private const byte FxClipMask = 32;

    private readonly StringBuilder _refText = new();

    // The definition a url(#id) or url(file.svg#id) names, or null.
    private SvgDef? FindSvgDef(int f, string? url, byte kind)
    {
        StyledTree? tree = _boxes.Make(_tree.BoxOf(f)).Node.Tree;
        int hash = url?.IndexOf('#', StringComparison.Ordinal) ?? -1;
        if (tree is null || hash < 0 || hash == url!.Length - 1)
        {
            return null;
        }

        ReadOnlySpan<char> key = url.AsSpan(hash + 1);
        if ((hash == 0 ? tree.SvgDefs : tree.ReferencedSvg?.Invoke(url)?.SvgDefs) is not { } defs)
        {
            return null;
        }

        foreach (SvgDef d in defs)
        {
            if (d.Kind == kind && key.SequenceEqual(d.Id))
            {
                return d;
            }
        }

        return null;
    }

    // The area the referencing element can paint into: its border box and its overflow, limited to what the raster can hold.
    private RectF SvgReferenceRegion(int f, RectF box, in ComputedValues v)
    {
        Rect ov = _tree.OverflowOf(f);
        float x0 = Math.Min(box.X, C(_absX[f] + ov.X)), y0 = Math.Min(box.Y, C(_absY[f] + ov.Y));
        float x1 = Math.Max(box.Right, C(_absX[f] + ov.Right)), y1 = Math.Max(box.Bottom, C(_absY[f] + ov.Bottom));
        // Box shadows and outlines are painted outside the border box and are masked with the rest of the element.
        foreach (ShadowSpec sh in v.BoxShadow.Items)
        {
            if (!sh.Inset)
            {
                float grow = C(Math.Max(0, sh.Spread) + sh.Blur);
                x0 = Math.Min(x0, box.X + C(sh.OffsetX) - grow);
                y0 = Math.Min(y0, box.Y + C(sh.OffsetY) - grow);
                x1 = Math.Max(x1, box.Right + C(sh.OffsetX) + grow);
                y1 = Math.Max(y1, box.Bottom + C(sh.OffsetY) + grow);
            }
        }

        float outline = C(v.OutlineWidth + Math.Max(0, v.OutlineOffset));
        if (outline > 0)
        {
            x0 = Math.Min(x0, box.X - outline);
            y0 = Math.Min(y0, box.Y - outline);
            x1 = Math.Max(x1, box.Right + outline);
            y1 = Math.Max(y1, box.Bottom + outline);
        }

        const float Reach = 2048f;
        x0 = Math.Max(x0, box.X - Reach);
        y0 = Math.Max(y0, box.Y - Reach);
        x1 = Math.Min(x1, box.Right + Reach);
        y1 = Math.Min(y1, box.Bottom + Reach);
        return new RectF(x0, y0, Math.Max(0, x1 - x0), Math.Max(0, y1 - y0));
    }

    // Draws the definition `target` over `box` into the current mask layer: a rectangle filled black (a clip path) or white (a mask),
    // referencing the definition, so what is drawn has the coverage the definition gives. `box` is the reference box (the object
    // bounding box, and the origin of user space); `maskType` overrides the mask's own mask-type (Masking 1 §6.8).
    private bool EmitSvgReference(int f, in ComputedValues v, SvgDef target, string url, RectF box, string? maskType, ItemId id)
    {
        StyledTree? tree = _boxes.Make(_tree.BoxOf(f)).Node.Tree;
        if (tree is null || box.IsEmpty)
        {
            return false;
        }

        RectF region = target.BoxUnits ? box : SvgReferenceRegion(f, box, in v);
        if (region.IsEmpty)
        {
            return false;
        }

        StringBuilder sb = _refText;
        sb.Clear();
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" viewBox=\"")
            .Append(N(region.X)).Append(' ').Append(N(region.Y)).Append(' ').Append(N(region.Width)).Append(' ').Append(N(region.Height)).Append("\"><defs>");
        List<SvgDef> beside = url[0] == '#' ? tree.SvgDefs : tree.ReferencedSvg!(url)!.SvgDefs;
        foreach (SvgDef d in beside)
        {
            sb.Append(ReferenceEquals(d, target) && maskType is not null ? WithStyle(d.Markup, "mask-type:" + maskType) : d.Markup);
        }

        // CSS Viewport 1 section 4: the user units of the referenced definition (path coordinates, transforms, an objectBoundingBox's box)
        // are zoomed with the element that references it, so the definition is drawn in unscaled units under a scale by the element's zoom.
        double z = v.Zoom;
        bool clip = target.Kind == 1;
        sb.Append("</defs><g transform=\"translate(").Append(N(box.X)).Append(' ').Append(N(box.Y)).Append(')');
        if (z != 1)
        {
            sb.Append(" scale(").Append(N((float)z)).Append(')');
        }

        sb.Append("\"><rect x=\"").Append(N((float)((region.X - box.X) / z))).Append("\" y=\"")
            .Append(N((float)((region.Y - box.Y) / z))).Append("\" width=\"").Append(N((float)(region.Width / z))).Append("\" height=\"").Append(N((float)(region.Height / z))).Append("\" fill=\"")
            .Append(clip ? "#000" : "#fff").Append("\" ").Append(clip ? "clip-path" : "mask").Append("=\"url(#").Append(target.Id).Append(")\"/></g></svg>");
        string document = sb.ToString();
        if (!SvgFits(document))
        {
            return false;
        }

        _list.SvgImage(id, region, document, new PaintColor(0, 0, 0, 1));
        return true;
    }

    private static string N(float v) => v.ToString("R", CultureInfo.InvariantCulture);

    // Appends a declaration to the style attribute of the first start tag (a later declaration wins), adding the attribute when absent.
    internal static string WithStyle(string markup, string declaration)
    {
        int open = markup.IndexOf('<', StringComparison.Ordinal);
        if (open < 0)
        {
            return markup;
        }

        int i = open + 1;
        while (i < markup.Length && !char.IsWhiteSpace(markup[i]) && markup[i] != '>' && markup[i] != '/')
        {
            i++;
        }

        int styleClose = -1;
        char quote = '\0';
        int tagEnd = -1;
        for (int j = i; j < markup.Length && j < i + 65536; j++)
        {
            char c = markup[j];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                    if (styleClose == -2)
                    {
                        styleClose = j;
                    }
                }

                continue;
            }

            if (c is '"' or '\'')
            {
                quote = c;
                if (j >= 7 && markup.AsSpan(j - 7, 7).SequenceEqual(" style="))
                {
                    styleClose = -2;
                }
            }
            else if (c == '>')
            {
                tagEnd = j;
                break;
            }
        }

        if (tagEnd < 0)
        {
            return markup;
        }

        if (styleClose >= 0)
        {
            return string.Concat(markup.AsSpan(0, styleClose), ";".AsSpan(), declaration.AsSpan(), markup.AsSpan(styleClose));
        }

        return markup.Substring(0, i) + " style=\"" + declaration + "\"" + markup.Substring(i);
    }

    // clip-path: url(#id) to a clip path the flattened form cannot represent: the clip is a mask layer of the SVG renderer's coverage.
    private bool PushClipViaSvg(int f, SvgDef def, string url, in BoxGeometry g, in ComputedValues v, ItemId id)
    {
        if (_scopes >= MaxScopes - 3)
        {
            return false;
        }

        RectF box = ReferenceBox(v.ClipPath.Box, f, in v, in g, out _);
        _list.PushMask(id);
        _scopes++;
        _list.PushMaskLayer(Id2(f, PartMaskLayer, 0), MaskLayerMode.Alpha, MaskCompositeOp.Add);
        _scopes++;
        bool ok = EmitSvgReference(f, in v, def, url, box, null, Id2(f, PartSvg, 1));
        _list.PopMaskLayer();
        _scopes--;
        if (!ok)
        {
            // Nothing could be drawn: undo the mask scope's accounting; the empty mask still closes with the element.
            _list.PopMask();
            _scopes--;
            return false;
        }

        _clipViaMask = true;
        return true;
    }
}
