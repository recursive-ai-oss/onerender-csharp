namespace OneRender.Text;

/// <summary>One cluster of a shaped run: the characters it covers and the glyphs that draw them. Clusters are listed in display order.</summary>
public readonly struct GlyphCluster
{
    internal GlyphCluster(int textStart, int textLength, int glyphStart, int glyphCount, float advance, bool missing)
    {
        TextStart = textStart;
        TextLength = textLength;
        GlyphStart = glyphStart;
        GlyphCount = glyphCount;
        Advance = advance;
        HasMissingGlyph = missing;
    }

    /// <summary>The UTF-16 offset of the cluster's first character in <see cref="ShapedText.Text"/>.</summary>
    public int TextStart { get; }

    /// <summary>The number of UTF-16 code units the cluster covers. A ligature covers several characters with one glyph; a character the font splits covers one with several.</summary>
    public int TextLength { get; }

    /// <summary>The index of the cluster's first glyph in the run's glyph arrays.</summary>
    public int GlyphStart { get; }

    /// <summary>The number of glyphs; 0 for a character that draws nothing (for example a joiner).</summary>
    public int GlyphCount { get; }

    /// <summary>The cluster's width in CSS pixels: the sum of its glyph advances.</summary>
    public float Advance { get; }

    /// <summary>True when the face has no glyph for a character of the cluster and the glyph drawn is the face's missing-glyph shape.</summary>
    public bool HasMissingGlyph { get; }
}

/// <summary>A stretch of a shaped run drawn with one face. Display order.</summary>
public readonly struct ShapedTextSegment
{
    internal ShapedTextSegment(ResolvedFace face, int glyphStart, int glyphCount, int textStart, int textLength, int clusterStart, int clusterCount, float advance, bool upright = false, float sizeScale = 1)
    {
        IsUpright = upright;
        SizeScale = sizeScale;
        Face = face;
        GlyphStart = glyphStart;
        GlyphCount = glyphCount;
        TextStart = textStart;
        TextLength = textLength;
        ClusterStart = clusterStart;
        ClusterCount = clusterCount;
        Advance = advance;
    }

    /// <summary>The factor <c>font-size-adjust</c> scales the run's size by for this face; 1 when there is none.</summary>
    public float SizeScale { get; }

    /// <summary>The face, with the synthetic bold and slant flags for the painter.</summary>
    public ResolvedFace Face { get; }

    /// <summary>The first glyph in the run's glyph arrays.</summary>
    public int GlyphStart { get; }

    /// <summary>The number of glyphs.</summary>
    public int GlyphCount { get; }

    /// <summary>The first character in <see cref="ShapedText.Text"/> (logical order, whatever the direction).</summary>
    public int TextStart { get; }

    /// <summary>The number of UTF-16 code units.</summary>
    public int TextLength { get; }

    /// <summary>The index of the first cluster in <see cref="ShapedText.Clusters"/>.</summary>
    public int ClusterStart { get; }

    /// <summary>The number of clusters.</summary>
    public int ClusterCount { get; }

    /// <summary>The width in CSS pixels. For an upright stretch (see <see cref="IsUpright"/>) the distance it takes along the line.</summary>
    public float Advance { get; }

    /// <summary>
    /// True when the stretch stands upright in a vertical line (<see cref="VerticalTextMode"/>): shaped for a column, its glyph advances are
    /// the font's vertical advances, <see cref="ShapedText.X"/> is the glyph origin's distance along the line and <see cref="ShapedText.Y"/> its
    /// distance from the line's centre toward the block-end side of the turned line (the glyph's origin x from the centre).
    /// </summary>
    public bool IsUpright { get; }
}

