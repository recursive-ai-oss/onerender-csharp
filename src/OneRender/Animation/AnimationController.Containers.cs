using System.Runtime.CompilerServices;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Animation;

// Container queries answer from laid-out sizes (CSS Conditional 5 section 5), so a change is styled twice: first under the sizes the containers
// had, then under those the layout gave them. A browser resolves each element once, under the new sizes, so the style in between is no style
// change event of CSS Transitions 1 section 3: the second pass compares with the style from before the change.
internal sealed partial class AnimationController
{
    // The style an element had before the change being shown (no table where it had none: it is new), a copy of it where its row does not
    // outlast the pass (a row with animated values), and the order number the first transition of that change takes.
    private readonly record struct BeforeChange(StyleTable? Table, StyleId Style, StrongBox<ComputedValues>? Shown, IReadOnlyDictionary<string, string>? Custom, long Order);

    private readonly Dictionary<int, BeforeChange> _beforeContainers = [];

    /// <summary>Set while the page takes new container sizes into the styles of a change it has just taken.</summary>
    internal bool ContainerPass { get; set; }

    /// <summary>The containers have settled: the styles shown are those the next change starts from.</summary>
    internal void ForgetBeforeContainers()
    {
        EffectsMayChange();
        ContainerPass = false;
        _beforeContainers.Clear();
    }

    private void KeepBeforeChange(StyledTree tree, int i, int key, ElementEffects? e, StyledTree? previous, bool useOld, StyleId oldStyle)
    {
        if (_beforeContainers.ContainsKey(key))
        {
            return;
        }

        BeforeChange was = new(null, default, null, null, _order);
        if (previous is not null)
        {
            int node = MapNode(tree, previous, i);
            if (node >= 0)
            {
                was = was with { Table = previous.Styles, Style = previous.StyleOf(node), Custom = previous.CustomOf(node) };
            }
        }
        else if (useOld)
        {
            was = was with { Table = tree.Styles, Style = oldStyle, Custom = tree.OldCustomOf(i) };
            if (e is { HasRow: true })
            {
                was = was with { Shown = new StrongBox<ComputedValues>(tree.Styles[oldStyle]) };
            }
        }

        _beforeContainers.Add(key, was);
    }

    // What the pass under the old container sizes started was never announced and is no part of the change: it is decided again from the
    // style before it and the style under the new sizes, which may give no transition at all.
    private void DropTransitionsSince(ElementEffects e, long order, double now)
    {
        for (int i = e.Transitions.Count - 1; i >= 0; i--)
        {
            if (e.Transitions[i].Order >= order)
            {
                CancelTransition(e, e.Transitions[i], now);
                e.Transitions.RemoveAt(i);
            }
        }
    }
}
