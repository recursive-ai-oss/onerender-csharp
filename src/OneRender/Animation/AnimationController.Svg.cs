using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Animation;

// The effects of elements inside an inline svg (see StyledTree.SvgMotion.cs): their SVG properties animate as custom properties do, as
// text, and everything an element's effects show goes to the drawing's markup rather than to boxes.
internal sealed partial class AnimationController
{
    // Elements of a drawing whose style was computed again, and those that left it.
    private void RecalcSvg(StyledTree tree, double now, bool pending)
    {
        foreach (int key in tree.SvgDropped)
        {
            if (_effects.TryGetValue(key, out ElementEffects? e) && e.Stamp != _stamp)
            {
                CancelAll(e, now);
                if (e.HasRow && _sameTable)
                {
                    ReleaseRows(tree.Styles, e);
                }

                e.HasRow = false;
                _effects.Remove(key);
                _active.Remove(e);
            }
        }

        tree.SvgDropped.Clear();
        if (pending)
        {
            foreach (int node in tree.SvgRestyled)
            {
                if (tree.SvgStateOf(node) is not { } state || tree.IsFreeSlot(node))
                {
                    continue;
                }

                if (state.Owner == node && _effects.TryGetValue(KeyOf(tree, node), out ElementEffects? e) && e.Stamp == _stamp)
                {
                    continue; // the outermost svg, already looked at with its new style
                }

                RecalcNode(tree, node, null, !state.Added, state.OldStyle, now);
                state.Added = false;
            }
        }

        tree.SvgRestyled.Clear();
    }

    // After a walk of the whole tree: every node has been looked at, so from now on each has a before-change style.
    private static void SvgSeen(StyledTree tree)
    {
        foreach (int node in tree.SvgRestyled)
        {
            if (tree.SvgStateOf(node) is { } state)
            {
                state.Added = false;
            }
        }

        tree.SvgRestyled.Clear();
        tree.SvgDropped.Clear();
    }

    // What the element's effects show now, written down for the drawing; true when that differs from what it shows.
    private bool SampleSvg(ElementEffects e, StyledTree.SvgMotionState state)
    {
        StyledTree tree = _tree!;
        ref readonly ComputedValues row = ref _table![e.Row];
        Dictionary<string, string>? values = null;
        bool transforms = false, transform = false, origin = false, moves = false;
        if (e.CustomNow is { Count: > 0 } now)
        {
            foreach (KeyValuePair<string, string> kv in now)
            {
                if (SvgValues.IsName(kv.Key) && !IsImportantSvg(tree, e.NodeIndex, kv.Key))
                {
                    (values ??= new Dictionary<string, string>(StringComparer.Ordinal))[kv.Key] = kv.Value;
                    moves |= SvgValues.IsGeometry(kv.Key);
                }
            }
        }

        // The box of the outermost svg is a CSS box: the painter applies its transform and opacity.
        bool inner = state.Node != state.Owner;
        foreach (PropertyId id in e.Touched)
        {
            switch (id)
            {
                case PropertyId.Transform or PropertyId.Translate or PropertyId.Rotate or PropertyId.Scale or PropertyId.TransformOrigin or PropertyId.TransformBox when inner:
                    transforms = true;
                    transform |= id == PropertyId.Transform;
                    origin |= id == PropertyId.TransformOrigin;
                    break;
                // Masking 1 section 5.1: the serializer lowers the shape the element shows now.
                case PropertyId.ClipPath when inner:
                    if (ComputedValueText.Get(id, in row) is { } shape)
                    {
                        (values ??= new Dictionary<string, string>(StringComparer.Ordinal))["clip-path"] = shape;
                    }

                    break;
                case PropertyId.Opacity when inner:
                    (values ??= new Dictionary<string, string>(StringComparer.Ordinal))["opacity"] = row.Opacity.ToString("0.#####", System.Globalization.CultureInfo.InvariantCulture);
                    break;
                case PropertyId.Visibility or PropertyId.Color when inner:
                    if (ComputedValueText.Get(id, in row) is { } text)
                    {
                        (values ??= new Dictionary<string, string>(StringComparer.Ordinal))[Properties.NameOf(id)] = text;
                    }

                    break;
            }
        }

        if (transforms)
        {
            // The row is rewritten under one id, so the values themselves are compared, by their text.
            values ??= new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (PropertyId id in (ReadOnlySpan<PropertyId>)[PropertyId.Transform, PropertyId.Translate, PropertyId.Rotate, PropertyId.Scale, PropertyId.TransformOrigin])
            {
                values["\u0001" + Properties.NameOf(id)] = ComputedValueText.Get(id, in row) ?? string.Empty;
            }
        }

        state.TransformDeclared = transform;
        state.OriginDeclared = origin;
        bool changed = tree.SetSvgAnimated(state, values, transforms ? e.Row : default, transforms);
        _movedBoxes |= changed && (transforms || moves);
        return changed;
    }