/// <summary>
/// Text shaped in one direction at one size: glyph ids with positions, the cluster map back to the source text and the face
/// of each stretch. Everything is in display order (left to right on screen), so a right-to-left run lists its last character
/// first. Positions are in CSS pixels from the run's origin: x runs right, y runs down from the baseline.
/// </summary>
/// <remarks>
/// A run from <see cref="TextShaper.Shape(System.ReadOnlySpan{char}, OneRender.Text.FontRequest, bool, OneRender.Text.VerticalTextMode)"/> is shared by the shaper's cache and must not be kept past the shaper's life or
/// changed. A run filled by <see cref="TextShaper.ShapeInto(OneRender.Text.ShapedText, System.ReadOnlySpan{char}, OneRender.Text.FontRequest, bool, OneRender.Text.VerticalTextMode)"/> belongs to the caller and is replaced by the next call with it.
/// </remarks>
public sealed class ShapedText
{
    private char[] _text = [];
    private int _textLength;
    private int[] _glyphIds = [];
    private float[] _x = [];
    private float[] _xOffset = [];
    private float[] _y = [];
    private float[] _advance = [];
    private int[] _cluster = [];
    private int _glyphCount;
    private GlyphCluster[] _clusters = [];
    private int _clusterCount;
    private ShapedTextSegment[] _segments = [];
    private int _segmentCount;

    /// <summary>Creates an empty run. Fill it with <see cref="TextShaper.ShapeInto(OneRender.Text.ShapedText, System.ReadOnlySpan{char}, OneRender.Text.FontRequest, bool, OneRender.Text.VerticalTextMode)"/>.</summary>
    public ShapedText()
    {
    }

    /// <summary>The source text, as given to the shaper.</summary>
    public ReadOnlySpan<char> Text => new(_text, 0, _textLength);

    /// <summary>The font size in CSS pixels the run was shaped at.</summary>
    public float Size { get; private set; }

    /// <summary>Whether the run is right to left.</summary>
    public bool RightToLeft { get; private set; }

    /// <summary>The total advance width in CSS pixels.</summary>
    public float Width { get; private set; }

    /// <summary>The number of glyphs.</summary>
    public int GlyphCount => _glyphCount;

    /// <summary>The OpenType glyph id of each glyph, in the face of its segment.</summary>
    public ReadOnlySpan<int> GlyphIds => new(_glyphIds, 0, _glyphCount);

    /// <summary>Where each glyph's origin lies along the baseline: the pen position plus the glyph's own x offset.</summary>
    public ReadOnlySpan<float> X => new(_x, 0, _glyphCount);

    /// <summary>The horizontal offset of each glyph from its pen position, as the font gave it (<see cref="X"/> is the pen position plus this, summed in single precision).</summary>
    public ReadOnlySpan<float> Offsets => new(_xOffset, 0, _glyphCount);

    /// <summary>Each glyph's vertical offset from the baseline, positive downward (mark placement, superscript glyphs).</summary>
    public ReadOnlySpan<float> Y => new(_y, 0, _glyphCount);

    /// <summary>How far the pen moves after each glyph.</summary>
    public ReadOnlySpan<float> Advances => new(_advance, 0, _glyphCount);

    /// <summary>For each glyph, the UTF-16 offset in <see cref="Text"/> of the first character of its cluster.</summary>
    public ReadOnlySpan<int> GlyphClusters => new(_cluster, 0, _glyphCount);

    /// <summary>The clusters in display order.</summary>
    public ReadOnlySpan<GlyphCluster> Clusters => new(_clusters, 0, _clusterCount);

    /// <summary>The stretches drawn with one face each, in display order. They cover all glyphs and clusters.</summary>
    public ReadOnlySpan<ShapedTextSegment> Segments => new(_segments, 0, _segmentCount);

    /// <summary>The number of clusters that have no glyph in any face (drawn with a missing-glyph shape).</summary>
    public int MissingGlyphCount { get; private set; }

    /// <summary>
    /// The first missing glyph of the run, with the package that would cover it; null when none is missing. The same value is recorded
    /// once in <see cref="FontCatalog.Diagnostics"/>.
    /// </summary>
    public TextDiagnostic? FirstMissingGlyph { get; private set; }

    internal int ClusterCountInternal => _clusterCount;

