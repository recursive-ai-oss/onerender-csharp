using System.Globalization;
using OneRender.Forms;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

// CSS Forms 1, base appearance of progress and meter: the element holds a track and, inside it, a fill. The parts have no element of their own;
// they are written here as declarations (the same values the specification's base style gives the ::slider-track and ::slider-fill parts).
public sealed partial class HtmlFrontEnd
{
    private static readonly StyleDeclaration ProgressTrack = Declare("display:block;box-sizing:content-box;border:1px solid currentcolor;height:1em;background-color:transparent");

    private static readonly StyleDeclaration MeterTrack = Declare("display:block;box-sizing:border-box;border:1px solid currentcolor;height:1em;background-color:transparent");

    private static StyleDeclaration Declare(string css)
    {
        var d = new StyleDeclaration();
        foreach (string part in css.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = part.IndexOf(':', StringComparison.Ordinal);
            _ = d.TrySet(part[..colon].Trim(), part[(colon + 1)..].Trim());
        }

        return d;
    }

    // Fills are made per node: their width or offset is the value. Document path only.
    private static StyleDeclaration FillDeclaration(ControlKind kind, double fraction, ControlStates state)
    {
        string percent = (fraction * 100).ToString("0.####", CultureInfo.InvariantCulture);
        if (kind == ControlKind.Progress)
        {
            return Declare("display:block;height:100%;background-color:currentcolor;width:" + percent + "%");
        }

        // CSS Forms 1: the fill is red, orange or green by the meter's region.
        string color = (state & ControlStates.MeterBad) != 0 ? "red" : (state & ControlStates.MeterSuboptimum) != 0 ? "orange" : "green";
        return Declare("display:block;box-sizing:border-box;height:100%;background-color:" + color + ";width:" + percent + "%");
    }

    // The parts of a progress or meter: in the base appearance always, and otherwise when the author styles ::slider-track or ::slider-fill
    // (CSS Forms 1), so that the rule has a box to apply to.
    private void AddBaseBarParts(Node element, int idx, ControlKind kind)
    {
        StyleId owner = _tree.StyleOf(idx);
        bool baseAppearance = _tree.Styles[owner].Appearance == AppearanceKind.Base;
        ComputedStyle? trackRules = null, fillRules = null;
        if (!baseAppearance)
        {
            if (_current.IsNull || _tree.SourceIndexOf(idx) < 0)
            {
                return;
            }

            // The user agent sheet styles a meter's parts (OneHtml 1.9.1), so a style alone does not mean the author wrote a rule for them.
            trackRules = _current.GetPseudoStyle(element, PseudoElementKind.SliderTrack);
            fillRules = _current.GetPseudoStyle(element, PseudoElementKind.SliderFill);
            if (trackRules is not null && !AppearanceDisabling.PartDeclaredByAuthor(trackRules))
            {
                trackRules = null;
            }

            if (fillRules is not null && !AppearanceDisabling.PartDeclaredByAuthor(fillRules))
            {
                fillRules = null;
            }

            if (trackRules is null && fillRules is null)
            {
                return;
            }
        }

        ComputedValues ov = _tree.Styles[owner];
        StyleId trackStyle = _tree.StyleFromDeclaration(baseAppearance ? (kind == ControlKind.Progress ? ProgressTrack : MeterTrack) : BarTrack, owner);
        if (trackRules is not null)
        {
            trackStyle = AuthoredBarPart(trackRules, owner, trackStyle, false);
        }

        int track = _tree.NewNode(StyledNodeKind.Element, idx, trackStyle, -1);
        if (track < 0)
        {
            return;
        }

        double fraction = (ov.ControlState & ControlStates.Indeterminate) != 0 ? 0 : Math.Clamp(ov.ControlFraction, 0, 1);
        string percent = (fraction * 100).ToString("0.####", CultureInfo.InvariantCulture);
        StyleId fillStyle = _tree.StyleFromDeclaration(baseAppearance ? FillDeclaration(kind, fraction, ov.ControlState) : Declare("display:block;height:100%;width:" + percent + "%"), trackStyle);
        if (fillRules is not null)
        {
            fillStyle = AuthoredBarPart(fillRules, trackStyle, fillStyle, true);
        }

        _ = _tree.NewNode(StyledNodeKind.Element, track, fillStyle, -1);
    }

    private static readonly StyleDeclaration BarTrack = Declare("display:block;box-sizing:border-box;width:100%;height:100%");

    // A bar part the author styled: the cascade's style for it, kept a block with the part's own size where the author gave none; the fill's
    // width is the value (a percentage), which an author width does not replace.
    private StyleId AuthoredBarPart(ComputedStyle rules, StyleId parent, StyleId fallback, bool isFill)
    {
        StyleTable table = _tree.Styles;
        StyleId resolved = Resolve(rules, parent, true, false);
        ComputedValues v = table[resolved];
        ComputedValues f = table[fallback];
        v.Display = DisplayType.Block;
        if (v.Width.IsAuto || isFill)
        {
            v.Width = f.Width;
        }

        if (v.Height.IsAuto)
        {
            v.Height = f.Height;
        }

        return table.Derive(resolved, in v);
    }
}
