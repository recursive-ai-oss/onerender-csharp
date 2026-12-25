using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A change that may move every style (a style sheet added, edited or removed) leaves a page with pictures in generated content and markers,
/// controls with styled parts or an open dialog as building it does, without building it again.
/// </summary>
public class FullRestyleInPlaceTests
{
    private const string Html = "<!DOCTYPE html><html lang=en><head><style>body{margin:0;font:14px Liberation Sans}" +
        ".pic::before{content:url(a.png) ' before ' url(b.png)}.pic::after{content:' after ' url(a.png)}li.img::marker{content:url(a.png)}" +
        "input::file-selector-button{color:green;padding:2px 8px}select::picker(select){color:red}dialog::backdrop{background:#0003}</style></head>" +
        "<body><p class=pic id=a>pictured <b>bold</b></p><ul><li class=img>one</li><li>two</li></ul><div id=w><span class=pic>inline</span></div>" +
        "<input type=file id=f><select><option>first<option>second</select><dialog id=d><p class=pic>in a dialog</p></dialog><p>after</p></body></html>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 500 };

    private static readonly string[] Sheets =
    [
        "body{color:#123}", "p{font-size:20px}", "*{letter-spacing:1px}", ".pic{display:none}", ".pic::before{content:'plain '}", "#w{font-weight:bold}",
        "input::file-selector-button{color:blue}", "li{font-size:11px}",
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SheetsThatComeAndGoAreAppliedInPlace(bool underModal)
    {
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage p = InteractivePage.Create(md, Options());
        if (underModal)
        {
            p.ShowModal(p.NodeOf(md.GetElementById("d")));
            p.Flush();
        }

        HtmlPage page = p.Page;
        MutableNode head = md.DocumentElement.FirstChild;
        foreach (string css in Sheets)
        {
            MutableNode style = md.CreateElement("style");
            style.SetTextContent(css);
            head.AppendChild(style);
            Same(p, md, underModal, "added " + css);
            head.RemoveChild(style);
            Same(p, md, underModal, "removed " + css);
        }

        Assert.True(ReferenceEquals(page, p.Page), p.LastMutationRebuildReason);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void SheetsInAnyOrderEqualABuild(int seed)
    {
        var random = new Random(seed);
        MutableDocument md = MutableDocument.Parse(Html);
        InteractivePage p = InteractivePage.Create(md, Options());
        HtmlPage page = p.Page;
        MutableNode head = md.DocumentElement.FirstChild;
        var shown = new List<MutableNode>();
        for (int step = 0; step < 24; step++)
        {
            if (shown.Count > 0 && random.Next(5) < 2)
            {
                int k = random.Next(shown.Count);
                head.RemoveChild(shown[k]);
                shown.RemoveAt(k);
            }
            else
            {
                MutableNode style = md.CreateElement("style");
                style.SetTextContent(Sheets[random.Next(Sheets.Length)]);
                head.AppendChild(style);
                shown.Add(style);
            }

            Same(p, md, false, $"seed {seed} step {step}");
        }

        Assert.True(ReferenceEquals(page, p.Page), p.LastMutationRebuildReason);
    }

    private static void Same(InteractivePage p, MutableDocument md, bool modal, string where) =>
        StructuralEditEqualityTests.AssertSameAsFresh(p, md, where, Options(), x =>
        {
            // The document keeps which dialog is modal; a page made from a copy of it is told again.
            if (modal && !ReferenceEquals(x, p))
            {
                Node d = Ix.Id(x, "d");
                x.CloseDialog(d);
                x.ShowModal(Ix.Id(x, "d"));
                x.Flush();
            }
        });
}
