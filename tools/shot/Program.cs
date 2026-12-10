using OneRender.Image;

// Usage: OneRender.Shot <out-dir> <WxH> <page.html>...   writes <out-dir>/<page>.png for each page, with the bundled fonts.
//        OneRender.Shot hyph <lang>:<word>...             prints the letters before each place the built-in hyphenator allows a hyphen.
//        OneRender.Shot find <out.png> <WxH> <query> <page.html>   searches the page like a find bar and writes the highlighted page.
if (args.Length == 5 && args[0] == "find")
{
    string[] fwh = args[2].Split('x');
    int fw = int.Parse(fwh[0], System.Globalization.CultureInfo.InvariantCulture), fh = int.Parse(fwh[1], System.Globalization.CultureInfo.InvariantCulture);
    var page = OneRender.Interaction.InteractivePage.Create(File.ReadAllText(args[4]),
        new OneRender.HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = fw, ViewportHeight = fh });
    Console.WriteLine(page.FindText(args[3]) + " matches");
    var list = new OneRender.Painting.RetainedDisplayList();
    page.Repaint(new OneRender.Painting.Painter(), list, new OneRender.Painting.PaintOptions(fw, fh) { Fonts = OneRender.Image.FontProviders.CreateDefault() });
    File.WriteAllBytes(args[1], OneRender.Image.DisplayListRasterizer.Render(list.Current, fw, fh).ToPng());
    return 0;
}

if (args.Length > 1 && args[0] == "hyph")
{
    for (int i = 1; i < args.Length; i++)
    {
        string[] lw = args[i].Split(':');
        Span<bool> found = new bool[lw[1].Length];
        bool known = OneRender.Text.PatternHyphenator.BuiltIn.TryHyphenate(lw[0], lw[1], found);
        var points = new List<int>();
        for (int j = 1; j < lw[1].Length; j++)
        {
            if (found[j])
            {
                points.Add(j);
            }
        }

        Console.WriteLine($"{lw[0]} {lw[1]} {lw[1].Length} {(known ? string.Join(',', points) : "no patterns")}");
    }

    return 0;
}

if (args.Length < 3)
{
    Console.Error.WriteLine("usage: OneRender.Shot <out-dir> <WxH> <page.html>...");
    return 2;
}

string[] wh = args[1].Split('x');
int w = int.Parse(wh[0], System.Globalization.CultureInfo.InvariantCulture), h = int.Parse(wh[1], System.Globalization.CultureInfo.InvariantCulture);
Directory.CreateDirectory(args[0]);
for (int i = 2; i < args.Length; i++)
{
    RgbaImage img = HtmlRender.ToImage(File.ReadAllText(args[i]), new HtmlRenderOptions { Width = w, Height = h });
    string png = Path.Combine(args[0], Path.GetFileNameWithoutExtension(args[i]) + ".png");
    File.WriteAllBytes(png, img.ToPng());
    Console.WriteLine(png);
}

return 0;
