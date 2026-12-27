using System.Runtime.CompilerServices;
using OneRender.Forms;
using OneRender.Interaction;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Selectors;

namespace OneRender.Tree;

// Form controls (HTML §15.5). A control is an ordinary box whose widget size Chrome fixes from the font and attributes. The front end
// states that size as the control's own width, height or minimum height when the author left them auto, and puts the text a control
// shows (a value, a placeholder, the selected option) into the tree as an anonymous text node, so inline layout, baselines, clipping
// and painting of that text need no special cases.
public sealed partial class HtmlFrontEnd
{
    // Set by AddElement for the element it has just added: its children are the control's own insides and are not boxes.
    private bool _noDescend;

    // The form state the user changed (checkedness, a range value, a selection); null when the document's attributes are all there is.
    internal Forms.FormState? Form { get; set; }

    /// <summary>Text of text nodes (by node index) that replaces what the document holds; null for none.</summary>
    internal Dictionary<int, string>? TextOverrides { get; set; }

    /// <summary>Elements (by node index) whose children are replaced by one text node with the string, or by nothing when it is empty; null for none.</summary>
    internal Dictionary<int, string>? ContentOverrides { get; set; }

    private static readonly SelectorList DisabledSelector = SelectorList.Parse(":disabled");
    private static readonly SelectorList CheckedSelector = SelectorList.Parse(":checked");
    private static readonly SelectorList IndeterminateSelector = SelectorList.Parse(":indeterminate");

    private static bool IsHtmlTag(Node element, string tag) => element.Namespace == ElementNamespace.Html && element.LocalName.Equals(tag, StringComparison.Ordinal);

    /// <summary>Which control an element is, for the sizing and painting rules; <see cref="ControlKind.None"/> for everything else.</summary>
    internal static ControlKind Classify(Node element)
    {
        element = DocumentSnapshots.Current(element);
        if (element.Namespace != ElementNamespace.Html)
        {
            return ControlKind.None;
        }

        string tag = element.LocalName;
        switch (tag)
        {
            case "input":
                return FocusRules.TryGetAttribute(element, "type", out ReadOnlySpan<char> type) ? ClassifyInput(type) : ControlKind.TextField;
            case "textarea": return ControlKind.TextArea;
            case "button": return ControlKind.Button;
            case "select":
                return IsListbox(element) ? ControlKind.SelectList : ControlKind.SelectMenu;
            case "progress": return ControlKind.Progress;
            case "meter": return ControlKind.Meter;
            case "fieldset": return ControlKind.Fieldset;
            default: return ControlKind.None;
        }
    }

    // The control an element is on this page: with the iOS theme a list box is a drop-down too, since Safari on iOS shows `multiple` and `size` as a
    // pill that opens the system's list (the listing of options is not drawn).
    private ControlKind ClassifyHere(Node element)
    {
        ControlKind kind = Classify(element);
        return kind == ControlKind.SelectList && FormTheme == FormTheme.Ios ? ControlKind.SelectMenu : kind;
    }

    // The type attribute is compared as a span so that restyling a control (a hover, a ticked box) allocates nothing.
    internal static ControlKind ClassifyInput(ReadOnlySpan<char> type)
    {
        if (type.IsEmpty)
        {
            return ControlKind.TextField;
        }

        if (IsAny(type, "hidden", "image", "file"))
        {
            return ControlKind.None;
        }

        if (type.Equals("color", StringComparison.OrdinalIgnoreCase))
        {
            return ControlKind.None;
        }

        if (TemporalValues.TypeOf(type) != TemporalType.None)
        {
            return ControlKind.Temporal;
        }

        if (type.Equals("checkbox", StringComparison.OrdinalIgnoreCase))
        {
            return ControlKind.Checkbox;
        }

        if (type.Equals("radio", StringComparison.OrdinalIgnoreCase))
        {
            return ControlKind.Radio;
        }

        if (type.Equals("range", StringComparison.OrdinalIgnoreCase))
        {
            return ControlKind.Range;
        }

        if (IsAny(type, "button", "submit", "reset"))
        {
            return ControlKind.ButtonInput;
        }

        return type.Equals("password", StringComparison.OrdinalIgnoreCase) ? ControlKind.Password : ControlKind.TextField;
    }

    private static bool IsAny(ReadOnlySpan<char> value, string a, string b, string c) =>
        value.Equals(a, StringComparison.OrdinalIgnoreCase) || value.Equals(b, StringComparison.OrdinalIgnoreCase) || value.Equals(c, StringComparison.OrdinalIgnoreCase);

    private static bool IsAny(ReadOnlySpan<char> value, string a, string b, string c, string d, string e, string f, string g, string h, string i) =>
        IsAny(value, a, b, c) || IsAny(value, d, e, f) || IsAny(value, g, h, i);

    // HTML §4.10.7: a select with the multiple attribute, or a size attribute above 1, is a list box.
    // Chrome 156 draws `multiple size=1` as a drop-down box (probe: 83 x 19, wide enough for "1 selected"), as the HTML rendering section
    // allows for a select "being rendered as a drop-down box" (§15.5.14).
    private static bool IsListbox(Node select) => ListSize(select) > 1 || (select.HasAttribute("multiple") && ListSize(select) != 1);

    private static int ListSize(Node select)
    {
        string? s = select.GetAttribute("size");
        return s is not null && TryParsePositive(s, out int n) ? n : 0;
    }

    private static bool TryParsePositive(ReadOnlySpan<char> s, out int value)
    {
        s = s.Trim();
        value = 0;
        if (s.IsEmpty || s.Length > 6)
        {
            return false;
        }

        foreach (char c in s)
        {
            if (!char.IsAsciiDigit(c))
            {
                // HTML §2.3.4.1: parsing stops at the first character that is not a digit.
                break;
            }

            value = (value * 10) + (c - '0');
        }

        return value > 0;
    }

    // HTML Standard §15.4.1: an img that failed to load. In line, with an empty alt text it represents nothing: it keeps a box only when both of its
    // dimensions are specified, otherwise it is as wide and as tall as its (absent) content, whatever width or height says on one axis. With an
    // alt text it is a box holding a 16 px icon and the text; the icon is stood for by a 16 px indent of the first line. An inline one is sized
    // by its content, so width and height (not the minimum and maximum sizes) do not apply to it. A block or inline-block one, or a flex or grid
    // item, is an ordinary box: it keeps its sizes and the ratio its size attributes map to, whatever its alt text.
    private StyleId AdjustBrokenImage(Node element, StyleId style, StyleId parentStyle)
    {
        if (IsImageWithoutSource(element, style) || IsImageNotFetched(element, style))
        {
            // It has no natural size (0 by 0), so each dimension is what the style or the size attributes say.
            ComputedValues none = _tree.Styles[style];
            none.BrokenImage = 4;
            return _tree.Styles.Derive(style, in none);
        }

        if (!IsBrokenImage(element, style, out bool hasAlt))
        {
            return style;
        }

        StyleTable table = _tree.Styles;
        ComputedValues v = table[style];
        bool widthGiven = v.Width.Kind != LengthKind.Auto || TryAttributeDimension(element, "width", out _);
        bool heightGiven = v.Height.Kind != LengthKind.Auto || TryAttributeDimension(element, "height", out _);
        bool quirks = _tree.SourceDocument?.Mode == RecursiveAI.OneHtml.QuirksMode.Quirks;
        // A flex or grid item is blockified (CSS Display 3 section 2.7), though its display still reads inline here.
        bool item = !parentStyle.IsNone && table[parentStyle].Display.Inside is InnerDisplay.Flex or InnerDisplay.Grid;
        bool inline = !item && v.Display.IsInlineLevel && v.Display.Inside == InnerDisplay.Flow;
        if (hasAlt)
        {
            v.BrokenImage = 3;
            if (quirks && (widthGiven || heightGiven))
            {
                // HTML rendering §15.4.1: in quirks mode a given dimension makes the image a replaced box of that size; an axis left
                // open takes the other one, the ratio of the icon.
                if (v.Width.IsAuto && v.Height.Kind == LengthKind.Px)
                {
                    v.Width = v.Height;
                }
                else if (v.Height.IsAuto && v.Width.Kind == LengthKind.Px)
                {
                    v.Height = v.Width;
                }
            }

            if (inline)
            {
                v.Display = new DisplayType(OuterDisplay.Inline, InnerDisplay.FlowRoot);
                if (!quirks || !(widthGiven || heightGiven))
                {
                    // In no-quirks mode the alt text is an ordinary inline, which width and height do not apply to (CSS2 §10.3.1,
                    // §10.6.1), nor a ratio. A block keeps them.
                    v.Width = v.Height = Length.Auto;
                    v.AspectRatioAuto = false;
                    v.AspectRatioWidth = v.AspectRatioHeight = 0;
                }
            }

            SetIconHeight(ref v);

            // The icon takes 16 px at the start of the first line of the content, where the text is pushed along by an indent: the lines
            // after the first start at the content edge, as they do beside an inline icon.
            double indent = v.TextIndent.Kind == LengthKind.Px ? v.TextIndent.Value : 0;
            v.TextIndent = Length.FromPx(indent + 16);

            return table.Derive(style, in v);
        }

        // HTML rendering §15.4.1: without alt text a broken image is its own box when both sizes are given, with a 1 px border and the icon
        // when the box is at least 18 px each way. An axis left open is the icon's 16 px if the author wrote no alt attribute at all (an empty
        // alt makes it nothing).
        bool hasSource = NamesAnImage(element);
        bool altAttribute = HasAttributeNamed(element, "alt");
        if (widthGiven && heightGiven)
        {
            if (hasSource)
            {
                v.BrokenImage = 1;
                return table.Derive(style, in v);
            }

            return style;
        }

        if (!quirks && !inline && (altAttribute || hasSource))
        {
            if (altAttribute)
            {
                v.BrokenImage = 5; // an empty box: nothing is drawn
            }
            else
            {
                // The box holds the icon, which is all it has to say.
                v.BrokenImage = 3;
                SetIconHeight(ref v);
                if (v.Width.IsAuto && v.MinWidth.IsAuto && !HasRatio(in v))
                {
                    v.MinWidth = Length.FromPx(16 * v.Zoom);
                }
            }

            return table.Derive(style, in v);
        }

        if (!altAttribute && hasSource)
        {
            if (!quirks && inline)
            {
                // Width and height do not apply to the icon in line, as with alt text.
                v.Width = v.Height = Length.Auto;
            }

            // The icon's own size is the image's natural size (set where the replaced content is made), so contain: size and max sizes still apply.
            v.BrokenImage = 2;
            return table.Derive(style, in v);
        }

        v.Width = Length.FromPx(0);
        v.Height = Length.FromPx(0);
        return table.Derive(style, in v);
    }

    private static bool HasRatio(in ComputedValues v) => v.AspectRatioWidth > 0 && v.AspectRatioHeight > 0;

    // The 16 px icon is the least the content of the box is high. A box with a ratio takes its height from its width instead, and its
    // content still holds it open (CSS Sizing 4 §5.2); a smaller maximum height wins.
    private static void SetIconHeight(ref ComputedValues v)
    {
        double icon = 16 * v.Zoom;
        if (v.Height.IsAuto && v.MinHeight.IsAuto && !HasRatio(in v))
        {
            v.MinHeight = Length.FromPx(v.MaxHeight.Kind == LengthKind.Px ? Math.Min(icon, v.MaxHeight.Value) : icon);
        }
    }

    // HTML §4.8.4.3 and rendering §15.4.1: an img with no source and no alternative text represents nothing and never started loading.
    private bool IsImageWithoutSource(Node element, StyleId style)
    {
        ref readonly ComputedValues v = ref _tree.Styles[style];
        return !v.Display.IsNone && v.ContentImage.Kind == ImageSourceKind.None && AttributeSpan(element, "alt").IsEmpty
            && !NamesAnImage(element)
            && !(_tree.Resolver is not null && _tree.Resolver.TryGetNaturalSize(ReplacedKind.Image, default, out _, out _));
    }

    // An img whose chosen source the host leaves empty shows no image yet, such as a lazy one it has not fetched (HTML §4.8.4.3). An image
    // that did load and has no size of its own is another case: it takes the default size of replaced content.
    private bool IsImageNotFetched(Node element, StyleId style)
    {
        ref readonly ComputedValues v = ref _tree.Styles[style];
        return !v.Display.IsNone && v.ContentImage.Kind == ImageSourceKind.None && ShowsNothing(element);
    }

