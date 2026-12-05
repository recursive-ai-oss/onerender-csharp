using System.Text;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

internal static partial class ShorthandFallbacks
{
    private static readonly PropertyId[] OffsetLonghands =
    [
        PropertyId.OffsetPosition, PropertyId.OffsetPath, PropertyId.OffsetDistance, PropertyId.OffsetRotate, PropertyId.OffsetAnchor,
    ];

    private static bool IsPositionWord(ComponentValue p) =>
        p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.Ident
        && (p.Raw.Equals("left", StringComparison.OrdinalIgnoreCase) || p.Raw.Equals("right", StringComparison.OrdinalIgnoreCase)
            || p.Raw.Equals("top", StringComparison.OrdinalIgnoreCase) || p.Raw.Equals("bottom", StringComparison.OrdinalIgnoreCase)
            || p.Raw.Equals("center", StringComparison.OrdinalIgnoreCase));

    private static bool IsAngleToken(ComponentValue p) =>
        p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.Dimension
        && (p.Token.Value.Equals("deg", StringComparison.OrdinalIgnoreCase) || p.Token.Value.Equals("grad", StringComparison.OrdinalIgnoreCase)
            || p.Token.Value.Equals("rad", StringComparison.OrdinalIgnoreCase) || p.Token.Value.Equals("turn", StringComparison.OrdinalIgnoreCase));

    private static bool IsOffsetWord(ComponentValue p, string word) =>
        p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.Ident && p.Raw.Equals(word, StringComparison.OrdinalIgnoreCase);

    // Motion Path 1 §2.6:
    // [ <'offset-position'>? [ <'offset-path'> [ <'offset-distance'> || <'offset-rotate'> ]? ]? ]! [ / <'offset-anchor'> ]?
    // Each part is handed to the longhand's own parser later; this only decides which tokens belong to which longhand.
    private static bool ExpandOffset(ComponentValueList value, List<(PropertyId, ComponentValueList)> output)
    {
        var main = new List<ComponentValue>();
        var anchor = new List<ComponentValue>();
        bool slash = false;
        foreach (ComponentValue cv in value)
        {
            if (cv.IsWhitespace)
            {
                continue;
            }

            if (IsSlash(cv))
            {
                if (slash)
                {
                    return false;
                }

                slash = true;
                continue;
            }

            if ((slash ? anchor : main).Count >= 64)
            {
                return false;
            }

            (slash ? anchor : main).Add(cv);
        }

        if (main.Count == 0 || (slash && anchor.Count == 0))
        {
            return false;
        }

        int i = 0;
        string position = "initial", path = "initial", distance = "initial", rotate = "initial", anchorText = "initial";

        // offset-position: normal | auto | a <position> of one to four tokens.
        if (IsOffsetWord(main[0], "normal") || IsOffsetWord(main[0], "auto"))
        {
            position = main[0].Raw.ToString();
            i = 1;
        }
        else
        {
            var sb = new StringBuilder();
            int start = i;
            while (i < main.Count && i - start < 4 && (IsPositionWord(main[i]) || (IsLengthLike(main[i]) && !IsAngleToken(main[i]))))
            {
                sb.Append(main[i].Raw).Append(' ');
                i++;
            }

            if (i > start)
            {
                position = sb.ToString();
            }
        }

        // offset-path: none, or a function or url with an optional coord-box on either side.
        int pathStart = i;
        if (i < main.Count && IsOffsetWord(main[i], "none"))
        {
            path = "none";
            i++;
        }
        else
        {
            int taken = 0;
            var sb = new StringBuilder();
            while (i < main.Count && taken < 2 && IsPathPart(main[i]))
            {
                sb.Append(main[i].Raw).Append(' ');
                i++;
                taken++;
            }

            if (taken > 0)
            {
                path = sb.ToString();
            }
        }

        if (path == "initial" && i < main.Count)
        {
            return false;
        }

        // offset-distance || offset-rotate, only after a path.
        bool haveDistance = false, haveRotate = false;
        var rot = new StringBuilder();
        while (i < main.Count)
        {
            ComponentValue p = main[i];
            if (path != "initial" && !haveDistance && IsLengthLike(p) && !IsAngleToken(p))
            {
                distance = p.Raw.ToString();
                haveDistance = true;
                i++;
            }
            else if (path != "initial" && !haveRotate && (IsOffsetWord(p, "auto") || IsOffsetWord(p, "reverse") || IsAngleToken(p)))
            {
                int k = i;
                rot.Clear();
                while (k < main.Count && k - i < 2 && (IsOffsetWord(main[k], "auto") || IsOffsetWord(main[k], "reverse") || IsAngleToken(main[k])))
                {
                    rot.Append(main[k].Raw).Append(' ');
                    k++;
                }

                rotate = rot.ToString();
                haveRotate = true;
                i = k;
            }
            else
            {
                return false;
            }
        }

        if (pathStart == 0 && path == "initial" && position == "initial")
        {
            return false;
        }

        if (slash)
        {
            var sb = new StringBuilder();
            foreach (ComponentValue a in anchor)
            {
                sb.Append(a.Raw).Append(' ');
            }

            anchorText = sb.ToString();
        }

        output.Add((PropertyId.OffsetPosition, Text(position)));
        output.Add((PropertyId.OffsetPath, Text(path)));
        output.Add((PropertyId.OffsetDistance, Text(distance)));
        output.Add((PropertyId.OffsetRotate, Text(rotate)));
        output.Add((PropertyId.OffsetAnchor, Text(anchorText)));
        return true;
    }

    private static bool IsPathPart(ComponentValue p) =>
        (p.Kind == ComponentValueKind.Function && !(p.IsFunctionNamed("calc") || p.IsFunctionNamed("min") || p.IsFunctionNamed("max") || p.IsFunctionNamed("clamp")))
        || (p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.Url)
        || (p.Kind == ComponentValueKind.Token && p.Token.Kind == CssTokenKind.Ident
            && (p.Raw.Equals("border-box", StringComparison.OrdinalIgnoreCase) || p.Raw.Equals("padding-box", StringComparison.OrdinalIgnoreCase)
                || p.Raw.Equals("content-box", StringComparison.OrdinalIgnoreCase) || p.Raw.Equals("fill-box", StringComparison.OrdinalIgnoreCase)
                || p.Raw.Equals("stroke-box", StringComparison.OrdinalIgnoreCase) || p.Raw.Equals("view-box", StringComparison.OrdinalIgnoreCase)
                || p.Raw.Equals("margin-box", StringComparison.OrdinalIgnoreCase)));
}
