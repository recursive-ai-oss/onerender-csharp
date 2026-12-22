using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using OneRender;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

internal static class LoadPages
{
    // Every address is an image of one size, once it has arrived.
    private sealed class LateImages : IImageSource, IResourceResolver
    {
        public bool Arrived;

        public bool TryGetImage(string address, out ImageInfo image)
        {
            image = new ImageInfo(new ImageHandle(0), 220, 150);
            return Arrived;
        }

        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
        {
            width = Arrived && !source.IsEmpty ? 220 : 0;
            height = Arrived && !source.IsEmpty ? 150 : 0;
            return Arrived && !source.IsEmpty;
        }
    }

    private static readonly string[] Stages = ["create", "script", "images", "class"];

    public static void Run(string[] files)
    {
        var fonts = FontProviders.CreateDefault();
        foreach (string file in files)
        {
            string html = File.ReadAllText(file);
            var ms = new List<double>[Stages.Length];
            var mb = new List<double>[Stages.Length];
            for (int i = 0; i < Stages.Length; i++)
            {
                ms[i] = [];
                mb[i] = [];
            }

            string hash = "", reasons = "";
            for (int rep = 0; rep < 6; rep++)
            {
                GC.Collect();
                var images = new LateImages();
                var options = new HtmlPageOptions(fonts) { ViewportWidth = 1280, ViewportHeight = 800, Images = images, Replaced = images };
                MutableDocument doc = MutableDocument.Parse(html);
                InteractivePage? page = null;
                MutableNode body = Body(doc);
                reasons = "";
                for (int stage = 0; stage < Stages.Length; stage++)
                {
                    long allocated = GC.GetTotalAllocatedBytes(true);
                    long start = Stopwatch.GetTimestamp();
                    switch (stage)
                    {
                        case 0:
                            page = InteractivePage.Create(doc, options);
                            break;
                        case 1:
                            body.AppendChild(doc.CreateElement("script"));
                            page!.Flush();
                            break;
                        case 2:
                            images.Arrived = true;
                            page!.ImageAvailable();
                            break;
                        default:
                            body.SetAttribute("class", (body.GetAttribute("class") ?? "") + " js-ready");
                            page!.Flush();
                            break;
                    }

                    if (rep > 0)
                    {
                        ms[stage].Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
                        mb[stage].Add((GC.GetTotalAllocatedBytes(true) - allocated) / 1048576.0);
                    }

                    reasons += stage is 1 or 3 ? Stages[stage] + "=" + (page!.LastMutationRebuildReason ?? "in place") + " " : "";
                }

                hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(page!.Page.Fragments.Dump())))[..12];
                page.Dispose();
            }

            var line = new StringBuilder(Path.GetFileName(file)).Append(" bytes=").Append(html.Length);
            for (int i = 0; i < Stages.Length; i++)
            {
                ms[i].Sort();
                mb[i].Sort();
                line.Append(FormattableString.Invariant($" | {Stages[i]} {ms[i][ms[i].Count / 2]:F0} ms {mb[i][mb[i].Count / 2]:F0} MB"));
            }

            Console.WriteLine(line.Append(" | ").Append(hash).Append(" | ").Append(reasons));
        }
    }

    private static MutableNode Body(MutableDocument doc)
    {
        for (MutableNode root = doc.Root.FirstChild; !root.IsNull; root = root.NextSibling)
        {
            for (MutableNode n = root.FirstChild; !n.IsNull; n = n.NextSibling)
            {
                if (n.Kind == NodeKind.Element && n.LocalName == "body")
                {
                    return n;
                }
            }
        }

        throw new InvalidOperationException("no body");
    }
}
