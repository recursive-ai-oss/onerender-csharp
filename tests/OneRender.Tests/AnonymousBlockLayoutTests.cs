using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// With the anonymous block of inline content laid out alone, edits still leave the page exactly as a build from scratch does: styles, boxes, fragments, the
/// display list with its ids, and the order pieces of one split box are painted in.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class AnonymousBlockLayoutTests
{
    [Fact]
    public void CalmPagesWithTheAnonymousBlockLaidOutAloneEqualAFreshBuild()
    {
        BlockLayoutEngine.AnonymousBlockLayoutEnabled = true;
        try
        {
            IncrementalEqualityTests.Run(9000, 30, 200, 60, calm: true);
            IncrementalEqualityTests.Run(21000, 20, 150, 80, calm: true, churn: true);
        }
        finally
        {
            BlockLayoutEngine.AnonymousBlockLayoutEnabled = false;
        }
    }
}
