using System.Threading;
using OneRender.Tree;

namespace OneRender.Layout;

/// <summary>
/// CSS inline layout: the engine behind <see cref="IInlineLayout"/> that the block layout uses for every block container whose
/// children are inline-level. It follows CSS Text 3 (white space, line breaking, alignment, spacing), CSS2 §10.8 and CSS Inline 3
/// (line box height, baselines, <c>vertical-align</c>), and CSS Writing Modes 3 with UAX #9 for bidirectional text.
/// See "Inline layout" in <c>docs/architecture.md</c> for the algorithm and its limits.
/// </summary>
/// <remarks>
/// One instance serves one thread at a time. Block layout re-enters it while an atomic inline (an inline-block, for example) is laid
/// out inside a line, so the paragraph state lives in workers kept per nesting level and reused; laying out an unchanged tree again
/// allocates nothing once the workers and the font service's caches are warm.
/// </remarks>
public sealed class InlineLayoutEngine : IInlineLayout, IAtomicInlineHostAware
{
    // The block layout nests atomic inlines to at most 32 levels; one more worker per level plus one for the measuring pass.
    private const int MaxDepth = 40;

    private readonly InlineWorker?[] _workers = new InlineWorker?[MaxDepth];
    private IAtomicInlineHost? _host;
    private int _depth;

    // Whether the content last measured had no atomic inline and no float: its widths asked nothing of the block layout.
    internal bool MeasuredTextOnly { get; private set; }

    /// <summary>Creates an inline layout. Pass it to <see cref="BlockLayoutEngine"/>, which supplies the atomic-inline services.</summary>
    public InlineLayoutEngine()
    {
    }

    // Frees the workers' per-box tables; the next inline layout makes them again. Between layouts only.
    internal void ReleaseWorkers()
    {
        Array.Clear(_workers);
        _prepared = null;
        _lines = null;
    }

    private Dictionary<int, InlineWorker.PreparedParagraph>? _prepared;
    private FragmentTree? _lines;
    private bool _keepPrepared;

    // Off only for the test that compares the two.
    internal static bool ReusePreparedParagraphs { get => !t_reusePreparedParagraphsOff; set => t_reusePreparedParagraphsOff = !value; }

    [System.ThreadStatic]
    private static bool t_reusePreparedParagraphsOff;

    // Between these two the box tree is one layout's: paragraphs prepared once are placed from what was kept.
    internal void BeginLayout()
    {
        _keepPrepared = ReusePreparedParagraphs;
        _prepared = null;
        _lines = null;
    }

    internal void EndLayout()
    {
        _keepPrepared = false;
        _prepared = null;
        _lines = null;
        foreach (InlineWorker? worker in _workers)
        {
            if (worker is not null)
            {
                worker.Prepared = null;
                worker.Lines = null;
            }
        }
    }

    private InlineWorker Worker(BoxTree? boxes)
    {
        InlineWorker worker = _workers[_depth] ??= new InlineWorker();
        worker.Prepared = _keepPrepared ? _prepared ??= [] : null;
        worker.Lines = _keepPrepared && boxes is not null ? (_lines?.Boxes == boxes ? _lines : _lines = new FragmentTree(boxes)) : null;
        return worker;
    }

    /// <inheritdoc />
    public void SetHost(IAtomicInlineHost host)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
    }

    /// <inheritdoc />
    public InlineLayoutResult Layout(in InlineLayoutRequest request, FragmentTree output, Fragment parent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (_depth >= MaxDepth)
        {
            return new InlineLayoutResult(0, 0, double.NaN, double.NaN);
        }

        InlineWorker worker = Worker(request.Container.Tree);
        _depth++;
        try
        {
            return worker.Layout(in request, output, parent, _host, cancellationToken);
        }
        finally
        {
            _depth--;
        }
    }

    /// <inheritdoc />
    public void Measure(Box container, IFontProvider fonts, out double minContent, out double maxContent)
    {
        minContent = 0;
        maxContent = 0;
        MeasuredTextOnly = false;
        if (container.IsNull || fonts is null || _depth >= MaxDepth)
        {
            return;
        }

        InlineWorker worker = Worker(container.Tree);
        _depth++;
        try
        {
            worker.Measure(container, fonts, _host, out minContent, out maxContent);
            MeasuredTextOnly = worker.TextOnly;
        }
        finally
        {
            _depth--;
        }
    }
}
