using OneRender.Style;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    // CSSOM §7.1: a grid container's resolved grid-template-columns and -rows are its used track sizes, so layout leaves them on the
    // container's fragment. A subgrid's axis is its parent's tracks and is not recorded.
    private double[] _trackSizes = new double[16];

    private void RecordGridTracks(GridLevel L)
    {
        for (int k = 0; k < L.CtxCount; k++)
        {
            ref GCtx cx = ref L.Ctx[k];
            if (cx.LaneAxis >= 0 || (k > 0 && cx.Frag < 0))
            {
                continue;
            }

            GridAxis cols = L.AxisOf(k, 0), rows = L.AxisOf(k, 1);
            bool hasCols = !cx.Sub0, hasRows = !cx.Sub1;
            int nc = hasCols ? cols.Count : 0, nr = hasRows ? rows.Count : 0;
            if (_trackSizes.Length < nc + nr)
            {
                _trackSizes = new double[Math.Max(nc + nr, _trackSizes.Length * 2)];
            }

            for (int i = 0; i < nc; i++)
            {
                _trackSizes[i] = cols.Collapsed[i] ? 0 : Math.Max(0, cols.End[i] - cols.Start[i]);
            }

            for (int i = 0; i < nr; i++)
            {
                _trackSizes[nc + i] = rows.Collapsed[i] ? 0 : Math.Max(0, rows.End[i] - rows.Start[i]);
            }

            _out.SetGridTracks(cx.Frag, hasCols, cols.Before, cols.Explicit, _trackSizes.AsSpan(0, nc), hasRows, rows.Before, rows.Explicit, _trackSizes.AsSpan(nc, nr));
        }

        // Only items with a percentage margin are asked for their area's size.
        for (int k = 0; k < L.CtxCount; k++)
        {
            ref GCtx cx = ref L.Ctx[k];
            for (int i = 0; i < cx.ItemCount; i++)
            {
                ref GItem it = ref L.Item[cx.FirstItem + i];
                if (it.Frag < 0 || !it.HasAreaWidth || cx.LaneAxis >= 0)
                {
                    continue;
                }

                ref readonly ComputedValues v = ref _boxes.Make(it.Box).Values;
                if (v.MarginLeft.IsPercentage || v.MarginRight.IsPercentage || v.MarginTop.IsPercentage || v.MarginBottom.IsPercentage)
                {
                    _out.SetGridAreaBasis(it.Frag, it.AreaWidth);
                }
            }
        }
    }
}
