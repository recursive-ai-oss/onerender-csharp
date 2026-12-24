using System.Linq;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Date and time fields, the color and file pickers, datalist suggestions, the number keys, validation reports and reset of an interactive page.</summary>
public class PickerControlTests
{
    private const string Style = "display:block;margin:10px;font:16px 'Liberation Sans'";

    private static InteractivePage Page(string inputs) => Ix.Page(inputs, 400, 300);

    private static List<string> Log(InteractivePage p, params string[] types)
    {
        var log = new List<string>();
        Ix.Record(p, log, EventTarget.Of(p.Page.Document.DocumentElement), "", true, types);
        return log;
    }

    private static string Value(InteractivePage p, string id) => p.GetValue(Ix.Id(p, id));

    private static void Key(InteractivePage p, string key, KeyModifiers m = KeyModifiers.None)
    {
        p.HandleKey(Ix.Key(key, true, m));
        p.HandleKey(Ix.Key(key, false, m));
    }

    private static void Type(InteractivePage p, string text)
    {
        foreach (char c in text)
        {
            Key(p, c.ToString());
        }
    }

    private static void Click(InteractivePage p, double x, double y)
    {
        p.HandlePointer(Ix.Move(x, y, 1));
        p.HandlePointer(Ix.Down(x, y, 2));
        p.HandlePointer(Ix.Up(x, y, 3));
    }

    private static InteractivePage Focused(string html, string id)
    {
        InteractivePage p = Page(html);
        p.Focus(Ix.Id(p, id));
        return p;
    }

    // ------------------------------------------------------------------ date and time fields

    [Fact]
    public void ArrowUpStepsTheFieldInFocusAndFiresInputAndChangeOnce()
    {
        InteractivePage p = Focused("<input type=date id=d value='2026-06-15' style=\"" + Style + "\">", "d");
        List<string> log = Log(p, "input", "change", "keydown", "keyup");
        Key(p, "ArrowUp");
        Assert.Equal("2026-07-15", Value(p, "d"));
        Assert.Equal(["keydown@", "input@", "change@", "keyup@"], log.Select(s => s.TrimEnd('*')).ToList());
    }

    [Fact]
    public void ArrowKeysMoveBetweenFieldsAndStepEach()
    {
        InteractivePage p = Focused("<input type=date id=d value='2026-06-15' style=\"" + Style + "\">", "d");
        Key(p, "ArrowRight");
        Key(p, "ArrowUp");
        Key(p, "ArrowRight");
        Key(p, "ArrowDown");
        Assert.Equal("2025-06-16", Value(p, "d"));
    }

    [Fact]
    public void TypingDigitsFillsAFieldAndMovesOnWhenItIsComplete()
    {
        InteractivePage p = Focused("<input type=date id=d style=\"" + Style + "\">", "d");
        Type(p, "06152026");
        Assert.Equal("2026-06-15", Value(p, "d"));
        Assert.True(p.GetValidity(Ix.Id(p, "d")).Valid);
    }

    [Fact]
    public void APartlyFilledInputHasNoValueAndIsABadInput()
    {
        InteractivePage p = Focused("<input type=date id=d style=\"" + Style + "\">", "d");
        Type(p, "06");
        Assert.Equal(string.Empty, Value(p, "d"));
        Assert.True(p.GetValidity(Ix.Id(p, "d")).BadInput);
    }

    [Fact]
    public void BackspaceEmptiesTheFieldAndTheValue()
    {
        InteractivePage p = Focused("<input type=date id=d value='2026-06-15' style=\"" + Style + "\">", "d");
        List<string> log = Log(p, "input", "change");
        Key(p, "Backspace");
        Assert.Equal(string.Empty, Value(p, "d"));
        Assert.True(p.GetValidity(Ix.Id(p, "d")).BadInput);
        Assert.Equal(2, log.Count);
    }

    [Fact]
    public void TextInsertedWhileAMonthFieldIsFocusedIsIgnoredAsInChrome()
    {
        InteractivePage p = Focused("<input type=month id=m value='2026-06' style=\"" + Style + "\">", "m");
        Key(p, "Backspace");
        p.InsertText("07");
        Key(p, "Tab");
        Key(p, "Delete");
        Assert.Equal(string.Empty, Value(p, "m"));
        Assert.True(p.GetValidity(Ix.Id(p, "m")).Valid);
    }