    internal void Begin(ReadOnlySpan<char> text, float size, bool rightToLeft)
    {
        if (_text.Length < text.Length)
        {
            _text = new char[Grow(text.Length, 16)];
        }

        text.CopyTo(_text);
        _textLength = text.Length;
        Reserve(text.Length);
        Size = size;
        RightToLeft = rightToLeft;
        Width = 0;
        _glyphCount = 0;
        _clusterCount = 0;
        _segmentCount = 0;
        MissingGlyphCount = 0;
        FirstMissingGlyph = null;
    }

    // Most text gives at most a glyph and a cluster a character, so a run is sized once here instead of doubling while it is shaped. A new
    // run gets just what the text needs, for it may be kept; a run used again grows by powers of two, so repeated use settles.
    private void Reserve(int characters)
    {
        if (characters > _glyphIds.Length)
        {
            ResizeGlyphs(_glyphIds.Length == 0 ? characters : Grow(characters, 16));
        }

        if (characters > _clusters.Length)
        {
            Array.Resize(ref _clusters, _clusters.Length == 0 ? characters : Grow(characters, 8));
        }
    }

    private void ResizeGlyphs(int n)
    {
        Array.Resize(ref _glyphIds, n);
        Array.Resize(ref _x, n);
        Array.Resize(ref _xOffset, n);
        Array.Resize(ref _y, n);
        Array.Resize(ref _advance, n);
        Array.Resize(ref _cluster, n);
    }

    internal void AddGlyph(int glyphId, float advance, float xOffset, float yOffset, int clusterStart)
    {
        if (_glyphCount == _glyphIds.Length)
        {
            ResizeGlyphs(Grow(_glyphCount + 1, 16));
        }

        _glyphIds[_glyphCount] = glyphId;
        _x[_glyphCount] = xOffset;
        _xOffset[_glyphCount] = xOffset;
        _y[_glyphCount] = yOffset;
        _advance[_glyphCount] = advance;
        _cluster[_glyphCount] = clusterStart;
        _glyphCount++;
    }

    internal void AddCluster(int textStart, int textLength, int glyphStart, int glyphCount, float advance, bool missing)
    {
        if (_clusterCount == _clusters.Length)
        {
            Array.Resize(ref _clusters, Grow(_clusterCount + 1, 8));
        }

        _clusters[_clusterCount++] = new GlyphCluster(textStart, textLength, glyphStart, glyphCount, advance, missing);
    }

    internal void AddSegment(ResolvedFace face, int glyphStart, int glyphCount, int textStart, int textLength, int clusterStart, int clusterCount, float advance, bool upright = false, float sizeScale = 1)
    {
        if (_segmentCount == _segments.Length)
        {
            Array.Resize(ref _segments, Grow(_segmentCount + 1, 4));
        }

        _segments[_segmentCount++] = new ShapedTextSegment(face, glyphStart, glyphCount, textStart, textLength, clusterStart, clusterCount, advance, upright, sizeScale);
    }

    internal void NoteMissing(in TextDiagnostic diagnostic)
    {
        MissingGlyphCount++;
        FirstMissingGlyph ??= diagnostic;
    }

    // Turns the logical-order arrays into display order, then places the glyphs: x becomes the pen position plus the glyph's offset.
    internal void Finish(bool reverse)
    {
        int n = _glyphCount;
        int c = _clusterCount;
        int s = _segmentCount;
        if (reverse)
        {
            Array.Reverse(_glyphIds, 0, n);
            Array.Reverse(_x, 0, n);
            Array.Reverse(_xOffset, 0, n);
            Array.Reverse(_y, 0, n);
            Array.Reverse(_advance, 0, n);
            Array.Reverse(_cluster, 0, n);
            Array.Reverse(_clusters, 0, c);
            for (int i = 0; i < c; i++)
            {
                GlyphCluster k = _clusters[i];
                _clusters[i] = new GlyphCluster(k.TextStart, k.TextLength, n - (k.GlyphStart + k.GlyphCount), k.GlyphCount, k.Advance, k.HasMissingGlyph);
            }

            Array.Reverse(_segments, 0, s);
            for (int i = 0; i < s; i++)
            {
                ShapedTextSegment g = _segments[i];
                _segments[i] = new ShapedTextSegment(g.Face, n - (g.GlyphStart + g.GlyphCount), g.GlyphCount, g.TextStart, g.TextLength, c - (g.ClusterStart + g.ClusterCount), g.ClusterCount, g.Advance, g.IsUpright, g.SizeScale);
            }
        }

        float pen = 0;
        for (int i = 0; i < n; i++)
        {
            _x[i] += pen;
            pen += _advance[i];
        }

        Width = pen;
    }

