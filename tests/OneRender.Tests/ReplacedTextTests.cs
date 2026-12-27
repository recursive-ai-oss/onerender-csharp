using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// A text node put in the place of another (<c>textContent</c>) keeps the box of the old one: equal text paints nothing, other text is painted in
/// place, and the page is as a build of the same document makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class ReplacedTextTests
{
    private const string Page = "<!DOCTYPE html><html><head><style>body{margin:0;font:12px Liberation Sans}p,div{margin:0}.d{display:inline-block;width:30px}"
        + ".e{width:60px;overflow:hidden;white-space:nowrap;text-overflow:ellipsis}.f{display:flex}.s{position:sticky;top:0;background:#ddd}"
        + "button{width:80px}.price::first-letter{color:red;font-size:20px}.lead::first-line{color:green}</style></head><body><div class=s id=h>head</div><p><span class=d id=a>00</span><span class=d id=b>00</span> <span id=c>words</span></p>"
        + "<div class=e id=e>a long line that is cut off</div><div class=f><span id=f>one</span><span id=g>two</span></div><button id=k>go</button>"
        + "<div id=m>first<br>second</div><pre id=r>pre  text</pre><table><tr><td id=t>cell</table><p id=tail>tail</p><div contenteditable id=x>typed</div><div class=price id=q>price</div><div class=lead><div><span id=l>lead words</span></div></div></body></html>";

    private static readonly string[] Ids = ["a", "b", "c", "e", "f", "g", "h", "k", "m", "r", "t", "tail", "x", "q", "l"];

    private static readonly string[] Words = ["00", "01", "19", "words", "  ", "", "a longer run of words that wraps onto more than one line of the page, surely", "two\nlines"];

    private static (InteractivePage, MutableDocument, Painter, RetainedDisplayList) Load()
    {
        var md = MutableDocument.Parse(Page);
        InteractivePage p = InteractivePage.Create(md, Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        p.Repaint(painter, retained, Painting(p));
        return (p, md, painter, retained);
    }

    // What the textContent setter does (DOM 4.4): the children go and one text node comes, or none.
    private static void Put(MutableDocument md, MutableNode element, string text)
    {
        while (!element.FirstChild.IsNull)
        {
            element.RemoveChild(element.FirstChild);
        }

        if (text.Length > 0)
        {
            element.AppendChild(md.CreateTextNode(text));
        }
    }

    private static PaintOptions Painting(InteractivePage p) => new(400, 300) { Scroll = p.Page.Scroll };

    [Theory]
    [InlineData("a")]
    [InlineData("c")]
    [InlineData("e")]
    [InlineData("f")]
    [InlineData("h")]
    [InlineData("k")]
    [InlineData("t")]
    public void EqualTextPaintsAndDamagesNothing(string id)
    {
        (InteractivePage p, MutableDocument md, Painter painter, RetainedDisplayList retained) = Load();
        MutableNode element = Find(md, id);
        string text = element.TextContent!;
        PaintOptions options = Painting(p);
        for (int step = 0; step < 3; step++)
        {
            retained.ClearDamage();
            int patched = painter.PatchedPaints;
            int version = p.Page.Fragments.Version;
            Put(md, element, text);
            p.Repaint(painter, retained, in options);
            Assert.Equal(version, p.Page.Fragments.Version);
            Assert.True(retained.Damage.IsEmpty);
            Assert.True(painter.PatchedPaints <= patched + 1 && painter.LastPatchDecline == 0, $"declined {painter.LastPatchDecline}");
        }

        AssertSameAsFresh(p, md, id);
    }

    [Theory]
    [InlineData("a", "01")]
    [InlineData("c", "wards")]
    [InlineData("g", "six")]
    [InlineData("t", "sell")]
    public void AChangedDigitIsPatched(string id, string text)
    {
        (InteractivePage p, MutableDocument md, Painter painter, RetainedDisplayList retained) = Load();
        PaintOptions options = Painting(p);
        // The first layout after a load may store a flex or table page's fragments in another order, which paints in full once.
        Put(md, Find(md, id), "zz");
        p.Repaint(painter, retained, in options);
        var before = new RetainedDisplayList();
        PatchAroundWholeBoxesTests.Full(p, before, in options);
        retained.ClearDamage();
        int patched = painter.PatchedPaints;
        Put(md, Find(md, id), text);
        p.Repaint(painter, retained, in options);
        Assert.True(painter.PatchedPaints == patched + 1, $"declined {painter.LastPatchDecline}");
        Assert.False(retained.Damage.IsEmpty);
        PatchAroundWholeBoxesTests.Equal(p, before.Current, retained, in options, id);
        AssertSameAsFresh(p, md, id);
    }

    // Text that is, or can be part of, a first letter or line is split from its node, and is removed and placed as before.
    [Theory]
    [InlineData("q", "price")]
    [InlineData("q", "cost")]
    [InlineData("l", "lead words")]
    [InlineData("l", "other words")]
    public void TextOfAFirstLetterOrLineIsAsAFreshPage(string id, string text)
    {
        (InteractivePage p, MutableDocument md, Painter painter, RetainedDisplayList retained) = Load();
        PaintOptions options = Painting(p);
        var before = new RetainedDisplayList();
        PatchAroundWholeBoxesTests.Full(p, before, in options);
        retained.ClearDamage();
        Put(md, Find(md, id), text);
        p.Repaint(painter, retained, in options);
        PatchAroundWholeBoxesTests.Equal(p, before.Current, retained, in options, id);
        AssertSameAsFresh(p, md, id);
        Assert.Equal(0, p.MutationRebuildCount);
    }

    [Fact]
    public void AShadowTreeElsewhereDoesNotStopIt()
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><body><div id=host></div><p id=a>00</p>");
        MutableNode host = Find(md, "host");
        host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open)).AppendChild(md.CreateElement("slot"));
        Put(md, host, "slotted");
        InteractivePage p = InteractivePage.Create(md, Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        p.Repaint(painter, retained, Painting(p));
        int version = p.Page.Fragments.Version;
        Put(md, Find(md, "a"), "00");
        p.Repaint(painter, retained, Painting(p));
        Assert.Equal(version, p.Page.Fragments.Version);

        // Text that a slot shows is placed as before.
        Put(md, host, "other");
        AssertSameAsFresh(p, md, "slotted");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void RandomReplacementsEqualAFreshPage(int seed)
    {
        (InteractivePage p, MutableDocument md, Painter painter, RetainedDisplayList retained) = Load();
        var random = new Random(seed);
        var done = new StringBuilder();
        for (int step = 0; step < 120; step++)
        {
            PaintOptions options = Painting(p);
            var before = new RetainedDisplayList();
            PatchAroundWholeBoxesTests.Full(p, before, in options);
            retained.ClearDamage();
            for (int n = 1 + random.Next(3); n > 0; n--)
            {
                string id = Ids[random.Next(Ids.Length)];
                MutableNode element = Find(md, id);
                string word = random.Next(3) == 0 ? element.TextContent! : Words[random.Next(Words.Length)];
                done.Append(' ').Append(id).Append("='").Append(word).Append('\'');
                MutableNode first = element.FirstChild;
                if (id == "m" && !first.IsNull && random.Next(2) == 0)
                {
                    // One text of several, beside an element that stays.
                    element.ReplaceChild(md.CreateTextNode(word), first);
                }
                else
                {
                    Put(md, element, word);
                }
            }

            p.Repaint(painter, retained, in options);
            PatchAroundWholeBoxesTests.Equal(p, before.Current, retained, in options, $"step {step}:{done}");
            if (step % 10 == 0)
            {
                AssertSameAsFresh(p, md, $"step {step}:{done}");
            }

            done.Clear();
        }

        Assert.Equal(0, p.MutationRebuildCount);
    }
}
