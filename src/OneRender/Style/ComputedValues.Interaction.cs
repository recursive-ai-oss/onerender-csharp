namespace OneRender.Style;

/// <summary>The <c>pointer-events</c> property as it applies to HTML content (CSS UI 4 §6.3).</summary>
public enum PointerEventsKind : byte
{
    /// <summary><c>auto</c>, and the SVG-only painted/fill/stroke keywords, which behave as <c>auto</c> outside SVG.</summary>
    Auto,

    /// <summary><c>none</c>: the element is never the target of a pointer event; its descendants still can be.</summary>
    None,
}

/// <summary>The computed value of <c>user-select</c> (CSS UI 4 §6.1), the specified keyword.</summary>
public enum UserSelectKind : byte
{
    /// <summary><c>auto</c>, the initial value. Its used value depends on the element and its parent: see <c>LayoutQueries.GetUsedUserSelect</c>.</summary>
    Auto,

    /// <summary><c>text</c>: the element imposes no constraint on the selection.</summary>
    Text,

    /// <summary><c>none</c>: no selection may be started in the element, and it is left out of a selection that extends across it.</summary>
    None,

    /// <summary><c>contain</c>: as <c>text</c>, but a selection started inside must stay inside the element.</summary>
    Contain,

    /// <summary><c>all</c>: the element is selected as a unit.</summary>
    All,
}

/// <summary>The computed value of <c>forced-color-adjust</c> (CSS Color Adjust 1 §3.1).</summary>
public enum ForcedColorAdjustKind : byte
{
    /// <summary><c>auto</c>, the initial value: under forced colors the element's colors are replaced by the system palette.</summary>
    Auto,

    /// <summary><c>none</c>: the element keeps its author colors under forced colors.</summary>
    None,

    /// <summary><c>preserve-parent-color</c>: as <c>none</c>, but the text <c>color</c> stays the parent's forced color, so text on the forced background stays readable.</summary>
    PreserveParentColor,
}

/// <summary>The computed value of <c>app-region</c>, the non-standard property application shells use to mark the parts of a frameless window that move it.</summary>
public enum AppRegionKind : byte
{
    /// <summary><c>none</c>, the initial value: the element is not part of a drag region.</summary>
    None,

    /// <summary><c>drag</c>: the element's border box moves the window.</summary>
    Drag,

    /// <summary><c>no-drag</c>: the element's border box is cut out of a drag region.</summary>
    NoDrag,
}

/// <summary>The computed value of <c>resize</c> (CSS UI 4 §5.1): which dimensions the user may change by dragging the box's resize handle.</summary>
public enum ResizeKind : byte
{
    /// <summary><c>none</c>, the initial value: no handle.</summary>
    None,

    /// <summary><c>both</c>: width and height.</summary>
    Both,

    /// <summary><c>horizontal</c>: width only.</summary>
    Horizontal,

    /// <summary><c>vertical</c>: height only.</summary>
    Vertical,

    /// <summary><c>block</c>: the block dimension of the box's writing mode.</summary>
    Block,

    /// <summary><c>inline</c>: the inline dimension of the box's writing mode.</summary>
    Inline,
}

/// <summary>The <c>appearance</c> property (CSS UI 4 §6.1).</summary>
public enum AppearanceKind : byte
{
    /// <summary><c>auto</c> and the compatibility keywords: the control is drawn natively and sized by its widget rules.</summary>
    Auto,

    /// <summary><c>none</c>: the element is an ordinary box with its CSS border and background.</summary>
    None,

    /// <summary>
    /// <c>menulist-button</c>: native like <see cref="Auto"/>, except that a drop-down select keeps its computed background (the button face)
    /// instead of the field colour (CSS UI 4 §6.1.2: "CSS properties such as color, background-color, and border should not be disregarded").
    /// </summary>
    MenulistButton,

    /// <summary>
    /// <c>base</c> (CSS Forms 1, base appearance): native like <see cref="Auto"/> for the controls that have no base style yet; a button, text field,
    /// text area or color input takes the plain base style (no native look), which author declarations still override.
    /// </summary>
    Base,
}

public partial struct ComputedValues
{
    /// <summary>The computed <c>user-select</c> (CSS UI 4 §6.1): the specified keyword; <see cref="UserSelectKind.Auto"/> unless declared. Not inherited. The used value is <c>LayoutQueries.GetUsedUserSelect</c>.</summary>
    public UserSelectKind UserSelect => (UserSelectKind)Ext.UserSelect;

