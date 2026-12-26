using System;
using System.Collections.Generic;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// An element that makes no box (a script, a style sheet, anything with display: none) comes and goes without a layout, and the page
/// stays as a build of the same document makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class BoxlessEditTests
{
    private const string Page = "<!DOCTYPE html><style>body{margin:0;font:14px/18px Liberation Sans}.row{display:flex;gap:4px}.off{display:none}"
        + "div:empty{height:7px;background:red}#t3>:last-child{margin-left:9px;color:blue}.off+p{text-indent:20px}script~span{letter-spacing:2px}"
        + "#t5{counter-reset:n}#t5 i::before{counter-increment:n;content:counter(n)}p::first-letter{font-size:22px}.rel{position:relative;height:50px}"
        + ".abs{position:absolute;left:4px;top:4px}</style><body>"
        + "<div class=row id=t0><div id=t1>one</div><div id=t2></div></div><div id=t3><span>alpha</span> <span>beta</span></div>"
        + "<p id=t4>flowing text <b>bold</b></p><div id=t5><i>a</i> <i>b</i></div><div class=rel id=t6><div class=abs id=t7>up</div></div>"
        + "<div class=off id=t8><span>hidden</span></div><ul id=t9><li>x</li><li>y</li></ul>";

    private static readonly string[] Boxless = ["script", "link", "style", "meta", "template", "div.off", "span[hidden]"];

    private static MutableNode Make(MutableDocument md, string what)
    {
        int at = what.IndexOfAny(['.', '[']);
        MutableNode made = md.CreateElement(at < 0 ? what : what[..at]);
        if (what == "div.off")
        {
            made.SetAttribute("class", "off");
            made.AppendChild(md.CreateTextNode("not shown"));
        }
        else if (what == "span[hidden]")
        {
            made.SetAttribute("hidden", string.Empty);
        }
        else if (what is "script")
        {
            made.AppendChild(md.CreateTextNode("var a = 1;"));
        }

        return made;
    }

    private static (InteractivePage Page, MutableDocument Document) Load(string page)
    {
        var md = MutableDocument.Parse(page);
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        return (p, md);
    }

    [Theory]
    [InlineData("script")]
    [InlineData("link")]
    [InlineData("style")]
    [InlineData("meta")]
    [InlineData("template")]
    [InlineData("div.off")]
    [InlineData("span[hidden]")]
    public void InsertingAndRemovingItLaysNothingOut(string what)
    {
        (InteractivePage p, MutableDocument md) = Load("<!DOCTYPE html><style>.off{display:none}</style><body><div id=a>text</div><div id=b>more</div>");
        MutableNode made = Make(md, what);
        MutableNode a = Find(md, "a"), body = a.Parent;
        foreach ((MutableNode into, MutableNode before) in new[] { (body, default), (body, a), (a, default(MutableNode)) })
        {
            into.InsertBefore(made, before);
            p.Flush();
            Assert.False(p.Page.LastRestyleRelaid, what + " inserted was laid out");
            AssertSameAsFresh(p, md, what + " inserted");
            into.RemoveChild(made);
            p.Flush();
            Assert.False(p.Page.LastRestyleRelaid, what + " removed was laid out");
            AssertSameAsFresh(p, md, what + " removed");
        }
    }

    [Fact]
    public void ALayoutAndAChangeWithoutOneArePaintedTogether()
    {
        (InteractivePage p, MutableDocument md) = Load(Page);
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(p.Page.Options.ViewportWidth, p.Page.Options.ViewportHeight);
        p.Repaint(painter, retained, in options);
        Find(md, "t1").SetAttribute("style", "height:40px");
        p.Flush();
        Find(md, "t1").AppendChild(md.CreateElement("script"));
        p.Flush();
        Assert.False(p.Page.LastRestyleRelaid);
        p.Repaint(painter, retained, in options);
        var full = new RetainedDisplayList();
        new Painter().Paint(p.Page.Fragments, full, options with { Form = p.Page.Form });
        AssertSameItems(retained.Current, full.Current, "two flushes");
    }

    private static void AssertSameItems(DisplayList a, DisplayList b, string where)
    {
        Assert.True(a.Count == b.Count, where + ": repainted list length " + a.Count + " vs " + b.Count);
        for (int k = 0; k < a.Count; k++)
        {
            Assert.True(a[k].Kind == b[k].Kind && a[k].ContentHash == b[k].ContentHash && a[k].ContextHash == b[k].ContextHash && a[k].RootBounds == b[k].RootBounds, where + ": item " + k + " " + a[k].Kind);
        }
    }

    [Theory]
    [InlineData("div:last-child{margin-top:20px}")]
    [InlineData("script+div,script~div{margin-top:20px}")]
    [InlineData("body:has(script){padding-top:20px}")]
    [InlineData("#b:empty{height:20px}")]
    public void ASelectorItChangesIsStillLaidOut(string rule)
    {
        (InteractivePage p, MutableDocument md) = Load("<!DOCTYPE html><style>" + rule + "</style><body><div id=a>text</div><div id=b></div>");
        MutableNode made = md.CreateElement("script"), b = Find(md, "b");
        b.Parent.InsertBefore(made, b);
        AssertSameAsFresh(p, md, "before");
        b.Parent.AppendChild(made);
        AssertSameAsFresh(p, md, "after");
        b.AppendChild(made);
        AssertSameAsFresh(p, md, "inside");
        b.RemoveChild(made);
        AssertSameAsFresh(p, md, "removed");
    }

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
    public void RandomEditsEqualAFreshPage(int seed)
    {
        (InteractivePage p, MutableDocument md) = Load(Page);
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(p.Page.Options.ViewportWidth, p.Page.Options.ViewportHeight);
        p.Repaint(painter, retained, in options);
        var random = new Random(seed);
        var spares = new List<MutableNode>();
        MutableNode body = Find(md, "t0").Parent;
        string[] visible = ["span", "div", "i", "b", "p", "li"];
        for (int step = 0; step < 60; step++)
        {
            string where = "seed " + seed + " step " + step;

            // One edit in three flushes comes with others, so that boxless and boxed changes meet in one change set.
            for (int edit = random.Next(3) == 0 ? random.Next(2, 5) : 1; edit > 0; edit--)
            {
                MutableNode n = Find(md, "t" + random.Next(10));
                if (n.IsNull)
                {
                    continue;
                }

                if (random.Next(6) == 0)
                {
                    n = body;
                }

                var children = new List<MutableNode>();
                for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
                {
                    children.Add(c);
                }

                MutableNode before = children.Count == 0 || random.Next(2) == 0 ? default : children[random.Next(children.Count)];
                switch (random.Next(10))
                {
                    case 0 or 1 or 2 or 3:
                        MutableNode made = Make(md, Boxless[random.Next(Boxless.Length)]);
                        n.InsertBefore(made, before);
                        spares.Add(made);
                        break;
                    case 4 or 5 when children.Count > 0:
                        n.RemoveChild(children[random.Next(children.Count)]);
                        break;
                    case 6 when spares.Count > 0:
                        MutableNode moved = spares[random.Next(spares.Count)];
                        if (!moved.Parent.IsNull && moved != n)
                        {
                            n.AppendChild(moved);
                        }

                        break;
                    case 7:
                        MutableNode shown = md.CreateElement(visible[random.Next(visible.Length)]);
                        shown.AppendChild(md.CreateTextNode("new"));
                        n.InsertBefore(shown, before);
                        break;
                    case 8:
                        n.InsertBefore(md.CreateTextNode(random.Next(2) == 0 ? " " : "word "), before);
                        break;
                    default:
                        if (n.LocalName != "body")
                        {
                            n.SetAttribute("class", random.Next(3) switch { 0 => "off", 1 => "row", _ => string.Empty });
                        }

                        break;
                }
            }

            p.Flush();
            p.Repaint(painter, retained, in options);
            retained.ClearDamage();
            var full = new RetainedDisplayList();
            new Painter().Paint(p.Page.Fragments, full, options with { Form = p.Page.Form });
            AssertSameItems(retained.Current, full.Current, where);

            AssertSameAsFresh(p, md, where);
        }
    }
}
