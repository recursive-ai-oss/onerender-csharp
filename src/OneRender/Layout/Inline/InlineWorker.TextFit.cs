using OneFont;
using OneRender.Style;
using OneRender.Text;

namespace OneRender.Layout;

// text-fit (CSS Text 5 section 1.1): a line is broken at the computed font size, then its text is set at that size times a line scaling
// factor. Only the used size changes, so lengths resolved against the font size stay. For the one line being emitted the text elements are
// shaped again at the used size and the box metrics are read from it; the computed-size shaping is put back afterwards, since an element
// can continue on the next line.
internal sealed partial class InlineWorker
{
    private double _fit = 1;
    private ComputedValues _fitValues;
    private (int Elem, ShapedText Shaped, double Ls, double Ws, double Tail)[] _fitSaved = new (int, ShapedText, double, double, double)[8];
    private int _fitN;

    // The style at the used font size. The result is only good until the next call.
    private ref readonly ComputedValues Fitted(in ComputedValues v)
    {
        _fitValues = v;
        if (_fit != 1)
        {
            _fitValues.FontSize *= _fit;
        }

        return ref _fitValues;
    }

    // "If any feature is active that would cause the inline size of the line box to change based on its block-axis position (such as float
    // or initial-letter), scaling is disabled for the block."
    private bool FitApplies(in InlineLayoutRequest request)
    {
        ref readonly ComputedValues cv = ref _container.Values;
        if (cv.Ext.TextFit == 0 || cv.Ext.InitialLetterOwner || !(_availW > 0) || !double.IsFinite(_availW))
        {
            return false;
        }

        for (int i = 0; i < _elN; i++)
        {
            if (_el[i].Kind == EK.Float && (_el[i].Flags & EF.Abs) == 0)
            {
                return false;
            }
        }

        if (request.NoFloats)
        {
            return true;
        }

        request.Exclusions.Query(request.BfcTop, StrutHeight(), request.BfcLeft, request.BfcLeft + _availW, out double start, out double end, out _);
        return end - start >= _availW - 0.001;
    }

    // The one factor of "consistent": the smallest of the factors of the lines that hold something to scale.
    private double ConsistentFit(double indentBase, in ComputedValues cv)
    {
        bool savedForced = _lastForced;
        bool laterBlock = ContinuesABlock();
        bool first = true;
        double factor = double.PositiveInfinity;
        _lastForced = false;
        for (int e = 0, c = 0; e < _elN;)
        {
            _ct.ThrowIfCancellationRequested();
            double indent = IndentFor(in cv, first && !laterBlock, first || _lastForced, indentBase);
            ScanLine(e, c, _availW, indent);
            _lastForced = _endForced;
            first = false;
            if (_endE == e && _endC == c)
            {
                _endE = e + 1;
                _endC = 0;
            }

            BuildPieces(e, c, _endE, _endC, _endHyphen, indent);
            if (LineFit(indent, _availW, out double own))
            {
                factor = Math.Min(factor, own);
            }

            e = _endE;
            c = _endC;
        }

        _lastForced = savedForced;
        return double.IsFinite(factor) ? factor : 1;
    }

    // The factor that makes the pieces just built fill the line: (A + B) / A for scalable width A and remaining room B. Trailing white space
    // is neither. False when the line holds nothing that scales.
    private bool LineFit(double indent, double avail, out double factor)
    {
        double total = indent, scalable = 0;
        bool trailing = true;
        for (int i = _pn - 1; i >= 0; i--)
        {
            ref Piece p = ref _pc[i];
            total += p.W;
            if (p.Kind is PK.Atomic or PK.Tab)
            {
                trailing = false;
            }
            else if (p.Kind == PK.Hyphen)
            {
                trailing = false;
                scalable += p.W;
            }
            else if (p.Kind == PK.Text)
            {
                ref Elem el = ref _el[p.Elem];
                ref readonly ComputedValues v = ref V(el.Box);
                bool ls = v.Ext.LetterSpacingRelative, ws = v.WordSpacing.Kind == LengthKind.Percent;
                ReadOnlySpan<GlyphCluster> cls = _shaped[p.Elem]!.Clusters;
                bool rtl = (el.Flags & EF.Rtl) != 0;
                for (int k = p.Cb - 1; k >= p.Ca; k--)
                {
                    GlyphCluster cl = cls[rtl ? cls.Length - 1 - k : k];
                    int at = el.Start + cl.TextStart;
                    byte flags = _cf[at];
                    if (trailing && _t[at] is ' ' or '\t' or '\u3000')
                    {
                        total -= ClusterAdvance(in el, in cl, flags);
                        continue;
                    }

                    trailing = false;
                    scalable += cl.Advance + AutoAfter(in el, in cl) - (_hasTrim ? TrimOf(in el, in cl) : 0)
                        + (ls ? SpacingAfter(in el, flags) : 0) + (ws && (flags & CfWordSep) != 0 ? el.Ws : 0)
                        + (cl.TextStart + cl.TextLength >= el.Len ? el.Tail : 0);
                }
            }
        }

        factor = 1;
        if (!(scalable > 0))
        {
            return false;
        }

        ref readonly ComputedValues cv = ref _container.Values;
        double fit = (avail - (total - scalable)) / scalable;
        double limit = cv.Ext.TextFitLimit;
        if ((cv.Ext.TextFit & 3) == 1)
        {
            fit = Math.Max(1, fit);
            if (limit >= 1)
            {
                fit = Math.Min(fit, limit);
            }
        }
        else
        {
            fit = Math.Clamp(fit, 0.001, 1);
            if (limit > 0 && limit <= 1)
            {
                fit = Math.Max(fit, limit);
            }
        }

        factor = double.IsFinite(fit) ? Math.Min(fit, MaxFit) : 1;
        return true;
    }

    // Glyph sizes stay bounded however narrow the text and wide the box.
    private const double MaxFit = 10_000;

    // Shapes the text elements first..last at the used size.
    private void ScaleLine(double factor, int first, int last)
    {
        _fit = factor;
        _fitN = 0;
        for (int k = first; k <= last && k < _elN; k++)
        {
            ref Elem el = ref _el[k];
            if (el.Kind != EK.Text || el.Leader || el.Len <= 0)
            {
                continue;
            }

            if (_fitN == _fitSaved.Length)
            {
                Array.Resize(ref _fitSaved, _fitN * 2);
            }

            _fitSaved[_fitN++] = (k, _shaped[k]!, el.Ls, el.Ws, el.Tail);
            ref readonly ComputedValues own = ref V(el.Box);
            if (own.Ext.LetterSpacingRelative)
            {
                el.Ls *= factor;
            }

            if (own.WordSpacing.Kind == LengthKind.Percent)
            {
                el.Ws *= factor;
            }

            el.Tail *= factor;
            _shaped[k] = ShapeIn(_t.AsSpan(el.Start, el.Len), in Fitted(in own), (el.Flags & EF.Rtl) != 0, el.Box);
        }
    }

    private void UnscaleLine()
    {
        for (int i = 0; i < _fitN; i++)
        {
            var saved = _fitSaved[i];
            ref Elem el = ref _el[saved.Elem];
            _shaped[saved.Elem] = saved.Shaped;
            (el.Ls, el.Ws, el.Tail) = (saved.Ls, saved.Ws, saved.Tail);
        }

        _fitN = 0;
        _fit = 1;
    }
}