    private bool ShowsNothing(Node element) =>
        Images is not null && element.LocalName.Equals("img", StringComparison.Ordinal) && Images.TryGetElementSource(element, out string chosen) && chosen.Length == 0;

    // An img whose address the host cannot supply an image for. hasAlt says whether it has non-empty alt text. An img with no alt attribute
    // counts when it names a resource (an absent src is an image that never started loading).
    private bool IsBrokenImage(Node element, StyleId style, out bool hasAlt)
    {
        hasAlt = false;
        bool hasAltAttribute = HasAttributeNamed(element, "alt");
        if (!hasAltAttribute && !NamesAnImage(element))
        {
            return false;
        }

        ref readonly ComputedValues v = ref _tree.Styles[style];
        if (v.Display.IsNone || v.ContentImage.Kind != ImageSourceKind.None)
        {
            return false;
        }

        ReadOnlySpan<char> src = ImageSourceOf(element, ReplacedKind.Image);
        if (_tree.Resolver is not null && _tree.Resolver.TryGetNaturalSize(ReplacedKind.Image, src, out _, out _))
        {
            return false;
        }

        hasAlt = !AttributeSpan(element, "alt").IsEmpty;
        return true;
    }

    // HTML §4.8.4.3: an img names a resource through src, srcset or the choice the host made for it (sizes, picture).
    private bool NamesAnImage(Node element) =>
        !AttributeSpan(element, "src").IsEmpty || !AttributeSpan(element, "srcset").IsEmpty || !ImageSourceOf(element, ReplacedKind.Image).IsEmpty;

    // Attribute reads as spans: GetAttribute makes a string each time, and a rebuild must allocate nothing.
    private static ReadOnlySpan<char> AttributeSpan(Node element, string name) =>
        FocusRules.TryGetAttribute(element, name, out ReadOnlySpan<char> value) ? value : default;

    private static bool TryAttributeDimension(Node element, string name, out double value)
    {
        ReadOnlySpan<char> text = AttributeSpan(element, name);
        value = 0;
        return !text.IsEmpty && TryParseDimension(text, out value);
    }

    private static bool HasAttributeNamed(Node element, string name) => FocusRules.TryGetAttribute(element, name, out _);

    private static bool IsFileInput(Node element) =>
        IsHtmlTag(element, "input") && FocusRules.TryGetAttribute(element, "type", out ReadOnlySpan<char> t) && t.Equals("file", StringComparison.OrdinalIgnoreCase);

    // HTML §15.5.5 (input type=file): an inline-block that clips its content, as wide as its file-selector button and its "No file chosen" label
    // are together. Chrome 156 gives it a content width of 18.96 em (253 px at 13.333 px; 379 at 20 px; 190 at 10 px; the padding and border
    // add to it), whatever the label's own width.
    private StyleId AdjustFileInput(StyleId style)
    {
        StyleTable table = _tree.Styles;
        ComputedValues v = table[style];
        if (v.Display.IsNone)
        {
            return style;
        }

        // A stand-in for auto: an absolutely positioned input with both insets still stretches (CSS Position 3 §5.3, semi-replaced elements).
        // Safari on iOS: about 23.5 em, whatever the label (222 px at 9 px, 372 at 16, 753 at 32, iOS simulator).
        SetContentWidth(ref v, Math.Round(v.FontSize * (FormTheme == FormTheme.Ios ? 23.5 : 18.96), MidpointRounding.AwayFromZero), borderBox: false);

        if (v.OverflowX == OverflowKind.Visible && v.OverflowY == OverflowKind.Visible)
        {
            v.OverflowX = v.OverflowY = OverflowKind.Clip;
        }

        return table.Derive(style, in v);
    }

    private static bool IsColorInput(Node element) =>
        IsHtmlTag(element, "input") && FocusRules.TryGetAttribute(element, "type", out ReadOnlySpan<char> t) && t.Equals("color", StringComparison.OrdinalIgnoreCase);

    // No size of the author's: the value is auto, or the default a user agent sheet may give the input.
    private static bool IsUnsized(Length size, double usual, ComputedStyle? style, string property) =>
        (size.IsAuto || (size.IsPx && size.Value == usual)) && (style is null || !AppearanceDisabling.IsAuthorDeclared(style, property));

    // HTML rendering §15.5 (input type=color): an inline-block button, 50 x 27 px with a 1 px border and 1 px 2 px of padding (Chrome 156 probe), that
    // clips a swatch inside it. The native look is the push button's (#efefef face, #767676 line, 3 px corners); an author border, background or
    // other appearance-disabling property leaves the user agent's plain box (a 1 px black border on #efefef).
    private StyleId AdjustColorInput(Node element, StyleId style, StyleId parentStyle)
    {
        StyleTable table = _tree.Styles;
        ComputedValues v = table[style];
        double z = v.Zoom; // every length here is in zoomed px (CSS Viewport 1 §4)
        if (v.Display.IsNone)
        {
            return style;
        }

        if (v.Appearance == AppearanceKind.Base && !_current.IsNull && _current.GetStyle(element) is { } baseSource)
        {
            // CSS Forms 1 base appearance: a 24 px square with a 1 px currentcolor border and .5em corners, the swatch filling it.
            ApplyBaseAppearance(ref v, ControlKind.Button, baseSource, in table[parentStyle]);
            v.PaddingTop = v.PaddingBottom = v.PaddingLeft = v.PaddingRight = Length.Zero;
            bool ownWidth = IsUnsized(v.Width, 50 * z, baseSource, "width"), ownHeight = IsUnsized(v.Height, 27 * z, baseSource, "height");
            if (ownWidth)
            {
                v.Width = Length.FromPx(24 * z);
            }

            if (ownHeight)
            {
                v.Height = Length.FromPx(24 * z);
            }

            v.WidthIsIntrinsic = ownWidth || v.Width.IsAuto;
            v.HeightIsIntrinsic = ownHeight || v.Height.IsAuto;
            v.Control = ControlKind.ButtonInput;
            v.AppearanceDisabled = true;
            v.NativeFrame = false;
            return table.Derive(style, in v);
        }

        bool author = !_current.IsNull && _current.GetStyle(element) is { } authored && AppearanceDisabling.IsDeclaredByAuthor(authored);
        bool disabledColor = element.Matches(DisabledSelector);
        if (FormTheme == FormTheme.Ios && !author)
        {
            // Safari on iOS: a round 28 px button whose rainbow ring (from the theme's style sheet) holds the chosen color in a white disc.
            v.BoxSizing = BoxSizingKind.BorderBox;
            // The author's size stands; the user agent's 50 x 27 px gives way.
            ComputedStyle? sized = _current.IsNull ? null : _current.GetStyle(element);
            if (IsUnsized(v.Width, 50 * z, sized, "width"))
            {
                v.Width = Length.FromPx(28 * z);
                v.WidthIsIntrinsic = true;
            }

            if (IsUnsized(v.Height, 27 * z, sized, "height"))
            {
                v.Height = Length.FromPx(28 * z);
                v.HeightIsIntrinsic = true;
            }

            v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = 0;
            v.BorderTopStyle = v.BorderRightStyle = v.BorderBottomStyle = v.BorderLeftStyle = BorderStyleKind.None;
            v.Cursor = v.Cursor == CursorKind.Text ? CursorKind.Default : v.Cursor;
            v.Control = ControlKind.ButtonInput;
            v.NativeFrame = false;
            v.ControlState = disabledColor ? ControlStates.Disabled : ControlStates.None;
            return table.Derive(style, in v);
        }

        ComputedStyle? authoredStyle = _current.IsNull ? null : _current.GetStyle(element);
        {
            // The 1 px border is Chrome's own whatever the author did to the background or corners (a styled swatch measured 74 px wide in an 80 px input),
            // and a disabled input keeps it too; only an author border replaces it.
            bool authorBorder = authoredStyle is not null && (AppearanceDisabling.IsAuthorDeclared(authoredStyle, "border-top-width") || AppearanceDisabling.IsAuthorDeclared(authoredStyle, "border-top-style")
                || AppearanceDisabling.IsAuthorDeclared(authoredStyle, "border-left-width") || AppearanceDisabling.IsAuthorDeclared(authoredStyle, "border-left-style"));
            if (!authorBorder && v.BorderLeftWidth != z)
            {
                v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = z;
                v.BorderTopStyle = v.BorderRightStyle = v.BorderBottomStyle = v.BorderLeftStyle = BorderStyleKind.Solid;
                if (!disabledColor)
                {
                    v.BorderTopColor = v.BorderRightColor = v.BorderBottomColor = v.BorderLeftColor = new ColorValue(0, 0, 0, 1);
                }
            }
        }

        if (!author && !disabledColor)
        {
            // Chrome's sheet gives a color input a 1 px black border on #efefef; the plain text-field look must not show through where the
            // family sheet has not caught up.
            v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = z;
            v.BorderTopStyle = v.BorderRightStyle = v.BorderBottomStyle = v.BorderLeftStyle = BorderStyleKind.Solid;
            v.BorderTopColor = v.BorderRightColor = v.BorderBottomColor = v.BorderLeftColor = new ColorValue(0, 0, 0, 1);
            v.BackgroundColor = new ColorValue(239 / 255f, 239 / 255f, 239 / 255f, 1);
        }

        if (v.Cursor == CursorKind.Text && !(authoredStyle is not null && AppearanceDisabling.IsAuthorDeclared(authoredStyle, "cursor")))
        {
            // The text beam is for the inputs one types in; a color input is a button (Chrome 156 reports the default arrow over it).
            v.Cursor = CursorKind.Default;
        }

        // 50 x 27 px outside, whatever the box-sizing, where the author gave no size; a size the author sets back to auto follows from the swatch.
        bool borderBox = v.BoxSizing == BoxSizingKind.BorderBox;
        if (IsVertical(in v) && IsUnsized(v.Width, 50 * z, authoredStyle, "width") && IsUnsized(v.Height, 27 * z, authoredStyle, "height"))
        {
            // The swatch button lies along the line, so a vertical one is 27 px wide and 50 px high.
            v.Width = Length.FromPx(borderBox ? 27 * z : (27 * z) - FormMetrics.Extra(in v, true));
            v.Height = Length.FromPx(borderBox ? 50 * z : (50 * z) - FormMetrics.Extra(in v, false));
            v.WidthIsIntrinsic = v.HeightIsIntrinsic = true;
        }
        else if (IsUnsized(v.Width, 50 * z, authoredStyle, "width"))
        {
            v.Width = Length.FromPx(borderBox ? 50 * z : (50 * z) - FormMetrics.Extra(in v, true));
            v.WidthIsIntrinsic = true;
        }

        if (IsUnsized(v.Height, 27 * z, authoredStyle, "height"))
        {
            v.Height = Length.FromPx(borderBox ? 27 * z : (27 * z) - FormMetrics.Extra(in v, false));
            v.HeightIsIntrinsic = true;
        }

        if (v.Height.Kind == LengthKind.Px && !IsVertical(in v))
        {
            // CSS Flexbox 1 section 8.5: the swatch wrapper is a flex container whose item, the swatch, has no text, so the baseline is the swatch's
            // border-box bottom: the content box's bottom less the wrapper's 4 px of padding (Chrome 156: the baseline of the default 50 x 27 input is
            // 21 px down, 42 px at zoom 2). Without it the input would sit on its bottom margin edge and make the line 4 px too tall.
            double content = FormMetrics.Px(v.Height) - (borderBox ? FormMetrics.Extra(in v, false) : 0);
            v.InnerBaseline = content - (4 * z);
        }

        v.Control = ControlKind.ButtonInput;
        v.AppearanceDisabled = author;
        v.NativeFrame = v.Appearance != AppearanceKind.None && !author;
        v.ControlState = element.Matches(DisabledSelector) ? ControlStates.Disabled : ControlStates.None;
        return table.Derive(style, in v);
    }

