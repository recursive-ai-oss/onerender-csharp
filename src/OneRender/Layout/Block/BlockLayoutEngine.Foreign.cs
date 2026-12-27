using System.Globalization;
using System.Numerics;
using OneRender.Interaction;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    // SVG 2 §13.5: the HTML of a foreignObject is a block formatting context root at the object's x, y, width and height in the user space of
    // the svg, under the viewBox, preserveAspectRatio and the transforms above it. The svg is a replaced box and is placed before anything
    // inside it is looked at, so its foreignObject boxes are laid out last, once its size is final, as absolutely positioned children whose
    // containing block is the svg: the box takes the viewport's size in the page's own pixels and a matrix carries it to where the user space
    // puts it. Everything that reads a box's transform (painting, hit testing, geometry queries) then sees it where it is.
    private void ResolveForeignObjects()
    {
        StyledTree st = _boxes.Styled;
        if (!st.HasForeign || _out.Count == 0 || st.SourceDocument is not { } doc)
        {
            return;
        }

        // An svg inside another's foreignObject is laid out once the outer one has been; each round finds the hosts that now have fragments.
        var done = new HashSet<int>();
        for (int round = 0; round < 8; round++)
        {
            int from = _absCount;
            int count = _boxes.Count;
            for (int i = 0; i < count; i++)
            {
                if ((BoxKind)_boxes.KindOf(i) != BoxKind.Replaced || _boxes.FirstChildOf(i) < 0 || done.Contains(i))
                {
                    continue;
                }

                Box host = _boxes.Make(i);
                if (host.Node.IsNull || host.Node.Replaced != ReplacedKind.Svg)
                {
                    continue;
                }

                Fragment hf = _out.FragmentOf(host);
                if (hf.IsNull)
                {
                    continue;
                }

                done.Add(i);
                QueueForeignObjects(host, hf, doc);
            }

            if (_absCount == from)
            {
                break;
            }

            int n = _out.Count;
            EnsureOrigins(n);
            FillOrigins(0, n);
            for (int e = from; e < _absCount; e++)
            {
                _token.ThrowIfCancellationRequested();
                _pendFrom = 0;
                _pendFirst = int.MinValue;
                _pendIcb = true;
                ResolveOne(e);
            }

            PropagateAbsoluteOverflow();
        }
    }

    private void QueueForeignObjects(Box host, Fragment hf, Document doc)
    {
        string? markup = host.Node.ReplacedSource;
        int src = host.Node.SourceIndex;
        if (markup is null || src < 0)
        {
            return;
        }

        Rect bb = _out.BorderBoxOf(hf.Index);
        Insets border = _out.BorderOf(hf.Index), pad = _out.PaddingOf(hf.Index);
        double cw = bb.Width - border.Horizontal - pad.Horizontal, ch = bb.Height - border.Vertical - pad.Vertical;
        if (!(cw > 0) || !(ch > 0))
        {
            return;
        }

        SvgHitScene scene = SvgHitScene.Build(markup, doc.GetNode(src), cw, ch, userScale: host.Values.Zoom);
        if (!scene.IsValid)
        {
            return;
        }

        for (Box c = host.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind != BoxKind.Container || (c.Flags & BoxTraits.OutOfFlow) == 0 || c.Node.IsNull || !scene.TryForeign(c.Node.SourceIndex, out SvgHitScene.ForeignPlacement p) || _absCount >= MaxAbsolute)
            {
                continue;
            }

            ComputedValues v = c.Values;
            double z = v.Zoom;
            // The content is styled under the svg's zoom, so it is laid out in a box zoom times the viewport and scaled back by the matrix.
            SvgHitScene.M m = p.Ctm.Then(SvgHitScene.M.Translate(p.X, p.Y)).Then(new SvgHitScene.M(1 / z, 0, 0, 1 / z, 0, 0));
            if (!double.IsFinite(m.A + m.B + m.C + m.D + m.E + m.F))
            {
                continue;
            }

            v.Width = Length.FromPx(p.Width * z);
            v.Height = Length.FromPx(p.Height * z);
            v.MinWidth = v.MinHeight = Length.Zero;
            v.MaxWidth = v.MaxHeight = Length.None;
            v.BoxSizing = BoxSizingKind.BorderBox;
            v.Left = Length.FromPx(pad.Left);
            v.Top = Length.FromPx(pad.Top);
            var fn = new TransformFunction { Kind = TransformKind.Matrix, M = new Matrix4x4((float)m.A, (float)m.B, 0, 0, (float)m.C, (float)m.D, 0, 0, 0, 0, 1, 0, (float)m.E, (float)m.F, 0, 1) };
            v.Transform = new TransformSpec([fn], string.Create(CultureInfo.InvariantCulture, $"matrix({m.A:R}, {m.B:R}, {m.C:R}, {m.D:R}, {m.E:R}, {m.F:R})"));
            v.TransformOrigin = PositionSpec.Origin;
            v.TransformOriginZ = 0;
            v.TransformBox = TransformBoxKind.BorderBox;
            _boxes.SetForeignFrame(c.Index, new BoxTree.ForeignFrame(-p.X * z, -p.Y * z, p.ViewportWidth * z, p.ViewportHeight * z));
            _boxes.SetStyleRow(c.Index, _boxes.Styled.Styles.Derive(_boxes.StyleOf(c.Index), in v));

            Fragment placeholder = _out.AddBox(hf, c, default);
            if (_absCount == _abs.Length)
            {
                Array.Resize(ref _abs, _abs.Length * 2);
            }

            _abs[_absCount++] = new AbsEntry
            {
                Box = c.Index,
                Parent = hf.Index,
                Frag = placeholder.Index,
                Cb = hf.Index,
            };
        }
    }
}
