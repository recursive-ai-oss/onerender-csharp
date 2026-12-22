namespace OneRender.WptRunner.Tests;

public class XhtmlSourceTests
{
    // An XML document is never in quirks mode (DOM, "document mode"), so the converted source always has a doctype.
    private const string NoQuirks = "<!DOCTYPE html>";

    [Fact]
    public void ADoctypeInTheSourceIsNotRepeated()
    {
        Assert.Equal("<!DOCTYPE html><p></p>", XhtmlSource.ToHtml("<!DOCTYPE html><p/>"));
    }

    [Fact]
    public void CdataInStyleKeepsItsTextVerbatim()
    {
        Assert.Equal(NoQuirks + "<style>\n a > b { x: 1 }\n </style>", XhtmlSource.ToHtml("<style><![CDATA[\n a > b { x: 1 }\n ]]></style>"));
    }

    [Fact]
    public void CommentInStyleIsDroppedAsXmlDoes()
    {
        Assert.Equal(NoQuirks + "<style>a{x:1}  b{y:2}</style>", XhtmlSource.ToHtml("<style>a{x:1} <!-- not css --> b{y:2}</style>"));
    }

    [Fact]
    public void CdataElsewhereIsEscapedText()
    {
        Assert.Equal(NoQuirks + "<p>a &lt;b&gt; &amp; c</p>", XhtmlSource.ToHtml("<p><![CDATA[a <b> & c]]></p>"));
    }

    [Fact]
    public void EmptyElementTagsExpandExceptForVoidElements()
    {
        Assert.Equal(NoQuirks + "<div class=\"a/>\"></div><br/><img src=\"x\" /><td ></td>", XhtmlSource.ToHtml("<div class=\"a/>\"/><br/><img src=\"x\" /><td />"));
    }

    [Fact]
    public void ProcessingInstructionsAreDroppedAndCommentsKept()
    {
        Assert.Equal(NoQuirks + "<!-- <![CDATA[ --><p/>".Replace("<p/>", "<p></p>"), XhtmlSource.ToHtml("<?xml version=\"1.0\"?><!-- <![CDATA[ --><p/>"));
    }

    [Fact]
    public void OnlyXhtmlExtensionsAreConverted()
    {
        Assert.True(XhtmlSource.IsXhtml("css/a.xht"));
        Assert.True(XhtmlSource.IsXhtml("css/a.XHTML"));
        Assert.False(XhtmlSource.IsXhtml("css/a.html"));
    }
}