    /// <summary>The computed <c>forced-color-adjust</c> (CSS Color Adjust 1 §3.1). Inherited; <see cref="ForcedColorAdjustKind.Auto"/> unless declared.</summary>
    public ForcedColorAdjustKind ForcedColorAdjust => (ForcedColorAdjustKind)Ext.ForcedColorAdjust;

    /// <summary>The computed <c>app-region</c>. Not inherited; <see cref="AppRegionKind.None"/> unless declared. <c>LayoutQueries.GetAppRegion</c> answers it for a point.</summary>
    public AppRegionKind AppRegion => (AppRegionKind)Ext.AppRegion;

    /// <summary>The computed <c>resize</c> (CSS UI 4 §5.1). Not inherited; <see cref="ResizeKind.None"/> unless declared (a <c>textarea</c> declares <c>both</c> in the user agent style sheet).</summary>
    public ResizeKind Resize => (ResizeKind)Ext.Resize;

    private static void InitInteraction(ref ComputedValues v)
    {
        v.PointerEvents = PointerEventsKind.Auto;
        v.Control = Forms.ControlKind.None;
        v.ControlState = Forms.ControlStates.None;
        v.ControlFraction = 0;
        v.QuirkyMargins = QuirkyMargin.None;
        v.NativeFrame = false;
        v.AppearanceDisabled = false;
        v.ThumbFraction = 0;
        v.ResizeNone = false;
        v.InnerBaseline = double.NaN;
        v.ControlWidth = double.NaN;
        v.WidthIsIntrinsic = false;
        v.HeightIsIntrinsic = false;
        v.VerticalAlignBaselineMiddle = false;
        v.ContainIntrinsicWidth = double.NaN;
        v.ContainIntrinsicHeight = double.NaN;
        v.ContainIntrinsicAuto = 0;
        v.ContentCenteredByPadding = false;
        v.LegendGap = 0;
        v.ControlInnerPadding = 0;
        v.TopLayerOrder = 0;
        v.InertAttribute = false;
        v.Inert = false;
        v.Appearance = AppearanceKind.Auto;
        v.AccentColorAuto = true;
        v.AccentColor = ColorValue.Black;
        v.CaretColorAuto = true;
        v.CaretColor = ColorValue.Black;
        v.ColorScheme = ColorSchemes.Normal;
        v.DarkScheme = false;
        v.HostScope = 0;
        v.HasHostScope = false;
        v.Cursor = CursorKind.Auto;
        v.CursorUrl = null;
        v.CursorHasHotspot = false;
        v.CursorHotspotX = 0;
        v.CursorHotspotY = 0;
        v.ScrollbarWidth = ScrollbarWidthKind.Auto;
        v.ScrollbarColorAuto = true;
        v.ScrollbarThumbColor = ColorValue.Black;
        v.ScrollbarTrackColor = ColorValue.Black;
        v.ScrollbarGutter = ScrollbarGutterKind.Auto;
        v.CustomScrollbar = null;
        InitScroll(ref v);
    }

