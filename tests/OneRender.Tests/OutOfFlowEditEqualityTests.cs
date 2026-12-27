using System.Linq;
using System.Text;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// Menus, tips and other boxes that stand out of the flow are shown, hidden, added, removed, moved and resized, and after every step the page is
/// as a build of the same document makes it: styles, boxes, fragments with their scrollable overflow, painted items, hit testing, and what the
/// viewport and every scroll container can be scrolled to. The boxes are absolutely positioned and fixed; their containing block is the parent,
/// a box above it, a scroll container, a transformed box or the page; the parents are flex containers and plain blocks; the page is shorter or
/// taller than the viewport. Between two full comparisons a script's questions about sizes are asked, as a script that measures a hidden menu does.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class OutOfFlowEditEqualityTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:14px/18px Liberation Sans}"
        + ".rel{position:relative}.fx{display:flex;gap:4px}.fc{display:flow-root}.pad{padding:4px;border:1px solid}.h{height:40px}"
        + ".scroll{overflow:auto;height:60px}.clip{overflow:hidden}.tf{transform:translateX(1px)}"
        + ".hid{display:none}.abs{position:absolute}.fix{position:fixed}"
        + ".at0{top:0;left:0}.at1{top:100%;left:0}.at2{right:0;top:10px}.at3{left:90%;top:-8px}.at4{bottom:-40px;right:-30px}.at5{top:650px;left:10px}.at6{left:470px;top:4px}"
        + ".s1{width:40px;height:10px}.s2{width:260px;height:120px}.s3{width:80%;height:900px}.s4{width:700px}.s5{width:100%}"
        + ".row{height:18px}p{margin:4px 0}</style></head><body>";

    // Every parent a menu can stand in, and the box above it where there is one.
    private static readonly string[] Parents = ["p0", "p1", "p2", "p3", "p4", "q5", "q6", "p7", "p8", "p9", "p10", "tail"];
    private static readonly string[] Holders = ["o0", "p1", "p2", "p3", "o4", "p5", "o6", "p9", "p0", "p7"];
    private static readonly string[] Labels = ["l0", "l4", "l5", "l7", "tail", "p2", "p3"];
    private static readonly string[] Places = ["", "at0", "at1", "at2", "at3", "at4", "at5", "at6"];
    private static readonly string[] Sizes = ["", "s1", "s2", "s3", "s4", "s5"];
    private static readonly string[] Texts = ["x", "menu", "a longer line of words for the menu that may wrap", "", "WWWWWWWWWWWW", "one two"];
    private const string Swap = "position:absolute;visibility:hidden;display:block";

    private static string Body(bool tall)
    {
        var sb = new StringBuilder(Head);
        // A flex anchor that is not positioned in a positioned bar: the menus' containing block lies above the box that is laid out for them.
        sb.Append("<div class='rel pad' id=o0><div class=fx id=p0><span id=l0>label</span><div class='abs at1 s2 hid' id=m0>menu <b>item</b></div><div class='abs hid' id=m1>static place</div></div></div>");
        // A positioned flex container and a positioned plain block: the containing block is the parent.
        sb.Append("<div class='rel fx h' id=p1>label<span class='abs at0 s5 hid' id=m2>x</span></div>");
        sb.Append("<div class=rel id=p2>label<span class='abs hid' id=m3>x</span></div>");
        // A plain block with nothing positioned above: the containing block is the page's.
        sb.Append("<div id=p3>plain<div class='abs at2 s2 hid' id=m4>menu</div></div>");
        sb.Append("<div class=rel id=o4><div class=fx><div class=fc id=p4>item<div class='abs at3 s1 hid' id=m5>tip</div></div><div id=l4>other</div></div></div>");
        // Scroll containers: one is the containing block, the other lets the menu out.
        sb.Append("<div class='rel scroll' id=p5><p id=l5>scrolled</p><div class=fx id=q5>in<div class='abs at1 s2 hid' id=m6>below the fold</div></div></div>");
        sb.Append("<div class=rel id=o6><div class=scroll id=p6><div class=fx id=q6>in<div class='abs at1 s2 hid' id=m7>out of the scroller</div></div><p>more</p><p>more</p><p>more</p></div></div>");
        // Fixed boxes: against the viewport, and against a transformed box.
        sb.Append("<div class=fx id=p7><span id=l7>flex</span><div class='fix at5 s2 hid' id=m8>fixed</div></div>");
        sb.Append("<div class='tf fx' id=p8>moved<div class='fix at4 s1 hid' id=m9>fixed in a transform</div></div>");
        sb.Append("<div class='rel clip h' id=p9>clipped<div class='abs at2 s3 hid' id=m10>half</div></div>");
        // A hidden box in the flow that a script shows out of flow to measure it.
        sb.Append("<div class=fx id=p10><span>swap</span><div class=hid id=m11>menu <b>item</b></div></div>");
        sb.Append("<div class=pad><p id=tail>tail</p></div>");
        for (int i = 0; tall && i < 60; i++)
        {
            sb.Append("<div class=row>row ").Append(i).Append("</div>");
        }

        return sb.Append("</body></html>").ToString();
    }

    private sealed class Menu(string id, string position, string place, string size, bool hidden)
    {
        public string Id = id, Position = position, Place = place, Size = size;
        public bool Hidden = hidden;

        public string Class => string.Join(' ', new[] { Position, Place, Size, Hidden ? "hid" : string.Empty }.Where(static s => s.Length > 0));
    }

    private static List<Menu> Menus() =>
    [
        new("m0", "abs", "at1", "s2", true), new("m1", "abs", "", "", true), new("m2", "abs", "at0", "s5", true), new("m3", "abs", "", "", true),
        new("m4", "abs", "at2", "s2", true), new("m5", "abs", "at3", "s1", true), new("m6", "abs", "at1", "s2", true), new("m7", "abs", "at1", "s2", true),
        new("m8", "fix", "at5", "s2", true), new("m9", "fix", "at4", "s1", true), new("m10", "abs", "at2", "s3", true), new("m11", "", "", "", true),
    ];

    private static void SetText(MutableDocument md, MutableNode n, string text)
    {
        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Text)
            {
                c.SetData(text);
                return;
            }
        }

        n.AppendChild(md.CreateTextNode(text));
    }

    // What a script reads: the sizes of one element, against a page built from the document as it is now. Nothing else of the page is looked at.
    private static void AssertSameSizes(InteractivePage p, MutableDocument md, string id, string where)
    {
        MutableNode n = Find(md, id);
        if (n.IsNull)
        {
            return;
        }

        (int w, int h) = (p.OffsetWidth(n), p.OffsetHeight(n));
        MutableDocument copy = MutableDocument.Create(md.Snapshot().Document);
        InteractivePage fresh = InteractivePage.Create(copy, Options());
        MutableNode m = Find(copy, id);
        (int fw, int fh) = (fresh.OffsetWidth(m), fresh.OffsetHeight(m));
        Assert.True(w == fw && h == fh, $"{where}: {id} is {w} x {h}, on a fresh page {fw} x {fh}");
    }

    [Theory]
    [MemberData(nameof(EditSeeds.With), 12, MemberType = typeof(EditSeeds))]
    public void RandomEditsOfOutOfFlowBoxesEqualAFreshPage(int seed)
    {
        // Bit 0: a page taller than the viewport. Bit 1: a script's questions between the full comparisons.
        bool tall = (seed & 1) != 0, asks = (seed & 2) != 0;
        var md = MutableDocument.Parse(Body(tall));
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        var random = new Random(seed);
        List<Menu> menus = Menus();
        int made = 0;
        for (int step = 0; step < 80; step++)
        {
            int what = random.Next(16);
            Menu menu = menus[random.Next(menus.Count)];
            MutableNode n = Find(md, menu.Id);
            string did;
            if (what < 6)
            {
                menu.Hidden = !menu.Hidden;
                n.SetAttribute("class", menu.Class);
                did = (menu.Hidden ? "hide " : "show ") + menu.Id;
            }
            else if (what == 6)
            {
                bool shown = n.GetAttribute("style") is null or "";
                n.SetAttribute("style", shown ? Swap : string.Empty);
                did = (shown ? "swap in " : "swap out ") + menu.Id;
            }
            else if (what == 7)
            {
                menu.Place = Places[random.Next(Places.Length)];
                n.SetAttribute("class", menu.Class);
                did = "place " + menu.Id + " " + menu.Place;
            }
            else if (what == 8)
            {
                menu.Size = Sizes[random.Next(Sizes.Length)];
                n.SetAttribute("class", menu.Class);
                did = "size " + menu.Id + " " + menu.Size;
            }
            else if (what == 9)
            {
                menu.Position = random.Next(5) switch { 0 => string.Empty, 1 or 2 => "fix", _ => "abs" };
                n.SetAttribute("class", menu.Class);
                did = "position " + menu.Id + " " + menu.Position;
            }
            else if (what == 10)
            {
                string text = Texts[random.Next(Texts.Length)];
                SetText(md, n, text);
                did = "text " + menu.Id + " '" + text + "'";
            }
            else if (what is 11 or 12)
            {
                var added = new Menu("n" + made++, random.Next(4) == 0 ? "fix" : "abs", Places[random.Next(Places.Length)], Sizes[random.Next(Sizes.Length)], random.Next(3) == 0);
                string parent = Parents[random.Next(Parents.Length)];
                MutableNode e = md.CreateElement(random.Next(2) == 0 ? "div" : "span");
                e.SetAttribute("id", added.Id);
                e.SetAttribute("class", added.Class);
                e.AppendChild(md.CreateTextNode(Texts[random.Next(Texts.Length)]));
                Find(md, parent).AppendChild(e);
                menus.Add(added);
                did = "add " + added.Id + " (" + added.Class + ") to " + parent;
            }
            else if (what == 13)
            {
                if (menus.Count < 4)
                {
                    continue;
                }

                n.Parent.RemoveChild(n);
                menus.Remove(menu);
                did = "remove " + menu.Id;
            }
            else if (what == 14)
            {
                // The containing block moves between the parent and a box further out.
                string holder = Holders[random.Next(Holders.Length)];
                Find(md, holder).ToggleClass("rel");
                did = "toggle rel on " + holder;
            }
            else
            {
                string label = Labels[random.Next(Labels.Length)], text = Texts[random.Next(Texts.Length)];
                SetText(md, Find(md, label), text);
                did = "text " + label + " '" + text + "'";
            }

            string where = $"seed {seed} step {step} ({did})";
            if (asks && random.Next(10) < 7)
            {
                AssertSameSizes(p, md, random.Next(3) == 0 ? Labels[random.Next(Labels.Length)] : menu.Id, where + " asked");
            }
            else
            {
                AssertSameAsFresh(p, md, where);
            }
        }

        AssertSameAsFresh(p, md, $"seed {seed} end");
    }

    /// <summary>
    /// A script shows a hidden menu, asks its width, hides it and asks another box's height, 25 times over. Every answer is a fresh page's, and so is
    /// the whole page (scroll ranges included) after the first showing, after the first hiding and at the end.
    /// </summary>
    [Theory]
    [MemberData(nameof(Bursts))]
    public void AMenuShownMeasuredAndHiddenAgainAndAgainEqualsAFreshPage(string position, string holder, string parent, string place, bool tall)
    {
        // holder: "parent" (the parent is the containing block), "above" (a box above the parent is), "page" (nothing is positioned).
        var sb = new StringBuilder(Head);
        sb.Append("<div class='pad").Append(holder == "above" ? " rel" : string.Empty).Append("' id=bar><div class='").Append(parent).Append(holder == "parent" ? " rel" : string.Empty)
            .Append("' id=anchor><span id=label>label</span><div class='").Append(position).Append(' ').Append(place).Append(" hid' id=menu>menu <b>item</b></div></div></div><div id=t>t</div>");
        for (int i = 0; i < (tall ? 60 : 3); i++)
        {
            sb.Append("<div class=row>row ").Append(i).Append("</div>");
        }

        var md = MutableDocument.Parse(sb.Append("</body></html>").ToString());
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        MutableNode menu = Find(md, "menu");
        string shown = position + " " + place, hidden = shown + " hid";
        for (int round = 0; round < 25; round++)
        {
            menu.SetAttribute("class", shown);
            AssertSameSizes(p, md, "menu", $"round {round} shown");
            if (round == 0)
            {
                AssertSameAsFresh(p, md, "first showing");
            }

            menu.SetAttribute("class", hidden);
            AssertSameSizes(p, md, "t", $"round {round} hidden");
            if (round == 0)
            {
                AssertSameAsFresh(p, md, "first hiding");
            }
        }

        AssertSameAsFresh(p, md, "after 25 rounds");
        menu.SetAttribute("class", shown);
        AssertSameAsFresh(p, md, "shown at the end");
    }

    public static TheoryData<string, string, string, string, bool> Bursts()
    {
        var data = new TheoryData<string, string, string, string, bool>();
        foreach (string position in (string[])["abs", "fix"])
        {
            foreach (string holder in (string[])["parent", "above", "page"])
            {
                foreach (string parent in (string[])["fx", "fc", ""])
                {
                    // Inside the containing block, hanging below it, far below the first screen, and past the right edge.
                    foreach (string place in (string[])["at0 s1", "at1 s2", "at5 s2", "at6 s2"])
                    {
                        data.Add(position, holder, parent, place, false);
                        data.Add(position, holder, parent, place, true);
                    }
                }
            }
        }

        return data;
    }
}
