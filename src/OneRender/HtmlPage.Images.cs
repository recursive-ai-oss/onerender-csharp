using System.Collections.Generic;
using System.Threading;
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

    // An image arrived (or the host picked another one): only the img elements whose answer from the host changed are built again, where they
    // stand. False, with the page to be built again from the document, when something else may have asked for an image: list-style-image,
    // content and poster images, image shapes, and objects, which decide which boxes exist. Those leave no node behind when the image is missing.
    internal bool TryImagesAvailable(StyleSource styles, CancellationToken cancellationToken)
    {
        StyledTree st = Styled;
        if (_updater is null || _front is null || Document is null || _front.UsesStyleImages || st.Resolver is not { } resolver)
        {
            return false;
        }

        _front.CurrentStyles = styles;
        List<int>? changed = null;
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
                case "video" when _front.RefreshVideoFrame(element, i):
                    break;
                case "object" or "embed" or "video":
                    return false;
                case "input" when string.Equals(element.GetAttribute("type"), "image", System.StringComparison.OrdinalIgnoreCase):
                    return false;
                case "canvas":
                    _front.RefreshCanvas(element, i);
                    break;
                case "img" when !v.Display.IsNone && _front.ImageChanged(element, i, resolver):
                    (changed ??= []).Add(i);
                    break;
            }
        }

        if (changed is null)
        {
            return true;
        }

        DocumentStyles view = styles.ToSnapshot();
        foreach (int node in changed)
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

        _updater.Restyle();
        _updater.UpdateBoxesAndLayout(cancellationToken);
        return true;
    }
}
