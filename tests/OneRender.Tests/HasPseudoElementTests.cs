using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A state change gives and takes <c>::before</c>, <c>::after</c> and <c>::marker</c> boxes anywhere on the page through <c>:has()</c>,
/// whether the pseudo-element rule selects through it or only a rule for the element it sits on does.
/// </summary>
public class HasPseudoElementTests
{
    // The first rule makes state changes look at pseudo-elements at all.
    private const string Hover = "html,body{margin:0}body{font:14px Liberation Sans}a:hover::before{content:'> '}";

    private const string Body = "<div id=w><div><input type=checkbox id=b></div></div><a href=#>link</a>"
        + "<section><p class=far>far</p><ul><li class=item>item</li></ul></section><p>end</p>";

    [Theory]
    [InlineData("body:has(#b:checked) .far::before{content:'on '}")]
    [InlineData("body:has(#b:checked) { & .far::after{content:' on'} }")]
    [InlineData("@media screen{body:has(:checked) .far:before{content:'on '}}")]
    [InlineData(".far::before{content:var(--t,'off ')}body:has(#b:checked) .far{--t:'on '}")]
    [InlineData("section .far::before{content:var(--t,'off ')}body:has(#b:checked) section{--t:'on '}")]
    [InlineData(".far::before{content:'x ';color:inherit}body:has(#b:checked) .far{display:none}")]
    [InlineData("body:has(#b:checked) .item{list-style:square inside}")]
    [InlineData("body:has(#b:checked) .item{display:block}.item::marker{content:'* '}")]
    [InlineData("#w:has(:checked)~section .far::before{content:'on '}")]
    public void TheBoxesEqualThoseOfAPageBuiltInThatState(string rules)
    {
        string page = $"<!DOCTYPE html><style>{Hover}{rules}</style><body>{Body}";
        MutableDocument md = MutableDocument.Parse(page);
        using InteractivePage p = Make(md);
        using InteractivePage off = Make(MutableDocument.Parse(page));
        using InteractivePage on = Make(MutableDocument.Parse(page.Replace("id=b>", "id=b checked>", StringComparison.Ordinal)));
        Assert.NotEqual(Dump(off), Dump(on));
        for (int i = 0; i < 4; i++)
        {
            p.Click(p.NodeOf(Find(md, "b")), i);
            p.Flush();
            Assert.Equal(Dump(i % 2 == 0 ? on : off), Dump(p));
        }
    }

    private static InteractivePage Make(MutableDocument md) =>
        InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 640, ViewportHeight = 360 });

    private static string Dump(InteractivePage p) => p.Page.Fragments.Dump();

    private static MutableNode Find(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        throw new InvalidOperationException("no element " + id);
    }
}
