using System.Reflection;
using OneRender.Tree;
using Xunit;
using Xunit.v3;

namespace OneRender.Tests;

/// <summary>
/// Turns windowed box regeneration on for the tests of a class (it is off by default), and back off after each one. Classes that use it are in the
/// "ContainedLayoutSwitch" collection, so no other test runs while it is on.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
internal sealed class WindowedRegenerationAttribute : BeforeAfterTestAttribute
{
    public override void Before(MethodInfo methodUnderTest, IXunitTest test) => BoxTree.WindowedRegenerationEnabled = true;

    public override void After(MethodInfo methodUnderTest, IXunitTest test) => BoxTree.WindowedRegenerationEnabled = false;
}
