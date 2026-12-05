using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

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
}
