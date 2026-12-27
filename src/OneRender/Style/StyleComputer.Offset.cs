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

    internal static string RaySizeWord(RaySizeKind size) => RaySizeWords[(int)size];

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

                    // The position ends at the ray's next part: the three may be written in any order.
                    int count = 0;
                    while (i + 1 + count < items.Count && count < 4 && IsRayPositionPart(items[i + 1 + count]))
                    {
                        count++;
                    }

                    var pos = new ComponentValue[count];
                    for (int k = 0; k < count; k++)
                    {
                        pos[k] = items[i + 1 + k];
                    }

                    if (count == 0 || !ParsePosition(pos, out PositionSpec ps))
                    {
                        return false;
                    }

                    at = ps;
                    i += count;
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

        // CSSOM serializes the shortest form: closest-side is the default size and is left out.
        var sb = new StringBuilder("ray(").Append(CssText.Number(degrees)).Append("deg");
        if (size != RaySizeKind.ClosestSide)
        {
            sb.Append(' ').Append(RaySizeWords[(int)size]);
        }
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

    private bool IsRayPositionPart(ComponentValue p) =>
        IsIdentPart(p, out ReadOnlySpan<char> w) ? !w.Equals("contain", StringComparison.OrdinalIgnoreCase) && WordIndex(w, RaySizeWords) < 0 : !TryAnglePart(p, out _);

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

    // CSS Shapes 2 §3.2: shape( <'fill-rule'>? from <coordinate-pair>, <shape-command># ), through the parser clip-path uses.
    private bool ParseShapeFunction(ComponentValue fn, GeometryBox box, string boxText, out OffsetPathSpec spec)
    {
        spec = OffsetPathSpec.None;
        if (!ParseShapeBody(fn, OffsetPathSpec.MaxShapeCommands, out bool evenOdd, out PositionSpec from, out ShapeCommand[] cmds, out StringBuilder text))
        {
            return false;
        }

        spec = new OffsetPathSpec(OffsetPathKind.Shape, text.Append(')').Append(boxText).ToString())
        {
            Box = box,
            StartX = from.X.Offset,
            StartY = from.Y.Offset,
            StartEnds = (from.X.FromEnd ? ShapeEnds.X : ShapeEnds.None) | (from.Y.FromEnd ? ShapeEnds.Y : ShapeEnds.None),
            Commands = cmds,
            EvenOdd = evenOdd,
        };
        return true;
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
