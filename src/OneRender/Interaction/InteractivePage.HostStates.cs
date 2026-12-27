using OneRender.Forms;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Selectors;

namespace OneRender.Interaction;

// State the page owns and style rules can ask for: the playback state of media elements (:playing, :paused, :seeking, :buffering, :stalled,
// :muted, :volume-locked) and whether a picker or drop-down is open (:open). It reaches the style engine as host form state, the same
// channel checkedness and validity use, so only the elements whose rules read the state are restyled.
public sealed partial class InteractivePage
{
    private static readonly FormStateKind[] MediaKinds =
    [
        FormStateKind.Playing, FormStateKind.Paused, FormStateKind.Seeking, FormStateKind.Buffering,
        FormStateKind.Stalled, FormStateKind.Muted, FormStateKind.VolumeLocked,
    ];

    private bool _hostStatesPending;
    private int _openApplied = -1;
    private FormStateChange[] _hostChanges = new FormStateChange[16];

    // A media element's state may have changed. Only the flags that style can see matter, so position updates cost one comparison.
    internal void MediaStateTouched(HtmlMediaElement m)
    {
        if (m.HostStateBits() != m.AppliedHostStates)
        {
            _hostStatesPending = true;
        }
    }

    // The node index of the element whose picker or drop-down is showing, or -1.
    private int OpenNodeIndex()
    {
        FormState f = _page.Form;
        if (f.OpenIndex >= 0)
        {
            return f.OpenIndex;
        }

        return f.Picker is { Kind: not Forms.PickerKind.Validation } pk ? pk.Index : -1;
    }

    // Runs at the start of everything that reads or changes the page. Costs a few comparisons when nothing changed.
    private void ApplyHostStates()
    {
        int open = OpenNodeIndex();
        if (!_hostStatesPending && open == _openApplied)
        {
            return;
        }

        _hostStatesPending = false;
        Document doc = _page.Document;
        int n = 0;
        if (_page.Form.MediaCount > 0)
        {
            foreach (HtmlMediaElement m in _page.Form.MediaElements)
            {
                int now = m.HostStateBits();
                int was = m.AppliedHostStates;
                if (now == was || m.Index < 0 || m.Index >= doc.NodeCount)
                {
                    continue;
                }

                Node node = InSnapshot(doc.GetNode(m.Index));
                for (int k = 0; k < MediaKinds.Length; k++)
                {
                    int bit = 1 << k;
                    if (((now ^ was) & bit) != 0)
                    {
                        Add(ref n, new FormStateChange(node, MediaKinds[k], (now & bit) != 0 ? true : null));
                    }
                }

                m.AppliedHostStates = now;
            }
        }

        if (open != _openApplied)
        {
            if (_openApplied >= 0 && _openApplied < doc.NodeCount)
            {
                Add(ref n, FormStateChange.Open(InSnapshot(doc.GetNode(_openApplied)), null));
            }

            if (open >= 0 && open < doc.NodeCount)
            {
                Add(ref n, FormStateChange.Open(InSnapshot(doc.GetNode(open)), true));
            }

            _openApplied = open;
        }

        if (n == 0)
        {
            return;
        }

        LiveDocumentStyles live = EnsureLive();
        live.ApplyFormState(new ReadOnlySpan<FormStateChange>(_hostChanges, 0, n));
        _viewStale = true;
        if (!live.ChangedElementIndices.IsEmpty)
        {
            _carriedOutcome |= ApplyFormChangeStyled(0, default);
        }

        void Add(ref int count, FormStateChange c)
        {
            if (count == _hostChanges.Length)
            {
                Array.Resize(ref _hostChanges, count * 2);
            }

            _hostChanges[count++] = c;
        }
    }
}
