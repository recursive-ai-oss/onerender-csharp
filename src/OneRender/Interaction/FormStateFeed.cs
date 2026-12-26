using System.Runtime.CompilerServices;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;

namespace OneRender.Interaction;

/// <summary>
/// Shares the form state changes of one mutable document between the pages that follow it. The document hands each change to one caller only
/// (<see cref="MutableDocument.TakeFormStateChanges"/> empties its pending list), so with two pages the one that flushed first would leave
/// the other without the checkedness, disabled, validity, popover or value change that styles it. The feed takes the changes once and puts
/// a copy, named by mutable node, in every page's inbox; each page reads its inbox against its own snapshot.
/// A host asks for form state on every style and layout query, so a page holds its <see cref="Subscription"/> and the asks that find
/// nothing do no table lookup.
/// </summary>
internal sealed class FormStateFeed
{
    private static readonly ConditionalWeakTable<MutableDocument, FormStateFeed> Feeds = new();

    internal readonly record struct Entry(MutableNode Element, FormStateKind Kind, bool? Value, string? Text);

    private readonly Lock _gate = new();

    // Weak, so the document does not keep alive a page that was dropped without leaving: the page is what holds its subscription.
    private readonly List<WeakReference<Subscription>> _pages = [];
    private readonly List<FormStateChange> _taken = [];

    // The elements the pages were told are modal or showing popovers. Something else may clear that state in its own removing steps before
    // ours run (a script runtime does), and the state of a detached element is never handed out, so the state alone does not say who left.
    private readonly HashSet<MutableNode> _raised = [];

    /// <summary>One page's share of a feed: what is waiting for it.</summary>
    internal sealed class Subscription(FormStateFeed feed)
    {
        internal readonly List<Entry> Inbox = [];

        // What a removal took out of the top layer since the page last looked, and whether that is anything, read without the lock.
        internal readonly List<MutableNode> Left = [];
        internal volatile bool AnyLeft;

        // The elements removals took out of their place since the page last looked, noted once the page has something that a removal ends: a scroll position or a frame.
        internal readonly List<MutableNode> Removed = [];
        internal Func<bool>? NotesRemovals;

        /// <summary>Whether the page has form state changes waiting, without taking them.</summary>
        internal bool HasPending(MutableDocument doc, WorkingSnapshot snapshot) => feed.HasPending(this, doc, snapshot);

        /// <summary>Takes the waiting changes as changes of <paramref name="snapshot"/>; see <see cref="FormStateFeed.Drain"/>.</summary>
        internal int Drain(MutableDocument doc, WorkingSnapshot snapshot, List<FormStateChange> into) => feed.Drain(this, doc, snapshot, into);

        /// <summary>Moves the elements removals took out of the top layer since the last call into <paramref name="into"/>.</summary>
        internal void TakeLeft(List<MutableNode> into)
        {
            if (AnyLeft)
            {
                feed.TakeLeft(this, into);
            }
        }

        /// <summary>Moves the elements removed since the last call into <paramref name="into"/>.</summary>
        internal void TakeRemoved(List<MutableNode> into) => feed.TakeRemoved(this, into);

        /// <summary>Stops delivering to the page.</summary>
        internal void Leave() => feed.Leave(this);
    }

    private static FormStateFeed Make(MutableDocument doc)
    {
        var feed = new FormStateFeed();
        doc.AddMutationHooks(new TopLayerRemoval(doc, feed));
        return feed;
    }

    // HTML, the removing steps of dialog and of popover: an element that leaves its parent, itself or inside the subtree that is removed,
    // leaves the top layer, its modal flag is cleared and a showing popover hides. They run in the middle of the edit, so an element put
    // back in the same batch, or elsewhere, comes back as neither, while a state-preserving move runs no removing steps.
    private sealed class TopLayerRemoval(MutableDocument doc, FormStateFeed feed) : MutationHooks
    {
        // Named, so that the document prepares none of the other steps for every edit.
        public override MutationSteps Steps => MutationSteps.Removing;

        public override void RemovingSteps(MutableNode removed, MutableNode oldParent)
        {
            if (removed.Kind != NodeKind.Element)
            {
                return;
            }

            feed.NoteRemoved(removed);
            bool raised = feed.Forget(removed);
            bool modal = doc.GetFormState(removed, FormStateKind.Modal) is not null;
            bool popover = doc.GetFormState(removed, FormStateKind.PopoverOpen) is not null;
            if (modal)
            {
                doc.SetFormState(removed, FormStateKind.Modal, null);
            }

            if (popover)
            {
                doc.SetFormState(removed, FormStateKind.PopoverOpen, null);
            }

            // The document hands out changes only for elements of the snapshot, so the pages are told here.
            if (raised || modal || popover)
            {
                feed.NoteLeft(removed);
            }
        }
    }

    private void NoteRemoved(MutableNode element)
    {
        lock (_gate)
        {
            foreach (WeakReference<Subscription> w in _pages)
            {
                if (w.TryGetTarget(out Subscription? s) && s.NotesRemovals?.Invoke() == true)
                {
                    s.Removed.Add(element);
                }
            }
        }
    }

    private void TakeRemoved(Subscription page, List<MutableNode> into)
    {
        lock (_gate)
        {
            into.AddRange(page.Removed);
            page.Removed.Clear();
        }
    }

    private bool Forget(MutableNode element)
    {
        lock (_gate)
        {
            return _raised.Count > 0 && _raised.Remove(element);
        }
    }

