namespace OneRender.Interaction;

/// <summary>The <c>behavior</c> of a scroll (CSSOM View §7, <c>ScrollBehavior</c>).</summary>
public enum ScrollBehavior : byte
{
    /// <summary><c>auto</c>: the <c>scroll-behavior</c> property of the scrolling box decides. The default.</summary>
    Auto,

    /// <summary><c>instant</c>: the position changes at once.</summary>
    Instant,

    /// <summary><c>smooth</c>: the position moves over time as the host advances the page's clock (<see cref="InteractivePage.Advance"/>).</summary>
    Smooth,
}

/// <summary>The <c>block</c> or <c>inline</c> value of <see cref="ScrollIntoViewOptions"/> (CSSOM View §7, <c>ScrollLogicalPosition</c>).</summary>
public enum ScrollLogicalPosition : byte
{
    /// <summary><c>start</c>: the start edge of the element lines up with the start edge of the scrollport.</summary>
    Start,

    /// <summary><c>center</c>: the element is centered in the scrollport.</summary>
    Center,

    /// <summary><c>end</c>: the end edges line up.</summary>
    End,

    /// <summary><c>nearest</c>: the smallest scroll that makes the element fit, or nothing when it already does.</summary>
    Nearest,
}

/// <summary>Which scrolling boxes <c>scrollIntoView</c> moves (<c>ScrollIntoViewOptions.container</c>).</summary>
public enum ScrollIntoViewContainer : byte
{
    /// <summary><c>all</c>: every scrolling box from the element's nearest to the viewport. The default.</summary>
    All,

    /// <summary><c>nearest</c>: only the nearest scroll container that can scroll.</summary>
    Nearest,
}

/// <summary>The options of <c>scroll()</c>, <c>scrollTo()</c> and <c>scrollBy()</c> (CSSOM View §7, <c>ScrollToOptions</c>).</summary>
public readonly struct ScrollToOptions
{
    /// <summary>The horizontal offset (<c>scrollTo</c>) or amount (<c>scrollBy</c>) in CSS px; null leaves the axis alone. NaN and infinities count as 0.</summary>
    public double? Left { get; init; }

    /// <summary>The vertical offset or amount in CSS px; null leaves the axis alone. NaN and infinities count as 0.</summary>
    public double? Top { get; init; }

    /// <summary>How the position changes. Default <see cref="ScrollBehavior.Auto"/>.</summary>
    public ScrollBehavior Behavior { get; init; }
}

/// <summary>The options of <c>scrollIntoView()</c> (CSSOM View §7, <c>ScrollIntoViewOptions</c>).</summary>
public readonly struct ScrollIntoViewOptions
{
    /// <summary>How the positions change. Default <see cref="ScrollBehavior.Auto"/>.</summary>
    public ScrollBehavior Behavior { get; init; }

    /// <summary>The block-axis alignment; null (the default) means CSSOM View's default, <see cref="ScrollLogicalPosition.Start"/>. <c>scrollIntoView(false)</c> is <see cref="ScrollLogicalPosition.End"/>.</summary>
    public ScrollLogicalPosition? Block { get; init; }

    /// <summary>The inline-axis alignment; null (the default) means <see cref="ScrollLogicalPosition.Nearest"/>.</summary>
    public ScrollLogicalPosition? Inline { get; init; }

    /// <summary>Which scrolling boxes move. Default <see cref="ScrollIntoViewContainer.All"/>.</summary>
    public ScrollIntoViewContainer Container { get; init; }

    /// <summary>
    /// Treats <see cref="Block"/> and <see cref="Inline"/> as wishes for an element that is out of sight, as <c>scrollIntoViewIfNeeded()</c> does:
    /// in each scrolling box and on each axis, an element wholly inside the scrollport stays where it is, one partly inside moves the least that shows it,
    /// and only one wholly outside is aligned as asked. Default false.
    /// </summary>
    public bool OnlyIfNeeded { get; init; }

    /// <summary>
    /// Options that only reveal the element: <see cref="ScrollLogicalPosition.Nearest"/> on both axes, so nothing moves when the element is already
    /// inside every scrolling box. This is what <see cref="InteractivePage.ScrollIntoView(RecursiveAI.OneHtml.Node)"/> uses.
    /// </summary>
    public static ScrollIntoViewOptions Nearest => new() { Block = ScrollLogicalPosition.Nearest, Inline = ScrollLogicalPosition.Nearest };
}
