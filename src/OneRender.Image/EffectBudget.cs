using OneRender.Painting;

namespace OneRender.Image;

// The work effects may still do in one render. The unit is one pixel through one simple pass (a copy or a composite); each effect
// is priced as the pixels it processes times a weight that follows its measured cost, plus a fixed amount for setting it up.
// Counting work rather than time keeps the output the same on every run.
internal sealed class EffectBudget
{
    public const int SetupCost = 4096;

    // Weights per pixel.
    public const int Layer = 4;
    public const int FilterLayer = 8;
    public const int ColorOp = 2;
    public const int Blur = 12;
    public const int MaskLayer = 8;
    public const int Shadow = 12;
    public const int Projection = 16;
    public const int SvgPrimitive = 16;
    public const int Island = 8;

    // A picture larger than this many pixels is allowed proportionally more: 64 units for each of its pixels at the default.
    private const int PicturePixels = 1 << 25;

    // Each further page of a document is allowed this share of the limit again, up to the limit itself.
    private const int PageShare = 128;

    private readonly long _limit;
    private long _left;
    private bool _reported;

    public EffectBudget(long limit) => _left = _limit = limit;

    // The allowance of one picture: the limit, scaled up for a surface so large that honest effects over it would use much of it.
    public static EffectBudget ForPicture(long limit, long pixels) =>
        new(pixels <= PicturePixels ? limit : (long)Int128.Min((Int128)limit * pixels / PicturePixels, long.MaxValue));

    // A new page of a document: what earlier pages used comes back in part, and nothing unused piles up beyond the limit.
    public void NextPage() => _left += Math.Min(_limit / PageShare, _limit - _left);

    public bool CanAfford(long pixels, long weight) => Cost(pixels, weight) <= _left;

    // Takes the cost from what is left, or nothing when it does not fit. A smaller effect later in the list may still fit.
    public bool TryCharge(long pixels, long weight, DiagnosticBag? diagnostics)
    {
        long cost = Cost(pixels, weight);
        if (cost <= _left)
        {
            _left -= cost;
            return true;
        }

        Report(diagnostics);
        return false;
    }

    public void Report(DiagnosticBag? diagnostics)
    {
        if (!_reported && diagnostics is not null)
        {
            _reported = true;
            diagnostics.Add(DiagnosticKind.LimitExceeded, "effects (filters, shadows, masks, opacity and blend layers) or large stacked fills need more work than the limit allows; the rest are drawn without their effect or left out");
        }
    }

    private static long Cost(long pixels, long weight) =>
        pixels > (long.MaxValue - SetupCost) / Math.Max(weight, 1) ? long.MaxValue : (pixels * weight) + SetupCost;

    // The weight of a filter layer with its whole chain (Filter Effects 1 §5).
    public static long FilterWeight(in DisplayItem push)
    {
        long weight = FilterLayer;
        for (int i = 0; i < push.FilterOpCount; i++)
        {
            FilterOp op = push.GetFilterOp(i);
            weight += op.Kind switch
            {
                FilterOpKind.Blur => Blur,
                FilterOpKind.DropShadow => Blur + (2 * ColorOp),
                FilterOpKind.Url => SvgPrimitive * (long)Primitives(push.GetFilterReference(i, out _, out _, out _, out _, out _)),
                _ => ColorOp,
            };
        }

        return weight;
    }

    // How many filter primitives SVG markup holds: each one processes the whole picture.
    public static int Primitives(string? markup)
    {
        if (markup is null)
        {
            return 0;
        }

        int count = 0;
        for (int at = markup.IndexOf("<fe", StringComparison.Ordinal); at >= 0; at = markup.IndexOf("<fe", at + 3, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }
}
