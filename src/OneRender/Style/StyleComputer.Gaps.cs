using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

internal sealed partial class StyleComputer
{
    private static readonly string[] RuleBreakWords = ["normal", "none", "intersection"];
    private static readonly string[] RuleVisibilityWords = ["normal", "all", "around", "between"];

    /// <summary>Items one gap decoration list may hold after its <c>repeat()</c> notations are expanded; a longer list is invalid.</summary>
    private const int MaxRuleListItems = 2048;

    private bool ApplyGaps(PropertyId id, ComponentValueList v)
    {
        switch (id)
        {
            case PropertyId.ColumnRuleWidth:
            case PropertyId.RowRuleWidth:
            {
                if (!ParseRuleList(v, ParseRuleWidthItem, out RuleList<double> list))
                {
                    return false;
                }

                if (id == PropertyId.ColumnRuleWidth)
                {
                    _r.ColumnRules = _r.ColumnRules.WithWidths(list);
                }
                else
                {
                    _r.RowRules = _r.RowRules.WithWidths(list);
                }

                return true;
            }

            case PropertyId.ColumnRuleStyle:
            case PropertyId.RowRuleStyle:
            {
                if (!ParseRuleList(v, ParseRuleStyleItem, out RuleList<BorderStyleKind> list))
                {
                    return false;
                }

                if (id == PropertyId.ColumnRuleStyle)
                {
                    _r.ColumnRules = _r.ColumnRules.WithStyles(list);
                }
                else
                {
                    _r.RowRules = _r.RowRules.WithStyles(list);
                }

                return true;
            }

            case PropertyId.ColumnRuleColor:
            case PropertyId.RowRuleColor:
            {
                if (!ParseRuleList(v, ParseRuleColorItem, out RuleList<ColorValue> list))
                {
                    return false;
                }

                if (id == PropertyId.ColumnRuleColor)
                {
                    _r.ColumnRules = _r.ColumnRules.WithColors(list);
                }
                else
                {
                    _r.RowRules = _r.RowRules.WithColors(list);
                }

                return true;
            }

            case PropertyId.ColumnRuleBreak:
            case PropertyId.RowRuleBreak:
            {
                if (!Word(v, RuleBreakWords, out int k))
                {
                    return false;
                }

                if (id == PropertyId.ColumnRuleBreak)
                {
                    _r.ColumnRuleBreak = (RuleBreakKind)k;
                }
                else
                {
                    _r.RowRuleBreak = (RuleBreakKind)k;
                }

                return true;
            }

            case PropertyId.ColumnRuleVisibilityItems:
            case PropertyId.RowRuleVisibilityItems:
            {
                if (!Word(v, RuleVisibilityWords, out int k))
                {
                    return false;
                }

                if (id == PropertyId.ColumnRuleVisibilityItems)
                {
                    _r.ColumnRuleVisibility = (RuleVisibilityKind)k;
                }
                else
                {
                    _r.RowRuleVisibility = (RuleVisibilityKind)k;
                }

                return true;
            }

            case PropertyId.RuleOverlap:
            {
                if (IsWord(v, "row-over-column"))
                {
                    _r.RuleColumnOverRow = false;
                    return true;
                }

                if (IsWord(v, "column-over-row"))
                {
                    _r.RuleColumnOverRow = true;
                    return true;
                }

                return false;
            }

            case PropertyId.ColumnRuleInsetCapStart:
            case PropertyId.ColumnRuleInsetCapEnd:
            case PropertyId.ColumnRuleInsetJunctionStart:
            case PropertyId.ColumnRuleInsetJunctionEnd:
            case PropertyId.RowRuleInsetCapStart:
            case PropertyId.RowRuleInsetCapEnd:
            case PropertyId.RowRuleInsetJunctionStart:
            case PropertyId.RowRuleInsetJunctionEnd:
            {
                if (!ParseInset(v, out RuleInset inset))
                {
                    return false;
                }

                bool column = id <= PropertyId.ColumnRuleInsetJunctionEnd;
                RuleInsets cur = column ? _r.ColumnRuleInsets : _r.RowRuleInsets;
                RuleInsets next = id switch
                {
                    PropertyId.ColumnRuleInsetCapStart or PropertyId.RowRuleInsetCapStart => cur with { CapStart = inset },
                    PropertyId.ColumnRuleInsetCapEnd or PropertyId.RowRuleInsetCapEnd => cur with { CapEnd = inset },
                    PropertyId.ColumnRuleInsetJunctionStart or PropertyId.RowRuleInsetJunctionStart => cur with { JunctionStart = inset },
                    _ => cur with { JunctionEnd = inset },
                };
                if (column)
                {
                    _r.ColumnRuleInsets = next;
                }
                else
                {
                    _r.RowRuleInsets = next;
                }

                return true;
            }

            case PropertyId.FlowTolerance:
            case PropertyId.FitTolerance:
            {
                if (IsWord(v, "infinite"))
                {
                    _r.FlowToleranceInfinite = true;
                    _r.FlowTolerance = Length.Normal;
                    return true;
                }

                if (!Len(v, LengthAllow.Percent | LengthAllow.Normal | LengthAllow.NonNegative, out Length t))
                {
                    return false;
                }

                _r.FlowToleranceInfinite = false;
                _r.FlowTolerance = t;
                return true;
            }

            case PropertyId.GridLanesDirection:
            {
                // normal | [ row | column ] [ fill-reverse || track-reverse ]?
                int n = SplitParts(v);
                if (n is < 1 or > 3 || !IsIdentPart(_parts[0], out ReadOnlySpan<char> first))
                {
                    return false;
                }

                LanesAxis axis;
                if (first.Equals("normal", StringComparison.OrdinalIgnoreCase))
                {
                    if (n != 1)
                    {
                        return false;
                    }

                    axis = LanesAxis.Normal;
                }
                else if (first.Equals("row", StringComparison.OrdinalIgnoreCase))
                {
                    axis = LanesAxis.Row;
                }
                else if (first.Equals("column", StringComparison.OrdinalIgnoreCase))
                {
                    axis = LanesAxis.Column;
                }
                else
                {
                    return false;
                }

                bool fill = false, track = false;
                for (int i = 1; i < n; i++)
                {
                    if (!IsIdentPart(_parts[i], out ReadOnlySpan<char> t))
                    {
                        return false;
                    }

                    if (t.Equals("fill-reverse", StringComparison.OrdinalIgnoreCase) && !fill)
                    {
                        fill = true;
                    }
                    else if (t.Equals("track-reverse", StringComparison.OrdinalIgnoreCase) && !track)
                    {
                        track = true;
                    }
                    else
                    {
                        return false;
                    }
                }

                _r.GridLanesAxis = axis;
                _r.GridLanesFillReverse = fill;
                _r.GridLanesTrackReverse = track;
                return true;
            }

            case PropertyId.GridLanesPack:
            {
                if (IsWord(v, "normal"))
                {
                    _r.GridLanesDense = false;
                    return true;
                }

                if (IsWord(v, "dense"))
                {
                    _r.GridLanesDense = true;
                    return true;
                }

                return false;
            }

            default:
                return ApplyTextExt(id, v);
        }
    }

