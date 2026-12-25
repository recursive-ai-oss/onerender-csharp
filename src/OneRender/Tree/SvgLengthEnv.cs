using System;
using System.Globalization;
using System.Text;
using OneRender.Style;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

/// <summary>
/// Lengths inside an inline <c>svg</c> that the SVG renderer cannot read (<c>calc()</c>, font-relative units such as <c>rem</c>, <c>ex</c>,
/// <c>ch</c> and <c>lh</c>, and viewport units) written as plain user units, resolved the way the page's own lengths are: against the font and
/// viewport of the page and unscaled by zoom, since the whole svg is scaled by its effective zoom when it is drawn (CSS Viewport 1 §4).
/// </summary>
internal sealed class SvgLengthEnv
{
    private readonly ComputeEnvironment _env;
    private readonly double _svgFontSize;
    private readonly double _svgLineHeight;

    /// <summary>Creates the environment of one inline svg.</summary>
    /// <param name="env">The viewport and the root element's font, as the page's styles were computed under.</param>
    /// <param name="svgFontSize">The svg element's computed font size, in unzoomed px.</param>
    /// <param name="svgLineHeight">The svg element's used line height, in unzoomed px.</param>
    /// <param name="zoom">The svg element's effective zoom.</param>
    public SvgLengthEnv(in ComputeEnvironment env, double svgFontSize, double svgLineHeight, double zoom = 1)
    {
        Zoom = zoom;
        _env = env;
        _svgFontSize = svgFontSize;
        _svgLineHeight = svgLineHeight;
    }

    /// <summary>The svg element's effective CSS zoom.</summary>
    public double Zoom { get; }

    /// <summary>The font size an element without a computed one of its own has.</summary>
    public double FontSize => _svgFontSize;

    private LengthContext ContextFor(double fontSize)
    {
        LengthContext d = LengthContext.Default;
        double rootSize = _env.RootFontSize > 0 ? _env.RootFontSize : 16;
        return d with
        {
            FontSize = fontSize,
            RootFontSize = rootSize,
            LineHeight = _svgFontSize > 0 ? _svgLineHeight * (fontSize / _svgFontSize) : 0,
            RootLineHeight = _env.RootLineHeight,
            ExRatio = _env.RootExRatio > 0 ? _env.RootExRatio : d.ExRatio,
            CapRatio = _env.RootCapRatio > 0 ? _env.RootCapRatio : d.CapRatio,
            ChRatio = _env.RootChRatio > 0 ? _env.RootChRatio : d.ChRatio,
            IcRatio = _env.RootIcRatio > 0 ? _env.RootIcRatio : d.IcRatio,
            RootExRatio = _env.RootExRatio,
            RootCapRatio = _env.RootCapRatio,
            RootChRatio = _env.RootChRatio,
            RootIcRatio = _env.RootIcRatio,
            ViewportWidth = Math.Max(0, _env.ViewportWidth - _env.RootGutterWidth),
            ViewportHeight = Math.Max(0, _env.ViewportHeight - _env.RootGutterHeight),
        };
    }

    /// <summary>
    /// The value with each length the renderer cannot read replaced by user units, or null when nothing needed replacing (or a length could
    /// not be resolved, which leaves the value as written).
    /// </summary>
    /// <param name="value">A length or a list of them (<c>stroke-dasharray</c>).</param>
    /// <param name="fontSize">The font size the element's <c>em</c> is.</param>
    public string? Lower(string value, double fontSize)
    {
        if (value.Length == 0 || value.Length > 512 || !MayNeedLowering(value))
        {
            return null;
        }

        LengthContext ctx = ContextFor(fontSize > 0 ? fontSize : _svgFontSize);
        var sb = new StringBuilder(value.Length);
        bool changed = false;
        int i = 0, n = value.Length;
        while (i < n)
        {
            char c = value[i];
            if (c is ' ' or '\t' or '\n' or '\r' or '\f' or ',')
            {
                sb.Append(c);
                i++;
                continue;
            }

            int start = i, depth = 0;
            while (i < n)
            {
                char d = value[i];
                if (d == '(')
                {
                    depth++;
                }
                else if (d == ')' && depth > 0)
                {
                    depth--;
                }
                else if (depth == 0 && d is ' ' or '\t' or '\n' or '\r' or '\f' or ',')
                {
                    break;
                }

                i++;
            }

            string piece = value.Substring(start, i - start);
            if (!MayNeedLowering(piece) || !TryResolve(piece, in ctx, out double px))
            {
                sb.Append(piece);
                continue;
            }

            sb.Append(px.ToString("R", CultureInfo.InvariantCulture));
            changed = true;
        }

        return changed ? sb.ToString() : null;
    }

    private static bool TryResolve(string piece, in LengthContext ctx, out double px)
    {
        px = 0;
        if (!CssQuantity.TryParse(CssTree.ParseComponentValueList(piece).Values, QuantityKinds.Length | QuantityKinds.UnitlessZeroLength, out CssQuantity q))
        {
            return false;
        }

        if (q.Calc is { } calc && calc.ContainsPercentage)
        {
            return false;
        }

        px = q.Resolve(in ctx, 0);
        return double.IsFinite(px);
    }

    // A calculation, or a number followed by a unit the renderer does not know; plain px, numbers and percentages go through as written.
    private static bool MayNeedLowering(string s)
    {
        if (s.Contains('(', StringComparison.Ordinal))
        {
            return !s.StartsWith("var(", StringComparison.OrdinalIgnoreCase);
        }

        int i = 0;
        while (i < s.Length)
        {
            if (char.IsAsciiDigit(s[i]) || s[i] == '.')
            {
                int j = i;
                while (j < s.Length && (char.IsAsciiDigit(s[j]) || s[j] == '.'))
                {
                    j++;
                }

                int k = j;
                while (k < s.Length && char.IsAsciiLetter(s[k]))
                {
                    k++;
                }

                if (k > j)
                {
                    ReadOnlySpan<char> unit = s.AsSpan(j, k - j);
                    if (!(unit.Equals("px", StringComparison.OrdinalIgnoreCase) || unit.Equals("e", StringComparison.OrdinalIgnoreCase)
                        || unit.Equals("pt", StringComparison.OrdinalIgnoreCase) || unit.Equals("pc", StringComparison.OrdinalIgnoreCase)
                        || unit.Equals("in", StringComparison.OrdinalIgnoreCase) || unit.Equals("cm", StringComparison.OrdinalIgnoreCase)
                        || unit.Equals("mm", StringComparison.OrdinalIgnoreCase)))
                    {
                        return true;
                    }
                }

                i = Math.Max(k, i + 1);
                continue;
            }

            i++;
        }

        return false;
    }
}
