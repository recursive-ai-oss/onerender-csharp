using OneRender.Image;
using OneRender.Layout;
using OneRender.TestSupport;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>A positioned child of a grid container is placed among its siblings' fragments by tree order, not by the slots its box and theirs happen to occupy.</summary>
public class GridAbsoluteOrderTests
{
    [Fact]
    public void AnItemInsertedBeforeAPositionedChildComesFirstInTheContainersFragments()
    {
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("div", GameUiScene.Declaration("display:block;width:200px"));
        StyledNode grid = tree.AddElement(root, "span", GameUiScene.Declaration("display:grid;border:2px solid #00f"));
        StyledNode fixedDiv = tree.AddElement(grid, "div", GameUiScene.Declaration("display:block;position:fixed;top:5px"));
        var page = new LivePage(tree, new LivePageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        page.Flush();

        // The new box takes a slot after the positioned box's, but stands before it in the tree.
        tree.InsertElement(grid, fixedDiv, "section", GameUiScene.Declaration("display:block;height:10px"));
        page.Flush();

        var tags = new List<string>();
        Fragment gridFrag = default;
        var stack = new Stack<Fragment>();
        stack.Push(page.Fragments.Root);
        while (stack.Count > 0 && gridFrag.IsNull)
        {
            Fragment f = stack.Pop();
            if (f.Kind == FragmentKind.Box && f.Box.Node.Equals(grid))
            {
                gridFrag = f;
                break;
            }

            for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
        }

        Assert.False(gridFrag.IsNull);
        for (Fragment c = gridFrag.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == FragmentKind.Box)
            {
                tags.Add(c.Box.Node.TagName);
            }
        }

        Assert.Equal(["section", "div"], tags);
    }
}
