using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>Edits that move or resize an anchor, or change what a fallback sees, leave an anchored page equal to one built from the edited markup.</summary>
public class AnchorIncrementalTests
{
    private static readonly string[] Ids = ["pad", "anc", "box", "area", "fb", "scr", "inner"];

    private static readonly string[] Styles =
    [
        "height:10px", "height:60px", "height:150px", "margin-left:30px", "margin-left:200px", "width:10px", "width:120px", "display:none", "display:block", "",
    ];

    private static string Html(Dictionary<string, string> style)
    {
        string S(string id) => style.TryGetValue(id, out string? v) ? v : string.Empty;
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html><head><style>body{margin:0}#cb{position:relative;width:300px;height:300px}")
            .Append("#anc{anchor-name:--a;width:40px;height:30px;background:#f00}")
            .Append("#box{position:absolute;position-anchor:--a;left:anchor(right);top:anchor(bottom);width:30px;height:20px}")
            .Append("#area{position:absolute;position-anchor:--a;position-area:top left;width:25px;height:25px}")
            .Append("#fb{position:absolute;position-anchor:--a;position-area:left;width:150px;height:10px;position-try-fallbacks:flip-inline,--t}")
            .Append("#scr{overflow:auto;width:100px;height:60px}#inner{height:200px}")
            .Append("@position-try --t{position-area:bottom;height:15px}</style></head><body><div id=cb>")
            .Append("<div id=pad style=\"").Append(S("pad")).Append("\"></div>")
            .Append("<div id=anc style=\"").Append(S("anc")).Append("\"></div>")
            .Append("<div id=box style=\"").Append(S("box")).Append("\"></div>")
            .Append("<div id=area style=\"").Append(S("area")).Append("\"></div>")
            .Append("<div id=fb style=\"").Append(S("fb")).Append("\"></div>")
            .Append("<div id=scr style=\"").Append(S("scr")).Append("\"><div id=inner style=\"").Append(S("inner")).Append("\"></div></div>")
            .Append("</div></body></html>");
        return sb.ToString();
    }

    private static string Describe(InteractivePage p)
    {
        var sb = new StringBuilder();
        foreach (string id in Ids)
        {
            sb.Append(id).Append('=');
            sb.Append(p.Page.Fragments.TryGetBorderBox(p.Page.Document.GetElementById(id), out Rect r) ? r.ToString() : "none").Append(';');
        }

        return sb.ToString();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomEditsOfAnchorsAndTheirNeighboursEqualAFreshPage(int seed)
    {
        var rng = new Random(seed);
        var style = new Dictionary<string, string>();
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 600 };
        InteractivePage p = InteractivePage.Create(Html(style), options);
        for (int step = 0; step < 120; step++)
        {
            string id = Ids[rng.Next(Ids.Length)];
            string v = Styles[rng.Next(Styles.Length)];
            style[id] = v;
            p.SetAttribute(p.Page.Document.GetElementById(id), "style", v);
            InteractivePage fresh = InteractivePage.Create(Html(style), options);
            Assert.True(Describe(p) == Describe(fresh), $"seed {seed} step {step} ({id}: {v})\n edited: {Describe(p)}\n fresh:  {Describe(fresh)}");
        }
    }
}