    // Adds the glyphs of a run that was shaped for the text at `textOffset` of this one (in the same direction, left to right), drawn at
    // `scale` times this run's size. The part's glyph offsets and advances are already in the size it was shaped at.
    internal void AppendFrom(ShapedText part, int textOffset, float scale)
    {
        int glyphBase = _glyphCount, clusterBase = _clusterCount;
        for (int g = 0; g < part._glyphCount; g++)
        {
            AddGlyph(part._glyphIds[g], part._advance[g], part._xOffset[g], part._y[g], part._cluster[g] + textOffset);
        }

        for (int c = 0; c < part._clusterCount; c++)
        {
            GlyphCluster k = part._clusters[c];
            AddCluster(k.TextStart + textOffset, k.TextLength, k.GlyphStart + glyphBase, k.GlyphCount, k.Advance, k.HasMissingGlyph);
        }

        for (int i = 0; i < part._segmentCount; i++)
        {
            ShapedTextSegment g = part._segments[i];
            AddSegment(g.Face, g.GlyphStart + glyphBase, g.GlyphCount, g.TextStart + textOffset, g.TextLength, g.ClusterStart + clusterBase, g.ClusterCount, g.Advance, g.IsUpright, g.SizeScale * scale);
        }

        MissingGlyphCount += part.MissingGlyphCount;
        FirstMissingGlyph ??= part.FirstMissingGlyph;
    }

    /// <summary>
    /// Makes the run take no room: every advance and pen position becomes 0. Text of <c>font-size: 0</c> is shaped at the smallest size a
    /// request allows, which would leave it a sliver of width, but CSS Fonts 4 §2.5 gives it none.
    /// </summary>
    /// <summary>Moves every glyph down by <paramref name="dy"/> (up when negative).</summary>
    internal void ShiftY(float dy)
    {
        for (int i = 0; i < _glyphCount; i++)
        {
            _y[i] += dy;
        }
    }

    internal void ZeroAdvances()
    {
        Array.Clear(_x, 0, _glyphCount);
        Array.Clear(_xOffset, 0, _glyphCount);
        Array.Clear(_advance, 0, _glyphCount);
        for (int i = 0; i < _clusterCount; i++)
        {
            GlyphCluster k = _clusters[i];
            _clusters[i] = new GlyphCluster(k.TextStart, k.TextLength, k.GlyphStart, k.GlyphCount, 0f, k.HasMissingGlyph);
        }

        for (int i = 0; i < _segmentCount; i++)
        {
            ShapedTextSegment g = _segments[i];
            _segments[i] = new ShapedTextSegment(g.Face, g.GlyphStart, g.GlyphCount, g.TextStart, g.TextLength, g.ClusterStart, g.ClusterCount, 0f, g.IsUpright, g.SizeScale);
        }

        Width = 0;
    }

