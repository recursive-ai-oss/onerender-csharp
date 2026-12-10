using OneRender.Forms;
using Xunit;

namespace OneRender.Tests;

public class TemporalValuesTests
{
    [Theory]
    [InlineData(1, "1e30")]
    [InlineData(3, "99999999999999999999999")]
    [InlineData(4, "79228162514264337593543950335")]
    [InlineData(2, "9999999999999999999999")]
    public void AHugeStepNeverOverflows(int kind, string step)
    {
        TemporalType type = (TemporalType)kind;
        decimal s = TemporalValues.StepOf(type, step);
        Assert.True(s > 0);
        TemporalValues.IsStepMismatch(type, 0, null, null, step);
    }
}
