using System.Text;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

// Basic shapes beyond inset(), circle(), ellipse(), polygon() and path(): rect(), xywh() and shape() (CSS Shapes 1 §3.1).
internal sealed partial class StyleComputer
{
    private static readonly string[] ShapeCommandWords = ["move", "line", "hline", "vline", "curve", "smooth", "arc", "close"];

    internal static string ShapeCommandName(ShapeOp op) => ShapeCommandWords[(int)op];

    // Masking 1 Appendix A: clip: auto | rect( <top>, <right>, <bottom>, <left> ), each a length or auto. The legacy form without commas is accepted too,
    // but a mixture is not.
    private bool ParseClipRect(ComponentValueList v, out ClipRectSpec? spec)
    {
        spec = null;
        if (IsWord(v, "auto"))
        {
            return true;
        }

        if (SplitParts(v) != 1 || !_parts[0].IsFunctionNamed("rect"))
        {
            return false;
        }

        ComponentValue fn = _parts[0];
        var items = new List<ComponentValue>(7);
        foreach (ComponentValue c in fn.Children)
        {
            if (!c.IsWhitespace)
            {
                items.Add(c);
                if (items.Count > 8)
                {
                    return false;
                }
            }
        }

        var lens = new List<Length>(4);
        bool commas = false, spaces = false;
        bool expectValue = true;
        foreach (ComponentValue c in items)
        {
            if (c.Kind == ComponentValueKind.Token && c.Token.Kind == CssTokenKind.Comma)
            {
                if (expectValue)
                {
                    return false;
                }

                commas = true;
                expectValue = true;
                continue;
            }

            if (!expectValue)
            {
                spaces = true; // two values with no comma between them
            }

            if (!TryLengthPart(c, LengthAllow.Length | LengthAllow.Auto, out Length l) || lens.Count == 4)
            {
                return false;
            }

            lens.Add(l);
            expectValue = false;
        }

        if (lens.Count != 4 || (commas && spaces) || expectValue)
        {
            return false;
        }

        spec = new ClipRectSpec(lens[0], lens[1], lens[2], lens[3]);
        return true;
    }