    [Fact]
    public void AnInputInsideADatalistReportsItsFlagsButIsNotValidated()
    {
        InteractivePage p = Page("<form id=f><datalist id=dl><input id=a required><input id=b required disabled></datalist></form><input id=e required>");
        Assert.True(p.GetValidity(Ix.Id(p, "a")).ValueMissing);
        Assert.False(p.GetValidity(Ix.Id(p, "b")).ValueMissing);
        Assert.True(p.GetValidity(Ix.Id(p, "e")).ValueMissing);
        Assert.True(p.CheckValidity(Ix.Id(p, "f")));
    }

    [Fact]
    public void TabWalksTheFieldsThenThePickerIndicatorThenLeaves()
    {
        InteractivePage p = Focused("<input type=date id=d value='2026-06-15' style=\"" + Style + "\"><input id=after>", "d");
        Key(p, "Tab");
        Key(p, "Tab");
        Key(p, "Tab");
        Assert.Equal("d", Ix.IdOf(p.FocusedElement));
        Key(p, "Tab");
        Assert.Equal("after", Ix.IdOf(p.FocusedElement));
        Key(p, "Tab", KeyModifiers.Shift);
        Assert.Equal("d", Ix.IdOf(p.FocusedElement));
    }

    [Fact]
    public void AMonthInputDoesNotMoveToTheYearAfterTheMonth()
    {
        InteractivePage p = Focused("<input type=month id=m style=\"" + Style + "\">", "m");
        Type(p, "12");
        Type(p, "2026");
        Assert.Equal(string.Empty, Value(p, "m"));
        Assert.True(p.GetValidity(Ix.Id(p, "m")).BadInput);
    }

    [Fact]
    public void TheMonthFieldOfAMonthInputTakesTheStartOfAName()
    {
        InteractivePage p = Focused("<input type=month id=m value='2026-01' style=\"" + Style + "\">", "m");
        Type(p, "mar");
        Assert.Equal("2026-03", Value(p, "m"));
    }

    [Theory]
    [InlineData("date", "2026-02-30", "")]
    [InlineData("date", "2026-02-28", "2026-02-28")]
    [InlineData("time", "09:05:00", "09:05:00")]
    [InlineData("time", "25:00", "")]
    [InlineData("month", "2026-13", "")]
    [InlineData("week", "2025-W53", "")]
    [InlineData("week", "2026-W52", "2026-W52")]
    [InlineData("datetime-local", "2026-06-15 09:05", "2026-06-15T09:05")]
    public void TheValueIsSanitizedByTheRulesOfTheType(string type, string set, string expected)
    {
        InteractivePage p = Page("<input type=" + type + " id=i style=\"" + Style + "\">");
        p.SetValue(Ix.Id(p, "i"), set);
        Assert.Equal(expected, Value(p, "i"));
    }

    [Theory]
    [InlineData("type=date value='2026-06-15' min='2026-07-01' max='2026-12-31'", "under")]
    [InlineData("type=date value='2027-01-02' max='2026-12-31'", "over")]
    [InlineData("type=time value='10:07' min='00:00' step=600", "step")]
    [InlineData("type=date value='2026-06-16' step=7 min='2026-06-01'", "step")]
    [InlineData("type=date value='2026-06-15' step=7 min='2026-06-01'", "ok")]
    [InlineData("type=month value='2026-06' min='2026-07'", "under")]
    [InlineData("type=week value='2026-W10' max='2026-W09'", "over")]
    [InlineData("type=datetime-local value='2026-06-15T10:30' min='2026-06-15T00:00' step=3600", "step")]
    public void MinMaxAndStepSetTheValidityFlags(string attrs, string flag)
    {
        InteractivePage p = Page("<input id=i " + attrs + ">");
        ValidityState v = p.GetValidity(Ix.Id(p, "i"));
        Assert.Equal(flag == "under", v.RangeUnderflow);
        Assert.Equal(flag == "over", v.RangeOverflow);
        Assert.Equal(flag == "step", v.StepMismatch);
    }

