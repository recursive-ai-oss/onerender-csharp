using System.Collections.Generic;
using System.Threading;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender;

public sealed partial class HtmlPage
{
    /// <summary>True when the host now chooses another source for some img than the one its box shows.</summary>
    internal bool ImageChoicesMoved()
    {
        StyledTree st = Styled;
        if (_front?.Images is null || Document is null || st.Resolver is not { } resolver)
        {
            return false;
        }

        for (int i = 0; i < st.Count; i++)
        {
            if (st.IsFreeSlot(i) || (i != 0 && st.ParentOf(i) < 0) || (StyledNodeKind)st.KindOf(i) != StyledNodeKind.Element || st.SourceIndexOf(i) < 0)
            {
                continue;
            }

            ref readonly ComputedValues v = ref st.Styles[st.StyleOf(i)];
            if (v.Display.IsNone || v.ContentImage.Kind != ImageSourceKind.None)
            {
                continue;
            }

            Node element = Document.GetNode(st.SourceIndexOf(i));
            if (element.IsElement && element.Namespace == ElementNamespace.Html && element.LocalName == "img" && _front.ImageChoiceMoved(element, i, resolver))
            {
                return true;
            }
        }

        return false;
    }

    // An image arrived (or the host picked another one). An img whose used size does not depend on the file keeps its layout and is only
    // painted again; another one whose answer changed is built again where it stands and laid out with what it moves. False, with the page
    // to be built again from the document, when boxes may have come or gone elsewhere: an image a style uses changed, image shapes, and
    // objects, which decide which boxes exist. Those leave no node behind when the image is missing. relaid is false when no box moved.
    internal bool TryImagesAvailable(StyleSource styles, CancellationToken cancellationToken, out bool relaid)
    {
        relaid = true;
        StyledTree st = Styled;
        if (_updater is null || _front is null || Document is null || st.Resolver is not { } resolver || _front.StyleImagesMoved(resolver))
        {
            return false;
        }

        _front.CurrentStyles = styles;
        List<int>? remade = null, taken = null, repainted = null;
        List<(int Node, double Ratio, StyleId Style)>? before = null;
        for (int i = 0; i < st.Count; i++)
        {
            if (st.IsFreeSlot(i) || (i != 0 && st.ParentOf(i) < 0) || (StyledNodeKind)st.KindOf(i) != StyledNodeKind.Element || st.SourceIndexOf(i) < 0)
            {
                continue;
            }

            ref readonly ComputedValues v = ref st.Styles[st.StyleOf(i)];
            if (v.Ext.ShapeImage is not null)
            {
                return false;
            }

            Node element = Document.GetNode(st.SourceIndexOf(i));
            if (!element.IsElement || element.Namespace != ElementNamespace.Html)
            {
                continue;
            }

            switch (element.LocalName)
            {
                case "video":
                    if (!_front.RefreshVideo(element, i, resolver, out bool repaint))
                    {
                        return false;
                    }

                    if (repaint)
                    {
                        (repainted ??= []).Add(i);
                    }

                    break;
                case "object" or "embed":
                    return false;
                case "input" when string.Equals(element.GetAttribute("type"), "image", System.StringComparison.OrdinalIgnoreCase):
                    return false;
                case "canvas":
                    if (_front.RefreshCanvas(element, i))
                    {
                        (repainted ??= []).Add(i);
                    }

                    break;
                case "img" when !v.Display.IsNone && v.ContentImage.Kind == ImageSourceKind.None:
                    string? source = st.ReplacedSourceOf(i);
                    double ratio = UsedNaturalRatio(st, i);
                    StyleId style = st.StyleOf(i);
                    if (!_front.ImageChanged(element, i, resolver))
                    {
                        if (!string.Equals(source, st.ReplacedSourceOf(i), System.StringComparison.Ordinal))
                        {
                            (repainted ??= []).Add(i);
                        }
                    }
                    else if (Motion?.MovesUnder(st, i) != true && _front.TryTakeImage(element, i, resolver))
                    {
                        (taken ??= []).Add(i);
                        (before ??= []).Add((i, ratio, style));
                    }
                    else
                    {
                        (remade ??= []).Add(i);
                    }

                    break;
            }
        }

        bool sprites = _front.SpriteFilesArrived(resolver);
        if (remade is null && taken is null && repainted is null && !sprites)
        {
            relaid = false;
            return true;
        }

        if (remade is not null)
        {
            DocumentStyles view = styles.ToSnapshot();
            foreach (int node in remade)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int parent = st.ParentOf(node);
                if (parent < 0 || st.Styles[st.StyleOf(node)].Display.IsListItem || SubtreeHasSideState(st, node))
                {
                    return false;
                }

                Node el = Document.GetNode(st.SourceIndexOf(node));
                int parentSource = st.SourceIndexOf(parent);
                if (parentSource < 0 || _front.ChildPlacement(parent, Document.GetNode(parentSource)) < 0)
                {
                    return false;
                }

                int next = st.NextSiblingOf(node);
                st.Remove(st.Make(node));
                int made = _front.BuildSubtree(view, el, parent, cancellationToken);
                if (made >= 0 && next >= 0)
                {
                    st.Move(st.Make(made), st.Make(parent), st.Make(next));
                }
            }
        }

