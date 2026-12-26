using System.Reflection;
using OneRender.Interaction;
using OneRender.Layout;

namespace OneRender.Tests;

/// <summary>What the layout from the changed box on did in the last layout of a page, for the tests that name one of its rules.</summary>
internal static class ChangeLayoutCounts
{
    private static readonly FieldInfo s_engine = typeof(PipelineUpdater).GetField("_engine", BindingFlags.NonPublic | BindingFlags.Instance)!;

    private static BlockLayoutEngine Engine(InteractivePage p) => (BlockLayoutEngine)s_engine.GetValue(p.Page.Updater!)!;

    /// <summary>How many boxes the last layout laid out alone from a change; 0 when it was a layout of the page or one of the library's own parts.</summary>
    internal static int Stops(InteractivePage p) => Engine(p).LastStops;

    /// <summary>True when the last layout from the change gave the boxes above the overflow they had before the layout before it.</summary>
    internal static bool TookBack(InteractivePage p) => Engine(p).LastTookBack;

    /// <summary>Why the last layout was not one from the change.</summary>
    internal static string Why(InteractivePage p) => Engine(p).LastWhy + " / " + (p.Page.Updater!.ContainedRefusal ?? "-");
}
