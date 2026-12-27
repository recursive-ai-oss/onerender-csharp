using System.Text;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// A whole table is taken from the layout before with the box around it, and the content of a cell with the cell; the page is as a build of the
/// same document makes it.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class TableReuseTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px/18px Liberation Sans}"
        + "table{border-spacing:2px}.c{border-collapse:collapse}td,th{border:1px solid #888;padding:2px}.thick{border:5px solid #c00}"
        + ".top{vertical-align:top}.bottom{vertical-align:bottom}.base{vertical-align:baseline}.tall{height:70px}.pc{height:50%}"
        + ".rel{position:relative}.abs{position:absolute;right:0;top:0}.gone{visibility:collapse}.hide{display:none}.big{font-size:22px}"
        + ".sc{overflow:auto;height:80px}.fc{display:flow-root}.fx{display:flex;flex-direction:column}p{margin:3px 0}</style></head><body>";

    private static string Table(string k, string cls) =>
        "<table class='" + cls + "' id=tab" + k + "><caption>caption " + k + "</caption><colgroup><col id=col" + k + "><col><col></colgroup>"
        + "<thead><tr><th>head</th><th class=bottom>low</th><th>x</th></tr></thead><tbody id=tb" + k + ">"
        + "<tr id=r" + k + "><td id=a" + k + ">one<br>two<br>three</td><td id=b" + k + ">middle</td><td class=top><div id=c" + k + ">top block</div><p>more</p></td></tr>"
        + "<tr><td class=bottom><p id=d" + k + ">bottom</p></td><td class=base><span id=e" + k + " class=big>base</span></td><td class=base>line<br>two</td></tr>"
        + "<tr class=tall><td><div class=pc id=f" + k + ">half</div></td><td class=rel><span class=abs id=g" + k + ">9</span>badge</td><td><span class=abs>out</span><div class=fc><p id=h" + k + ">root</p></div></td></tr>"
        + "<tr><td colspan=2 id=i" + k + ">spans two columns of the table</td><td rowspan=2 id=j" + k + ">spans two rows</td></tr>"
        + "<tr><td>x</td><td><table><tr><td id=n" + k + ">nested</td><td>cell<br>two</td></tr></table></td></tr></tbody></table>";

    private static readonly string[] Ids = ["a", "b", "c", "d", "e", "f", "g", "h", "i", "j", "n"];

    private static readonly string[] Texts = ["", "a", "some longer words that wrap onto more lines", "mid dle", "9"];
    private static readonly string[] CellClasses = ["", "big", "thick", "top", "bottom", "base", "pc", "hide"];
    private static readonly string[] RowClasses = ["", "gone", "tall", "rel"];
    private static readonly string[] OutsideClasses = ["", "big", "tall"];

    private static string Body =>
        "<p id=before>before</p><div>" + Table("1", "") + "</div><div class=fx><div>" + Table("2", "c") + "</div></div>"
        + "<div class=rel><div class=sc><div>" + Table("3", "c") + "</div></div></div><div><div>" + Table("4", "") + "</div></div><p id=after>after</p>";

    private static (InteractivePage Page, MutableDocument Document) Load()
    {
        var md = MutableDocument.Parse(Head + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load", Options());
        return (p, md);
    }

    [Fact]
    public void TablesAreTakenFromTheLayoutBefore()
    {
        (InteractivePage p, MutableDocument md) = Load();
        Find(md, "before").SetTextContent("another text before them");
        Find(md, "after").SetAttribute("class", "big");
        AssertSameAsFresh(p, md, "outside", Options());
        Assert.True(p.Page.Updater!.ReusedSubtrees >= 4, "reused " + p.Page.Updater.ReusedSubtrees);
    }

    // What is remembered of a table for row edits is kept by the fragments of its cells, which a copy of the table moves.
    [Theory]
    [InlineData("table{width:100%}")]
    [InlineData("table{table-layout:fixed;width:400px}")]
    public void ATakenTableStillLaysOutItsRowsAlone(string sheet)
    {
        int was = BlockLayoutEngine.TableRowEditsMinRows;
        BlockLayoutEngine.TableRowEditsMinRows = 0;
        try
        {
            var sb = new StringBuilder("<!DOCTYPE html><style>html,body{margin:0}body{font:14px Liberation Sans}" + sheet + "</style><body><p id=p>a</p><div><div><table><tbody id=b>");
            for (int i = 0; i < 20; i++)
            {
                sb.Append("<tr><td>abc</td><td>abc</td></tr>");
            }

            MutableDocument md = MutableDocument.Parse(sb.Append("</tbody></table></div></div>").ToString());
            var p = InteractivePage.Create(md, Options());
            p.Flush();
            MutableNode cell = md.Root.QuerySelector("#b").FirstChild.NextSibling.FirstChild;
            for (int round = 0; round < 3; round++)
            {
                // A paragraph more above the table: every fragment after it gets another place in the tree.
                Find(md, "p").SetTextContent(new string('a', round + 2));
                MutableNode more = md.CreateElement("p");
                more.SetTextContent("more");
                md.Root.QuerySelector("body").InsertBefore(more, Find(md, "p"));
                AssertSameAsFresh(p, md, "above", Options());
                int before = p.Page.Updater!.TableRowLayouts;
                cell.SetTextContent(round % 2 == 0 ? "ab" : "abc");
                AssertSameAsFresh(p, md, "cell", Options());
                Assert.True(round == 0 || p.Page.Updater!.TableRowLayouts > before, p.Page.Updater!.TableRefusal);
            }
        }
        finally
        {
            BlockLayoutEngine.TableRowEditsMinRows = was;
        }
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
    public void RandomEditsEqualAFreshPage(int seed)
    {
        (InteractivePage p, MutableDocument md) = Load();
        var rng = new Random(seed);
        for (int step = 0; step < 60; step++)
        {
            string k = (rng.Next(4) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            string id = Ids[rng.Next(Ids.Length)] + k;
            int op = rng.Next(12);
            string text = Texts[rng.Next(Texts.Length)];
            switch (op)
            {
                case 0:
                    Find(md, rng.Next(2) == 0 ? "before" : "after").SetTextContent(text);
                    break;
                case 1:
                case 2:
                    Find(md, id).SetTextContent(text);
                    break;
                case 3:
                    Find(md, id).SetAttribute("class", CellClasses[rng.Next(CellClasses.Length)]);
                    break;
                case 4:
                    Find(md, "col" + k).SetAttribute("class", rng.Next(2) == 0 ? "gone" : "");
                    break;
                case 5:
                    Find(md, "r" + k).SetAttribute("class", RowClasses[rng.Next(RowClasses.Length)]);
                    break;
                case 6:
                    Find(md, "tab" + k).SetAttribute("class", rng.Next(2) == 0 ? "" : "c");
                    break;
                case 7:
                    Find(md, "tb" + k).AppendChild(Row(md, "added " + text));
                    break;
                case 8:
                    Find(md, "tab" + k).SetAttribute("style", rng.Next(2) == 0 ? "width:" + (150 + rng.Next(400)) + "px" : "height:" + (100 + rng.Next(300)) + "px");
                    break;
                default:
                    Find(md, rng.Next(2) == 0 ? "before" : "after").SetAttribute("class", OutsideClasses[rng.Next(OutsideClasses.Length)]);
                    break;
            }

            AssertSameAsFresh(p, md, "seed " + seed + " step " + step + " op " + op + " " + id, Options());
        }
    }

    private static MutableNode Row(MutableDocument md, string text)
    {
        MutableNode row = md.CreateElement("tr");
        for (int i = 0; i < 3; i++)
        {
            MutableNode cell = md.CreateElement("td");
            cell.SetTextContent(text);
            row.AppendChild(cell);
        }

        return row;
    }
}
