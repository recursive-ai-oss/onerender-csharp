using System.Globalization;
using OneRender.Forms;
using OneRender.Style;
using RecursiveAI.OneHtml;

namespace OneRender.Tree;

// CSS Forms 1, base appearance of progress and meter: the element holds a track and, inside it, a fill. The parts have no element of their own;
// they are written here as declarations (the same values the specification's base style gives the ::slider-track and ::slider-fill parts).
public sealed partial class HtmlFrontEnd
{
    private static readonly StyleDeclaration ProgressTrack = Declare("display:block;box-sizing:content-box;border:1px solid currentcolor;height:1em;background-color:transparent");

    private static readonly StyleDeclaration MeterTrack = Declare(
        "display:block;position:relative;top:50%;transform:translateY(-50%);width:100%;height:100%;border:1px solid darkgray;border-radius:999em;overflow:hidden;"
        + "background:linear-gradient(to bottom,#ddd,#eee 20%,#ccc 45%,#ccc 55%,#ddd)");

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
        string percent = (kind == ControlKind.Progress ? fraction * 100 : (1 - fraction) * 100).ToString("0.####", CultureInfo.InvariantCulture);
        if (kind == ControlKind.Progress)
        {
            return Declare("display:block;height:100%;background-color:currentcolor;width:" + percent + "%");
        }

        string gradient = (state & ControlStates.MeterBad) != 0 ? "#f77,#fcc 20%,#d44 45%,#d44 55%,#f77"
            : (state & ControlStates.MeterSuboptimum) != 0 ? "#fe7,#ffc 20%,#db3 45%,#db3 55%,#fe7"
            : "#ad7,#cea 20%,#7a3 45%,#7a3 55%,#ad7";
        return Declare("display:block;height:100%;width:100%;box-sizing:border-box;border-radius:999em;overflow:hidden;background:linear-gradient(to bottom," + gradient + ");transform:translate(-" + percent + "%,0)");
    }

    private void AddBaseBarParts(int idx, ControlKind kind)
    {
        StyleId owner = _tree.StyleOf(idx);
        ComputedValues ov = _tree.Styles[owner];
        StyleId trackStyle = _tree.StyleFromDeclaration(kind == ControlKind.Progress ? ProgressTrack : MeterTrack, owner);
        int track = _tree.NewNode(StyledNodeKind.Element, idx, trackStyle, -1);
        if (track < 0)
        {
            return;
        }

        double fraction = (ov.ControlState & ControlStates.Indeterminate) != 0 ? 0 : Math.Clamp(ov.ControlFraction, 0, 1);
        StyleId fillStyle = _tree.StyleFromDeclaration(FillDeclaration(kind, fraction, ov.ControlState), trackStyle);
        _ = _tree.NewNode(StyledNodeKind.Element, track, fillStyle, -1);
    }
}
