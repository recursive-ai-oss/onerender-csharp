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

    // The single-line fields among the boxes above: their text and so their squiggle are clipped to the field's content box.
    private Dictionary<int, StyledNode>? _spellFieldByBox;

    private void ResolveSpelling(in PaintOptions options)
    {
        _spelling = null;
        _spellByBox = null;
        _spellFieldByBox = null;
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
            StyledNode field = default;
            if (e.Control)
            {
                StyledNode control = styled.FindBySource(e.Source);
                StyledNode text = control.IsNull ? default : TextControls.ValueNode(control);
                Box tb = text.IsNull ? default : _boxes.PrincipalBox(text);
                box = tb.IsNull ? -1 : tb.Index;
                if (box >= 0 && control.Values.Control is not (ControlKind.TextArea or ControlKind.None))
                {
                    field = control;
                }
            }
            else
            {
                box = BoxOfSource(styled, e.Source);
            }

            if (box < 0)
            {
                continue;
            }

            if (!field.IsNull)
            {
                (_spellFieldByBox ??= [])[box] = field;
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
        var runs = new (double X0, double X1, SpellingStyle? Style, int From, int To)[entries.Count];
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
            runs[n++] = (Math.Min(x0, x1), Math.Max(x0, x1), e.Style, s, t);
        }

        for (int i = 0; i < n; i++)
        {
            if (runs[i].Style?.Background is { } bg)
            {
                _list.FillRect(ControlId(f, SpellPart + (i * 2)), SnapRect(runs[i].X0, bb.Y, runs[i].X1 - runs[i].X0, bb.Height), bg);
            }
        }

        PaintTextCore(f);
        for (int i = 0; i < n; i++)
        {
            // CSS Pseudo 4 section 3: the range's own text color and shadows, drawn over the text from the range's glyphs only.
            SpellingStyle? st = runs[i].Style;
            if (st is null || (st.Color is null && st.Shadows.Length == 0))
            {
                continue;
            }

            _recolor = true;
            _recolorColor = st.Color ?? default;
            _recolorShadows = st.Shadows.Length > 0 ? st.Shadows : null;
            _recolorId = ControlId(f, SpellPart + 120 + i);
            _hlFrom = runs[i].From - start;
            _hlTo = runs[i].To - start;
            PaintTextCore(f);
            _recolor = false;
            _recolorShadows = null;
            _hlFrom = -1;
        }

        double fs = box.Values.FontSize;
        double baseline = _baseY[f];
        bool clipped = false;
        if (_spellFieldByBox is not null && !(_edit is not null && _tree.BoxOf(f) == _editTextBox) && _spellFieldByBox.TryGetValue(_tree.BoxOf(f), out StyledNode field)
            && new TextGeometry(_tree, field, TextControls.ValueNode(field), 0, false).TryContentRect(out Rect content) && _scopes + 1 < MaxScopes)
        {
            // Chrome clips what hangs below a field's text to the field's inner box, so the squiggle is cut at its bottom edge.
            _list.PushClipRect(ControlId(f, SpellPart + 90), SnapRect(content.X, content.Y, content.Width, content.Height));
            _scopes++;
            clipped = true;
        }

        for (int i = 0; i < n; i++)
        {
            (double x0, double x1, SpellingStyle? style, _, _) = runs[i];
            if (style is { Custom: true })
            {
                double thick = style.Thickness is { } th ? Math.Max(1.0 / _dpr, th) : Math.Max(1.0 / _dpr, Math.Round(fs / 16));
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

        if (clipped)
        {
            _list.PopClip();
            _scopes--;
        }
    }

    // The user agent's squiggle, as Chrome 149 draws it on Linux (probed on captures of a text area, a field and an editing host): one device pixel per
    // column in red at three quarters opacity, stepping top, middle, bottom, bottom, middle, top over six columns from the word's first pixel, the top
    // row two pixels under the baseline. Spec: CSS Text Decoration 4 section 2.1 leaves the look of spelling-error to the user agent.
    private static readonly int[] SquiggleRows = [0, 1, 2, 2, 1, 0];

    private void DrawSpellingWave(int f, int part, double x0, double x1, double baseline)
    {
        PaintColor color = new(1f, 0f, 0f, 0.75f);
        double dpr = _dpr > 0 ? _dpr : 1;
        double px = 1 / dpr;
        double left = Math.Round(x0 * dpr) / dpr;
        double top = Math.Round((baseline + 2) * dpr) / dpr;
        int columns = (int)Math.Min(4000, Math.Round((x1 - left) / px));
        if (columns < 1)
        {
            return;
        }

        if (dpr > 1.01)
        {
            DrawScaledSpellingWave(f, part, left, top, columns, dpr, color);
            return;
        }

        // One rectangle per run of columns on the same row, all in one path; the faint fringe Chrome's anti-aliasing leaves (about 13% red beside a
        // flat run and above or below it) is a second path.
        int need = (columns * 5) + 1;
        if (_wavVerbs.Length < need * 6 || _wavCoords.Length < need * 14)
        {
            _wavVerbs = new byte[need * 6];
            _wavCoords = new float[need * 14];
        }

        int verbs = 0, coords = 0;
        int fringeVerbs = need * 2, fringeCoords = need * 4;
        int fv = fringeVerbs, fc = fringeCoords;
        int i = 0;
        while (i < columns)
        {
            int row = SquiggleRows[i % SquiggleRows.Length];
            int j = i + 1;
            while (j < columns && SquiggleRows[j % SquiggleRows.Length] == row)
            {
                j++;
            }

            AddRect(_wavVerbs, _wavCoords, ref verbs, ref coords, left + (i * px), top + (row * px), (j - i) * px, px);
            if (j - i > 1 || row != 1)
            {
                if (i > 0)
                {
                    AddRect(_wavVerbs, _wavCoords, ref fv, ref fc, left + ((i - 1) * px), top + (row * px), px, px);
                }

                AddRect(_wavVerbs, _wavCoords, ref fv, ref fc, left + (j * px), top + (row * px), px, px);
                if (row != 1)
                {
                    AddRect(_wavVerbs, _wavCoords, ref fv, ref fc, left + (i * px), top + ((row == 0 ? -1 : 3) * px), (j - i) * px, px);
                }
            }

            i = j;
        }

        _list.FillPath(ControlId(f, part + 64), _wavVerbs.AsSpan(fringeVerbs, fv - fringeVerbs), _wavCoords.AsSpan(fringeCoords, fc - fringeCoords), new PaintColor(1f, 0f, 0f, 0.13f));
        _list.FillPath(ControlId(f, part), _wavVerbs.AsSpan(0, verbs), _wavCoords.AsSpan(0, coords), color);
    }

    // Above 1x Chrome draws the wave as a smooth zigzag that scales with the page (captures at 1.5 and 2 on a text area): a triangle one period of
    // 6 CSS px wide and as high as half of it, peaking mid-period, drawn in opaque red about a CSS pixel and a half thick and without the 1x pattern's fringe. A column is
    // one device pixel wide.
    private void DrawScaledSpellingWave(int f, int part, double left, double top, int columns, double dpr, PaintColor color)
    {
        double px = 1 / dpr;
        int period = Math.Max(2, (int)Math.Round(6 * dpr));
        if (_wavVerbs.Length < columns * 5 || _wavCoords.Length < columns * 8)
        {
            _wavVerbs = new byte[columns * 5];
            _wavCoords = new float[columns * 8];
        }

        int verbs = 0, coords = 0;
        for (int i = 0; i < columns; i++)
        {
            int phase = i % period;
            double tri = 1 - Math.Abs((2.0 * phase / period) - 1);
            int row = (int)Math.Round(tri * period / 2);
            AddRect(_wavVerbs, _wavCoords, ref verbs, ref coords, left + (i * px), top + (row * px), px, 1.5);
        }

        _list.FillPath(ControlId(f, part), _wavVerbs.AsSpan(0, verbs), _wavCoords.AsSpan(0, coords), new PaintColor(1f, 0f, 0f, 1f));
    }

    private static void AddRect(byte[] verbs, float[] coords, ref int v, ref int c, double x, double y, double w, double h)
    {
        float xa = C(x), xb = C(x + w), ya = C(y), yb = C(y + h);
        verbs[v++] = (byte)PathVerb.Move;
        coords[c++] = xa;
        coords[c++] = ya;
        verbs[v++] = (byte)PathVerb.Line;
        coords[c++] = xb;
        coords[c++] = ya;
        verbs[v++] = (byte)PathVerb.Line;
        coords[c++] = xb;
        coords[c++] = yb;
        verbs[v++] = (byte)PathVerb.Line;
        coords[c++] = xa;
        coords[c++] = yb;
        verbs[v++] = (byte)PathVerb.Close;
    }
}