        if (taken is not null)
        {
            // The rules for a missing image may have shaped the style, so it is computed again.
            foreach (int node in taken)
            {
                st.Invalidate(st.Make(node));
            }
        }

        _updater.Restyle();
        bool layout = remade is not null || sprites;
        if (!layout && before is not null)
        {
            foreach ((int node, double ratio, StyleId style) in before)
            {
                if (!SameButForBrokenImage(st, style, st.StyleOf(node)) || !SizeIgnoresFile(st, node, ratio))
                {
                    layout = true;
                    break;
                }
            }
        }

        if (!layout && _updater.TryUpdatePaintOnly(taken, repainted))
        {
            relaid = false;
            return true;
        }

        if (taken is not null)
        {
            foreach (int node in taken)
            {
                st.NoteReplaced(node);
            }
        }

        _updater.UpdateBoxesAndLayout(cancellationToken);
        if (repainted is not null)
        {
            _updater.Boxes.TouchNodes(repainted);
        }

        return true;
    }

    // Lays out again one replaced element whose natural size changed.
    internal void RelayoutReplaced(int node, CancellationToken cancellationToken)
    {
        Styled.NoteReplaced(node);
        _updater!.UpdateBoxesAndLayout(cancellationToken);
    }

    // The initial containing block as laid out: the viewport less its scrollbars' gutters.
    internal (double Width, double Height) InitialContainingBlock()
    {
        ScrollbarBits.ViewportGutters(Boxes, Boxes.ViewportBars, out double left, out double right, out double bottom);
        return (Math.Max(0, Options.ViewportWidth - left - right), Math.Max(0, Options.ViewportHeight - bottom));
    }

    internal (double Width, double Height) ContentExtent()
    {
        if (Fragments.Count == 0)
        {
            return default;
        }

        Rect box = Fragments.BorderBoxOf(0), overflow = Fragments.OverflowOf(0);
        return (Math.Ceiling(Math.Max(0, box.X + overflow.Right)), Math.Ceiling(Math.Max(0, box.Y + overflow.Bottom)));
    }

    internal void Lock(HtmlPageOptions options)
    {
        Options = options;
        if (_updater is not null)
        {
            _updater.LockedIcb = options.LockedIcb;
        }
    }

    private static bool SameButForBrokenImage(StyledTree st, StyleId was, StyleId now)
    {
        if (was == now)
        {
            return true;
        }

        ComputedValues old = st.Styles[was];
        old.BrokenImage = st.Styles[now].BrokenImage;
        return old.Equals(st.Styles[now]);
    }

    // The ratio layout takes from the file itself; 0 when it has none.
    private static double UsedNaturalRatio(StyledTree st, int node)
    {
        double ratio = st.NaturalRatioOf(node), width = st.NaturalWidthOf(node), height = st.NaturalHeightOf(node);
        return ratio > 0 ? ratio : width > 0 && height > 0 && double.IsFinite(width) && double.IsFinite(height) ? width / height : 0;
    }

    // Gives an img whose address changed its new picture where its box stands, to be painted again and no more: the file has the size of the
    // old one, or the box's size does not come from the file (CSS 2 section 10.3.2: given widths and heights come first). False when the box
    // has to be made again, as for a missing image, whose box another rule of the style sheet shapes (HTML section 15.4.2).
    private bool TrySwapPicture(StyledTree st, Node element, int node)
    {
        if (st.ReplacedOf(node) != ReplacedKind.Image || st.Resolver is not { } resolver || Motion?.MovesUnder(st, node) == true)
        {
            return false;
        }

        ref readonly ComputedValues v = ref st.Styles[st.StyleOf(node)];
        if (v.Display.IsNone || v.ContentImage.Kind != ImageSourceKind.None || v.BrokenImage != 0 || v.Ext.ShapeImage is not null)
        {
            return false;
        }

        double ratio = UsedNaturalRatio(st, node);
        return !_front!.ImageChanged(element, node, resolver) || (_front.TryTakeImage(element, node, resolver) && SizeIgnoresFile(st, node, ratio));
    }

    // Whether the box of a replaced element comes out the same, and counts the same towards the boxes around it, whatever the file's size
    // and ratio. False when unsure: layout then finds out.
    private bool SizeIgnoresFile(StyledTree st, int node, double ratioBefore)
    {
        ref readonly ComputedValues v = ref st.Styles[st.StyleOf(node)];
        if (v.WidthIsIntrinsic || v.HeightIsIntrinsic || v.ImageOrientationNone || v.WritingMode != WritingModeKind.HorizontalTb)
        {
            return false;
        }

        // CSS Sizing 4 §5.1: with `auto <ratio>` the file's ratio wins once it is known, so the two must agree.
        double ratioAfter = UsedNaturalRatio(st, node);
        bool fixedRatio = v.AspectRatio > 0 && (!v.AspectRatioAuto || (Agrees(ratioBefore, v.AspectRatio) && Agrees(ratioAfter, v.AspectRatio)));
        bool widthGiven = v.Width.Kind is LengthKind.Px or LengthKind.Percent;
        bool heightGiven = v.Height.Kind == LengthKind.Px || (v.Height.Kind == LengthKind.Percent && PercentHeightResolves(st, node));
        if (!(widthGiven && heightGiven) && !(fixedRatio && ((widthGiven && v.Height.IsAuto) || (heightGiven && v.Width.IsAuto))))
        {
            return false;
        }

        int parent = st.ParentOf(node);
        while (parent >= 0 && st.Styles[st.StyleOf(parent)].Display.IsContents)
        {
            parent = st.ParentOf(parent);
        }

        if (parent >= 0 && v.Position is not (PositionKind.Absolute or PositionKind.Fixed))
        {
            ref readonly ComputedValues p = ref st.Styles[st.StyleOf(parent)];
            if (p.Display.Inside is InnerDisplay.Flex or InnerDisplay.Grid)
            {
                if (v.Width.IsAuto || v.Height.IsAuto)
                {
                    return false; // alignment may stretch an auto side
                }

                // Flexbox §4.5: without a preferred ratio the automatic minimum size takes the file's ratio across from the other side.
                // It stays the specified size, before and after, when the ratio gives at least that.
                if (v.AspectRatio <= 0)
                {
                    if (v.Width.Kind != LengthKind.Px || v.Height.Kind != LengthKind.Px)
                    {
                        return false;
                    }

                    bool row = p.FlexDirection is FlexDirectionKind.Row or FlexDirectionKind.RowReverse;
                    Length min = row ? v.MinWidth : v.MinHeight;
                    double boxRatio = v.Height.Value > 0 ? v.Width.Value / v.Height.Value : 0;
                    if (p.Display.Inside == InnerDisplay.Flex && min.IsAuto && (!Transfers(ratioBefore, boxRatio, row) || !Transfers(ratioAfter, boxRatio, row)))
                    {
                        return false;
                    }
                }
            }
        }

        // A percentage width still measures the file where a container is sized from its content.
        return _updater!.KeepsIntrinsicSizes(node);

        static bool Transfers(double ratio, double boxRatio, bool row) => ratio == 0 || (row ? ratio >= boxRatio : ratio <= boxRatio);
        static bool Agrees(double file, double given) => file == 0 || file == given;
    }

    // CSS2 §10.5: a percentage height computes to auto unless the containing block's height is given.
    private static bool PercentHeightResolves(StyledTree st, int node)
    {
        ref readonly ComputedValues v = ref st.Styles[st.StyleOf(node)];
        if (v.Position is PositionKind.Absolute or PositionKind.Fixed)
        {
            return true;
        }

        for (int p = st.ParentOf(node), steps = 0; p >= 0 && steps < 32; p = st.ParentOf(p), steps++)
        {
            ref readonly ComputedValues a = ref st.Styles[st.StyleOf(p)];
            if (a.Display.IsContents)
            {
                continue;
            }

            if (a.Display.Inside is not (InnerDisplay.Flow or InnerDisplay.FlowRoot) || a.Display.IsInlineLevel && a.Display.Inside == InnerDisplay.Flow)
            {
                return false;
            }

            if (a.Height.Kind == LengthKind.Px || p == 0)
            {
                return true;
            }

            if (a.Height.Kind != LengthKind.Percent)
            {
                return false;
            }
        }

        return false;
    }
}
