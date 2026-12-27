using OneRender.Layout;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Interaction;

// scroll-target-group: auto (CSS Overflow 5 section 3.5): an element with it is a scroll marker group whose links are the markers. Each link
// whose href names an element of the page is a marker for that element, and the link that stands for the current scroll target of its container
// matches :target-current (Chrome 155 does this, and generates no ::scroll-marker box for such links).
public sealed partial class InteractivePage
{
    private (Node Anchor, Node Target)[] _groupAnchors = [];
    private HtmlPage? _groupAnchorsPage;
    private Document? _groupAnchorsDocument;

    // The links of every scroll-target-group: auto element, with the element each names. Found again when the page or the edited document changed,
    // not on every animation tick (a restyle in place keeps both, and repainting a page that has none must allocate nothing).
    private (Node Anchor, Node Target)[] TargetGroupAnchors()
    {
        if (ReferenceEquals(_groupAnchorsPage, _page) && ReferenceEquals(_groupAnchorsDocument, _page.Document))
        {
            return _groupAnchors;
        }

        _groupAnchorsPage = _page;
        _groupAnchorsDocument = _page.Document;
        List<(Node, Node)>? found = null; // made only for a page that has such links, since every edit asks
        Document doc = _page.Document;
        DocumentStyles view = CurrentView();
        var styles = new StyleSource(view);
        bool? declared = null;
        for (int i = 0; i < doc.NodeCount; i++)
        {
            Node a = doc.GetNode(i);
            if (!a.IsElement || (!a.TagName.Equals("a", StringComparison.OrdinalIgnoreCase) && !a.TagName.Equals("area", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            string? href = a.GetAttribute("href");
            // InAutoGroup reads the styles of every ancestor, so it is asked only where the property is written at all.
            if (href is not { Length: > 1 } || href[0] != '#' || !(declared ??= Declares(view, "scroll-target-group")) || !InAutoGroup(a, styles))
            {
                continue;
            }

            Node target = doc.GetElementById(Uri.UnescapeDataString(href[1..]));
            if (!target.IsNull)
            {
                (found ??= []).Add((a, target));
            }
        }

        _groupAnchors = found is null ? [] : [.. found];
        return _groupAnchors;
    }

    // Whether a style sheet or a style attribute names a property.
    private static bool Declares(DocumentStyles view, string property)
    {
        if (Mentions(view, property))
        {
            return true;
        }

        Document doc = view.Document;
        for (int i = 0; i < doc.NodeCount; i++)
        {
            Node node = doc.GetNode(i);
            if (node.IsElement && node.GetAttribute("style") is { } style && style.Contains(property, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static bool InAutoGroup(Node anchor, StyleSource styles)
    {
        for (Node e = anchor.FlatParent; e.IsElement; e = e.FlatParent)
        {
            if (styles.GetStyle(styles.Document.GetNode(e.Index)).GetPropertyValue("scroll-target-group").Equals("auto", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // The links that match :target-current now (element indices): for each scroll container, the link of its current target among the group's
    // links whose elements it scrolls.
    private List<int> CurrentGroupAnchors()
    {
        var result = new List<int>();
        (Node Anchor, Node Target)[] all = TargetGroupAnchors();
        if (all.Length == 0)
        {
            return result;
        }

        var byScroller = new Dictionary<int, List<(Node Anchor, Node Target)>>();
        var scrollers = new Dictionary<int, Node>();
        foreach ((Node anchor, Node target) in all)
        {
            Node scroller = ScrollerOf(target);
            if (scroller.IsNull)
            {
                continue;
            }

            if (!byScroller.TryGetValue(scroller.Index, out List<(Node, Node)>? list))
            {
                byScroller[scroller.Index] = list = [];
                scrollers[scroller.Index] = scroller;
            }

            list.Add((anchor, target));
        }

        foreach ((int key, List<(Node Anchor, Node Target)> list) in byScroller)
        {
            Node scroller = scrollers[key];
            if (!ScrollTarget(scroller, out bool viewport, out int fragment))
            {
                continue;
            }

            BoxScrollState(viewport, fragment, out _, out _, out ScrollRange r);
            bool horizontal = r.MaxX > r.MinX && !(r.MaxY > r.MinY);
            Rect port = viewport ? _queries.ViewportRect() : _queries.ScrollportOf(fragment);
            double p0 = horizontal ? port.X : port.Y, p1 = p0 + (horizontal ? port.Width : port.Height);
            int best = -1;
            double bestShare = 0;
            foreach ((Node anchor, Node target) in list)
            {
                Rect t = _queries.GetBoundingClientRect(target);
                double t0 = horizontal ? t.X : t.Y, t1 = t0 + (horizontal ? t.Width : t.Height);
                double shown = Math.Min(t1, p1) - Math.Max(t0, p0);
                double basis = Math.Min(t1 - t0, p1 - p0);
                if (!(shown > 0) || !(basis > 0))
                {
                    continue;
                }

                double share = shown / basis;
                if (share >= 0.5)
                {
                    best = anchor.Index;
                    break;
                }

                if (share > bestShare)
                {
                    bestShare = share;
                    best = anchor.Index;
                }
            }

            if (best >= 0)
            {
                result.Add(best);
            }
        }

        return result;
    }

    // The nearest scroll container above an element, or the document element when the viewport scrolls it.
    private Node ScrollerOf(Node element)
    {
        for (Node e = element.FlatParent; e.IsElement; e = e.FlatParent)
        {
            if (ScrollTarget(e, out _, out _))
            {
                return e;
            }
        }

        Node root = _page.Document.DocumentElement;
        return ScrollTarget(root, out _, out _) ? root : default;
    }
}
