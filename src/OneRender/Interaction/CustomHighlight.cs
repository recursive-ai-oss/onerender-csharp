using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

/// <summary>
/// One range of a custom highlight (CSS Custom Highlight API 1): two boundary points of the page's document, as a DOM <c>Range</c> or
/// <c>StaticRange</c> holds them. A range is not painted when a node is the null node or not part of the document, the two points are in
/// different trees, or the start is not before the end.
/// </summary>
/// <param name="StartContainer">The node the range starts in.</param>
/// <param name="StartOffset">The offset in it (UTF-16 units in character data, a child index otherwise).</param>
/// <param name="EndContainer">The node the range ends in.</param>
/// <param name="EndOffset">The offset in it.</param>
public readonly record struct HighlightRange(Node StartContainer, int StartOffset, Node EndContainer, int EndOffset);

/// <summary>A registered custom highlight: its name, as <c>::highlight(name)</c> selects it, its ranges and its priority.</summary>
/// <param name="Name">The name it is registered under; case-sensitive. A highlight whose name is empty or starts with <c>::</c> is never painted.</param>
/// <param name="Ranges">The ranges; overlapping ones are painted as their union.</param>
/// <param name="Priority">Where ranges of several highlights overlap, a higher priority paints on top; on a tie, the one later in the list.</param>
public sealed record CustomHighlight(string Name, IReadOnlyList<HighlightRange> Ranges, int Priority = 0);
