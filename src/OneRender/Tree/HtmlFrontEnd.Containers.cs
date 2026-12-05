using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

public sealed partial class HtmlFrontEnd
{
    // CSS Containment 3 section 4.1: what the descendants of a query container see as their container is the content box the page measured for
    // it. The cascade's own result does not carry that (it has no layout), so it is put on the container's style here; the style rows below
    // inherit it (StyleComputer reads it for cq units), and a changed size is a changed row, which the restyle carries down.
    private StyleId WithOwnContainer(StyleId sid, int sourceIndex)
    {
        StyleTable table = _tree.Styles;
        if (!table.HasContainers || sourceIndex < 0 || _current.IsNull)
        {
            return sid;
        }

        ref readonly ComputedValues v = ref table[sid];
        double ow = -1, oh = -1;
        if (v.IsQueryContainer && _current.ContainerSizes.TryGetSize(_current.Document.GetNode(sourceIndex), out ContainerSize size))
        {
            bool horizontal = v.WritingMode == WritingModeKind.HorizontalTb;
            if (v.Ext.ContainerType == 2)
            {
                ow = size.Width;
                oh = size.Height;
            }
            else if (horizontal)
            {
                ow = size.Width;
            }
            else
            {
                oh = size.Height;
            }
        }

        if (v.OwnContainerW == ow && v.OwnContainerH == oh)
        {
            return sid;
        }

        ComputedValues d = v;
        d.OwnContainerW = ow;
        d.OwnContainerH = oh;
        return table.Derive(sid, in d);
    }
}