    internal bool DrivesSvg(StyledTree tree, int node, string name) =>
        _effects.TryGetValue(KeyOf(tree, node), out ElementEffects? e) && e.CustomNow?.ContainsKey(name) == true;

    private bool IsImportantSvg(StyledTree tree, int node, string name)
    {
        int source = tree.SourceIndexOf(node);
        if (_styles.IsNull || source < 0)
        {
            return false;
        }

        RecursiveAI.OneHtml.Node element = _styles.Document.GetNode(source);
        return !element.IsNull && _styles.GetStyle(element).GetSource(name) is { IsImportant: true, Origin: StyleOrigin.Author or StyleOrigin.User or StyleOrigin.UserAgent };
    }

    private static bool NamesSvgProperty(ResolvedKeyframes resolved)
    {
        int count = Math.Min(resolved.Keyframes.Count, MaxKeyframes);
        for (int b = 0; b < count; b++)
        {
            foreach (KeyframeValue v in resolved.Keyframes[b].Values)
            {
                if (SvgValues.IsName(v.Property) && !Properties.TryGet(v.Property, out _))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // CSS Animations 1 section 3 for the SVG properties: each gets a track of its values, beside those of custom properties. An element
    // outside a drawing has them too: nothing draws them there, but getComputedStyle shows them.
    private static void ResolveSvgKeyframes(StyledTree tree, ElementEffects e, AnimationInstance inst, ResolvedKeyframes resolved)
    {
        StyledTree.SvgMotionState? state = tree.SvgStateOf(e.NodeIndex);
        if (state is null && !NamesSvgProperty(resolved))
        {
            return;
        }

        ref readonly ComputedValues style = ref tree.Styles[tree.StyleOf(e.NodeIndex)];
        ColorValue color = style.Color;
        bool dark = style.DarkScheme;
        double fontSize = style.Zoom > 0 ? style.FontSize / style.Zoom : style.FontSize;
        List<CustomTrack>? tracks = null;
        foreach (string name in SvgValues.Names)
        {
            if (state is null && Properties.TryGet(name, out _))
            {
                continue; // width and height of a box are the box's own properties
            }

            var composites = new List<Interaction.AnimationComposite>();
            var offsets = new List<double>();
            var values = new List<string?>();
            var easings = new List<EasingFunction?>();
            int count = Math.Min(resolved.Keyframes.Count, MaxKeyframes);
            for (int b = 0; b < count; b++)
            {
                ResolvedKeyframe frame = resolved.Keyframes[b];
                foreach (KeyframeValue v in frame.Values)
                {
                    if (frame.IsImplicit || v.InvalidAtComputedValueTime || !string.Equals(v.Property, name, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    offsets.Add(frame.Offset);
                    values.Add(SvgValues.Normalize(name, v.Value, state?.Lengths, fontSize, color, dark));
                    // CSS Animations 2 section 3.5: a keyframe's own animation-composition wins, else the animation's item applies.
                    composites.Add(ParseComposite(frame.Composition ?? resolved.Composition));
                    easings.Add(frame.TimingFunction.Equals(resolved.TimingFunction, StringComparison.Ordinal) ? null : StyleComputer.ParseEasing(frame.TimingFunction));
                    break;
                }
            }

            if (offsets.Count == 0)
            {
                continue;
            }

            // The element's own value stands where the rule gives none at the start or the end.
            if (offsets[0] != 0)
            {
                offsets.Insert(0, 0);
                values.Insert(0, null);
                easings.Insert(0, null);
                composites.Insert(0, Interaction.AnimationComposite.Replace);
            }

            if (offsets[^1] != 1)
            {
                offsets.Add(1);
                values.Add(null);
                easings.Add(null);
                composites.Add(Interaction.AnimationComposite.Replace);
            }

            (tracks ??= []).Add(new CustomTrack { Name = name, Offsets = [.. offsets], Values = [.. values], Easings = [.. easings], Composites = [.. composites] });
        }

        if (tracks is not null)
        {
            inst.CustomTracks = [.. inst.CustomTracks, .. tracks];
        }
    }
}
