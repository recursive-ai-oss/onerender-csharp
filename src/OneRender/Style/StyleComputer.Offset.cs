using System.Text;
using OneRender.Painting;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

// Parsing of the CSS Motion Path 1 properties: offset-path, offset-distance, offset-position, offset-anchor, offset-rotate.
internal sealed partial class StyleComputer
{
    private static readonly string[] RaySizeWords = ["closest-side", "closest-corner", "farthest-side", "farthest-corner", "sides"];

    // <coord-box>: no margin-box (Motion Path 1 §2.1, CSS Box 4 §"Coordinate Boxes").
    private static readonly string[] CoordBoxWords = ["border-box", "padding-box", "content-box", "-", "fill-box", "stroke-box", "view-box"];

    private bool ApplyOffset(PropertyId id, ComponentValueList v)
    {
        switch (id)
        {
            case PropertyId.OffsetPath:
                if (ParseOffsetPath(v, out OffsetPathSpec path))
                {
                    _r.OffsetPath = path;
                    return true;
                }

                return false;
            case PropertyId.OffsetDistance:
                if (Len(v, LengthAllow.Percent, out Length distance))
                {
                    _r.OffsetDistance = distance;
                    return true;
                }

                return false;
            case PropertyId.OffsetPosition:
                {
                    if (IsWord(v, "normal"))
                    {
                        _r.OffsetPosition = OffsetPositionSpec.Normal;
                        return true;
                    }

                    if (IsWord(v, "auto"))
                    {
                        _r.OffsetPosition = new OffsetPositionSpec(OffsetPositionKind.Auto, PositionSpec.Center);
                        return true;
                    }

                    int n = SplitParts(v);
                    if (n < 1 || !ParsePosition(_parts.AsSpan(0, n), out PositionSpec pos))
                    {
                        return false;
                    }

                    _r.OffsetPosition = new OffsetPositionSpec(OffsetPositionKind.Position, pos);
                    return true;
                }

            case PropertyId.OffsetAnchor:
                {
                    if (IsWord(v, "auto"))
                    {
                        _r.OffsetAnchor = OffsetAnchorSpec.Auto;
                        return true;
                    }

                    int n = SplitParts(v);
                    if (n < 1 || !ParsePosition(_parts.AsSpan(0, n), out PositionSpec pos))
                    {
                        return false;
                    }

                    _r.OffsetAnchor = new OffsetAnchorSpec(false, pos);
                    return true;
                }

            case PropertyId.OffsetRotate:
                if (ParseOffsetRotate(v, out OffsetRotateSpec rot))
                {
                    _r.OffsetRotate = rot;
                    return true;
                }

                return false;
            default:
                return false;
        }
    }

    // Motion Path 1 §2.5: [ auto | reverse ] || <angle>. reverse computes to auto plus 180 degrees.
    private bool ParseOffsetRotate(ComponentValueList v, out OffsetRotateSpec spec)
    {
        spec = OffsetRotateSpec.Initial;
        int n = SplitParts(v);
        if (n is < 1 or > 2)
        {
            return false;
        }

        bool auto = false, reverse = false, haveAngle = false;
        double degrees = 0;
        for (int i = 0; i < n; i++)
        {
            ComponentValue p = _parts[i];
            if (Ident(p, "auto") && !auto && !reverse)
            {
                auto = true;
            }
            else if (Ident(p, "reverse") && !auto && !reverse)
            {
                reverse = true;
            }
            else if (!haveAngle && TryAnglePart(p, out double rad))
            {
                haveAngle = true;
                degrees = rad * 180 / Math.PI;
            }
            else
            {
                return false;
            }
        }

        if (reverse)
        {
            degrees += 180;
        }

        spec = new OffsetRotateSpec(auto || reverse, degrees);
        return true;
    }

