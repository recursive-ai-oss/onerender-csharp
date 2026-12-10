using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// Misspelled text (HTML §6.8.8, CSS Text Decoration 4 §2 spelling-error, CSS Pseudo-Elements 4 §3 ::spelling-error): the ranges the page marked get
// a red wave under them, or the author's ::spelling-error background and decoration. Drawn from the fragments of the text that holds them, so
// clips, scrolling and transforms apply as they do to the text.
public sealed partial class Painter
{
    private const int SpellPart = 40;

    private SpellingView? _spelling;
    private Dictionary<int, List<int>>? _spellByBox;

    private void ResolveSpelling(in PaintOptions options)
    {
        _spelling = null;
        _spellByBox = null;
        SpellingView? v = options.Spelling;
        if (v is null || v.Count == 0)
        {
            return;
        }

        StyledTree styled = _boxes.Styled;
        for (int i = 0; i < v.Entries.Count; i++)
        {
            SpellingView.Entry e = v.Entries[i];
            int box;
            if (e.Control)
            {
                StyledNode control = styled.FindBySource(e.Source);
                StyledNode text = control.IsNull ? default : TextControls.ValueNode(control);
                Box tb = text.IsNull ? default : _boxes.PrincipalBox(text);
                box = tb.IsNull ? -1 : tb.Index;
            }
            else
            {
                box = BoxOfSource(styled, e.Source);
            }

            if (box < 0)
            {
                continue;
            }

            _spellByBox ??= [];
            if (!_spellByBox.TryGetValue(box, out List<int>? list))
            {
                _spellByBox[box] = list = [];
            }

            list.Add(i);
        }

        _spelling = _spellByBox is null ? null : v;
    }

    // Paints a text fragment with its misspelled ranges: the author's background under the glyphs, the decoration over them.
    private void PaintTextSpelled(int f)
    {
        if (_spelling is null || _recolor || !_spellByBox!.TryGetValue(_tree.BoxOf(f), out List<int>? entries)
            || (FragmentKind)_tree.KindOf(f) != FragmentKind.Text)
        {
            PaintTextCore(f);
            return;
        }

        Box box = _boxes.Make(_tree.BoxOf(f));
        if (box.Values.WritingMode is not WritingModeKind.HorizontalTb)
        {
            PaintTextCore(f);
            return;
        }

        var g = new TextGeometry(_tree, default, default, 0, false);
        Rect bb = _tree.AbsoluteBorderBox(_tree.Make(f));
        int start = _tree.TextStartOf(f), end = start + _tree.TextLengthOf(f);
        var runs = new (double X0, double X1, SpellingStyle? Style)[entries.Count];
        int n = 0;
        foreach (int idx in entries)
        {
            SpellingView.Entry e = _spelling.Entries[idx];
            int s = Math.Max(e.From, start), t = Math.Min(e.To, end);
            if (t <= s)
            {
                continue;
            }

            double x0 = bb.X + g.LocalX(f, s), x1 = bb.X + g.LocalX(f, t);
            runs[n++] = (Math.Min(x0, x1), Math.Max(x0, x1), e.Style);
        }

        for (int i = 0; i < n; i++)
        {
            if (runs[i].Style?.Background is { } bg)
            {
                _list.FillRect(ControlId(f, SpellPart + (i * 2)), SnapRect(runs[i].X0, bb.Y, runs[i].X1 - runs[i].X0, bb.Height), bg);
            }
        }

        PaintTextCore(f);
        double fs = box.Values.FontSize;
        double baseline = _baseY[f];
        for (int i = 0; i < n; i++)
        {
            (double x0, double x1, SpellingStyle? style) = runs[i];
            if (style is { Custom: true })
            {
                double thick = Math.Max(1.0 / _dpr, Math.Round(fs / 16));
                if ((style.Lines & TextDecorationLines.Underline) != 0)
                {
                    DrawDecorationLine(f, 100 + (i * 3), x0, baseline + (fs * 0.1), x1 - x0, thick, style.LineStyle, style.LineColor);
                }

                if ((style.Lines & TextDecorationLines.Overline) != 0)
                {
                    DrawDecorationLine(f, 101 + (i * 3), x0, baseline - (fs * 0.9), x1 - x0, thick, style.LineStyle, style.LineColor);
                }

                if ((style.Lines & TextDecorationLines.LineThrough) != 0)
                {
                    DrawDecorationLine(f, 102 + (i * 3), x0, baseline - (fs * 0.3), x1 - x0, thick, style.LineStyle, style.LineColor);
                }
            }
            else if (style is null || !style.Custom)
            {
                DrawSpellingWave(f, SpellPart + 1 + (i * 2), x0, x1, baseline);
            }
        }
    }

    // The user agent's squiggle: a red zigzag just under the baseline.
    private void DrawSpellingWave(int f, int part, double x0, double x1, double baseline)
    {
        PaintColor color = new(1f, 0f, 0f, 1f);
        double top = baseline + 1;
        double w = x1 - x0;
        if (!(w > 0))
        {
            return;
        }

        const double Step = 2, Height = 2, Thick = 1;
        int segments = (int)Math.Min(2000, Math.Ceiling(w / Step));
        int points = (segments + 1) * 2;
        if (_wavVerbs.Length < points + 1)
        {
            _wavVerbs = new byte[points + 1];
            _wavCoords = new float[(points + 1) * 2];
        }

        int v = 0, c = 0;
        for (int i = 0; i <= segments; i++)
        {
            double px = Math.Min(x1, x0 + (i * Step));
            double py = top + ((i & 1) == 0 ? 0 : Height);
            _wavVerbs[v++] = (byte)(i == 0 ? PathVerb.Move : PathVerb.Line);
            _wavCoords[c++] = C(px);
            _wavCoords[c++] = C(py);
        }

        for (int i = segments; i >= 0; i--)
        {
            double px = Math.Min(x1, x0 + (i * Step));
            double py = top + Thick + ((i & 1) == 0 ? 0 : Height);
            _wavVerbs[v++] = (byte)PathVerb.Line;
            _wavCoords[c++] = C(px);
            _wavCoords[c++] = C(py);
        }

        _wavVerbs[v++] = (byte)PathVerb.Close;
        _list.FillPath(ControlId(f, part), _wavVerbs.AsSpan(0, v), _wavCoords.AsSpan(0, c), color);
    }
}