    /// <summary>
    /// The part of this run that shapes the source characters <paramref name="textStart"/> up to <paramref name="textEnd"/>, as a run of its
    /// own over <paramref name="pieceText"/> (those characters). A run shaped with neighbouring text around it keeps the joining and
    /// contextual forms the neighbours give; the piece keeps them while the caller lays it out apart from them. Null when a cluster
    /// crosses either edge (a ligature spanning the boundary) or a glyph of the piece is missing.
    /// </summary>
    internal ShapedText? Slice(int textStart, int textEnd, ReadOnlySpan<char> pieceText, bool allowJoiners = false)
    {
        if (pieceText.Length != textEnd - textStart || MissingGlyphCount > 0)
        {
            return null;
        }

        int covered = 0;
        for (int c = 0; c < _clusterCount; c++)
        {
            GlyphCluster k = _clusters[c];
            int kEnd = k.TextStart + k.TextLength;
            if (k.TextStart >= textStart && kEnd <= textEnd)
            {
                covered += k.TextLength;
            }
            else if (k.TextStart < textEnd && kEnd > textStart)
            {
                // A cluster that reaches past the piece only by zero width joiners (put there to give the piece its joining forms) still
                // belongs to it, cut to the piece's own characters.
                if (!allowJoiners || !OnlyJoinersOutside(k, textStart, textEnd))
                {
                    return null;
                }

                covered += Math.Min(kEnd, textEnd) - Math.Max(k.TextStart, textStart);
            }
            else if (allowJoiners && k.TextLength == 1 && _text[k.TextStart] == '\u200D')
            {
                continue;
            }
        }

        if (covered != pieceText.Length)
        {
            return null;
        }

        var piece = new ShapedText();
        piece.Begin(pieceText, Size, RightToLeft);
        int segGlyphStart = 0, segClusterStart = 0, segMin = 0, segMax = 0;
        float segAdvance = 0;
        int srcSeg = -1;
        for (int c = 0; c < _clusterCount; c++)
        {
            GlyphCluster k = _clusters[c];
            int cs = Math.Max(k.TextStart, textStart), ce = Math.Min(k.TextStart + k.TextLength, textEnd);
            if (cs >= ce)
            {
                continue;
            }

            int seg = 0;
            while (seg < _segmentCount - 1 && c >= _segments[seg].ClusterStart + _segments[seg].ClusterCount)
            {
                seg++;
            }

            if (seg != srcSeg)
            {
                if (srcSeg >= 0)
                {
                    ShapedTextSegment g = _segments[srcSeg];
                    piece.AddSegment(g.Face, segGlyphStart, piece._glyphCount - segGlyphStart, segMin, segMax - segMin, segClusterStart, piece._clusterCount - segClusterStart, segAdvance, g.IsUpright, g.SizeScale);
                }

                srcSeg = seg;
                segGlyphStart = piece._glyphCount;
                segClusterStart = piece._clusterCount;
                segMin = int.MaxValue;
                segMax = 0;
                segAdvance = 0;
            }

            int newGlyphStart = piece._glyphCount;
            for (int g = k.GlyphStart; g < k.GlyphStart + k.GlyphCount; g++)
            {
                piece.AddGlyph(_glyphIds[g], _advance[g], _xOffset[g], _y[g], cs - textStart);
                segAdvance += _advance[g];
            }

            piece.AddCluster(cs - textStart, ce - cs, newGlyphStart, k.GlyphCount, k.Advance, k.HasMissingGlyph);
            segMin = Math.Min(segMin, cs - textStart);
            segMax = Math.Max(segMax, ce - textStart);
        }

        if (srcSeg >= 0)
        {
            ShapedTextSegment g = _segments[srcSeg];
            piece.AddSegment(g.Face, segGlyphStart, piece._glyphCount - segGlyphStart, segMin, segMax - segMin, segClusterStart, piece._clusterCount - segClusterStart, segAdvance, g.IsUpright, g.SizeScale);
        }

        piece.Finish(false);
        return piece;
    }

    private bool OnlyJoinersOutside(GlyphCluster k, int textStart, int textEnd)
    {
        for (int i = k.TextStart; i < k.TextStart + k.TextLength; i++)
        {
            if ((i < textStart || i >= textEnd) && _text[i] != '\u200D')
            {
                return false;
            }
        }

        return true;
    }

    private static int Grow(int needed, int min)
    {
        int size = Math.Max(min, needed);
        // Round up to a power of two so repeated reuse settles on one size.
        size--;
        size |= size >> 1;
        size |= size >> 2;
        size |= size >> 4;
        size |= size >> 8;
        size |= size >> 16;
        return size + 1;
    }
}