    private bool ParseOffsetPath(ComponentValueList v, out OffsetPathSpec spec)
    {
        spec = OffsetPathSpec.None;
        if (IsWord(v, "none"))
        {
            return true;
        }

        int n = SplitParts(v);
        if (n is < 1 or > 2)
        {
            return false;
        }

        GeometryBox box = GeometryBox.BorderBox;
        bool haveBox = false;
        ComponentValue fn = default;
        bool haveFn = false;
        for (int i = 0; i < n; i++)
        {
            ComponentValue p = _parts[i];
            if (IsIdentPart(p, out ReadOnlySpan<char> w))
            {
                int bi = WordIndex(w, CoordBoxWords);
                if (bi < 0 || haveBox)
                {
                    return false;
                }

                box = (GeometryBox)bi;
                haveBox = true;
            }
            else if (!haveFn && (p.Kind == ComponentValueKind.Function || (p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.Url)))
            {
                fn = p;
                haveFn = true;
            }
            else
            {
                return false;
            }
        }

        string boxText = haveBox ? " " + CoordBoxWords[(int)box] : string.Empty;
        if (!haveFn)
        {
            spec = new OffsetPathSpec(OffsetPathKind.Box, CoordBoxWords[(int)box]) { Box = box };
            return true;
        }

        if (fn.Kind == ComponentValueKind.Token)
        {
            spec = new OffsetPathSpec(OffsetPathKind.Url, "url(\"" + fn.Token.Value + "\")" + boxText) { Box = box, Url = fn.Token.Value };
            return true;
        }

        string name = fn.Token.Value.ToLowerInvariant();
        switch (name)
        {
            case "url":
                foreach (ComponentValue c in fn.Children)
                {
                    if (!c.IsWhitespace && c.Kind == ComponentValueKind.Token && c.Token.Kind == CssTokenKind.QuotedString)
                    {
                        string target = ResolveUrl(c.Token.Value);
                        spec = new OffsetPathSpec(OffsetPathKind.Url, "url(\"" + target + "\")" + boxText) { Box = box, Url = target };
                        return true;
                    }
                }

                return false;
            case "ray":
                return ParseRay(fn, box, boxText, out spec);
            case "rect":
            case "xywh":
                return ParseRectFunction(fn, name == "xywh", box, boxText, out spec);
            case "shape":
                return ParseShapeFunction(fn, box, boxText, out spec);
            case "inset":
            case "circle":
            case "ellipse":
            case "polygon":
            case "path":
                {
                    if (!ParseBasicShape(fn, GeometryBox.BorderBox, out ClipPathSpec? clip))
                    {
                        return false;
                    }

                    OffsetPathKind kind = clip.Shape switch
                    {
                        ShapeKind.Inset => OffsetPathKind.Inset,
                        ShapeKind.Circle => OffsetPathKind.Circle,
                        ShapeKind.Ellipse => OffsetPathKind.Ellipse,
                        ShapeKind.Polygon => OffsetPathKind.Polygon,
                        _ => OffsetPathKind.Path,
                    };
                    PositionSpec? at = kind is OffsetPathKind.Circle or OffsetPathKind.Ellipse && HasAtKeyword(fn) ? clip.Center : null;
                    spec = new OffsetPathSpec(kind, clip.Text + boxText) { Box = box, Clip = clip, At = at };
                    return true;
                }

            default:
                return false;
        }
    }