    private static void CopyGapProperty(PropertyId id, ref ComputedValues d, in ComputedValues s)
    {
        switch (id)
        {
            case PropertyId.ColumnRuleWidth: d.ColumnRules = d.ColumnRules.WithWidths(s.ColumnRules.Widths); break;
            case PropertyId.ColumnRuleStyle: d.ColumnRules = d.ColumnRules.WithStyles(s.ColumnRules.Styles); break;
            case PropertyId.ColumnRuleColor: d.ColumnRules = d.ColumnRules.WithColors(s.ColumnRules.Colors); break;
            case PropertyId.RowRuleWidth: d.RowRules = d.RowRules.WithWidths(s.RowRules.Widths); break;
            case PropertyId.RowRuleStyle: d.RowRules = d.RowRules.WithStyles(s.RowRules.Styles); break;
            case PropertyId.RowRuleColor: d.RowRules = d.RowRules.WithColors(s.RowRules.Colors); break;
            case PropertyId.ColumnRuleBreak: d.ColumnRuleBreak = s.ColumnRuleBreak; break;
            case PropertyId.RowRuleBreak: d.RowRuleBreak = s.RowRuleBreak; break;
            case PropertyId.ColumnRuleVisibilityItems: d.ColumnRuleVisibility = s.ColumnRuleVisibility; break;
            case PropertyId.RowRuleVisibilityItems: d.RowRuleVisibility = s.RowRuleVisibility; break;
            case PropertyId.RuleOverlap: d.RuleColumnOverRow = s.RuleColumnOverRow; break;
            case PropertyId.ColumnRuleInsetCapStart: d.ColumnRuleInsets = d.ColumnRuleInsets with { CapStart = s.ColumnRuleInsets.CapStart }; break;
            case PropertyId.ColumnRuleInsetCapEnd: d.ColumnRuleInsets = d.ColumnRuleInsets with { CapEnd = s.ColumnRuleInsets.CapEnd }; break;
            case PropertyId.ColumnRuleInsetJunctionStart: d.ColumnRuleInsets = d.ColumnRuleInsets with { JunctionStart = s.ColumnRuleInsets.JunctionStart }; break;
            case PropertyId.ColumnRuleInsetJunctionEnd: d.ColumnRuleInsets = d.ColumnRuleInsets with { JunctionEnd = s.ColumnRuleInsets.JunctionEnd }; break;
            case PropertyId.RowRuleInsetCapStart: d.RowRuleInsets = d.RowRuleInsets with { CapStart = s.RowRuleInsets.CapStart }; break;
            case PropertyId.RowRuleInsetCapEnd: d.RowRuleInsets = d.RowRuleInsets with { CapEnd = s.RowRuleInsets.CapEnd }; break;
            case PropertyId.RowRuleInsetJunctionStart: d.RowRuleInsets = d.RowRuleInsets with { JunctionStart = s.RowRuleInsets.JunctionStart }; break;
            case PropertyId.RowRuleInsetJunctionEnd: d.RowRuleInsets = d.RowRuleInsets with { JunctionEnd = s.RowRuleInsets.JunctionEnd }; break;
            case PropertyId.FlowTolerance:
            case PropertyId.FitTolerance:
                d.FlowTolerance = s.FlowTolerance;
                d.FlowToleranceInfinite = s.FlowToleranceInfinite;
                break;
            case PropertyId.GridLanesDirection:
                d.GridLanesAxis = s.GridLanesAxis;
                d.GridLanesFillReverse = s.GridLanesFillReverse;
                d.GridLanesTrackReverse = s.GridLanesTrackReverse;
                break;
            case PropertyId.GridLanesPack: d.GridLanesDense = s.GridLanesDense; break;
        }
    }

