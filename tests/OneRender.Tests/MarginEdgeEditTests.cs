using System;
using System.Collections.Generic;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// Changes that decide whether a child's margin reaches through the edges of the boxes around it (CSS 2.2 section 8.3.1) are laid out as a
/// build lays them out, alone and together with a change elsewhere.
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class MarginEdgeEditTests
{
    // The margin of a block reaches through the last child of the one around it: text put after it keeps that margin inside.
    [Theory]
    [InlineData("<div>one</div><div style='margin:16px 0'><div>x</div></div>")]
    [InlineData("<div>one</div><ul><li>x</li></ul>")]
    [InlineData("<div>one</div><div style='margin:-6px 0'><div>x</div></div>")]
    public void TextAfterABlockWhoseMarginReachedThroughTheBody(string body)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><body>" + body);
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load");
        md.Root.LastChild.LastChild.AppendChild(md.CreateTextNode("word "));
        AssertSameAsFresh(p, md, "appended");
    }

    [Fact]
    public void EveryWayAMarginStartsOrStopsReachingThrough()
    {
        string[] rules = [".k{padding:7px}", ".k{padding-top:7px}", ".k{border-top:1px solid}", ".k{margin-top:30px}", ".k{display:flow-root}", ".k{height:80px}", ".k p{margin:0}", ".k{min-height:200px}"];
        string[] bodies = ["<div id=list><p>one</p><p>two</p></div><div id=host></div>", "<div id=host></div><div id=list><p>one</p><p>two</p></div>", "<div id=wrap><div id=list><p>one</p></div><div id=host><span>x</span></div></div><div>tail</div>"];
        var failures = new List<string>();
        foreach (string rule in rules)
        {
            foreach (string body in bodies)
            {
                foreach (string into in new[] { "", "meta:host", "div:host", "p:host", "p:list", "meta:list" })
                {
                    foreach (bool startOn in new[] { false, true })
                    {
                        var md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}" + rule + "</style></head><body>" + body + "</body></html>");
                        if (startOn)
                        {
                            Find(md, "list").SetAttribute("class", "k");
                        }

                        InteractivePage p = InteractivePage.Create(md, Options());
                        try
                        {
                            for (int step = 0; step < 3; step++)
                            {
                                if (((step & 1) == 0) != startOn)
                                {
                                    Find(md, "list").SetAttribute("class", "k");
                                }
                                else
                                {
                                    Find(md, "list").RemoveAttribute("class");
                                }

                                if (into.Length > 0)
                                {
                                    string[] part = into.Split(':');
                                    MutableNode n = md.CreateElement(part[0]);
                                    if (part[0] != "meta")
                                    {
                                        n.AppendChild(md.CreateTextNode("new"));
                                    }

                                    Find(md, part[1]).AppendChild(n);
                                }

                                AssertSameAsFresh(p, md, "step " + step);
                            }
                        }
                        catch (Exception e)
                        {
                            failures.Add($"{rule} body{Array.IndexOf(bodies, body)} {into} on={startOn} c={p.Page.Updater!.ContainedLayouts} s={p.Page.Updater.ShiftedLayouts}: {e.Message.Split('\n')[0]}");
                        }
                    }
                }
            }
        }

        Assert.True(failures.Count == 0, failures.Count + " failed:\n" + string.Join('\n', failures));
    }
}
