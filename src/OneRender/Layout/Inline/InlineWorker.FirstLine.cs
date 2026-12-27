using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Layout;

// ::first-line (CSS2 section 5.12.1). The box tree holds, for every box on a container's first-line path, a twin carrying the first-line
// style. Line layout starts with the twins in place of their boxes, so the first line is measured, broken and painted with the first-line
// style, and puts the normal boxes back for the rest of the paragraph once the first line is done.
internal sealed partial class InlineWorker
{
    private bool _flOn;
    private int _flRoot = -1;
    private Elem[] _rawNormal = new Elem[32];

    private void BeginFirstLine()
    {
        _flOn = false;
        _flRoot = -1;
        int root = _boxes.TwinOf(_container.Index);
        if (root < 0)
        {
            return;
        }

        if (_rawNormal.Length < _rawN)
        {
            _rawNormal = new Elem[Math.Max(_rawN, _rawNormal.Length * 2)];
        }

        Array.Copy(_raw, _rawNormal, _rawN);
        for (int i = 0; i < _rawN; i++)
        {
            ref Elem e = ref _raw[i];
            // An atomic inline keeps its own box: its inside is laid out from the box's children, which a twin does not carry.
            int tb = e.Kind == EK.Atomic ? -1 : _boxes.TwinOf(e.Box);
            if (tb >= 0)
            {
                if (e.Kind == EK.Open)
                {
                    _bdepth[tb] = _bdepth[e.Box];
                }

                e.Box = tb;
                RefreshEdge(ref e);
            }

            int to = e.Owner == _container.Index ? -1 : _boxes.TwinOf(e.Owner);
            if (to >= 0)
            {
                _bdepth[to] = _bdepth[e.Owner];
                e.Owner = to;
            }
        }

        _flRoot = root;
        _flOn = true;
    }

    // The margin, border and padding of an inline box's start or end edge, read again from the style the box has now: with a first-line
    // style an `em` there is relative to the first-line font size (CSS Pseudo-Elements 4 section 2.1).
    private void RefreshEdge(ref Elem e)
    {
        if (e.Kind is not (EK.Open or EK.Close) || (e.Flags & EF.NoEdge) != 0)
        {
            return;
        }

        ref readonly ComputedValues v = ref V(e.Box);
        bool rtl = v.Direction == DirectionKind.Rtl;
        double bw = _layout ? _availW : 0;
        bool left = (e.Kind == EK.Open) != rtl;
        double margin = Edge(left ? v.MarginLeft : v.MarginRight, bw);
        double inner = (left ? v.BorderLeftWidth : v.BorderRightWidth) + Math.Max(0, Edge(left ? v.PaddingLeft : v.PaddingRight, bw));
        e.Outer = margin;
        e.W = margin + inner;
    }

    // Puts the normal boxes and their shaping back for everything after the first line, which ended before cluster `c` of element `e`.
    private void EndFirstLine(ref int e, ref int c)
    {
        _flOn = false;
        int from = e;
        if (c > 0 && e < _elN && _el[e].Kind == EK.Text && (_el[e].Flags & EF.Rtl) == 0)
        {
            // The line ended inside a text: the rest of it starts a new element, shaped with the normal style.
            ShapedText st = _shaped[e]!;
            int off = c < st.Clusters.Length ? st.Clusters[c].TextStart : _el[e].Len;
            ref Elem el = ref _el[e];
            el.Start += off;
            el.Len -= off;
            c = 0;
            if (el.Len <= 0)
            {
                from = ++e;
            }
        }
        else if (c > 0)
        {
            return; // right-to-left runs keep the first-line style to their end
        }

        for (int k = from; k < _elN; k++)
        {
            ref Elem el = ref _el[k];
            int b = _boxes.CanonicalOf(el.Box);
            if (el.Kind == EK.Text && V(el.Box).FontSize is > 0 and var lineSize)
            {
                // The automatic space is a share of the font size (CSS Text 4 section 8.4), measured above with the first line's.
                float ratio = (float)(V(b).FontSize / lineSize);
                for (int p = el.Start; p < el.Start + el.Len; p++)
                {
                    _asp[p] *= ratio;
                }
            }

            el.Box = b;
            el.Owner = _boxes.CanonicalOf(el.Owner);
            RefreshEdge(ref el);
            if (el.Kind == EK.Text && el.Len > 0)
            {
                ref readonly ComputedValues v = ref V(b);
                TextStyleFlags(in v, out EF baseFlags, out double ls, out double ws);
                bool rtl = (el.Flags & EF.Rtl) != 0;
                el.Ls = ls;
                el.Ws = ws;
                el.Flags = baseFlags | (rtl ? EF.Rtl : EF.None);
                _shaped[k] = _fonts.Shape(_t.AsSpan(el.Start, el.Len), in v, rtl);
            }
        }

        ComputeTails(Math.Max(0, from - 1));
    }
}
