using OneRender.Layout;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>The random structural edits again with the windowed regeneration and the in-place structural layout on.</summary>
[Collection("ContainedLayoutSwitch")]
[WindowedRegeneration]
public class StructuralWindowTests
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    [InlineData(12)]
    public void WindowPathsEqualAFreshPage(int seed)
    {
        bool w = BoxTree.WindowedRegenerationEnabled, s = BlockLayoutEngine.StructuralLayoutEnabled, m = FragmentTree.MapEnabled;
        BoxTree.WindowedRegenerationEnabled = true;
        BlockLayoutEngine.StructuralLayoutEnabled = true;
        FragmentTree.MapEnabled = true;
        try
        {
            StructuralEditEqualityTests.RunRandom(seed, 50);
        }
        finally
        {
            BoxTree.WindowedRegenerationEnabled = w;
            BlockLayoutEngine.StructuralLayoutEnabled = s;
            FragmentTree.MapEnabled = m;
        }
    }
}
