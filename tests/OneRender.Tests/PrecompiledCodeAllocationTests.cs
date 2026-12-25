using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Some precompiled library code allocates until the runtime has compiled it again, which a warmed measurement in a quiet process never sees:
/// it shows only in a process too busy compiling to get there. With tiered compilation off the precompiled code stays, so allocation tests run
/// that way see it every time.
/// </summary>
public sealed class PrecompiledCodeAllocationTests
{
    [Fact]
    public async Task TypicalChangesAllocateNothingOnPrecompiledCode()
    {
        string runtime = RuntimeEnvironment.GetRuntimeDirectory();
        string host = Path.GetFullPath(Path.Combine(runtime, "..", "..", "..", OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet"));
        var start = new ProcessStartInfo(host) { RedirectStandardOutput = true, RedirectStandardError = true };
        start.ArgumentList.Add("exec");
        start.ArgumentList.Add(typeof(PrecompiledCodeAllocationTests).Assembly.Location);
        foreach (string test in (string[])[
            nameof(GameUiIncrementalTests) + "." + nameof(GameUiIncrementalTests.HoverTextAndSubtreeChangesAllocateNothing),
            nameof(FormStateStyleTests) + "." + nameof(FormStateStyleTests.AHoverChangeOnAnHtmlPageAllocatesNothingInSteadyState),
            nameof(FormStateStyleTests) + "." + nameof(FormStateStyleTests.AFormStateChangeOnAStyledCheckboxAllocatesNothingInSteadyState)])
        {
            start.ArgumentList.Add("-method");
            start.ArgumentList.Add("OneRender.Tests." + test);
        }

        start.Environment["DOTNET_TieredCompilation"] = "0";
        using Process child = Process.Start(start)!;
        Task<string> errors = child.StandardError.ReadToEndAsync(TestContext.Current.CancellationToken);
        string output = await child.StandardOutput.ReadToEndAsync(TestContext.Current.CancellationToken);
        await child.WaitForExitAsync(TestContext.Current.CancellationToken);
        Assert.True(child.ExitCode == 0, output + await errors);
        Assert.Contains("Total: 3,", output, StringComparison.Ordinal);
    }
}
