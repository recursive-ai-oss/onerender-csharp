using System.Numerics;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Painting;

// Transforms, filters, clip-path, masks, blending and inline SVG. The scopes of one element nest, outermost first:
//   transform > group (opacity, blend mode, isolation) > mask > clip-path > filter > the element's own painting
// which is the order Filter Effects 1 §3 and Masking 1 §5 give (filter, then clip, then mask, then opacity).
public sealed partial class Painter
{
    private const byte FxTransform = 1;
    private const byte FxMask = 2;
    private const byte FxClip = 4;
    private const byte FxFilter = 8;
    private const byte FxHidden = 16;

    private const int PartTransform = 20;
    private const int PartMask = 21;
    private const int PartMaskLayer = 22;
    private const int PartClipPath = 23;
    private const int PartFilter = 24;
    private const int PartBackdrop = 25;
    private const int PartHidden = 26;
    private const int PartSvg = 27;
    private const int PartHostScope = 32;
    private const int PartClipProperty = 35;
    private const int PartClampClip = 47;

    private FilterOp[] _ops = new FilterOp[DisplayList.MaxFilterOps];
    private readonly List<FilterReference> _filterRefs = [];
    private readonly PathBuffer _fxPath = new();
    private readonly PathBuffer _scratchPath = new();
    private bool _clipViaMask;

    // ------------------------------------------------------------------ transform

    // Pushes the box's transform (and the parent's perspective) and, first, its backdrop filter. Returns the Fx bit.
    private byte EnterTransform(int f, in ComputedValues v)
    {
        byte fx = 0;
        if (v.CreatesTransformContext || ParentHasPerspective(f))
        {
            bool has = ComputeBoxMatrix(f, in v, out Matrix4x4 m);
            // Inside another projection the list drops this matrix's perspective (see DisplayList.PushTransform3D), so it is planar there too.
            bool planar = !(m.M14 != 0f || m.M24 != 0f) || _list.IsInsideProjection;
            if (has && (!MatrixFitsList(in m, planar) || (planar && !(m.M44 > 0f))))
            {
                // Without perspective the plane maps with a constant w; a w at or below zero puts it behind the viewer, so nothing is drawn.
                // A matrix the list cannot store (a non-finite or beyond-1e9 entry, as a scale of 5 on a box a billion pixels wide gives)
                // maps the box to coordinates no device can show: it is not drawn either, instead of failing the paint.
                _list.PushClipRect(Id2(f, PartHidden, 0), RectF.Empty);
                _scopes++;
                return FxHidden;
            }

            if (has && ScopeRoom(1))
            {
                if (m.M14 != 0f || m.M24 != 0f)
                {
                    Diagnostics.Add(DiagnosticKind.Unsupported, "transform-style: preserve-3d is flattened; perspective projects each element on its own plane");
                }

                ItemId tid = Id2(f, PartTransform, 0);
                _list.PushTransform3D(tid, m);
                _scopes++;
                fx |= FxTransform;
                if (v.AnimatesTransform)
                {
                    // The host may patch this matrix in place while an animation runs (see PatchAnimated).
                    AddAnimEntry(PatchAnimTransformKind, f, tid);
                    _patch[_patchCount - 1].LastX = m.M14 != 0f || m.M24 != 0f ? 1f : 0f;
                }

                if (v.BackfaceHidden && TransformGeometry.FacesAway(in m, new RectF(C(_absX[f]), C(_absY[f]), C(_tree.BorderBoxOf(f).Width), C(_tree.BorderBoxOf(f).Height))) && _scopes < MaxScopes)
                {
                    // Transforms 2 §11: a box whose back faces the viewer is not painted; an empty clip hides it and its descendants.
                    _list.PushClipRect(Id2(f, PartHidden, 0), RectF.Empty);
                    _scopes++;
                    fx |= FxHidden;
                }
            }
        }

        return fx;
    }

