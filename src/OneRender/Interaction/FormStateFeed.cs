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
/// </summary>
internal sealed class FormStateFeed
{
    private static readonly ConditionalWeakTable<MutableDocument, FormStateFeed> Feeds = new();

    internal readonly record struct Entry(MutableNode Element, FormStateKind Kind, bool? Value, string? Text);

    private readonly List<WeakReference<InteractivePage>> _pages = [];
    private readonly ConditionalWeakTable<InteractivePage, List<Entry>> _inboxes = new();
    private readonly List<FormStateChange> _taken = [];

    private static FormStateFeed Make(MutableDocument doc) => new();

    /// <summary>The feed of a document, made on first use. It lives as long as the document.</summary>
    internal static FormStateFeed For(MutableDocument doc) => Feeds.GetValue(doc, static d => Make(d));

    /// <summary>
    /// Starts delivering the document's changes to a page. The page first receives the state the document already holds (the changes other
    /// pages took earlier), so a page made later shows what an earlier one does.
    /// </summary>
    internal void Join(InteractivePage page, MutableDocument doc, WorkingSnapshot snapshot)
    {
        lock (this)
        {
            Prune();
            _pages.Add(new WeakReference<InteractivePage>(page));
            var box = new List<Entry>();
            _inboxes.AddOrUpdate(page, box);
            FormStateOverrides held = doc.GetFormStateOverrides(snapshot);
            if (held.IsEmpty)
            {
                return;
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
                if (held.GetValue(n) is { } text)
                {
                    box.Add(new Entry(m, FormStateKind.Value, null, text));
                }
            }
        }

        static void Add(List<Entry> box, MutableNode m, FormStateKind kind, bool? value)
        {
            if (value is not null)
            {
                box.Add(new Entry(m, kind, value, null));
            }
        }
    }

    /// <summary>Stops delivering to a page.</summary>
    internal void Leave(InteractivePage page)
    {
        lock (this)
        {
            _inboxes.Remove(page);
            for (int i = _pages.Count - 1; i >= 0; i--)
            {
                if (!_pages[i].TryGetTarget(out InteractivePage? p) || ReferenceEquals(p, page))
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

    // Whether the page has form state changes waiting, without taking them.
    internal bool HasPending(InteractivePage page, MutableDocument doc, WorkingSnapshot snapshot)
    {
        lock (this)
        {
            Distribute(doc, snapshot);
            return _inboxes.TryGetValue(page, out List<Entry>? mine) && mine.Count > 0;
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

                var entry = new Entry(m, c.Kind, c.Value, c.Text);
                foreach (WeakReference<InteractivePage> w in _pages)
                {
                    if (w.TryGetTarget(out InteractivePage? p) && _inboxes.TryGetValue(p, out List<Entry>? box))
                    {
                        box.Add(entry);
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
    internal int Drain(InteractivePage page, MutableDocument doc, WorkingSnapshot snapshot, List<FormStateChange> into)
    {
        lock (this)
        {
            Distribute(doc, snapshot);

            if (!_inboxes.TryGetValue(page, out List<Entry>? mine) || mine.Count == 0)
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
