using System.Collections.Generic;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>Form controls in a vertical writing mode are sized along and across their lines, not across and down the page.</summary>
public class VerticalFormControlTests
{
    private static (double Width, double Height) Size(string control, string writingMode)
    {
        string html = "<!DOCTYPE html><html><head><meta charset=utf-8></head><body><div style='writing-mode:" + writingMode + ";width:400px;height:400px'>" + control + "</div></body></html>";
        var map = new Dictionary<string, ElementBox>();
        foreach (ElementBox b in GeometryProbe.LayOut(html, null, null, 800, 600, FontProviders.ForCurrentThread()))
        {
            map[b.Path] = b;
        }

        ElementBox e = map["0/1/0/0"];
        return (e.Width, e.Height);
    }

    [Theory]
    [InlineData("<input>")]
    [InlineData("<input type=password size=7>")]
    [InlineData("<input type=color>")]
    [InlineData("<textarea rows=4 cols=10></textarea>")]
    [InlineData("<select><option>One option</option></select>")]
    [InlineData("<input type=range>")]
    public void TheVerticalControlIsTheHorizontalOneTurned(string control)
    {
        var across = Size(control, "horizontal-tb");
        var down = Size(control, "vertical-lr");
        Assert.Equal(across.Height, down.Width, 0);
        Assert.Equal(across.Width, down.Height, 0);
    }
}
