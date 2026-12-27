using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The host's media environment at creation (<see cref="HtmlPageOptions.Media"/>) and at runtime (<see cref="InteractivePage.SetMedia"/>): Media Queries 5 user-preference
/// and interaction features, CSSOM View <c>matchMedia</c> change events, CSS Color 4 system colors and CSS Color Adjust 1 forced colors mode.
/// </summary>
public class MediaEnvironmentTests
{
    // One element per feature; each rule changes only its element's background so a wrong match is visible per feature.
    private const string Html =
        "<!DOCTYPE html><html><head><style>" +
        "html,body{margin:0}div{height:10px;background:#000}" +
        "@media (prefers-color-scheme:dark){#scheme{background:#010101}}" +
        "@media (prefers-reduced-motion:reduce){#motion{background:#020202}}" +
        "@media (prefers-reduced-transparency:reduce){#transparency{background:#030303}}" +
        "@media (prefers-contrast:more){#contrast{background:#040404}}" +
        "@media (forced-colors:active){#forced{background:#050505}}" +
        "@media (pointer:coarse){#pointer{background:#060606}}" +
        "@media (any-pointer:coarse){#anyPointer{background:#070707}}" +
        "@media (hover:none){#hover{background:#080808}}" +
        "@media (any-hover:none){#anyHover{background:#090909}}" +
        "</style></head><body>" +
        "<div id=scheme></div><div id=motion></div><div id=transparency></div><div id=contrast></div><div id=forced></div>" +
        "<div id=pointer></div><div id=anyPointer></div><div id=hover></div><div id=anyHover></div>" +
        "<input id=field value=abc><div id=tall style='height:2000px;background:none'></div></body></html>";

    private static readonly string[] Ids = ["scheme", "motion", "transparency", "contrast", "forced", "pointer", "anyPointer", "hover", "anyHover"];

