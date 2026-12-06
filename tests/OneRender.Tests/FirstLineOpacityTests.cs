using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>Opacity on ::first-line.</summary>
public class FirstLineOpacityTests
{
    [Fact]
    public void OpacityOnFirstLineGroupsOnlyTheFirstLine()
    {
        // CSS Pseudo 4 section 2.1: ::first-line takes opacity; the line's content is one group, later lines stay outside it (a group paints in the stacking-context step, after the in-flow text).
        var list = new DisplayList();
        Ix.Page("<p>First<br>Second</p>", 400, 300, "p::first-line{opacity:.5}").Page.Paint(list);
        int depth = 0;
        var seen = new System.Collections.Generic.List<string>();
        for (int i = 0; i < list.Count; i++)
        {
            ItemKind k = list[i].Kind;
            if (k == ItemKind.PushGroup)
            {
                depth++;
            }
            else if (k == ItemKind.PopGroup)
            {
                depth--;
            }
            else if (k == ItemKind.GlyphRun)
            {
                seen.Add(depth + ":" + list[i].GlyphRun.Text.ToString());
            }
            else
            {
                seen.Add(k.ToString());
            }
        }

        Assert.Equal("0:Second|1:First", string.Join("|", seen));
    }
}
