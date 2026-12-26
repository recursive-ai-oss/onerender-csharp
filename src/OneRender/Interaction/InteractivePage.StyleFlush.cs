using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Styles without layout. A style-only flush runs the cascade for the document's current version and keeps the result beside the page, whose
// boxes and layout stay at the version they show. The next ordinary flush starts from that result: it does not run the cascade again for
// what is up to date.
public sealed partial class InteractivePage
{
    // The cascade of a version of the document that the page does not show yet.
    private sealed class StyleStep
    {
        public required WorkingSnapshot To;

        // The cascade, with the interaction and form state moved to this version's nodes.
        public required DocumentStyles Styles;

        // The net change from the version the page shows, and everything the cascades since then restyled, in the numbering of To.
        public required DocumentChanges Changes;
        public required bool Full;
        public required IReadOnlyList<int> Restyled;
        public required IReadOnlyList<int>? PseudoMayDiffer;

        // Those of Restyled whose styles differ from the page's in custom properties at most, ascending.
        public required IReadOnlyList<int> CustomOnly;

        // What the latest cascade alone restyled.
        public required RestyleResult Last;

        // The page as it was when the step was made: a step whose page has moved on (a state change, a flush) is of no use.
        public required WorkingSnapshot PageSnapshot;
        public required DocumentStyles PageView;
        public required LiveDocumentStyles? PageLive;

        // Whether these styles were given out for one element without the layout the containers elsewhere call for: the styles of
        // the elements inside those still answer for the sizes of the last layout.
        public bool LeftContainers;

        // The latest element and property found to need no layout for these styles, so that asking again reads nothing.
        public (MutableNode Element, string Property) NotReached;

        // What is known about query containers under these styles. Neither changes while the step lasts, and script may ask for many
        // styles of one step: whether an element or an ancestor of it in the flat tree is a container, by node index, for those walked so
        // far, and whether the latest cascade restyled a container.
        public Dictionary<int, bool>? InContainer;
        public bool? RestyledContainer;
    }

    // For tests: how many elements were looked at to find query containers.
    internal int ContainerLooks;

    // The element the style-only flush in progress is asked about; null when every element's style is asked for.
    private MutableNode _askedStyleOf;

    // The one property of it that is read; null when any of them may be.
    private string? _askedProperty;

    private StyleStep? _styleStep;

    /// <summary>
    /// Brings the styles up to the document's current version and returns them, without building boxes, laying out or painting: what
    /// <c>getComputedStyle</c> needs of properties that do not depend on layout. The page still shows what it showed, and
    /// <see cref="HasPendingChanges"/> stays true. The next flush, input or layout query builds and lays out everything that changed since
    /// the last one, across any number of calls of this method, without running the cascade again for what is already up to date. When
    /// nothing changed since the latest call or flush, the same object is returned and nothing is allocated.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Pending edits are committed and taken in first. The styles are of the document's current snapshot: <c>MutableDocument.Snapshot().ToNode</c>
    /// gives the node to ask them about, without the layout that <see cref="NodeOf"/> does. A node of another version is refused by the styles.
    /// They include hover, active,
    /// focus and form state. They give the colors of unvisited links. They hold no animated values: the values of running transitions
    /// and animations are read through <see cref="GetResolvedValue(Node, string, PseudoElementTarget)"/>, which lays out.
    /// </para>
    /// <para>
    /// A call is a style change event (CSS Transitions 1 section 3): a transition or animation that a later change starts begins from
    /// the values returned here, as after <c>getComputedStyle</c> in a browser.
    /// </para>
    /// <para>
    /// The method does a whole flush, layout included, when the styles depend on it (a page with query containers and a change that can move a box), when the change takes away or moves the focused, hovered or pressed element, when it changes form controls or their
    /// state, and when a transition or animation has to start from an earlier call's styles. <see cref="Flush"/> reports that change.
    /// </para>
    /// </remarks>
    /// <param name="cancellationToken">Cancels the work; the next call does it again.</param>
    /// <returns>The styles.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public DocumentStyles FlushStyles(CancellationToken cancellationToken = default)
    {
        _askedStyleOf = default;
        _askedProperty = null;
        return FlushStylesCore(cancellationToken);
    }

