using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// <c>FlushStyles</c> brings styles up to date without layout. A page that was asked for them shows the same styles, layout, display list
/// and damage as one that never was, and the next flush does the rest of the work.
/// </summary>
public class StyleFlushTests
{
    private const string Html =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:14px Liberation Sans}div{width:100px;height:20px}" +
        ".wide{width:300px}.red{color:rgb(200,0,0)}#a:hover{color:rgb(0,100,0)}#c:checked+#mark{width:7px}a{color:rgb(0,0,200)}a:visited{color:rgb(90,0,90)}</style></head>" +
        "<body><div id=a>a</div><div id=b>b</div><input id=c type=checkbox><div id=mark></div><a id=v href=/seen>seen</a></body></html>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    private static (MutableDocument Doc, InteractivePage Page) Make(string html = Html)
    {
        MutableDocument md = MutableDocument.Parse(html);
        return (md, InteractivePage.Create(md, Options()));
    }

    private static MutableNode Find(MutableDocument md, string id) => StructuralEditEqualityTests.Find(md, id);

    private static string Value(MutableDocument md, DocumentStyles styles, string id, string property) =>
        styles.GetStyle(md.Snapshot().ToNode(Find(md, id)))!.GetComputedValue(property);

    // Between two edits of a random sequence: sometimes ask for the styles, and compare them with those of a fresh page made with the
    // same options (which serve the linked sheets).
    internal static void MaybeFlushStyles(InteractivePage p, MutableDocument md, Random rng, HtmlPageOptions options, string where)
    {
        if (rng.Next(2) == 0)
        {
            return;
        }

        DocumentStyles styles = p.FlushStyles();
        Assert.Same(md.Snapshot().Document, styles.Document);
        InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), options);
        AssertSameStyles(styles, fresh.FlushStyles(), where);
    }

    internal static void AssertSameStyles(DocumentStyles a, DocumentStyles b, string where)
    {
        var stack = new Stack<(Node, Node)>();
        stack.Push((a.Document.DocumentElement, b.Document.DocumentElement));
        while (stack.Count > 0)
        {
            (Node x, Node y) = stack.Pop();
            Same(a.GetStyle(x), b.GetStyle(y), "");
            Same(a.GetPseudoStyle(x, PseudoElementKind.Before), b.GetPseudoStyle(y, PseudoElementKind.Before), "::before");
            for (Node c = x.FirstChild, d = y.FirstChild; !c.IsNull || !d.IsNull; c = c.NextSibling, d = d.NextSibling)
            {
                Assert.True(!c.IsNull && !d.IsNull, where + ": children of " + x.LocalName);
                if (c.IsElement)
                {
                    stack.Push((c, d));
                }
            }

            // Property by property, as getComputedStyle reads them: ValueEquals does not see values resolved from container sizes.
            void Same(ComputedStyle? s, ComputedStyle? t, string part)
            {
                string element = x.LocalName + " " + x.GetAttribute("id") + part;
                Assert.True(s is null == t is null, $"{where}: {element} differs in presence");
                if (s is null)
                {
                    return;
                }

                Assert.True(s.ValueEquals(t!), $"{where}: {element} differs in {s.FirstDifference(t!)}");
                foreach (PropertyInfo property in PropertyTable.All)
                {
                    string mine = s.GetComputedValue(property.Name), theirs = t!.GetComputedValue(property.Name);
                    if (!string.Equals(mine, theirs, StringComparison.Ordinal))
                    {
                        Assert.Fail($"{where}: {element} {property.Name} is {mine}, not {theirs}");
                    }
                }
            }
        }
    }

    [Fact]
    public void StylesAreUpToDateBeforeAnythingIsLaidOut()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Find(md, "a").SetAttribute("class", "wide red");
        DocumentStyles styles = p.FlushStyles();
        Assert.Equal("300px", Value(md, styles, "a", "width"));
        Assert.Equal("rgb(200, 0, 0)", Value(md, styles, "a", "color"));
        Assert.Equal(0, p.MutationFlushCount);
        Assert.True(p.HasPendingChanges);
        Assert.Equal(InputOutcome.Relaid, p.Flush() & InputOutcome.Relaid);
        Assert.Equal(300, p.GetBoundingClientRect(Find(md, "a")).Width);
    }

    [Fact]
    public void ACallWithNothingChangedReturnsTheSameStylesAndAllocatesNothing()
    {
        (MutableDocument md, InteractivePage p) = Make();
        DocumentStyles first = p.FlushStyles();
        Assert.Same(first, p.FlushStyles());
        Find(md, "a").ToggleClass("red");
        DocumentStyles styles = p.FlushStyles();
        Assert.NotSame(first, styles);
        for (int round = 0; round < 2; round++)
        {
            for (int i = 0; i < 100; i++)
            {
                p.FlushStyles();
            }

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                if (!ReferenceEquals(styles, p.FlushStyles()))
                {
                    Assert.Fail("another object");
                }
            }

            Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
            p.Flush();
            styles = p.FlushStyles();
        }
    }

    // The way to the node the styles know: no layout, and a node of another version is refused, not answered wrongly.
    [Fact]
    public void TheCurrentSnapshotGivesTheNodesOfTheStyles()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode a = Find(md, "a");
        Node old = md.Snapshot().ToNode(a);
        a.SetAttribute("class", "wide");
        DocumentStyles styles = p.FlushStyles();
        Assert.Equal("300px", styles.GetStyle(md.Snapshot().ToNode(a))!.GetComputedValue("width"));
        Assert.Throws<ArgumentException>(() => styles.GetStyle(old));
        Assert.Equal(0, p.MutationFlushCount);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++)
        {
            p.FlushStyles();
            md.Snapshot().ToNode(a);
        }

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void APageWithoutAMutableDocumentHasNoStylesToFlush() =>
        Assert.Throws<InvalidOperationException>(() => InteractivePage.Create(Html, Options()).FlushStyles());

    // FlushStyles commits, so the snapshot to compare with is the one after the call.
    private static void AssertCurrent(MutableDocument md, InteractivePage p)
    {
        DocumentStyles styles = p.FlushStyles();
        Assert.Same(md.Snapshot().Document, styles.Document);
    }

    [Fact]
    public void EditsThatCancelOutStillGiveStylesOfTheCurrentSnapshot()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode extra = md.CreateElement("div");
        Find(md, "a").AppendChild(extra);
        p.FlushStyles();
        Find(md, "a").RemoveChild(extra);
        AssertCurrent(md, p);
        Assert.Equal(InputOutcome.None, p.Flush());
        AssertCurrent(md, p);
    }

    [Fact]
    public void HoverAndScriptedFormStateAreInTheStyles()
    {
        (MutableDocument md, InteractivePage p) = Make();
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 5, Y = 5 });
        Find(md, "b").ToggleClass("red");
        Assert.Equal("rgb(0, 100, 0)", Value(md, p.FlushStyles(), "a", "color"));
        Find(md, "c").Checked = true;
        Assert.Equal("7px", Value(md, p.FlushStyles(), "mark", "width"));
        Find(md, "b").ToggleClass("red");
        DocumentStyles styles = p.FlushStyles();
        Assert.Equal("rgb(0, 100, 0)", Value(md, styles, "a", "color"));
        Assert.Equal("7px", Value(md, styles, "mark", "width"));
    }

    // getComputedStyle on a hovered, pressed or focused element answers with those states; the values are Chrome's for the same page and
    // pointer input, a mouse click focusing a button without :focus-visible among them.
    [Fact]
    public void PointerAndFocusStatesAreInTheStylesAsInABrowser()
    {
        (MutableDocument md, InteractivePage p) = Make(
            "<!DOCTYPE html><style>body{margin:0}div{width:100px;height:40px;color:rgb(0,0,0)}#a:hover{color:rgb(0,100,0);width:300px}body:hover #b{color:rgb(1,2,3)}" +
            "#a::before{content:'x'}#a:hover::before{color:rgb(9,9,9)}#c:hover{color:rgb(5,5,5)}#c:focus{height:7px}#c:focus-visible{width:9px}#c:active{height:11px}</style>" +
            "<body><div id=a>a</div><div id=b>b</div><button id=c>c</button>");
        int edit = 0;
        DocumentStyles Read()
        {
            Find(md, "b").SetAttribute("data-n", (edit++).ToString(System.Globalization.CultureInfo.InvariantCulture));
            return p.FlushStyles();
        }

        void Pointer(PointerAction action, double y) => p.HandlePointer(new PointerInput { Action = action, X = 10, Y = y, Button = 0, Buttons = action == PointerAction.Down ? MouseButtons.Primary : default, ClickCount = 1 });
        Pointer(PointerAction.Move, 10);
        DocumentStyles styles = Read();
        Assert.Equal("rgb(0, 100, 0)", Value(md, styles, "a", "color"));
        Assert.Equal("300px", Value(md, styles, "a", "width"));
        Assert.Equal("rgb(1, 2, 3)", Value(md, styles, "b", "color"));
        Assert.Equal("rgb(9, 9, 9)", styles.GetPseudoStyle(md.Snapshot().ToNode(Find(md, "a")), PseudoElementKind.Before)!.GetComputedValue("color"));
        Pointer(PointerAction.Move, 90);
        Pointer(PointerAction.Down, 90);
        styles = Read();
        Assert.Equal("rgb(0, 0, 0)", Value(md, styles, "a", "color"));
        Assert.Equal("rgb(5, 5, 5)", Value(md, styles, "c", "color"));
        Assert.Equal("11px", Value(md, styles, "c", "height"));
        Pointer(PointerAction.Up, 90);
        styles = Read();
        Assert.Equal("7px", Value(md, styles, "c", "height"));
        Assert.NotEqual("9px", Value(md, styles, "c", "width"));
    }

    [Fact]
    public void TakingAwayTheHoveredElementSettlesItAtOnce()
    {
        (MutableDocument md, InteractivePage p) = Make();
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 5, Y = 5 });
        Find(md, "b").AppendChild(Find(md, "a"));
        DocumentStyles styles = p.FlushStyles();
        Assert.Equal(1, p.MutationFlushCount);
        Assert.Same(md.Snapshot().Document, styles.Document);
    }

    [Fact]
    public void VisitedColorsDoNotShow()
    {
        (MutableDocument md, InteractivePage p) = Make();
        p.SetVisitedLinks(n => n.GetAttribute("href") == "/seen");
        Assert.Equal("rgb(0, 0, 200)", Value(md, p.FlushStyles(), "v", "color"));
        Find(md, "v").SetAttribute("class", "wide");
        Assert.Equal("rgb(0, 0, 200)", Value(md, p.FlushStyles(), "v", "color"));
    }

    [Fact]
    public void RegisteredPropertiesFromTheHostTakePartInStylesAndLayout()
    {
        (MutableDocument md, InteractivePage p) = Make("<!DOCTYPE html><style>body{margin:0}#a{width:var(--w);height:10px}</style><body><div id=a></div>");
        IReadOnlyList<RegisteredProperty> registered = new StyleContext().WithRegisteredProperties([("--w", "<length>", false, "40px")]).RegisteredProperties;
        Assert.Equal(InputOutcome.Relaid, p.SetRegisteredProperties(registered));
        Assert.Equal(InputOutcome.None, p.SetRegisteredProperties(new StyleContext().WithRegisteredProperties([("--w", "<length>", false, "40px")]).RegisteredProperties));
        Assert.Equal(40, p.GetBoundingClientRect(Find(md, "a")).Width);
        Find(md, "a").SetAttribute("style", "--w: 2em");
        Assert.Equal("32px", Value(md, p.FlushStyles(), "a", "--w"));
        Assert.Equal(32, p.GetBoundingClientRect(Find(md, "a")).Width);
    }

    [Fact]
    public void ContainerQueriesAreAnsweredFromALayout()
    {
        (MutableDocument md, InteractivePage p) = Make(
            "<!DOCTYPE html><style>body{margin:0}#box{container-type:inline-size;width:100px}@container (min-width:200px){#a{color:rgb(1,2,3)}}</style><body><div id=box><div id=a>a</div></div>");
        Find(md, "box").SetAttribute("style", "width:250px");
        Assert.Equal("rgb(1, 2, 3)", Value(md, p.FlushStyles(), "a", "color"));
    }

    [Fact]
    public void AListenerForAFocusChangeReadsTheNewFocusStyles()
    {
        (MutableDocument md, InteractivePage p) = Make(
            "<!DOCTYPE html><style>div{outline-color:rgb(1,1,1);width:100px}:focus-visible{outline:solid thick rgb(0,128,0);width:200px}</style><body><div id=t tabindex=0>x</div>");
        MutableNode t = Find(md, "t");
        var seen = new List<string>();
        void Read() => seen.Add(
            p.FlushStyles().GetStyle(md.Snapshot().ToNode(t))!.GetComputedValue("outline-color") + " " + p.GetResolvedValue(t, "outline-color") + " " + p.GetBoundingClientRect(t).Width);
        t.AddEventListener("focus", _ => Read());
        t.AddEventListener("blur", _ => Read());
        Assert.Equal(InputOutcome.Relaid, p.Focus(t) & InputOutcome.Relaid);
        Assert.Equal(InputOutcome.Relaid, p.Focus(default(MutableNode)) & InputOutcome.Relaid);
        Assert.Equal(["rgb(0, 128, 0) rgb(0, 128, 0) 200", "rgb(1, 1, 1) rgb(1, 1, 1) 100"], seen);
    }

    // Container queries and container units answer from laid-out sizes: every read equals that of a page that is flushed as a whole first,
    // whatever the change does to a container's size, type or name, or to which container an element is in.
    [Theory]
    [InlineData("@container (min-width:150px){.q{color:rgb(1,2,3)}}@container side (min-width:150px){.q{height:13px}}")]
    [InlineData(".q{font-size:10cqw;text-indent:5cqi}")]
    [InlineData("@container (min-width:150px){.q{container-type:inline-size;width:80%}.q .q{color:rgb(4,5,6)}}.q>.q{margin-left:10cqw}")]
    public void EveryReadOnAPageWithContainersEqualsAWholeFlush(string rules)
    {
        string html = "<!DOCTYPE html><style>body{margin:0;width:400px}.c{container-type:inline-size}.n{container-name:side}.w{width:120px}.f{display:flex}" + rules +
            "</style><body><div id=o><div id=a class=c><div class=q>x</div></div><div id=b class=w><div id=m class=q><div class=q>y</div></div></div></div><div id=z class=q>z</div>";
        for (int seed = 1; seed <= 8; seed++)
        {
            (MutableDocument md, InteractivePage p) = Make(html);
            InteractivePage whole = InteractivePage.Create(md, Options());
            var rng = new Random(seed);
            MutableNode[] boxes = [Find(md, "o"), Find(md, "a"), Find(md, "b"), Find(md, "z")];
            MutableNode moving = Find(md, "m");
            for (int step = 0; step < 30; step++)
            {
                MutableNode box = boxes[rng.Next(boxes.Length)];
                string what;
                switch (rng.Next(6))
                {
                    case 0: box.ClassList.Toggle(what = "c"); break;
                    case 1: box.ClassList.Toggle(what = "n"); break;
                    case 2: box.ClassList.Toggle(what = "w"); break;
                    case 3: box.ClassList.Toggle(what = "f"); break;
                    case 4:
                        what = "move";
                        boxes[rng.Next(1, 3)].AppendChild(moving);
                        break;
                    default:
                        what = "new";
                        MutableNode added = md.CreateElement("div");
                        added.SetAttribute("class", rng.Next(2) == 0 ? "q" : "q c");
                        added.AppendChild(md.CreateTextNode("n"));
                        box.AppendChild(added);
                        break;
                }

                DocumentStyles styles = p.FlushStyles();
                whole.Flush();
                AssertSameStyles(styles, whole.FlushStyles(), $"seed {seed} step {step} {what}");
            }
        }
    }

    // CSS Transitions 1 section 3: reading a style is a style change event, so a transition starts from what was read. The widths right
    // after the second change are those Chrome answers for the same script.
    [Theory]
    [InlineData("transition:width 1s linear", "width:200px", "width:300px", 100)]
    [InlineData("", "width:0px", "transition:width 1s linear;width:200px", 0)]
    [InlineData("transition:width 1s linear", "width:200px", "width:100px", 100)]
    [InlineData("transition:width 1s linear;display:none", "width:200px", "width:200px;display:block", 200)]
    public void AReadBetweenTwoChangesStartsTransitionsAsAFlushDoes(string before, string first, string second, double atOnce)
    {
        double[] Run(bool stylesOnly, bool read)
        {
            (MutableDocument md, InteractivePage p) = Make("<!DOCTYPE html><style>body{margin:0}div{width:100px;height:10px}</style><body><div id=a></div>");
            MutableNode a = Find(md, "a");
            a.SetAttribute("style", before);
            p.Flush();
            a.SetAttribute("style", before + ";" + first);
            if (read && stylesOnly)
            {
                p.FlushStyles();
            }
            else if (read)
            {
                p.Flush();
            }

            a.SetAttribute("style", before + ";" + second);
            if (stylesOnly)
            {
                p.FlushStyles();
            }

            var widths = new double[3];
            for (int i = 0; i < widths.Length; i++)
            {
                p.Advance(i * 400);
                widths[i] = p.GetBoundingClientRect(a).Width;
            }

            return widths;
        }

        double[] flushed = Run(stylesOnly: false, read: true);
        Assert.Equal(atOnce, flushed[0]);
        Assert.Equal(flushed, Run(stylesOnly: true, read: true));
    }

    // A transition on an element the earlier read found as it is on the page starts without laying out what that read saw.
    [Fact]
    public void AChangeToAnotherElementAfterAReadDoesNotLayOutTwice()
    {
        (MutableDocument md, InteractivePage p) = Make("<!DOCTYPE html><style>body{margin:0}div{width:100px;height:10px;transition:width 1s linear}.on{width:300px}</style><body><div id=a></div><div id=b></div>");
        Find(md, "a").ClassList.Add("on");
        p.FlushStyles();
        Find(md, "b").ClassList.Add("on");
        p.Advance(0);
        Assert.Equal(1, p.MutationFlushCount);
        p.Advance(500);
        Assert.Equal(200, p.GetBoundingClientRect(Find(md, "a")).Width);
        Assert.Equal(200, p.GetBoundingClientRect(Find(md, "b")).Width);
    }

    // The same for an element that did not exist at the last flush, and for an animation taken off and put back.
    [Fact]
    public void AReadStartsTransitionsOfNewElementsAndRestartsAnimations()
    {
        (MutableDocument md, InteractivePage p) = Make(
            "<!DOCTYPE html><style>body{margin:0}div{width:100px;height:10px}.t{transition:width 1s linear}.on{width:300px}" +
            ".go{animation:g 1s linear forwards}@keyframes g{from{width:10px}to{width:20px}}</style><body><div id=a class=go></div>");
        p.Advance(2000);
        MutableNode b = md.CreateElement("div");
        b.SetAttribute("class", "t");
        md.DocumentElement.LastChild.AppendChild(b);
        Find(md, "a").ClassList.Remove("go");
        p.FlushStyles();
        b.ClassList.Add("on");
        Find(md, "a").ClassList.Add("go");
        p.FlushStyles();
        p.Advance(2500);
        Assert.Equal(200, p.GetBoundingClientRect(b).Width);
        Assert.Equal(15, p.GetBoundingClientRect(Find(md, "a")).Width);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void SeededRandomEditsLeaveTheSameDisplayListAndDamageAsAPageNeverAsked(int seed)
    {
        (MutableDocument a, InteractivePage asked) = (MutableDocument.Parse(StructuralEditEqualityTests.Head + StructuralEditEqualityTests.Body), null!);
        MutableDocument b = MutableDocument.Parse(StructuralEditEqualityTests.Head + StructuralEditEqualityTests.Body);
        asked = InteractivePage.Create(a, StructuralEditEqualityTests.Options());
        InteractivePage never = InteractivePage.Create(b, StructuralEditEqualityTests.Options());
        Random editsA = new(seed), editsB = new(seed), ask = new(seed + 100);
        DisplayList beforeA = Paint(asked), beforeB = Paint(never);
        var damageA = new DamageRegion();
        var damageB = new DamageRegion();
        for (int step = 0; step < 40; step++)
        {
            for (int k = 0; k < 3; k++)
            {
                StructuralEditEqualityTests.Edit(a, editsA, includeDetails: true);
                StructuralEditEqualityTests.Edit(b, editsB, includeDetails: true);
                if (ask.Next(3) > 0)
                {
                    asked.FlushStyles();
                }
            }

            asked.Flush();
            never.Flush();
            DisplayList nowA = Paint(asked), nowB = Paint(never);
            Assert.Equal(nowB.Count, nowA.Count);
            for (int i = 0; i < nowA.Count; i++)
            {
                Assert.True(nowA[i].Kind == nowB[i].Kind && nowA[i].ContentHash == nowB[i].ContentHash && nowA[i].ContextHash == nowB[i].ContextHash && nowA[i].RootBounds == nowB[i].RootBounds, $"seed {seed} step {step} item {i}");
            }

            DisplayList.ComputeDamage(beforeA, nowA, damageA);
            DisplayList.ComputeDamage(beforeB, nowB, damageB);
            Assert.Equal(damageB.Count, damageA.Count);
            for (int i = 0; i < damageA.Count; i++)
            {
                Assert.Equal(damageB[i], damageA[i]);
            }

            Assert.Equal(never.MutationRebuildCount, asked.MutationRebuildCount);
            (beforeA, beforeB) = (nowA, nowB);
        }

        static DisplayList Paint(InteractivePage p)
        {
            var list = new DisplayList();
            p.Page.Paint(list);
            return list;
        }
    }
}