    // <inset-value> = <length-percentage> | overlap-join (CSS Gaps 1 §3.3). Negative values are allowed.
    private bool ParseInset(ComponentValueList v, out RuleInset inset)
    {
        inset = default;
        if (IsWord(v, "overlap-join"))
        {
            inset = new RuleInset(0, 0, true);
            return true;
        }

        if (!Len(v, LengthAllow.Percent, out Length l))
        {
            return false;
        }

        switch (l.Kind)
        {
            case LengthKind.Px:
                inset = new RuleInset(l.Value, 0, false);
                return true;
            case LengthKind.Percent:
                inset = new RuleInset(0, l.Value, false, true);
                return true;
            case LengthKind.Calc:
                double px = l.Resolve(0);
                inset = new RuleInset(px, l.Resolve(100) - px, false, true);
                return true;
            default:
                return false;
        }
    }

    // <line-width> = <length [0,∞]> | thin | medium | thick, snapped as a border width (a width under 1px is 1px, others round down).
    private bool ParseRuleWidthItem(ComponentValue[] seg, out double px)
    {
        px = 0;
        if (seg.Length != 1)
        {
            return false;
        }

        ComponentValue p = seg[0];
        if (IsIdent(p))
        {
            ReadOnlySpan<char> t = p.Raw;
            if (t.Equals("thin", StringComparison.OrdinalIgnoreCase))
            {
                px = 1 * _zoom;
            }
            else if (t.Equals("medium", StringComparison.OrdinalIgnoreCase))
            {
                px = 3 * _zoom;
            }
            else if (t.Equals("thick", StringComparison.OrdinalIgnoreCase))
            {
                px = 5 * _zoom;
            }
            else
            {
                return false;
            }

            return true;
        }

        if (!Len(ListOf(p), LengthAllow.NonNegative, out Length l) || l.Kind != LengthKind.Px)
        {
            return false;
        }

        // A calc() below the range is clamped to it (CSS Values 4 §10.12).
        px = l.Value > 0 && l.Value < 1 ? 1 : Math.Floor(Math.Max(0, l.Value));
        return true;
    }

    private bool ParseRuleStyleItem(ComponentValue[] seg, out BorderStyleKind style)
    {
        style = BorderStyleKind.None;
        if (seg.Length != 1 || !IsIdent(seg[0]))
        {
            return false;
        }

        int k = WordIndex(seg[0].Raw, BorderStyleWords);
        if (k < 0)
        {
            return false;
        }

        style = (BorderStyleKind)k;
        return true;
    }

