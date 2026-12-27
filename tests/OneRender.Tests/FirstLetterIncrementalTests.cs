using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>Pages whose text is split into ::first-letter and ::first-line parts are built again on an edit, so they equal a fresh page.</summary>
public class FirstLetterIncrementalTests
{
    private const int Items = 6;

    private static readonly string[] Words = ["x", "\"Quoted\" words that wrap across the narrow box more than once", "7 days", " ", "\u00e9tude", "ij nl"];

    private const string Css =
        "body{margin:0;font:14px Liberation Sans}p{width:160px;margin:2px}p::first-letter{font-size:200%;color:#c00}" +
        "p::first-line{color:#080;font-weight:bold}.big{font-size:20px}.hide{display:none}p:hover{background:#eee}";

    private static string Html(string[] classes, string[] texts)
    {
        var sb = new StringBuilder("<!DOCTYPE html><html><head><style>").Append(Css).Append("</style></head><body>");
        for (int i = 0; i < Items; i++)
        {
            sb.Append("<p id=p").Append(i).Append(" class=\"").Append(classes[i]).Append("\"><span id=t").Append(i).Append('>')
              .Append(System.Net.WebUtility.HtmlEncode(texts[i])).Append("</span></p>");
        }

        return sb.Append("<div id=tail>after</div></body></html>").ToString();
    }