    private static bool HasAtKeyword(ComponentValue fn)
    {
        foreach (ComponentValue c in fn.Children)
        {
            if (IsIdent(c) && c.Raw.Equals("at", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // Motion Path 1 §2.1.1: ray( <angle> && <ray-size>? && contain? && [at <position>]? ).
    private bool ParseRay(ComponentValue fn, GeometryBox box, string boxText, out OffsetPathSpec spec)
    {
        spec = OffsetPathSpec.None;
        var items = new List<ComponentValue>();
        foreach (ComponentValue c in fn.Children)
        {
            if (!c.IsWhitespace)
            {
                items.Add(c);
                if (items.Count > 16)
                {
                    return false;
                }
            }
        }

        bool haveAngle = false, haveSize = false, contain = false;
        double degrees = 0;
        RaySizeKind size = RaySizeKind.ClosestSide;
        PositionSpec? at = null;
        for (int i = 0; i < items.Count; i++)
        {
            ComponentValue p = items[i];
            if (IsIdentPart(p, out ReadOnlySpan<char> w))
            {
                if (w.Equals("contain", StringComparison.OrdinalIgnoreCase))
                {
                    if (contain)
                    {
                        return false;
                    }

                    contain = true;
                }
                else if (w.Equals("at", StringComparison.OrdinalIgnoreCase))
                {
                    if (at is not null)
                    {
                        return false;
                    }

                    int count = items.Count - i - 1;
                    var pos = new ComponentValue[Math.Min(count, 5)];
                    if (count is < 1 or > 4)
                    {
                        return false;
                    }

                    for (int k = 0; k < count; k++)
                    {
                        pos[k] = items[i + 1 + k];
                    }

                    if (!ParsePosition(pos.AsSpan(0, count), out PositionSpec ps))
                    {
                        return false;
                    }

                    at = ps;
                    break;
                }
                else
                {
                    int si = WordIndex(w, RaySizeWords);
                    if (si < 0 || haveSize)
                    {
                        return false;
                    }

                    size = (RaySizeKind)si;
                    haveSize = true;
                }
            }
            else if (!haveAngle && TryAnglePart(p, out double rad))
            {
                haveAngle = true;
                degrees = rad * 180 / Math.PI;
            }
            else
            {
                return false;
            }
        }

        if (!haveAngle)
        {
            return false;
        }

        var sb = new StringBuilder("ray(").Append(CssText.Number(degrees)).Append("deg ").Append(RaySizeWords[(int)size]);
        if (contain)
        {
            sb.Append(" contain");
        }

        if (at is { } a)
        {
            sb.Append(" at ").Append(OffsetPositionText(a));
        }

        sb.Append(')').Append(boxText);
        spec = new OffsetPathSpec(OffsetPathKind.Ray, sb.ToString()) { Box = box, RayDegrees = degrees, RaySize = size, RayContain = contain, At = at };
        return true;
    }

    internal static string OffsetPositionText(PositionSpec p) => OffsetAxisText(p.X) + " " + OffsetAxisText(p.Y);

    private static string OffsetAxisText(PositionAxis a) => a.FromEnd ? "right " + a.Offset.ToCss() : a.Offset.ToCss();

    // CSS Shapes 1 §3.1: rect( [<length-percentage> | auto]{4} [round <'border-radius'>]? ), xywh( <lp>{2} <lp [0,inf]>{2} [round <'border-radius'>]? ).
    private bool ParseRectFunction(ComponentValue fn, bool xywh, GeometryBox box, string boxText, out OffsetPathSpec spec)
    {
        spec = OffsetPathSpec.None;
        var items = new List<ComponentValue>();
        foreach (ComponentValue c in fn.Children)
        {
            if (!c.IsWhitespace)
            {
                items.Add(c);
                if (items.Count > 32)
                {
                    return false;
                }
            }
        }

        var lens = new List<Length>();
        int i = 0;
        for (; i < items.Count && !(IsIdent(items[i]) && items[i].Raw.Equals("round", StringComparison.OrdinalIgnoreCase)); i++)
        {
            LengthAllow allow = xywh ? LengthAllow.Percent : LengthAllow.Percent | LengthAllow.Auto;
            if (xywh && lens.Count >= 2)
            {
                allow |= LengthAllow.NonNegative;
            }

            if (lens.Count == 4 || !TryLengthPart(items[i], allow, out Length l))
            {
                return false;
            }

            lens.Add(l);
        }

        if (lens.Count != 4)
        {
            return false;
        }

        Length[] radii = [];
        if (i < items.Count && !ParseCornerRadii(items, i + 1, out radii))
        {
            return false;
        }

        var sb = new StringBuilder(xywh ? "xywh(" : "rect(");
        for (int k = 0; k < 4; k++)
        {
            sb.Append(k > 0 ? " " : string.Empty).Append(lens[k].ToCss());
        }

        foreach (Length r in radii)
        {
            sb.Append(' ').Append(r.ToCss());
        }

        sb.Append(')').Append(boxText);
        spec = new OffsetPathSpec(xywh ? OffsetPathKind.Xywh : OffsetPathKind.Rect, sb.ToString()) { Box = box, Lengths = [.. lens], Radii = radii };
        return true;
    }

    // CSS Shapes 2 §3.2: shape( <'fill-rule'>? from <coordinate-pair>, <shape-command># ).
    private bool ParseShapeFunction(ComponentValue fn, GeometryBox box, string boxText, out OffsetPathSpec spec)
    {
        spec = OffsetPathSpec.None;
        if (!SplitCommas(fn.Children, out List<ComponentValue[]> segs) || segs.Count < 2 || segs.Count > OffsetPathSpec.MaxShapeCommands + 1)
        {
            return false;
        }

        ComponentValue[] head = segs[0];
        int h = 0;
        bool evenOdd = false;
        if (head.Length > 0 && IsIdent(head[0]) && (head[0].Raw.Equals("nonzero", StringComparison.OrdinalIgnoreCase) || head[0].Raw.Equals("evenodd", StringComparison.OrdinalIgnoreCase)))
        {
            evenOdd = head[0].Raw.Equals("evenodd", StringComparison.OrdinalIgnoreCase);
            h = 1;
        }

        if (head.Length != h + 3 || !Ident(head[h], "from") || !TryLengthPart(head[h + 1], LengthAllow.Percent, out Length sx) || !TryLengthPart(head[h + 2], LengthAllow.Percent, out Length sy))
        {
            return false;
        }

        var cmds = new ShapeCommand[segs.Count - 1];
        var sb = new StringBuilder("shape(").Append(evenOdd ? "evenodd " : string.Empty).Append("from ").Append(sx.ToCss()).Append(' ').Append(sy.ToCss());
        for (int i = 1; i < segs.Count; i++)
        {
            if (!ParseShapeCommand(segs[i], out ShapeCommand c, sb))
            {
                return false;
            }

            cmds[i - 1] = c;
        }

        sb.Append(')').Append(boxText);
        spec = new OffsetPathSpec(OffsetPathKind.Shape, sb.ToString()) { Box = box, StartX = sx, StartY = sy, Commands = cmds, EvenOdd = evenOdd };
        return true;
    }

    private bool ParseShapeCommand(ComponentValue[] seg, out ShapeCommand cmd, StringBuilder text)
    {
        cmd = null!;
        if (seg.Length == 0 || !IsIdentPart(seg[0], out ReadOnlySpan<char> op))
        {
            return false;
        }

        text.Append(", ").Append(op.ToString().ToLowerInvariant());
        int i = 1;
        if (op.Equals("close", StringComparison.OrdinalIgnoreCase))
        {
            if (seg.Length != 1)
            {
                return false;
            }

            cmd = new ShapeCommand { Op = ShapeOp.Close };
            return true;
        }

        if (i >= seg.Length || !IsIdentPart(seg[i], out ReadOnlySpan<char> dir) || !(dir.Equals("to", StringComparison.OrdinalIgnoreCase) || dir.Equals("by", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        bool by = dir.Equals("by", StringComparison.OrdinalIgnoreCase);
        text.Append(by ? " by" : " to");
        i++;
        Length x, y;
        if (op.Equals("hline", StringComparison.OrdinalIgnoreCase) || op.Equals("vline", StringComparison.OrdinalIgnoreCase))
        {
            if (seg.Length != i + 1 || !TryLengthPart(seg[i], LengthAllow.Percent, out Length one))
            {
                return false;
            }

            bool horizontal = op.Equals("hline", StringComparison.OrdinalIgnoreCase);
            text.Append(' ').Append(one.ToCss());
            cmd = new ShapeCommand { Op = horizontal ? ShapeOp.HLine : ShapeOp.VLine, By = by, X = horizontal ? one : Length.Zero, Y = horizontal ? Length.Zero : one };
            return true;
        }

        if (i + 2 > seg.Length || !TryLengthPart(seg[i], LengthAllow.Percent, out x) || !TryLengthPart(seg[i + 1], LengthAllow.Percent, out y))
        {
            return false;
        }

        text.Append(' ').Append(x.ToCss()).Append(' ').Append(y.ToCss());
        i += 2;
        if (op.Equals("move", StringComparison.OrdinalIgnoreCase) || op.Equals("line", StringComparison.OrdinalIgnoreCase))
        {
            if (i != seg.Length)
            {
                return false;
            }

            cmd = new ShapeCommand { Op = op.Equals("move", StringComparison.OrdinalIgnoreCase) ? ShapeOp.Move : ShapeOp.Line, By = by, X = x, Y = y };
            return true;
        }

        if (op.Equals("curve", StringComparison.OrdinalIgnoreCase))
        {
            if (i >= seg.Length || !Ident(seg[i], "with") || i + 3 > seg.Length || !TryLengthPart(seg[i + 1], LengthAllow.Percent, out Length c1x) || !TryLengthPart(seg[i + 2], LengthAllow.Percent, out Length c1y))
            {
                return false;
            }

            text.Append(" with ").Append(c1x.ToCss()).Append(' ').Append(c1y.ToCss());
            i += 3;
            Length c2x = Length.Zero, c2y = Length.Zero;
            bool two = false;
            if (i < seg.Length)
            {
                if (i + 3 != seg.Length || !IsSlash(seg[i]) || !TryLengthPart(seg[i + 1], LengthAllow.Percent, out c2x) || !TryLengthPart(seg[i + 2], LengthAllow.Percent, out c2y))
                {
                    return false;
                }

                two = true;
                text.Append(" / ").Append(c2x.ToCss()).Append(' ').Append(c2y.ToCss());
            }

            cmd = new ShapeCommand { Op = ShapeOp.Curve, By = by, X = x, Y = y, C1X = c1x, C1Y = c1y, C2X = c2x, C2Y = c2y, HasC2 = two };
            return true;
        }

        if (op.Equals("smooth", StringComparison.OrdinalIgnoreCase))
        {
            Length c2x = Length.Zero, c2y = Length.Zero;
            bool two = false;
            if (i < seg.Length)
            {
                if (i + 3 != seg.Length || !Ident(seg[i], "with") || !TryLengthPart(seg[i + 1], LengthAllow.Percent, out c2x) || !TryLengthPart(seg[i + 2], LengthAllow.Percent, out c2y))
                {
                    return false;
                }

                two = true;
                text.Append(" with ").Append(c2x.ToCss()).Append(' ').Append(c2y.ToCss());
            }

            cmd = new ShapeCommand { Op = ShapeOp.Smooth, By = by, X = x, Y = y, C2X = c2x, C2Y = c2y, HasC2 = two };
            return true;
        }

        if (op.Equals("arc", StringComparison.OrdinalIgnoreCase))
        {
            if (i >= seg.Length || !Ident(seg[i], "of") || i + 1 >= seg.Length || !TryLengthPart(seg[i + 1], LengthAllow.Percent | LengthAllow.NonNegative, out Length rx))
            {
                return false;
            }

            Length ry = rx;
            i += 2;
            if (i < seg.Length && TryLengthPart(seg[i], LengthAllow.Percent | LengthAllow.NonNegative, out Length second))
            {
                ry = second;
                i++;
            }

            bool cw = false, large = false, haveSweep = false, haveSize = false, haveRotate = false;
            double rot = 0;
            for (; i < seg.Length; i++)
            {
                if (Ident(seg[i], "cw") && !haveSweep)
                {
                    cw = true;
                    haveSweep = true;
                }
                else if (Ident(seg[i], "ccw") && !haveSweep)
                {
                    haveSweep = true;
                }
                else if (Ident(seg[i], "large") && !haveSize)
                {
                    large = true;
                    haveSize = true;
                }
                else if (Ident(seg[i], "small") && !haveSize)
                {
                    haveSize = true;
                }
                else if (Ident(seg[i], "rotate") && !haveRotate && i + 1 < seg.Length && TryAnglePart(seg[i + 1], out double rad))
                {
                    rot = rad * 180 / Math.PI;
                    haveRotate = true;
                    i++;
                }
                else
                {
                    return false;
                }
            }

            text.Append(" of ").Append(rx.ToCss());
            if (!ry.Equals(rx))
            {
                text.Append(' ').Append(ry.ToCss());
            }

            text.Append(cw ? " cw" : " ccw").Append(large ? " large" : " small");
            if (haveRotate)
            {
                text.Append(" rotate ").Append(CssText.Number(rot)).Append("deg");
            }

            cmd = new ShapeCommand { Op = ShapeOp.Arc, By = by, X = x, Y = y, RadiusX = rx, RadiusY = ry, Clockwise = cw, Large = large, RotateDegrees = rot };
            return true;
        }

        return false;
    }

    private static void CopyOffsetProperty(PropertyId id, ref ComputedValues d, in ComputedValues s)
    {
        switch (id)
        {
            case PropertyId.OffsetPath: d.OffsetPath = s.OffsetPath; break;
            case PropertyId.OffsetDistance: d.OffsetDistance = s.OffsetDistance; break;
            case PropertyId.OffsetPosition: d.OffsetPosition = s.OffsetPosition; break;
            case PropertyId.OffsetAnchor: d.OffsetAnchor = s.OffsetAnchor; break;
            case PropertyId.OffsetRotate: d.OffsetRotate = s.OffsetRotate; break;
        }
    }
}