    internal static bool InteractionEquals(in ComputedValues a, in ComputedValues b) =>
        a.ReadsFontMetrics == b.ReadsFontMetrics && a.PointerEvents == b.PointerEvents && a.Control == b.Control && a.ControlState == b.ControlState && a.NativeFrame == b.NativeFrame && a.BrokenImage == b.BrokenImage && a.EditingHost == b.EditingHost && a.AppearanceDisabled == b.AppearanceDisabled && a.ControlFraction.Equals(b.ControlFraction) && a.QuirkyMargins == b.QuirkyMargins && a.ThumbFraction.Equals(b.ThumbFraction) && a.ResizeNone == b.ResizeNone && a.DisplayWasInlineLevel == b.DisplayWasInlineLevel
        && a.BaselineAtBorderEdge == b.BaselineAtBorderEdge && a.InnerBaseline.Equals(b.InnerBaseline) && a.ControlWidth.Equals(b.ControlWidth) && a.ObjectViewBox.Equals(b.ObjectViewBox) && a.ContainIntrinsicWidth.Equals(b.ContainIntrinsicWidth) && a.ContainIntrinsicHeight.Equals(b.ContainIntrinsicHeight) && a.ContainIntrinsicAuto == b.ContainIntrinsicAuto && a.WidthIsIntrinsic == b.WidthIsIntrinsic && a.HeightIsIntrinsic == b.HeightIsIntrinsic && a.VerticalAlignBaselineMiddle == b.VerticalAlignBaselineMiddle && a.ContentCenteredByPadding == b.ContentCenteredByPadding && a.LegendGap.Equals(b.LegendGap) && a.ControlInnerPadding.Equals(b.ControlInnerPadding) && a.TopLayerOrder == b.TopLayerOrder && a.Inert == b.Inert && a.InertAttribute == b.InertAttribute && a.Appearance == b.Appearance && a.AccentColorAuto == b.AccentColorAuto && a.AccentColor.Equals(b.AccentColor) && a.CaretColorAuto == b.CaretColorAuto && a.CaretColor.Equals(b.CaretColor) && a.ColorScheme == b.ColorScheme && a.DarkScheme == b.DarkScheme && a.HostScope == b.HostScope && a.HasHostScope == b.HasHostScope
        && a.Cursor == b.Cursor && a.CursorUrl == b.CursorUrl && a.CursorHasHotspot == b.CursorHasHotspot && a.CursorHotspotX.Equals(b.CursorHotspotX) && a.CursorHotspotY.Equals(b.CursorHotspotY)
        && a.ScrollbarWidth == b.ScrollbarWidth && a.ScrollbarColorAuto == b.ScrollbarColorAuto && a.ScrollbarThumbColor.Equals(b.ScrollbarThumbColor) && a.ScrollbarTrackColor.Equals(b.ScrollbarTrackColor) && a.ScrollbarGutter == b.ScrollbarGutter && Equals(a.CustomScrollbar, b.CustomScrollbar)
        && a.TextOverflow == b.TextOverflow && string.Equals(a.TextOverflowString, b.TextOverflowString, StringComparison.Ordinal)
        && ScrollEquals(in a, in b);

    internal static void InteractionHash(ref HashCode h, in ComputedValues v)
    {
        h.Add(v.PointerEvents);
        h.Add(v.Control);
        h.Add(v.ControlState);
        h.Add(v.ControlFraction);
        h.Add(v.QuirkyMargins);
        h.Add(v.NativeFrame);
        h.Add(v.BrokenImage);
        h.Add(v.EditingHost);
        h.Add(v.AppearanceDisabled);
        h.Add(v.ThumbFraction);
        h.Add(v.ResizeNone);
        h.Add(v.DisplayWasInlineLevel);
        h.Add(v.BaselineAtBorderEdge);
        h.Add(v.InnerBaseline);
        h.Add(v.ControlWidth);
        h.Add(v.WidthIsIntrinsic);
        h.Add(v.HeightIsIntrinsic);
        h.Add(v.VerticalAlignBaselineMiddle);
        h.Add(v.ContentCenteredByPadding);
        h.Add(v.LegendGap);
        h.Add(v.ControlInnerPadding);
        h.Add(v.TopLayerOrder);
        h.Add(v.Inert);
        h.Add(v.InertAttribute);
        h.Add(v.Appearance);
        h.Add(v.AccentColorAuto);
        h.Add(v.AccentColor);
        h.Add(v.CaretColorAuto);
        h.Add(v.CaretColor);
        h.Add(v.ColorScheme);
        h.Add(v.DarkScheme);
        h.Add(v.ReadsFontMetrics);
        h.Add(v.HostScope);
        h.Add(v.HasHostScope);
        h.Add(v.Cursor);
        h.Add(v.CursorUrl, StringComparer.Ordinal);
        h.Add(v.CursorHasHotspot);
        h.Add(v.CursorHotspotX);
        h.Add(v.CursorHotspotY);
        h.Add(v.ScrollbarWidth);
        h.Add(v.ScrollbarColorAuto);
        h.Add(v.CustomScrollbar);
        h.Add(v.ScrollbarThumbColor);
        h.Add(v.ScrollbarTrackColor);
        h.Add(v.ScrollbarGutter);
        h.Add(v.ObjectViewBox);
        h.Add(v.ContainIntrinsicWidth);
        h.Add(v.ContainIntrinsicHeight);
        h.Add(v.ContainIntrinsicAuto);
        h.Add(v.TextOverflow);
        h.Add(v.TextOverflowString, StringComparer.Ordinal);
        ScrollHash(ref h, in v);
    }
}
