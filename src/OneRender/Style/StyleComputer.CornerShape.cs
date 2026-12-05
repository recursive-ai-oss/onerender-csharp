using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

// CSS Borders 4 section 3.7 (corner-*-shape) and section 7 (border-shape).
internal sealed partial class StyleComputer
{
    private static readonly string[] CornerShapeWords = ["round", "scoop", "bevel", "notch", "square", "squircle"];

    // The superellipse parameter each keyword stands for (section 3.7): round 1, scoop -1, bevel 0, notch -infinity, square infinity, squircle 2.
    private static readonly double[] CornerShapeKeywordK = [1, -1, 0, double.NegativeInfinity, double.PositiveInfinity, 2];

    /// <summary>Parses one <c>&lt;corner-shape-value&gt;</c>: a keyword or <c>superellipse(&lt;number&gt; | infinity | -infinity)</c>.</summary>
    internal static bool TryParseCornerShape(ComponentValueList v, out double k)
    {
        k = 1;
        if (!SinglePart(v, out ComponentValue p))
        {
            return false;
        }

        return TryCornerShapePart(p, out k);
    }

    private static bool TryCornerShapePart(ComponentValue p, out double k)
    {
        k = 1;
        if (IsIdent(p))
        {
            int i = WordIndex(p.Raw, CornerShapeWords);
            if (i < 0)
            {
                return false;
            }

            k = CornerShapeKeywordK[i];
            return true;
        }

        if (!p.IsFunctionNamed("superellipse"))
        {
            return false;
        }

        ComponentValue arg = default;
        int count = 0;
        foreach (ComponentValue c in p.Children)
        {
            if (c.IsWhitespace)
            {
                continue;
            }

            arg = c;
            count++;
        }

        if (count != 1 || arg.Kind != ComponentValueKind.Token)
        {
            return false;
        }

        if (arg.Token.Kind == CssTokenKind.Number)
        {
            // A number beyond what a double holds as a finite value is infinity in effect; the algorithm treats it as such.
            k = arg.Token.NumberValue;
            return !double.IsNaN(k);
        }

        if (arg.Token.Kind == CssTokenKind.Ident)
        {
            if (arg.Raw.Equals("infinity", StringComparison.OrdinalIgnoreCase))
            {
                k = double.PositiveInfinity;
                return true;
            }

            if (arg.Raw.Equals("-infinity", StringComparison.OrdinalIgnoreCase))
            {
                k = double.NegativeInfinity;
                return true;
            }
        }

        return false;
    }

    private bool ParseCornerShape(PropertyId id, ComponentValueList v)
    {
        if (!TryParseCornerShape(v, out double k))
        {
            return false;
        }

        double k1 = k - 1;
        switch (id)
        {
            case PropertyId.CornerTopLeftShape: _r.Ext.CornerTopLeftK1 = k1; break;
            case PropertyId.CornerTopRightShape: _r.Ext.CornerTopRightK1 = k1; break;
            case PropertyId.CornerBottomRightShape: _r.Ext.CornerBottomRightK1 = k1; break;
            default: _r.Ext.CornerBottomLeftK1 = k1; break;
        }

        return true;
    }

    // none | [ <basic-shape> <geometry-box>? ]{1,2}. A single shape is stroked and defaults to half-border-box; two shapes bound the border
    // area, the outer on the border box and the inner on the padding box (section 7.3).
    private bool ParseBorderShape(ComponentValueList v)
    {
        if (IsWord(v, "none"))
        {
            _r.Ext.BorderShapeOuter = null;
            _r.Ext.BorderShapeInner = null;
            return true;
        }

        int n = SplitParts(v);
        if (n < 1)
        {
            return false;
        }

        var shapes = new ClipPathSpec?[2];
        var written = new int[2];
        int count = 0;
        for (int i = 0; i < n; i++)
        {
            ComponentValue p = _parts[i];
            if (IsIdentPart(p, out ReadOnlySpan<char> w))
            {
                int bi = WordIndex(w, ShapeBoxWords);
                if (bi < 0 || count == 0 || written[count - 1] != 0)
                {
                    return false;
                }

                written[count - 1] = bi + 1;
            }
            else if (p.Kind == ComponentValueKind.Function && count < 2 && WordIndex(p.Token.Value, BasicShapeFunctions) >= 0)
            {
                if (!ParseBasicShape(p, GeometryBox.BorderBox, out ClipPathSpec shape))
                {
                    return false;
                }

                shapes[count++] = shape;
            }
            else
            {
                return false;
            }
        }

        if (count == 0)
        {
            return false;
        }

        GeometryBox DefaultBox(int index) => count == 1 ? GeometryBox.HalfBorderBox : index == 0 ? GeometryBox.BorderBox : GeometryBox.PaddingBox;
        ClipPathSpec Resolve(int index)
        {
            ClipPathSpec s = shapes[index]!;
            return written[index] != 0
                ? s.Rebox(ShapeBoxKinds[written[index] - 1], s.Text + " " + ShapeBoxWords[written[index] - 1])
                : s.Rebox(DefaultBox(index), s.Text);
        }

        _r.Ext.BorderShapeOuter = Resolve(0);
        _r.Ext.BorderShapeInner = count == 2 ? Resolve(1) : null;
        return true;
    }
}
