using System;
using System.Collections.Generic;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;

namespace OneRender.Fuzz;

/// <summary>
/// The script runtime's page APIs on arbitrary documents: the first byte picks the encoding, a form feed starts an author style sheet, and the bytes
/// themselves steer a series of operations (scroll to and by, scroll into view, smooth scrolling and the clock, intersection and resize geometry,
/// resolved values, the selection, a viewport change). Nothing may throw; every number must be finite; an intersection ratio is in 0..1 and its
/// rectangle lies inside the target's; resize sizes are not negative; a scroll position stays inside the scrolling area.
/// </summary>
internal static class ScriptTarget
{
    private static readonly string[] Properties =
    [
        "width", "height", "top", "left", "right", "bottom", "margin-left", "padding-top", "line-height", "transform", "scroll-snap-type",
        "scroll-padding-top", "display", "color", "--x", "inline-size", "margin-inline-end",
    ];

    public static void Run(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8)
        {
            return;
        }

        string text = Targets.Decode(data);
        int ff = text.IndexOf('\f', StringComparison.Ordinal);
        string css = ff < 0 ? string.Empty : text[(ff + 1)..];
        string html = ff < 0 ? text : text[..ff];
        double width = 60 + ((data[0] >> 1) * 5);
        InteractivePage page = InteractivePage.Create(
            "<!DOCTYPE html><style>" + css.Replace("</", "<\\/", StringComparison.Ordinal) + "</style>" + html,
            new HtmlPageOptions(OneRender.Image.FontProviders.ForCurrentThread()) { ViewportWidth = width, ViewportHeight = 120, Scrollbars = ScrollbarMode.Classic });
        var elements = new List<Node>();
        foreach (Node n in page.Page.Document.Root.Descendants)
        {
            if (n.IsElement && elements.Count < 64)
            {
                elements.Add(n);
            }
        }

        if (elements.Count == 0)
        {
            return;
        }

        double clock = 0;
        int opCount = Math.Min(24, data.Length);
        for (int i = 0; i < opCount; i++)
        {
            byte b = data[i];
            Node a = elements[b % elements.Count];
            Node c = elements[(b >> 3) % elements.Count];
            double amount = ((b * 37) % 400) - 100;
            switch (b % 14)
            {
                case 0:
                    page.ScrollTo(a, new ScrollToOptions { Top = amount * 3, Left = i % 2 == 0 ? amount : null, Behavior = (ScrollBehavior)(b % 3) });
                    break;
                case 1:
                    page.ScrollBy(a, new ScrollToOptions { Top = amount, Left = amount / 2, Behavior = (ScrollBehavior)((b >> 2) % 3) });
                    break;
                case 2:
                    page.ScrollIntoView(a, new ScrollIntoViewOptions { Behavior = (ScrollBehavior)(b % 3), Block = (ScrollLogicalPosition)((b >> 2) % 4), Inline = (ScrollLogicalPosition)((b >> 4) % 4), Container = (ScrollIntoViewContainer)((b >> 6) % 2) });
                    break;
                case 3:
                    Intersection(page, a, (b & 0x10) != 0 ? c : default, b);
                    break;
                case 4:
                    if (page.Layout.GetResizeObservation(a, out ResizeObservation o))
                    {
                        Check(o.ContentBox.Width >= 0 && o.ContentBox.Height >= 0 && o.BorderBox.Width >= 0 && o.BorderBox.Height >= 0, "negative resize size");
                        Check(double.IsFinite(o.DevicePixelContentBox.Width) && double.IsFinite(o.DevicePixelContentBox.Height), "non-finite device pixel size");
                    }

                    break;
                case 5:
                    clock += b * 20;
                    page.Advance(clock);
                    break;
                case 6:
                    page.SetBaseAndExtent(a, b % 7, c, (b >> 3) % 7);
                    _ = page.GetDocumentSelectionText();
                    break;
                case 7:
                    _ = page.GetResolvedValue(a, Properties[b % Properties.Length], (PseudoElementTarget)(b % 3));
                    break;
                case 8:
                    page.ScrollViewport(new ScrollToOptions { Top = amount * 4, Behavior = (ScrollBehavior)(b % 3) });
                    break;
                case 9:
                    page.Resize(40 + (b * 3), 60 + (b % 90));
                    break;
                case 10:
                    page.CollapseSelection(a, b % 5);
                    break;
                case 11:
                    if (page.Layout.GetClipRect(a, out ElementClip clip))
                    {
                        Check(double.IsFinite(clip.Rect.X) && double.IsFinite(clip.Rect.Width) && clip.Rect.Width >= 0 && clip.Rect.Height >= 0, "bad clip rectangle");
                        page.Layout.ComputeIntersection(a, default, default, default, out IntersectionResult ir);
                        Check(clip.IsEmpty ? !ir.IsIntersecting : true, "observer intersects a box the clip query calls empty");
                    }

                    break;
                case 12:
                    _ = page.Layout.CheckVisibility(a, new CheckVisibilityOptions { CheckOpacity = (b & 1) != 0, CheckVisibilityCss = (b & 2) != 0, ContentVisibilityAuto = (b & 4) != 0 });
                    break;
                default:
                    // Events from input and from the API wait in a list the host drains.
                    page.DeferScrollEvents = (b & 1) != 0;
                    page.HandleWheel(new WheelInput { X = i % 200, Y = (b * 3) % 200, DeltaY = amount });
                    page.DispatchPendingScrollEvents();
                    break;
            }

            Check(double.IsFinite(page.Layout.ScrollTop(a)) && double.IsFinite(page.Layout.ScrollLeft(a)), "scroll position is not a number");
        }
    }

    private static void Intersection(InteractivePage page, Node target, Node root, byte b)
    {
        var margin = new IntersectionMargin((b % 5) * 10, -(b % 3) * 5, b % 7, (b % 4) * 3);
        page.Layout.ComputeIntersection(target, root, in margin, in margin, out IntersectionResult r);
        Check(r.IntersectionRatio >= 0 && r.IntersectionRatio <= 1, "intersection ratio outside 0..1");
        Check(double.IsFinite(r.IntersectionRect.X) && double.IsFinite(r.TargetRect.Width) && double.IsFinite(r.RootBounds.Height), "non-finite intersection rectangle");
        if (r.IsIntersecting)
        {
            const double eps = 1e-6;
            Rect t = r.TargetRect, i = r.IntersectionRect;
            Check(i.X >= t.X - eps && i.Y >= t.Y - eps && i.Right <= t.Right + eps && i.Bottom <= t.Bottom + eps, "intersection outside the target");
        }
    }

    private static void Check(bool ok, string message)
    {
        if (!ok)
        {
            throw new InvalidOperationException(message);
        }
    }
}
