using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>A canvas that is resized and a control or bar whose value attribute changes are built again alone.</summary>
public class AttributeAloneInPlaceTests
{
    private const string Html = "<!DOCTYPE html><style>body{margin:0;font:14px Liberation Sans}.f{display:flex;gap:4px}canvas{background:#ddd}</style>" +
        "<p>before <canvas id=c width=40 height=30>fallback</canvas> after</p><div class=f><canvas id=d></canvas><span>x</span></div>" +
        "<input id=r type=range min=0 max=100><input id=b type=button value=Go><input id=s type=submit><input id=t dir=auto><input id=n type=number value=3><input id=h type=hidden>" +
        "<input id=k type=color><progress id=p max=10></progress><meter id=m max=10></meter><p>after</p>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 500 };

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomChangesEqualABuild(int seed)
    {
        var random = new Random(seed);
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        HtmlPage page = p.Page;
        var log = new List<string>();
        for (int step = 0; step < 40; step++)
        {
            string id = "cdrbstnhkpm"[random.Next(11)].ToString();
            string name = id is "c" or "d" ? (random.Next(2) == 0 ? "width" : "height") : "value";
            string value = id == "k" ? (random.Next(2) == 0 ? "#ff0000" : "#00ff00") : id == "t" && random.Next(2) == 0 ? "\u05D0\u05D1" : random.Next(5) == 0 ? "" : random.Next(1, 120).ToString(System.Globalization.CultureInfo.InvariantCulture);
            MutableNode e = md.GetElementById(id);
            if (random.Next(6) == 0)
            {
                e.RemoveAttribute(name);
                value = "(removed)";
            }
            else
            {
                e.SetAttribute(name, value);
            }

            log.Add($"{step}: {id} {name}={value}");
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, string.Join(", ", log), Options());
            Assert.True(ReferenceEquals(page, p.Page), string.Join(", ", log) + ": " + p.LastMutationRebuildReason);
        }
    }

    [Fact]
    public void FocusStaysOnAControlWhoseValueChanges()
    {
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Flush();
        p.Focus(Ix.Id(p, "r"));
        md.GetElementById("r").SetAttribute("value", "80");
        p.Flush();
        Assert.Equal("r", Ix.IdOf(p.FocusedElement));
    }
}