    private static HtmlPageOptions Options(MediaFeatures? media = null, SystemColorPalette? colors = null) =>
        new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = ScrollbarMode.Hidden, Media = media, SystemColors = colors };

    private static readonly MediaFeatures All = new()
    {
        ColorScheme = PrefersColorScheme.Dark,
        ReducedMotion = PrefersReduced.Reduce,
        ReducedTransparency = PrefersReduced.Reduce,
        Contrast = PrefersContrast.More,
        ForcedColors = true,
        PrimaryPointer = PointerCapability.Coarse,
        AnyPointer = PointerCapability.Coarse,
        Hover = HoverCapability.None,
        AnyHover = HoverCapability.None,
    };

    private static string Background(InteractivePage p, string id) => p.GetResolvedValue(Ix.Id(p, id), "background-color")!;

    [Fact]
    public void EveryFeatureMatchesFromCreationOptions()
    {
        InteractivePage plain = InteractivePage.Create(Html, Options());
        InteractivePage p = InteractivePage.Create(Html, Options(All with { ForcedColors = false }));
        for (int i = 0; i < Ids.Length; i++)
        {
            string want = "rgb(" + (i + 1) + ", " + (i + 1) + ", " + (i + 1) + ")";
            Assert.True(Background(plain, Ids[i]) != want, Ids[i] + " must not match the defaults");
            if (Ids[i] != "forced")
            {
                Assert.Equal(want, Background(p, Ids[i]));
            }
        }

        // forced-colors: active also replaces the colors the rule sets (ForcedColorsReplacesAuthorColorsWithSystemColors), so it is read from matchMedia.
        InteractivePage forced = InteractivePage.Create(Html, Options(All));
        Assert.True(forced.MatchMedia("(forced-colors:active)").Matches);
        Assert.False(p.MatchMedia("(forced-colors:active)").Matches);

        // The same answers come from matchMedia.
        foreach (string q in new[] { "(prefers-color-scheme:dark)", "(prefers-reduced-motion:reduce)", "(prefers-reduced-transparency:reduce)", "(prefers-contrast:more)", "(forced-colors:active)", "(pointer:coarse)", "(any-pointer:coarse)", "(hover:none)", "(any-hover:none)" })
        {
            Assert.True(q == "(forced-colors:active)" ? forced.MatchMedia(q).Matches : p.MatchMedia(q).Matches, q);
            Assert.False(plain.MatchMedia(q).Matches, q);
        }
    }

    [Fact]
    public void TheTwoLegacyOptionsStillWorkWhenMediaIsNotSet()
    {
        var o = new HtmlPageOptions(FontProviders.CreateDefault()) { PrefersDarkColorScheme = true, PrefersReducedMotion = true };
        InteractivePage p = InteractivePage.Create(Html, o);
        Assert.Equal("rgb(1, 1, 1)", Background(p, "scheme"));
        Assert.Equal("rgb(2, 2, 2)", Background(p, "motion"));
        Assert.False(p.MatchMedia("(forced-colors:active)").Matches);
    }

    [Fact]
    public void ARuntimeChangeRestylesInPlaceAndKeepsFocusCaretScrollAndIdentity()
    {
        InteractivePage p = InteractivePage.Create(Html, Options());
        Node field = Ix.Id(p, "field");
        Node scheme = Ix.Id(p, "scheme");
        p.Focus(field, FocusReason.Keyboard);
        p.InsertText("xyz");
        string typed = p.GetValue(field)!;
        Assert.True(p.ScrollViewportTo(0, 120));
        double scroll = p.Layout.ScrollTop(p.Page.Document.DocumentElement);
        Assert.True(scroll > 50);
        Assert.True(p.TryGetCaretRect(out Rect caret));
        int generation = p.Generation;
        HtmlPage page = p.Page;

        InputOutcome outcome = p.SetMedia(All with { ForcedColors = false });

        Assert.True((outcome & InputOutcome.Relaid) != 0);
        Assert.Equal(p.Generation, generation + 1);
        Assert.Equal("rgb(1, 1, 1)", Background(p, "scheme"));
        Assert.Equal("rgb(4, 4, 4)", Background(p, "contrast"));
        Assert.True(p.FocusedElement.Equals(field));
        Assert.Equal(typed, p.GetValue(field));
        Assert.Equal(scroll, p.Layout.ScrollTop(p.Page.Document.DocumentElement));
        Assert.True(ReferenceEquals(page, p.Page));
        Assert.True(Ix.Id(p, "scheme").Equals(scheme));
        Assert.True(p.TryGetCaretRect(out Rect after));
        Assert.Equal(caret.X, after.X);
        Assert.Equal(caret.Y, after.Y);

        // Typing still lands in the same field at the caret.
        p.InsertText("!");
        Assert.Equal(typed + "!", p.GetValue(field));
    }

    [Fact]
    public void ARuntimeChangeEqualsAPageCreatedWithTheSameEnvironment()
    {
        foreach ((MediaFeatures media, SystemColorPalette? colors) in new (MediaFeatures, SystemColorPalette?)[]
        {
            (All with { ForcedColors = false }, null),
            (new MediaFeatures { ColorScheme = PrefersColorScheme.Dark }, SystemColorPalette.Default.With("AccentColor", 0xFF336699)),
            (All, SystemColorPalette.ForcedDark),
        })
        {
            InteractivePage p = InteractivePage.Create(Html, Options());
            p.SetMedia(media, colors);
            InteractivePage fresh = InteractivePage.Create(Html, Options(media, colors));
            Assert.Equal(Describe(fresh), Describe(p));
            var a = new DisplayList();
            var b = new DisplayList();
            p.Page.Paint(a);
            fresh.Page.Paint(b);
            Assert.Equal(b.Count, a.Count);
            for (int k = 0; k < a.Count; k++)
            {
                Assert.True(a[k].ContentHash == b[k].ContentHash && a[k].RootBounds == b[k].RootBounds, "item " + k);
            }

            // And back again.
            p.SetMedia(new MediaFeatures());
            Assert.Equal(Describe(InteractivePage.Create(Html, Options())), Describe(p));
        }
    }

    private static string Describe(InteractivePage p) => p.Page.Styled.Dump() + "\n--\n" + p.Page.Boxes.Dump() + "\n--\n" + p.Page.Fragments.Dump();

    [Fact]
    public void MatchMediaChangeEventsFireOncePerChangedQueryAndNeverWhenNothingChanged()
    {
        InteractivePage p = InteractivePage.Create(Html, Options());
        MediaQueryWatch dark = p.MatchMedia("(prefers-color-scheme: dark)");
        MediaQueryWatch contrast = p.MatchMedia("(prefers-contrast: more)");
        MediaQueryWatch coarse = p.MatchMedia("(pointer: coarse)");
        MediaQueryWatch width = p.MatchMedia("(min-width: 500px)");
        var log = new List<string>();
        dark.Changed += w => log.Add("dark=" + w.Matches);
        contrast.Changed += w => log.Add("contrast=" + w.Matches);
        coarse.Changed += w => log.Add("coarse=" + w.Matches);
        width.Changed += w => log.Add("width=" + w.Matches);
        int changes = 0;
        p.MediaChanged += (_, _, _) => changes++;

        // Nothing changed: no events, no restyle.
        int generation = p.Generation;
        Assert.Equal(InputOutcome.None, p.SetMedia(new MediaFeatures()));
        Assert.Empty(log);
        Assert.Equal(0, changes);
        Assert.Equal(generation, p.Generation);

        // Two queries flip; the other two stay quiet.
        p.SetMedia(new MediaFeatures { ColorScheme = PrefersColorScheme.Dark, Contrast = PrefersContrast.More });
        Assert.Equal(["dark=True", "contrast=True"], log);
        Assert.Equal(1, changes);
        log.Clear();

        // A feature no query or style sheet reads changes nothing visible: no events and no restyle, though the environment is the new one.
        generation = p.Generation;
        p.SetMedia(new MediaFeatures { ColorScheme = PrefersColorScheme.Dark, Contrast = PrefersContrast.More, ColorBits = 10 });
        Assert.Empty(log);
        Assert.Equal(generation, p.Generation);
        Assert.Equal(10, p.MediaEnvironment.ColorBits);

        // The viewport is part of the environment too.
        p.Resize(600, 300);
        Assert.Equal(["width=True"], log);
        log.Clear();

        // A closed watch is silent.
        coarse.Close();
        p.SetMedia(new MediaFeatures { PrimaryPointer = PointerCapability.Coarse });
        Assert.Equal(["dark=False", "contrast=False"], log);
    }

    [Fact]
    public void AccentColorAndTheSystemPaletteComeFromTheHost()
    {
        const string html = "<!DOCTYPE html><html style='color-scheme:light dark'><body style='margin:0'><div id=a style='background:AccentColor;color:AccentColorText'>x</div><div id=w style='background:Window'>y</div><div id=c style='background:Canvas'>z</div></body></html>";
        InteractivePage plain = InteractivePage.Create(html, Options());
        Assert.Equal("rgb(0, 117, 255)", plain.GetResolvedValue(Ix.Id(plain, "a"), "background-color"));

        SystemColorPalette host = SystemColorPalette.Default.With("AccentColor", 0xFF336699).With("AccentColorText", 0xFFFFEEDD).With("Canvas", 0xFF102030, 0xFF010203);
        InteractivePage p = InteractivePage.Create(html, Options(null, host));
        Assert.Equal("rgb(51, 102, 153)", p.GetResolvedValue(Ix.Id(p, "a"), "background-color"));
        Assert.Equal("rgb(255, 238, 221)", p.GetResolvedValue(Ix.Id(p, "a"), "color"));
        Assert.Equal("rgb(16, 32, 48)", p.GetResolvedValue(Ix.Id(p, "c"), "background-color"));
        Assert.Equal("rgb(16, 32, 48)", p.GetResolvedValue(Ix.Id(p, "w"), "background-color")); // Window stands for Canvas

        // At runtime, with the dark column once the scheme flips.
        plain.SetMedia(new MediaFeatures(), host);
        Assert.Equal("rgb(51, 102, 153)", plain.GetResolvedValue(Ix.Id(plain, "a"), "background-color"));
        plain.SetMedia(new MediaFeatures { ColorScheme = PrefersColorScheme.Dark }, host);
        Assert.Equal("rgb(1, 2, 3)", plain.GetResolvedValue(Ix.Id(plain, "c"), "background-color"));
        plain.SetMedia(new MediaFeatures(), null);
        Assert.Equal("rgb(0, 117, 255)", plain.GetResolvedValue(Ix.Id(plain, "a"), "background-color"));

        // The canvas the host chose is what the page is drawn on.
        var list = new DisplayList();
        p.Page.Paint(list);
        bool filled = false;
        for (int i = 0; i < list.Count; i++)
        {
            filled |= list[i].Kind == ItemKind.FillRect && list[i].RootBounds.Width >= 399 && Math.Abs(list[i].Paint.Color.R - 16 / 255f) < 0.01f;
        }

        Assert.True(filled);
        Assert.Throws<ArgumentException>(() => SystemColorPalette.Default.With("Chartreuse", 0xFF000000));
    }

    [Fact]
    public void ControlsTakeTheirAccentFromTheHost()
    {
        const string html = "<!DOCTYPE html><html><body style='margin:0'><input id=c type=checkbox checked></body></html>";
        var plain = new DisplayList();
        InteractivePage.Create(html, Options()).Page.Paint(plain);
        var themed = new DisplayList();
        InteractivePage.Create(html, Options(null, SystemColorPalette.Default.With("AccentColor", 0xFFAA0000))).Page.Paint(themed);
        bool changed = plain.Count != themed.Count;
        for (int i = 0; !changed && i < plain.Count; i++)
        {
            changed = plain[i].ContentHash != themed[i].ContentHash;
        }

        Assert.True(changed);
    }

    [Fact]
    public void ForcedColorsReplacesAuthorColorsWithSystemColors()
    {
        const string html = "<!DOCTYPE html><html><body style='margin:0'><p id=p style='color:#f00;background:#0f0;border:2px solid #00f;box-shadow:0 0 4px #000;text-shadow:1px 1px #000;outline:1px solid #f0f'>hi</p>" +
            "<div id=g style='background:linear-gradient(red,blue)'>g</div><div id=t style='background:rgba(255,0,0,0.5)'>t</div><a id=l href=# style='color:#f00'>l</a><div id=s style='color:Highlight;background:Field'>s</div></body></html>";
        MediaFeatures forced = new() { ForcedColors = true };
        InteractivePage p = InteractivePage.Create(html, Options(forced, SystemColorPalette.ForcedDark));
        string Value(string id, string prop) => p.GetResolvedValue(Ix.Id(p, id), prop)!;
        Assert.Equal("rgb(255, 255, 255)", Value("p", "color"));
        Assert.Equal("rgb(0, 0, 0)", Value("p", "background-color"));
        Assert.Equal("rgb(255, 255, 255)", Value("p", "border-top-color"));
        Assert.Equal("rgb(255, 255, 255)", Value("p", "outline-color"));
        Assert.Equal("none", Value("p", "box-shadow"));
        Assert.Equal("none", Value("p", "text-shadow"));
        Assert.Equal("none", Value("g", "background-image"));
        Assert.Equal("rgba(0, 0, 0, 0.5)", Value("t", "background-color")); // the author's alpha stays
        Assert.Equal("rgb(255, 255, 0)", Value("l", "color")); // a link is LinkText
        Assert.Equal("rgb(26, 235, 255)", Value("s", "color")); // a system color the author chose is kept
        Assert.Equal("rgb(0, 0, 0)", Value("s", "background-color"));

        // Switching it off at runtime restores the author's colors.
        p.SetMedia(new MediaFeatures());
        Assert.Equal("rgb(255, 0, 0)", Value("p", "color"));
        Assert.Equal("rgb(0, 255, 0)", Value("p", "background-color"));
    }

    [Fact]
    public void ADeviceSetAnswersAnyPointerAndAnyHoverForAllItsDevices()
    {
        // A phone's primary pointer is coarse and it does not hover; with a mouse attached, any-pointer: fine and any-hover: hover hold too.
        var phone = new MediaFeatures { PrimaryPointer = PointerCapability.Coarse, Hover = HoverCapability.None, AnyPointer = PointerCapability.Coarse, AnyHover = HoverCapability.None };
        InteractivePage p = InteractivePage.Create(Html, Options(phone));
        Assert.False(p.MatchMedia("(any-pointer:fine)").Matches);
        Assert.False(p.MatchMedia("(any-hover:hover)").Matches);

        p.SetInputDevices(InputDevices.MouseAndTouch);
        Assert.True(p.MatchMedia("(any-pointer:fine)").Matches);
        Assert.True(p.MatchMedia("(any-hover:hover)").Matches);
        Assert.True(p.MatchMedia("(any-pointer:coarse)").Matches); // a set: both kinds match on a mouse and touch host
        Assert.True(p.MatchMedia("(pointer:coarse)").Matches); // the primary device is unchanged
        Assert.True(p.MatchMedia("(hover:none)").Matches);

        p.SetInputDevices(InputDevices.Touch);
        Assert.False(p.MatchMedia("(any-pointer:fine)").Matches);
        Assert.True(p.MatchMedia("(any-pointer:coarse)").Matches);
    }

    [Fact]
    public void TheDeviceSetOptionReachesTheCascadeAndThePhoneResizeHandleFollowsTheFineDevice()
    {
        var coarse = new MediaFeatures { PrimaryPointer = PointerCapability.Coarse, AnyPointer = PointerCapability.Coarse, AnyHover = HoverCapability.None, Hover = HoverCapability.None };
        var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Media = coarse, InputDevices = InputDevices.MouseAndTouch };
        InteractivePage p = InteractivePage.Create("<html><head><style>@media (any-pointer:fine){#a{background:#0a0a0a}}</style></head><body><div id=a></div></body></html>", options);
        Assert.Equal("rgb(10, 10, 10)", Background(p, "a"));
        InteractivePage both = InteractivePage.Create("<html><head><style>#a{background:#000}@media (any-pointer:coarse){#a{background:#010101}}@media (any-pointer:fine){#a{background:#020202}}@media (any-pointer:coarse) and (any-pointer:fine){#a{background:#030303}}</style></head><body><div id=a></div></body></html>", options);
        Assert.Equal("rgb(3, 3, 3)", Background(both, "a"));
        Assert.True(options.InputDevices!.Pointers.HasFlag(PointerKinds.Fine));
        Assert.Equal(InputDevices.Touch, InputDevices.From(coarse));
    }
}
