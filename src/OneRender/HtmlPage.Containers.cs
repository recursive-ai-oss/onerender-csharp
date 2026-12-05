using System.Threading;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender;

public sealed partial class HtmlPage
{
    // Layout passes a document may take to settle its container sizes. A size container whose children's size depends on a query about
    // that container can flip between two answers forever; the last pass stands (CSS Containment 3 §3.1 leaves such loops to the UA).
    private const int MaxContainerPasses = 4;

    // CSS Conditional 5 §6.1: a size query reads the content box of its container, which only layout knows. Measure the containers of the
    // page just built, restyle the cascade under those sizes, and build again until the sizes stop changing (at most MaxContainerPasses).
    // `styles` is replaced by the cascade the final page was made from. A document with no size container pays one scan of its styled tree.
    private static HtmlPage SettleContainers(HtmlPage page, ref DocumentStyles styles, Func<DocumentStyles, HtmlPage> build, CancellationToken cancellationToken)
    {
        (int Node, double Width, double Height)[]? previous = null;
        for (int pass = 0; pass < MaxContainerPasses; pass++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<KeyValuePair<Node, ContainerSize>>? sizes = MeasureContainers(page, styles.Document, out (int, double, double)[] measured);
            if (sizes is null || SameSizes(previous, measured))
            {
                break;
            }

            previous = measured;
            styles = styles.WithContext(styles.Context.WithContainerSizes(ContainerSizes.Create(sizes)), cancellationToken);
            page = build(styles);
        }

        return page;
    }

    private static bool SameSizes((int Node, double Width, double Height)[]? a, (int Node, double Width, double Height)[] b)
    {
        if (a is null || a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (a[i].Node != b[i].Node || Math.Abs(a[i].Width - b[i].Width) > 1e-6 || Math.Abs(a[i].Height - b[i].Height) > 1e-6)
            {
                return false;
            }
        }

        return true;
    }

    // The content-box sizes of every element with container-type size or inline-size that has a box; null when there is none.
    private static List<KeyValuePair<Node, ContainerSize>>? MeasureContainers(HtmlPage page, Document document, out (int Node, double Width, double Height)[] measured)
    {
        StyledTree styled = page.Styled;
        List<KeyValuePair<Node, ContainerSize>>? list = null;
        List<(int, double, double)>? keys = null;
        for (int i = 0; i < styled.Count; i++)
        {
            if (styled.IsFreeSlot(i) || (StyledNodeKind)styled.KindOf(i) != StyledNodeKind.Element)
            {
                continue;
            }

            StyledNode n = styled.Make(i);
            if (n.Values.Ext.ContainerType == 0 || styled.SourceIndexOf(i) < 0)
            {
                continue;
            }

            Box box = page.Boxes.PrincipalBox(n);
            if (box.IsNull)
            {
                continue;
            }

            Fragment f = page.Fragments.FragmentOf(box);
            if (f.IsNull)
            {
                continue;
            }

            Rect border = f.BorderBox;
            Insets b = f.Border, p = f.Padding;
            double w = Math.Max(0, border.Width - b.Left - b.Right - p.Left - p.Right);
            double h = Math.Max(0, border.Height - b.Top - b.Bottom - p.Top - p.Bottom);
            Node source = document.GetNode(styled.SourceIndexOf(i));
            if (source.IsNull || !source.IsElement)
            {
                continue;
            }

            (list ??= []).Add(new KeyValuePair<Node, ContainerSize>(source, new ContainerSize(w, h)));
            (keys ??= []).Add((source.Index, w, h));
        }

        measured = keys is null ? [] : [.. keys];
        return list;
    }
}