    // Whether PushTransform3D / PatchTransform3D accept the matrix: every entry finite and within the list's coordinate range and, when it
    // is stored as a planar transform (no perspective), the entries divided by M44 as well.
    private static bool MatrixFitsList(in Matrix4x4 m, bool planar)
    {
        const float Limit = 1e9f;
        ReadOnlySpan<float> e = [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
        foreach (float x in e)
        {
            if (!float.IsFinite(x) || Math.Abs(x) > Limit)
            {
                return false;
            }
        }

        if (!planar)
        {
            return true;
        }

        float w = m.M44;
        return w > 0f && float.IsFinite((m.M11 + m.M12 + m.M21 + m.M22 + m.M41 + m.M42) / w)
            && Math.Abs(m.M11 / w) <= Limit && Math.Abs(m.M12 / w) <= Limit && Math.Abs(m.M21 / w) <= Limit && Math.Abs(m.M22 / w) <= Limit
            && Math.Abs(m.M41 / w) <= Limit && Math.Abs(m.M42 / w) <= Limit;
    }

    // The matrix of the box's transform properties, in root space, with the parent's perspective folded in. False when the box has neither.
    private bool ComputeBoxMatrix(int f, in ComputedValues v, out Matrix4x4 m)
    {
        bool has = ComputeRawBoxMatrix(f, in v, out m);
        if (has && m.M14 == 0f && m.M24 == 0f && InPreserve3DContext(f))
        {
            ComposeInContext(f, ref m);
        }

        return has;
    }

    // Transforms 2 §8 (3D rendering contexts): an element whose parent has transform-style: preserve-3d lives in the parent's 3D space, so its
    // matrix and its ancestors' compose in 3D before the result is flattened onto the screen. The list nests scopes and flattens each one
    // as it is pushed, so the matrix pushed for the element is the one that, applied inside its ancestors' flattened scopes, gives the
    // flattened 3D composition: flatten(own * ancestors) * flatten(ancestors)^-1. Contexts with perspective stay flattened per element.
    private bool InPreserve3DContext(int f)
    {
        int p = PerspectiveParent(f);
        return p >= 0 && _boxes.Make(_tree.BoxOf(p)).Values.UsesPreserve3D;
    }

    // Transforms 2 section 8 (3D rendering contexts): the planes of a preserve-3d context are painted back to front. Each element's plane is
    // ranked by the depth of its center once its own matrix and those of its preserve-3d ancestors are composed, in whole px; planes at the
    // same depth keep the usual paint order. Planes that intersect are not split, so this is exact for planes parallel to the screen.
    private int Depth3D(int f, in ComputedValues v)
    {
        if (!ComputeRawBoxMatrix(f, in v, out Matrix4x4 m))
        {
            return 0;
        }

        Matrix4x4 a = Matrix4x4.Identity;
        int cur = f;
        for (int guard = 0; guard < 4096; guard++)
        {
            int p = PerspectiveParent(cur);
            if (p < 0)
            {
                break;
            }

            ref readonly ComputedValues pv = ref _boxes.Make(_tree.BoxOf(p)).Values;
            if (!pv.UsesPreserve3D)
            {
                break;
            }

            if (pv.CreatesTransformContext && ComputeRawBoxMatrix(p, in pv, out Matrix4x4 pm))
            {
                a *= pm;
            }

            cur = p;
        }

        Matrix4x4 full = m * a;
        Rect bb = _tree.BorderBoxOf(f);
        double z = (_absX[f] + (bb.Width / 2)) * full.M13 + (_absY[f] + (bb.Height / 2)) * full.M23 + full.M43;
        return double.IsFinite(z) ? (int)Math.Clamp(Math.Round(z), -1e6, 1e6) : 0;
    }

    private void ComposeInContext(int f, ref Matrix4x4 m)
    {
        Matrix4x4 a = Matrix4x4.Identity;
        int cur = f;
        for (int guard = 0; guard < 4096; guard++)
        {
            int p = PerspectiveParent(cur);
            if (p < 0)
            {
                break;
            }

            ref readonly ComputedValues pv = ref _boxes.Make(_tree.BoxOf(p)).Values;
            if (!pv.UsesPreserve3D)
            {
                break;
            }

            if (pv.CreatesTransformContext)
            {
                if (!ComputeRawBoxMatrix(p, in pv, out Matrix4x4 pm) || pm.M14 != 0f || pm.M24 != 0f)
                {
                    return;
                }

                a = a * pm;
            }

            cur = p;
        }

        if (a.IsIdentity)
        {
            return;
        }

        Matrix4x4 full = m * a;
        if (!(a.M44 > 0f) || !(full.M44 > 0f) || full.M14 != 0f || full.M24 != 0f)
        {
            return;
        }

        var fa = new Matrix3x2(a.M11 / a.M44, a.M12 / a.M44, a.M21 / a.M44, a.M22 / a.M44, a.M41 / a.M44, a.M42 / a.M44);
        var ff = new Matrix3x2(full.M11 / full.M44, full.M12 / full.M44, full.M21 / full.M44, full.M22 / full.M44, full.M41 / full.M44, full.M42 / full.M44);
        if (!Matrix3x2.Invert(fa, out Matrix3x2 inv))
        {
            return;
        }

        m = new Matrix4x4(ff * inv);
    }

    private bool ComputeRawBoxMatrix(int f, in ComputedValues v, out Matrix4x4 m)
    {
        Rect bb = _tree.BorderBoxOf(f);
        var border = new RectF(C(_absX[f]), C(_absY[f]), C(bb.Width), C(bb.Height));
        Insets bw = _tree.BorderOf(f);
        Insets pd = _tree.PaddingOf(f);
        var content = new RectF(
            C(_absX[f] + bw.Left + pd.Left),
            C(_absY[f] + bw.Top + pd.Top),
            C(Math.Max(0, bb.Width - bw.Left - bw.Right - pd.Left - pd.Right)),
            C(Math.Max(0, bb.Height - bw.Top - bw.Bottom - pd.Top - pd.Bottom)));
        MotionContext motion = v.HasOffsetPath ? MotionContextOf(f, in v) : default;
        bool has = TransformGeometry.Compute(in v, in border, in content, in motion, _motionScratch, out m);
        if (TryParentPerspective(f, out Matrix4x4 pm))
        {
            m = m * pm;
            has = true;
        }

        return has;
    }

    private void AddAnimEntry(byte kind, int f, ItemId id)
    {
        int k = AddEntry(kind, _tree.BoxOf(f), id.Value);
        _patch[k].Fragment = f;
    }

    private bool ParentHasPerspective(int f)
    {
        int p = PerspectiveParent(f);
        return p >= 0 && _boxes.Make(_tree.BoxOf(p)).Values.Perspective > 0;
    }

    private bool TryParentPerspective(int f, out Matrix4x4 m)
    {
        m = Matrix4x4.Identity;
        int p = PerspectiveParent(f);
        if (p < 0)
        {
            return false;
        }

        ref readonly ComputedValues pv = ref _boxes.Make(_tree.BoxOf(p)).Values;
        Rect bb = _tree.BorderBoxOf(p);
        return TransformGeometry.Perspective(in pv, new RectF(C(_absX[p]), C(_absY[p]), C(bb.Width), C(bb.Height)), out m);
    }

    // The nearest ancestor fragment that is a box with a box of its own: the element whose children the perspective applies to.
    private int PerspectiveParent(int f)
    {
        for (int p = _tree.ParentOf(f); p >= 0; p = _tree.ParentOf(p))
        {
            if ((FragmentKind)_tree.KindOf(p) != FragmentKind.Box)
            {
                continue;
            }

            Box b = _boxes.Make(_tree.BoxOf(p));
            if (!b.IsAnonymous)
            {
                return p;
            }
        }

        return -1;
    }

    // ------------------------------------------------------------------ mask, clip-path, filter

    private byte EnterFx(int f, in ComputedValues v, byte fx)
    {
        if (v.Mask.HasImages && _scopes < MaxScopes - 2 - MaskSpec.MaxLayers)
        {
            BoxGeometry g = GeometryOf(f, in v);
            if (PaintMask(f, in v, in g))
            {
                fx |= FxMask;
            }
        }

        if (v.ClipPath.Kind != ClipPathKind.None && _scopes < MaxScopes - 1)
        {
            BoxGeometry g = GeometryOf(f, in v);

            // Masking 1 §5.1: an inline box split over lines is clipped by one path, placed against its first fragment. A change to
            // that fragment then moves the clip of the others, which no patch of the list would see.
            if (v.Display.Outside == OuterDisplay.Inline && v.Display.Inside == InnerDisplay.Flow
                && _tree.BoxOf(f) is >= 0 and int inline && _tree.FirstFragmentOfBox(inline) is >= 0 and int head && head != f)
            {
                g = GeometryOf(head, in v);
                _noPatch = true;
            }

            _clipViaMask = false;
            if (PushClipPathScope(f, in v, in g))
            {
                fx |= _clipViaMask ? FxClipMask : FxClip;
            }
        }

        if (!v.Filter.IsNone && ScopeRoom(1))
        {
            int n = FillOps(in v, v.Filter, out PaintColor _, f);
            if (n > 0)
            {
                _list.PushFilter(Id2(f, PartFilter, 0), _ops.AsSpan(0, n), CollectionsMarshalSpan(_filterRefs));
                _scopes++;
                fx |= FxFilter;
            }
        }

        return fx;
    }

    private void ExitFx(byte fx)
    {
        if ((fx & FxFilter) != 0)
        {
            _list.PopFilter();
            _scopes--;
        }

        if ((fx & FxClip) != 0)
        {
            _list.PopClip();
            _scopes--;
        }

        if ((fx & FxClipMask) != 0)
        {
            _list.PopMask();
            _scopes--;
        }

        if ((fx & FxMask) != 0)
        {
            _list.PopMask();
            _scopes--;
        }
    }

    private void ExitTransform(byte fx)
    {
        if ((fx & FxHidden) != 0)
        {
            _list.PopClip();
            _scopes--;
        }

        if ((fx & FxTransform) != 0)
        {
            _list.PopTransform();
            _scopes--;
        }
    }

    // Filter Effects 1 §5: resolves the computed functions into list operations. Returns the count; url() references are dropped.
    private int FillOps(in ComputedValues v, FilterSpec spec, out PaintColor cur, int f = -1)
    {
        _filterRefs.Clear();
        cur = new PaintColor(v.Color.R, v.Color.G, v.Color.B, v.Color.A);
        int n = 0;
        foreach (FilterFunction fn in spec.Functions)
        {
            FilterOpKind kind;
            switch (fn.Kind)
            {
                case FilterKind.Url:
                    if (f >= 0 && n < _ops.Length && TryFilterReference(f, in v, fn.Url, out FilterReference reference))
                    {
                        _ops[n++] = new FilterOp(FilterOpKind.Url, _filterRefs.Count);
                        _filterRefs.Add(reference);
                    }
                    else
                    {
                        Diagnostics.Add(DiagnosticKind.Unsupported, "filter: url() does not name a <filter> of an inline svg in this document, so the reference is ignored");
                    }

                    continue;
                case FilterKind.Blur:
                    _ops[n++] = new FilterOp(FilterOpKind.Blur, (float)Math.Min(fn.Amount, DisplayList.MaxBlur));
                    continue;
                case FilterKind.DropShadow:
                    _ops[n++] = new FilterOp(FilterOpKind.DropShadow, C(fn.OffsetX), C(fn.OffsetY), (float)Math.Min(fn.Amount, DisplayList.MaxBlur), ToColor(fn.Color, cur));
                    continue;
                default:
                    kind = (FilterOpKind)(int)fn.Kind;
                    _ops[n++] = new FilterOp(kind, (float)fn.Amount);
                    continue;
            }
        }

        return n;
    }

    private static ReadOnlySpan<FilterReference> CollectionsMarshalSpan(List<FilterReference> list) => list.Count == 0 ? default : list.ToArray();

    // Filter Effects 1 §4.2 and §15.1: a url(#id) names a <filter> element. Its region is resolved against the filtered element's border
    // box (the reference box), and the user-space origin of the filter is that box's top-left corner.
    private bool TryFilterReference(int f, in ComputedValues v, string? url, out FilterReference reference)
    {
        reference = default;
        Tree.StyledTree? tree = _boxes.Make(_tree.BoxOf(f)).Node.Tree;
        Tree.FilterDef? def = null;
        if (url is not { Length: > 1 } || tree is null)
        {
            return false;
        }

        if (url[0] == '#')
        {
            if (!tree.FilterDefs.TryGetValue(url[1..], out def))
            {
                return false;
            }
        }
        else if (!TryDataFilter(url, out def))
        {
            int hash = url.IndexOf('#', StringComparison.Ordinal);
            if (hash < 0 || tree.ReferencedSvg?.Invoke(url) is not { } file || !file.FilterDefs.TryGetValue(url[(hash + 1)..], out def))
            {
                return false;
            }
        }

        BoxGeometry g = GeometryOf(f, in v);
        RectF border = g.Border;
        // The bounding box the region's fractions refer to is the box together with what its descendants paint outside it, including
        // their own transforms (a filter sees the whole group it filters).
        RectF box = def.UserSpace ? border : InkBox(f, border);
        double w = box.Width, h = box.Height;
        // The region's offset is relative to the origin handed to the rasterizer, which is the corner of the bounding box (the box
        // itself for userSpaceOnUse), so the markup keeps the plain offset and only the page-space rectangle adds the corner.
        double x = FilterUnit(def.X, def.UserSpace, def.FontSize, w, -0.1 * w);
        double y = FilterUnit(def.Y, def.UserSpace, def.FontSize, h, -0.1 * h);
        double rw = FilterUnit(def.Width, def.UserSpace, def.FontSize, w, 1.2 * w);
        double rh = FilterUnit(def.Height, def.UserSpace, def.FontSize, h, 1.2 * h);
        if (!(rw > 0) || !(rh > 0))
        {
            // Filter Effects 1 §15.1: a zero-sized region disables the element's rendering; modelled as an empty region.
            rw = rh = 0;
        }

        string markup = string.Concat("<filter x=\"", F(x), "\" y=\"", F(y), "\" width=\"", F(rw), "\" height=\"", F(rh), "\" filterUnits=\"userSpaceOnUse\"", def.Markup.Substring(7));
        if (!SvgFits(markup))
        {
            return false;
        }

        var region = new RectF(C(box.X + x), C(box.Y + y), C(rw), C(rh));
        reference = new FilterReference(markup, region, box.X, box.Y, C(box.Width), C(box.Height)) { Pictures = SvgPictureArray(markup) };
        return true;

        static string F(double d) => d.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
    }

    private readonly Dictionary<string, Tree.FilterDef?> _dataFilters = new(StringComparer.Ordinal);
    private const int MaxDataFilters = 64;

    // A filter in a data address, read once per address.
    private bool TryDataFilter(string url, out Tree.FilterDef def)
    {
        if (!_dataFilters.TryGetValue(url, out Tree.FilterDef? found))
        {
            found = Tree.DataFilter.TryParse(url, out Tree.FilterDef parsed) ? parsed : null;
            if (_dataFilters.Count < MaxDataFilters)
            {
                _dataFilters[url] = found;
            }
        }

        def = found!;
        return found is not null;
    }

    private readonly List<int> _inkFragments = [];
    private readonly List<Matrix4x4> _inkMatrices = [];
    private const int MaxInkNodes = 1 << 16;

    // The union of a box and the boxes of its descendants, each mapped through the transforms between it and the box. Descendants of a box
    // that clips are not looked at: what they paint outside it is not painted at all.
    private RectF InkBox(int f, RectF border)
    {
        double x0 = border.X, y0 = border.Y, x1 = border.X + border.Width, y1 = border.Y + border.Height;
        if ((_flags[f] & FlagClips) == 0)
        {
            _inkFragments.Clear();
            _inkMatrices.Clear();
            for (int c = _tree.FirstChildOf(f); c >= 0; c = _tree.NextSiblingOf(c))
            {
                _inkFragments.Add(c);
                _inkMatrices.Add(Matrix4x4.Identity);
            }

            int visited = 0;
            while (_inkFragments.Count > 0 && ++visited < MaxInkNodes)
            {
                int last = _inkFragments.Count - 1;
                int d = _inkFragments[last];
                Matrix4x4 acc = _inkMatrices[last];
                _inkFragments.RemoveAt(last);
                _inkMatrices.RemoveAt(last);
                if ((FragmentKind)_tree.KindOf(d) == FragmentKind.Box)
                {
                    Box b = _boxes.Make(_tree.BoxOf(d));
                    ref readonly ComputedValues dv = ref b.Values;
                    Rect bb = _tree.BorderBoxOf(d);
                    if (dv.CreatesTransformContext && ComputeBoxMatrix(d, in dv, out Matrix4x4 m))
                    {
                        acc = m * acc;
                    }

                    if (bb.Width > 0 && bb.Height > 0)
                    {
                        float ax = C(_absX[d]), ay = C(_absY[d]), aw = C(bb.Width), ah = C(bb.Height);
                        ReadOnlySpan<Vector2> corners = [new(ax, ay), new(ax + aw, ay), new(ax, ay + ah), new(ax + aw, ay + ah)];
                        foreach (Vector2 c in corners)
                        {
                            Vector2 t = Vector2.Transform(c, acc);
                            if (float.IsFinite(t.X) && float.IsFinite(t.Y))
                            {
                                x0 = Math.Min(x0, t.X);
                                y0 = Math.Min(y0, t.Y);
                                x1 = Math.Max(x1, t.X);
                                y1 = Math.Max(y1, t.Y);
                            }
                        }
                    }

                    if ((_flags[d] & FlagClips) != 0)
                    {
                        continue;
                    }
                }

                for (int c = _tree.FirstChildOf(d); c >= 0; c = _tree.NextSiblingOf(c))
                {
                    _inkFragments.Add(c);
                    _inkMatrices.Add(acc);
                }
            }
        }

        return new RectF(C(x0), C(y0), C(x1 - x0), C(y1 - y0));
    }

    // One filter region component (Filter Effects 1 §15.1; CSS Values 4 §10 for calc()). A length is converted to px (em from the filter's
    // font size) and a number or px length is a fraction of the box in bounding-box units, a user-space length otherwise. A percentage is
    // a fraction of the box in bounding-box units, and of the box extent in user-space units (the viewport the spec names is not known
    // to the painter). A calc() of sums and differences of such terms, with products and quotients by numbers, is evaluated; anything
    // else is invalid and the default applies.
    private static double FilterUnit(string? text, bool userSpace, double fontSize, double extent, double fallback)
    {
        if (text is null)
        {
            return fallback;
        }

        ReadOnlySpan<char> t = text.AsSpan().Trim();
        if (t.Length > 7 && t[..5].Equals("calc(", StringComparison.OrdinalIgnoreCase) && t[^1] == ')')
        {
            t = t[5..^1];
        }

        double total = 0, term = 0;
        int sign = 1, pos = 0;
        bool haveTerm = false;
        char op = '+';
        while (true)
        {
            while (pos < t.Length && t[pos] == ' ')
            {
                pos++;
            }

            if (pos >= t.Length)
            {
                break;
            }

            // A number with an optional unit.
            int start = pos;
            if (t[pos] is '+' or '-')
            {
                pos++;
            }

            while (pos < t.Length && (char.IsAsciiDigit(t[pos]) || t[pos] == '.' || t[pos] is 'e' or 'E' && pos + 1 < t.Length && (char.IsAsciiDigit(t[pos + 1]) || t[pos + 1] is '-' or '+')))
            {
                pos += t[pos] is 'e' or 'E' ? 2 : 1;
            }

            if (!double.TryParse(t[start..pos], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) || !double.IsFinite(d))
            {
                return fallback;
            }

            int us = pos;
            while (pos < t.Length && char.IsAsciiLetter(t[pos]))
            {
                pos++;
            }

            bool percent = false;
            if (pos < t.Length && t[pos] == '%')
            {
                percent = true;
                pos++;
            }

            ReadOnlySpan<char> unit = t[us..pos];
            if (percent)
            {
                d = userSpace ? d / 100.0 * extent : d / 100.0;
            }
            else if (unit.Length == 0 || unit.Equals("px", StringComparison.OrdinalIgnoreCase))
            {
            }
            else if (unit.Equals("em", StringComparison.OrdinalIgnoreCase) || unit.Equals("rem", StringComparison.OrdinalIgnoreCase))
            {
                d *= fontSize;
            }
            else
            {
                return fallback;
            }

            if (haveTerm && (op is '*' or '/'))
            {
                term = op == '*' ? term * d : (d == 0 ? double.NaN : term / d);
                haveTerm = true;
            }
            else
            {
                total += sign * term;
                term = d;
                haveTerm = true;
                sign = op == '-' ? -1 : 1;
            }

            while (pos < t.Length && t[pos] == ' ')
            {
                pos++;
            }

            if (pos >= t.Length)
            {
                break;
            }

            op = t[pos];
            if (op is not ('+' or '-' or '*' or '/'))
            {
                return fallback;
            }

            pos++;
        }

        total += sign * term;
        if (!double.IsFinite(total) || !haveTerm)
        {
            return fallback;
        }

        // Number and px terms were summed without a unit; in bounding-box units they are fractions of the box.
        return userSpace ? total : total * extent;
    }

    // Filter Effects 2 §2: the filtered backdrop is painted before the element, under its border-box shape.
    private void PaintBackdropFilter(int f, in ComputedValues v, int through)
    {
        int n = FillOps(in v, v.BackdropFilter, out _, f);
        if (n == 0)
        {
            return;
        }

        BoxGeometry g = GeometryOf(f, in v);
        if (!g.Border.IsEmpty)
        {
            if (g.Shape != 0 && _scopes < MaxScopes)
            {
                // The backdrop is clipped to the shaped border box.
                PushShapeClip(f, in g, EdgeKind.Border, Id2(f, PartShapeClip, 0x20));
                _list.BackdropFilter(Id2(f, PartBackdrop, 0), g.Border, CornerRadii.Zero, _ops.AsSpan(0, n), through, CollectionsMarshalSpan(_filterRefs));
                _list.PopClip();
                return;
            }

            _list.BackdropFilter(Id2(f, PartBackdrop, 0), g.Border, g.BorderRadii, _ops.AsSpan(0, n), through, CollectionsMarshalSpan(_filterRefs));
        }
    }

    // ------------------------------------------------------------------ clip-path

    // Masking 1 §5.1: for an element with a CSS layout box, fill-box is the content box and stroke-box and view-box are the border box.
    private RectF ReferenceBox(GeometryBox box, int f, in ComputedValues v, in BoxGeometry g, out CornerRadii radii)
    {
        switch (box)
        {
            case GeometryBox.PaddingBox:
                radii = g.PaddingRadii;
                return g.Padding;
            case GeometryBox.ContentBox:
            case GeometryBox.FillBox:
                radii = g.ContentRadii;
                return g.Content;
            case GeometryBox.ViewBox when _boxes.TryForeignFrame(_tree.BoxOf(f), out BoxTree.ForeignFrame ff):
                // SVG 2 §13.5: a foreignObject's view-box is its svg's viewport, which is not its own box.
                radii = CornerRadii.Zero;
                return new RectF(C(g.Border.X + ff.OriginX), C(g.Border.Y + ff.OriginY), C(ff.ViewportWidth), C(ff.ViewportHeight));
            case GeometryBox.MarginBox:
                {
                    int p = _tree.ParentOf(f);
                    double cbW = _vw;
                    if (p >= 0 && (FragmentKind)_tree.KindOf(p) == FragmentKind.Box)
                    {
                        Rect pb = _tree.BorderBoxOf(p);
                        cbW = Math.Max(0, pb.Width - _tree.BorderOf(p).Horizontal - _tree.PaddingOf(p).Horizontal);
                    }

                    double mt = MarginOf(v.MarginTop, cbW), mr = MarginOf(v.MarginRight, cbW), mb = MarginOf(v.MarginBottom, cbW), ml = MarginOf(v.MarginLeft, cbW);
                    RectF b = g.Border;
                    // Shapes 1 §3.3: a corner grows by the margin on its sides, by less where the radius is smaller than the margin, so that a
                    // square corner stays square.
                    CornerRadii br = g.BorderRadii;
                    static float Grow(float r, double m)
                    {
                        if (!(r > 0f) || !(m > 0))
                        {
                            return r > 0f ? r : 0f;
                        }

                        double short0 = r / m - 1;
                        return C(r + (r < m ? m * (1 + (short0 * short0 * short0)) : m));
                    }
                    radii = br.IsZero ? CornerRadii.Zero : new CornerRadii(
                        Grow(br.TopLeftX, ml), Grow(br.TopLeftY, mt), Grow(br.TopRightX, mr), Grow(br.TopRightY, mt),
                        Grow(br.BottomRightX, mr), Grow(br.BottomRightY, mb), Grow(br.BottomLeftX, ml), Grow(br.BottomLeftY, mb));
                    return new RectF(C(b.X - ml), C(b.Y - mt), C(Math.Max(0, b.Width + ml + mr)), C(Math.Max(0, b.Height + mt + mb)));
                }

            default:
                radii = g.BorderRadii;
                return g.Border;
        }
    }

    private bool PushClipPathScope(int f, in ComputedValues v, in BoxGeometry g)
    {
        ClipPathSpec cp = v.ClipPath;
        ItemId id = Id2(f, PartClipPath, 0);
        if (cp.Kind == ClipPathKind.Reference)
        {
            return PushClipReference(f, cp, in g, id);
        }

        RectF r = ReferenceBox(cp.Box, f, in v, in g, out CornerRadii radii);
        if (cp.Box is not (GeometryBox.MarginBox or GeometryBox.ViewBox))
        {
            r = WholeBoxOf(f, in v, cp.Box switch
            {
                GeometryBox.PaddingBox => BackgroundBoxKind.PaddingBox,
                GeometryBox.ContentBox or GeometryBox.FillBox => BackgroundBoxKind.ContentBox,
                _ => BackgroundBoxKind.BorderBox,
            }, r);
        }

        if (cp.Kind == ClipPathKind.Box)
        {
            if (radii.IsZero)
            {
                _list.PushClipRect(id, r);
            }
            else
            {
                _list.PushClipRoundedRect(id, r, radii);
            }

            _scopes++;
            return true;
        }

        double w = r.Width, h = r.Height;
        switch (cp.Shape)
        {
            case ShapeKind.Inset:
            case ShapeKind.Rect:
            case ShapeKind.Xywh:
                {
                    double bx, by, bw, bh;
                    if (cp.Shape == ShapeKind.Inset)
                    {
                        double t = cp.Lengths[0].ResolveOr(h, 0), rt = cp.Lengths[1].ResolveOr(w, 0), b = cp.Lengths[2].ResolveOr(h, 0), l = cp.Lengths[3].ResolveOr(w, 0);
                        // CSS Shapes 1 §3.1.1: insets that add up to more than the box are reduced in proportion (Backgrounds 3 §4.5).
                        if (l + rt > w && l + rt > 0)
                        {
                            double k = w / (l + rt);
                            l *= k;
                            rt *= k;
                        }

                        if (t + b > h && t + b > 0)
                        {
                            double k = h / (t + b);
                            t *= k;
                            b *= k;
                        }

                        bx = r.X + l;
                        by = r.Y + t;
                        bw = Math.Max(0, w - l - rt);
                        bh = Math.Max(0, h - t - b);
                    }
                    else if (cp.Shape == ShapeKind.Rect)
                    {
                        // auto is 0 for top and left, 100% for right and bottom; right and bottom are floored by left and top.
                        double t = cp.Lengths[0].IsAuto ? 0 : cp.Lengths[0].ResolveOr(h, 0), l = cp.Lengths[3].IsAuto ? 0 : cp.Lengths[3].ResolveOr(w, 0);
                        double rt = cp.Lengths[1].IsAuto ? w : cp.Lengths[1].ResolveOr(w, 0), b = cp.Lengths[2].IsAuto ? h : cp.Lengths[2].ResolveOr(h, 0);
                        rt = Math.Max(rt, l);
                        b = Math.Max(b, t);
                        bx = r.X + l;
                        by = r.Y + t;
                        bw = rt - l;
                        bh = b - t;
                    }
                    else
                    {
                        bx = r.X + cp.Lengths[0].ResolveOr(w, 0);
                        by = r.Y + cp.Lengths[1].ResolveOr(h, 0);
                        bw = Math.Max(0, cp.Lengths[2].ResolveOr(w, 0));
                        bh = Math.Max(0, cp.Lengths[3].ResolveOr(h, 0));
                    }

                    var box = new RectF(C(bx), C(by), C(bw), C(bh));
                    if (cp.Radii.Length == 8)
                    {
                        Length[] q = cp.Radii;
                        var cr = new CornerRadii(
                            C(q[0].ResolveOr(w, 0)), C(q[1].ResolveOr(h, 0)), C(q[2].ResolveOr(w, 0)), C(q[3].ResolveOr(h, 0)),
                            C(q[4].ResolveOr(w, 0)), C(q[5].ResolveOr(h, 0)), C(q[6].ResolveOr(w, 0)), C(q[7].ResolveOr(h, 0)));
                        _list.PushClipRoundedRect(id, box, cr);
                    }
                    else
                    {
                        _list.PushClipRect(id, box);
                    }

                    break;
                }

            case ShapeKind.Circle:
            case ShapeKind.Ellipse:
                {
                    double cx = r.X + cp.Center.X.Resolve(w), cy = r.Y + cp.Center.Y.Resolve(h);
                    double dl = cx - r.X, dr = r.Right - cx, dt = cy - r.Y, db = r.Bottom - cy;
                    double rx, ry;
                    if (cp.Shape == ShapeKind.Circle)
                    {
                        double rad;
                        if (cp.RadiusKeyX == 0)
                        {
                            // CSS Shapes 1 §3.1: a percentage radius refers to sqrt(w² + h²) / sqrt(2).
                            rad = cp.Lengths[0].ResolveOr(Math.Sqrt((w * w) + (h * h)) / Math.Sqrt(2), 0);
                        }
                        else
                        {
                            rad = RadialKeyword(cp.RadiusKeyX, dl, dr, dt, db, 2);
                        }

                        rx = ry = rad;
                    }
                    else
                    {
                        rx = cp.RadiusKeyX == 0 ? cp.Lengths[0].ResolveOr(w, 0) : RadialKeyword(cp.RadiusKeyX, dl, dr, dt, db, 0);
                        ry = cp.RadiusKeyY == 0 ? cp.Lengths[1].ResolveOr(h, 0) : RadialKeyword(cp.RadiusKeyY, dl, dr, dt, db, 1);
                    }

                    _fxPath.Clear();
                    AddEllipse(_fxPath, cx, cy, Math.Max(0, rx), Math.Max(0, ry));
                    _list.PushClipPath(id, _fxPath);
                    break;
                }

            case ShapeKind.Polygon:
                {
                    _fxPath.Clear();
                    BuildPolygon(cp, r, _fxPath);
                    _list.PushClipPath(id, _fxPath, cp.EvenOdd ? FillRule.EvenOdd : FillRule.NonZero);
                    break;
                }

            default:
                {
                    _fxPath.Clear();
                    bool shaped = cp.Shape == ShapeKind.ShapeFunction;
                    if (shaped)
                    {
                        BuildShapeFunction(cp, r, _scratchPath, _fxPath);
                    }

                    if ((!shaped && (cp.UsedPathData is null || !PathDataParser.Parse(cp.UsedPathData, _fxPath, r.X, r.Y, out _))) || _fxPath.VerbCount == 0)
                    {
                        _fxPath.Clear();
                        Diagnostics.Add(DiagnosticKind.InvalidValue, "clip-path: path() data could not be parsed");
                        return false;
                    }

                    _list.PushClipPath(id, _fxPath, cp.EvenOdd ? FillRule.EvenOdd : FillRule.NonZero);
                    break;
                }
        }

        _scopes++;
        return true;
    }

    // Masking 1 §5.1: url(#id) to a <clipPath> of an inline svg. The shapes were flattened to one path when the document was read.
    private bool PushClipReference(int f, ClipPathSpec cp, in BoxGeometry g, ItemId id)
    {
        string? url = cp.Url;
        Tree.StyledTree? tree = _boxes.Make(_tree.BoxOf(f)).Node.Tree;
        int hash = url?.IndexOf('#', StringComparison.Ordinal) ?? -1;
        string key = hash >= 0 ? url!.Substring(hash + 1) : string.Empty;
        Dictionary<string, Tree.ClipPathDef>? clips = hash == 0 ? tree?.ClipPaths : hash > 0 ? tree?.ReferencedSvg?.Invoke(url!)?.ClipPaths : null;
        if (FindSvgDef(f, url, 1) is { } svgDef && (svgDef.Complex || clips is null || !clips.ContainsKey(key)))
        {
            return PushClipViaSvg(f, svgDef, url!, in g, in _boxes.Make(_tree.BoxOf(f)).Values, id);
        }

        if (clips is null || key.Length == 0 || !clips.TryGetValue(key, out Tree.ClipPathDef? def))
        {
            Diagnostics.Add(DiagnosticKind.Unsupported, "clip-path: url() must name a <clipPath> in an inline svg of this document; it is ignored");
            return false;
        }

        RectF r = g.Border;
        _fxPath.Clear();
        bool ok;
        if (def.ObjectBoundingBox)
        {
            _scratchPath.Clear();
            ok = PathDataParser.Parse(def.PathData, _scratchPath, 0, 0, out _);
            ReadOnlySpan<byte> verbs = _scratchPath.Verbs;
            ReadOnlySpan<float> co = _scratchPath.Coords;
            int c = 0;
            for (int i = 0; i < verbs.Length; i++)
            {
                switch ((PathVerb)verbs[i])
                {
                    case PathVerb.Move: _fxPath.MoveTo(r.X + (co[c] * r.Width), r.Y + (co[c + 1] * r.Height)); c += 2; break;
                    case PathVerb.Line: _fxPath.LineTo(r.X + (co[c] * r.Width), r.Y + (co[c + 1] * r.Height)); c += 2; break;
                    case PathVerb.Quad:
                        _fxPath.QuadTo(r.X + (co[c] * r.Width), r.Y + (co[c + 1] * r.Height), r.X + (co[c + 2] * r.Width), r.Y + (co[c + 3] * r.Height));
                        c += 4;
                        break;
                    case PathVerb.Cubic:
                        _fxPath.CubicTo(r.X + (co[c] * r.Width), r.Y + (co[c + 1] * r.Height), r.X + (co[c + 2] * r.Width), r.Y + (co[c + 3] * r.Height),
                            r.X + (co[c + 4] * r.Width), r.Y + (co[c + 5] * r.Height));
                        c += 6;
                        break;
                    default: _fxPath.Close(); break;
                }
            }
        }
        else
        {
            // userSpaceOnUse on an HTML box: the origin is the box's top-left corner (Masking 1 §5.1).
            // CSS Viewport 1 section 4: its user units are zoomed with the element.
            double zoom = _boxes.Make(_tree.BoxOf(f)).Values.Zoom;
            // A foreignObject's user space starts at the svg's origin, not at the object's own corner (SVG 2 §13.5).
            float originX = r.X, originY = r.Y;
            if (_boxes.TryForeignFrame(_tree.BoxOf(f), out BoxTree.ForeignFrame ff))
            {
                originX += (float)ff.OriginX;
                originY += (float)ff.OriginY;
            }

            ok = PathDataParser.Parse(zoom == 1 ? def.PathData : PathDataParser.Scale(def.PathData, zoom), _fxPath, originX, originY, out _);
        }

        if (!ok || _fxPath.VerbCount == 0)
        {
            _fxPath.Clear();
            Diagnostics.Add(DiagnosticKind.InvalidValue, "clip-path: the <clipPath> has no usable shapes");
            return false;
        }

        _list.PushClipPath(id, _fxPath, def.EvenOdd ? FillRule.EvenOdd : FillRule.NonZero);
        _scopes++;
        return true;
    }

    private static void AddEllipse(PathBuffer p, double cx, double cy, double rx, double ry)
    {
        const double K = 0.5522847498307936;
        float x = C(cx), y = C(cy), a = C(rx), b = C(ry), ka = C(rx * K), kb = C(ry * K);
        p.MoveTo(x + a, y);
        p.CubicTo(x + a, y + kb, x + ka, y + b, x, y + b);
        p.CubicTo(x - ka, y + b, x - a, y + kb, x - a, y);
        p.CubicTo(x - a, y - kb, x - ka, y - b, x, y - b);
        p.CubicTo(x + ka, y - b, x + a, y - kb, x + a, y);
        p.Close();
    }

    // ------------------------------------------------------------------ mask

    private bool PaintMask(int f, in ComputedValues v, in BoxGeometry g)
    {
        MaskSpec mask = v.Mask;
        int layers = Math.Min(mask.Images.Length, MaskSpec.MaxLayers);
        if (mask.Images.Length > layers)
        {
            Diagnostics.Add(DiagnosticKind.LimitExceeded, "mask-image: more than 16 layers; the rest are ignored");
        }

        PaintColor cur = new(v.Color.R, v.Color.G, v.Color.B, v.Color.A);
        ComputedValues layerValues = v;
        layerValues.Background = mask.AsBackground;
        _list.PushMask(Id2(f, PartMask, 0));
        _scopes++;
        for (int i = layers - 1; i >= 0; i--)
        {
            ImageSpec image = mask.Images[i];
            if (image.Kind == ImageSourceKind.None)
            {
                continue;
            }

            MaskModeKind mode = mask.Modes[i % mask.Modes.Length];
            MaskCompositeKind comp = mask.Composites[i % mask.Composites.Length];
            if (image.Kind == ImageSourceKind.Url && image.Url is { Length: > 0 } u && u.Contains('#', StringComparison.Ordinal) && !u.StartsWith("data:", StringComparison.Ordinal))
            {
                // Masking 1 §6.3: a <mask> element is its own mask layer; position, size, repeat, origin-clip are the element's own, and
                // mask-mode, when not match-source, overrides the element's mask-type.
                if (FindSvgDef(f, u, 2) is { } maskDef)
                {
                    BackgroundBoxKind originKind = mask.Origins[i % mask.Origins.Length];
                    ClipBoxOf(originKind is BackgroundBoxKind.NoClip ? BackgroundBoxKind.BorderBox : originKind, f, in v, in g, out RectF originBox, out _);
                    _list.PushMaskLayer(Id2(f, PartMaskLayer, i), MaskLayerMode.Alpha, (MaskCompositeOp)(int)comp);
                    _scopes++;
                    EmitSvgReference(f, in v, maskDef, u, originBox, mode == MaskModeKind.Alpha ? "alpha" : mode == MaskModeKind.Luminance ? "luminance" : null, Id2(f, PartSvg, 2 + i));
                    _list.PopMaskLayer();
                    _scopes--;
                    continue;
                }

                // Masking 1 §6.3: a reference that is not a mask element counts as an image layer of transparent black; a file whose
                // fragment names something else is the image it is.
                if (u[0] == '#')
                {
                    Diagnostics.Add(DiagnosticKind.Unsupported, "mask-image: url(#id) does not name a <mask> of an inline svg of this document");
                }
            }

            _list.PushMaskLayer(Id2(f, PartMaskLayer, i), mode == MaskModeKind.Luminance ? MaskLayerMode.Luminance : MaskLayerMode.Alpha, (MaskCompositeOp)(int)comp);
            _scopes++;
            PaintLayer(f, i, in layerValues, in g, image, cur, false, default);
            _list.PopMaskLayer();
            _scopes--;
        }

        return true;
    }

    // ------------------------------------------------------------------ inline SVG

    // HTML Standard §15.4.4 / SVG 2: the svg element is a replaced element; its content box is the viewport of the document.
    private readonly Dictionary<(string Markup, float Width, float Height), string> _svgOverflowCache = new();

    // Documents marked for a backend to take the JPEG files they name as stored (image-orientation: none), made once per document.
    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<string, string> _svgAsStored = new();

    internal const string StoredOrientationMark = "<!--image-orientation:none-->";

    private void PaintSvg(int f, Box box, in ComputedValues v, in BoxGeometry g)
    {
        string? markup = box.Node.PaintSource ?? box.Node.ReplacedSource;
        if (markup is not null && _fonts is TextFontProvider { Catalog.HasBlocked: true } text)
        {
            markup = text.Catalog.HideBlockedSvgText(markup);
        }

        if (markup is not null && v.ImageOrientationNone && markup.Contains("<image ", StringComparison.Ordinal))
        {
            markup = _svgAsStored.GetValue(markup, static m => m + StoredOrientationMark);
        }

        RectF cr = g.Content;
        if (cr.IsEmpty)
        {
            return;
        }

        if (string.IsNullOrEmpty(markup))
        {
            Diagnostics.Add(DiagnosticKind.Unsupported, "inline svg: the element could not be serialized (too large or too complex), so it is not drawn");
            return;
        }

        var cur = new PaintColor(v.Color.R, v.Color.G, v.Color.B, v.Color.A);
        bool clip = (!g.ContentRadii.IsZero || g.Shape != 0) && _scopes < MaxScopes;
        if (clip)
        {
            PushContentClip(f, in g, cr, Id2(f, 10, 0));
            _scopes++;
        }

        // The svg element that is the whole document draws inside its own viewport, whatever overflow says.
        if (v.OverflowX == OverflowKind.Visible && v.OverflowY == OverflowKind.Visible && !clip && box.Node.Index != 0 && SvgOverflow.MarginFor(cr.Width, cr.Height) is double margin and > 0)
        {
            // CSS Overflow 3 §3: the document paints outside its viewport, so the item covers a larger area around it.
            var key = (markup, cr.Width, cr.Height);
            if (!_svgOverflowCache.TryGetValue(key, out string? wrapped))
            {
                if (_svgOverflowCache.Count >= 64)
                {
                    _svgOverflowCache.Clear();
                }

                wrapped = SvgOverflow.Wrap(markup, cr.Width, cr.Height, margin);
                _svgOverflowCache[key] = wrapped;
            }

            float m = (float)margin;
            if (SvgFits(wrapped))
            {
                ItemId drawing = Id2(f, PartSvg, 0);
                _list.SvgImage(drawing, new RectF(cr.X - m, cr.Y - m, cr.Width + (2 * m), cr.Height + (2 * m)), wrapped, cur, SvgPictures(wrapped));
                NoteMovingSvg(f, box, drawing, cr, m);
            }
        }
        else if (SvgFits(markup))
        {
            ItemId drawing = Id2(f, PartSvg, 0);
            _list.SvgImage(drawing, cr, markup, cur, SvgPictures(markup));
            NoteMovingSvg(f, box, drawing, cr, 0);
        }

        if (clip)
        {
            _list.PopClip();
            _scopes--;
        }
    }

    // Whether the document of a hidden svg element can still draw something: it refers to a filter, or it gives visibility a value
    // that can show something somewhere (a property, an attribute or an animation of either). Under a hidden root, inherit and unset
    // only lead back to another value in the document. It errs towards true: any other wording counts. A missing document is passed on so that it is reported.
    private static bool MayShowWhenHidden(string? markup)
    {
        if (markup is null || markup.Contains("filter:", StringComparison.Ordinal) || markup.Contains("filter=", StringComparison.Ordinal))
        {
            return true;
        }

        const string Name = "visibility";
        for (int at = markup.IndexOf(Name, StringComparison.Ordinal); at >= 0; at = markup.IndexOf(Name, at + Name.Length, StringComparison.Ordinal))
        {
            ReadOnlySpan<char> value = markup.AsSpan(at + Name.Length).TrimStart(" \t\r\n:=\"'");
            if (!value.StartsWith("hidden", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("collapse", StringComparison.OrdinalIgnoreCase)
                && !value.StartsWith("inherit", StringComparison.OrdinalIgnoreCase) && !value.StartsWith("unset", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    // A display list holds at most DisplayList.MaxSvgChars of one document; a larger one is left out rather than failing the render.
    // A drawing whose elements can move is written down, so that a frame of it changes that item alone.
    private void NoteMovingSvg(int f, Box box, ItemId id, in RectF content, float margin)
    {
        StyledNode node = box.Node;
        if (node.IsNull || node.Tree is not { HasSvgMotion: true } tree || (tree.SvgNodesOf(node.Index) is not { Count: > 0 } && tree.SvgStateOf(node.Index) is null))
        {
            return;
        }

        int k = AddEntry(PatchAnimSvgKind, _tree.BoxOf(f), id.Value);
        _patch[k].Fragment = f;
        _patch[k].LastX = margin;
        _patch[k].MarginLeft = content.Width;
        _patch[k].MarginTop = content.Height;
    }

    private bool PatchSvg(RetainedDisplayList retained, in PatchEntry e, DamageRegion? damage)
    {
        Box box = _boxes.Make(e.Box);
        string? markup = box.Node.PaintSource ?? box.Node.ReplacedSource;
        if (markup is not null && _fonts is TextFontProvider { Catalog.HasBlocked: true } text)
        {
            markup = text.Catalog.HideBlockedSvgText(markup);
        }

        if (string.IsNullOrEmpty(markup))
        {
            return false;
        }

        if (e.LastX > 0)
        {
            markup = SvgOverflow.Wrap(markup, (float)e.MarginLeft, (float)e.MarginTop, e.LastX);
        }

        if (!SvgFits(markup))
        {
            return false;
        }

        return retained.Current.PatchSvg(new ItemId(e.Id), markup, SvgPictures(markup), damage);
    }

    private bool SvgFits(string markup)
    {
        if (markup.Length <= DisplayList.MaxSvgChars)
        {
            return true;
        }

        Diagnostics.Add(DiagnosticKind.LimitExceeded, "an SVG document over " + DisplayList.MaxSvgChars + " characters is not drawn");
        return false;
    }

    // SVG 2 §13.5: the part of an svg's drawing that comes after a foreignObject is drawn over it, in the svg's content box.
    private void PaintForeignTail(int f, string markup)
    {
        int host = _tree.ParentOf(f);
        if (host < 0 || (FragmentKind)_tree.KindOf(host) != FragmentKind.Box)
        {
            return;
        }

        ref readonly ComputedValues hv = ref _boxes.Make(_tree.BoxOf(host)).Values;
        BoxGeometry hg = GeometryOf(host, in hv);
        if (hg.Content.IsEmpty || (hv.Visibility != VisibilityKind.Visible && hv.Filter.IsNone && !MayShowWhenHidden(markup)) || !SvgFits(markup))
        {
            return;
        }

        _list.SvgImage(Id2(f, PartSvg, 8), hg.Content, markup, new PaintColor(hv.Color.R, hv.Color.G, hv.Color.B, hv.Color.A), SvgPictures(markup));
    }
}