    /// <summary>
    /// <see cref="FlushStyles(CancellationToken)"/> for a caller that reads the style of one element, such as <c>getComputedStyle</c>. It lays out
    /// only when that style can depend on layout: when the element or an ancestor of it in the flat tree is a query container (CSS Conditional 5
    /// sections 5 and 6), however many containers the page has elsewhere, and the change can move a box.
    /// </summary>
    /// <param name="element">The element, or a text or other node whose parent element is meant; a node outside the document depends on nothing.</param>
    /// <param name="cancellationToken">Cancels the work; the next call does it again.</param>
    /// <returns>The styles. Read those of <paramref name="element"/>, its ancestors and their pseudo-elements: the styles of elements inside other
    /// query containers may still answer for the sizes of the last layout.</returns>
    /// <exception cref="ArgumentException"><paramref name="element"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public DocumentStyles FlushStylesFor(MutableNode element, CancellationToken cancellationToken = default) => FlushStylesOf(element, null, cancellationToken);

    /// <summary>
    /// <see cref="FlushStylesFor(MutableNode, CancellationToken)"/> for a caller that reads one property of one element, such as
    /// <c>getComputedStyle(element).visibility</c>. Inside a query container it also leaves out the layout when no rule under
    /// <c>@container</c> can declare that property for the element or an ancestor of it (CSS Conditional 5 section 5). This is answered for
    /// <c>display</c>, <c>float</c>, <c>position</c>, <c>visibility</c>, <c>direction</c>, <c>pointer-events</c> and <c>cursor</c>; for any other
    /// property the call is the same as the one without it.
    /// </summary>
    /// <param name="element">The element, or a text or other node whose parent element is meant.</param>
    /// <param name="property">The longhand property that will be read, ASCII case-insensitive.</param>
    /// <param name="cancellationToken">Cancels the work; the next call does it again.</param>
    /// <returns>The styles. Read <paramref name="property"/> of <paramref name="element"/> or of its pseudo-elements: other values of elements
    /// inside query containers may still answer for the sizes of the last layout.</returns>
    /// <exception cref="ArgumentException"><paramref name="element"/> is null.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public DocumentStyles FlushStylesFor(MutableNode element, string property, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(property);
        return FlushStylesOf(element, property, cancellationToken);
    }

    private DocumentStyles FlushStylesOf(MutableNode element, string? property, CancellationToken cancellationToken)
    {
        if (element.IsNull)
        {
            throw new ArgumentException("The element is null.", nameof(element));
        }

        _askedStyleOf = element;
        _askedProperty = property;
        try
        {
            return FlushStylesCore(cancellationToken);
        }
        finally
        {
            _askedStyleOf = default;
            _askedProperty = null;
        }
    }

    private DocumentStyles FlushStylesCore(CancellationToken cancellationToken)
    {
        if (_mutable is null)
        {
            throw new InvalidOperationException("The page follows no mutable document.");
        }

        // A listener that runs during a flush sees the page as it was until the flush ends.
        if (_flushing || _disposed)
        {
            return CurrentView();
        }

        if (!_mediaSynced)
        {
            EnsureMediaSynced();
        }

        if (_mediaRelayout)
        {
            FlushMediaRelayout();
        }

        ApplyHostStates();
        ShowMovedStates(cancellationToken);
        MutableDocument md = _mutable;
        if (!md.HasPendingChanges)
        {
            StyleStep? step = PendingStep();
            if (step is not null && step.To.Version == md.Version && !Feed.HasPending(_bridge.Doc, step.To) && !(step.LeftContainers && StylesNeedLayout(step)))
            {
                return step.Styles;
            }

            if (step is null && _snap!.Version == md.Version && !Feed.HasPending(_bridge.Doc, _snap))
            {
                return CurrentView();
            }
        }

        _flushing = true;
        OneRender.Text.IFontResourceResolver? savedResolver = EnterFontScope();
        DocumentStyles? styles;
        try
        {
            styles = TryFlushStyles(cancellationToken);
        }
        finally
        {
            _flushing = false;
            ExitFontScope(savedResolver);
            NoteFontFaces();
        }

        SettleDetachedHover();
        if (styles is not null)
        {
            return styles;
        }

        FlushPending();
        if (md.HasPendingChanges || md.Version == _snap!.Version)
        {
            return CurrentView();
        }

        // The edits since the last flush cancelled out, so the page kept its snapshot; the caller still gets styles of the document's current one.
        WorkingSnapshot to = md.Snapshot(cancellationToken);
        _styleStep = NextStep(null, to, md.ChangesSince(_snap!), cancellationToken);
        return _styleStep.Styles;
    }

    /// <summary>
    /// Sets the custom properties registered from script (<c>CSS.registerProperty</c>, CSS Properties and Values API 1 section 3) and styles
    /// the page again. They take part in every later style and layout beside the document's <c>@property</c> rules; the list of an earlier call
    /// is replaced. Transitions and animations do not interpolate them.
    /// </summary>
    /// <param name="properties">The registrations; empty removes them, and a list that registers what is registered already does nothing. The list is kept, so do not change it afterwards.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns><see cref="InputOutcome.Relaid"/> when the page must be painted again, otherwise <see cref="InputOutcome.None"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="properties"/> is null.</exception>
    /// <exception cref="OperationCanceledException">Cancelled while restyling; calling again finishes the work.</exception>
    public InputOutcome SetRegisteredProperties(IReadOnlyList<RegisteredProperty> properties, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(properties);
        FlushPending();
        DocumentStyles before = CurrentView();
        if (SameRegistrations(before.Context.RegisteredProperties, properties))
        {
            return InputOutcome.None;
        }

        InputOutcome outcome = FlushStates(cancellationToken);
        before = CurrentView();
        return outcome | Restyled(before.WithContext(before.Context.WithRegisteredProperties(properties), cancellationToken), "registered properties", cancellationToken);
    }

    // Names are unique in a list, so two lists of the same size that agree name by name register the same.
    private static bool SameRegistrations(IReadOnlyList<RegisteredProperty> a, IReadOnlyList<RegisteredProperty> b)
    {
        if (a.Count != b.Count)
        {
            return false;
        }

        var byName = new Dictionary<string, RegisteredProperty>(a.Count, StringComparer.Ordinal);
        foreach (RegisteredProperty p in a)
        {
            byName[p.Name] = p;
        }

        foreach (RegisteredProperty p in b)
        {
            if (!byName.TryGetValue(p.Name, out RegisteredProperty? was) || was.Syntax != p.Syntax || was.Inherits != p.Inherits || was.InitialValue != p.InitialValue)
            {
                return false;
            }
        }

        return true;
    }

    // Null when the styles cannot be had without a whole flush.
    private DocumentStyles? TryFlushStyles(CancellationToken ct)
    {
        MutableDocument md = _mutable!;
        while (true)
        {
            md.Commit();
            WorkingSnapshot to = md.Snapshot(ct);
            if (Feed.HasPending(_bridge.Doc, to))
            {
                return null;
            }

            StyleStep? prior = PendingStep();
            if (prior is not null && prior.To.Version == to.Version)
            {
                if (prior.LeftContainers && StylesNeedLayout(prior))
                {
                    return null;
                }

                return prior.Styles;
            }

            if (prior is null && to.Version == _snap!.Version)
            {
                return CurrentView();
            }

            DocumentChanges changes = md.ChangesSince(_snap!);
            if (changes.IsApproximate || TakesStateNodes(changes, to) || TouchesFormState(changes, to))
            {
                return null;
            }

            StyleStep step = NextStep(prior, to, changes, ct);
            if (prior is not null && StartsMotion(prior, step))
            {
                _carriedOutcome |= ShowStep(prior, ct);
                continue;
            }

            if (StylesNeedLayout(step))
            {
                // The whole flush that follows takes this cascade over.
                _styleStep = step;
                return null;
            }

            _styleStep = step;
            return step.Styles;
        }
    }

    // The latest style-only flush, while the page is still as that flush found it.
    private StyleStep? PendingStep()
    {
        StyleStep? s = _styleStep;
        if (s is not null && (_viewStale || !ReferenceEquals(s.PageSnapshot, _snap) || !ReferenceEquals(s.PageView, _view) || !ReferenceEquals(s.PageLive, _live)))
        {
            _styleStep = s = null;
        }

        return s;
    }

    // The cascade of `to`, from the latest style-only flush or else from the styles the page shows. Changes nothing the page shows.
    private StyleStep NextStep(StyleStep? prior, WorkingSnapshot to, DocumentChanges changes, CancellationToken ct)
    {
        DocumentStyles pageView = CurrentView();
        WorkingSnapshot from = prior?.To ?? _snap!;
        DocumentStyles view = prior?.Styles ?? pageView;

        // The restyle moves the interaction and form state of the styles it starts from to the new nodes. Live styles, which hold a few
        // arrays the size of the document, are made only when the page is brought up to date.
        RestyleResult rs = view.Restyle(prior is null ? changes : _mutable!.ChangesSince(from), from, to, ct);

        bool full = rs.FullRecompute || (prior?.Full ?? false);
        IReadOnlyList<int> restyled = full ? [] : rs.RestyledElements;
        IReadOnlyList<int>? pseudo = rs.PseudoElementsMayDiffer;
        IReadOnlyList<int> customOnly = full ? [] : rs.CustomPropertiesOnly;
        if (prior is not null && !full)
        {
            var map = new int[from.Document.NodeCount];
            from.MapTo(to, map);
            customOnly = CustomOnlySince(restyled, customOnly, prior, map);
            restyled = Union(restyled, prior.Restyled, map);
            pseudo = prior.PseudoMayDiffer is null ? pseudo : Union(pseudo ?? [], prior.PseudoMayDiffer, map);
        }

        return new StyleStep
        {
            To = to,
            Styles = rs.Styles,
            Changes = changes,
            Full = full,
            Restyled = restyled,
            PseudoMayDiffer = pseudo,
            CustomOnly = customOnly,
            Last = rs,
            PageSnapshot = _snap!,
            PageView = pageView,
            PageLive = _live,
            LeftContainers = prior?.LeftContainers ?? false,
        };
    }

    // An element restyled by more than one cascade differs in custom properties only when each cascade that restyled it says so.
    private static int[] CustomOnlySince(IReadOnlyList<int> now, IReadOnlyList<int> nowCustom, StyleStep earlier, int[] map)
    {
        var set = new SortedSet<int>(nowCustom);
        var others = new HashSet<int>(now);
        others.ExceptWith(nowCustom);
        var earlierCustom = new HashSet<int>(earlier.CustomOnly);
        foreach (int i in earlier.Restyled)
        {
            if (i >= map.Length || map[i] < 0)
            {
                continue;
            }

            if (!earlierCustom.Contains(i))
            {
                set.Remove(map[i]);
            }
            else if (!others.Contains(map[i]))
            {
                set.Add(map[i]);
            }
        }

        return [.. set];
    }

    private static int[] Union(IReadOnlyList<int> now, IReadOnlyList<int> earlier, int[] map)
    {
        var set = new SortedSet<int>(now);
        foreach (int i in earlier)
        {
            if (i < map.Length && map[i] >= 0)
            {
                set.Add(map[i]);
            }
        }

        return [.. set];
    }

    // Shows a style-only flush's version of the document: the ordinary flush up to that point, without running its cascade again.
    private InputOutcome ShowStep(StyleStep step, CancellationToken ct)
    {
        _styleStep = null;
        MutationFlushCount++;
        InputOutcome outcome = ApplyStep(step, ct);
        ReleaseGoneFrames();
        SettleDetachedHover();
        return outcome;
    }

    // The elements the latest cascade of a step looked at.
    private static IEnumerable<Node> LastRestyled(StyleStep step)
    {
        Document doc = step.To.Document;
        if (step.Last.FullRecompute)
        {
            for (int i = 0; i < doc.NodeCount; i++)
            {
                Node n = doc.GetNode(i);
                if (n.IsElement)
                {
                    yield return n;
                }
            }

            yield break;
        }

        foreach (int i in step.Last.RestyledElements)
        {
            yield return doc.GetNode(i);
        }

        if (step.Last.PseudoElementsMayDiffer is { } others)
        {
            foreach (int i in others)
            {
                yield return doc.GetNode(i);
            }
        }
    }

    private static bool Mentions(DocumentStyles styles, string word)
    {
        foreach (StyleSheetInfo info in styles.Sheets)
        {
            if (info.Sheet.Mentions(word))
            {
                return true;
            }
        }

        return false;
    }

    // CSS Conditional 5 sections 5 and 6: container queries and container units answer from the containers' laid-out sizes. Units need no
    // @container rule and can sit in a style attribute, so any query container counts.
    private bool StylesNeedLayout(StyleStep step)
    {
        if (_askedProperty is not null && step.NotReached.Property == _askedProperty && step.NotReached.Element == _askedStyleOf)
        {
            return false;
        }

        if (!_page.MayHaveContainers && !step.LeftContainers && !RestyledAContainer(step))
        {
            return false;
        }

        // Size queries and container units answer from containers above the element, or from itself for its pseudo-elements. Where none
        // of those is a container, no style on the way down depends on a laid-out size.
        if (!_askedStyleOf.IsNull && !InAContainer(step, _askedStyleOf))
        {
            step.LeftContainers = true;
            return false;
        }

        if (!_askedStyleOf.IsNull && _askedProperty is { } property && !QueriesMayReach(step, _askedStyleOf, property))
        {
            step.LeftContainers = true;
            step.NotReached = (_askedStyleOf, property);
            return false;
        }

        // Where no box moves, every container keeps its size.
        return !MovesNoBox(step);
    }

    private bool RestyledAContainer(StyleStep step)
    {
        if (step.RestyledContainer is { } known)
        {
            return known;
        }

        bool found = false;
        foreach (Node n in LastRestyled(step))
        {
            if (IsContainer(step, n))
            {
                found = true;
                break;
            }
        }

        step.RestyledContainer = found;
        return found;
    }

    private bool InAContainer(StyleStep step, MutableNode element)
    {
        Node start = step.To.ToNode(element), end = start;
        Dictionary<int, bool> known = step.InContainer ??= [];
        bool found = false;
        for (; !end.IsNull; end = end.FlatParent)
        {
            if (!end.IsElement)
            {
                continue;
            }

            if (known.TryGetValue(end.Index, out found))
            {
                break;
            }

            if (IsContainer(step, end))
            {
                found = true;
                known.Add(end.Index, true);
                break;
            }
        }

        // The elements passed on the way up have the same answer.
        for (Node n = start; !n.Equals(end); n = n.FlatParent)
        {
            if (n.IsElement)
            {
                known.Add(n.Index, found);
            }
        }

        return found;
    }

    private static readonly CascadeProperty ContainerType = new("container-type");

    // Reads the stored value: a computed value is written out as text each time it is asked for.
    private bool IsContainer(StyleStep step, Node element)
    {
        ContainerLooks++;
        return step.Styles.GetStyle(element) is { } style && ContainerType.ValueIn(style) is { IsInitial: false } type
            && !type.Text.Equals("normal", StringComparison.OrdinalIgnoreCase);
    }

    // CSS Transitions 1 section 3 and CSS Animations 1 section 3: whether the change from the styles of the earlier style change event to these
    // starts or restarts something, which needs the earlier event's styles as the page's own.
    private static bool StartsMotion(StyleStep earlier, StyleStep step)
    {
        bool pseudos = Mentions(step.Styles, "transition") || Mentions(step.Styles, "animation");
        foreach (Node n in LastRestyled(step))
        {
            MutableNode m = step.To.ToMutable(n);
            if (!earlier.To.Contains(m))
            {
                continue;
            }

            Node old = earlier.To.ToNode(m);
            // Starting from the earlier styles gives what starting from the page's gives where the two agree on the element.
            Node shown = earlier.PageSnapshot.Contains(m) ? earlier.PageSnapshot.ToNode(m) : default;
            if (Starts(earlier.Styles.GetStyle(old), step.Styles.GetStyle(n))
                && !SameAsShown(earlier, old, shown, null))
            {
                return true;
            }

            if (!pseudos)
            {
                continue;
            }

            foreach (PseudoElementKind kind in (ReadOnlySpan<PseudoElementKind>)[PseudoElementKind.Before, PseudoElementKind.After])
            {
                if (Starts(earlier.Styles.GetPseudoStyle(old, kind), step.Styles.GetPseudoStyle(n, kind)) && !SameAsShown(earlier, old, shown, kind))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Whether the element (or its pseudo-element) was styled at the earlier step as the page shows it, inside ancestors displayed as then:
    // an element that was not rendered in between starts nothing.
    private static bool SameAsShown(StyleStep earlier, Node then, Node shown, PseudoElementKind? pseudo)
    {
        if (shown.IsNull)
        {
            return false;
        }

        ComputedStyle? a = pseudo is { } k ? earlier.Styles.GetPseudoStyle(then, k) : earlier.Styles.GetStyle(then);
        ComputedStyle? b = pseudo is { } j ? earlier.PageView.GetPseudoStyle(shown, j) : earlier.PageView.GetStyle(shown);
        if (a is null || b is null || !a.ValueEquals(b))
        {
            return false;
        }

        for (Node x = then.FlatParent, y = shown.FlatParent; x.IsElement || y.IsElement; x = x.FlatParent, y = y.FlatParent)
        {
            if (!x.IsElement || !y.IsElement || !Nullable.Equals(earlier.Styles.GetStyle(x)?.Display, earlier.PageView.GetStyle(y)?.Display))
            {
                return false;
            }
        }

        return true;
    }

    private static readonly CascadeProperty TransitionDuration = new("transition-duration");
    private static readonly CascadeProperty TransitionDelay = new("transition-delay");
    private static readonly CascadeProperty AnimationName = new("animation-name");

    // None of these three inherits, so an element with no declaration of one has its initial value (0s, none) and needs no reading: a
    // computed value is written out as text each time it is asked for, and this asks of every restyled element.
    private static bool Starts(ComputedStyle? old, ComputedStyle? now)
    {
        if (old is null || now is null)
        {
            return false;
        }

        if (((now.IsDeclared("transition-duration") && HasTime(TransitionDuration.ComputedIn(now)))
            || (now.IsDeclared("transition-delay") && HasTime(TransitionDelay.ComputedIn(now)))) && !old.ValueEquals(now))
        {
            return true;
        }

        if (!now.IsDeclared("animation-name"))
        {
            return false;
        }

        string names = AnimationName.ComputedIn(now);
        return names != "none" && (AnimationName.ComputedIn(old) != names
            || (old.Display.Kind == DisplayKind.None) != (now.Display.Kind == DisplayKind.None));
    }

    // A computed list of times: anything but zeros.
    private static bool HasTime(string times)
    {
        foreach (char c in times)
        {
            if (c is >= '1' and <= '9')
            {
                return true;
            }
        }

        return false;
    }

    // Whether the change removes or moves an element that is focused, hovered, pressed or open (or an ancestor of one), which the page
    // settles with events and a new state.
    private bool TakesStateNodes(DocumentChanges changes, WorkingSnapshot to)
    {
        if (changes.Removed.Count == 0 && changes.Moved.Count == 0 && changes.Inserted.Count == 0)
        {
            return false;
        }

        WorkingSnapshot from = _snap!;
        bool Leaves(Node node)
        {
            for (Node n = node; !n.IsNull; n = n.FlatParent)
            {
                if (!to.Contains(from.ToMutable(n)) || WasMoved(n, from, changes))
                {
                    return true;
                }
            }

            return false;
        }

        int open = _page.Form.OpenIndex;
        return Leaves(_focused) || Leaves(_hovered) || Leaves(_active) || (open >= 0 && Leaves(from.Document.GetNode(open)));
    }

    // Whether the page holds form state of its own that the change could move: controls came, went or changed.
    private bool TouchesFormState(DocumentChanges changes, WorkingSnapshot to)
    {
        if (!_page.Form.HasStyleState && _parkedForm.Count == 0)
        {
            return false;
        }

        static bool IsControl(Node n) => n.IsElement && n.LocalName is "input" or "select" or "textarea" or "option" or "optgroup" or "fieldset" or "form" or "button";

        static bool HoldsControl(Node n)
        {
            if (n.IsNull)
            {
                return false;
            }

            if (IsControl(n))
            {
                return true;
            }

            foreach (Node d in n.Descendants)
            {
                if (IsControl(d))
                {
                    return true;
                }
            }

            return false;
        }

        foreach (AttributeChange c in changes.Attributes)
        {
            if (to.Contains(c.Element) && IsControl(to.ToNode(c.Element)))
            {
                return true;
            }
        }

        foreach (InsertedNode c in changes.Inserted)
        {
            if (to.Contains(c.Node) && HoldsControl(to.ToNode(c.Node)))
            {
                return true;
            }
        }

        foreach (MovedNode c in changes.Moved)
        {
            if (to.Contains(c.Node) && HoldsControl(to.ToNode(c.Node)))
            {
                return true;
            }
        }

        foreach (RemovedNode c in changes.Removed)
        {
            if (_snap!.Contains(c.Node) && HoldsControl(_snap.ToNode(c.Node)))
            {
                return true;
            }
        }

        return false;
    }
}
