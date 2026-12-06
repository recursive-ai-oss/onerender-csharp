using OneFont;

namespace OneRender.Painting;

/// <summary>
/// Finds where a glyph's ink lies inside a band of the glyph's own x axis, as intervals of its y axis: the transpose of what OneFont
/// answers for a horizontal band. Upright glyphs in vertical text need it, because their underline is a vertical line crossing the
/// glyph. Curves are flattened into short segments; ink is the nonzero-winding fill, found on three scanlines of the band, plus the
/// footprint of every outline segment inside the band, so thin strokes and glyph edges that only graze a scanline are not missed.
/// </summary>
internal sealed class GlyphColumnInk : IOutlineSink
{
    private const int MaxIntervals = 64;
    private const int QuadSteps = 8;
    private const int CubicSteps = 12;

    private float[] _seg = new float[256]; // x0 y0 x1 y1 per segment
    private int _segCount;
    private float _startX, _startY, _curX, _curY;
    private bool _open;
    private readonly float[] _cross = new float[128];
    private readonly sbyte[] _crossDir = new sbyte[128];
    private readonly float[] _iv = new float[MaxIntervals * 2 + 16];

    /// <summary>The y intervals (font units, y up, ascending, merged) of the ink inside the x band <paramref name="lo"/> to <paramref name="hi"/>.</summary>
    /// <returns>The number of floats written to <paramref name="result"/>: twice the interval count.</returns>
    public int Intercepts(GlyphOutline outline, float lo, float hi, Span<float> result)
    {
        _segCount = 0;
        _open = false;
        outline.Write(this);
        Close();
        if (!(hi > lo) || _segCount == 0)
        {
            return 0;
        }

        int n = 0;
        float mid = (lo + hi) * 0.5f;
        n = Scan(lo, n);
        n = Scan(mid, n);
        n = Scan(hi - ((hi - lo) * 1e-3f), n);
        for (int i = 0; i < _segCount && n + 2 <= _iv.Length; i++)
        {
            float x0 = _seg[i * 4], y0 = _seg[(i * 4) + 1], x1 = _seg[(i * 4) + 2], y1 = _seg[(i * 4) + 3];
            float xa = Math.Min(x0, x1), xb = Math.Max(x0, x1);
            if (xb <= lo || xa >= hi)
            {
                continue;
            }

            // The part of the segment inside the band.
            float ta = 0, tb = 1;
            if (x1 != x0)
            {
                float t1 = (lo - x0) / (x1 - x0), t2 = (hi - x0) / (x1 - x0);
                ta = Math.Clamp(Math.Min(t1, t2), 0f, 1f);
                tb = Math.Clamp(Math.Max(t1, t2), 0f, 1f);
            }

            float ya = y0 + ((y1 - y0) * ta), yb = y0 + ((y1 - y0) * tb);
            _iv[n++] = Math.Min(ya, yb);
            _iv[n++] = Math.Max(ya, yb);
        }

        // Merge: sort the pairs by start (insertion sort, the count is small) and join the overlapping ones.
        for (int i = 2; i < n; i += 2)
        {
            float a = _iv[i], b = _iv[i + 1];
            int j = i - 2;
            while (j >= 0 && _iv[j] > a)
            {
                _iv[j + 2] = _iv[j];
                _iv[j + 3] = _iv[j + 1];
                j -= 2;
            }

            _iv[j + 2] = a;
            _iv[j + 3] = b;
        }

        int w = 0;
        for (int i = 0; i < n; i += 2)
        {
            if (w > 0 && _iv[i] <= _iv[w - 1])
            {
                _iv[w - 1] = Math.Max(_iv[w - 1], _iv[i + 1]);
            }
            else
            {
                _iv[w++] = _iv[i];
                _iv[w++] = _iv[i + 1];
            }
        }

        int count = Math.Min(w, Math.Min(MaxIntervals * 2, result.Length & ~1));
        for (int i = 0; i < count; i++)
        {
            result[i] = _iv[i];
        }

        return count;
    }

    private int Scan(float s, int n)
    {
        int c = 0;
        for (int i = 0; i < _segCount && c < _cross.Length; i++)
        {
            float x0 = _seg[i * 4], y0 = _seg[(i * 4) + 1], x1 = _seg[(i * 4) + 2], y1 = _seg[(i * 4) + 3];
            bool up = x0 <= s && x1 > s;
            bool down = x1 <= s && x0 > s;
            if (!up && !down)
            {
                continue;
            }

            float y = y0 + ((y1 - y0) * ((s - x0) / (x1 - x0)));
            int k = c++;
            while (k > 0 && _cross[k - 1] > y)
            {
                _cross[k] = _cross[k - 1];
                _crossDir[k] = _crossDir[k - 1];
                k--;
            }

            _cross[k] = y;
            _crossDir[k] = (sbyte)(up ? 1 : -1);
        }

        int winding = 0;
        for (int i = 0; i < c && n + 2 <= _iv.Length; i++)
        {
            int before = winding;
            winding += _crossDir[i];
            if (before == 0 && winding != 0)
            {
                _iv[n] = _cross[i];
            }
            else if (before != 0 && winding == 0)
            {
                _iv[n + 1] = _cross[i];
                n += 2;
            }
        }

        return n;
    }

    private void Add(float x0, float y0, float x1, float y1)
    {
        if (_segCount * 4 + 4 > _seg.Length)
        {
            if (_seg.Length >= 1 << 16)
            {
                return; // an outline this large is not drawn with skipped ink
            }

            Array.Resize(ref _seg, _seg.Length * 2);
        }

        int o = _segCount * 4;
        _seg[o] = x0;
        _seg[o + 1] = y0;
        _seg[o + 2] = x1;
        _seg[o + 3] = y1;
        _segCount++;
    }

    private void Close()
    {
        if (_open && (_curX != _startX || _curY != _startY))
        {
            Add(_curX, _curY, _startX, _startY);
        }

        _curX = _startX;
        _curY = _startY;
    }

    void IOutlineSink.MoveTo(float x, float y)
    {
        Close();
        _startX = _curX = x;
        _startY = _curY = y;
        _open = true;
    }

    void IOutlineSink.LineTo(float x, float y)
    {
        Add(_curX, _curY, x, y);
        _curX = x;
        _curY = y;
    }

    void IOutlineSink.QuadTo(float cx, float cy, float x, float y)
    {
        float px = _curX, py = _curY;
        for (int i = 1; i <= QuadSteps; i++)
        {
            float t = i / (float)QuadSteps, u = 1 - t;
            float qx = (u * u * px) + (2 * u * t * cx) + (t * t * x);
            float qy = (u * u * py) + (2 * u * t * cy) + (t * t * y);
            Add(_curX, _curY, qx, qy);
            _curX = qx;
            _curY = qy;
        }
    }

    void IOutlineSink.CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
    {
        float px = _curX, py = _curY;
        for (int i = 1; i <= CubicSteps; i++)
        {
            float t = i / (float)CubicSteps, u = 1 - t;
            float b0 = u * u * u, b1 = 3 * u * u * t, b2 = 3 * u * t * t, b3 = t * t * t;
            float qx = (b0 * px) + (b1 * c1x) + (b2 * c2x) + (b3 * x);
            float qy = (b0 * py) + (b1 * c1y) + (b2 * c2y) + (b3 * y);
            Add(_curX, _curY, qx, qy);
            _curX = qx;
            _curY = qy;
        }
    }

    void IOutlineSink.Close() => Close();
}
