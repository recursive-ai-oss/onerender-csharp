using OneRender.Tree;
using OneRender.Text;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    private IReadOnlyList<PageFontFace>? _fontFaces;
    private int _fontStatusSeen = -1;
    private readonly Queue<FontFaceChange> _fontChanges = new();

    /// <summary>
    /// Raised, after the operation that caused it, when the page's <c>@font-face</c> faces changed: a face was added or removed (the
    /// style sheets changed, or a media condition flipped) or a face loaded or failed. Take the details with <see cref="TryDequeueFontFaceChange"/>.
    /// Checked at the end of <see cref="Advance"/>, <see cref="Flush"/>, a resize and every call of the font face methods.
    /// </summary>
    public event EventHandler? FontFacesChanged;

    /// <summary>
    /// The page's <c>@font-face</c> faces in the order of their rules, with their load status (CSS Font Loading 3 §2: what <c>document.fonts</c>
    /// holds). Fonts load on the calling thread through the host's resolver, the first time text needs a face, so a face is
    /// <see cref="FontFaceStatus.Unloaded"/> until then and never <see cref="FontFaceStatus.Loading"/> to any caller.
    /// </summary>
    /// <remarks>
    /// Because loading is synchronous, <c>document.fonts.status</c> is always <c>loaded</c> and <c>document.fonts.ready</c> may resolve at the
    /// first microtask checkpoint after the flush or frame that laid out the text returned: by then every face that layout needed has loaded or
    /// failed. The runtime fires <c>loadingdone</c> (and <c>loadingerror</c> for a face that went to <see cref="FontFaceStatus.Error"/>) from
    /// the <see cref="FontFaceChangeKind.StatusChanged"/> entries of that operation.
    /// </remarks>
    /// <returns>A new list.</returns>
    public IReadOnlyList<PageFontFace> GetFontFaces()
    {
        FlushPending();
        NoteFontFaces();
        return _fontFaces ?? [];
    }

    /// <summary>The number of changes waiting for <see cref="TryDequeueFontFaceChange"/>.</summary>
    public int PendingFontFaceChangeCount => _fontChanges.Count;

    /// <summary>Takes the oldest font face change (<see cref="FontFacesChanged"/> says when there is one).</summary>
    /// <param name="change">The change.</param>
    /// <returns>False when none is waiting.</returns>
    public bool TryDequeueFontFaceChange(out FontFaceChange change)
    {
        NoteFontFaces();
        return _fontChanges.TryDequeue(out change);
    }

    /// <summary>
    /// Loads the faces of <paramref name="family"/> that cover a character of <paramref name="text"/> now (<c>document.fonts.load()</c>,
    /// <c>FontFace.load()</c>) and returns them with their status.
    /// </summary>
    /// <param name="family">The family name.</param>
    /// <param name="text">The text to cover; empty loads every face of the family.</param>
    /// <returns>The faces that matched.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public IReadOnlyList<PageFontFace> LoadFontFaces(string family, string text)
    {
        FlushPending();
        IFontResourceResolver? saved = EnterFontScope();
        try
        {
            IReadOnlyList<PageFontFace> r = _options.Fonts.Catalog.LoadFontFaces(family, text);
            NoteFontFaces();
            return r;
        }
        finally
        {
            ExitFontScope(saved);
        }
    }

    /// <summary>
    /// Loads the faces of <paramref name="family"/> that text of this weight, style and stretch is set in and that cover a character of
    /// <paramref name="text"/>: <c>document.fonts.load()</c> with a font such as <c>bold 1em X</c> fetches the bold face alone.
    /// See <see cref="FontCatalog.LoadFontFaces(string, string, float, Style.FontStyleKind, float, float)"/> for the units and errors.
    /// </summary>
    /// <param name="family">The family name.</param>
    /// <param name="text">The text to cover; empty leaves no face out for its <c>unicode-range</c>.</param>
    /// <param name="weight">The <c>font-weight</c>, from 1 to 1000.</param>
    /// <param name="style">The <c>font-style</c> keyword.</param>
    /// <param name="obliqueAngle">The angle in degrees for oblique, from -90 to 90.</param>
    /// <param name="stretch">The <c>font-stretch</c> as a percentage of normal.</param>
    /// <returns>The faces that matched.</returns>
    public IReadOnlyList<PageFontFace> LoadFontFaces(string family, string text, float weight, Style.FontStyleKind style, float obliqueAngle, float stretch)
    {
        FlushPending();
        IFontResourceResolver? saved = EnterFontScope();
        try
        {
            IReadOnlyList<PageFontFace> r = _options.Fonts.Catalog.LoadFontFaces(family, text, weight, style, obliqueAngle, stretch);
            NoteFontFaces();
            return r;
        }
        finally
        {
            ExitFontScope(saved);
        }
    }

    /// <summary>True when every face that <see cref="LoadFontFaces(string, string, float, Style.FontStyleKind, float, float)"/> would load is loaded or failed (<c>document.fonts.check()</c>).</summary>
    /// <param name="family">The family name.</param>
    /// <param name="text">The text to cover.</param>
    /// <param name="weight">The <c>font-weight</c>, from 1 to 1000.</param>
    /// <param name="style">The <c>font-style</c> keyword.</param>
    /// <param name="obliqueAngle">The angle in degrees for oblique, from -90 to 90.</param>
    /// <param name="stretch">The <c>font-stretch</c> as a percentage of normal.</param>
    /// <returns>Whether nothing would have to load.</returns>
    public bool CheckFontFaces(string family, string text, float weight, Style.FontStyleKind style, float obliqueAngle, float stretch)
    {
        FlushPending();
        return _options.Fonts.Catalog.CheckFontFaces(family, text, weight, style, obliqueAngle, stretch);
    }

    /// <summary>Loads one face of <see cref="GetFontFaces"/> by itself (<c>FontFace.load()</c>).</summary>
    /// <param name="index">The <see cref="PageFontFace.Index"/> of the face.</param>
    /// <returns>The face with its status after loading.</returns>
    /// <exception cref="ArgumentOutOfRangeException">No face has this index.</exception>
    public PageFontFace LoadFontFace(int index)
    {
        FlushPending();
        IFontResourceResolver? saved = EnterFontScope();
        try
        {
            PageFontFace r = _options.Fonts.Catalog.LoadFontFace(index);
            NoteFontFaces();
            return r;
        }
        finally
        {
            ExitFontScope(saved);
        }
    }

    /// <summary>True when every face of <paramref name="family"/> that covers <paramref name="text"/> is loaded or failed (<c>document.fonts.check()</c>); a family with no <c>@font-face</c> rule counts as loaded.</summary>
    /// <param name="family">The family name.</param>
    /// <param name="text">The text to cover.</param>
    /// <returns>Whether nothing would have to load.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public bool CheckFontFaces(string family, string text) => _options.Fonts.Catalog.CheckFontFaces(family, text);

    /// <summary>
    /// Tells the page that a font file it was told was not there yet (<see cref="HtmlPageOptions.FontPending"/>) may be there now: the
    /// waiting faces are asked for again, and only the text set in their families is laid out and painted again. One call takes every file
    /// that has arrived. A face whose file is still not there goes on waiting.
    /// </summary>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns><see cref="InputOutcome.Relaid"/> when a face was waiting; <see cref="Generation"/> has moved, so paint again.</returns>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public InputOutcome FontArrived(CancellationToken cancellationToken = default)
    {
        FlushPending();
        InputOutcome outcome = FlushStates(cancellationToken);
        if (_page.Styled.Frames is { } frames && frames.FontArrived(cancellationToken))
        {
            _pointerFrame = null;
            _repaintList = null;
            _generation++;
            outcome |= InputOutcome.Relaid;
        }

        FontCatalog catalog = _options.Fonts.Catalog;
        int version = catalog.Version;
        bool hidden = catalog.HasBlocked;
        HashSet<string> families = catalog.RetryPendingFaces();
        if (families.Count == 0)
        {
            return outcome;
        }

        // Text that was held back may be laid out just as before and only now be painted (its font failed, or its block period is
        // over), which no comparison of fragments shows.
        if (hidden)
        {
            _repaintList = null;
        }

        IFontResourceResolver? saved = EnterFontScope();
        try
        {
            HtmlPage before = _page;
            if (!DisableInPlaceRestyle && before.TryFontsArrived(new StyleSource(CurrentView()), families, version, _motionNow = Math.Max(_motionNow, _lastTime), cancellationToken))
            {
                _generation++;
                _hits.Invalidate();
                SettleContainers(cancellationToken);
                return outcome | InputOutcome.Relaid | ClampScrollPositions();
            }

            outcome |= Rebuild(cancellationToken);
            _page.Scroll.Remap(before.Styled, _page.Styled);
            return outcome;
        }
        finally
        {
            ExitFontScope(saved);
            NoteFontFaces();
        }
    }

    /// <summary>
    /// Tells the page that the block period of one or more pending fonts is over: <see cref="HtmlPageOptions.FontBlocking"/> (or
    /// <see cref="IFontResourceResolver.IsBlocking"/>) is asked again about each font it held text for, and that text is painted in the
    /// fallback. Nothing is laid out. One call takes every period that has ended; calling it when none has does nothing.
    /// <see cref="FontArrived"/> needs no call of this before it.
    /// </summary>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns><see cref="InputOutcome.Relaid"/> when there is more text to paint; <see cref="Generation"/> has moved, so paint again.</returns>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public InputOutcome FontBlockEnded(CancellationToken cancellationToken = default)
    {
        FlushPending();
        InputOutcome outcome = FlushStates(cancellationToken);
        bool changed = _page.Styled.Frames is { } frames && frames.FontBlockEnded(cancellationToken);
        if (changed)
        {
            _pointerFrame = null;
        }

        FontCatalog catalog = _options.Fonts.Catalog;
        if (catalog.HasBlocked)
        {
            IFontResourceResolver? saved = EnterFontScope();
            try
            {
                changed |= catalog.EndBlocks();
            }
            finally
            {
                ExitFontScope(saved);
            }
        }

        if (!changed)
        {
            return outcome;
        }

        _repaintList = null;
        _generation++;
        return outcome | InputOutcome.Relaid;
    }

    private HtmlPage.PageFontResolver? _fontResolver;

    // Faces load the first time layout needs them, which can be long after the page was made; the page's own resolver is in place for the
    // duration of an operation that may lay out, and the catalog's previous one is put back after, as when the page was built.
    private IFontResourceResolver? EnterFontScope()
    {
        FontCatalog catalog = _options.Fonts.Catalog;
        IFontResourceResolver? saved = catalog.Resolver;
        if (_options.StylesheetBytes is { } bytes)
        {
            catalog.ScopeResolver(_fontResolver ??= new HtmlPage.PageFontResolver(bytes, _options.BaseUrl, _options.FontPending, _options.FontBlocking));
        }

        return saved;
    }

    private void ExitFontScope(IFontResourceResolver? saved) => _options.Fonts.Catalog.ScopeResolver(saved);

    // Compares the catalog with the last list handed out and queues what differs. One int comparison while nothing happened.
    private void NoteFontFaces()
    {
        FontCatalog catalog = _options.Fonts.Catalog;
        if (_fontFaces is not null && catalog.StatusVersion == _fontStatusSeen)
        {
            return;
        }

        _fontStatusSeen = catalog.StatusVersion;
        IReadOnlyList<PageFontFace> now = catalog.GetFontFaces();
        IReadOnlyList<PageFontFace>? before = _fontFaces;
        _fontFaces = now;
        if (before is null)
        {
            return;
        }

        int queued = _fontChanges.Count;
        var matched = new bool[now.Count];
        foreach (PageFontFace old in before)
        {
            int found = -1;
            for (int i = 0; i < now.Count && found < 0; i++)
            {
                if (!matched[i] && SameFace(old, now[i]))
                {
                    found = i;
                }
            }

            if (found < 0)
            {
                _fontChanges.Enqueue(new FontFaceChange(FontFaceChangeKind.Removed, old));
                continue;
            }

            matched[found] = true;
            if (now[found].Status != old.Status)
            {
                _fontChanges.Enqueue(new FontFaceChange(FontFaceChangeKind.StatusChanged, now[found]));
            }
        }

        for (int i = 0; i < now.Count; i++)
        {
            if (!matched[i])
            {
                _fontChanges.Enqueue(new FontFaceChange(FontFaceChangeKind.Added, now[i]));
            }
        }

        if (_fontChanges.Count > queued)
        {
            while (_fontChanges.Count > MaxFontChanges)
            {
                _fontChanges.Dequeue();
            }

            FontFacesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private const int MaxFontChanges = 4096;

    // Two entries are the same face when their descriptors and sources are: a rebuild of the page makes new entries for the same rules.
    private static bool SameFace(PageFontFace a, PageFontFace b)
    {
        if (!string.Equals(a.Family, b.Family, StringComparison.Ordinal) || !string.Equals(a.Style, b.Style, StringComparison.Ordinal)
            || !string.Equals(a.Weight, b.Weight, StringComparison.Ordinal) || !string.Equals(a.Stretch, b.Stretch, StringComparison.Ordinal)
            || !string.Equals(a.UnicodeRange, b.UnicodeRange, StringComparison.Ordinal) || a.Sources.Count != b.Sources.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Sources.Count; i++)
        {
            if (a.Sources[i].Kind != b.Sources[i].Kind || !string.Equals(a.Sources[i].Value, b.Sources[i].Value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }
}