    private void NoteLeft(MutableNode element)
    {
        lock (_gate)
        {
            foreach (WeakReference<Subscription> w in _pages)
            {
                if (w.TryGetTarget(out Subscription? s))
                {
                    s.Left.Add(element);
                    s.AnyLeft = true;
                }
            }
        }
    }

    private void TakeLeft(Subscription page, List<MutableNode> into)
    {
        lock (_gate)
        {
            into.AddRange(page.Left);
            page.Left.Clear();
            page.AnyLeft = false;
        }
    }

    /// <summary>The feed of a document, made on first use. It lives as long as the document.</summary>
    internal static FormStateFeed For(MutableDocument doc) => Feeds.GetValue(doc, static d => Make(d));

    /// <summary>
    /// Starts delivering the document's changes to a page. The page first receives the state the document already holds (the changes other
    /// pages took earlier), so a page made later shows what an earlier one does.
    /// </summary>
    internal Subscription Join(MutableDocument doc, WorkingSnapshot snapshot)
    {
        lock (_gate)
        {
            Prune();
            var page = new Subscription(this);
            _pages.Add(new WeakReference<Subscription>(page));
            List<Entry> box = page.Inbox;
            FormStateOverrides held = doc.GetFormStateOverrides(snapshot);
            if (held.IsEmpty)
            {
                return page;
            }

            Document d = snapshot.Document;
            for (int i = 0; i < d.NodeCount; i++)
            {
                Node n = d.GetNode(i);
                if (!n.IsElement)
                {
                    continue;
                }

                MutableNode m = snapshot.ToMutable(n);
                Add(box, m, FormStateKind.Checked, held.GetChecked(n));
                Add(box, m, FormStateKind.Disabled, held.GetDisabled(n));
                Add(box, m, FormStateKind.Indeterminate, held.GetIndeterminate(n));
                Add(box, m, FormStateKind.Valid, held.GetValid(n));
                Add(box, m, FormStateKind.UserInteracted, held.GetUserInteracted(n));
                Add(box, m, FormStateKind.PopoverOpen, held.GetPopoverOpen(n));
                Add(box, m, FormStateKind.Modal, held.GetModal(n));
                bool? fullscreen = doc.GetFormState(m, FormStateKind.Fullscreen);
                Add(box, m, FormStateKind.Fullscreen, fullscreen);
                if (fullscreen == true || held.GetModal(n) == true || held.GetPopoverOpen(n) == true)
                {
                    _raised.Add(m);
                }

                if (held.GetValue(n) is { } text)
                {
                    box.Add(new Entry(m, FormStateKind.Value, null, text));
                }
            }

            return page;
        }

        static void Add(List<Entry> box, MutableNode m, FormStateKind kind, bool? value)
        {
            if (value is not null)
            {
                box.Add(new Entry(m, kind, value, null));
            }
        }
    }

    private void Leave(Subscription page)
    {
        lock (_gate)
        {
            for (int i = _pages.Count - 1; i >= 0; i--)
            {
                if (!_pages[i].TryGetTarget(out Subscription? s) || ReferenceEquals(s, page))
                {
                    _pages.RemoveAt(i);
                }
            }
        }
    }

    // Pages nobody holds any more (dropped without calling Leave) give up their place here.
    private void Prune()
    {
        for (int i = _pages.Count - 1; i >= 0; i--)
        {
            if (!_pages[i].TryGetTarget(out _))
            {
                _pages.RemoveAt(i);
            }
        }
    }

    private bool HasPending(Subscription page, MutableDocument doc, WorkingSnapshot snapshot)
    {
        lock (_gate)
        {
            Distribute(doc, snapshot);
            return page.Inbox.Count > 0;
        }
    }

    // Takes the document's changes and puts them in the box of every page that follows it.
    private void Distribute(MutableDocument doc, WorkingSnapshot snapshot)
    {
        _taken.Clear();
        if (doc.TakeFormStateChanges(snapshot, _taken) > 0)
        {
            foreach (FormStateChange c in _taken)
            {
                MutableNode m = snapshot.ToMutable(c.Element);
                if (m.IsNull)
                {
                    continue;
                }

                if (c.Value == true && c.Kind is FormStateKind.Modal or FormStateKind.PopoverOpen or FormStateKind.Fullscreen)
                {
                    _raised.Add(m);
                }

                var entry = new Entry(m, c.Kind, c.Value, c.Text);
                foreach (WeakReference<Subscription> w in _pages)
                {
                    if (w.TryGetTarget(out Subscription? s))
                    {
                        s.Inbox.Add(entry);
                    }
                }
            }

            _taken.Clear();
        }
    }

    /// <summary>
    /// Takes what the document holds for the pages since the last call, copies it to every page, and moves what is in <paramref name="page"/>'s
    /// inbox into <paramref name="into"/> as changes of its snapshot. Changes for elements the page's snapshot does not have are dropped
    /// for that page.
    /// </summary>
    private int Drain(Subscription page, MutableDocument doc, WorkingSnapshot snapshot, List<FormStateChange> into)
    {
        lock (_gate)
        {
            Distribute(doc, snapshot);

            List<Entry> mine = page.Inbox;
            if (mine.Count == 0)
            {
                return 0;
            }

            int before = into.Count;
            foreach (Entry e in mine)
            {
                if (!snapshot.Contains(e.Element))
                {
                    continue;
                }

                Node n = snapshot.ToNode(e.Element);
                into.Add(e.Kind == FormStateKind.Value ? FormStateChange.InputValue(n, e.Text) : new FormStateChange(n, e.Kind, e.Value));
            }

            mine.Clear();
            return into.Count - before;
        }
    }
}
