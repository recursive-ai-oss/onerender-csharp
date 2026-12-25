using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Children and legends that come and go in a fieldset leave the page as building it does, without building it again: the fieldset
/// alone is made again.
/// </summary>
public class FieldsetInPlaceTests
{
    private const string Html = "<!DOCTYPE html><html lang=en><head><style>body{margin:0;font:14px Liberation Sans}" +
        ".flex{display:flex;gap:4px}.grid{display:grid;grid-template-columns:1fr 1fr}.sc{height:60px;overflow:auto}" +
        "dialog::backdrop{background:#0003}</style></head><body><p>before</p><form>" +
        "<fieldset id=a><legend id=la>Plain <b>legend</b></legend><label>name <input id=i1></label><div>row</div></fieldset>" +
        "<fieldset id=b class=flex><legend id=lb>Flex</legend><span>one</span><span>two</span></fieldset>" +
        "<fieldset id=c class=grid><span>one</span> loose text <span>two</span></fieldset>" +
        "<fieldset id=d class=sc><legend>Outer</legend><fieldset id=e><legend>Inner</legend><input type=checkbox></fieldset><p>tall</p><p>tall</p></fieldset>" +
        "<fieldset id=f></fieldset></form><p>after</p></body></html>";

    private static readonly string[] Fieldsets = ["a", "b", "c", "d", "e", "f"];

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 500 };

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void RandomEditsInFieldsetsEqualABuild(int seed)
    {
        var random = new Random(seed);
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        HtmlPage page = p.Page;
        var kept = new List<MutableNode>();
        foreach (string id in Fieldsets)
        {
            kept.Add(md.GetElementById(id));
        }

        var log = new List<string>();
        for (int step = 0; step < 40; step++)
        {
            MutableNode set = kept[random.Next(kept.Count)];
            MutableNode at = set;
            if (random.Next(4) == 0 && !set.FirstChild.IsNull && set.FirstChild.Kind == NodeKind.Element && set.FirstChild.LocalName == "legend")
            {
                at = set.FirstChild;
            }

            var children = new List<MutableNode>();
            for (MutableNode c = at.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                children.Add(c);
            }

            int what = random.Next(6);
            log.Add($"{step}:{what} {at.LocalName} of {set.GetAttribute("id")}");
            if (what == 0)
            {
                MutableNode made = md.CreateElement(at.LocalName == "legend" ? "b" : random.Next(3) == 0 ? "legend" : "div");
                made.SetTextContent("new " + step);
                if (children.Count > 0 && random.Next(2) == 0)
                {
                    at.InsertBefore(made, children[random.Next(children.Count)]);
                }
                else
                {
                    at.AppendChild(made);
                }
            }
            else if (what == 1 && children.Count > 0)
            {
                MutableNode gone = children[random.Next(children.Count)];
                if (!kept.Contains(gone))
                {
                    at.RemoveChild(gone);
                }
            }
            else if (what == 2 && children.Count > 1)
            {
                at.InsertBefore(children[^1], children[0]);
            }
            else if (what == 3)
            {
                at.AppendChild(md.CreateTextNode(random.Next(3) == 0 ? " " : "text " + step));
            }
            else if (what == 4 && children.FindIndex(c => c.Kind == NodeKind.Text) is >= 0 and int t)
            {
                children[t].SetData(random.Next(3) switch { 0 => "", 1 => "  ", _ => "changed " + step });
            }
            else if (what == 5)
            {
                at.SetAttribute("style", random.Next(2) == 0 ? "color:#900" : "padding-left:9px");
            }

            StructuralEditEqualityTests.AssertSameAsFresh(p, md, string.Join(", ", log), Options());
            Assert.True(ReferenceEquals(page, p.Page), string.Join(", ", log) + ": " + p.LastMutationRebuildReason);
        }
    }

    [Fact]
    public void ARebuiltFieldsetKeepsItsScrollPositionAndFocus()
    {
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage p = InteractivePage.Create(md, Options());
        Node d = Ix.Id(p, "d");
        p.Focus(Ix.Id(p, "i1"));
        Assert.True(p.ScrollElementTo(d, 0, 20));
        HtmlPage page = p.Page;
        md.GetElementById("d").AppendChild(md.CreateElement("div"));
        md.GetElementById("a").AppendChild(md.CreateElement("div"));
        p.Flush();
        Assert.True(ReferenceEquals(page, p.Page), p.LastMutationRebuildReason);
        Assert.Equal("i1", Ix.IdOf(p.FocusedElement));
        Assert.Equal(20, p.Layout.ScrollTop(Ix.Id(p, "d")));
    }
}