    // rect() and xywh(): four values, then optionally `round <border-radius>`.
    private bool ParseRectShape(string name, List<ComponentValue> items, GeometryBox box, string boxText, out ClipPathSpec spec)
    {
        spec = ClipPathSpec.None;
        bool xywh = name == "xywh";
        var lens = new List<Length>(4);
        int i = 0;
        for (; i < items.Count && !(IsIdent(items[i]) && items[i].Raw.Equals("round", StringComparison.OrdinalIgnoreCase)); i++)
        {
            LengthAllow allow = xywh ? LengthAllow.Percent : LengthAllow.Percent | LengthAllow.Auto;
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

        if (xywh && ((lens[2].Kind is LengthKind.Px or LengthKind.Percent && lens[2].Value < 0) || (lens[3].Kind is LengthKind.Px or LengthKind.Percent && lens[3].Value < 0)))
        {
            return false;
        }

        Length[] radii = [];
        if (i < items.Count && !ParseCornerRadii(items, i + 1, out radii))
        {
            return false;
        }

        var sb = new StringBuilder(name).Append('(');
        for (int k = 0; k < 4; k++)
        {
            sb.Append(k > 0 ? " " : string.Empty).Append(lens[k].IsAuto ? "auto" : lens[k].ToCss());
        }

        foreach (Length rl in radii)
        {
            sb.Append(' ').Append(rl.ToCss());
        }

        spec = new ClipPathSpec(ClipPathKind.Shape, sb.Append(')').Append(boxText).ToString())
        {
            Shape = xywh ? ShapeKind.Xywh : ShapeKind.Rect,
            Box = box,
            Lengths = [lens[0], lens[1], lens[2], lens[3]],
            Radii = radii,
        };
        return true;
    }

    // shape( <fill-rule>? from <position>, <shape-command># ): the part clip-path and offset-path share. `text` is the computed value
    // without its closing parenthesis.
    private bool ParseShapeBody(ComponentValue fn, int maxCommands, out bool evenOdd, out PositionSpec from, out ShapeCommand[] cmds, out StringBuilder text)
    {
        evenOdd = false;
        from = PositionSpec.Origin;
        cmds = [];
        text = new StringBuilder();
        if (!SplitCommas(fn.Children, out List<ComponentValue[]> segs, maxCommands + 1) || segs.Count < 2 || segs.Count > maxCommands + 1)
        {
            return false;
        }

        ComponentValue[] head = segs[0];
        int h = 0;
        if (head.Length > 0 && IsIdent(head[0]))
        {
            if (head[0].Raw.Equals("evenodd", StringComparison.OrdinalIgnoreCase))
            {
                evenOdd = true;
                h = 1;
            }
            else if (head[0].Raw.Equals("nonzero", StringComparison.OrdinalIgnoreCase))
            {
                h = 1;
            }
        }

        if (head.Length <= h + 1 || !IsIdent(head[h]) || !head[h].Raw.Equals("from", StringComparison.OrdinalIgnoreCase)
            || !ParsePosition(head.AsSpan(h + 1), out from))
        {
            return false;
        }

        cmds = new ShapeCommand[segs.Count - 1];
        text.Append("shape(").Append(evenOdd ? "evenodd " : string.Empty).Append("from ").Append(PositionText(from));
        for (int k = 1; k < segs.Count; k++)
        {
            if (!ParseShapeCommand(segs[k], out ShapeCommand one, text))
            {
                return false;
            }

            cmds[k - 1] = one;
        }

        return true;
    }

    private bool ParseShapeFunction(ComponentValue fn, GeometryBox box, string boxText, out ClipPathSpec spec)
    {
        spec = ClipPathSpec.None;
        if (!ParseShapeBody(fn, ClipPathSpec.MaxPoints, out bool evenOdd, out PositionSpec from, out ShapeCommand[] cmds, out StringBuilder text))
        {
            return false;
        }

        spec = new ClipPathSpec(ClipPathKind.Shape, text.Append(')').Append(boxText).ToString())
        {
            Shape = ShapeKind.ShapeFunction,
            Box = box,
            EvenOdd = evenOdd,
            From = from,
            Commands = cmds,
        };
        return true;
    }

    private static string PositionText(PositionSpec p) => ShapeText.Position(p);

    // CSS Shapes 2 §3.2: <shape-command>. The one parser of shape(), for clip-path and offset-path alike.
    private bool ParseShapeCommand(ComponentValue[] s, out ShapeCommand cmd, StringBuilder text)
    {
        cmd = null!;
        if (s.Length == 0 || !IsIdentPart(s[0], out ReadOnlySpan<char> word))
        {
            return false;
        }

        int kind = WordIndex(word, ShapeCommandWords);
        if (kind < 0)
        {
            return false;
        }

        text.Append(", ").Append(ShapeCommandWords[kind]);
        var op = (ShapeOp)kind;
        if (op == ShapeOp.Close)
        {
            if (s.Length != 1)
            {
                return false;
            }

            cmd = new ShapeCommand { Op = ShapeOp.Close };
            return true;
        }

        if (s.Length < 3 || !IsIdent(s[1]))
        {
            return false;
        }

        bool by;
        if (s[1].Raw.Equals("by", StringComparison.OrdinalIgnoreCase))
        {
            by = true;
        }
        else if (s[1].Raw.Equals("to", StringComparison.OrdinalIgnoreCase))
        {
            by = false;
        }
        else
        {
            return false;
        }

        text.Append(by ? " by" : " to");
        int i = 2;
        PositionSpec to = PositionSpec.Origin, c1 = PositionSpec.Origin, c2 = PositionSpec.Origin;
        byte c1From = 0, c2From = 0;
        int controls = 0;
        Length rx = Length.Zero, ry = Length.Zero;
        bool radiusPair = false, cw = false, large = false;
        double rotate = 0;
        switch (op)
        {
            case ShapeOp.Move:
            case ShapeOp.Line:
            case ShapeOp.Arc:
                {
                    if (!ReadEnd(s, ref i, by, out to))
                    {
                        return false;
                    }

                    text.Append(' ').Append(PositionText(to));
                    if (op == ShapeOp.Arc && !ReadArcOptions(s, ref i, out rx, out ry, out radiusPair, out cw, out large, out rotate, text))
                    {
                        return false;
                    }

                    break;
                }

            case ShapeOp.HLine:
            case ShapeOp.VLine:
                {
                    if (s.Length != 3)
                    {
                        return false;
                    }

                    ComponentValue p = s[2];
                    PositionAxis axis;
                    bool horizontal = op == ShapeOp.HLine;
                    if (IsIdent(p) && !by)
                    {
                        ReadOnlySpan<char> w = p.Raw;
                        bool ok = horizontal
                            ? (w.Equals("left", StringComparison.OrdinalIgnoreCase) || w.Equals("x-start", StringComparison.OrdinalIgnoreCase)) ? Ax(0, out axis) :
                              w.Equals("center", StringComparison.OrdinalIgnoreCase) ? Ax(50, out axis) :
                              (w.Equals("right", StringComparison.OrdinalIgnoreCase) || w.Equals("x-end", StringComparison.OrdinalIgnoreCase)) ? Ax(100, out axis) : Fail(out axis)
                            : (w.Equals("top", StringComparison.OrdinalIgnoreCase) || w.Equals("y-start", StringComparison.OrdinalIgnoreCase)) ? Ax(0, out axis) :
                              w.Equals("center", StringComparison.OrdinalIgnoreCase) ? Ax(50, out axis) :
                              (w.Equals("bottom", StringComparison.OrdinalIgnoreCase) || w.Equals("y-end", StringComparison.OrdinalIgnoreCase)) ? Ax(100, out axis) : Fail(out axis);
                        if (!ok)
                        {
                            return false;
                        }
                    }
                    else if (TryLengthPart(p, LengthAllow.Percent, out Length l))
                    {
                        axis = new PositionAxis(l, false);
                    }
                    else
                    {
                        return false;
                    }

                    to = new PositionSpec(axis, axis);
                    text.Append(' ').Append(axis.Offset.ToCss());
                    i = s.Length;
                    break;
                }

            default: // curve and smooth
                {
                    if (!ReadEnd(s, ref i, by, out to))
                    {
                        return false;
                    }

                    text.Append(' ').Append(PositionText(to));
                    if (i < s.Length)
                    {
                        if (!IsIdent(s[i]) || !s[i].Raw.Equals("with", StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }

                        i++;
                        text.Append(" with");
                        if (!ReadControl(s, ref i, by, out c1, out c1From, text))
                        {
                            return false;
                        }

                        controls = 1;
                        if (i < s.Length)
                        {
                            if (op == ShapeOp.Smooth || !IsSlash(s[i]))
                            {
                                return false;
                            }

                            i++;
                            text.Append(" /");
                            if (!ReadControl(s, ref i, by, out c2, out c2From, text))
                            {
                                return false;
                            }

                            controls = 2;
                        }
                    }
                    else if (op == ShapeOp.Curve)
                    {
                        return false; // curve needs at least one control point
                    }

                    break;
                }
        }

        if (i < s.Length)
        {
            return false;
        }

        // The command keeps lengths; an offset from the far edge is a flag beside it.
        ShapeEnds ends = ShapeEnds.None;
        if (to.X.FromEnd)
        {
            ends |= ShapeEnds.X;
        }

        if (to.Y.FromEnd)
        {
            ends |= ShapeEnds.Y;
        }

        // A single control of a curve or smooth is the first one of a curve and the second one of a smooth (the first is then the reflection).
        PositionSpec first = c1, second = c2;
        byte firstFrom = c1From, secondFrom = c2From;
        if (op == ShapeOp.Smooth && controls == 1)
        {
            second = c1;
            secondFrom = c1From;
        }

        if (op == ShapeOp.Curve)
        {
            if (first.X.FromEnd)
            {
                ends |= ShapeEnds.C1X;
            }

            if (first.Y.FromEnd)
            {
                ends |= ShapeEnds.C1Y;
            }
        }

        if (op is ShapeOp.Curve or ShapeOp.Smooth)
        {
            if (second.X.FromEnd)
            {
                ends |= ShapeEnds.C2X;
            }

            if (second.Y.FromEnd)
            {
                ends |= ShapeEnds.C2Y;
            }
        }

        cmd = new ShapeCommand
        {
            Op = op,
            By = by,
            X = to.X.Offset,
            Y = to.Y.Offset,
            C1X = first.X.Offset,
            C1Y = first.Y.Offset,
            C2X = second.X.Offset,
            C2Y = second.Y.Offset,
            HasC2 = op == ShapeOp.Curve ? controls == 2 : op == ShapeOp.Smooth && controls == 1,
            C1From = firstFrom,
            C2From = secondFrom,
            RadiusX = rx,
            RadiusY = ry,
            RadiusPair = radiusPair,
            Clockwise = cw,
            Large = large,
            RotateDegrees = rotate,
            Ends = ends,
        };
        return true;

        static bool Ax(double pct, out PositionAxis a)
        {
            a = new PositionAxis(Length.FromPercent(pct), false);
            return true;
        }

        static bool Fail(out PositionAxis a)
        {
            a = default;
            return false;
        }
    }

    // `to <position>` or `by <length-percentage>{2}`; the position is every token up to the next keyword (with, of, cw, ...).
    private bool ReadEnd(ComponentValue[] s, ref int i, bool by, out PositionSpec end)
    {
        end = PositionSpec.Origin;
        int from = i;
        int j = i;
        while (j < s.Length && !IsShapeKeyword(s[j]))
        {
            j++;
        }

        int n = j - from;
        if (by)
        {
            if (n != 2 || !TryLengthPart(s[from], LengthAllow.Percent, out Length x) || !TryLengthPart(s[from + 1], LengthAllow.Percent, out Length y))
            {
                return false;
            }

            end = new PositionSpec(new PositionAxis(x, false), new PositionAxis(y, false));
        }
        else if (n < 1 || !ParsePosition(s.AsSpan(from, n), out end))
        {
            return false;
        }

        i = j;
        return true;
    }

    private static bool IsShapeKeyword(ComponentValue p) =>
        IsIdent(p) && (p.Raw.Equals("with", StringComparison.OrdinalIgnoreCase) || p.Raw.Equals("of", StringComparison.OrdinalIgnoreCase)
            || p.Raw.Equals("cw", StringComparison.OrdinalIgnoreCase) || p.Raw.Equals("ccw", StringComparison.OrdinalIgnoreCase)
            || p.Raw.Equals("large", StringComparison.OrdinalIgnoreCase) || p.Raw.Equals("small", StringComparison.OrdinalIgnoreCase)
            || p.Raw.Equals("rotate", StringComparison.OrdinalIgnoreCase) || p.Raw.Equals("from", StringComparison.OrdinalIgnoreCase));

    // A control point: a <position> (absolute) or <coordinate-pair> [from start|end|origin]. `from` is 0 for the reference origin,
    // 1 start of the segment, 2 end of the segment; a `by` command's pair defaults to the start of the segment.
    private bool ReadControl(ComponentValue[] s, ref int i, bool by, out PositionSpec pos, out byte from, StringBuilder text)
    {
        pos = PositionSpec.Origin;
        from = by ? (byte)1 : (byte)0;
        int a = i;
        int j = i;
        while (j < s.Length && !(IsSlash(s[j]) || (IsIdent(s[j]) && s[j].Raw.Equals("from", StringComparison.OrdinalIgnoreCase))))
        {
            j++;
        }

        int n = j - a;
        bool relative = j < s.Length && IsIdent(s[j]);
        if (relative || by)
        {
            if (n != 2 || !TryLengthPart(s[a], LengthAllow.Percent, out Length x) || !TryLengthPart(s[a + 1], LengthAllow.Percent, out Length y))
            {
                return false;
            }

            pos = new PositionSpec(new PositionAxis(x, false), new PositionAxis(y, false));
            if (relative)
            {
                if (j + 1 >= s.Length || !IsIdent(s[j + 1]))
                {
                    return false;
                }

                ReadOnlySpan<char> w = s[j + 1].Raw;
                from = w.Equals("start", StringComparison.OrdinalIgnoreCase) ? (byte)1 : w.Equals("end", StringComparison.OrdinalIgnoreCase) ? (byte)2 : w.Equals("origin", StringComparison.OrdinalIgnoreCase) ? (byte)0 : (byte)255;
                if (from == 255)
                {
                    return false;
                }

                j += 2;
            }
        }
        else if (n < 1 || !ParsePosition(s.AsSpan(a, n), out pos))
        {
            return false;
        }

        text.Append(' ').Append(PositionText(pos));
        if (from != (by ? 1 : 0))
        {
            text.Append(from == 1 ? " from start" : from == 2 ? " from end" : " from origin");
        }

        i = j;
        return true;
    }

    private bool ReadArcOptions(ComponentValue[] s, ref int i, out Length rx, out Length ry, out bool radiusPair, out bool cw, out bool large, out double rotate, StringBuilder text)
    {
        rx = ry = Length.Zero;
        radiusPair = cw = large = false;
        rotate = 0;
        bool haveOf = false, haveSweep = false, haveSize = false, haveRotate = false;
        while (i < s.Length)
        {
            if (!IsIdent(s[i]))
            {
                return false;
            }

            ReadOnlySpan<char> w = s[i].Raw;
            if (w.Equals("of", StringComparison.OrdinalIgnoreCase) && !haveOf)
            {
                haveOf = true;
                i++;
                if (i >= s.Length || !TryLengthPart(s[i], LengthAllow.Percent | LengthAllow.NonNegative, out rx))
                {
                    return false;
                }

                i++;
                ry = rx;
                if (i < s.Length && !IsIdent(s[i]))
                {
                    if (!TryLengthPart(s[i], LengthAllow.Percent | LengthAllow.NonNegative, out ry))
                    {
                        return false;
                    }

                    radiusPair = true;
                    i++;
                }
            }
            else if ((w.Equals("cw", StringComparison.OrdinalIgnoreCase) || w.Equals("ccw", StringComparison.OrdinalIgnoreCase)) && !haveSweep)
            {
                haveSweep = true;
                cw = w.Equals("cw", StringComparison.OrdinalIgnoreCase);
                i++;
            }
            else if ((w.Equals("large", StringComparison.OrdinalIgnoreCase) || w.Equals("small", StringComparison.OrdinalIgnoreCase)) && !haveSize)
            {
                haveSize = true;
                large = w.Equals("large", StringComparison.OrdinalIgnoreCase);
                i++;
            }
            else if (w.Equals("rotate", StringComparison.OrdinalIgnoreCase) && !haveRotate)
            {
                haveRotate = true;
                i++;
                if (i >= s.Length || !TryAnglePart(s[i], out double rad))
                {
                    return false;
                }

                rotate = rad * 180 / Math.PI;
                i++;
            }
            else
            {
                return false;
            }
        }

        // The defaults (ccw, small, no rotation, equal radii) are left out, the rest written in the grammar's order.
        text.Append(" of ").Append(rx.ToCss());
        if (radiusPair && !rx.Equals(ry))
        {
            text.Append(' ').Append(ry.ToCss());
        }

        text.Append(cw ? " cw" : string.Empty).Append(large ? " large" : string.Empty);
        if (rotate != 0)
        {
            text.Append(" rotate ").Append(CssText.Number(rotate)).Append("deg");
        }

        return haveOf; // `of` is required: without a radius the arc has no size
    }
}

// shape-outside (CSS Shapes 1 section 6.1): none | [ <basic-shape> || <shape-box> ] | <image>.
internal sealed partial class StyleComputer
{
    private static readonly string[] ShapeBoxWords = ["border-box", "padding-box", "content-box", "margin-box", "half-border-box"];

    private static readonly GeometryBox[] ShapeBoxKinds = [GeometryBox.BorderBox, GeometryBox.PaddingBox, GeometryBox.ContentBox, GeometryBox.MarginBox, GeometryBox.HalfBorderBox];

    private static readonly string[] BasicShapeFunctions = ["inset", "circle", "ellipse", "polygon", "path", "rect", "xywh", "shape"];

    private bool ParseShapeOutside(ComponentValueList v)
    {
        if (IsWord(v, "none"))
        {
            _r.Ext.ShapeOutline = null;
            _r.Ext.ShapeImage = null;
            return true;
        }

        int n = SplitParts(v);
        if (n is < 1 or > 2)
        {
            return false;
        }

        bool haveBox = false, haveShape = false;
        int boxIndex = 3;
        ComponentValue shapePart = default;
        for (int i = 0; i < n; i++)
        {
            ComponentValue p = _parts[i];
            if (IsIdentPart(p, out ReadOnlySpan<char> w))
            {
                int bi = WordIndex(w, ShapeBoxWords);
                if (bi < 0 || haveBox)
                {
                    return false;
                }

                boxIndex = bi;
                haveBox = true;
            }
            else if (p.Kind == ComponentValueKind.Function && !haveShape && WordIndex(p.Token.Value, BasicShapeFunctions) >= 0)
            {
                shapePart = p;
                haveShape = true;
            }
            else if (n == 1 && TryImage(p, out ImageSpec image) && image.Kind != ImageSourceKind.None)
            {
                _r.Ext.ShapeOutline = null;
                _r.Ext.ShapeImage = image;
                return true;
            }
            else
            {
                return false;
            }
        }

        GeometryBox box = ShapeBoxKinds[boxIndex];
        ClipPathSpec outline;
        if (!haveShape)
        {
            outline = new ClipPathSpec(ClipPathKind.Box, ShapeBoxWords[boxIndex]) { Box = box };
        }
        else
        {
            if (!ParseBasicShape(shapePart, GeometryBox.BorderBox, out ClipPathSpec shape))
            {
                return false;
            }

            // The computed value writes the box after the shape only when one was written (CSS Shapes 1 section 6.1).
            outline = shape.Rebox(box, haveBox ? shape.Text + " " + ShapeBoxWords[boxIndex] : shape.Text);
        }

        _r.Ext.ShapeOutline = outline;
        _r.Ext.ShapeImage = null;
        return true;
    }
}
