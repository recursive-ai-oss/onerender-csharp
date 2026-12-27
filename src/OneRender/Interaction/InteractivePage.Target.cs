using OneRender.Tree;
using RecursiveAI.OneHtml;
using HtmlStateChange = RecursiveAI.OneHtml.Css.ElementStateChange;

namespace OneRender.Interaction;

// :target and :target-within (Selectors 4 section 9.3) follow MutableDocument.TargetElement, which the host sets on navigation. Setting it
// edits nothing, so it is compared with what the cascade has wherever pending edits are shown, and a change restyles like a state change.
public sealed partial class InteractivePage
{
    private int[] _targetRoots = [];

    private InputOutcome SyncTargetElement(CancellationToken ct)
    {
        if (_mutable is null || _snap is null || _flushing || _disposed)
        {
            return InputOutcome.None;
        }

        Node target = _snap.ToNode(_mutable.TargetElement);
        Node applied = _live is null ? _view.Context.Target : _live.Target;
        if (applied.Equals(target))
        {
            return InputOutcome.None;
        }

        var live = EnsureLive();
        live.ApplyState(HtmlStateChange.Target(InSnapshot(target)));
        _viewStale = true;
        InputOutcome outcome = InputOutcome.StatesChanged;
        if (live.ChangedElementCount == 0 && !live.HasInteractivePseudoElementRules)
        {
            return outcome;
        }

        // Rules for ::before and the like that read the state are looked for around the old and new target and their ancestors.
        int roots = 0;
        if (live.HasInteractivePseudoElementRules)
        {
            AddTargetRoots(applied, ref roots);
            AddTargetRoots(target, ref roots);
        }

        return outcome | ShowStyles(new StyleSource(live), live.ChangedElementIndices, false, false, -1, null, ct, stateRoots: new ReadOnlySpan<int>(_targetRoots, 0, roots));
    }

    private void AddTargetRoots(Node node, ref int count)
    {
        for (Node e = node; e.IsElement && e.Index < _page.Document.NodeCount; e = e.FlatParent)
        {
            if (count == _targetRoots.Length)
            {
                Array.Resize(ref _targetRoots, Math.Max(8, count * 2));
            }

            _targetRoots[count++] = e.Index;
        }
    }
}