    // CSS Forms 1, base appearance: a button, text field or text area drawn as a plain box that inherits its font and color from its parent, with
    // a 1 px currentcolor border, a transparent background and border-box sizing. Buttons add padding (.25em .5em) and .5em corners; fields have
    // no padding. Whatever the author declared stays (the user agent rules sit below the author origin).
    private static void ApplyBaseAppearance(ref ComputedValues v, ControlKind kind, ComputedStyle source, in ComputedValues parent)
    {
        v.AppearanceDisabled = true;
        if (!AppearanceDisabling.IsAuthorDeclared(source, "font-family"))
        {
            v.FontFamily = parent.FontFamily;
        }

        if (!AppearanceDisabling.IsAuthorDeclared(source, "font-size"))
        {
            v.FontSize = parent.FontSize;
        }

        if (!AppearanceDisabling.IsAuthorDeclared(source, "font-weight"))
        {
            v.FontWeight = parent.FontWeight;
        }

        if (!AppearanceDisabling.IsAuthorDeclared(source, "font-style"))
        {
            v.FontStyle = parent.FontStyle;
        }

        if (!AppearanceDisabling.IsAuthorDeclared(source, "color"))
        {
            v.Color = parent.Color;
        }

        if (!AppearanceDisabling.IsAuthorDeclared(source, "box-sizing"))
        {
            v.BoxSizing = BoxSizingKind.BorderBox;
        }

        if (!AppearanceDisabling.IsAuthorDeclared(source, "background-color"))
        {
            v.BackgroundColor = new ColorValue(0, 0, 0, 0);
        }

        if (!AppearanceDisabling.IsAuthorDeclared(source, "border-top-width"))
        {
            v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = 1;
        }

        if (!AppearanceDisabling.IsAuthorDeclared(source, "border-top-style"))
        {
            v.BorderTopStyle = v.BorderRightStyle = v.BorderBottomStyle = v.BorderLeftStyle = BorderStyleKind.Solid;
        }

        if (!AppearanceDisabling.IsAuthorDeclared(source, "border-top-color"))
        {
            v.BorderTopColor = v.BorderRightColor = v.BorderBottomColor = v.BorderLeftColor = ColorValue.CurrentColor;
        }

        bool button = kind is ControlKind.Button or ControlKind.ButtonInput;
        if (kind == ControlKind.TextArea && !AppearanceDisabling.IsAuthorDeclared(source, "resize"))
        {
            // The base text area shows no resize handle.
            v.ResizeNone = true;
        }

        if (!AppearanceDisabling.IsAuthorDeclared(source, "padding-top") && !AppearanceDisabling.IsAuthorDeclared(source, "padding-bottom"))
        {
            v.PaddingTop = v.PaddingBottom = Length.FromPx(button ? v.FontSize / 4 : 0);
        }

        if (!AppearanceDisabling.IsAuthorDeclared(source, "padding-left") && !AppearanceDisabling.IsAuthorDeclared(source, "padding-right"))
        {
            v.PaddingLeft = v.PaddingRight = Length.FromPx(button ? v.FontSize / 2 : 0);
        }

        if (button && !AppearanceDisabling.IsAuthorDeclared(source, "border-top-left-radius"))
        {
            var radius = new CornerRadius(Length.FromPx(v.FontSize / 2), Length.FromPx(v.FontSize / 2));
            v.BorderTopLeftRadius = v.BorderTopRightRadius = v.BorderBottomRightRadius = v.BorderBottomLeftRadius = radius;
        }
    }

    // The wrapper and the swatch in it, styled by ::-webkit-color-swatch-wrapper and ::-webkit-color-swatch (the user agent's rules give the
    // wrapper 4 px 2 px of padding and the swatch a 1 px #777 border; the input's value is the swatch's background colour, over any the author
    // gives it). The base appearance has neither padding nor border of its own.
    private void AddColorInputParts(Node element, int idx)
    {
        StyleTable table = _tree.Styles;
        StyleId owner = _tree.StyleOf(idx);
        bool plain = table[owner].Appearance == AppearanceKind.Base;
        if (FormTheme == FormTheme.Ios && !plain)
        {
            AddIosColorParts(element, idx, owner);
            return;
        }

        if (_current.IsNull
            || _current.GetPseudoStyle(element, PseudoElementKind.WebkitColorSwatchWrapper) is not { } wrapRules
            || _current.GetPseudoStyle(element, PseudoElementKind.WebkitColorSwatch) is not { } swatchRules)
        {
            return;
        }

        ComputedValues w = table[Resolve(wrapRules, owner, true, false)];
        if (plain && !AppearanceDisabling.IsAuthorDeclared(wrapRules, "padding-top"))
        {
            w.PaddingTop = w.PaddingBottom = w.PaddingLeft = w.PaddingRight = Length.Zero;
        }

        int wrap = _tree.NewNode(StyledNodeKind.Element, idx, table.Derive(owner, in w), -1);
        if (wrap < 0)
        {
            return;
        }

        ComputedValues s = table[Resolve(swatchRules, _tree.StyleOf(wrap), true, false)];
        if (plain && !AppearanceDisabling.IsAuthorDeclared(swatchRules, "border-top-width"))
        {
            s.BorderTopWidth = s.BorderRightWidth = s.BorderBottomWidth = s.BorderLeftWidth = 0;
        }

        s.BackgroundColor = ColorOfHex(CurrentColor(element));
        _ = _tree.NewNode(StyledNodeKind.Element, wrap, table.Derive(_tree.StyleOf(wrap), in s), -1);
    }

    // The white disc inside the ring of an iOS color input, 2 px clear of the ring, and the swatch in it, 18 px across.
    private void AddIosColorParts(Node element, int idx, StyleId owner)
    {
        StyleTable table = _tree.Styles;
        double z = table[owner].Zoom;
        StyleId discStyle = table.GetAnonymous(owner, DisplayType.Block);
        ComputedValues w = table[discStyle];
        w.BoxSizing = BoxSizingKind.BorderBox;
        w.Width = Length.FromPx(22 * z);
        w.Height = Length.FromPx(22 * z);
        w.PaddingTop = w.PaddingBottom = w.PaddingLeft = w.PaddingRight = Length.FromPx(2 * z);
        w.BackgroundColor = SystemColors.Canvas(w.DarkScheme, table.SystemColors);
        var disc = new CornerRadius(Length.FromPx(11 * z), Length.FromPx(11 * z));
        w.BorderTopLeftRadius = w.BorderTopRightRadius = w.BorderBottomRightRadius = w.BorderBottomLeftRadius = disc;
        int wrap = _tree.NewNode(StyledNodeKind.Element, idx, table.Derive(discStyle, in w), -1);
        if (wrap < 0)
        {
            return;
        }

        StyleId swatchStyle = table.GetAnonymous(_tree.StyleOf(wrap), DisplayType.Block);
        ComputedValues s = table[swatchStyle];
        s.BoxSizing = BoxSizingKind.BorderBox;
        s.Width = Length.FromPx(18 * z);
        s.Height = Length.FromPx(18 * z);
        s.BackgroundColor = ColorOfHex(CurrentColor(element));
        var round = new CornerRadius(Length.FromPx(9 * z), Length.FromPx(9 * z));
        s.BorderTopLeftRadius = s.BorderTopRightRadius = s.BorderBottomRightRadius = s.BorderBottomLeftRadius = round;
        _ = _tree.NewNode(StyledNodeKind.Element, wrap, table.Derive(swatchStyle, in s), -1);
    }

    // The color of a value that is already sanitized (#rrggbb).
    private static ColorValue ColorOfHex(string value)
    {
        ReadOnlySpan<char> t = value;
        if (t.Length == 7 && t[0] == '#')
        {
            Span<int> c = stackalloc int[3];
            for (int i = 0; i < 3; i++)
            {
                int hi = HexDigit(t[1 + (2 * i)]), lo = HexDigit(t[2 + (2 * i)]);
                if (hi < 0 || lo < 0)
                {
                    return new ColorValue(0, 0, 0, 1);
                }

                c[i] = (hi * 16) + lo;
            }

            return new ColorValue(c[0] / 255f, c[1] / 255f, c[2] / 255f, 1);
        }

        return new ColorValue(0, 0, 0, 1);
    }

    private static int HexDigit(char ch) =>
        ch is >= '0' and <= '9' ? ch - '0' : ch is >= 'a' and <= 'f' ? ch - 'a' + 10 : ch is >= 'A' and <= 'F' ? ch - 'A' + 10 : -1;

    // The file-selector button and the file label inside an input type=file. The button is an anonymous inline-block with the look of a push
    // button (padding 1px 6px, a 2px outset border drawn natively, 4px of margin after it); the label follows it as plain text. Probes on
    // Chrome 156 (docs/forms.md, "File inputs").
    private void AddFileInputParts(Node element, int idx)
    {
        StyleTable table = _tree.Styles;
        StyleId owner = _tree.StyleOf(idx);
        bool disabled = element.Matches(DisabledSelector);
        StyleId anon = table.GetAnonymous(owner, new DisplayType(OuterDisplay.Inline, InnerDisplay.FlowRoot));
        ComputedValues v = table[anon];
        bool dark = v.DarkScheme;
        v.BoxSizing = BoxSizingKind.BorderBox;
        double fz = v.Zoom;
        // As on any button, the line is a normal one whatever the control's own line-height is (observed in Chrome).
        v.LineHeight = Length.Normal;
        v.PaddingTop = v.PaddingBottom = Length.FromPx(fz);
        v.PaddingLeft = v.PaddingRight = Length.FromPx(6 * fz);
        v.MarginRight = Length.FromPx(4 * fz);
        v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = 2 * fz;
        v.BorderTopStyle = v.BorderRightStyle = v.BorderBottomStyle = v.BorderLeftStyle = BorderStyleKind.Outset;
        var line = dark ? new ColorValue(107 / 255f, 107 / 255f, 107 / 255f, 1) : new ColorValue(118 / 255f, 118 / 255f, 118 / 255f, 1);
        v.BorderTopColor = v.BorderRightColor = v.BorderBottomColor = v.BorderLeftColor = line;
        v.BackgroundColor = dark ? new ColorValue(107 / 255f, 107 / 255f, 107 / 255f, 1) : new ColorValue(239 / 255f, 239 / 255f, 239 / 255f, 1);
        v.TextAlign = TextAlignKind.Center;
        v.Color = dark ? new ColorValue(1, 1, 1, 1) : new ColorValue(0, 0, 0, 1);
        if (disabled)
        {
            v.Color = dark ? new ColorValue(1, 1, 1, 0.3f) : new ColorValue(16 / 255f, 16 / 255f, 16 / 255f, 0.3f);
        }

        v.Control = ControlKind.ButtonInput;
        v.ControlState = disabled ? ControlStates.Disabled : ControlStates.None;
        v.NativeFrame = true;
        if (FormTheme == FormTheme.Ios)
        {
            // Safari on iOS: a grey pill 18 px high inside 1 px of space, with 11 px of room each side and no border; the label after it is lowercase.
            double lineHeight = FormMetrics.UsedLineHeight(table.Fonts, in v);
            double room = Math.Max(0, (18 * fz - lineHeight) / 2);
            v.MarginTop = v.MarginBottom = v.MarginLeft = Length.FromPx(fz);
            v.NativeFrame = false;
            v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = 0;
            v.BorderTopStyle = v.BorderRightStyle = v.BorderBottomStyle = v.BorderLeftStyle = BorderStyleKind.None;
            v.PaddingTop = v.PaddingBottom = Length.FromPx(room);
            v.PaddingLeft = v.PaddingRight = Length.FromPx(11 * fz);
            v.MarginRight = Length.FromPx(6 * fz);
            Length pill = Length.FromPx(9 * fz + lineHeight);
            v.BorderTopLeftRadius = v.BorderTopRightRadius = v.BorderBottomRightRadius = v.BorderBottomLeftRadius = new CornerRadius(pill, pill);
            v.BackgroundColor = disabled
                ? (dark ? new ColorValue(0x0f / 255f, 0x0f / 255f, 0x10 / 255f, 1) : new ColorValue(0xf6 / 255f, 0xf6 / 255f, 0xf7 / 255f, 1))
                : (dark ? new ColorValue(0x26 / 255f, 0x26 / 255f, 0x29 / 255f, 1) : new ColorValue(0xe9 / 255f, 0xe9 / 255f, 0xea / 255f, 1));
            v.Color = disabled
                ? (dark ? new ColorValue(235 / 255f, 235 / 255f, 245 / 255f, 0.3f) : new ColorValue(60 / 255f, 60 / 255f, 67 / 255f, 0.3f))
                : (dark ? new ColorValue(1, 1, 1, 1) : new ColorValue(0, 0, 0, 1));
        }

        // CSS Pseudo-Elements 4 section 5: ::file-selector-button styles the button; a background or border the author gives it replaces the native frame.
        if (!_current.IsNull && _current.GetPseudoStyle(element, PseudoElementKind.FileSelectorButton) is { } buttonRules)
        {
            if (AppearanceDisabling.IsDeclaredByAuthor(buttonRules))
            {
                ComputedValues r = table[Resolve(buttonRules, owner, true, false)];
                v.NativeFrame = false;
                v.BackgroundColor = r.BackgroundColor;
                v.Background = r.Background;
                if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "border-top-style") || AppearanceDisabling.IsAuthorDeclared(buttonRules, "border-top-width") || AppearanceDisabling.IsAuthorDeclared(buttonRules, "border-top-color")
                    || AppearanceDisabling.IsAuthorDeclared(buttonRules, "border-left-style") || AppearanceDisabling.IsAuthorDeclared(buttonRules, "border-left-width"))
                {
                    v.BorderTopWidth = r.BorderTopWidth; v.BorderRightWidth = r.BorderRightWidth; v.BorderBottomWidth = r.BorderBottomWidth; v.BorderLeftWidth = r.BorderLeftWidth;
                    v.BorderTopStyle = r.BorderTopStyle; v.BorderRightStyle = r.BorderRightStyle; v.BorderBottomStyle = r.BorderBottomStyle; v.BorderLeftStyle = r.BorderLeftStyle;
                    v.BorderTopColor = r.BorderTopColor; v.BorderRightColor = r.BorderRightColor; v.BorderBottomColor = r.BorderBottomColor; v.BorderLeftColor = r.BorderLeftColor;
                }
            }