    private static string Describe(InteractivePage p) => p.Page.Styled.Dump() + "\n--\n" + p.Page.Boxes.Dump() + "\n--\n" + p.Page.Fragments.Dump();

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void EditsAndHoverOnAFirstLetterPageEqualAFreshPage(int seed)
    {
        var rng = new Random(seed);
        string[] classes = new string[Items];
        string[] texts = new string[Items];
        for (int i = 0; i < Items; i++)
        {
            classes[i] = string.Empty;
            texts[i] = "item " + i;
        }

        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 1200 };
        InteractivePage p = InteractivePage.Create(Html(classes, texts), options);
        for (int step = 0; step < 40; step++)
        {
            int i = rng.Next(Items);
            switch (rng.Next(3))
            {
                case 0:
                    texts[i] = Words[rng.Next(Words.Length)];
                    p.SetTextContent(Ix.Id(p, "t" + i), texts[i]);
                    break;
                case 1:
                    string token = rng.Next(2) == 0 ? "big" : "hide";
                    p.ToggleClass(Ix.Id(p, "p" + i), token);
                    var parts = new List<string>(classes[i].Split(' ', StringSplitOptions.RemoveEmptyEntries));
                    if (!parts.Remove(token))
                    {
                        parts.Add(token);
                    }

                    classes[i] = string.Join(' ', parts);
                    break;
                default:
                    p.HandlePointer(Ix.Move(20, 10 + 30 * rng.Next(Items), 2));
                    break;
            }

            InteractivePage fresh = InteractivePage.Create(Html(classes, texts), options);
            fresh.HandlePointer(Ix.Move(20, 10, 2));
            p.HandlePointer(Ix.Move(20, 10, 2));
            Assert.Equal(Describe(fresh), Describe(p));
        }
    }

    private const string MutableHead = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}p{width:160px;margin:2px}"
        + "p.cap::first-letter{font-size:200%;color:#c00}.big p.deep::first-letter{color:#00c}p.line::first-line{color:#080;font-weight:bold}"
        + ".outer::first-letter{font-size:30px;float:left}p:first-child::first-letter{text-transform:uppercase}p.gen::before{content:'go '}"
        + ".big{font-size:20px}.red{color:#900}.hide{display:none}.fl{float:left}.on{letter-spacing:2px}</style></head><body>";

    private const string MutableBody = "<div id=w1><p id=a class=cap><span id=a1>alpha</span> beta <b id=a2>gamma delta epsilon</b></p>"
        + "<p id=b class=line>one two three four five six seven eight</p></div><div id=w2><p id=c class=deep>deep text</p>"
        + "<div id=o class=outer><p id=d class=line><span id=d1>in</span> a nested block of words</p></div></div>"
        + "<div id=plain><p id=e><span id=e1>no rules</span> here</p><span id=f>x</span></div><p id=tail>tail</p>";

    private static (InteractivePage Page, MutableDocument Document) LoadMutable()
    {
        var md = MutableDocument.Parse(MutableHead + MutableBody);
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        return (p, md);
    }

    [Fact]
    public void ChangesBesideAFirstLetterArePatched()
    {
        (InteractivePage p, MutableDocument md) = LoadMutable();
        Find(md, "f").SetAttribute("class", "red");
        AssertSameAsFresh(p, md, "class");
        Find(md, "tail").FirstChild.SetData("other words");
        AssertSameAsFresh(p, md, "text");
        MutableNode made = md.CreateElement("p");
        made.SetAttribute("class", "cap line");
        made.AppendChild(md.CreateTextNode("inserted with a rule of its own"));
        Find(md, "plain").AppendChild(made);
        AssertSameAsFresh(p, md, "insert");
        Find(md, "plain").RemoveChild(made);
        AssertSameAsFresh(p, md, "remove");
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Fact]
    public void ChangesInsideAFirstLetterBlockBuildThatBlockOnly()
    {
        (InteractivePage p, MutableDocument md) = LoadMutable();
        Find(md, "a1").FirstChild.SetData("\"quoted");
        AssertSameAsFresh(p, md, "text");
        Find(md, "a").SetAttribute("class", "cap big");
        AssertSameAsFresh(p, md, "class");
        Find(md, "a").RemoveChild(Find(md, "a1"));
        AssertSameAsFresh(p, md, "remove");
        Find(md, "d").AppendChild(md.CreateTextNode(" more"));
        AssertSameAsFresh(p, md, "append");
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Fact]
    public void AFirstLetterBlockThatScrollsOrHoldsAControlIsBuiltAgainAloneAndKeepsItsState()
    {
        const string Body = "<style>.box::first-letter{font-size:200%}.box{width:150px;height:36px;overflow:hidden}"
            + "#tall{overflow:auto}.gone{display:none}</style><div id=tall class=box><p id=words>one two three four five six seven eight nine ten, and then on until the box has far more to show than fits it at once</p></div>"
            + "<div id=form class=box><span id=label>name</span><input id=in><textarea id=area></textarea></div><span id=cut class=box>cut</span><p id=after>after</p>";
        var md = MutableDocument.Parse(MutableHead + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.ScrollTo(Find(md, "tall"), new ScrollToOptions { Top = 25 });
        p.Focus(p.NodeOf(Find(md, "in")));
        p.InsertText("typed");
        var random = new Random(7);
        string[] ids = ["words", "label", "cut", "after"];
        for (int step = 0; step < 30; step++)
        {
            MutableNode target = Find(md, ids[random.Next(ids.Length)]);
            if (random.Next(2) == 0)
            {
                target.SetTextContent("words " + step + " that wrap onto a second line and a third one too, then a fourth, a fifth and a sixth one");
            }
            else
            {
                target.SetAttribute("class", target.GetAttribute("class") == "big" ? "red" : "big");
            }

            p.Flush();
            Assert.Equal(25, p.Layout.ScrollTop(p.NodeOf(Find(md, "tall"))));
            Assert.Equal(Find(md, "in"), p.MutableNodeOf(p.FocusedElement));
            AssertSameAsFresh(p, md, "step " + step, settle: page =>
            {
                page.ScrollTo(Ix.Id(page, "tall"), new ScrollToOptions { Top = 25 });
                page.Focus(Ix.Id(page, "in"));
                if (page.GetValue(Ix.Id(page, "in")) != "typed")
                {
                    page.InsertText("typed");
                }

                page.ScrollTo(Ix.Id(page, "form"), new ScrollToOptions { Top = 0 });
                page.Page.Scroll.SetViewportOffset(0, 0);
            });
        }

        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
    }

    [Fact]
    public void AStyleSheetAddedToAFirstLetterPageIsFollowedInPlace()
    {
        (InteractivePage p, MutableDocument md) = LoadMutable();
        void Add(string css)
        {
            Find(md, "f").SetInnerHtml("<style>" + css + "</style>");
            AssertSameAsFresh(p, md, css);
        }

        Add("#tail{color:#00c}");
        Add("#a{font-size:18px}");
        Add("p.cap::first-letter{font-size:300%}");
        Add("@font-face{font-family:Nobody;src:local('Liberation Mono')}");
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
        Add("#tail{font-family:Other}@font-face{font-family:Other;src:local('Liberation Mono')}");
        Assert.True(p.MutationRebuildCount == 0, p.LastMutationRebuildReason);
        Add("#f{color:#00c}");
        Add("#tail::first-letter{font-size:40px}");
        Assert.Equal("first line or letter", p.LastMutationRebuildReason);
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
    public void RandomEditsOnAMutableFirstLetterPageEqualAFreshPage(int seed)
    {
        (InteractivePage p, MutableDocument md) = LoadMutable();
        var random = new Random(seed);
        string[] ids = ["w1", "a", "a1", "a2", "b", "w2", "c", "o", "d", "d1", "plain", "e", "e1", "f", "tail"];
        string[] classes = ["", "cap", "line", "big", "red", "hide", "fl", "on", "cap line", "outer", "deep", "gen cap"];
        for (int step = 0; step < 60; step++)
        {
            string id = ids[random.Next(ids.Length)];
            MutableNode target = Find(md, id);
            if (target.IsNull)
            {
                continue;
            }

            int what = random.Next(7);
            if (what == 0)
            {
                MutableNode made = md.CreateElement("span");
                made.SetAttribute("class", classes[random.Next(classes.Length)]);
                made.AppendChild(md.CreateTextNode(Words[random.Next(Words.Length)]));
                target.InsertBefore(made, random.Next(2) == 0 ? target.FirstChild : default);
            }
            else if (what == 1 && !target.FirstChild.IsNull && target.FirstChild.GetAttribute("id") is null)
            {
                target.RemoveChild(target.FirstChild);
            }
            else if (what == 2 && !target.FirstChild.IsNull && target.FirstChild.Kind == NodeKind.Text)
            {
                target.FirstChild.SetData(Words[random.Next(Words.Length)]);
            }
            else if (what == 3)
            {
                target.AppendChild(md.CreateTextNode(Words[random.Next(Words.Length)]));
            }
            else if (what == 4 && id is not ("w1" or "w2" or "plain"))
            {
                Find(md, "plain").InsertBefore(target, default);
                if (random.Next(2) == 0 && !Find(md, "w1").IsNull)
                {
                    Find(md, "w1").InsertBefore(target, Find(md, "w1").FirstChild);
                }
            }
            else
            {
                target.SetAttribute("class", classes[random.Next(classes.Length)]);
            }

            AssertSameAsFresh(p, md, "seed " + seed + " step " + step + " " + id + " " + what);
        }
    }
}
