using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Attributes of media elements and inputs that move at most one box leave the rest of the page as it was built.</summary>
public class MediaAttributeEditTests
{
    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 500 };

    [Fact]
    public void TheyDoNotBuildThePageAgain()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html lang=en><head><style>body{margin:0;font:14px Liberation Sans}[name=q]{width:90px}video[playsinline]{margin-left:3px}</style></head>" +
            "<body><p>before <video id=v width=200 height=100></video> <audio id=a></audio> <input id=i> <input id=c type=checkbox></p><p>after</p></body></html>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        HtmlPage page = p.Page;
        foreach ((string id, string name, string? value) in new[]
        {
            ("v", "controls", ""), ("a", "controls", ""), ("v", "playsinline", ""), ("i", "name", "q"), ("c", "name", "n"),
            ("v", "controls", null), ("a", "controls", null), ("v", "playsinline", null), ("i", "name", null),
        })
        {
            if (value is null)
            {
                md.GetElementById(id).RemoveAttribute(name);
            }
            else
            {
                md.GetElementById(id).SetAttribute(name, value);
            }

            StructuralEditEqualityTests.AssertSameAsFresh(p, md, id + " " + name + " " + value, Options());
            Assert.True(ReferenceEquals(page, p.Page), name + ": " + p.LastMutationRebuildReason);
        }
    }
}