            // Padding, the right margin and the font of ::file-selector-button, where the author set them (a 10px 20px padding and a bold 18px font measured
            // as a 142 px wide, 41 px high button in Chrome 156).
            ComputedValues pr = table[Resolve(buttonRules, owner, true, false)];
            if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "padding-top")) { v.PaddingTop = pr.PaddingTop; }
            if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "padding-bottom")) { v.PaddingBottom = pr.PaddingBottom; }
            if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "padding-left")) { v.PaddingLeft = pr.PaddingLeft; }
            if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "padding-right")) { v.PaddingRight = pr.PaddingRight; }
            if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "margin-right")) { v.MarginRight = pr.MarginRight; }
            if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "margin-left")) { v.MarginLeft = pr.MarginLeft; }
            if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "margin-top")) { v.MarginTop = pr.MarginTop; }
            if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "margin-bottom")) { v.MarginBottom = pr.MarginBottom; }
            // line-height is inherited, so only a value that differs from the input's own was set on the button.
            if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "line-height") && !pr.LineHeight.Equals(table[owner].LineHeight)) { v.LineHeight = pr.LineHeight; }
            if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "font-size")) { v.FontSize = pr.FontSize; }
            if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "font-weight")) { v.FontWeight = pr.FontWeight; }
            if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "font-family")) { v.FontFamily = pr.FontFamily; }

            if (AppearanceDisabling.IsAuthorDeclared(buttonRules, "color"))
            {
                v.Color = table[Resolve(buttonRules, owner, true, false)].Color;
            }
        }

        int button = _tree.NewNode(StyledNodeKind.Element, idx, table.Derive(anon, in v), -1);
        if (button >= 0)
        {
            int t = _tree.NewNode(StyledNodeKind.Text, button, table.GetAnonymous(_tree.StyleOf(button), DisplayType.Inline), -1);
            if (t >= 0)
            {
                _tree.SetText(t, element.HasAttribute("multiple") ? "Choose Files" : "Choose File");
            }
        }

        int label = _tree.NewNode(StyledNodeKind.Text, idx, table.GetAnonymous(owner, DisplayType.Inline), -1);
        if (label >= 0)
        {
            // HTML §4.10.5.1.18: the control shows the chosen file's name, or the count when several are chosen.
            Interaction.HostFile[] chosen = Form is not null && Form.TryGetFiles(element, out Interaction.HostFile[] f) ? f : [];
            _tree.SetText(label, chosen.Length == 0 ? (FormTheme == FormTheme.Ios ? "no file selected" : "No file chosen")
                : chosen.Length == 1 ? chosen[0].Name : chosen.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + " files");
        }
    }

    private static bool IsImageInput(Node element) =>
        element.Namespace == ElementNamespace.Html && element.LocalName.Equals("input", StringComparison.Ordinal)
        && AttributeSpan(element, "type").Equals("image", StringComparison.OrdinalIgnoreCase);

    // What an image button with no image says: its alt text, without the attribute its title or value, else Chrome's "Submit".
    private static ReadOnlySpan<char> ImageButtonLabel(Node element)
    {
        if (FocusRules.TryGetAttribute(element, "alt", out ReadOnlySpan<char> alt))
        {
            return alt;
        }

        ReadOnlySpan<char> other = AttributeSpan(element, "title");
        other = other.IsEmpty ? AttributeSpan(element, "value") : other;
        return other.IsEmpty ? "Submit" : other;
    }

    // HTML rendering, images (input type=image): a replaced element whose width and height attributes are presentational hints for its
    // size, also while there is no image to show. One that represents no image is a button holding the alternative text, about a line
    // high and as wide as the text on one line.
    private StyleId AdjustImageInput(Node element, StyleId style)
    {
        StyleTable table = _tree.Styles;
        ComputedValues v = table[style];
        bool changed = false;
        if (v.Width.IsAuto && element.GetAttribute("width") is { } w && TryParsePositive(w, out int pw))
        {
            v.Width = Length.FromPx(pw);
            changed = true;
        }

        if (v.Height.IsAuto && element.GetAttribute("height") is { } h && TryParsePositive(h, out int ph))
        {
            v.Height = Length.FromPx(ph);
            changed = true;
        }

        ReadOnlySpan<char> src = AttributeSpan(element, "src");
        bool shows = v.ContentImage.Kind != ImageSourceKind.None
            || (!src.IsEmpty && _tree.Resolver is not null && _tree.Resolver.TryGetNaturalSize(ReplacedKind.Image, src, out _, out _));
        if (!shows && !v.Display.IsNone)
        {
            if (ImageButtonLabel(element).IsEmpty)
            {
                v.BrokenImage = 4; // an empty alt text: nothing, with no natural size
            }
            else
            {
                // As Chrome draws it: the box of an img's alt text, the 16 px icon before the text, on one line.
                v.BrokenImage = 3;
                v.TextWrapMode = TextWrapModeKind.NoWrap;
                SetIconHeight(ref v);
                v.TextIndent = Length.FromPx((v.TextIndent.Kind == LengthKind.Px ? v.TextIndent.Value : 0) + 16);
                if (v.Display.IsInlineLevel && v.Display.Inside == InnerDisplay.Flow)
                {
                    v.Display = new DisplayType(OuterDisplay.Inline, InnerDisplay.FlowRoot);
                }
            }

            changed = true;
        }

        return changed ? table.Derive(style, in v) : style;
    }

    /// <summary>
    /// Returns the style of a control element with its widget size applied: the used width and height Chrome gives an auto-sized
    /// control (probe tables in <c>docs/forms.md</c>), and for a select the room its inner text needs.
    /// </summary>
    private StyleId AdjustControlStyle(Node element, StyleId style, StyleId parentStyle) =>
        ApplyLinkColors(element, ApplyInert(element, ApplyTopLayer(element, ApplyOpenPicker(element, AdjustWidgetStyle(element, style, parentStyle))), parentStyle), parentStyle);

    // HTML §6.6.3 (inert): an element is inert when it or an ancestor has the inert attribute, or a modal dialog blocks it. The attribute's
    // part follows the tree down through the parent's style; the modal's part is asked of the page.
    private StyleId ApplyInert(Node element, StyleId style, StyleId parentStyle)
    {
        bool attr = (!parentStyle.IsNone && _tree.Styles[parentStyle].InertAttribute) || (element.IsElement && Interaction.FocusRules.HasAttribute(element, "inert"));
        Forms.FormState? form = Form;
        bool blocked = form is { ModalCount: > 0, BlockedByModal: { } blocks } && blocks(element);
        // Read in place: most elements need no change, and copying the whole style row for each of them is the larger cost.
        ref readonly ComputedValues current = ref _tree.Styles[style];
        // CSS UI 4 §6.3: interactivity: inert adds to what the document makes inert; it never takes away.
        bool inert = attr || blocked || current.Ext.InteractivityInert;
        if (current.InertAttribute == attr && current.Inert == inert)
        {
            return style;
        }

        return InertStyle(style, attr, inert);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private StyleId InertStyle(StyleId style, bool attribute, bool inert)
    {
        ComputedValues v = _tree.Styles[style];
        v.InertAttribute = attribute;
        v.Inert = inert;
        return _tree.Styles.Derive(style, in v);
    }

    // HTML §6.12.1 / CSS Position 4 (top layer): a modal dialog or a showing popover paints and hit-tests above the whole page. The host's
    // form state says which elements are in it; the style carries the place so layout, paint and hit testing read it from the box.
    private StyleId ApplyTopLayer(Node element, StyleId style)
    {
        Forms.FormState? form = Form;
        if (form is null || form.TopLayerCount == 0 || form.TopLayerOrderOf is not { } orderOf)
        {
            return style;
        }

        int order = orderOf(element);
        if (order <= 0)
        {
            return style;
        }

        int rank = TopLayerRank.Element(order);
        ref readonly ComputedValues current = ref _tree.Styles[style];
        return current.Display.IsNone || current.TopLayerOrder == rank ? style : TopLayerStyle(style, rank);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private StyleId TopLayerStyle(StyleId style, int rank)
    {
        ComputedValues v = _tree.Styles[style];
        v.TopLayerOrder = rank;
        return _tree.Styles.Derive(style, in v);
    }

    private StyleId AdjustWidgetStyle(Node element, StyleId style, StyleId parentStyle)
    {
        ControlKind kind = ClassifyHere(element);
        if (kind == ControlKind.None)
        {
            if (FocusRules.TryGetAttribute(element, "contenteditable", out ReadOnlySpan<char> editable)
                && (editable.IsEmpty || editable.Equals("true", StringComparison.OrdinalIgnoreCase) || editable.Equals("plaintext-only", StringComparison.OrdinalIgnoreCase)))
            {
                style = EditingHostStyle(style);
            }

            if (IsHtmlTag(element, "option"))
            {
                return AdjustOption(element, style);
            }

            if (IsHtmlTag(element, "img"))
            {
                return AdjustBrokenImage(element, style, parentStyle);
            }

            if ((IsHtmlTag(element, "audio") && !MediaHasControls(element)) || (IsHtmlTag(element, "embed") && element.GetAttribute("src") is not { Length: > 0 } && element.GetAttribute("type") is not { Length: > 0 }))
            {
                // HTML §15.4: audio without controls and embed without an address or a type render nothing; an embed that names a type keeps its box.
                if (!_tree.Styles[style].Display.IsNone)
                {
                    return DisplayNoneStyle(style);
                }
            }

            if (IsImageInput(element))
            {
                return AdjustImageInput(element, style);
            }

            if (IsFileInput(element))
            {
                return AdjustFileInput(style);
            }

            if (IsColorInput(element))
            {
                return AdjustColorInput(element, style, parentStyle);
            }

            // HTML §15.3.13: a floated or absolutely positioned legend is out of flow, so it is not the rendered legend.
            return IsRenderedLegend(_current, element) && !_tree.Styles[style].IsOutOfFlow ? AdjustLegend(style, parentStyle, !IsHtmlTag(element.Parent, "fieldset")) : style;
        }

        return AdjustControl(element, kind, style, parentStyle);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private StyleId EditingHostStyle(StyleId style)
    {
        ComputedValues v = _tree.Styles[style];
        v.EditingHost = true;
        return _tree.Styles.Derive(style, in v);
    }

    // Apart from AdjustWidgetStyle, which most elements leave without a control's large values to clear.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private StyleId AdjustControl(Node element, ControlKind kind, StyleId style, StyleId parentStyle)
    {
        StyleTable table = _tree.Styles;
        ComputedValues v = table[style];
        if (v.Display.IsNone)
        {
            return style;
        }

        Layout.IFontProvider? fonts = table.Fonts;
        bool borderBox = v.BoxSizing == BoxSizingKind.BorderBox;
        if (kind is ControlKind.TextField or ControlKind.Password or ControlKind.Temporal or ControlKind.ButtonInput or ControlKind.Button or ControlKind.TextArea or ControlKind.SelectList or ControlKind.SelectMenu or ControlKind.Progress or ControlKind.Meter
            && !_current.IsNull && _current.GetStyle(element) is { } authored && AppearanceDisabling.IsDeclaredByAuthor(authored))
        {
            v.AppearanceDisabled = true;
        }

        if (v.Appearance == AppearanceKind.Base && kind is ControlKind.TextField or ControlKind.Password or ControlKind.ButtonInput or ControlKind.Button or ControlKind.TextArea
            && !_current.IsNull && _current.GetStyle(element) is { } baseSource)
        {
            ApplyBaseAppearance(ref v, kind, baseSource, in table[parentStyle]);
            borderBox = v.BoxSizing == BoxSizingKind.BorderBox;
        }

        if (v.Appearance == AppearanceKind.Base && kind is ControlKind.Progress or ControlKind.Meter)
        {
            // CSS Forms 1 base appearance: the bar is a track holding a fill (see AddBaseBarParts); the progress element is as wide as its container and
            // as high as its track, the meter keeps its own size.
            v.AppearanceDisabled = true;
            if (!_current.IsNull && _current.GetStyle(element) is { } barSource)
            {
                if (!AppearanceDisabling.IsAuthorDeclared(barSource, "width") && !AppearanceDisabling.IsAuthorDeclared(barSource, "inline-size"))
                {
                    v.Width = Length.FromPercent(100);
                }

                if (!AppearanceDisabling.IsAuthorDeclared(barSource, "height") && !AppearanceDisabling.IsAuthorDeclared(barSource, "block-size"))
                {
                    v.Height = Length.Auto;
                }
            }
        }

        bool native = v.Appearance != AppearanceKind.None && (!v.AppearanceDisabled || kind == ControlKind.SelectMenu);
        switch (kind)
        {
            case ControlKind.TextField:
            case ControlKind.Password:
            {
                int size = 20;
                string? sa = element.GetAttribute("size");
                if (sa is not null && TryParsePositive(sa, out int n))
                {
                    size = n;
                }

                IosFieldPadding(element, ref v);
                double line = FormMetrics.UsedLineHeight(fonts, in v);
                double fieldWidth = FormMetrics.TextFieldWidth(fonts, in v, size, FormTheme == FormTheme.Ios);
                if (kind == ControlKind.TextField && string.Equals(element.GetAttribute("type"), "number", StringComparison.OrdinalIgnoreCase)
                    && FormValues.NumberFieldCharacters(element.GetAttribute("min"), element.GetAttribute("max"), element.GetAttribute("step")) is int chars and > 0)
                {
                    // A number input with a range is sized for the widest bound plus its spin button (15 px), not for 20 characters (measured from Chrome).
                    fieldWidth = FormMetrics.TextFieldWidth(fonts, in v, chars, FormTheme == FormTheme.Ios) + 15;
                }

                SetContentWidth(ref v, fieldWidth, borderBox);
                // The inner editor gives a text field its height whatever min-height says, and the box still stretches in a grid or flex line.
                SetContentHeight(ref v, line, borderBox, stretchable: true);
                SingleLine(ref v);
                CenterVertically(ref v, line, borderBox);
                break;
            }

            case ControlKind.Temporal:
                AdjustTemporal(element, ref v, fonts, borderBox, TemporalInputs.TypeOf(element));
                break;
            case ControlKind.ButtonInput:
                // While it keeps the native look, a button input takes no line-height (observed in Chrome).
                if (native)
                {
                    v.LineHeight = Length.Normal;
                }

                // The line a button keeps when its value is empty is content height: a specified height overrides it.
                if (v.MinHeight.IsAuto && v.Height.IsAuto)
                {
                    v.MinHeight = Length.FromPx(FormMetrics.UsedLineHeight(fonts, in v) + (borderBox ? FormMetrics.Extra(in v, false) : 0));
                }

                SingleLine(ref v);
                CenterVertically(ref v, FormMetrics.UsedLineHeight(fonts, in v), borderBox);
                break;
            case ControlKind.Button:
                // HTML §15.5.2: the button's anonymous content box takes the button's inner display type, so a flex or grid button
                // aligns its children by align-items and align-content, not by the centring a block-flow button gets.
                // What is in a button, generated content included, is centred by layout once its height is known.
                if (v.Display.Inside is InnerDisplay.Flex or InnerDisplay.Grid or InnerDisplay.GridLanes && v.Display.IsBlockLevel && v.Width.IsAuto)
                {
                    // HTML §15.5.2: a button whose inline-size is auto takes the fit-content inline size, also as a block-level flex or grid container.
                    v.Width = new Length(LengthKind.FitContent, 0);
                }

                break;
            case ControlKind.Checkbox:
            case ControlKind.Radio:
                // Only appearance: none takes the widget away: an author's border or background leaves it, and padding never applies to it
                // (observed in Chrome).
                if (v.Appearance != AppearanceKind.None)
                {
                    // Grid 2 §6.2 / Box Alignment 3 §6.2: with an auto height the box stretches like any item whose natural size is not a ratio.
                    v.PaddingTop = v.PaddingRight = v.PaddingBottom = v.PaddingLeft = Length.Zero;
                    v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = 0;
                    bool autoSize = v.Height.IsAuto;
                    SetContentWidth(ref v, 13 * v.Zoom, borderBox);
                    SetContentHeight(ref v, 13 * v.Zoom, borderBox);
                    v.HeightIsIntrinsic = autoSize;
                    v.BaselineAtBorderEdge = true;
                }
                else if (v.Width.IsAuto && v.Display.IsBlockLevel)
                {
                    // A field's automatic width is its content's, also as a block; a plain checkbox has none.
                    v.Width = new Length(LengthKind.FitContent, 0);
                }

                break;
            case ControlKind.Range:
            {
                // Probe (Chrome 156): a range is 129 px wide with either appearance, and as high as its track, which is as high as its thumb
                // unless the author sizes it; its parts are boxes inside it (HtmlFrontEnd.Range.cs).
                if (v.WritingMode != WritingModeKind.HorizontalTb)
                {
                    // HTML rendering, range: the slider runs along the inline axis, so in a vertical writing mode it is 129 px high and as
                    // wide as its track.
                    SetInlineHeight(ref v, 129 * v.Zoom, borderBox);
                    if (!v.Width.IsAuto)
                    {
                        SetPhysicalWidth(ref v, 16 * v.Zoom, borderBox);
                    }

                    v.BaselineAtBorderEdge = true;
                    break;
                }

                SetContentWidth(ref v, 129 * v.Zoom, borderBox);
                bool autoHeight = v.Height.IsAuto;
                if (!autoHeight)
                {
                    SetContentHeight(ref v, 16 * v.Zoom, borderBox);
                }
                else if (!Forms.DataLists.ListOf(element).IsNull)
                {
                    // HTML §4.10.5.1.13: a range whose list names a datalist has room for tick marks, 22 px high in Chrome 156 (the datalist may be empty).
                    SetContentHeight(ref v, 22 * v.Zoom, borderBox, stretchable: true);
                }

                // Probe (Chrome 156, grid and flex stretch of a range): a slider fills the stretched area and centers its track in it.
                v.HeightIsIntrinsic = autoHeight;
                // Probe (Chrome 156): the baseline is the bottom border edge with either appearance.
                v.BaselineAtBorderEdge = true;

                break;
            }
            case ControlKind.TextArea:
            {
                int cols = 20, rows = 2;
                string? ca = element.GetAttribute("cols");
                if (ca is not null && TryParsePositive(ca, out int c))
                {
                    cols = c;
                }

                string? ra = element.GetAttribute("rows");
                if (ra is not null && TryParsePositive(ra, out int r))
                {
                    rows = r;
                }

                // CSS UI 4 §6.1: with resize: none the textarea has no resize handle. A textarea nobody declared resize for keeps its default handle.
                v.ResizeNone |= !_current.IsNull && _current.GetStyle(element) is { } cs && cs.IsDeclared("resize") && string.Equals(cs.GetComputedValue("resize"), "none", StringComparison.Ordinal);
                bool bar = v.OverflowY is OverflowKind.Auto or OverflowKind.Scroll;
                IosFieldPadding(element, ref v);
                SetContentWidth(ref v, FormMetrics.TextAreaWidth(fonts, in v, cols, bar, FormTheme == FormTheme.Ios), borderBox);
                SetContentHeight(ref v, rows * FormMetrics.UsedLineHeight(fonts, in v), borderBox, stretchable: true);
                break;
            }

            case ControlKind.SelectMenu:
                AdjustMenulist(element, ref v, fonts, borderBox, native);
                if (Form is not null && Form.IsOpen(element))
                {
                    // The popup is positioned against the select and must not be clipped by it.
                    if (v.Position == PositionKind.Static)
                    {
                        v.Position = PositionKind.Relative;
                    }

                    v.OverflowX = OverflowKind.Visible;
                    v.OverflowY = OverflowKind.Visible;
                }

                break;
            case ControlKind.SelectList:
            {
                int rows = ListSize(element);
                if (rows < 1)
                {
                    rows = 4; // HTML §15.5.14: a multiple select without a size shows four rows.
                }

                // Probe: a row is the larger of the line and 1.2em, plus the 1 px under each option's text; an empty list's rows have no extra.
                double row = Math.Max(FormMetrics.LineSpacing(fonts, in v, withGap: true), Math.Floor(1.2 * v.FontSize * 64) / 64);
                SetContentHeight(ref v, rows * (row + (!HasRenderedOption(element) || v.HasSizeContainment ? 0 : 1)), borderBox, stretchable: true);
                if (IsVertical(in v))
                {
                    // The rows stack along the block axis, which is the horizontal one here, so that is where the list scrolls.
                    (v.OverflowX, v.OverflowY) = (v.OverflowY, v.OverflowX);
                }

                break;
            }
        }

        StampControl(element, kind, ref v);
        if (kind is ControlKind.TextField or ControlKind.Password or ControlKind.ButtonInput or ControlKind.SelectMenu or ControlKind.Temporal)
        {
            v.InnerBaseline = InnerBaselineOf(fonts, in v, kind == ControlKind.SelectMenu && (native || !HasLineHeight(in v)));
        }

        return table.Derive(style, in v);
    }

    // What the native look of a control depends on, from its attributes and the state the user changed (HTML §4.10.5.1 and §4.10.13-14).
    private void StampControl(Node element, ControlKind kind, ref ComputedValues v)
    {
        v.Control = kind;
        ControlStates st = ControlStates.None;
        if (element.Matches(DisabledSelector))
        {
            st |= ControlStates.Disabled;
        }

        if (element.HasAttribute("readonly"))
        {
            st |= ControlStates.ReadOnly;
        }

        v.ControlFraction = 0;
        switch (kind)
        {
            case ControlKind.TextField when FormTheme == FormTheme.Ios && string.Equals(element.GetAttribute("type"), "search", StringComparison.OrdinalIgnoreCase):
                // The painter draws a magnifier at the start of an iOS search field; this marks the field.
                v.ControlFraction = 1;
                break;
            case ControlKind.SelectMenu when FormTheme == FormTheme.Ios && element.HasAttribute("multiple"):
                // The painter draws three dots in place of the chevrons of a multiple drop-down.
                v.ControlFraction = 1;
                break;
            case ControlKind.Checkbox:
            case ControlKind.Radio:
                if (Form is not null && Form.TryGetChecked(element, out bool on) ? on : element.Matches(CheckedSelector))
                {
                    st |= ControlStates.Checked;
                }

                if (kind == ControlKind.Checkbox && Form is not null && Form.IsIndeterminate(element))
                {
                    st |= ControlStates.Indeterminate;
                }

                break;
            case ControlKind.Range:
                v.ControlFraction = Form is not null && Form.TryGetRangeValue(element, out double rv)
                    ? FormValues.RangeSpec.From(element.GetAttribute("min"), element.GetAttribute("max"), element.GetAttribute("step")).Fraction(rv)
                    : FormValues.RangeFraction(element.GetAttribute("value"), element.GetAttribute("min"), element.GetAttribute("max"), element.GetAttribute("step"));
                break;
            case ControlKind.Progress:
                v.ControlFraction = FormValues.ProgressFraction(element.GetAttribute("value"), element.GetAttribute("max"));
                if (double.IsNaN(v.ControlFraction))
                {
                    st |= ControlStates.Indeterminate;
                    v.ControlFraction = 0;
                }

                break;
            case ControlKind.Meter:
                v.ControlFraction = FormValues.MeterFraction(element.GetAttribute("value"), element.GetAttribute("min"), element.GetAttribute("max"), element.GetAttribute("low"), element.GetAttribute("high"), element.GetAttribute("optimum"), out FormValues.MeterRegion region);
                st |= region == FormValues.MeterRegion.Suboptimum ? ControlStates.MeterSuboptimum : region == FormValues.MeterRegion.EvenLessGood ? ControlStates.MeterBad : ControlStates.None;
                break;
        }

        if (Form is not null && Form.IsOpen(element))
        {
            st |= ControlStates.Open;
        }

        v.ControlState = st;
    }

    // A selected option of a list box shows the selection color (Chrome: #cecece light, #545454 dark, while the list is unfocused); the option of an open
    // drop-down that is highlighted is drawn in the highlight colors.
    private StyleId AdjustOption(Node option, StyleId style)
    {
        Node select = option.Parent;
        if (!select.IsNull && IsHtmlTag(select, "optgroup"))
        {
            select = select.Parent;
        }

        if (select.IsNull || !IsHtmlTag(select, "select"))
        {
            return style;
        }

        bool selectedInList = IsListbox(select) && IsOptionSelected(option);
        bool highlighted = Form is not null && Form.IsOpen(select) && Form.IsHighlighted(option);
        if (!selectedInList && !highlighted)
        {
            return style;
        }

        StyleTable table = _tree.Styles;
        ComputedValues v = table[style];
        v.Control = ControlKind.Option;
        v.ControlState = ControlStates.Checked;
        if (highlighted)
        {
            // The popup is drawn by us (a native window in Chrome): the light highlight is the accent with white text, the dark one the dark
            // scheme's selected-item pair (the colors Chrome gives a focused list box's selection under that scheme).
            v.BackgroundColor = v.DarkScheme ? new ColorValue(153 / 255f, 200 / 255f, 1f, 1) : new ColorValue(0, 117 / 255f, 1f, 1);
            v.Color = v.DarkScheme ? new ColorValue(59 / 255f, 59 / 255f, 59 / 255f, 1) : new ColorValue(1, 1, 1, 1);
        }
        else if (v.BackgroundColor.A == 0)
        {
            // Probe: the selected option of an unfocused list is #cecece (light) or #545454 (dark); in a disabled list #dcdcdc or #404040.
            bool disabledList = select.HasAttribute("disabled");
            int g = v.DarkScheme ? (disabledList ? 64 : 84) : (disabledList ? 220 : 206);
            v.BackgroundColor = new ColorValue(g / 255f, g / 255f, g / 255f, 1);
        }

        return table.Derive(style, in v);
    }

    private bool IsOptionSelected(Node option) => Form is not null && Form.TryGetSelected(option, out bool on) ? on : option.HasAttribute("selected");

    // HTML §15.3.13: a fieldset's rendered legend is not part of the fieldset's own layout (a grid or flex container lays out only the
    // content that follows it), so for `display: grid | flex` the fieldset becomes a block and everything but the legend goes into an
    // anonymous box that carries the original display and its flex or grid properties. Probe: a grid fieldset's first row starts after the
    // legend and the fieldset's padding, with no grid gap between them (daisyUI's fieldset; docs/forms.md).
    private readonly Dictionary<int, int> _fieldsetOrig = [];
    private readonly Dictionary<int, int> _wrapperOf = [];

    private StyleId SplitFieldset(Node element, int idx, StyleId style)
    {
        if (!IsHtmlTag(element, "fieldset"))
        {
            return style;
        }

        return SplitFieldsetBox(idx, style);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private StyleId SplitFieldsetBox(int idx, StyleId style)
    {
        StyleTable table = _tree.Styles;
        ComputedValues v = table[style];
        // A subgrid fieldset keeps its own grid: the parent grid's tracks reach its items only through the fieldset itself (Grid 2 §9).
        if (v.Display.IsNone || v.Display.Inside is not (InnerDisplay.Flex or InnerDisplay.Grid or InnerDisplay.GridLanes) || v.GridTemplateRows.IsSubgrid || v.GridTemplateColumns.IsSubgrid)
        {
            _fieldsetOrig.Remove(idx);
            return style;
        }

        _fieldsetOrig[idx] = style.Index;
        v.Display = new DisplayType(v.Display.Outside, InnerDisplay.Flow);
        return table.Derive(style, in v);
    }

    // A restyle may leave the fieldset's own style as it was while the content box's changed. A content box that comes or goes needs the
    // page built again.
    private void NoteFieldsetSplit(StyledTree tree, int node, bool wasSplit, int splitFrom)
    {
        bool split = _fieldsetOrig.TryGetValue(node, out int now);
        if (split != wasSplit)
        {
            _generatedStale |= tree.FirstChildOf(node) >= 0;
        }
        else if (split && now != splitFrom)
        {
            for (int c = tree.FirstChildOf(node); c >= 0; c = tree.NextSiblingOf(c))
            {
                if (_wrapperOf.ContainsKey(c))
                {
                    tree.MarkStyleDirty(c);
                }
            }
        }
    }

    // The content box's style: what the fieldset inherits, with the fieldset's own display and the properties that arrange its children.
    private StyleId FieldsetContentStyle(StyleId fieldsetStyle, int fieldset)
    {
        StyleTable table = _tree.Styles;
        if (!_fieldsetOrig.TryGetValue(fieldset, out int origIndex))
        {
            return fieldsetStyle;
        }

        ComputedValues o = table[new StyleId(origIndex)];
        StyleId anon = table.GetAnonymous(fieldsetStyle, new DisplayType(OuterDisplay.Block, o.Display.Inside));
        ComputedValues v = table[anon];
        v.FlexDirection = o.FlexDirection;
        v.FlexWrap = o.FlexWrap;
        v.JustifyContent = o.JustifyContent;
        v.JustifyContentOverflow = o.JustifyContentOverflow;
        v.AlignContent = o.AlignContent;
        v.AlignContentOverflow = o.AlignContentOverflow;
        v.AlignItems = o.AlignItems;
        v.AlignItemsOverflow = o.AlignItemsOverflow;
        v.JustifyItems = o.JustifyItems;
        v.JustifyItemsOverflow = o.JustifyItemsOverflow;
        v.RowGap = o.RowGap;
        v.ColumnGap = o.ColumnGap;
        v.GridTemplateColumns = o.GridTemplateColumns;
        v.GridTemplateRows = o.GridTemplateRows;
        v.GridTemplateAreas = o.GridTemplateAreas;
        v.GridAutoColumns = o.GridAutoColumns;
        v.GridAutoRows = o.GridAutoRows;
        v.GridAutoFlow = o.GridAutoFlow;
        v.GridAutoFlowDense = o.GridAutoFlowDense;
        return table.Derive(anon, in v);
    }

    private int EnsureFieldsetContent(ref Frame f)
    {
        if (f.Wrap < 0)
        {
            StyleId s = FieldsetContentStyle(_tree.StyleOf(f.Fieldset), f.Fieldset);
            f.Wrap = _tree.NewNode(StyledNodeKind.Element, f.Fieldset, s, -1);
            if (f.Wrap >= 0)
            {
                _wrapperOf[f.Wrap] = f.Fieldset;
            }
        }

        return f.Wrap >= 0 ? f.Wrap : f.Fieldset;
    }

    // The list of an open drop-down: a box under the select, as wide as it and above everything else of its stacking context. Its
    // children are the select's options. Chrome draws this list in a native window that screenshots do not capture, so its look is
    // ours (docs/forms.md).
    private int _popupParent = -1;

    private int AddSelectPopup(Node select, int idx)
    {
        StyleTable table = _tree.Styles;
        StyleId owner = _tree.StyleOf(idx);
        StyleId anon = table.GetAnonymous(owner, new DisplayType(OuterDisplay.Block, InnerDisplay.Flow));
        ComputedValues v = table[anon];
        v.Position = PositionKind.Absolute;
        v.Left = Length.FromPx(-1);
        v.Right = Length.FromPx(-1);
        if (Form is not null && Form.PopupAbove)
        {
            // HTML §15.5.14: a list that does not fit below the control opens above it.
            v.Top = Length.Auto;
            v.Bottom = Length.FromPercent(100);
            v.MarginBottom = Length.FromPx(1);
        }
        else
        {
            v.Top = Length.FromPercent(100);
            v.MarginTop = Length.FromPx(1);
        }

        v.BoxSizing = BoxSizingKind.BorderBox;
        v.ZIndexAuto = false;
        v.ZIndex = int.MaxValue;
        v.BackgroundColor = v.DarkScheme ? new ColorValue(59 / 255f, 59 / 255f, 59 / 255f, 1) : new ColorValue(1, 1, 1, 1);
        var line = v.DarkScheme ? new ColorValue(133 / 255f, 133 / 255f, 133 / 255f, 1) : new ColorValue(118 / 255f, 118 / 255f, 118 / 255f, 1);
        v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = 1;
        v.BorderTopStyle = v.BorderRightStyle = v.BorderBottomStyle = v.BorderLeftStyle = BorderStyleKind.Solid;
        v.BorderTopColor = v.BorderRightColor = v.BorderBottomColor = v.BorderLeftColor = line;
        v.MaxHeight = Length.FromPx(300);
        v.OverflowY = OverflowKind.Auto;
        v.Control = ControlKind.SelectPopup;
        int popup = _tree.NewNode(StyledNodeKind.Element, idx, table.Derive(anon, in v), -1);
        _popupParent = popup;
        return popup;
    }

    /// <summary>Puts the text a control shows after a state change into its anonymous text node (a drop-down shows the selected option).</summary>
    internal void RefreshContent(Node element, int idx)
    {
        element = DocumentSnapshots.Current(element);
        ControlKind kind = ClassifyHere(element);
        if (kind is ControlKind.TextField or ControlKind.Password or ControlKind.TextArea)
        {
            RefreshFieldText(element, idx);
            return;
        }

        if (kind != ControlKind.SelectMenu)
        {
            return;
        }

        Node o = SelectedOption(element);
        string text = o.IsNull ? string.Empty : OptionLabel(o);
        for (int c = _tree.FirstChildOf(idx); c >= 0; c = _tree.NextSiblingOf(c))
        {
            if ((StyledNodeKind)_tree.KindOf(c) == StyledNodeKind.Text)
            {
                // The public overload records the change, so layout runs again for the new label (the one by index is for building).
                _tree.SetText(_tree.Make(c), text);
                return;
            }
        }
    }

    /// <summary>
    /// Writes what a one-line text field shows into the text nodes it was built with: the editing text when there is an editing session,
    /// else the value attribute, and the placeholder only while that is empty.
    /// </summary>
    internal void RefreshFieldText(Node element, int idx)
    {
        element = DocumentSnapshots.Current(element);
        ControlKind kind = Classify(element);
        TextEditSession? session = null;
        Form?.TryGetText(element, out session);
        string value = session is null ? InitialValue(element, kind) : string.Empty;
        ReadOnlySpan<char> shown = session is not null ? session.Display
            : kind == ControlKind.Password ? new string(FormTheme == FormTheme.Ios ? '\u25CF' : '\u2022', value.Length) : value;
        bool placeholderNext = false;
        for (int c = _tree.FirstChildOf(idx); c >= 0; c = _tree.NextSiblingOf(c))
        {
            if ((StyledNodeKind)_tree.KindOf(c) != StyledNodeKind.Text)
            {
                continue;
            }

            if (placeholderNext)
            {
                _tree.SetText(_tree.Make(c), shown.IsEmpty ? PlaceholderOf(element, kind) : string.Empty);
                return;
            }

            _tree.SetText(_tree.Make(c), shown);
            if (PlaceholderOf(element, kind).Length == 0)
            {
                return;
            }

            placeholderNext = true;
        }
    }

    // The baseline of a line of the control's text, from the top of its content box: the rounded ascent, moved by half the difference
    // between the used line height and the face's line spacing. Probe: 12 px below the content top for Arial 13.33 px (input baseline 15).
    private static double InnerBaselineOf(Layout.IFontProvider? fonts, in ComputedValues v, bool menulist)
    {
        if (fonts is null)
        {
            return double.NaN;
        }

        double asc = FormMetrics.Round(fonts.GetMetrics(in v).Ascent);
        double natural = FormMetrics.LineSpacing(fonts, in v, withGap: !menulist);
        double used = menulist ? natural : FormMetrics.UsedLineHeight(fonts, in v);
        return asc + ((used - natural) / 2);
    }

    // HTML §15.3.13: the first legend child of a fieldset is the rendered legend. It sits over the fieldset's top border, so its box starts
    // at the fieldset's border edge and the fieldset's own padding comes after it. In flow terms: the legend's top margin cancels the
    // fieldset's top border and padding, and the padding comes back as `LegendGap`, space after the legend that does not collapse with the next box's margin. Probe: a fieldset with a 18 px legend and 18 px of
    // content is 53.59 px tall (18 + 5.6 + 18 + 10 + 2), with the legend at the fieldset's top and 24 px from its left edge.
    private StyleId AdjustLegend(StyleId style, StyleId parentStyle, bool throughContents)
    {
        StyleTable table = _tree.Styles;
        ComputedValues p = table[parentStyle];
        if (p.SkipsContents)
        {
            // Containment 2 section 3.2: the legend is among the skipped contents, so the fieldset is sized and drawn as an empty one.
            return style;
        }

        ComputedValues v = table[style];
        double pad = FormMetrics.Px(p.PaddingTop);
        v.MarginTop = Length.FromPx(-(p.BorderTopWidth + pad));
        v.LegendGap = pad;
        v.Control = ControlKind.Legend;
        if (throughContents && v.Width.Kind == LengthKind.Auto)
        {
            // The user agent sheet gives a fieldset's own legend child a fit-content width; the one inside display: contents elements is the same box.
            v.Width = new Length(LengthKind.FitContent, 0);
        }

        return table.Derive(style, in v);
    }

    // HTML §15.3.13: the rendered legend must be in flow; a floated or absolutely positioned legend is laid out as any other box.
    private static bool IsFlowLegend(StyleSource styles, Node element)
    {
        if (!IsRenderedLegend(styles, element))
        {
            return false;
        }

        ComputedStyle cs = styles.GetStyle(element);
        return !(Declared(cs, "float", "none") || Declared(cs, "position", "absolute", "fixed"));
    }

    private static bool Declared(ComputedStyle cs, string property, string none, string? other = null)
    {
        if (!cs.IsDeclared(property))
        {
            return false;
        }

        string value = cs.GetComputedValue(property);
        return other is null ? !string.Equals(value, none, StringComparison.Ordinal) : string.Equals(value, none, StringComparison.Ordinal) || string.Equals(value, other, StringComparison.Ordinal);
    }

    // HTML section 15.3.13: the rendered legend is the first legend child of the fieldset. A display: contents element generates no box, so its
    // children count as the fieldset's own: a display: contents legend is skipped and the first legend that has a box is the rendered one,
    // whether it sits directly in the fieldset or inside display: contents elements.
    private static bool IsRenderedLegend(StyleSource styles, Node element)
    {
        if (!IsHtmlTag(element, "legend") || styles.IsNull)
        {
            return false;
        }

        Node fieldset = element.Parent;
        while (!fieldset.IsNull && fieldset.Kind == NodeKind.Element && !IsHtmlTag(fieldset, "fieldset") && IsContents(styles, fieldset))
        {
            fieldset = fieldset.Parent;
        }

        if (fieldset.IsNull || !IsHtmlTag(fieldset, "fieldset"))
        {
            return false;
        }

        // Preorder over the fieldset's flat children: only display: contents elements are entered.
        Node n = fieldset.FirstChild;
        while (!n.IsNull)
        {
            if (n.Kind == NodeKind.Element)
            {
                bool contents = IsContents(styles, n);
                if (IsHtmlTag(n, "legend") && !contents)
                {
                    return n.Equals(element);
                }

                if (contents && !n.FirstChild.IsNull)
                {
                    n = n.FirstChild;
                    continue;
                }
            }

            while (n.NextSibling.IsNull)
            {
                n = n.Parent;
                if (n.Equals(fieldset))
                {
                    return false;
                }
            }

            n = n.NextSibling;
        }

        return false;
    }

    private static bool IsContents(StyleSource styles, Node element) =>
        element.Kind == NodeKind.Element && styles.GetStyle(element).GetComputedValue("display").Equals("contents", StringComparison.Ordinal);

    // A select shown as a drop-down: its text is the selected option's, with 4 px before it and 16 px after (the arrow's room);
    // Probe: an empty select is 22 px wide with 1 px borders, one option "A" at 13.33 px is 31, and the width is the widest option's text
    // rounded up plus those 20 px. The height is the rounded ascent and descent plus 2 px of padding inside the borders.
    private static bool HasLineHeight(in ComputedValues v) => v.LineHeight.Kind is LengthKind.Number or LengthKind.Px or LengthKind.Percent or LengthKind.Calc;

    private static double MenulistLine(Layout.IFontProvider? fonts, in ComputedValues v) =>
        HasLineHeight(in v) ? FormMetrics.UsedLineHeight(fonts, in v) : FormMetrics.LineSpacing(fonts, in v, withGap: false);

    private void AdjustMenulist(Node select, ref ComputedValues v, Layout.IFontProvider? fonts, bool borderBox, bool native)
    {
        double widest = 0;
        // CSS Containment 2 §3.1: with size containment the options give no size, so the select is as wide as an empty one.
        bool sizeContained = v.HasSizeContainment;
        if (fonts is not null && !sizeContained)
        {
            for (Node o = FirstOption(select); !o.IsNull; o = NextOption(select, o))
            {
                string label = OptionLabel(o);
                if (label.Length > 0)
                {
                    // Probe: an option inside an optgroup is indented 15 px in the list, and the select is as wide as the list.
                    double indent = !o.Parent.Equals(select) && IsHtmlTag(o.Parent, "optgroup") ? 15 : 0;
                    // The letter spacing of the theme's small text is part of the width Safari on iOS gives the drop-down; the shaper leaves it out.
                    double spacing = FormTheme == FormTheme.Ios && v.LetterSpacing.Kind == LengthKind.Px ? v.LetterSpacing.Value * label.Length : 0;
                    widest = Math.Max(widest, fonts.Shape(label, in v).Width + indent + spacing);
                }
            }
        }

        if (fonts is not null && select.HasAttribute("multiple") && FormTheme != FormTheme.Ios)
        {
            // HTML §15.5.14: a multiple drop-down is wide enough for its "N selected" text.
            widest = Math.Max(widest, fonts.Shape("1 selected", in v).Width);
        }

        double inner = Math.Ceiling(widest);
        // The widget keeps a normal line whatever line-height says; with appearance none line-height applies (observed in Chrome).
        double line = native ? FormMetrics.LineSpacing(fonts, in v, withGap: false) : MenulistLine(fonts, in v);
        if (native && IsVertical(in v))
        {
            // The same insets turned with the lines: the arrow's room is at the line's end.
            bool fromBottom = v.WritingMode == WritingModeKind.SidewaysLr;
            double end = 16 * v.Zoom, start = 4 * v.Zoom;
            v.PaddingTop = Length.FromPx(FormMetrics.Px(v.PaddingTop) + (fromBottom ? end : start));
            v.PaddingBottom = Length.FromPx(FormMetrics.Px(v.PaddingBottom) + (fromBottom ? start : end));
            v.PaddingLeft = Length.FromPx(FormMetrics.Px(v.PaddingLeft) + v.Zoom);
            v.PaddingRight = Length.FromPx(FormMetrics.Px(v.PaddingRight) + v.Zoom);
        }
        else if (native)
        {
            // CSS UI 4 §6.1: with appearance none there is no widget, so no room for the arrow and no inset (probe: an `a` select is 10 x 17).
            v.ControlInnerPadding = 20 * v.Zoom;
            // The arrow sits at the end of the line, so a right-to-left drop-down keeps the room for it on the left (the painter puts it there).
            bool arrowLeft = v.Direction == DirectionKind.Rtl && v.WritingMode == WritingModeKind.HorizontalTb;
            v.PaddingLeft = Length.FromPx(FormMetrics.Px(v.PaddingLeft) + (arrowLeft ? (FormTheme == FormTheme.Ios ? 7.6 + (0.76 * v.FontSize) : 16 * v.Zoom) : 4 * v.Zoom));
            // Safari on iOS leaves room for the chevrons that grows with the text: 14 px at 11 px, 30 at 32 (iOS simulator).
            double room = FormTheme == FormTheme.Ios ? 7.6 + (0.76 * v.FontSize) : 16 * v.Zoom;
            v.PaddingRight = Length.FromPx(FormMetrics.Px(v.PaddingRight) + (arrowLeft ? 4 * v.Zoom : room));
            v.PaddingTop = Length.FromPx(FormMetrics.Px(v.PaddingTop) + v.Zoom);
            v.PaddingBottom = Length.FromPx(FormMetrics.Px(v.PaddingBottom) + v.Zoom);
        }
        if (!IsVertical(in v) && v.AspectRatio > 0 && v.Height.Kind == LengthKind.Px && v.Width.IsAuto)
        {
            // CSS Sizing 4 §5.1: the height and the ratio give the width; the widest option is the automatic minimum (min-width: auto).
            v.ControlWidth = inner; 
            if (v.MinWidth.IsAuto)
            {
                v.MinWidth = Length.FromPx(inner + (borderBox ? FormMetrics.Extra(in v, true) : 0));
            }
        }
        else
        {
            SetContentWidth(ref v, inner, borderBox);
        }

        SetContentHeight(ref v, line, borderBox, stretchable: true);
        SingleLine(ref v);
        CenterVertically(ref v, line, borderBox);
    }

    // Safari on iOS pads a text field or text area by a quarter of the font size above and below and half of it at the sides, rounded down to whole
    // pixels (9 to 32 px measured in the iOS simulator), inside a border that takes one pixel of layout and paints half of one. The border here is
    // as wide as a whole device pixel, so the padding makes up what it lacks and the box is the size Safari's is at any device pixel ratio.
    // An author's padding or border replaces all of it.
    private void IosFieldPadding(Node element, ref ComputedValues v)
    {
        if (FormTheme != FormTheme.Ios || v.AppearanceDisabled)
        {
            return;
        }

        ComputedStyle? authored = _current.IsNull ? null : _current.GetStyle(element);
        double em = v.FontSize;
        double across = Math.Floor(0.5 * em), along = Math.Floor(0.25 * em);
        if (authored is null || !AppearanceDisabling.IsAuthorDeclared(authored, "padding-top"))
        {
            v.PaddingTop = Length.FromPx(Math.Max(0, along + 1 - v.BorderTopWidth));
        }

        if (authored is null || !AppearanceDisabling.IsAuthorDeclared(authored, "padding-bottom"))
        {
            v.PaddingBottom = Length.FromPx(Math.Max(0, along + 1 - v.BorderBottomWidth));
        }

        if (authored is null || !AppearanceDisabling.IsAuthorDeclared(authored, "padding-left"))
        {
            v.PaddingLeft = Length.FromPx(Math.Max(0, across + 1 - v.BorderLeftWidth));
        }

        if (authored is null || !AppearanceDisabling.IsAuthorDeclared(authored, "padding-right"))
        {
            v.PaddingRight = Length.FromPx(Math.Max(0, across + 1 - v.BorderRightWidth));
        }
    }

    // The inner text of a text field, button or drop-down is centered in the content box when the box is taller than the text (UA rule
    // align-content: center). Probe: input and button with height 50 px / 60 px have their text 17.5 px / 22 px below the top. Only a
    // height given as a length can be centered here, by moving the extra space into the top padding; the border box does not change.
    private static void CenterVertically(ref ComputedValues v, double lineHeight, bool borderBox)
    {
        if (v.Height.Kind != LengthKind.Px || v.WritingMode != WritingModeKind.HorizontalTb)
        {
            // In a vertical writing mode the height is the field's inline size, along which text is not centered.
            return;
        }

        double content = v.Height.Value - (borderBox ? FormMetrics.Extra(in v, false) : 0);
        double off = Math.Floor((content - lineHeight) / 2 * 64) / 64;
        if (off <= 0)
        {
            return;
        }

        v.ContentCenteredByPadding = true;
        v.PaddingTop = Length.FromPx(FormMetrics.Px(v.PaddingTop) + off);
        if (!borderBox)
        {
            v.Height = Length.FromPx(v.Height.Value - off);
        }
    }

    // A control's text stays on one line, in the way an <input> shows its value: no wrapping, spaces kept.
    private static void SingleLine(ref ComputedValues v)
    {
        v.WhiteSpaceCollapse = WhiteSpaceCollapseKind.Preserve;
        v.TextWrapMode = TextWrapModeKind.NoWrap;
    }

    private static bool IsVertical(in ComputedValues v) => v.WritingMode != WritingModeKind.HorizontalTb;

    // The size of a widget along its lines: its width, or its height in a vertical writing mode (HTML rendering, form controls are laid out
    // logically).
    private static void SetContentWidth(ref ComputedValues v, double content, bool borderBox)
    {
        if (IsVertical(in v))
        {
            SetInlineHeight(ref v, content, borderBox);
            return;
        }

        v.ControlWidth = content;
        SetPhysicalWidth(ref v, content, borderBox);
    }

    // The size of a widget across its lines: its height, or its width in a vertical writing mode.
    private static void SetContentHeight(ref ComputedValues v, double content, bool borderBox, bool stretchable = false)
    {
        if (IsVertical(in v))
        {
            SetPhysicalWidth(ref v, content, borderBox);
        }
        else
        {
            SetPhysicalHeight(ref v, content, borderBox, stretchable);
        }
    }

    // The height of a vertical widget is its size along its lines. A percentage one that does not resolve floors nothing, and these are
    // compressible: in a flex column they shrink below it (CSS Sizing 3 section 5.2.1).
    private static void SetInlineHeight(ref ComputedValues v, double content, bool borderBox)
    {
        if (v.Height.IsPercentage && v.MinHeight.IsAuto)
        {
            v.MinHeight = Length.Zero;
        }
        else
        {
            SetPhysicalHeight(ref v, content, borderBox, stretchable: true);
        }
    }

    private static void SetPhysicalWidth(ref ComputedValues v, double content, bool borderBox)
    {
        // CSS Box Alignment 3 section 6.2: justify-self: stretch makes a block-level widget fill its containing block; the other values
        // (normal included) leave it at its own width.
        if (v.Width.IsAuto && v.JustifySelf != AlignKind.Stretch)
        {
            v.WidthIsIntrinsic = true;
            v.Width = Length.FromPx(content + (borderBox ? FormMetrics.Extra(in v, true) : 0));
        }
    }

    // stretchable: the widget height only stands in for auto, so a grid or flex item stretches and a box with both insets fills them.
    private static void SetPhysicalHeight(ref ComputedValues v, double content, bool borderBox, bool stretchable = false)
    {
        if (v.Height.IsAuto)
        {
            v.HeightIsIntrinsic = stretchable;
            v.Height = Length.FromPx(content + (borderBox ? FormMetrics.Extra(in v, false) : 0));
        }
        else if (v.Height.IsPercentage && v.MinHeight.IsAuto)
        {
            // CSS Sizing 3 §5.2.1: a percentage height that can't resolve behaves as auto, which for a control means its intrinsic
            // height. A minimum keeps that floor when the percentage is indefinite and is harmless when it resolves.
            v.MinHeight = Length.FromPx(content + (borderBox ? FormMetrics.Extra(in v, false) : 0));
        }
    }

    // ---- options ----

    private static Node FirstOption(Node select) => NextOptionFrom(select, select.FirstChild);

    // Whether some option of the select takes part in rendering: neither it nor its optgroup is display: none (CSS Display 3 §2.5).
    private bool HasRenderedOption(Node select)
    {
        for (Node o = FirstOption(select); !o.IsNull; o = NextOption(select, o))
        {
            if (!IsDisplayNone(o) && (o.Parent.Equals(select) || !IsDisplayNone(o.Parent)))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsDisplayNone(Node element) =>
        !_current.IsNull && _current.GetStyle(element) is { } cs && string.Equals(cs.GetComputedValue("display"), "none", StringComparison.Ordinal);

    private static Node NextOption(Node select, Node current)
    {
        // Options are children of the select or of an optgroup child of it (HTML §4.10.10).
        Node next = current.NextSibling;
        if (next.IsNull && !current.Parent.IsNull && !current.Parent.Equals(select))
        {
            next = current.Parent.NextSibling;
        }

        return NextOptionFrom(select, next);
    }

    private static Node NextOptionFrom(Node select, Node cursor)
    {
        while (!cursor.IsNull)
        {
            if (cursor.Kind == NodeKind.Element && cursor.Namespace == ElementNamespace.Html)
            {
                if (cursor.LocalName.Equals("option", StringComparison.Ordinal))
                {
                    return cursor;
                }

                if (cursor.LocalName.Equals("optgroup", StringComparison.Ordinal) && !cursor.FirstChild.IsNull)
                {
                    cursor = cursor.FirstChild;
                    continue;
                }
            }

            Node n = cursor.NextSibling;
            if (n.IsNull && !cursor.Parent.IsNull && !cursor.Parent.Equals(select))
            {
                n = cursor.Parent.NextSibling;
            }

            cursor = n;
        }

        return cursor;
    }

    /// <summary>HTML §4.10.10: an option's label is its label attribute when that is not empty, otherwise its text with white space stripped and collapsed.</summary>
    internal static string OptionLabel(Node option)
    {
        option = DocumentSnapshots.Current(option);
        string? label = option.GetAttribute("label");
        if (!string.IsNullOrEmpty(label))
        {
            return label;
        }

        var sb = new System.Text.StringBuilder();
        for (Node c = option.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Text)
            {
                sb.Append(c.Data);
            }
        }

        return CollapseSpaces(sb);
    }

    private static string CollapseSpaces(System.Text.StringBuilder sb)
    {
        var o = new System.Text.StringBuilder(sb.Length);
        bool space = true;
        for (int i = 0; i < sb.Length; i++)
        {
            char ch = sb[i];
            if (ch is ' ' or '\t' or '\n' or '\r' or '\f')
            {
                if (!space)
                {
                    o.Append(' ');
                }

                space = true;
            }
            else
            {
                o.Append(ch);
                space = false;
            }
        }

        if (o.Length > 0 && o[^1] == ' ')
        {
            o.Length--;
        }

        return o.ToString();
    }

    /// <summary>The option a drop-down shows: the last one with the selected attribute, else the first (HTML §4.10.7, selectedness setting algorithm).</summary>
    private Node SelectedOption(Node select)
    {
        Node chosen = default;
        for (Node o = FirstOption(select); !o.IsNull; o = NextOption(select, o))
        {
            if (Form is not null && Form.TryGetSelected(o, out bool on) ? on : _selectedness.IsSelectedByDefault(o))
            {
                chosen = o;
            }
        }

        return chosen;
    }

    private readonly Selectedness _selectedness = new();

    // ---- the text a control shows ----

    private void AddControlContent(Node element, int idx, ControlKind kind)
    {
        if (kind is ControlKind.TextField or ControlKind.Password or ControlKind.TextArea)
        {
            AddTextControlContent(element, idx, kind);
            return;
        }

        if (kind == ControlKind.Temporal)
        {
            AddTemporalParts(element, idx, TemporalInputs.TypeOf(element));
            return;
        }

        if (kind == ControlKind.Range)
        {
            AddRangeParts(idx);
            return;
        }

        if (kind is ControlKind.Progress or ControlKind.Meter)
        {
            AddBaseBarParts(element, idx, kind);

            return;
        }

        string? text = null;
        bool placeholder = false;
        switch (kind)
        {
            case ControlKind.ButtonInput:
            {
                string? value = element.GetAttribute("value");
                string? type = element.GetAttribute("type");
                if (value is null)
                {
                    // HTML §15.5.1: a submit button without a value attribute shows a localized "Submit", a reset button "Reset"; an
                    // empty value is an empty label.
                    value = type is not null && type.Equals("submit", StringComparison.OrdinalIgnoreCase) ? "Submit"
                        : type is not null && type.Equals("reset", StringComparison.OrdinalIgnoreCase) ? "Reset" : string.Empty;
                }

                text = Sanitize(value);
                break;
            }

            case ControlKind.SelectMenu:
            {
                Node o = SelectedOption(element);
                text = o.IsNull ? string.Empty : OptionLabel(o);
                break;
            }
        }

        // A drop-down keeps its text node also while it shows nothing: a later choice is written into it.
        if (string.IsNullOrEmpty(text) && kind != ControlKind.SelectMenu)
        {
            return;
        }

        StyleTable table = _tree.Styles;
        StyleId owner = _tree.StyleOf(idx);
        StyleId ts = table.GetAnonymous(owner, DisplayType.Inline);
        if (placeholder)
        {
            // Chrome's placeholder color (darkgray at 75% luminance).
            ComputedValues tv = table[ts];
            tv.Color = new ColorValue(117 / 255f, 117 / 255f, 117 / 255f, 1);
            ts = table.Derive(ts, in tv);
        }

        int t = _tree.NewNode(StyledNodeKind.Text, idx, ts, -1);
        if (t >= 0)
        {
            _tree.SetText(t, text);
        }
    }

    // The text of an editable control: one text node with the value (empty when there is none, so an edit can fill it without changing
    // the shape of the tree) and, when the control has a placeholder, a second node with the placeholder in Chrome's placeholder color.
    // It holds the placeholder text only while the value is empty (HTML §4.10.5.1.1 and §4.10.11).
    private void AddTextControlContent(Node element, int idx, ControlKind kind)
    {
        TextEditSession? session = null;
        Form?.TryGetText(element, out session);
        ReadOnlySpan<char> shown;
        string value = string.Empty;
        if (session is not null)
        {
            shown = session.Display;
        }
        else
        {
            value = InitialValue(element, kind);
            shown = kind == ControlKind.Password ? new string(FormTheme == FormTheme.Ios ? '\u25CF' : '\u2022', value.Length) : value;
        }

        string placeholder = PlaceholderOf(element, kind);
        StyleTable table = _tree.Styles;
        StyleId owner = _tree.StyleOf(idx);
        StyleId ts = table.GetAnonymous(owner, DisplayType.Inline);
        int t = _tree.NewNode(StyledNodeKind.Text, idx, ts, -1);
        if (t >= 0)
        {
            _tree.SetText(t, shown);
        }

        if (placeholder.Length > 0)
        {
            ComputedValues tv = table[ts];
            tv.Color = PlaceholderColor(element, owner);
            int p = _tree.NewNode(StyledNodeKind.Text, idx, table.Derive(ts, in tv), -1);
            if (p >= 0)
            {
                _tree.SetText(p, shown.IsEmpty ? placeholder : string.Empty);
            }
        }
    }

    // The placeholder's text colour: the ::placeholder rule's colour when the cascade has one (CSS Pseudo-Elements 4 §3.2 lists color among
    // the properties it takes), else Chrome's own #757575, which it paints under both color schemes (measured from Chrome's rendering).
    private ColorValue PlaceholderColor(Node element, StyleId ownerStyle)
    {
        ComputedStyle? ps = _current.IsNull ? null : _current.GetPseudoStyle(element, PseudoElementKind.Placeholder);
        if (ps is not null)
        {
            return _tree.Styles[Resolve(ps, ownerStyle, true, false)].Color;
        }

        return new ColorValue(117 / 255f, 117 / 255f, 117 / 255f, 1);
    }

    /// <summary>The value a text control starts with: the <c>value</c> attribute, or for a textarea its text (HTML §4.10.11 raw value, line breaks normalized).</summary>
    internal static string InitialValue(Node element, ControlKind kind)
    {
        element = DocumentSnapshots.Current(element);
        if (kind == ControlKind.TextArea)
        {
            return NormalizeNewlines(element.TextContent ?? string.Empty);
        }

        string sanitized = Sanitize(element.GetAttribute("value"));
        if (sanitized.Length > 0 && string.Equals(element.GetAttribute("type"), "number", StringComparison.OrdinalIgnoreCase)
            && !FormValues.TryParseNumber(sanitized, out _))
        {
            // HTML §4.10.5.1.12 (number state), value sanitization algorithm: text that is not a valid floating-point number becomes empty.
            return string.Empty;
        }

        return sanitized;
    }

    /// <summary>The placeholder of a text control, with line breaks as the control allows (none in a single-line field).</summary>
    internal static string PlaceholderOf(Node element, ControlKind kind)
    {
        element = DocumentSnapshots.Current(element);
        string? ph = element.GetAttribute("placeholder");
        if (string.IsNullOrEmpty(ph))
        {
            return string.Empty;
        }

        return kind == ControlKind.TextArea ? NormalizeNewlines(ph) : Sanitize(ph);
    }

    private static string NormalizeNewlines(string s) =>
        s.AsSpan().IndexOf('\r') < 0 ? s : s.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    // HTML §4.10.5.1.x value sanitization algorithm for single-line fields: line breaks are removed.
    private static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.AsSpan().IndexOfAny('\r', '\n') < 0 ? value : value.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);
    }
}