    [Fact]
    public void ArrowKeysKeepToMinAndMax()
    {
        InteractivePage p = Focused("<input type=date id=d value='2026-06-15' min='2026-06-10' max='2026-07-20' style=\"" + Style + "\">", "d");
        Key(p, "ArrowRight");
        for (int i = 0; i < 5; i++)
        {
            Key(p, "ArrowDown");
        }

        Assert.Equal("2026-06-10", Value(p, "d"));
    }

    [Fact]
    public void ARequiredEmptyDateIsValueMissing()
    {
        InteractivePage p = Page("<input type=date id=d required>");
        Assert.True(p.GetValidity(Ix.Id(p, "d")).ValueMissing);
        p.SetValue(Ix.Id(p, "d"), "2026-01-01");
        Assert.True(p.GetValidity(Ix.Id(p, "d")).Valid);
    }

    [Fact]
    public void AReadOnlyOrDisabledDateTakesNoEdits()
    {
        InteractivePage p = Page("<input type=date id=r readonly value='2026-06-15' style=\"" + Style + "\"><input type=time id=x disabled value='09:05' style=\"" + Style + "\">");
        p.Focus(Ix.Id(p, "r"));
        Key(p, "ArrowUp");
        Type(p, "1");
        Assert.Equal("2026-06-15", Value(p, "r"));
        Assert.Equal("09:05", Value(p, "x"));
        Key(p, " ");
        Assert.False(p.IsPickerOpen(Ix.Id(p, "r")));
    }

