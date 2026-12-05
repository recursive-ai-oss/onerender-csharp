using System.Text;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

// Basic shapes beyond inset(), circle(), ellipse(), polygon() and path(): rect(), xywh() and shape() (CSS Shapes 1 §3.1).
internal sealed partial class StyleComputer
{
    private static readonly string[] ShapeCommandWords = ["move", "line", "hline", "vline", "curve", "smooth", "arc", "close"];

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

    // shape( <fill-rule>? from <position>, <shape-command># )
    private bool ParseShapeFunction(ComponentValue fn, GeometryBox box, string boxText, out ClipPathSpec spec)
    {
        spec = ClipPathSpec.None;
        if (!SplitCommas(fn.Children, out List<ComponentValue[]> segs) || segs.Count < 2 || segs.Count > ClipPathSpec.MaxPoints)
        {
            return false;
        }

        ComponentValue[] head = segs[0];
        int h = 0;
        bool evenOdd = false;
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
            || !ParsePosition(head.AsSpan(h + 1), out PositionSpec from))
        {
            return false;
        }

        var cmds = new ShapeCommand[segs.Count - 1];
        var text = new StringBuilder("shape(").Append(evenOdd ? "evenodd " : string.Empty).Append("from ").Append(PositionText(from));
        for (int k = 1; k < segs.Count; k++)
        {
            if (!ParseShapeCommand(segs[k], out cmds[k - 1], text))
            {
                return false;
            }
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

    private static string PositionText(PositionSpec p) =>
        (p.X.FromEnd ? "end " : string.Empty) + p.X.Offset.ToCss() + " " + (p.Y.FromEnd ? "end " : string.Empty) + p.Y.Offset.ToCss();

    private bool ParseShapeCommand(ComponentValue[] s, out ShapeCommand cmd, StringBuilder text)
    {
        cmd = default;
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
        if (kind == 7)
        {
            if (s.Length != 1)
            {
                return false;
            }

            cmd = new ShapeCommand { Kind = 7 };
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
        var c = new ShapeCommand { Kind = (byte)kind, By = by };
        int i = 2;
        switch (kind)
        {
            case 0:
            case 1:
            case 6:
                {
                    if (!ReadEnd(s, ref i, by, out PositionSpec end))
                    {
                        return false;
                    }

                    c.To = end;
                    text.Append(' ').Append(PositionText(end));
                    if (kind == 6 && !ReadArcOptions(s, ref i, ref c, text))
                    {
                        return false;
                    }

                    break;
                }

            case 2:
            case 3:
                {
                    if (s.Length != 3)
                    {
                        return false;
                    }

                    ComponentValue p = s[2];
                    PositionAxis axis;
                    if (IsIdent(p) && !by)
                    {
                        ReadOnlySpan<char> w = p.Raw;
                        bool ok = kind == 2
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

                    c.To = new PositionSpec(axis, axis);
                    text.Append(' ').Append(axis.Offset.ToCss());
                    i = s.Length;
                    break;
                }

            case 4:
            case 5:
                {
                    if (!ReadEnd(s, ref i, by, out PositionSpec end))
                    {
                        return false;
                    }

                    c.To = end;
                    text.Append(' ').Append(PositionText(end));
                    if (i < s.Length)
                    {
                        if (!IsIdent(s[i]) || !s[i].Raw.Equals("with", StringComparison.OrdinalIgnoreCase))
                        {
                            return false;
                        }

                        i++;
                        text.Append(" with");
                        if (!ReadControl(s, ref i, by, out c.C1, out c.C1From, text))
                        {
                            return false;
                        }

                        c.ControlCount = 1;
                        if (i < s.Length)
                        {
                            if (kind == 5 || !IsSlash(s[i]))
                            {
                                return false;
                            }

                            i++;
                            text.Append(" /");
                            if (!ReadControl(s, ref i, by, out c.C2, out c.C2From, text))
                            {
                                return false;
                            }

                            c.ControlCount = 2;
                        }
                    }
                    else if (kind == 4)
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

        cmd = c;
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

        text.Append(' ').Append(PositionText(pos)).Append(" from ").Append(from);
        i = j;
        return true;
    }

    private bool ReadArcOptions(ComponentValue[] s, ref int i, ref ShapeCommand c, StringBuilder text)
    {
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
                if (i >= s.Length || !TryLengthPart(s[i], LengthAllow.Percent | LengthAllow.NonNegative, out Length rx))
                {
                    return false;
                }

                i++;
                Length ry = rx;
                c.RadiusPair = false;
                if (i < s.Length && !IsIdent(s[i]))
                {
                    if (!TryLengthPart(s[i], LengthAllow.Percent | LengthAllow.NonNegative, out ry))
                    {
                        return false;
                    }

                    c.RadiusPair = true;
                    i++;
                }

                c.Rx = rx;
                c.Ry = ry;
                text.Append(" of ").Append(rx.ToCss()).Append(' ').Append(ry.ToCss());
            }
            else if ((w.Equals("cw", StringComparison.OrdinalIgnoreCase) || w.Equals("ccw", StringComparison.OrdinalIgnoreCase)) && !haveSweep)
            {
                haveSweep = true;
                c.Cw = w.Equals("cw", StringComparison.OrdinalIgnoreCase);
                text.Append(c.Cw ? " cw" : " ccw");
                i++;
            }
            else if ((w.Equals("large", StringComparison.OrdinalIgnoreCase) || w.Equals("small", StringComparison.OrdinalIgnoreCase)) && !haveSize)
            {
                haveSize = true;
                c.Large = w.Equals("large", StringComparison.OrdinalIgnoreCase);
                text.Append(c.Large ? " large" : " small");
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

                c.Rotate = rad * 180 / Math.PI;
                text.Append(" rotate ").Append(c.Rotate.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                i++;
            }
            else
            {
                return false;
            }
        }

        return haveOf; // `of` is required: without a radius the arc has no size
    }
}

/// <summary>One command of a <c>shape()</c> function; the operands are resolved against the reference box when the shape is drawn.</summary>
internal struct ShapeCommand
{
    /// <summary>0 move, 1 line, 2 hline, 3 vline, 4 curve, 5 smooth, 6 arc, 7 close.</summary>
    public byte Kind;

    /// <summary>True for <c>by</c> (relative to the segment's start), false for <c>to</c>.</summary>
    public bool By;

    /// <summary>The end point (for hline only the X axis counts, for vline only the Y axis).</summary>
    public PositionSpec To;

    public PositionSpec C1;

    public PositionSpec C2;

    /// <summary>Control points given: 0, 1 or 2.</summary>
    public byte ControlCount;

    /// <summary>Where a control point's offsets start: 0 the reference box origin, 1 the segment start, 2 the segment end.</summary>
    public byte C1From;

    public byte C2From;

    public Length Rx;

    public Length Ry;

    /// <summary>True when two radii were written.</summary>
    public bool RadiusPair;

    /// <summary>Clockwise sweep.</summary>
    public bool Cw;

    public bool Large;

    /// <summary>Degrees.</summary>
    public double Rotate;
}
