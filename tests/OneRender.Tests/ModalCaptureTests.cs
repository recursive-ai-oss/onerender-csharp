using System.IO;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Writes the modal-dialog probe pages as PNG for a side-by-side with a browser's capture. Runs only when ONERENDER_MODAL_CAPTURE_DIR names a
/// directory and ONERENDER_MODAL_PROBES the folder of probe pages; the pages call showModal() themselves, which the page here does by SetModal.
/// </summary>
public class ModalCaptureTests
{
    [Fact]
    public void WritesTheProbePagesForAComparison()
    {
        string? outDir = Environment.GetEnvironmentVariable("ONERENDER_MODAL_CAPTURE_DIR");
        string? probes = Environment.GetEnvironmentVariable("ONERENDER_MODAL_PROBES");
        if (outDir is null || probes is null)
        {
            return;
        }

        Directory.CreateDirectory(outDir);
        foreach (string file in Directory.GetFiles(probes, "modal-*.html"))
        {
            string html = File.ReadAllText(file);
            MutableDocument md = MutableDocument.Parse(html);
            var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 380, ViewportHeight = 220, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden };
            InteractivePage p = InteractivePage.Create(md, options);
            MutableNode d = default;
            var stack = new Stack<MutableNode>();
            stack.Push(md.Root);
            while (stack.Count > 0)
            {
                MutableNode n = stack.Pop();
                if (n.Kind == RecursiveAI.OneHtml.NodeKind.Element && n.GetAttribute("id") == "d")
                {
                    d = n;
                    break;
                }

                for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
                {
                    stack.Push(c);
                }
            }

            // showModal() sets the open attribute and then puts the dialog in the top layer.
            d.SetAttribute("open", "");
            p.SetModal(p.NodeOf(d), true);
            // The dialog focusing steps: with nothing focusable inside, the dialog itself takes focus, and a browser shows its ring.
            d.SetAttribute("tabindex", "-1");
            p.Focus(p.NodeOf(d), preventScroll: true, focusVisible: true);
            var list = new OneRender.Painting.DisplayList();
            p.Page.Paint(list);
            File.WriteAllBytes(Path.Combine(outDir, "ours-" + Path.GetFileNameWithoutExtension(file) + ".png"), DisplayListRasterizer.Render(list, 380, 220).ToPng());
        }
    }
}
