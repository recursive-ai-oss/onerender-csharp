using System.Runtime.CompilerServices;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    // Counts the calls of ImageAvailable, for the logs of layout changes: a picture that arrives may move nothing.
    private int _imageArrivals;

    /// <summary>One node a <see cref="LayoutChangeLog"/> names, with where its border box was at the read before and where it is now.</summary>
    /// <param name="Node">The element or text node; removed from the document it may be, when it lost its box.</param>
    /// <param name="HadBox">Whether it had a box at the read before (false for a node the log sees for the first time).</param>
    /// <param name="Before">
    /// Its border box then, in CSS px from the document's origin as layout places it: the union of its fragments, without scrolling of inner
    /// boxes or transforms. For a text node, the union of the rectangles of its text. Empty at the origin when <paramref name="HadBox"/> is false.
    /// </param>
    /// <param name="HasBox">Whether it has a box now.</param>
    /// <param name="After">Its border box now, as <paramref name="Before"/>.</param>
    /// <param name="Visible">Whether it has a box now that is <c>visibility: visible</c> and under no <c>opacity: 0</c>. Clipping is not looked at.</param>
    /// <param name="HiddenByOpacity">
    /// Whether it has a box now that is <c>visibility: visible</c> and that only an <c>opacity: 0</c> on it or above it hides, so an animation or
    /// transition can bring it into sight without any change of its box.
    /// </param>
    /// <param name="MayShowElsewhere">
    /// True when the box is fixed or sticky or inside a transformed or scrolling box: where it is on the screen is then not told by these
    /// rectangles, and a host that needs it asks <c>GetBoundingClientRect</c>.
    /// </param>
    public readonly record struct LayoutChange(MutableNode Node, bool HadBox, Rect Before, bool HasBox, Rect After, bool Visible, bool HiddenByOpacity, bool MayShowElsewhere);

    /// <summary>
    /// Starts a record of which boxes change, for a host that reports layout shifts or first paints and would otherwise have to ask for every
    /// box after every update. The page as it is now is the starting point of the first <see cref="LayoutChangeLog.Read(List{MutableNode}, List{MutableNode})"/>. A page that no one
    /// asked keeps nothing and does no extra work.
    /// </summary>
    /// <remarks>Each call gives a log of its own, with its own starting point. The page keeps no reference to it: drop it to stop.</remarks>
    /// <returns>The log.</returns>
    public LayoutChangeLog TrackLayoutChanges() => new(this);

    /// <summary>
    /// The elements whose boxes changed, and the nodes that may have come into sight, between one <see cref="Read(List{MutableNode}, List{MutableNode})"/> and the next. It compares
    /// what the page shows at the two reads, so it covers any number of updates in between, those forced by layout queries included, and a page
    /// built again as a whole; a node that changed and changed back is not named. Made by <see cref="InteractivePage.TrackLayoutChanges"/>.
    /// Use it on the page's thread.
    /// </summary>
    /// <remarks>
    /// <para>Positions are those of layout, in document coordinates: scrolling, sticky offsets taken from scrolling and transforms do not move a
    /// box. A read costs one pass over the page's nodes when something changed and next to nothing when nothing did; once warm it allocates
    /// nothing unless the page gains nodes.</para>
    /// <para>The documents shown in frames are pages of their own and are not included. An inline <c>svg</c> is one element: a change of its
    /// content names the <c>svg</c>.</para>
    /// </remarks>
    public sealed class LayoutChangeLog
    {
        private struct Look
        {
            public bool Boxed;
            public bool Visible;
            // Visibility is visible and only an opacity of 0 hides it.
            public bool Faded;
            public ulong Box;
            public ulong Paint;
            public Rect Rect;
        }

        private struct Entry
        {
            public MutableNode Node;
            public int Pass;
            public bool Element;
            // Set at each pass: the node is painted whatever else says, or its screen position is not told by its layout position.
            public bool Forced;
            public bool Uncertain;
            public ulong Reveal;
            public Look Was;
            public Look Now;
        }

        // What a styled node passes down to its children.
        private struct Below
        {
            public ulong Owner;
            public bool HasOwner;
            public bool Stuck;
            public bool Opaque;
            public bool Skipped;
            public bool Uncertain;
            public bool Reveal;
            public bool Clipped;
            public Rect Clip;
        }

        private struct Text
        {
            public int Pass;
            public ulong Hash;
            public Rect Rect;
        }

        private readonly InteractivePage _owner;
        // The records stand in an array, to be read and written in place; the free places of removed nodes are used again.
        private readonly Dictionary<ulong, int> _places = [];
        private readonly Stack<int> _free = new();
        private readonly List<int> _order = [];
        private Entry[] _entries = new Entry[64];
        private int _used;
        private Below[] _below = new Below[64];
        // Where each fragment stands in the document, and for each text box what its fragments add up to.
        private double[] _x = new double[64];
        private double[] _y = new double[64];
        private Text[] _text = new Text[64];
        private int[] _held = new int[64];
        private int _pass;
        private long _seen;
        private int _flushes;
        private int _arrivals;
        private Rect _viewport;

        internal LayoutChangeLog(InteractivePage owner)
        {
            _owner = owner;
            if (!owner._disposed)
            {
                Compare(default, default);
            }
        }

        /// <summary>
        /// Gives what changed since the previous read (or since the log was made), after showing the document's pending edits. Both lists are
        /// emptied first. They may name more than changed, never less, in document order except that nodes that lost their box come last.
        /// </summary>
        /// <param name="moved">
        /// Receives the elements whose border box changed position or size, and those that gained or lost a box (a removed element included).
        /// Each element is named itself: an entry does not stand for its descendants or siblings.
        /// </param>
        /// <param name="painted">
        /// Receives the elements and text nodes that may be visible now and were not at the previous read: new or newly boxed, newly
        /// <c>visibility: visible</c> or under no more <c>opacity: 0</c>, with other text or another picture, after an
        /// <see cref="ImageAvailable"/> call every element with a picture, moved in from outside the viewport or a clipping box, or under a
        /// changed transform, filter, clip path or mask. Generated content counts for the element it belongs to. That a box in front went away
        /// is not told.
        /// </param>
        /// <returns>True; false when the page was disposed, and then there is nothing to say.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public bool Read(List<MutableNode> moved, List<MutableNode> painted)
        {
            ArgumentNullException.ThrowIfNull(moved);
            ArgumentNullException.ThrowIfNull(painted);
            moved.Clear();
            painted.Clear();
            if (_owner._disposed)
            {
                return false;
            }

            _owner.FlushPending();
            Compare(new Sink(moved), new Sink(painted));
            return true;
        }

        /// <summary>
        /// As <c>Read</c> with lists of nodes, naming the same nodes in the same order, each with its border box at the read
        /// before and now, so that a host need not ask for them one by one. The two overloads share one starting point.
        /// </summary>
        /// <param name="moved">Receives the elements whose border box changed position or size, and those that gained or lost a box.</param>
        /// <param name="painted">Receives the elements and text nodes that may be visible now and were not at the read before.</param>
        /// <returns>True; false when the page was disposed, and then there is nothing to say.</returns>
        /// <exception cref="ArgumentNullException">An argument is null.</exception>
        public bool Read(List<LayoutChange> moved, List<LayoutChange> painted)
        {
            ArgumentNullException.ThrowIfNull(moved);
            ArgumentNullException.ThrowIfNull(painted);
            moved.Clear();
            painted.Clear();
            if (_owner._disposed)
            {
                return false;
            }

            _owner.FlushPending();
            Compare(new Sink(moved), new Sink(painted));
            return true;
        }

        // Where the names go: the nodes alone, or each with its boxes. Neither when the first look is taken.
        private readonly struct Sink
        {
            private readonly List<MutableNode>? _nodes;
            private readonly List<LayoutChange>? _changes;

            public Sink(List<MutableNode> nodes) => _nodes = nodes;

            public Sink(List<LayoutChange> changes) => _changes = changes;

            public bool Wanted => _nodes is not null || _changes is not null;

            public void Add(in Entry e)
            {
                _nodes?.Add(e.Node);
                _changes?.Add(new LayoutChange(e.Node, e.Was.Boxed, e.Was.Rect, e.Now.Boxed, e.Now.Rect, e.Now.Visible, e.Now.Faded && !e.Now.Visible, e.Uncertain));
            }

            // A node no pass reaches any more.
            public void AddGone(in Entry e)
            {
                _nodes?.Add(e.Node);
                _changes?.Add(new LayoutChange(e.Node, true, e.Was.Rect, false, default, false, false, e.Uncertain));
            }
        }

        // Looks at the page as it is and, where lists are given, says how it differs from the last look.
        private void Compare(Sink moved, Sink painted)
        {
            HtmlPage page = _owner._page;
            long version = _owner.CurrentVisualVersion(0);
            var viewport = new Rect(page.Scroll.ViewportX, page.Scroll.ViewportY, _owner._options.ViewportWidth, _owner._options.ViewportHeight);
            bool resized = viewport.Width != _viewport.Width || viewport.Height != _viewport.Height;
            // The number follows the picture, and an edit can change what is in sight without changing that: a box that paints nothing.
            if (_pass != 0 && version == _seen && _flushes == _owner.MutationFlushCount && !resized && _arrivals == _owner._imageArrivals)
            {
                _viewport = viewport;
                return;
            }

            _seen = version;
            _flushes = _owner.MutationFlushCount;
            _arrivals = _owner._imageArrivals;
            _pass++;
            _order.Clear();
            Place(page);
            Walk(page);
            foreach (int place in _order)
            {
                ref Entry e = ref _entries[place];
                if (moved.Wanted)
                {
                    bool shifted = e.Now.Boxed != e.Was.Boxed || (e.Now.Boxed && e.Now.Box != e.Was.Box);
                    if (shifted && e.Element)
                    {
                        moved.Add(in e);
                    }

                    if (e.Now.Visible && (!e.Was.Visible || e.Forced || e.Now.Paint != e.Was.Paint
                        || ((shifted || resized) && (e.Uncertain || (!Overlap(e.Was.Rect, _viewport) && Overlap(e.Now.Rect, viewport))))))
                    {
                        painted.Add(in e);
                    }
                }

                e.Was = e.Now;
            }

            // What this pass did not reach is gone: removed, or in a subtree that is not rendered.
            foreach (KeyValuePair<ulong, int> pair in _places)
            {
                ref Entry gone = ref _entries[pair.Value];
                if (gone.Pass == _pass)
                {
                    continue;
                }

                if (gone.Element && gone.Was.Boxed)
                {
                    moved.AddGone(in gone);
                }

                gone = default;
                _free.Push(pair.Value);
                _places.Remove(pair.Key);
            }

            _viewport = viewport;
        }

        private int Take(ulong key)
        {
            if (!_free.TryPop(out int place))
            {
                if (_used == _entries.Length)
                {
                    Array.Resize(ref _entries, _used * 2);
                }

                place = _used++;
            }

            _places.Add(key, place);
            return place;
        }

        // The styled tree in document order, without recursion.
        private void Walk(HtmlPage page)
        {
            StyledTree st = page.Styled;
            if (st.Count == 0 || page.Document is null)
            {
                return;
            }

            if (_below.Length < st.Count)
            {
                Array.Resize(ref _below, Math.Max(st.Count, _below.Length * 2));
            }

            int i = 0;
            while (true)
            {
                Visit(page, i);
                int next = st.FirstChildOf(i);
                if (next < 0)
                {
                    while (i != 0 && st.NextSiblingOf(i) < 0)
                    {
                        i = st.ParentOf(i);
                    }

                    if (i == 0)
                    {
                        return;
                    }

                    next = st.NextSiblingOf(i);
                }

                i = next;
            }
        }

        private void Visit(HtmlPage page, int i)
        {
            StyledTree st = page.Styled;
            Below below = i == 0 ? new Below { Opaque = true } : _below[st.ParentOf(i)];
            var kind = (StyledNodeKind)st.KindOf(i);
            bool isText = kind == StyledNodeKind.Text;
            int source = isText ? st.TextSourceOf(i) : st.SourceIndexOf(i);
            bool element = kind == StyledNodeKind.Element && source >= 0 && st.FindBySource(source).Index == i;
            StyledNode node = st.Make(i);
            Box box = page.Boxes.PrincipalBox(node);
            ref readonly ComputedValues v = ref box.IsNull ? ref st.Styles[st.StyleOf(i)] : ref box.Values;

            // CSS Position 4: a box in the top layer is painted outside its ancestors, so their opacity and clips do not reach it.
            if (element && v.TopLayerOrder > 0)
            {
                below.Opaque = true;
                below.Skipped = false;
                below.Clipped = false;
                below.Uncertain = true;
            }

            ulong boxHash = StateHash.Seed;
            Rect rect = default;
            below.Stuck |= !box.IsNull && v.Position == PositionKind.Sticky;
            bool held = i < _held.Length && _held[i] == _pass;
            bool boxed = !box.IsNull && Measure(page, box, below.Stuck, ref boxHash, ref rect);
            bool opaque = below.Opaque && (box.IsNull || v.Opacity > 0);
            bool shows = boxed && !held && !below.Skipped && v.Visibility == VisibilityKind.Visible;
            bool visible = shows && opaque;

            ulong paint = 0;
            if (isText || !element)
            {
                paint = StateHash.Mix(StateHash.Seed, st.TextOf(i));
            }

            // Generated text belongs to an element that shows without it: its release must change what the element paints.
            if (held)
            {
                paint = Mix(paint, 1UL);
            }

            if (!isText && Pictures(st, i, in v) is var pictures && pictures != 0)
            {
                paint = Mix(paint, pictures);
            }

            ulong key = 0;
            MutableNode mutable = default;
            bool named = false;
            if (source >= 0 && (element || isText))
            {
                Node n = page.Document!.GetNode(source);
                mutable = _owner._mutable is not null ? _owner._snap!.ToMutable(n) : _owner._bridge.ToMutable(n);
                key = mutable.Key;
                named = true;
            }
            else if (below.HasOwner)
            {
                key = below.Owner;
                named = true;
            }

            bool forced = below.Reveal;
            bool clips = false;
            Rect was = default;
            int place = -1;
            if (named && (boxed || element) && !_places.TryGetValue(key, out place))
            {
                place = element || isText ? Take(key) : -1;
            }

            if (named && (boxed || element) && place >= 0)
            {
                ref Entry e = ref _entries[place];
                bool known = e.Pass != 0;
                if (e.Pass != _pass)
                {
                    if (element || isText)
                    {
                        e.Node = mutable;
                        e.Element = element;
                    }

                    e.Pass = _pass;
                    e.Now = new Look { Box = StateHash.Seed };
                    e.Forced = false;
                    e.Uncertain = false;
                    _order.Add(place);
                }

                bool hidden = known && below.Clipped && !Overlap(e.Was.Rect, below.Clip);
                if (element)
                {
                    ulong reveal = Effects(in v);
                    if (known && reveal != e.Reveal)
                    {
                        forced = true;
                        below.Reveal = true;
                    }

                    e.Reveal = reveal;
                    was = e.Was.Rect;
                    clips = known && e.Was.Boxed && boxed && was != rect && Clips(st, i, in v);
                }

                e.Forced |= forced || hidden;
                e.Uncertain |= below.Uncertain || v.Position is PositionKind.Fixed or PositionKind.Sticky;
                if (boxed)
                {
                    // Generated content is part of what its element shows, not of the element's border box.
                    if (element || isText)
                    {
                        e.Now.Rect = e.Now.Boxed ? e.Now.Rect.Union(rect) : rect;
                        e.Now.Box = Mix(e.Now.Box, boxHash);
                        e.Now.Boxed = true;
                    }
                    else
                    {
                        paint = Mix(paint, boxHash);
                    }
                }

                e.Now.Visible |= visible;
                e.Now.Faded |= shows && !opaque;
                e.Now.Paint = Mix(e.Now.Paint, paint);
            }

            if (element)
            {
                below.Owner = key;
                below.HasOwner = true;
            }

            below.Opaque = opaque;
            if (!box.IsNull)
            {
                below.Skipped |= v.SkipsContents;
                // Below a scroll container or a transform, where a box is on the screen is not told by where layout put it.
                below.Uncertain |= v.Position is PositionKind.Fixed or PositionKind.Sticky || !v.Transform.IsNone || !v.Translate.IsNone || !v.Rotate.IsNone || !v.Scale.IsNone
                    || (i != 0 && (v.OverflowX is OverflowKind.Auto or OverflowKind.Scroll || v.OverflowY is OverflowKind.Auto or OverflowKind.Scroll));
            }

            if (clips)
            {
                below.Clip = below.Clipped ? Intersection(below.Clip, was) : was;
                below.Clipped = true;
            }

            _below[i] = below;
        }

        // Where every fragment stands, parents before their children and without recursion. Text fragments are not listed by box, so what each
        // text box has is added up on the way.
        private void Place(HtmlPage page)
        {
            FragmentTree tree = page.Fragments;
            Fragment root = tree.FragmentOf(page.Boxes.Root);
            Fragment f = root;
            while (!f.IsNull)
            {
                int i = f.Index;
                if (i >= _x.Length)
                {
                    int size = Math.Max(i + 1, _x.Length * 2);
                    Array.Resize(ref _x, size);
                    Array.Resize(ref _y, size);
                }

                Rect own = tree.BorderBoxOf(i);
                Fragment up = f.Parent;
                _x[i] = own.X + (up.IsNull ? 0 : _x[up.Index]);
                _y[i] = own.Y + (up.IsNull ? 0 : _y[up.Index]);
                if (f.Kind == FragmentKind.Text)
                {
                    int b = f.Box.Index;
                    if (b >= _text.Length)
                    {
                        Array.Resize(ref _text, Math.Max(b + 1, _text.Length * 2));
                    }

                    ref Text text = ref _text[b];
                    bool any = text.Pass == _pass;
                    if (!any)
                    {
                        text.Pass = _pass;
                        text.Hash = StateHash.Seed;
                    }

                    Add(At(tree, i), ref text.Hash, ref text.Rect, ref any);
                    GlyphRunId run = tree.GlyphRunOf(i);
                    // Laid out but not painted: its web font is in the block period. Generated text has a box of its own under the
                    // box of its node, so it is noted by node.
                    if (run.Index >= 0 && tree.GetGlyphRun(run).Wait is { Blocked: true })
                    {
                        int node = f.Box.Node.Index;
                        if (node >= _held.Length)
                        {
                            Array.Resize(ref _held, Math.Max(node + 1, _held.Length * 2));
                        }

                        _held[node] = _pass;
                    }
                }

                Fragment next = f.FirstChild;
                while (next.IsNull && f.Index != root.Index)
                {
                    next = f.NextSibling;
                    if (next.IsNull)
                    {
                        f = f.Parent;
                    }
                }

                f = next;
            }
        }

        private Rect At(FragmentTree tree, int fragment)
        {
            Rect own = tree.BorderBoxOf(fragment);
            return new Rect(_x[fragment], _y[fragment], own.Width, own.Height);
        }

        // A sticky box can stand away from where layout put it even before any scrolling (CSS Position 3 section 3.4), so it and what it
        // holds are measured where they are shown, with the viewport's own scrolling taken back out.
        private Rect Shown(HtmlPage page, Fragment f)
        {
            Rect r = _owner._hits.ToViewport(f, At(page.Fragments, f.Index));
            return new Rect(r.X + page.Scroll.ViewportX, r.Y + page.Scroll.ViewportY, r.Width, r.Height);
        }

        // The fragments of a node's box, in the order layout gave them: a hash of where each stands and their union.
        private bool Measure(HtmlPage page, Box principal, bool stuck, ref ulong hash, ref Rect union)
        {
            FragmentTree tree = page.Fragments;
            bool any = false;
            for (Box box = principal; !box.IsNull; box = box.NextPiece)
            {
                // Text boxes have text fragments only, and so may list markers.
                if (box.Index < _text.Length && _text[box.Index].Pass == _pass)
                {
                    ref readonly Text text = ref _text[box.Index];
                    hash = Mix(hash, text.Hash);
                    union = any ? union.Union(text.Rect) : text.Rect;
                    any = true;
                }

                for (Fragment f = tree.FragmentOf(box); !f.IsNull; f = f.NextOfBox)
                {
                    Add(stuck ? Shown(page, f) : At(tree, f.Index), ref hash, ref union, ref any);
                    if (f.NextOfBox.IsNull && !box.NextPiece.IsNull)
                    {
                        for (int k = 0; tree.TryGetBlockContinuation(f, k, out Rect continuation); k++)
                        {
                            Add(continuation, ref hash, ref union, ref any);
                        }
                    }
                }
            }

            // An inline box in content that made no line has no fragment, yet it has a box at the start of its container.
            if (!any && principal.Kind == BoxKind.Inline)
            {
                Box container = principal.Parent;
                while (!container.IsNull && container.Kind == BoxKind.Inline)
                {
                    container = container.Parent;
                }

                Fragment f = container.IsNull ? default : tree.FragmentOf(container);
                if (f.IsNull)
                {
                    return false;
                }

                for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
                {
                    if (c.Kind == FragmentKind.Line)
                    {
                        return false;
                    }
                }

                Rect outer = At(tree, f.Index);
                Insets border = tree.BorderOf(f.Index), padding = tree.PaddingOf(f.Index);
                Add(new Rect(outer.X + border.Left + padding.Left, outer.Y + border.Top + padding.Top, 0, 0), ref hash, ref union, ref any);
            }

            return any;
        }

        // Coordinates in steps of 1/256 px: a layout that shifts boxes can differ from one that places them afresh in the last bits.
        private static ulong Step(double v) => (ulong)(long)Math.Round(v * 256);

        private static ulong Pair(double a, double b) => (Step(a) << 32) | (uint)Step(b);

        private static void Add(Rect r, ref ulong hash, ref Rect union, ref bool any)
        {
            // Two coordinates to a word: 32 bits hold any of them within 8 million pixels, and each is mixed at half the cost.
            hash = Mix(Mix(hash, Pair(r.X, r.Y)), Pair(r.Width, r.Height));
            union = any ? union.Union(r) : r;
            any = true;
        }

        // What says which pictures a node shows; 0 for none. The number of arrivals is part of it, so that each arrival names them all.
        private ulong Pictures(StyledTree st, int i, in ComputedValues v)
        {
            ulong h = 0;
            if (st.ReplacedSourceOf(i) is { } replaced)
            {
                h = Mix(Mix(Mix(Mix(StateHash.Seed, (ulong)RuntimeHelpers.GetHashCode(replaced)), st.NaturalWidthOf(i)), st.NaturalHeightOf(i)), st.NaturalRatioOf(i));
            }

            if (st.TryGetCanvasHandle(i, out Painting.ImageHandle canvas))
            {
                h = Mix(h, (ulong)canvas.GetHashCode());
            }

            foreach (ImageSpec image in v.Background.Images)
            {
                if (image.Kind != ImageSourceKind.None)
                {
                    h = Mix(h, (ulong)RuntimeHelpers.GetHashCode(image));
                }
            }

            if (v.ContentImage.Kind != ImageSourceKind.None)
            {
                h = Mix(h, (ulong)RuntimeHelpers.GetHashCode(v.ContentImage));
            }

            if (v.ListStyleImage.Kind != ImageSourceKind.None)
            {
                h = Mix(h, (ulong)RuntimeHelpers.GetHashCode(v.ListStyleImage));
            }

            return h == 0 ? 0 : Mix(h, (ulong)_owner._imageArrivals);
        }

        // What can bring a box and everything below it into sight without moving it. The values are told apart by instance, so that reading
        // them formats no text; an animation changes a transform in place and counts that in its revision.
        private static ulong Effects(in ComputedValues v) =>
            v.Transform.IsNone && v.Translate.IsNone && v.Scale.IsNone && v.Rotate.IsNone && v.Filter.IsNone && v.ClipPath.Kind == ClipPathKind.None
                && v.ClipRect is null && !v.Mask.HasImages ? 0 : Mix(Mix(Mix(Mix(Mix(Mix(Mix(Mix(StateHash.Seed, Of(v.Transform)), Of(v.Translate)), Of(v.Scale)), Of(v.Rotate)), Same(v.Filter)), Same(v.ClipPath)), Same(v.ClipRect)), Same(v.Mask));

        private static ulong Of(TransformSpec t) => t.IsNone ? 0 : Mix((ulong)RuntimeHelpers.GetHashCode(t), (ulong)t.Revision);

        private static ulong Same(object? value) => (ulong)RuntimeHelpers.GetHashCode(value);

        // Whether the box hides what is outside it. The root's overflow, and the body's where the root has none, is the viewport's (CSS Overflow 3 section 3.3).
        private static bool Clips(StyledTree st, int i, in ComputedValues v)
        {
            if (v.ClipsDescendantPaint)
            {
                return true;
            }

            if (v.OverflowX == OverflowKind.Visible && v.OverflowY == OverflowKind.Visible)
            {
                return false;
            }

            if (i == 0)
            {
                return false;
            }

            ref readonly ComputedValues root = ref st.Styles[st.StyleOf(0)];
            return !(st.ParentOf(i) == 0 && root.OverflowX == OverflowKind.Visible && root.OverflowY == OverflowKind.Visible);
        }

        private static bool Overlap(in Rect a, in Rect b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

        private static Rect Intersection(in Rect a, in Rect b)
        {
            double x = Math.Max(a.X, b.X), y = Math.Max(a.Y, b.Y);
            return new Rect(x, y, Math.Max(0, Math.Min(a.Right, b.Right) - x), Math.Max(0, Math.Min(a.Bottom, b.Bottom) - y));
        }
    }
}
