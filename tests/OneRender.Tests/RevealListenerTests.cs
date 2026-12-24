using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>A <c>beforematch</c> listener may change the document while find in page or a fragment reveals hidden=until-found content.</summary>
public class RevealListenerTests
{
    private const string Body = "<h2 id=h>T</h2><div hidden=until-found id=s><p id=p>needle</p></div><div hidden=until-found id=s2><p id=p2>needle</p></div><p id=last>needle</p>";

    private static (InteractivePage Page, MutableDocument Document) Load(string body)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}.open{color:red}</style></head><body>" + body + "</body></html>");
        return (InteractivePage.Create(md, Options()), md);
    }

    private static void OnBeforeMatch(InteractivePage p, string id, Action action) =>
        p.Events.AddEventListener(EventTarget.Of(p.Page.Document.GetElementById(id)), "beforematch", _ => action(), new EventListenerOptions());

    private static void Change(MutableDocument md, InteractivePage p, string what)
    {
        MutableNode s = Find(md, "s");
        switch (what)
        {
            case "class":
                Find(md, "h").SetAttribute("class", "open");
                break;
            case "class, then layout":
                Find(md, "h").SetAttribute("class", "open");
                _ = p.Layout.OffsetHeight(p.Page.Document.GetElementById("h"));
                break;
            case "insert before":
                Find(md, "h").Parent.InsertBefore(md.CreateElement("p"), Find(md, "h"));
                break;
            case "insert and remove":
                MutableNode extra = md.CreateElement("p");
                Find(md, "h").Parent.AppendChild(extra);
                extra.Remove();
                break;
            case "remove":
                s.Remove();
                break;
            case "move":
                Find(md, "h").Parent.AppendChild(s);
                break;
            case "replace contents":
                s.SetTextContent("other needle");
                break;
            case "show itself":
                s.RemoveAttribute("hidden");
                break;
        }
    }

    public static TheoryData<string> Changes => ["class", "class, then layout", "insert before", "insert and remove", "remove", "move", "replace contents", "show itself"];

    [Theory]
    [MemberData(nameof(Changes))]
    public void FindGoesOnWhateverAListenerDoes(string what)
    {
        (InteractivePage p, MutableDocument md) = Load(Body);
        int fired = 0;
        OnBeforeMatch(p, "s", () =>
        {
            fired++;
            Change(md, p, what);
        });
        int found = p.FindText("needle");
        Assert.Equal(1, fired);
        Assert.True(found >= 2);
        for (int i = 0; i < 6; i++)
        {
            Assert.True(p.FindNext(forward: i < 4));
        }

        Assert.Equal(p.FindCount, p.FindMatches.Count);
        if (what != "remove")
        {
            MutableNode s = Find(md, "s");
            Assert.False(s.HasAttribute("hidden"));
        }

        Assert.False(Find(md, "s2").HasAttribute("hidden"));
    }

    [Theory]
    [MemberData(nameof(Changes))]
    public void AFragmentIsFollowedWhateverAListenerDoes(string what)
    {
        (InteractivePage p, MutableDocument md) = Load("<div style='height:900px'></div>" + Body);
        OnBeforeMatch(p, "s", () => Change(md, p, what));
        bool scrolled = p.ScrollToFragment(p.Page.Document.GetElementById("p"));
        Assert.Equal(what is not ("remove" or "replace contents"), scrolled);
    }

    [Fact]
    public void TheSmallestCaseFindsOneMatchAndRevealsIt()
    {
        (InteractivePage p, MutableDocument md) = Load("<h2 id=h>T</h2><div hidden=until-found id=s><p>needle</p></div>");
        OnBeforeMatch(p, "s", () => Find(md, "h").SetAttribute("class", "open"));
        Assert.Equal(1, p.FindText("needle"));
        Assert.Equal(0, p.FindActiveIndex);
        Assert.False(Find(md, "s").HasAttribute("hidden"));
    }

    [Theory]
    [InlineData("search")]
    [InlineData("step")]
    [InlineData("clear")]
    public void AListenerMayUseFindItself(string what)
    {
        (InteractivePage p, _) = Load(Body);
        int fired = 0;
        OnBeforeMatch(p, "s", () =>
        {
            fired++;
            if (what == "search")
            {
                p.FindText("needle");
            }
            else if (what == "step")
            {
                p.FindNext();
            }
            else
            {
                p.ClearFind();
            }
        });
        p.FindText("needle");
        p.FindNext();
        Assert.True(fired >= 1);
    }

    [Theory]
    [InlineData(false, "beforematch in,beforematch out")]
    [InlineData(true, "beforematch in")]
    public void NestedSectionsAreRevealedFromTheTargetOutward(bool innerShowsItself, string expected)
    {
        (InteractivePage p, MutableDocument md) = Load("<div hidden=until-found id=out><div hidden=until-found id=in><p id=t>needle</p></div></div>");
        var log = new List<string>();
        OnBeforeMatch(p, "out", () => { });
        p.Events.AddEventListener(EventTarget.Of(p.Page.Document.GetElementById("out")), "beforematch",
            e => log.Add("beforematch " + (log.Count == 0 ? "in" : "out")), new EventListenerOptions());
        if (innerShowsItself)
        {
            // HTML: the algorithm returns at an element that is no longer hidden until found, so the outer one stays.
            OnBeforeMatch(p, "in", () => Find(md, "in").RemoveAttribute("hidden"));
        }

        Assert.Equal(1, p.FindText("needle"));
        Assert.Equal(expected, string.Join(",", log));
        Assert.Equal(innerShowsItself, Find(md, "out").HasAttribute("hidden"));
        Assert.False(Find(md, "in").HasAttribute("hidden"));
    }

    [Fact]
    public void NestedSectionsAListenerRemovesDoNotThrow()
    {
        (InteractivePage p, MutableDocument md) = Load("<div hidden=until-found id=out><div hidden=until-found id=in><p id=t>needle</p></div></div><p>needle</p>");
        OnBeforeMatch(p, "in", () => Find(md, "out").Remove());
        Assert.Equal(1, p.FindText("needle"));
        Assert.True(p.FindNext());
    }

    [Fact]
    public void ADetailsElementNamedByAFragmentStaysClosed()
    {
        // HTML: a details is opened for what is inside it, not when it is itself the target.
        (InteractivePage p, MutableDocument md) = Load("<details id=d><summary>s</summary><p>inside</p></details>");
        Assert.False(p.RevealHiddenUntilFound(p.Page.Document.GetElementById("d")));
        Assert.False(Find(md, "d").HasAttribute("open"));
    }
}
