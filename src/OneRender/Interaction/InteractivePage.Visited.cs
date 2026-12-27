using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    /// <summary>
    /// Tells the page which links the user has visited, so they paint with their <c>:visited</c> colors (HTML Standard 4.16.3, Selectors 4 section 8.3).
    /// </summary>
    /// <remarks>
    /// Only the color properties of <c>:visited</c> rules take effect (<see cref="DocumentStyles.VisitedColorProperties"/>), with the alpha of the unvisited style,
    /// and a descendant of a visited link inherits them. Layout, <c>getComputedStyle</c>, selectors and hit testing answer as if no link were visited, so a page
    /// cannot read the history back. Under forced colors a visited link is <c>VisitedText</c>. Call again whenever the history changes; the page restyles
    /// and repaints, keeping focus, hover, form state and scroll positions. State of an earlier call, or <see cref="HtmlPageOptions.VisitedLinks"/>, is replaced.
    /// The call does not run autofocus.
    /// </remarks>
    /// <param name="isVisited">Answers for an <c>a</c> or <c>area</c> element with an <c>href</c>, resolving the address against the page's base URL; null for none.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns><see cref="InputOutcome.Relaid"/> when the page must be painted again, otherwise <see cref="InputOutcome.None"/>.</returns>
    /// <exception cref="OperationCanceledException">Cancelled while restyling; calling again finishes the work.</exception>
    public InputOutcome SetVisitedLinks(Func<Node, bool>? isVisited, CancellationToken cancellationToken = default)
    {
        // Telling the page about history is neither a rendering opportunity nor input, so it leaves the autofocus candidates (HTML, the autofocus attribute)
        // to the next flush, query or input.
        FlushPending(autofocus: false);
        DocumentStyles before = CurrentView();
        if (before.Context.VisitedLinks is null && isVisited is null)
        {
            return InputOutcome.None;
        }

        InputOutcome outcome = FlushStates(cancellationToken);
        DocumentStyles styles = before.WithContext(before.Context.WithVisitedLinks(isVisited), cancellationToken);
        return outcome | Restyled(styles, "visited links", cancellationToken);
    }

    // A cascade made under a changed context: the page is built from it.
    private InputOutcome Restyled(DocumentStyles styles, string reason, CancellationToken cancellationToken)
    {
        _view = styles;
        _live = null;
        _viewStale = false;
        HtmlPage old = _page;
        _page = Rebuilt(old, styles, reason, cancellationToken);
        _hits = NewHitTester(_page);
        _queries = new LayoutQueries(_page, _hits, this);
        SettleContainers(cancellationToken);
        _generation++;
        RefreshHover();
        return InputOutcome.Relaid;
    }
}