    private bool ParseRuleColorItem(ComponentValue[] seg, out ColorValue color)
    {
        color = default;
        if (seg.Length != 1 || !CssColor.TryParse(ListOf(seg[0]), out CssColor c, ColorOptions))
        {
            return false;
        }

        color = c.IsCurrentColor ? ColorValue.CurrentColor : ToColorValue(in c);
        return true;
    }

    /// <summary>
    /// Parses a comma-separated list with <c>repeat()</c> notations (CSS Gaps 1 §4.5): integer repeaters expand in place, one
    /// <c>repeat(auto, …)</c> may split the list into leading, repeating and trailing values.
    /// </summary>
    private bool ParseRuleList<T>(ComponentValueList v, SegmentParser<T> item, out RuleList<T> result)
    {
        result = null!;
        // Gap decoration lists may have more items than the generic comma splitter allows; split here with its own bound.
        var segments = new List<ComponentValue[]>();
        var cur = new List<ComponentValue>();
        foreach (ComponentValue cv in v)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (cv.Kind == ComponentValueKind.Token && cv.Token.Kind == CssTokenKind.Comma)
            {
                if (cur.Count == 0)
                {
                    return false;
                }

                segments.Add(cur.ToArray());
                cur.Clear();
                continue;
            }

            cur.Add(cv);
            if (segments.Count > MaxRuleListItems || cur.Count > 8)
            {
                return false;
            }
        }

        if (cur.Count == 0)
        {
            return false;
        }

        segments.Add(cur.ToArray());
        var lead = new List<T>();
        var trail = new List<T>();
        List<T>? auto = null;
        var runs = new List<RuleRun>();
        bool repeated = false;
        foreach (ComponentValue[] seg in segments)
        {
            List<T> target = auto is null ? lead : trail;
            if (seg.Length == 1 && seg[0].IsFunctionNamed("repeat"))
            {
                var args = new List<ComponentValue[]>();
                var argCur = new List<ComponentValue>();
                foreach (ComponentValue cv in seg[0].Children)
                {
                    if (cv.IsWhitespace)
                    {
                        continue;
                    }

                    if (cv.Kind == ComponentValueKind.Token && cv.Token.Kind == CssTokenKind.Comma)
                    {
                        if (argCur.Count == 0 || args.Count > MaxRuleListItems)
                        {
                            return false;
                        }

                        args.Add(argCur.ToArray());
                        argCur.Clear();
                        continue;
                    }

                    argCur.Add(cv);
                }

                if (argCur.Count == 0)
                {
                    return false;
                }

                args.Add(argCur.ToArray());
                if (args.Count < 2 || args[0].Length != 1)
                {
                    return false;
                }

                ComponentValue first = args[0][0];
                bool isAuto = IsIdent(first) && first.Raw.Equals("auto", StringComparison.OrdinalIgnoreCase);
                long times = 1;
                if (!isAuto)
                {
                    if (!TryInteger(ListOf(first), out int written) || (written < 1 && first.Kind == ComponentValueKind.Token))
                    {
                        return false;
                    }

                    // A calc() outside the range is clamped to it (CSS Values 4 §10.12).
                    times = Math.Clamp(written, 1, MaxRuleListItems + 1);
                }
                else if (auto is not null)
                {
                    return false;
                }

                var inner = new List<T>(args.Count - 1);
                for (int i = 1; i < args.Count; i++)
                {
                    if (!item(args[i], out T t))
                    {
                        return false;
                    }

                    inner.Add(t);
                }

                if (isAuto)
                {
                    auto = inner;
                    runs.Add(new RuleRun(RuleRun.Auto, inner.Count));
                    continue;
                }

                if (times * inner.Count > MaxRuleListItems - target.Count)
                {
                    return false;
                }

                for (long r = 0; r < times; r++)
                {
                    target.AddRange(inner);
                }

                runs.Add(new RuleRun((int)times, inner.Count));
                repeated = true;
            }
            else
            {
                if (!item(seg, out T one) || target.Count >= MaxRuleListItems)
                {
                    return false;
                }

                target.Add(one);
                runs.Add(new RuleRun(0, 1));
            }
        }

        RuleRun[]? notation = repeated ? runs.ToArray() : null;
        if (auto is null)
        {
            result = new RuleList<T>(lead.ToArray(), [], [], notation);
            return lead.Count > 0;
        }

        result = new RuleList<T>(lead.ToArray(), auto.ToArray(), trail.ToArray(), notation);
        return true;
    }
}
