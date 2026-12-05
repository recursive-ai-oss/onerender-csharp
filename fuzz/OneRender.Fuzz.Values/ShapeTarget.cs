using System;
using System.Collections.Generic;
using System.Text;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Fuzz;

/// <summary>
/// shape-outside on random floats. The bytes pick floats with basic shapes, boxes, gradients and images (whose alpha grid comes from the
/// input too), shape-margin and shape-image-threshold, and paragraphs that wrap around them. Laying out again into the retained
/// fragment tree and into a fresh one must give identical fragments, and every border box must be finite and not negative.
/// </summary>
internal static class ShapeTarget
{
    // The alpha grid a url() shape gets: its size and bytes come from the input, so the image path sees every shape of mask.
    private sealed class Grid(int w, int h, byte[] alpha) : IResourceResolver
    {
        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
        {
            width = w;
            height = h;
            return true;
        }

        public bool TryGetImageAlpha(ReadOnlySpan<char> address, out int width, out int height, out ReadOnlyMemory<byte> alpha1)
        {
            width = w;
            height = h;
            alpha1 = alpha;
            return !address.StartsWith("missing", StringComparison.Ordinal);
        }
    }

    private static readonly string[] Boxes = ["margin-box", "border-box", "padding-box", "content-box", "half-border-box"];

    private static readonly string[] Props = ["shape-margin", "shape-image-threshold", "width", "height", "margin", "padding", "border-width", "border-radius", "float"];

    private static readonly string[] Values = ["0", "5px", "30px", "100px", "50%", "0.5", "1", "-5px", "200px", "10%", "left", "right", "1e9px", "4px 8px", "none"];

    private static string Num(byte b) => ((b % 41) * 10 - 100).ToString(System.Globalization.CultureInfo.InvariantCulture) + "px";

    private static string ShapeOf(ReadOnlySpan<byte> d)
    {
        byte k = d[0];
        string a = Num(d[1]), b = Num(d[2]), c = Num(d[3]), e = Num(d[4]);
        switch (k % 12)
        {
            case 0: return "circle(" + a + " at " + b + " " + c + ")";
            case 1: return "ellipse(" + a + " " + b + " at " + c + " " + e + ")";
            case 2: return "inset(" + a + " " + b + " " + c + " " + e + " round " + Num(d[5]) + ")";
            case 3: return "polygon(" + a + " " + b + ", " + c + " " + e + ", " + Num(d[5]) + " " + Num(d[6]) + ")";
            case 4: return "polygon(evenodd, " + a + " " + b + ", " + c + " " + e + ", " + Num(d[5]) + " " + Num(d[6]) + ", 0 0)";
            case 5: return "path('M " + a.Replace("px", string.Empty, StringComparison.Ordinal) + " " + b.Replace("px", string.Empty, StringComparison.Ordinal) + " L 100 20 L 40 90 Z')";
            case 6: return Boxes[d[1] % Boxes.Length];
            case 7: return "circle(closest-side) " + Boxes[d[2] % Boxes.Length];
            case 8: return "url(" + ((d[1] & 1) == 0 ? "a.png" : "missing.png") + ")";
            case 9: return "linear-gradient(to " + ((d[1] & 1) == 0 ? "right" : "bottom") + ", black " + (d[2] % 101) + "%, transparent " + (d[3] % 101) + "%)";
            case 10: return "radial-gradient(circle, black " + (d[1] % 101) + "%, transparent " + (d[2] % 101) + "%)";
            default: return "none";
        }
    }

    public static void Run(ReadOnlySpan<byte> data)
    {
        if (data.Length < 12)
        {
            return;
        }

        int gw = 1 + (data[0] % 24), gh = 1 + (data[1] % 24);
        var alpha = new byte[gw * gh];
        for (int i = 0; i < alpha.Length; i++)
        {
            alpha[i] = (byte)(data[2 + (i % 8)] * (1 + (i % 3)));
        }

        var styled = new StyledTree(null, new TreeLimits { MaxNodes = 1 << 12, MaxDepth = 64, MaxTextLength = 1 << 14 }) { Resolver = new Grid(gw, gh, alpha) };
        var boxes = new BoxTree(styled);
        StyledNode root = styled.AddRoot("div", new StyleDeclaration().Set("display", "block"));
        StyleDeclaration decl = new StyleDeclaration().Set("float", "left").Set("width", "100px").Set("height", "80px");
        int floats = 0;
        for (int i = 10; i + 8 < data.Length; i += 8)
        {
            ReadOnlySpan<byte> d = data.Slice(i, 8);
            switch (d[0] & 3)
            {
                case 0:
                    decl.Set("shape-outside", ShapeOf(d.Slice(1)));
                    break;
                case 1:
                    if (floats++ < 64)
                    {
                        styled.AddElement(root, "div", decl);
                    }

                    decl = new StyleDeclaration().Set("float", (d[1] & 1) == 0 ? "left" : "right").Set("width", Num(d[2]).Replace("-", string.Empty, StringComparison.Ordinal)).Set("height", "60px");
                    break;
                case 2:
                {
                    StyledNode p = styled.AddElement(root, "p", new StyleDeclaration().Set("margin", "0").Set("font-size", "16px"));
                    if (!p.IsNull)
                    {
                        styled.AddText(p, "word wrap around the shapes of floats and more words to wrap ".AsSpan(0, 20 + (d[1] % 40)));
                    }

                    break;
                }

                default:
                    decl.Set(Props[d[1] % Props.Length], Values[d[2] % Values.Length]);
                    break;
            }
        }

        styled.AddElement(root, "div", decl);
        boxes.Build();
        double width = 100 + (data[0] * 3);
        var input = new LayoutInput(width, double.NaN, OneRender.Image.FontProviders.ForCurrentThread());
        var engine = new BlockLayoutEngine();
        var fragments = new FragmentTree(boxes);
        engine.Layout(boxes, input, fragments);
        string first = fragments.Dump();
        Check(fragments);
        engine.Layout(boxes, input, fragments);
        if (!string.Equals(first, fragments.Dump(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("laying out again into the retained fragment tree gave different fragments");
        }

        var fresh = new FragmentTree(boxes);
        new BlockLayoutEngine().Layout(boxes, input, fresh);
        if (!string.Equals(first, fresh.Dump(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("a fresh layout gave different fragments");
        }
    }

    private static void Check(FragmentTree f)
    {
        var stack = new Stack<Fragment>();
        if (!f.Root.IsNull)
        {
            stack.Push(f.Root);
        }

        while (stack.Count > 0)
        {
            Fragment x = stack.Pop();
            Rect r = x.BorderBox;
            if (!double.IsFinite(r.X) || !double.IsFinite(r.Y) || !double.IsFinite(r.Width) || !double.IsFinite(r.Height) || r.Width < 0 || r.Height < 0)
            {
                throw new InvalidOperationException("a fragment has a non-finite or negative border box: " + r);
            }

            for (Fragment c = x.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
        }
    }
}