    [Fact]
    public void ADateInputIsAFieldWideBoxNotACollapsedOne()
    {
        InteractivePage p = Page("<input type=date id=d style=\"" + Style + "\"><input type=time id=t style=\"" + Style + "\"><input type=week id=w style=\"" + Style + "\">");
        foreach (string id in new[] { "d", "t", "w" })
        {
            Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, id));
            Assert.True(r.Width > 90 && r.Height > 20, id + " " + r);
        }
    }

    // ------------------------------------------------------------------ the date popup

    [Fact]
    public void SpaceOpensThePopupAndTheArrowsPreviewThroughInputOnly()
    {
        InteractivePage p = Focused("<input type=date id=d value='2026-06-15' style=\"" + Style + "\">", "d");
        List<string> log = Log(p, "input", "change", "keydown", "keyup");
        p.HandleKey(Ix.Key(" "));
        p.HandleKey(Ix.Key(" ", false));
        Assert.True(p.IsPickerOpen(Ix.Id(p, "d")));
        Assert.Equal(["keydown@"], log.Select(s => s.TrimEnd('*')).ToList());
        log.Clear();
        Key(p, "ArrowDown");
        Assert.Equal("2026-06-22", Value(p, "d"));
        Assert.Equal(["input@"], log.Select(s => s.TrimEnd('*')).ToList());
        log.Clear();
        Key(p, "ArrowRight");
        Assert.Equal("2026-06-23", Value(p, "d"));
        Key(p, "Enter");
        Assert.False(p.IsPickerOpen(Ix.Id(p, "d")));
        Assert.Contains("change@", log);
        Assert.DoesNotContain("keydown@", log);
    }

    [Fact]
    public void EscapeRestoresThePreviewedValueThenClosesThePopup()
    {
        InteractivePage p = Focused("<input type=date id=d value='2026-06-15' style=\"" + Style + "\">", "d");
        Key(p, "F4");
        Key(p, "ArrowDown");
        Assert.Equal("2026-06-22", Value(p, "d"));
        Key(p, "Escape");
        Assert.Equal("2026-06-15", Value(p, "d"));
        Assert.True(p.IsPickerOpen(Ix.Id(p, "d")));
        Key(p, "Escape");
        Assert.False(p.IsPickerOpen(Ix.Id(p, "d")));
    }

    [Fact]
    public void ABlurClosesThePopup()
    {
        InteractivePage p = Focused("<input type=date id=d value='2026-06-15' style=\"" + Style + "\"><input id=o>", "d");
        Key(p, "F4");
        Assert.True(p.IsPickerOpen(Ix.Id(p, "d")));
        p.Focus(Ix.Id(p, "o"));
        Assert.False(p.IsPickerOpen(Ix.Id(p, "d")));
    }

    [Fact]
    public void TheHostCanAnswerADatePickerRequest()
    {
        InteractivePage p = Page("<input type=date id=d value='2026-06-15' style=\"" + Style + "\">");
        List<string> log = Log(p, "input", "change");
        p.ChooseDateTime(Ix.Id(p, "d"), "2027-02-03");
        Assert.Equal("2027-02-03", Value(p, "d"));
        Assert.Equal(2, log.Count);
        p.ChooseDateTime(Ix.Id(p, "d"), "2027-02-03");
        Assert.Equal(2, log.Count);
    }

    // ------------------------------------------------------------------ color

    [Fact]
    public void AClickOnAColorInputFiresTheClickAndOpensTheChooser()
    {
        InteractivePage p = Page("<input type=color id=c style=\"" + Style + "\">");
        List<string> log = Log(p, "pointerover", "click");
        Assert.Equal("c", Ix.At(p, 35, 23));
        Click(p, 35, 23);
        Assert.Contains("click@", log);
        Assert.Contains("pointerover@", log);
        Assert.True(p.IsPickerOpen(Ix.Id(p, "c")));
    }

    [Fact]
    public void AColorChoiceIsSanitizedAndAlwaysFiresInputAndChange()
    {
        InteractivePage p = Page("<input type=color id=c value='#336699' style=\"" + Style + "\">");
        List<string> log = Log(p, "input", "change");
        p.ChooseColor(Ix.Id(p, "c"), "RED");
        Assert.Equal("#ff0000", Value(p, "c"));
        p.ChooseColor(Ix.Id(p, "c"), "#FF0000");
        Assert.Equal("#ff0000", Value(p, "c"));
        Assert.Equal(4, log.Count);
        p.SetValue(Ix.Id(p, "c"), "zzz");
        Assert.Equal("#000000", Value(p, "c"));
        Assert.Equal(4, log.Count);
    }

    [Fact]
    public void ThePageColorPopupPicksWithTheKeysAndTheHostMayTakeTheRequest()
    {
        InteractivePage p = Focused("<input type=color id=c value='#336699' style=\"" + Style + "\">", "c");
        Key(p, " ");
        Assert.True(p.IsPickerOpen(Ix.Id(p, "c")));
        Key(p, "Escape");
        Assert.False(p.IsPickerOpen(Ix.Id(p, "c")));

        var host = new RecordingHost { TakeColor = true };
        p.FormHost = host;
        Key(p, "Enter");
        Assert.Single(host.Colors);
        Assert.Equal("#336699", host.Colors[0].Value);
        Assert.False(p.IsPickerOpen(Ix.Id(p, "c")));
    }

    // ------------------------------------------------------------------ file

    [Fact]
    public void AFileInputWithoutAHostReportsTheRequestAsUnavailable()
    {
        InteractivePage p = Focused("<input type=file id=f style=\"" + Style + "\">", "f");
        InputOutcome o = p.HandleKey(Ix.Key("Enter"));
        Assert.True((o & InputOutcome.HostUnavailable) != 0);
        Assert.Equal(HostRequestKind.FileChooser, p.UnavailableRequest);
    }

    [Fact]
    public void AFileInputAsksTheHostAndTakesTheFilesItGives()
    {
        InteractivePage p = Focused("<input type=file id=f multiple accept='.txt' style=\"" + Style + "\">", "f");
        var host = new RecordingHost { TakeFiles = true };
        p.FormHost = host;
        List<string> log = Log(p, "input", "change", "click");
        Key(p, " ");
        Assert.Single(host.FileRequests);
        Assert.True(host.FileRequests[0].Multiple);
        Assert.Equal(".txt", host.FileRequests[0].Accept);
        Assert.Contains("click@", log);
        p.ChooseFiles(Ix.Id(p, "f"), [new HostFile("a.txt", 11, "text/plain"), new HostFile("b.txt", 5, "text/plain")]);
        Assert.Equal("C:\\fakepath\\a.txt", Value(p, "f"));
        Assert.Equal(2, p.GetFiles(Ix.Id(p, "f")).Count);
        Assert.Equal(["click@", "input@", "change@"], log.Select(s => s.TrimEnd('*')).ToList());
        p.ChooseFiles(Ix.Id(p, "f"), [new HostFile("a.txt", 11, "text/plain"), new HostFile("b.txt", 5, "text/plain")]);
        Assert.Equal(3, log.Count);
        p.SetValue(Ix.Id(p, "f"), string.Empty);
        Assert.Empty(p.GetFiles(Ix.Id(p, "f")));
        Assert.Equal(3, log.Count);
    }

    [Fact]
    public void ASingleFileInputKeepsTheFirstFileAndRequiredChecksTheList()
    {
        InteractivePage p = Page("<input type=file id=f required style=\"" + Style + "\">");
        Assert.True(p.GetValidity(Ix.Id(p, "f")).ValueMissing);
        p.ChooseFiles(Ix.Id(p, "f"), [new HostFile("a.txt", 1), new HostFile("b.txt", 2)]);
        Assert.Single(p.GetFiles(Ix.Id(p, "f")));
        Assert.True(p.GetValidity(Ix.Id(p, "f")).Valid);
    }

    [Fact]
    public void AFolderInputTellsTheHostItWantsAFolderAndKeepsEveryFileWithItsRelativePath()
    {
        InteractivePage p = Focused("<form id=form><input type=file id=f name=up webkitdirectory style=\"" + Style + "\"><button id=go name=go>go</button></form>", "f");
        var host = new RecordingHost { TakeFiles = true };
        p.FormHost = host;
        Key(p, " ");
        Assert.Single(host.FileRequests);
        Assert.True(host.FileRequests[0].Directory);
        Assert.False(host.FileRequests[0].Multiple);
        p.ChooseFiles(Ix.Id(p, "f"),
        [
            new HostFile("a.txt", 1, "text/plain", relativePath: "docs/a.txt"),
            new HostFile("b.txt", 2, "text/plain", relativePath: "docs/sub/b.txt"),
            new HostFile("c.txt", 3, relativePath: "docs/sub/c.txt"),
        ]);
        IReadOnlyList<HostFile> files = p.GetFiles(Ix.Id(p, "f"));
        Assert.Equal(["docs/a.txt", "docs/sub/b.txt", "docs/sub/c.txt"], files.Select(f => f.RelativePath).ToArray());
        Assert.Equal("C:\\fakepath\\a.txt", Value(p, "f"));
        FormEntries? sent = null;
        p.FormSubmitted += (_, entries) => sent = entries;
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "go"));
        Click(p, r.X + 3, r.Y + 3);
        Assert.NotNull(sent);
        Assert.Equal(["up=docs/a.txt", "up=docs/sub/b.txt", "up=docs/sub/c.txt", "go="],
            Enumerable.Range(0, sent!.Count).Select(i => sent[i].Key + "=" + sent[i].Value).ToArray());
    }

    [Fact]
    public void AFileInputWithNoFileStillHasAnEntry()
    {
        InteractivePage p = Ix.Page("<form id=m><input type=file name=up><input type=file><button id=go name=go>go</button></form>", 400, 300);
        var seen = new List<string>();
        p.Events.AddEventListener(Ix.Id(p, "m"), "formdata", e => seen.Add(((FormDataEvent)e).FormData.Get("up") ?? "missing"));
        FormEntries? sent = null;
        p.FormSubmitted += (_, entries) => sent = entries;
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "go"));
        Click(p, r.X + 3, r.Y + 3);
        Assert.Equal([""], seen);
        Assert.Equal(["up=", "go="], Enumerable.Range(0, sent!.Count).Select(i => sent[i].Key + "=" + sent[i].Value).ToArray());
    }

    [Fact]
    public void AnOrdinaryPickHasNoRelativePathAndABadOneIsRefused()
    {
        Assert.Equal(string.Empty, new HostFile("a.txt", 1).RelativePath);
        Assert.Throws<ArgumentException>(() => new HostFile("a.txt", 1, relativePath: "/etc/a.txt"));
        Assert.Throws<ArgumentException>(() => new HostFile("a.txt", 1, relativePath: "../a.txt"));
        Assert.Throws<ArgumentException>(() => new HostFile("a.txt", 1, relativePath: "d\\a.txt"));
        Assert.Throws<ArgumentException>(() => new HostFile("a.txt", 1, relativePath: "d/b.txt"));
        Assert.Equal("a.txt", new HostFile("a.txt", 1, relativePath: "a.txt").RelativePath);
    }

    // ------------------------------------------------------------------ datalist

    private const string ListHtml = "<datalist id=l><option value='Apple'><option value='Banana' label='Yellow'><option value='Cherry'><option value='Blueberry' disabled></datalist>";

    [Fact]
    public void TypingOpensTheSuggestionsAndEnterTakesTheHighlightedOne()
    {
        InteractivePage p = Focused("<input id=i list=l style=\"" + Style + "\">" + ListHtml, "i");
        p.InsertText("an");
        Assert.True(p.IsPickerOpen(Ix.Id(p, "i")));
        List<string> log = Log(p, "input", "change");
        Key(p, "ArrowDown");
        Key(p, "Enter");
        Assert.Equal("Banana", Value(p, "i"));
        Assert.Equal(["input@", "change@"], log.Select(s => s.TrimEnd('*')).ToList());
        Assert.False(p.IsPickerOpen(Ix.Id(p, "i")));
    }

    [Fact]
    public void EscapeClosesTheSuggestionsAndLeavesTheText()
    {
        InteractivePage p = Focused("<input id=i list=l style=\"" + Style + "\">" + ListHtml, "i");
        p.InsertText("rr");
        Assert.True(p.IsPickerOpen(Ix.Id(p, "i")));
        Key(p, "Escape");
        Assert.False(p.IsPickerOpen(Ix.Id(p, "i")));
        Assert.Equal("rr", Value(p, "i"));
    }

    [Fact]
    public void NoMatchShowsNoSuggestions()
    {
        InteractivePage p = Focused("<input id=i list=l style=\"" + Style + "\">" + ListHtml, "i");
        p.InsertText("zzz");
        Assert.False(p.IsPickerOpen(Ix.Id(p, "i")));
    }

    // ------------------------------------------------------------------ number and range keys

    [Fact]
    public void ArrowKeysStepANumberByTheHtmlRulesAndFireInputAndChange()
    {
        InteractivePage p = Focused("<input type=number id=n value=5 min=0 max=7 step=2 style=\"" + Style + "\">", "n");
        List<string> log = Log(p, "input", "change");
        Key(p, "ArrowUp");
        Assert.Equal("6", Value(p, "n"));
        Key(p, "ArrowUp");
        Assert.Equal("6", Value(p, "n"));
        Key(p, "ArrowDown");
        Assert.Equal("4", Value(p, "n"));
        Assert.Equal(["input@", "change@", "input@", "change@"], log.Select(s => s.TrimEnd('*')).ToList());
    }

    [Fact]
    public void ArrowKeysOnAnEmptyNumberStartFromZero()
    {
        InteractivePage p = Focused("<input type=number id=n style=\"" + Style + "\">", "n");
        Key(p, "ArrowUp");
        Assert.Equal("1", Value(p, "n"));
    }

    [Fact]
    public void ARangeStepsWithTheArrowsPagesAndHomeEnd()
    {
        InteractivePage p = Focused("<input type=range id=r min=0 max=100 value=50 style=\"" + Style + "\">", "r");
        List<string> log = Log(p, "input", "change");
        Key(p, "ArrowRight");
        Assert.Equal(51, p.GetRangeValue(Ix.Id(p, "r")), 6);
        Key(p, "Home");
        Assert.Equal(0, p.GetRangeValue(Ix.Id(p, "r")), 6);
        Key(p, "End");
        Assert.Equal(100, p.GetRangeValue(Ix.Id(p, "r")), 6);
        Key(p, "PageDown");
        Assert.Equal(90, p.GetRangeValue(Ix.Id(p, "r")), 6);
        Assert.Equal(8, log.Count);
    }

    // ------------------------------------------------------------------ validation and reset

    private const string Form = "<form id=f><input id=a value='ok'><input id=b required style=\"" + Style + "\"><input id=c type=email value='x'></form>";

    [Fact]
    public void ReportValidityFocusesTheFirstInvalidControlAndShowsItsMessage()
    {
        InteractivePage p = Page(Form);
        List<string> log = Log(p, "invalid");
        Assert.False(p.ReportValidity(Ix.Id(p, "f")));
        Assert.Equal("b", Ix.IdOf(p.FocusedElement));
        Assert.Equal(2, log.Count);
        Assert.Equal("Please fill out this field.", p.GetValidationMessage(Ix.Id(p, "b")));
        Assert.Equal("Please include an '@' in the email address. 'x' is missing an '@'.", p.GetValidationMessage(Ix.Id(p, "c")));
        Assert.False(p.IsPickerOpen(Ix.Id(p, "b")));
        p.SetValue(Ix.Id(p, "b"), "x");
        Assert.True(p.ReportValidity(Ix.Id(p, "b")));
    }

    [Fact]
    public void TheBubbleGoesAwayWhenFocusMoves()
    {
        InteractivePage p = Page("<input id=a><input id=b required style=\"" + Style + "\">");
        p.ReportValidity(Ix.Id(p, "b"));
        Layout.Rect b = p.Layout.GetBoundingClientRect(Ix.Id(p, "b"));
        bool BubbleShown()
        {
            var list = new Painting.DisplayList();
            p.Page.Paint(list);
            OneRender.Image.RgbaImage img = OneRender.Image.DisplayListRasterizer.Render(list, 400, 300);
            int dark = 0;
            for (int y = (int)(b.Y + b.Height) + 3; y < (int)(b.Y + b.Height) + 30; y++)
            {
                for (int x = (int)b.X + 4; x < (int)b.X + 200; x++)
                {
                    dark += img.Pixels[(((y * img.Width) + x) * 4)] < 128 ? 1 : 0;
                }
            }

            return dark > 60;
        }

        Assert.True(BubbleShown());
        p.Focus(Ix.Id(p, "a"));
        Assert.False(BubbleShown());
    }

    [Fact]
    public void MessagesFollowTheFlag()
    {
        InteractivePage p = Page("<input id=n type=number min=5 value=3><input id=l maxlength=2><input id=p pattern='[a-z]+' value='A1'><input type=checkbox id=k required><input type=date id=d min='2026-06-01' value='2026-05-01'>");
        Assert.Equal("Value must be greater than or equal to 5.", p.GetValidationMessage(Ix.Id(p, "n")));
        Assert.Equal("Please match the requested format.", p.GetValidationMessage(Ix.Id(p, "p")));
        Assert.Equal("Please check this box if you want to proceed.", p.GetValidationMessage(Ix.Id(p, "k")));
        Assert.Equal("Value must be 06/01/2026 or later.", p.GetValidationMessage(Ix.Id(p, "d")));
        p.SetCustomValidity(Ix.Id(p, "l"), "no");
        Assert.Equal("no", p.GetValidationMessage(Ix.Id(p, "l")));
    }

    [Fact]
    public void ASubmitWithAnInvalidFieldFocusesItInsteadOfSubmitting()
    {
        InteractivePage p = Page("<form id=f><input id=r required style=\"" + Style + "\"><button id=s>go</button></form>");
        List<string> log = Log(p, "submit", "invalid");
        p.Click(Ix.Id(p, "s"), 1);
        Assert.Equal("r", Ix.IdOf(p.FocusedElement));
        Assert.Equal(["invalid@"], log.Select(s => s.TrimEnd('*')).ToList());
    }

    [Fact]
    public void ResetRestoresTheDefaultsAndRepaintsTheText()
    {
        InteractivePage p = Page("<form id=f><input id=t value='orig' style=\"" + Style + "\"><input id=d type=date value='2026-06-15' style=\"" + Style + "\">"
            + "<input id=c type=color value='#336699'><input type=reset id=x></form>");
        p.Focus(Ix.Id(p, "t"));
        p.InsertText("edit");
        Key(p, "Tab");
        Key(p, "ArrowUp");
        p.ChooseColor(Ix.Id(p, "c"), "#ff0000");
        Assert.NotEqual("orig", Value(p, "t"));
        p.Click(Ix.Id(p, "x"), 5);
        Assert.Equal("orig", Value(p, "t"));
        Assert.Equal("2026-06-15", Value(p, "d"));
        Assert.Equal("#336699", Value(p, "c"));
        Assert.False(p.GetValidity(Ix.Id(p, "t")).CustomError);
    }
}

internal sealed class RecordingHost : IFormHost
{
    public bool TakeFiles { get; set; }

    public bool TakeColor { get; set; }

    public List<FileChooserRequest> FileRequests { get; } = [];

    public List<ColorPickerRequest> Colors { get; } = [];

    public bool RequestFiles(FileChooserRequest request)
    {
        FileRequests.Add(request);
        return TakeFiles;
    }

    public bool RequestColor(ColorPickerRequest request)
    {
        Colors.Add(request);
        return TakeColor;
    }
}
