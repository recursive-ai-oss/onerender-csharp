using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Layout;

// One layout places the same paragraph many times: flex and grid measure before they place, and scrollbars repeat the whole pass. What
// collecting and preparing a paragraph gives follows from the box tree and the fonts alone when it holds only text and inline boxes with
// absolute edges, so it is kept for the length of the layout. Placing the lines of such a paragraph only reads it (what line breaking and
// emitting write belongs to atomic inlines, floats and first lines, none of which it has), so the worker borrows the kept arrays.
internal sealed partial class InlineWorker
{
    // Set by Collect when the paragraph holds something the block layout places (an atomic inline, a float, a positioned box) or an edge
    // that depends on the room given.
    private bool _widthBound;

    // The worker's own arrays while it borrows a kept paragraph's.
    private PreparedParagraph? _own;
    private bool _borrowing;

    internal Dictionary<int, PreparedParagraph>? Prepared { get; set; }

    private bool TryLoadPrepared()
    {
        if (Prepared is null || !Prepared.TryGetValue(_container.Index, out PreparedParagraph? p) || p.Edits != _boxes.StyleEdits)
        {
            return false;
        }

        _own ??= new PreparedParagraph();
        _own.T = _t;
        _own.Src = _src;
        _own.Cf = _cf;
        _own.Asp = _asp;
        _own.Lv = _lv;
        _own.Opp = _opp;
        _own.Soft = _soft;
        _own.Gs = _gs;
        _own.ParaRtl = _paraRtl;
        _own.El = _el;
        _own.Shaped = _shaped;
        _borrowing = true;

        _n = p.Chars;
        _t = p.T;
        _src = p.Src;
        _cf = p.Cf;
        _asp = p.Asp;
        _lv = p.Lv;
        _opp = p.Opp;
        _soft = p.Soft;
        _gs = p.Gs;
        _paraRtl = p.ParaRtl;
        _el = p.El;
        _shaped = p.Shaped;
        _rawN = p.Raws;
        _elN = p.Elems;
        _paraLevel = p.ParaLevel;
        _bdepth[_container.Index] = 0;
        for (int i = 0; i < p.Boxes.Length; i++)
        {
            _bdepth[p.Boxes[i]] = p.Depths[i];
        }

        return true;
    }

    private void ReturnBorrowed()
    {
        if (!_borrowing)
        {
            return;
        }

        _borrowing = false;
        PreparedParagraph own = _own!;
        _t = own.T;
        _src = own.Src;
        _cf = own.Cf;
        _asp = own.Asp;
        _lv = own.Lv;
        _opp = own.Opp;
        _soft = own.Soft;
        _gs = own.Gs;
        _paraRtl = own.ParaRtl;
        _el = own.El;
        _shaped = own.Shaped;
    }

    private void SavePrepared()
    {
        if (Prepared is null || _widthBound || _shyBox.Count != 0 || _wstN != 0 || _hasMarkerEnd || _boxes.TwinOf(_container.Index) >= 0)
        {
            return;
        }

        int open = 0;
        for (int i = 0; i < _rawN; i++)
        {
            open += _raw[i].Kind == EK.Open ? 1 : 0;
        }

        var p = new PreparedParagraph
        {
            Edits = _boxes.StyleEdits,
            Chars = _n,
            T = _t.AsSpan(0, _n + 1).ToArray(),
            Src = _src.AsSpan(0, _n + 1).ToArray(),
            Cf = _cf.AsSpan(0, _n + 1).ToArray(),
            Asp = _asp.AsSpan(0, _n + 1).ToArray(),
            Lv = _lv.AsSpan(0, _n + 1).ToArray(),
            Opp = _opp.AsSpan(0, _n + 1).ToArray(),
            Soft = _soft.AsSpan(0, _n + 1).ToArray(),
            Gs = _gs.AsSpan(0, _n + 1).ToArray(),
            // Only a plaintext paragraph reads these.
            ParaRtl = _container.Values.UnicodeBidi == Style.UnicodeBidiKind.Plaintext ? _paraRtl.AsSpan(0, Math.Min(_n, _paraRtl.Length)).ToArray() : [],
            El = _el.AsSpan(0, _elN).ToArray(),
            Shaped = _shaped.AsSpan(0, _elN).ToArray(),
            Raws = _rawN,
            Elems = _elN,
            ParaLevel = _paraLevel,
            Boxes = new int[open],
            Depths = new int[open],
        };
        for (int i = 0, k = 0; i < _rawN; i++)
        {
            if (_raw[i].Kind == EK.Open)
            {
                p.Boxes[k] = _raw[i].Box;
                p.Depths[k++] = _bdepth[_raw[i].Box];
            }
        }

        Prepared[_container.Index] = p;
    }

    internal sealed class PreparedParagraph
    {
        public int Edits, Chars, Raws, Elems, ParaLevel;
        public char[] T = [];
        public int[] Src = [], Boxes = [], Depths = [];
        public float[] Asp = [];
        public byte[] Cf = [], Lv = [], Opp = [], Soft = [], Gs = [];
        public bool[] ParaRtl = [];
        public Elem[] El = [];
        public ShapedText?[] Shaped = [];
    }
}
