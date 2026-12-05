using System;
using System.IO;
using OneRender;
using OneRender.Fonts;
using OneRender.Text;
using OneRender.Image;

string html = File.ReadAllText(args[0]);
HtmlPage p = HtmlPage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 300 });
Console.WriteLine(p.Boxes.Dump());
Console.WriteLine("--");
Console.WriteLine(p.Fragments.Dump());
void Walk(OneRender.Layout.Fragment f, int d)
{
    if (f.IsNull || d > 6) return;
    var o = f.ScrollableOverflow;
    Console.WriteLine(new string(" "[0], d * 2) + (f.Box.IsNull ? "-" : f.Box.Kind.ToString()) + " bb=" + f.BorderBox + " ov=" + o);
    for (var c = f.FirstChild; !c.IsNull; c = c.NextSibling) Walk(c, d + 1);
}
Console.WriteLine("-- overflow");
Walk(p.Fragments.Root, 0);
